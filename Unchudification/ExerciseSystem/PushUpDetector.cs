using System;

namespace Unchudification.ExerciseSystem;

/// <summary>How strictly push-ups are judged. Saved in settings; Normal is the default.</summary>
public enum PushUpSensitivity
{
    /// <summary>Full range of motion; the original thresholds.</summary>
    Strict,
    /// <summary>Counts most honest push-ups, also quick ones.</summary>
    Normal,
    /// <summary>Counts shallower push-ups and works with poorer camera angles.</summary>
    Relaxed
}

public enum PushUpPhase
{
    Unknown,
    Up,
    Down
}

/// <summary>Something the user should hear about. At most one per update.</summary>
public enum PushUpEvent
{
    None,
    ReachedUp,
    ReachedDown,
    Counted,
    Declined
}

public sealed record PushUpUpdate(
    bool RepetitionCompleted,
    PushUpPhase Phase,
    double? ElbowAngle,
    string Status,
    PushUpEvent Event = PushUpEvent.None);

/// <summary>
/// Recognizes push-up repetitions from 2D pose keypoints.
/// A repetition is arms extended → elbows bent → arms extended again, measured by the
/// shoulder-elbow-wrist angle of the better-visible arm. Two guards reject common
/// non-push-up movement: wrists must stay at or below the elbows (rules out arm curls),
/// and a clearly upright torso is ignored (rules out standing).
/// A clear dip from the top that returns without reaching the bottom is reported as
/// <see cref="PushUpEvent.Declined"/> (a half push-up).
/// </summary>
/// <remarks>Works best with the camera to the side at floor or desk height.</remarks>
public sealed class PushUpDetector
{
    public float MinimumKeypointScore { get; init; } = 0.3f;
    public double UpAngle { get; init; } = 145;
    public double DownAngle { get; init; } = 105;
    public int RequiredStableFrames { get; init; } = 2;
    public double SmoothingFactor { get; init; } = 0.5;
    /// <summary>
    /// How far below horizontal the straight arm must point at the top, as the sine of the
    /// angle: 0.5 is 30°. Lower accepts flatter camera angles.
    /// </summary>
    public double ArmDownMinimumSine { get; init; } = 0.5;
    /// <summary>
    /// After a real bottom position, coming back up skips the "torso not upright" check and
    /// only needs the arm a little below horizontal. The full checks still decide the first
    /// top position, so wall push-ups and curls never start a repetition, but camera angles
    /// that make the top look odd no longer hold the count back until the user stands up.
    /// </summary>
    public bool LenientReturn { get; init; }

    /// <summary>Arm-down requirement while coming back up with <see cref="LenientReturn"/>.</summary>
    public const double ReturnArmDownMinimumSine = 0.2;
    /// <summary>Optional per-frame record for the local push-up log (numbers only, no images).</summary>
    public PushUpTrace? Trace { get; init; }

    /// <summary>
    /// Builds a detector for a sensitivity, using the user's calibration when there is one.
    /// A calibration remembers the user's own top and bottom angles, so the thresholds are
    /// placed inside that range: further inside is more forgiving.
    /// </summary>
    public static PushUpDetector Create(
        PushUpSensitivity sensitivity,
        PushUpCalibration? calibration = null,
        PushUpTrace? trace = null)
    {
        var (inset, defaultUp, defaultDown, smoothing, frames, score, armSine) = sensitivity switch
        {
            PushUpSensitivity.Strict => (0.30, 145.0, 105.0, 0.5, 2, 0.30f, 0.50),
            PushUpSensitivity.Relaxed => (0.42, 135.0, 120.0, 0.8, 1, 0.20f, 0.34),
            _ => (0.38, 140.0, 112.0, 0.7, 2, 0.25f, 0.42)
        };

        double up = defaultUp, down = defaultDown;
        if (calibration is { } saved && saved.IsValid())
        {
            (up, down) = (saved.UpAngle, saved.DownAngle);
            var top = saved.ObservedTopAngle;
            var bottom = saved.ObservedBottomAngle;
            if (double.IsFinite(top) && double.IsFinite(bottom) && top - bottom >= PushUpCalibrator.MinimumRange)
            {
                (up, down) = PushUpCalibrator.Thresholds(top, bottom, inset);
            }
        }

        return new PushUpDetector
        {
            UpAngle = up,
            DownAngle = down,
            SmoothingFactor = smoothing,
            RequiredStableFrames = frames,
            MinimumKeypointScore = score,
            ArmDownMinimumSine = armSine,
            LenientReturn = sensitivity != PushUpSensitivity.Strict,
            Trace = trace
        };
    }

    private PushUpPhase _phase = PushUpPhase.Unknown;
    private PushUpPhase _candidate = PushUpPhase.Unknown;
    private int _candidateFrames;
    private bool _wentDownFromUp;
    private bool _dippedFromUp;
    private double? _smoothedAngle;

    public PushUpPhase Phase => _phase;

    public PushUpUpdate Process(Pose pose)
    {
        ArgumentNullException.ThrowIfNull(pose);
        var update = ProcessCore(pose, out var reason);
        Trace?.Add(update, reason);
        return update;
    }

    private PushUpUpdate ProcessCore(Pose pose, out char reason)
    {
        if (!TrySelectArm(pose, out var shoulder, out var elbow, out var wrist, out var hip))
        {
            ResetCandidate();
            reason = PushUpTrace.ArmNotVisible;
            return new PushUpUpdate(false, _phase, null,
                "Move so your shoulder, elbow and wrist are visible to the camera.");
        }

        var upperArm = Distance(shoulder, elbow);
        if (upperArm < 1)
        {
            ResetCandidate();
            reason = PushUpTrace.TooClose;
            return new PushUpUpdate(false, _phase, null, "Move further from the camera.");
        }

        // Coming back up from a real bottom position (see LenientReturn).
        var returning = LenientReturn && _phase == PushUpPhase.Down && _wentDownFromUp;
        if (!returning && hip is { } visibleHip && IsUpright(shoulder, visibleHip, upperArm))
        {
            ResetCandidate();
            reason = PushUpTrace.Upright;
            return new PushUpUpdate(false, _phase, null, "Get into push-up position.");
        }

        var angle = Angle(shoulder, elbow, wrist);
        _smoothedAngle = _smoothedAngle is null
            ? angle
            : (SmoothingFactor * angle) + ((1 - SmoothingFactor) * _smoothedAngle.Value);

        // In a push-up the hands are on the floor, so wrists are not above the elbows.
        var wristsLow = wrist.Y >= elbow.Y - (0.35 * upperArm);
        // At the top of a floor or knee push-up the straight arm points down at the floor;
        // in a wall push-up (or arms held out while standing) it points sideways.
        // Coming back up only needs the arm clearly off horizontal (about 12°): enough to tell
        // a push-up's top from arms stretched out flat (hand-release) or a wall push-up.
        var armPointsDown = ArmPointsDown(shoulder, wrist, returning ? ReturnArmDownMinimumSine : ArmDownMinimumSine);
        var observed = _smoothedAngle >= UpAngle && armPointsDown
            ? PushUpPhase.Up
            : _smoothedAngle <= DownAngle && wristsLow
                ? PushUpPhase.Down
                : PushUpPhase.Unknown;

        if (observed == _candidate)
        {
            _candidateFrames++;
        }
        else
        {
            _candidate = observed;
            _candidateFrames = 1;
        }

        // A half push-up: left the top clearly, came back up without reaching the bottom.
        var dipAngle = UpAngle - (0.4 * (UpAngle - DownAngle));
        if (_phase == PushUpPhase.Up && _smoothedAngle <= dipAngle)
        {
            _dippedFromUp = true;
        }

        var completed = false;
        var pushUpEvent = PushUpEvent.None;
        if (_phase == PushUpPhase.Up &&
            observed == PushUpPhase.Up &&
            _candidateFrames >= RequiredStableFrames &&
            _dippedFromUp)
        {
            _dippedFromUp = false;
            pushUpEvent = PushUpEvent.Declined;
        }

        if (observed != PushUpPhase.Unknown &&
            _candidateFrames >= RequiredStableFrames &&
            observed != _phase)
        {
            if (observed == PushUpPhase.Down && _phase == PushUpPhase.Up)
            {
                _wentDownFromUp = true;
            }
            else if (observed == PushUpPhase.Up && _phase == PushUpPhase.Down && _wentDownFromUp)
            {
                completed = true;
                _wentDownFromUp = false;
            }

            _phase = observed;
            _dippedFromUp = false;
            pushUpEvent = completed
                ? PushUpEvent.Counted
                : observed == PushUpPhase.Up ? PushUpEvent.ReachedUp : PushUpEvent.ReachedDown;
        }

        reason = observed switch
        {
            PushUpPhase.Up => PushUpTrace.Up,
            PushUpPhase.Down => PushUpTrace.Down,
            _ when _smoothedAngle >= UpAngle => PushUpTrace.ArmNotPointingDown,
            _ when _smoothedAngle <= DownAngle => PushUpTrace.WristsHigh,
            _ => PushUpTrace.Between
        };

        var status = pushUpEvent == PushUpEvent.Declined
            ? "Go lower: that one did not count."
            : _phase switch
            {
                PushUpPhase.Up => "Arms extended. Lower your chest.",
                PushUpPhase.Down => "Now push back up.",
                _ => "Start with your arms extended."
            };
        return new PushUpUpdate(completed, _phase, _smoothedAngle, status, pushUpEvent);
    }

    public void Reset()
    {
        _phase = PushUpPhase.Unknown;
        _wentDownFromUp = false;
        _dippedFromUp = false;
        _smoothedAngle = null;
        ResetCandidate();
    }

    private void ResetCandidate()
    {
        _candidate = PushUpPhase.Unknown;
        _candidateFrames = 0;
    }

    private bool TrySelectArm(
        Pose pose,
        out PoseKeypoint shoulder,
        out PoseKeypoint elbow,
        out PoseKeypoint wrist,
        out PoseKeypoint? hip)
    {
        var leftScore = MinScore(pose[BodyPart.LeftShoulder], pose[BodyPart.LeftElbow], pose[BodyPart.LeftWrist]);
        var rightScore = MinScore(pose[BodyPart.RightShoulder], pose[BodyPart.RightElbow], pose[BodyPart.RightWrist]);
        var useLeft = leftScore >= rightScore;
        var bestScore = Math.Max(leftScore, rightScore);

        shoulder = pose[useLeft ? BodyPart.LeftShoulder : BodyPart.RightShoulder];
        elbow = pose[useLeft ? BodyPart.LeftElbow : BodyPart.RightElbow];
        wrist = pose[useLeft ? BodyPart.LeftWrist : BodyPart.RightWrist];
        var hipPoint = pose[useLeft ? BodyPart.LeftHip : BodyPart.RightHip];
        hip = hipPoint.Score >= MinimumKeypointScore ? hipPoint : null;
        return bestScore >= MinimumKeypointScore;
    }

    private static bool IsUpright(PoseKeypoint shoulder, PoseKeypoint hip, double upperArm)
    {
        var dx = Math.Abs(hip.X - shoulder.X);
        var dy = hip.Y - shoulder.Y;
        // Hip well below the shoulder and the torso steeper than 60° from horizontal:
        // standing, sitting or leaning on a wall. Push-ups (also on the knees) are far flatter.
        return dy > 0.8 * upperArm && dy > 1.73 * dx;
    }

    /// <summary>
    /// The shoulder-to-wrist line is more than 30° below horizontal. Checked on real footage:
    /// rejects wall push-ups and the arms-out "hand release" position lying flat, keeps floor and knee push-ups.
    /// </summary>
    private static bool ArmPointsDown(PoseKeypoint shoulder, PoseKeypoint wrist, double minimumSine)
    {
        var dx = wrist.X - shoulder.X;
        var dy = wrist.Y - shoulder.Y;
        var length = Math.Sqrt((dx * dx) + (dy * dy));
        return length > 0 && dy >= minimumSine * length;
    }

    private static float MinScore(PoseKeypoint a, PoseKeypoint b, PoseKeypoint c) =>
        Math.Min(a.Score, Math.Min(b.Score, c.Score));

    private static double Distance(PoseKeypoint a, PoseKeypoint b) =>
        Math.Sqrt(Math.Pow(a.X - b.X, 2) + Math.Pow(a.Y - b.Y, 2));

    /// <summary>Interior angle at <paramref name="vertex"/>, in degrees (0–180).</summary>
    public static double Angle(PoseKeypoint first, PoseKeypoint vertex, PoseKeypoint second)
    {
        var ax = first.X - vertex.X;
        var ay = first.Y - vertex.Y;
        var bx = second.X - vertex.X;
        var by = second.Y - vertex.Y;
        var lengths = Math.Sqrt((ax * ax) + (ay * ay)) * Math.Sqrt((bx * bx) + (by * by));
        if (lengths < 1e-6)
        {
            return 0;
        }

        var cosine = Math.Clamp(((ax * bx) + (ay * by)) / lengths, -1, 1);
        return Math.Acos(cosine) * 180 / Math.PI;
    }
}
