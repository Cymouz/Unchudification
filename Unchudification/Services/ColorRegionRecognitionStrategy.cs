using System;
using System.Threading;
using Unchudification.Models;

namespace Unchudification.Services;

public sealed class ColorRegionRecognitionStrategy : IGameRecognitionStrategy
{
    private const int MaximumSamples = 4096;

    public const string Id = "colorRegion";

    public string StrategyId => Id;

    public RecognitionObservation Evaluate(
        GameProfile profile,
        RecognitionRuleProfile rule,
        NormalizedRegion region,
        CapturedFrame frame,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentNullException.ThrowIfNull(rule);
        ArgumentNullException.ThrowIfNull(region);
        ArgumentNullException.ThrowIfNull(frame);

        cancellationToken.ThrowIfCancellationRequested();
        var bounds = region.ToPixelRegion(frame.Width, frame.Height);
        var stride = Math.Max(1, (int)Math.Ceiling(
            Math.Sqrt((double)bounds.Width * bounds.Height / MaximumSamples)));
        var pixels = frame.BgraPixels.Span;

        var matched = 0;
        var sampled = 0;

        for (var y = bounds.Y; y < bounds.Y + bounds.Height; y += stride)
        {
            cancellationToken.ThrowIfCancellationRequested();
            for (var x = bounds.X; x < bounds.X + bounds.Width; x += stride)
            {
                var offset = ((y * frame.Width) + x) * 4;
                var blue = pixels[offset];
                var green = pixels[offset + 1];
                var red = pixels[offset + 2];

                ToHsv(red, green, blue, out var hue, out var saturation, out var value);
                if (Matches(hue, saturation, value, rule))
                {
                    matched++;
                }

                sampled++;
            }
        }

        var coverage = sampled == 0 ? 0 : (double)matched / sampled;
        return new RecognitionObservation(
            coverage >= rule.MinimumCoverage,
            coverage,
            $"HSV {rule.HueMinimum:0.#}-{rule.HueMaximum:0.#}°, " +
            $"S ≥ {rule.SaturationMinimum:P0}, V ≥ {rule.ValueMinimum:P0}; " +
            $"{matched}/{sampled} samples ({coverage:P1}), threshold {rule.MinimumCoverage:P0}.");
    }

    /// <summary>Whether one pixel counts for this rule (used to show the matching pixels).</summary>
    internal static bool PixelMatches(byte red, byte green, byte blue, RecognitionRuleProfile rule)
    {
        ToHsv(red, green, blue, out var hue, out var saturation, out var value);
        return Matches(hue, saturation, value, rule);
    }

    private static bool Matches(
        double hue,
        double saturation,
        double value,
        RecognitionRuleProfile rule)
    {
        var hueMatches = rule.HueMinimum <= rule.HueMaximum
            ? hue >= rule.HueMinimum && hue <= rule.HueMaximum
            : hue >= rule.HueMinimum || hue <= rule.HueMaximum;

        return hueMatches &&
               saturation >= rule.SaturationMinimum &&
               value >= rule.ValueMinimum;
    }

    internal static void ToHsv(byte redByte, byte greenByte, byte blueByte,
        out double hue, out double saturation, out double value)
    {
        var red = redByte / 255d;
        var green = greenByte / 255d;
        var blue = blueByte / 255d;
        var maximum = Math.Max(red, Math.Max(green, blue));
        var minimum = Math.Min(red, Math.Min(green, blue));
        var difference = maximum - minimum;

        if (difference == 0)
        {
            hue = 0;
        }
        else if (maximum == red)
        {
            hue = 60 * (((green - blue) / difference) % 6);
        }
        else if (maximum == green)
        {
            hue = 60 * (((blue - red) / difference) + 2);
        }
        else
        {
            hue = 60 * (((red - green) / difference) + 4);
        }

        if (hue < 0)
        {
            hue += 360;
        }

        saturation = maximum == 0 ? 0 : difference / maximum;
        value = maximum;
    }
}
