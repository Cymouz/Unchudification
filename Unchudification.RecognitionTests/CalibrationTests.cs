using System.IO;
using Unchudification.ExerciseSystem;
using Unchudification.Services;
using Unchudification.ViewModels;
using Unchudification.Views;

/// <summary>Checks for personal push-up calibration.</summary>
static class CalibrationTests
{
    public static void Run()
    {
        CalibratorLearnsRange();
        CalibratorRejectsPoorInput();
        CalibrationImprovesDetection();
        CalibrationPersists();
        CalibrationWorkflow().GetAwaiter().GetResult();
        RenderCheck(Environment.GetEnvironmentVariable("UNCHUD_CALIBRATION_PNG"));
    }

    /// <summary>Loads the calibration window XAML in its completed state; optionally saves a PNG.</summary>
    private static void RenderCheck(string? pngPath)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                var viewModel = new CalibrationViewModel(
                    () => new PoseVerificationSession(new PoseTests.FakeCamera(), () => new PoseTests.ScriptedEstimator(Array.Empty<Pose>())));
                viewModel.StartAsync().GetAwaiter().GetResult();
                for (var i = 0; i < CalibrationViewModel.RequiredVisibleFrames; i++)
                {
                    viewModel.ProcessUpdate(Update(170));
                }

                foreach (var angle in Cycles(top: 168, bottom: 78, cycles: 3, noise: 2))
                {
                    viewModel.ProcessUpdate(Update(angle));
                }

                var window = new CalibrationWindow(viewModel) { Width = 900, Height = 560 };
                var content = (System.Windows.FrameworkElement)window.Content;
                window.Content = null;
                var host = new System.Windows.Controls.Border
                {
                    Background = window.Background, Child = content, DataContext = viewModel,
                    Width = 900, Height = 560
                };
                host.Resources.MergedDictionaries.Add(window.Resources);
                System.Windows.Documents.TextElement.SetFontFamily(host, window.FontFamily);
                System.Windows.Documents.TextElement.SetFontSize(host, window.FontSize);
                host.Measure(new System.Windows.Size(900, 560));
                host.Arrange(new System.Windows.Rect(0, 0, 900, 560));
                host.UpdateLayout();
                var bitmap = new System.Windows.Media.Imaging.RenderTargetBitmap(900, 560, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
                bitmap.Render(host);
                if (!string.IsNullOrWhiteSpace(pngPath))
                {
                    var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
                    encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bitmap));
                    using var stream = File.Create(pngPath);
                    encoder.Save(stream);
                }

                window.Close();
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
            throw new InvalidOperationException("Calibration window render check failed.", failure);
        }
    }

    private static void CalibratorLearnsRange()
    {
        var calibrator = new PushUpCalibrator();
        var reps = 0;
        foreach (var angle in Cycles(top: 170, bottom: 80, cycles: 3, noise: 3))
        {
            reps += calibrator.AddSample(angle) ? 1 : 0;
        }

        Check(reps == 3 && calibrator.Progress == CalibrationProgress.Complete,
            $"Three push-ups should be recorded (got {reps}).");
        Check(calibrator.TryCreateCalibration(DateTimeOffset.UtcNow, out var calibration, out _),
            "A clear range should produce a calibration.");
        Check(Math.Abs(calibration!.ObservedTopAngle - 170) <= 4 && Math.Abs(calibration.ObservedBottomAngle - 80) <= 4,
            "The observed range should match the movement.");
        Check(Math.Abs(calibration.UpAngle - 143) <= 4 && Math.Abs(calibration.DownAngle - 107) <= 4,
            $"Thresholds should sit 30% inside the range (got {calibration.UpAngle}/{calibration.DownAngle}).");
        Check(calibration.IsValid(), "A produced calibration should be valid.");
        Check(!calibrator.AddSample(170), "No samples are accepted after completion.");
    }

    private static void CalibratorRejectsPoorInput()
    {
        var shallow = new PushUpCalibrator();
        foreach (var angle in Cycles(top: 170, bottom: 140, cycles: 5, noise: 0))
        {
            shallow.AddSample(angle);
        }

        Check(shallow.Progress != CalibrationProgress.Complete &&
              !shallow.TryCreateCalibration(DateTimeOffset.UtcNow, out _, out var shallowError) &&
              shallowError.Contains("0 of 3"),
            "Half push-ups should not complete calibration.");

        var partial = new PushUpCalibrator();
        foreach (var angle in Cycles(top: 170, bottom: 80, cycles: 1, noise: 0))
        {
            partial.AddSample(angle);
        }

        Check(partial.Repetitions == 1 && !partial.TryCreateCalibration(DateTimeOffset.UtcNow, out _, out _),
            "One push-up is not enough to calibrate.");

        var invalid = new PushUpCalibration { UpAngle = 100, DownAngle = 95 };
        Check(!invalid.IsValid(), "Overlapping thresholds should be invalid.");
    }

    private static void CalibrationImprovesDetection()
    {
        // A user who never straightens past ~135 degrees: the defaults (145) never see "up".
        var cycle = new List<double>();
        cycle.AddRange(Cycles(top: 135, bottom: 75, cycles: 3, noise: 0));

        var defaults = new PushUpDetector();
        var defaultReps = cycle.Count(angle => defaults.Process(ArmAt(angle)).RepetitionCompleted);
        Check(defaultReps == 0, "Default thresholds should miss this user's push-ups.");

        var calibrator = new PushUpCalibrator();
        var measuring = new PushUpDetector();
        foreach (var angle in cycle)
        {
            if (measuring.Process(ArmAt(angle)).ElbowAngle is { } smoothed)
            {
                calibrator.AddSample(smoothed);
            }
        }

        Check(calibrator.TryCreateCalibration(DateTimeOffset.UtcNow, out var calibration, out var error), error);
        var calibrated = calibration!.CreateDetector();
        var calibratedReps = cycle.Count(angle => calibrated.Process(ArmAt(angle)).RepetitionCompleted);
        Check(calibratedReps == 3, $"Calibrated thresholds should count all three push-ups (got {calibratedReps}).");
    }

    private static void CalibrationPersists()
    {
        var directory = Path.Combine(Path.GetTempPath(), "unchud-tests-" + Guid.NewGuid().ToString("N"));
        try
        {
            var path = Path.Combine(directory, "settings.json");
            var store = new AppSettingsStore(path);
            var calibration = new PushUpCalibration
            {
                UpAngle = 140, DownAngle = 100, ObservedTopAngle = 165, ObservedBottomAngle = 80,
                Repetitions = 3, CalibratedAt = DateTimeOffset.UtcNow
            };
            store.Save(new AppSettings { PushUpCalibration = calibration });
            var loaded = store.Load().PushUpCalibration;
            Check(loaded is { UpAngle: 140, DownAngle: 100 }, "Calibration should be saved with settings.");

            store.Save(new AppSettings { PushUpCalibration = new PushUpCalibration { UpAngle = 300, DownAngle = 10 } });
            Check(store.Load().PushUpCalibration is null, "An invalid saved calibration should be ignored.");
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }

    private static async Task CalibrationWorkflow()
    {
        var now = DateTimeOffset.UtcNow;
        var camera = new PoseTests.FakeCamera();
        var estimator = new PoseTests.ScriptedEstimator(Array.Empty<Pose>());
        var viewModel = new CalibrationViewModel(
            () => new PoseVerificationSession(camera, () => estimator),
            clock: () => now);
        Check(viewModel.StartCommand.CanExecute(null) && !viewModel.SaveCommand.CanExecute(null),
            "Calibration should start idle with nothing to save.");

        await viewModel.StartAsync();
        Check(viewModel.Step == CalibrationStep.Positioning && camera.Started, "Start should open the camera.");

        viewModel.ProcessUpdate(new PushUpUpdate(false, PushUpPhase.Unknown, null, "Move into view"));
        for (var i = 0; i < CalibrationViewModel.RequiredVisibleFrames; i++)
        {
            viewModel.ProcessUpdate(Update(170));
        }

        Check(viewModel.Step == CalibrationStep.Recording, "A steady visible arm should begin recording.");
        foreach (var angle in Cycles(top: 170, bottom: 80, cycles: 3, noise: 0))
        {
            viewModel.ProcessUpdate(Update(angle));
        }

        Check(viewModel.Step == CalibrationStep.Succeeded && viewModel.Result is { } && viewModel.SaveCommand.CanExecute(null),
            "Three push-ups should finish calibration with a result to save.");
        SpinWait.SpinUntil(() => camera.Disposed && estimator.Disposed, TimeSpan.FromSeconds(5));
        Check(camera.Disposed && estimator.Disposed, "Finishing should release the camera and model.");
        var saved = false;
        viewModel.SaveRequested += (_, _) => saved = true;
        viewModel.SaveCommand.Execute(null);
        Check(saved, "Save should be requested.");

        // Timeout path.
        var slowCamera = new PoseTests.FakeCamera();
        var slow = new CalibrationViewModel(
            () => new PoseVerificationSession(slowCamera, () => new PoseTests.ScriptedEstimator(Array.Empty<Pose>())),
            clock: () => now);
        await slow.StartAsync();
        for (var i = 0; i < CalibrationViewModel.RequiredVisibleFrames; i++)
        {
            slow.ProcessUpdate(Update(170));
        }

        now += CalibrationViewModel.RecordingTimeout + TimeSpan.FromSeconds(1);
        slow.ProcessUpdate(Update(168));
        Check(slow.Step == CalibrationStep.Failed && slow.Result is null && slow.ResultText.Contains("0 of 3"),
            "Recording without push-ups should time out with an explanation.");

        // No camera.
        var missing = new CalibrationViewModel(
            () => new PoseVerificationSession(
                new PoseTests.FakeCamera { FailOnStart = true },
                () => new PoseTests.ScriptedEstimator(Array.Empty<Pose>())));
        await missing.StartAsync();
        Check(missing.Step == CalibrationStep.Failed && missing.ResultText.Contains("No webcam") &&
              missing.StartCommand.CanExecute(null),
            "A missing camera should fail clearly and allow retrying.");
    }

    private static PushUpUpdate Update(double angle) => new(false, PushUpPhase.Unknown, angle, string.Empty);

    /// <summary>Angle samples for slow push-ups starting at the top (about 12 samples per rep).</summary>
    private static IEnumerable<double> Cycles(double top, double bottom, int cycles, double noise)
    {
        var random = new Random(7);
        for (var i = 0; i < 3; i++)
        {
            yield return top;
        }

        for (var cycle = 0; cycle < cycles; cycle++)
        {
            for (var step = 1; step <= 12; step++)
            {
                var phase = step / 12.0 * 2 * Math.PI;
                var value = bottom + ((top - bottom) * (Math.Cos(phase) + 1) / 2);
                yield return value + ((random.NextDouble() - 0.5) * 2 * noise);
            }

            yield return top;
            yield return top;
        }
    }

    /// <summary>A side-view arm whose elbow angle is <paramref name="angle"/> degrees.</summary>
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
}
