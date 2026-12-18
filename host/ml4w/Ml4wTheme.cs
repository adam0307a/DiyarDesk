// ML4W OS / Quickshell-inspired palettes, vector icons, glass styling, and custom UI controls
// for DiyarDesk's ML4W desktop shell. Strictly C# 5 compatible (.NET Framework 4.x csc.exe).

#if HAS_WPF_VIDEO
using System;
using System.Collections.Generic;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Shapes;

sealed class Ml4wPalette
{
    public string Id;
    public string Name;
    public bool IsLight;

    public Color BgBase;
    public Color BgElevated;
    public Color BgControl;
    public Color BgHover;
    public Color Accent;
    public Color AccentStrong;
    public Color OnAccent;
    public Color Border;
    public Color Text;
    public Color TextMuted;
    public Color Error;
    public Color Success;
    public Color Warn;
    public Color[] TermDots;

    public static readonly string[] SchemeIds =
    {
        "ml4w", "dynamic", "catppuccin", "tokyonight", "nord", "gruvbox", "emerald", "rose", "light"
    };

    public static readonly string[] SchemeLabels =
    {
        "ML4W Cyan", "Dynamic Wallpaper", "Catppuccin Mocha", "Tokyo Night", "Nord Frost", "Gruvbox Dark", "Emerald Mint", "Rose Pine", "ML4W Light"
    };

    public static Color Hex(string h)
    {
        if (string.IsNullOrEmpty(h)) return Colors.Black;
        if (h[0] == '#') h = h.Substring(1);
        if (h.Length != 6) return Colors.Black;
        byte r = Convert.ToByte(h.Substring(0, 2), 16);
        byte g = Convert.ToByte(h.Substring(2, 2), 16);
        byte b = Convert.ToByte(h.Substring(4, 2), 16);
        return Color.FromRgb(r, g, b);
    }

    public static SolidColorBrush Brush(Color c)
    {
        var b = new SolidColorBrush(c);
        b.Freeze();
        return b;
    }

    public static SolidColorBrush Brush(Color c, double alpha)
    {
        byte a = (byte)Math.Max(0, Math.Min(255, (int)Math.Round(alpha * 255.0)));
        var b = new SolidColorBrush(Color.FromArgb(a, c.R, c.G, c.B));
        b.Freeze();
        return b;
    }

    public static Color Blend(Color a, Color b, double t)
    {
        double k = Math.Max(0.0, Math.Min(1.0, t));
        return Color.FromRgb(
            (byte)Math.Round(a.R + (b.R - a.R) * k),
            (byte)Math.Round(a.G + (b.G - a.G) * k),
            (byte)Math.Round(a.B + (b.B - a.B) * k));
    }

    public static System.Windows.Media.Brush MakePanelBackground(Ml4wPalette p, double opacity, bool blur)
    {
        double op = Math.Max(0.18, Math.Min(1.0, opacity));
        if (!blur) return Brush(p.BgBase, op);

        double topAlpha = Math.Min(1.0, op + 0.07);
        double botAlpha = Math.Max(0.15, op - 0.03);
        Color cTop = Blend(p.BgBase, p.BgElevated, 0.55);
        Color cBot = p.BgBase;
        byte aTop = (byte)Math.Max(0, Math.Min(255, (int)Math.Round(topAlpha * 255.0)));
        byte aBot = (byte)Math.Max(0, Math.Min(255, (int)Math.Round(botAlpha * 255.0)));
        var lg = new LinearGradientBrush(
            Color.FromArgb(aTop, cTop.R, cTop.G, cTop.B),
            Color.FromArgb(aBot, cBot.R, cBot.G, cBot.B),
            new Point(0, 0), new Point(0, 1));
        lg.Freeze();
        return lg;
    }

    public static SolidColorBrush MakePanelBorder(Ml4wPalette p, double opacity, bool transparentBorder)
    {
        if (transparentBorder)
        {
            double a = Math.Max(0.06, Math.Min(0.24, 0.08 + opacity * 0.14));
            return Brush(p.Border, a);
        }
        double crispAlpha = p.IsLight ? 0.55 : 0.65;
        return Brush(p.Border, crispAlpha);
    }

    public static Effect MakePanelShadow(Ml4wPalette p, bool blur)
    {
        if (!blur) return null;
        return new DropShadowEffect
        {
            Color = p.IsLight ? Color.FromRgb(18, 28, 34) : Colors.Black,
            BlurRadius = 22,
            ShadowDepth = 4,
            Opacity = p.IsLight ? 0.22 : 0.52
        };
    }

    public static Ml4wPalette GetById(string id, System.Drawing.Color dynamicSeed)
    {
        string key = (id ?? "ml4w").Trim().ToLowerInvariant();
        if (key == "dynamic") return BuildDynamic(dynamicSeed, false);
        if (key == "catppuccin")
        {
            return new Ml4wPalette
            {
                Id = "catppuccin", Name = "Catppuccin Mocha", IsLight = false,
                BgBase = Hex("#11111b"), BgElevated = Hex("#181825"), BgControl = Hex("#24273a"), BgHover = Hex("#313244"),
                Accent = Hex("#cba6f7"), AccentStrong = Hex("#b4befe"), OnAccent = Hex("#11111b"),
                Border = Hex("#94e2d5"), Text = Hex("#cdd6f4"), TextMuted = Hex("#a6adc8"),
                Error = Hex("#f38ba8"), Success = Hex("#a6e3a1"), Warn = Hex("#f9e2af"),
                TermDots = new Color[] { Hex("#f38ba8"), Hex("#fab387"), Hex("#f9e2af"), Hex("#a6e3a1"), Hex("#94e2d5"), Hex("#89b4fa"), Hex("#cba6f7"), Hex("#cdd6f4") }
            };
        }
        if (key == "tokyonight")
        {
            return new Ml4wPalette
            {
                Id = "tokyonight", Name = "Tokyo Night", IsLight = false,
                BgBase = Hex("#101018"), BgElevated = Hex("#16161e"), BgControl = Hex("#1f2335"), BgHover = Hex("#292e42"),
                Accent = Hex("#7dcfff"), AccentStrong = Hex("#7aa2f7"), OnAccent = Hex("#101018"),
                Border = Hex("#7aa2f7"), Text = Hex("#c0caf5"), TextMuted = Hex("#8390c2"),
                Error = Hex("#f7768e"), Success = Hex("#9ece6a"), Warn = Hex("#e0af68"),
                TermDots = new Color[] { Hex("#f7768e"), Hex("#ff9e64"), Hex("#e0af68"), Hex("#9ece6a"), Hex("#73daca"), Hex("#7dcfff"), Hex("#bb9af7"), Hex("#c0caf5") }
            };
        }
        if (key == "nord")
        {
            return new Ml4wPalette
            {
                Id = "nord", Name = "Nord Frost", IsLight = false,
                BgBase = Hex("#1b1f27"), BgElevated = Hex("#242933"), BgControl = Hex("#2e3440"), BgHover = Hex("#3b4252"),
                Accent = Hex("#88c0d0"), AccentStrong = Hex("#8fbcbb"), OnAccent = Hex("#1b1f27"),
                Border = Hex("#81a1c1"), Text = Hex("#eceff4"), TextMuted = Hex("#9aa7bc"),
                Error = Hex("#bf616a"), Success = Hex("#a3be8c"), Warn = Hex("#ebcb8b"),
                TermDots = new Color[] { Hex("#bf616a"), Hex("#d08770"), Hex("#ebcb8b"), Hex("#a3be8c"), Hex("#8fbcbb"), Hex("#88c0d0"), Hex("#b48ead"), Hex("#eceff4") }
            };
        }
        if (key == "gruvbox")
        {
            return new Ml4wPalette
            {
                Id = "gruvbox", Name = "Gruvbox Dark", IsLight = false,
                BgBase = Hex("#141617"), BgElevated = Hex("#1d2021"), BgControl = Hex("#282828"), BgHover = Hex("#3c3836"),
                Accent = Hex("#fabd2f"), AccentStrong = Hex("#fe8019"), OnAccent = Hex("#141617"),
                Border = Hex("#d79921"), Text = Hex("#ebdbb2"), TextMuted = Hex("#a89984"),
                Error = Hex("#fb4934"), Success = Hex("#b8bb26"), Warn = Hex("#fabd2f"),
                TermDots = new Color[] { Hex("#fb4934"), Hex("#fe8019"), Hex("#fabd2f"), Hex("#b8bb26"), Hex("#8ec07c"), Hex("#83a598"), Hex("#d3869b"), Hex("#ebdbb2") }
            };
        }
        if (key == "emerald")
        {
            return new Ml4wPalette
            {
                Id = "emerald", Name = "Emerald Mint", IsLight = false,
                BgBase = Hex("#09110e"), BgElevated = Hex("#0f1a16"), BgControl = Hex("#162620"), BgHover = Hex("#20362e"),
                Accent = Hex("#6ee7b7"), AccentStrong = Hex("#34d399"), OnAccent = Hex("#062016"),
                Border = Hex("#4ade80"), Text = Hex("#e1f5ec"), TextMuted = Hex("#88b39f"),
                Error = Hex("#f87171"), Success = Hex("#4ade80"), Warn = Hex("#fbbf24"),
                TermDots = new Color[] { Hex("#f87171"), Hex("#fb923c"), Hex("#fbbf24"), Hex("#4ade80"), Hex("#34d399"), Hex("#2dd4bf"), Hex("#38bdf8"), Hex("#e1f5ec") }
            };
        }
        if (key == "rose")
        {
            return new Ml4wPalette
            {
                Id = "rose", Name = "Rose Pine", IsLight = false,
                BgBase = Hex("#161420"), BgElevated = Hex("#1f1d2e"), BgControl = Hex("#26233a"), BgHover = Hex("#332f4d"),
                Accent = Hex("#ebbcba"), AccentStrong = Hex("#c4a7e7"), OnAccent = Hex("#161420"),
                Border = Hex("#ebbcba"), Text = Hex("#e0def4"), TextMuted = Hex("#908caa"),
                Error = Hex("#eb6f92"), Success = Hex("#9ccfd8"), Warn = Hex("#f6c177"),
                TermDots = new Color[] { Hex("#eb6f92"), Hex("#f6c177"), Hex("#ebbcba"), Hex("#31748f"), Hex("#9ccfd8"), Hex("#c4a7e7"), Hex("#e0def4"), Hex("#908caa") }
            };
        }
        if (key == "light")
        {
            return new Ml4wPalette
            {
                Id = "light", Name = "ML4W Light", IsLight = true,
                BgBase = Hex("#f4f9fa"), BgElevated = Hex("#ffffff"), BgControl = Hex("#e5f0f2"), BgHover = Hex("#d5e6ea"),
                Accent = Hex("#0891b2"), AccentStrong = Hex("#0e7490"), OnAccent = Hex("#ffffff"),
                Border = Hex("#0891b2"), Text = Hex("#0f1f24"), TextMuted = Hex("#4b666d"),
                Error = Hex("#dc2626"), Success = Hex("#16a34a"), Warn = Hex("#d97706"),
                TermDots = new Color[] { Hex("#dc2626"), Hex("#ea580c"), Hex("#d97706"), Hex("#16a34a"), Hex("#0d9488"), Hex("#0891b2"), Hex("#7c3aed"), Hex("#0f1f24") }
            };
        }
        // Default: ML4W Cyan (matches reference screenshot)
        return new Ml4wPalette
        {
            Id = "ml4w", Name = "ML4W Cyan", IsLight = false,
            BgBase = Hex("#0b1113"), BgElevated = Hex("#111a1d"), BgControl = Hex("#172327"), BgHover = Hex("#1f2f35"),
            Accent = Hex("#7be8e8"), AccentStrong = Hex("#45d8d8"), OnAccent = Hex("#071315"),
            Border = Hex("#5ed4d4"), Text = Hex("#eaf6f6"), TextMuted = Hex("#8ba5aa"),
            Error = Hex("#f87171"), Success = Hex("#4ade80"), Warn = Hex("#fbbf24"),
            TermDots = new Color[] { Hex("#f87171"), Hex("#fb923c"), Hex("#fbbf24"), Hex("#4ade80"), Hex("#7be8e8"), Hex("#60a5fa"), Hex("#c084fc"), Hex("#eaf6f6") }
        };
    }

    public static Ml4wPalette BuildDynamic(System.Drawing.Color seed, bool lightMode)
    {
        double h, s, l;
        RgbToHsl(seed.R, seed.G, seed.B, out h, out s, out l);
        double sat = Math.Max(0.32, Math.Min(0.86, s));
        Color accent = HslColor(h, Math.Max(0.62, sat), lightMode ? 0.36 : 0.72);
        Color accentStrong = HslColor((h + 14.0) % 360.0, Math.Max(0.66, sat), lightMode ? 0.30 : 0.62);
        Color border = HslColor(h, Math.Max(0.55, sat), lightMode ? 0.38 : 0.64);
        return new Ml4wPalette
        {
            Id = "dynamic",
            Name = "Dynamic Wallpaper",
            IsLight = lightMode,
            BgBase = lightMode ? HslColor(h, 0.16, 0.96) : HslColor(h, Math.Min(0.24, sat * 0.36), 0.06),
            BgElevated = lightMode ? HslColor(h, 0.12, 0.99) : HslColor(h, Math.Min(0.22, sat * 0.34), 0.095),
            BgControl = lightMode ? HslColor(h, 0.18, 0.91) : HslColor(h, Math.Min(0.20, sat * 0.32), 0.135),
            BgHover = lightMode ? HslColor(h, 0.22, 0.85) : HslColor(h, Math.Min(0.22, sat * 0.34), 0.18),
            Accent = accent,
            AccentStrong = accentStrong,
            OnAccent = lightMode ? Colors.White : HslColor(h, 0.45, 0.08),
            Border = border,
            Text = lightMode ? HslColor(h, 0.28, 0.12) : HslColor(h, 0.18, 0.94),
            TextMuted = lightMode ? HslColor(h, 0.16, 0.40) : HslColor(h, 0.14, 0.62),
            Error = Hex("#f87171"),
            Success = Hex("#4ade80"),
            Warn = Hex("#fbbf24"),
            TermDots = new Color[]
            {
                Hex("#f87171"), Hex("#fb923c"), Hex("#fbbf24"), Hex("#4ade80"),
                accent, accentStrong, HslColor((h + 210.0) % 360.0, 0.65, 0.72),
                lightMode ? Hex("#0f1f24") : Hex("#eaf6f6")
            }
        };
    }

    public static System.Drawing.Color ExtractDominantColor(string imagePath)
    {
        if (string.IsNullOrEmpty(imagePath) || !File.Exists(imagePath))
            return System.Drawing.Color.FromArgb(123, 232, 232);
        try
        {
            using (var src = new System.Drawing.Bitmap(imagePath))
            using (var small = new System.Drawing.Bitmap(src, 24, 24))
            {
                long rSum = 0, gSum = 0, bSum = 0, weightSum = 0;
                for (int y = 0; y < small.Height; y++)
                {
                    for (int x = 0; x < small.Width; x++)
                    {
                        System.Drawing.Color c = small.GetPixel(x, y);
                        int maxC = Math.Max(c.R, Math.Max(c.G, c.B));
                        int minC = Math.Min(c.R, Math.Min(c.G, c.B));
                        int sat = maxC - minC;
                        int lum = (c.R + c.G + c.B) / 3;
                        int w = 1 + (sat * sat) / 64;
                        if (lum < 25 || lum > 235) w = Math.Max(1, w / 4);
                        rSum += (long)c.R * w;
                        gSum += (long)c.G * w;
                        bSum += (long)c.B * w;
                        weightSum += w;
                    }
                }
                if (weightSum <= 0) return System.Drawing.Color.FromArgb(123, 232, 232);
                return System.Drawing.Color.FromArgb(
                    (int)Math.Max(0, Math.Min(255, rSum / weightSum)),
                    (int)Math.Max(0, Math.Min(255, gSum / weightSum)),
                    (int)Math.Max(0, Math.Min(255, bSum / weightSum)));
            }
        }
        catch { return System.Drawing.Color.FromArgb(123, 232, 232); }
    }

    static void RgbToHsl(byte rByte, byte gByte, byte bByte, out double h, out double s, out double l)
    {
        double r = rByte / 255.0, g = gByte / 255.0, b = bByte / 255.0;
        double max = Math.Max(r, Math.Max(g, b));
        double min = Math.Min(r, Math.Min(g, b));
        l = (max + min) * 0.5;
        double d = max - min;
        if (d < 1e-6) { h = 180.0; s = 0.0; return; }
        s = l > 0.5 ? d / (2.0 - max - min) : d / (max + min);
        if (max == r) h = ((g - b) / d + (g < b ? 6.0 : 0.0)) * 60.0;
        else if (max == g) h = ((b - r) / d + 2.0) * 60.0;
        else h = ((r - g) / d + 4.0) * 60.0;
    }

    static Color HslColor(double h, double s, double l)
    {
        double c = (1.0 - Math.Abs(2.0 * l - 1.0)) * s;
        double x = c * (1.0 - Math.Abs(((h / 60.0) % 2.0) - 1.0));
        double m = l - c * 0.5;
        double r = 0, g = 0, b = 0;
        if (h < 60) { r = c; g = x; }
        else if (h < 120) { r = x; g = c; }
        else if (h < 180) { g = c; b = x; }
        else if (h < 240) { g = x; b = c; }
        else if (h < 300) { r = x; b = c; }
        else { r = c; b = x; }
        return Color.FromRgb(
            (byte)Math.Max(0, Math.Min(255, (int)Math.Round((r + m) * 255.0))),
            (byte)Math.Max(0, Math.Min(255, (int)Math.Round((g + m) * 255.0))),
            (byte)Math.Max(0, Math.Min(255, (int)Math.Round((b + m) * 255.0))));
    }
}

static class Ml4wIcons
{
    static readonly Dictionary<string, string> Paths = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        { "grid_apps", "M4,4 L9,4 L9,9 L4,9 Z M10.5,4 L13.5,4 L13.5,9 L10.5,9 Z M15,4 L20,4 L20,9 L15,9 Z M4,10.5 L9,10.5 L9,13.5 L4,13.5 Z M10.5,10.5 L13.5,10.5 L13.5,13.5 L10.5,13.5 Z M15,10.5 L20,10.5 L20,13.5 L15,13.5 Z M4,15 L9,15 L9,20 L4,20 Z M10.5,15 L13.5,15 L13.5,20 L10.5,20 Z M15,15 L20,15 L20,20 L15,20 Z" },
        { "wallpaper", "M3,5 L21,5 L21,19 L3,19 Z M6,16 L10,11 L13.5,14.5 L16.5,10.5 L19,16 Z M8.5,9 A1.2,1.2 0 1 1 8.49,9" },
        { "search", "M10.5,4 C14.1,4 17,6.9 17,10.5 C17,14.1 14.1,17 10.5,17 C6.9,17 4,14.1 4,10.5 C4,6.9 6.9,4 10.5,4 Z M15.2,15.2 L20,20" },
        { "settings", "M12,8.5 C13.9,8.5 15.5,10.1 15.5,12 C15.5,13.9 13.9,15.5 12,15.5 C10.1,15.5 8.5,13.9 8.5,12 C8.5,10.1 10.1,8.5 12,8.5 Z M12,3 L12,5.5 M12,18.5 L12,21 M3,12 L5.5,12 M18.5,12 L21,12 M5.6,5.6 L7.4,7.4 M16.6,16.6 L18.4,18.4 M18.4,5.6 L16.6,7.4 M7.4,16.6 L5.6,18.4" },
        { "folder", "M3,6 L9,6 L11,8 L21,8 L21,19 L3,19 Z" },
        { "refresh", "M4,12 C4,7.6 7.6,4 12,4 C15.2,4 18,5.9 19.3,8.7 M20,4 L20,9 L15,9 M20,12 C20,16.4 16.4,20 12,20 C8.8,20 6,18.1 4.7,15.3" },
        { "random", "M16,3 L21,3 L21,8 M4,20 L21,3 M21,16 L21,21 L16,21 M15,15 L21,21 M4,4 L9,9" },
        { "sun", "M12,7 C14.8,7 17,9.2 17,12 C17,14.8 14.8,17 12,17 C9.2,17 7,14.8 7,12 C7,9.2 9.2,7 12,7 Z M12,2 L12,4 M12,20 L12,22 M2,12 L4,12 M20,12 L22,12 M5,5 L6.5,6.5 M17.5,17.5 L19,19 M19,5 L17.5,6.5 M6.5,17.5 L5,19" },
        { "moon", "M15,4 C10.5,4.5 7,8.4 7,13 C7,17.9 11.1,21.5 16,20.8 C13.2,19.6 11.5,16.8 11.5,13.6 C11.5,9.8 13.7,6.5 17,5 C16.3,4.3 15.7,4 15,4 Z" },
        { "contrast", "M12,3 C17,3 21,7 21,12 C21,17 17,21 12,21 C7,21 3,17 3,12 C3,7 7,3 12,3 Z M12,3 L12,21" },
        { "palette", "M12,3 C7,3 3,6.8 3,11.5 C3,14.5 5.4,16.5 8,16.5 L10,16.5 C10.8,16.5 11.4,17.2 11.2,18 C11,19.1 11.8,20.5 13.2,20.5 C17.5,20.5 21,16.5 21,11.8 C21,6.8 17,3 12,3 Z" },
        { "camera", "M4,7 L8,7 L10,4 L14,4 L16,7 L20,7 L20,19 L4,19 Z M12,10 C13.9,10 15.5,11.6 15.5,13.5 C15.5,15.4 13.9,17 12,17 C10.1,17 8.5,15.4 8.5,13.5 C8.5,11.6 10.1,10 12,10 Z" },
        { "keyboard", "M3,6 L21,6 L21,18 L3,18 Z M6,10 L8,10 M10,10 L12,10 M14,10 L16,10 M18,10 L18,10 M7,14 L17,14" },
        { "volume_high", "M3,9 L3,15 L7,15 L12,20 L12,4 L7,9 Z M15,8 C17,9.5 17,14.5 15,16 M18,5.5 C21.5,8.5 21.5,15.5 18,18.5" },
        { "volume_low", "M3,9 L3,15 L7,15 L12,20 L12,4 L7,9 Z M15,9 C16.8,10.2 16.8,13.8 15,15" },
        { "volume_mute", "M3,9 L3,15 L7,15 L12,20 L12,4 L7,9 Z M16,9 L21,14 M21,9 L16,14" },
        { "mic", "M12,3 C10.3,3 9,4.3 9,6 L9,12 C9,13.7 10.3,15 12,15 C13.7,15 15,13.7 15,12 L15,6 C15,4.3 13.7,3 12,3 Z M6,11 C6,14.3 8.7,17 12,17 C15.3,17 18,14.3 18,11 M12,17 L12,21 M9,21 L15,21" },
        { "mic_off", "M12,3 C10.3,3 9,4.3 9,6 L9,12 C9,13.7 10.3,15 12,15 M6,11 C6,14.3 8.7,17 12,17 M4,4 L20,20 M12,17 L12,21" },
        { "wifi", "M2,9 C7.5,4 16.5,4 22,9 M5.5,12.5 C9,9.2 15,9.2 18.5,12.5 M9,16 C10.7,14.5 13.3,14.5 15,16 M12,19.5 A1,1 0 1 1 11.99,19.5" },
        { "ethernet", "M4,6 L20,6 L20,16 L15,16 L15,19 L9,19 L9,16 L4,16 Z M8,9 L8,13 M12,9 L12,13 M16,9 L16,13" },
        { "battery", "M7,4 L17,4 L17,21 L7,21 Z M10,2 L14,2 L14,4 L10,4 Z M9,9 L15,9 L15,18 L9,18 Z" },
        { "battery_charging", "M7,4 L17,4 L17,21 L7,21 Z M10,2 L14,2 L14,4 L10,4 Z M13,8 L9.5,13 L12,13 L11,17 L14.5,12 L12,12 Z" },
        { "bell", "M6,16 L18,16 L17,14 L17,10 C17,7.2 14.8,5 12,5 C9.2,5 7,7.2 7,10 L7,14 Z M10,19 C10.5,20 13.5,20 14,19" },
        { "cpu", "M7,7 L17,7 L17,17 L7,17 Z M9,3 L9,7 M15,3 L15,7 M9,17 L9,21 M15,17 L15,21 M3,9 L7,9 M3,15 L7,15 M17,9 L21,9 M17,15 L21,15" },
        { "gauge", "M4,15 C4,10.6 7.6,7 12,7 C16.4,7 20,10.6 20,15 M12,15 L16,10 M9,18 L15,18" },
        { "power", "M12,3 L12,12 M7.2,6.2 C4.6,8.2 4,12 5.6,15.1 C7.2,18.1 10.8,19.7 14.2,18.8 C17.6,17.9 20,14.8 20,11.3 C20,8.9 18.8,6.7 16.8,5.4" },
        { "lock", "M6,10 L18,10 L18,20 L6,20 Z M8,10 L8,7 C8,4.8 9.8,3 12,3 C14.2,3 16,4.8 16,7 L16,10 M12,14 L12,16" },
        { "logout", "M10,4 L5,4 L5,20 L10,20 M14,8 L19,12 L14,16 M9,12 L19,12" },
        { "sleep", "M15,4 C10.5,4.5 7,8.4 7,13 C7,17.9 11.1,21.5 16,20.8 C13.2,19.6 11.5,16.8 11.5,13.6 C11.5,9.8 13.7,6.5 17,5 C16.3,4.3 15.7,4 15,4 Z" },
        { "reboot", "M4,12 C4,7.6 7.6,4 12,4 C15.2,4 18,5.9 19.3,8.7 M20,4 L20,9 L15,9 M20,12 C20,16.4 16.4,20 12,20 C8.8,20 6,18.1 4.7,15.3" },
        { "shutdown", "M12,3 L12,11 M6.5,6.5 C3.5,9.5 3.5,14.5 6.5,17.5 C9.5,20.5 14.5,20.5 17.5,17.5 C20.5,14.5 20.5,9.5 17.5,6.5" },
        { "play", "M8,5 L19,12 L8,19 Z" },
        { "pause", "M7,5 L10,5 L10,19 L7,19 Z M14,5 L17,5 L17,19 L14,19 Z" },
        { "next", "M6,6 L14,12 L6,18 Z M17,6 L17,18" },
        { "prev", "M18,6 L10,12 L18,18 Z M7,6 L7,18" },
        { "calendar", "M4,5 L20,5 L20,20 L4,20 Z M8,3 L8,7 M16,3 L16,7 M4,9 L20,9" },
        { "window", "M4,5 L20,5 L20,19 L4,19 Z M4,9 L20,9" },
        { "pin", "M9,4 L15,4 L14,10 L17,13 L7,13 L10,10 Z M12,13 L12,21" },
        { "close", "M6,6 L18,18 M18,6 L6,18" },
        { "chevron_down", "M6,9 L12,15 L18,9" },
        { "chevron_right", "M9,6 L15,12 L9,18" },
        { "chevron_left", "M15,6 L9,12 L15,18" },
        { "sparkles", "M12,3 L13.8,8.2 L19,10 L13.8,11.8 L12,17 L10.2,11.8 L5,10 L10.2,8.2 Z M19,16 L20,18.5 L22,19.5 L20,20.5 L19,22.5 L18,20.5 L16,19.5 L18,18.5 Z" },
        { "dock", "M3,5 L21,5 L21,19 L3,19 Z M6,15 L18,15" },
        { "eye", "M2,12 C5,7 8.5,5 12,5 C15.5,5 19,7 22,12 C19,17 15.5,19 12,19 C8.5,19 5,17 2,12 Z M12,9 C13.7,9 15,10.3 15,12 C15,13.7 13.7,15 12,15 C10.3,15 9,13.7 9,12 C9,10.3 10.3,9 12,9 Z" },
        { "check", "M5,12.5 L10,17 L19,7" }
    };

    static readonly HashSet<string> FilledIcons = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "grid_apps", "play", "pause", "sparkles"
    };

    public static Viewbox MakeIcon(string name, Brush brush, double size)
    {
        string raw;
        if (!Paths.TryGetValue(name ?? "sparkles", out raw)) raw = Paths["sparkles"];
        bool filled = FilledIcons.Contains(name ?? "");
        var path = new System.Windows.Shapes.Path
        {
            Width = 24,
            Height = 24,
            Data = Geometry.Parse(raw),
            Stroke = filled ? null : brush,
            StrokeThickness = filled ? 0.0 : 2.0,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
            StrokeLineJoin = PenLineJoin.Round,
            Fill = filled ? brush : null
        };
        var canvas = new Canvas { Width = 24, Height = 24 };
        canvas.Children.Add(path);
        return new Viewbox
        {
            Width = size,
            Height = size,
            Stretch = Stretch.Uniform,
            Child = canvas
        };
    }

    public static Border MakeMl4wLogoBadge(Ml4wPalette pal, double size, double fontSize)
    {
        var txt = new TextBlock
        {
            Text = "dd.",
            FontFamily = new FontFamily("Segoe UI"),
            FontSize = fontSize,
            FontWeight = FontWeights.ExtraBold,
            Foreground = Ml4wPalette.Brush(pal.OnAccent),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, -1, 0, 0)
        };
        return new Border
        {
            Width = size,
            Height = size,
            CornerRadius = new CornerRadius(Math.Max(4, size * 0.24)),
            Background = Ml4wPalette.Brush(pal.Accent),
            Child = txt
        };
    }
}

static class Ml4wUiHelpers
{
    public static TextBlock MakeText(string text, double size, Brush fg, FontWeight weight)
    {
        return MakeText(text, size, fg, weight, "Segoe UI");
    }

    public static TextBlock MakeText(string text, double size, Brush fg, FontWeight weight, string fontFamily)
    {
        return new TextBlock
        {
            Text = text ?? "",
            FontFamily = new FontFamily(fontFamily),
            FontSize = size,
            FontWeight = weight,
            Foreground = fg,
            TextTrimming = TextTrimming.CharacterEllipsis
        };
    }

    public static ControlTemplate CreateFlatTemplate()
    {
        var fef = new FrameworkElementFactory(typeof(ContentPresenter));
        fef.SetValue(ContentPresenter.HorizontalAlignmentProperty, HorizontalAlignment.Center);
        fef.SetValue(ContentPresenter.VerticalAlignmentProperty, VerticalAlignment.Center);
        return new ControlTemplate(typeof(Button)) { VisualTree = fef };
    }

    public static Border MakeIconTile(string iconName, double boxSize, double iconSize, double radius, Ml4wPalette pal, Action onClick)
    {
        var icon = Ml4wIcons.MakeIcon(iconName, Ml4wPalette.Brush(pal.Text), iconSize);
        var bd = new Border
        {
            Width = boxSize,
            Height = boxSize,
            CornerRadius = new CornerRadius(radius),
            Background = Ml4wPalette.Brush(pal.BgControl, 0.85),
            BorderBrush = Ml4wPalette.Brush(pal.Border, 0.35),
            BorderThickness = new Thickness(1),
            Cursor = Cursors.Hand,
            Child = icon
        };
        bd.MouseEnter += delegate { bd.Background = Ml4wPalette.Brush(pal.BgHover); };
        bd.MouseLeave += delegate { bd.Background = Ml4wPalette.Brush(pal.BgControl, 0.85); };
        if (onClick != null)
            bd.MouseLeftButtonDown += delegate(object s, MouseButtonEventArgs e) { e.Handled = true; onClick(); };
        return bd;
    }

    public static Border MakeOutlinePillBtn(string text, double height, Ml4wPalette pal, Action onClick)
    {
        var lbl = MakeText(text, 11.5, Ml4wPalette.Brush(pal.Text), FontWeights.SemiBold);
        lbl.HorizontalAlignment = HorizontalAlignment.Center;
        lbl.VerticalAlignment = VerticalAlignment.Center;
        var bd = new Border
        {
            Height = height,
            CornerRadius = new CornerRadius(7),
            Padding = new Thickness(10, 0, 10, 0),
            Background = Ml4wPalette.Brush(pal.BgControl, 0.72),
            BorderBrush = Ml4wPalette.Brush(pal.Border, 0.48),
            BorderThickness = new Thickness(1),
            Cursor = Cursors.Hand,
            Child = lbl
        };
        bd.MouseEnter += delegate { bd.Background = Ml4wPalette.Brush(pal.BgHover, 0.92); };
        bd.MouseLeave += delegate { bd.Background = Ml4wPalette.Brush(pal.BgControl, 0.72); };
        if (onClick != null)
            bd.MouseLeftButtonDown += delegate(object s, MouseButtonEventArgs e) { e.Handled = true; onClick(); };
        return bd;
    }
}

sealed class Ml4wToggleSwitch : Border
{
    readonly Border knob;
    Ml4wPalette pal;
    bool isChecked;

    public event Action<bool> Toggled;

    public bool IsChecked
    {
        get { return isChecked; }
        set
        {
            if (isChecked == value) return;
            isChecked = value;
            UpdateVisual();
        }
    }

    public Ml4wToggleSwitch(bool initial, Ml4wPalette palette)
    {
        isChecked = initial;
        pal = palette;
        Width = 38;
        Height = 20;
        CornerRadius = new CornerRadius(10);
        BorderThickness = new Thickness(1);
        Cursor = Cursors.Hand;
        VerticalAlignment = VerticalAlignment.Center;

        knob = new Border
        {
            Width = 14,
            Height = 14,
            CornerRadius = new CornerRadius(7),
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Left
        };
        Child = knob;

        MouseLeftButtonDown += delegate(object s, MouseButtonEventArgs e)
        {
            e.Handled = true;
            isChecked = !isChecked;
            UpdateVisual();
            if (Toggled != null) Toggled(isChecked);
        };
        UpdateVisual();
    }

    public void ApplyPalette(Ml4wPalette palette)
    {
        pal = palette;
        UpdateVisual();
    }

    void UpdateVisual()
    {
        if (pal == null) return;
        if (isChecked)
        {
            Background = Ml4wPalette.Brush(pal.AccentStrong, 0.35);
            BorderBrush = Ml4wPalette.Brush(pal.Accent, 0.90);
            knob.Background = Ml4wPalette.Brush(pal.Accent);
            knob.Margin = new Thickness(20, 0, 0, 0);
        }
        else
        {
            Background = Ml4wPalette.Brush(pal.BgControl, 0.92);
            BorderBrush = Ml4wPalette.Brush(pal.TextMuted, 0.45);
            knob.Background = Ml4wPalette.Brush(pal.TextMuted);
            knob.Margin = new Thickness(2, 0, 0, 0);
        }
    }
}

sealed class Ml4wSliderControl : Grid
{
    readonly Border trackBg;
    readonly Border trackFill;
    readonly Border thumb;
    Ml4wPalette pal;
    double val = 0.5;
    double minVal = 0.0;
    double maxVal = 1.0;
    bool dragging;

    public event Action<double> ValueChanged;

    public bool IsDragging { get { return dragging; } }

    public double Value
    {
        get { return val; }
        set
        {
            double clamped = Math.Max(minVal, Math.Min(maxVal, value));
            if (Math.Abs(clamped - val) < 0.0005) return;
            val = clamped;
            UpdateLayoutVisual();
        }
    }

    public Ml4wSliderControl(double min, double max, double initial, Ml4wPalette palette)
    {
        minVal = min;
        maxVal = max > min ? max : min + 1.0;
        val = Math.Max(minVal, Math.Min(maxVal, initial));
        pal = palette;
        Height = 20;
        Background = Brushes.Transparent;
        Cursor = Cursors.Hand;

        trackBg = new Border
        {
            Height = 4,
            CornerRadius = new CornerRadius(2),
            VerticalAlignment = VerticalAlignment.Center
        };
        trackFill = new Border
        {
            Height = 4,
            CornerRadius = new CornerRadius(2),
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center,
            Width = 24
        };
        thumb = new Border
        {
            Width = 12,
            Height = 12,
            CornerRadius = new CornerRadius(6),
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center,
            BorderThickness = new Thickness(1.5)
        };

        Children.Add(trackBg);
        Children.Add(trackFill);
        Children.Add(thumb);

        SizeChanged += delegate { UpdateLayoutVisual(); };
        MouseLeftButtonDown += OnDown;
        MouseMove += OnMove;
        MouseLeftButtonUp += OnUp;
        LostMouseCapture += delegate { dragging = false; };

        ApplyPalette(palette);
    }

    void OnDown(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        dragging = true;
        CaptureMouse();
        UpdateFromX(e.GetPosition(this).X);
    }

    void OnMove(object sender, MouseEventArgs e)
    {
        if (!dragging) return;
        UpdateFromX(e.GetPosition(this).X);
    }

    void OnUp(object sender, MouseButtonEventArgs e)
    {
        if (!dragging) return;
        e.Handled = true;
        dragging = false;
        ReleaseMouseCapture();
        UpdateFromX(e.GetPosition(this).X);
    }

    void UpdateFromX(double x)
    {
        double w = ActualWidth;
        if (w <= 12) return;
        double usable = Math.Max(1.0, w - 12.0);
        double norm = Math.Max(0.0, Math.Min(1.0, (x - 6.0) / usable));
        val = minVal + norm * (maxVal - minVal);
        UpdateLayoutVisual();
        if (ValueChanged != null) ValueChanged(val);
    }

    public void ApplyPalette(Ml4wPalette palette)
    {
        pal = palette;
        trackBg.Background = Ml4wPalette.Brush(pal.BgHover, 0.90);
        trackFill.Background = Ml4wPalette.Brush(pal.Accent);
        thumb.Background = Ml4wPalette.Brush(pal.Accent);
        thumb.BorderBrush = Ml4wPalette.Brush(pal.BgBase);
    }

    void UpdateLayoutVisual()
    {
        double w = ActualWidth;
        if (w <= 12) return;
        double norm = Math.Max(0.0, Math.Min(1.0, (val - minVal) / (maxVal - minVal)));
        double usable = Math.Max(1.0, w - 12.0);
        double x = norm * usable;
        trackFill.Width = Math.Max(4.0, x + 6.0);
        thumb.Margin = new Thickness(x, 0, 0, 0);
    }
}

sealed class Ml4wDropdown : StackPanel
{
    readonly Border headerBtn;
    readonly TextBlock headerText;
    readonly ContentPresenter chevronHost;
    readonly Border listContainer;
    readonly StackPanel listStack;
    readonly List<KeyValuePair<string, string>> items = new List<KeyValuePair<string, string>>();
    Ml4wPalette pal;
    string selectedKey = "";
    bool expanded;

    public event Action<string> SelectionChanged;

    public string SelectedKey { get { return selectedKey; } }

    public Ml4wDropdown(Ml4wPalette palette)
    {
        pal = palette;
        Orientation = Orientation.Vertical;

        headerBtn = new Border
        {
            Height = 28,
            CornerRadius = new CornerRadius(7),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(10, 0, 8, 0),
            Cursor = Cursors.Hand
        };
        var row = new Grid();
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        headerText = Ml4wUiHelpers.MakeText("", 11.5, Brushes.White, FontWeights.Medium);
        headerText.VerticalAlignment = VerticalAlignment.Center;
        chevronHost = new ContentPresenter { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 0, 0) };
        Grid.SetColumn(headerText, 0);
        Grid.SetColumn(chevronHost, 1);
        row.Children.Add(headerText);
        row.Children.Add(chevronHost);
        headerBtn.Child = row;
        headerBtn.MouseLeftButtonDown += delegate(object s, MouseButtonEventArgs e)
        {
            e.Handled = true;
            SetExpanded(!expanded);
        };

        listStack = new StackPanel { Orientation = Orientation.Vertical };
        listContainer = new Border
        {
            Margin = new Thickness(0, 4, 0, 0),
            CornerRadius = new CornerRadius(7),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(4),
            Visibility = Visibility.Collapsed,
            Child = listStack
        };

        Children.Add(headerBtn);
        Children.Add(listContainer);
        ApplyPalette(palette);
    }

    public void SetExpanded(bool open)
    {
        expanded = open;
        listContainer.Visibility = expanded ? Visibility.Visible : Visibility.Collapsed;
        RefreshChevron();
    }

    public void SetItems(List<KeyValuePair<string, string>> newItems, string activeKey)
    {
        items.Clear();
        if (newItems != null) items.AddRange(newItems);
        selectedKey = activeKey ?? "";
        RebuildRows();
    }

    public void SetSelectedKey(string key)
    {
        selectedKey = key ?? "";
        RebuildRows();
    }

    void RefreshChevron()
    {
        if (pal == null) return;
        chevronHost.Content = Ml4wIcons.MakeIcon(expanded ? "chevron_down" : "chevron_right", Ml4wPalette.Brush(pal.TextMuted), 12);
    }

    void RebuildRows()
    {
        listStack.Children.Clear();
        string matchedLabel = selectedKey;
        for (int i = 0; i < items.Count; i++)
        {
            KeyValuePair<string, string> kv = items[i];
            bool sel = string.Equals(kv.Key, selectedKey, StringComparison.OrdinalIgnoreCase);
            if (sel) matchedLabel = kv.Value;

            var lbl = Ml4wUiHelpers.MakeText(kv.Value, 11.5,
                Ml4wPalette.Brush(sel ? pal.OnAccent : pal.Text),
                sel ? FontWeights.SemiBold : FontWeights.Normal);
            var itemBd = new Border
            {
                CornerRadius = new CornerRadius(5),
                Padding = new Thickness(8, 5, 8, 5),
                Margin = new Thickness(0, 1, 0, 1),
                Cursor = Cursors.Hand,
                Background = sel ? Ml4wPalette.Brush(pal.Accent) : Brushes.Transparent,
                Child = lbl
            };
            string capturedKey = kv.Key;
            bool capturedSel = sel;
            itemBd.MouseEnter += delegate
            {
                if (!capturedSel) itemBd.Background = Ml4wPalette.Brush(pal.BgHover, 0.85);
            };
            itemBd.MouseLeave += delegate
            {
                if (!capturedSel) itemBd.Background = Brushes.Transparent;
            };
            itemBd.MouseLeftButtonDown += delegate(object s, MouseButtonEventArgs e)
            {
                e.Handled = true;
                selectedKey = capturedKey;
                SetExpanded(false);
                RebuildRows();
                if (SelectionChanged != null) SelectionChanged(capturedKey);
            };
            listStack.Children.Add(itemBd);
        }
        if (string.IsNullOrEmpty(matchedLabel) && items.Count > 0)
            matchedLabel = items[0].Value;
        headerText.Text = matchedLabel ?? "";
    }

    public void ApplyPalette(Ml4wPalette palette)
    {
        pal = palette;
        headerBtn.Background = Ml4wPalette.Brush(pal.BgControl, 0.85);
        headerBtn.BorderBrush = Ml4wPalette.Brush(pal.Border, 0.45);
        headerText.Foreground = Ml4wPalette.Brush(pal.Text);
        listContainer.Background = Ml4wPalette.Brush(pal.BgElevated, 0.96);
        listContainer.BorderBrush = Ml4wPalette.Brush(pal.Border, 0.50);
        RefreshChevron();
        RebuildRows();
    }
}

sealed class Ml4wAccordionSection : StackPanel
{
    readonly Border headerBtn;
    readonly TextBlock titleLbl;
    readonly ContentPresenter arrowHost;
    readonly StackPanel bodyStack = new StackPanel { Orientation = Orientation.Vertical };
    Ml4wPalette pal;
    bool expanded;

    public StackPanel Body { get { return bodyStack; } }

    public Ml4wAccordionSection(string title, bool initialExpanded, Ml4wPalette palette)
    {
        pal = palette;
        expanded = initialExpanded;
        Orientation = Orientation.Vertical;
        Margin = new Thickness(0, 4, 0, 4);

        headerBtn = new Border
        {
            Background = Brushes.Transparent,
            Padding = new Thickness(2, 6, 2, 6),
            Cursor = Cursors.Hand
        };
        var row = new Grid();
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        titleLbl = Ml4wUiHelpers.MakeText(title, 12.5, Brushes.White, FontWeights.SemiBold);
        titleLbl.VerticalAlignment = VerticalAlignment.Center;
        arrowHost = new ContentPresenter { VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(titleLbl, 0);
        Grid.SetColumn(arrowHost, 1);
        row.Children.Add(titleLbl);
        row.Children.Add(arrowHost);
        headerBtn.Child = row;
        headerBtn.MouseLeftButtonDown += delegate(object s, MouseButtonEventArgs e)
        {
            e.Handled = true;
            SetExpanded(!expanded);
        };

        bodyStack.Margin = new Thickness(0, 2, 0, 6);
        bodyStack.Visibility = expanded ? Visibility.Visible : Visibility.Collapsed;

        Children.Add(headerBtn);
        Children.Add(bodyStack);
        ApplyPalette(palette);
    }

    public void SetExpanded(bool open)
    {
        expanded = open;
        bodyStack.Visibility = expanded ? Visibility.Visible : Visibility.Collapsed;
        RefreshArrow();
    }

    void RefreshArrow()
    {
        if (pal == null) return;
        arrowHost.Content = Ml4wIcons.MakeIcon(expanded ? "chevron_down" : "chevron_right", Ml4wPalette.Brush(pal.TextMuted), 13);
    }

    public void ApplyPalette(Ml4wPalette palette)
    {
        pal = palette;
        titleLbl.Foreground = Ml4wPalette.Brush(pal.Text);
        RefreshArrow();
    }
}
#endif
