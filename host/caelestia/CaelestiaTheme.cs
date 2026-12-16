// Material 3 dynamic palettes, original 24x24 vector icons, and concave circular-arc geometry
// for DiyarDesk's Caelestia-style desktop shell. Strictly C# 5 compatible.

#if HAS_WPF_VIDEO
using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;

sealed class CaelestiaPalette
{
    public string Id;
    public string Name;
    public bool IsLight;

    public Color Surface;
    public Color SurfaceContainerLowest;
    public Color SurfaceContainerLow;
    public Color SurfaceContainer;
    public Color SurfaceContainerHigh;
    public Color SurfaceContainerHighest;
    public Color OnSurface;
    public Color OnSurfaceVariant;
    public Color Outline;
    public Color OutlineVariant;

    public Color Primary;
    public Color OnPrimary;
    public Color PrimaryContainer;
    public Color OnPrimaryContainer;

    public Color Secondary;
    public Color OnSecondary;
    public Color SecondaryContainer;

    public Color Tertiary;
    public Color OnTertiary;
    public Color TertiaryContainer;

    public Color Error;
    public Color OnError;
    public Color ErrorContainer;

    public Color Success;
    public Color SuccessContainer;

    public static Color Hex(string h)
    {
        if (string.IsNullOrEmpty(h)) return Colors.Black;
        if (h[0] == '#') h = h.Substring(1);
        byte r = Convert.ToByte(h.Substring(0, 2), 16);
        byte g = Convert.ToByte(h.Substring(2, 2), 16);
        byte b = Convert.ToByte(h.Substring(4, 2), 16);
        return Color.FromRgb(r, g, b);
    }

    public static SolidColorBrush Brush(Color c, double alpha)
    {
        byte a = (byte)Math.Max(0, Math.Min(255, (int)Math.Round(alpha * 255.0)));
        var b = new SolidColorBrush(Color.FromArgb(a, c.R, c.G, c.B));
        b.Freeze();
        return b;
    }

    public static SolidColorBrush Brush(Color c)
    {
        var b = new SolidColorBrush(c);
        b.Freeze();
        return b;
    }

    public static readonly string[] SchemeIds =
    {
        "caelestia", "catppuccin", "tokyonight", "nord", "gruvbox", "emerald", "light", "dynamic"
    };

    public static CaelestiaPalette GetById(string id, System.Drawing.Color dynamicSeed)
    {
        string key = (id ?? "caelestia").Trim().ToLowerInvariant();
        if (key == "dynamic") return BuildDynamic(dynamicSeed);
        if (key == "catppuccin")
        {
            return new CaelestiaPalette
            {
                Id = "catppuccin", Name = "Catppuccin Mocha", IsLight = false,
                Surface = Hex("#181825"), SurfaceContainerLowest = Hex("#11111b"),
                SurfaceContainerLow = Hex("#1e1e2e"), SurfaceContainer = Hex("#24273a"),
                SurfaceContainerHigh = Hex("#313244"), SurfaceContainerHighest = Hex("#45475a"),
                OnSurface = Hex("#cdd6f4"), OnSurfaceVariant = Hex("#a6adc8"),
                Outline = Hex("#7f849c"), OutlineVariant = Hex("#45475a"),
                Primary = Hex("#cba6f7"), OnPrimary = Hex("#1e1e2e"),
                PrimaryContainer = Hex("#4c3575"), OnPrimaryContainer = Hex("#ede0ff"),
                Secondary = Hex("#89b4fa"), OnSecondary = Hex("#11111b"),
                SecondaryContainer = Hex("#2d4368"),
                Tertiary = Hex("#94e2d5"), OnTertiary = Hex("#11111b"),
                TertiaryContainer = Hex("#27564f"),
                Error = Hex("#f38ba8"), OnError = Hex("#3b0818"), ErrorContainer = Hex("#6e2236"),
                Success = Hex("#a6e3a1"), SuccessContainer = Hex("#294d2e")
            };
        }
        if (key == "tokyonight")
        {
            return new CaelestiaPalette
            {
                Id = "tokyonight", Name = "Tokyo Night", IsLight = false,
                Surface = Hex("#16161e"), SurfaceContainerLowest = Hex("#101016"),
                SurfaceContainerLow = Hex("#1a1b26"), SurfaceContainer = Hex("#222436"),
                SurfaceContainerHigh = Hex("#292e42"), SurfaceContainerHighest = Hex("#3b4261"),
                OnSurface = Hex("#c0caf5"), OnSurfaceVariant = Hex("#9aa5ce"),
                Outline = Hex("#737aa2"), OutlineVariant = Hex("#3b4261"),
                Primary = Hex("#7aa2f7"), OnPrimary = Hex("#15161e"),
                PrimaryContainer = Hex("#2b4275"), OnPrimaryContainer = Hex("#dbe6ff"),
                Secondary = Hex("#bb9af7"), OnSecondary = Hex("#16161e"),
                SecondaryContainer = Hex("#42306b"),
                Tertiary = Hex("#7dcfff"), OnTertiary = Hex("#15161e"),
                TertiaryContainer = Hex("#204d66"),
                Error = Hex("#f7768e"), OnError = Hex("#420715"), ErrorContainer = Hex("#702032"),
                Success = Hex("#9ece6a"), SuccessContainer = Hex("#2e4a21")
            };
        }
        if (key == "nord")
        {
            return new CaelestiaPalette
            {
                Id = "nord", Name = "Nord Frost", IsLight = false,
                Surface = Hex("#242933"), SurfaceContainerLowest = Hex("#1b1f27"),
                SurfaceContainerLow = Hex("#2e3440"), SurfaceContainer = Hex("#343b48"),
                SurfaceContainerHigh = Hex("#3b4252"), SurfaceContainerHighest = Hex("#4c566a"),
                OnSurface = Hex("#eceff4"), OnSurfaceVariant = Hex("#d8dee9"),
                Outline = Hex("#81a1c1"), OutlineVariant = Hex("#4c566a"),
                Primary = Hex("#88c0d0"), OnPrimary = Hex("#1b1f27"),
                PrimaryContainer = Hex("#355c69"), OnPrimaryContainer = Hex("#d8f3fa"),
                Secondary = Hex("#81a1c1"), OnSecondary = Hex("#1b1f27"),
                SecondaryContainer = Hex("#3b4f66"),
                Tertiary = Hex("#ebcb8b"), OnTertiary = Hex("#242933"),
                TertiaryContainer = Hex("#63522f"),
                Error = Hex("#bf616a"), OnError = Hex("#2e0f12"), ErrorContainer = Hex("#5e242a"),
                Success = Hex("#a3be8c"), SuccessContainer = Hex("#324727")
            };
        }
        if (key == "gruvbox")
        {
            return new CaelestiaPalette
            {
                Id = "gruvbox", Name = "Gruvbox Dark", IsLight = false,
                Surface = Hex("#1d2021"), SurfaceContainerLowest = Hex("#141617"),
                SurfaceContainerLow = Hex("#282828"), SurfaceContainer = Hex("#32302f"),
                SurfaceContainerHigh = Hex("#3c3836"), SurfaceContainerHighest = Hex("#504945"),
                OnSurface = Hex("#ebdbb2"), OnSurfaceVariant = Hex("#d5c4a1"),
                Outline = Hex("#928374"), OutlineVariant = Hex("#504945"),
                Primary = Hex("#fabd2f"), OnPrimary = Hex("#1d2021"),
                PrimaryContainer = Hex("#6b4c14"), OnPrimaryContainer = Hex("#ffe8a6"),
                Secondary = Hex("#fe8019"), OnSecondary = Hex("#1d2021"),
                SecondaryContainer = Hex("#6e3610"),
                Tertiary = Hex("#8ec07c"), OnTertiary = Hex("#1d2021"),
                TertiaryContainer = Hex("#36522e"),
                Error = Hex("#fb4934"), OnError = Hex("#3b0a05"), ErrorContainer = Hex("#701d15"),
                Success = Hex("#b8bb26"), SuccessContainer = Hex("#454711")
            };
        }
        if (key == "emerald")
        {
            return new CaelestiaPalette
            {
                Id = "emerald", Name = "Emerald Forest", IsLight = false,
                Surface = Hex("#0f1915"), SurfaceContainerLowest = Hex("#09110e"),
                SurfaceContainerLow = Hex("#16231e"), SurfaceContainer = Hex("#1c2c26"),
                SurfaceContainerHigh = Hex("#253831"), SurfaceContainerHighest = Hex("#324a41"),
                OnSurface = Hex("#e1f2ea"), OnSurfaceVariant = Hex("#b2cfc2"),
                Outline = Hex("#6d9182"), OutlineVariant = Hex("#324a41"),
                Primary = Hex("#7fe3b6"), OnPrimary = Hex("#06291a"),
                PrimaryContainer = Hex("#225941"), OnPrimaryContainer = Hex("#c7f9e1"),
                Secondary = Hex("#82d4dd"), OnSecondary = Hex("#08282c"),
                SecondaryContainer = Hex("#245156"),
                Tertiary = Hex("#e8cb84"), OnTertiary = Hex("#2b2108"),
                TertiaryContainer = Hex("#59471b"),
                Error = Hex("#ffb4ab"), OnError = Hex("#5c0907"), ErrorContainer = Hex("#8c1d18"),
                Success = Hex("#9be09e"), SuccessContainer = Hex("#27522b")
            };
        }
        if (key == "light")
        {
            return new CaelestiaPalette
            {
                Id = "light", Name = "Caelestia Light", IsLight = true,
                Surface = Hex("#fff8f8"), SurfaceContainerLowest = Hex("#ffffff"),
                SurfaceContainerLow = Hex("#fdf0f3"), SurfaceContainer = Hex("#f7e8ec"),
                SurfaceContainerHigh = Hex("#f0dfe4"), SurfaceContainerHighest = Hex("#e8d4da"),
                OnSurface = Hex("#22191c"), OnSurfaceVariant = Hex("#534247"),
                Outline = Hex("#867278"), OutlineVariant = Hex("#d9c2c8"),
                Primary = Hex("#9d3b60"), OnPrimary = Hex("#ffffff"),
                PrimaryContainer = Hex("#ffd9e4"), OnPrimaryContainer = Hex("#3f071f"),
                Secondary = Hex("#755660"), OnSecondary = Hex("#ffffff"),
                SecondaryContainer = Hex("#fed9e3"),
                Tertiary = Hex("#86532a"), OnTertiary = Hex("#ffffff"),
                TertiaryContainer = Hex("#ffdcc2"),
                Error = Hex("#ba1a1a"), OnError = Hex("#ffffff"), ErrorContainer = Hex("#ffdad6"),
                Success = Hex("#2f6b41"), SuccessContainer = Hex("#b8f0c5")
            };
        }
        // Default: Caelestia Rose Dark
        return new CaelestiaPalette
        {
            Id = "caelestia", Name = "Caelestia Rose", IsLight = false,
            Surface = Hex("#191114"), SurfaceContainerLowest = Hex("#130c0e"),
            SurfaceContainerLow = Hex("#22191c"), SurfaceContainer = Hex("#261d20"),
            SurfaceContainerHigh = Hex("#31282a"), SurfaceContainerHighest = Hex("#3c3235"),
            OnSurface = Hex("#efdfe2"), OnSurfaceVariant = Hex("#d5c2c6"),
            Outline = Hex("#9e8c91"), OutlineVariant = Hex("#514347"),
            Primary = Hex("#ffb0ca"), OnPrimary = Hex("#541d34"),
            PrimaryContainer = Hex("#6f334a"), OnPrimaryContainer = Hex("#ffd9e3"),
            Secondary = Hex("#e2bdc7"), OnSecondary = Hex("#422932"),
            SecondaryContainer = Hex("#5a3f48"),
            Tertiary = Hex("#f0bc95"), OnTertiary = Hex("#48290c"),
            TertiaryContainer = Hex("#6e4a2b"),
            Error = Hex("#ffb4ab"), OnError = Hex("#690005"), ErrorContainer = Hex("#93000a"),
            Success = Hex("#B5CCBA"), SuccessContainer = Hex("#374B3E")
        };
    }

    public static CaelestiaPalette BuildDynamic(System.Drawing.Color seed)
    {
        double h, s, l;
        RgbToHsl(seed.R, seed.G, seed.B, out h, out s, out l);
        double sat = Math.Max(0.28, Math.Min(0.82, s));
        double hSec = (h + 28.0) % 360.0;
        double hTer = (h + 315.0) % 360.0;

        return new CaelestiaPalette
        {
            Id = "dynamic",
            Name = "Dynamic Wallpaper",
            IsLight = false,
            Surface = HslColor(h, Math.Min(0.26, sat * 0.45), 0.085),
            SurfaceContainerLowest = HslColor(h, Math.Min(0.28, sat * 0.48), 0.055),
            SurfaceContainerLow = HslColor(h, Math.Min(0.25, sat * 0.42), 0.115),
            SurfaceContainer = HslColor(h, Math.Min(0.24, sat * 0.40), 0.145),
            SurfaceContainerHigh = HslColor(h, Math.Min(0.23, sat * 0.36), 0.185),
            SurfaceContainerHighest = HslColor(h, Math.Min(0.22, sat * 0.34), 0.230),
            OnSurface = HslColor(h, 0.24, 0.91),
            OnSurfaceVariant = HslColor(h, 0.18, 0.76),
            Outline = HslColor(h, 0.16, 0.56),
            OutlineVariant = HslColor(h, 0.18, 0.30),
            Primary = HslColor(h, Math.Max(0.55, sat), 0.78),
            OnPrimary = HslColor(h, 0.55, 0.18),
            PrimaryContainer = HslColor(h, Math.Max(0.45, sat * 0.8), 0.30),
            OnPrimaryContainer = HslColor(h, 0.65, 0.91),
            Secondary = HslColor(hSec, Math.Max(0.32, sat * 0.62), 0.78),
            OnSecondary = HslColor(hSec, 0.36, 0.20),
            SecondaryContainer = HslColor(hSec, 0.32, 0.30),
            Tertiary = HslColor(hTer, Math.Max(0.42, sat * 0.72), 0.76),
            OnTertiary = HslColor(hTer, 0.48, 0.18),
            TertiaryContainer = HslColor(hTer, 0.42, 0.30),
            Error = Hex("#ffb4ab"),
            OnError = Hex("#690005"),
            ErrorContainer = Hex("#93000a"),
            Success = Hex("#b5dcbe"),
            SuccessContainer = Hex("#2d5237")
        };
    }

    static void RgbToHsl(byte rByte, byte gByte, byte bByte, out double h, out double s, out double l)
    {
        double r = rByte / 255.0, g = gByte / 255.0, b = bByte / 255.0;
        double max = Math.Max(r, Math.Max(g, b));
        double min = Math.Min(r, Math.Min(g, b));
        l = (max + min) * 0.5;
        double d = max - min;
        if (d < 1e-6) { h = 335.0; s = 0.0; return; }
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

static class CaelestiaIcons
{
    static readonly Dictionary<string, string> Paths = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        { "logo", "M12,2 L15,9 L22,12 L15,15 L12,22 L9,15 L2,12 L9,9 Z" },
        { "volume_high", "M3,9 L3,15 L7,15 L12,20 L12,4 L7,9 Z M15,8 C17,9.5 17,14.5 15,16 M18,5.5 C21.5,8.5 21.5,15.5 18,18.5" },
        { "volume_low", "M3,9 L3,15 L7,15 L12,20 L12,4 L7,9 Z M15,9 C16.8,10.2 16.8,13.8 15,15" },
        { "volume_mute", "M3,9 L3,15 L7,15 L12,20 L12,4 L7,9 Z M16,9 L21,14 M21,9 L16,14" },
        { "mic", "M12,3 C10.3,3 9,4.3 9,6 L9,12 C9,13.7 10.3,15 12,15 C13.7,15 15,13.7 15,12 L15,6 C15,4.3 13.7,3 12,3 Z M6,11 C6,14.3 8.7,17 12,17 C15.3,17 18,14.3 18,11 M12,17 L12,21 M9,21 L15,21" },
        { "mic_off", "M12,3 C10.3,3 9,4.3 9,6 L9,12 C9,13.7 10.3,15 12,15 M6,11 C6,14.3 8.7,17 12,17 M4,4 L20,20 M12,17 L12,21" },
        { "wifi", "M2,9 C7.5,4 16.5,4 22,9 M5.5,12.5 C9,9.2 15,9.2 18.5,12.5 M9,16 C10.7,14.5 13.3,14.5 15,16 M12,19.5 A1,1 0 1 1 11.99,19.5" },
        { "ethernet", "M4,6 L20,6 L20,16 L15,16 L15,19 L9,19 L9,16 L4,16 Z M8,9 L8,13 M12,9 L12,13 M16,9 L16,13" },
        { "battery", "M7,4 L17,4 L17,21 L7,21 Z M10,2 L14,2 L14,4 L10,4 Z M9,9 L15,9 L15,18 L9,18 Z" },
        { "battery_charging", "M7,4 L17,4 L17,21 L7,21 Z M10,2 L14,2 L14,4 L10,4 Z M13,8 L9.5,13 L12,13 L11,17 L14.5,12 L12,12 Z" },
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
        { "search", "M10.5,4 C14.1,4 17,6.9 17,10.5 C17,14.1 14.1,17 10.5,17 C6.9,17 4,14.1 4,10.5 C4,6.9 6.9,4 10.5,4 Z M15.2,15.2 L20,20" },
        { "calc", "M5,3 L19,3 L19,21 L5,21 Z M8,7 L16,7 M8,12 L10,12 M12,12 L14,12 M16,12 L16,17 M8,16 L10,16 M12,16 L14,16" },
        { "wallpaper", "M3,5 L21,5 L21,19 L3,19 Z M6,16 L10,11 L13,14 L16,10 L19,16 Z M8,9 A1.2,1.2 0 1 1 7.99,9" },
        { "palette", "M12,3 C7,3 3,6.8 3,11.5 C3,14.5 5.4,16.5 8,16.5 L10,16.5 C10.8,16.5 11.4,17.2 11.2,18 C11,19.1 11.8,20.5 13.2,20.5 C17.5,20.5 21,16.5 21,11.8 C21,6.8 17,3 12,3 Z" },
        { "cpu", "M7,7 L17,7 L17,17 L7,17 Z M9,3 L9,7 M15,3 L15,7 M9,17 L9,21 M15,17 L15,21 M3,9 L7,9 M3,15 L7,15 M17,9 L21,9 M17,15 L21,15" },
        { "memory", "M4,8 L20,8 L20,16 L4,16 Z M7,16 L7,19 M11,16 L11,19 M15,16 L15,19 M8,11 L16,11" },
        { "storage", "M4,5 L20,5 L20,19 L4,19 Z M4,13 L20,13 M15,16 L17,16" },
        { "network", "M12,4 L12,12 M5,16 L19,16 M7,16 L7,20 M17,16 L17,20 M12,12 L12,16" },
        { "sun", "M12,7 C14.8,7 17,9.2 17,12 C17,14.8 14.8,17 12,17 C9.2,17 7,14.8 7,12 C7,9.2 9.2,7 12,7 Z M12,2 L12,4 M12,20 L12,22 M2,12 L4,12 M20,12 L22,12 M5,5 L6.5,6.5 M17.5,17.5 L19,19 M19,5 L17.5,6.5 M6.5,17.5 L5,19" },
        { "moon", "M15,4 C10.5,4.5 7,8.4 7,13 C7,17.9 11.1,21.5 16,20.8 C13.2,19.6 11.5,16.8 11.5,13.6 C11.5,9.8 13.7,6.5 17,5 C16.3,4.3 15.7,4 15,4 Z" },
        { "clock", "M12,3 C17,3 21,7 21,12 C21,17 17,21 12,21 C7,21 3,17 3,12 C3,7 7,3 12,3 Z M12,7 L12,12 L15.5,14" },
        { "calendar", "M4,5 L20,5 L20,20 L4,20 Z M8,3 L8,7 M16,3 L16,7 M4,9 L20,9" },
        { "coffee", "M5,8 L16,8 L16,15 C16,17.8 13.8,20 11,20 L10,20 C7.2,20 5,17.8 5,15 Z M16,9 L18.5,9 C19.6,9 20.5,9.9 20.5,11 C20.5,12.1 19.6,13 18.5,13 L16,13 M7,4 L7,6 M11,3 L11,6" },
        { "camera", "M4,7 L8,7 L10,4 L14,4 L16,7 L20,7 L20,19 L4,19 Z M12,10 C13.9,10 15.5,11.6 15.5,13.5 C15.5,15.4 13.9,17 12,17 C10.1,17 8.5,15.4 8.5,13.5 C8.5,11.6 10.1,10 12,10 Z" },
        { "snip", "M6,6 C7.1,6 8,6.9 8,8 C8,9.1 7.1,10 6,10 C4.9,10 4,9.1 4,8 C4,6.9 4.9,6 6,6 Z M6,14 C7.1,14 8,14.9 8,16 C8,17.1 7.1,18 6,18 C4.9,18 4,17.1 4,16 C4,14.9 4.9,14 6,14 Z M8,9 L19,17 M8,15 L19,7" },
        { "settings", "M12,8.5 C13.9,8.5 15.5,10.1 15.5,12 C15.5,13.9 13.9,15.5 12,15.5 C10.1,15.5 8.5,13.9 8.5,12 C8.5,10.1 10.1,8.5 12,8.5 Z M12,3 L12,5.5 M12,18.5 L12,21 M3,12 L5.5,12 M18.5,12 L21,12 M5.6,5.6 L7.4,7.4 M16.6,16.6 L18.4,18.4 M18.4,5.6 L16.6,7.4 M7.4,16.6 L5.6,18.4" },
        { "window", "M4,5 L20,5 L20,19 L4,19 Z M4,9 L20,9" },
        { "minimize", "M6,17 L18,17" },
        { "maximize", "M6,6 L18,6 L18,18 L6,18 Z" },
        { "close", "M6,6 L18,18 M18,6 L6,18" },
        { "chevron_left", "M15,6 L9,12 L15,18" },
        { "chevron_right", "M9,6 L15,12 L9,18" },
        { "sparkles", "M12,3 L13.8,8.2 L19,10 L13.8,11.8 L12,17 L10.2,11.8 L5,10 L10.2,8.2 Z M19,16 L20,18.5 L22,19.5 L20,20.5 L19,22.5 L18,20.5 L16,19.5 L18,18.5 Z" },
        { "layout", "M4,4 L20,4 L20,20 L4,20 Z M10,4 L10,20 M10,12 L20,12" },
        { "check", "M5,12.5 L10,17 L19,7" },
        { "sliders", "M4,7 L20,7 M8,4 L8,10 M4,12 L20,12 M15,9 L15,15 M4,17 L20,17 M10,14 L10,20" }
    };

    static readonly HashSet<string> FilledIcons = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "logo", "play", "pause", "sparkles"
    };

    public static Viewbox MakeIcon(string name, Brush brush, double size)
    {
        string raw;
        if (!Paths.TryGetValue(name ?? "logo", out raw)) raw = Paths["logo"];
        bool filled = FilledIcons.Contains(name ?? "");
        var path = new Path
        {
            Width = 24,
            Height = 24,
            Data = Geometry.Parse(raw),
            Stroke = filled ? null : brush,
            StrokeThickness = filled ? 0.0 : 2.1,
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
}

static class CaelestiaGeometry
{
    /// Creates an inverted quarter-circle fillet inside an r x r square:
    /// 0 = top-left, 1 = top-right, 2 = bottom-right, 3 = bottom-left.
    public static PathGeometry CreateConcaveCorner(double r, int corner)
    {
        var fig = new PathFigure { IsClosed = true, IsFilled = true };
        if (corner == 0)
        {
            fig.StartPoint = new Point(0, 0);
            fig.Segments.Add(new LineSegment(new Point(r, 0), false));
            fig.Segments.Add(new ArcSegment(new Point(0, r), new Size(r, r), 0, false, SweepDirection.Counterclockwise, false));
        }
        else if (corner == 1)
        {
            fig.StartPoint = new Point(r, 0);
            fig.Segments.Add(new LineSegment(new Point(r, r), false));
            fig.Segments.Add(new ArcSegment(new Point(0, 0), new Size(r, r), 0, false, SweepDirection.Counterclockwise, false));
        }
        else if (corner == 2)
        {
            fig.StartPoint = new Point(r, r);
            fig.Segments.Add(new LineSegment(new Point(0, r), false));
            fig.Segments.Add(new ArcSegment(new Point(r, 0), new Size(r, r), 0, false, SweepDirection.Counterclockwise, false));
        }
        else
        {
            fig.StartPoint = new Point(0, r);
            fig.Segments.Add(new LineSegment(new Point(0, 0), false));
            fig.Segments.Add(new ArcSegment(new Point(r, r), new Size(r, r), 0, false, SweepDirection.Counterclockwise, false));
        }
        var geo = new PathGeometry();
        geo.Figures.Add(fig);
        geo.Freeze();
        return geo;
    }

    public static PathGeometry CreateArc(double cx, double cy, double radius, double startDeg, double sweepDeg)
    {
        var geo = new PathGeometry();
        double clamped = Math.Max(0.0, Math.Min(359.5, sweepDeg));
        if (clamped < 0.5 || radius <= 1.0) return geo;
        double rad0 = startDeg * Math.PI / 180.0;
        double rad1 = (startDeg + clamped) * Math.PI / 180.0;
        Point p0 = new Point(cx + radius * Math.Cos(rad0), cy + radius * Math.Sin(rad0));
        Point p1 = new Point(cx + radius * Math.Cos(rad1), cy + radius * Math.Sin(rad1));
        var fig = new PathFigure { StartPoint = p0, IsClosed = false, IsFilled = false };
        fig.Segments.Add(new ArcSegment(p1, new Size(radius, radius), 0, clamped > 180.0, SweepDirection.Clockwise, true));
        geo.Figures.Add(fig);
        geo.Freeze();
        return geo;
    }

    public static PathGeometry CreateSparkline(float[] samples, double width, double height, float maxVal, bool fillArea)
    {
        var geo = new PathGeometry();
        if (samples == null || samples.Length < 2 || width <= 2 || height <= 2) return geo;
        float ceiling = Math.Max(1f, maxVal);
        var fig = new PathFigure { IsClosed = fillArea, IsFilled = fillArea };
        double stepX = width / (samples.Length - 1);
        for (int i = 0; i < samples.Length; i++)
        {
            double x = i * stepX;
            double norm = Math.Max(0.0, Math.Min(1.0, samples[i] / ceiling));
            double y = height - norm * (height - 4.0) - 2.0;
            if (i == 0)
            {
                if (fillArea)
                {
                    fig.StartPoint = new Point(0, height);
                    fig.Segments.Add(new LineSegment(new Point(x, y), true));
                }
                else
                {
                    fig.StartPoint = new Point(x, y);
                }
            }
            else
            {
                fig.Segments.Add(new LineSegment(new Point(x, y), true));
            }
        }
        if (fillArea) fig.Segments.Add(new LineSegment(new Point(width, height), false));
        geo.Figures.Add(fig);
        geo.Freeze();
        return geo;
    }
}
#endif
