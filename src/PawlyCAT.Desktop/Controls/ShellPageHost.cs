using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Data;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using PawlyCAT.Desktop.ViewModels;

namespace PawlyCAT.Desktop.Controls;

public sealed class ShellPageHost : Panel
{
    public static readonly StyledProperty<ViewModelBase?> PageProperty =
        AvaloniaProperty.Register<ShellPageHost, ViewModelBase?>(nameof(Page));

    private readonly RestrainedPageTransition _motion = new();
    private readonly ConditionalWeakTable<ViewModelBase, Border> _views = new();
    private CancellationTokenSource? _transition;
    private Border? _current;
    private Border? _outgoing;

    public ShellPageHost()
    {
        ClipToBounds = true;
    }

    public ViewModelBase? Page
    {
        get => GetValue(PageProperty);
        set => SetValue(PageProperty, value);
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        ShowPage(Page);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        CancelEntrance();
        foreach (var view in Children)
            view.DataContext = null;
        Children.Clear();
        _views.Clear();
        _current = null;
        _outgoing = null;
        base.OnDetachedFromVisualTree(e);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == PageProperty && this.IsAttachedToVisualTree())
            ShowPage(Page);
    }

    private void ShowPage(ViewModelBase? page)
    {
        if (ReferenceEquals(_current?.DataContext, page))
            return;

        var next = page is null ? null : _views.GetValue(page, BuildPage);
        CancelEntrance();
        if (_current is { Opacity: 0 } pending && _outgoing is { } backdrop)
        {
            // Navigation changed before the incoming page reached the screen.
            HidePage(pending);
            _current = backdrop;
            _outgoing = null;
        }
        else
        {
            FinishEntrance();
        }

        var previous = _current;
        _current = next;
        if (next is null)
        {
            if (previous is not null)
                HidePage(previous);
            return;
        }

        var animate = previous is not null && !ReferenceEquals(previous, next);
        next.DataContext = page;
        // Blend the page and its background as one layer during the entrance.
        RenderOptions.SetRequiresFullOpacityHandling(next, animate ? true : null);
        next.Opacity = animate ? 0 : 1;
        next.IsVisible = true;
        next.IsHitTestVisible = true;
        next.ZIndex = 1;
        if (next.Parent is null)
            Children.Add(next);

        if (animate && previous is not null)
        {
            _outgoing = previous;
            previous.ZIndex = 0;
            previous.IsHitTestVisible = false;
            var focusManager = TopLevel.GetTopLevel(this)?.FocusManager;
            if (focusManager?.GetFocusedElement() is Visual focused && previous.IsVisualAncestorOf(focused))
                focusManager.ClearFocus();

            _transition = new CancellationTokenSource();
            AnimateEntrance(next, _transition);
        }
    }

    private Border BuildPage(ViewModelBase page)
    {
        var view = this.FindDataTemplate(page)?.Build(page)
            ?? throw new InvalidOperationException($"Missing page template for {page.GetType().Name}.");
        var surface = new Border { Child = view };
        surface.Bind(Border.BackgroundProperty, new Binding(nameof(Background))
        {
            RelativeSource = new RelativeSource(RelativeSourceMode.FindAncestor)
            {
                AncestorType = typeof(ShellPageHost)
            }
        });
        return surface;
    }

    private async void AnimateEntrance(Border page, CancellationTokenSource transition)
    {
        try
        {
            var isWorkspace = page.DataContext is ProjectWorkspaceViewModel;
            // Give the dock a frame to restore its layout before spending the fade's duration.
            if (isWorkspace && TopLevel.GetTopLevel(this) is { } topLevel)
            {
                var rendered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                topLevel.RequestAnimationFrame(_ =>
                {
                    if (!transition.IsCancellationRequested)
                        topLevel.RequestAnimationFrame(_ => rendered.TrySetResult());
                });
                await rendered.Task.WaitAsync(transition.Token);
            }

            // Allow layout and control initialization to settle before starting the clock.
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                transition.Token.ThrowIfCancellationRequested();
                return _motion.Start(page, isWorkspace, transition.Token);
            }, DispatcherPriority.Background);
        }
        catch (OperationCanceledException) when (transition.IsCancellationRequested)
        {
        }
        finally
        {
            if (ReferenceEquals(_transition, transition))
            {
                _transition = null;
                FinishEntrance();
            }
            transition.Dispose();
        }
    }

    private void CancelEntrance()
    {
        var transition = _transition;
        _transition = null;
        transition?.Cancel();
    }

    private void FinishEntrance()
    {
        if (_current is not null)
        {
            ResetEntrance(_current);
        }

        if (_outgoing is { } previous)
        {
            _outgoing = null;
            HidePage(previous);
        }
    }

    private static void ResetEntrance(Border page)
    {
        page.Opacity = 1;
        page.RenderTransform = null;
        RenderOptions.SetRequiresFullOpacityHandling(page, null);
    }

    private void HidePage(Border page)
    {
        page.IsVisible = false;
        ResetEntrance(page);
        // Detach live editors and chat so their visual-tree timers and subscriptions stop.
        if (page.DataContext is not (HomeViewModel or TmManagerViewModel or TbManagerViewModel
            or SettingsViewModel or AgentSettingsViewModel))
        {
            Children.Remove(page);
            page.ClearValue(DataContextProperty);
        }
    }
}
