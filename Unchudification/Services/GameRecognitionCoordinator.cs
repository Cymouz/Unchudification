using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using Unchudification.Models;

namespace Unchudification.Services;

public sealed class GameRecognitionCoordinator
{
    private readonly IScreenCaptureService _screenCapture;
    private readonly Dictionary<string, IGameRecognitionStrategy> _strategies;
    private readonly Dictionary<int, DateTimeOffset> _lastCaptureByProcess = new();
    private readonly HashSet<int> _awaitingConfirmation = new();

    /// <summary>
    /// Gap before the screenshot that confirms a match. Short, so a death counts within a
    /// fraction of a second of being seen; it costs one extra capture only when something matched.
    /// </summary>
    public static readonly TimeSpan ConfirmationDelay = TimeSpan.FromMilliseconds(300);
    private readonly Dictionary<(int ProcessId, string EventId), EventConfirmationState> _confirmationStates = new();

    public GameRecognitionCoordinator(
        IScreenCaptureService screenCapture,
        IEnumerable<IGameRecognitionStrategy> strategies)
    {
        _screenCapture = screenCapture ?? throw new ArgumentNullException(nameof(screenCapture));
        ArgumentNullException.ThrowIfNull(strategies);

        _strategies = strategies.ToDictionary(
            strategy => strategy.StrategyId,
            StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>
    /// When true (default), rules run cheapest first and stop once the event's outcome is
    /// decided (any-rule mode: first pass; all-rules mode: first failure). Diagnostics
    /// turn this off to see every rule's score.
    /// </summary>
    public bool ShortCircuitRules { get; init; } = true;

    public RecognitionRunResult EvaluateWindow(
        GameProfile profile,
        int processId,
        IntPtr windowHandle,
        DateTimeOffset timestamp,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(profile);
        cancellationToken.ThrowIfCancellationRequested();

        var recognition = profile.Recognition;
        if (recognition is null)
        {
            return Skipped("No recognition profile is configured.");
        }

        RecognitionProfileValidator.Validate(recognition);
        if (!profile.IsEnabled)
        {
            return Skipped("The game profile is disabled.");
        }

        if (recognition.Capture.ForegroundWindowOnly &&
            GetForegroundWindow() != windowHandle)
        {
            return Skipped("The game window is not in the foreground.");
        }

        if (_lastCaptureByProcess.TryGetValue(processId, out var previousCapture) &&
            timestamp - previousCapture < RequiredGap(processId, recognition.Capture.MinimumIntervalMilliseconds))
        {
            return Skipped("The capture interval has not elapsed.");
        }

        var captureStart = Stopwatch.GetTimestamp();
        var frame = _screenCapture.CaptureWindow(windowHandle);
        var captureDuration = Stopwatch.GetElapsedTime(captureStart);
        _lastCaptureByProcess[processId] = timestamp;

        var result = EvaluateCapturedFrame(
            profile,
            processId,
            frame,
            timestamp,
            cancellationToken,
            captureDuration);
        if (result.AwaitsConfirmation)
        {
            _awaitingConfirmation.Add(processId);
        }
        else
        {
            _awaitingConfirmation.Remove(processId);
        }

        return result;
    }

    /// <summary>
    /// Time that must pass since the last screenshot. The background timer ticks at exactly the
    /// interval, but its ticks can arrive a few milliseconds early; without some slack every
    /// early tick was skipped and the real interval became nearly double the setting.
    /// </summary>
    private TimeSpan RequiredGap(int processId, int intervalMilliseconds)
    {
        var interval = TimeSpan.FromMilliseconds(intervalMilliseconds);
        if (_awaitingConfirmation.Contains(processId))
        {
            return interval < ConfirmationDelay ? interval : ConfirmationDelay;
        }

        var slack = TimeSpan.FromMilliseconds(Math.Min(intervalMilliseconds / 4.0, 250));
        return interval - slack;
    }

    public RecognitionRunResult EvaluateFrame(
        GameProfile profile,
        int processId,
        CapturedFrame frame,
        DateTimeOffset timestamp,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentNullException.ThrowIfNull(frame);
        cancellationToken.ThrowIfCancellationRequested();

        if (profile.Recognition is null)
        {
            return Skipped("No recognition profile is configured.");
        }

        RecognitionProfileValidator.Validate(profile.Recognition);
        if (!profile.IsEnabled)
        {
            return Skipped("The game profile is disabled.");
        }

        return EvaluateCapturedFrame(
            profile,
            processId,
            frame,
            timestamp,
            cancellationToken,
            TimeSpan.Zero);
    }

    public void ForgetProcess(int processId)
    {
        _lastCaptureByProcess.Remove(processId);
        _awaitingConfirmation.Remove(processId);
        foreach (var key in _confirmationStates.Keys
                     .Where(key => key.ProcessId == processId)
                     .ToArray())
        {
            _confirmationStates.Remove(key);
        }
    }

    private RecognitionRunResult EvaluateCapturedFrame(
        GameProfile profile,
        int processId,
        CapturedFrame frame,
        DateTimeOffset timestamp,
        CancellationToken cancellationToken,
        TimeSpan captureDuration)
    {
        var processingStart = Stopwatch.GetTimestamp();
        var recognition = profile.Recognition!;
        var displayMode = RecognitionProfileValidator.SelectDisplayMode(
            recognition,
            frame.Width,
            frame.Height);

        if (displayMode is null)
        {
            return new RecognitionRunResult(
                Captured: true,
                IsSupported: false,
                Status: $"No recognition display mode supports {frame.Width}x{frame.Height}.",
                Frame: frame,
                CaptureDuration: captureDuration,
                ProcessingDuration: Stopwatch.GetElapsedTime(processingStart),
                Rules: Array.Empty<RecognitionRuleResult>(),
                Events: Array.Empty<GameRecognitionResult>());
        }

        var ruleResults = new List<RecognitionRuleResult>();
        var eventResults = new List<GameRecognitionResult>();

        foreach (var recognitionEvent in recognition.Events.Where(item => item.Enabled))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var observations = new List<RecognitionObservation>(recognitionEvent.Rules.Count);
            var orderedRules = recognitionEvent.Rules
                .Select(rule => _strategies.TryGetValue(rule.Strategy, out var found)
                    ? (Rule: rule, Strategy: found)
                    : throw new InvalidDataException(
                        $"Recognition strategy '{rule.Strategy}' is not registered."))
                .OrderBy(pair => pair.Strategy.Cost)
                .ToArray();
            var decided = false;

            foreach (var (rule, strategy) in orderedRules)
            {
                if (decided)
                {
                    ruleResults.Add(new RecognitionRuleResult(
                        recognitionEvent.Id,
                        recognitionEvent.Name,
                        strategy.StrategyId,
                        rule.RegionId,
                        displayMode.Regions.TryGetValue(rule.RegionId, out var skippedRegion)
                            ? skippedRegion.ToPixelRegion(frame.Width, frame.Height)
                            : default,
                        false,
                        0,
                        "Skipped: a cheaper rule already decided this event.",
                        TimeSpan.Zero));
                    continue;
                }

                if (!displayMode.Regions.TryGetValue(rule.RegionId, out var region))
                {
                    throw new InvalidDataException(
                        $"Recognition region '{rule.RegionId}' is missing from the selected display mode.");
                }

                var ruleStart = Stopwatch.GetTimestamp();
                var observation = strategy.Evaluate(
                    profile,
                    rule,
                    region,
                    frame,
                    cancellationToken);

                if (!double.IsFinite(observation.Confidence) ||
                    observation.Confidence is < 0 or > 1)
                {
                    throw new InvalidDataException(
                        $"Recognition strategy '{strategy.StrategyId}' returned an invalid confidence score.");
                }

                observations.Add(observation);
                decided = ShortCircuitRules &&
                          (recognitionEvent.RequireAllRules ? !observation.IsPositive : observation.IsPositive);
                ruleResults.Add(new RecognitionRuleResult(
                    recognitionEvent.Id,
                    recognitionEvent.Name,
                    strategy.StrategyId,
                    rule.RegionId,
                    region.ToPixelRegion(frame.Width, frame.Height),
                    observation.IsPositive,
                    observation.Confidence,
                    observation.Details,
                    Stopwatch.GetElapsedTime(ruleStart)));
            }

            var isPositive = recognitionEvent.RequireAllRules
                ? observations.All(observation => observation.IsPositive)
                : observations.Any(observation => observation.IsPositive);
            var confidence = recognitionEvent.RequireAllRules
                ? observations.Min(observation => observation.Confidence)
                : observations.Max(observation => observation.Confidence);

            var isConfirmed = ConfirmEvent(
                processId,
                recognitionEvent,
                isPositive,
                confidence,
                timestamp,
                out var eventDetected,
                out var confirmedConfidence,
                out var cooldownRemaining);

            eventResults.Add(new GameRecognitionResult(
                recognitionEvent.Id,
                recognitionEvent.Name,
                isPositive,
                isConfirmed,
                eventDetected,
                confirmedConfidence,
                cooldownRemaining));
        }

        return new RecognitionRunResult(
            Captured: true,
            IsSupported: true,
            Status: null,
            Frame: frame,
            CaptureDuration: captureDuration,
            ProcessingDuration: Stopwatch.GetElapsedTime(processingStart),
            Rules: ruleResults,
            Events: eventResults);
    }

    private bool ConfirmEvent(
        int processId,
        RecognitionEventProfile recognitionEvent,
        bool isPositive,
        double confidence,
        DateTimeOffset timestamp,
        out bool eventDetected,
        out double confirmedConfidence,
        out TimeSpan cooldownRemaining)
    {
        var key = (processId, recognitionEvent.Id);
        if (!_confirmationStates.TryGetValue(key, out var state))
        {
            state = new EventConfirmationState();
            _confirmationStates.Add(key, state);
        }

        state.Samples.Enqueue(new ConfirmationSample(timestamp, isPositive, confidence));
        var oldestAllowed = timestamp.AddMilliseconds(
            -recognitionEvent.Confirmation.SampleWindowMilliseconds);
        while (state.Samples.Count > 0 && state.Samples.Peek().Timestamp < oldestAllowed)
        {
            state.Samples.Dequeue();
        }

        var positiveSamples = state.Samples.Where(sample => sample.IsPositive).ToArray();
        var isConfirmed =
            positiveSamples.Length >= recognitionEvent.Confirmation.MinimumPositiveSamples;
        confirmedConfidence = positiveSamples.Length == 0
            ? confidence
            : positiveSamples.Average(sample => sample.Confidence);

        var cooldownDuration = TimeSpan.FromMilliseconds(
            recognitionEvent.Confirmation.CooldownMilliseconds);
        cooldownRemaining = state.LastEventAt is null
            ? TimeSpan.Zero
            : Max(TimeSpan.Zero, state.LastEventAt.Value + cooldownDuration - timestamp);

        eventDetected = isConfirmed &&
                        !state.IsConfirmed &&
                        cooldownRemaining == TimeSpan.Zero;

        if (eventDetected)
        {
            state.LastEventAt = timestamp;
        }

        state.IsConfirmed = isConfirmed;
        return isConfirmed;
    }

    private static RecognitionRunResult Skipped(string status)
    {
        return new RecognitionRunResult(
            Captured: false,
            IsSupported: true,
            Status: status,
            Frame: null,
            CaptureDuration: TimeSpan.Zero,
            ProcessingDuration: TimeSpan.Zero,
            Rules: Array.Empty<RecognitionRuleResult>(),
            Events: Array.Empty<GameRecognitionResult>());
    }

    private static TimeSpan Max(TimeSpan left, TimeSpan right) =>
        left >= right ? left : right;

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr GetForegroundWindow();

    private sealed class EventConfirmationState
    {
        public Queue<ConfirmationSample> Samples { get; } = new();
        public DateTimeOffset? LastEventAt { get; set; }
        public bool IsConfirmed { get; set; }
    }

    private sealed record ConfirmationSample(
        DateTimeOffset Timestamp,
        bool IsPositive,
        double Confidence);
}
