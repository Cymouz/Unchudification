using System;
using System.Collections.Generic;
using System.IO;
using System.Windows.Media;

namespace Unchudification.Services;

/// <summary>Audio cues, so a user mid-push-up does not need to watch the screen.</summary>
public enum SoundCue
{
    ChallengeStarted,
    ChallengeCompleted,
    PositionUp,
    PositionDown,
    RepetitionCounted,
    RepetitionDeclined,
    CalibrationSucceeded,
    CalibrationFailed
}

public interface ISoundService
{
    bool Enabled { get; set; }

    /// <summary>0 (silent) to 1 (full).</summary>
    double Volume { get; set; }

    void Play(SoundCue cue);
}

public sealed class NullSoundService : ISoundService
{
    public static readonly NullSoundService Instance = new();

    public bool Enabled { get; set; }
    public double Volume { get; set; }

    public void Play(SoundCue cue)
    {
    }
}

/// <summary>
/// Plays WAV cues with WPF's MediaPlayer (one player per cue, so cues can overlap and
/// a repeated cue restarts instantly). Must be used from the UI thread.
/// A file in %LOCALAPPDATA%\Unchudification\Sounds\&lt;cue&gt;.wav overrides the
/// built-in placeholder; a missing or unplayable file is silently skipped.
/// </summary>
public sealed class SoundService : ISoundService
{
    private readonly Dictionary<SoundCue, MediaPlayer?> _players = new();
    private readonly string[] _searchDirectories;
    private double _volume = 0.6;

    public SoundService(params string[] searchDirectories)
    {
        _searchDirectories = searchDirectories.Length > 0
            ? searchDirectories
            : new[] { UserSoundDirectory, BuiltInSoundDirectory };
    }

    public static string UserSoundDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Unchudification",
        "Sounds");

    public static string BuiltInSoundDirectory => Path.Combine(AppContext.BaseDirectory, "Assets", "Sounds");

    public bool Enabled { get; set; } = true;

    public double Volume
    {
        get => _volume;
        set
        {
            _volume = Math.Clamp(double.IsFinite(value) ? value : 0, 0, 1);
            foreach (var player in _players.Values)
            {
                if (player is not null)
                {
                    player.Volume = _volume;
                }
            }
        }
    }

    /// <summary>The file name (without folder) used for a cue, e.g. "repetition-counted.wav".</summary>
    public static string FileNameFor(SoundCue cue) => cue switch
    {
        SoundCue.ChallengeStarted => "challenge-started.wav",
        SoundCue.ChallengeCompleted => "challenge-completed.wav",
        SoundCue.PositionUp => "position-up.wav",
        SoundCue.PositionDown => "position-down.wav",
        SoundCue.RepetitionCounted => "repetition-counted.wav",
        SoundCue.RepetitionDeclined => "repetition-declined.wav",
        SoundCue.CalibrationSucceeded => "calibration-succeeded.wav",
        SoundCue.CalibrationFailed => "calibration-failed.wav",
        _ => throw new ArgumentOutOfRangeException(nameof(cue))
    };

    public string? ResolvePath(SoundCue cue)
    {
        var fileName = FileNameFor(cue);
        foreach (var directory in _searchDirectories)
        {
            var path = Path.Combine(directory, fileName);
            if (File.Exists(path))
            {
                return path;
            }
        }

        return null;
    }

    public void Play(SoundCue cue)
    {
        if (!Enabled || _volume <= 0)
        {
            return;
        }

        try
        {
            if (!_players.TryGetValue(cue, out var player))
            {
                player = CreatePlayer(cue);
                _players[cue] = player;
            }

            if (player is null)
            {
                return;
            }

            player.Stop();
            player.Position = TimeSpan.Zero;
            player.Play();
        }
        catch (Exception exception) when (exception is InvalidOperationException or IOException or UriFormatException)
        {
            // Sound is polish; never let it disturb a challenge.
        }
    }

    private MediaPlayer? CreatePlayer(SoundCue cue)
    {
        var path = ResolvePath(cue);
        if (path is null)
        {
            return null;
        }

        var player = new MediaPlayer { Volume = _volume };
        player.Open(new Uri(path, UriKind.Absolute));
        return player;
    }
}
