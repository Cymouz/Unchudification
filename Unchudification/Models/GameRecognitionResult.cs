namespace Unchudification.Models;

public sealed record GameRecognitionResult(
    string EventId,
    string EventName,
    bool IsPositive,
    bool IsConfirmed,
    bool EventDetected,
    double Confidence,
    TimeSpan CooldownRemaining);
