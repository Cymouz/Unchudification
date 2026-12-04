using System.IO;

namespace Unchudification.Models;

public sealed class NormalizedRegion
{
    public double X { get; set; }
    public double Y { get; set; }
    public double Width { get; set; }
    public double Height { get; set; }

    public PixelRegion ToPixelRegion(int frameWidth, int frameHeight)
    {
        Validate();
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(frameWidth);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(frameHeight);

        var left = Math.Clamp((int)Math.Floor(X * frameWidth), 0, frameWidth - 1);
        var top = Math.Clamp((int)Math.Floor(Y * frameHeight), 0, frameHeight - 1);
        var right = Math.Clamp((int)Math.Ceiling((X + Width) * frameWidth), left + 1, frameWidth);
        var bottom = Math.Clamp((int)Math.Ceiling((Y + Height) * frameHeight), top + 1, frameHeight);

        return new PixelRegion(left, top, right - left, bottom - top);
    }

    public void Validate()
    {
        if (!double.IsFinite(X) ||
            !double.IsFinite(Y) ||
            !double.IsFinite(Width) ||
            !double.IsFinite(Height) ||
            X < 0 ||
            Y < 0 ||
            Width <= 0 ||
            Height <= 0 ||
            X + Width > 1 ||
            Y + Height > 1)
        {
            throw new InvalidDataException(
                "Normalized regions must be positive rectangles fully contained in the 0-to-1 frame.");
        }
    }
}
