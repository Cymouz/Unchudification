using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using Unchudification.Models;

namespace Unchudification.Services;

public sealed class JsonGameProfileStore : IGameProfileStore
{
    private readonly string _filePath;

    public JsonGameProfileStore()
        : this(Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Unchudification",
            "game-profiles.json"))
    {
    }

    public JsonGameProfileStore(string filePath)
    {
        _filePath = Path.GetFullPath(filePath);
        Directory.CreateDirectory(Path.GetDirectoryName(_filePath)!);
    }

    /// <summary>Raised after profiles are written successfully.</summary>
    public event EventHandler? Saved;

    /// <summary>Set when the last load found an unreadable file and moved it aside.</summary>
    public string? LastLoadWarning { get; private set; }

    public IReadOnlyList<GameProfile> Load()
    {
        LastLoadWarning = null;
        if (!File.Exists(_filePath))
        {
            return Array.Empty<GameProfile>();
        }

        try
        {
            using var stream = File.OpenRead(_filePath);
            var profiles = JsonSerializer.Deserialize<List<GameProfile>>(stream) ?? new List<GameProfile>();
            foreach (var capture in profiles.Select(profile => profile.Recognition?.Capture))
            {
                if (capture?.MinimumIntervalMilliseconds == RecognitionCaptureOptions.LegacyDefaultIntervalMilliseconds)
                {
                    capture.MinimumIntervalMilliseconds = RecognitionCaptureOptions.DefaultIntervalMilliseconds;
                }
            }

            return profiles;
        }
        catch (JsonException exception)
        {
            // Keep the unreadable file instead of letting the next save overwrite it.
            var backupPath = $"{_filePath}.corrupt-{DateTime.Now:yyyyMMdd-HHmmss}";
            try
            {
                File.Move(_filePath, backupPath);
                LastLoadWarning =
                    $"The game profile file could not be read ({exception.Message}). It was moved to {backupPath}.";
            }
            catch (IOException)
            {
                LastLoadWarning = $"The game profile file could not be read: {exception.Message}";
            }

            return Array.Empty<GameProfile>();
        }
        catch (IOException exception)
        {
            LastLoadWarning = $"The game profile file could not be opened: {exception.Message}";
            return Array.Empty<GameProfile>();
        }
    }

    public void Save(IEnumerable<GameProfile> profiles)
    {
        // Write to a temporary file first so a crash mid-write never truncates existing profiles.
        var options = new JsonSerializerOptions { WriteIndented = true };
        var temporaryPath = _filePath + ".tmp";
        using (var stream = File.Create(temporaryPath))
        {
            JsonSerializer.Serialize(stream, profiles, options);
        }

        File.Move(temporaryPath, _filePath, overwrite: true);
        Saved?.Invoke(this, EventArgs.Empty);
    }
}
