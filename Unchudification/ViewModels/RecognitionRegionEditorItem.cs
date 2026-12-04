namespace Unchudification.ViewModels;

public sealed class RecognitionRegionEditorItem
{
    public RecognitionRegionEditorItem(string regionId, Models.PixelRegion pixelRegion, bool isSelected)
    {
        RegionId = regionId;
        X = pixelRegion.X;
        Y = pixelRegion.Y;
        Width = pixelRegion.Width;
        Height = pixelRegion.Height;
        IsSelected = isSelected;
    }

    public string RegionId { get; }
    public double X { get; }
    public double Y { get; }
    public double Width { get; }
    public double Height { get; }
    public bool IsSelected { get; }
}
