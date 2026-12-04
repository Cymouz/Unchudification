using System.ComponentModel;
using System.Linq;
using Unchudification.Services;

namespace Unchudification.ViewModels;

public sealed class RecognitionRuleEditorItem : INotifyPropertyChanged
{
    public RecognitionRuleEditorItem(Models.RecognitionRuleProfile model)
    {
        Model = model;
    }

    public Models.RecognitionRuleProfile Model { get; }
    public string RegionName => Model.RegionId;
    public string KindName => DescribeKind(Model.Strategy);

    /// <summary>What this check looks for, short enough for the list.</summary>
    public string Details => Describe(Model);

    public static string DescribeKind(string? strategy) => strategy switch
    {
        TemplateMatchRecognitionStrategy.Id => "Image match",
        OcrTextRecognitionStrategy.Id => "Text",
        ColorRegionRecognitionStrategy.Id => "Color",
        _ => strategy ?? "Unknown"
    };

    public static string Describe(Models.RecognitionRuleProfile rule) => rule.Strategy switch
    {
        OcrTextRecognitionStrategy.Id => rule.Phrases is { Count: > 0 } phrases
            ? "Text " + string.Join(", ", phrases.Select(phrase => $"\"{phrase}\""))
            : "Text (no phrases yet)",
        TemplateMatchRecognitionStrategy.Id => $"Picture, {rule.MinimumSimilarity:P0} alike",
        ColorRegionRecognitionStrategy.Id => DescribeColor(rule),
        _ => DescribeKind(rule.Strategy)
    };

    private static string DescribeColor(Models.RecognitionRuleProfile rule)
    {
        var anyHue = rule.HueMaximum - rule.HueMinimum >= 359 || (rule.HueMinimum <= 0 && rule.HueMaximum >= 360);
        if (anyHue && rule.SaturationMinimum <= 0.05)
        {
            return rule.ValueMinimum > 0 ? $"Bright pixels ({rule.ValueMinimum:P0}+ brightness)" : "Any pixels";
        }

        return anyHue
            ? $"Colorful pixels ({rule.SaturationMinimum:P0}+ saturation)"
            : $"{HueName((rule.HueMinimum + (rule.HueMinimum <= rule.HueMaximum ? rule.HueMaximum : rule.HueMaximum + 360)) / 2 % 360)} pixels";
    }

    private static string HueName(double hue) => hue switch
    {
        < 15 or >= 345 => "Red",
        < 45 => "Orange",
        < 70 => "Yellow",
        < 165 => "Green",
        < 200 => "Cyan",
        < 260 => "Blue",
        < 300 => "Purple",
        _ => "Pink"
    };

    public event PropertyChangedEventHandler? PropertyChanged;

    public void RefreshName()
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(RegionName)));
    }

    public void RefreshDetails()
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Details)));
    }
}
