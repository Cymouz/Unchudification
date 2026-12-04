using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Unchudification.Models;

namespace Unchudification.Services;

public sealed class RecognitionProfileGenerator
{
    private const int RegionGridSteps = 4;
    private const int MaximumSamplesPerRegion = 256;
    private const double RegionWidth = 0.25;
    private const double RegionHeight = 0.25;
    private const double MinimumPositiveCoverage = 0.75;
    private const double MaximumNegativeCoverage = 0.20;
    private const double MinimumCoverageDifference = 0.65;

    private const double MinimumSaturationForHue = 0.25;

    private static readonly double[] HueHalfWidths = { 12, 24, 36 };
    private static readonly double[] SaturationThresholds = { 0.65, 0.45, 0.25, 0 };
    private static readonly double[] ValueThresholds = { 0.65, 0.45, 0.25, 0 };

    private readonly OcrTextRecognitionStrategy? _ocr;

    public RecognitionProfileGenerator()
        : this(new OcrTextRecognitionStrategy())
    {
    }

    /// <param name="ocr">Text reader for text-based setup; null uses colour and image matching only.</param>
    public RecognitionProfileGenerator(OcrTextRecognitionStrategy? ocr)
    {
        _ocr = ocr is { IsAvailable: true } ? ocr : null;
    }

    public RecognitionProfile Generate(
        string gameName,
        CapturedFrame eventFrame,
        CapturedFrame normalFrame)
    {
        ArgumentNullException.ThrowIfNull(eventFrame);
        ArgumentNullException.ThrowIfNull(normalFrame);

        if (eventFrame.Width != normalFrame.Width ||
            eventFrame.Height != normalFrame.Height)
        {
            throw new InvalidOperationException(
                "The two captures have different sizes. Capture both screens with the game window at the same size.");
        }

        // Most death/game-over screens are text. Text that is on the event screen but not in
        // normal gameplay generalizes far better than colours or pictures of one screenshot.
        if (TryCreateTextProfile(gameName, eventFrame, normalFrame) is { } textProfile)
        {
            return textProfile;
        }

        // Colour first (cheapest at runtime). Image matching either confirms the colour area
        // (fewer false positives) or, when no colour separates the screens, replaces it.
        var best = FindDistinctiveRegion(eventFrame, normalFrame);
        var template = best is not null
            ? CreateTemplateCandidate(eventFrame, normalFrame, best.Region)
            : FindDistinctiveTemplate(eventFrame, normalFrame);
        if (best is null && template is null)
        {
            throw new InvalidOperationException(
                "No screen area clearly separates the event from the normal screen. Capture a clearer event screen and a different normal gameplay screen, then try again.");
        }

        var regionId = "area-1";
        var displayMode = new RecognitionDisplayMode
        {
            MinimumAspectRatio = 0.1,
            MaximumAspectRatio = 10,
            MinimumWidth = 1,
            MinimumHeight = 1
        };
        displayMode.Regions.Add(regionId, best?.Region ?? template!.Region);
        var rules = new List<RecognitionRuleProfile>();
        if (best is not null)
        {
            rules.Add(new RecognitionRuleProfile
            {
                Strategy = "colorRegion",
                RegionId = regionId,
                HueMinimum = best.HueMinimum,
                HueMaximum = best.HueMaximum,
                SaturationMinimum = best.SaturationMinimum,
                ValueMinimum = best.ValueMinimum,
                MinimumCoverage = Math.Clamp(
                    (best.EventCoverage + best.NormalCoverage) / 2,
                    0.5,
                    0.9)
            });
        }

        if (template is not null)
        {
            rules.Add(new RecognitionRuleProfile
            {
                Strategy = TemplateMatchRecognitionStrategy.Id,
                RegionId = regionId,
                TemplateWidth = template.Width,
                TemplateHeight = template.Height,
                TemplateData = Convert.ToBase64String(template.Data),
                MinimumSimilarity = template.Threshold
            });
        }

        var profile = new RecognitionProfile
        {
            DisplayModes = new List<RecognitionDisplayMode> { displayMode },
            Events = new List<RecognitionEventProfile>
            {
                new()
                {
                    Id = $"generated-{Guid.NewGuid():N}",
                    Name = string.IsNullOrWhiteSpace(gameName)
                        ? "Target screen"
                        : $"{gameName} event screen",
                    Enabled = true,
                    RequireAllRules = rules.Count > 1,
                    Rules = rules,
                    Confirmation = new RecognitionConfirmationOptions()
                }
            }
        };

        RecognitionProfileValidator.Validate(profile);
        VerifyWithExistingStrategy(profile, eventFrame, normalFrame);
        return profile;
    }

    // Text-based setup ------------------------------------------------------------------

    private const int MinimumTextLetters = 3;
    private const double TextPhraseThreshold = 0.75;
    private const double MaximumTextSimilarityOnNormal = 0.6;

    /// <summary>
    /// Finds the most prominent line of text that appears on the event screen but not on the
    /// normal screen, and builds: a cheap colour gate for the text's colour (so OCR runs only
    /// when that colour is present) plus an OCR phrase rule for that line. Null if none fits.
    /// </summary>
    private RecognitionProfile? TryCreateTextProfile(string gameName, CapturedFrame eventFrame, CapturedFrame normalFrame)
    {
        if (_ocr is null)
        {
            return null;
        }

        var whole = new NormalizedRegion { X = 0, Y = 0, Width = 1, Height = 1 };
        var normalText = string.Join(" ", _ocr.TryReadLines(normalFrame, whole).Select(line => line.Text));
        var candidates = _ocr.TryReadLines(eventFrame, whole)
            .Where(line => line.Text.Count(char.IsLetter) >= MinimumTextLetters &&
                           OcrTextRecognitionStrategy.PhraseSimilarity(normalText, line.Text) < MaximumTextSimilarityOnNormal)
            .OrderByDescending(line => line.Bounds.Height)
            .ThenByDescending(line => line.Text.Length)
            .Take(3);

        foreach (var line in candidates)
        {
            var phrase = line.Text.Trim();
            phrase = phrase.Length > 64 ? phrase[..64] : phrase;
            var region = PadTextRegion(line.Bounds, eventFrame.Width, eventFrame.Height);
            var rule = new RecognitionRuleProfile
            {
                Strategy = OcrTextRecognitionStrategy.Id,
                RegionId = "text-1",
                Phrases = new List<string> { phrase },
                MinimumSimilarity = TextPhraseThreshold
            };

            // The line must be readable on its own region, and absent there on the normal screen.
            var stub = new GameProfile();
            if (!_ocr.Evaluate(stub, rule, region, eventFrame).IsPositive ||
                _ocr.Evaluate(stub, rule, region, normalFrame).IsPositive)
            {
                continue;
            }

            var rules = new List<RecognitionRuleProfile>();
            if (CreateTextColorGate(eventFrame, normalFrame, region, line.Bounds) is { } gate)
            {
                rules.Add(gate);
            }

            rules.Add(rule);
            var displayMode = new RecognitionDisplayMode
            {
                MinimumAspectRatio = 0.1,
                MaximumAspectRatio = 10,
                MinimumWidth = 1,
                MinimumHeight = 1
            };
            displayMode.Regions.Add("text-1", region);
            var profile = new RecognitionProfile
            {
                DisplayModes = new List<RecognitionDisplayMode> { displayMode },
                Events = new List<RecognitionEventProfile>
                {
                    new()
                    {
                        Id = $"generated-{Guid.NewGuid():N}",
                        Name = $"\"{phrase}\" screen",
                        Enabled = true,
                        RequireAllRules = true,
                        Rules = rules,
                        Confirmation = new RecognitionConfirmationOptions()
                    }
                }
            };

            RecognitionProfileValidator.Validate(profile);
            try
            {
                VerifyWithExistingStrategy(profile, eventFrame, normalFrame, _ocr);
                return profile;
            }
            catch (InvalidDataException)
            {
                // Try the next line of text.
            }
        }

        return null;
    }

    /// <summary>The text line's box with room for small layout shifts (half a line around it).</summary>
    private static NormalizedRegion PadTextRegion(PixelRegion line, int frameWidth, int frameHeight)
    {
        var padX = Math.Max(8, line.Height);
        var padY = Math.Max(6, line.Height / 2);
        var left = Math.Max(0, line.X - padX);
        var top = Math.Max(0, line.Y - padY);
        var right = Math.Min(frameWidth, line.X + line.Width + padX);
        var bottom = Math.Min(frameHeight, line.Y + line.Height + padY);
        return new NormalizedRegion
        {
            X = (double)left / frameWidth,
            Y = (double)top / frameHeight,
            Width = (double)(right - left) / frameWidth,
            Height = (double)(bottom - top) / frameHeight
        };
    }

    /// <summary>
    /// A colour rule matching the text's own colour, so the OCR rule only runs when that colour
    /// covers part of the area. Text pixels are the ones furthest from the area's typical
    /// brightness. Set to half the coverage seen on the event screen, so it tolerates other
    /// backgrounds; returns null when the text is darker than its background (not expressible).
    /// </summary>
    private static RecognitionRuleProfile? CreateTextColorGate(
        CapturedFrame eventFrame, CapturedFrame normalFrame, NormalizedRegion region, PixelRegion line)
    {
        var lineRegion = new NormalizedRegion
        {
            X = (double)line.X / eventFrame.Width,
            Y = (double)line.Y / eventFrame.Height,
            Width = Math.Max(1.0 / eventFrame.Width, (double)line.Width / eventFrame.Width),
            Height = Math.Max(1.0 / eventFrame.Height, (double)line.Height / eventFrame.Height)
        };
        var samples = SampleRegion(eventFrame, lineRegion);
        if (samples.Length < 16)
        {
            return null;
        }

        var values = samples.Select(sample => sample.Value).OrderBy(value => value).ToArray();
        var median = values[values.Length / 2];
        var brightest = values[(int)(values.Length * 0.95)];
        if (brightest - median < 0.2)
        {
            return null; // Dark text on a light background, or too little contrast.
        }

        var glyphThreshold = median + ((brightest - median) / 2);
        var glyphs = samples.Where(sample => sample.Value >= glyphThreshold).ToArray();
        var saturation = glyphs.Average(sample => sample.Saturation);
        double hueMinimum = 0, hueMaximum = 360, saturationMinimum = 0;
        if (saturation >= 0.35)
        {
            // Coloured text: average hue on the colour circle.
            var x = glyphs.Average(sample => Math.Cos(sample.Hue * Math.PI / 180));
            var y = glyphs.Average(sample => Math.Sin(sample.Hue * Math.PI / 180));
            var hue = (Math.Atan2(y, x) * 180 / Math.PI + 360) % 360;
            hueMinimum = WrapHue(hue - 25);
            hueMaximum = WrapHue(hue + 25);
            saturationMinimum = Math.Max(0.2, saturation - 0.25);
        }

        var valueMinimum = Math.Max(0.15, glyphThreshold - 0.1);
        var eventCoverage = GetCoverage(SampleRegion(eventFrame, region), hueMinimum, hueMaximum, saturationMinimum, valueMinimum);
        if (eventCoverage < 0.04)
        {
            return null;
        }

        return new RecognitionRuleProfile
        {
            Strategy = ColorRegionRecognitionStrategy.Id,
            RegionId = "text-1",
            HueMinimum = hueMinimum,
            HueMaximum = hueMaximum,
            SaturationMinimum = Math.Round(saturationMinimum, 2),
            ValueMinimum = Math.Round(valueMinimum, 2),
            MinimumCoverage = Math.Round(Math.Max(0.02, eventCoverage * 0.5), 3)
        };
    }

    private static Candidate? FindDistinctiveRegion(
        CapturedFrame eventFrame,
        CapturedFrame normalFrame)
    {
        Candidate? best = null;
        var colorStrategy = new ColorRegionRecognitionStrategy();

        for (var xStep = 0; xStep <= RegionGridSteps; xStep++)
        {
            var x = xStep * (1 - RegionWidth) / RegionGridSteps;
            for (var yStep = 0; yStep <= RegionGridSteps; yStep++)
            {
                var y = yStep * (1 - RegionHeight) / RegionGridSteps;
                var region = new NormalizedRegion
                {
                    X = x,
                    Y = y,
                    Width = RegionWidth,
                    Height = RegionHeight
                };
                var eventSamples = SampleRegion(eventFrame, region);
                var normalSamples = SampleRegion(normalFrame, region);

                for (var hueCenter = 0; hueCenter < 360; hueCenter += 15)
                {
                    foreach (var hueHalfWidth in HueHalfWidths)
                    {
                        foreach (var saturationMinimum in SaturationThresholds)
                        {
                            // Grey, black and white pixels have no meaningful hue (it reads as 0°, red),
                            // so a hue range is only used together with a real saturation minimum.
                            var anyHue = saturationMinimum < MinimumSaturationForHue;
                            if (anyHue && (hueCenter != 0 || hueHalfWidth != HueHalfWidths[0]))
                            {
                                continue;
                            }

                            var hueMinimum = anyHue ? 0 : WrapHue(hueCenter - hueHalfWidth);
                            var hueMaximum = anyHue ? 360 : WrapHue(hueCenter + hueHalfWidth);
                            foreach (var valueMinimum in ValueThresholds)
                            {
                                var eventCoverage = GetCoverage(
                                    eventSamples,
                                    hueMinimum,
                                    hueMaximum,
                                    saturationMinimum,
                                    valueMinimum);
                                if (eventCoverage < MinimumPositiveCoverage)
                                {
                                    continue;
                                }

                                var normalCoverage = GetCoverage(
                                    normalSamples,
                                    hueMinimum,
                                    hueMaximum,
                                    saturationMinimum,
                                    valueMinimum);
                                var difference = eventCoverage - normalCoverage;
                                if (normalCoverage > MaximumNegativeCoverage ||
                                    difference < MinimumCoverageDifference)
                                {
                                    continue;
                                }

                                var candidate = new Candidate(
                                    region,
                                    hueMinimum,
                                    hueMaximum,
                                    saturationMinimum,
                                    valueMinimum,
                                    eventCoverage,
                                    normalCoverage);
                                if (IsBetter(candidate, best))
                                {
                                    best = candidate;
                                }
                            }
                        }
                    }
                }
            }
        }

        return best;
    }

    private static ColorSample[] SampleRegion(CapturedFrame frame, NormalizedRegion region)
    {
        var bounds = region.ToPixelRegion(frame.Width, frame.Height);
        if (bounds.Width < 8 || bounds.Height < 8)
        {
            return Array.Empty<ColorSample>();
        }

        var stride = Math.Max(1, (int)Math.Ceiling(
            Math.Sqrt((double)bounds.Width * bounds.Height / MaximumSamplesPerRegion)));
        var pixels = frame.BgraPixels.Span;
        var samples = new List<ColorSample>(MaximumSamplesPerRegion);

        for (var y = bounds.Y; y < bounds.Y + bounds.Height; y += stride)
        {
            for (var x = bounds.X; x < bounds.X + bounds.Width; x += stride)
            {
                var offset = ((y * frame.Width) + x) * 4;
                ColorRegionRecognitionStrategy.ToHsv(
                    pixels[offset + 2],
                    pixels[offset + 1],
                    pixels[offset],
                    out var hue,
                    out var saturation,
                    out var value);
                samples.Add(new ColorSample(hue, saturation, value));
            }
        }

        return samples.ToArray();
    }

    private static double GetCoverage(
        ColorSample[] samples,
        double hueMinimum,
        double hueMaximum,
        double saturationMinimum,
        double valueMinimum)
    {
        if (samples.Length == 0)
        {
            return 0;
        }

        var matches = 0;
        foreach (var sample in samples)
        {
            var hueMatches = hueMinimum <= hueMaximum
                ? sample.Hue >= hueMinimum && sample.Hue <= hueMaximum
                : sample.Hue >= hueMinimum || sample.Hue <= hueMaximum;
            if (hueMatches &&
                sample.Saturation >= saturationMinimum &&
                sample.Value >= valueMinimum)
            {
                matches++;
            }
        }

        return (double)matches / samples.Length;
    }

    private static bool IsBetter(Candidate candidate, Candidate? current)
    {
        if (current is null)
        {
            return true;
        }

        var candidateDifference = candidate.EventCoverage - candidate.NormalCoverage;
        var currentDifference = current.EventCoverage - current.NormalCoverage;
        return candidateDifference > currentDifference ||
               (candidateDifference == currentDifference &&
                candidate.EventCoverage > current.EventCoverage) ||
               (candidateDifference == currentDifference &&
                candidate.EventCoverage == current.EventCoverage &&
                candidate.NormalCoverage < current.NormalCoverage);
    }

    private static double WrapHue(double hue) => (hue + 360) % 360;

    private static void VerifyWithExistingStrategy(
        RecognitionProfile profile,
        CapturedFrame eventFrame,
        CapturedFrame normalFrame,
        OcrTextRecognitionStrategy? ocr = null)
    {
        var strategies = new List<IGameRecognitionStrategy> { new ColorRegionRecognitionStrategy(), new TemplateMatchRecognitionStrategy() };
        if (ocr is not null)
        {
            strategies.Add(ocr);
        }

        var coordinator = new GameRecognitionCoordinator(
            new UnavailableCapture(),
            strategies)
        {
            ShortCircuitRules = false
        };
        var generatedGame = new GameProfile { Recognition = profile };
        var now = DateTimeOffset.UtcNow;
        var eventResult = coordinator.EvaluateFrame(generatedGame, 1, eventFrame, now);
        var normalResult = coordinator.EvaluateFrame(generatedGame, 2, normalFrame, now);

        if (!eventResult.Events[0].IsPositive || normalResult.Events[0].IsPositive)
        {
            throw new InvalidDataException(
                "The generated rules did not distinguish the two captures when checked by the recognition engine. Capture clearer screens and try again.");
        }
    }

    // Image matching: a region must have visible structure (text, icons) on the event screen
    // and look clearly different on the normal screen.
    private const double MinimumTemplateContrast = 12;
    private const double MaximumNormalSimilarity = 0.6;

    private static readonly (double Width, double Height, int Steps)[] TemplateGrids =
    {
        (0.25, 0.25, 4),
        (0.5, 0.2, 4)
    };

    private static TemplateCandidate? FindDistinctiveTemplate(CapturedFrame eventFrame, CapturedFrame normalFrame)
    {
        TemplateCandidate? best = null;
        foreach (var (regionWidth, regionHeight, steps) in TemplateGrids)
        {
            for (var xStep = 0; xStep <= steps; xStep++)
            {
                for (var yStep = 0; yStep <= steps; yStep++)
                {
                    var region = new NormalizedRegion
                    {
                        X = xStep * (1 - regionWidth) / steps,
                        Y = yStep * (1 - regionHeight) / steps,
                        Width = regionWidth,
                        Height = regionHeight
                    };
                    var candidate = CreateTemplateCandidate(eventFrame, normalFrame, region);
                    if (candidate is not null &&
                        (best is null ||
                         candidate.NormalSimilarity < best.NormalSimilarity - 0.05 ||
                         (candidate.NormalSimilarity < best.NormalSimilarity + 0.05 && candidate.Contrast > best.Contrast)))
                    {
                        best = candidate;
                    }
                }
            }
        }

        return best;
    }

    private static TemplateCandidate? CreateTemplateCandidate(
        CapturedFrame eventFrame,
        CapturedFrame normalFrame,
        NormalizedRegion region)
    {
        var bounds = region.ToPixelRegion(eventFrame.Width, eventFrame.Height);
        if (bounds.Width < TemplateImage.MinimumSide * 2 || bounds.Height < TemplateImage.MinimumSide * 2)
        {
            return null;
        }

        var (width, height) = TemplateImage.SizeFor(bounds);
        var data = TemplateImage.Sample(eventFrame, bounds, width, height);
        var contrast = TemplateImage.Contrast(data);
        if (contrast < MinimumTemplateContrast)
        {
            return null;
        }

        var rule = new RecognitionRuleProfile
        {
            Strategy = TemplateMatchRecognitionStrategy.Id,
            TemplateWidth = width,
            TemplateHeight = height,
            TemplateData = Convert.ToBase64String(data),
            MinimumSimilarity = 1
        };
        var normalSimilarity = new TemplateMatchRecognitionStrategy()
            .Evaluate(new GameProfile(), rule, region, normalFrame).Confidence;
        if (normalSimilarity > MaximumNormalSimilarity)
        {
            return null;
        }

        // Halfway between "same screen" (1.0) and the normal screen, but tolerant of variation.
        var threshold = Math.Round(Math.Clamp(Math.Max(normalSimilarity + 0.25, (1 + normalSimilarity) / 2), 0.6, 0.85), 2);
        return new TemplateCandidate(region, width, height, data, threshold, normalSimilarity, contrast);
    }

    private sealed record TemplateCandidate(
        NormalizedRegion Region,
        int Width,
        int Height,
        byte[] Data,
        double Threshold,
        double NormalSimilarity,
        double Contrast);

    private sealed class UnavailableCapture : IScreenCaptureService
    {
        public CapturedFrame CaptureWindow(IntPtr windowHandle) =>
            throw new NotSupportedException("Profile verification uses captured frames only.");
    }

    private sealed record Candidate(
        NormalizedRegion Region,
        double HueMinimum,
        double HueMaximum,
        double SaturationMinimum,
        double ValueMinimum,
        double EventCoverage,
        double NormalCoverage);

    private readonly record struct ColorSample(double Hue, double Saturation, double Value);
}
