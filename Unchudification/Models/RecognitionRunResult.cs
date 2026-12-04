namespace Unchudification.Models;

public sealed record RecognitionRunResult(
    bool Captured,
    bool IsSupported,
    string? Status,
    CapturedFrame? Frame,
    TimeSpan CaptureDuration,
    TimeSpan ProcessingDuration,
    IReadOnlyList<RecognitionRuleResult> Rules,
    IReadOnlyList<GameRecognitionResult> Events)
{
    /// <summary>
    /// An event matched but needs more matching screenshots before it counts; the next one is
    /// taken soon instead of after the full capture interval.
    /// </summary>
    public bool AwaitsConfirmation => Events.Any(item => item.IsPositive && !item.IsConfirmed);
}
