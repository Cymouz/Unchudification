using Unchudification.Models;

namespace Unchudification.ViewModels;

public sealed class RecognitionRegionViewModel
{
    public RecognitionRegionViewModel(RecognitionRuleResult rule)
    {
        EventName = rule.EventName;
        RuleName = $"{rule.StrategyId}: {rule.RegionId}";
        IsPositive = rule.IsPositive;
        X = rule.Region.X;
        Y = rule.Region.Y;
        Width = rule.Region.Width;
        Height = rule.Region.Height;
    }

    public string EventName { get; }
    public string RuleName { get; }
    public bool IsPositive { get; }
    public double X { get; }
    public double Y { get; }
    public double Width { get; }
    public double Height { get; }
}
