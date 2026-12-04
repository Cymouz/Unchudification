namespace Unchudification.Models;

public sealed record RecognitionRunResult(
    bool Captured,
    bool IsSupported,
    string? Status,
    CapturedFrame? Frame,
    TimeSpan CaptureDuration,
    TimeSpan ProcessingDuration,
    IReadOnlyList<RecognitionRuleResult> Rules,
    IReadOnlyList<GameRecognitionResult> Events);
