using System.IO;
using Unchudification.ExerciseSystem;
using Unchudification.Services;
using Unchudification.ViewModels;

/// <summary>Checks for audio cues: files, lookup, and which cue plays when.</summary>
static class SoundTests
{
    public static void Run()
    {
        SoundFilesShipAndResolve();
        DetectorRaisesAudibleEvents();
        OverlayPlaysCues().GetAwaiter().GetResult();
        CalibrationPlaysCues().GetAwaiter().GetResult();
        if (Environment.GetEnvironmentVariable("UNCHUD_SKIP_MEDIA") != "1")
        {
            MediaPlayerOpensEveryCue();
        }
    }

    /// <summary>Opens (without playing) each cue in WPF's MediaPlayer to prove it decodes.</summary>
    private static void MediaPlayerOpensEveryCue()
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                foreach (var cue in Enum.GetValues<SoundCue>())
                {
                    var path = Path.Combine(SoundService.BuiltInSoundDirectory, SoundService.FileNameFor(cue));
                    var player = new System.Windows.Media.MediaPlayer { Volume = 0 };
                    var frame = new System.Windows.Threading.DispatcherFrame();
                    string? error = null;
                    player.MediaOpened += (_, _) => frame.Continue = false;
                    player.MediaFailed += (_, args) =>
                    {
                        error = args.ErrorException.Message;
                        frame.Continue = false;
                    };
                    var timeout = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
                    timeout.Tick += (_, _) =>
                    {
                        error ??= "timed out";
                        frame.Continue = false;
                    };
                    timeout.Start();
                    player.Open(new Uri(path));
                    System.Windows.Threading.Dispatcher.PushFrame(frame);
                    timeout.Stop();
                    Check(error is null && player.NaturalDuration.HasTimeSpan &&
                          player.NaturalDuration.TimeSpan > TimeSpan.Zero &&
                          player.NaturalDuration.TimeSpan < TimeSpan.FromSeconds(2),
                        $"MediaPlayer could not open {path}: {error ?? "no duration"}.");
                    player.Close();
                }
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
            throw new InvalidOperationException("Sound playback check failed.", failure);
        }
    }

    private static void SoundFilesShipAndResolve()
    {
        foreach (var cue in Enum.GetValues<SoundCue>())
        {
            var path = Path.Combine(SoundService.BuiltInSoundDirectory, SoundService.FileNameFor(cue));
            Check(File.Exists(path), $"Placeholder sound {path} should be copied to the output folder.");
            var header = File.ReadAllBytes(path).AsSpan(0, 36);
            Check(header[..4].SequenceEqual("RIFF"u8) && header[8..12].SequenceEqual("WAVE"u8) &&
                  BitConverter.ToInt16(header[20..22]) == 1 && BitConverter.ToInt16(header[34..36]) == 16,
                $"{path} should be a 16-bit PCM WAV file.");
        }

        var directory = Path.Combine(Path.GetTempPath(), "unchud-sounds-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(directory);
            var overridePath = Path.Combine(directory, SoundService.FileNameFor(SoundCue.RepetitionCounted));
            File.WriteAllBytes(overridePath, File.ReadAllBytes(
                Path.Combine(SoundService.BuiltInSoundDirectory, SoundService.FileNameFor(SoundCue.RepetitionCounted))));
            var service = new SoundService(directory, SoundService.BuiltInSoundDirectory);
            Check(service.ResolvePath(SoundCue.RepetitionCounted) == overridePath,
                "A user sound file should override the built-in placeholder.");
            Check(service.ResolvePath(SoundCue.PositionUp)!.StartsWith(SoundService.BuiltInSoundDirectory, StringComparison.OrdinalIgnoreCase),
                "Cues without an override should fall back to the built-in file.");
            Check(new SoundService(directory).ResolvePath(SoundCue.PositionUp) is null,
                "A missing sound should resolve to nothing (and be skipped silently).");
            service.Volume = 3;
            Check(service.Volume == 1, "Volume should be clamped to 0-1.");
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private static void DetectorRaisesAudibleEvents()
    {
        var detector = new PushUpDetector();
        var events = new List<PushUpEvent>();
        void Feed(double angle, int frames)
        {
            for (var i = 0; i < frames; i++)
            {
                var pushUpEvent = detector.Process(ArmAt(angle)).Event;
                if (pushUpEvent != PushUpEvent.None)
                {
                    events.Add(pushUpEvent);
                }
            }
        }

        Feed(175, 4);
        Feed(80, 4);
        Feed(175, 4);
        Check(events.SequenceEqual(new[] { PushUpEvent.ReachedUp, PushUpEvent.ReachedDown, PushUpEvent.Counted }),
            $"A push-up should sound up, down, counted (got {string.Join(", ", events)}).");

        events.Clear();
        Feed(118, 4); // A half push-up: clearly below the top, never reaching the bottom.
        Feed(175, 4);
        Check(events.SequenceEqual(new[] { PushUpEvent.Declined }),
            $"A half push-up should be declined (got {string.Join(", ", events)}).");

        events.Clear();
        Feed(165, 4); // Small wobble at the top is not a push-up attempt.
        Feed(175, 4);
        Check(events.Count == 0, "Small movement at the top should stay silent.");
    }

    private static async Task OverlayPlaysCues()
    {
        var now = DateTimeOffset.UtcNow;
        var request = new ChallengeRequest("Game", "Death", 2, 1, IntPtr.Zero, now, false);
        var sounds = new RecordingSounds();
        var manual = new ChallengeOverlayViewModel(request, () => now, sounds: sounds);
        await manual.BeginAsync();
        manual.CountRepetition();
        manual.CountRepetition();
        now = now.AddSeconds(1);
        manual.CountRepetition();
        Check(sounds.Played.SequenceEqual(new[]
            {
                SoundCue.ChallengeStarted, SoundCue.RepetitionCounted,
                SoundCue.RepetitionDeclined, SoundCue.ChallengeCompleted
            }),
            $"Manual challenge cues were {string.Join(", ", sounds.Played)}.");

        var cameraSounds = new RecordingSounds();
        var camera = new PoseTests.FakeCamera();
        var withCamera = new ChallengeOverlayViewModel(
            request,
            () => now,
            () => new PoseVerificationSession(camera, () => new PoseTests.ScriptedEstimator(Array.Empty<Pose>())),
            cameraSounds);
        await withCamera.BeginAsync();
        withCamera.CountRepetition(); // Space while the camera counts.
        withCamera.ApplyPushUpEvent(PushUpEvent.ReachedUp);
        withCamera.ApplyPushUpEvent(PushUpEvent.ReachedDown);
        withCamera.ApplyPushUpEvent(PushUpEvent.Declined);
        withCamera.ApplyPushUpEvent(PushUpEvent.Counted);
        Check(withCamera.Count == 1, "A counted event should count a push-up.");
        Check(cameraSounds.Played.SequenceEqual(new[]
            {
                SoundCue.ChallengeStarted, SoundCue.RepetitionDeclined, SoundCue.PositionUp,
                SoundCue.PositionDown, SoundCue.RepetitionDeclined, SoundCue.RepetitionCounted
            }),
            $"Camera challenge cues were {string.Join(", ", cameraSounds.Played)}.");
        withCamera.Skip();
    }

    private static async Task CalibrationPlaysCues()
    {
        var sounds = new RecordingSounds();
        var viewModel = new CalibrationViewModel(
            () => new PoseVerificationSession(new PoseTests.FakeCamera(), () => new PoseTests.ScriptedEstimator(Array.Empty<Pose>())),
            sounds: sounds);
        await viewModel.StartAsync();
        for (var i = 0; i < CalibrationViewModel.RequiredVisibleFrames; i++)
        {
            viewModel.ProcessUpdate(Update(170));
        }

        foreach (var angle in new double[] { 170, 120, 85, 80, 120, 170, 120, 85, 80, 120, 170, 120, 85, 80, 120, 170 })
        {
            viewModel.ProcessUpdate(Update(angle));
        }

        Check(viewModel.Step == CalibrationStep.Succeeded, "Calibration should succeed.");
        Check(sounds.Played.SequenceEqual(new[]
            {
                SoundCue.PositionUp,
                SoundCue.PositionDown, SoundCue.RepetitionCounted,
                SoundCue.PositionDown, SoundCue.RepetitionCounted,
                SoundCue.PositionDown, SoundCue.CalibrationSucceeded
            }),
            $"Calibration cues were {string.Join(", ", sounds.Played)}.");

        var failSounds = new RecordingSounds();
        var failing = new CalibrationViewModel(
            () => new PoseVerificationSession(
                new PoseTests.FakeCamera { FailOnStart = true },
                () => new PoseTests.ScriptedEstimator(Array.Empty<Pose>())),
            sounds: failSounds);
        await failing.StartAsync();
        Check(failSounds.Played.SequenceEqual(new[] { SoundCue.CalibrationFailed }),
            "A failed calibration should play the failure cue.");
    }

    private static PushUpUpdate Update(double angle) => new(false, PushUpPhase.Unknown, angle, string.Empty);

    private static Pose ArmAt(double angle)
    {
        var radians = angle * Math.PI / 180;
        var points = new PoseKeypoint[Pose.KeypointCount];
        points[(int)BodyPart.LeftShoulder] = new(100, 100, 0.9f);
        points[(int)BodyPart.LeftElbow] = new(100, 150, 0.9f);
        points[(int)BodyPart.LeftWrist] = new(
            (float)(100 + (50 * Math.Sin(radians))),
            (float)(150 - (50 * Math.Cos(radians))),
            0.9f);
        return new Pose(points);
    }

    private static void Check(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
    }

    private sealed class RecordingSounds : ISoundService
    {
        public List<SoundCue> Played { get; } = new();
        public bool Enabled { get; set; } = true;
        public double Volume { get; set; } = 1;
        public void Play(SoundCue cue) => Played.Add(cue);
    }
}
