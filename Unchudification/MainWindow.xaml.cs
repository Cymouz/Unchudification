using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using Unchudification.ExerciseSystem;
using Unchudification.Services;
using Unchudification.ViewModels;
using Unchudification.Views;

namespace Unchudification;

/// <summary>
/// Interaction logic for MainWindow.xaml
/// </summary>
public partial class MainWindow : Window
{
    private readonly FallbackCaptureService _screenCapture = new();
    private TrayIcon? _trayIcon;
    private bool _exitRequested;

    public MainWindow()
    {
        InitializeComponent();
        DarkTitleBar.Apply(this);
        var profileStore = new JsonGameProfileStore();
        var windowLocator = new ConfiguredGameWindowLocator();
        // PrintWindow first; Windows Graphics Capture for windows that PrintWindow returns black.
        var screenCapture = _screenCapture;
        // Manual tools see every rule's score, so they do not short-circuit.
        var recognitionCoordinator = new GameRecognitionCoordinator(
            screenCapture,
            RecognitionStrategies.CreateDefault())
        {
            ShortCircuitRules = false
        };
        // The background monitor gets its own coordinator so its confirmation state and
        // capture throttling never mix with manual Diagnostics/Profile Editor captures.
        var backgroundMonitor = new BackgroundRecognitionMonitor(
            new GameRecognitionCoordinator(screenCapture, RecognitionStrategies.CreateDefault()),
            new Win32ProcessWindowResolver());
        DataContext = new MainViewModel(
            new ProcessDiscoveryService(),
            profileStore,
            new ConfiguredGameMonitor(),
            backgroundMonitor,
            new ChallengeManager(),
            new AppSettingsStore(),
            new SoundService(),
            new StartupRegistration(),
            new UpdateService());

        if (DataContext is MainViewModel viewModel)
        {
            profileStore.Saved += (_, _) => viewModel.RefreshRecognitionSnapshot();
            viewModel.ChallengeRequested += ShowChallengeOverlay;
            viewModel.CalibrationRequested += ShowCalibration;
            DiagnosticsTab.DataContext = new DiagnosticsViewModel(
                viewModel.Profiles,
                windowLocator,
                recognitionCoordinator);
            ProfileEditorTab.DataContext = new ProfileEditorViewModel(
                viewModel.Profiles,
                profileStore,
                windowLocator,
                screenCapture,
                recognitionCoordinator,
                new ProfileSampleStore());
            CreateTrayIcon(viewModel);
            if (viewModel.Updates is { } updates)
            {
                updates.IsWindowVisible = () => IsVisible && WindowState != WindowState.Minimized;
                updates.InstallRequested += InstallUpdate;
            }
        }
    }

    /// <summary>
    /// Starts the downloaded installer and exits so it can replace the files. The installer
    /// waits for this copy to close, then starts the new version.
    /// </summary>
    private void InstallUpdate(object? sender, UpdateInstallRequest request)
    {
        try
        {
            UpdateService.StartInstaller(request.InstallerPath, request.Minimized);
        }
        catch (Exception exception) when (exception is System.ComponentModel.Win32Exception or System.IO.IOException)
        {
            CrashLog.Write("Starting the update", exception);
            return;
        }

        ExitApplication();
    }

    /// <summary>
    /// Preview constructor for tests: builds the real XAML around supplied view models,
    /// without the tray icon or any real game, camera or capture services.
    /// </summary>
    internal MainWindow(MainViewModel viewModel, object? diagnostics, object? profileEditor)
    {
        InitializeComponent();
        DataContext = viewModel;
        DiagnosticsTab.DataContext = diagnostics;
        ProfileEditorTab.DataContext = profileEditor;
    }

    /// <summary>Shows the window again from the tray, the Start menu or a second launch.</summary>
    public void ShowFromTray()
    {
        Show();
        if (WindowState == WindowState.Minimized)
        {
            WindowState = WindowState.Normal;
        }

        Activate();
    }

    /// <summary>Really quits: stops monitoring and removes the tray icon.</summary>
    public void ExitApplication()
    {
        _exitRequested = true;
        Close();
    }

    protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        // Closing normally hides to the tray so games keep being watched. Without a tray
        // icon (Explorer not running) the user would have no way back, so then we exit.
        if (!_exitRequested &&
            DataContext is MainViewModel { CloseToTray: true } viewModel &&
            _trayIcon is { IsVisible: true })
        {
            e.Cancel = true;
            Hide();
            if (viewModel.TakeTrayNotice())
            {
                _trayIcon.ShowNotification(
                    "Still watching your games",
                    "Unchudification keeps running here. Right-click the icon and choose Exit to quit.");
            }
        }

        base.OnClosing(e);
    }

    protected override void OnClosed(EventArgs e)
    {
        if (DataContext is MainViewModel viewModel)
        {
            viewModel.PropertyChanged -= UpdateTrayToolTip;
            viewModel.Dispose();
        }

        _trayIcon?.Dispose();
        _screenCapture.Dispose();
        base.OnClosed(e);
        Application.Current?.Shutdown();
    }

    private void CreateTrayIcon(MainViewModel viewModel)
    {
        try
        {
            _trayIcon = new TrayIcon(
                viewModel.TrayStatus,
                System.IO.Path.Combine(AppContext.BaseDirectory, "Assets", "Icons", "app.ico"));
        }
        catch (Exception exception) when (exception is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            // No tray: the window simply closes normally (see OnClosing).
            CrashLog.Write("Tray icon", exception);
            return;
        }

        _trayIcon.Activated += (_, _) => ShowFromTray();
        _trayIcon.MenuFactory = () =>
        [
            new TrayMenuItem("Open Unchudification", ShowFromTray),
            new TrayMenuItem(
                "Automatic challenges",
                () => viewModel.AutomaticChallengesEnabled = !viewModel.AutomaticChallengesEnabled,
                viewModel.AutomaticChallengesEnabled),
            TrayMenuItem.Separator,
            new TrayMenuItem("Exit", ExitApplication),
        ];
        viewModel.PropertyChanged += UpdateTrayToolTip;
    }

    private void UpdateTrayToolTip(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainViewModel.TrayStatus) &&
            sender is MainViewModel viewModel &&
            _trayIcon is not null)
        {
            _trayIcon.ToolTip = viewModel.TrayStatus;
        }
    }

    private void ShowChallengeOverlay(object? sender, ChallengeRequest request)
    {
        if (DataContext is not MainViewModel viewModel)
        {
            return;
        }

        Func<PoseVerificationSession>? sessionFactory = viewModel.UseCameraVerification
            ? () => CreatePoseSession(viewModel.CreatePushUpDetector())
            : null;
        var overlayViewModel = new ChallengeOverlayViewModel(
            request,
            sessionFactory: sessionFactory,
            sounds: viewModel.Sounds);
        var overlay = new ChallengeOverlayWindow(overlayViewModel, request.WindowHandle);
        overlay.Closed += (_, _) => viewModel.EndChallenge(
            overlay.Outcome ?? ChallengeOutcome.Skipped,
            overlayViewModel.Count);
        overlay.Show();
    }

    private void ShowCalibration(object? sender, EventArgs e)
    {
        if (DataContext is not MainViewModel viewModel)
        {
            return;
        }

        viewModel.BeginCalibration();
        try
        {
            var calibrationViewModel = new CalibrationViewModel(
                () => CreatePoseSession(new PushUpDetector()),
                viewModel.CurrentCalibration,
                sounds: viewModel.Sounds);
            var window = new CalibrationWindow(calibrationViewModel) { Owner = this };
            if (window.ShowDialog() == true && calibrationViewModel.Result is { } calibration)
            {
                viewModel.SaveCalibration(calibration);
            }
        }
        finally
        {
            viewModel.EndCalibration();
        }
    }

    private static PoseVerificationSession CreatePoseSession(PushUpDetector detector) =>
        new(
            new WindowsCameraSource(),
            () => new MoveNetPoseEstimator(MoveNetPoseEstimator.DefaultModelPath),
            detector);

    private void GameProfiles_RowEditEnding(object sender, DataGridRowEditEndingEventArgs e)
    {
        if (e.EditAction == DataGridEditAction.Commit && DataContext is MainViewModel viewModel)
        {
            // The row's values are committed after this event; save once that has happened.
            Dispatcher.BeginInvoke(new Action(viewModel.SaveProfiles),
                System.Windows.Threading.DispatcherPriority.Background);
        }
    }

    private void BrowseForGame_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "Select game executable",
            Filter = "Executables (*.exe)|*.exe",
            CheckFileExists = true
        };

        if (dialog.ShowDialog() == true &&
            DataContext is MainViewModel viewModel)
        {
            viewModel.NewGamePath = dialog.FileName;
        }
    }

    private System.Windows.Threading.DispatcherTimer? _copiedNoticeTimer;

    /// <summary>Running apps: clicking a location copies the full path.</summary>
    private void CopyLocation_Click(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: Models.RunningProcessInfo { ExecutablePath: { Length: > 0 } path } })
        {
            return;
        }

        // The clipboard can be briefly locked by another app; try a few times before giving up.
        var copied = false;
        for (var attempt = 0; attempt < 3 && !copied; attempt++)
        {
            try
            {
                Clipboard.SetText(path);
                copied = true;
            }
            catch (System.Runtime.InteropServices.COMException)
            {
                System.Threading.Thread.Sleep(50);
            }
        }

        CopiedNotice.Text = copied ? "Copied " + System.IO.Path.GetFileName(path) : "Couldn't copy; try again";
        CopiedNotice.Visibility = Visibility.Visible;
        _copiedNoticeTimer ??= CreateCopiedNoticeTimer();
        _copiedNoticeTimer.Stop();
        _copiedNoticeTimer.Start();
        e.Handled = true;
    }

    private System.Windows.Threading.DispatcherTimer CreateCopiedNoticeTimer()
    {
        var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(2.5) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            CopiedNotice.Visibility = Visibility.Hidden;
        };
        return timer;
    }

    private void Navigation_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ReferenceEquals(sender, e.Source) &&
            sender is TabControl tabControl &&
            ReferenceEquals(tabControl.SelectedItem, ProcessesTab) &&
            DataContext is MainViewModel viewModel)
        {
            viewModel.RefreshProcessesCommand.Execute(null);
        }
    }
}