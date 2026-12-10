using System.Globalization;
using System.Windows;
using System.Windows.Media;

namespace Inbooox.App;

/// <summary>Colore dell'app (verde ottanio, personalizzabile) applicato al tema Fluent di Windows 11.</summary>
public static class Theme
{
    public const string DefaultAccentHex = "#0E7377";

    public static readonly (string Name, string Hex)[] Presets =
    [
        ("Ottanio", "#0E7377"), ("Petrolio", "#1F5F8B"), ("Bosco", "#2F7D4F"), ("Prugna", "#7A4E9C"),
        ("Corallo", "#D2553A"), ("Senape", "#B5830F"), ("Grafite", "#56606B"),
    ];

    public static Color Accent { get; private set; } = Parse(DefaultAccentHex) ?? Colors.Teal;

    public static readonly Color[] Palette =
    [
        Color.FromRgb(0x0E, 0x73, 0x77), Color.FromRgb(0xD2, 0x5C, 0x3D), Color.FromRgb(0x5C, 0x59, 0xCC),
        Color.FromRgb(0xCC, 0x94, 0x1A), Color.FromRgb(0x40, 0x99, 0x54), Color.FromRgb(0xCC, 0x4D, 0x8C),
    ];

    public static Color PaletteColor(int index) => Palette[Math.Abs(index) % Palette.Length];

    public static Color ColorFor(string text)
    {
        var hash = 5381;
        foreach (var c in text.ToLowerInvariant()) hash = unchecked(hash * 33 + c);
        return PaletteColor(hash);
    }

    public static Color? Parse(string hex)
    {
        var h = hex.Trim().TrimStart('#');
        if (h.Length != 6 || !int.TryParse(h, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var v)) return null;
        return Color.FromRgb((byte)(v >> 16), (byte)(v >> 8), (byte)v);
    }

    public static string ToHex(Color c) => $"#{c.R:X2}{c.G:X2}{c.B:X2}";

    private static double Luminance(Color c)
    {
        static double Lin(byte v) { var x = v / 255.0; return x <= 0.03928 ? x / 12.92 : Math.Pow((x + 0.055) / 1.055, 2.4); }
        return 0.2126 * Lin(c.R) + 0.7152 * Lin(c.G) + 0.0722 * Lin(c.B);
    }

    private static Color Mix(Color a, Color b, double t) =>
        Color.FromRgb((byte)(a.R + (b.R - a.R) * t), (byte)(a.G + (b.G - a.G) * t), (byte)(a.B + (b.B - a.B) * t));

    /// <summary>Stessa tinta, schiarita o scurita finché il contrasto con lo sfondo è almeno 4.5:1.</summary>
    public static Color Readable(Color c, bool onDark)
    {
        var background = onDark ? 0.02 : 1.0;
        var result = c;
        for (var i = 0; i < 40; i++)
        {
            var l = Luminance(result);
            var ratio = onDark ? (l + 0.05) / (background + 0.05) : (background + 0.05) / (l + 0.05);
            if (ratio >= 4.5) break;
            result = Mix(result, onDark ? Colors.White : Colors.Black, 0.06);
        }
        return result;
    }

    public static bool IsDark
    {
        get
        {
            try
            {
                using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
                return key?.GetValue("AppsUseLightTheme") is int v && v == 0;
            }
            catch { return false; }
        }
    }

    /// <summary>Colore d'accento leggibile sul tema corrente, per testi e icone.</summary>
    public static Color AccentText => Readable(Accent, IsDark);

    /// <summary>Sostituisce il colore d'accento in tutte le risorse del tema Fluent.</summary>
    public static void Apply(string hex)
    {
        Accent = Parse(hex) ?? Parse(DefaultAccentHex)!.Value;
        var r = Application.Current.Resources;
        var fill = Readable(Accent, false);
        var text = AccentText;
        r["SystemAccentColor"] = fill;
        r["SystemAccentColorLight1"] = Mix(fill, Colors.White, 0.25);
        r["SystemAccentColorLight2"] = Mix(fill, Colors.White, 0.45);
        r["SystemAccentColorLight3"] = Mix(fill, Colors.White, 0.65);
        r["SystemAccentColorDark1"] = Mix(fill, Colors.Black, 0.2);
        r["SystemAccentColorDark2"] = Mix(fill, Colors.Black, 0.4);
        r["SystemAccentColorDark3"] = Mix(fill, Colors.Black, 0.6);
        r["AccentFillColorDefaultBrush"] = new SolidColorBrush(fill);
        r["AccentFillColorSecondaryBrush"] = new SolidColorBrush(Mix(fill, Colors.White, 0.1));
        r["AccentFillColorTertiaryBrush"] = new SolidColorBrush(Mix(fill, Colors.White, 0.2));
        r["AccentTextFillColorPrimaryBrush"] = new SolidColorBrush(text);
        r["AccentTextFillColorSecondaryBrush"] = new SolidColorBrush(text);
        r["InbooxAccentBrush"] = new SolidColorBrush(text);
        r["InbooxAccentFillBrush"] = new SolidColorBrush(fill);
        r["InbooxAccentSoftBrush"] = new SolidColorBrush(Color.FromArgb(0x26, fill.R, fill.G, fill.B));
    }
}
