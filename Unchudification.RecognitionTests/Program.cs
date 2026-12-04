using System.IO;
using System.Collections.ObjectModel;
using System.Text.Json;
using Unchudification.Models;
using Unchudification.Services;
using Unchudification.ViewModels;

if (args is ["--audio"])
{
    AudioCueTests.Run();
    Console.WriteLine("Sound cue checks passed.");
    return 0;
}

if (args is ["--audio-probe", var wavPath, ..])
{
    // Live check of game-audio capture: plays the WAV in a separate process, listens to that
    // process only, and matches against the same WAV. Audio stays in memory.
    return await AudioProbe.RunAsync(wavPath, args.Length > 2 ? int.Parse(args[2]) : 0);
}

if (args is ["--latency"])
{
    var (average, worst, rate) = ChallengeTests.MeasureDetectionLatency();
    Console.WriteLine($"Detection latency: average {average:F0} ms, worst {worst:F0} ms; idle captures {rate:F2}/s");
    return 0;
}

if (args is ["--quick"])
{
    // Push-up and update checks only, for fast iteration.
    PoseTests.Run();
    CalibrationTests.Run();
    UpdateTests.Run();
    Console.WriteLine("Quick checks passed.");
    return 0;
}

if (args is ["--usability"])
{
    // Quick run of the UI checks only (set UNCHUD_MAIN_PNG to a folder to save screenshots).
    UsabilityTests.Run();
    Console.WriteLine("Usability checks passed.");
    return 0;
}

if (args is ["--titlebar-probe", var titleBarPng])
{
    // Shows a real window for about a second (run from the repository root).
    return TitleBarProbe.Run(titleBarPng);
}

if (args is ["--video-probe", var videoPath, ..])
{
    return VideoProbe.Run(videoPath, args.Length > 2 ? double.Parse(args[2], System.Globalization.CultureInfo.InvariantCulture) : 10, args.Length > 3 ? args[3] : null);
}

if (args is ["--capture-probe", ..] && args.Length <= 3)
{
    var useGraphicsCapture = args.Contains("--wgc");
    args = args.Where(arg => arg != "--wgc").ToArray();
    // Times PrintWindow on the largest visible app window. Frames are discarded; nothing is saved.
    var target = System.Diagnostics.Process.GetProcesses()
        .Where(process => process.MainWindowHandle != IntPtr.Zero &&
                          (args.Length == 1 || process.ProcessName.Equals(args[1], StringComparison.OrdinalIgnoreCase)))
        .Select(process => (process.ProcessName, Handle: process.MainWindowHandle))
        .Select(window =>
        {
            try { return (window.ProcessName, window.Handle, Frame: new PrintWindowCaptureService().CaptureWindow(window.Handle)); }
            catch { return (window.ProcessName, window.Handle, Frame: (CapturedFrame?)null); }
        })
        .Where(window => window.Frame is not null)
        .OrderByDescending(window => (long)window.Frame!.Width * window.Frame.Height)
        .First();
    IScreenCaptureService service = useGraphicsCapture ? new WindowsGraphicsCaptureService() : new PrintWindowCaptureService();
    if (useGraphicsCapture)
    {
        var setupTimer = System.Diagnostics.Stopwatch.StartNew();
        target = (target.ProcessName, target.Handle, service.CaptureWindow(target.Handle));
        Console.WriteLine($"Graphics Capture session start + first frame: {setupTimer.ElapsedMilliseconds} ms.");
        var printed = new PrintWindowCaptureService().CaptureWindow(target.Handle);
        if (printed.Width == target.Frame!.Width && printed.Height == target.Frame.Height)
        {
            var whole = new PixelRegion(0, 0, printed.Width, printed.Height);
            var (w, h) = TemplateImage.SizeFor(whole);
            Console.WriteLine($"Graphics Capture vs PrintWindow image similarity: {TemplateImage.Correlation(TemplateImage.Sample(printed, whole, w, h), TemplateImage.Sample(target.Frame, whole, w, h)):P1}.");
        }
        else
        {
            Console.WriteLine($"Sizes differ: PrintWindow {printed.Width}x{printed.Height}, Graphics Capture {target.Frame.Width}x{target.Frame.Height}.");
        }
    }

    var probeTimer = System.Diagnostics.Stopwatch.StartNew();
    const int captures = 20;
    for (var i = 0; i < captures; i++)
    {
        service.CaptureWindow(target.Handle);
    }

    var probePixels = target.Frame!.BgraPixels.Span;
    var lit = 0;
    for (var i = 0; i < probePixels.Length; i += 4)
    {
        if (probePixels[i] + probePixels[i + 1] + probePixels[i + 2] > 30)
        {
            lit++;
        }
    }

    (service as IDisposable)?.Dispose();
    Console.WriteLine($"Capture probe: {probeTimer.Elapsed.TotalMilliseconds / captures:F1} ms per {target.Frame.Width}x{target.Frame.Height} {(useGraphicsCapture ? "Graphics Capture" : "PrintWindow")} capture ({target.ProcessName}); {100.0 * lit / (probePixels.Length / 4):F0}% non-black pixels.");
    return 0;
}

if (args is ["--camera-probe"])
{
    // Opens the webcam for a few seconds, runs pose estimation, prints numbers only. Nothing is saved.
    var probeFrames = 0;
    var bestScore = 0f;
    var frameSize = string.Empty;
    var camera = new Unchudification.ExerciseSystem.WindowsCameraSource();
    var session = new Unchudification.ExerciseSystem.PoseVerificationSession(
        camera,
        () => new Unchudification.ExerciseSystem.MoveNetPoseEstimator(
            Unchudification.ExerciseSystem.MoveNetPoseEstimator.DefaultModelPath));
    session.FrameProcessed += (_, result) =>
    {
        Interlocked.Increment(ref probeFrames);
        frameSize = $"{result.Frame.Width}x{result.Frame.Height}";
        bestScore = Math.Max(bestScore, result.Pose?.Keypoints.Max(point => point.Score) ?? 0);
    };
    await session.StartAsync();
    await Task.Delay(TimeSpan.FromSeconds(3));
    await session.DisposeAsync();
    Console.WriteLine(
        $"Camera probe: {probeFrames} frame(s) processed at {frameSize}, best keypoint score {bestScore:F2}, model load {session.ModelLoadDuration.TotalMilliseconds:F0} ms.");
    return 0;
}

if (args.Length > 0)
{
    var filePath = Path.GetFullPath(args[0]);
    var configuredProfiles = JsonSerializer.Deserialize<List<GameProfile>>(
        File.ReadAllText(filePath))
        ?? throw new InvalidDataException("The profile file contains no profile list.");

    foreach (var configuredProfile in configuredProfiles)
    {
        if (configuredProfile.Recognition is not null)
        {
            RecognitionProfileValidator.Validate(configuredProfile.Recognition);
        }
    }

    Console.WriteLine($"Validated {configuredProfiles.Count} game profile(s) from {filePath}.");
}

var profile = CreateProfile();
RecognitionProfileValidator.Validate(profile.Recognition!);

var serialized = JsonSerializer.Serialize(profile);
var restored = JsonSerializer.Deserialize<GameProfile>(serialized)
    ?? throw new InvalidOperationException("The profile could not be deserialized.");

Assert(restored.Recognition is not null, "Recognition data should round-trip through JSON.");
Assert(
    restored.Recognition!.DisplayModes[0].Regions["banner"].ToPixelRegion(800, 600) ==
    new PixelRegion(200, 150, 400, 300),
    "Normalized coordinates should scale to the frame dimensions.");
var legacyProfile = JsonSerializer.Deserialize<GameProfile>(
    """{"Name":"Legacy","ExecutableName":"legacy.exe","ExecutablePath":"C:\\Games\\legacy.exe"}""");
Assert(legacyProfile?.Recognition is null, "Legacy profiles without recognition data should remain valid.");

var eventCapture = CreateEditorFrame();
var normalCapture = CreateSolidFrame(80, 80, red: 0, green: 0, blue: 255);
var generatedRecognition = new RecognitionProfileGenerator().Generate(
    "Synthetic game",
    eventCapture,
    normalCapture);
RecognitionProfileValidator.Validate(generatedRecognition);
var generatedRegion = generatedRecognition.DisplayModes.Single().Regions.Values.Single();
Assert(generatedRegion.Width <= 0.25 && generatedRegion.Height <= 0.25,
    "Automatic generation should use a distinguishing screen area, not the full screenshot.");
Assert(generatedRecognition.DisplayModes.Single().MinimumWidth == 1 &&
       generatedRecognition.DisplayModes.Single().MaximumAspectRatio == 10,
    "Generated profiles should avoid unnecessarily restrictive display requirements.");
var generatedGame = new GameProfile { Recognition = generatedRecognition };
var generatedCoordinator = new GameRecognitionCoordinator(
    new UnusedScreenCaptureService(),
    RecognitionStrategies.CreateDefault());
var generatedEventResult = generatedCoordinator.EvaluateFrame(
    generatedGame, 91, eventCapture, DateTimeOffset.UtcNow);
var generatedNormalResult = generatedCoordinator.EvaluateFrame(
    generatedGame, 92, normalCapture, DateTimeOffset.UtcNow);
Assert(generatedEventResult.Events.Single().IsPositive,
    "The generated profile should match its event sample using the existing engine.");
Assert(!generatedNormalResult.Events.Single().IsPositive,
    "The generated profile should reject its normal gameplay sample.");
var identicalSamplesRejected = false;
try
{
    new RecognitionProfileGenerator().Generate("Synthetic game", eventCapture, eventCapture);
}
catch (InvalidOperationException)
{
    identicalSamplesRejected = true;
}

Assert(identicalSamplesRejected,
    "Profile generation should refuse samples that provide no distinguishing information.");

var coordinator = new GameRecognitionCoordinator(
    new UnusedScreenCaptureService(),
    RecognitionStrategies.CreateDefault());
var timestamp = DateTimeOffset.Parse("2026-01-01T00:00:00Z");
var redBanner = CreateFrame(redCenter: true);
var clearBanner = CreateFrame(redCenter: false);

var firstPositive = coordinator.EvaluateFrame(profile, 42, redBanner, timestamp);
Assert(firstPositive.Events.Single().IsPositive, "The color rule should recognize the red region.");
Assert(!firstPositive.Events.Single().IsConfirmed, "One positive sample should not confirm the event.");

var confirmed = coordinator.EvaluateFrame(profile, 42, redBanner, timestamp.AddMilliseconds(300));
Assert(confirmed.Events.Single().IsConfirmed, "Two positive samples should confirm the event.");
Assert(confirmed.Events.Single().EventDetected, "The first confirmation should emit an event.");

var persistent = coordinator.EvaluateFrame(profile, 42, redBanner, timestamp.AddMilliseconds(400));
Assert(!persistent.Events.Single().EventDetected, "A continuously confirmed event should not retrigger.");

coordinator.EvaluateFrame(profile, 42, clearBanner, timestamp.AddMilliseconds(1000));
coordinator.EvaluateFrame(profile, 42, redBanner, timestamp.AddMilliseconds(1100));
var cooldownSuppressed = coordinator.EvaluateFrame(
    profile, 42, redBanner, timestamp.AddMilliseconds(1200));
Assert(cooldownSuppressed.Events.Single().IsConfirmed, "The event should reconfirm after clearing.");
Assert(!cooldownSuppressed.Events.Single().EventDetected, "Cooldown should suppress a repeated event.");

coordinator.EvaluateFrame(profile, 42, clearBanner, timestamp.AddMilliseconds(1800));
coordinator.EvaluateFrame(profile, 42, redBanner, timestamp.AddMilliseconds(1810));
var cooldownElapsed = coordinator.EvaluateFrame(
    profile, 42, redBanner, timestamp.AddMilliseconds(2000));
Assert(cooldownElapsed.Events.Single().EventDetected, "A rearmed event should fire after cooldown.");

// A screen without a match: the next capture waits for the interval (a match is followed up sooner).
var captureService = new CountingScreenCaptureService(clearBanner);
var captureCoordinator = new GameRecognitionCoordinator(
    captureService,
    RecognitionStrategies.CreateDefault());
var windowHandle = new IntPtr(123);
var firstCapture = captureCoordinator.EvaluateWindow(
    profile, 77, windowHandle, timestamp);
var intervalLimited = captureCoordinator.EvaluateWindow(
    profile, 77, windowHandle, timestamp.AddMilliseconds(500));
Assert(firstCapture.Captured, "The coordinator should capture when requested.");
Assert(!intervalLimited.Captured, "The configured capture interval should throttle samples.");
Assert(captureService.CaptureCount == 1, "A throttled sample must not capture another frame.");

var editorStore = new RoundTripProfileStore();
var editorProfile = new GameProfile
{
    Name = "Editor test",
    ExecutableName = "editor-test.exe",
    ExecutablePath = @"C:\Games\editor-test.exe"
};
var editorProfiles = new ObservableCollection<GameProfile> { editorProfile };
var editorCapture = new CountingScreenCaptureService(CreateEditorFrame());
var editorCoordinator = new GameRecognitionCoordinator(
    editorCapture,
    RecognitionStrategies.CreateDefault());
var editor = new ProfileEditorViewModel(
    editorProfiles,
    editorStore,
    new TestWindowLocator(),
    editorCapture,
    editorCoordinator);

editor.AddEventCommand.Execute(null);
editor.MinimumFrameWidth = 1;
editor.MinimumFrameHeight = 1;
editor.CaptureFrameCommand.Execute(null);
Assert(editor.IsFrameCaptured, "Capture action should retain a captured frame.");
Assert(editorCapture.CaptureCount == 1, "Only manual capture should invoke the capture service.");

editor.ApplyRegionSelection(0.25, 0.25, 0.5, 0.5);
Assert(editor.AddRuleCommand.CanExecute(null), "A valid drawn region should enable Add rule.");
editor.AddRuleCommand.Execute(null);
var createdRegion = editorProfile.Recognition!.DisplayModes[0].Regions.Values.Single();
Assert(
    createdRegion.ToPixelRegion(80, 80) == new PixelRegion(20, 20, 40, 40),
    "Editor selection should convert normalized frame coordinates into the intended pixels.");
Assert(editorProfile.Recognition.Events.Single().Rules.Single().RegionId != string.Empty,
    "Added rules should reference their selected region.");
editor.RuleName = "Main screen prompt";
var renamedRuleId = editorProfile.Recognition.Events.Single().Rules.Single().RegionId;
Assert(renamedRuleId == "main-screen-prompt",
    "Area names should remain editable and update their recognition region.");
Assert(editorProfile.Recognition.DisplayModes[0].Regions.ContainsKey(renamedRuleId),
    "Renaming an area should preserve its region in the profile.");

editor.HueMinimum = 335;
Assert(!editor.IsTestCurrent, "Editing a recognition rule should invalidate prior test results.");
Assert(editor.TestProfileCommand.CanExecute(null),
    "An edited profile can be retested against the existing captured frame.");
editor.TestProfileCommand.Execute(null);
Assert(editor.IsTestCurrent, "Manual profile testing should update results after profile edits.");
Assert(editorCapture.CaptureCount == 1, "Testing a captured frame must not capture again.");

editor.CaptureFrameCommand.Execute(null);
editor.TestProfileCommand.Execute(null);
Assert(editor.IsTestCurrent, "Manual profile testing should evaluate the captured frame.");
Assert(editor.RuleResults.Single().Result == "Pass", "Rule diagnostics should expose the color match.");

editor.SelectedEventName = "Renamed event";
Assert(editor.Events.Single().Name == "Renamed event", "Event edits should refresh the event list.");
Assert(!editor.IsTestCurrent, "Editing an event should invalidate its last result.");

editor.CaptureFrameCommand.Execute(null);
editor.ApplyRegionSelection(0.5, 0.5, 0, 0);
Assert(editor.Status.Contains("too small", StringComparison.OrdinalIgnoreCase),
    "Sub-minimum regions should be rejected with a clear message.");

editor.RemoveRuleCommand.Execute(null);
Assert(editorProfile.Recognition.Events.Single().Rules.Count == 0,
    "Removing the selected rule should update its event.");
editor.RemoveEventCommand.Execute(null);
Assert(editorProfile.Recognition.Events.Count == 0,
    "Removing an event should update the recognition profile.");

editor.AddEventCommand.Execute(null);
editor.SaveProfileCommand.Execute(null);
Assert(editor.Status.Contains("not saved", StringComparison.OrdinalIgnoreCase),
    "Invalid or incomplete profiles should report a readable save error.");
editor.ApplyRegionSelection(0.25, 0.25, 0.5, 0.5);
editor.AddRuleCommand.Execute(null);
editor.SaveProfileCommand.Execute(null);
Assert(!editor.HasUnsavedChanges, "Successful save should clear the unsaved indicator.");
var persistedEditorProfile = editorStore.Load().Single();
RecognitionProfileValidator.Validate(persistedEditorProfile.Recognition!);
Assert(persistedEditorProfile.Recognition!.Events.Single().Rules.Count == 1,
    "Saved recognition rules should survive JSON persistence.");

editor.SelectedRule = editor.Rules.Single();
editor.RedrawAreaCommand.Execute(null);
editor.ApplyRegionSelection(0.1, 0.1, 0.5, 0.5);
var editedRule = editorProfile.Recognition!.Events.Single().Rules.Single();
Assert(
    editorProfile.Recognition.DisplayModes[0].Regions[editedRule.RegionId]
        .ToPixelRegion(80, 80) == new PixelRegion(8, 8, 40, 40),
    "Redraw selected, then dragging, should update the existing region.");
editor.PrepareNewRegionCommand.Execute(null);
editor.ApplyRegionSelection(0.7, 0.7, 0.2, 0.2);
editor.AddRuleCommand.Execute(null);
Assert(editorProfile.Recognition.Events.Single().Rules.Count == 2,
    "A new drawn region should allow adding another rule.");
editor.SaveProfileCommand.Execute(null);
persistedEditorProfile = editorStore.Load().Single();
RecognitionProfileValidator.Validate(persistedEditorProfile.Recognition!);
Assert(persistedEditorProfile.Recognition!.Events.Single().Rules.Count == 2,
    "Multiple saved recognition rules should survive JSON persistence.");

var automaticStore = new RoundTripProfileStore();
var automaticProfile = new GameProfile
{
    Name = "Automatic setup test",
    ExecutableName = "automatic-setup.exe",
    ExecutablePath = @"C:\Games\automatic-setup.exe"
};
var automaticCapture = new SequenceScreenCaptureService(normalCapture, eventCapture, normalCapture);
var automaticCoordinator = new GameRecognitionCoordinator(
    automaticCapture,
    RecognitionStrategies.CreateDefault());
var automaticEditor = new ProfileEditorViewModel(
    new ObservableCollection<GameProfile> { automaticProfile },
    automaticStore,
    new TestWindowLocator(),
    automaticCapture,
    automaticCoordinator);
// The two screens can be captured in either order: gameplay first here.
automaticEditor.CaptureNormalScreenCommand.Execute(null);
Assert(automaticCapture.CaptureCount == 1 && automaticEditor.HasNormalSample && !automaticEditor.HasEventSample &&
       !automaticEditor.CreateRecognitionProfileCommand.CanExecute(null),
    "A gameplay screen should be capturable before the death screen, and one sample is not enough to create a profile.");
automaticEditor.CaptureFrameCommand.Execute(null);
Assert(automaticCapture.CaptureCount == 2 && automaticEditor.HasEventSample && automaticEditor.HasNormalSample,
    "Capturing the death screen should keep the earlier gameplay screen.");
// Delete undoes one capture without touching the other.
automaticEditor.DeleteNormalSampleCommand.Execute(null);
Assert(!automaticEditor.HasNormalSample && automaticEditor.HasEventSample && automaticEditor.IsFrameCaptured,
    "Deleting the gameplay screen should keep the death screen.");
automaticEditor.CreateRecognitionProfileCommand.Execute(null);
Assert(automaticProfile.Recognition is null &&
       automaticEditor.Status.Contains("normal screen", StringComparison.OrdinalIgnoreCase),
    "One event sample should prompt for normal gameplay instead of creating an unreliable profile.");
automaticEditor.CaptureNormalScreenCommand.Execute(null);
Assert(automaticCapture.CaptureCount == 3 && automaticEditor.HasNormalSample,
    "The normal sample should also be captured only by explicit user action.");
automaticEditor.CreateRecognitionProfileCommand.Execute(null);
Assert(
    System.Threading.SpinWait.SpinUntil(
        () => !automaticEditor.IsCreatingProfile,
        TimeSpan.FromSeconds(10)),
    "Automatic profile generation should complete promptly.");
Assert(automaticProfile.Recognition is not null && automaticEditor.IsTestCurrent,
    "A validated and tested generated profile should be applied.");
Assert(!automaticEditor.HasUnsavedChanges,
    "Automatic profile creation should save the validated profile.");
Assert(automaticCapture.CaptureCount == 3,
    "Profile generation and testing must not trigger additional captures.");
var automaticallySaved = automaticStore.Load().Single();
RecognitionProfileValidator.Validate(automaticallySaved.Recognition!);
Assert(automaticallySaved.Recognition!.Events.Single().Rules.Count == 1,
    "The generated profile should persist through the existing profile store.");
automaticEditor.DeleteRecognitionProfileCommand.Execute(null);
Assert(automaticProfile.Recognition is null &&
       automaticStore.Load().Single().Recognition is null,
    "Manual profile deletion should persist without deleting the configured game.");

var secondGame = new GameProfile
{
    Name = "Second game",
    ExecutableName = "second.exe",
    ExecutablePath = @"C:\Games\second.exe"
};
editorProfiles.Add(secondGame);
editor.SelectedProfile = secondGame;
Assert(!editor.IsFrameCaptured && editor.CapturedImage is null,
    "Switching games should clear the previous game's captured frame.");
Assert(editor.OverallResult.Length == 0 && !editor.TestProfileCommand.CanExecute(null),
    "Switching games should clear stale results and require a new manual capture.");

var largeFrameProfile = new GameProfile
{
    Name = "Large frame test",
    ExecutableName = "large-frame.exe",
    ExecutablePath = @"C:\Games\large-frame.exe"
};
var largeFrameProfiles = new ObservableCollection<GameProfile> { largeFrameProfile };
var largeFrameCapture = new CountingScreenCaptureService(CreateEditorFrame(1920, 1080));
var largeFrameCoordinator = new GameRecognitionCoordinator(
    largeFrameCapture,
    RecognitionStrategies.CreateDefault());
var largeFrameEditor = new ProfileEditorViewModel(
    largeFrameProfiles,
    new RoundTripProfileStore(),
    new TestWindowLocator(),
    largeFrameCapture,
    largeFrameCoordinator);
largeFrameEditor.AddEventCommand.Execute(null);
largeFrameEditor.MinimumFrameWidth = 1;
largeFrameEditor.MinimumFrameHeight = 1;
largeFrameEditor.CaptureFrameCommand.Execute(null);
largeFrameEditor.ApplyRegionSelection(0.125, 0.25, 0.5, 0.5);
largeFrameEditor.AddRuleCommand.Execute(null);
var largeRegionId = largeFrameProfile.Recognition!.Events.Single().Rules.Single().RegionId;
Assert(
    largeFrameProfile.Recognition.DisplayModes[0].Regions[largeRegionId]
        .ToPixelRegion(1920, 1080) == new PixelRegion(240, 270, 960, 540),
    "Normalized region selection should remain accurate at a different frame resolution.");

Console.WriteLine("Recognition profile, legacy JSON, normalized selection, rule CRUD, stale-test handling, color evaluation, temporal confirmation, cooldown, capture throttle, and persistence checks passed.");

ChallengeTests.Run();
Console.WriteLine("Push-up counter, challenge manager, overlay, background monitor, profile store, and settings checks passed.");

PoseTests.Run();
Console.WriteLine("Push-up detector, pose session lifecycle, and MoveNet model checks passed.");

CalibrationTests.Run();
Console.WriteLine("Push-up calibration, calibrated detection, sensitivity levels, persistence, and calibration workflow checks passed.");

UpdateTests.Run();

SoundTests.Run();
Console.WriteLine("Sound files, overrides, detector events, and overlay/calibration sound cue checks passed.");

StrategyTests.Run();
Console.WriteLine("Image matching, OCR text matching, cheap-first evaluation, and image-based automatic setup checks passed.");
CaptureTests.Run();
Console.WriteLine("Capture method fallback (PrintWindow to Windows Graphics Capture) checks passed.");
FalsePositiveTests.Run();
Console.WriteLine("False-trigger library checks passed.");
AudioCueTests.Run();
Console.WriteLine("Sound cue matching checks passed.");
UsabilityTests.Run();
Console.WriteLine("Start with Windows, tray, first-run guidance, and main window layout checks passed.");
return 0;

static GameProfile CreateProfile()
{
    var mode = new RecognitionDisplayMode
    {
        MinimumAspectRatio = 1,
        MaximumAspectRatio = 3,
        MinimumWidth = 1,
        MinimumHeight = 1
    };
    mode.Regions.Add("banner", new NormalizedRegion
    {
        X = 0.25,
        Y = 0.25,
        Width = 0.5,
        Height = 0.5
    });

    return new GameProfile
    {
        Name = "Recognition test",
        ExecutableName = "test.exe",
        ExecutablePath = @"C:\Games\test.exe",
        Recognition = new RecognitionProfile
        {
            Capture = new RecognitionCaptureOptions
            {
                MinimumIntervalMilliseconds = 1200,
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
                            Strategy = "colorRegion",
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
                        SampleWindowMilliseconds = 500,
                        CooldownMilliseconds = 1000
                    }
                }
            }
        }
    };
}

static CapturedFrame CreateFrame(bool redCenter)
{
    const int width = 8;
    const int height = 8;
    var pixels = new byte[width * height * 4];

    for (var y = 0; y < height; y++)
    {
        for (var x = 0; x < width; x++)
        {
            var offset = ((y * width) + x) * 4;
            var inCenter = x is >= 2 and < 6 && y is >= 2 and < 6;

            if (redCenter && inCenter)
            {
                pixels[offset + 2] = 255;
            }
            else
            {
                pixels[offset] = 255;
            }

            pixels[offset + 3] = 255;
        }
    }

    return new CapturedFrame(width, height, pixels);
}

static CapturedFrame CreateEditorFrame(int width = 80, int height = 80)
{
    var pixels = new byte[width * height * 4];

    for (var y = 0; y < height; y++)
    {
        for (var x = 0; x < width; x++)
        {
            var offset = ((y * width) + x) * 4;
            var inCenter =
                x >= width / 4 && x < 3 * width / 4 &&
                y >= height / 4 && y < 3 * height / 4;
            pixels[offset + (inCenter ? 2 : 0)] = 255;
            pixels[offset + 3] = 255;
        }
    }

    return new CapturedFrame(width, height, pixels);
}

static CapturedFrame CreateSolidFrame(int width, int height, byte red, byte green, byte blue)
{
    var pixels = new byte[width * height * 4];
    for (var offset = 0; offset < pixels.Length; offset += 4)
    {
        pixels[offset] = blue;
        pixels[offset + 1] = green;
        pixels[offset + 2] = red;
        pixels[offset + 3] = 255;
    }

    return new CapturedFrame(width, height, pixels);
}

static void Assert(bool condition, string message)
{
    if (!condition)
    {
        throw new InvalidOperationException(message);
    }
}

sealed class UnusedScreenCaptureService : IScreenCaptureService
{
    public CapturedFrame CaptureWindow(IntPtr windowHandle)
    {
        throw new NotSupportedException("The synthetic-frame tests do not capture windows.");
    }
}

sealed class CountingScreenCaptureService : IScreenCaptureService
{
    private readonly CapturedFrame _frame;

    public CountingScreenCaptureService(CapturedFrame frame)
    {
        _frame = frame;
    }

    public int CaptureCount { get; private set; }

    public CapturedFrame CaptureWindow(IntPtr windowHandle)
    {
        CaptureCount++;
        return _frame;
    }
}

sealed class SequenceScreenCaptureService : IScreenCaptureService
{
    private readonly Queue<CapturedFrame> _frames;

    public SequenceScreenCaptureService(params CapturedFrame[] frames)
    {
        _frames = new Queue<CapturedFrame>(frames);
    }

    public int CaptureCount { get; private set; }

    public CapturedFrame CaptureWindow(IntPtr windowHandle)
    {
        CaptureCount++;
        return _frames.Dequeue();
    }
}

sealed class TestWindowLocator : IGameWindowLocator
{
    public GameWindowLookupResult FindWindow(GameProfile profile) =>
        new(true, 101, new IntPtr(123), "Test window found.");
}

sealed class RoundTripProfileStore : IGameProfileStore
{
    private string _json = "[]";

    public IReadOnlyList<GameProfile> Load() =>
        JsonSerializer.Deserialize<List<GameProfile>>(_json) ?? new List<GameProfile>();

    public void Save(IEnumerable<GameProfile> profiles) =>
        _json = JsonSerializer.Serialize(profiles);
}
