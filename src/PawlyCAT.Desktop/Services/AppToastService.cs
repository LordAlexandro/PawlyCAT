using System.Collections.ObjectModel;
using System.Diagnostics;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace PawlyCAT.Desktop.Services;

public enum ToastSeverity
{
    Info,
    Success,
    Warning,
    Error
}

public sealed partial class ToastItemViewModel : ObservableObject
{
    private readonly Action<ToastItemViewModel> _dismissAction;
    private readonly Stopwatch _stopwatch = Stopwatch.StartNew();
    private readonly double _durationSeconds;

    public Guid Id { get; } = Guid.NewGuid();
    public string Message { get; }
    public ToastSeverity Severity { get; }

    public bool IsInfo => Severity == ToastSeverity.Info;
    public bool IsSuccess => Severity == ToastSeverity.Success;
    public bool IsWarning => Severity == ToastSeverity.Warning;
    public bool IsError => Severity == ToastSeverity.Error;

    [ObservableProperty]
    private double _progressRatio = 1.0;

    [ObservableProperty]
    private bool _isAutoDismissCancelled;

    [ObservableProperty]
    private bool _isClosing;

    public IRelayCommand DismissCommand { get; }

    public ToastItemViewModel(
        string message,
        ToastSeverity severity,
        double durationSeconds,
        Action<ToastItemViewModel> dismissAction)
    {
        Message = message;
        Severity = severity;
        _durationSeconds = Math.Max(0.5, durationSeconds);
        _dismissAction = dismissAction;
        DismissCommand = new RelayCommand(Dismiss);
    }

    public void ResetTimer()
    {
        if (IsAutoDismissCancelled)
            return;
        _stopwatch.Restart();
        ProgressRatio = 1.0;
    }

    public void CancelAutoDismiss()
    {
        if (IsAutoDismissCancelled)
            return;
        IsAutoDismissCancelled = true;
        _stopwatch.Stop();
    }

    public bool Tick()
    {
        if (IsAutoDismissCancelled)
            return false;

        var elapsed = _stopwatch.Elapsed.TotalSeconds;
        var remaining = Math.Clamp(1.0 - (elapsed / _durationSeconds), 0.0, 1.0);
        ProgressRatio = remaining;
        return remaining <= 0.0;
    }

    public void Dismiss() => _dismissAction(this);
}

public sealed class AppToastService
{
    public const double DefaultDurationSeconds = 4.0;
    private const int MaxVisibleToasts = 4;

    public static AppToastService Instance { get; } = new();

    private readonly DispatcherTimer _timer;

    public ObservableCollection<ToastItemViewModel> Toasts { get; } = [];

    private AppToastService()
    {
        _timer = new DispatcherTimer(TimeSpan.FromMilliseconds(16), DispatcherPriority.Render, OnTick);
    }

    public void ShowInfo(string? message, double durationSeconds = DefaultDurationSeconds) =>
        Show(message, ToastSeverity.Info, durationSeconds);

    public void ShowSuccess(string? message, double durationSeconds = DefaultDurationSeconds) =>
        Show(message, ToastSeverity.Success, durationSeconds);

    public void ShowWarning(string? message, double durationSeconds = DefaultDurationSeconds) =>
        Show(message, ToastSeverity.Warning, durationSeconds);

    public void ShowError(string? message, double durationSeconds = DefaultDurationSeconds) =>
        Show(message, ToastSeverity.Error, durationSeconds);

    public void Show(string? message, ToastSeverity severity, double durationSeconds = DefaultDurationSeconds)
    {
        if (string.IsNullOrWhiteSpace(message))
            return;

        var trimmed = message.Trim();
        void Enqueue()
        {
            var existing = Toasts.FirstOrDefault(t =>
                t.Severity == severity &&
                string.Equals(t.Message, trimmed, StringComparison.Ordinal));
            if (existing is not null)
            {
                if (existing.IsClosing)
                {
                    Toasts.Remove(existing);
                }
                else
                {
                    existing.ResetTimer();
                    EnsureTimerRunning();
                    return;
                }
            }

            while (Toasts.Count >= MaxVisibleToasts)
                Toasts.RemoveAt(0);

            var item = new ToastItemViewModel(trimmed, severity, durationSeconds, Dismiss);
            Toasts.Add(item);
            EnsureTimerRunning();
        }

        if (Dispatcher.UIThread.CheckAccess())
            Enqueue();
        else
            Dispatcher.UIThread.Post(Enqueue);
    }

    public void Dismiss(ToastItemViewModel? item)
    {
        if (item is null)
            return;

        void BeginFadeOut()
        {
            if (item.IsClosing || !Toasts.Contains(item))
                return;

            item.IsClosing = true;
            UpdateTimerState();

            DispatcherTimer.RunOnce(() =>
            {
                if (item.IsClosing)
                    Toasts.Remove(item);
                UpdateTimerState();
            }, TimeSpan.FromMilliseconds(230));
        }

        if (Dispatcher.UIThread.CheckAccess())
            BeginFadeOut();
        else
            Dispatcher.UIThread.Post(BeginFadeOut);
    }

    public void Clear()
    {
        void ClearAll()
        {
            Toasts.Clear();
            _timer.Stop();
        }

        if (Dispatcher.UIThread.CheckAccess())
            ClearAll();
        else
            Dispatcher.UIThread.Post(ClearAll);
    }

    private void EnsureTimerRunning()
    {
        if (Toasts.Any(t => !t.IsClosing && !t.IsAutoDismissCancelled) && !_timer.IsEnabled)
            _timer.Start();
    }

    private void UpdateTimerState()
    {
        if (Toasts.Count == 0 || Toasts.All(t => t.IsClosing || t.IsAutoDismissCancelled))
            _timer.Stop();
    }

    private void OnTick(object? sender, EventArgs e)
    {
        if (Toasts.Count == 0)
        {
            _timer.Stop();
            return;
        }

        List<ToastItemViewModel>? expired = null;
        foreach (var item in Toasts)
        {
            if (!item.IsClosing && item.Tick())
            {
                expired ??= [];
                expired.Add(item);
            }
        }

        if (expired is not null)
        {
            foreach (var item in expired)
                Dismiss(item);
        }

        UpdateTimerState();
    }
}
