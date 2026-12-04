using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace Unchudification.ExerciseSystem;

/// <summary>
/// A compact record of what the push-up detector saw during one challenge, so missed
/// push-ups can be explained afterwards. Only numbers and letters: the smoothed elbow angle
/// and why each frame was or wasn't a position. No images, never uploaded. Saved to
/// %LOCALAPPDATA%\Unchudification\Logs\pushups.log, which is kept under ~1 MB.
/// </summary>
/// <remarks>
/// Each frame is written as the angle followed by a letter, e.g. "142U":
/// U top position, D bottom position, - in between, F straight arm not pointing down,
/// W bent arm with wrists above elbows, H torso looks upright, A arm not visible,
/// C too close. "+" marks a counted push-up, "!" a half push-up.
/// </remarks>
public sealed class PushUpTrace
{
    public const char Up = 'U';
    public const char Down = 'D';
    public const char Between = '-';
    public const char ArmNotPointingDown = 'F';
    public const char WristsHigh = 'W';
    public const char Upright = 'H';
    public const char ArmNotVisible = 'A';
    public const char TooClose = 'C';

    private const int MaximumFrames = 6000;
    private const long MaximumLogBytes = 1024 * 1024;
    private static readonly object FileGate = new();

    private readonly object _gate = new();
    private readonly StringBuilder _frames = new();
    private readonly Dictionary<char, int> _reasons = new();
    private int _frameCount;
    private int _counted;
    private int _declined;

    public PushUpTrace(string description)
    {
        Description = description;
    }

    public static string DefaultPath { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Unchudification", "Logs", "pushups.log");

    public string Description { get; }

    public int FrameCount
    {
        get
        {
            lock (_gate)
            {
                return _frameCount;
            }
        }
    }

    public void Add(PushUpUpdate update, char reason)
    {
        lock (_gate)
        {
            _frameCount++;
            _reasons[reason] = _reasons.GetValueOrDefault(reason) + 1;
            _counted += update.RepetitionCompleted ? 1 : 0;
            _declined += update.Event == PushUpEvent.Declined ? 1 : 0;
            if (_frameCount > MaximumFrames)
            {
                return;
            }

            if (update.ElbowAngle is { } angle)
            {
                _frames.Append(Math.Round(angle).ToString("F0", System.Globalization.CultureInfo.InvariantCulture));
            }

            _frames.Append(reason);
            if (update.RepetitionCompleted)
            {
                _frames.Append('+');
            }
            else if (update.Event == PushUpEvent.Declined)
            {
                _frames.Append('!');
            }

            _frames.Append(_frameCount % 20 == 0 ? '\n' : ' ');
        }
    }

    public string Summary()
    {
        lock (_gate)
        {
            var reasons = string.Join(", ", _reasons.OrderByDescending(pair => pair.Value)
                .Select(pair => $"{pair.Key} {pair.Value}"));
            return $"{_frameCount} frames, {_counted} counted, {_declined} half. Frames by reason: {reasons}";
        }
    }

    /// <summary>Appends this challenge to the log. Returns false if nothing was written (never throws).</summary>
    public bool Save(string? path = null)
    {
        path ??= DefaultPath;
        string entry;
        lock (_gate)
        {
            if (_frameCount == 0)
            {
                return false;
            }

            entry = new StringBuilder()
                .Append('[').Append(DateTimeOffset.Now.ToString("yyyy-MM-dd HH:mm:ss zzz")).Append("] ")
                .AppendLine(Description)
                .AppendLine(Summary())
                .AppendLine(_frames.ToString().TrimEnd())
                .AppendLine()
                .ToString();
        }

        try
        {
            lock (FileGate)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                if (File.Exists(path) && new FileInfo(path).Length > MaximumLogBytes)
                {
                    var text = File.ReadAllText(path);
                    File.WriteAllText(path, "[older entries trimmed]" + Environment.NewLine + text[(text.Length / 2)..]);
                }

                File.AppendAllText(path, entry);
                return true;
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}
