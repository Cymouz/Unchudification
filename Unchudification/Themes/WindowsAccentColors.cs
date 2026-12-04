using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using Windows.UI.ViewManagement;

namespace Unchudification.Themes;

/// <summary>
/// Resource dictionary holding the accent brushes, filled from the Windows accent colour
/// (Settings &gt; Personalization &gt; Colors) and kept up to date when the user changes it.
/// </summary>
/// <remarks>
/// <para>Theme.xaml merges one of these, so every window and control that uses the theme gets
/// its own copy. Styles refer to the keys with <c>DynamicResource</c>: when an entry in a
/// dictionary is replaced, WPF re-reads every DynamicResource that points at it, so open
/// windows recolour immediately. (StaticResource would keep the old brush forever.)</para>
/// <para>Like Windows 11's own dark theme, the lighter "AccentLight2" shade is used, because
/// the plain accent is often too dark to read on a dark background.</para>
/// </remarks>
public sealed class WindowsAccentColors : ResourceDictionary
{
    // Windows' default blue (AccentLight2), used if the system colour cannot be read.
    private static readonly Color Fallback = Color.FromRgb(0x60, 0xCD, 0xFF);

    // UISettings must stay alive, or its ColorValuesChanged event stops firing.
    private static readonly object Gate = new();
    private static UISettings? _settings;
    private static readonly List<WeakReference<WindowsAccentColors>> Instances = new();

    private readonly Dispatcher _dispatcher;

    public WindowsAccentColors()
    {
        _dispatcher = Dispatcher.CurrentDispatcher;
        Fill(ReadAccent());
        Register(this);
    }

    /// <summary>The accent colour currently used by the theme.</summary>
    public static Color ReadAccent() => Read(UIColorType.AccentLight2) ?? Fallback;

    /// <summary>
    /// Accent for text and small marks on the dark background: Windows' lightest shade,
    /// lightened further if needed, because a dark accent (grey, navy) would be unreadable.
    /// </summary>
    public static Color ReadAccentText() => Readable(Read(UIColorType.AccentLight3) ?? ReadAccent());

    /// <summary>Blends toward white until the colour has 4.5:1 contrast on the card colour.</summary>
    public static Color Readable(Color color)
    {
        var card = Luminance(Color.FromRgb(0x27, 0x27, 0x27));
        for (var step = 0; step < 20 && (Luminance(color) + 0.05) / (card + 0.05) < 4.5; step++)
        {
            color = Color.FromRgb(Lighten(color.R), Lighten(color.G), Lighten(color.B));
        }

        return color;

        static byte Lighten(byte value) => (byte)(value + ((255 - value) * 0.15));
    }

    private static Color? Read(UIColorType type)
    {
        try
        {
            var color = (_settings ?? new UISettings()).GetColorValue(type);
            return Color.FromRgb(color.R, color.G, color.B);
        }
        catch (Exception)
        {
            // UISettings is a Windows Runtime API; if it is unavailable use the default blue.
            return null;
        }
    }

    // Relative luminance as defined by WCAG (used for contrast ratios).
    private static double Luminance(Color color)
    {
        static double Channel(byte value)
        {
            var c = value / 255.0;
            return c <= 0.03928 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);
        }

        return (0.2126 * Channel(color.R)) + (0.7152 * Channel(color.G)) + (0.0722 * Channel(color.B));
    }

    /// <summary>Dark text on light accents, white text on dark ones (readable either way).</summary>
    public static Color TextOn(Color accent)
    {
        var luminance = Luminance(accent);
        // Pick whichever of near-black or white has the higher contrast ratio.
        var contrastWithDark = (luminance + 0.05) / (0.0103 + 0.05);
        var contrastWithWhite = 1.05 / (luminance + 0.05);
        return contrastWithDark >= contrastWithWhite ? Color.FromRgb(0x1A, 0x1A, 0x1A) : Colors.White;
    }

    private void Fill(Color accent)
    {
        this["AccentColor"] = accent;
        this["AccentBrush"] = Frozen(accent);
        // Windows 11 uses the same colour at 90% and 80% opacity for hover and pressed.
        this["AccentHoverBrush"] = Frozen(Color.FromArgb(0xE6, accent.R, accent.G, accent.B));
        this["AccentPressedBrush"] = Frozen(Color.FromArgb(0xCC, accent.R, accent.G, accent.B));
        // Translucent fill for highlighted areas such as selected capture regions.
        this["AccentFillBrush"] = Frozen(Color.FromArgb(0x33, accent.R, accent.G, accent.B));
        this["OnAccentBrush"] = Frozen(TextOn(accent));
        this["AccentTextBrush"] = Frozen(ReadAccentText());
    }

    // Frozen brushes are read-only and can be shared between threads (the tests render
    // windows on several threads).
    private static SolidColorBrush Frozen(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    private static void Register(WindowsAccentColors dictionary)
    {
        lock (Gate)
        {
            Instances.RemoveAll(reference => !reference.TryGetTarget(out _));
            Instances.Add(new WeakReference<WindowsAccentColors>(dictionary));
            if (_settings is not null)
            {
                return;
            }

            try
            {
                _settings = new UISettings();
                _settings.ColorValuesChanged += (_, _) => Refresh();
            }
            catch (Exception)
            {
                _settings = null; // No live updates; the colour read at startup stays.
            }
        }
    }

    // Called on a background thread by Windows.
    private static void Refresh()
    {
        var accent = ReadAccent();
        List<WindowsAccentColors> alive;
        lock (Gate)
        {
            alive = Instances.Select(reference => reference.TryGetTarget(out var target) ? target : null)
                             .OfType<WindowsAccentColors>()
                             .ToList();
        }

        foreach (var dictionary in alive)
        {
            if (!dictionary._dispatcher.HasShutdownStarted)
            {
                dictionary._dispatcher.BeginInvoke(() =>
                {
                    if (!Equals(dictionary["AccentColor"], accent))
                    {
                        dictionary.Fill(accent);
                    }
                });
            }
        }
    }
}
