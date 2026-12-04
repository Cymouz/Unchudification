using System.Windows.Media;

namespace Unchudification.ViewModels;

public sealed class RecognitionRegionEditorItem
{
    public RecognitionRegionEditorItem(
        string regionId,
        Models.PixelRegion pixelRegion,
        bool isSelected,
        ImageSource? mask = null,
        bool dimmed = false)
    {
        RegionId = regionId;
        X = pixelRegion.X;
        Y = pixelRegion.Y;
        Width = pixelRegion.Width;
        Height = pixelRegion.Height;
        IsSelected = isSelected;
        Mask = mask;
        IsDimmed = dimmed;
    }

    public string RegionId { get; }
    public double X { get; }
    public double Y { get; }
    public double Width { get; }
    public double Height { get; }
    public bool IsSelected { get; }
    /// <summary>For a selected color check: the pixels it counts, painted over the screenshot.</summary>
    public ImageSource? Mask { get; }
    /// <summary>Another area is selected; this one steps back.</summary>
    public bool IsDimmed { get; }
}
