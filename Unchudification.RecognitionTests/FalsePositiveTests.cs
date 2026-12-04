using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Unchudification.Models;
using Unchudification.Services;

/// <summary>
/// Synthetic "game" screens for checking automatic setup against false triggers: each death
/// screen style is set up from one death and one gameplay screenshot (as a user would), then
/// must recognise deaths in other places and ignore a library of ordinary screens that are
/// easy to confuse (red damage vignettes, sunsets, pause menus, loading screens, flashes).
/// </summary>
static class FalsePositiveTests
{
    public static void Run()
    {
        var results = new List<string>();
        var failures = new List<string>();
        foreach (var style in DeathStyles())
        {
            var normals = NormalScreens(style.World).ToList();
            var profile = new GameProfile
            {
                Name = style.Name,
                Recognition = new RecognitionProfileGenerator().Generate(style.Name, style.Death(0), normals[0].Frame)
            };
            var kinds = string.Join(" + ", profile.Recognition.Events[0].Rules.Select(rule => rule.Strategy));

            var missed = Enumerable.Range(1, 4).Count(seed => !IsPositive(profile, style.Death(seed)));
            if (Environment.GetEnvironmentVariable("UNCHUD_FP_DEBUG") == "1")
            {
                var ocr = new OcrTextRecognitionStrategy();
                var all = new NormalizedRegion { X = 0, Y = 0, Width = 1, Height = 1 };
                Console.WriteLine($"[{style.Name}] death OCR: {string.Join(" | ", ocr.TryReadLines(style.Death(0), all).Select(line => $"{line.Text}@{line.Bounds}"))}");
                Console.WriteLine($"[{style.Name}] normal OCR: {string.Join(" | ", ocr.TryReadLines(normals[0].Frame, all).Select(line => line.Text))}");
                var dump = Environment.GetEnvironmentVariable("UNCHUD_FP_DUMP");
                if (!string.IsNullOrEmpty(dump))
                {
                    SavePng(style.Death(2), System.IO.Path.Combine(dump, style.Name.Replace(' ', '-') + "-death2.png"));
                }

                foreach (var seed in Enumerable.Range(1, 4))
                {
                    var result = new GameRecognitionCoordinator(new NoCapture(), RecognitionStrategies.CreateDefault()) { ShortCircuitRules = false }
                        .EvaluateFrame(profile, 1, style.Death(seed), DateTimeOffset.UtcNow);
                    Console.WriteLine($"[{style.Name}] death {seed}: {string.Join(" / ", result.Rules.Select(rule => rule.Details))}");
                }
            }

            var timer = System.Diagnostics.Stopwatch.StartNew();
            var falseTriggers = normals.Skip(1).Where(normal => IsPositive(profile, normal.Frame)).Select(normal => normal.Name).ToList();
            var normalCost = timer.Elapsed.TotalMilliseconds / (normals.Count - 1);
            results.Add($"  {style.Name,-15} {kinds,-26} missed {missed}/4 deaths, false triggers {falseTriggers.Count}/{normals.Count - 1}, {normalCost:F1} ms per normal sample" +
                        (falseTriggers.Count > 0 ? $" ({string.Join(", ", falseTriggers)})" : string.Empty));
            if (missed > 0)
            {
                failures.Add($"{style.Name}: missed {missed} of 4 deaths in other places");
            }

            if (falseTriggers.Count > 0)
            {
                failures.Add($"{style.Name}: triggered on {string.Join(", ", falseTriggers)}");
            }
        }

        Console.WriteLine("False-trigger library (single samples; live recognition also needs 2 positive samples in a row):");
        results.ForEach(Console.WriteLine);
        if (failures.Count > 0)
        {
            throw new InvalidOperationException("False-trigger checks failed: " + string.Join("; ", failures));
        }
    }

    private static bool IsPositive(GameProfile profile, CapturedFrame frame) =>
        new GameRecognitionCoordinator(new NoCapture(), RecognitionStrategies.CreateDefault())
            .EvaluateFrame(profile, 1, frame, DateTimeOffset.UtcNow).Events[0].IsPositive;

    private sealed record DeathStyle(string Name, World World, Func<int, CapturedFrame> Death);

    private sealed record World(Color Ground, Color Sky, Color[] Props);

    private static readonly World Forest = new(Color.FromRgb(52, 78, 40), Color.FromRgb(120, 160, 200),
        new[] { Color.FromRgb(90, 60, 30), Color.FromRgb(30, 110, 40), Color.FromRgb(140, 140, 130) });

    private static readonly World Desert = new(Color.FromRgb(190, 150, 90), Color.FromRgb(230, 180, 120),
        new[] { Color.FromRgb(150, 90, 50), Color.FromRgb(200, 120, 60), Color.FromRgb(100, 70, 40) });

    private static readonly World City = new(Color.FromRgb(70, 70, 80), Color.FromRgb(40, 50, 80),
        new[] { Color.FromRgb(200, 40, 40), Color.FromRgb(230, 200, 60), Color.FromRgb(90, 90, 110) });

    private static IEnumerable<DeathStyle> DeathStyles()
    {
        // Dark-souls-like: scene fades dark, red serif-ish text across a black band.
        yield return new DeathStyle("Red banner", Forest, seed => Render(Forest, seed, dim: 0.45,
            band: Color.FromArgb(200, 0, 0, 0), title: "YOU DIED", titleColor: Color.FromRgb(160, 20, 20), titleSize: 64));
        // Arcade: hard cut to black, white text.
        yield return new DeathStyle("Black cut", Desert, seed => Render(Desert, seed, dim: 0.0,
            title: "GAME OVER", titleColor: Colors.White, titleSize: 60, subtitle: seed % 2 == 0 ? "Press any key" : "Continue? 9"));
        // Open-world: desaturated scene, grey text, no colour cue at all.
        yield return new DeathStyle("Grey wasted", City, seed => Render(City, seed, dim: 0.8, desaturate: true,
            title: "WASTED", titleColor: Color.FromRgb(210, 210, 210), titleSize: 72));
        // Shooter: red text over a red-tinted scene with menu options.
        yield return new DeathStyle("Mission failed", Desert, seed => Render(Desert, seed, dim: 0.6, tint: Color.FromArgb(90, 150, 0, 0),
            title: "MISSION FAILED", titleColor: Color.FromRgb(220, 40, 30), titleSize: 52, subtitle: "Retry checkpoint     Quit"));
    }

    private static IEnumerable<(string Name, CapturedFrame Frame)> NormalScreens(World world)
    {
        yield return ("gameplay", Render(world, 100, hud: true));
        yield return ("other place", Render(world, 101, hud: true));
        yield return ("third place", Render(world, 102, hud: true));
        yield return ("dark cave", Render(world, 103, dim: 0.12, hud: true));
        yield return ("low-health vignette", Render(world, 104, hud: true, vignette: Color.FromArgb(200, 170, 0, 0)));
        yield return ("sunset", Render(world, 105, hud: true, tint: Color.FromArgb(130, 230, 70, 20)));
        yield return ("pause menu", Render(world, 106, dim: 0.4, title: "PAUSED", titleColor: Colors.White, titleSize: 56, subtitle: "Resume     Options     Quit"));
        yield return ("loading", Render(world, 107, dim: 0.0, corner: "LOADING..."));
        yield return ("explosion flash", Render(world, 108, hud: true, tint: Color.FromArgb(210, 255, 230, 170)));
        yield return ("map", Render(world, 109, dim: 0.2, tint: Color.FromArgb(160, 20, 40, 90), title: "MAP", titleColor: Color.FromRgb(200, 220, 255), titleSize: 30, titleY: 20));
        yield return ("checkpoint text", Render(world, 110, hud: true, title: "CHECKPOINT REACHED", titleColor: Colors.White, titleSize: 30, titleY: 60));
        yield return ("red enemy close-up", Render(world, 111, hud: true, bigProp: Color.FromRgb(170, 25, 25)));
    }

    /// <summary>Renders a 640x360 frame: sky, ground, seeded props, then overlays and text.</summary>
    private static CapturedFrame Render(
        World world, int seed, double dim = 1, bool desaturate = false, Color? tint = null, Color? vignette = null,
        Color? band = null, string? title = null, Color? titleColor = null, double titleSize = 48, double? titleY = null,
        string? subtitle = null, string? corner = null, bool hud = false, Color? bigProp = null)
    {
        CapturedFrame? frame = null;
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                const int width = 640, height = 360;
                var random = new Random(seed);
                var scene = new DrawingVisual();
                using (var context = scene.RenderOpen())
                {
                    var horizon = 140 + random.Next(60);
                    context.DrawRectangle(new LinearGradientBrush(world.Sky, Lerp(world.Sky, Colors.White, 0.3), 90), null, new Rect(0, 0, width, horizon));
                    context.DrawRectangle(new LinearGradientBrush(world.Ground, Lerp(world.Ground, Colors.Black, 0.4), 90), null, new Rect(0, horizon, width, height - horizon));
                    for (var i = 0; i < 25; i++)
                    {
                        var color = world.Props[random.Next(world.Props.Length)];
                        var w = 20 + random.Next(120);
                        var h = 20 + random.Next(140);
                        var x = random.Next(-40, width);
                        var y = horizon - h + random.Next(height - horizon + 40);
                        var brush = new SolidColorBrush(Lerp(color, Colors.Black, random.NextDouble() * 0.4));
                        if (i % 2 == 0)
                        {
                            context.DrawRectangle(brush, null, new Rect(x, y, w, h));
                        }
                        else
                        {
                            context.DrawEllipse(brush, null, new Point(x, y), w / 2.0, h / 2.0);
                        }
                    }

                    if (bigProp is { } prop)
                    {
                        context.DrawEllipse(new SolidColorBrush(prop), null, new Point(330, 190), 170, 140);
                    }
                }

                var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
                bitmap.Render(scene);
                var pixels = new byte[width * height * 4];
                bitmap.CopyPixels(pixels, width * 4, 0);
                for (var i = 0; i < pixels.Length; i += 4)
                {
                    if (desaturate)
                    {
                        var grey = (byte)((0.114 * pixels[i]) + (0.587 * pixels[i + 1]) + (0.299 * pixels[i + 2]));
                        pixels[i] = pixels[i + 1] = pixels[i + 2] = grey;
                    }

                    for (var c = 0; c < 3; c++)
                    {
                        pixels[i + c] = (byte)(pixels[i + c] * dim);
                    }
                }

                var scenePicture = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, pixels, width * 4);
                var composed = new DrawingVisual();
                using (var context = composed.RenderOpen())
                {
                    context.DrawImage(scenePicture, new Rect(0, 0, width, height));
                    if (tint is { } tintColor)
                    {
                        context.DrawRectangle(new SolidColorBrush(tintColor), null, new Rect(0, 0, width, height));
                    }

                    if (vignette is { } edge)
                    {
                        var brush = new RadialGradientBrush(Colors.Transparent, edge) { RadiusX = 0.75, RadiusY = 0.75 };
                        brush.GradientStops[0].Offset = 0.55;
                        context.DrawRectangle(brush, null, new Rect(0, 0, width, height));
                    }

                    if (band is { } bandColor)
                    {
                        context.DrawRectangle(new SolidColorBrush(bandColor), null, new Rect(0, 130, width, 100));
                    }

                    var face = new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal);
                    void Text(string text, Color color, double size, double? x, double y)
                    {
                        var formatted = new FormattedText(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, face, size, new SolidColorBrush(color), 1.0);
                        context.DrawText(formatted, new Point(x ?? ((width - formatted.Width) / 2), y));
                    }

                    if (hud)
                    {
                        Text($"HP {60 + random.Next(40)}", Colors.White, 18, 16, 326);
                        Text($"{random.Next(5, 30)} / 90", Colors.White, 18, 560, 326);
                        context.DrawRectangle(new SolidColorBrush(Color.FromRgb(200, 30, 30)), null, new Rect(80, 332, 120 + random.Next(60), 10));
                    }

                    if (title is not null)
                    {
                        Text(title, titleColor ?? Colors.White, titleSize, null, titleY ?? (180 - (titleSize * 0.7)));
                    }

                    if (subtitle is not null)
                    {
                        Text(subtitle, Color.FromRgb(200, 200, 200), 20, null, 250);
                    }

                    if (corner is not null)
                    {
                        Text(corner, Color.FromRgb(220, 220, 220), 20, 500, 320);
                    }
                }

                var final = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
                final.Render(composed);
                final.CopyPixels(pixels, width * 4, 0);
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

    private static void SavePng(CapturedFrame frame, string path)
    {
        var thread = new Thread(() =>
        {
            var source = BitmapSource.Create(frame.Width, frame.Height, 96, 96, PixelFormats.Bgra32, null, frame.BgraPixels.ToArray(), frame.Width * 4);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(source));
            using var stream = System.IO.File.Create(path);
            encoder.Save(stream);
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
    }

    private static Color Lerp(Color from, Color to, double amount) => Color.FromRgb(
        (byte)(from.R + ((to.R - from.R) * amount)),
        (byte)(from.G + ((to.G - from.G) * amount)),
        (byte)(from.B + ((to.B - from.B) * amount)));

    private sealed class NoCapture : IScreenCaptureService
    {
        public CapturedFrame CaptureWindow(IntPtr windowHandle) => throw new NotSupportedException();
    }
}
