using System.Diagnostics;
using System.IO;
using Unchudification.ExerciseSystem;
using Unchudification.Services;
using Unchudification.ViewModels;

/// <summary>Checks for pose-based push-up verification.</summary>
static class PoseTests
{
    public static void Run()
    {
        DetectorCountsPushUps();
        DetectorRejectsNonPushUps();
        DetectorHandlesFootageCases();
        ReturnToTopCountsRightAway();
        SessionLifecycle().GetAwaiter().GetResult();
        OverlayFallsBackToManual().GetAwaiter().GetResult();
        RealModelSmokeTest();
        ModelLoadUnloadCycles();
        SessionStartStopCycles().GetAwaiter().GetResult();
        StopDuringModelLoad().GetAwaiter().GetResult();
    }

    private static void DetectorCountsPushUps()
    {
        var detector = new PushUpDetector();
        var reps = 0;
        // Start at the bottom: the first rise must not count (no full repetition yet).
        reps += Feed(detector, Down(), 3);
        reps += Feed(detector, Up(), 3);
        Check(reps == 0, "Rising from the start position should not count as a repetition.");

        for (var i = 0; i < 3; i++)
        {
            reps += Feed(detector, Down(), 3);
            reps += Feed(detector, Up(), 3);
        }

        Check(reps == 3, $"Three full push-ups should count three repetitions (counted {reps}).");

        // A single noisy frame must not toggle the phase.
        reps = Feed(detector, Down(), 1) + Feed(detector, Up(), 3);
        Check(reps == 0, "A one-frame dip should not count.");

        var update = detector.Process(Missing());
        Check(!update.RepetitionCompleted && update.Status.Contains("visible"),
            "Missing keypoints should ask the user to get into view.");
    }

    private static void DetectorRejectsNonPushUps()
    {
        DetectorRejectsNonPushUps(() => new PushUpDetector());
        foreach (var sensitivity in Enum.GetValues<PushUpSensitivity>())
        {
            DetectorRejectsNonPushUps(() => PushUpDetector.Create(sensitivity));
        }
    }

    private static void DetectorRejectsNonPushUps(Func<PushUpDetector> create)
    {
        var curl = create();
        var reps = 0;
        for (var i = 0; i < 3; i++)
        {
            reps += Feed(curl, StandingArmsDown(includeHip: false), 3);
            reps += Feed(curl, Curl(), 3);
        }

        Check(reps == 0, "Arm curls (wrists above elbows) should not count.");

        var standing = create();
        reps = 0;
        for (var i = 0; i < 3; i++)
        {
            reps += Feed(standing, StandingArmsDown(includeHip: true), 3);
            reps += Feed(standing, Down(hipBelowShoulder: true), 3);
        }

        Check(reps == 0, "An upright torso should not count push-ups.");
        Check(Math.Abs(PushUpDetector.Angle(new(0, 0, 1), new(0, 1, 1), new(0, 2, 1)) - 180) < 0.01 &&
              Math.Abs(PushUpDetector.Angle(new(0, 0, 1), new(0, 1, 1), new(1, 1, 1)) - 90) < 0.01,
            "Joint angles should be computed in degrees.");
    }

    private static async Task SessionLifecycle()
    {
        var camera = new FakeCamera();
        var estimator = new ScriptedEstimator(new[] { Up(), Up(), Up(), Down(), Down(), Down(), Up(), Up(), Up() });
        var session = new PoseVerificationSession(camera, () => estimator);
        var repetitions = 0;
        var processed = 0;
        using var allProcessed = new ManualResetEventSlim();
        session.RepetitionDetected += (_, _) => Interlocked.Increment(ref repetitions);
        session.FrameProcessed += (_, _) =>
        {
            if (Interlocked.Increment(ref processed) == 9)
            {
                allProcessed.Set();
            }
        };

        await session.StartAsync();
        Check(camera.Started, "Starting a session should start the camera.");
        for (var i = 0; i < 9; i++)
        {
            camera.Emit();
            // Give the worker time to take each frame; newer frames replace unprocessed ones.
            SpinWait.SpinUntil(() => Volatile.Read(ref processed) > i, TimeSpan.FromSeconds(2));
        }

        Check(allProcessed.Wait(TimeSpan.FromSeconds(5)), "The session should process camera frames.");
        Check(repetitions == 1, $"The session should report one push-up (got {repetitions}).");

        await session.DisposeAsync();
        Check(camera.Disposed && estimator.Disposed, "Disposing should release the camera and the model.");
        await session.DisposeAsync();

        var failingCamera = new FakeCamera { FailOnStart = true };
        var unusedEstimator = new ScriptedEstimator(Array.Empty<Pose>());
        var failing = new PoseVerificationSession(failingCamera, () => unusedEstimator);
        var threw = false;
        try
        {
            await failing.StartAsync();
        }
        catch (CameraUnavailableException)
        {
            threw = true;
        }

        Check(threw && failingCamera.Disposed && unusedEstimator.Disposed,
            "A camera failure should surface and still release every resource.");
    }

    private static async Task OverlayFallsBackToManual()
    {
        var request = new ChallengeRequest("Game", "Death", 5, 1, IntPtr.Zero, DateTimeOffset.UtcNow, false);
        var camera = new FakeCamera { FailOnStart = true };
        var overlay = new ChallengeOverlayViewModel(
            request,
            sessionFactory: () => new PoseVerificationSession(camera, () => new ScriptedEstimator(Array.Empty<Pose>())));
        Check(!overlay.IsManualCountingAllowed || overlay.CameraStatus.Contains("Starting"),
            "Manual counting should wait while the camera starts.");
        await overlay.StartVerificationAsync();
        Check(overlay.IsManualCountingAllowed && !overlay.IsCameraActive &&
              overlay.CameraStatus.Contains("No webcam") && camera.Disposed,
            "Without a webcam the overlay should fall back to manual counting and release resources.");
        overlay.CountRepetition();
        Check(overlay.Count == 1, "Manual counting should work after the fallback.");

        var workingCamera = new FakeCamera();
        var estimator = new ScriptedEstimator(Array.Empty<Pose>());
        var active = new ChallengeOverlayViewModel(
            request,
            sessionFactory: () => new PoseVerificationSession(workingCamera, () => estimator));
        await active.StartVerificationAsync();
        Check(active.IsCameraActive && !active.IsManualCountingAllowed,
            "With a working camera, push-ups should be counted by pose only.");
        active.CountRepetition();
        Check(active.Count == 0, "Manual input should be ignored while the camera verifies.");
        active.Skip();
        SpinWait.SpinUntil(() => workingCamera.Disposed && estimator.Disposed, TimeSpan.FromSeconds(5));
        Check(workingCamera.Disposed && estimator.Disposed, "Ending the challenge should release camera and model.");
    }

    /// <summary>
    /// Loads and unloads the real model many times (one per challenge) and checks that native
    /// memory is released, i.e. the app returns to its idle footprint after each challenge.
    /// </summary>
    private static void ModelLoadUnloadCycles()
    {
        var frame = new CameraFrame(640, 480, new byte[640 * 480 * 4], DateTimeOffset.UtcNow);
        void Cycle(Stopwatch load, Stopwatch unload)
        {
            load.Start();
            var estimator = new MoveNetPoseEstimator(MoveNetPoseEstimator.DefaultModelPath);
            load.Stop();
            for (var i = 0; i < 5; i++)
            {
                estimator.Estimate(frame);
            }

            unload.Start();
            estimator.Dispose();
            unload.Stop();
        }

        var warmLoad = new Stopwatch();
        var warmUnload = new Stopwatch();
        for (var i = 0; i < 3; i++)
        {
            Cycle(warmLoad, warmUnload);
        }

        ChallengeTests.SettledMemory();
        var before = Process.GetCurrentProcess().PrivateMemorySize64;
        const int cycles = 25;
        var load = new Stopwatch();
        var unload = new Stopwatch();
        for (var i = 0; i < cycles; i++)
        {
            Cycle(load, unload);
        }

        ChallengeTests.SettledMemory();
        var growth = Process.GetCurrentProcess().PrivateMemorySize64 - before;
        Check(growth < 40L * 1024 * 1024,
            $"Private memory grew {growth / (1024 * 1024)} MB over {cycles} model load/unload cycles.");
        Console.WriteLine(
            $"Model cycles: {cycles} load/infer/unload cycles, load {load.Elapsed.TotalMilliseconds / cycles:F0} ms, " +
            $"unload {unload.Elapsed.TotalMilliseconds / cycles:F1} ms, private memory change {growth / (1024 * 1024)} MB.");
    }

    /// <summary>
    /// Skipping a challenge while the model is still loading must release the model and
    /// leave the camera off (regression: the model leaked and a worker started on disposed state).
    /// </summary>
    private static async Task StopDuringModelLoad()
    {
        var camera = new FakeCamera();
        var estimator = new ScriptedEstimator(Array.Empty<Pose>());
        using var loading = new ManualResetEventSlim(false);
        using var release = new ManualResetEventSlim(false);
        var session = new PoseVerificationSession(camera, () =>
        {
            loading.Set();
            release.Wait();
            return estimator;
        });
        var start = session.StartAsync();
        Check(loading.Wait(TimeSpan.FromSeconds(5)), "The model load should begin.");
        var dispose = session.DisposeAsync().AsTask();
        release.Set();
        await dispose;
        var stoppedCleanly = false;
        try
        {
            await start;
        }
        catch (OperationCanceledException)
        {
            stoppedCleanly = true;
        }

        Check(stoppedCleanly, "Starting should report that verification was stopped.");
        Check(estimator.Disposed, "A model that finished loading after the stop should be released.");
        Check(!camera.Started, "The camera must stay off after the challenge ended.");

        // The same through the overlay: Skip while the camera is starting.
        var overlayEstimator = new ScriptedEstimator(Array.Empty<Pose>());
        var overlayCamera = new FakeCamera();
        using var overlayLoading = new ManualResetEventSlim(false);
        using var overlayRelease = new ManualResetEventSlim(false);
        var overlay = new ChallengeOverlayViewModel(
            new ChallengeRequest("Game", "Death", 5, 1, IntPtr.Zero, DateTimeOffset.UtcNow, false),
            sessionFactory: () => new PoseVerificationSession(overlayCamera, () =>
            {
                overlayLoading.Set();
                overlayRelease.Wait();
                return overlayEstimator;
            }));
        var begin = overlay.BeginAsync();
        Check(overlayLoading.Wait(TimeSpan.FromSeconds(5)), "The overlay should start loading the model.");
        overlay.Skip();
        overlayRelease.Set();
        await begin;
        SpinWait.SpinUntil(() => overlayEstimator.Disposed, TimeSpan.FromSeconds(5));
        Check(overlayEstimator.Disposed && !overlayCamera.Started && !overlay.IsCameraActive,
            "Skipping during camera start must leave the camera off and the model released.");
    }

    /// <summary>Starts and stops many verification sessions; each must release its camera and model.</summary>
    private static async Task SessionStartStopCycles()
    {
        ChallengeTests.SettledMemory();
        var before = ChallengeTests.SettledMemory();
        for (var i = 0; i < 300; i++)
        {
            var camera = new FakeCamera();
            var estimator = new ScriptedEstimator(Array.Empty<Pose>());
            var session = new PoseVerificationSession(camera, () => estimator);
            await session.StartAsync();
            camera.Emit();
            camera.Emit();
            await session.DisposeAsync();
            Check(camera.Disposed && estimator.Disposed, $"Session {i} did not release its camera and model.");
        }

        var growth = ChallengeTests.SettledMemory() - before;
        Check(growth < 2 * 1024 * 1024, $"Managed memory grew {growth / 1024} KB over 300 sessions.");
    }

    private static void RealModelSmokeTest()
    {
        var modelPath = MoveNetPoseEstimator.DefaultModelPath;
        Check(File.Exists(modelPath), $"The pose model should be copied to the output folder ({modelPath}).");

        var loadTimer = Stopwatch.StartNew();
        using var estimator = new MoveNetPoseEstimator(modelPath);
        loadTimer.Stop();

        var frame = new CameraFrame(640, 480, new byte[640 * 480 * 4], DateTimeOffset.UtcNow);
        estimator.Estimate(frame);
        var inferenceTimer = Stopwatch.StartNew();
        const int runs = 20;
        Pose? pose = null;
        for (var i = 0; i < runs; i++)
        {
            pose = estimator.Estimate(frame);
        }

        inferenceTimer.Stop();
        Check(pose!.Keypoints.Length == Pose.KeypointCount, "MoveNet should return 17 keypoints.");
        Check(pose.Keypoints.All(point => point.Score is >= 0 and <= 1 && float.IsFinite(point.X)),
            "Keypoint scores should be probabilities with finite coordinates.");
        Check(pose.Keypoints.Max(point => point.Score) < 0.5, "A blank frame should not produce a confident pose.");
        Console.WriteLine(
            $"MoveNet benchmark: model load {loadTimer.Elapsed.TotalMilliseconds:F0} ms, " +
            $"inference {inferenceTimer.Elapsed.TotalMilliseconds / runs:F1} ms/frame (640x480 input, 2 threads).");
    }

    private static int Feed(PushUpDetector detector, Pose pose, int frames)
    {
        var count = 0;
        for (var i = 0; i < frames; i++)
        {
            if (detector.Process(pose).RepetitionCompleted)
            {
                count++;
            }
        }

        return count;
    }

    /// <summary>
    /// Cases found by running the detector over real push-up videos (public-domain US Army and
    /// CDC clips): wall push-ups were counted, and the arms-out "hand release" while lying flat
    /// looked like the top position.
    /// </summary>
    private static void DetectorHandlesFootageCases()
    {
        DetectorHandlesFootageCases(() => new PushUpDetector());
        // Looser sensitivities must still reject the same non-push-ups.
        foreach (var sensitivity in Enum.GetValues<PushUpSensitivity>())
        {
            DetectorHandlesFootageCases(() => PushUpDetector.Create(sensitivity));
        }
    }

    private static void DetectorHandlesFootageCases(Func<PushUpDetector> create)
    {
        int Count(IEnumerable<(Pose Pose, int Frames)> script)
        {
            var detector = create();
            var count = 0;
            foreach (var (pose, frames) in script)
            {
                for (var i = 0; i < frames; i++)
                {
                    count += detector.Process(pose).RepetitionCompleted ? 1 : 0;
                }
            }

            return count;
        }

        // Straight arm held level (pressing against a wall), hip out of view.
        var wallTop = Build(shoulder: (100, 100), elbow: (150, 104), wrist: (200, 108), hip: null);
        Check(Count(new[] { (Down(), 4), (wallTop, 4), (Down(), 4), (wallTop, 4) }) == 0,
            "A straight arm pointing sideways (wall push-up) must not count as the top position.");

        // Hand-release push-up: bottom, arms stretched out flat, bottom again, then the real top.
        var handRelease = Build(shoulder: (100, 170), elbow: (50, 176), wrist: (0, 182), hip: (250, 175));
        Check(Count(new[] { (Up(), 4), (Down(), 4), (handRelease, 4), (Down(), 4), (Up(), 4) }) == 1,
            "Stretching the arms out flat at the bottom must not count as an extra push-up.");

        // Leaning on a wall with the hip visible: torso too steep for a push-up.
        var leaningUp = Build(shoulder: (100, 100), elbow: (100, 150), wrist: (100, 200), hip: (150, 210));
        Check(Count(new[] { (leaningUp, 4), (Down(hipBelowShoulder: true), 4), (leaningUp, 4) }) == 0,
            "A torso steeper than 60° (leaning or standing) must not count.");
    }

    /// <summary>
    /// Field report: push-ups often only counted once the user stood up. At the top of their
    /// push-up the straight arm didn't point down enough (or the torso looked upright from the
    /// camera's angle); standing passes both checks. After a real bottom position, Normal and
    /// Relaxed now count as soon as the elbow straightens.
    /// </summary>
    private static void ReturnToTopCountsRightAway()
    {
        // Straight arm angled forward (about 15 degrees below horizontal), hip in view.
        var slantedTop = Build(shoulder: (100, 100), elbow: (147, 112), wrist: (194, 125), hip: (250, 110));
        // Straight arm pointing down, but the torso looks steep from a camera in front.
        var steepTop = Build(shoulder: (100, 100), elbow: (100, 150), wrist: (100, 200), hip: (110, 190));

        foreach (var (top, name) in new[] { (slantedTop, "slanted arm"), (steepTop, "steep-looking torso") })
        {
            int Count(PushUpDetector detector)
            {
                var reps = Feed(detector, Up(), 3);
                for (var i = 0; i < 3; i++)
                {
                    reps += Feed(detector, Down(), 3);
                    reps += Feed(detector, top, 3);
                }

                return reps;
            }

            var trace = new PushUpTrace("test");
            var normal = Count(PushUpDetector.Create(PushUpSensitivity.Normal, trace: trace));
            var relaxed = Count(PushUpDetector.Create(PushUpSensitivity.Relaxed));
            var strict = Count(PushUpDetector.Create(PushUpSensitivity.Strict));
            Check(normal == 3 && relaxed == 3, $"Coming back up with a {name} should count (normal {normal}, relaxed {relaxed}).");
            Check(strict == 0, $"Strict keeps requiring the full top position ({name}: {strict}).");
            Check(trace.FrameCount == 21 && trace.Summary().Contains("3 counted"), "The trace should record every frame.");
        }

        // Such a top never starts a push-up by itself: wall push-ups stay at zero.
        var wall = Build(shoulder: (100, 100), elbow: (147, 112), wrist: (194, 125), hip: null);
        var fromWall = PushUpDetector.Create(PushUpSensitivity.Relaxed);
        var wallReps = 0;
        for (var i = 0; i < 3; i++)
        {
            wallReps += Feed(fromWall, wall, 3) + Feed(fromWall, Down(), 3);
        }

        Check(wallReps == 0, "A slanted straight arm must not be accepted as the first top position.");

        // The log is numbers and letters only and lands in the given file.
        var path = Path.Combine(Path.GetTempPath(), "unchud-trace-" + Guid.NewGuid().ToString("N") + ".log");
        try
        {
            var log = new PushUpTrace("Challenge (test): Normal");
            var detector = PushUpDetector.Create(PushUpSensitivity.Normal, trace: log);
            Feed(detector, Up(), 3);
            Feed(detector, Down(), 3);
            Feed(detector, slantedTop, 3);
            Feed(detector, Missing(), 1);
            Check(log.Save(path), "The push-up log should be written.");
            var text = File.ReadAllText(path);
            Check(text.Contains("Challenge (test): Normal") && text.Contains("U+") && text.Contains('A') && text.Contains("1 counted"),
                $"The push-up log should show positions, the count and missing arms: {text}");
            Check(!new PushUpTrace("empty").Save(path), "An empty trace should not be written.");
        }
        finally
        {
            File.Delete(path);
        }
    }

    // Side view, left arm toward the camera. Image Y grows downward.
    private static Pose Up() => Build(
        shoulder: (100, 100), elbow: (100, 150), wrist: (100, 200), hip: (250, 110));

    private static Pose Down(bool hipBelowShoulder = false) => Build(
        shoulder: (100, 170), elbow: (60, 185), wrist: (100, 200),
        hip: hipBelowShoulder ? (100, 330) : (250, 175));

    private static Pose StandingArmsDown(bool includeHip) => Build(
        shoulder: (100, 100), elbow: (100, 150), wrist: (100, 200), hip: includeHip ? (100, 260) : null);

    private static Pose Curl() => Build(
        shoulder: (100, 100), elbow: (100, 150), wrist: (115, 105), hip: null);

    private static Pose Missing() => new(new PoseKeypoint[Pose.KeypointCount]);

    private static Pose Build(
        (float X, float Y) shoulder,
        (float X, float Y) elbow,
        (float X, float Y) wrist,
        (float X, float Y)? hip)
    {
        var points = new PoseKeypoint[Pose.KeypointCount];
        points[(int)BodyPart.LeftShoulder] = new(shoulder.X, shoulder.Y, 0.9f);
        points[(int)BodyPart.LeftElbow] = new(elbow.X, elbow.Y, 0.9f);
        points[(int)BodyPart.LeftWrist] = new(wrist.X, wrist.Y, 0.9f);
        if (hip is { } h)
        {
            points[(int)BodyPart.LeftHip] = new(h.X, h.Y, 0.9f);
        }

        return new Pose(points);
    }

    private static void Check(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
    }

    internal sealed class FakeCamera : ICameraSource
    {
        public event EventHandler<CameraFrame>? FrameArrived;

        public bool FailOnStart { get; init; }
        public bool Started { get; private set; }
        public bool Disposed { get; private set; }

        public Task StartAsync(CancellationToken cancellationToken)
        {
            if (FailOnStart)
            {
                throw new CameraUnavailableException("No webcam was found.");
            }

            Started = true;
            return Task.CompletedTask;
        }

        public Task StopAsync()
        {
            Started = false;
            return Task.CompletedTask;
        }

        public ValueTask DisposeAsync()
        {
            Started = false;
            Disposed = true;
            return ValueTask.CompletedTask;
        }

        public void Emit() =>
            FrameArrived?.Invoke(this, new CameraFrame(4, 4, new byte[64], DateTimeOffset.UtcNow));
    }

    internal sealed class ScriptedEstimator : IPoseEstimator
    {
        private readonly Queue<Pose> _poses;

        public ScriptedEstimator(IEnumerable<Pose> poses) => _poses = new Queue<Pose>(poses);

        public bool Disposed { get; private set; }

        public Pose Estimate(CameraFrame frame) => _poses.Count > 0 ? _poses.Dequeue() : Missing();

        public void Dispose() => Disposed = true;
    }
}
