using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Unchudification.Models;
using Unchudification.Services;

/// <summary>Checks for image matching, OCR text matching, and cheap-first rule evaluation.</summary>
static class StrategyTests
{
    public static void Run()
    {
        var deathScreen = Render("YOU DIED", background: Color.FromRgb(20, 18, 18), text: Color.FromRgb(150, 30, 30));
        var gameplay = Render("SCORE 1200   AMMO 30/90", background: Color.FromRgb(40, 60, 45), text: Color.FromRgb(230, 230, 230), fontSize: 28, textY: 300);
        var dimmed = Adjust(deathScreen, 0.6, 15);
        var shifted = Render("YOU DIED", background: Color.FromRgb(20, 18, 18), text: Color.FromRgb(150, 30, 30), textOffsetX: 3, textOffsetY: 2);

        TemplateMatching(deathScreen, gameplay, dimmed, shifted);
        PhraseMatching();
        OcrMatching(deathScreen, gameplay);
        CheapRulesRunFirst(deathScreen);
        GeneratorHandlesColorlessScreens(deathScreen, gameplay);
        EditorCreatesEveryRuleKind(deathScreen, gameplay);
        BenchmarkFullHdEvaluation(deathScreen, gameplay);
        RenderEditorOnStaThread(deathScreen, Environment.GetEnvironmentVariable("UNCHUD_EDITOR_PNG"));
        BlankCapturesAndErrorLog(deathScreen);
    }

    private static void BlankCapturesAndErrorLog(CapturedFrame screen)
    {
        Check(new CapturedFrame(64, 36, new byte[64 * 36 * 4]).IsBlank(), "An all-black capture should be reported as blank.");
        Check(!screen.IsBlank(), "A screen with text should not be reported as blank.");

        var path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "unchud-log-" + Guid.NewGuid().ToString("N"), "errors.log");
        try
        {
            Check(CrashLog.Write("Test", new InvalidOperationException("first problem"), path), "The error log should be writable.");
            System.IO.File.AppendAllText(path, new string('x', 1100 * 1024));
            Check(CrashLog.Write("Test", new InvalidOperationException("second problem"), path), "The error log should accept more entries.");
            var text = System.IO.File.ReadAllText(path);
            Check(text.Contains("second problem") && !text.Contains("first problem") && text.Length < 800 * 1024,
                "The error log should keep the newest entries and stay small.");
        }
        finally
        {
            System.IO.Directory.Delete(System.IO.Path.GetDirectoryName(path)!, recursive: true);
        }
    }

    /// <summary>Lays out the profile editor with a text area selected (catches XAML/binding breakage).</summary>
    private static void RenderEditorOnStaThread(CapturedFrame screen, string? pngPath)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                var profile = new GameProfile { Name = "Editor", ExecutableName = "editor.exe", ExecutablePath = @"C:\Games\editor.exe" };
                var capture = new FixedCapture(screen);
                var editor = new Unchudification.ViewModels.ProfileEditorViewModel(
                    new System.Collections.ObjectModel.ObservableCollection<GameProfile> { profile },
                    new MemoryStore(), new FoundWindow(), capture,
                    new GameRecognitionCoordinator(capture, RecognitionStrategies.CreateDefault()) { ShortCircuitRules = false });
                editor.AddEventCommand.Execute(null);
                editor.CaptureFrameCommand.Execute(null);
                editor.NewRuleKind = Unchudification.ViewModels.ProfileEditorViewModel.RuleKindText;
                editor.ApplyRegionSelection(TextRegion.X, TextRegion.Y, TextRegion.Width, TextRegion.Height);
                editor.AddRuleCommand.Execute(null);
                editor.TestProfileCommand.Execute(null);

                var view = new Unchudification.Views.ProfileEditorView { DataContext = editor };
                var host = new System.Windows.Controls.Border
                {
                    Background = new SolidColorBrush(Color.FromRgb(17, 19, 24)),
                    Child = view,
                    Width = 1400,
                    Height = 1500
                };
                void Layout()
                {
                    host.Measure(new Size(1400, 1500));
                    host.Arrange(new Rect(0, 0, 1400, 1500));
                    host.UpdateLayout();
                }

                // Open every expander (nested ones appear after their parent opens).
                for (var pass = 0; pass < 4; pass++)
                {
                    Layout();
                    foreach (var expander in Descendants(host).OfType<System.Windows.Controls.Expander>())
                    {
                        expander.IsExpanded = true;
                    }
                }

                Layout();
                var phraseBox = Descendants(host).OfType<System.Windows.Controls.TextBox>()
                    .FirstOrDefault(box => box.AcceptsReturn);
                static bool Shown(DependencyObject? element)
                {
                    for (; element is not null; element = VisualTreeHelper.GetParent(element))
                    {
                        if (element is UIElement { Visibility: not Visibility.Visible })
                        {
                            return false;
                        }
                    }

                    return true;
                }

                Check(phraseBox is not null && Shown(phraseBox), "The phrase box should be shown for a text area.");
                var colorExpander = Descendants(host).OfType<System.Windows.Controls.Expander>()
                    .Single(expander => Equals(expander.Header, "Color matching thresholds"));
                Check(!Shown(colorExpander), "Colour thresholds should be hidden for a text area.");
                var bitmap = new RenderTargetBitmap(1400, 1500, 96, 96, PixelFormats.Pbgra32);
                bitmap.Render(host);
                if (!string.IsNullOrWhiteSpace(pngPath))
                {
                    var encoder = new PngBitmapEncoder();
                    encoder.Frames.Add(BitmapFrame.Create(bitmap));
                    using var stream = System.IO.File.Create(pngPath);
                    encoder.Save(stream);
                }
            }
            catch (Exception exception)
            {
                failure = exception;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (failure is not null)
        {
            throw new InvalidOperationException("Profile editor render check failed.", failure);
        }
    }

    private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            yield return child;
            foreach (var descendant in Descendants(child))
            {
                yield return descendant;
            }
        }
    }

    /// <summary>Per-sample recognition cost on a 1920x1080 frame (capture cost is measured in the editor).</summary>
    private static CapturedFrame ToFullHd(CapturedFrame small)
    {
        var pixels = new byte[1920 * 1080 * 4];
        var source = small.BgraPixels.Span;
        for (var y = 0; y < 1080; y++)
        {
            for (var x = 0; x < 1920; x++)
            {
                var from = (((y * small.Height / 1080) * small.Width) + (x * small.Width / 1920)) * 4;
                source.Slice(from, 4).CopyTo(pixels.AsSpan(((y * 1920) + x) * 4, 4));
            }
        }

        return new CapturedFrame(1920, 1080, pixels);
    }

    private static void BenchmarkFullHdEvaluation(CapturedFrame eventScreen, CapturedFrame normalScreen)
    {
        var frame = ToFullHd(eventScreen);
        var generated = new RecognitionProfileGenerator().Generate("Bench", frame, ToFullHd(normalScreen));
        var game = new GameProfile { Recognition = generated };
        var coordinator = new GameRecognitionCoordinator(new NoCapture(), RecognitionStrategies.CreateDefault());
        coordinator.EvaluateFrame(game, 1, frame, DateTimeOffset.UtcNow);
        var timer = System.Diagnostics.Stopwatch.StartNew();
        const int runs = 50;
        for (var i = 0; i < runs; i++)
        {
            coordinator.EvaluateFrame(game, 1, frame, DateTimeOffset.UtcNow.AddMinutes(i + 1));
        }

        var kinds = string.Join(" + ", generated.Events[0].Rules.Select(rule => rule.Strategy));
        Console.WriteLine($"Recognition benchmark: {timer.Elapsed.TotalMilliseconds / runs:F2} ms per 1920x1080 sample ({kinds}).");

        var template = TemplateRule(frame, TextRegion);
        var strategy = new TemplateMatchRecognitionStrategy();
        timer.Restart();
        for (var i = 0; i < runs; i++)
        {
            strategy.Evaluate(game, template, TextRegion, frame);
        }

        Console.WriteLine($"Image match benchmark: {timer.Elapsed.TotalMilliseconds / runs:F2} ms for a {template.TemplateWidth}x{template.TemplateHeight} reference over a 1152x324 area.");
    }

    private static void EditorCreatesEveryRuleKind(CapturedFrame deathScreen, CapturedFrame gameplay)
    {
        var profile = new GameProfile { Name = "Editor", ExecutableName = "editor.exe", ExecutablePath = @"C:\Games\editor.exe" };
        var capture = new FixedCapture(deathScreen);
        var editor = new Unchudification.ViewModels.ProfileEditorViewModel(
            new System.Collections.ObjectModel.ObservableCollection<GameProfile> { profile },
            new MemoryStore(),
            new FoundWindow(),
            capture,
            new GameRecognitionCoordinator(capture, RecognitionStrategies.CreateDefault()) { ShortCircuitRules = false });
        editor.AddEventCommand.Execute(null);
        editor.CaptureFrameCommand.Execute(null);

        editor.NewRuleKind = Unchudification.ViewModels.ProfileEditorViewModel.RuleKindImage;
        editor.ApplyRegionSelection(TextRegion.X, TextRegion.Y, TextRegion.Width, TextRegion.Height);
        editor.AddRuleCommand.Execute(null);
        var image = profile.Recognition!.Events[0].Rules.Single();
        Check(image.Strategy == TemplateMatchRecognitionStrategy.Id && editor.IsImageRule && !editor.IsColorRule,
            "The editor should add an image-match area when that kind is chosen.");
        Check(new TemplateMatchRecognitionStrategy().Evaluate(profile, image, TextRegion, deathScreen).IsPositive &&
              !new TemplateMatchRecognitionStrategy().Evaluate(profile, image, TextRegion, gameplay).IsPositive,
            "The editor's reference picture should match the captured screen only.");
        var original = image.TemplateData;
        editor.RedrawAreaCommand.Execute(null);
        editor.ApplyRegionSelection(0.1, 0.1, 0.3, 0.2);
        Check(image.TemplateData != original, "Redrawing an image area should retake its reference picture.");
        editor.MinimumSimilarity = 0.9;
        Check(image.MinimumSimilarity == 0.9, "The similarity slider should update the image rule.");

        editor.SelectedRule = null;
        editor.NewRuleKind = Unchudification.ViewModels.ProfileEditorViewModel.RuleKindText;
        editor.ApplyRegionSelection(TextRegion.X, TextRegion.Y, TextRegion.Width, TextRegion.Height);
        editor.AddRuleCommand.Execute(null);
        var text = profile.Recognition.Events[0].Rules.Last();
        Check(text.Strategy == OcrTextRecognitionStrategy.Id && editor.IsTextRule, "The editor should add a text area.");
        if (new OcrTextRecognitionStrategy().IsAvailable)
        {
            Check(OcrTextRecognitionStrategy.PhraseSimilarity(text.Phrases![0], "YOU DIED") > 0.8,
                $"A new text area should be prefilled with the text read there (got '{text.Phrases![0]}').");
        }

        editor.PhrasesText = "Game over\nWasted; game over";
        Check(text.Phrases!.SequenceEqual(new[] { "Game over", "Wasted" }),
            "Phrases should be split by line or semicolon, trimmed and de-duplicated.");
        Validate(image);
        Validate(text);
    }

    private sealed class FixedCapture : IScreenCaptureService
    {
        private readonly CapturedFrame _frame;
        public FixedCapture(CapturedFrame frame) => _frame = frame;
        public CapturedFrame CaptureWindow(IntPtr windowHandle) => _frame;
    }

    private sealed class FoundWindow : IGameWindowLocator
    {
        public GameWindowLookupResult FindWindow(GameProfile profile) => new(true, 1, new IntPtr(1), "Found.");
    }

    private sealed class MemoryStore : IGameProfileStore
    {
        public IReadOnlyList<GameProfile> Load() => Array.Empty<GameProfile>();
        public void Save(IEnumerable<GameProfile> profiles) { }
    }

    private static readonly NormalizedRegion TextRegion = new() { X = 0.2, Y = 0.35, Width = 0.6, Height = 0.3 };

    private static void TemplateMatching(CapturedFrame deathScreen, CapturedFrame gameplay, CapturedFrame dimmed, CapturedFrame shifted)
    {
        var rule = TemplateRule(deathScreen, TextRegion);
        var strategy = new TemplateMatchRecognitionStrategy();
        var profile = new GameProfile();
        double Score(CapturedFrame frame) => strategy.Evaluate(profile, rule, TextRegion, frame).Confidence;

        Check(Score(deathScreen) > 0.99, "A template should match its own screen.");
        Check(Score(dimmed) > 0.95, $"Brightness/contrast changes should still match (got {Score(dimmed):F2}).");
        Check(Score(shifted) >= 0.8, $"A few pixels of offset should still match (got {Score(shifted):F2}).");
        Check(Score(gameplay) < 0.5, $"Different content should not match (got {Score(gameplay):F2}).");

        var flat = new byte[16];
        Check(TemplateImage.Correlation(flat, flat) == 0, "Flat images carry no structure and must not match.");

        var invalid = new RecognitionRuleProfile
        {
            Strategy = TemplateMatchRecognitionStrategy.Id, RegionId = "a", TemplateWidth = 8, TemplateHeight = 8,
            TemplateData = Convert.ToBase64String(new byte[10])
        };
        Check(Throws(() => Validate(invalid)), "A template with the wrong data size should be rejected.");
    }

    private static void PhraseMatching()
    {
        Check(OcrTextRecognitionStrategy.PhraseSimilarity("You died", "YOU DIED") == 1, "Case and spacing should be ignored.");
        Check(OcrTextRecognitionStrategy.PhraseSimilarity("Y0U DlED!", "YOU DIED") >= 0.7, "Typical OCR letter mistakes should still match.");
        Check(OcrTextRecognitionStrategy.PhraseSimilarity("Press A to continue. GAME OVER", "game over") == 1, "Phrases inside longer text should match.");
        Check(OcrTextRecognitionStrategy.PhraseSimilarity("SCORE 1200", "YOU DIED") < 0.5, "Unrelated text should not match.");
        Check(OcrTextRecognitionStrategy.PhraseSimilarity("", "YOU DIED") == 0, "No text means no match.");

        var noPhrases = new RecognitionRuleProfile { Strategy = OcrTextRecognitionStrategy.Id, RegionId = "a", Phrases = new() };
        Check(Throws(() => Validate(noPhrases)), "A text rule without phrases should be rejected.");
    }

    private static void OcrMatching(CapturedFrame deathScreen, CapturedFrame gameplay)
    {
        var strategy = new OcrTextRecognitionStrategy();
        if (!strategy.IsAvailable)
        {
            Console.WriteLine("OCR check skipped: no Windows OCR language is installed.");
            return;
        }

        var rule = new RecognitionRuleProfile
        {
            Strategy = OcrTextRecognitionStrategy.Id,
            RegionId = "text",
            Phrases = new() { "YOU DIED", "GAME OVER" },
            MinimumSimilarity = 0.75
        };
        var timer = System.Diagnostics.Stopwatch.StartNew();
        var positive = strategy.Evaluate(new GameProfile(), rule, TextRegion, deathScreen);
        timer.Stop();
        var negative = strategy.Evaluate(new GameProfile(), rule, TextRegion, gameplay);
        Check(positive.IsPositive, $"OCR should read the death screen text ({positive.Details}).");
        Check(!negative.IsPositive, $"OCR should not match gameplay text ({negative.Details}).");
        Console.WriteLine($"OCR benchmark: {timer.Elapsed.TotalMilliseconds:F0} ms for a {TextRegion.ToPixelRegion(deathScreen.Width, deathScreen.Height).Width}x{TextRegion.ToPixelRegion(deathScreen.Width, deathScreen.Height).Height} region (first call includes engine start).");
    }

    private static void CheapRulesRunFirst(CapturedFrame frame)
    {
        var expensive = new CountingStrategy("expensiveTest", cost: 10, result: true);
        var cheap = new CountingStrategy("cheapTest", cost: 1, result: false);
        var mode = new RecognitionDisplayMode { MinimumWidth = 1, MinimumHeight = 1, MaximumAspectRatio = 10, MinimumAspectRatio = 0.1 };
        mode.Regions["a"] = TextRegion;
        RecognitionProfile Profile(bool requireAll) => new()
        {
            DisplayModes = new() { mode },
            Events = new()
            {
                new()
                {
                    Id = "death", Name = "Death", RequireAllRules = requireAll,
                    // Listed expensive-first on purpose: the coordinator must reorder by cost.
                    Rules = new() { new() { Strategy = "expensiveTest", RegionId = "a" }, new() { Strategy = "cheapTest", RegionId = "a" } }
                }
            }
        };

        var shortCircuit = new GameRecognitionCoordinator(new NoCapture(), new IGameRecognitionStrategy[] { expensive, cheap });
        var result = shortCircuit.EvaluateFrame(new GameProfile { Recognition = Profile(true) }, 1, frame, DateTimeOffset.UtcNow);
        Check(cheap.Calls == 1 && expensive.Calls == 0 && !result.Events[0].IsPositive,
            "With all rules required, a failing cheap rule should skip the expensive one.");
        Check(result.Rules.Count == 2 && result.Rules[1].Details.StartsWith("Skipped"),
            "Skipped rules should still be listed for diagnostics.");

        var full = new GameRecognitionCoordinator(new NoCapture(), new IGameRecognitionStrategy[] { expensive, cheap }) { ShortCircuitRules = false };
        full.EvaluateFrame(new GameProfile { Recognition = Profile(true) }, 1, frame, DateTimeOffset.UtcNow);
        Check(expensive.Calls == 1, "Diagnostics mode should evaluate every rule.");
    }

    private static void GeneratorHandlesColorlessScreens(CapturedFrame deathScreen, CapturedFrame gameplay)
    {
        // Grey text on a dark screen versus dark gameplay: no colour separates them.
        var greyDeath = Render("YOU DIED", background: Color.FromRgb(25, 25, 25), text: Color.FromRgb(140, 140, 140));
        var darkGameplay = Render("HP 100", background: Color.FromRgb(28, 28, 28), text: Color.FromRgb(120, 120, 120), fontSize: 24, textX: 40, textY: 320);
        // Without OCR (no OCR language installed): image matching is the fallback.
        var generated = new RecognitionProfileGenerator(ocr: null).Generate("Grey game", greyDeath, darkGameplay);
        var rules = generated.Events.Single().Rules;
        Check(rules.Any(rule => rule.Strategy == TemplateMatchRecognitionStrategy.Id),
            "Automatic setup should fall back to image matching when colour cannot separate the screens.");

        if (new OcrTextRecognitionStrategy().IsAvailable)
        {
            var textBased = new RecognitionProfileGenerator().Generate("Grey game", greyDeath, darkGameplay);
            var textRules = textBased.Events.Single().Rules;
            Check(textRules.Any(rule => rule.Strategy == OcrTextRecognitionStrategy.Id &&
                                        OcrTextRecognitionStrategy.PhraseSimilarity(rule.Phrases![0], "YOU DIED") > 0.8) &&
                  textBased.Events[0].RequireAllRules == textRules.Count > 1,
                "With OCR, automatic setup should look for the event's text.");
            Check(textRules.Count == 2 && textRules[0].Strategy == ColorRegionRecognitionStrategy.Id,
                "Light text should get a cheap colour gate before OCR.");
        }

        var coordinator = new GameRecognitionCoordinator(new NoCapture(), RecognitionStrategies.CreateDefault());
        var game = new GameProfile { Recognition = generated };
        Check(coordinator.EvaluateFrame(game, 1, greyDeath, DateTimeOffset.UtcNow).Events[0].IsPositive,
            "The generated profile should match the event screen.");
        Check(!coordinator.EvaluateFrame(game, 2, darkGameplay, DateTimeOffset.UtcNow).Events[0].IsPositive,
            "The generated profile should reject the normal screen.");

        // Colourful screens get colour plus image matching, both required.
        var colorful = new RecognitionProfileGenerator(ocr: null).Generate("Red game", deathScreen, gameplay);
        var colorfulRules = colorful.Events.Single().Rules;
        Check(colorfulRules.Count > 0, "Small red text on dark should still produce a profile.");
        Check(colorfulRules.Where(rule => rule.Strategy == ColorRegionRecognitionStrategy.Id)
                .All(rule => rule.SaturationMinimum >= 0.25 || (rule.HueMinimum == 0 && rule.HueMaximum == 360)),
            "A hue range without a saturation minimum would match any grey or black pixel (their hue reads as red).");

        // Regression: a desaturated screen must not produce a "red" rule that matches all grey/black pixels.
        var greyScreen = Render("WASTED", background: Color.FromRgb(90, 90, 90), text: Color.FromRgb(210, 210, 210));
        var colourful = Render("SCORE 10", background: Color.FromRgb(40, 120, 60), text: Color.FromRgb(240, 240, 240), fontSize: 24);
        var greyRules = new RecognitionProfileGenerator(ocr: null).Generate("Grey", greyScreen, colourful).Events[0].Rules;
        Check(greyRules.Where(rule => rule.Strategy == ColorRegionRecognitionStrategy.Id)
                .All(rule => rule.SaturationMinimum >= 0.25 || (rule.HueMinimum == 0 && rule.HueMaximum == 360)),
            "Grey screens should not get hue-restricted colour rules.");
    }

    private static RecognitionRuleProfile TemplateRule(CapturedFrame frame, NormalizedRegion region)
    {
        var bounds = region.ToPixelRegion(frame.Width, frame.Height);
        var (width, height) = TemplateImage.SizeFor(bounds);
        return new RecognitionRuleProfile
        {
            Strategy = TemplateMatchRecognitionStrategy.Id,
            RegionId = "text",
            TemplateWidth = width,
            TemplateHeight = height,
            TemplateData = Convert.ToBase64String(TemplateImage.Sample(frame, bounds, width, height)),
            MinimumSimilarity = 0.8
        };
    }

    private static void Validate(RecognitionRuleProfile rule)
    {
        var mode = new RecognitionDisplayMode();
        mode.Regions[rule.RegionId] = TextRegion;
        RecognitionProfileValidator.Validate(new RecognitionProfile
        {
            DisplayModes = new() { mode },
            Events = new() { new() { Id = "e", Name = "E", Rules = new() { rule } } }
        });
    }

    /// <summary>Renders a 640x360 "game screen" with text, using real fonts (like a game would).</summary>
    public static CapturedFrame Render(
        string message, Color background, Color text, double fontSize = 56,
        double? textX = null, double? textY = null, double textOffsetX = 0, double textOffsetY = 0)
    {
        CapturedFrame? frame = null;
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                const int width = 640, height = 360;
                var visual = new DrawingVisual();
                using (var context = visual.RenderOpen())
                {
                    context.DrawRectangle(new SolidColorBrush(background), null, new Rect(0, 0, width, height));
                    var formatted = new FormattedText(message, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                        new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal),
                        fontSize, new SolidColorBrush(text), 1.0);
                    var x = (textX ?? ((width - formatted.Width) / 2)) + textOffsetX;
                    var y = (textY ?? ((height - formatted.Height) / 2)) + textOffsetY;
                    context.DrawText(formatted, new Point(x, y));
                }

                var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
                bitmap.Render(visual);
                var pixels = new byte[width * height * 4];
                bitmap.CopyPixels(pixels, width * 4, 0);
                frame = new CapturedFrame(width, height, pixels);
            }
            catch (Exception exception)
            {
                failure = exception;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        return frame ?? throw new InvalidOperationException("Rendering failed.", failure);
    }

    private static CapturedFrame Adjust(CapturedFrame frame, double contrast, int brightness)
    {
        var pixels = frame.BgraPixels.ToArray();
        for (var i = 0; i < pixels.Length; i++)
        {
            if (i % 4 != 3)
            {
                pixels[i] = (byte)Math.Clamp((pixels[i] * contrast) + brightness, 0, 255);
            }
        }

        return new CapturedFrame(frame.Width, frame.Height, pixels);
    }

    private static bool Throws(Action action)
    {
        try
        {
            action();
            return false;
        }
        catch (System.IO.InvalidDataException)
        {
            return true;
        }
    }

    private static void Check(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
    }

    private sealed class NoCapture : IScreenCaptureService
    {
        public CapturedFrame CaptureWindow(IntPtr windowHandle) => throw new NotSupportedException();
    }

    private sealed class CountingStrategy : IGameRecognitionStrategy
    {
        private readonly bool _result;

        public CountingStrategy(string id, int cost, bool result)
        {
            StrategyId = id;
            Cost = cost;
            _result = result;
        }

        public string StrategyId { get; }
        public int Cost { get; }
        public int Calls { get; private set; }

        public RecognitionObservation Evaluate(GameProfile profile, RecognitionRuleProfile rule, NormalizedRegion region, CapturedFrame frame, CancellationToken cancellationToken = default)
        {
            Calls++;
            return new RecognitionObservation(_result, _result ? 1 : 0, "test");
        }
    }
}
