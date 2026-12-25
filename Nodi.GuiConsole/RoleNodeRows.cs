using System.ComponentModel;
using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Media;

namespace Nodi.GuiConsole;

/// <summary>Makes the controls of the rows of a <see cref="RoleNodeTree"/> that are near what is in view, and uses those of the others again.</summary>
internal sealed partial class RoleNodeRows(RoleNodeTree tree) : IElementFactory
{
    private readonly Stack<RowView> _unused = [];

    public UIElement GetElement(ElementFactoryGetArgs args)
    {
        var view = _unused.TryPop(out var unused) ? unused : new RowView(tree);
        view.Show((RoleNodeRow)args.Data);
        return view;
    }

    public void RecycleElement(ElementFactoryRecycleArgs args)
    {
        var view = (RowView)args.Element;
        view.Show(null);
        _unused.Push(view);
    }

    /// <summary>
    /// A button that expands the node, and its check box. The user ticks what the role lists. What is granted with a node above is ticked too, and
    /// cannot be cleared on its own. The box is neither ticked nor clear if the role grants its permissions only on nodes below.
    /// </summary>
    private sealed partial class RowView : Grid
    {
        private readonly RoleNodeTree _tree;
        private readonly FontIcon _chevron = new() { FontSize = 10 }, _glyph = new() { FontSize = 14, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 3, 0, 0) };
        private readonly Button _expander;
        private readonly TextBlock _label = new() { TextWrapping = TextWrapping.Wrap };
        private readonly Run _name = new(), _note = new();
        private readonly CheckBox _box;
        private RoleNodeRow? _row;
        private bool? _shown = false;   // what the tree has ticked, so that only the user's own ticks count. Click would miss those of a screen reader.

        public RowView(RoleNodeTree tree)
        {
            _tree = tree;
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent);   // it shows the tooltip, which a disabled control does not
            ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(28) });
            ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            _expander = new Button
            {
                Content = _chevron, Width = 24, Height = 24, Padding = new Thickness(0), Margin = new Thickness(0, 4, 0, 0), VerticalAlignment = VerticalAlignment.Top,
                HorizontalAlignment = HorizontalAlignment.Left, Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent), BorderThickness = new Thickness(0),
            };
            _expander.Click += (_, _) =>
            {
                if (_row is { } row)
                    _tree.Toggle(row.Id);
            };
            _note.Foreground = EditorViews.Tertiary;
            _label.Inlines.Add(_name);
            _label.Inlines.Add(_note);
            _glyph.Foreground = EditorViews.Secondary;
            var content = new Grid { ColumnSpacing = 8 };
            content.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            content.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            SetColumn(_label, 1);
            content.Children.Add(_glyph);
            content.Children.Add(_label);
            _box = new CheckBox { Content = content, MinWidth = 0, IsChecked = false };
            _box.Checked += (_, _) => Take();
            _box.Unchecked += (_, _) => Take();
            SetColumn(_box, 1);
            Children.Add(_expander);
            Children.Add(_box);
        }

        /// <param name="row">Null: none, until it is used again.</param>
        public void Show(RoleNodeRow? row)
        {
            if (_row is not null)
                _row.PropertyChanged -= OnChanged;
            _row = row;
            if (row is null)
                return;
            row.PropertyChanged += OnChanged;
            ShowState(row);
        }

        private void OnChanged(object? sender, PropertyChangedEventArgs e) => ShowState(_row!);

        private void ShowState(RoleNodeRow row)
        {
            var state = row.State;
            Margin = new Thickness(24 * state.Level, 0, 0, 0);
            _expander.Visibility = state.HasChildren ? Visibility.Visible : Visibility.Collapsed;
            _chevron.Glyph = state.IsExpanded ? "\uE70D" : "\uE76C";
            AutomationProperties.SetName(_expander, string.Format(CultureInfo.CurrentCulture, state.IsExpanded ? Strings.Collapse : Strings.Expand, state.Label));
            _glyph.Glyph = row.Glyph;
            _name.Text = state.Label;
            _note.Text = state.Note is null ? "" : $"  {state.Note}";
            _box.IsEnabled = state.GrantedWith.Length == 0;
            _label.Foreground = EditorViews.Primary;   // of its own, so that it is not grey where the box is disabled
            AutomationProperties.SetName(_box, state.Label);
            AutomationProperties.SetHelpText(_box, state.Note ?? "");
            ToolTipService.SetToolTip(this, state.GrantedWith.Length > 0 ? string.Format(CultureInfo.CurrentCulture, Strings.GrantedWith, state.GrantedWith) : null);
            _shown = state.Granted;
            _box.IsChecked = state.Granted;
        }

        /// <summary>The user has ticked or cleared the box. WinUI clears a box that is neither, but the user means to tick it.</summary>
        private void Take()
        {
            if (_row is { } row && _box.IsChecked != _shown)
                _tree.Tick(row.Id, _shown != true);
        }
    }
}
