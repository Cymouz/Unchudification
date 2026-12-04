using System;

namespace Unchudification.Services;

public enum ChallengeOutcome
{
    Completed,
    Skipped
}

public sealed record ChallengeRequest(
    string GameName,
    string EventName,
    int Target,
    int? ProcessId,
    IntPtr WindowHandle,
    DateTimeOffset StartedAt,
    bool IsTest);

public sealed record ChallengeResult(
    ChallengeRequest Request,
    ChallengeOutcome Outcome,
    int RepetitionsCompleted,
    DateTimeOffset EndedAt);

/// <summary>
/// The Event Manager: turns confirmed recognition events into at most one active
/// challenge, and suppresses new challenges for a grace period after one ends
/// (the death screen is often still visible when the player returns).
/// It owns no UI and no webcam; callers react to <see cref="ChallengeStarted"/>.
/// </summary>
public sealed class ChallengeManager
{
    public const int MinimumTarget = 1;
    public const int MaximumTarget = 200;

    private readonly Func<DateTimeOffset> _clock;
    private DateTimeOffset? _lastEndedAt;

    public ChallengeManager(Func<DateTimeOffset>? clock = null)
    {
        _clock = clock ?? (() => DateTimeOffset.UtcNow);
    }

    public event EventHandler<ChallengeRequest>? ChallengeStarted;
    public event EventHandler<ChallengeResult>? ChallengeEnded;

    public bool AutomaticChallengesEnabled { get; set; } = true;
    public TimeSpan GracePeriod { get; set; } = TimeSpan.FromSeconds(20);
    public ChallengeRequest? ActiveChallenge { get; private set; }

    public int CompletedCount { get; private set; }
    public int SkippedCount { get; private set; }
    public int TotalRepetitions { get; private set; }

    /// <summary>Starts a challenge for a detected game event unless one is suppressed.</summary>
    public bool TryStartFromDetection(
        string gameName,
        string eventName,
        int target,
        int processId,
        IntPtr windowHandle,
        out string reason)
    {
        if (!AutomaticChallengesEnabled)
        {
            reason = "Automatic challenges are turned off.";
            return false;
        }

        if (ActiveChallenge is not null)
        {
            reason = "A challenge is already active.";
            return false;
        }

        var now = _clock();
        if (_lastEndedAt is not null && now - _lastEndedAt.Value < GracePeriod)
        {
            reason = "Ignored: still within the post-challenge grace period.";
            return false;
        }

        Start(new ChallengeRequest(
            gameName,
            eventName,
            ClampTarget(target),
            processId,
            windowHandle,
            now,
            IsTest: false));
        reason = string.Empty;
        return true;
    }

    /// <summary>Starts a user-requested test challenge. Ignores the automatic/grace settings.</summary>
    public bool TryStartTest(string gameName, int target)
    {
        if (ActiveChallenge is not null)
        {
            return false;
        }

        Start(new ChallengeRequest(
            gameName,
            "Test challenge",
            ClampTarget(target),
            ProcessId: null,
            WindowHandle: IntPtr.Zero,
            _clock(),
            IsTest: true));
        return true;
    }

    public ChallengeResult? End(ChallengeOutcome outcome, int repetitionsCompleted)
    {
        var request = ActiveChallenge;
        if (request is null)
        {
            return null;
        }

        ActiveChallenge = null;
        var now = _clock();
        _lastEndedAt = now;

        if (outcome == ChallengeOutcome.Completed)
        {
            CompletedCount++;
        }
        else
        {
            SkippedCount++;
        }

        TotalRepetitions += Math.Max(0, repetitionsCompleted);
        var result = new ChallengeResult(request, outcome, Math.Max(0, repetitionsCompleted), now);
        ChallengeEnded?.Invoke(this, result);
        return result;
    }

    public static int ClampTarget(int target) => Math.Clamp(target, MinimumTarget, MaximumTarget);

    private void Start(ChallengeRequest request)
    {
        ActiveChallenge = request;
        ChallengeStarted?.Invoke(this, request);
    }
}
