using System.Globalization;
using System.Windows.Input;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Data.Converters;

namespace PawlyCAT.Desktop.Controls;

/// <summary>
/// Returns true when a Dock TabStrip ScrollViewer has overflow along the requested axis
/// ("Horizontal" by default, or "Vertical") and that axis is not ScrollBarVisibility.Disabled.
/// Compares Extent against the ScrollViewer's own full Bounds (falling back to Viewport if
/// Bounds is not supplied) so showing/hiding the Left/Right scroll buttons in Auto Grid columns
/// can never trap Viewport in a hysteresis loop.
/// </summary>
public sealed class DockTabStripOverflowConverter : IMultiValueConverter
{
    private const double Epsilon = 0.5;

    public static DockTabStripOverflowConverter Instance { get; } = new();

    public object Convert(IList<object?> values, Type targetType, object? parameter, CultureInfo culture)
    {
        if (values.Count < 2 || values[0] is not Size extent || values[1] is not Size viewport)
            return false;

        if (values.Count >= 4 && values[3] is ScrollBarVisibility visibility && visibility == ScrollBarVisibility.Disabled)
            return false;

        var hasBounds = values.Count >= 3 && values[2] is Rect bounds && bounds.Width > 0 && bounds.Height > 0;
        var availableWidth = hasBounds ? ((Rect)values[2]!).Width : viewport.Width;
        var availableHeight = hasBounds ? ((Rect)values[2]!).Height : viewport.Height;

        var isVertical = string.Equals(parameter as string, "Vertical", StringComparison.OrdinalIgnoreCase);
        if (isVertical)
            return availableHeight > 0 && extent.Height > availableHeight + Epsilon;

        return availableWidth > 0 && extent.Width > availableWidth + Epsilon;
    }
}

/// <summary>
/// Returns true when a Dock TabStrip ScrollViewer can scroll further in the specified direction
/// ("Left", "Right", "Up", "Down"). Used for RepeatButton.IsEnabled so the boundary direction
/// transitions cleanly to disabled gray while staying visible.
/// </summary>
public sealed class DockTabStripCanScrollConverter : IMultiValueConverter
{
    private const double Epsilon = 0.5;

    public static DockTabStripCanScrollConverter Instance { get; } = new();

    public object Convert(IList<object?> values, Type targetType, object? parameter, CultureInfo culture)
    {
        if (values.Count < 3 ||
            values[0] is not Vector offset ||
            values[1] is not Size extent ||
            values[2] is not Size viewport)
        {
            return false;
        }

        var direction = parameter as string;
        if (string.Equals(direction, "Left", StringComparison.OrdinalIgnoreCase))
        {
            var maxX = extent.Width - viewport.Width;
            return viewport.Width > 0 && maxX > Epsilon && offset.X > Epsilon;
        }

        if (string.Equals(direction, "Right", StringComparison.OrdinalIgnoreCase))
        {
            var maxX = extent.Width - viewport.Width;
            return viewport.Width > 0 && maxX > Epsilon && offset.X < maxX - Epsilon;
        }

        if (string.Equals(direction, "Up", StringComparison.OrdinalIgnoreCase))
        {
            var maxY = extent.Height - viewport.Height;
            return viewport.Height > 0 && maxY > Epsilon && offset.Y > Epsilon;
        }

        if (string.Equals(direction, "Down", StringComparison.OrdinalIgnoreCase))
        {
            var maxY = extent.Height - viewport.Height;
            return viewport.Height > 0 && maxY > Epsilon && offset.Y < maxY - Epsilon;
        }

        return false;
    }
}

public enum DockTabStripScrollDirection
{
    Left,
    Right,
    Up,
    Down
}

/// <summary>
/// Deterministic step-scroll command for Dock TabStrip overflow buttons.
/// Scrolls by a responsive tab-sized increment clamped to [0, maxOffset].
/// </summary>
public sealed class DockTabStripScrollCommand : ICommand
{
    private const double MinStep = 72.0;
    private const double MaxStep = 160.0;
    private const double ViewportFraction = 0.45;

    public static DockTabStripScrollCommand Left { get; } = new(DockTabStripScrollDirection.Left);
    public static DockTabStripScrollCommand Right { get; } = new(DockTabStripScrollDirection.Right);
    public static DockTabStripScrollCommand Up { get; } = new(DockTabStripScrollDirection.Up);
    public static DockTabStripScrollCommand Down { get; } = new(DockTabStripScrollDirection.Down);

    public DockTabStripScrollDirection Direction { get; }

    public DockTabStripScrollCommand(DockTabStripScrollDirection direction)
    {
        Direction = direction;
    }

#pragma warning disable CS0067
    public event EventHandler? CanExecuteChanged;
#pragma warning restore CS0067

    public bool CanExecute(object? parameter) => parameter is ScrollViewer;

    public void Execute(object? parameter)
    {
        if (parameter is not ScrollViewer scrollViewer)
            return;

        switch (Direction)
        {
            case DockTabStripScrollDirection.Left:
            case DockTabStripScrollDirection.Right:
            {
                var maxX = Math.Max(0.0, scrollViewer.Extent.Width - scrollViewer.Viewport.Width);
                if (maxX <= 0.5)
                    return;

                var step = Math.Clamp(scrollViewer.Viewport.Width * ViewportFraction, MinStep, MaxStep);
                var delta = Direction == DockTabStripScrollDirection.Left ? -step : step;
                var nextX = Math.Clamp(scrollViewer.Offset.X + delta, 0.0, maxX);
                scrollViewer.Offset = new Vector(nextX, scrollViewer.Offset.Y);
                break;
            }

            case DockTabStripScrollDirection.Up:
            case DockTabStripScrollDirection.Down:
            {
                var maxY = Math.Max(0.0, scrollViewer.Extent.Height - scrollViewer.Viewport.Height);
                if (maxY <= 0.5)
                    return;

                var step = Math.Clamp(scrollViewer.Viewport.Height * ViewportFraction, MinStep, MaxStep);
                var delta = Direction == DockTabStripScrollDirection.Up ? -step : step;
                var nextY = Math.Clamp(scrollViewer.Offset.Y + delta, 0.0, maxY);
                scrollViewer.Offset = new Vector(scrollViewer.Offset.X, nextY);
                break;
            }
        }
    }
}
