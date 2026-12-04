using System;
using System.Threading.Tasks;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Unchudification.ExerciseSystem;
using Unchudification.Services;

namespace Unchudification.ViewModels;

public enum CalibrationStep
{
    NotStarted,
    StartingCamera,
    Positioning,
    Recording,
    Succeeded,
    Failed
}

/// <summary>
/// Guides the user through push-up calibration: get in view â†’ do a few slow push-ups â†’
/// review the measured range â†’ save. The camera runs only between Start and the result.
/// </summary>
public sealed class CalibrationViewModel : ViewModelBase
{
    public const int RequiredVisibleFrames = 10;
    public static readonly TimeSpan RecordingTimeout = TimeSpan.FromSeconds(60);

    private readonly Func<PoseVerificationSession> _sessionFactory;
    private readonly Func<DateTimeOffset> _clock;
    private readonly Dispatcher _dispatcher;
    private readonly CameraPreview _preview;
    private readonly int _requiredRepetitions;
    private readonly ISoundService _sounds;
    private PoseVerificationSession? _session;
    private PushUpCalibrator _calibrator;
    private CalibrationStep _step = CalibrationStep.NotStarted;
    private DateTimeOffset _recordingStartedAt;
    private int _visibleFrames;
    private WriteableBitmap? _previewImage;
    private string _instruction;
    private string _poseStatus = string.Empty;
    private string _angleText = string.Empty;
    private string _resultText = string.Empty;

    public CalibrationViewModel(
        Func<PoseVerificationSession> sessionFactory,
        PushUpCalibration? currentCalibration = null,
        Func<DateTimeOffset>? clock = null,
        int requiredRepetitions = 3,
        ISoundService? sounds = null)
    {
        _sounds = sounds ?? NullSoundService.Instance;
        _sessionFactory = sessionFactory ?? throw new ArgumentNullException(nameof(sessionFactory));
        _clock = clock ?? (() => DateTimeOffset.UtcNow);
        _requiredRepetitions = requiredRepetitions;
        _calibrator = new PushUpCalibrator(requiredRepetitions);
        _dispatcher = Dispatcher.CurrentDispatcher;
        _preview = new CameraPreview(_dispatcher, image => PreviewImage = image);
        CurrentCalibrationText = currentCalibration?.Describe() ??
                                 "Until you save, the default thresholds stay in use.";
        _instruction =
            "Place the camera to your side at floor or desk height, about 2 m away, so your shoulder, elbow and wrist are visible. " +
            $"Then press Start and do {requiredRepetitions} slow, full push-ups.";
        StartCommand = new RelayCommand(() => _ = StartAsync(), () => _step is CalibrationStep.NotStarted or CalibrationStep.Failed or CalibrationStep.Succeeded);
        SaveCommand = new RelayCommand(() => SaveRequested?.Invoke(this, EventArgs.Empty), () => Result is not null);
    }

    /// <summary>Raised when the user accepts the measured calibration.</summary>
    public event EventHandler? SaveRequested;

    public RelayCommand StartCommand { get; }
    public RelayCommand SaveCommand { get; }
    public PushUpCalibration? Result { get; private set; }
    public string CurrentCalibrationText { get; }

    public CalibrationStep Step
    {
        get => _step;
        private set
        {
            SetProperty(ref _step, value);
            RaisePropertyChanged(nameof(IsCameraActive));
            RaisePropertyChanged(nameof(StepTitle));
            RaisePropertyChanged(nameof(StartButtonText));
            StartCommand.RaiseCanExecuteChanged();
            SaveCommand.RaiseCanExecuteChanged();
        }
    }

    public bool IsCameraActive => _step is CalibrationStep.Positioning or CalibrationStep.Recording;

    public string StepTitle => _step switch
    {
        CalibrationStep.NotStarted => "Calibrate push-up detection",
        CalibrationStep.StartingCamera => "Starting camera...",
        CalibrationStep.Positioning => "Step 1 of 2: get into view",
        CalibrationStep.Recording => $"Step 2 of 2: do {_requiredRepetitions} slow push-ups",
        CalibrationStep.Succeeded => "Calibration complete",
        _ => "Calibration did not finish"
    };

    public string StartButtonText => _step == CalibrationStep.NotStarted ? "Start" : "Try again";

    public string Instruction
    {
        get => _instruction;
        private set => SetProperty(ref _instruction, value);
    }

    public string PoseStatus
    {
        get => _poseStatus;
        private set => SetProperty(ref _poseStatus, value);
    }

    public string AngleText
    {
        get => _angleText;
        private set => SetProperty(ref _angleText, value);
    }

    public string RepetitionText => $"{_calibrator.Repetitions} / {_requiredRepetitions}";

    public string ResultText
    {
        get => _resultText;
        private set => SetProperty(ref _resultText, value);
    }

    public WriteableBitmap? PreviewImage
    {
        get => _previewImage;
        private set => SetProperty(ref _previewImage, value);
    }

    public async Task StartAsync()
    {
        if (_step is CalibrationStep.StartingCamera or CalibrationStep.Positioning or CalibrationStep.Recording)
        {
            return;
        }

        ResetMeasurement();
        Step = CalibrationStep.StartingCamera;
        var session = _sessionFactory();
        session.FrameProcessed += HandleFrameProcessed;
        session.Failed += HandleSessionFailed;
        _session = session;
        try
        {
            await session.StartAsync();
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            if (_session != session)
            {
                // The window was closed while the camera started; no failure to report.
                return;
            }

            await StopAsync();
            Fail(exception is System.IO.FileNotFoundException
                ? "The pose model file is missing."
                : exception.Message);
            return;
        }

        if (_session != session)
        {
            return;
        }

        Step = CalibrationStep.Positioning;
        Instruction = "Get into the top push-up position, side-on to the camera. Calibration starts when your arm is clearly visible.";
    }

    /// <summary>Stops the camera and releases the model. Safe to call repeatedly.</summary>
    public async Task StopAsync()
    {
        var session = _session;
        _session = null;
        if (session is null)
        {
            return;
        }

        session.FrameProcessed -= HandleFrameProcessed;
        session.Failed -= HandleSessionFailed;
        await session.DisposeAsync();
    }

    /// <summary>Feeds one detector update. Called on the UI thread; public for tests.</summary>
    public void ProcessUpdate(PushUpUpdate update)
    {
        if (_step == CalibrationStep.Positioning)
        {
            PoseStatus = update.ElbowAngle is null ? update.Status : "Arm visible. Hold still...";
            _visibleFrames = update.ElbowAngle is null ? 0 : _visibleFrames + 1;
            if (_visibleFrames >= RequiredVisibleFrames)
            {
                _recordingStartedAt = _clock();
                Step = CalibrationStep.Recording;
                // "Go" cue: recording has started, the user can look at the floor now.
                _sounds.Play(SoundCue.PositionUp);
                Instruction = "Do slow, full push-ups: arms straight at the top, chest low at the bottom.";
            }

            UpdateAngle(update);
            return;
        }

        if (_step != CalibrationStep.Recording)
        {
            return;
        }

        UpdateAngle(update);
        if (update.ElbowAngle is { } angle)
        {
            PoseStatus = _calibrator.Progress == CalibrationProgress.WaitingForMovement
                ? "Lower your chest toward the floor."
                : "Good. Keep going.";
            if (_calibrator.AddSample(angle))
            {
                RaisePropertyChanged(nameof(RepetitionText));
            }

            // The final repetition is announced by the success/failure cue instead.
            if (_calibrator.Progress != CalibrationProgress.Complete)
            {
                switch (_calibrator.LastTransition)
                {
                    case CalibrationTransition.Counted:
                        _sounds.Play(SoundCue.RepetitionCounted);
                        break;
                    case CalibrationTransition.ReachedBottom:
                        _sounds.Play(SoundCue.PositionDown);
                        break;
                }
            }
        }
        else
        {
            PoseStatus = update.Status;
        }

        if (_calibrator.Progress == CalibrationProgress.Complete)
        {
            Finish();
        }
        else if (_clock() - _recordingStartedAt > RecordingTimeout)
        {
            Fail(_calibrator.TryCreateCalibration(_clock(), out _, out var error)
                ? "Calibration timed out."
                : error);
        }
    }

    private void Finish()
    {
        _ = StopAsync();
        if (_calibrator.TryCreateCalibration(_clock(), out var calibration, out var error))
        {
            Result = calibration;
            ResultText =
                $"Your elbow moved between {calibration!.ObservedBottomAngle:F0}Â° and {calibration.ObservedTopAngle:F0}Â°. " +
                $"Push-ups will count when your arms reach {calibration.UpAngle:F0}Â° at the top and {calibration.DownAngle:F0}Â° at the bottom.";
            Instruction = "Save to use these thresholds for every challenge, or try again.";
            PoseStatus = string.Empty;
            Step = CalibrationStep.Succeeded;
            _sounds.Play(SoundCue.CalibrationSucceeded);
        }
        else
        {
            Fail(error);
        }
    }

    private void Fail(string reason)
    {
        _ = StopAsync();
        Result = null;
        ResultText = reason;
        Instruction = "Adjust your position or camera and try again. Your previous calibration is unchanged.";
        PoseStatus = string.Empty;
        Step = CalibrationStep.Failed;
        _sounds.Play(SoundCue.CalibrationFailed);
    }

    private void ResetMeasurement()
    {
        _calibrator = new PushUpCalibrator(_requiredRepetitions);
        _visibleFrames = 0;
        Result = null;
        ResultText = string.Empty;
        AngleText = string.Empty;
        PoseStatus = string.Empty;
        _preview.Clear();
        RaisePropertyChanged(nameof(RepetitionText));
    }

    private void UpdateAngle(PushUpUpdate update)
    {
        AngleText = update.ElbowAngle is { } angle ? $"Elbow angle: {angle:F0}Â°" : "Elbow angle: â€”";
    }

    private void HandleFrameProcessed(object? sender, PoseFrameResult result)
    {
        _preview.Present(result, () => ReferenceEquals(sender, _session));
        if (result.Update is { } update)
        {
            // Every sample matters for calibration, so updates are queued, never dropped.
            _dispatcher.BeginInvoke(new Action(() =>
            {
                if (ReferenceEquals(sender, _session))
                {
                    ProcessUpdate(update);
                }
            }));
        }
    }

    private void HandleSessionFailed(object? sender, Exception exception)
    {
        _dispatcher.BeginInvoke(new Action(() =>
        {
            if (ReferenceEquals(sender, _session))
            {
                Fail($"Pose estimation stopped: {exception.Message}");
            }
        }));
    }
}
