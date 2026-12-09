using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace AppProof.Helpers;

/// <summary>
/// Makes every vertical column divider in a WPF DataGrid drag smoothly 1:1 in both directions.
/// Standard WPF DataGrid locks total width to the viewport whenever any Star (*) column exists,
/// which blocks widening columns once Star columns hit MinWidth and shifts dividers backward when
/// a Star column sits to the left. Freezing Star columns to their exact current Pixel widths right
/// as dragging begins gives smooth 1:1 resizing on every divider while preserving proportional
/// initial layout and double-click auto-fit.
/// </summary>
public static class DataGridColumnResizeBehavior
{
    public static readonly DependencyProperty EnableSmoothResizeProperty =
        DependencyProperty.RegisterAttached(
            "EnableSmoothResize",
            typeof(bool),
            typeof(DataGridColumnResizeBehavior),
            new PropertyMetadata(false, OnEnableSmoothResizeChanged));

    public static bool GetEnableSmoothResize(DependencyObject obj)
        => (bool)obj.GetValue(EnableSmoothResizeProperty);

    public static void SetEnableSmoothResize(DependencyObject obj, bool value)
        => obj.SetValue(EnableSmoothResizeProperty, value);

    private static void OnEnableSmoothResizeChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not DataGrid dataGrid)
        {
            return;
        }

        if ((bool)e.NewValue)
        {
            dataGrid.AddHandler(UIElement.PreviewMouseLeftButtonDownEvent, new MouseButtonEventHandler(OnPreviewMouseLeftButtonDown), handledEventsToo: true);
            dataGrid.AddHandler(Thumb.DragStartedEvent, new DragStartedEventHandler(OnHeaderGripperDragStarted), handledEventsToo: true);
        }
        else
        {
            dataGrid.RemoveHandler(UIElement.PreviewMouseLeftButtonDownEvent, new MouseButtonEventHandler(OnPreviewMouseLeftButtonDown));
            dataGrid.RemoveHandler(Thumb.DragStartedEvent, new DragStartedEventHandler(OnHeaderGripperDragStarted));
        }
    }

    private static void OnPreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is not DataGrid dataGrid || e.ClickCount > 1)
        {
            return;
        }

        PrepareFromGripperSource(dataGrid, e.OriginalSource as DependencyObject);
    }

    private static void OnHeaderGripperDragStarted(object sender, DragStartedEventArgs e)
    {
        if (sender is not DataGrid dataGrid)
        {
            return;
        }

        PrepareFromGripperSource(dataGrid, e.OriginalSource as DependencyObject);
    }

    internal static void PrepareFromGripperSource(DataGrid dataGrid, DependencyObject? source)
    {
        var thumb = FindVisualAncestorOrSelf<Thumb>(source);
        if (thumb is null)
        {
            return;
        }

        var isRightGripper = string.Equals(thumb.Name, "PART_RightHeaderGripper", StringComparison.Ordinal);
        var isLeftGripper = string.Equals(thumb.Name, "PART_LeftHeaderGripper", StringComparison.Ordinal);
        if (!isRightGripper && !isLeftGripper)
        {
            return;
        }

        var header = FindVisualAncestorOrSelf<DataGridColumnHeader>(thumb);
        if (header?.Column is null)
        {
            return;
        }

        // Freeze every Star column in place at its exact current pixel width (0px visual jump)
        // so WPF releases its viewport-width lock and lets every divider drag freely 1:1 both ways.
        foreach (var col in dataGrid.Columns)
        {
            if (col.Visibility == Visibility.Visible && col.Width.IsStar && col.ActualWidth > 0)
            {
                col.Width = new DataGridLength(col.ActualWidth, DataGridLengthUnitType.Pixel);
            }
        }
    }

    private static T? FindVisualAncestorOrSelf<T>(DependencyObject? current) where T : DependencyObject
    {
        while (current is not null)
        {
            if (current is T typed)
            {
                return typed;
            }

            current = VisualTreeHelper.GetParent(current);
        }

        return null;
    }
}
