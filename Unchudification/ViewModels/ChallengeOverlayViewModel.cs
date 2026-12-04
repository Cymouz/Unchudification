using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Unchudification.ExerciseSystem;
using Unchudification.Services;

namespace Unchudification.ViewModels;

public sealed class ChallengeOverlayViewModel : ViewModelBase
{
    private readonly PushUpCounter _counter;
    private readonly Func<DateTimeOffset> _clock;
    private readonly Func<PoseVerificationSession>? _sessionFactory;
    private readonly Dispatcher _dispatcher;
    private readonly CameraPreview _preview;
    private readonly ISoundService _sounds;
    private PoseVerificationSession? _session;
    private WriteableBitmap? _previewImage;
    private string _cameraStatus;
    private string _poseStatus = string.Empty;
    private bool _isCameraActive;
    private bool _isStartingCamera;
    private bool _finished;

    public ChallengeOverlayViewModel(
        ChallengeRequest request,
        Func<DateTimeOffset>? clock = null,
        Func<PoseVerificationSession>? sessionFactory = null,
        ISoundService? sounds = null)
    {
        _sounds = sounds ?? NullSoundService.Instance;
        Request = request ?? throw new ArgumentNullException(nameof(request));
        _clock = clock ?? (() => DateTimeOffset.UtcNow);
        _sessionFactory = sessionFactory;
        _dispatcher = Dispatcher.CurrentDispatcher;
        _preview = new CameraPreview(_dispatcher, image => PreviewImage = image);
        _counter = new PushUpCounter(request.Target);
        _cameraStatus = sessionFactory is null
            ? string.Empty
            : "Starting camera...";
        CountRepetitionCommand = new RelayCommand(CountRepetition, () => IsManualCountingAllowed && !_counter.IsComplete);
        CountManuallyCommand = new RelayCommand(() => _ = SwitchToManualAsync(), () => IsCameraActive || _isStartingCamera);
        SkipCommand = new RelayCommand(Skip, () => !_finished);
    }

    /// <summary>Raised once, when the challenge is completed or skipped.</summary>
    public event EventHandler<ChallengeOutcome>? Finished;

    public ChallengeRequest Request { get; }
    public RelayCommand CountRepetitionCommand { get; }
    public RelayCommand CountManuallyCommand { get; }
    public RelayCommand SkipCommand { get; }

    public string Title => Request.IsTest ? "Test challenge" : $"{Request.EventName} detected";
    public string GameName => Request.GameName;
    public int Count => _counter.Count;
    public int Target => _counter.Target;
    public string ProgressText => $"{_counter.Count} / {_counter.Target}";

    /// <summary>One entry per push-up (true = done), drawn as tally marks. Empty for very large targets.</summary>
    public IReadOnlyList<bool> Tally => _counter.Target is > 0 and <= MaxTallyMarks
        ? Enumerable.Range(0, _counter.Target).Select(index => index < _counter.Count).ToArray()
        : Array.Empty<bool>();

    private const int MaxTallyMarks = 50;
    public bool IsComplete => _counter.IsComplete;
    public bool IsFinished => _finished;

    public string Instruction => _counter.IsComplete
        ? "Challenge complete. Nice work!"
        : $"Do {_counter.Remaining} more push-up{(_counter.Remaining == 1 ? string.Empty : "s")}.";

    public string CameraStatus
    {
        get => _cameraStatus;
        private set => SetProperty(ref _cameraStatus, value);
    }

    public string PoseStatus
    {
        get => _poseStatus;
        private set => SetProperty(ref _poseStatus, value);
    }

    public bool IsCameraActive
    {
        get => _isCameraActive;
        private set
        {
            SetProperty(ref _isCameraActive, value);
            RaisePropertyChanged(nameof(IsManualCountingAllowed));
            CountRepetitionCommand.RaiseCanExecuteChanged();
            CountManuallyCommand.RaiseCanExecuteChanged();
        }
    }

    /// <summary>Manual counting is the fallback whenever the camera is not verifying.</summary>
    public bool IsManualCountingAllowed => !_isCameraActive && !_isStartingCamera && !_finished;

    public WriteableBitmap? PreviewImage
    {
        get => _previewImage;
        private set => SetProperty(ref _previewImage, value);
    }

    /// <summary>Announces the challenge with a sound, then starts verification.</summary>
    public async Task BeginAsync()
    {
        _sounds.Play(SoundCue.ChallengeStarted);
        await StartVerificationAsync();
    }

    /// <summary>Starts camera verification if configured; falls back to manual counting on any failure.</summary>
    public async Task StartVerificationAsync()
    {
        if (_sessionFactory is null || _finished || _session is not null)
        {
            return;
        }

        SetStartingCamera(true);
        PoseVerificationSession? session = null;
        try
        {
            session = _sessionFactory();
            session.PushUpEventOccurred += HandlePushUpEvent;
            session.FrameProcessed += HandleFrameProcessed;
            session.Failed += HandleSessionFailed;
            _session = session;
            await session.StartAsync();
            if (_finished || _session != session)
            {
                return;
            }

            IsCameraActive = true;
            CameraStatus = string.Empty; // The camera picture itself shows that it is on.
            PoseStatus = "Get into position, side on to the camera.";
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            // Any camera/model failure (missing device, privacy block, missing native runtime)
            // must leave the challenge usable, so fall back to manual counting.
            if (session is not null && _session == session)
            {
                await StopVerificationAsync();
            }

            CameraStatus = exception is FileNotFoundException
                ? "The pose model file is missing, so push-ups are counted by hand."
                : $"Camera unavailable: {exception.Message}";
        }
        finally
        {
            SetStartingCamera(false);
        }
    }

    /// <summary>Stops the camera and releases the model. Safe to call repeatedly.</summary>
    public async Task StopVerificationAsync()
    {
        var session = _session;
        _session = null;
        if (session is null)
        {
            return;
        }

        session.PushUpEventOccurred -= HandlePushUpEvent;
        session.FrameProcessed -= HandleFrameProcessed;
        session.Failed -= HandleSessionFailed;
        IsCameraActive = false;
        await session.DisposeAsync();
    }

    /// <summary>Counts a manually reported repetition (Space key or button).</summary>
    public void CountRepetition()
    {
        if (IsManualCountingAllowed)
        {
            RecordRepetition();
        }
        else if (!_finished)
        {
            // The camera is counting; tell the user their key press was not used.
            _sounds.Play(SoundCue.RepetitionDeclined);
        }
    }

    /// <summary>The emergency exit. Always available; never blocked.</summary>
    public void Skip() => Finish(ChallengeOutcome.Skipped);

    private async Task SwitchToManualAsync()
    {
        await StopVerificationAsync();
        _preview.Clear();
        PoseStatus = string.Empty;
        CameraStatus = string.Empty;
    }

    private void RecordRepetition()
    {
        if (_finished)
        {
            return;
        }

        if (!_counter.TryRecordRepetition(_clock()))
        {
            _sounds.Play(SoundCue.RepetitionDeclined);
            return;
        }

        _sounds.Play(_counter.IsComplete ? SoundCue.ChallengeCompleted : SoundCue.RepetitionCounted);

        RaisePropertyChanged(nameof(Count));
        RaisePropertyChanged(nameof(ProgressText));
        RaisePropertyChanged(nameof(Tally));
        RaisePropertyChanged(nameof(Instruction));
        RaisePropertyChanged(nameof(IsComplete));
        CountRepetitionCommand.RaiseCanExecuteChanged();

        if (_counter.IsComplete)
        {
            Finish(ChallengeOutcome.Completed);
        }
    }

    private void Finish(ChallengeOutcome outcome)
    {
        if (_finished)
        {
            return;
        }

        _finished = true;
        RaisePropertyChanged(nameof(IsFinished));
        RaisePropertyChanged(nameof(IsManualCountingAllowed));
        CountRepetitionCommand.RaiseCanExecuteChanged();
        SkipCommand.RaiseCanExecuteChanged();
        _ = StopVerificationAsync();
        Finished?.Invoke(this, outcome);
    }

    private void SetStartingCamera(bool value)
    {
        _isStartingCamera = value;
        RaisePropertyChanged(nameof(IsManualCountingAllowed));
        CountRepetitionCommand.RaiseCanExecuteChanged();
        CountManuallyCommand.RaiseCanExecuteChanged();
    }

    private void HandlePushUpEvent(object? sender, PushUpEvent pushUpEvent)
    {
        _dispatcher.BeginInvoke(new Action(() =>
        {
            if (!ReferenceEquals(sender, _session) || _finished)
            {
                return;
            }

            ApplyPushUpEvent(pushUpEvent);
        }));
    }

    /// <summary>Applies a detector event on the UI thread. Public for tests.</summary>
    public void ApplyPushUpEvent(PushUpEvent pushUpEvent)
    {
        switch (pushUpEvent)
        {
            case PushUpEvent.Counted:
                RecordRepetition();
                break;
            case PushUpEvent.ReachedUp:
                _sounds.Play(SoundCue.PositionUp);
                break;
            case PushUpEvent.ReachedDown:
                _sounds.Play(SoundCue.PositionDown);
                break;
            case PushUpEvent.Declined:
                _sounds.Play(SoundCue.RepetitionDeclined);
                break;
        }
    }

    private void HandleSessionFailed(object? sender, Exception exception)
    {
        _dispatcher.BeginInvoke(new Action(async () =>
        {
            if (!ReferenceEquals(sender, _session))
            {
                return;
            }

            await StopVerificationAsync();
            CameraStatus = $"Camera counting stopped ({exception.Message}). Count by hand instead.";
        }));
    }

    /// <summary>Screen review only: shows a still picture as if the camera were counting.</summary>
    internal void ShowCameraForReview(WriteableBitmap image, string poseStatus)
    {
        IsCameraActive = true;
        PreviewImage = image;
        PoseStatus = poseStatus;
        CameraStatus = string.Empty;
    }

    private void HandleFrameProcessed(object? sender, PoseFrameResult result)
    {
        _preview.Present(
            result,
            () => ReferenceEquals(sender, _session),
            () =>
            {
                if (result.Update is { } update)
                {
                    PoseStatus = update.Status;
                }
            });
    }
}
