using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Unchudification.Models;

namespace Unchudification.Services;

public static class RecognitionProfileValidator
{
    public const int CurrentSchemaVersion = 1;

    public static void Validate(RecognitionProfile profile)
    {
        ArgumentNullException.ThrowIfNull(profile);

        if (profile.SchemaVersion != CurrentSchemaVersion)
        {
            throw new InvalidDataException(
                $"Recognition schema version {profile.SchemaVersion} is not supported.");
        }

        if (profile.Capture is null ||
            profile.Capture.MinimumIntervalMilliseconds is < 250 or > 60000)
        {
            throw new InvalidDataException(
                "Recognition capture interval must be between 250 and 60000 milliseconds.");
        }

        if (profile.DisplayModes is null ||
            profile.DisplayModes.Count == 0 ||
            profile.DisplayModes.Count > 16)
        {
            throw new InvalidDataException(
                "A recognition profile must define between one and 16 display modes.");
        }

        foreach (var mode in profile.DisplayModes)
        {
            if (mode is null ||
                !double.IsFinite(mode.MinimumAspectRatio) ||
                !double.IsFinite(mode.MaximumAspectRatio) ||
                mode.MinimumAspectRatio <= 0 ||
                mode.MaximumAspectRatio < mode.MinimumAspectRatio ||
                mode.MinimumWidth <= 0 ||
                mode.MinimumHeight <= 0 ||
                mode.Regions is null ||
                mode.Regions.Count == 0 ||
                mode.Regions.Count > 64)
            {
                throw new InvalidDataException("A recognition display mode is invalid or has no regions.");
            }

            foreach (var region in mode.Regions)
            {
                if (string.IsNullOrWhiteSpace(region.Key) || region.Value is null)
                {
                    throw new InvalidDataException("Recognition region IDs and definitions are required.");
                }

                region.Value.Validate();
            }
        }

        if (profile.Events is null || profile.Events.Count > 32)
        {
            throw new InvalidDataException("A recognition profile can define at most 32 events.");
        }

        var eventIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var recognitionEvent in profile.Events)
        {
            if (recognitionEvent is null ||
                string.IsNullOrWhiteSpace(recognitionEvent.Id) ||
                string.IsNullOrWhiteSpace(recognitionEvent.Name) ||
                !eventIds.Add(recognitionEvent.Id) ||
                recognitionEvent.Rules is null ||
                recognitionEvent.Rules.Count == 0 ||
                recognitionEvent.Rules.Count > 8 ||
                recognitionEvent.Confirmation is null ||
                recognitionEvent.Confirmation.MinimumPositiveSamples is < 1 or > 60 ||
                recognitionEvent.Confirmation.SampleWindowMilliseconds is < 250 or > 120000 ||
                recognitionEvent.Confirmation.CooldownMilliseconds is < 0 or > 3600000)
            {
                throw new InvalidDataException(
                    "Each enabled recognition event needs a unique ID, at least one rule, and valid confirmation settings.");
            }

            foreach (var rule in recognitionEvent.Rules)
            {
                if (rule is null ||
                    string.IsNullOrWhiteSpace(rule.Strategy) ||
                    string.IsNullOrWhiteSpace(rule.RegionId) ||
                    !double.IsFinite(rule.HueMinimum) ||
                    !double.IsFinite(rule.HueMaximum) ||
                    rule.HueMinimum is < 0 or > 360 ||
                    rule.HueMaximum is < 0 or > 360 ||
                    !double.IsFinite(rule.SaturationMinimum) ||
                    rule.SaturationMinimum is < 0 or > 1 ||
                    !double.IsFinite(rule.ValueMinimum) ||
                    rule.ValueMinimum is < 0 or > 1 ||
                    !double.IsFinite(rule.MinimumCoverage) ||
                    rule.MinimumCoverage is < 0 or > 1)
                {
                    throw new InvalidDataException(
                        $"Recognition rule '{recognitionEvent.Id}' contains invalid thresholds or region settings.");
                }

                ValidateStrategySettings(recognitionEvent.Id, rule);
            }

            foreach (var enabledEvent in profile.Events.Where(item => item.Enabled))
            {
                foreach (var mode in profile.DisplayModes)
                {
                    foreach (var rule in enabledEvent.Rules)
                    {
                        if (!mode.Regions.ContainsKey(rule.RegionId))
                        {
                            throw new InvalidDataException(
                                $"Recognition region '{rule.RegionId}' is missing from a display mode.");
                        }
                    }
                }
            }
        }
    }

    private static void ValidateStrategySettings(string eventId, RecognitionRuleProfile rule)
    {
        // Unknown strategies are reported by the coordinator, so custom strategies stay possible.
        if (string.Equals(rule.Strategy, TemplateMatchRecognitionStrategy.Id, StringComparison.OrdinalIgnoreCase))
        {
            byte[] data;
            try
            {
                data = Convert.FromBase64String(rule.TemplateData ?? string.Empty);
            }
            catch (FormatException)
            {
                data = Array.Empty<byte>();
            }

            if (rule.TemplateWidth is < TemplateImage.MinimumSide or > TemplateImage.MaximumSide ||
                rule.TemplateHeight is < TemplateImage.MinimumSide or > TemplateImage.MaximumSide ||
                data.Length != rule.TemplateWidth * rule.TemplateHeight ||
                !double.IsFinite(rule.MinimumSimilarity) ||
                rule.MinimumSimilarity is < 0.3 or > 1)
            {
                throw new InvalidDataException(
                    $"Image-match rule '{eventId}' needs a {TemplateImage.MinimumSide}-{TemplateImage.MaximumSide} px reference image and a similarity threshold between 30% and 100%.");
            }
        }
        else if (string.Equals(rule.Strategy, OcrTextRecognitionStrategy.Id, StringComparison.OrdinalIgnoreCase))
        {
            if (rule.Phrases is null ||
                rule.Phrases.Count is 0 or > 16 ||
                rule.Phrases.Any(phrase => string.IsNullOrWhiteSpace(phrase) || phrase.Length > 64) ||
                !double.IsFinite(rule.MinimumSimilarity) ||
                rule.MinimumSimilarity is < 0.5 or > 1)
            {
                throw new InvalidDataException(
                    $"Text rule '{eventId}' needs 1-16 phrases (up to 64 characters each) and a similarity threshold between 50% and 100%.");
            }
        }
    }

    public static RecognitionDisplayMode? SelectDisplayMode(
        RecognitionProfile profile,
        int frameWidth,
        int frameHeight)
    {
        var aspectRatio = (double)frameWidth / frameHeight;
        return profile.DisplayModes.FirstOrDefault(mode =>
            frameWidth >= mode.MinimumWidth &&
            frameHeight >= mode.MinimumHeight &&
            aspectRatio >= mode.MinimumAspectRatio &&
            aspectRatio <= mode.MaximumAspectRatio);
    }
}
