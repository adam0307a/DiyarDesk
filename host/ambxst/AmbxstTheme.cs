// Ambxst-inspired presets, palettes, surface textures, vector icons, and UI controls
// for DiyarDesk's Ambxst desktop shell. Strictly C# 5 compatible (.NET Framework 4.x csc.exe).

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

sealed class AmbxstPresetDef
{
    public string Id;
    public string Name;
    public bool IsLight;
    public bool IsOled;

    public Color BgBase;
    public Color BgElevated;
    public Color BgControl;
    public Color BgHover;
    public Color Accent;
    public Color AccentStrong;
    public Color OnAccent;
    public Color Border;
    public Color BevelLight;
    public Color Text;
    public Color TextMuted;
    public Color PatternDot;
    public Color Error;
    public Color Success;
    public Color Warn;
    public Color MediaAccent;

    // Layout & style defaults
    public string DefaultBarPos;       // "top", "bottom", "left", "right"
    public string DefaultBarStyle;     // "attached", "floating"
    public bool DefaultDockIntegrated;
    public bool DefaultShowWidgets;
    public string DefaultPillStyle;    // "default", "squished"
    public double CornerRadius;
    public double BorderWidth;
    public double DefaultOpacity;
    public string SurfaceStyle;        // "solid", "glass", "halftone_dots", "halftone_manga", "win95_bevel", "aero"
}

sealed class AmbxstPalette
{
    public string Id;
    public string Name;
    public bool IsLight;
    public bool IsOled;

    public Color BgBase;
    public Color BgElevated;
    public Color BgControl;
    public Color BgHover;
    public Color Accent;
    public Color AccentStrong;
    public Color OnAccent;
    public Color Border;
    public Color BevelLight;
    public Color Text;
    public Color TextMuted;
    public Color PatternDot;
    public Color Error;
    public Color Success;
    public Color Warn;
    public Color MediaAccent;

    public string DefaultBarPos;
    public string DefaultBarStyle;
    public bool DefaultDockIntegrated;
    public bool DefaultShowWidgets;
    public string DefaultPillStyle;
    public double CornerRadius;
    public double BorderWidth;
    public double DefaultOpacity;
    public string SurfaceStyle;

    public static readonly string[] PresetIds =
    {
        "ambxst", "kanagawa", "gruvbox_light", "gruvbox_dark", "oled_mono",
        "spongebob", "manga", "win95", "forest_glass", "frutiger_aero", "dynamic"
    };

    public static readonly string[] PresetLabels =
    {
        "Ambxst Crimson", "Kanagawa", "Gruvbox Light", "Gruvbox Dark", "OLED Noir",
        "SpongeBob Pop", "Manga Ink", "Windows 95", "Forest Glass", "Frutiger Aero", "Dynamic Wallpaper"
    };

    public static Color Hex(string h)
    {
        return Ml4wPalette.Hex(h);
    }

    public static SolidColorBrush Brush(Color c)
    {
        return Ml4wPalette.Brush(c);
    }

    public static SolidColorBrush Brush(Color c, double alpha)
    {
        return Ml4wPalette.Brush(c, alpha);
    }

    public static Color Blend(Color a, Color b, double t)
    {
        return Ml4wPalette.Blend(a, b, t);
    }

    public static AmbxstPresetDef GetPresetDef(string id)
    {
        string key = (id ?? "ambxst").Trim().ToLowerInvariant();
        if (key == "kanagawa")
        {
            return new AmbxstPresetDef
            {
                Id = "kanagawa", Name = "Kanagawa", IsLight = false, IsOled = false,
                BgBase = Hex("#1f1f28"), BgElevated = Hex("#16161d"), BgControl = Hex("#2a2a37"), BgHover = Hex("#363646"),
                Accent = Hex("#c8b482"), AccentStrong = Hex("#e6c384"), OnAccent = Hex("#16161d"),
                Border = Hex("#444156"), BevelLight = Hex("#54546d"), Text = Hex("#dcd7ba"), TextMuted = Hex("#9cabca"),
                PatternDot = Hex("#2a2a37"), Error = Hex("#e82424"), Success = Hex("#98bb6c"), Warn = Hex("#e6c384"), MediaAccent = Hex("#e46876"),
                DefaultBarPos = "bottom", DefaultBarStyle = "attached", DefaultDockIntegrated = true,
                DefaultShowWidgets = false, DefaultPillStyle = "default",
                CornerRadius = 12.0, BorderWidth = 1.0, DefaultOpacity = 0.95, SurfaceStyle = "solid"
            };
        }
        if (key == "gruvbox_light")
        {
            return new AmbxstPresetDef
            {
                Id = "gruvbox_light", Name = "Gruvbox Light", IsLight = true, IsOled = false,
                BgBase = Hex("#ebdbb2"), BgElevated = Hex("#f2e5bc"), BgControl = Hex("#dfce9f"), BgHover = Hex("#d5c4a1"),
                Accent = Hex("#79740e"), AccentStrong = Hex("#98971a"), OnAccent = Hex("#fbf1c7"),
                Border = Hex("#bdae93"), BevelLight = Hex("#fbf1c7"), Text = Hex("#282828"), TextMuted = Hex("#665c54"),
                PatternDot = Hex("#d5c4a1"), Error = Hex("#cc241d"), Success = Hex("#79740e"), Warn = Hex("#b57614"), MediaAccent = Hex("#cc241d"),
                DefaultBarPos = "bottom", DefaultBarStyle = "attached", DefaultDockIntegrated = true,
                DefaultShowWidgets = false, DefaultPillStyle = "default",
                CornerRadius = 14.0, BorderWidth = 1.0, DefaultOpacity = 0.96, SurfaceStyle = "solid"
            };
        }
        if (key == "gruvbox_dark")
        {
            return new AmbxstPresetDef
            {
                Id = "gruvbox_dark", Name = "Gruvbox Dark", IsLight = false, IsOled = false,
                BgBase = Hex("#242424"), BgElevated = Hex("#1d2021"), BgControl = Hex("#32302f"), BgHover = Hex("#3c3836"),
                Accent = Hex("#b8bb26"), AccentStrong = Hex("#fabd2f"), OnAccent = Hex("#1d2021"),
                Border = Hex("#504945"), BevelLight = Hex("#665c54"), Text = Hex("#ebdbb2"), TextMuted = Hex("#a89984"),
                PatternDot = Hex("#32302f"), Error = Hex("#fb4934"), Success = Hex("#b8bb26"), Warn = Hex("#fabd2f"), MediaAccent = Hex("#fb4934"),
                DefaultBarPos = "top", DefaultBarStyle = "attached", DefaultDockIntegrated = false,
                DefaultShowWidgets = false, DefaultPillStyle = "default",
                CornerRadius = 14.0, BorderWidth = 1.0, DefaultOpacity = 0.95, SurfaceStyle = "solid"
            };
        }
        if (key == "oled_mono")
        {
            return new AmbxstPresetDef
            {
                Id = "oled_mono", Name = "OLED Noir", IsLight = false, IsOled = true,
                BgBase = Hex("#000000"), BgElevated = Hex("#0a0a0a"), BgControl = Hex("#161616"), BgHover = Hex("#222222"),
                Accent = Hex("#ffffff"), AccentStrong = Hex("#e4e4e7"), OnAccent = Hex("#000000"),
                Border = Hex("#3a3a3a"), BevelLight = Hex("#52525b"), Text = Hex("#f5f5f5"), TextMuted = Hex("#9ca3af"),
                PatternDot = Hex("#161616"), Error = Hex("#f87171"), Success = Hex("#4ade80"), Warn = Hex("#fbbf24"), MediaAccent = Hex("#ffffff"),
                DefaultBarPos = "left", DefaultBarStyle = "attached", DefaultDockIntegrated = false,
                DefaultShowWidgets = false, DefaultPillStyle = "default",
                CornerRadius = 14.0, BorderWidth = 1.0, DefaultOpacity = 1.0, SurfaceStyle = "solid"
            };
        }
        if (key == "spongebob")
        {
            return new AmbxstPresetDef
            {
                Id = "spongebob", Name = "SpongeBob Pop", IsLight = true, IsOled = false,
                BgBase = Hex("#ffe029"), BgElevated = Hex("#ffea5c"), BgControl = Hex("#f2cb16"), BgHover = Hex("#ffd000"),
                Accent = Hex("#ff5fa2"), AccentStrong = Hex("#e83e8c"), OnAccent = Hex("#ffffff"),
                Border = Hex("#6b5600"), BevelLight = Hex("#fff59d"), Text = Hex("#231f00"), TextMuted = Hex("#5c4b00"),
                PatternDot = Hex("#d9ab00"), Error = Hex("#dc2626"), Success = Hex("#16a34a"), Warn = Hex("#d97706"), MediaAccent = Hex("#ff5fa2"),
                DefaultBarPos = "top", DefaultBarStyle = "floating", DefaultDockIntegrated = false,
                DefaultShowWidgets = false, DefaultPillStyle = "default",
                CornerRadius = 16.0, BorderWidth = 2.0, DefaultOpacity = 0.97, SurfaceStyle = "halftone_dots"
            };
        }
        if (key == "manga")
        {
            return new AmbxstPresetDef
            {
                Id = "manga", Name = "Manga Ink", IsLight = true, IsOled = false,
                BgBase = Hex("#f2f2f2"), BgElevated = Hex("#ffffff"), BgControl = Hex("#e4e4e4"), BgHover = Hex("#d4d4d4"),
                Accent = Hex("#111111"), AccentStrong = Hex("#000000"), OnAccent = Hex("#ffffff"),
                Border = Hex("#141414"), BevelLight = Hex("#ffffff"), Text = Hex("#0e0e0e"), TextMuted = Hex("#525252"),
                PatternDot = Hex("#bdbdbd"), Error = Hex("#dc2626"), Success = Hex("#16a34a"), Warn = Hex("#ca8a04"), MediaAccent = Hex("#111111"),
                DefaultBarPos = "top", DefaultBarStyle = "attached", DefaultDockIntegrated = false,
                DefaultShowWidgets = false, DefaultPillStyle = "default",
                CornerRadius = 14.0, BorderWidth = 1.8, DefaultOpacity = 0.97, SurfaceStyle = "halftone_manga"
            };
        }
        if (key == "win95")
        {
            return new AmbxstPresetDef
            {
                Id = "win95", Name = "Windows 95", IsLight = true, IsOled = false,
                BgBase = Hex("#c0c0c0"), BgElevated = Hex("#d4d0c8"), BgControl = Hex("#b0b0b0"), BgHover = Hex("#dcdcdc"),
                Accent = Hex("#000080"), AccentStrong = Hex("#1084d0"), OnAccent = Hex("#ffffff"),
                Border = Hex("#404040"), BevelLight = Hex("#ffffff"), Text = Hex("#000000"), TextMuted = Hex("#404040"),
                PatternDot = Hex("#b0b0b0"), Error = Hex("#a80000"), Success = Hex("#008000"), Warn = Hex("#808000"), MediaAccent = Hex("#c96b6b"),
                DefaultBarPos = "bottom", DefaultBarStyle = "attached", DefaultDockIntegrated = true,
                DefaultShowWidgets = false, DefaultPillStyle = "default",
                CornerRadius = 0.0, BorderWidth = 1.5, DefaultOpacity = 1.0, SurfaceStyle = "win95_bevel"
            };
        }
        if (key == "forest_glass")
        {
            return new AmbxstPresetDef
            {
                Id = "forest_glass", Name = "Forest Glass", IsLight = false, IsOled = false,
                BgBase = Hex("#141b12"), BgElevated = Hex("#1d271a"), BgControl = Hex("#253220"), BgHover = Hex("#31422a"),
                Accent = Hex("#c2d66b"), AccentStrong = Hex("#a9c445"), OnAccent = Hex("#141b12"),
                Border = Hex("#4f6544"), BevelLight = Hex("#738f65"), Text = Hex("#e6ede0"), TextMuted = Hex("#9cb092"),
                PatternDot = Hex("#253220"), Error = Hex("#e06c75"), Success = Hex("#98c379"), Warn = Hex("#e5c07b"), MediaAccent = Hex("#e06c75"),
                DefaultBarPos = "top", DefaultBarStyle = "floating", DefaultDockIntegrated = false,
                DefaultShowWidgets = true, DefaultPillStyle = "squished",
                CornerRadius = 16.0, BorderWidth = 1.0, DefaultOpacity = 0.72, SurfaceStyle = "glass"
            };
        }
        if (key == "frutiger_aero")
        {
            return new AmbxstPresetDef
            {
                Id = "frutiger_aero", Name = "Frutiger Aero", IsLight = true, IsOled = false,
                BgBase = Hex("#ddf3ec"), BgElevated = Hex("#eefbf7"), BgControl = Hex("#c8eadf"), BgHover = Hex("#b2e2d4"),
                Accent = Hex("#44b856"), AccentStrong = Hex("#26a4e0"), OnAccent = Hex("#ffffff"),
                Border = Hex("#7ccaa6"), BevelLight = Hex("#ffffff"), Text = Hex("#0e2b22"), TextMuted = Hex("#3c6b5c"),
                PatternDot = Hex("#b2e2d4"), Error = Hex("#dc2626"), Success = Hex("#16a34a"), Warn = Hex("#d97706"), MediaAccent = Hex("#26a4e0"),
                DefaultBarPos = "top", DefaultBarStyle = "floating", DefaultDockIntegrated = false,
                DefaultShowWidgets = false, DefaultPillStyle = "default",
                CornerRadius = 16.0, BorderWidth = 1.2, DefaultOpacity = 0.84, SurfaceStyle = "aero"
            };
        }
        if (key == "dynamic")
        {
            return new AmbxstPresetDef
            {
                Id = "dynamic", Name = "Dynamic Wallpaper", IsLight = false, IsOled = false,
                BgBase = Hex("#14131a"), BgElevated = Hex("#1c1b24"), BgControl = Hex("#262430"), BgHover = Hex("#32303e"),
                Accent = Hex("#f4a896"), AccentStrong = Hex("#ff8570"), OnAccent = Hex("#14131a"),
                Border = Hex("#3e3a4d"), BevelLight = Hex("#5b5670"), Text = Hex("#f5f3fa"), TextMuted = Hex("#a39fb8"),
                PatternDot = Hex("#262430"), Error = Hex("#f87171"), Success = Hex("#4ade80"), Warn = Hex("#fbbf24"), MediaAccent = Hex("#f4a896"),
                DefaultBarPos = "top", DefaultBarStyle = "attached", DefaultDockIntegrated = false,
                DefaultShowWidgets = false, DefaultPillStyle = "default",
                CornerRadius = 14.0, BorderWidth = 1.0, DefaultOpacity = 0.92, SurfaceStyle = "glass"
            };
        }
        // Default: Ambxst Crimson (Screenshot 9)
        return new AmbxstPresetDef
        {
            Id = "ambxst", Name = "Ambxst Crimson", IsLight = false, IsOled = false,
            BgBase = Hex("#100c0c"), BgElevated = Hex("#1a1313"), BgControl = Hex("#261b1a"), BgHover = Hex("#352624"),
            Accent = Hex("#f4a896"), AccentStrong = Hex("#ff8570"), OnAccent = Hex("#1c0d0b"),
            Border = Hex("#3e2927"), BevelLight = Hex("#5e3f3c"), Text = Hex("#f7ebe8"), TextMuted = Hex("#bfa39c"),
            PatternDot = Hex("#261b1a"), Error = Hex("#f87171"), Success = Hex("#4ade80"), Warn = Hex("#fbbf24"), MediaAccent = Hex("#ff7b6b"),
            DefaultBarPos = "top", DefaultBarStyle = "attached", DefaultDockIntegrated = false,
            DefaultShowWidgets = false, DefaultPillStyle = "default",
            CornerRadius = 14.0, BorderWidth = 1.0, DefaultOpacity = 0.94, SurfaceStyle = "solid"
        };
    }

    public static AmbxstPalette ResolvePalette(string presetId, System.Drawing.Color dynamicSeed, bool oledOverride, bool lightOverride, bool tintEnabled)
    {
        AmbxstPresetDef def = GetPresetDef(presetId);
        bool isDynamic = string.Equals(def.Id, "dynamic", StringComparison.OrdinalIgnoreCase);

        AmbxstPalette p = new AmbxstPalette
        {
            Id = def.Id,
            Name = def.Name,
            IsLight = def.IsLight,
            IsOled = def.IsOled,
            BgBase = def.BgBase,
            BgElevated = def.BgElevated,
            BgControl = def.BgControl,
            BgHover = def.BgHover,
            Accent = def.Accent,
            AccentStrong = def.AccentStrong,
            OnAccent = def.OnAccent,
            Border = def.Border,
            BevelLight = def.BevelLight,
            Text = def.Text,
            TextMuted = def.TextMuted,
            PatternDot = def.PatternDot,
            Error = def.Error,
            Success = def.Success,
            Warn = def.Warn,
            MediaAccent = def.MediaAccent,
            DefaultBarPos = def.DefaultBarPos,
            DefaultBarStyle = def.DefaultBarStyle,
            DefaultDockIntegrated = def.DefaultDockIntegrated,
            DefaultShowWidgets = def.DefaultShowWidgets,
            DefaultPillStyle = def.DefaultPillStyle,
            CornerRadius = def.CornerRadius,
            BorderWidth = def.BorderWidth,
            DefaultOpacity = def.DefaultOpacity,
            SurfaceStyle = def.SurfaceStyle
        };

        if (isDynamic)
        {
            Ml4wPalette dyn = Ml4wPalette.BuildDynamic(dynamicSeed, lightOverride);
            p.IsLight = lightOverride;
            p.BgBase = dyn.BgBase;
            p.BgElevated = dyn.BgElevated;
            p.BgControl = dyn.BgControl;
            p.BgHover = dyn.BgHover;
            p.Accent = dyn.Accent;
            p.AccentStrong = dyn.AccentStrong;
            p.OnAccent = dyn.OnAccent;
            p.Border = dyn.Border;
            p.Text = dyn.Text;
            p.TextMuted = dyn.TextMuted;
            p.MediaAccent = dyn.AccentStrong;
            p.PatternDot = dyn.BgControl;
        }
        else if (lightOverride != def.IsLight)
        {
            p.IsLight = lightOverride;
            if (lightOverride)
            {
                // Convert dark preset to bright tinted paper while preserving accent personality
                p.BgBase = Blend(Colors.White, def.Accent, 0.08);
                p.BgElevated = Colors.White;
                p.BgControl = Blend(Hex("#e8eaed"), def.Accent, 0.14);
                p.BgHover = Blend(Hex("#d6dbe0"), def.Accent, 0.20);
                p.Border = Blend(Hex("#94a3b8"), def.Accent, 0.42);
                p.Text = Hex("#14171a");
                p.TextMuted = Hex("#4b5563");
                p.PatternDot = Blend(Hex("#cbd5e1"), def.Accent, 0.18);
                p.OnAccent = BrightnessOf(p.Accent) > 0.58 ? Hex("#111111") : Colors.White;
            }
            else
            {
                // Convert light preset into rich dark variant keeping its signature accent
                p.BgBase = Blend(Hex("#111216"), def.BgBase, 0.08);
                p.BgElevated = Blend(Hex("#181a20"), def.BgBase, 0.10);
                p.BgControl = Blend(Hex("#23262f"), def.Accent, 0.12);
                p.BgHover = Blend(Hex("#303440"), def.Accent, 0.18);
                p.Border = Blend(Hex("#4b5563"), def.Accent, 0.35);
                p.Text = Hex("#f3f4f6");
                p.TextMuted = Hex("#9ca3af");
                p.PatternDot = Blend(Hex("#2b2e38"), def.Accent, 0.14);
                p.OnAccent = BrightnessOf(p.Accent) > 0.58 ? Hex("#111111") : Colors.White;
            }
        }

        if (tintEnabled && !isDynamic)
        {
            Color seedCol = Color.FromRgb(dynamicSeed.R, dynamicSeed.G, dynamicSeed.B);
            p.BgBase = Blend(p.BgBase, seedCol, p.IsLight ? 0.12 : 0.16);
            p.BgElevated = Blend(p.BgElevated, seedCol, p.IsLight ? 0.10 : 0.14);
            p.BgControl = Blend(p.BgControl, seedCol, 0.18);
            p.Border = Blend(p.Border, seedCol, 0.35);
            p.Accent = Blend(p.Accent, seedCol, 0.42);
            p.AccentStrong = Blend(p.AccentStrong, seedCol, 0.45);
        }

        if (oledOverride)
        {
            p.IsLight = false;
            p.IsOled = true;
            p.BgBase = Colors.Black;
            p.BgElevated = Hex("#080808");
            p.BgControl = Hex("#141414");
            p.BgHover = Hex("#222222");
            p.Text = Hex("#f4f4f5");
            p.TextMuted = Hex("#9ca3af");
            p.Border = Blend(Hex("#323238"), p.Accent, 0.30);
            p.PatternDot = Hex("#171717");
        }

        return p;
    }

    static double BrightnessOf(Color c)
    {
        return (0.299 * c.R + 0.587 * c.G + 0.114 * c.B) / 255.0;
    }

    public static System.Windows.Media.Brush MakeSurfaceBrush(AmbxstPalette p, double opacity)
    {
        double op = p.IsOled ? Math.Max(0.88, opacity) : Math.Max(0.24, Math.Min(1.0, opacity));
        if (p.SurfaceStyle == "halftone_dots" && !p.IsOled)
        {
            var bgRect = new RectangleGeometry(new Rect(0, 0, 12, 12));
            var dot1 = new EllipseGeometry(new Point(3, 3), 1.6, 1.6);
            var dot2 = new EllipseGeometry(new Point(9, 9), 1.6, 1.6);
            var dotsGroup = new GeometryGroup();
            dotsGroup.Children.Add(dot1);
            dotsGroup.Children.Add(dot2);

            var group = new DrawingGroup();
            group.Children.Add(new GeometryDrawing(Brush(p.BgBase, op), null, bgRect));
            group.Children.Add(new GeometryDrawing(Brush(p.PatternDot, Math.Min(1.0, op * 0.92)), null, dotsGroup));

            var db = new DrawingBrush(group)
            {
                TileMode = TileMode.Tile,
                Viewport = new Rect(0, 0, 12, 12),
                ViewportUnits = BrushMappingMode.Absolute
            };
            db.Freeze();
            return db;
        }
        if (p.SurfaceStyle == "halftone_manga" && !p.IsOled)
        {
            var bgRect = new RectangleGeometry(new Rect(0, 0, 6, 6));
            var dot1 = new EllipseGeometry(new Point(1.5, 1.5), 0.75, 0.75);
            var dot2 = new EllipseGeometry(new Point(4.5, 4.5), 0.75, 0.75);
            var dotsGroup = new GeometryGroup();
            dotsGroup.Children.Add(dot1);
            dotsGroup.Children.Add(dot2);

            var group = new DrawingGroup();
            group.Children.Add(new GeometryDrawing(Brush(p.BgBase, op), null, bgRect));
            group.Children.Add(new GeometryDrawing(Brush(p.PatternDot, Math.Min(1.0, op * 0.70)), null, dotsGroup));

            var db = new DrawingBrush(group)
            {
                TileMode = TileMode.Tile,
                Viewport = new Rect(0, 0, 6, 6),
                ViewportUnits = BrushMappingMode.Absolute
            };
            db.Freeze();
            return db;
        }
        if (p.SurfaceStyle == "aero" && !p.IsOled)
        {
            byte aHi = (byte)Math.Max(0, Math.Min(255, (int)Math.Round(Math.Min(1.0, op + 0.10) * 255.0)));
            byte aMid = (byte)Math.Max(0, Math.Min(255, (int)Math.Round(op * 255.0)));
            byte aBot = (byte)Math.Max(0, Math.Min(255, (int)Math.Round(Math.Max(0.20, op - 0.06) * 255.0)));
            Color cTop = Blend(Colors.White, p.BgElevated, 0.35);
            Color cMid = p.BgBase;
            Color cBot = Blend(p.BgControl, p.AccentStrong, 0.16);
            var lg = new LinearGradientBrush
            {
                StartPoint = new Point(0, 0),
                EndPoint = new Point(0, 1)
            };
            lg.GradientStops.Add(new GradientStop(Color.FromArgb(aHi, cTop.R, cTop.G, cTop.B), 0.0));
            lg.GradientStops.Add(new GradientStop(Color.FromArgb(aMid, cMid.R, cMid.G, cMid.B), 0.45));
            lg.GradientStops.Add(new GradientStop(Color.FromArgb(aBot, cBot.R, cBot.G, cBot.B), 1.0));
            lg.Freeze();
            return lg;
        }
        if (p.SurfaceStyle == "glass" && !p.IsOled)
        {
            byte aTop = (byte)Math.Max(0, Math.Min(255, (int)Math.Round(Math.Min(1.0, op + 0.08) * 255.0)));
            byte aBot = (byte)Math.Max(0, Math.Min(255, (int)Math.Round(Math.Max(0.18, op - 0.04) * 255.0)));
            Color cTop = Blend(p.BgBase, p.BgElevated, 0.65);
            Color cBot = p.BgBase;
            var lg = new LinearGradientBrush(
                Color.FromArgb(aTop, cTop.R, cTop.G, cTop.B),
                Color.FromArgb(aBot, cBot.R, cBot.G, cBot.B),
                new Point(0, 0), new Point(0, 1));
            lg.Freeze();
            return lg;
        }
        return Brush(p.BgBase, op);
    }

    public static void ApplySurfaceBorder(Border target, AmbxstPalette p, double opacity, bool isPressed)
    {
        if (target == null || p == null) return;
        if (p.SurfaceStyle == "win95_bevel" && !p.IsOled)
        {
            target.CornerRadius = new CornerRadius(0);
            target.BorderThickness = new Thickness(1.5);
            if (isPressed)
                target.BorderBrush = Brush(p.Border);
            else
            {
                var bevel = new LinearGradientBrush
                {
                    StartPoint = new Point(0, 0),
                    EndPoint = new Point(1, 1)
                };
                bevel.GradientStops.Add(new GradientStop(p.BevelLight, 0.0));
                bevel.GradientStops.Add(new GradientStop(p.BevelLight, 0.49));
                bevel.GradientStops.Add(new GradientStop(p.Border, 0.50));
                bevel.GradientStops.Add(new GradientStop(p.Border, 1.0));
                bevel.Freeze();
                target.BorderBrush = bevel;
            }
            return;
        }
        target.BorderThickness = new Thickness(p.BorderWidth);
        target.BorderBrush = Brush(p.Border, p.IsLight ? 0.85 : 0.72);
    }

    public static Effect MakeShadow(AmbxstPalette p)
    {
        if (p.IsOled || p.SurfaceStyle == "win95_bevel") return null;
        return new DropShadowEffect
        {
            Color = Colors.Black,
            BlurRadius = p.SurfaceStyle == "aero" ? 18 : 20,
            ShadowDepth = 3,
            Opacity = p.IsLight ? 0.20 : 0.48
        };
    }
}

static class AmbxstIcons
{
    static readonly Dictionary<string, string> Paths = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        { "home", "M4,11 L12,4 L20,11 L20,20 L14,20 L14,14 L10,14 L10,20 L4,20 Z" },
        { "palette", "M12,3 C7,3 3,6.8 3,11.5 C3,14.5 5.4,16.5 8,16.5 L10,16.5 C10.8,16.5 11.4,17.2 11.2,18 C11,19.1 11.8,20.5 13.2,20.5 C17.5,20.5 21,16.5 21,11.8 C21,6.8 17,3 12,3 Z" },
        { "heart", "M12,20 C12,20 4,14.5 4,8.8 C4,6 6.2,4 8.8,4 C10.5,4 11.5,5 12,6.2 C12.5,5 13.5,4 15.2,4 C17.8,4 20,6 20,8.8 C20,14.5 12,20 12,20 Z" },
        { "sparkles", "M12,3 L13.8,8.2 L19,10 L13.8,11.8 L12,17 L10.2,11.8 L5,10 L10.2,8.2 Z M19,16 L20,18.5 L22,19.5 L20,20.5 L19,22.5 L18,20.5 L16,19.5 L18,18.5 Z" },
        { "settings", "M12,8.5 C13.9,8.5 15.5,10.1 15.5,12 C15.5,13.9 13.9,15.5 12,15.5 C10.1,15.5 8.5,13.9 8.5,12 C8.5,10.1 10.1,8.5 12,8.5 Z M12,3 L12,5.5 M12,18.5 L12,21 M3,12 L5.5,12 M18.5,12 L21,12 M5.6,5.6 L7.4,7.4 M16.6,16.6 L18.4,18.4 M18.4,5.6 L16.6,7.4 M7.4,16.6 L5.6,18.4" },
        { "pin", "M9,4 L15,4 L14,10 L17,13 L7,13 L10,10 Z M12,13 L12,21" },
        { "apps", "M4,4 L9,4 L9,9 L4,9 Z M10.5,4 L13.5,4 L13.5,9 L10.5,9 Z M15,4 L20,4 L20,9 L15,9 Z M4,10.5 L9,10.5 L9,13.5 L4,13.5 Z M10.5,10.5 L13.5,10.5 L13.5,13.5 L10.5,13.5 Z M15,10.5 L20,10.5 L20,13.5 L15,13.5 Z M4,15 L9,15 L9,20 L4,20 Z M10.5,15 L13.5,15 L13.5,20 L10.5,20 Z M15,15 L20,15 L20,20 L15,20 Z" },
        { "wifi", "M2,9 C7.5,4 16.5,4 22,9 M5.5,12.5 C9,9.2 15,9.2 18.5,12.5 M9,16 C10.7,14.5 13.3,14.5 15,16 M12,19.5 A1,1 0 1 1 11.99,19.5" },
        { "bluetooth", "M7,7 L17,17 L12,21 L12,3 L17,7 L7,17" },
        { "dnd", "M15,4 C10.5,4.5 7,8.4 7,13 C7,17.9 11.1,21.5 16,20.8 C13.2,19.6 11.5,16.8 11.5,13.6 C11.5,9.8 13.7,6.5 17,5 C16.3,4.3 15.7,4 15,4 Z" },
        { "coffee", "M4,8 L16,8 L16,15 C16,18.3 13.3,20 10,20 C6.7,20 4,18.3 4,15 Z M16,9 L18.5,9 C19.9,9 21,10.1 21,11.5 C21,12.9 19.9,14 18.5,14 L16,14 M8,4 L8,6 M12,4 L12,6" },
        { "gamepad", "M6,8 L18,8 C20.2,8 22,9.8 22,12 L21,17 C20.8,18.1 19.8,19 18.6,19 C17.7,19 16.9,18.5 16.5,17.7 L15,15 L9,15 L7.5,17.7 C7.1,18.5 6.3,19 5.4,19 C4.2,19 3.2,18.1 3,17 L2,12 C2,9.8 3.8,8 6,8 Z M7,11 L7,13 M6,12 L8,12 M16,11.5 A0.6,0.6 0 1 1 15.99,11.5 M18,12.5 A0.6,0.6 0 1 1 17.99,12.5" },
        { "lock", "M6,10 L18,10 L18,20 L6,20 Z M8,10 L8,7 C8,4.8 9.8,3 12,3 C14.2,3 16,4.8 16,7 L16,10 M12,14 L12,16" },
        { "sleep", "M15,4 C10.5,4.5 7,8.4 7,13 C7,17.9 11.1,21.5 16,20.8 C13.2,19.6 11.5,16.8 11.5,13.6 C11.5,9.8 13.7,6.5 17,5 C16.3,4.3 15.7,4 15,4 Z" },
        { "logout", "M10,4 L5,4 L5,20 L10,20 M14,8 L19,12 L14,16 M9,12 L19,12" },
        { "reboot", "M4,12 C4,7.6 7.6,4 12,4 C15.2,4 18,5.9 19.3,8.7 M20,4 L20,9 L15,9 M20,12 C20,16.4 16.4,20 12,20 C8.8,20 6,18.1 4.7,15.3" },
        { "power", "M12,3 L12,12 M7.2,6.2 C4.6,8.2 4,12 5.6,15.1 C7.2,18.1 10.8,19.7 14.2,18.8 C17.6,17.9 20,14.8 20,11.3 C20,8.9 18.8,6.7 16.8,5.4" },
        { "camera", "M4,7 L8,7 L10,4 L14,4 L16,7 L20,7 L20,19 L4,19 Z M12,10 C13.9,10 15.5,11.6 15.5,13.5 C15.5,15.4 13.9,17 12,17 C10.1,17 8.5,15.4 8.5,13.5 C8.5,11.6 10.1,10 12,10 Z" },
        { "terminal", "M4,5 L20,5 L20,19 L4,19 Z M7,10 L10,12.5 L7,15 M12,15 L17,15" },
        { "calc", "M5,3 L19,3 L19,21 L5,21 Z M8,6 L16,6 L16,9 L8,9 Z M8,12 L10,12 M12,12 L14,12 M16,12 L16,12 M8,15 L10,15 M12,15 L14,15 M8,18 L10,18 M12,18 L16,18" },
        { "play", "M8,5 L19,12 L8,19 Z" },
        { "pause", "M7,5 L10,5 L10,19 L7,19 Z M14,5 L17,5 L17,19 L14,19 Z" },
        { "prev", "M18,6 L10,12 L18,18 Z M7,6 L7,18" },
        { "next", "M6,6 L14,12 L6,18 Z M17,6 L17,18" },
        { "shuffle", "M16,4 L21,4 L21,9 M4,19 L9,14 M15,8 L21,4 M4,5 L9,10 M15,16 L21,20 M16,20 L21,20 L21,15" },
        { "volume", "M3,9 L3,15 L7,15 L12,20 L12,4 L7,9 Z M15,8 C17,9.5 17,14.5 15,16 M18,5.5 C21.5,8.5 21.5,15.5 18,18.5" },
        { "mute", "M3,9 L3,15 L7,15 L12,20 L12,4 L7,9 Z M16,9 L21,14 M21,9 L16,14" },
        { "mic", "M12,3 C10.3,3 9,4.3 9,6 L9,12 C9,13.7 10.3,15 12,15 C13.7,15 15,13.7 15,12 L15,6 C15,4.3 13.7,3 12,3 Z M6,11 C6,14.3 8.7,17 12,17 C15.3,17 18,14.3 18,11 M12,17 L12,21 M9,21 L15,21" },
        { "mic_off", "M12,3 C10.3,3 9,4.3 9,6 L9,12 C9,13.7 10.3,15 12,15 M6,11 C6,14.3 8.7,17 12,17 M4,4 L20,20 M12,17 L12,21" },
        { "brightness", "M12,7 C14.8,7 17,9.2 17,12 C17,14.8 14.8,17 12,17 C9.2,17 7,14.8 7,12 C7,9.2 9.2,7 12,7 Z M12,2 L12,4 M12,20 L12,22 M2,12 L4,12 M20,12 L22,12 M5,5 L6.5,6.5 M17.5,17.5 L19,19 M19,5 L17.5,6.5 M6.5,17.5 L5,19" },
        { "sun", "M12,7 C14.8,7 17,9.2 17,12 C17,14.8 14.8,17 12,17 C9.2,17 7,14.8 7,12 C7,9.2 9.2,7 12,7 Z M12,2 L12,4 M12,20 L12,22 M2,12 L4,12 M20,12 L22,12 M5,5 L6.5,6.5 M17.5,17.5 L19,19 M19,5 L17.5,6.5 M6.5,17.5 L5,19" },
        { "moon", "M15,4 C10.5,4.5 7,8.4 7,13 C7,17.9 11.1,21.5 16,20.8 C13.2,19.6 11.5,16.8 11.5,13.6 C11.5,9.8 13.7,6.5 17,5 C16.3,4.3 15.7,4 15,4 Z" },
        { "calendar", "M4,5 L20,5 L20,20 L4,20 Z M8,3 L8,7 M16,3 L16,7 M4,9 L20,9" },
        { "bell", "M6,16 L18,16 L17,14 L17,10 C17,7.2 14.8,5 12,5 C9.2,5 7,7.2 7,10 L7,14 Z M10,19 C10.5,20 13.5,20 14,19" },
        { "close", "M6,6 L18,18 M18,6 L6,18" },
        { "search", "M10.5,4 C14.1,4 17,6.9 17,10.5 C17,14.1 14.1,17 10.5,17 C6.9,17 4,14.1 4,10.5 C4,6.9 6.9,4 10.5,4 Z M15.2,15.2 L20,20" },
        { "check", "M5,12.5 L10,17 L19,7" },
        { "arrow_left", "M15,6 L9,12 L15,18" },
        { "arrow_right", "M9,6 L15,12 L9,18" },
        { "cpu", "M7,7 L17,7 L17,17 L7,17 Z M9,3 L9,7 M15,3 L15,7 M9,17 L9,21 M15,17 L15,21 M3,9 L7,9 M3,15 L7,15 M17,9 L21,9 M17,15 L21,15" },
        { "widgets", "M4,4 L10,4 L10,10 L4,10 Z M14,4 L20,4 L20,10 L14,10 Z M4,14 L10,14 L10,20 L4,20 Z M14,14 L20,14 L20,20 L14,20 Z" }
    };

    static readonly HashSet<string> FilledIcons = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "apps", "play", "pause", "sparkles", "heart"
    };

    public static Viewbox MakeIcon(string name, Brush brush, double size)
    {
        if (string.Equals(name, "ambxst", StringComparison.OrdinalIgnoreCase))
            return MakeAmbxstMascot(brush, Brushes.Transparent, size);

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

    public static Viewbox MakeAmbxstMascot(Brush bodyBrush, Brush eyeBrush, double size)
    {
        // Spiky Ambxst flame mascot silhouette + two expressive eyes
        const string bodyPath = "M12,2 L14.5,6.2 L19.2,4.5 L17.6,9.5 L21.8,11.6 L18.2,14.8 L19.5,19.4 L14.6,18.2 L12,21.5 L9.4,18.2 L4.5,19.4 L5.8,14.8 L2.2,11.6 L6.4,9.5 L4.8,4.5 L9.5,6.2 Z";
        var canvas = new Canvas { Width = 24, Height = 24 };
        var body = new System.Windows.Shapes.Path
        {
            Width = 24,
            Height = 24,
            Data = Geometry.Parse(bodyPath),
            Fill = bodyBrush
        };
        canvas.Children.Add(body);

        Brush actualEye = (eyeBrush == null || eyeBrush == Brushes.Transparent) ? Brushes.Black : eyeBrush;
        var e1 = new Ellipse { Width = 2.8, Height = 3.2, Fill = actualEye };
        Canvas.SetLeft(e1, 8.2);
        Canvas.SetTop(e1, 10.6);
        var e2 = new Ellipse { Width = 2.8, Height = 3.2, Fill = actualEye };
        Canvas.SetLeft(e2, 13.0);
        Canvas.SetTop(e2, 10.6);
        canvas.Children.Add(e1);
        canvas.Children.Add(e2);

        return new Viewbox
        {
            Width = size,
            Height = size,
            Stretch = Stretch.Uniform,
            Child = canvas
        };
    }
}

static class AmbxstUi
{
    public static TextBlock MakeText(string text, double size, Brush fg, FontWeight weight)
    {
        return new TextBlock
        {
            Text = text ?? "",
            FontFamily = new FontFamily("Segoe UI"),
            FontSize = size,
            FontWeight = weight,
            Foreground = fg,
            TextTrimming = TextTrimming.CharacterEllipsis
        };
    }

    public static Border MakeIconBtn(string iconName, double boxSize, double iconSize, AmbxstPalette pal, Action onClick)
    {
        double r = pal.SurfaceStyle == "win95_bevel" ? 0.0 : Math.Min(10.0, pal.CornerRadius * 0.65);
        var icon = string.Equals(iconName, "ambxst", StringComparison.OrdinalIgnoreCase)
            ? AmbxstIcons.MakeAmbxstMascot(AmbxstPalette.Brush(pal.Text), AmbxstPalette.Brush(pal.BgBase), iconSize)
            : AmbxstIcons.MakeIcon(iconName, AmbxstPalette.Brush(pal.Text), iconSize);
        var bd = new Border
        {
            Width = boxSize,
            Height = boxSize,
            CornerRadius = new CornerRadius(r),
            Background = AmbxstPalette.Brush(pal.BgControl, 0.85),
            Cursor = Cursors.Hand,
            Child = icon
        };
        AmbxstPalette.ApplySurfaceBorder(bd, pal, 0.9, false);
        bd.MouseEnter += delegate { bd.Background = AmbxstPalette.Brush(pal.BgHover, 0.95); };
        bd.MouseLeave += delegate { bd.Background = AmbxstPalette.Brush(pal.BgControl, 0.85); };
        if (onClick != null)
            bd.MouseLeftButtonDown += delegate(object s, MouseButtonEventArgs e) { e.Handled = true; onClick(); };
        return bd;
    }

    public static Border MakePillBtn(string text, double height, AmbxstPalette pal, bool active, Action onClick)
    {
        double r = pal.SurfaceStyle == "win95_bevel" ? 0.0 : Math.Min(10.0, pal.CornerRadius * 0.65);
        var lbl = MakeText(text, 11.5, AmbxstPalette.Brush(active ? pal.OnAccent : pal.Text), FontWeights.SemiBold);
        lbl.HorizontalAlignment = HorizontalAlignment.Center;
        lbl.VerticalAlignment = VerticalAlignment.Center;
        var bd = new Border
        {
            Height = height,
            CornerRadius = new CornerRadius(r),
            Padding = new Thickness(10, 0, 10, 0),
            Background = active ? AmbxstPalette.Brush(pal.Accent) : AmbxstPalette.Brush(pal.BgControl, 0.80),
            Cursor = Cursors.Hand,
            Child = lbl
        };
        AmbxstPalette.ApplySurfaceBorder(bd, pal, 0.9, active);
        bd.MouseEnter += delegate { if (!active) bd.Background = AmbxstPalette.Brush(pal.BgHover, 0.95); };
        bd.MouseLeave += delegate { if (!active) bd.Background = AmbxstPalette.Brush(pal.BgControl, 0.80); };
        if (onClick != null)
            bd.MouseLeftButtonDown += delegate(object s, MouseButtonEventArgs e) { e.Handled = true; onClick(); };
        return bd;
    }
}

sealed class AmbxstToggleSwitch : Border
{
    readonly Border knob;
    AmbxstPalette pal;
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

    public AmbxstToggleSwitch(bool initial, AmbxstPalette palette)
    {
        isChecked = initial;
        pal = palette;
        Width = 38;
        Height = 20;
        BorderThickness = new Thickness(1);
        Cursor = Cursors.Hand;
        VerticalAlignment = VerticalAlignment.Center;

        knob = new Border
        {
            Width = 14,
            Height = 14,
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

    public void ApplyPalette(AmbxstPalette palette)
    {
        pal = palette;
        UpdateVisual();
    }

    void UpdateVisual()
    {
        if (pal == null) return;
        bool sq = pal.SurfaceStyle == "win95_bevel";
        CornerRadius = new CornerRadius(sq ? 0 : 10);
        knob.CornerRadius = new CornerRadius(sq ? 0 : 7);
        if (isChecked)
        {
            Background = AmbxstPalette.Brush(pal.AccentStrong, sq ? 1.0 : 0.38);
            BorderBrush = AmbxstPalette.Brush(pal.Accent, 0.95);
            knob.Background = AmbxstPalette.Brush(sq ? pal.OnAccent : pal.Accent);
            knob.Margin = new Thickness(20, 0, 0, 0);
        }
        else
        {
            Background = AmbxstPalette.Brush(pal.BgControl, 0.92);
            BorderBrush = AmbxstPalette.Brush(pal.TextMuted, 0.55);
            knob.Background = AmbxstPalette.Brush(pal.TextMuted);
            knob.Margin = new Thickness(2, 0, 0, 0);
        }
    }
}

sealed class AmbxstSlider : Grid
{
    readonly Border trackBg;
    readonly Border trackFill;
    readonly Border thumb;
    AmbxstPalette pal;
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

    public AmbxstSlider(double min, double max, double initial, AmbxstPalette palette)
    {
        minVal = min;
        maxVal = max > min ? max : min + 1.0;
        val = Math.Max(minVal, Math.Min(maxVal, initial));
        pal = palette;
        Height = 20;
        Background = Brushes.Transparent;
        Cursor = Cursors.Hand;

        trackBg = new Border { Height = 4, CornerRadius = new CornerRadius(2), VerticalAlignment = VerticalAlignment.Center };
        trackFill = new Border { Height = 4, CornerRadius = new CornerRadius(2), HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center, Width = 20 };
        thumb = new Border { Width = 12, Height = 12, CornerRadius = new CornerRadius(6), HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center, BorderThickness = new Thickness(1.5) };

        Children.Add(trackBg);
        Children.Add(trackFill);
        Children.Add(thumb);

        SizeChanged += delegate { UpdateLayoutVisual(); };
        MouseLeftButtonDown += delegate(object s, MouseButtonEventArgs e)
        {
            e.Handled = true;
            dragging = true;
            CaptureMouse();
            UpdateFromX(e.GetPosition(this).X);
        };
        MouseMove += delegate(object s, MouseEventArgs e) { if (dragging) UpdateFromX(e.GetPosition(this).X); };
        MouseLeftButtonUp += delegate(object s, MouseButtonEventArgs e)
        {
            if (!dragging) return;
            e.Handled = true;
            dragging = false;
            ReleaseMouseCapture();
            UpdateFromX(e.GetPosition(this).X);
        };
        LostMouseCapture += delegate { dragging = false; };

        ApplyPalette(palette);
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

    public void ApplyPalette(AmbxstPalette palette)
    {
        pal = palette;
        bool sq = pal.SurfaceStyle == "win95_bevel";
        trackBg.CornerRadius = new CornerRadius(sq ? 0 : 2);
        trackFill.CornerRadius = new CornerRadius(sq ? 0 : 2);
        thumb.CornerRadius = new CornerRadius(sq ? 0 : 6);
        trackBg.Background = AmbxstPalette.Brush(pal.BgHover, 0.90);
        trackFill.Background = AmbxstPalette.Brush(pal.Accent);
        thumb.Background = AmbxstPalette.Brush(pal.Accent);
        thumb.BorderBrush = AmbxstPalette.Brush(pal.BgBase);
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

sealed class AmbxstVerticalSlider : Grid
{
    readonly Border trackBg;
    readonly Border trackFill;
    readonly Border thumb;
    AmbxstPalette pal;
    double val = 0.5;
    bool dragging;

    public event Action<double> ValueChanged;

    public bool IsDragging { get { return dragging; } }

    public double Value
    {
        get { return val; }
        set
        {
            double clamped = Math.Max(0.0, Math.Min(1.0, value));
            if (Math.Abs(clamped - val) < 0.002) return;
            val = clamped;
            UpdateLayoutVisual();
        }
    }

    public AmbxstVerticalSlider(double initial, AmbxstPalette palette)
    {
        val = Math.Max(0.0, Math.Min(1.0, initial));
        pal = palette;
        Width = 22;
        Background = Brushes.Transparent;
        Cursor = Cursors.Hand;

        trackBg = new Border { Width = 4, CornerRadius = new CornerRadius(2), HorizontalAlignment = HorizontalAlignment.Center };
        trackFill = new Border { Width = 4, CornerRadius = new CornerRadius(2), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Bottom, Height = 20 };
        thumb = new Border { Width = 12, Height = 12, CornerRadius = new CornerRadius(6), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Bottom, BorderThickness = new Thickness(1.5) };

        Children.Add(trackBg);
        Children.Add(trackFill);
        Children.Add(thumb);

        SizeChanged += delegate { UpdateLayoutVisual(); };
        MouseLeftButtonDown += delegate(object s, MouseButtonEventArgs e)
        {
            e.Handled = true;
            dragging = true;
            CaptureMouse();
            UpdateFromY(e.GetPosition(this).Y);
        };
        MouseMove += delegate(object s, MouseEventArgs e) { if (dragging) UpdateFromY(e.GetPosition(this).Y); };
        MouseLeftButtonUp += delegate(object s, MouseButtonEventArgs e)
        {
            if (!dragging) return;
            e.Handled = true;
            dragging = false;
            ReleaseMouseCapture();
            UpdateFromY(e.GetPosition(this).Y);
        };
        LostMouseCapture += delegate { dragging = false; };

        ApplyPalette(palette);
    }

    void UpdateFromY(double y)
    {
        double h = ActualHeight;
        if (h <= 12) return;
        double usable = Math.Max(1.0, h - 12.0);
        double norm = 1.0 - Math.Max(0.0, Math.Min(1.0, (y - 6.0) / usable));
        val = norm;
        UpdateLayoutVisual();
        if (ValueChanged != null) ValueChanged(val);
    }

    public void ApplyPalette(AmbxstPalette palette)
    {
        pal = palette;
        bool sq = pal.SurfaceStyle == "win95_bevel";
        trackBg.CornerRadius = new CornerRadius(sq ? 0 : 2);
        trackFill.CornerRadius = new CornerRadius(sq ? 0 : 2);
        thumb.CornerRadius = new CornerRadius(sq ? 0 : 6);
        trackBg.Background = AmbxstPalette.Brush(pal.BgHover, 0.90);
        trackFill.Background = AmbxstPalette.Brush(pal.Accent);
        thumb.Background = AmbxstPalette.Brush(pal.Accent);
        thumb.BorderBrush = AmbxstPalette.Brush(pal.BgBase);
    }

    void UpdateLayoutVisual()
    {
        double h = ActualHeight;
        if (h <= 12) return;
        double usable = Math.Max(1.0, h - 12.0);
        double yBottom = val * usable;
        trackFill.Height = Math.Max(4.0, yBottom + 6.0);
        thumb.Margin = new Thickness(0, 0, 0, yBottom);
    }
}
#endif
