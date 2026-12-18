// Walker-style App Launcher, Calendar Popup, ml. Welcome Fastfetch Card, Keybinds,
// Power Modal, OSD Pill, and Toasts for DiyarDesk ML4W Shell. Strictly C# 5 compatible.

#if HAS_WPF_VIDEO
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

sealed class Ml4wLauncherModal : Border
{
    sealed class LauncherItem
    {
        public string Title = "";
        public string Subtitle = "";
        public string Kind = "app"; // app, calc, wallpaper
        public string Payload = "";
        public WinAppEntry App;
    }

    readonly IMl4wHostActions actions;
    readonly WinAppIndexer appIndexer;
    Ml4wPalette pal;
    double opacity = 0.85;
    bool blur = true;
    bool transparentBorder;

    readonly Border searchWrap;
    readonly TextBox searchBox;
    readonly TextBlock searchPlaceholder;
    readonly StackPanel resultsStack = new StackPanel { Orientation = Orientation.Vertical };
    readonly TextBlock footerHints;
    readonly List<LauncherItem> currentItems = new List<LauncherItem>();
    readonly List<Border> rowBorders = new List<Border>();
    readonly Dictionary<string, ImageSource> appIconCache = new Dictionary<string, ImageSource>(StringComparer.OrdinalIgnoreCase);
    int selectedIndex;

    public Ml4wLauncherModal(IMl4wHostActions actions, WinAppIndexer appIndexer)
    {
        this.actions = actions;
        this.appIndexer = appIndexer;
        this.pal = actions.GetPalette();

        Width = 500;
        CornerRadius = new CornerRadius(14);
        BorderThickness = new Thickness(1);
        Padding = new Thickness(14);

        var root = new StackPanel { Orientation = Orientation.Vertical };

        searchWrap = new Border
        {
            Height = 38,
            CornerRadius = new CornerRadius(8),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(12, 0, 12, 0),
            Margin = new Thickness(0, 0, 0, 10)
        };
        var inputHost = new Grid { VerticalAlignment = VerticalAlignment.Center };
        searchPlaceholder = Ml4wUiHelpers.MakeText("Search apps, =math, or @wallpaper...", 13, Ml4wPalette.Brush(pal.TextMuted), FontWeights.Normal);
        searchPlaceholder.VerticalAlignment = VerticalAlignment.Center;
        searchPlaceholder.IsHitTestVisible = false;

        searchBox = new TextBox
        {
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            FontFamily = new FontFamily("Segoe UI"),
            FontSize = 13.5,
            VerticalAlignment = VerticalAlignment.Center
        };
        searchBox.PreviewMouseLeftButtonDown += delegate { actions.RequestInputFocus(searchBox); };
        searchBox.PreviewKeyDown += OnSearchKeyDown;
        searchBox.TextChanged += delegate
        {
            searchPlaceholder.Visibility = string.IsNullOrEmpty(searchBox.Text) ? Visibility.Visible : Visibility.Collapsed;
            RebuildResults();
        };
        inputHost.Children.Add(searchPlaceholder);
        inputHost.Children.Add(searchBox);
        searchWrap.Child = inputHost;

        footerHints = Ml4wUiHelpers.MakeText(
            "open+next  Shift+Enter    pin  Ctrl+P    quick  F1-F7    start  Enter",
            10.5, Ml4wPalette.Brush(pal.TextMuted), FontWeights.Medium);
        footerHints.HorizontalAlignment = HorizontalAlignment.Right;
        footerHints.Margin = new Thickness(0, 10, 4, 0);

        root.Children.Add(searchWrap);
        root.Children.Add(resultsStack);
        root.Children.Add(footerHints);
        Child = root;

        ApplyVisualStyle(pal, opacity, blur, transparentBorder);
    }

    public void OnOpened()
    {
        searchBox.Text = "";
        selectedIndex = 0;
        RebuildResults();
    }

    public void FocusInput()
    {
        searchBox.Focus();
        Keyboard.Focus(searchBox);
        searchBox.CaretIndex = searchBox.Text.Length;
    }

    void OnSearchKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            actions.CloseModals();
            e.Handled = true;
            return;
        }
        if (e.Key == Key.Down)
        {
            if (currentItems.Count > 0)
            {
                selectedIndex = (selectedIndex + 1) % currentItems.Count;
                RenderRows();
            }
            e.Handled = true;
            return;
        }
        if (e.Key == Key.Up)
        {
            if (currentItems.Count > 0)
            {
                selectedIndex = (selectedIndex - 1 + currentItems.Count) % currentItems.Count;
                RenderRows();
            }
            e.Handled = true;
            return;
        }
        if (e.Key == Key.Enter)
        {
            bool keepOpen = (Keyboard.Modifiers & ModifierKeys.Shift) != 0;
            ExecuteAt(selectedIndex, keepOpen);
            e.Handled = true;
            return;
        }
        if (e.Key >= Key.F1 && e.Key <= Key.F7)
        {
            int idx = (int)(e.Key - Key.F1);
            ExecuteAt(idx, false);
            e.Handled = true;
            return;
        }
        if (e.Key == Key.P && (Keyboard.Modifiers & ModifierKeys.Control) != 0)
        {
            if (selectedIndex >= 0 && selectedIndex < currentItems.Count)
            {
                LauncherItem it = currentItems[selectedIndex];
                if (it.Kind == "app" && it.App != null)
                {
                    actions.TogglePinApp(it.App.LaunchPath, it.App.Name);
                    actions.ShowToast("Bottom Dock", "Toggled pin: " + it.Title, "pin");
                }
            }
            e.Handled = true;
        }
    }

    void RebuildResults()
    {
        currentItems.Clear();
        selectedIndex = 0;
        string raw = (searchBox.Text ?? "").Trim();

        if (raw.StartsWith("@", StringComparison.Ordinal))
        {
            string wq = raw.Substring(1).Trim().ToLowerInvariant();
            List<SwitcherThemeItem> wps = actions.GetWallpaperItems();
            for (int i = 0; i < wps.Count && currentItems.Count < 7; i++)
            {
                var w = wps[i];
                if (!string.IsNullOrEmpty(wq) && !(w.Name ?? "").ToLowerInvariant().Contains(wq) && !(w.Id ?? "").ToLowerInvariant().Contains(wq))
                    continue;
                currentItems.Add(new LauncherItem
                {
                    Title = w.Name ?? w.Id,
                    Subtitle = "Switch wallpaper (" + w.Id + ")",
                    Kind = "wallpaper",
                    Payload = w.Id
                });
            }
            RenderRows();
            return;
        }

        string mathQuery = raw.StartsWith("=", StringComparison.Ordinal) ? raw.Substring(1).Trim() : raw;
        string mathFmt;
        if (!string.IsNullOrEmpty(mathQuery) && WinExpressionEvaluator.TryEvaluate(mathQuery, out mathFmt))
        {
            currentItems.Add(new LauncherItem
            {
                Title = "= " + mathFmt,
                Subtitle = "Copy result to clipboard",
                Kind = "calc",
                Payload = mathFmt
            });
        }

        List<WinAppEntry> apps = appIndexer.Search(raw, 7 - currentItems.Count);
        if (!string.IsNullOrEmpty(raw))
        {
            string lq = raw.ToLowerInvariant();
            bool matchShell = "ml4w sidebar control center topbar status bar dock panel ayar kontrol".Contains(lq)
                || lq.Contains("ml4w") || lq.Contains("sidebar") || lq.Contains("control")
                || lq.Contains("bar") || lq.Contains("dock") || lq.Contains("ayar") || lq.Contains("kontrol");
            if (matchShell)
            {
                currentItems.Add(new LauncherItem
                {
                    Title = "ML4W Control Center",
                    Subtitle = "Open right sidebar & widget settings (Ctrl+Alt+S)",
                    Kind = "ml4w_cmd",
                    Payload = "sidebar"
                });
                if (!actions.GetShowTopBar() && currentItems.Count < 7)
                {
                    currentItems.Add(new LauncherItem
                    {
                        Title = "Show Top Status Bar",
                        Subtitle = "Restore ML4W floating top bar",
                        Kind = "ml4w_cmd",
                        Payload = "show_topbar"
                    });
                }
                if (!actions.GetShowDock() && currentItems.Count < 7)
                {
                    currentItems.Add(new LauncherItem
                    {
                        Title = "Show Bottom Dock",
                        Subtitle = "Restore ML4W bottom floating dock",
                        Kind = "ml4w_cmd",
                        Payload = "show_dock"
                    });
                }
            }
            bool matchHypr = "hypr hyprland gap gaps tile tiling bosluk pencere".Contains(lq)
                || lq.Contains("hypr") || lq.Contains("gap") || lq.Contains("tile") || lq.Contains("bosluk");
            if (matchHypr)
            {
                if (currentItems.Count < 7)
                {
                    currentItems.Add(new LauncherItem
                    {
                        Title = actions.GetHyprGaps() ? "Disable Hyprland Gaps Mode" : "Enable Hyprland Gaps Mode",
                        Subtitle = "Outer & inner margins around windows (" + actions.GetHyprOuterGap() + "px / " + actions.GetHyprInnerGap() + "px)",
                        Kind = "ml4w_cmd",
                        Payload = "hypr_gaps"
                    });
                }
                if (currentItems.Count < 7)
                {
                    currentItems.Add(new LauncherItem
                    {
                        Title = actions.GetHyprAutoTile() ? "Disable Hyprland Auto-Tile" : "Enable Hyprland Auto-Tile",
                        Subtitle = "Automatic master-stack tiling with inner gaps",
                        Kind = "ml4w_cmd",
                        Payload = "hypr_tile"
                    });
                }
            }
        }
        for (int i = 0; i < apps.Count && currentItems.Count < 7; i++)
        {
            currentItems.Add(new LauncherItem
            {
                Title = apps[i].Name,
                Subtitle = apps[i].Subtitle,
                Kind = "app",
                Payload = apps[i].LaunchPath,
                App = apps[i]
            });
        }
        RenderRows();
    }

    void RenderRows()
    {
        resultsStack.Children.Clear();
        rowBorders.Clear();
        if (currentItems.Count == 0)
        {
            var empty = Ml4wUiHelpers.MakeText("No matching applications", 12, Ml4wPalette.Brush(pal.TextMuted), FontWeights.Normal);
            empty.Margin = new Thickness(8, 12, 8, 12);
            resultsStack.Children.Add(empty);
            return;
        }

        for (int i = 0; i < currentItems.Count; i++)
        {
            LauncherItem item = currentItems[i];
            bool sel = i == selectedIndex;
            var g = new Grid();
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            UIElement iconEl = BuildRowIcon(item, sel);
            var iconWrap = new Border
            {
                Width = 30,
                Height = 30,
                Margin = new Thickness(0, 0, 10, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Child = iconEl
            };

            var copy = new StackPanel { Orientation = Orientation.Vertical, VerticalAlignment = VerticalAlignment.Center };
            var titleLbl = Ml4wUiHelpers.MakeText(item.Title, 12.5,
                Ml4wPalette.Brush(sel ? pal.OnAccent : pal.Text), FontWeights.SemiBold);
            var subLbl = Ml4wUiHelpers.MakeText(item.Subtitle, 10.5,
                Ml4wPalette.Brush(sel ? pal.OnAccent : pal.TextMuted, sel ? 0.78 : 1.0), FontWeights.Normal);
            copy.Children.Add(titleLbl);
            copy.Children.Add(subLbl);

            var fKeyLbl = Ml4wUiHelpers.MakeText("F" + (i + 1).ToString(), 10,
                Ml4wPalette.Brush(sel ? pal.OnAccent : pal.TextMuted), FontWeights.SemiBold);
            fKeyLbl.HorizontalAlignment = HorizontalAlignment.Center;
            fKeyLbl.VerticalAlignment = VerticalAlignment.Center;
            var fKeyCap = new Border
            {
                Width = 28,
                Height = 22,
                CornerRadius = new CornerRadius(5),
                BorderThickness = new Thickness(1),
                Background = Ml4wPalette.Brush(sel ? pal.OnAccent : pal.BgControl, sel ? 0.14 : 0.85),
                BorderBrush = Ml4wPalette.Brush(sel ? pal.OnAccent : pal.Border, 0.35),
                VerticalAlignment = VerticalAlignment.Center,
                Child = fKeyLbl
            };

            Grid.SetColumn(iconWrap, 0);
            Grid.SetColumn(copy, 1);
            Grid.SetColumn(fKeyCap, 2);
            g.Children.Add(iconWrap);
            g.Children.Add(copy);
            g.Children.Add(fKeyCap);

            var rowBd = new Border
            {
                Height = 46,
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(10, 4, 10, 4),
                Margin = new Thickness(0, 2, 0, 2),
                Cursor = Cursors.Hand,
                Background = sel ? Ml4wPalette.Brush(pal.Accent) : Brushes.Transparent,
                Child = g
            };
            int capturedIdx = i;
            rowBd.MouseEnter += delegate
            {
                if (selectedIndex != capturedIdx)
                {
                    selectedIndex = capturedIdx;
                    RenderRows();
                }
            };
            rowBd.MouseLeftButtonDown += delegate(object s, MouseButtonEventArgs e)
            {
                e.Handled = true;
                ExecuteAt(capturedIdx, (Keyboard.Modifiers & ModifierKeys.Shift) != 0);
            };
            rowBorders.Add(rowBd);
            resultsStack.Children.Add(rowBd);
        }
    }

    UIElement BuildRowIcon(LauncherItem item, bool selected)
    {
        if (item.Kind == "wallpaper")
            return Ml4wIcons.MakeIcon("wallpaper", Ml4wPalette.Brush(selected ? pal.OnAccent : pal.Accent), 18);
        if (item.Kind == "calc")
            return Ml4wIcons.MakeIcon("sparkles", Ml4wPalette.Brush(selected ? pal.OnAccent : pal.Accent), 18);
        if (item.Kind == "ml4w_cmd")
            return Ml4wIcons.MakeIcon(item.Payload == "show_dock" ? "dock" : "settings", Ml4wPalette.Brush(selected ? pal.OnAccent : pal.Accent), 18);

        ImageSource bmp = ResolveLaunchIcon(item.Payload);
        if (bmp != null)
        {
            return new Image
            {
                Source = bmp,
                Width = 24,
                Height = 24,
                Stretch = Stretch.Uniform
            };
        }
        return Ml4wIcons.MakeIcon("grid_apps", Ml4wPalette.Brush(selected ? pal.OnAccent : pal.TextMuted), 18);
    }

    ImageSource ResolveLaunchIcon(string launchPath)
    {
        if (string.IsNullOrEmpty(launchPath)) return null;
        ImageSource cached;
        if (appIconCache.TryGetValue(launchPath, out cached)) return cached;
        ImageSource src = null;
        try
        {
            string resolved = ResolveShortcutTarget(launchPath);
            string target = !string.IsNullOrEmpty(resolved) && File.Exists(resolved) ? resolved : launchPath;
            if (File.Exists(target))
            {
                using (System.Drawing.Icon ico = System.Drawing.Icon.ExtractAssociatedIcon(target))
                {
                    if (ico != null && ico.Handle != IntPtr.Zero)
                    {
                        src = Imaging.CreateBitmapSourceFromHIcon(ico.Handle, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                        src.Freeze();
                    }
                }
            }
        }
        catch { src = null; }
        if (appIconCache.Count > 128) appIconCache.Clear();
        appIconCache[launchPath] = src;
        return src;
    }

    static string ResolveShortcutTarget(string lnkPath)
    {
        if (string.IsNullOrEmpty(lnkPath) || !lnkPath.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase))
            return lnkPath;
        try
        {
            Type shellType = Type.GetTypeFromProgID("WScript.Shell");
            if (shellType == null) return lnkPath;
            object shell = Activator.CreateInstance(shellType);
            object sc = shellType.InvokeMember("CreateShortcut", System.Reflection.BindingFlags.InvokeMethod, null, shell, new object[] { lnkPath });
            if (sc != null)
            {
                string target = sc.GetType().InvokeMember("TargetPath", System.Reflection.BindingFlags.GetProperty, null, sc, null) as string;
                if (!string.IsNullOrEmpty(target)) return target;
            }
        }
        catch { }
        return lnkPath;
    }

    void ExecuteAt(int idx, bool keepOpen)
    {
        if (idx < 0 || idx >= currentItems.Count) return;
        LauncherItem item = currentItems[idx];
        if (!keepOpen) actions.CloseModals();

        if (item.Kind == "wallpaper")
        {
            actions.SwitchWallpaper(item.Payload);
            return;
        }
        if (item.Kind == "calc")
        {
            try { Clipboard.SetText(item.Payload); } catch { }
            actions.ShowToast("Calculator", "Copied: " + item.Payload, "sparkles");
            return;
        }
        if (item.Kind == "ml4w_cmd")
        {
            if (item.Payload == "sidebar") actions.TogglePanel("sidebar");
            else if (item.Payload == "show_topbar") actions.SetShowTopBar(true);
            else if (item.Payload == "show_dock") actions.SetShowDock(true);
            else if (item.Payload == "hypr_gaps") actions.SetHyprGaps(!actions.GetHyprGaps());
            else if (item.Payload == "hypr_tile") actions.SetHyprAutoTile(!actions.GetHyprAutoTile());
            return;
        }
        if (item.App != null)
            WinAppIndexer.Launch(item.App);
    }

    public void ApplyVisualStyle(Ml4wPalette p, double op, bool bl, bool tb)
    {
        pal = p;
        opacity = op;
        blur = bl;
        transparentBorder = tb;

        Background = Ml4wPalette.MakePanelBackground(p, Math.Max(0.75, op), bl);
        BorderBrush = Ml4wPalette.MakePanelBorder(p, op, tb);
        Effect = Ml4wPalette.MakePanelShadow(p, bl);

        searchWrap.Background = Ml4wPalette.Brush(p.BgControl, 0.90);
        searchWrap.BorderBrush = Ml4wPalette.Brush(p.Accent, 0.75);
        searchBox.Foreground = Ml4wPalette.Brush(p.Text);
        searchBox.CaretBrush = Ml4wPalette.Brush(p.Accent);
        searchPlaceholder.Foreground = Ml4wPalette.Brush(p.TextMuted);
        footerHints.Foreground = Ml4wPalette.Brush(p.TextMuted);
        RenderRows();
    }
}

sealed class Ml4wCalendarPopup : Border
{
    Ml4wPalette pal;
    DateTime viewMonth = new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1);
    readonly TextBlock lblMonth;
    readonly Border prevBtn, nextBtn, todayBtn;
    readonly Grid calGrid = new Grid();

    public Ml4wCalendarPopup(Ml4wPalette palette)
    {
        pal = palette;
        Width = 294;
        CornerRadius = new CornerRadius(14);
        BorderThickness = new Thickness(1);
        Padding = new Thickness(14);

        var root = new StackPanel { Orientation = Orientation.Vertical };
        var head = new Grid { Margin = new Thickness(0, 0, 0, 10) };
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        prevBtn = Ml4wUiHelpers.MakeIconTile("chevron_left", 26, 13, 6, pal, delegate
        {
            viewMonth = viewMonth.AddMonths(-1);
            Rebuild();
        });
        lblMonth = Ml4wUiHelpers.MakeText("", 12.5, Ml4wPalette.Brush(pal.Text), FontWeights.Bold);
        lblMonth.HorizontalAlignment = HorizontalAlignment.Center;
        lblMonth.VerticalAlignment = VerticalAlignment.Center;
        todayBtn = Ml4wUiHelpers.MakeOutlinePillBtn("Today", 24, pal, delegate { ResetToToday(); });
        todayBtn.Margin = new Thickness(0, 0, 6, 0);
        nextBtn = Ml4wUiHelpers.MakeIconTile("chevron_right", 26, 13, 6, pal, delegate
        {
            viewMonth = viewMonth.AddMonths(1);
            Rebuild();
        });

        Grid.SetColumn(prevBtn, 0);
        Grid.SetColumn(lblMonth, 1);
        Grid.SetColumn(todayBtn, 2);
        Grid.SetColumn(nextBtn, 3);
        head.Children.Add(prevBtn);
        head.Children.Add(lblMonth);
        head.Children.Add(todayBtn);
        head.Children.Add(nextBtn);

        for (int c = 0; c < 8; c++)
            calGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        for (int r = 0; r < 7; r++)
            calGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(28) });

        root.Children.Add(head);
        root.Children.Add(calGrid);
        Child = root;
        Rebuild();
    }

    public void ResetToToday()
    {
        viewMonth = new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1);
        Rebuild();
    }

    void Rebuild()
    {
        if (pal == null) return;
        lblMonth.Text = viewMonth.ToString("MMMM yyyy", CultureInfo.InvariantCulture);
        calGrid.Children.Clear();

        string[] headers = { "Wk", "Mo", "Tu", "We", "Th", "Fr", "Sa", "Su" };
        for (int c = 0; c < 8; c++)
        {
            var h = Ml4wUiHelpers.MakeText(headers[c], 10.5,
                Ml4wPalette.Brush(c == 0 ? pal.Accent : pal.TextMuted, c == 0 ? 0.78 : 1.0),
                FontWeights.SemiBold);
            h.HorizontalAlignment = HorizontalAlignment.Center;
            h.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetRow(h, 0);
            Grid.SetColumn(h, c);
            calGrid.Children.Add(h);
        }

        int offset = ((int)viewMonth.DayOfWeek + 6) % 7; // Monday = 0
        DateTime gridStart = viewMonth.AddDays(-offset);
        DateTime today = DateTime.Today;
        System.Globalization.Calendar isoCal = CultureInfo.InvariantCulture.Calendar;

        for (int r = 0; r < 6; r++)
        {
            DateTime rowDate = gridStart.AddDays(r * 7);
            int wk = isoCal.GetWeekOfYear(rowDate, CalendarWeekRule.FirstFourDayWeek, DayOfWeek.Monday);
            var wkLbl = Ml4wUiHelpers.MakeText(wk.ToString(), 10, Ml4wPalette.Brush(pal.Accent, 0.75), FontWeights.SemiBold);
            wkLbl.HorizontalAlignment = HorizontalAlignment.Center;
            wkLbl.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetRow(wkLbl, r + 1);
            Grid.SetColumn(wkLbl, 0);
            calGrid.Children.Add(wkLbl);

            for (int c = 0; c < 7; c++)
            {
                DateTime d = rowDate.AddDays(c);
                bool inMonth = d.Month == viewMonth.Month;
                bool isToday = d.Date == today;
                var dLbl = Ml4wUiHelpers.MakeText(d.Day.ToString(), 11,
                    Ml4wPalette.Brush(isToday ? pal.OnAccent : (inMonth ? pal.Text : pal.TextMuted), isToday || inMonth ? 1.0 : 0.45),
                    isToday ? FontWeights.Bold : FontWeights.Normal);
                dLbl.HorizontalAlignment = HorizontalAlignment.Center;
                dLbl.VerticalAlignment = VerticalAlignment.Center;
                var cell = new Border
                {
                    Width = 24,
                    Height = 24,
                    CornerRadius = new CornerRadius(12),
                    Background = isToday ? Ml4wPalette.Brush(pal.Accent) : Brushes.Transparent,
                    Child = dLbl
                };
                Grid.SetRow(cell, r + 1);
                Grid.SetColumn(cell, c + 1);
                calGrid.Children.Add(cell);
            }
        }
    }

    public void ApplyVisualStyle(Ml4wPalette p, double op, bool bl, bool tb)
    {
        pal = p;
        Background = Ml4wPalette.MakePanelBackground(p, Math.Max(0.75, op), bl);
        BorderBrush = Ml4wPalette.MakePanelBorder(p, op, tb);
        Effect = Ml4wPalette.MakePanelShadow(p, bl);
        lblMonth.Foreground = Ml4wPalette.Brush(p.Text);
        prevBtn.Child = Ml4wIcons.MakeIcon("chevron_left", Ml4wPalette.Brush(p.Text), 13);
        nextBtn.Child = Ml4wIcons.MakeIcon("chevron_right", Ml4wPalette.Brush(p.Text), 13);
        todayBtn.Background = Ml4wPalette.Brush(p.BgControl, 0.72);
        todayBtn.BorderBrush = Ml4wPalette.Brush(p.Border, 0.48);
        var tbLbl = todayBtn.Child as TextBlock;
        if (tbLbl != null) tbLbl.Foreground = Ml4wPalette.Brush(p.Text);
        Rebuild();
    }
}

sealed class Ml4wWelcomeModal : Border
{
    readonly IMl4wHostActions actions;
    Ml4wPalette pal;
    readonly Border logoWrap;
    readonly Border infoFrame;
    readonly Border closeBtn;
    readonly TextBlock[] valLabels = new TextBlock[10];
    readonly TextBlock[] keyLabels = new TextBlock[10];
    readonly TextBlock lblColorsKey;
    readonly Border[] dotCircles = new Border[8];

    static readonly string[] RowKeys = { "user", "hname", "uptime", "os", "shell", "theme", "res", "cpu", "disk", "memory" };

    public Ml4wWelcomeModal(IMl4wHostActions actions)
    {
        this.actions = actions;
        this.pal = actions.GetPalette();
        Width = 540;
        CornerRadius = new CornerRadius(14);
        BorderThickness = new Thickness(1);
        Padding = new Thickness(18);

        var outer = new Grid();
        outer.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        outer.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var header = new Grid { Margin = new Thickness(0, 0, 0, 12) };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var title = Ml4wUiHelpers.MakeText("DiyarDesk System Welcome", 13, Ml4wPalette.Brush(pal.Text), FontWeights.Bold);
        closeBtn = Ml4wUiHelpers.MakeIconTile("close", 24, 11, 6, pal, delegate { actions.CloseModals(); });
        Grid.SetColumn(title, 0);
        Grid.SetColumn(closeBtn, 1);
        header.Children.Add(title);
        header.Children.Add(closeBtn);
        Grid.SetRow(header, 0);
        outer.Children.Add(header);

        var body = new Grid();
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        logoWrap = new Border
        {
            Width = 96,
            Height = 96,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 4, 18, 0),
            Child = Ml4wIcons.MakeMl4wLogoBadge(pal, 96, 36)
        };
        Grid.SetColumn(logoWrap, 0);

        infoFrame = new Border
        {
            CornerRadius = new CornerRadius(10),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(12, 10, 12, 10)
        };
        var infoStack = new StackPanel { Orientation = Orientation.Vertical };
        for (int i = 0; i < RowKeys.Length; i++)
        {
            var r = new Grid { Margin = new Thickness(0, 1.5, 0, 1.5) };
            r.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(76) });
            r.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            keyLabels[i] = Ml4wUiHelpers.MakeText(RowKeys[i], 11.5, Ml4wPalette.Brush(pal.Accent), FontWeights.SemiBold, "Consolas");
            valLabels[i] = Ml4wUiHelpers.MakeText("-", 11.5, Ml4wPalette.Brush(pal.Text), FontWeights.Normal, "Consolas");
            Grid.SetColumn(keyLabels[i], 0);
            Grid.SetColumn(valLabels[i], 1);
            r.Children.Add(keyLabels[i]);
            r.Children.Add(valLabels[i]);
            infoStack.Children.Add(r);
        }

        var dotRow = new Grid { Margin = new Thickness(0, 8, 0, 0) };
        dotRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(76) });
        dotRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        lblColorsKey = Ml4wUiHelpers.MakeText("colors", 11.5, Ml4wPalette.Brush(pal.Accent), FontWeights.SemiBold, "Consolas");
        var dotsPanel = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        for (int i = 0; i < 8; i++)
        {
            dotCircles[i] = new Border
            {
                Width = 10,
                Height = 10,
                CornerRadius = new CornerRadius(5),
                Margin = new Thickness(0, 0, 6, 0)
            };
            dotsPanel.Children.Add(dotCircles[i]);
        }
        Grid.SetColumn(lblColorsKey, 0);
        Grid.SetColumn(dotsPanel, 1);
        dotRow.Children.Add(lblColorsKey);
        dotRow.Children.Add(dotsPanel);
        infoStack.Children.Add(dotRow);

        infoFrame.Child = infoStack;
        Grid.SetColumn(infoFrame, 1);
        body.Children.Add(logoWrap);
        body.Children.Add(infoFrame);
        Grid.SetRow(body, 1);
        outer.Children.Add(body);

        Child = outer;
        ApplyVisualStyle(pal, 0.85, true, false);
    }

    public void UpdateData(WinPerformanceMonitor perf, string activeThemeName)
    {
        valLabels[0].Text = Environment.UserName;
        valLabels[1].Text = Environment.MachineName;
        if (perf != null)
        {
            TimeSpan up = perf.Uptime;
            valLabels[2].Text = ((int)up.TotalHours).ToString() + "h " + up.Minutes.ToString() + "m";
            valLabels[7].Text = perf.CpuBrand;
            if (perf.Drives != null && perf.Drives.Count > 0)
            {
                var d = perf.Drives[0];
                valLabels[8].Text = d.UsedGb.ToString("0.0") + " / " + d.TotalGb.ToString("0.0") + " GiB (" + Math.Round(d.Pct) + "%)";
            }
            valLabels[9].Text = perf.MemUsedGb.ToString("0.0") + " / " + perf.MemTotalGb.ToString("0.0") + " GiB (" + Math.Round(perf.MemPct) + "%)";
        }
        valLabels[3].Text = "Windows NT " + Environment.OSVersion.Version.Major + "." + Environment.OSVersion.Version.Minor;
        valLabels[4].Text = "DiyarDesk Shell (" + (pal != null ? pal.Name : "Cyan") + ")";
        valLabels[5].Text = string.IsNullOrEmpty(activeThemeName) ? "-" : activeThemeName;
        var scr = System.Windows.Forms.Screen.PrimaryScreen;
        valLabels[6].Text = scr != null ? (scr.Bounds.Width.ToString() + "x" + scr.Bounds.Height.ToString()) : "-";
    }

    public void ApplyVisualStyle(Ml4wPalette p, double op, bool bl, bool tb)
    {
        pal = p;
        Background = Ml4wPalette.MakePanelBackground(p, Math.Max(0.78, op), bl);
        BorderBrush = Ml4wPalette.MakePanelBorder(p, op, tb);
        Effect = Ml4wPalette.MakePanelShadow(p, bl);

        logoWrap.Child = Ml4wIcons.MakeMl4wLogoBadge(p, 96, 36);
        infoFrame.Background = Ml4wPalette.Brush(p.BgControl, 0.72);
        infoFrame.BorderBrush = Ml4wPalette.Brush(p.Border, 0.36);
        closeBtn.Child = Ml4wIcons.MakeIcon("close", Ml4wPalette.Brush(p.Text), 11);

        for (int i = 0; i < RowKeys.Length; i++)
        {
            keyLabels[i].Foreground = Ml4wPalette.Brush(p.Accent);
            valLabels[i].Foreground = Ml4wPalette.Brush(p.Text);
        }
        lblColorsKey.Foreground = Ml4wPalette.Brush(p.Accent);
        if (p.TermDots != null)
        {
            for (int i = 0; i < 8 && i < p.TermDots.Length; i++)
                dotCircles[i].Background = Ml4wPalette.Brush(p.TermDots[i]);
        }
    }
}

sealed class Ml4wKeybindsModal : Border
{
    readonly IMl4wHostActions actions;
    readonly List<Border> keyBadges = new List<Border>();
    readonly List<TextBlock> descLabels = new List<TextBlock>();
    readonly TextBlock titleLbl;
    readonly Border closeBtn;

    static readonly string[,] Binds =
    {
        { "Ctrl+Alt+M", "Toggle ML4W Desktop Shell" },
        { "Ctrl+Alt+S", "Toggle Right Control Center Sidebar" },
        { "Ctrl+Alt+W", "Toggle Left Wallpaper Selector Sidebar" },
        { "Ctrl+Alt+Space / Win", "Open Walker App Launcher" },
        { "Ctrl+Alt+D", "Toggle Bottom Floating Dock" },
        { "Ctrl+Alt+P", "Open Power Session Menu" },
        { "Ctrl+Alt+T", "Open DiyarDesk Theme Carousel" },
        { "Alt+1 .. Alt+5", "Switch Virtual Desktop Workspace" },
        { "Launcher: F1..F7", "Quick Launch Top 7 Results" },
        { "Launcher: Ctrl+P", "Pin / Unpin Selected App to Dock" }
    };

    public Ml4wKeybindsModal(IMl4wHostActions actions)
    {
        this.actions = actions;
        Ml4wPalette pal = actions.GetPalette();
        Width = 460;
        CornerRadius = new CornerRadius(14);
        BorderThickness = new Thickness(1);
        Padding = new Thickness(16);

        var root = new StackPanel { Orientation = Orientation.Vertical };
        var head = new Grid { Margin = new Thickness(0, 0, 0, 12) };
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        titleLbl = Ml4wUiHelpers.MakeText("ML4W Keybindings", 13.5, Ml4wPalette.Brush(pal.Text), FontWeights.Bold);
        closeBtn = Ml4wUiHelpers.MakeIconTile("close", 24, 11, 6, pal, delegate { actions.CloseModals(); });
        Grid.SetColumn(titleLbl, 0);
        Grid.SetColumn(closeBtn, 1);
        head.Children.Add(titleLbl);
        head.Children.Add(closeBtn);
        root.Children.Add(head);

        int count = Binds.GetLength(0);
        for (int i = 0; i < count; i++)
        {
            var row = new Grid { Margin = new Thickness(0, 3, 0, 3) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(168) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            var kTxt = Ml4wUiHelpers.MakeText(Binds[i, 0], 11, Ml4wPalette.Brush(pal.Accent), FontWeights.SemiBold, "Consolas");
            var badge = new Border
            {
                HorizontalAlignment = HorizontalAlignment.Left,
                CornerRadius = new CornerRadius(5),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(7, 3, 7, 3),
                Child = kTxt
            };
            var dTxt = Ml4wUiHelpers.MakeText(Binds[i, 1], 11.5, Ml4wPalette.Brush(pal.Text), FontWeights.Normal);
            dTxt.VerticalAlignment = VerticalAlignment.Center;

            Grid.SetColumn(badge, 0);
            Grid.SetColumn(dTxt, 1);
            row.Children.Add(badge);
            row.Children.Add(dTxt);
            root.Children.Add(row);

            keyBadges.Add(badge);
            descLabels.Add(dTxt);
        }

        Child = root;
        ApplyVisualStyle(pal, 0.85, true, false);
    }

    public void ApplyVisualStyle(Ml4wPalette p, double op, bool bl, bool tb)
    {
        Background = Ml4wPalette.MakePanelBackground(p, Math.Max(0.78, op), bl);
        BorderBrush = Ml4wPalette.MakePanelBorder(p, op, tb);
        Effect = Ml4wPalette.MakePanelShadow(p, bl);
        titleLbl.Foreground = Ml4wPalette.Brush(p.Text);
        closeBtn.Child = Ml4wIcons.MakeIcon("close", Ml4wPalette.Brush(p.Text), 11);
        for (int i = 0; i < keyBadges.Count; i++)
        {
            keyBadges[i].Background = Ml4wPalette.Brush(p.BgControl, 0.88);
            keyBadges[i].BorderBrush = Ml4wPalette.Brush(p.Border, 0.45);
            var kt = keyBadges[i].Child as TextBlock;
            if (kt != null) kt.Foreground = Ml4wPalette.Brush(p.Accent);
            descLabels[i].Foreground = Ml4wPalette.Brush(p.Text);
        }
    }
}

sealed class Ml4wPowerModal : Border
{
    readonly IMl4wHostActions actions;
    readonly Border[] tiles = new Border[5];
    readonly ContentPresenter[] icons = new ContentPresenter[5];
    readonly TextBlock[] labels = new TextBlock[5];
    static readonly string[] Names = { "Lock", "Logout", "Sleep", "Reboot", "Shutdown" };
    static readonly string[] IconKeys = { "lock", "logout", "sleep", "reboot", "shutdown" };

    public Ml4wPowerModal(IMl4wHostActions actions)
    {
        this.actions = actions;
        Ml4wPalette pal = actions.GetPalette();
        CornerRadius = new CornerRadius(16);
        BorderThickness = new Thickness(1);
        Padding = new Thickness(14);

        var row = new StackPanel { Orientation = Orientation.Horizontal };
        Action[] acts =
        {
            delegate { actions.CloseModals(); WinPowerActions.Lock(); },
            delegate { actions.CloseModals(); WinPowerActions.Logout(); },
            delegate { actions.CloseModals(); WinPowerActions.Sleep(); },
            delegate { actions.CloseModals(); WinPowerActions.Reboot(); },
            delegate { actions.CloseModals(); WinPowerActions.Shutdown(); }
        };

        for (int i = 0; i < 5; i++)
        {
            var stack = new StackPanel { Orientation = Orientation.Vertical, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            icons[i] = new ContentPresenter { HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 0, 0, 6) };
            labels[i] = Ml4wUiHelpers.MakeText(Names[i], 11, Ml4wPalette.Brush(pal.Text), FontWeights.SemiBold);
            labels[i].HorizontalAlignment = HorizontalAlignment.Center;
            stack.Children.Add(icons[i]);
            stack.Children.Add(labels[i]);

            var bd = new Border
            {
                Width = 76,
                Height = 76,
                Margin = new Thickness(4),
                CornerRadius = new CornerRadius(12),
                BorderThickness = new Thickness(1),
                Cursor = Cursors.Hand,
                Child = stack
            };
            Action act = acts[i];
            bd.MouseLeftButtonDown += delegate(object s, MouseButtonEventArgs e)
            {
                e.Handled = true;
                act();
            };
            tiles[i] = bd;
            row.Children.Add(bd);
        }

        Child = row;
        ApplyVisualStyle(pal, 0.85, true, false);
    }

    public void ApplyVisualStyle(Ml4wPalette p, double op, bool bl, bool tb)
    {
        Background = Ml4wPalette.MakePanelBackground(p, Math.Max(0.78, op), bl);
        BorderBrush = Ml4wPalette.MakePanelBorder(p, op, tb);
        Effect = Ml4wPalette.MakePanelShadow(p, bl);
        for (int i = 0; i < 5; i++)
        {
            bool danger = i == 4;
            tiles[i].Background = Ml4wPalette.Brush(danger ? p.Error : p.BgControl, danger ? 0.18 : 0.82);
            tiles[i].BorderBrush = Ml4wPalette.Brush(danger ? p.Error : p.Border, 0.40);
            icons[i].Content = Ml4wIcons.MakeIcon(IconKeys[i], Ml4wPalette.Brush(danger ? p.Error : p.Accent), 22);
            labels[i].Foreground = Ml4wPalette.Brush(danger ? p.Error : p.Text);
        }
    }
}

sealed class Ml4wOsdPill : Border
{
    Ml4wPalette pal;
    readonly ContentPresenter iconHost = new ContentPresenter { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) };
    readonly Border barTrack;
    readonly Border barFill;
    readonly TextBlock pctLbl;

    public Ml4wOsdPill(Ml4wPalette palette)
    {
        pal = palette;
        Width = 236;
        Height = 42;
        CornerRadius = new CornerRadius(12);
        BorderThickness = new Thickness(1);
        Padding = new Thickness(12, 0, 12, 0);
        IsHitTestVisible = false;

        var g = new Grid { VerticalAlignment = VerticalAlignment.Center };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        barTrack = new Border
        {
            Height = 5,
            CornerRadius = new CornerRadius(2.5),
            VerticalAlignment = VerticalAlignment.Center
        };
        barFill = new Border
        {
            Height = 5,
            Width = 60,
            CornerRadius = new CornerRadius(2.5),
            HorizontalAlignment = HorizontalAlignment.Left
        };
        barTrack.Child = barFill;

        pctLbl = Ml4wUiHelpers.MakeText("50%", 11.5, Ml4wPalette.Brush(pal.Text), FontWeights.SemiBold);
        pctLbl.VerticalAlignment = VerticalAlignment.Center;
        pctLbl.Margin = new Thickness(10, 0, 0, 0);

        Grid.SetColumn(iconHost, 0);
        Grid.SetColumn(barTrack, 1);
        Grid.SetColumn(pctLbl, 2);
        g.Children.Add(iconHost);
        g.Children.Add(barTrack);
        g.Children.Add(pctLbl);
        Child = g;

        ApplyVisualStyle(palette, 0.85, true, false);
    }

    public void ShowValue(string iconName, double normValue, bool muted)
    {
        if (pal == null) return;
        double clamped = Math.Max(0.0, Math.Min(1.0, normValue));
        iconHost.Content = Ml4wIcons.MakeIcon(iconName, Ml4wPalette.Brush(muted ? pal.Error : pal.Accent), 16);
        barFill.Background = Ml4wPalette.Brush(muted ? pal.Error : pal.Accent);
        barFill.Width = Math.Max(4.0, clamped * 130.0);
        pctLbl.Text = muted ? "Mute" : ((int)Math.Round(clamped * 100.0)).ToString() + "%";
    }

    public void ApplyVisualStyle(Ml4wPalette p, double op, bool bl, bool tb)
    {
        pal = p;
        Background = Ml4wPalette.MakePanelBackground(p, Math.Max(0.78, op), bl);
        BorderBrush = Ml4wPalette.MakePanelBorder(p, op, tb);
        Effect = Ml4wPalette.MakePanelShadow(p, bl);
        barTrack.Background = Ml4wPalette.Brush(p.BgControl, 0.92);
        pctLbl.Foreground = Ml4wPalette.Brush(p.Text);
    }
}

sealed class Ml4wToastHost : StackPanel
{
    Ml4wPalette pal;
    double opacity = 0.85;
    bool blur = true;
    bool transparentBorder;

    public Ml4wToastHost(Ml4wPalette palette)
    {
        pal = palette;
        Orientation = Orientation.Vertical;
        HorizontalAlignment = HorizontalAlignment.Right;
        VerticalAlignment = VerticalAlignment.Bottom;
        IsHitTestVisible = false;
    }

    public void Show(string title, string body, string iconName)
    {
        if (pal == null) return;
        if (Children.Count >= 3) Children.RemoveAt(0);

        var row = new Grid();
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var ic = new Border
        {
            Width = 30,
            Height = 30,
            CornerRadius = new CornerRadius(8),
            Background = Ml4wPalette.Brush(pal.Accent, 0.16),
            Margin = new Thickness(0, 0, 10, 0),
            Child = Ml4wIcons.MakeIcon(iconName, Ml4wPalette.Brush(pal.Accent), 15)
        };
        var txt = new StackPanel { Orientation = Orientation.Vertical, VerticalAlignment = VerticalAlignment.Center };
        txt.Children.Add(Ml4wUiHelpers.MakeText(title, 11.5, Ml4wPalette.Brush(pal.Text), FontWeights.SemiBold));
        if (!string.IsNullOrEmpty(body))
            txt.Children.Add(Ml4wUiHelpers.MakeText(body, 10.5, Ml4wPalette.Brush(pal.TextMuted), FontWeights.Normal));

        Grid.SetColumn(ic, 0);
        Grid.SetColumn(txt, 1);
        row.Children.Add(ic);
        row.Children.Add(txt);

        var card = new Border
        {
            MinWidth = 220,
            MaxWidth = 310,
            CornerRadius = new CornerRadius(11),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(11, 8, 12, 8),
            Margin = new Thickness(0, 6, 0, 0),
            Background = Ml4wPalette.MakePanelBackground(pal, Math.Max(0.80, opacity), blur),
            BorderBrush = Ml4wPalette.MakePanelBorder(pal, opacity, transparentBorder),
            Effect = Ml4wPalette.MakePanelShadow(pal, blur),
            Child = row
        };
        Children.Add(card);

        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(2600) };
        timer.Tick += delegate
        {
            timer.Stop();
            Children.Remove(card);
        };
        timer.Start();
    }

    public void ApplyVisualStyle(Ml4wPalette p, double op, bool bl, bool tb)
    {
        pal = p;
        opacity = op;
        blur = bl;
        transparentBorder = tb;
    }
}
#endif
