using System;
using System.Linq;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Text;
using System.Threading;
using Unchudification.Models;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;

namespace Unchudification.Services;

/// <summary>
/// Reads text in a region with Windows' built-in OCR (Windows.Media.Ocr, no extra download
/// when a Windows display language with OCR support is installed) and looks for phrases
/// such as "YOU DIED". OCR costs tens of milliseconds, so the coordinator runs it last and
/// skips it whenever cheaper rules already decided the event.
/// </summary>
public sealed class OcrTextRecognitionStrategy : IGameRecognitionStrategy
{
    public const string Id = "ocrText";

    /// <summary>Text smaller than this (in pixels of region height) is upscaled before OCR.</summary>
    private const int MinimumOcrHeight = 60;
    private const int MaximumOcrSide = 2000;

    private readonly Lazy<OcrEngine?> _engine = new(OcrEngine.TryCreateFromUserProfileLanguages);

    public string StrategyId => Id;
    public int Cost => 10;

    public bool IsAvailable => _engine.Value is not null;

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

        var engine = _engine.Value;
        if (engine is null)
        {
            return new RecognitionObservation(false, 0,
                "Windows OCR is unavailable: no installed display language supports text recognition.");
        }

        var bounds = region.ToPixelRegion(frame.Width, frame.Height);
        var phrases = rule.Phrases ?? new();
        var text = ReadText(engine, frame, bounds, cancellationToken, enhance: false);
        var (bestPhrase, bestScore) = BestPhrase(text, phrases);
        if (bestScore < rule.MinimumSimilarity)
        {
            // Second look with colour contrast boosted (e.g. red text on a red-tinted scene).
            var enhanced = ReadText(engine, frame, bounds, cancellationToken, enhance: true);
            var (enhancedPhrase, enhancedScore) = BestPhrase(enhanced, phrases);
            if (enhancedScore > bestScore)
            {
                (text, bestPhrase, bestScore) = (enhanced, enhancedPhrase, enhancedScore);
            }
        }

        var shownText = text.Length > 60 ? text[..60] + "…" : text;
        return new RecognitionObservation(
            bestScore >= rule.MinimumSimilarity,
            bestScore,
            bestScore > 0
                ? $"OCR read \"{shownText}\"; best match \"{bestPhrase}\" {bestScore:P0}, threshold {rule.MinimumSimilarity:P0}."
                : $"OCR read \"{shownText}\"; no phrase matched.");
    }

    /// <summary>
    /// Reads each line of text in a region with its position in frame pixels.
    /// Empty when OCR is unavailable or fails.
    /// </summary>
    public IReadOnlyList<OcrTextLine> TryReadLines(CapturedFrame frame, NormalizedRegion region)
    {
        var engine = _engine.Value;
        if (engine is null)
        {
            return Array.Empty<OcrTextLine>();
        }

        try
        {
            var bounds = region.ToPixelRegion(frame.Width, frame.Height);
            var (result, scale) = Recognize(engine, frame, bounds, CancellationToken.None);
            var lines = new List<OcrTextLine>();
            foreach (var line in result.Lines)
            {
                if (line.Words.Count == 0)
                {
                    continue;
                }

                var left = line.Words.Min(word => word.BoundingRect.X);
                var top = line.Words.Min(word => word.BoundingRect.Y);
                var right = line.Words.Max(word => word.BoundingRect.X + word.BoundingRect.Width);
                var bottom = line.Words.Max(word => word.BoundingRect.Y + word.BoundingRect.Height);
                lines.Add(new OcrTextLine(
                    line.Text,
                    new PixelRegion(
                        bounds.X + (int)(left / scale),
                        bounds.Y + (int)(top / scale),
                        Math.Max(1, (int)Math.Ceiling((right - left) / scale)),
                        Math.Max(1, (int)Math.Ceiling((bottom - top) / scale)))));
            }

            return lines;
        }
        catch (Exception)
        {
            return Array.Empty<OcrTextLine>();
        }
    }

    /// <summary>Reads the text in a region, or returns null when OCR is unavailable or fails.</summary>
    public string? TryReadText(CapturedFrame frame, NormalizedRegion region)
    {
        var engine = _engine.Value;
        if (engine is null)
        {
            return null;
        }

        try
        {
            return ReadText(engine, frame, region.ToPixelRegion(frame.Width, frame.Height), CancellationToken.None);
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static (string Phrase, double Score) BestPhrase(string text, IEnumerable<string> phrases)
    {
        var bestPhrase = string.Empty;
        var bestScore = 0.0;
        foreach (var phrase in phrases)
        {
            var score = PhraseSimilarity(text, phrase);
            if (score > bestScore)
            {
                bestScore = score;
                bestPhrase = phrase;
            }
        }

        return (bestPhrase, bestScore);
    }

    private static string ReadText(OcrEngine engine, CapturedFrame frame, PixelRegion bounds, CancellationToken cancellationToken, bool enhance = false)
    {
        var (result, _) = Recognize(engine, frame, bounds, cancellationToken, enhance);
        return string.Join(" ", result.Lines.Select(line => line.Text));
    }

    private static (OcrResult Result, int Scale) Recognize(OcrEngine engine, CapturedFrame frame, PixelRegion bounds, CancellationToken cancellationToken, bool enhance = false)
    {
        // Upscale small text (nearest neighbour) so OCR sees letters at a readable size.
        var scale = bounds.Height < MinimumOcrHeight ? (int)Math.Ceiling((double)MinimumOcrHeight / bounds.Height) : 1;
        scale = Math.Max(1, Math.Min(scale, MaximumOcrSide / Math.Max(bounds.Width, bounds.Height)));
        var width = bounds.Width * scale;
        var height = bounds.Height * scale;
        var buffer = new byte[width * height * 4];
        var source = frame.BgraPixels.Span;
        for (var y = 0; y < height; y++)
        {
            var sourceRow = (bounds.Y + (y / scale)) * frame.Width;
            for (var x = 0; x < width; x++)
            {
                var sourceOffset = (sourceRow + bounds.X + (x / scale)) * 4;
                var targetOffset = ((y * width) + x) * 4;
                buffer[targetOffset] = source[sourceOffset];
                buffer[targetOffset + 1] = source[sourceOffset + 1];
                buffer[targetOffset + 2] = source[sourceOffset + 2];
                buffer[targetOffset + 3] = 255;
            }
        }

        if (enhance)
        {
            EnhanceColorContrast(buffer);
        }

        using var bitmap = SoftwareBitmap.CreateCopyFromBuffer(
            buffer.AsBuffer(), BitmapPixelFormat.Bgra8, width, height, BitmapAlphaMode.Premultiplied);
        // Runs on the recognition thread; WinRT completes on the thread pool, so blocking is safe.
        var result = engine.RecognizeAsync(bitmap).AsTask(cancellationToken).GetAwaiter().GetResult();
        return (result, scale);
    }

    /// <summary>
    /// Replaces the image with its strongest colour channel (HSV value), contrast-stretched.
    /// OCR reads brightness, where saturated text (red on a red-tinted scene) can match its
    /// background exactly; the strongest channel separates them (red 220 vs 150).
    /// </summary>
    private static void EnhanceColorContrast(byte[] buffer)
    {
        var pixelCount = buffer.Length / 4;
        var histogram = new int[256];
        for (var i = 0; i < pixelCount; i++)
        {
            var offset = i * 4;
            var value = Math.Max(buffer[offset], Math.Max(buffer[offset + 1], buffer[offset + 2]));
            buffer[offset] = value;
            histogram[value]++;
        }

        int Percentile(double fraction)
        {
            var target = pixelCount * fraction;
            var sum = 0;
            for (var value = 0; value < 256; value++)
            {
                sum += histogram[value];
                if (sum >= target)
                {
                    return value;
                }
            }

            return 255;
        }

        var low = Percentile(0.02);
        var high = Math.Max(low + 20, Percentile(0.98));
        for (var i = 0; i < pixelCount; i++)
        {
            var offset = i * 4;
            var stretched = (byte)Math.Clamp((buffer[offset] - low) * 255 / (high - low), 0, 255);
            buffer[offset] = buffer[offset + 1] = buffer[offset + 2] = stretched;
        }
    }

    /// <summary>
    /// How well <paramref name="phrase"/> appears inside <paramref name="text"/> (0-1),
    /// ignoring case, spacing and punctuation, and tolerating OCR letter mistakes:
    /// 1 - (edit distance of the best matching substring / phrase length).
    /// </summary>
    public static double PhraseSimilarity(string text, string phrase)
    {
        var needle = Normalize(phrase);
        var haystack = Normalize(text);
        if (needle.Length == 0 || haystack.Length == 0)
        {
            return 0;
        }

        // Approximate substring matching (Sellers' algorithm): free start/end in the text.
        var previous = new int[needle.Length + 1];
        var current = new int[needle.Length + 1];
        for (var i = 0; i <= needle.Length; i++)
        {
            previous[i] = i;
        }

        var best = previous[needle.Length];
        foreach (var character in haystack)
        {
            current[0] = 0;
            for (var i = 1; i <= needle.Length; i++)
            {
                var substitution = previous[i - 1] + (needle[i - 1] == character ? 0 : 1);
                current[i] = Math.Min(substitution, Math.Min(previous[i] + 1, current[i - 1] + 1));
            }

            best = Math.Min(best, current[needle.Length]);
            (previous, current) = (current, previous);
        }

        return Math.Max(0, 1 - ((double)best / needle.Length));
    }

    /// <summary>
    /// Upper-case letters and digits only, accents removed, and common OCR look-alikes merged
    /// (0/O, 1/l/|/I, 5/S) on both the phrase and the text, so "MISSI0N" equals "MISSION".
    /// </summary>
    private static string Normalize(string value)
    {
        var builder = new StringBuilder(value.Length);
        foreach (var character in value.Normalize(NormalizationForm.FormD))
        {
            if (System.Globalization.CharUnicodeInfo.GetUnicodeCategory(character) ==
                System.Globalization.UnicodeCategory.NonSpacingMark)
            {
                continue; // Accent of the previous letter (Å → A).
            }

            var mapped = character switch
            {
                '0' => 'O',
                '1' or 'l' or '|' or '!' => 'I',
                '5' => 'S',
                _ => char.ToUpperInvariant(character)
            };
            if (char.IsLetterOrDigit(mapped))
            {
                builder.Append(mapped);
            }
        }

        return builder.ToString();
    }
}

/// <summary>One line of text found by OCR, with its bounds in frame pixels.</summary>
public sealed record OcrTextLine(string Text, PixelRegion Bounds);

public static class RecognitionStrategies
{
    /// <summary>All built-in strategies. Create one set per coordinator (they are not shared across threads).</summary>
    public static IGameRecognitionStrategy[] CreateDefault() => new IGameRecognitionStrategy[]
    {
        new ColorRegionRecognitionStrategy(),
        new TemplateMatchRecognitionStrategy(),
        new OcrTextRecognitionStrategy()
    };
}
