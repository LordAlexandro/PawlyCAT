using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;

namespace PawlyCAT.Desktop.Views;

/// <summary>
/// Free-floating native assistant chat window opened from the workspace mascot.
/// Moves and resizes independently across monitors, stays above its owner editor window,
/// and remembers user geometry across open/close cycles.
/// </summary>
public partial class FloatingAgentChatWindow : Window
{
    private const double DefaultWidthDip = 400;
    private const double DefaultHeightDip = 560;
    private const double EdgeGapDip = 12;

    internal static PixelPoint? LastSavedPosition { get; set; }
    internal static Size? LastSavedSize { get; set; }

    private bool _isInitialized;

    public FloatingAgentChatWindow()
    {
        InitializeComponent();
        PositionChanged += OnWindowPositionChanged;
    }

    internal void ApplyInitialPlacement(PixelPoint? anchorScreenPos, double anchorSizePx, Window? owner)
    {
        var savedSize = LastSavedSize;
        var widthDip = savedSize is { Width: > 0 } ? Math.Max(MinWidth, savedSize.Value.Width) : DefaultWidthDip;
        var heightDip = savedSize is { Height: > 0 } ? Math.Max(MinHeight, savedSize.Value.Height) : DefaultHeightDip;
        Width = widthDip;
        Height = heightDip;

        var scaling = owner?.RenderScaling ?? RenderScaling;
        if (scaling <= 0)
            scaling = 1.0;

        var widthPx = Math.Max(1, (int)Math.Round(widthDip * scaling));
        var heightPx = Math.Max(1, (int)Math.Round(heightDip * scaling));
        var gapPx = Math.Max(8, (int)Math.Round(EdgeGapDip * scaling));

        PixelPoint targetPos;
        if (LastSavedPosition is { } savedPos)
        {
            targetPos = savedPos;
        }
        else if (anchorScreenPos is { } anchor)
        {
            var anchorSpan = Math.Max(1, (int)Math.Round(anchorSizePx));
            var preferredX = anchor.X - widthPx - gapPx;
            var preferredY = anchor.Y + anchorSpan - heightPx;
            targetPos = new PixelPoint(preferredX, preferredY);

            var probeScreen = Screens.ScreenFromPoint(anchor)
                ?? (owner is not null ? Screens.ScreenFromWindow(owner) : null)
                ?? Screens.Primary;
            if (probeScreen is not null)
            {
                var work = probeScreen.WorkingArea;
                if (preferredX < work.X + gapPx)
                    preferredX = anchor.X + anchorSpan + gapPx;
                if (preferredX + widthPx > work.Right - gapPx)
                    preferredX = work.Right - widthPx - gapPx;

                if (preferredY < work.Y + gapPx)
                    preferredY = anchor.Y;
                if (preferredY + heightPx > work.Bottom - gapPx)
                    preferredY = work.Bottom - heightPx - gapPx;

                targetPos = new PixelPoint(preferredX, preferredY);
            }
        }
        else if (owner is not null)
        {
            var ownerScaling = owner.RenderScaling > 0 ? owner.RenderScaling : scaling;
            var ownerRight = owner.Position.X + (int)Math.Round(owner.Bounds.Width * ownerScaling);
            var ownerBottom = owner.Position.Y + (int)Math.Round(owner.Bounds.Height * ownerScaling);
            targetPos = new PixelPoint(ownerRight - widthPx - gapPx * 2, ownerBottom - heightPx - gapPx * 2);
        }
        else
        {
            targetPos = new PixelPoint(80, 80);
        }

        var screen = Screens.ScreenFromPoint(targetPos)
            ?? (anchorScreenPos is { } a ? Screens.ScreenFromPoint(a) : null)
            ?? (owner is not null ? Screens.ScreenFromWindow(owner) : null)
            ?? Screens.Primary;

        if (screen is not null)
        {
            var work = screen.WorkingArea;
            var minX = work.X;
            var maxX = Math.Max(minX, work.Right - widthPx);
            var minY = work.Y;
            var maxY = Math.Max(minY, work.Bottom - heightPx);
            targetPos = new PixelPoint(
                Math.Clamp(targetPos.X, minX, maxX),
                Math.Clamp(targetPos.Y, minY, maxY));
        }

        Position = targetPos;
    }

    protected override void OnOpened(EventArgs e)
    {
        base.OnOpened(e);
        _isInitialized = true;
    }

    protected override void OnClosing(WindowClosingEventArgs e)
    {
        if (_isInitialized && WindowState == WindowState.Normal)
        {
            LastSavedPosition = Position;
            if (ClientSize.Width >= MinWidth && ClientSize.Height >= MinHeight)
                LastSavedSize = ClientSize;
        }

        _isInitialized = false;
        base.OnClosing(e);
    }

    protected override void OnResized(WindowResizedEventArgs e)
    {
        base.OnResized(e);
        if (_isInitialized && WindowState == WindowState.Normal
            && e.ClientSize.Width >= MinWidth && e.ClientSize.Height >= MinHeight)
        {
            LastSavedSize = e.ClientSize;
        }
    }

    private void OnWindowPositionChanged(object? sender, PixelPointEventArgs e)
    {
        if (_isInitialized && WindowState == WindowState.Normal)
        {
            LastSavedPosition = e.Point;
        }
    }

    private void OnTitleBarPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
            return;

        if (e.Source is Visual source && source.FindAncestorOfType<Button>(true) is not null)
            return;

        e.Handled = true;
        BeginMoveDrag(e);
    }
}
