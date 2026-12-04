using System;
using System.Threading;
using Unchudification.Models;

namespace Unchudification.Services;

/// <summary>
/// Small grayscale "thumbnails" of a screen region, used as reference images.
/// Each thumbnail pixel is the average luminance of its cell (sampled at most 4x4 per cell).
/// </summary>
public static class TemplateImage
{
    public const int MaximumSide = 48;
    public const int MinimumSide = 4;

    /// <summary>Thumbnail dimensions for a region: longer side 48 px, aspect preserved.</summary>
    public static (int Width, int Height) SizeFor(PixelRegion bounds)
    {
        var scale = (double)MaximumSide / Math.Max(bounds.Width, bounds.Height);
        if (scale > 1)
        {
            scale = 1;
        }

        return (Math.Max(MinimumSide, (int)Math.Round(bounds.Width * scale)),
                Math.Max(MinimumSide, (int)Math.Round(bounds.Height * scale)));
    }

    public static byte[] Sample(CapturedFrame frame, PixelRegion bounds, int width, int height)
    {
        var result = new byte[width * height];
        var pixels = frame.BgraPixels.Span;
        var cellWidth = (double)bounds.Width / width;
        var cellHeight = (double)bounds.Height / height;
        var samplesX = Math.Clamp((int)Math.Ceiling(cellWidth), 1, 4);
        var samplesY = Math.Clamp((int)Math.Ceiling(cellHeight), 1, 4);

        for (var ty = 0; ty < height; ty++)
        {
            for (var tx = 0; tx < width; tx++)
            {
                var sum = 0.0;
                for (var sy = 0; sy < samplesY; sy++)
                {
                    var y = bounds.Y + (int)((ty + ((sy + 0.5) / samplesY)) * cellHeight);
                    y = Math.Clamp(y, 0, frame.Height - 1);
                    for (var sx = 0; sx < samplesX; sx++)
                    {
                        var x = bounds.X + (int)((tx + ((sx + 0.5) / samplesX)) * cellWidth);
                        x = Math.Clamp(x, 0, frame.Width - 1);
                        var offset = ((y * frame.Width) + x) * 4;
                        sum += (0.114 * pixels[offset]) + (0.587 * pixels[offset + 1]) + (0.299 * pixels[offset + 2]);
                    }
                }

                result[(ty * width) + tx] = (byte)Math.Round(sum / (samplesX * samplesY));
            }
        }

        return result;
    }

    /// <summary>Normalized cross-correlation (-1..1). Flat images correlate with nothing (0).</summary>
    public static double Correlation(ReadOnlySpan<byte> first, ReadOnlySpan<byte> second)
    {
        if (first.Length != second.Length || first.Length == 0)
        {
            throw new ArgumentException("Images must have the same, non-zero size.");
        }

        double meanA = 0, meanB = 0;
        for (var i = 0; i < first.Length; i++)
        {
            meanA += first[i];
            meanB += second[i];
        }

        meanA /= first.Length;
        meanB /= first.Length;
        double covariance = 0, varianceA = 0, varianceB = 0;
        for (var i = 0; i < first.Length; i++)
        {
            var a = first[i] - meanA;
            var b = second[i] - meanB;
            covariance += a * b;
            varianceA += a * a;
            varianceB += b * b;
        }

        var denominator = Math.Sqrt(varianceA * varianceB);
        return denominator < 1e-6 ? 0 : covariance / denominator;
    }

    /// <summary>Standard deviation of luminance; low values mean the image has no structure to match.</summary>
    public static double Contrast(ReadOnlySpan<byte> image)
    {
        double mean = 0;
        foreach (var value in image)
        {
            mean += value;
        }

        mean /= image.Length;
        double variance = 0;
        foreach (var value in image)
        {
            variance += (value - mean) * (value - mean);
        }

        return Math.Sqrt(variance / image.Length);
    }
}

/// <summary>
/// Compares a region to a stored reference thumbnail with normalized cross-correlation,
/// which ignores overall brightness and contrast changes (e.g. a fading death screen).
/// The region is also tried shifted by one thumbnail pixel in each direction, so small
/// HUD offsets between resolutions still match. Cost: ~9 comparisons of ≤48x48 pixels.
/// </summary>
public sealed class TemplateMatchRecognitionStrategy : IGameRecognitionStrategy
{
    public const string Id = "templateMatch";

    public string StrategyId => Id;
    public int Cost => 2;

    public RecognitionObservation Evaluate(
        GameProfile profile,
        RecognitionRuleProfile rule,
        NormalizedRegion region,
        CapturedFrame frame,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(rule);
        ArgumentNullException.ThrowIfNull(frame);
        cancellationToken.ThrowIfCancellationRequested();

        var reference = Convert.FromBase64String(rule.TemplateData ?? string.Empty);
        var width = rule.TemplateWidth;
        var height = rule.TemplateHeight;
        var bounds = region.ToPixelRegion(frame.Width, frame.Height);
        var cellWidth = (double)bounds.Width / width;
        var cellHeight = (double)bounds.Height / height;

        var best = double.MinValue;
        for (var dy = -1; dy <= 1; dy++)
        {
            for (var dx = -1; dx <= 1; dx++)
            {
                var shifted = new PixelRegion(
                    bounds.X + (int)Math.Round(dx * cellWidth),
                    bounds.Y + (int)Math.Round(dy * cellHeight),
                    bounds.Width,
                    bounds.Height);
                if (shifted.X < 0 || shifted.Y < 0 ||
                    shifted.X + shifted.Width > frame.Width ||
                    shifted.Y + shifted.Height > frame.Height)
                {
                    continue;
                }

                var sample = TemplateImage.Sample(frame, shifted, width, height);
                best = Math.Max(best, TemplateImage.Correlation(reference, sample));
            }
        }

        var similarity = Math.Clamp(best, 0, 1);
        return new RecognitionObservation(
            similarity >= rule.MinimumSimilarity,
            similarity,
            $"Image match {width}x{height}: similarity {similarity:P0}, threshold {rule.MinimumSimilarity:P0}.");
    }
}
