using System.ComponentModel;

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

    public static string DescribeKind(string? strategy) => strategy switch
    {
        Services.TemplateMatchRecognitionStrategy.Id => "Image match",
        Services.OcrTextRecognitionStrategy.Id => "Text",
        Services.ColorRegionRecognitionStrategy.Id => "Color",
        _ => strategy ?? "Unknown"
    };

    public event PropertyChangedEventHandler? PropertyChanged;

    public void RefreshName()
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(RegionName)));
    }
}
