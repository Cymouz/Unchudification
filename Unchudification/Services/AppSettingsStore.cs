using System;
using System.IO;
using System.Text.Json;
using Unchudification.ExerciseSystem;

namespace Unchudification.Services;

public sealed class AppSettings
{
    public bool AutomaticChallengesEnabled { get; set; } = true;
    public int GracePeriodSeconds { get; set; } = 20;
    public bool UseCameraVerification { get; set; } = true;
    public bool SoundsEnabled { get; set; } = true;
    public int SoundVolumePercent { get; set; } = 60;
    /// <summary>Closing the window hides it to the tray so monitoring keeps running.</summary>
    public bool CloseToTray { get; set; } = true;
    /// <summary>The "still running in the tray" notice is shown once.</summary>
    public bool HasSeenTrayNotice { get; set; }
    public PushUpCalibration? PushUpCalibration { get; set; }
    public int LifetimeCompletedChallenges { get; set; }
    public int LifetimePushUps { get; set; }
}

public sealed class AppSettingsStore
{
    public const int MaximumGracePeriodSeconds = 3600;

    private readonly string _filePath;

    public AppSettingsStore()
        : this(Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Unchudification",
            "settings.json"))
    {
    }

    public AppSettingsStore(string filePath)
    {
        _filePath = Path.GetFullPath(filePath);
    }

    public AppSettings Load()
    {
        try
        {
            if (File.Exists(_filePath))
            {
                var settings = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(_filePath));
                if (settings is not null)
                {
                    settings.GracePeriodSeconds =
                        Math.Clamp(settings.GracePeriodSeconds, 0, MaximumGracePeriodSeconds);
                    settings.SoundVolumePercent = Math.Clamp(settings.SoundVolumePercent, 0, 100);
                    if (settings.PushUpCalibration is { } calibration && !calibration.IsValid())
                    {
                        // A hand-edited or outdated calibration must not break push-up counting.
                        settings.PushUpCalibration = null;
                    }
                    return settings;
                }
            }
        }
        catch (Exception exception) when (exception is IOException or JsonException or UnauthorizedAccessException)
        {
            // Settings are non-critical: fall back to defaults.
        }

        return new AppSettings();
    }

    public void Save(AppSettings settings)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_filePath)!);
            var temporaryPath = _filePath + ".tmp";
            File.WriteAllText(
                temporaryPath,
                JsonSerializer.Serialize(settings, new JsonSerializerOptions { WriteIndented = true }));
            File.Move(temporaryPath, _filePath, overwrite: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // A failed settings write must never interrupt monitoring or a challenge.
        }
    }
}
