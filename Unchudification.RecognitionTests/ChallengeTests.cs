using System.IO;
using Unchudification.ExerciseSystem;
using Unchudification.Models;
using Unchudification.Services;
using Unchudification.ViewModels;
using Unchudification.Views;

/// <summary>Checks for the detection â†’ challenge lifecycle that run without a real game or UI.</summary>
static class ChallengeTests
{
    public static void Run()
    {
        PushUpCounterChecks();
        ChallengeManagerChecks();
        OverlayViewModelChecks();
        BackgroundMonitorChecks();
        DetectionIsQuickAndOnSchedule();
        BackgroundMonitorSoak();
        BackgroundMonitorWarnsAboutBlankCaptures();
        ProfileStoreChecks();
        SettingsStoreChecks();
        var overlayPng = Environment.GetEnvironmentVariable("UNCHUD_OVERLAY_PNG");
        RunOnStaThread(() => OverlayRenderCheck(overlayPng, withCamera: false));
        RunOnStaThread(() => OverlayRenderCheck(
            string.IsNullOrWhiteSpace(overlayPng) ? null : Path.ChangeExtension(overlayPng, null) + "-camera.png", withCamera: true));
    }

    /// <summary>Loads the overlay XAML and renders it; optionally writes a PNG for visual review.</summary>
    private static void OverlayRenderCheck(string? pngPath, bool withCamera)
    {
        var request = new ChallengeRequest("Example Game", "Death screen", 10, 1, IntPtr.Zero, DateTimeOffset.UtcNow, false);
        var now = DateTimeOffset.UtcNow;
        var viewModel = new ChallengeOverlayViewModel(request, () => now);
        for (var i = 0; i < 3; i++)
        {
            viewModel.CountRepetition();
            now = now.AddSeconds(1);
        }

        if (withCamera)
        {
            viewModel.ShowCameraForReview(StandInCameraPicture(), "Good form. Go all the way down.");
        }

        var window = new ChallengeOverlayWindow(viewModel, IntPtr.Zero);
        var content = (System.Windows.FrameworkElement)window.Content;
        window.Content = null;
        var host = new System.Windows.Controls.Border
        {
            Background = window.Background,
            Child = content,
            DataContext = viewModel,
            Width = 1280,
            Height = 720
        };
        host.Resources.MergedDictionaries.Add(window.Resources);
        // The overlay must stay see-through so the game remains visible behind it.
        Check(window.Background is System.Windows.Media.SolidColorBrush { Color.A: < 0xB0 },
            "The overlay background should be semi-transparent.");

        // A bright stand-in "game" behind the overlay, so the screenshot shows the transparency.
        var game = new System.Windows.Controls.Grid
        {
            Width = 1280,
            Height = 720,
            Background = new System.Windows.Media.LinearGradientBrush(
                System.Windows.Media.Color.FromRgb(120, 190, 240), System.Windows.Media.Color.FromRgb(70, 140, 60), 90),
        };
        game.Children.Add(new System.Windows.Shapes.Ellipse
        {
            Width = 140, Height = 140, Fill = System.Windows.Media.Brushes.Gold,
            HorizontalAlignment = System.Windows.HorizontalAlignment.Left,
            VerticalAlignment = System.Windows.VerticalAlignment.Top,
            Margin = new System.Windows.Thickness(120, 70, 0, 0),
        });
        game.Children.Add(new System.Windows.Controls.TextBlock
        {
            Text = "YOU DIED", FontSize = 64, FontWeight = System.Windows.FontWeights.Bold,
            Foreground = System.Windows.Media.Brushes.DarkRed,
            HorizontalAlignment = System.Windows.HorizontalAlignment.Center,
            VerticalAlignment = System.Windows.VerticalAlignment.Center,
        });
        game.Children.Add(host);
        game.Measure(new System.Windows.Size(1280, 720));
        game.Arrange(new System.Windows.Rect(0, 0, 1280, 720));
        game.UpdateLayout();
        var bitmap = new System.Windows.Media.Imaging.RenderTargetBitmap(
            1280, 720, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
        bitmap.Render(game);
        Check(viewModel.ProgressText == "3 / 10", "Overlay should show progress.");
        Check(viewModel.Tally.Count == 10 && viewModel.Tally.Count(done => done) == 3, "Overlay should show one tally mark per push-up.");
        if (!string.IsNullOrWhiteSpace(pngPath))
        {
            var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
            encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bitmap));
            using var stream = File.Create(pngPath);
            encoder.Save(stream);
        }

        window.Close();
    }

    /// <summary>A still "webcam" picture: a room and a stick figure in the push-up position.</summary>
    private static System.Windows.Media.Imaging.WriteableBitmap StandInCameraPicture()
    {
        var visual = new System.Windows.Media.DrawingVisual();
        using (var context = visual.RenderOpen())
        {
            context.DrawRectangle(new System.Windows.Media.LinearGradientBrush(
                System.Windows.Media.Color.FromRgb(92, 88, 80), System.Windows.Media.Color.FromRgb(48, 44, 40), 90), null,
                new System.Windows.Rect(0, 0, 640, 480));
            context.DrawRectangle(new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(70, 58, 46)), null,
                new System.Windows.Rect(0, 380, 640, 100));
            var bone = new System.Windows.Media.Pen(new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(108, 203, 139)), 5);
            var points = new System.Windows.Point[] { new(150, 300), new(250, 318), new(380, 345), new(500, 372), new(165, 340), new(170, 382) };
            context.DrawLine(bone, points[0], points[1]);
            context.DrawLine(bone, points[1], points[2]);
            context.DrawLine(bone, points[2], points[3]);
            context.DrawLine(bone, points[1], points[4]);
            context.DrawLine(bone, points[4], points[5]);
            foreach (var point in points)
            {
                context.DrawEllipse(System.Windows.Media.Brushes.White, null, point, 6, 6);
            }

            context.DrawEllipse(System.Windows.Media.Brushes.White, null, new System.Windows.Point(118, 290), 16, 16);
        }

        var target = new System.Windows.Media.Imaging.RenderTargetBitmap(640, 480, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
        target.Render(visual);
        return new System.Windows.Media.Imaging.WriteableBitmap(target);
    }

    private static void RunOnStaThread(Action action)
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
            throw new InvalidOperationException("Overlay render check failed.", failure);
        }
    }

    private static void PushUpCounterChecks()
    {
        var start = DateTimeOffset.UtcNow;
        var counter = new PushUpCounter(3, TimeSpan.FromMilliseconds(500));
        Check(counter.TryRecordRepetition(start), "First repetition should count.");
        Check(!counter.TryRecordRepetition(start.AddMilliseconds(100)), "Rapid repeat input should be ignored.");
        Check(counter.TryRecordRepetition(start.AddMilliseconds(600)), "Spaced repetition should count.");
        Check(counter.TryRecordRepetition(start.AddMilliseconds(1200)), "Third repetition should count.");
        Check(counter.IsComplete && counter.Remaining == 0, "Counter should complete at its target.");
        Check(!counter.TryRecordRepetition(start.AddSeconds(5)), "A completed counter should not exceed its target.");
    }

    private static void ChallengeManagerChecks()
    {
        var now = DateTimeOffset.UtcNow;
        var manager = new ChallengeManager(() => now) { GracePeriod = TimeSpan.FromSeconds(20) };
        var started = 0;
        var ended = 0;
        manager.ChallengeStarted += (_, _) => started++;
        manager.ChallengeEnded += (_, _) => ended++;

        Check(manager.TryStartFromDetection("Game", "Death", 500, 1, IntPtr.Zero, out _),
            "A detection should start a challenge.");
        Check(manager.ActiveChallenge!.Target == ChallengeManager.MaximumTarget,
            "Targets should be clamped to a sane maximum.");
        Check(!manager.TryStartFromDetection("Game", "Death", 10, 1, IntPtr.Zero, out _),
            "A second detection must not stack a challenge.");
        Check(!manager.TryStartTest("Game", 10), "A test must not start during an active challenge.");

        var result = manager.End(ChallengeOutcome.Completed, 200);
        Check(result is not null && manager.ActiveChallenge is null && ended == 1,
            "Ending should clear the active challenge.");
        Check(manager.End(ChallengeOutcome.Skipped, 0) is null, "Ending twice should be a no-op.");

        now = now.AddSeconds(5);
        Check(!manager.TryStartFromDetection("Game", "Death", 10, 1, IntPtr.Zero, out var reason) &&
              reason.Contains("grace", StringComparison.OrdinalIgnoreCase),
            "Detections during the grace period should be ignored.");
        Check(manager.TryStartTest("Game", 0), "Tests ignore the grace period.");
        Check(manager.ActiveChallenge!.Target == ChallengeManager.MinimumTarget,
            "Targets should be clamped to at least one.");
        manager.End(ChallengeOutcome.Skipped, 0);

        now = now.AddSeconds(25);
        manager.AutomaticChallengesEnabled = false;
        Check(!manager.TryStartFromDetection("Game", "Death", 10, 1, IntPtr.Zero, out _),
            "Disabled automatic challenges should not start.");
        manager.AutomaticChallengesEnabled = true;
        Check(manager.TryStartFromDetection("Game", "Death", 10, 1, IntPtr.Zero, out _),
            "Detections after the grace period should start a challenge.");
        Check(started == 3 && manager.CompletedCount == 1 && manager.SkippedCount == 1 &&
              manager.TotalRepetitions == 200,
            "Challenge statistics should be tracked.");
    }

    private static void OverlayViewModelChecks()
    {
        var now = DateTimeOffset.UtcNow;
        var request = new ChallengeRequest("Game", "Death", 2, 1, IntPtr.Zero, now, IsTest: false);
        var overlay = new ChallengeOverlayViewModel(request, () => now);
        ChallengeOutcome? outcome = null;
        var finishedCount = 0;
        overlay.Finished += (_, value) =>
        {
            outcome = value;
            finishedCount++;
        };

        overlay.CountRepetition();
        overlay.CountRepetition();
        Check(overlay.Count == 1, "Overlay should debounce repeated input.");
        now = now.AddSeconds(1);
        overlay.CountRepetition();
        Check(outcome == ChallengeOutcome.Completed && overlay.IsComplete, "Reaching the target should complete.");
        overlay.Skip();
        Check(finishedCount == 1, "Finished should be raised only once.");

        var skipped = new ChallengeOverlayViewModel(request, () => now);
        skipped.Finished += (_, value) => outcome = value;
        Check(skipped.SkipCommand.CanExecute(null), "The emergency exit must always be available.");
        skipped.SkipCommand.Execute(null);
        Check(outcome == ChallengeOutcome.Skipped, "Skip should end the challenge as skipped.");
    }

    private static void BackgroundMonitorChecks()
    {
        var now = DateTimeOffset.UtcNow;
        var capture = new QueueCapture(Frame(red: true), Frame(red: true), Frame(red: true), Frame(red: false));
        var coordinator = new GameRecognitionCoordinator(
            capture,
            RecognitionStrategies.CreateDefault());
        var resolver = new FixedWindowResolver();
        using var monitor = new BackgroundRecognitionMonitor(coordinator, resolver, () => now, useTimer: false);
        var detections = new List<GameEventDetectedEventArgs>();
        monitor.GameEventDetected += (_, args) => detections.Add(args);

        Check(!monitor.IsRunning, "The monitor should not run without games.");
        monitor.SetGames(new[] { new MonitoredGame(new GameProfile { Name = "No recognition" }, 7) });
        Check(!monitor.IsRunning, "Games without recognition should not start the background timer.");

        monitor.SetGames(new[] { new MonitoredGame(MonitorProfile(), 7) });
        Check(monitor.IsRunning, "A running game with recognition should start the monitor.");

        monitor.RunOnce();
        Check(detections.Count == 0, "One positive sample should not confirm an event.");
        now = now.AddMilliseconds(400);
        monitor.RunOnce();
        Check(detections.Count == 1 && detections[0].ProcessId == 7 &&
              detections[0].WindowHandle == resolver.Handle,
            "Two positive samples should raise exactly one detection.");

        monitor.Pause();
        now = now.AddMilliseconds(400);
        monitor.RunOnce();
        Check(capture.Count == 2, "A paused monitor must not capture.");
        monitor.Resume();
        monitor.RunOnce();
        Check(detections.Count == 1, "A still-visible event screen should not retrigger.");

        resolver.Handle = IntPtr.Zero;
        now = now.AddMilliseconds(400);
        monitor.RunOnce();
        Check(capture.Count == 3, "No capture should happen when no suitable window exists.");

        monitor.SetGames(Array.Empty<MonitoredGame>());
        Check(!monitor.IsRunning, "The monitor should stop when the game exits.");
    }

    /// <summary>
    /// Simulates hours of monitoring (40,000 samples: repeated deaths and recoveries) and
    /// checks that every death is detected once and that managed memory stays flat.
    /// </summary>
    private static void BackgroundMonitorSoak()
    {
        var now = DateTimeOffset.UtcNow;
        var red = Frame(red: true);
        var normal = Frame(red: false);
        var sample = 0;
        var capture = new FuncCapture(() => sample++ % 20 < 4 ? red : normal);
        using var monitor = new BackgroundRecognitionMonitor(
            new GameRecognitionCoordinator(capture, RecognitionStrategies.CreateDefault()),
            new FixedWindowResolver(),
            () => now,
            useTimer: false);
        var detections = 0;
        monitor.GameEventDetected += (_, _) => detections++;
        monitor.SetGames(new[] { new MonitoredGame(MonitorProfile(), 7) });

        const int cycles = 2000; // 20 samples (8 s) each: longer than the 5 s confirmation window.
        long baseline = 0;
        var timer = System.Diagnostics.Stopwatch.StartNew();
        for (var cycle = 0; cycle < cycles; cycle++)
        {
            if (cycle == 200)
            {
                baseline = SettledMemory();
            }

            for (var i = 0; i < 20; i++)
            {
                monitor.RunOnce();
                now = now.AddMilliseconds(400);
            }
        }

        timer.Stop();
        var growth = SettledMemory() - baseline;
        Check(detections == cycles, $"Each simulated death should be detected exactly once ({detections} of {cycles}).");
        Check(growth < 2 * 1024 * 1024, $"Managed memory grew by {growth / 1024} KB during the monitoring soak.");
        Console.WriteLine(
            $"Monitoring soak: {cycles * 20} samples (~{cycles * 20 * 0.4 / 3600:F1} h simulated) in {timer.ElapsedMilliseconds} ms, " +
            $"{detections} detections, managed memory change {growth / 1024} KB.");
    }

    private static void BackgroundMonitorWarnsAboutBlankCaptures()
    {
        var now = DateTimeOffset.UtcNow;
        var blank = new CapturedFrame(8, 8, new byte[8 * 8 * 4]);
        var current = blank;
        using var monitor = new BackgroundRecognitionMonitor(
            new GameRecognitionCoordinator(new FuncCapture(() => current), RecognitionStrategies.CreateDefault()),
            new FixedWindowResolver(), () => now, useTimer: false);
        var status = string.Empty;
        monitor.StatusChanged += (_, text) => status = text;
        monitor.SetGames(new[] { new MonitoredGame(MonitorProfile(), 7) });
        for (var i = 0; i < BackgroundRecognitionMonitor.BlankFramesBeforeWarning - 1; i++)
        {
            monitor.RunOnce();
            now = now.AddMilliseconds(400);
        }

        Check(!status.Contains("blank"), "A few blank frames (e.g. a fade to black) should not warn.");
        monitor.RunOnce();
        now = now.AddMilliseconds(400);
        Check(status.Contains("blank"), "A long run of blank captures should warn the user.");
        current = Frame(red: true);
        monitor.RunOnce();
        Check(status.StartsWith("Watching"), "The warning should clear once captures show content.");
    }

    internal static long SettledMemory()
    {
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        return GC.GetTotalMemory(forceFullCollection: true);
    }

    private sealed class FuncCapture : IScreenCaptureService
    {
        private readonly Func<CapturedFrame> _next;
        public FuncCapture(Func<CapturedFrame> next) => _next = next;
        public CapturedFrame CaptureWindow(IntPtr windowHandle) => _next();
    }

    private static void ProfileStoreChecks()
    {
        var directory = Path.Combine(Path.GetTempPath(), "unchud-tests-" + Guid.NewGuid().ToString("N"));
        try
        {
            var path = Path.Combine(directory, "game-profiles.json");
            var store = new JsonGameProfileStore(path);
            var saved = 0;
            store.Saved += (_, _) => saved++;
            store.Save(new[] { new GameProfile { Name = "Saved game", PushUpTarget = 15 } });
            Check(saved == 1 && store.Load().Single().PushUpTarget == 15, "Profiles should round-trip.");
            Check(!File.Exists(path + ".tmp"), "Atomic save should not leave a temporary file.");

            var legacy = new GameProfile { Name = "Old", Recognition = new RecognitionProfile() };
            legacy.Recognition.Capture.MinimumIntervalMilliseconds = RecognitionCaptureOptions.LegacyDefaultIntervalMilliseconds;
            var custom = new GameProfile { Name = "Custom", Recognition = new RecognitionProfile() };
            custom.Recognition.Capture.MinimumIntervalMilliseconds = 700;
            store.Save(new[] { legacy, custom });
            var intervals = store.Load().Select(profile => profile.Recognition!.Capture.MinimumIntervalMilliseconds).ToArray();
            Check(intervals.SequenceEqual(new[] { RecognitionCaptureOptions.DefaultIntervalMilliseconds, 700 }),
                "The old 1.2 s default should load as the new default; other intervals are kept.");

            File.WriteAllText(path, "{ not json");
            Check(store.Load().Count == 0 && store.LastLoadWarning is not null,
                "A corrupt profile file should load as empty with a warning.");
            Check(!File.Exists(path) && Directory.GetFiles(directory, "*.corrupt-*").Length == 1,
                "A corrupt profile file should be preserved as a backup, not overwritten.");
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private static void SettingsStoreChecks()
    {
        var directory = Path.Combine(Path.GetTempPath(), "unchud-tests-" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new AppSettingsStore(Path.Combine(directory, "settings.json"));
            Check(store.Load().AutomaticChallengesEnabled, "Missing settings should use defaults.");
            store.Save(new AppSettings { AutomaticChallengesEnabled = false, GracePeriodSeconds = 99999 });
            var loaded = store.Load();
            Check(!loaded.AutomaticChallengesEnabled &&
                  loaded.GracePeriodSeconds == AppSettingsStore.MaximumGracePeriodSeconds,
                "Settings should round-trip with clamped values.");
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }

    /// <summary>
    /// Real timer, default profile settings (what automatic setup makes): how long from a death
    /// screen appearing until the challenge is raised, and how many screenshots that costs.
    /// Returns (average ms, worst ms, captures per second while nothing happens).
    /// </summary>
    public static (double Average, double Worst, double IdleRate) MeasureDetectionLatency(int deaths = 6)
    {
        var red = Frame(red: true);
        var normal = Frame(red: false);
        var dead = 0;
        var captures = 0;
        var capture = new FuncCapture(() => { Interlocked.Increment(ref captures); return Volatile.Read(ref dead) == 1 ? red : normal; });
        var profile = MonitorProfile();
        profile.Recognition!.Capture.MinimumIntervalMilliseconds = new RecognitionCaptureOptions().MinimumIntervalMilliseconds;
        profile.Recognition.Events[0].Confirmation = new RecognitionConfirmationOptions { CooldownMilliseconds = 1000 };
        using var detected = new AutoResetEvent(false);
        using var monitor = new BackgroundRecognitionMonitor(
            new GameRecognitionCoordinator(capture, RecognitionStrategies.CreateDefault()), new FixedWindowResolver());
        monitor.GameEventDetected += (_, _) => detected.Set();
        monitor.SetGames(new[] { new MonitoredGame(profile, 7) });

        var random = new Random(5);
        var latencies = new List<double>();
        var idleWatch = System.Diagnostics.Stopwatch.StartNew();
        var idleCaptures = 0;
        for (var i = 0; i < deaths; i++)
        {
            var before = Volatile.Read(ref captures);
            var wait = 3000 + random.Next(2000); // older matches leave the 4 s confirmation window
            Thread.Sleep(wait);
            idleCaptures += Volatile.Read(ref captures) - before;
            var watch = System.Diagnostics.Stopwatch.StartNew();
            Volatile.Write(ref dead, 1);
            if (!detected.WaitOne(10000))
            {
                throw new InvalidOperationException("A death screen was not detected within 10 seconds.");
            }

            latencies.Add(watch.Elapsed.TotalMilliseconds);
            Volatile.Write(ref dead, 0);
            Thread.Sleep(1300); // past the cooldown and out of the death screen
        }

        var idleSeconds = idleWatch.Elapsed.TotalSeconds - latencies.Sum() / 1000 - deaths * 1.3;
        return (latencies.Average(), latencies.Max(), idleCaptures / idleSeconds);
    }

    /// <summary>
    /// A tick a little early still captures (it used to be skipped, nearly doubling the real
    /// interval), and a first match is confirmed by a screenshot a fraction of a second later.
    /// </summary>
    private static void DetectionIsQuickAndOnSchedule()
    {
        var now = DateTimeOffset.UtcNow;
        var dead = false;
        var red = Frame(red: true);
        var normal = Frame(red: false);
        var captures = 0;
        var capture = new FuncCapture(() => { captures++; return dead ? red : normal; });
        var profile = MonitorProfile();
        profile.Recognition!.Capture.MinimumIntervalMilliseconds = RecognitionCaptureOptions.DefaultIntervalMilliseconds;
        using var monitor = new BackgroundRecognitionMonitor(
            new GameRecognitionCoordinator(capture, RecognitionStrategies.CreateDefault()), new FixedWindowResolver(), () => now, useTimer: false);
        var detections = 0;
        monitor.GameEventDetected += (_, _) => detections++;
        monitor.SetGames(new[] { new MonitoredGame(profile, 9) });

        monitor.RunOnce();
        now = now.AddMilliseconds(1990);
        monitor.RunOnce();
        Check(captures == 2, "A timer tick that arrives a few milliseconds early should still capture.");
        now = now.AddMilliseconds(300);
        monitor.RunOnce();
        Check(captures == 2, "Without a match, screenshots should stay at the capture interval.");

        now = now.AddMilliseconds(1700);
        dead = true;
        monitor.RunOnce();
        Check(captures == 3 && detections == 0, "One matching screenshot should not count yet.");
        now = now.Add(GameRecognitionCoordinator.ConfirmationDelay);
        monitor.RunOnce();
        Check(captures == 4 && detections == 1,
            "The confirming screenshot should be taken right after a match, not a full interval later.");
        now = now.Add(GameRecognitionCoordinator.ConfirmationDelay);
        monitor.RunOnce();
        Check(captures == 4, "Once confirmed, screenshots go back to the normal interval.");
    }

    private static GameProfile MonitorProfile()
    {
        var mode = new RecognitionDisplayMode { MinimumWidth = 1, MinimumHeight = 1 };
        mode.Regions.Add("banner", new NormalizedRegion { X = 0.25, Y = 0.25, Width = 0.5, Height = 0.5 });
        return new GameProfile
        {
            Name = "Monitor test",
            Recognition = new RecognitionProfile
            {
                Capture = new RecognitionCaptureOptions
                {
                    MinimumIntervalMilliseconds = 250,
                    ForegroundWindowOnly = false
                },
                DisplayModes = new List<RecognitionDisplayMode> { mode },
                Events = new List<RecognitionEventProfile>
                {
                    new()
                    {
                        Id = "death",
                        Name = "Death screen",
                        Rules = new List<RecognitionRuleProfile>
                        {
                            new()
                            {
                                RegionId = "banner",
                                HueMinimum = 350,
                                HueMaximum = 10,
                                SaturationMinimum = 0.8,
                                ValueMinimum = 0.8,
                                MinimumCoverage = 0.75
                            }
                        },
                        Confirmation = new RecognitionConfirmationOptions
                        {
                            MinimumPositiveSamples = 2,
                            SampleWindowMilliseconds = 5000,
                            CooldownMilliseconds = 1000
                        }
                    }
                }
            }
        };
    }

    private static CapturedFrame Frame(bool red)
    {
        const int size = 8;
        var pixels = new byte[size * size * 4];
        for (var y = 0; y < size; y++)
        {
            for (var x = 0; x < size; x++)
            {
                var offset = ((y * size) + x) * 4;
                var inCenter = x is >= 2 and < 6 && y is >= 2 and < 6;
                pixels[offset + (red && inCenter ? 2 : 0)] = 255;
                pixels[offset + 3] = 255;
            }
        }

        return new CapturedFrame(size, size, pixels);
    }

    private static void Check(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
    }

    private sealed class QueueCapture : IScreenCaptureService
    {
        private readonly Queue<CapturedFrame> _frames;

        public QueueCapture(params CapturedFrame[] frames) => _frames = new Queue<CapturedFrame>(frames);

        public int Count { get; private set; }

        public CapturedFrame CaptureWindow(IntPtr windowHandle)
        {
            Count++;
            return _frames.Dequeue();
        }
    }

    private sealed class FixedWindowResolver : IProcessWindowResolver
    {
        public IntPtr Handle { get; set; } = new(4242);

        public IntPtr Resolve(int processId, bool foregroundOnly) => Handle;
    }
}
