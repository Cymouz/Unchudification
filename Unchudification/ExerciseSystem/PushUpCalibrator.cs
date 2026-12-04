using System;
using System.Collections.Generic;
using System.Linq;

namespace Unchudification.ExerciseSystem;

/// <summary>Per-user push-up thresholds produced by calibration.</summary>
public sealed class PushUpCalibration
{
    public double UpAngle { get; set; }
    public double DownAngle { get; set; }
    public double ObservedTopAngle { get; set; }
    public double ObservedBottomAngle { get; set; }
    public int Repetitions { get; set; }
    public DateTimeOffset CalibratedAt { get; set; }

    public bool IsValid() =>
        double.IsFinite(UpAngle) && double.IsFinite(DownAngle) &&
        UpAngle is >= PushUpCalibrator.MinimumUpAngle and <= PushUpCalibrator.MaximumUpAngle &&
        DownAngle is >= PushUpCalibrator.MinimumDownAngle and <= PushUpCalibrator.MaximumDownAngle &&
        UpAngle - DownAngle >= PushUpCalibrator.MinimumThresholdGap;

    public PushUpDetector CreateDetector(PushUpSensitivity sensitivity = PushUpSensitivity.Strict) =>
        PushUpDetector.Create(sensitivity, this);

    public string Describe() =>
        $"Calibrated {CalibratedAt.ToLocalTime():g}: your elbow moves between {ObservedBottomAngle:F0}° and {ObservedTopAngle:F0}°.";
}

/// <summary>The position change caused by the latest sample, for audio feedback.</summary>
public enum CalibrationTransition
{
    None,
    ReachedTop,
    ReachedBottom,
    Counted
}

public enum CalibrationProgress
{
    WaitingForMovement,
    Recording,
    Complete
}

/// <summary>
/// Learns a user's push-up range from a few slow repetitions. It needs no prior
/// thresholds: an adaptive midline (from the running minimum and maximum elbow angle)
/// splits the motion into "top" and "bottom" segments, and the extremes of each segment
/// are recorded. Thresholds are then placed 30% inside the median top and bottom, so
/// normal variation still counts while half-reps do not.
/// </summary>
public sealed class PushUpCalibrator
{
    public const double MinimumUpAngle = 110;
    public const double MaximumUpAngle = 175;
    public const double MinimumDownAngle = 40;
    public const double MaximumDownAngle = 140;
    public const double MinimumThresholdGap = 15;
    public const double MinimumRange = 40;
    public const double ThresholdInset = 0.3;
    private const double HysteresisFraction = 0.2;

    private readonly List<double> _segmentMaxima = new();
    private readonly List<double> _segmentMinima = new();
    private double _runningMinimum = double.MaxValue;
    private double _runningMaximum = double.MinValue;
    private Segment _segment = Segment.Unknown;
    private double _segmentExtreme;

    public PushUpCalibrator(int requiredRepetitions = 3)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(requiredRepetitions);
        RequiredRepetitions = requiredRepetitions;
    }

    public int RequiredRepetitions { get; }
    public int Repetitions { get; private set; }
    public int SampleCount { get; private set; }
    public CalibrationTransition LastTransition { get; private set; }

    public CalibrationProgress Progress => Repetitions >= RequiredRepetitions
        ? CalibrationProgress.Complete
        : _segment == Segment.Unknown
            ? CalibrationProgress.WaitingForMovement
            : CalibrationProgress.Recording;

    /// <summary>Adds one elbow-angle sample (degrees). Returns true when a repetition completed.</summary>
    public bool AddSample(double angle)
    {
        if (!double.IsFinite(angle) || Progress == CalibrationProgress.Complete)
        {
            return false;
        }

        SampleCount++;
        LastTransition = CalibrationTransition.None;
        _runningMinimum = Math.Min(_runningMinimum, angle);
        _runningMaximum = Math.Max(_runningMaximum, angle);
        var range = _runningMaximum - _runningMinimum;
        if (range < MinimumRange)
        {
            // Not enough movement yet to tell top from bottom; remember the best top so far.
            _segment = Segment.Unknown;
            return false;
        }

        var middle = (_runningMaximum + _runningMinimum) / 2;
        var band = range * HysteresisFraction;
        var completed = false;

        if (angle >= middle + band)
        {
            if (_segment == Segment.Bottom)
            {
                _segmentMinima.Add(_segmentExtreme);
                Repetitions++;
                completed = true;
                LastTransition = CalibrationTransition.Counted;
            }

            if (_segment != Segment.Top)
            {
                if (!completed)
                {
                    LastTransition = CalibrationTransition.ReachedTop;
                }

                _segment = Segment.Top;
                _segmentExtreme = angle;
            }
        }
        else if (angle <= middle - band)
        {
            if (_segment == Segment.Top)
            {
                _segmentMaxima.Add(_segmentExtreme);
            }
            else if (_segment == Segment.Unknown)
            {
                // The first descent: the top before it is the running maximum.
                _segmentMaxima.Add(_runningMaximum);
            }

            if (_segment != Segment.Bottom)
            {
                LastTransition = CalibrationTransition.ReachedBottom;
                _segment = Segment.Bottom;
                _segmentExtreme = angle;
            }
        }

        if (_segment == Segment.Top)
        {
            _segmentExtreme = Math.Max(_segmentExtreme, angle);
        }
        else if (_segment == Segment.Bottom)
        {
            _segmentExtreme = Math.Min(_segmentExtreme, angle);
        }

        return completed;
    }

    /// <summary>Produces thresholds once enough repetitions were seen, or explains what to fix.</summary>
    public bool TryCreateCalibration(DateTimeOffset timestamp, out PushUpCalibration? calibration, out string error)
    {
        calibration = null;
        if (Repetitions < RequiredRepetitions || _segmentMaxima.Count == 0 || _segmentMinima.Count == 0)
        {
            error = $"Only {Repetitions} of {RequiredRepetitions} push-ups were seen. Make sure your arm stays visible and go all the way down.";
            return false;
        }

        var top = Median(_segmentMaxima);
        var bottom = Median(_segmentMinima);
        var range = top - bottom;
        if (range < MinimumRange)
        {
            error = $"Your elbow only moved {range:F0}°. Go lower, or move the camera to your side so the elbow bend is visible.";
            return false;
        }

        var (up, down) = Thresholds(top, bottom, ThresholdInset);
        if (up - down < MinimumThresholdGap)
        {
            error = "Your top and bottom positions look too similar from this camera angle. Place the camera to your side and try again.";
            return false;
        }

        calibration = new PushUpCalibration
        {
            UpAngle = Math.Round(up),
            DownAngle = Math.Round(down),
            ObservedTopAngle = Math.Round(top),
            ObservedBottomAngle = Math.Round(bottom),
            Repetitions = Repetitions,
            CalibratedAt = timestamp
        };
        error = string.Empty;
        return true;
    }

    /// <summary>
    /// Places the thresholds <paramref name="inset"/> of the range inside the user's top and
    /// bottom angles, keeping at least <see cref="MinimumThresholdGap"/> between them.
    /// </summary>
    public static (double Up, double Down) Thresholds(double top, double bottom, double inset)
    {
        var range = top - bottom;
        var up = Math.Clamp(top - (range * inset), MinimumUpAngle, MaximumUpAngle);
        var down = Math.Clamp(bottom + (range * inset), MinimumDownAngle, MaximumDownAngle);
        if (up - down < MinimumThresholdGap && range >= MinimumThresholdGap)
        {
            var middle = (top + bottom) / 2;
            up = Math.Clamp(middle + (MinimumThresholdGap / 2), MinimumUpAngle, MaximumUpAngle);
            down = Math.Clamp(middle - (MinimumThresholdGap / 2), MinimumDownAngle, MaximumDownAngle);
        }

        return (Math.Round(up), Math.Round(down));
    }

    private static double Median(List<double> values)
    {
        var sorted = values.OrderBy(value => value).ToArray();
        var middle = sorted.Length / 2;
        return sorted.Length % 2 == 1 ? sorted[middle] : (sorted[middle - 1] + sorted[middle]) / 2;
    }

    private enum Segment
    {
        Unknown,
        Top,
        Bottom
    }
}
