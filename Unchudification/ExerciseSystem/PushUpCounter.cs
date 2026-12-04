using System;

namespace Unchudification.ExerciseSystem;

/// <summary>
/// Counts push-up repetitions toward a target. Repetitions can come from any source
/// (manual input today, pose estimation later). A minimum interval between counted
/// repetitions rejects key-repeat and accidental double input.
/// </summary>
public sealed class PushUpCounter
{
    public static readonly TimeSpan DefaultMinimumInterval = TimeSpan.FromMilliseconds(700);

    private DateTimeOffset? _lastRepetitionAt;

    public PushUpCounter(int target, TimeSpan? minimumInterval = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(target);
        Target = target;
        MinimumInterval = minimumInterval ?? DefaultMinimumInterval;
    }

    public int Target { get; }
    public int Count { get; private set; }
    public TimeSpan MinimumInterval { get; }
    public bool IsComplete => Count >= Target;
    public int Remaining => Math.Max(0, Target - Count);

    public bool TryRecordRepetition(DateTimeOffset timestamp)
    {
        if (IsComplete)
        {
            return false;
        }

        if (_lastRepetitionAt is not null && timestamp - _lastRepetitionAt.Value < MinimumInterval)
        {
            return false;
        }

        _lastRepetitionAt = timestamp;
        Count++;
        return true;
    }
}
