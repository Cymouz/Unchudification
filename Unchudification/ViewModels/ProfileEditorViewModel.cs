using System;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Runtime.InteropServices;
using System.ComponentModel;
using System.Collections.Specialized;
using System.Diagnostics;
using System.Threading.Tasks;
using Unchudification.Models;
using Unchudification.Services;

namespace Unchudification.ViewModels;

public sealed class ProfileEditorViewModel : ViewModelBase
{
    private const int MinimumRegionPixels = 8;

    private readonly IGameProfileStore _profileStore;
    private readonly IGameWindowLocator _windowLocator;
    private readonly IScreenCaptureService _screenCapture;
    private readonly GameRecognitionCoordinator _recognitionCoordinator;
    private readonly ProfileSampleStore? _sampleStore;
    private readonly RecognitionProfileGenerator _profileGenerator = new();
    private readonly OcrTextRecognitionStrategy _ocrReader = new();
    private GameProfile? _selectedProfile;
    private RecognitionDisplayMode? _selectedDisplayMode;
    private RecognitionEventEditorItem? _selectedEvent;
    private RecognitionRuleEditorItem? _selectedRule;
    private CapturedFrame? _capturedFrame;
    private CapturedFrame? _eventSampleFrame;
    private CapturedFrame? _normalSampleFrame;
    private BitmapSource? _capturedImage;
    private int _capturedProcessId;
    private int _normalSampleProcessId;
    private GameProfile? _capturedProfile;
    private bool _isTestCurrent;
    private bool _hasUnsavedChanges;
    private bool _isCreatingProfile;
    private string _status = "Select a game and capture the screen showing the event.";
    private string _timing = string.Empty;
    private string? _selectedEventName;
    private bool _selectedEventEnabled;
    private bool _requireAllRules;
    private int _captureIntervalMilliseconds = RecognitionCaptureOptions.DefaultIntervalMilliseconds;
    private bool _foregroundWindowOnly = true;
    private double _minimumAspectRatio = 1;
    private double _maximumAspectRatio = 3;
    private int _minimumFrameWidth = 320;
    private int _minimumFrameHeight = 240;
    private int _minimumPositiveSamples = 2;
    private int _sampleWindowMilliseconds = 4000;
    private int _cooldownMilliseconds = 15000;
    private double _hueMinimum;
    private double _hueMaximum = 360;
    private double _saturationMinimum;
    private double _valueMinimum;
    private double _minimumCoverage = 0.5;
    private double _minimumSimilarity = 0.8;
    private string _phrasesText = string.Empty;
    private string _newRuleKind = RuleKindColor;
    private NormalizedRegion? _pendingRegion;
    private string _ruleName = "Color region";
    private string _overallResult = string.Empty;
    private bool _updatingSelection;
    private bool _redrawSelectedArea;
    private string? _savedRecognitionJson;

    public ProfileEditorViewModel(
        ObservableCollection<GameProfile> profiles,
        IGameProfileStore profileStore,
        IGameWindowLocator windowLocator,
        IScreenCaptureService screenCapture,
        GameRecognitionCoordinator recognitionCoordinator,
        ProfileSampleStore? sampleStore = null)
    {
        Profiles = profiles;
        _sampleStore = sampleStore;
        _profileStore = profileStore;
        _windowLocator = windowLocator;
        _screenCapture = screenCapture;
        _recognitionCoordinator = recognitionCoordinator;

        Events.CollectionChanged += HandleEventsChanged;
        Rules.CollectionChanged += HandleRulesChanged;

        CaptureFrameCommand = new RelayCommand(CaptureFrame, CanCapture);
        CaptureNormalScreenCommand = new RelayCommand(CaptureNormalScreen, CanCaptureNormalScreen);
        CreateRecognitionProfileCommand = new RelayCommand(CreateRecognitionProfile, CanCreateProfile);
        DeleteEventSampleCommand = new RelayCommand(DeleteEventSample, () => !_isCreatingProfile && HasEventSample);
        DeleteNormalSampleCommand = new RelayCommand(DeleteNormalSample, () => !_isCreatingProfile && HasNormalSample);
        AddEventCommand = new RelayCommand(
            AddEvent,
            () => SelectedProfile is { IsEnabled: true } &&
                  (SelectedProfile.Recognition?.Events.Count ?? 0) < 32);
        RemoveEventCommand = new RelayCommand(RemoveEvent, () => SelectedEvent is not null);
        AddRuleCommand = new RelayCommand(AddRule, CanAddRule);
        PrepareNewRegionCommand = new RelayCommand(PrepareNewRegion, () => SelectedEvent is not null && IsFrameCaptured);
        RedrawAreaCommand = new RelayCommand(RedrawArea, () => SelectedRule is not null && IsFrameCaptured);
        RemoveRuleCommand = new RelayCommand(RemoveRule, () => SelectedRule is not null);
        TestProfileCommand = new RelayCommand(TestProfile, CanTestProfile);
        SaveProfileCommand = new RelayCommand(
            () => TrySaveProfile(),
            () => SelectedProfile?.Recognition is not null && HasUnsavedChanges);
        DeleteRecognitionProfileCommand = new RelayCommand(
            DeleteRecognitionProfile,
            () => !_isCreatingProfile && SelectedProfile?.Recognition is not null);
        AddDisplayModeCommand = new RelayCommand(
            AddDisplayMode,
            () => SelectedProfile is not null &&
                  (SelectedProfile.Recognition?.DisplayModes.Count ?? 0) < 16);
        RemoveDisplayModeCommand = new RelayCommand(
            RemoveDisplayMode,
            () => SelectedProfile?.Recognition?.DisplayModes.Count > 1);
        SelectExistingRuleCommand = new RelayCommand(SelectExistingRule);
        Profiles.CollectionChanged += HandleProfilesChanged;

        foreach (var profile in Profiles)
        {
            profile.PropertyChanged += HandleProfileChanged;
        }

        if (Profiles.Count > 0)
        {
            SelectedProfile = Profiles[0];
        }
    }

    public const string RuleKindColor = "Color";
    public const string RuleKindImage = "Image match";
    public const string RuleKindText = "Text";

    public ObservableCollection<GameProfile> Profiles { get; }
    public string[] RuleKinds { get; } = { RuleKindColor, RuleKindImage, RuleKindText };
    public ObservableCollection<RecognitionEventEditorItem> Events { get; } = new();
    public ObservableCollection<RecognitionRuleEditorItem> Rules { get; } = new();
    public ObservableCollection<RecognitionDisplayMode> DisplayModes { get; } = new();
    public ObservableCollection<RecognitionRegionEditorItem> RegionOverlays { get; } = new();
    public ObservableCollection<RecognitionRuleDiagnosticViewModel> RuleResults { get; } = new();
    public ObservableCollection<RecognitionEventDiagnosticViewModel> EventResults { get; } = new();

    public RelayCommand CaptureFrameCommand { get; }
    public RelayCommand CaptureNormalScreenCommand { get; }
    public RelayCommand CreateRecognitionProfileCommand { get; }
    public RelayCommand DeleteEventSampleCommand { get; }
    public RelayCommand DeleteNormalSampleCommand { get; }
    public RelayCommand AddEventCommand { get; }
    public RelayCommand RemoveEventCommand { get; }
    public RelayCommand AddRuleCommand { get; }
    public RelayCommand PrepareNewRegionCommand { get; }
    public RelayCommand RedrawAreaCommand { get; }
    public RelayCommand RemoveRuleCommand { get; }
    public RelayCommand TestProfileCommand { get; }
    public RelayCommand SaveProfileCommand { get; }
    public RelayCommand DeleteRecognitionProfileCommand { get; }
    public RelayCommand AddDisplayModeCommand { get; }
    public RelayCommand RemoveDisplayModeCommand { get; }
    public RelayCommand SelectExistingRuleCommand { get; }

    /// <summary>
    /// Asked when leaving a game with unsaved edits; gets the game's name and returns true to
    /// save them. Without it (or when it returns false) the edits are discarded.
    /// </summary>
    public Func<string, bool>? ConfirmSaveBeforeSwitch { get; set; }

    public GameProfile? SelectedProfile
    {
        get => _selectedProfile;
        set
        {
            if (ReferenceEquals(_selectedProfile, value))
            {
                return;
            }

            var leaveNote = LeaveProfile(_selectedProfile);
            _selectedProfile = value;
            RaisePropertyChanged();

            _capturedFrame = null;
            _eventSampleFrame = null;
            _normalSampleFrame = null;
            _capturedProfile = null;
            CapturedImage = null;
            FrameWidth = 0;
            FrameHeight = 0;
            RaisePropertyChanged(nameof(FrameWidth));
            RaisePropertyChanged(nameof(FrameHeight));
            RaisePropertyChanged(nameof(IsFrameCaptured));
            RaisePropertyChanged(nameof(IsFrameOutdated));
            RaisePropertyChanged(nameof(HasEventSample));
            RaisePropertyChanged(nameof(HasNormalSample));
            _pendingRegion = null;
            Events.Clear();
            Rules.Clear();
            DisplayModes.Clear();
            RegionOverlays.Clear();
            RuleResults.Clear();
            EventResults.Clear();
            _selectedEvent = null;
            _selectedRule = null;
            _selectedDisplayMode = null;
            _hasUnsavedChanges = false;
            _redrawSelectedArea = false;
            _savedRecognitionJson = Snapshot(value?.Recognition);
            _isTestCurrent = false;
            OverallResult = string.Empty;
            Timing = string.Empty;
            RaisePropertyChanged(nameof(HasUnsavedChanges));
            RaisePropertyChanged(nameof(IsTestCurrent));
            RaisePropertyChanged(nameof(HasRecognitionProfile));

            // Show the death screen the profile was made from, so each area can be seen in place.
            var savedSample = value?.Recognition is not null ? _sampleStore?.TryLoad(value) : null;
            if (savedSample is not null)
            {
                _capturedProfile = value;
                _capturedProcessId = 0;
                SetImage(savedSample);
            }

            if (value is not null)
            {
                LoadProfileSettings(value.Recognition);
                foreach (var mode in value.Recognition?.DisplayModes ?? Enumerable.Empty<RecognitionDisplayMode>())
                {
                    DisplayModes.Add(mode);
                }

                SelectedDisplayMode = DisplayModes.FirstOrDefault();
                if (value.Recognition is not null)
                {
                    foreach (var recognitionEvent in value.Recognition.Events)
                    {
                        Events.Add(new RecognitionEventEditorItem(recognitionEvent));
                    }

                    SelectedEvent = Events.FirstOrDefault();
                }
            }

            Status = value is null
                ? "No configured games."
                : value.Recognition is null
                    ? "Capture a death screen and a normal gameplay screen, in either order."
                    : savedSample is not null
                        ? "Showing the death screen this profile was made from. Select an area to see what it checks."
                        : "This game already has a profile. Edit it below; automatic setup will not replace it.";
            if (leaveNote is not null)
            {
                Status = $"{leaveNote} {Status}";
            }

            RefreshCommands();
        }
    }

    public RecognitionDisplayMode? SelectedDisplayMode
    {
        get => _selectedDisplayMode;
        set
        {
            if (!SetValue(ref _selectedDisplayMode, value))
            {
                return;
            }

            LoadModeSettings(value);
            RefreshRegionOverlays();
        }
    }

    public RecognitionEventEditorItem? SelectedEvent
    {
        get => _selectedEvent;
        set
        {
            if (!SetValue(ref _selectedEvent, value))
            {
                return;
            }

            _selectedRule = null;
            Rules.Clear();
            _selectedEventName = value?.Model.Name;
            _selectedEventEnabled = value?.Model.Enabled ?? false;
            _requireAllRules = value?.Model.RequireAllRules ?? false;
            _minimumPositiveSamples = value?.Model.Confirmation.MinimumPositiveSamples ?? 2;
            _sampleWindowMilliseconds = value?.Model.Confirmation.SampleWindowMilliseconds ?? 4000;
            _cooldownMilliseconds = value?.Model.Confirmation.CooldownMilliseconds ?? 15000;

            if (value is not null)
            {
                foreach (var rule in value.Model.Rules)
                {
                    Rules.Add(new RecognitionRuleEditorItem(rule));
                }
            }

            RaisePropertyChanged(nameof(SelectedEventName));
            RaisePropertyChanged(nameof(SelectedEventEnabled));
            RaisePropertyChanged(nameof(RequireAllRules));
            RaisePropertyChanged(nameof(MinimumPositiveSamples));
            RaisePropertyChanged(nameof(SampleWindowMilliseconds));
            RaisePropertyChanged(nameof(CooldownMilliseconds));
            SelectedRule = Rules.FirstOrDefault();
            RefreshCommands();
        }
    }

    public RecognitionRuleEditorItem? SelectedRule
    {
        get => _selectedRule;
        set
        {
            if (!SetValue(ref _selectedRule, value))
            {
                return;
            }

            _redrawSelectedArea = false;
            _ruleName = value?.Model.RegionId ?? "Color region";
            _hueMinimum = value?.Model.HueMinimum ?? 0;
            _hueMaximum = value?.Model.HueMaximum ?? 360;
            _saturationMinimum = value?.Model.SaturationMinimum ?? 0;
            _valueMinimum = value?.Model.ValueMinimum ?? 0;
            _minimumCoverage = value?.Model.MinimumCoverage ?? 0.5;
            _minimumSimilarity = value?.Model.MinimumSimilarity ?? 0.8;
            _phrasesText = string.Join(Environment.NewLine, value?.Model.Phrases ?? new());
            RaisePropertyChanged(nameof(MinimumSimilarity));
            RaisePropertyChanged(nameof(PhrasesText));
            RaisePropertyChanged(nameof(IsColorRule));
            RaisePropertyChanged(nameof(IsImageRule));
            RaisePropertyChanged(nameof(IsTextRule));
            RaisePropertyChanged(nameof(SelectedRuleDescription));
            RaisePropertyChanged(nameof(RuleName));
            RaisePropertyChanged(nameof(HueMinimum));
            RaisePropertyChanged(nameof(HueMaximum));
            RaisePropertyChanged(nameof(SaturationMinimum));
            RaisePropertyChanged(nameof(ValueMinimum));
            RaisePropertyChanged(nameof(MinimumCoverage));
            RefreshRegionOverlays();
            RefreshCommands();
        }
    }

    public string? SelectedEventName
    {
        get => _selectedEventName;
        set
        {
            if (SetValue(ref _selectedEventName, value) && SelectedEvent is not null)
            {
                SelectedEvent.Model.Name = value ?? string.Empty;
                SelectedEvent.RefreshName();
                MarkChanged("Recognition settings changed. Test again to check it.");
            }
        }
    }

    public bool SelectedEventEnabled
    {
        get => _selectedEventEnabled;
        set
        {
            if (SetValue(ref _selectedEventEnabled, value) && SelectedEvent is not null)
            {
                SelectedEvent.Model.Enabled = value;
                MarkChanged("Recognition settings changed. Test again to check it.");
            }
        }
    }

    public bool RequireAllRules
    {
        get => _requireAllRules;
        set
        {
            if (SetValue(ref _requireAllRules, value) && SelectedEvent is not null)
            {
                SelectedEvent.Model.RequireAllRules = value;
                MarkChanged("Recognition settings changed. Test again to check it.");
            }
        }
    }

    public int CaptureIntervalMilliseconds
    {
        get => _captureIntervalMilliseconds;
        set
        {
            if (SetValue(ref _captureIntervalMilliseconds, value) &&
                SelectedProfile?.Recognition is { } recognition)
            {
                recognition.Capture.MinimumIntervalMilliseconds = value;
                MarkChanged("Capture settings changed. Test results are stale.");
            }
        }
    }

    public bool ForegroundWindowOnly
    {
        get => _foregroundWindowOnly;
        set
        {
            if (SetValue(ref _foregroundWindowOnly, value) &&
                SelectedProfile?.Recognition is { } recognition)
            {
                recognition.Capture.ForegroundWindowOnly = value;
                MarkChanged("Capture settings changed. Test results are stale.");
            }
        }
    }

    public double MinimumAspectRatio
    {
        get => _minimumAspectRatio;
        set
        {
            if (SetValue(ref _minimumAspectRatio, value))
            {
                UpdateSelectedMode(mode => mode.MinimumAspectRatio = value);
            }
        }
    }

    public double MaximumAspectRatio
    {
        get => _maximumAspectRatio;
        set
        {
            if (SetValue(ref _maximumAspectRatio, value))
            {
                UpdateSelectedMode(mode => mode.MaximumAspectRatio = value);
            }
        }
    }

    public int MinimumFrameWidth
    {
        get => _minimumFrameWidth;
        set
        {
            if (SetValue(ref _minimumFrameWidth, value))
            {
                UpdateSelectedMode(mode => mode.MinimumWidth = value);
            }
        }
    }

    public int MinimumFrameHeight
    {
        get => _minimumFrameHeight;
        set
        {
            if (SetValue(ref _minimumFrameHeight, value))
            {
                UpdateSelectedMode(mode => mode.MinimumHeight = value);
            }
        }
    }

    public int MinimumPositiveSamples
    {
        get => _minimumPositiveSamples;
        set
        {
            if (SetValue(ref _minimumPositiveSamples, value) && SelectedEvent is not null)
            {
                SelectedEvent.Model.Confirmation.MinimumPositiveSamples = value;
                MarkChanged("Confirmation settings changed. Test results are stale.");
            }
        }
    }

    public int SampleWindowMilliseconds
    {
        get => _sampleWindowMilliseconds;
        set
        {
            if (SetValue(ref _sampleWindowMilliseconds, value) && SelectedEvent is not null)
            {
                SelectedEvent.Model.Confirmation.SampleWindowMilliseconds = value;
                MarkChanged("Confirmation settings changed. Test results are stale.");
            }
        }
    }

    public int CooldownMilliseconds
    {
        get => _cooldownMilliseconds;
        set
        {
            if (SetValue(ref _cooldownMilliseconds, value) && SelectedEvent is not null)
            {
                SelectedEvent.Model.Confirmation.CooldownMilliseconds = value;
                MarkChanged("Confirmation settings changed. Test results are stale.");
            }
        }
    }

    public string RuleName
    {
        get => _ruleName;
        set
        {
            if (SetValue(ref _ruleName, value) && SelectedRule is not null)
            {
                var previousId = SelectedRule.Model.RegionId;
                var region = SelectedDisplayMode?.Regions.GetValueOrDefault(previousId);
                var normalizedName = NormalizeRegionId(value);
                if (!string.IsNullOrWhiteSpace(normalizedName) &&
                    !string.Equals(previousId, normalizedName, StringComparison.OrdinalIgnoreCase))
                {
                    if (SelectedDisplayMode?.Regions.ContainsKey(normalizedName) == true)
                    {
                        _ruleName = previousId;
                        RaisePropertyChanged(nameof(RuleName));
                        Status = $"A region named '{normalizedName}' already exists.";
                        MarkChanged("Area renamed. Save edits to keep this change.");
                        return;
                    }

                    RenameRegion(previousId, normalizedName, region);
                    SelectedRule.Model.RegionId = normalizedName;
                    SelectedRule.RefreshName();
                    RefreshRegionOverlays();
                }

                MarkChanged("Area renamed. Save edits to keep this change.");
            }
        }
    }

    public double HueMinimum
    {
        get => _hueMinimum;
        set => UpdateSelectedRule(ref _hueMinimum, value, rule => rule.HueMinimum = value, nameof(HueMinimum));
    }

    public double HueMaximum
    {
        get => _hueMaximum;
        set => UpdateSelectedRule(ref _hueMaximum, value, rule => rule.HueMaximum = value, nameof(HueMaximum));
    }

    public double SaturationMinimum
    {
        get => _saturationMinimum;
        set => UpdateSelectedRule(ref _saturationMinimum, value, rule => rule.SaturationMinimum = value, nameof(SaturationMinimum));
    }

    public double ValueMinimum
    {
        get => _valueMinimum;
        set => UpdateSelectedRule(ref _valueMinimum, value, rule => rule.ValueMinimum = value, nameof(ValueMinimum));
    }

    public double MinimumCoverage
    {
        get => _minimumCoverage;
        set => UpdateSelectedRule(ref _minimumCoverage, value, rule => rule.MinimumCoverage = value, nameof(MinimumCoverage));
    }

    /// <summary>Kind of rule the "Add area" button creates.</summary>
    public string NewRuleKind
    {
        get => _newRuleKind;
        set => SetProperty(ref _newRuleKind, RuleKinds.Contains(value) ? value : RuleKindColor);
    }

    public bool IsColorRule => SelectedRule?.Model.Strategy == ColorRegionRecognitionStrategy.Id;
    public bool IsImageRule => SelectedRule?.Model.Strategy == TemplateMatchRecognitionStrategy.Id;
    public bool IsTextRule => SelectedRule?.Model.Strategy == OcrTextRecognitionStrategy.Id;

    public string SelectedRuleDescription => SelectedRule?.Model.Strategy switch
    {
        TemplateMatchRecognitionStrategy.Id =>
            $"Image match: compares the area to a {SelectedRule.Model.TemplateWidth}x{SelectedRule.Model.TemplateHeight} reference picture taken from the screenshot. Redrawing the area retakes the picture from the current screenshot.",
        OcrTextRecognitionStrategy.Id =>
            "Text: reads the area with Windows OCR and looks for any of the phrases below. Slowest kind; it only runs when cheaper rules have not decided yet.",
        ColorRegionRecognitionStrategy.Id =>
            "Color: checks how much of the area falls inside a color range. Fastest kind.",
        null => "No area selected.",
        var other => $"Strategy '{other}' has no settings in the editor."
    };

    public double MinimumSimilarity
    {
        get => _minimumSimilarity;
        set => UpdateSelectedRule(ref _minimumSimilarity, value, rule => rule.MinimumSimilarity = value, nameof(MinimumSimilarity));
    }

    /// <summary>Phrases for text rules, one per line.</summary>
    public string PhrasesText
    {
        get => _phrasesText;
        set
        {
            if (!SetValue(ref _phrasesText, value) || SelectedRule is null || !IsTextRule)
            {
                return;
            }

            SelectedRule.Model.Phrases = ParsePhrases(value);
            SelectedRule.RefreshDetails();
            RaisePropertyChanged(nameof(SelectedAreaSummary));
            MarkChanged(SelectedRule.Model.Phrases.Count == 0
                ? "Add at least one phrase for this text area."
                : "Phrases changed. Test results are stale.");
        }
    }

    public static List<string> ParsePhrases(string? text) => (text ?? string.Empty)
        .Split(new[] { '\r', '\n', ';' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
        .Distinct(StringComparer.OrdinalIgnoreCase)
        .Take(16)
        .Select(phrase => phrase.Length > 64 ? phrase[..64] : phrase)
        .ToList();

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

    public string OverallResult
    {
        get => _overallResult;
        private set => SetProperty(ref _overallResult, value);
    }

    public bool IsTestCurrent
    {
        get => _isTestCurrent;
        private set => SetProperty(ref _isTestCurrent, value);
    }

    public bool HasUnsavedChanges
    {
        get => _hasUnsavedChanges;
        private set
        {
            if (SetValue(ref _hasUnsavedChanges, value))
            {
                SaveProfileCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public bool HasRecognitionProfile => SelectedProfile?.Recognition is not null;
    public bool HasEventSample => _eventSampleFrame is not null &&
                                  ReferenceEquals(_capturedProfile, SelectedProfile);
    public bool HasNormalSample => _normalSampleFrame is not null &&
                                   ReferenceEquals(_capturedProfile, SelectedProfile);
    public bool IsCreatingProfile => _isCreatingProfile;
    public BitmapSource? CapturedImage
    {
        get => _capturedImage;
        private set => SetProperty(ref _capturedImage, value);
    }
    public int FrameWidth { get; private set; }
    public int FrameHeight { get; private set; }

    public void ApplyRegionSelection(double x, double y, double width, double height)
    {
        if (_capturedFrame is null || SelectedProfile is null)
        {
            Status = "Capture a game window before selecting a region.";
            return;
        }

        var left = Math.Clamp(Math.Min(x, x + width), 0, 1);
        var top = Math.Clamp(Math.Min(y, y + height), 0, 1);
        var right = Math.Clamp(Math.Max(x, x + width), 0, 1);
        var bottom = Math.Clamp(Math.Max(y, y + height), 0, 1);
        var pixelWidth = (right - left) * _capturedFrame.Width;
        var pixelHeight = (bottom - top) * _capturedFrame.Height;

        if (pixelWidth < MinimumRegionPixels || pixelHeight < MinimumRegionPixels)
        {
            Status = $"Region is too small. Select at least {MinimumRegionPixels} × {MinimumRegionPixels} pixels.";
            return;
        }

        var region = new NormalizedRegion
        {
            X = left,
            Y = top,
            Width = right - left,
            Height = bottom - top
        };
        region.Validate();

        if (SelectedRule is not null && SelectedDisplayMode is not null && _redrawSelectedArea)
        {
            _redrawSelectedArea = false;
            SelectedDisplayMode.Regions[SelectedRule.Model.RegionId] = region;
            _pendingRegion = null;
            var retaken = RetakeTemplates(SelectedRule.Model.RegionId, region);
            Status = retaken > 0
                ? $"Updated region '{SelectedRule.Model.RegionId}' and retook its reference picture from this screenshot."
                : $"Updated region '{SelectedRule.Model.RegionId}'.";
            RaisePropertyChanged(nameof(SelectedRuleDescription));
        }
        else
        {
            // Dragging never moves an existing area by accident: that needs Redraw selected first.
            // A plain drag marks a new area instead.
            SelectedRule = null;
            _pendingRegion = region;
            RefreshRegionOverlays();
            RefreshCommands();
            Status = $"New area marked ({pixelWidth:F0} × {pixelHeight:F0} pixels). Choose what it looks for and click Add area.";
            return;
        }

        MarkChanged(Status);
        RefreshRegionOverlays();
        RefreshCommands();
    }

    private void CaptureFrame()
    {
        // Only the death-screen sample is replaced; a gameplay sample captured earlier stays,
        // so the two can be captured in either order.
        ClearTestResults();
        _capturedFrame = null;
        _eventSampleFrame = null;
        CapturedImage = null;
        FrameWidth = 0;
        FrameHeight = 0;
        RaisePropertyChanged(nameof(FrameWidth));
        RaisePropertyChanged(nameof(FrameHeight));
        RaisePropertyChanged(nameof(IsFrameCaptured));
        RaisePropertyChanged(nameof(IsFrameOutdated));
        RaisePropertyChanged(nameof(HasEventSample));
        RaisePropertyChanged(nameof(HasNormalSample));
        try
        {
            var lookup = _windowLocator.FindWindow(SelectedProfile!);
            if (!lookup.Found || lookup.ProcessId is null)
            {
                Status = lookup.Status;
                Timing = string.Empty;
                return;
            }

            var timer = Stopwatch.StartNew();
            _capturedFrame = _screenCapture.CaptureWindow(lookup.WindowHandle);
            timer.Stop();
            _capturedProcessId = lookup.ProcessId.Value;
            _capturedProfile = SelectedProfile;
            SetImage(_capturedFrame);
            _eventSampleFrame = _capturedFrame;
            if (SelectedProfile!.Recognition is not null && _sampleStore is { } samples &&
                !samples.Has(SelectedProfile) && !_capturedFrame.IsBlank())
            {
                // Profiles made before screenshots were kept get this one to show their areas on.
                samples.Save(SelectedProfile, _capturedFrame);
            }
            var method = _screenCapture is FallbackCaptureService fallback ? $" with {fallback.LastMethod}" : string.Empty;
            Timing = $"Captured {FrameWidth} × {FrameHeight}{method} in {timer.Elapsed.TotalMilliseconds:F1} ms.";
            Status = _capturedFrame.IsBlank()
                ? "The captured image is a single solid color. If the game was showing something, it may not support window capture: try borderless or windowed mode instead of exclusive fullscreen, and make sure the game is not minimized."
                : _normalSampleFrame is null
                    ? "Death screen captured. Now capture a normal gameplay screen."
                    : SizeMismatchMessage() ?? "Both screens captured. Click Create profile.";
            _pendingRegion = null;
            RaisePropertyChanged(nameof(HasEventSample));
            RaisePropertyChanged(nameof(HasNormalSample));
            RefreshRegionOverlays();
        }
        catch (Exception exception) when (IsExpectedDiagnosticError(exception))
        {
            _capturedFrame = null;
            _eventSampleFrame = null;
            CapturedImage = null;
            FrameWidth = 0;
            FrameHeight = 0;
            RaisePropertyChanged(nameof(FrameWidth));
            RaisePropertyChanged(nameof(FrameHeight));
            Status = $"Capture failed: {exception.Message}";
            Timing = "No frame available.";
            RaisePropertyChanged(nameof(HasEventSample));
            RaisePropertyChanged(nameof(HasNormalSample));
        }

        RefreshCommands();
    }

    private void CaptureNormalScreen()
    {
        _normalSampleFrame = null;
        RaisePropertyChanged(nameof(HasNormalSample));
        RefreshCommands();
        try
        {
            if (SelectedProfile is null)
            {
                return;
            }

            Timing = string.Empty;
            var lookup = _windowLocator.FindWindow(SelectedProfile);
            if (!lookup.Found || lookup.ProcessId is null)
            {
                Status = lookup.Status;
                return;
            }

            var timer = Stopwatch.StartNew();
            var frame = _screenCapture.CaptureWindow(lookup.WindowHandle);
            timer.Stop();
            _normalSampleFrame = frame;
            _normalSampleProcessId = lookup.ProcessId.Value;
            _capturedProfile = SelectedProfile;
            Timing = $"Gameplay screen captured in {timer.Elapsed.TotalMilliseconds:F1} ms.";
            Status = frame.IsBlank()
                ? "Gameplay screen captured, but it is a single solid color. If the game was showing gameplay, it may not support window capture; try borderless or windowed mode."
                : _eventSampleFrame is null
                    ? "Gameplay screen captured. Now capture the death screen when it shows."
                    : SizeMismatchMessage() ?? "Both screens captured. Click Create profile.";
            RaisePropertyChanged(nameof(HasNormalSample));
        }
        catch (Exception exception) when (IsExpectedDiagnosticError(exception))
        {
            Status = $"Normal screen capture failed: {exception.Message}";
            Timing = "No normal screen sample available.";
        }

        RefreshCommands();
    }

    private async void CreateRecognitionProfile()
    {
        if (SelectedProfile is null || _eventSampleFrame is null ||
            !ReferenceEquals(_capturedProfile, SelectedProfile))
        {
            Status = "Capture the death screen too.";
            return;
        }

        if (_normalSampleFrame is null)
        {
            Status = "To avoid matching ordinary gameplay, capture a normal screen too.";
            return;
        }

        if (SizeMismatchMessage() is { } sizeProblem)
        {
            Status = sizeProblem;
            return;
        }

        if (SelectedProfile.Recognition is not null)
        {
            Status = "This game already has a recognition profile. Edit it below; automatic creation will not replace it.";
            return;
        }

        var sourceProfile = SelectedProfile;
        var eventFrame = _eventSampleFrame;
        var normalFrame = _normalSampleFrame;
        _isCreatingProfile = true;
        RaisePropertyChanged(nameof(IsCreatingProfile));
        Status = "Comparing the event and normal screens...";
        OverallResult = "Profile creation in progress.";
        RefreshCommands();
        var timer = Stopwatch.StartNew();
        try
        {
            var generated = await Task.Run(() =>
                _profileGenerator.Generate(sourceProfile.Name, eventFrame, normalFrame));
            if (!ReferenceEquals(SelectedProfile, sourceProfile) ||
                !ReferenceEquals(_eventSampleFrame, eventFrame) ||
                !ReferenceEquals(_normalSampleFrame, normalFrame))
            {
                Status = "The selected game or captures changed during setup. Capture both screens and try again.";
                OverallResult = "No profile was saved.";
                return;
            }

            if (sourceProfile.Recognition is not null)
            {
                Status = "A profile was added while setup was running. No profile was replaced.";
                OverallResult = "No profile was saved.";
                return;
            }

            var candidateProfile = new GameProfile { Recognition = generated };
            var timestamp = DateTimeOffset.UtcNow;
            var targetResult = _recognitionCoordinator.EvaluateFrame(
                candidateProfile,
                _capturedProcessId,
                eventFrame,
                timestamp);
            var normalResult = _recognitionCoordinator.EvaluateFrame(
                candidateProfile,
                _normalSampleProcessId,
                normalFrame,
                timestamp.AddMilliseconds(10));

            if (!targetResult.IsSupported ||
                targetResult.Events.Count != 1 ||
                !targetResult.Events[0].IsPositive ||
                !normalResult.IsSupported ||
                normalResult.Events.Count != 1 ||
                normalResult.Events[0].IsPositive)
            {
                throw new InvalidOperationException(
                    "The generated profile did not distinguish the two captures when checked by the recognition engine. Capture clearer screens and try again.");
            }

            var previousProfile = SelectedProfile.Recognition;
            SelectedProfile.Recognition = generated;
            var profileSaved = false;
            try
            {
                RecognitionProfileValidator.Validate(generated);
                _profileStore.Save(Profiles);
                profileSaved = true;
                _sampleStore?.Save(SelectedProfile, eventFrame);
            }
            finally
            {
                if (!profileSaved)
                {
                    SelectedProfile.Recognition = previousProfile;
                }
            }

            LoadGeneratedProfile(generated);
            RuleResults.Clear();
            foreach (var result in targetResult.Rules)
            {
                RuleResults.Add(new RecognitionRuleDiagnosticViewModel(result));
            }

            EventResults.Clear();
            foreach (var result in targetResult.Events)
            {
                EventResults.Add(new RecognitionEventDiagnosticViewModel(result));
            }

            _savedRecognitionJson = Snapshot(generated);
            HasUnsavedChanges = false;
            IsTestCurrent = true;
            RaisePropertyChanged(nameof(HasRecognitionProfile));
            OverallResult = "Profile created and saved. It matches the event screen, not the normal screen.";
            Status = "Recognition profile created and saved. Use manual editing below if you need to adjust it.";
            timer.Stop();
            Timing = $"Profile generation and test: {timer.Elapsed.TotalMilliseconds:F1} ms.";
            RefreshRegionOverlays(targetResult.Rules);
        }
        catch (Exception exception) when (
            exception is InvalidOperationException or InvalidDataException or IOException or
            UnauthorizedAccessException or JsonException)
        {
            timer.Stop();
            Status = $"Profile was not created: {exception.Message}";
            OverallResult = "No profile was saved.";
        }
        finally
        {
            timer.Stop();
            _isCreatingProfile = false;
            RaisePropertyChanged(nameof(IsCreatingProfile));
            RefreshCommands();
        }
    }

    private void LoadGeneratedProfile(RecognitionProfile recognition)
    {
        Events.Clear();
        Rules.Clear();
        DisplayModes.Clear();
        RegionOverlays.Clear();
        _selectedEvent = null;
        _selectedRule = null;
        _selectedDisplayMode = null;

        foreach (var mode in recognition.DisplayModes)
        {
            DisplayModes.Add(mode);
        }

        SelectedDisplayMode = DisplayModes.FirstOrDefault();
        foreach (var recognitionEvent in recognition.Events)
        {
            Events.Add(new RecognitionEventEditorItem(recognitionEvent));
        }

        SelectedEvent = Events.FirstOrDefault();
        RefreshCommands();
    }

    private void TestProfile()
    {
        ClearTestResults();
        if (_capturedFrame is null || !ReferenceEquals(_capturedProfile, SelectedProfile))
        {
            Status = "Capture a fresh frame for the selected game before testing.";
            return;
        }

        try
        {
            var stopwatch = Stopwatch.StartNew();
            var result = _recognitionCoordinator.EvaluateFrame(
                SelectedProfile!,
                _capturedProcessId,
                _capturedFrame,
                DateTimeOffset.UtcNow);
            stopwatch.Stop();

            if (!result.IsSupported)
            {
                Status = result.Status ?? "The frame is not supported by this profile.";
                IsTestCurrent = true;
                OverallResult = "This screenshot size is not supported. Check Advanced settings.";
                return;
            }

            foreach (var rule in result.Rules)
            {
                RuleResults.Add(new RecognitionRuleDiagnosticViewModel(rule));
            }

            foreach (var eventResult in result.Events)
            {
                EventResults.Add(new RecognitionEventDiagnosticViewModel(eventResult));
            }

            IsTestCurrent = true;
            var matchingEvents = result.Events.Where(recognitionEvent => recognitionEvent.IsPositive).ToArray();
            var detectedEvents = matchingEvents
                .Where(recognitionEvent => recognitionEvent.EventDetected)
                .Select(recognitionEvent => recognitionEvent.EventName)
                .ToArray();
            var confirmedEvents = matchingEvents
                .Where(recognitionEvent => recognitionEvent.IsConfirmed && !recognitionEvent.EventDetected)
                .Select(recognitionEvent => recognitionEvent.EventName)
                .ToArray();
            OverallResult = result.Events.Count == 0
                ? "No enabled recognitions to test. Check Advanced settings."
                : detectedEvents.Length > 0
                    ? $"Match confirmed: {string.Join(", ", detectedEvents)}"
                    : confirmedEvents.Length > 0
                        ? $"Match confirmed (cooldown): {string.Join(", ", confirmedEvents)}"
                        : matchingEvents.Length > 0
                            ? $"Visual match found for {string.Join(", ", matchingEvents.Select(item => item.EventName))}. " +
                              "More positive samples may be needed."
                            : "No match found in this screenshot.";
            Timing = $"Recognition {result.ProcessingDuration.TotalMilliseconds:F1} ms  |  " +
                     $"Total {stopwatch.Elapsed.TotalMilliseconds:F1} ms";
            Status = "Test complete. Results apply to the currently captured frame.";
            RefreshRegionOverlays(result.Rules);
        }
        catch (Exception exception) when (IsExpectedDiagnosticError(exception))
        {
            Status = $"Test failed: {exception.Message}";
            OverallResult = "Test failed";
            IsTestCurrent = false;
        }
    }

    private bool TrySaveProfile()
    {
        try
        {
            if (SelectedProfile?.Recognition is null)
            {
                Status = "Add a recognition and at least one screen area before saving.";
                return false;
            }

            if (SelectedRule is not null && string.IsNullOrWhiteSpace(NormalizeRegionId(RuleName)))
            {
                Status = "Give the selected area a short label before saving.";
                return false;
            }

            RecognitionProfileValidator.Validate(SelectedProfile.Recognition);
            _profileStore.Save(Profiles);
            if (_eventSampleFrame is { } sample && ReferenceEquals(_capturedProfile, SelectedProfile))
            {
                // A newly captured death screen becomes the one shown for this profile.
                _sampleStore?.Save(SelectedProfile, sample);
            }

            _savedRecognitionJson = Snapshot(SelectedProfile.Recognition);
            HasUnsavedChanges = false;
            RaisePropertyChanged(nameof(HasRecognitionProfile));
            Status = "Recognition profile saved.";
            return true;
        }
        catch (Exception exception) when (
            exception is InvalidDataException or IOException or
            UnauthorizedAccessException or JsonException)
        {
            Status = $"Profile was not saved: {exception.Message}";
            return false;
        }
    }

    /// <summary>
    /// Called before another game is shown. Unsaved edits live in the profile object itself, so
    /// leaving them there would let any later save (for example a push-up count change) write
    /// them without the user choosing to. They are saved or put back to the last saved state.
    /// Returns a note for the status line, or null if there was nothing to do.
    /// </summary>
    private string? LeaveProfile(GameProfile? profile)
    {
        if (profile is null || !_hasUnsavedChanges)
        {
            return null;
        }

        var stillListed = Profiles.Contains(profile);
        if (stillListed && ConfirmSaveBeforeSwitch?.Invoke(profile.Name) == true)
        {
            if (TrySaveProfile())
            {
                return $"Saved the changes to {profile.Name}.";
            }

            var problem = Status;
            profile.Recognition = Restore(_savedRecognitionJson);
            return $"{profile.Name}'s changes could not be saved ({problem}) and were undone.";
        }

        profile.Recognition = Restore(_savedRecognitionJson);
        return stillListed ? $"Discarded the unsaved changes to {profile.Name}." : null;
    }

    private static string? Snapshot(RecognitionProfile? recognition) =>
        recognition is null ? null : JsonSerializer.Serialize(recognition);

    private static RecognitionProfile? Restore(string? snapshot)
    {
        if (snapshot is null || JsonSerializer.Deserialize<RecognitionProfile>(snapshot) is not { } restored)
        {
            return null;
        }

        foreach (var mode in restored.DisplayModes)
        {
            // JSON gives a case-sensitive dictionary; area names are matched ignoring case.
            mode.Regions = new Dictionary<string, NormalizedRegion>(mode.Regions, StringComparer.OrdinalIgnoreCase);
        }

        return restored;
    }

    private void DeleteRecognitionProfile()
    {
        if (SelectedProfile?.Recognition is not { } recognition)
        {
            return;
        }

        SelectedProfile.Recognition = null;
        try
        {
            _profileStore.Save(Profiles);
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException or JsonException)
        {
            SelectedProfile.Recognition = recognition;
            Status = $"Recognition profile was not deleted: {exception.Message}";
            return;
        }

        _sampleStore?.Delete(SelectedProfile);
        _savedRecognitionJson = null;
        Events.Clear();
        Rules.Clear();
        DisplayModes.Clear();
        RegionOverlays.Clear();
        RuleResults.Clear();
        EventResults.Clear();
        SelectedEvent = null;
        SelectedRule = null;
        SelectedDisplayMode = null;
        HasUnsavedChanges = false;
        IsTestCurrent = false;
        RaisePropertyChanged(nameof(HasRecognitionProfile));
        OverallResult = "No recognition profile.";
        Status = "Recognition profile deleted. The configured game was kept.";
        RefreshCommands();
    }

    private void AddEvent()
    {
        if (SelectedProfile?.Recognition?.Events.Count >= 32)
        {
            Status = "A game can have at most 32 recognitions.";
            return;
        }

        EnsureRecognitionProfile();
        var recognitionEvent = new RecognitionEventProfile
        {
            Id = $"event-{Guid.NewGuid():N}",
            Name = $"Recognition {Events.Count + 1}",
            Enabled = true,
            Confirmation = new RecognitionConfirmationOptions()
        };
        SelectedProfile!.Recognition!.Events.Add(recognitionEvent);
        var item = new RecognitionEventEditorItem(recognitionEvent);
        Events.Add(item);
        SelectedEvent = item;
        MarkChanged("Recognition added. Give it a name, then select an area on screen.");
    }

    private void RemoveEvent()
    {
        if (SelectedEvent is null || SelectedProfile?.Recognition is null)
        {
            return;
        }

        var removed = SelectedEvent.Model;
        SelectedProfile.Recognition.Events.Remove(removed);
        Events.Remove(SelectedEvent);
        RemoveUnusedRegions(removed.Rules.Select(rule => rule.RegionId));
        SelectedEvent = Events.FirstOrDefault();
        MarkChanged("Recognition removed. Save edits to keep this change.");
    }

    private void AddRule()
    {
        if (SelectedEvent is null || SelectedProfile is null || _pendingRegion is null)
        {
            Status = "Capture a screen and draw an area before adding it.";
            return;
        }

        if (SelectedEvent.Model.Rules.Count >= 8 ||
            SelectedDisplayMode?.Regions.Count >= 64)
        {
            Status = "This recognition already has 8 areas, the most it can have.";
            return;
        }

        EnsureRecognitionProfile();
        var existingRegionIds = SelectedProfile.Recognition!.DisplayModes
            .SelectMany(mode => mode.Regions.Keys)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var areaNumber = 1;
        while (existingRegionIds.Contains($"area-{areaNumber}"))
        {
            areaNumber++;
        }

        var regionId = $"area-{areaNumber}";
        foreach (var mode in SelectedProfile.Recognition!.DisplayModes)
        {
            mode.Regions[regionId] = new NormalizedRegion
            {
                X = _pendingRegion.X,
                Y = _pendingRegion.Y,
                Width = _pendingRegion.Width,
                Height = _pendingRegion.Height
            };
        }

        var rule = CreateRule(NewRuleKind, regionId, _pendingRegion, out var note);
        if (rule is null)
        {
            foreach (var mode in SelectedProfile.Recognition!.DisplayModes)
            {
                mode.Regions.Remove(regionId);
            }

            Status = note;
            return;
        }

        SelectedEvent.Model.Rules.Add(rule);
        var item = new RecognitionRuleEditorItem(rule);
        Rules.Add(item);
        SelectedRule = item;
        _pendingRegion = null;
        MarkChanged(note);
        RefreshRegionOverlays();
        RefreshCommands();
    }

    /// <summary>Builds a new rule of the chosen kind for a freshly drawn area.</summary>
    private RecognitionRuleProfile? CreateRule(string kind, string regionId, NormalizedRegion region, out string note)
    {
        switch (kind)
        {
            case RuleKindImage:
            {
                if (_capturedFrame is null)
                {
                    note = "Capture the event screen first: image matching needs a reference picture.";
                    return null;
                }

                var bounds = region.ToPixelRegion(_capturedFrame.Width, _capturedFrame.Height);
                var (width, height) = TemplateImage.SizeFor(bounds);
                var picture = TemplateImage.Sample(_capturedFrame, bounds, width, height);
                note = TemplateImage.Contrast(picture) < 12
                    ? "Image area added, but it is nearly flat; pick an area with visible text or shapes. Test it, then save."
                    : "Image area added. Test it against event and normal screens, then save.";
                return new RecognitionRuleProfile
                {
                    Strategy = TemplateMatchRecognitionStrategy.Id,
                    RegionId = regionId,
                    TemplateWidth = width,
                    TemplateHeight = height,
                    TemplateData = Convert.ToBase64String(picture),
                    MinimumSimilarity = 0.8
                };
            }

            case RuleKindText:
            {
                var read = _capturedFrame is null ? null : _ocrReader.TryReadText(_capturedFrame, region)?.Trim();
                var phrases = ParsePhrases(read);
                note = phrases.Count > 0
                    ? $"Text area added; it read \"{phrases[0]}\". Edit the phrases if needed, test, then save."
                    : _ocrReader.IsAvailable
                        ? "Text area added, but no text was read there. Type the phrases to look for, test, then save."
                        : "Text area added, but Windows OCR is unavailable (no display language with OCR installed).";
                return new RecognitionRuleProfile
                {
                    Strategy = OcrTextRecognitionStrategy.Id,
                    RegionId = regionId,
                    Phrases = phrases.Count > 0 ? phrases.Take(1).ToList() : new List<string> { "GAME OVER" },
                    MinimumSimilarity = 0.75
                };
            }

            default:
                note = "Color area added. Test it against this screenshot, then save.";
                return new RecognitionRuleProfile
                {
                    Strategy = ColorRegionRecognitionStrategy.Id,
                    RegionId = regionId,
                    HueMinimum = 350,
                    HueMaximum = 10,
                    SaturationMinimum = 0.35,
                    ValueMinimum = 0.2,
                    MinimumCoverage = 0.62
                };
        }
    }

    /// <summary>Retakes reference pictures of image rules on a redrawn region. Returns how many changed.</summary>
    private int RetakeTemplates(string regionId, NormalizedRegion region)
    {
        if (_capturedFrame is null || SelectedProfile?.Recognition is null)
        {
            return 0;
        }

        var bounds = region.ToPixelRegion(_capturedFrame.Width, _capturedFrame.Height);
        var (width, height) = TemplateImage.SizeFor(bounds);
        var picture = Convert.ToBase64String(TemplateImage.Sample(_capturedFrame, bounds, width, height));
        var count = 0;
        foreach (var rule in SelectedProfile.Recognition.Events
                     .SelectMany(recognitionEvent => recognitionEvent.Rules)
                     .Where(rule => rule.Strategy == TemplateMatchRecognitionStrategy.Id &&
                                    string.Equals(rule.RegionId, regionId, StringComparison.OrdinalIgnoreCase)))
        {
            rule.TemplateWidth = width;
            rule.TemplateHeight = height;
            rule.TemplateData = picture;
            count++;
        }

        return count;
    }

    private void RemoveRule()
    {
        if (SelectedRule is null || SelectedEvent is null)
        {
            return;
        }

        var regionId = SelectedRule.Model.RegionId;
        SelectedEvent.Model.Rules.Remove(SelectedRule.Model);
        Rules.Remove(SelectedRule);
        RemoveUnusedRegions(new[] { regionId });
        SelectedRule = Rules.FirstOrDefault();
        MarkChanged("Area removed. Save edits to keep this change.");
    }

    private void AddDisplayMode()
    {
        if (SelectedProfile?.Recognition?.DisplayModes.Count >= 16)
        {
            Status = "A profile can contain at most 16 display modes.";
            return;
        }

        EnsureRecognitionProfile();
        var source = SelectedDisplayMode ?? SelectedProfile!.Recognition!.DisplayModes.First();
        var mode = new RecognitionDisplayMode
        {
            MinimumAspectRatio = source.MinimumAspectRatio,
            MaximumAspectRatio = source.MaximumAspectRatio,
            MinimumWidth = source.MinimumWidth,
            MinimumHeight = source.MinimumHeight,
            Regions = source.Regions.ToDictionary(
                pair => pair.Key,
                pair => new NormalizedRegion
                {
                    X = pair.Value.X,
                    Y = pair.Value.Y,
                    Width = pair.Value.Width,
                    Height = pair.Value.Height
                },
                StringComparer.OrdinalIgnoreCase)
        };
        SelectedProfile!.Recognition!.DisplayModes.Add(mode);
        DisplayModes.Add(mode);
        SelectedDisplayMode = mode;
        MarkChanged("Display mode added. Adjust its supported dimensions, test, then save.");
        RemoveDisplayModeCommand.RaiseCanExecuteChanged();
        AddEventCommand.RaiseCanExecuteChanged();
        AddRuleCommand.RaiseCanExecuteChanged();
    }

    private void RemoveDisplayMode()
    {
        if (SelectedDisplayMode is null || SelectedProfile?.Recognition is null ||
            SelectedProfile.Recognition.DisplayModes.Count <= 1)
        {
            return;
        }

        SelectedProfile.Recognition.DisplayModes.Remove(SelectedDisplayMode);
        DisplayModes.Remove(SelectedDisplayMode);
        SelectedDisplayMode = DisplayModes.FirstOrDefault();
        MarkChanged("Display mode removed. Test results are stale.");
        RemoveDisplayModeCommand.RaiseCanExecuteChanged();
    }

    private void SelectExistingRule(object? parameter)
    {
        if (parameter is RecognitionRuleEditorItem rule)
        {
            SelectedRule = rule;
            Status = $"Selected {rule.Model.RegionId}. To move it, click Redraw selected and drag a new box on the screenshot.";
        }
    }

    private void PrepareNewRegion()
    {
        SelectedRule = null;
        _pendingRegion = null;
        RefreshRegionOverlays();
        _redrawSelectedArea = false;
        Status = "Drag a box on the screenshot around what the new area should look at.";
        RefreshCommands();
    }

    private void RedrawArea()
    {
        if (SelectedRule is null)
        {
            return;
        }

        _pendingRegion = null;
        _redrawSelectedArea = true;
        Status = $"Drag a new box for {SelectedRule.Model.RegionId} on the screenshot.";
    }

    private void EnsureRecognitionProfile()
    {
        if (SelectedProfile is null)
        {
            return;
        }

        if (SelectedProfile.Recognition is null)
        {
            SelectedProfile.Recognition = new RecognitionProfile
            {
                Capture = new RecognitionCaptureOptions
                {
                    MinimumIntervalMilliseconds = _captureIntervalMilliseconds,
                    ForegroundWindowOnly = _foregroundWindowOnly
                },
                DisplayModes = new List<RecognitionDisplayMode>
                {
                    new()
                    {
                        MinimumAspectRatio = _minimumAspectRatio,
                        MaximumAspectRatio = _maximumAspectRatio,
                        MinimumWidth = _minimumFrameWidth,
                        MinimumHeight = _minimumFrameHeight,
                        Regions = new Dictionary<string, NormalizedRegion>(StringComparer.OrdinalIgnoreCase)
                    }
                }
            };
            DisplayModes.Add(SelectedProfile.Recognition.DisplayModes[0]);
            SelectedDisplayMode = DisplayModes[0];
            RaisePropertyChanged(nameof(HasRecognitionProfile));
            MarkChanged("Recognition profile created.");
        }
    }

    private void UpdateSelectedMode(Action<RecognitionDisplayMode> update)
    {
        if (_updatingSelection || SelectedDisplayMode is null)
        {
            return;
        }

        update(SelectedDisplayMode);
        MarkChanged("Display settings changed. Test results are stale.");
    }

    private void UpdateSelectedRule(
        ref double field,
        double value,
        Action<RecognitionRuleProfile> update,
        string propertyName)
    {
        if (!SetValue(ref field, value, propertyName) || SelectedRule is null)
        {
            return;
        }

        update(SelectedRule.Model);
        MarkChanged("Area settings changed. Test results are stale.");
        SelectedRule.RefreshDetails();
        RefreshRegionOverlays();
    }

    private void LoadModeSettings(RecognitionDisplayMode? mode)
    {
        if (mode is null)
        {
            return;
        }

        _updatingSelection = true;
        MinimumAspectRatio = mode.MinimumAspectRatio;
        MaximumAspectRatio = mode.MaximumAspectRatio;
        MinimumFrameWidth = mode.MinimumWidth;
        MinimumFrameHeight = mode.MinimumHeight;
        _updatingSelection = false;
    }

    private void LoadProfileSettings(RecognitionProfile? recognition)
    {
        _captureIntervalMilliseconds = recognition?.Capture.MinimumIntervalMilliseconds ?? RecognitionCaptureOptions.DefaultIntervalMilliseconds;
        _foregroundWindowOnly = recognition?.Capture.ForegroundWindowOnly ?? true;
        RaisePropertyChanged(nameof(CaptureIntervalMilliseconds));
        RaisePropertyChanged(nameof(ForegroundWindowOnly));
    }

    private void RenameRegion(string oldId, string newId, NormalizedRegion? region)
    {
        if (region is null || SelectedProfile?.Recognition is null)
        {
            return;
        }

        foreach (var mode in SelectedProfile.Recognition.DisplayModes)
        {
            if (mode.Regions.Remove(oldId, out var existing))
            {
                mode.Regions[newId] = existing;
            }

            foreach (var recognitionEvent in SelectedProfile.Recognition.Events)
            {
                foreach (var rule in recognitionEvent.Rules.Where(
                             candidate => string.Equals(candidate.RegionId, oldId, StringComparison.OrdinalIgnoreCase)))
                {
                    rule.RegionId = newId;
                }
            }
        }
    }

    private void RemoveUnusedRegions(IEnumerable<string> regionIds)
    {
        if (SelectedProfile?.Recognition is null)
        {
            return;
        }

        foreach (var regionId in regionIds.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var stillUsed = SelectedProfile.Recognition.Events
                .SelectMany(recognitionEvent => recognitionEvent.Rules)
                .Any(rule => string.Equals(rule.RegionId, regionId, StringComparison.OrdinalIgnoreCase));
            if (!stillUsed)
            {
                foreach (var mode in SelectedProfile.Recognition.DisplayModes)
                {
                    mode.Regions.Remove(regionId);
                }
            }
        }

        RefreshRegionOverlays();
    }

    private bool CanCapture() =>
        !_isCreatingProfile && SelectedProfile is { IsEnabled: true };

    private bool CanCaptureNormalScreen() =>
        CanCapture() &&
        SelectedProfile?.Recognition is null;

    private bool CanCreateProfile() =>
        CanCapture() &&
        SelectedProfile?.Recognition is null &&
        HasEventSample &&
        HasNormalSample;

    /// <summary>Both samples must be the same size to be compared pixel by pixel.</summary>
    private string? SizeMismatchMessage() =>
        _eventSampleFrame is { } death && _normalSampleFrame is { } normal &&
        (death.Width != normal.Width || death.Height != normal.Height)
            ? $"The two screens are different sizes ({death.Width} × {death.Height} and {normal.Width} × {normal.Height}). Delete one and capture it again at the same window size."
            : null;

    private void DeleteEventSample()
    {
        _eventSampleFrame = null;
        _capturedFrame = null;
        CapturedImage = null;
        FrameWidth = 0;
        FrameHeight = 0;
        _pendingRegion = null;
        ClearTestResults();
        RaisePropertyChanged(nameof(FrameWidth));
        RaisePropertyChanged(nameof(FrameHeight));
        RaisePropertyChanged(nameof(IsFrameCaptured));
        RaisePropertyChanged(nameof(IsFrameOutdated));
        RaisePropertyChanged(nameof(HasEventSample));
        RefreshRegionOverlays();
        Status = "Death screen deleted.";
        Timing = string.Empty;
        RefreshCommands();
    }

    private void DeleteNormalSample()
    {
        _normalSampleFrame = null;
        RaisePropertyChanged(nameof(HasNormalSample));
        Status = "Gameplay screen deleted.";
        Timing = string.Empty;
        RefreshCommands();
    }

    private bool CanAddRule() =>
        SelectedEvent is not null && _pendingRegion is not null;

    private bool CanTestProfile() =>
        SelectedProfile?.Recognition is not null &&
        _capturedFrame is not null &&
        ReferenceEquals(_capturedProfile, SelectedProfile);

    private void RefreshCommands()
    {
        CaptureFrameCommand.RaiseCanExecuteChanged();
        CaptureNormalScreenCommand.RaiseCanExecuteChanged();
        CreateRecognitionProfileCommand.RaiseCanExecuteChanged();
        AddEventCommand.RaiseCanExecuteChanged();
        RemoveEventCommand.RaiseCanExecuteChanged();
        AddRuleCommand.RaiseCanExecuteChanged();
        PrepareNewRegionCommand.RaiseCanExecuteChanged();
        RedrawAreaCommand.RaiseCanExecuteChanged();
        RemoveRuleCommand.RaiseCanExecuteChanged();
        TestProfileCommand.RaiseCanExecuteChanged();
        SaveProfileCommand.RaiseCanExecuteChanged();
        DeleteRecognitionProfileCommand.RaiseCanExecuteChanged();
        DeleteEventSampleCommand.RaiseCanExecuteChanged();
        DeleteNormalSampleCommand.RaiseCanExecuteChanged();
        AddDisplayModeCommand.RaiseCanExecuteChanged();
        RemoveDisplayModeCommand.RaiseCanExecuteChanged();
    }

    private void HandleEventsChanged(object? sender, NotifyCollectionChangedEventArgs eventArgs) =>
        RemoveEventCommand.RaiseCanExecuteChanged();

    private void HandleRulesChanged(object? sender, NotifyCollectionChangedEventArgs eventArgs) =>
        RemoveRuleCommand.RaiseCanExecuteChanged();

    private void HandleProfilesChanged(object? sender, NotifyCollectionChangedEventArgs eventArgs)
    {
        if (eventArgs.OldItems is not null)
        {
            foreach (GameProfile profile in eventArgs.OldItems)
            {
                profile.PropertyChanged -= HandleProfileChanged;
            }
        }

        if (eventArgs.NewItems is not null)
        {
            foreach (GameProfile profile in eventArgs.NewItems)
            {
                profile.PropertyChanged += HandleProfileChanged;
            }

        }

        if (SelectedProfile is not null && !Profiles.Contains(SelectedProfile))
        {
            SelectedProfile = Profiles.FirstOrDefault();
        }
    }

    private void HandleProfileChanged(object? sender, PropertyChangedEventArgs eventArgs)
    {
        if (eventArgs.PropertyName == nameof(GameProfile.IsEnabled))
        {
            RefreshCommands();
        }
    }

    private void RefreshRegionOverlays(IReadOnlyList<RecognitionRuleResult>? results = null)
    {
        RegionOverlays.Clear();
        RaisePropertyChanged(nameof(SelectedAreaSummary));
        if (_capturedFrame is null || SelectedDisplayMode is null)
        {
            return;
        }

        var resultByRegion = results?
            .GroupBy(result => result.RegionId, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.Last(), StringComparer.OrdinalIgnoreCase);

        foreach (var region in SelectedDisplayMode.Regions)
        {
            var pixelRegion = region.Value.ToPixelRegion(_capturedFrame.Width, _capturedFrame.Height);
            var isSelected = SelectedRule is not null &&
                             string.Equals(
                                 SelectedRule.Model.RegionId,
                                 region.Key,
                                 StringComparison.OrdinalIgnoreCase);
            var isPositive = resultByRegion is not null &&
                             resultByRegion.TryGetValue(region.Key, out var result) &&
                             result.IsPositive;
            // A selected color check also shows which pixels it counts.
            var mask = isSelected && SelectedRule!.Model.Strategy == ColorRegionRecognitionStrategy.Id
                ? CreateColorMask(_capturedFrame, pixelRegion, SelectedRule.Model, out _)
                : null;
            RegionOverlays.Add(new RecognitionRegionEditorItem(
                region.Key, pixelRegion, isSelected || isPositive, mask, dimmed: SelectedRule is not null && !isSelected));
        }

        if (_pendingRegion is not null)
        {
            RegionOverlays.Add(new RecognitionRegionEditorItem(
                "New region",
                _pendingRegion.ToPixelRegion(_capturedFrame.Width, _capturedFrame.Height),
                isSelected: true));
        }
    }

    /// <summary>Plain-language description of the selected area, shown under the screenshot.</summary>
    public string SelectedAreaSummary
    {
        get
        {
            // Without a screenshot there is no highlighted box for the sentence to refer to.
            if (SelectedRule is not { } rule || _capturedFrame is null)
            {
                return string.Empty;
            }

            var area = rule.Model.RegionId;
            switch (rule.Model.Strategy)
            {
                case OcrTextRecognitionStrategy.Id:
                    var phrases = rule.Model.Phrases is { Count: > 0 } list
                        ? string.Join(" or ", list.Select(phrase => $"\"{phrase}\""))
                        : "(no phrases yet)";
                    return $"{area}: reads the text in the highlighted box and looks for {phrases}.";
                case TemplateMatchRecognitionStrategy.Id:
                    return $"{area}: compares the highlighted box with the picture saved from the death screen " +
                           $"({rule.Model.MinimumSimilarity:P0} alike needed).";
                case ColorRegionRecognitionStrategy.Id:
                    var here = string.Empty;
                    if (_capturedFrame is not null && SelectedDisplayMode is not null &&
                        SelectedDisplayMode.Regions.TryGetValue(area, out var region))
                    {
                        CreateColorMask(_capturedFrame, region.ToPixelRegion(_capturedFrame.Width, _capturedFrame.Height), rule.Model, out var coverage);
                        here = $" Highlighted pixels match: {coverage:P0} of the box here.";
                    }

                    return $"{area}: {RecognitionRuleEditorItem.Describe(rule.Model)}, at least {rule.Model.MinimumCoverage:P0} of the box.{here}";
                default:
                    return area;
            }
        }
    }

    /// <summary>Paints the pixels a color check counts, at the region's own resolution.</summary>
    private static BitmapSource? CreateColorMask(CapturedFrame frame, PixelRegion bounds, RecognitionRuleProfile rule, out double coverage)
    {
        coverage = 0;
        if (bounds.Width <= 0 || bounds.Height <= 0)
        {
            return null;
        }

        var source = frame.BgraPixels.Span;
        var mask = new byte[bounds.Width * bounds.Height * 4];
        var matched = 0;
        for (var y = 0; y < bounds.Height; y++)
        {
            var row = ((bounds.Y + y) * frame.Width) + bounds.X;
            for (var x = 0; x < bounds.Width; x++)
            {
                var offset = (row + x) * 4;
                if (ColorRegionRecognitionStrategy.PixelMatches(source[offset + 2], source[offset + 1], source[offset], rule))
                {
                    var target = ((y * bounds.Width) + x) * 4;
                    // Bright cyan stands out on most game screens (premultiplied BGRA).
                    mask[target] = 230;
                    mask[target + 1] = 200;
                    mask[target + 2] = 0;
                    mask[target + 3] = 230;
                    matched++;
                }
            }
        }

        coverage = (double)matched / (bounds.Width * bounds.Height);
        var bitmap = BitmapSource.Create(bounds.Width, bounds.Height, 96, 96, PixelFormats.Pbgra32, null, mask, bounds.Width * 4);
        bitmap.Freeze();
        return bitmap;
    }

    private void SetImage(CapturedFrame frame)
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
        _capturedFrame = frame;
        CapturedImage = bitmap;
        FrameWidth = frame.Width;
        FrameHeight = frame.Height;
        RaisePropertyChanged(nameof(FrameWidth));
        RaisePropertyChanged(nameof(FrameHeight));
        IsTestCurrent = false;
        RaisePropertyChanged(nameof(IsFrameCaptured));
        RaisePropertyChanged(nameof(IsFrameOutdated));
        RefreshCommands();
    }

    private void ClearTestResults()
    {
        RuleResults.Clear();
        EventResults.Clear();
        IsTestCurrent = false;
        OverallResult = "Not tested for this screenshot.";
        RaisePropertyChanged(nameof(IsFrameOutdated));
    }

    private void MarkChanged(string status)
    {
        HasUnsavedChanges = true;
        IsTestCurrent = false;
        RaisePropertyChanged(nameof(IsFrameOutdated));
        RuleResults.Clear();
        EventResults.Clear();
        OverallResult = "Changes not tested — test again.";
        Status = status;
        RefreshCommands();
    }

    private static bool IsExpectedDiagnosticError(Exception exception) =>
        exception is IOException or
        InvalidOperationException or
        ArgumentException or
        UnauthorizedAccessException or
        NotSupportedException or
        System.ComponentModel.Win32Exception or
        ExternalException;

    private static string NormalizeRegionId(string? value)
    {
        var characters = (value ?? string.Empty)
            .Trim()
            .Select(character => char.IsLetterOrDigit(character) ? char.ToLowerInvariant(character) : '-')
            .ToArray();
        return new string(characters).Trim('-');
    }

    private bool SetValue<T>(
        ref T field,
        T value,
        [System.Runtime.CompilerServices.CallerMemberName] string? propertyName = null)
    {
        if (Equals(field, value))
        {
            return false;
        }

        field = value;
        RaisePropertyChanged(propertyName);
        return true;
    }

    public bool IsFrameCaptured => _capturedFrame is not null;
    public bool IsFrameOutdated =>
        _capturedFrame is not null && !ReferenceEquals(_capturedProfile, SelectedProfile);
}
