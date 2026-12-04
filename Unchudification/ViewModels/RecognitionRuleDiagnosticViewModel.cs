using Unchudification.Models;

namespace Unchudification.ViewModels;

public sealed class RecognitionRuleDiagnosticViewModel
{
    public RecognitionRuleDiagnosticViewModel(RecognitionRuleResult result)
    {
        EventName = result.EventName;
        Rule = $"{result.StrategyId} / {result.RegionId}";
        Result = result.IsPositive ? "Pass" : "Fail";
        Confidence = result.Confidence.ToString("P1");
        Details = result.Details;
        Duration = result.ProcessingDuration.TotalMilliseconds.ToString("F2") + " ms";
    }

    public string EventName { get; }
    public string Rule { get; }
    public string Result { get; }
    public string Confidence { get; }
    public string Details { get; }
    public string Duration { get; }
}
