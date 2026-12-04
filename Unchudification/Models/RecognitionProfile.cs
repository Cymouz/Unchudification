namespace Unchudification.Models;

public sealed class RecognitionProfile
{
    public int SchemaVersion { get; set; } = 1;
    public RecognitionCaptureOptions Capture { get; set; } = new();
    public List<RecognitionDisplayMode> DisplayModes { get; set; } = new();
    public List<RecognitionEventProfile> Events { get; set; } = new();
}

public sealed class RecognitionCaptureOptions
{
    /// <summary>Default time between screenshots while watching (about one capture every 2 s).</summary>
    public const int DefaultIntervalMilliseconds = 2000;

    /// <summary>
    /// The default before 0.1.5. A timer bug made it capture only every ~1.9 s, so it is read as
    /// the new default: same screenshots per second as before, now actually on schedule.
    /// </summary>
    public const int LegacyDefaultIntervalMilliseconds = 1200;

    public int MinimumIntervalMilliseconds { get; set; } = DefaultIntervalMilliseconds;
    public bool ForegroundWindowOnly { get; set; } = true;
}

public sealed class RecognitionDisplayMode
{
    public double MinimumAspectRatio { get; set; } = 1;
    public double MaximumAspectRatio { get; set; } = 3;
    public int MinimumWidth { get; set; } = 320;
    public int MinimumHeight { get; set; } = 240;
    public Dictionary<string, NormalizedRegion> Regions { get; set; } =
        new(StringComparer.OrdinalIgnoreCase);
}

public sealed class RecognitionEventProfile
{
    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public bool Enabled { get; set; } = true;
    public bool RequireAllRules { get; set; }
    public List<RecognitionRuleProfile> Rules { get; set; } = new();
    public RecognitionConfirmationOptions Confirmation { get; set; } = new();
}

public sealed class RecognitionRuleProfile
{
    public string Strategy { get; set; } = "colorRegion";
    public string RegionId { get; set; } = string.Empty;
    public double HueMinimum { get; set; }
    public double HueMaximum { get; set; } = 360;
    public double SaturationMinimum { get; set; }
    public double ValueMinimum { get; set; }
    public double MinimumCoverage { get; set; } = 0.5;

    // templateMatch: a small grayscale reference image of the region (row-major, 1 byte per pixel, base64).
    public int TemplateWidth { get; set; }
    public int TemplateHeight { get; set; }
    public string? TemplateData { get; set; }

    // templateMatch: minimum normalized correlation (0-1). ocrText: minimum phrase similarity (0-1).
    public double MinimumSimilarity { get; set; } = 0.8;

    // ocrText: phrases to look for, e.g. "YOU DIED". Matching ignores case, spacing and punctuation.
    public List<string>? Phrases { get; set; }
}

public sealed class RecognitionConfirmationOptions
{
    public int MinimumPositiveSamples { get; set; } = 2;
    public int SampleWindowMilliseconds { get; set; } = 4000;
    public int CooldownMilliseconds { get; set; } = 15000;
}
