namespace Unchudification.Models;

public sealed class CapturedFrame
{
    public CapturedFrame(int width, int height, byte[] bgraPixels)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
        ArgumentNullException.ThrowIfNull(bgraPixels);

        var expectedLength = checked(width * height * 4);
        if (bgraPixels.Length != expectedLength)
        {
            throw new ArgumentException(
                "The pixel buffer must contain exactly four bytes per pixel.",
                nameof(bgraPixels));
        }

        Width = width;
        Height = height;
        BgraPixels = bgraPixels;
    }

    public int Width { get; }
    public int Height { get; }
    public ReadOnlyMemory<byte> BgraPixels { get; }

    /// <summary>
    /// True when the frame is (almost) a single color, e.g. the solid black image returned
    /// for windows that cannot be captured. Checks a grid of up to 64x64 points.
    /// </summary>
    public bool IsBlank()
    {
        var pixels = BgraPixels.Span;
        Span<int> minimum = stackalloc int[] { 255, 255, 255 };
        Span<int> maximum = stackalloc int[] { 0, 0, 0 };
        for (var gy = 0; gy < 64; gy++)
        {
            var y = (int)((gy + 0.5) * Height / 64);
            for (var gx = 0; gx < 64; gx++)
            {
                var x = (int)((gx + 0.5) * Width / 64);
                var offset = ((y * Width) + x) * 4;
                for (var channel = 0; channel < 3; channel++)
                {
                    minimum[channel] = Math.Min(minimum[channel], pixels[offset + channel]);
                    maximum[channel] = Math.Max(maximum[channel], pixels[offset + channel]);
                }
            }
        }

        // Each color channel varies by at most a few levels across the whole frame.
        return maximum[0] - minimum[0] <= 4 && maximum[1] - minimum[1] <= 4 && maximum[2] - minimum[2] <= 4;
    }
}
