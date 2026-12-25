using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Media;

namespace Nodi.GuiConsole;

/// <summary>What the controls of a field need from the console.</summary>
/// <param name="Targets">The nodes that a reference can refer to whose labels contain a text, at most twenty.</param>
/// <param name="Permissions">The permissions that the modules declare, for the keys of <c>Nodi.Permissions</c> (Type descriptions, "What follows").</param>
/// <param name="ChooseFile">Lets the user choose a file for an editor, and uploads it.</param>
/// <param name="NodesOf">The tree of the nodes on which a role can grant its permissions, for the list that holds them, which it follows. Null: the list is of something else.</param>
internal sealed record EditorContext(Func<PropertyInfo, string, IReadOnlyList<Found>> Targets, IReadOnlyList<PermissionInfo> Permissions, Action<FileEditor> ChooseFile,
    Func<RefsField, RoleNodeTree?> NodesOf);

/// <summary>The controls with which the user edits a field, and the values inside it. Each control changes its editor as the user types.</summary>
internal static class EditorViews
{
    private static readonly Choice NothingChosen = new("", Strings.Nothing);

    /// <summary>The margin of a text next to a control, such as a text box or a button: with it, the first line of the text is in line with that of the control, however tall the control is.</summary>
    public static readonly Thickness InLine = new(0, 6, 0, 0);

    public static Brush Critical => (Brush)Application.Current.Resources["SystemFillColorCriticalBrush"];

    public static Brush Caution => (Brush)Application.Current.Resources["SystemFillColorCautionBrush"];

    public static Brush Primary => (Brush)Application.Current.Resources["TextFillColorPrimaryBrush"];

    public static Brush Tertiary => (Brush)Application.Current.Resources["TextFillColorTertiaryBrush"];

    public static Brush Secondary => (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"];

    private static Brush Divider => (Brush)Application.Current.Resources["DividerStrokeColorDefaultBrush"];

    // ---- fields ----

    /// <summary>The controls of a field. They are made again when the field starts again from what the node holds.</summary>
    public static FrameworkElement Of(Field field, EditorContext context)
    {
        if (field is RefsField nodes && context.NodesOf(nodes) is { } tree)
            return OfRoleNodes(tree, field.Property, context);   // the tree follows the field
        var host = new ContentControl { HorizontalContentAlignment = HorizontalAlignment.Stretch, IsTabStop = false };
        void Make() => host.Content = field switch
        {
            ValueField value => Of(value.Editor, context, inElement: false),
            RefField reference => OfRef(reference, context),
            RefsField list => OfRefs(list, context),
            ValuedRefsField list => OfValuedRefs(list, context),
            MapField map when ArePermissions(map.Property) => OfPermissions(map, context),
            MapField map => OfMap(map, context),
            _ => new TextBlock(),
        };
        Make();
        field.Reset += (_, _) => Make();
        return host;
    }

    private static FrameworkElement OfRef(RefField field, EditorContext context)
    {
        var box = Picker(field.Property, context, field.Target?.Label, Strings.ChooseNode, found =>
        {
            field.Target = new NodeLink(found.Id, found.Label);
            return field.Target.Label;
        });
        box.LostFocus += (_, _) => box.Text = field.Target?.Label ?? "";
        if (field.Property.Essential)
            return box;
        var clear = IconButton("\uE711", Strings.Clear, () =>
        {
            field.Target = null;
            box.Text = "";
        });
        var row = new Grid { ColumnSpacing = 4 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(clear, 1);
        row.Children.Add(box);
        row.Children.Add(clear);
        return row;
    }

    private static FrameworkElement OfRefs(RefsField field, EditorContext context)
    {
        var panel = new StackPanel { Spacing = 2 };
        var items = new StackPanel { Spacing = 2 };
        void Fill()
        {
            items.Children.Clear();
            items.Visibility = field.Items.Count > 0 ? Visibility.Visible : Visibility.Collapsed;   // otherwise it takes space
            for (var i = 0; i < field.Items.Count; i++)
            {
                var (at, link) = (i, field.Items[i]);
                items.Children.Add(ElementRow(new TextBlock { Text = link.Label, Margin = InLine, TextTrimming = TextTrimming.CharacterEllipsis },
                    at > 0 ? () => field.Items.Move(at, at - 1) : null,
                    at < field.Items.Count - 1 ? () => field.Items.Move(at, at + 1) : null,
                    () => field.Items.RemoveAt(at)));
            }
        }
        Fill();
        field.Items.CollectionChanged += (_, _) => Fill();
        panel.Children.Add(items);
        panel.Children.Add(Picker(field.Property, context, null, Strings.AddNode, found =>
        {
            field.Add(new NodeLink(found.Id, found.Label));
            return "";
        }));
        return panel;
    }

    private static FrameworkElement OfValuedRefs(ValuedRefsField field, EditorContext context)
    {
        var panel = new StackPanel { Spacing = 2 };
        var items = new StackPanel { Spacing = 4 };
        void Fill()
        {
            items.Children.Clear();
            items.Visibility = field.Items.Count > 0 ? Visibility.Visible : Visibility.Collapsed;   // otherwise it takes space
            foreach (var item in field.Items)
            {
                var grid = new Grid { ColumnSpacing = 8 };
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(160) });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                grid.Children.Add(new TextBlock { Text = item.Link.Label, Margin = InLine, TextTrimming = TextTrimming.CharacterEllipsis });
                var value = Of(item.Value, context, inElement: true);
                Grid.SetColumn(value, 1);
                grid.Children.Add(value);
                items.Children.Add(ElementRow(grid, null, null, () => field.Items.Remove(item)));
            }
        }
        Fill();
        field.Items.CollectionChanged += (_, _) => Fill();
        panel.Children.Add(items);
        panel.Children.Add(Picker(field.Property, context, null, Strings.AddNode, found =>
        {
            field.Add(new NodeLink(found.Id, found.Label));
            return "";
        }));
        return panel;
    }

    private static FrameworkElement OfMap(MapField field, EditorContext context)
    {
        var panel = new StackPanel { Spacing = 4 };
        var items = new StackPanel { Spacing = 4 };
        void Fill()
        {
            items.Children.Clear();
            items.Visibility = field.Items.Count > 0 ? Visibility.Visible : Visibility.Collapsed;   // otherwise it takes space
            foreach (var entry in field.Items)
            {
                var grid = new Grid { ColumnSpacing = 8 };
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(200) });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                grid.Children.Add(KeyOf(entry));
                var value = Of(entry.Value, context, inElement: true);
                Grid.SetColumn(value, 1);
                grid.Children.Add(value);
                items.Children.Add(ElementRow(grid, null, null, () => field.Items.Remove(entry)));
            }
        }
        Fill();
        field.Items.CollectionChanged += (_, _) => Fill();
        panel.Children.Add(items);
        panel.Children.Add(new Button { Content = Strings.Add }.Clicked(() => field.Add()));
        var keyError = new TextBlock { Foreground = Critical, TextWrapping = TextWrapping.Wrap };
        void ShowKeyError()
        {
            keyError.Text = field.KeyError ?? "";
            keyError.Visibility = field.KeyError is null ? Visibility.Collapsed : Visibility.Visible;
        }
        ShowKeyError();
        field.Edited += (_, _) => ShowKeyError();
        panel.Children.Add(keyError);
        return panel;
    }

    private static TextBox KeyOf(MapEntry entry)
    {
        var box = new TextBox { Text = entry.Key, PlaceholderText = Strings.Key };
        box.TextChanged += (_, _) => entry.Key = box.Text;
        return box;
    }

    // ---- what a role grants ----

    /// <summary>Whether it is what a role grants, which is shown as a tree of permissions.</summary>
    public static bool ArePermissions(PropertyInfo property) => property.Name == Core.Permissions.Name;

    /// <summary>What a role grants, for the user to edit.</summary>
    private static FrameworkElement OfPermissions(MapField field, EditorContext context)
    {
        var (view, show) = TreeOf(new PermissionTree(context.Permissions, field.Items.Select(i => i.Key)), field.Hold);
        void Show() => show(field.Items.Select(i => i.Key).ToHashSet());
        Show();
        field.Edited += (_, _) => Show();
        return view;
    }

    /// <summary>What a role grants, for the user to see.</summary>
    /// <param name="permissions">The permissions that the modules declare.</param>
    /// <param name="listed">What the role lists.</param>
    public static FrameworkElement OfPermissions(IReadOnlyList<PermissionInfo> permissions, IReadOnlyList<string> listed)
    {
        var (view, show) = TreeOf(new PermissionTree(permissions, listed), hold: null);
        show(listed.ToHashSet());
        return view;
    }

    /// <summary>
    /// A check box for each permission, below and to the right of the one that implies it. The user ticks what the role lists. What is granted
    /// with it is ticked too, and cannot be cleared on its own. The tree is always expanded, so that nothing that a role grants is hidden.
    /// </summary>
    /// <param name="hold">Lists a permission or no longer lists it, as the user wants. Null: the user only sees the tree.</param>
    /// <returns>The controls, and what shows them for the names that a role lists.</returns>
    private static (FrameworkElement View, Action<IReadOnlySet<string>> Show) TreeOf(PermissionTree tree, Action<string, bool>? hold)
    {
        var panel = new StackPanel();
        Action<IReadOnlySet<string>>? show = null;
        Add(tree.Root, 0);
        return (panel, show!);

        void Add(PermissionItem item, int level)
        {
            var label = new TextBlock { TextWrapping = TextWrapping.Wrap };
            label.Inlines.Add(new Run { Text = item.DisplayName });
            if (item.DisplayName != item.Name)
                label.Inlines.Add(new Run { Text = $"  {item.Name}", Foreground = Tertiary });
            var box = new CheckBox { Content = label, MinWidth = 0 };
            AutomationName(box, item.DisplayName);
            var shown = false;   // what the tree has ticked, so that only the user's own ticks count. Click would miss those of a screen reader.
            void Take()
            {
                if (box.IsChecked is { } ticked && ticked != shown)
                    hold?.Invoke(item.Name, ticked);
            }
            box.Checked += (_, _) => Take();
            box.Unchecked += (_, _) => Take();
            var row = new Border { Child = box, Margin = new Thickness(28 * level, 0, 0, 0), Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent) };   // it shows the tooltip, which a disabled control does not
            panel.Children.Add(row);
            show += listed =>
            {
                var with = tree.GrantedWith(item.Name, listed);
                var granted = with.Count > 0 || listed.Contains(item.Name);
                box.IsChecked = shown = granted;
                box.IsEnabled = hold is not null && with.Count == 0;
                label.Foreground = granted || hold is not null ? Primary : Tertiary;   // of its own, so that it is not grey where the box is disabled
                ToolTipService.SetToolTip(row, with.Count > 0 ? string.Format(System.Globalization.CultureInfo.CurrentCulture, Strings.GrantedWith, string.Join(", ", with)) : null);
            };
            foreach (var child in item.Children)
                Add(child, level + 1);
        }
    }

    /// <summary>Whether it is the nodes on which a role grants its permissions, which the user edits as a tree of nodes.</summary>
    public static bool AreRoleNodes(PropertyInfo property) => property.Name == Core.Nodes.Name;

    /// <summary>
    /// The nodes on which a role grants its permissions, for the user to edit: a tree of check boxes, and a box in which the user finds a node to
    /// tick. The tree has a height of its own, because it can have any number of rows, and only those near what is in view have controls.
    /// </summary>
    private static FrameworkElement OfRoleNodes(RoleNodeTree tree, PropertyInfo property, EditorContext context)
    {
        var rows = new ItemsRepeater { ItemsSource = tree.Rows, ItemTemplate = new RoleNodeRows(tree), Layout = new StackLayout(), Margin = new Thickness(0, 0, 14, 0) };   // next to the scroll bar
        var scroll = new ScrollViewer { Content = rows, MaxHeight = 360 };
        var find = Picker(property, context, null, Strings.AddNode, found =>
        {
            if (tree.Add(found.Id) is { } at)
                scroll.DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
                {
                    if (at >= tree.Rows.Count)
                        return;
                    var row = rows.GetOrCreateElement(at);
                    row.UpdateLayout();   // before it, a row that has just been made has no place to scroll to
                    row.StartBringIntoView();
                });
            return "";
        });
        return new StackPanel { Spacing = 4, Children = { scroll, find } };
    }

    /// <summary>A box in which the user finds a node that the reference can refer to.</summary>
    /// <param name="chosen">Takes the node that the user chose, and gives the text that the box then shows.</param>
    private static AutoSuggestBox Picker(PropertyInfo property, EditorContext context, string? text, string placeholder, Func<Found, string> chosen)
    {
        var box = new AutoSuggestBox { Text = text ?? "", PlaceholderText = placeholder, QueryIcon = new SymbolIcon(Symbol.Find), UpdateTextOnSelect = false };
        void Suggest(AutoSuggestBox sender)
        {
            var found = context.Targets(property, sender.Text);
            sender.ItemsSource = found.Count > 0 ? found : new[] { Strings.NoTargetFound };
        }
        box.TextChanged += (sender, args) =>
        {
            if (args.Reason == AutoSuggestionBoxTextChangeReason.UserInput)
                Suggest(sender);
        };
        box.GotFocus += (sender, _) =>
        {
            var self = (AutoSuggestBox)sender;
            Suggest(self);
            self.IsSuggestionListOpen = true;
        };
        box.QuerySubmitted += (sender, args) =>
        {
            if ((args.ChosenSuggestion as Found ?? context.Targets(property, args.QueryText).FirstOrDefault()) is { } found)
                sender.Text = chosen(found);
        };
        return box;
    }

    // ---- values ----

    /// <summary>The controls of a value of a property, which can be a file. A value inside another one cannot (Files' B2).</summary>
    /// <param name="inElement">Whether it is the value of an element, next to its key or its node, so that there is less room for it.</param>
    private static FrameworkElement Of(Editor editor, EditorContext context, bool inElement) => editor is FileEditor file ? OfFile(file, context, inElement) : Of(editor);

    /// <summary>The controls of one value.</summary>
    public static FrameworkElement Of(Editor editor) => editor switch
    {
        TextEditor text => OfText(text),
        BoolEditor flag => OfBool(flag),
        EnumEditor members => OfChoices(members.Members, members.Nullable, () => members.Selected, json => members.Selected = json),
        ChoiceEditor choices => OfChoices(choices.Choices, choices.Nullable, () => choices.Selected, json => choices.Selected = json),
        SecretEditor secret => OfSecret(secret),
        RecordEditor record => OfRecord(record),
        ArrayEditor array => OfArray(array),
        NullableEditor maybe => OfNullable(maybe),
        _ => new TextBlock(),
    };

    private static FrameworkElement OfText(TextEditor editor)
    {
        var box = new TextBox
        {
            Text = editor.Text, PlaceholderText = editor.Format ?? "", AcceptsReturn = editor.IsLong, TextWrapping = editor.IsLong ? TextWrapping.Wrap : TextWrapping.NoWrap,
        };
        // A text box keeps a line break as \r, so what it shows untouched stands for the original, and its line breaks are \n.
        var shown = box.Text;
        box.TextChanged += (_, _) => editor.Text = box.Text == shown ? editor.Original : box.Text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
        var error = new TextBlock { Foreground = Critical, TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed };
        editor.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName != nameof(Editor.Error))
                return;
            error.Text = editor.Error ?? "";
            error.Visibility = editor.Error is null ? Visibility.Collapsed : Visibility.Visible;
        };
        return new StackPanel { Spacing = 2, Children = { box, error } };
    }

    private static FrameworkElement OfBool(BoolEditor editor)
    {
        var box = new CheckBox { IsThreeState = editor.Nullable, IsChecked = editor.Value, MinWidth = 0 };
        void Take() => editor.Value = box.IsChecked;
        box.Checked += (_, _) => Take();
        box.Unchecked += (_, _) => Take();
        box.Indeterminate += (_, _) => Take();
        return box;
    }

    private static FrameworkElement OfChoices(IReadOnlyList<Choice> choices, bool nullable, Func<string?> selected, Action<string?> select)
    {
        List<Choice> items = [.. nullable ? [NothingChosen] : Array.Empty<Choice>(), .. choices];
        var box = new ComboBox { ItemsSource = items, MinWidth = 200 };
        box.SelectedItem = items.FirstOrDefault(c => c.Json == (selected() ?? ""));
        box.SelectionChanged += (_, _) =>
        {
            if (box.SelectedItem is Choice choice)
                select(choice.Json.Length == 0 ? null : choice.Json);
        };
        return box;
    }

    private static FrameworkElement OfSecret(SecretEditor editor)
    {
        var box = new PasswordBox { PlaceholderText = editor.IsSet ? Strings.SecretIsSet : "" };   // empty also for an argument, which is not set anywhere
        box.PasswordChanged += (_, _) => editor.Text = box.Password;
        if (!editor.Nullable || !editor.IsSet)
            return box;
        var clear = new CheckBox { Content = Strings.ClearSecret };
        clear.Checked += (_, _) =>
        {
            editor.Cleared = true;
            box.Password = "";
            box.IsEnabled = false;
        };
        clear.Unchecked += (_, _) =>
        {
            editor.Cleared = false;
            box.IsEnabled = true;
        };
        return new StackPanel { Spacing = 2, Children = { box, clear } };
    }

    /// <summary>The file, a button to choose another one, and a button that cancels its upload, dismisses its failure, or clears it.</summary>
    private static FrameworkElement OfFile(FileEditor editor, EditorContext context, bool inElement)
    {
        var limits = Files.LimitsOf(editor.Property) ?? "";
        var name = new TextBlock { Margin = InLine, TextWrapping = TextWrapping.Wrap };
        void Choose() => context.ChooseFile(editor);
        var choose = inElement ? IconButton("\uE8E5", Strings.ChooseFile, Choose) : new Button { Content = Strings.ChooseFile, Margin = new Thickness(4, 0, 0, 0) }.Clicked(Choose);
        ToolTipService.SetToolTip(choose, inElement ? $"{Strings.ChooseFile}: {limits}" : limits);
        var clear = IconButton("\uE711", Strings.Clear, () =>
        {
            if (editor.Uploading is not null || editor.Failure is not null)
                editor.Dismiss();
            else
                editor.Clear();
        });
        var row = new Grid { MinHeight = 32 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(choose, 1);
        Grid.SetColumn(clear, 2);
        row.Children.Add(name);
        row.Children.Add(choose);
        row.Children.Add(clear);
        var progress = new ProgressBar { Maximum = 1 };
        var failure = new TextBlock { Foreground = Critical, TextWrapping = TextWrapping.Wrap };
        void Show()
        {
            var (uploading, file) = (editor.Uploading, editor.File);
            name.Text = uploading is not null ? string.Format(System.Globalization.CultureInfo.CurrentCulture, Strings.UploadingFile, uploading) : file is not null ? Files.TextOf(file) : limits;
            name.Foreground = uploading is null && file is null ? Secondary : Primary;
            progress.Value = editor.Progress;
            progress.Visibility = uploading is null ? Visibility.Collapsed : Visibility.Visible;
            failure.Text = editor.Failure ?? "";
            failure.Visibility = editor.Failure is null ? Visibility.Collapsed : Visibility.Visible;
            var tip = uploading is not null ? Strings.Cancel : editor.Failure is not null ? Strings.Dismiss : Strings.Clear;
            ToolTipService.SetToolTip(clear, tip);
            AutomationName(clear, tip);
            clear.Visibility = uploading is not null || editor.Failure is not null || (editor.Nullable && file is not null) ? Visibility.Visible : Visibility.Collapsed;
        }
        Show();
        editor.PropertyChanged += (_, _) => Show();
        return new StackPanel { Spacing = 2, Children = { row, progress, failure } };
    }

    private static FrameworkElement OfRecord(RecordEditor editor)
    {
        var grid = new Grid { ColumnSpacing = 12, RowSpacing = 6 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto, MaxWidth = 200 });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        foreach (var member in editor.Members)
        {
            var name = new TextBlock { Text = member.DisplayName, Foreground = Secondary, Margin = InLine, TextWrapping = TextWrapping.Wrap };
            var value = Of(member.Editor);
            Grid.SetRow(name, grid.RowDefinitions.Count);
            Grid.SetRow(value, grid.RowDefinitions.Count);
            Grid.SetColumn(value, 1);
            grid.Children.Add(name);
            grid.Children.Add(value);
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        }
        return new Border { BorderBrush = Divider, BorderThickness = new Thickness(2, 0, 0, 0), Padding = new Thickness(10, 0, 0, 0), Child = grid };
    }

    private static FrameworkElement OfArray(ArrayEditor editor)
    {
        var panel = new StackPanel { Spacing = 4 };
        var items = new StackPanel { Spacing = 4 };
        void Fill()
        {
            items.Children.Clear();
            items.Visibility = editor.Elements.Count > 0 ? Visibility.Visible : Visibility.Collapsed;   // otherwise it takes space
            for (var i = 0; i < editor.Elements.Count; i++)
            {
                var at = i;
                items.Children.Add(ElementRow(Of(editor.Elements[i]),
                    at > 0 ? () => editor.Elements.Move(at, at - 1) : null,
                    at < editor.Elements.Count - 1 ? () => editor.Elements.Move(at, at + 1) : null,
                    () => editor.Elements.RemoveAt(at)));
            }
        }
        Fill();
        editor.Elements.CollectionChanged += (_, _) => Fill();
        panel.Children.Add(items);
        panel.Children.Add(new Button { Content = Strings.Add }.Clicked(() => editor.Add()));
        return new Border { BorderBrush = Divider, BorderThickness = new Thickness(2, 0, 0, 0), Padding = new Thickness(10, 0, 0, 0), Child = panel };
    }

    private static FrameworkElement OfNullable(NullableEditor editor)
    {
        var set = new CheckBox { Content = Strings.HasValue, IsChecked = !editor.IsNothing };
        var inner = new ContentControl { HorizontalContentAlignment = HorizontalAlignment.Stretch, IsTabStop = false };
        void Show() => inner.Content = editor.Inner is { } value ? Of(value) : null;
        Show();
        set.Checked += (_, _) => editor.IsNothing = false;
        set.Unchecked += (_, _) => editor.IsNothing = true;
        editor.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(NullableEditor.Inner))
                Show();
        };
        return new StackPanel { Spacing = 4, Children = { set, inner } };
    }

    // ---- parts ----

    /// <summary>An element of a list, with buttons that move it up and down and remove it. Null: that button is not there or is disabled.</summary>
    private static FrameworkElement ElementRow(FrameworkElement element, Action? up, Action? down, Action remove)
    {
        var grid = new Grid { ColumnSpacing = 4 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.Children.Add(element);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Top };
        if (up is not null || down is not null)
        {
            buttons.Children.Add(IconButton("\uE70E", Strings.MoveUp, up));
            buttons.Children.Add(IconButton("\uE70D", Strings.MoveDown, down));
        }
        buttons.Children.Add(IconButton("\uE711", Strings.Remove, remove));
        Grid.SetColumn(buttons, 1);
        grid.Children.Add(buttons);
        return grid;
    }

    private static Button IconButton(string glyph, string tip, Action? click)
    {
        var button = new Button
        {
            Content = new FontIcon { Glyph = glyph, FontSize = 12 }, Width = 32, Height = 32, Padding = new Thickness(0),
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent), BorderThickness = new Thickness(0), IsEnabled = click is not null,
        };
        ToolTipService.SetToolTip(button, tip);
        AutomationName(button, tip);
        return click is null ? button : button.Clicked(click);
    }

    private static void AutomationName(DependencyObject element, string name) => Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(element, name);

    private static Button Clicked(this Button button, Action click)
    {
        button.Click += (_, _) => click();
        return button;
    }
}
