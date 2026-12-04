using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace Unchudification.Views;

/// <summary>
/// Lists inside a scrolling page normally swallow the mouse wheel, so the page stops
/// scrolling whenever the pointer is over one. With ForwardAtEnd set, a list scrolls itself
/// while it can and passes the wheel on to the page once it reaches its top or bottom.
/// </summary>
public static class WheelScrolling
{
    public static readonly DependencyProperty ForwardAtEndProperty = DependencyProperty.RegisterAttached(
        "ForwardAtEnd",
        typeof(bool),
        typeof(WheelScrolling),
        new PropertyMetadata(false, OnForwardAtEndChanged));

    public static bool GetForwardAtEnd(DependencyObject element) => (bool)element.GetValue(ForwardAtEndProperty);

    public static void SetForwardAtEnd(DependencyObject element, bool value) => element.SetValue(ForwardAtEndProperty, value);

    private static void OnForwardAtEndChanged(DependencyObject element, DependencyPropertyChangedEventArgs e)
    {
        if (element is UIElement control)
        {
            control.PreviewMouseWheel -= HandlePreviewMouseWheel;
            if (e.NewValue is true)
            {
                control.PreviewMouseWheel += HandlePreviewMouseWheel;
            }
        }
    }

    private static void HandlePreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (e.Handled || sender is not DependencyObject control)
        {
            return;
        }

        var inner = FindScrollViewer(control);
        var atTop = inner is null || inner.VerticalOffset <= 0;
        var atBottom = inner is null || inner.VerticalOffset >= inner.ScrollableHeight;
        if ((e.Delta > 0 && !atTop) || (e.Delta < 0 && !atBottom))
        {
            return; // The list still has room to scroll.
        }

        e.Handled = true;
        if (VisualTreeHelper.GetParent(control) is UIElement parent)
        {
            parent.RaiseEvent(new MouseWheelEventArgs(e.MouseDevice, e.Timestamp, e.Delta)
            {
                RoutedEvent = UIElement.MouseWheelEvent,
                Source = control
            });
        }
    }

    private static ScrollViewer? FindScrollViewer(DependencyObject root)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is ScrollViewer viewer)
            {
                return viewer;
            }

            if (FindScrollViewer(child) is { } found)
            {
                return found;
            }
        }

        return null;
    }
}
