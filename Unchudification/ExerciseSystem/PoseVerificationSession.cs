using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;

namespace Unchudification.ExerciseSystem;

public sealed record PoseFrameResult(CameraFrame Frame, Pose? Pose, PushUpUpdate? Update, TimeSpan InferenceDuration);

/// <summary>
/// One challenge's worth of camera-based verification. Lifecycle (Project.md §5.2):
/// start camera → load model → estimate poses on a single worker thread (latest frame
/// wins, older frames are dropped) → stop camera → dispose model.
/// </summary>
public sealed class PoseVerificationSession : IAsyncDisposable
{
    private readonly ICameraSource _camera;
    private readonly Func<IPoseEstimator> _estimatorFactory;
    private readonly PushUpDetector _detector;
    private readonly AutoResetEvent _frameSignal = new(false);
    private readonly CancellationTokenSource _stopping = new();
    private CameraFrame? _pendingFrame;
    private IPoseEstimator? _estimator;
    private Thread? _worker;
    private int _disposed;

    public PoseVerificationSession(
        ICameraSource camera,
        Func<IPoseEstimator> estimatorFactory,
        PushUpDetector? detector = null)
    {
        _camera = camera ?? throw new ArgumentNullException(nameof(camera));
        _estimatorFactory = estimatorFactory ?? throw new ArgumentNullException(nameof(estimatorFactory));
        _detector = detector ?? new PushUpDetector();
    }

    /// <summary>Raised on the worker thread when a repetition is recognized.</summary>
    public event EventHandler? RepetitionDetected;

    /// <summary>
    /// Raised on the worker thread for every detector event (position reached, counted,
    /// declined). Unlike preview frames these are never dropped.
    /// </summary>
    public event EventHandler<PushUpEvent>? PushUpEventOccurred;

    /// <summary>Raised on the worker thread after each processed frame.</summary>
    public event EventHandler<PoseFrameResult>? FrameProcessed;

    /// <summary>Raised on the worker thread if inference fails; the session stops processing.</summary>
    public event EventHandler<Exception>? Failed;

    public TimeSpan ModelLoadDuration { get; private set; }

    /// <summary>Loads the model and starts the camera. Throws on failure after cleaning up.</summary>
    public async Task StartAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        var stoppingToken = _stopping.Token;
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, stoppingToken);
        try
        {
            var loadStart = Stopwatch.GetTimestamp();
            var estimator = await Task.Run(_estimatorFactory, linked.Token);
            ModelLoadDuration = Stopwatch.GetElapsedTime(loadStart);
            if (Volatile.Read(ref _disposed) != 0)
            {
                // Stopped (challenge skipped) while the model was loading: release it, start nothing.
                estimator.Dispose();
                throw new OperationCanceledException("Verification was stopped while starting.");
            }

            _estimator = estimator;
            _worker = new Thread(() => ProcessFrames(stoppingToken))
            {
                IsBackground = true,
                Name = "Pose verification",
                Priority = ThreadPriority.BelowNormal
            };
            _worker.Start();

            _camera.FrameArrived += HandleFrameArrived;
            await _camera.StartAsync(linked.Token);
            if (Volatile.Read(ref _disposed) != 0)
            {
                // Stopped while the camera was starting: make sure it is off again.
                await _camera.DisposeAsync();
                throw new OperationCanceledException("Verification was stopped while starting.");
            }
        }
        catch
        {
            await DisposeAsync();
            throw;
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        _camera.FrameArrived -= HandleFrameArrived;
        _stopping.Cancel();
        _frameSignal.Set();
        try
        {
            await _camera.DisposeAsync();
        }
        finally
        {
            if (_worker is not null && _worker != Thread.CurrentThread)
            {
                _worker.Join(TimeSpan.FromSeconds(5));
            }

            _estimator?.Dispose();
            _estimator = null;
            // Numbers only (see PushUpTrace); written once the worker has stopped.
            _detector.Trace?.Save();
            _pendingFrame = null;
            _frameSignal.Dispose();
            _stopping.Dispose();
        }
    }

    private void HandleFrameArrived(object? sender, CameraFrame frame)
    {
        if (Volatile.Read(ref _disposed) != 0)
        {
            return;
        }

        Interlocked.Exchange(ref _pendingFrame, frame);
        try
        {
            _frameSignal.Set();
        }
        catch (ObjectDisposedException)
        {
        }
    }

    private void ProcessFrames(CancellationToken token)
    {
        try
        {
            ProcessFramesCore(token);
        }
        catch (ObjectDisposedException)
        {
            // The session was disposed while this thread was waiting; nothing left to do.
        }
    }

    private void ProcessFramesCore(CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            _frameSignal.WaitOne();
            if (token.IsCancellationRequested)
            {
                return;
            }

            var frame = Interlocked.Exchange(ref _pendingFrame, null);
            var estimator = _estimator;
            if (frame is null || estimator is null)
            {
                continue;
            }

            try
            {
                var start = Stopwatch.GetTimestamp();
                var pose = estimator.Estimate(frame);
                var duration = Stopwatch.GetElapsedTime(start);
                var update = _detector.Process(pose);
                if (update.RepetitionCompleted)
                {
                    RepetitionDetected?.Invoke(this, EventArgs.Empty);
                }

                if (update.Event != PushUpEvent.None)
                {
                    PushUpEventOccurred?.Invoke(this, update.Event);
                }

                FrameProcessed?.Invoke(this, new PoseFrameResult(frame, pose, update, duration));
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                Failed?.Invoke(this, exception);
                return;
            }
        }
    }
}
