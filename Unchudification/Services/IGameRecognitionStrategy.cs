using Unchudification.Models;

namespace Unchudification.Services;

public interface IGameRecognitionStrategy
{
    string StrategyId { get; }

    /// <summary>Relative cost; cheaper rules run first so expensive ones (OCR) can be skipped.</summary>
    int Cost => 1;

    RecognitionObservation Evaluate(
        GameProfile profile,
        RecognitionRuleProfile rule,
        NormalizedRegion region,
        CapturedFrame frame,
        CancellationToken cancellationToken = default);
}
