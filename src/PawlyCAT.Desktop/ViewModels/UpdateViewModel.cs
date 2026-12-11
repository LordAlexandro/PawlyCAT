using System.Diagnostics;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PawlyCAT.Core.Updates;
using PawlyCAT.Desktop.Localization;
using PawlyCAT.Desktop.Services;

namespace PawlyCAT.Desktop.ViewModels;

public sealed partial class UpdateViewModel : ViewModelBase, IDisposable
{
    private readonly IDesktopUpdateService? _service;
    private readonly DesktopSettingsService _settings;
    private readonly CancellationTokenSource _lifetime = new();
    private CancellationTokenSource? _operation;
    private UpdateCheck? _result;
    private string _statusKey = "Loc.Update.ReadyToCheck";
    private string? _restartVersion;
    private bool _disposed;

    internal event Action? RestartRequested;

    internal UpdateViewModel(IDesktopUpdateService? service, DesktopSettingsService settings)
    {
        _service = service;
        _settings = settings;
        try
        {
            CurrentVersion = UpdateProtocol.FormatDisplayVersion(service?.CurrentVersion);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or
            System.Text.Json.JsonException or InvalidDataException)
        {
            // An unreadable version file should not prevent the desktop from opening.
        }
        _autoCheck = settings.AutoCheckUpdates;
        LocalizationService.Instance.LanguageChanged += OnLanguageChanged;
    }

    [ObservableProperty] private bool _autoCheck;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanCheck), nameof(IsChecking), nameof(ShowDownloadAction))]
    private bool _isBusy;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsChecking))]
    private bool _isDownloading;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasPrimaryUpdateAction), nameof(ShowDownloadAction), nameof(UsePrimaryInstallerAction))]
    private bool _canDownload;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanCheck), nameof(ShowCheckAction), nameof(UsePrimaryInstallerAction))]
    private bool _canRestart;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasPrimaryUpdateAction), nameof(UsePrimaryInstallerAction))]
    private bool _hasInstaller;
    [ObservableProperty] private double _downloadProgress;
    [ObservableProperty] private long _downloadedBytes;
    [ObservableProperty] private long _totalBytes;

    public string? CurrentVersion { get; }
    public string CurrentVersionText => string.IsNullOrWhiteSpace(CurrentVersion)
        ? Loc.T("Loc.Update.UnknownVersion")
        : Loc.F("Loc.Update.CurrentVersion", CurrentVersion);
    public bool IsConfigured => _service?.IsConfigured == true;
    public bool ShowCheckAction => IsConfigured && !CanRestart;
    public bool CanCheck => ShowCheckAction && !IsBusy;
    public bool IsChecking => IsBusy && !IsDownloading;
    public bool ShowDownloadAction => CanDownload && !IsBusy;
    public bool HasPrimaryUpdateAction => CanDownload || HasInstaller;
    public bool UsePrimaryInstallerAction => HasInstaller && !CanRestart && !CanDownload;
    public string StatusText => Loc.T(IsConfigured ? _statusKey : "Loc.Update.SourceNotConfigured");
    public string? AvailableVersion => UpdateProtocol.FormatDisplayVersion(_result?.Version);
    public bool HasAvailableVersion => !string.IsNullOrEmpty(AvailableVersion) && _result?.Status != UpdateStatus.UpToDate;
    public string AvailableVersionText => Loc.F("Loc.Update.AvailableVersion", AvailableVersion);
    public string? ReleaseNotes => _result?.Notes;
    public bool HasReleaseNotes => !string.IsNullOrWhiteSpace(ReleaseNotes);
    public string ProgressText => Loc.F("Loc.Update.Progress", FormatSize(DownloadedBytes), FormatSize(TotalBytes));
    public string DownloadSizeText => Loc.F("Loc.Update.DownloadSize", FormatSize(TotalBytes));
    public string RestartLabel => Loc.F("Loc.Update.RestartLabel", _restartVersion);

    partial void OnAutoCheckChanged(bool value) => _settings.AutoCheckUpdates = value;
    partial void OnDownloadedBytesChanged(long value) => OnPropertyChanged(nameof(ProgressText));
    partial void OnTotalBytesChanged(long value)
    {
        OnPropertyChanged(nameof(ProgressText));
        OnPropertyChanged(nameof(DownloadSizeText));
    }

    internal async Task ScheduleInitialCheckAsync()
    {
        if (!IsConfigured || !AutoCheck)
            return;

        var token = _lifetime.Token;
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(5), token);
            if (AutoCheck && _result is null)
                await CheckAsync(silent: true);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
        }
    }

    [RelayCommand]
    private Task CheckNowAsync() => CheckAsync(silent: false);

    private Task CheckAsync(bool silent) => !CanCheck ? Task.CompletedTask : RunAsync(async token =>
    {
        SetResult(null);
        SetStatus("Loc.Update.Checking");
        var result = await Task.Run(() => _service!.CheckAsync(token), token);
        SetResult(result);
        SetStatus(result.Status switch
        {
            UpdateStatus.Available => "Loc.Update.Available",
            UpdateStatus.FullInstaller => "Loc.Update.FullInstaller",
            UpdateStatus.SourceUnavailable => "Loc.Update.MacSourceUnavailable",
            _ => "Loc.Update.UpToDate"
        });
    }, silent);

    private void SetResult(UpdateCheck? result)
    {
        _result = result;
        CanDownload = result?.Status == UpdateStatus.Available;
        HasInstaller = result is { Status: UpdateStatus.FullInstaller, Installer: not null };
        TotalBytes = result?.DownloadBytes ?? 0;
        OnPropertyChanged(nameof(AvailableVersion));
        OnPropertyChanged(nameof(AvailableVersionText));
        OnPropertyChanged(nameof(HasAvailableVersion));
        OnPropertyChanged(nameof(ReleaseNotes));
        OnPropertyChanged(nameof(HasReleaseNotes));
    }

    [RelayCommand]
    private Task DownloadAsync()
    {
        if (_result is not { Status: UpdateStatus.Available } update || !CanDownload)
            return Task.CompletedTask;

        return RunAsync(async token =>
        {
            IsDownloading = true;
            DownloadedBytes = 0;
            DownloadProgress = 0;
            SetStatus("Loc.Update.Downloading");
            IProgress<UpdateProgress> progress = new Progress<UpdateProgress>(updateProgress =>
            {
                DownloadedBytes = updateProgress.ReceivedBytes;
                TotalBytes = updateProgress.TotalBytes;
                DownloadProgress = TotalBytes > 0 ? Math.Clamp(100d * DownloadedBytes / TotalBytes, 0, 100) : 0;
            });
            await Task.Run(() => _service!.DownloadAsync(update, progress, token), token);
            CanDownload = false;
            _restartVersion = UpdateProtocol.FormatDisplayVersion(update.Version);
            OnPropertyChanged(nameof(RestartLabel));
            SetStatus("Loc.Update.RestartReady");
            CanRestart = true;
        }, silent: false);
    }

    [RelayCommand]
    private void CancelOperation() => _operation?.Cancel();

    [RelayCommand]
    private void Restart()
    {
        if (CanRestart)
            RestartRequested?.Invoke();
    }

    [RelayCommand]
    private void OpenInstaller()
    {
        if (_result?.Installer is not { Scheme: "https" } uri)
            return;

        try
        {
            Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true })?.Dispose();
        }
        catch (System.ComponentModel.Win32Exception)
        {
            SetStatus("Loc.Update.OpenInstallerFailed");
        }
    }

    internal bool StartApply()
    {
        try
        {
            if (CanRestart && _result is { } update && _service?.StartApply(update, Environment.ProcessId) == true)
                return true;
        }
        catch (FileNotFoundException)
        {
            CanRestart = false;
            CanDownload = _result?.Status == UpdateStatus.Available;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or
            System.ComponentModel.Win32Exception or InvalidOperationException or InvalidDataException or
            System.Text.Json.JsonException or System.Security.Cryptography.CryptographicException)
        {
            // Display a local handoff error and leave the window open.
        }

        if (OperatingSystem.IsMacOS())
            CanRestart = false;
        HasInstaller = _result?.Installer?.Scheme == Uri.UriSchemeHttps;
        SetStatus(HasInstaller ? "Loc.Update.TryInstaller" : "Loc.Update.StartFailed");
        AppToastService.Instance.ShowWarning(StatusText);
        return false;
    }

    internal bool AcknowledgeMacLaunch(string[] args)
    {
        try
        {
            return OperatingSystem.IsMacOS() && _service is MacUpdateService mac && mac.AcknowledgeLaunch(args);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or
            InvalidDataException or System.Text.Json.JsonException)
        {
            return false;
        }
    }

    internal void ShowSaveFailed()
    {
        SetStatus("Loc.Update.SaveBeforeRestartFailed");
        AppToastService.Instance.ShowWarning(StatusText);
    }

    private async Task RunAsync(Func<CancellationToken, Task> action, bool silent)
    {
        if (IsBusy || _disposed)
            return;

        using var operation = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        _operation = operation;
        IsBusy = true;
        try
        {
            await action(operation.Token);
        }
        catch (OperationCanceledException) when (operation.IsCancellationRequested)
        {
            SetStatus("Loc.Update.Canceled");
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or HttpRequestException or
            InvalidOperationException or InvalidDataException or OperationCanceledException or FormatException or
            System.Security.Cryptography.CryptographicException or System.Text.Json.JsonException)
        {
            SetStatus(silent ? "Loc.Update.ReadyToCheck" : "Loc.Update.Failed");
        }
        finally
        {
            _operation = null;
            IsDownloading = false;
            IsBusy = false;
        }
    }

    private void SetStatus(string key)
    {
        _statusKey = key;
        OnPropertyChanged(nameof(StatusText));
    }

    private static string FormatSize(long bytes)
    {
        if (bytes >= 1024 * 1024)
            return Loc.F("Loc.Update.SizeMiB", (bytes / (1024d * 1024)).ToString("0.##", CultureInfo.CurrentCulture));
        return Loc.F("Loc.Update.SizeKiB", (bytes / 1024d).ToString("0.##", CultureInfo.CurrentCulture));
    }

    private void OnLanguageChanged(object? sender, string language)
    {
        OnPropertyChanged(nameof(StatusText));
        OnPropertyChanged(nameof(CurrentVersionText));
        OnPropertyChanged(nameof(AvailableVersionText));
        OnPropertyChanged(nameof(ProgressText));
        OnPropertyChanged(nameof(DownloadSizeText));
        OnPropertyChanged(nameof(RestartLabel));
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        _lifetime.Cancel();
        LocalizationService.Instance.LanguageChanged -= OnLanguageChanged;
        _lifetime.Dispose();
    }
}
