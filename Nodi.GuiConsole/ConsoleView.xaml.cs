using System.ComponentModel;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;

namespace Nodi.GuiConsole;

/// <summary>The console of a connected session: the tree of nodes that its account sees, and the details of the selected node.</summary>
public sealed partial class ConsoleView : UserControl
{
    /// <summary>The session whose copy it shows.</summary>
    public static readonly DependencyProperty SessionProperty = DependencyProperty.Register(nameof(Session), typeof(ConsoleSession), typeof(ConsoleView),
        new PropertyMetadata(null, (view, e) => ((ConsoleView)view).OnSessionChanged((ConsoleSession?)e.OldValue, (ConsoleSession?)e.NewValue)));

    /// <summary>Which nodes the tree shows.</summary>
    public static readonly DependencyProperty FilterProperty = DependencyProperty.Register(nameof(Filter), typeof(TreeFilter), typeof(ConsoleView),
        new PropertyMetadata(TreeFilter.All, (view, _) => ((ConsoleView)view).OnFilterChanged()));

    /// <summary>How long change messages are collected before the view shows them, so that a burst of them costs one update.</summary>
    private static readonly TimeSpan Coalescing = TimeSpan.FromMilliseconds(100);

    /// <summary>How long the user pauses before the server is asked what an edit would cause.</summary>
    private static readonly TimeSpan Pause = TimeSpan.FromMilliseconds(400);

    /// <summary>How long the tree gets to make the row of an item before the view looks for it again.</summary>
    private static readonly TimeSpan Frames = TimeSpan.FromMilliseconds(30);

    private static readonly FontFamily Monospace = new("Cascadia Mono, Consolas");

    private readonly DispatcherQueueTimer _updating, _forming, _showing;
    private readonly List<Change> _pending = [];
    private readonly Dictionary<string, Border> _shownValues = [];   // the values of the properties that are not being edited, by property
    private bool _pendingNewCopy, _applying, _ignoreSelection;
    private NodeTree? _tree;
    private Uuid? _selected;
    private EditSession? _editing;
    private RoleNodeTree? _roleNodes;   // of the role that is being edited or created
    private CancellationTokenSource _editingLeft = new();   // cancelled when the user leaves the edit, with the uploads for it
    private long _formRequest;
    private int _attempts;   // that are left to select the selected node in the tree
    private (InfoBarSeverity Severity, string Text)? _editMessage;
    private double _lineHeight = HeightOfLine();   // of the texts of the details, for the text size that is set in Windows

    /// <summary>Creates the view.</summary>
    public ConsoleView()
    {
        InitializeComponent();
        TreeSplitter.Column = TreeColumn;
        _updating = OneShot(Coalescing, ApplyPending);
        _forming = OneShot(Pause, () => _ = CheckEditAsync());
        _showing = OneShot(Frames, TryShowInTree);
        RegisterPropertyChangedCallback(VisibilityProperty, (_, _) =>
        {
            if (Visibility == Visibility.Visible)
                DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () => Tree.Focus(FocusState.Programmatic));
        });
    }

    /// <summary>The session whose copy it shows.</summary>
    public ConsoleSession? Session
    {
        get => (ConsoleSession?)GetValue(SessionProperty);
        set => SetValue(SessionProperty, value);
    }

    /// <summary>
    /// Which nodes the tree shows: every node, or the root and the ambits with either the roles, the accounts or the other nodes. The details of the
    /// selected node stay when the filter hides it. When the user follows a link to a node that the filter hides, or creates one, the view sets the
    /// filter to the one that shows the node: <see cref="TreeFilter.Roles"/>, <see cref="TreeFilter.Accounts"/> or <see cref="TreeFilter.Nodes"/>.
    /// </summary>
    public TreeFilter Filter
    {
        get => (TreeFilter)GetValue(FilterProperty);
        set => SetValue(FilterProperty, value);
    }

    /// <summary>The copy as it is now, which can be ahead of the tree's by the change messages that are still being collected.</summary>
    private Reader? Copy => Session?.Connection?.Copy ?? _tree?.Copy;

    private DispatcherQueueTimer OneShot(TimeSpan interval, Action tick)
    {
        var timer = DispatcherQueue.CreateTimer();
        timer.Interval = interval;
        timer.IsRepeating = false;
        timer.Tick += (_, _) => tick();
        return timer;
    }

    private void OnSessionChanged(ConsoleSession? old, ConsoleSession? session)
    {
        if (old is not null)
        {
            old.PropertyChanged -= OnSessionPropertyChanged;
            old.Changed -= OnCopyChanged;
        }
        if (session is not null)
        {
            session.PropertyChanged += OnSessionPropertyChanged;
            session.Changed += OnCopyChanged;
        }
        ShowConnection();
    }

    private void OnSessionPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ConsoleSession.Connection))
            ShowConnection();
    }

    /// <summary>A new tree for each connection, with the root expanded.</summary>
    private void ShowConnection()
    {
        _updating.Stop();
        _pending.Clear();
        _pendingNewCopy = false;
        StopEditing();
        StopSaving();
        ShowDetails(null);
        SearchBox.Text = "";
        if (Session?.Connection is not { } connection)
        {
            _tree = null;
            Tree.ItemsSource = null;
            return;
        }
        _tree = new NodeTree(connection.Copy) { Filter = Filter };
        Tree.ItemsSource = _tree.Roots;
        foreach (var root in _tree.Roots)
        {
            _tree.Expand(root);
            root.IsExpanded = true;
        }
    }

    private void OnCopyChanged(object? sender, CopyChangedEventArgs e)
    {
        _pending.Add(e.Change);
        _pendingNewCopy |= e.NewCopy;
        if (!_updating.IsRunning)
            _updating.Start();
    }

    private void ApplyPending()
    {
        if (_tree is null || Session?.Connection is not { } connection)
            return;
        var touched = _tree.Update(connection.Copy, _pending, _pendingNewCopy);
        _roleNodes?.Update(connection.Copy, touched);
        _pending.Clear();
        _pendingNewCopy = false;
        if (_selected is not { } selected || !touched.Contains(selected))
            return;
        if (_editing?.Id == selected)
            RefreshEditing();
        else
            ShowDetails(selected);
    }

    // ---- the tree ----

    private void OnExpanding(TreeView sender, TreeViewExpandingEventArgs args)
    {
        if (args.Item is TreeItem item)
            _tree?.Expand(item);
    }

    private async void OnTreeSelectionChanged(TreeView sender, TreeViewSelectionChangedEventArgs args)
    {
        if (_ignoreSelection || args.AddedItems.FirstOrDefault() is not TreeItem item || item.Id == _selected)
            return;
        if (await MayLeaveAsync())
            ShowDetails(item.Id);
        else
            ShowInTree();
    }

    private void Select(TreeItem? item)
    {
        _ignoreSelection = true;
        Tree.SelectedItem = item;
        _ignoreSelection = false;
    }

    /// <summary>Expands the nodes above a node, selects it and scrolls to it.</summary>
    private async void Reveal(Uuid id)
    {
        if (id == _selected || !await MayLeaveAsync())
            return;
        if (_pending.Count > 0)
        {
            _updating.Stop();
            ApplyPending();   // the node may be new
        }
        if (_tree?.Copy.Find(id) is not { } node)
            return;
        ShowDetails(id);
        if (_tree.Reveal(id) is not null)
            ShowInTree();
        else
            Filter = NodeTree.FilterOf(node);   // the filter hides it, and then the tree shows it as the selected node
    }

    /// <summary>The tree selects the item of the selected node and scrolls to it, once the nodes above it are laid out expanded.</summary>
    private void ShowInTree()
    {
        _attempts = 10;
        DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, TryShowInTree);
    }

    /// <summary>
    /// Selects the item of the node that is selected by now, or nothing if the filter hides it by now. It selects an item only once the item has a
    /// row: otherwise WinUI crashes when it deselects the item later. The tree makes rows only near what is in view, and some frames after it has
    /// scrolled or a node has been expanded, so without a row it scrolls to the item and tries again.
    /// </summary>
    private void TryShowInTree()
    {
        _showing.Stop();
        if (_selected is not { } id || _tree?.Reveal(id) is not { } item)
        {
            Select(null);
            return;
        }
        Tree.UpdateLayout();
        if (Tree.ContainerFromItem(item) is UIElement row)
        {
            Select(item);
            row.StartBringIntoView();
            return;
        }
        Select(null);
        if (--_attempts <= 0)
            return;   // such as when the view is not shown
        ScrollNear(item);
        _showing.Start();
    }

    /// <summary>Scrolls the tree to about where the row of an item is. The list's own <c>ScrollIntoView</c> often does nothing just after the rows have changed.</summary>
    private void ScrollNear(TreeItem item)
    {
        if (FirstIn<TreeViewList>(Tree) is not { } list || FirstIn<ScrollViewer>(list) is not { } scroll)
            return;
        var rows = list.Items.Count;
        var above = list.Items.TakeWhile(i => !ReferenceEquals(i, item)).Count();   // IndexOf does not find it, because WinRT compares another object
        if (above < rows)   // otherwise a node above it is still collapsed
            scroll.ChangeView(null, Math.Max(0, scroll.ExtentHeight * above / rows - scroll.ViewportHeight / 2), null, disableAnimation: true);
    }

    /// <summary>The first element of a type among those that an element consists of.</summary>
    private static T? FirstIn<T>(DependencyObject element) where T : class
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(element); i++)
        {
            var child = VisualTreeHelper.GetChild(element, i);
            if ((child as T ?? FirstIn<T>(child)) is { } found)
                return found;
        }
        return null;
    }

    /// <summary>The tree shows the nodes that the filter lets it show, and among them the selected node, if it is one.</summary>
    private void OnFilterChanged()
    {
        if (_tree is null)
            return;
        _tree.Filter = Filter;
        if (_selected is { } id && _tree.Reveal(id) is not null)
            ShowInTree();
        else
            Select(null);
    }

    private void OnSearchChanged(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args)
    {
        if (args.Reason == AutoSuggestionBoxTextChangeReason.UserInput)
            sender.ItemsSource = _tree?.Search(sender.Text, 20);
    }

    private void OnSearchSubmitted(AutoSuggestBox sender, AutoSuggestBoxQuerySubmittedEventArgs args)
    {
        var found = args.ChosenSuggestion as Found ?? _tree?.Search(args.QueryText, 1).FirstOrDefault();
        if (found is null)
            return;
        sender.Text = found.Label;
        Reveal(found.Id);
    }

    // ---- the details ----

    private void OnTabChanged(SelectorBar sender, SelectorBarSelectionChangedEventArgs args) => ShowTab();

    private void ShowTab()
    {
        var shown = Header.Visibility == Visibility.Visible;
        PropertiesView.Visibility = shown && Tabs.SelectedItem == PropertiesTab ? Visibility.Visible : Visibility.Collapsed;
        ActionsView.Visibility = shown && Tabs.SelectedItem == ActionsTab ? Visibility.Visible : Visibility.Collapsed;
        FactsView.Visibility = shown && Tabs.SelectedItem == FactsTab ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <param name="id">Null: no node is selected.</param>
    private void ShowDetails(Uuid? id)
    {
        if (_editing is not null && _editing.Id != id)
            StopEditing();
        if (id != _selected)
        {
            OutcomeBar.IsOpen = false;   // it was about another node
            ForgetSaved();
        }
        _selected = id;
        _lineHeight = HeightOfLine();
        var details = id is { } node && Copy is { } copy ? NodeDetails.Of(copy, node) : null;
        var shown = details is not null;
        Header.Visibility = Tabs.Visibility = shown ? Visibility.Visible : Visibility.Collapsed;
        Placeholder.Visibility = shown ? Visibility.Collapsed : Visibility.Visible;
        Placeholder.Text = id is null ? Strings.NoNodeSelected : Strings.NodeGone;
        ShowTab();
        PropertyGrid.Children.Clear();
        PropertyGrid.RowDefinitions.Clear();
        _shownValues.Clear();
        if (details is not null)
        {
            ShowHeader(details);
            ShowProperties(details);
            ShowFacts(details);
        }
        ShowActions();
        ShowCommands();
        ShowEditMessage();
    }

    private void ShowHeader(NodeDetails details)
    {
        NodeLabel.Text = details.Label;
        NodeKind.Text = $"{details.TypeDisplayName}  ·  {details.Id}";
    }

    private void ShowProperties(NodeDetails details)
    {
        PropertyGrid.ColumnDefinitions.Clear();
        PropertyGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto, MaxWidth = 260 });
        PropertyGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var texts = _editing is { } editing && Copy is { } copy ? editing.TextsIn(copy) : null;
        var context = texts is null ? null : ContextOf(Copy!, texts, details.TypeName == Core.Role.Name ? Copy!.Find(details.Id)?.Parent?.Id : null, _editingLeft.Token);
        foreach (var row in details.Properties)
        {
            var field = _editing?.FieldOf(row.Property.Name);
            var name = AlignedText(row.Property.DisplayName, Secondary);
            if (field is not null || (row.Readable && EditorViews.ArePermissions(row.Property)))
                name.Margin = EditorViews.InLine;
            ToolTipService.SetToolTip(name, row.Property.Name);
            Add(PropertyGrid, name, 0);
            if (field is not null && context is not null && texts is not null)
                Add(PropertyGrid, FieldView(field, context, texts), 1);
            else
                Add(PropertyGrid, _shownValues[row.Property.Name] = new Border { Child = ValueOf(row, details.Id) }, 1);
            PropertyGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        }
    }

    private FrameworkElement ValueOf(PropertyRow row, Uuid node)
    {
        if (!row.Readable)
        {
            var unread = AlignedText(Strings.NotReadable, Tertiary);
            unread.FontStyle = Windows.UI.Text.FontStyle.Italic;
            return unread;
        }
        if (EditorViews.ArePermissions(row.Property) && Copy is { } copy)
            return EditorViews.OfPermissions(Description.Of(copy.Schema).Permissions, row.Keys);
        if (row.Files.Count > 0)
            return FilesOf(row, node);
        if (row.Links.Count > 0)
        {
            var links = new StackPanel { Spacing = LinkSpacing };
            foreach (var link in row.Links)
                links.Children.Add(LinkTo(link.Value is null ? link.Label : $"{link.Label}: {link.Value}", () => Reveal(link.Id)));
            return links;
        }
        if (row.Text.Length == 0)
            return AlignedText(Strings.Nothing, Tertiary);
        var value = AlignedText(row.Text);
        value.IsTextSelectionEnabled = true;
        return value;
    }

    /// <summary>
    /// A text that is in line with the texts next to it, whatever their fonts are and however many lines they have. WinUI rounds the
    /// place of a baseline to a pixel differently for each of them, unless their lines have the same height, in whole pixels.
    /// </summary>
    private TextBlock AlignedText(string text, Brush? foreground = null)
    {
        var block = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, LineHeight = _lineHeight, LineStackingStrategy = LineStackingStrategy.BlockLineHeight };
        if (foreground is not null)
            block.Foreground = foreground;
        return block;
    }

    /// <summary>The height of a line of text, in whole pixels. It is measured, because WinUI makes the text larger with the text size that is set in Windows, but not a line height.</summary>
    private static double HeightOfLine()
    {
        var line = new TextBlock { Text = "X" };
        line.Measure(new Windows.Foundation.Size(double.PositiveInfinity, double.PositiveInfinity));
        return Math.Ceiling(line.DesiredSize.Height);
    }

    /// <summary>The space between links that are below each other, so that what is around their texts does not overlap.</summary>
    private const double LinkSpacing = 6;

    /// <summary>A link whose text is where <see cref="AlignedText"/> alone would be, so that it is in line with the texts next to it. Its padding and its border are around that place.</summary>
    private HyperlinkButton LinkTo(string text, Action click)
    {
        var link = new HyperlinkButton { Content = AlignedText(text), Padding = new Thickness(4, 2, 4, 2), BorderThickness = new Thickness(1), Margin = new Thickness(-5, -3, -5, -3) };
        AutomationProperties.SetName(link, text);
        link.Click += (_, _) => click();
        return link;
    }

    private void ShowFacts(NodeDetails details)
    {
        FactGrid.Children.Clear();
        FactGrid.RowDefinitions.Clear();
        FactGrid.ColumnDefinitions.Clear();
        for (var i = 0; i < 3; i++)
            FactGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        AddFactRow(Strings.FactProperty, Strings.FactKey, Strings.FactJson, header: true);
        foreach (var fact in details.Facts)
            AddFactRow(fact.Property, fact.Key ?? "", fact.Json ?? "", header: false);
    }

    private void AddFactRow(string property, string key, string json, bool header)
    {
        var cells = new[] { property, key, json };
        for (var column = 0; column < cells.Length; column++)
        {
            var cell = AlignedText(cells[column], header ? Secondary : null);
            cell.TextWrapping = TextWrapping.NoWrap;
            cell.IsTextSelectionEnabled = !header;
            cell.FontFamily = column == 2 && !header ? Monospace : FontFamily;
            if (header)
                cell.FontWeight = FontWeights.SemiBold;
            Add(FactGrid, cell, column);
        }
        FactGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
    }

    private static void Add(Grid grid, FrameworkElement element, int column)
    {
        Grid.SetRow(element, grid.RowDefinitions.Count);
        Grid.SetColumn(element, column);
        grid.Children.Add(element);
    }

    private static Brush Secondary => (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"];

    private static Brush Tertiary => (Brush)Application.Current.Resources["TextFillColorTertiaryBrush"];

    // ---- editing ----

    /// <summary>The commands that the selected node offers.</summary>
    private void ShowCommands()
    {
        var copy = Copy;
        var node = _selected is { } id ? copy?.Find(id) : null;
        var type = node is null ? null : Description.Of(copy!.Schema).FindType(node.Type.Name);
        var editable = node is not null && type is not null && type.Properties.Any(p => Offers.MayEdit(node, p));
        EditButton.Visibility = _editing is null && editable ? Visibility.Visible : Visibility.Collapsed;
        DeleteButton.Visibility = _editing is null && node is not null && type is not null && Offers.MayDelete(node, type) ? Visibility.Visible : Visibility.Collapsed;
        ShowNewMenu(copy, node);
        ApplyButton.Visibility = CancelButton.Visibility = _editing is null ? Visibility.Collapsed : Visibility.Visible;
        ApplyButton.IsEnabled = _editing is { IsDirty: true, IsGone: false } && !_applying;
        CancelButton.IsEnabled = !_applying;
    }

    private void ShowEditMessage()
    {
        (InfoBarSeverity Severity, string Text)? message = _editing switch
        {
            null => null,
            { IsGone: true } => (InfoBarSeverity.Error, Strings.EditGone),
            _ when _editMessage is { } given => given,
            { Problems.Count: > 0 } editing => (InfoBarSeverity.Error, Copy is { } copy ? editing.TextsIn(copy).TextOf(editing.Problems) : string.Join(" ", editing.Problems.Select(p => p.Text))),
            _ => null,
        };
        EditBar.IsOpen = message is not null;
        if (message is { } shown)
            (EditBar.Severity, EditBar.Message) = shown;
    }

    /// <param name="roleUnder">For the form of a role: the node that the role is under. Null: the form is of something else.</param>
    /// <param name="left">When the user leaves the form.</param>
    private EditorContext ContextOf(Reader copy, ProblemTexts texts, Uuid? roleUnder, CancellationToken left)
    {
        return new EditorContext(
            (property, text) => _tree?.Search(text, 20, n => Offers.MayReferTo(n, property) && Reaches(property, n), all: true) ?? [],
            Description.Of(copy.Schema).Permissions,
            editor => _ = ChooseFileAsync(editor, texts, left),
            NodesOf);

        bool Reaches(PropertyInfo property, Node node) => roleUnder is not { } place || !EditorViews.AreRoleNodes(property) || RoleNodeTree.Contains(place, node);

        RoleNodeTree? NodesOf(RefsField field)
        {
            if (roleUnder is not { } place || !EditorViews.AreRoleNodes(field.Property))
                return null;
            left.Register(() => _roleNodes = null);
            return _roleNodes = new RoleNodeTree(copy, place, field);
        }
    }

    /// <summary>The controls of a field, and below them what the server found about it, and what someone else has changed meanwhile.</summary>
    private static FrameworkElement FieldView(Field field, EditorContext context, ProblemTexts texts)
    {
        var problems = new TextBlock { Foreground = EditorViews.Critical, TextWrapping = TextWrapping.Wrap };
        var meanwhile = new TextBlock { Foreground = EditorViews.Caution, TextWrapping = TextWrapping.Wrap };
        void Show()
        {
            problems.Text = texts.TextOf(field.Problems);
            problems.Visibility = field.Problems.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            meanwhile.Text = field.Meanwhile is { } now ? string.Format(System.Globalization.CultureInfo.CurrentCulture, Strings.ChangedMeanwhile, now) : "";
            meanwhile.Visibility = field.Meanwhile is null ? Visibility.Collapsed : Visibility.Visible;
        }
        Show();
        field.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(Field.Problems) or nameof(Field.Meanwhile))
                Show();
        };
        var grid = new Grid();   // as wide as the details allow, up to a width that is easy to read
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MaxWidth = 560 });
        grid.Children.Add(new StackPanel { Spacing = 2, Children = { EditorViews.Of(field, context), problems, meanwhile } });
        return grid;
    }

    private void OnEdit(object sender, RoutedEventArgs e)
    {
        if (_editing is not null || _selected is not { } id || Copy is not { } copy || copy.Find(id) is null)
            return;
        _editing = new EditSession(copy, id);
        _editing.Edited += OnEdited;
        _editing.PropertyChanged += OnEditingChanged;
        _editMessage = null;
        Tabs.SelectedItem = PropertiesTab;
        ShowDetails(id);
        DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () => (FocusManager.FindFirstFocusableElement(PropertyGrid) as Control)?.Focus(FocusState.Programmatic));
    }

    private void OnEdited(object? sender, EventArgs e)
    {
        _editMessage = null;
        _forming.Stop();
        _forming.Start();
        ShowCommands();
        ShowEditMessage();
    }

    private void OnEditingChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(EditSession.Problems) or nameof(EditSession.IsGone))
        {
            ShowCommands();
            ShowEditMessage();
        }
    }

    private void StopEditing()
    {
        if (_editing is null)
            return;
        _editing.Edited -= OnEdited;
        _editing.PropertyChanged -= OnEditingChanged;
        _editing = null;
        _editMessage = null;
        _editingLeft.Cancel();
        _editingLeft = new CancellationTokenSource();
        _forming.Stop();
        _formRequest++;
    }

    /// <summary>The node that is being edited has changed: the values that are not being edited show what it holds now, and so do the fields that the user has not changed.</summary>
    private void RefreshEditing()
    {
        if (_editing is not { } editing || Copy is not { } copy)
            return;
        editing.Refresh(copy);
        if (NodeDetails.Of(copy, editing.Id) is not { } details)
            return;   // gone: the message says so
        ShowHeader(details);
        foreach (var row in details.Properties)
            if (_shownValues.TryGetValue(row.Property.Name, out var shown))
                shown.Child = ValueOf(row, details.Id);
        ShowFacts(details);
        ShowActions();
        _forming.Stop();
        _forming.Start();   // what the edit would cause may have changed too
    }

    /// <summary>Asks the server what the edit would cause, without changing anything, and shows the problems at their fields.</summary>
    private async Task CheckEditAsync()
    {
        if (_editing is not { } editing || Session?.Connection is not { } connection)
            return;
        var request = ++_formRequest;
        if (!editing.IsDirty || editing.Error is not null || editing.IsGone)
        {
            editing.Show([]);
            return;
        }
        IReadOnlyList<Problem> problems;
        try
        {
            problems = (await connection.FormAsync(editing.WriteTo)).Problems;
        }
        catch (Refused refused)
        {
            problems = refused.Problems;
        }
        catch (Exception e) when (e is ConnectionLost or ObjectDisposedException or InvalidOperationException)
        {
            return;   // asked again after the next change
        }
        if (request == _formRequest && _editing == editing)
            editing.Show(problems);
    }

    private async void OnApply(object sender, RoutedEventArgs e)
    {
        if (_editing is not { } editing || Session?.Connection is not { } connection || _applying)
            return;
        if (!editing.IsDirty)
        {
            OnCancelEdit(sender, e);
            return;
        }
        if (editing.Error is { } error)
        {
            _editMessage = (InfoBarSeverity.Error, string.Format(System.Globalization.CultureInfo.CurrentCulture, Strings.CannotApply, error));
            ShowEditMessage();
            return;
        }
        _applying = true;
        _formRequest++;   // an answer to a form that is still on its way is out of date
        ShowCommands();
        try
        {
            await connection.WriteAsync(editing.WriteTo);   // when it returns, the copy holds the writes (G8)
            if (_editing == editing)
            {
                StopEditing();
                ShowDetails(editing.Id);
                FocusTree();
            }
        }
        catch (Refused refused)
        {
            editing.Show(refused.Problems);
        }
        catch (Exception x) when (x is ConnectionLost or ObjectDisposedException or InvalidOperationException)
        {
            _editMessage = (InfoBarSeverity.Warning, Strings.AnswerLost);
        }
        finally
        {
            _applying = false;
            ShowCommands();
            ShowEditMessage();
        }
    }

    private void OnCancelEdit(object sender, RoutedEventArgs e)
    {
        if (_editing is not { } editing || _applying)
            return;
        StopEditing();
        ShowDetails(editing.Id);
        FocusTree();
    }

    /// <summary>Focuses the selected node in the tree, once the controls of the edit are gone.</summary>
    private void FocusTree() => DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () =>
    {
        var item = _selected is { } id ? _tree?.Find(id) : null;
        if (item is not null && Tree.ContainerFromItem(item) is Control container)
            container.Focus(FocusState.Programmatic);
        else
            Tree.Focus(FocusState.Programmatic);
    });

    /// <summary>Whether the user may leave the node that is being edited: there are no changes, or the user discards them.</summary>
    private async Task<bool> MayLeaveAsync()
    {
        if (_editing is not { IsDirty: true } || _applying)
            return !_applying;
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = Strings.DiscardTitle,
            Content = string.Format(System.Globalization.CultureInfo.CurrentCulture, Strings.DiscardText, NodeLabel.Text),
            PrimaryButtonText = Strings.Discard,
            CloseButtonText = Strings.KeepEditing,
            DefaultButton = ContentDialogButton.Close,
        };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary)
            return false;
        StopEditing();
        return true;
    }
}
