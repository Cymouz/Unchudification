using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Windows.Threading;
using Unchudification.ExerciseSystem;
using Unchudification.Models;
using Unchudification.Services;

namespace Unchudification.ViewModels;

public sealed class MainViewModel : ViewModelBase, IDisposable
{
    private readonly IProcessDiscoveryService _processDiscovery;
    private readonly IGameProfileStore _profileStore;
    private readonly IConfiguredGameMonitor _gameMonitor;
    private readonly Dispatcher _dispatcher;
    private readonly BackgroundRecognitionMonitor _recognitionMonitor;
    private readonly ChallengeManager _challengeManager;
    private readonly AppSettingsStore _settingsStore;
    private readonly AppSettings _settings;
    private readonly StartupRegistration? _startupRegistration;
    private readonly Dictionary<int, RunningGame> _runningGames = new();
    private string _recognitionStatus = "No running game has a recognition profile.";
    private string _challengeStatus = "No challenge active.";
    private string _operationalStatus = "Idle";
    private string _statusDescription = "No game monitoring is active.";
    private string _gameMonitoringStatus = "No enabled games configured.";
    private string _newGameName = string.Empty;
    private string _newGamePath = string.Empty;
    private GameProfile? _selectedProfile;
    private string _lastAction = "Profiles loaded.";
    private bool _isLoadingProfiles;
    private bool _isCalibrating;
    private bool _disposed;

    public MainViewModel(
        IProcessDiscoveryService processDiscovery,
        IGameProfileStore profileStore,
        IConfiguredGameMonitor gameMonitor,
        BackgroundRecognitionMonitor recognitionMonitor,
        ChallengeManager challengeManager,
        AppSettingsStore settingsStore,
        ISoundService? sounds = null,
        StartupRegistration? startupRegistration = null,
        UpdateService? updateService = null)
    {
        _startupRegistration = startupRegistration;
        Sounds = sounds ?? NullSoundService.Instance;
        _processDiscovery = processDiscovery;
        _profileStore = profileStore;
        _gameMonitor = gameMonitor;
        _recognitionMonitor = recognitionMonitor;
        _challengeManager = challengeManager;
        _settingsStore = settingsStore;
        _settings = settingsStore.Load();
        Sounds.Enabled = _settings.SoundsEnabled;
        Sounds.Volume = _settings.SoundVolumePercent / 100.0;
        TestSoundCommand = new RelayCommand(() => Sounds.Play(SoundCue.RepetitionCounted));
        _dispatcher = Dispatcher.CurrentDispatcher;

        _challengeManager.AutomaticChallengesEnabled = _settings.AutomaticChallengesEnabled;
        _challengeManager.GracePeriod = TimeSpan.FromSeconds(_settings.GracePeriodSeconds);
        _challengeManager.ChallengeStarted += HandleChallengeStarted;
        _challengeManager.ChallengeEnded += HandleChallengeEnded;
        _recognitionMonitor.GameEventDetected += HandleGameEventDetected;
        _recognitionMonitor.StatusChanged += HandleRecognitionStatusChanged;
        TestChallengeCommand = new RelayCommand(
            StartTestChallenge,
            () => _challengeManager.ActiveChallenge is null && !_isCalibrating);
        CalibrateCommand = new RelayCommand(
            () => CalibrationRequested?.Invoke(this, EventArgs.Empty),
            () => _challengeManager.ActiveChallenge is null && !_isCalibrating);
        ResetCalibrationCommand = new RelayCommand(
            () => SaveCalibration(null),
            () => _settings.PushUpCalibration is not null && !_isCalibrating);

        Profiles = new ObservableCollection<GameProfile>();
        RunningProcesses = new ObservableCollection<RunningProcessInfo>();
        Profiles.CollectionChanged += HandleProfilesChanged;

        RefreshProcessesCommand = new RelayCommand(RefreshProcesses);
        AddGameCommand = new RelayCommand(AddGame, CanAddGame);
        RemoveGameCommand = new RelayCommand(RemoveGame, () => SelectedProfile is not null);
        SaveProfilesCommand = new RelayCommand(SaveProfiles);
        MorePushUpsCommand = new RelayCommand(
            parameter => { if (parameter is GameProfile game) game.PushUpTarget++; },
            parameter => parameter is GameProfile { PushUpTarget: < ChallengeManager.MaximumTarget });
        FewerPushUpsCommand = new RelayCommand(
            parameter => { if (parameter is GameProfile game) game.PushUpTarget--; },
            parameter => parameter is GameProfile { PushUpTarget: > ChallengeManager.MinimumTarget });

        _gameMonitor.GameProcessChanged += HandleGameProcessChanged;
        _gameMonitor.MonitoringError += HandleMonitoringError;
        LoadProfiles();

        if (updateService is not null)
        {
            Updates = new UpdatesViewModel(
                updateService,
                _settings,
                _settingsStore,
                isIdle: () => _challengeManager.ActiveChallenge is null && !_isCalibrating && _runningGames.Count == 0,
                canInstall: UpdateService.IsInstalledCopy);
        }
    }

    /// <summary>The Updates setting; null in tests and previews.</summary>
    public UpdatesViewModel? Updates { get; }

    public ObservableCollection<GameProfile> Profiles { get; }
    public ObservableCollection<RunningProcessInfo> RunningProcesses { get; }

    public RelayCommand RefreshProcessesCommand { get; }
    public RelayCommand AddGameCommand { get; }
    public RelayCommand RemoveGameCommand { get; }
    public RelayCommand SaveProfilesCommand { get; }
    /// <summary>Settings: one more / one fewer push-up per death for the game passed as parameter.</summary>
    public RelayCommand MorePushUpsCommand { get; }
    public RelayCommand FewerPushUpsCommand { get; }
    public RelayCommand TestChallengeCommand { get; }
    public RelayCommand CalibrateCommand { get; }
    public RelayCommand TestSoundCommand { get; }

    /// <summary>Shared audio cues for the overlay and calibration windows.</summary>
    public ISoundService Sounds { get; }

    public bool SoundsEnabled
    {
        get => _settings.SoundsEnabled;
        set
        {
            if (_settings.SoundsEnabled == value)
            {
                return;
            }

            _settings.SoundsEnabled = value;
            Sounds.Enabled = value;
            _settingsStore.Save(_settings);
            RaisePropertyChanged();
        }
    }

    public int SoundVolumePercent
    {
        get => _settings.SoundVolumePercent;
        set
        {
            var clamped = Math.Clamp(value, 0, 100);
            if (_settings.SoundVolumePercent == clamped)
            {
                return;
            }

            _settings.SoundVolumePercent = clamped;
            Sounds.Volume = clamped / 100.0;
            _settingsStore.Save(_settings);
            RaisePropertyChanged();
        }
    }
    public RelayCommand ResetCalibrationCommand { get; }

    /// <summary>Raised on the UI thread when the view should open the calibration window.</summary>
    public event EventHandler? CalibrationRequested;

    public string CalibrationStatus => _settings.PushUpCalibration is { } calibration
        ? calibration.Describe()
        : "Not calibrated: using typical push-up angles. Calibrate if push-ups are missed.";

    public PushUpCalibration? CurrentCalibration => _settings.PushUpCalibration;

    public static IReadOnlyList<PushUpSensitivity> PushUpSensitivities { get; } =
        new[] { PushUpSensitivity.Strict, PushUpSensitivity.Normal, PushUpSensitivity.Relaxed };

    public PushUpSensitivity PushUpSensitivity
    {
        get => _settings.PushUpSensitivity;
        set
        {
            if (_settings.PushUpSensitivity == value || !Enum.IsDefined(value))
            {
                return;
            }

            _settings.PushUpSensitivity = value;
            _settingsStore.Save(_settings);
            RaisePropertyChanged();
            RaisePropertyChanged(nameof(PushUpSensitivityDescription));
        }
    }

    public string PushUpSensitivityDescription => _settings.PushUpSensitivity switch
    {
        PushUpSensitivity.Strict => "Full push-ups only: arms straight at the top, chest low at the bottom",
        PushUpSensitivity.Relaxed => "Counts shallower push-ups and copes with awkward camera angles",
        _ => "Counts honest push-ups, quick ones too"
    };

    /// <summary>Creates a detector for the chosen sensitivity and the saved calibration.</summary>
    public PushUpDetector CreatePushUpDetector()
    {
        var probe = PushUpDetector.Create(_settings.PushUpSensitivity, _settings.PushUpCalibration);
        var calibration = _settings.PushUpCalibration is { } saved
            ? $"calibrated {saved.ObservedBottomAngle:F0}-{saved.ObservedTopAngle:F0}"
            : "not calibrated";
        var trace = new PushUpTrace(
            $"Challenge (version {typeof(MainViewModel).Assembly.GetName().Version?.ToString(3)}): " +
            $"{_settings.PushUpSensitivity}, {calibration}, top >= {probe.UpAngle:F0}, bottom <= {probe.DownAngle:F0}");
        return PushUpDetector.Create(_settings.PushUpSensitivity, _settings.PushUpCalibration, trace);
    }

    /// <summary>Pauses automatic challenges while the camera is used for calibration.</summary>
    public void BeginCalibration()
    {
        _isCalibrating = true;
        _recognitionMonitor.Pause();
        RaiseCalibrationCommandsChanged();
    }

    public void EndCalibration()
    {
        _isCalibrating = false;
        if (_challengeManager.ActiveChallenge is null)
        {
            _recognitionMonitor.Resume();
        }

        RaiseCalibrationCommandsChanged();
    }

    public void SaveCalibration(PushUpCalibration? calibration)
    {
        _settings.PushUpCalibration = calibration is { } value && value.IsValid() ? value : null;
        _settingsStore.Save(_settings);
        LastAction = _settings.PushUpCalibration is null
            ? "Push-up calibration reset to defaults."
            : "Push-up calibration saved.";
        RaisePropertyChanged(nameof(CalibrationStatus));
        RaiseCalibrationCommandsChanged();
    }

    private void RaiseCalibrationCommandsChanged()
    {
        TestChallengeCommand.RaiseCanExecuteChanged();
        CalibrateCommand.RaiseCanExecuteChanged();
        ResetCalibrationCommand.RaiseCanExecuteChanged();
    }

    /// <summary>Raised on the UI thread when the overlay should be shown for a challenge.</summary>
    public event EventHandler<ChallengeRequest>? ChallengeRequested;

    public string RecognitionStatus
    {
        get => _recognitionStatus;
        private set => SetProperty(ref _recognitionStatus, value);
    }

    public string ChallengeStatus
    {
        get => _challengeStatus;
        private set => SetProperty(ref _challengeStatus, value);
    }

    public bool AutomaticChallengesEnabled
    {
        get => _settings.AutomaticChallengesEnabled;
        set
        {
            if (_settings.AutomaticChallengesEnabled == value)
            {
                return;
            }

            _settings.AutomaticChallengesEnabled = value;
            _challengeManager.AutomaticChallengesEnabled = value;
            _settingsStore.Save(_settings);
            RaisePropertyChanged();
            RaisePropertyChanged(nameof(TrayStatus));
        }
    }

    public int GracePeriodSeconds
    {
        get => _settings.GracePeriodSeconds;
        set
        {
            var clamped = Math.Clamp(value, 0, AppSettingsStore.MaximumGracePeriodSeconds);
            if (_settings.GracePeriodSeconds == clamped)
            {
                return;
            }

            _settings.GracePeriodSeconds = clamped;
            _challengeManager.GracePeriod = TimeSpan.FromSeconds(clamped);
            _settingsStore.Save(_settings);
            RaisePropertyChanged();
        }
    }

    public bool UseCameraVerification
    {
        get => _settings.UseCameraVerification;
        set
        {
            if (_settings.UseCameraVerification == value)
            {
                return;
            }

            _settings.UseCameraVerification = value;
            _settingsStore.Save(_settings);
            RaisePropertyChanged();
        }
    }

    /// <summary>Hidden when there is nothing to register (tests, or no executable path).</summary>
    public bool CanStartWithWindows => _startupRegistration is not null;

    /// <summary>Reads the registry each time, so changes made in Task Manager show up.</summary>
    public bool StartWithWindows
    {
        get => _startupRegistration?.IsEnabled ?? false;
        set
        {
            if (_startupRegistration is null || _startupRegistration.IsEnabled == value)
            {
                return;
            }

            LastAction = _startupRegistration.TrySetEnabled(value)
                ? value
                    ? "Unchudification will start in the tray when you sign in to Windows."
                    : "Unchudification will no longer start with Windows."
                : "Windows did not allow changing the startup setting.";
            RaisePropertyChanged();
        }
    }

    public bool CloseToTray
    {
        get => _settings.CloseToTray;
        set
        {
            if (_settings.CloseToTray == value)
            {
                return;
            }

            _settings.CloseToTray = value;
            _settingsStore.Save(_settings);
            RaisePropertyChanged();
        }
    }

    /// <summary>
    /// True the first time the window hides to the tray; the view shows a one-off notice so
    /// closing the window never silently leaves an unexpected background process.
    /// </summary>
    public bool TakeTrayNotice()
    {
        if (_settings.HasSeenTrayNotice)
        {
            return false;
        }

        _settings.HasSeenTrayNotice = true;
        _settingsStore.Save(_settings);
        return true;
    }

    /// <summary>The getting-started steps show until the first game is added.</summary>
    public bool ShowGettingStarted => Profiles.Count == 0;

    /// <summary>True while a configured game is running (the status dot turns green).</summary>
    public bool IsMonitoringGame => _runningGames.Count > 0;

    /// <summary>A short line for the tray tooltip.</summary>
    public string TrayStatus => _runningGames.Count > 0
        ? $"Unchudification - watching {_runningGames.Count} game(s)"
        : AutomaticChallengesEnabled
            ? "Unchudification - waiting for a game"
            : "Unchudification - automatic challenges paused";

    public string SessionStatistics =>
        $"This session: {_challengeManager.CompletedCount} completed, " +
        $"{_challengeManager.SkippedCount} skipped, {_challengeManager.TotalRepetitions} push-ups.  " +
        $"All time: {_settings.LifetimeCompletedChallenges} completed, {_settings.LifetimePushUps} push-ups.";

    /// <summary>Called by the view when the overlay closes.</summary>
    public void EndChallenge(ChallengeOutcome outcome, int repetitions)
    {
        _challengeManager.End(outcome, repetitions);
    }

    /// <summary>Re-reads saved profiles into the background monitor (profiles are snapshotted).</summary>
    public void RefreshRecognitionSnapshot()
    {
        if (_disposed)
        {
            return;
        }

        var games = new List<MonitoredGame>();
        foreach (var (processId, runningGame) in _runningGames)
        {
            var profile = FindProfile(runningGame);
            if (profile is not null)
            {
                games.Add(new MonitoredGame(CloneProfile(profile), processId));
            }
        }

        _recognitionMonitor.SetGames(games);
    }

    public string OperationalStatus
    {
        get => _operationalStatus;
        private set => SetProperty(ref _operationalStatus, value);
    }

    public string StatusDescription
    {
        get => _statusDescription;
        private set => SetProperty(ref _statusDescription, value);
    }

    public string GameMonitoringStatus
    {
        get => _gameMonitoringStatus;
        private set => SetProperty(ref _gameMonitoringStatus, value);
    }

    public string NewGameName
    {
        get => _newGameName;
        set
        {
            SetProperty(ref _newGameName, value);
            AddGameCommand.RaiseCanExecuteChanged();
        }
    }

    public string NewGamePath
    {
        get => _newGamePath;
        set
        {
            SetProperty(ref _newGamePath, value);
            RaisePropertyChanged(nameof(NewGamePathProblem));
            AddGameCommand.RaiseCanExecuteChanged();
        }
    }

    /// <summary>Why the typed or pasted program path can't be used yet; empty when it's fine.</summary>
    public string NewGamePathProblem
    {
        get
        {
            if (string.IsNullOrWhiteSpace(NewGamePath))
            {
                return string.Empty;
            }

            var path = NormalizeProgramPath(NewGamePath);
            if (!path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) || !Path.IsPathFullyQualified(path))
            {
                return "Enter the full path to the game's .exe file, or use Browse.";
            }

            return File.Exists(path) ? string.Empty : "No program found at that path.";
        }
    }

    /// <summary>
    /// Tidies a typed or pasted path: surrounding spaces and quotes (Explorer's "Copy as path"
    /// adds them) are removed and variables like %ProgramFiles% are expanded.
    /// </summary>
    public static string NormalizeProgramPath(string? path) =>
        Environment.ExpandEnvironmentVariables((path ?? string.Empty).Trim().Trim('"', '\'').Trim());

    public GameProfile? SelectedProfile
    {
        get => _selectedProfile;
        set
        {
            SetProperty(ref _selectedProfile, value);
            RemoveGameCommand.RaiseCanExecuteChanged();
        }
    }

    public string LastAction
    {
        get => _lastAction;
        private set => SetProperty(ref _lastAction, value);
    }

    public int ProfileCount => Profiles.Count;

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        Profiles.CollectionChanged -= HandleProfilesChanged;
        foreach (var profile in Profiles)
        {
            profile.PropertyChanged -= HandleProfilePropertyChanged;
        }

        _gameMonitor.GameProcessChanged -= HandleGameProcessChanged;
        _gameMonitor.MonitoringError -= HandleMonitoringError;
        _gameMonitor.Dispose();
        _recognitionMonitor.GameEventDetected -= HandleGameEventDetected;
        _recognitionMonitor.StatusChanged -= HandleRecognitionStatusChanged;
        _recognitionMonitor.Dispose();
        _challengeManager.ChallengeStarted -= HandleChallengeStarted;
        _challengeManager.ChallengeEnded -= HandleChallengeEnded;
        Updates?.Dispose();
    }

    private void LoadProfiles()
    {
        _isLoadingProfiles = true;
        foreach (var profile in _profileStore.Load())
        {
            Profiles.Add(profile);
        }
        _isLoadingProfiles = false;
        if (_profileStore is JsonGameProfileStore { LastLoadWarning: { } warning })
        {
            LastAction = warning;
        }

        OperationalStatus = Profiles.Count == 0 ? "Idle" : "Configured";
        StatusDescription = Profiles.Count == 0
            ? "No game profiles configured."
            : $"{Profiles.Count} game profile(s) ready.";
        UpdateMonitoredProfiles();
    }

    private void RefreshProcesses()
    {
        RunningProcesses.Clear();
        foreach (var process in _processDiscovery.GetRunningProcesses())
        {
            RunningProcesses.Add(process);
        }

        LastAction = $"Refreshed {RunningProcesses.Count} running process(es).";
    }

    private bool CanAddGame()
    {
        return !string.IsNullOrWhiteSpace(NewGameName)
            && !string.IsNullOrWhiteSpace(NewGamePath)
            && NewGamePathProblem.Length == 0;
    }

    private void AddGame()
    {
        var path = Path.GetFullPath(NormalizeProgramPath(NewGamePath));
        Profiles.Add(new GameProfile
        {
            Name = NewGameName.Trim(),
            ExecutableName = Path.GetFileName(path),
            ExecutablePath = path,
            PushUpTarget = 10,
            IsEnabled = true
        });

        SaveProfiles();
        NewGameName = string.Empty;
        NewGamePath = string.Empty;
        OperationalStatus = "Configured";
        StatusDescription = $"{Profiles.Count} game profile(s) ready.";
    }

    private void RemoveGame()
    {
        if (SelectedProfile is null)
        {
            return;
        }

        Profiles.Remove(SelectedProfile);
        SelectedProfile = null;
        SaveProfiles();
    }

    public void SaveProfiles()
    {
        foreach (var profile in Profiles)
        {
            profile.PushUpTarget = ChallengeManager.ClampTarget(profile.PushUpTarget);
        }

        _profileStore.Save(Profiles);
        RefreshRecognitionSnapshot();
        UpdateMonitoredProfiles();
        LastAction = "Game profiles saved.";
    }

    private void UpdateMonitoredProfiles()
    {
        _gameMonitor.SetProfiles(Profiles);
        UpdateGameMonitoringStatus();
        RefreshRecognitionSnapshot();
    }

    private void HandleProfilesChanged(object? sender, NotifyCollectionChangedEventArgs eventArgs)
    {
        RaisePropertyChanged(nameof(ShowGettingStarted));
        if (eventArgs.OldItems is not null)
        {
            foreach (GameProfile profile in eventArgs.OldItems)
            {
                profile.PropertyChanged -= HandleProfilePropertyChanged;
            }
        }

        if (eventArgs.NewItems is not null)
        {
            foreach (GameProfile profile in eventArgs.NewItems)
            {
                profile.PropertyChanged += HandleProfilePropertyChanged;
            }
        }

        RaisePropertyChanged(nameof(ProfileCount));
        if (!_isLoadingProfiles)
        {
            UpdateMonitoredProfiles();
        }
    }

    private void HandleProfilePropertyChanged(object? sender, PropertyChangedEventArgs eventArgs)
    {
        if (eventArgs.PropertyName == nameof(GameProfile.PushUpTarget) && !_isLoadingProfiles)
        {
            // Changed in Settings or the Games list: keep it right away.
            SaveProfiles();
            MorePushUpsCommand.RaiseCanExecuteChanged();
            FewerPushUpsCommand.RaiseCanExecuteChanged();
        }

        if (eventArgs.PropertyName == nameof(GameProfile.IsEnabled))
        {
            UpdateMonitoredProfiles();
            // Ticking Enabled saves right away (there is no separate Save button).
            if (!_isLoadingProfiles)
            {
                SaveProfiles();
            }
        }
    }

    private void UpdateGameMonitoringStatus()
    {
        var runningNames = _runningGames.Values
            .Select(game => game.Name)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

        if (runningNames.Length > 0)
        {
            GameMonitoringStatus = $"Running: {string.Join(", ", runningNames)}";
            return;
        }

        GameMonitoringStatus = Profiles.Any(profile =>
                profile.IsEnabled && !string.IsNullOrWhiteSpace(profile.ExecutablePath))
            ? "Watching for configured games"
            : "No enabled games configured";
    }

    private void HandleGameProcessChanged(object? sender, GameProcessChangedEventArgs eventArgs)
    {
        _dispatcher.BeginInvoke(new Action(() =>
        {
            if (_disposed)
            {
                return;
            }

            if (eventArgs.IsRunning)
            {
                _runningGames[eventArgs.ProcessId] =
                    new RunningGame(eventArgs.GameName, eventArgs.ExecutablePath);
            }
            else
            {
                _runningGames.Remove(eventArgs.ProcessId);
            }

            RaisePropertyChanged(nameof(TrayStatus));
            RaisePropertyChanged(nameof(IsMonitoringGame));
            UpdateGameMonitoringStatus();
            RefreshRecognitionSnapshot();
        }));
    }

    private void HandleMonitoringError(object? sender, GameProcessMonitorErrorEventArgs eventArgs)
    {
        _dispatcher.BeginInvoke(new Action(() =>
        {
            if (!_disposed)
            {
                GameMonitoringStatus = $"Monitoring issue: {eventArgs.Message}";
            }
        }));
    }

    private void HandleGameEventDetected(object? sender, GameEventDetectedEventArgs eventArgs)
    {
        _dispatcher.BeginInvoke(new Action(() =>
        {
            if (_disposed)
            {
                return;
            }

            var target = FindProfile(eventArgs.Profile)?.PushUpTarget ?? eventArgs.Profile.PushUpTarget;
            if (!_challengeManager.TryStartFromDetection(
                    eventArgs.Profile.Name,
                    eventArgs.Event.EventName,
                    target,
                    eventArgs.ProcessId,
                    eventArgs.WindowHandle,
                    out var reason))
            {
                LastAction = $"{eventArgs.Event.EventName} detected in {eventArgs.Profile.Name}. {reason}";
            }
        }));
    }

    private void HandleRecognitionStatusChanged(object? sender, string status)
    {
        _dispatcher.BeginInvoke(new Action(() =>
        {
            if (!_disposed)
            {
                RecognitionStatus = status;
            }
        }));
    }

    private void StartTestChallenge()
    {
        var profile = SelectedProfile ?? Profiles.FirstOrDefault();
        _challengeManager.TryStartTest(profile?.Name ?? "No game", profile?.PushUpTarget ?? 10);
    }

    private void HandleChallengeStarted(object? sender, ChallengeRequest request)
    {
        _recognitionMonitor.Pause();
        ChallengeStatus = $"Challenge active: {request.Target} push-ups ({request.GameName}).";
        CalibrateCommand.RaiseCanExecuteChanged();
        LastAction = request.IsTest
            ? "Test challenge started."
            : $"{request.EventName} detected in {request.GameName}. Challenge started.";
        TestChallengeCommand.RaiseCanExecuteChanged();
        try
        {
            ChallengeRequested?.Invoke(this, request);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            // If the overlay cannot be shown, end the challenge so monitoring resumes
            // instead of waiting forever for an overlay that never appeared.
            CrashLog.Write("Showing the challenge overlay failed", exception);
            _challengeManager.End(ChallengeOutcome.Skipped, 0);
            LastAction = $"The challenge could not be shown: {exception.Message}";
        }
    }

    private void HandleChallengeEnded(object? sender, ChallengeResult result)
    {
        _recognitionMonitor.Resume();
        if (!result.Request.IsTest)
        {
            _settings.LifetimePushUps += result.RepetitionsCompleted;
            if (result.Outcome == ChallengeOutcome.Completed)
            {
                _settings.LifetimeCompletedChallenges++;
            }

            _settingsStore.Save(_settings);
        }

        ChallengeStatus = result.Outcome == ChallengeOutcome.Completed
            ? $"Last challenge completed: {result.RepetitionsCompleted} push-ups."
            : $"Last challenge skipped after {result.RepetitionsCompleted} of {result.Request.Target} push-ups.";
        LastAction = ChallengeStatus;
        RaisePropertyChanged(nameof(SessionStatistics));
        RaiseCalibrationCommandsChanged();
    }

    private GameProfile? FindProfile(RunningGame runningGame)
    {
        if (!string.IsNullOrWhiteSpace(runningGame.ExecutablePath))
        {
            var byPath = Profiles.FirstOrDefault(profile =>
                profile.IsEnabled &&
                string.Equals(
                    SafeFullPath(profile.ExecutablePath),
                    runningGame.ExecutablePath,
                    StringComparison.OrdinalIgnoreCase));
            if (byPath is not null)
            {
                return byPath;
            }
        }

        return Profiles.FirstOrDefault(profile =>
            profile.IsEnabled && string.Equals(profile.Name, runningGame.Name, StringComparison.Ordinal));
    }

    private GameProfile? FindProfile(GameProfile snapshot) =>
        FindProfile(new RunningGame(snapshot.Name, SafeFullPath(snapshot.ExecutablePath)));

    private static string? SafeFullPath(string path)
    {
        try
        {
            return string.IsNullOrWhiteSpace(path) ? null : Path.GetFullPath(path);
        }
        catch (Exception exception) when (exception is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }
    }

    private static GameProfile CloneProfile(GameProfile profile) =>
        JsonSerializer.Deserialize<GameProfile>(JsonSerializer.Serialize(profile))!;

    private sealed record RunningGame(string Name, string? ExecutablePath);
}
