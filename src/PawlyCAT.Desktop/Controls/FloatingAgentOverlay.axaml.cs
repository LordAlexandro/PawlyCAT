using System.ComponentModel;
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Data.Converters;
using Avalonia.Input;
using Avalonia.Threading;
using PawlyCAT.Desktop.ViewModels;
using PawlyCAT.Desktop.Views;

namespace PawlyCAT.Desktop.Controls;

internal sealed class BoolToOpacityConverter : IValueConverter
{
    public static readonly BoolToOpacityConverter Instance = new();

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
        => value is true ? 1.0 : 0.35;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => throw new NotSupportedException();
}

public partial class FloatingAgentOverlay : UserControl
{
    private enum MascotSpriteState
    {
        Idle,
        Hover,
        Working,
        Unavailable
    }

    private const double EdgeMargin = 14;
    private const double DefaultBottomRightMargin = 22;
    private const double DragThresholdPx = 5;
    private const double PopupGap = 10;
    private static readonly TimeSpan IdlePauseDuration = TimeSpan.FromMilliseconds(4800);

    private readonly DispatcherTimer _spriteTimer;
    private ProjectWorkspaceViewModel? _boundWorkspace;
    private TopLevel? _subscribedTopLevel;
    private FloatingAgentChatWindow? _chatWindow;
    private bool _isClosingChatWindowInternally;
    private MascotSpriteState _currentSpriteState = MascotSpriteState.Idle;
    private int _spriteFrameIndex;
    private int _activePixelScale = 2;
    private double _activeRenderScaling = 1.0;
    private double _mascotSizeDip = 108;
    private bool _isIdleBlinking;
    private bool _isAttached;
    private bool _hasCustomPosition;
    private bool _isPointerDown;
    private bool _hasDragged;
    private bool _isPointerHover;
    private Point _dragStartPointer;
    private Point _dragStartMascotPos;

    public FloatingAgentOverlay()
    {
        InitializeComponent();

        _spriteTimer = new DispatcherTimer();
        _spriteTimer.Tick += OnSpriteTimerTick;

        AttachedToVisualTree += OnAttachedToVisualTree;
        DetachedFromVisualTree += OnDetachedFromVisualTree;
        DataContextChanged += OnDataContextChanged;
        OverlayCanvas.SizeChanged += OnCanvasSizeChanged;
        SuggestionBubble.SizeChanged += (_, _) => UpdatePopupPositions();

        MascotButton.PointerEntered += OnMascotPointerEntered;
        MascotButton.PointerExited += OnMascotPointerExited;
        MascotButton.PointerPressed += OnMascotPointerPressed;
        MascotButton.PointerMoved += OnMascotPointerMoved;
        MascotButton.PointerReleased += OnMascotPointerReleased;
        MascotButton.PointerCaptureLost += OnMascotPointerCaptureLost;
    }

    private void OnAttachedToVisualTree(object? sender, VisualTreeAttachmentEventArgs e)
    {
        _isAttached = true;
        AttachTopLevelScalingSubscription();
        UpdateMascotMetricsForDpi();
        UpdateMascotVisualState(forceRestart: true);
        Dispatcher.UIThread.Post(() =>
        {
            EnsureMascotPosition();
            UpdatePopupPositions();
            SyncChatWindowState();
        }, DispatcherPriority.Loaded);
    }

    private void OnDetachedFromVisualTree(object? sender, VisualTreeAttachmentEventArgs e)
    {
        _isAttached = false;
        _spriteTimer.Stop();
        CloseChatWindowInternal();
        if (_boundWorkspace is { IsAgentChatOpen: true })
        {
            _boundWorkspace.IsAgentChatOpen = false;
        }
        DetachTopLevelScalingSubscription();
    }

    private void AttachTopLevelScalingSubscription()
    {
        var topLevel = TopLevel.GetTopLevel(this);
        if (ReferenceEquals(topLevel, _subscribedTopLevel))
            return;

        DetachTopLevelScalingSubscription();
        _subscribedTopLevel = topLevel;
        if (_subscribedTopLevel is not null)
        {
            _subscribedTopLevel.ScalingChanged += OnTopLevelScalingChanged;
        }
    }

    private void DetachTopLevelScalingSubscription()
    {
        if (_subscribedTopLevel is null)
            return;

        _subscribedTopLevel.ScalingChanged -= OnTopLevelScalingChanged;
        _subscribedTopLevel = null;
    }

    private void OnTopLevelScalingChanged(object? sender, EventArgs e)
    {
        UpdateMascotMetricsForDpi();
        ApplyCurrentSpriteFrame();
        EnsureMascotPosition();
        UpdatePopupPositions();
    }

    private void UpdateMascotMetricsForDpi()
    {
        var scaling = TopLevel.GetTopLevel(this)?.RenderScaling ?? 1.0;
        if (scaling <= 0)
            scaling = 1.0;

        var pixelScale = Math.Clamp((int)Math.Floor(scaling * 2.0 + 0.35), 2, 8);
        var spritePhys = 48 * pixelScale;
        var minButtonPhys = (int)Math.Round(108.0 * scaling);
        var buttonPhys = Math.Max(minButtonPhys, spritePhys + (int)Math.Round(12.0 * scaling));
        if ((buttonPhys & 1) != 0)
            buttonPhys++;

        _activeRenderScaling = scaling;
        _activePixelScale = pixelScale;
        _mascotSizeDip = buttonPhys / scaling;

        MascotSpriteImage.Width = spritePhys / scaling;
        MascotSpriteImage.Height = spritePhys / scaling;
        MascotButton.Width = _mascotSizeDip;
        MascotButton.Height = _mascotSizeDip;
    }

    private void OnDataContextChanged(object? sender, EventArgs e)
    {
        if (_boundWorkspace is not null)
        {
            _boundWorkspace.PropertyChanged -= OnWorkspacePropertyChanged;
            _boundWorkspace.AgentSuggestion.PropertyChanged -= OnSuggestionPropertyChanged;
            _boundWorkspace = null;
        }

        CloseChatWindowInternal();

        if (DataContext is ProjectWorkspaceViewModel vm)
        {
            _boundWorkspace = vm;
            _boundWorkspace.PropertyChanged += OnWorkspacePropertyChanged;
            _boundWorkspace.AgentSuggestion.PropertyChanged += OnSuggestionPropertyChanged;
        }

        UpdateMascotMetricsForDpi();
        UpdateMascotVisualState(forceRestart: true);
        Dispatcher.UIThread.Post(() =>
        {
            EnsureMascotPosition();
            UpdatePopupPositions();
            SyncChatWindowState();
        }, DispatcherPriority.Loaded);
    }

    private void OnWorkspacePropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(ProjectWorkspaceViewModel.IsFloatingAgentWorking)
            or nameof(ProjectWorkspaceViewModel.IsFloatingAgentUnavailable))
        {
            UpdateMascotVisualState();
        }
        else if (e.PropertyName is nameof(ProjectWorkspaceViewModel.IsAgentChatOpen))
        {
            Dispatcher.UIThread.Post(SyncChatWindowState, DispatcherPriority.Normal);
        }
    }

    private void OnSuggestionPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(FloatingAgentSuggestionViewModel.ShowBubbleOverlay)
            or nameof(FloatingAgentSuggestionViewModel.IsLoadingSuggestion)
            or nameof(FloatingAgentSuggestionViewModel.ShowSuggestionContent)
            or nameof(FloatingAgentSuggestionViewModel.ShowErrorContent))
        {
            Dispatcher.UIThread.Post(UpdatePopupPositions, DispatcherPriority.Render);
        }
    }

    private void OnCanvasSizeChanged(object? sender, SizeChangedEventArgs e)
    {
        UpdateMascotMetricsForDpi();
        EnsureMascotPosition();
        UpdatePopupPositions();
    }

    private void OnMascotPointerEntered(object? sender, PointerEventArgs e)
    {
        _isPointerHover = true;
        UpdateMascotVisualState();
    }

    private void OnMascotPointerExited(object? sender, PointerEventArgs e)
    {
        _isPointerHover = false;
        UpdateMascotVisualState();
    }

    private void OnMascotPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(MascotButton).Properties.IsLeftButtonPressed)
            return;

        e.Handled = true;
        _isPointerDown = true;
        _hasDragged = false;
        _dragStartPointer = e.GetPosition(OverlayCanvas);
        var currentLeft = Canvas.GetLeft(MascotButton);
        var currentTop = Canvas.GetTop(MascotButton);
        if (double.IsNaN(currentLeft) || double.IsNaN(currentTop))
        {
            EnsureMascotPosition();
            currentLeft = Canvas.GetLeft(MascotButton);
            currentTop = Canvas.GetTop(MascotButton);
        }

        _dragStartMascotPos = new Point(currentLeft, currentTop);
        e.Pointer.Capture(MascotButton);
    }

    private void OnMascotPointerMoved(object? sender, PointerEventArgs e)
    {
        if (!_isPointerDown)
            return;

        var currentPointer = e.GetPosition(OverlayCanvas);
        var dx = currentPointer.X - _dragStartPointer.X;
        var dy = currentPointer.Y - _dragStartPointer.Y;

        if (!_hasDragged && Math.Abs(dx) <= DragThresholdPx && Math.Abs(dy) <= DragThresholdPx)
            return;

        _hasDragged = true;
        _hasCustomPosition = true;
        MascotButton.Cursor = new Cursor(StandardCursorType.SizeAll);

        var (clampedX, clampedY) = ClampMascotPosition(_dragStartMascotPos.X + dx, _dragStartMascotPos.Y + dy);
        Canvas.SetLeft(MascotButton, clampedX);
        Canvas.SetTop(MascotButton, clampedY);
        UpdatePopupPositions();
    }

    private void OnMascotPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (!_isPointerDown)
            return;

        var wasDragged = _hasDragged;
        ResetDragState(e.Pointer);

        if (!wasDragged && _boundWorkspace is not null)
        {
            _boundWorkspace.ToggleAgentChatCommand.Execute(null);
        }
    }

    private void OnMascotPointerCaptureLost(object? sender, PointerCaptureLostEventArgs e)
    {
        ResetDragState(null);
    }

    private void ResetDragState(IPointer? pointer)
    {
        _isPointerDown = false;
        _hasDragged = false;
        MascotButton.Cursor = new Cursor(StandardCursorType.Hand);
        if (pointer is not null && ReferenceEquals(pointer.Captured, MascotButton))
        {
            pointer.Capture(null);
        }
    }

    private void UpdateMascotVisualState(bool forceRestart = false)
    {
        var nextState = _boundWorkspace?.IsFloatingAgentWorking == true
            ? MascotSpriteState.Working
            : _boundWorkspace?.IsFloatingAgentUnavailable == true
                ? MascotSpriteState.Unavailable
                : _isPointerHover
                    ? MascotSpriteState.Hover
                    : MascotSpriteState.Idle;

        MascotButton.Classes.Set("pawly-mascot-idle", nextState == MascotSpriteState.Idle);
        MascotButton.Classes.Set("pawly-mascot-hover", nextState == MascotSpriteState.Hover);
        MascotButton.Classes.Set("pawly-mascot-working", nextState == MascotSpriteState.Working);
        MascotButton.Classes.Set("pawly-mascot-unavailable", nextState == MascotSpriteState.Unavailable);

        if (!forceRestart && nextState == _currentSpriteState && (_spriteTimer.IsEnabled || nextState is MascotSpriteState.Unavailable or MascotSpriteState.Hover))
            return;

        _currentSpriteState = nextState;
        _spriteFrameIndex = 0;
        _isIdleBlinking = false;
        ApplyCurrentSpriteFrame();
    }

    private void OnSpriteTimerTick(object? sender, EventArgs e)
    {
        if (!_isAttached)
        {
            _spriteTimer.Stop();
            return;
        }

        var sprites = AgentSpriteBank.GetForPixelScale(_activePixelScale);
        switch (_currentSpriteState)
        {
            case MascotSpriteState.Idle:
                if (!_isIdleBlinking)
                {
                    _isIdleBlinking = true;
                    _spriteFrameIndex = 0;
                }
                else
                {
                    _spriteFrameIndex++;
                    if (_spriteFrameIndex >= sprites.Blinking.Frames.Count)
                    {
                        _isIdleBlinking = false;
                        _spriteFrameIndex = 0;
                    }
                }
                break;

            case MascotSpriteState.Hover:
                if (_spriteFrameIndex < sprites.Happy.Frames.Count - 1)
                {
                    _spriteFrameIndex++;
                }
                else
                {
                    _spriteTimer.Stop();
                    return;
                }
                break;

            case MascotSpriteState.Working:
                _spriteFrameIndex = (_spriteFrameIndex + 1) % sprites.Thinking.Frames.Count;
                break;

            case MascotSpriteState.Unavailable:
                _spriteTimer.Stop();
                return;
        }

        ApplyCurrentSpriteFrame();
    }

    private void ApplyCurrentSpriteFrame()
    {
        var sprites = AgentSpriteBank.GetForPixelScale(_activePixelScale);
        switch (_currentSpriteState)
        {
            case MascotSpriteState.Unavailable:
                _spriteTimer.Stop();
                MascotSpriteImage.Source = sprites.Unavailable.Frames[0].Bitmap;
                return;

            case MascotSpriteState.Working:
            {
                var frame = sprites.Thinking.Frames[_spriteFrameIndex % sprites.Thinking.Frames.Count];
                MascotSpriteImage.Source = frame.Bitmap;
                if (_isAttached)
                {
                    _spriteTimer.Interval = frame.Delay;
                    if (!_spriteTimer.IsEnabled) _spriteTimer.Start();
                }
                return;
            }

            case MascotSpriteState.Hover:
            {
                var lastIdx = sprites.Happy.Frames.Count - 1;
                var clampedIdx = Math.Clamp(_spriteFrameIndex, 0, lastIdx);
                var frame = sprites.Happy.Frames[clampedIdx];
                MascotSpriteImage.Source = frame.Bitmap;
                if (_isAttached && clampedIdx < lastIdx)
                {
                    _spriteTimer.Interval = frame.Delay;
                    if (!_spriteTimer.IsEnabled) _spriteTimer.Start();
                }
                else
                {
                    _spriteTimer.Stop();
                }
                return;
            }

            case MascotSpriteState.Idle:
            default:
            {
                if (_isIdleBlinking)
                {
                    var frame = sprites.Blinking.Frames[_spriteFrameIndex % sprites.Blinking.Frames.Count];
                    MascotSpriteImage.Source = frame.Bitmap;
                    if (_isAttached)
                    {
                        _spriteTimer.Interval = frame.Delay;
                        if (!_spriteTimer.IsEnabled) _spriteTimer.Start();
                    }
                }
                else
                {
                    MascotSpriteImage.Source = sprites.Idle.Frames[0].Bitmap;
                    if (_isAttached)
                    {
                        _spriteTimer.Interval = IdlePauseDuration;
                        if (!_spriteTimer.IsEnabled) _spriteTimer.Start();
                    }
                }
                return;
            }
        }
    }

    private void EnsureMascotPosition()
    {
        var canvasW = OverlayCanvas.Bounds.Width;
        var canvasH = OverlayCanvas.Bounds.Height;
        if (canvasW <= 0 || canvasH <= 0)
            return;

        if (!_hasCustomPosition)
        {
            var (x, y) = ClampMascotPosition(
                canvasW - _mascotSizeDip - DefaultBottomRightMargin,
                canvasH - _mascotSizeDip - DefaultBottomRightMargin);
            Canvas.SetLeft(MascotButton, x);
            Canvas.SetTop(MascotButton, y);
            return;
        }

        var left = Canvas.GetLeft(MascotButton);
        var top = Canvas.GetTop(MascotButton);
        if (double.IsNaN(left) || double.IsNaN(top))
        {
            left = canvasW - _mascotSizeDip - DefaultBottomRightMargin;
            top = canvasH - _mascotSizeDip - DefaultBottomRightMargin;
        }

        var (clampedX, clampedY) = ClampMascotPosition(left, top);
        Canvas.SetLeft(MascotButton, clampedX);
        Canvas.SetTop(MascotButton, clampedY);
    }

    private (double X, double Y) ClampMascotPosition(double x, double y)
    {
        var canvasW = OverlayCanvas.Bounds.Width;
        var canvasH = OverlayCanvas.Bounds.Height;
        if (canvasW <= 0 || canvasH <= 0)
            return (x, y);

        var maxX = Math.Max(EdgeMargin, canvasW - _mascotSizeDip - EdgeMargin);
        var maxY = Math.Max(EdgeMargin, canvasH - _mascotSizeDip - EdgeMargin);
        var clampedX = Math.Clamp(x, EdgeMargin, maxX);
        var clampedY = Math.Clamp(y, EdgeMargin, maxY);

        var snappedX = Math.Round(clampedX * _activeRenderScaling) / _activeRenderScaling;
        var snappedY = Math.Round(clampedY * _activeRenderScaling) / _activeRenderScaling;
        return (Math.Clamp(snappedX, EdgeMargin, maxX), Math.Clamp(snappedY, EdgeMargin, maxY));
    }

    private void SyncChatWindowState()
    {
        if (!_isAttached || _boundWorkspace is not { IsAgentChatOpen: true } workspace)
        {
            CloseChatWindowInternal();
            return;
        }

        var owner = TopLevel.GetTopLevel(this) as Window;
        if (_chatWindow is not null)
        {
            _chatWindow.DataContext = workspace;
            if (!_chatWindow.IsVisible)
            {
                if (owner is not null)
                    _chatWindow.Show(owner);
                else
                    _chatWindow.Show();
            }

            _chatWindow.Activate();
            return;
        }

        var window = new FloatingAgentChatWindow
        {
            DataContext = workspace
        };
        window.Closed += OnChatWindowClosed;

        PixelPoint? anchorScreenPos = null;
        try
        {
            EnsureMascotPosition();
            if (MascotButton.Bounds.Width > 0 || OverlayCanvas.Bounds.Width > 0)
            {
                anchorScreenPos = MascotButton.PointToScreen(new Point(0, 0));
            }
        }
        catch
        {
            anchorScreenPos = null;
        }

        var anchorSizePx = _mascotSizeDip * _activeRenderScaling;
        window.ApplyInitialPlacement(anchorScreenPos, anchorSizePx, owner);
        _chatWindow = window;

        if (owner is not null)
            window.Show(owner);
        else
            window.Show();
    }

    private void CloseChatWindowInternal()
    {
        var window = _chatWindow;
        if (window is null)
            return;

        _chatWindow = null;
        window.Closed -= OnChatWindowClosed;
        _isClosingChatWindowInternally = true;
        try
        {
            window.Close();
        }
        finally
        {
            _isClosingChatWindowInternally = false;
        }
    }

    private void OnChatWindowClosed(object? sender, EventArgs e)
    {
        if (sender is FloatingAgentChatWindow window)
        {
            window.Closed -= OnChatWindowClosed;
        }

        _chatWindow = null;
        if (!_isClosingChatWindowInternally && _boundWorkspace is { IsAgentChatOpen: true })
        {
            _boundWorkspace.IsAgentChatOpen = false;
        }
    }

    private void UpdatePopupPositions()
    {
        var canvasW = OverlayCanvas.Bounds.Width;
        var canvasH = OverlayCanvas.Bounds.Height;
        if (canvasW <= 0 || canvasH <= 0)
            return;

        EnsureMascotPosition();
        var mx = Canvas.GetLeft(MascotButton);
        var my = Canvas.GetTop(MascotButton);

        if (SuggestionBubble.IsVisible)
        {
            var bubbleW = SuggestionBubble.Bounds.Width > 0 ? SuggestionBubble.Bounds.Width : SuggestionBubble.Width;
            var bubbleH = SuggestionBubble.Bounds.Height > 0 ? SuggestionBubble.Bounds.Height : 210;

            var bubbleX = mx - bubbleW - PopupGap;
            if (bubbleX < EdgeMargin)
                bubbleX = mx + _mascotSizeDip + PopupGap;
            bubbleX = Math.Clamp(bubbleX, EdgeMargin, Math.Max(EdgeMargin, canvasW - bubbleW - EdgeMargin));

            var bubbleY = my + _mascotSizeDip - bubbleH;
            if (bubbleY < EdgeMargin)
                bubbleY = my;
            bubbleY = Math.Clamp(bubbleY, EdgeMargin, Math.Max(EdgeMargin, canvasH - bubbleH - EdgeMargin));

            Canvas.SetLeft(SuggestionBubble, bubbleX);
            Canvas.SetTop(SuggestionBubble, bubbleY);
        }
    }
}
