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
        RunOnSta(() => DetectionPageShowsWhatEachCheckLooksAt(Environment.GetEnvironmentVariable("UNCHUD_MAIN_PNG")));
    }

    /// <summary>
    /// The Detection page keeps the death screen a profile was made from and, when a check is
    /// selected, highlights its area (and for a color check, the pixels it counts). Rendered at
    /// the default and a large window size; the page must use the extra room.
    /// </summary>
    private static void DetectionPageShowsWhatEachCheckLooksAt(string? folder)
    {
        var temp = Path.Combine(Path.GetTempPath(), "unchud-detection-" + Guid.NewGuid().ToString("N"));
        try
        {
            // A dark game screen with white "Killed by" text in the top right, like Hunt's.
            const int width = 1280, height = 720;
            var visual = new DrawingVisual();
            using (var context = visual.RenderOpen())
            {
                context.DrawRectangle(new SolidColorBrush(Color.FromRgb(38, 34, 30)), null, new Rect(0, 0, width, height));
                context.DrawRectangle(new SolidColorBrush(Color.FromRgb(70, 52, 40)), null, new Rect(0, 420, width, 300));
                var text = new FormattedText("Killed by", System.Globalization.CultureInfo.InvariantCulture,
                    FlowDirection.LeftToRight, new Typeface("Segoe UI Semibold"), 30, Brushes.White, 1.0);
                context.DrawText(text, new Point(1045, 135));
            }

            var rendered = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
            rendered.Render(visual);
            var pixels = new byte[width * height * 4];
            rendered.CopyPixels(pixels, width * 4, 0);
            var frame = new CapturedFrame(width, height, pixels);

            var region = new NormalizedRegion { X = 0.804, Y = 0.176, Width = 0.116, Height = 0.07 };
            var game = new GameProfile
            {
                Name = "Hunt", ExecutableName = "HuntGame.exe", ExecutablePath = @"D:\Games\Hunt\HuntGame.exe", PushUpTarget = 10,
                Recognition = new RecognitionProfile
                {
                    DisplayModes = { new RecognitionDisplayMode { Regions = { ["text-1"] = region } } },
                    Events =
                    {
                        new RecognitionEventProfile
                        {
                            Id = "killed-by", Name = "\"Killed by\" screen", RequireAllRules = true,
                            Rules =
                            {
                                new RecognitionRuleProfile { Strategy = ColorRegionRecognitionStrategy.Id, RegionId = "text-1", ValueMinimum = 0.4, MinimumCoverage = 0.021 },
                                new RecognitionRuleProfile { Strategy = OcrTextRecognitionStrategy.Id, RegionId = "text-1", MinimumSimilarity = 0.75, Phrases = ["Killed by"] }
                            }
                        }
                    }
                }
            };

            var samples = new ProfileSampleStore(Path.Combine(temp, "Samples"));
            Check(samples.Save(game, frame), "The death screen sample should be saved.");
            var loaded = samples.TryLoad(game);
            Check(loaded is not null && loaded.Width == width && loaded.BgraPixels.Span.SequenceEqual(frame.BgraPixels.Span),
                "The saved sample should come back pixel for pixel.");

            var store = new ListStore(game);
            using var viewModel = CreateViewModel(store, Path.Combine(temp, "settings.json"), null);
            var capture = new BlankCapture();
            var coordinator = new GameRecognitionCoordinator(capture, RecognitionStrategies.CreateDefault()) { ShortCircuitRules = false };
            var editor = new ProfileEditorViewModel(viewModel.Profiles, store, new NoWindow(), capture, coordinator, samples);
            editor.SelectedProfile = viewModel.Profiles[0];
            Check(editor.IsFrameCaptured && editor.FrameWidth == width && editor.Status.Contains("made from"),
                "Opening a game with a profile should show the death screen it was made from.");

            editor.SelectedRule = editor.Rules.First(rule => rule.Model.Strategy == OcrTextRecognitionStrategy.Id);
            Check(editor.SelectedAreaSummary.Contains("Killed by") && editor.RegionOverlays.Single().IsSelected &&
                  editor.RegionOverlays.Single().Mask is null,
                $"Selecting the text check should highlight its area and say what it reads ({editor.SelectedAreaSummary}).");
            Check(editor.Rules.Select(rule => rule.Details).SequenceEqual(new[] { "Bright pixels (40%+ brightness)", "Text \"Killed by\"" }),
                "The area list should say what each check looks for: " + string.Join(" | ", editor.Rules.Select(rule => rule.Details)));
            var textSummary = editor.SelectedAreaSummary;

            editor.SelectedRule = editor.Rules.First(rule => rule.Model.Strategy == ColorRegionRecognitionStrategy.Id);
            Check(editor.RegionOverlays.Single().Mask is BitmapSource { PixelWidth: > 0 } &&
                  editor.SelectedAreaSummary.Contains("Highlighted pixels match"),
                $"Selecting the color check should paint the pixels it counts ({editor.SelectedAreaSummary}).");

            foreach (var (windowWidth, windowHeight, name) in new[] { (1100, 700, "default"), (1700, 1050, "large") })
            {
                foreach (var (strategy, label) in new[] { (ColorRegionRecognitionStrategy.Id, "color"), (OcrTextRecognitionStrategy.Id, "text") })
                {
                    editor.SelectedRule = editor.Rules.First(rule => rule.Model.Strategy == strategy);
                    var window = new MainWindow(viewModel, null, editor);
                    var content = (FrameworkElement)window.Content;
                    window.Content = null;
                    var host = new Border
                    {
                        Background = window.Background, Child = content, Width = windowWidth, Height = windowHeight,
                        Resources = window.Resources, DataContext = window.DataContext
                    };
                    TextElement.SetForeground(host, window.Foreground);
                    TextElement.SetFontFamily(host, window.FontFamily);
                    TextElement.SetFontSize(host, window.FontSize);
                    var tabs = (Descendants(host).OfType<TabControl>().FirstOrDefault() ?? FindTabControl(content))!;
                    tabs.SelectedItem = tabs.Items.OfType<TabItem>().First(tab => Equals(tab.Header, "Detection"));
                    Layout(host);
                    foreach (var expander in Descendants(host).OfType<Expander>().Where(e => Equals(e.Header, "Manual profile editing")))
                    {
                        expander.IsExpanded = true;
                    }

                    Layout(host);
                    if (!string.IsNullOrWhiteSpace(folder))
                    {
                        Directory.CreateDirectory(folder);
                        var bitmap = new RenderTargetBitmap(windowWidth, windowHeight, 96, 96, PixelFormats.Pbgra32);
                        bitmap.Render(host);
                        var encoder = new PngBitmapEncoder();
                        encoder.Frames.Add(BitmapFrame.Create(bitmap));
                        using var stream = File.Create(Path.Combine(folder, $"detection-{name}-{label}.png"));
                        encoder.Save(stream);
                    }

                    var image = Descendants(host).OfType<Viewbox>().First();
                    Check(image.ActualWidth > (name == "large" ? 800 : 440),
                        $"The screenshot should use the room it has ({name}: {image.ActualWidth:F0} px wide).");
                    var summary = Descendants(host).OfType<TextBlock>().FirstOrDefault(t => t.Text == editor.SelectedAreaSummary);
                    Check(summary is not null && IsShown(summary), "The selected check's description should show under the screenshot.");
                    var buttons = Descendants(host).OfType<Button>().Where(b => b.Content is "Add area" or "Draw new area" or "Redraw selected" or "Delete selected").ToArray();
                    Check(buttons.Length == 4 && buttons.All(b => b.ActualWidth + b.Margin.Left + b.Margin.Right >= b.DesiredSize.Width - 1),
                        "The area buttons should keep their full width instead of being squeezed: " +
                        string.Join(", ", buttons.Select(b => $"{b.Content} {b.ActualWidth:F0}/{b.DesiredSize.Width:F0} shown {IsShown(b)}")));

                    host.Child = null;
                }
            }

            Check(textSummary.Contains("reads the text"), "The text check should be described in plain words.");
            DetectionEditsAreDeliberate(editor, viewModel, store);
        }
        finally
        {
            if (Directory.Exists(temp))
            {
                Directory.Delete(temp, recursive: true);
            }
        }
    }

    /// <summary>
    /// Edits on the Detection page only happen on purpose: dragging on the screenshot doesn't move
    /// an existing area, Save is only offered with changes, and leaving a game with unsaved edits
    /// either saves them or puts the saved version back (so a later save elsewhere can't sneak them in).
    /// </summary>
    private static void DetectionEditsAreDeliberate(ProfileEditorViewModel editor, MainViewModel viewModel, ListStore store)
    {
        var hunt = viewModel.Profiles[0];
        var other = new GameProfile { Name = "Other", ExecutableName = "Other.exe", ExecutablePath = @"D:\Games\Other.exe", PushUpTarget = 10 };
        viewModel.Profiles.Add(other);
        editor.SelectedProfile = other;
        editor.SelectedProfile = hunt;
        Check(!editor.HasUnsavedChanges && !editor.SaveProfileCommand.CanExecute(null),
            "Save edits should be unavailable while nothing has changed.");

        var original = hunt.Recognition!.DisplayModes[0].Regions["text-1"];
        var (x, y, w, h) = (original.X, original.Y, original.Width, original.Height);
        editor.SelectedRule = editor.Rules[0];
        editor.ApplyRegionSelection(0.1, 0.1, 0.2, 0.2);
        var kept = hunt.Recognition.DisplayModes[0].Regions["text-1"];
        Check(kept.X == x && kept.Y == y && kept.Width == w && kept.Height == h && editor.SelectedRule is null &&
              editor.AddRuleCommand.CanExecute(null) && !editor.HasUnsavedChanges,
            "A plain drag should mark a new area, not move the selected one.");

        editor.SelectedRule = editor.Rules[0];
        editor.RedrawAreaCommand.Execute(null);
        editor.ApplyRegionSelection(0.1, 0.1, 0.2, 0.2);
        Check(Math.Abs(hunt.Recognition.DisplayModes[0].Regions["text-1"].X - 0.1) < 1e-9 && editor.HasUnsavedChanges &&
              editor.SaveProfileCommand.CanExecute(null),
            "Redraw selected, then a drag, should move the area and offer Save edits.");
        editor.AddEventCommand.Execute(null);
        Check(hunt.Recognition.Events.Count == 2, "New recognition should be added in memory.");

        // Switching away and answering No puts the saved version back.
        var savesBefore = store.Saves;
        string? askedAbout = null;
        editor.ConfirmSaveBeforeSwitch = name => { askedAbout = name; return false; };
        editor.SelectedProfile = other;
        Check(askedAbout == "Hunt" && store.Saves == savesBefore && hunt.Recognition!.Events.Count == 1 &&
              Math.Abs(hunt.Recognition.DisplayModes[0].Regions["text-1"].X - x) < 1e-9 &&
              hunt.Recognition.DisplayModes[0].Regions.ContainsKey("TEXT-1") && editor.Status.Contains("Discarded"),
            $"Leaving with unsaved edits and choosing No should restore the saved profile ({editor.Status}).");

        // Answering Yes saves them...
        editor.SelectedProfile = hunt;
        editor.SelectedEventName = "Renamed";
        editor.ConfirmSaveBeforeSwitch = _ => true;
        editor.SelectedProfile = other;
        Check(store.Saves == savesBefore + 1 && hunt.Recognition!.Events[0].Name == "Renamed" && editor.Status.Contains("Saved"),
            $"Leaving with unsaved edits and choosing Yes should save them ({editor.Status}).");

        // ...unless they can't be saved (a recognition without areas), then the saved version comes back.
        editor.SelectedProfile = hunt;
        editor.AddEventCommand.Execute(null);
        editor.SelectedProfile = other;
        Check(store.Saves == savesBefore + 1 && hunt.Recognition!.Events.Count == 1 && editor.Status.Contains("could not be saved"),
            $"Edits that fail to save should be undone, not left half-applied ({editor.Status}).");
        editor.ConfirmSaveBeforeSwitch = null;

        // A game without a screenshot: nothing to draw on, and no description of a box that isn't shown.
        other.Recognition = new RecognitionProfile
        {
            DisplayModes = { new RecognitionDisplayMode { Regions = { ["area-1"] = new NormalizedRegion { X = 0.1, Y = 0.1, Width = 0.2, Height = 0.2 } } } },
            Events = { new RecognitionEventProfile { Id = "e", Name = "Game over", Rules = { new RecognitionRuleProfile { Strategy = ColorRegionRecognitionStrategy.Id, RegionId = "area-1" } } } }
        };
        editor.SelectedProfile = hunt;
        editor.SelectedProfile = other;
        Check(editor.SelectedRule is not null && !editor.IsFrameCaptured && editor.SelectedAreaSummary.Length == 0 &&
              !editor.PrepareNewRegionCommand.CanExecute(null) && !editor.RedrawAreaCommand.CanExecute(null),
            "Without a screenshot, drawing should be unavailable and no area description shown.");
        viewModel.Profiles.Remove(other);
    }

    private static void Layout(FrameworkElement host)
    {
        for (var pass = 0; pass < 3; pass++)
        {
            host.Measure(new Size(host.Width, host.Height));
            host.Arrange(new Rect(0, 0, host.Width, host.Height));
            host.UpdateLayout();
            System.Windows.Threading.Dispatcher.CurrentDispatcher.Invoke(
                () => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        }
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

                // The program path can be typed or pasted, also with the quotes "Copy as path" adds.
                var exe = Path.Combine(folder, "Fake Game", "FakeGame.exe");
                Directory.CreateDirectory(Path.GetDirectoryName(exe)!);
                File.WriteAllText(exe, "not a real program");
                viewModel.NewGameName = "Fake Game";
                viewModel.NewGamePath = Path.Combine(folder, "Fake Game", "Missing.exe");
                Check(viewModel.NewGamePathProblem.Contains("No program") && !viewModel.AddGameCommand.CanExecute(null),
                    "A path to a file that doesn't exist should be explained, not added.");
                viewModel.NewGamePath = Path.Combine(folder, "notes.txt");
                Check(viewModel.NewGamePathProblem.Contains(".exe") && !viewModel.AddGameCommand.CanExecute(null),
                    "A path that isn't an .exe should be explained.");
                viewModel.NewGamePath = $"  \"{exe}\" ";
                Check(viewModel.NewGamePathProblem.Length == 0 && viewModel.AddGameCommand.CanExecute(null),
                    $"A pasted path in quotes should be accepted ({viewModel.NewGamePathProblem}).");
                viewModel.AddGameCommand.Execute(null);
                Check(viewModel.Profiles.Count == 1 && viewModel.Profiles[0].ExecutablePath == exe &&
                      viewModel.Profiles[0].ExecutableName == "FakeGame.exe",
                    "The pasted path should be stored without quotes or spaces.");

                // Settings: change a game's push-ups with the buttons; saved right away, kept in 1-200.
                var fake = viewModel.Profiles[0];
                viewModel.MorePushUpsCommand.Execute(fake);
                viewModel.MorePushUpsCommand.Execute(fake);
                viewModel.FewerPushUpsCommand.Execute(fake);
                Check(fake.PushUpTarget == 11, $"More, more, fewer should give 11 push-ups (got {fake.PushUpTarget}).");
                fake.PushUpTarget = 0;
                Check(fake.PushUpTarget == 1 && !viewModel.FewerPushUpsCommand.CanExecute(fake),
                    "Push-ups should not go below 1.");
                fake.PushUpTarget = 999;
                Check(fake.PushUpTarget == 200 && !viewModel.MorePushUpsCommand.CanExecute(fake),
                    "Push-ups should not go above 200.");
                fake.PushUpTarget = 15;
                Check(viewModel.LastAction == "Game profiles saved.", "Changing push-ups should save straight away.");
                viewModel.Profiles.Clear();
                viewModel.SaveProfiles();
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
        public int Saves { get; private set; }
        public void Save(IEnumerable<GameProfile> saved) => Saves++;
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
