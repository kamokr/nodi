using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;

namespace Strom.GuiConsole;

/// <summary>A vertical bar that changes the width of the column to its left when it is dragged.</summary>
internal sealed partial class Splitter : Grid
{
    private double _startX, _startWidth;

    public Splitter()
    {
        Width = 5;
        Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent);   // so that the whole bar takes the pointer
        Children.Add(new Rectangle { Width = 1, HorizontalAlignment = HorizontalAlignment.Center, Fill = (Brush)Application.Current.Resources["DividerStrokeColorDefaultBrush"] });
        ProtectedCursor = InputSystemCursor.Create(InputSystemCursorShape.SizeWestEast);
        PointerPressed += OnPressed;
        PointerMoved += OnMoved;
        PointerReleased += OnReleased;
        PointerCaptureLost += (_, _) => _startWidth = 0;
    }

    /// <summary>The column whose width it changes, within its <c>MinWidth</c> and <c>MaxWidth</c>.</summary>
    public ColumnDefinition? Column { get; set; }

    private void OnPressed(object sender, PointerRoutedEventArgs e)
    {
        if (Column is null || !CapturePointer(e.Pointer))
            return;
        (_startX, _startWidth) = (e.GetCurrentPoint(null).Position.X, Column.ActualWidth);
        e.Handled = true;
    }

    private void OnMoved(object sender, PointerRoutedEventArgs e)
    {
        if (Column is null || _startWidth <= 0)
            return;
        var width = Math.Clamp(_startWidth + e.GetCurrentPoint(null).Position.X - _startX, Column.MinWidth, Column.MaxWidth);
        Column.Width = new GridLength(width);
        e.Handled = true;
    }

    private void OnReleased(object sender, PointerRoutedEventArgs e)
    {
        _startWidth = 0;
        ReleasePointerCapture(e.Pointer);
        e.Handled = true;
    }
}
