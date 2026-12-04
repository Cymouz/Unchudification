namespace Unchudification.Models;

public sealed record RecognitionRuleResult(
    string EventId,
    string EventName,
    string StrategyId,
    string RegionId,
    PixelRegion Region,
    bool IsPositive,
    double Confidence,
    string Details,
    TimeSpan ProcessingDuration);
