using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Unchudification.Models;

namespace Unchudification.Services;

public sealed record MonitoredGame(GameProfile Profile, int ProcessId);

public sealed class GameEventDetectedEventArgs : EventArgs
{
    public GameEventDetectedEventArgs(
        GameProfile profile,
        int processId,
        IntPtr windowHandle,
        GameRecognitionResult recognitionEvent)
    {
        Profile = profile;
        ProcessId = processId;
        WindowHandle = windowHandle;
        Event = recognitionEvent;
    }

    public GameProfile Profile { get; }
    public int ProcessId { get; }
    public IntPtr WindowHandle { get; }
    public GameRecognitionResult Event { get; }
}

/// <summary>
/// Runs recognition in the background only while a configured game with a recognition
/// profile is running. The timer is stopped entirely when nothing needs watching, and
/// capture is skipped while paused (for example during an active challenge).
/// </summary>
/// <remarks>
/// Profiles passed to <see cref="SetGames"/> must be snapshots the UI will not mutate:
/// recognition runs on a thread-pool thread.
/// </remarks>
public sealed class BackgroundRecognitionMonitor : IDisposable
{
    private static readonly TimeSpan MinimumTickInterval = TimeSpan.FromMilliseconds(250);
    private static readonly TimeSpan FailureBackoff = TimeSpan.FromSeconds(5);

    private readonly object _gate = new();
    private readonly GameRecognitionCoordinator _coordinator;
    private readonly IProcessWindowResolver _windowResolver;
    private readonly Func<DateTimeOffset> _clock;
    private readonly Dictionary<int, DateTimeOffset> _retryAfter = new();
    private readonly Dictionary<int, int> _blankFrames = new();

    /// <summary>Consecutive blank captures before telling the user capture may not work for that game.</summary>
    public const int BlankFramesBeforeWarning = 10;
    private MonitoredGame[] _games = Array.Empty<MonitoredGame>();
    private HashSet<int> _forgottenProcesses = new();
    private Timer? _timer;
    private TimeSpan _tickInterval;
    private string? _lastStatus;
    private int _isTicking;
    private readonly bool _useTimer;
    private bool _paused;
    private bool _disposed;

    public BackgroundRecognitionMonitor(
        GameRecognitionCoordinator coordinator,
        IProcessWindowResolver windowResolver,
        Func<DateTimeOffset>? clock = null,
        bool useTimer = true)
    {
        _useTimer = useTimer;
        _coordinator = coordinator ?? throw new ArgumentNullException(nameof(coordinator));
        _windowResolver = windowResolver ?? throw new ArgumentNullException(nameof(windowResolver));
        _clock = clock ?? (() => DateTimeOffset.UtcNow);
    }

    /// <summary>Raised on a thread-pool thread when an event is newly confirmed.</summary>
    public event EventHandler<GameEventDetectedEventArgs>? GameEventDetected;

    /// <summary>Raised on a thread-pool thread when the monitor's status text changes.</summary>
    public event EventHandler<string>? StatusChanged;

    /// <summary>True while at least one running game is being watched.</summary>
    public bool IsRunning
    {
        get
        {
            lock (_gate)
            {
                return _games.Length > 0;
            }
        }
    }

    public bool IsPaused
    {
        get
        {
            lock (_gate)
            {
                return _paused;
            }
        }
    }

    /// <summary>Replaces the set of running games to watch. Games without recognition are ignored.</summary>
    public void SetGames(IEnumerable<MonitoredGame> games)
    {
        ArgumentNullException.ThrowIfNull(games);
        var watchable = games
            .Where(game => game.Profile.IsEnabled &&
                           game.Profile.Recognition is { Events.Count: > 0 })
            .ToArray();

        string status;
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            var removed = _games
                .Select(game => game.ProcessId)
                .Except(watchable.Select(game => game.ProcessId));
            foreach (var processId in removed)
            {
                _forgottenProcesses.Add(processId);
            }

            _games = watchable;
            UpdateTimerLocked();
            status = DescribeLocked();
        }

        ReportStatus(status);
    }

    public void Pause()
    {
        lock (_gate)
        {
            _paused = true;
        }

        ReportStatus("Recognition paused during challenge.");
    }

    public void Resume()
    {
        string status;
        lock (_gate)
        {
            _paused = false;
            status = DescribeLocked();
        }

        ReportStatus(status);
    }

    /// <summary>Runs one recognition pass synchronously. Exposed for deterministic tests.</summary>
    public void RunOnce()
    {
        if (Interlocked.Exchange(ref _isTicking, 1) != 0)
        {
            return;
        }

        try
        {
            RunOnceCore();
        }
        finally
        {
            Volatile.Write(ref _isTicking, 0);
        }
    }

    public void Dispose()
    {
        Timer? timer;
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            timer = _timer;
            _timer = null;
            _games = Array.Empty<MonitoredGame>();
        }

        if (timer is not null)
        {
            using var callbackCompleted = new ManualResetEvent(initialState: false);
            if (timer.Dispose(callbackCompleted))
            {
                callbackCompleted.WaitOne();
            }
        }
    }

    private void UpdateTimerLocked()
    {
        if (_games.Length == 0 || !_useTimer)
        {
            _timer?.Dispose();
            _timer = null;
            return;
        }

        // The coordinator throttles each game to its own capture interval; tick at the fastest one.
        var interval = TimeSpan.FromMilliseconds(_games.Min(game =>
            game.Profile.Recognition!.Capture.MinimumIntervalMilliseconds));
        if (interval < MinimumTickInterval)
        {
            interval = MinimumTickInterval;
        }

        if (_timer is null)
        {
            _tickInterval = interval;
            _timer = new Timer(_ => RunOnce(), null, interval, interval);
        }
        else if (_tickInterval != interval)
        {
            _tickInterval = interval;
            _timer.Change(interval, interval);
        }
    }

    private void RunOnceCore()
    {
        MonitoredGame[] games;
        int[] forgotten;
        lock (_gate)
        {
            if (_disposed || _paused || _games.Length == 0)
            {
                return;
            }

            games = _games;
            forgotten = _forgottenProcesses.ToArray();
            _forgottenProcesses = new HashSet<int>();
        }

        foreach (var processId in forgotten)
        {
            _coordinator.ForgetProcess(processId);
            _retryAfter.Remove(processId);
            _blankFrames.Remove(processId);
        }

        foreach (var game in games)
        {
            EvaluateGame(game);
        }
    }

    private void EvaluateGame(MonitoredGame game)
    {
        var now = _clock();
        if (_retryAfter.TryGetValue(game.ProcessId, out var retryAt) && now < retryAt)
        {
            return;
        }

        var recognition = game.Profile.Recognition!;
        var window = _windowResolver.Resolve(game.ProcessId, recognition.Capture.ForegroundWindowOnly);
        if (window == IntPtr.Zero)
        {
            return;
        }

        RecognitionRunResult result;
        try
        {
            result = _coordinator.EvaluateWindow(game.Profile, game.ProcessId, window, now);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            // Capture can fail transiently (window closing, minimized, unsupported renderer).
            _retryAfter[game.ProcessId] = now + FailureBackoff;
            ReportStatus($"Recognition error for {game.Profile.Name}: {exception.Message}");
            return;
        }

        _retryAfter.Remove(game.ProcessId);
        if (result.Captured && !result.IsSupported && result.Status is not null)
        {
            ReportStatus($"{game.Profile.Name}: {result.Status}");
        }
        else if (result.Captured && result.Frame is { } frame && frame.IsBlank())
        {
            // Death screens can be black briefly; a long run of blank frames means capture is failing.
            var blank = _blankFrames[game.ProcessId] = _blankFrames.GetValueOrDefault(game.ProcessId) + 1;
            ReportStatus(blank >= BlankFramesBeforeWarning
                ? $"{game.Profile.Name}: screen captures are blank. The game may not support window capture; try borderless or windowed mode."
                : $"Watching {game.Profile.Name} for events.");
        }
        else if (result.Captured)
        {
            _blankFrames.Remove(game.ProcessId);
            ReportStatus($"Watching {game.Profile.Name} for events.");
        }

        if (result.AwaitsConfirmation)
        {
            // Take the confirming screenshot soon rather than a whole interval later.
            lock (_gate)
            {
                _timer?.Change(GameRecognitionCoordinator.ConfirmationDelay, _tickInterval);
            }
        }

        foreach (var detected in result.Events.Where(item => item.EventDetected))
        {
            GameEventDetected?.Invoke(
                this,
                new GameEventDetectedEventArgs(game.Profile, game.ProcessId, window, detected));
        }
    }

    private string DescribeLocked()
    {
        if (_games.Length == 0)
        {
            return "No running game has a recognition profile.";
        }

        if (_paused)
        {
            return "Recognition paused during challenge.";
        }

        return $"Watching {string.Join(", ", _games.Select(game => game.Profile.Name).Distinct())} for events.";
    }

    private void ReportStatus(string status)
    {
        if (string.Equals(Interlocked.Exchange(ref _lastStatus, status), status, StringComparison.Ordinal))
        {
            return;
        }

        StatusChanged?.Invoke(this, status);
    }
}
