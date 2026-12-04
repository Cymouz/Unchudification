using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using Unchudification;
using Unchudification.Models;
using Unchudification.Services;
using Unchudification.ViewModels;

/// <summary>Start with Windows, tray behaviour settings, first-run guidance, and main window layout.</summary>
static class UsabilityTests
{
    public static void Run()
    {
        StartupRegistrationUsesItsOwnKey();
        RunOnSta(SettingsAndGuidance);
        RunOnSta(TrayIconCreatesAndRemoves);
        RunOnSta(AccentFollowsWindows);
        RunOnSta(() => RenderMainWindowTabs(Environment.GetEnvironmentVariable("UNCHUD_MAIN_PNG")));
    }

    private static void AccentFollowsWindows()
    {
        var accent = Unchudification.Themes.WindowsAccentColors.ReadAccent();
        var theme = (ResourceDictionary)Application.LoadComponent(new Uri("/Unchudification;component/Themes/Theme.xaml", UriKind.Relative));
        Check(theme["AccentBrush"] is SolidColorBrush brush && brush.Color == accent, "The theme accent should be the Windows accent colour.");

        // A primary button picks the accent up through DynamicResource.
        var button = new Button { Style = (Style)theme["AccentButtonStyle"], Content = "Go" };
        button.Resources.MergedDictionaries.Add(theme);
        button.Measure(new Size(200, 50));
        Check(button.Background is SolidColorBrush fill && fill.Color == accent, "Accent buttons should use the Windows accent colour.");

        var text = (Color)ColorConverter.ConvertFromString("#1A1A1A");
        Check(Unchudification.Themes.WindowsAccentColors.TextOn(Color.FromRgb(0x99, 0xEB, 0xFF)) == text, "Light accents need dark text.");
        Check(Unchudification.Themes.WindowsAccentColors.TextOn(Color.FromRgb(0x00, 0x3E, 0x92)) == Colors.White, "Dark accents need white text.");
        var grey = Unchudification.Themes.WindowsAccentColors.Readable(Color.FromRgb(0x59, 0x59, 0x59));
        Check(grey.R > 0x90, $"A dark grey accent should be lightened for text (got {grey}).");
        var light = Color.FromRgb(0x99, 0xEB, 0xFF);
        Check(Unchudification.Themes.WindowsAccentColors.Readable(light) == light, "Readable accents should be left alone.");
    }

    private static void StartupRegistrationUsesItsOwnKey()
    {
        // A scratch key: tests must never change whether the real app starts with Windows.
        var keyPath = @"Software\Unchudification-Tests\" + Guid.NewGuid().ToString("N");
        try
        {
            var exe = @"C:\Program Files\Unchudification\Unchudification.exe";
            var registration = new StartupRegistration(keyPath, exe);
            Check(!registration.IsEnabled, "A missing startup entry should read as off.");
            Check(registration.TrySetEnabled(true) && registration.IsEnabled, "Turning startup on should write the entry.");
            using (var key = Registry.CurrentUser.OpenSubKey(keyPath))
            {
                Check(key?.GetValue(StartupRegistration.ValueName) as string == "\"" + exe + "\" --minimized",
                    "The startup entry should quote the path and start in the tray.");
            }

            var otherCopy = new StartupRegistration(keyPath, @"D:\Old\Unchudification.exe");
            Check(!otherCopy.IsEnabled, "An entry for another copy of the app should read as off for this copy.");

            using (var key = Registry.CurrentUser.CreateSubKey(keyPath))
            {
                key.SetValue(StartupRegistration.ValueName, "\"\"\"<bad>");
            }

            Check(!registration.IsEnabled, "A hand-edited, invalid entry should read as off, not crash.");
            Check(registration.TrySetEnabled(false) && !registration.IsEnabled, "Turning startup off should delete the entry.");
            Check(registration.TrySetEnabled(false), "Turning off an entry that is already gone should succeed.");
            Check(!new StartupRegistration(keyPath, string.Empty).TrySetEnabled(true),
                "Without an executable path there is nothing to register.");
        }
        finally
        {
            Registry.CurrentUser.DeleteSubKeyTree(@"Software\Unchudification-Tests", throwOnMissingSubKey: false);
        }
    }

    private static void SettingsAndGuidance()
    {
        var folder = Path.Combine(Path.GetTempPath(), "unchud-usability-" + Guid.NewGuid().ToString("N"));
        var keyPath = @"Software\Unchudification-Tests\" + Guid.NewGuid().ToString("N");
        try
        {
            var settingsPath = Path.Combine(folder, "settings.json");
            var registration = new StartupRegistration(keyPath, @"C:\Apps\Unchudification.exe");
            using (var viewModel = CreateViewModel(new ListStore(), settingsPath, registration))
            {
                Check(viewModel.ShowGettingStarted, "With no games, the getting-started steps should show.");
                Check(viewModel.CloseToTray, "Closing to the tray should be on by default so monitoring keeps running.");
                Check(viewModel.CanStartWithWindows && !viewModel.StartWithWindows, "Start with Windows should be offered and off by default.");

                viewModel.StartWithWindows = true;
                Check(registration.IsEnabled && viewModel.StartWithWindows, "The Start with Windows box should write the registry entry.");
                viewModel.StartWithWindows = false;
                Check(!registration.IsEnabled, "Clearing the box should remove the registry entry.");

                viewModel.CloseToTray = false;
                Check(viewModel.TakeTrayNotice(), "The tray notice should show the first time.");
                Check(!viewModel.TakeTrayNotice(), "The tray notice should show only once.");
                Check(viewModel.TrayStatus.Contains("waiting", StringComparison.Ordinal), "The tray tooltip should say it is waiting for a game.");
                viewModel.AutomaticChallengesEnabled = false;
                Check(viewModel.TrayStatus.Contains("paused", StringComparison.Ordinal), "The tray tooltip should say when challenges are paused.");
            }

            var reloaded = new AppSettingsStore(settingsPath).Load();
            Check(!reloaded.CloseToTray && reloaded.HasSeenTrayNotice, "Tray settings should be saved.");

            var store = new ListStore(new GameProfile { Name = "Game", ExecutableName = "game.exe", ExecutablePath = @"C:\Games\game.exe" });
            using var withGame = CreateViewModel(store, settingsPath, startup: null);
            Check(!withGame.ShowGettingStarted, "The getting-started steps should hide once a game exists.");
            Check(!withGame.CanStartWithWindows, "Without a registration service the option should be hidden.");
        }
        finally
        {
            Registry.CurrentUser.DeleteSubKeyTree(@"Software\Unchudification-Tests", throwOnMissingSubKey: false);
            if (Directory.Exists(folder))
            {
                Directory.Delete(folder, recursive: true);
            }
        }
    }

    private static void TrayIconCreatesAndRemoves()
    {
        var iconPath = Path.Combine(AppContext.BaseDirectory, "Assets", "Icons", "app.ico");
        Check(File.Exists(iconPath), "The app icon should be copied next to the executable.");
        var tray = new TrayIcon("Unchudification test", iconPath);
        // Build agents may have no taskbar; then the icon simply is not shown.
        if (Environment.GetEnvironmentVariable("CI") is null)
        {
            Check(tray.IsVisible, "The tray icon should be added to the notification area.");
        }

        tray.ToolTip = "Unchudification - updated";
        tray.MenuFactory = () => [new TrayMenuItem("Open", () => { }), TrayMenuItem.Separator, new TrayMenuItem("Exit", () => { })];
        tray.Dispose();
        tray.Dispose();
        Check(!tray.IsVisible, "Disposing should remove the tray icon.");
    }

    /// <summary>
    /// Builds the real main window XAML with fake services and lays out every tab, so a
    /// broken binding, style or resource fails here. With UNCHUD_MAIN_PNG set to a folder,
    /// each tab is also saved as a PNG for visual review.
    /// </summary>
    private static void RenderMainWindowTabs(string? folder)
    {
        foreach (var withGames in new[] { false, true })
        {
            var settingsFolder = Path.Combine(Path.GetTempPath(), "unchud-render-" + Guid.NewGuid().ToString("N"));
            try
            {
                var store = withGames
                    ? new ListStore(
                        new GameProfile { Name = "Elden Ring", ExecutableName = "eldenring.exe", ExecutablePath = @"C:\Games\ELDEN RING\Game\eldenring.exe", PushUpTarget = 10 },
                        new GameProfile { Name = "Hades II", ExecutableName = "Hades2.exe", ExecutablePath = @"C:\Games\Hades II\Ship\Hades2.exe", PushUpTarget = 5, IsEnabled = false })
                    : new ListStore();
                using var viewModel = CreateViewModel(store, Path.Combine(settingsFolder, "settings.json"), new StartupRegistration(@"Software\Unchudification-Tests\render", @"C:\Apps\Unchudification.exe"));
                var capture = new BlankCapture();
                var coordinator = new GameRecognitionCoordinator(capture, RecognitionStrategies.CreateDefault()) { ShortCircuitRules = false };
                var diagnostics = new DiagnosticsViewModel(viewModel.Profiles, new NoWindow(), coordinator);
                var editor = new ProfileEditorViewModel(viewModel.Profiles, store, new NoWindow(), capture, coordinator);
                var window = new MainWindow(viewModel, diagnostics, editor);

                // Render the window's content outside a shown window: move it into a host that
                // carries the window's resources, so implicit styles still apply.
                var content = (FrameworkElement)window.Content;
                window.Content = null;
                var host = new Border
                {
                    Background = window.Background,
                    Child = content,
                    Width = window.Width,
                    Height = window.Height,
                    Resources = window.Resources,
                    DataContext = window.DataContext, // inherited from the window before
                };
                TextElement.SetForeground(host, window.Foreground);
                TextElement.SetFontFamily(host, window.FontFamily);
                TextElement.SetFontSize(host, window.FontSize);

                var tabs = Descendants(host).OfType<TabControl>().FirstOrDefault() ?? FindTabControl(content);
                Check(tabs is not null, "The main window should contain the navigation tabs.");
                for (var index = 0; index < tabs!.Items.Count; index++)
                {
                    if (tabs.Items[index] is TabItem { IsEnabled: false })
                    {
                        continue; // navigation group caption, not a page
                    }

                    tabs.SelectedIndex = index;
                    // Two passes with queued work run in between: DataGrid sizes its star
                    // columns in a deferred step after the first layout.
                    for (var pass = 0; pass < 2; pass++)
                    {
                        host.Measure(new Size(host.Width, host.Height));
                        host.Arrange(new Rect(0, 0, host.Width, host.Height));
                        host.UpdateLayout();
                        System.Windows.Threading.Dispatcher.CurrentDispatcher.Invoke(
                            () => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                    }
                    var header = ((TabItem)tabs.Items[index]).Header?.ToString() ?? index.ToString();

                    if (index == 0)
                    {
                        var guide = Descendants(host).OfType<TextBlock>().FirstOrDefault(text => text.Text == "Getting started");
                        Check(guide is not null && IsShown(guide) == !withGames,
                            withGames ? "Getting started should hide when games exist." : "Getting started should show with no games.");
                    }

                    if (!string.IsNullOrWhiteSpace(folder))
                    {
                        Directory.CreateDirectory(folder);
                        var bitmap = new RenderTargetBitmap((int)host.Width, (int)host.Height, 96, 96, PixelFormats.Pbgra32);
                        bitmap.Render(host);
                        var encoder = new PngBitmapEncoder();
                        encoder.Frames.Add(BitmapFrame.Create(bitmap));
                        using var stream = File.Create(Path.Combine(folder, $"main-{(withGames ? "games" : "empty")}-{index}-{header.Replace(' ', '-')}.png"));
                        encoder.Save(stream);
                    }

                    if (!withGames)
                    {
                        break; // Only the Games tab differs when there are no games.
                    }
                }
            }
            finally
            {
                Registry.CurrentUser.DeleteSubKeyTree(@"Software\Unchudification-Tests", throwOnMissingSubKey: false);
                if (Directory.Exists(settingsFolder))
                {
                    Directory.Delete(settingsFolder, recursive: true);
                }
            }
        }
    }

    /// <summary>The render never goes online.</summary>
    private sealed class OfflineHandler : System.Net.Http.HttpMessageHandler
    {
        protected override Task<System.Net.Http.HttpResponseMessage> SendAsync(
            System.Net.Http.HttpRequestMessage request, CancellationToken cancellationToken) =>
            throw new System.Net.Http.HttpRequestException("offline");
    }

    private static TabControl? FindTabControl(DependencyObject root) =>
        LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>()
            .Select(child => child as TabControl ?? FindTabControl(child))
            .FirstOrDefault(found => found is not null);

    private static MainViewModel CreateViewModel(IGameProfileStore store, string settingsPath, StartupRegistration? startup)
    {
        var capture = new BlankCapture();
        return new MainViewModel(
            new NoProcesses(),
            store,
            new IdleMonitor(),
            new BackgroundRecognitionMonitor(
                new GameRecognitionCoordinator(capture, RecognitionStrategies.CreateDefault()),
                new NoWindow(),
                useTimer: false),
            new ChallengeManager(),
            new AppSettingsStore(settingsPath),
            startupRegistration: startup,
            updateService: new UpdateService(new OfflineHandler(), Path.Combine(Path.GetDirectoryName(settingsPath)!, "Updates"), new Version(0, 1, 1)));
    }

    private static bool IsShown(DependencyObject? element)
    {
        for (; element is not null; element = VisualTreeHelper.GetParent(element))
        {
            if (element is UIElement { Visibility: not Visibility.Visible })
            {
                return false;
            }
        }

        return true;
    }

    private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
        {
            var child = VisualTreeHelper.GetChild(root, index);
            yield return child;
            foreach (var descendant in Descendants(child))
            {
                yield return descendant;
            }
        }
    }

    private static void RunOnSta(Action action)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                action();
            }
            catch (Exception exception)
            {
                failure = exception;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (failure is not null)
        {
            throw new InvalidOperationException("UI check failed: " + failure.Message, failure);
        }
    }

    private static void Check(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
    }

    private sealed class ListStore(params GameProfile[] profiles) : IGameProfileStore
    {
        public IReadOnlyList<GameProfile> Load() => profiles;
        public void Save(IEnumerable<GameProfile> saved) { }
    }

    private sealed class NoProcesses : IProcessDiscoveryService
    {
        public IReadOnlyList<RunningProcessInfo> GetRunningProcesses() => [];
    }

    private sealed class IdleMonitor : IConfiguredGameMonitor
    {
        public event EventHandler<GameProcessChangedEventArgs>? GameProcessChanged { add { } remove { } }
        public event EventHandler<GameProcessMonitorErrorEventArgs>? MonitoringError { add { } remove { } }
        public void SetProfiles(IEnumerable<GameProfile> profiles) { }
        public void Dispose() { }
    }

    private sealed class NoWindow : IGameWindowLocator, IProcessWindowResolver
    {
        public GameWindowLookupResult FindWindow(GameProfile profile) => new(false, null, IntPtr.Zero, "Not running.");
        public IntPtr Resolve(int processId, bool foregroundOnly) => IntPtr.Zero;
    }

    private sealed class BlankCapture : IScreenCaptureService
    {
        public CapturedFrame CaptureWindow(IntPtr windowHandle) => new(16, 16, new byte[16 * 16 * 4]);
    }
}
