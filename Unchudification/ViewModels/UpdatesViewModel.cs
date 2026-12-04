using System;
using System.Diagnostics;
using System.Net.Http;
using System.Threading.Tasks;
using System.Windows.Threading;
using Unchudification.Services;

namespace Unchudification.ViewModels;

/// <summary>Asks the window to run the installer and exit.</summary>
public sealed record UpdateInstallRequest(string InstallerPath, bool Minimized);

/// <summary>
/// The Updates setting. With automatic updates on, it checks GitHub once a day, downloads a
/// newer installer in the background, and installs it when nothing is going on: no game
/// running, no challenge, and the window not open (the user isn't in the middle of something).
/// It then starts again in the tray. "Install now" does the same at once.
/// Portable and development copies only show that a new version exists.
/// </summary>
public sealed class UpdatesViewModel : ViewModelBase, IDisposable
{
    public static readonly TimeSpan CheckInterval = TimeSpan.FromHours(24);

    private readonly UpdateService _service;
    private readonly AppSettings _settings;
    private readonly AppSettingsStore _store;
    private readonly Func<bool> _isIdle;
    private readonly Func<DateTimeOffset> _clock;
    private readonly DispatcherTimer? _timer;
    private AvailableUpdate? _available;
    private string? _readyInstaller;
    private bool _busy;
    private string _status = string.Empty;

    public UpdatesViewModel(
        UpdateService service,
        AppSettings settings,
        AppSettingsStore store,
        Func<bool> isIdle,
        bool canInstall,
        Func<DateTimeOffset>? clock = null,
        bool startTimer = true)
    {
        _service = service;
        _settings = settings;
        _store = store;
        _isIdle = isIdle;
        _clock = clock ?? (() => DateTimeOffset.UtcNow);
        CanInstall = canInstall;
        CheckNowCommand = new RelayCommand(() => _ = CheckAsync(manual: true), () => !_busy);
        InstallNowCommand = new RelayCommand(
            () => RequestInstall(minimized: false),
            () => _readyInstaller is not null && _isIdle());
        OpenReleasePageCommand = new RelayCommand(OpenReleasePage, () => _available is not null);
        _status = DefaultStatus();

        if (startTimer)
        {
            // First look a minute after start (not during start-up), then every 15 minutes
            // see whether a check is due or a downloaded update can be installed.
            _timer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(1) };
            _timer.Tick += (_, _) =>
            {
                _timer.Interval = TimeSpan.FromMinutes(15);
                _ = TickAsync();
            };
            _timer.Start();
        }
    }

    public RelayCommand CheckNowCommand { get; }
    public RelayCommand InstallNowCommand { get; }
    public RelayCommand OpenReleasePageCommand { get; }

    /// <summary>Raised on the UI thread; the window starts the installer and exits.</summary>
    public event EventHandler<UpdateInstallRequest>? InstallRequested;

    /// <summary>Set by the window: whether the user can currently see it.</summary>
    public Func<bool> IsWindowVisible { get; set; } = () => true;

    /// <summary>False for portable and development copies: they are only told about updates.</summary>
    public bool CanInstall { get; }

    public string CurrentVersionText => $"Version {_service.CurrentVersion.ToString(3)}";

    public bool IsUpdateReady => _readyInstaller is not null;

    public bool ShowReleasePageLink => _available is not null && _readyInstaller is null;

    public bool AutomaticUpdates
    {
        get => _settings.AutomaticUpdates;
        set
        {
            if (_settings.AutomaticUpdates == value)
            {
                return;
            }

            _settings.AutomaticUpdates = value;
            _store.Save(_settings);
            RaisePropertyChanged();
            if (value)
            {
                _ = CheckAsync(manual: false);
            }
        }
    }

    public string Status
    {
        get => _status;
        private set => SetProperty(ref _status, value);
    }

    /// <summary>One timer step: check when due, install when ready and idle.</summary>
    public async Task TickAsync()
    {
        if (!_settings.AutomaticUpdates)
        {
            return;
        }

        var due = _settings.LastUpdateCheck is not { } last || _clock() - last >= CheckInterval;
        if (due && _readyInstaller is null)
        {
            await CheckAsync(manual: false);
        }

        if (_readyInstaller is not null && !IsWindowVisible() && _isIdle())
        {
            RequestInstall(minimized: true);
        }
    }

    /// <summary>Checks GitHub and, for an installed copy, downloads the new installer.</summary>
    public async Task CheckAsync(bool manual)
    {
        if (_busy)
        {
            return;
        }

        SetBusy(true);
        try
        {
            if (manual)
            {
                Status = "Checking for updates...";
            }

            var update = await _service.CheckAsync();
            _settings.LastUpdateCheck = _clock();
            _store.Save(_settings);
            _available = update;
            if (update is null)
            {
                Status = $"Up to date. Last checked {_clock().ToLocalTime():g}.";
                return;
            }

            var version = update.Version.ToString(3);
            if (!CanInstall || update.InstallerSha256 is null)
            {
                Status = $"Version {version} is available.";
                return;
            }

            if (_readyInstaller is null)
            {
                Status = $"Downloading version {version}...";
                _readyInstaller = await _service.DownloadAsync(update);
            }

            Status = _settings.AutomaticUpdates
                ? $"Version {version} is ready. It installs when no game is running and this window is closed."
                : $"Version {version} is ready to install.";
        }
        catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException or
                                              System.IO.IOException or System.IO.InvalidDataException or
                                              System.Text.Json.JsonException or UnauthorizedAccessException or
                                              InvalidOperationException)
        {
            // Offline or GitHub unavailable: try again at the next check. Never interrupts anything.
            Status = manual || _available is not null
                ? "Couldn't reach GitHub to check for updates. Try again later."
                : DefaultStatus();
            if (exception is System.IO.InvalidDataException)
            {
                CrashLog.Write("Update download rejected", exception);
            }
        }
        finally
        {
            SetBusy(false);
        }
    }

    public void Dispose() => _timer?.Stop();

    private void RequestInstall(bool minimized)
    {
        if (_readyInstaller is { } path && System.IO.File.Exists(path))
        {
            _timer?.Stop();
            InstallRequested?.Invoke(this, new UpdateInstallRequest(path, minimized));
        }
    }

    private void OpenReleasePage()
    {
        if (_available is { } update)
        {
            Process.Start(new ProcessStartInfo(update.ReleasePage.AbsoluteUri) { UseShellExecute = true })?.Dispose();
        }
    }

    private void SetBusy(bool busy)
    {
        _busy = busy;
        CheckNowCommand.RaiseCanExecuteChanged();
        InstallNowCommand.RaiseCanExecuteChanged();
        OpenReleasePageCommand.RaiseCanExecuteChanged();
        RaisePropertyChanged(nameof(IsUpdateReady));
        RaisePropertyChanged(nameof(ShowReleasePageLink));
    }

    private string DefaultStatus() =>
        _settings.LastUpdateCheck is { } last
            ? $"Last checked {last.ToLocalTime():g}."
            : CanInstall ? "Checks GitHub once a day." : "Checks GitHub once a day and tells you about new versions.";
}
