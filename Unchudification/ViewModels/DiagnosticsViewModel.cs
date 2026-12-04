using System;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Unchudification.Models;
using Unchudification.Services;

namespace Unchudification.ViewModels;

public sealed class DiagnosticsViewModel : ViewModelBase
{
    private readonly IGameWindowLocator _windowLocator;
    private readonly GameRecognitionCoordinator _recognitionCoordinator;
    private GameProfile? _selectedProfile;
    private BitmapSource? _capturedImage;
    private int _frameWidth;
    private int _frameHeight;
    private string _status = "Select a configured game and click Capture and test.";
    private string _timing = string.Empty;

    public DiagnosticsViewModel(
        ObservableCollection<GameProfile> profiles,
        IGameWindowLocator windowLocator,
        GameRecognitionCoordinator recognitionCoordinator)
    {
        Profiles = profiles;
        _windowLocator = windowLocator;
        _recognitionCoordinator = recognitionCoordinator;
        CaptureAndTestCommand = new RelayCommand(CaptureAndTest, CanCaptureAndTest);

        Profiles.CollectionChanged += HandleProfilesChanged;
        foreach (var profile in Profiles)
        {
            profile.PropertyChanged += HandleProfilePropertyChanged;
        }

        if (Profiles.Count > 0)
        {
            SelectedProfile = Profiles[0];
        }
    }

    public ObservableCollection<GameProfile> Profiles { get; }
    public ObservableCollection<RecognitionRuleDiagnosticViewModel> RuleResults { get; } = new();
    public ObservableCollection<RecognitionEventDiagnosticViewModel> EventResults { get; } = new();
    public ObservableCollection<RecognitionRegionViewModel> Regions { get; } = new();

    public RelayCommand CaptureAndTestCommand { get; }

    public GameProfile? SelectedProfile
    {
        get => _selectedProfile;
        set
        {
            SetProperty(ref _selectedProfile, value);
            CaptureAndTestCommand.RaiseCanExecuteChanged();
        }
    }

    public BitmapSource? CapturedImage
    {
        get => _capturedImage;
        private set => SetProperty(ref _capturedImage, value);
    }

    public int FrameWidth
    {
        get => _frameWidth;
        private set => SetProperty(ref _frameWidth, value);
    }

    public int FrameHeight
    {
        get => _frameHeight;
        private set => SetProperty(ref _frameHeight, value);
    }

    public string Status
    {
        get => _status;
        private set => SetProperty(ref _status, value);
    }

    public string Timing
    {
        get => _timing;
        private set => SetProperty(ref _timing, value);
    }

    private bool CanCaptureAndTest() =>
        SelectedProfile is { IsEnabled: true };

    private void CaptureAndTest()
    {
        ClearResults();

        try
        {
            if (SelectedProfile is null)
            {
                Status = "Select a game profile.";
                return;
            }

            if (SelectedProfile.Recognition is null)
            {
                Status = "This game has no recognition profile.";
                Timing = string.Empty;
                return;
            }

            var lookup = _windowLocator.FindWindow(SelectedProfile);
            if (!lookup.Found || lookup.ProcessId is null)
            {
                Status = lookup.Status;
                Timing = string.Empty;
                return;
            }

            var startedAt = DateTimeOffset.UtcNow;
            var stopwatch = Stopwatch.StartNew();
            var result = _recognitionCoordinator.EvaluateWindow(
                SelectedProfile,
                lookup.ProcessId.Value,
                lookup.WindowHandle,
                startedAt);
            stopwatch.Stop();

            if (result.Frame is not null)
            {
                DisplayFrame(result.Frame, result.Rules);
            }

            foreach (var rule in result.Rules)
            {
                RuleResults.Add(new RecognitionRuleDiagnosticViewModel(rule));
            }

            foreach (var eventResult in result.Events)
            {
                EventResults.Add(new RecognitionEventDiagnosticViewModel(eventResult));
            }

            Status = result.Status ??
                     $"{lookup.Status} {result.Events.Count} event(s) evaluated.";
            Timing = result.Captured
                ? $"Capture {result.CaptureDuration.TotalMilliseconds:F1} ms  |  " +
                  $"Recognition {result.ProcessingDuration.TotalMilliseconds:F1} ms  |  " +
                  $"Total {stopwatch.Elapsed.TotalMilliseconds:F1} ms"
                : result.Status ?? "No capture performed.";
        }
        catch (Exception exception) when (
            exception is IOException or
            InvalidOperationException or
            ArgumentException or
            UnauthorizedAccessException or
            NotSupportedException or
            Win32Exception or
            ExternalException)
        {
            Status = $"Diagnostic failed: {exception.Message}";
            Timing = "Capture or processing did not complete.";
        }
    }

    private void HandleProfilesChanged(object? sender, NotifyCollectionChangedEventArgs eventArgs)
    {
        if (eventArgs.OldItems is not null)
        {
            foreach (GameProfile profile in eventArgs.OldItems)
            {
                profile.PropertyChanged -= HandleProfilePropertyChanged;
            }
        }

        if (eventArgs.NewItems is not null)
        {
            foreach (GameProfile profile in eventArgs.NewItems)
            {
                profile.PropertyChanged += HandleProfilePropertyChanged;
            }
        }

        CaptureAndTestCommand.RaiseCanExecuteChanged();
        if (SelectedProfile is not null && !Profiles.Contains(SelectedProfile))
        {
            SelectedProfile = Profiles.FirstOrDefault();
        }
    }

    private void HandleProfilePropertyChanged(object? sender, PropertyChangedEventArgs eventArgs)
    {
        if (eventArgs.PropertyName == nameof(GameProfile.IsEnabled))
        {
            CaptureAndTestCommand.RaiseCanExecuteChanged();
        }
    }

    private void DisplayFrame(
        CapturedFrame frame,
        System.Collections.Generic.IReadOnlyList<RecognitionRuleResult> rules)
    {
        var bitmap = BitmapSource.Create(
            frame.Width,
            frame.Height,
            96,
            96,
            PixelFormats.Bgra32,
            null,
            frame.BgraPixels.ToArray(),
            checked(frame.Width * 4));
        bitmap.Freeze();
        CapturedImage = bitmap;
        FrameWidth = frame.Width;
        FrameHeight = frame.Height;

        foreach (var rule in rules)
        {
            Regions.Add(new RecognitionRegionViewModel(rule));
        }
    }

    private void ClearResults()
    {
        RuleResults.Clear();
        EventResults.Clear();
        Regions.Clear();
        CapturedImage = null;
        FrameWidth = 0;
        FrameHeight = 0;
        Timing = "Capture in progress...";
    }
}
