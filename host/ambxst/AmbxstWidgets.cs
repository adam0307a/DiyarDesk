// Ambxst Right-Side Desktop Widgets (Week Calendar, Local Sky & Daylight Arc, Pomodoro Timer)
// and Floating Ambxst Settings Window (Presets, Bar 4-edge layout, Dock, Notch, Theme, System).
// Strictly C# 5 compatible (.NET Framework 4.x csc.exe). Zero network calls.

#if HAS_WPF_VIDEO
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shapes;

sealed class AmbxstDesktopWidgets : StackPanel
{
    readonly IAmbxstHostActions actions;
    AmbxstPalette pal;
    double opacity = 0.72;

    // 1. Week Calendar Card
    readonly Border weekCard = new Border { Padding = new Thickness(12, 10, 12, 10), Margin = new Thickness(0, 0, 0, 8) };
    readonly TextBlock lblWeekMonth = AmbxstUi.MakeText("", 11, Brushes.White, FontWeights.SemiBold);
    readonly UniformGrid weekDaysGrid = new UniformGrid { Columns = 7, Margin = new Thickness(0, 6, 0, 0) };

    // 2. Local Sky & Daylight Arc Card (100% offline astronomical clock)
    readonly Border skyCard = new Border { Padding = new Thickness(12, 10, 12, 10), Margin = new Thickness(0, 0, 0, 8) };
    readonly TextBlock lblSkyTime = AmbxstUi.MakeText("12:00", 18, Brushes.White, FontWeights.Bold);
    readonly TextBlock lblSkyPhase = AmbxstUi.MakeText("Clear Day", 10.5, Brushes.LightGray, FontWeights.Medium);
    readonly Border skyGraphicBox = new Border { Height = 64, Margin = new Thickness(0, 8, 0, 8), ClipToBounds = true };
    readonly Canvas skyCanvas = new Canvas { Width = 216, Height = 64 };
    readonly Path skyArcPath = new Path { StrokeThickness = 1.6, StrokeDashArray = new DoubleCollection(new double[] { 3, 3 }) };
    readonly Ellipse skyOrbGlow = new Ellipse { Width = 18, Height = 18 };
    readonly Ellipse skyOrbCore = new Ellipse { Width = 10, Height = 10 };
    readonly UniformGrid skyDaysStrip = new UniformGrid { Columns = 5 };

    // 3. Pomodoro / Work Session Card
    readonly Border pomoCard = new Border { Padding = new Thickness(12, 10, 12, 10) };
    readonly Border pomoModeBadge = new Border { Padding = new Thickness(8, 3, 8, 3) };
    readonly TextBlock lblPomoMode = AmbxstUi.MakeText("Work Session", 10.5, Brushes.White, FontWeights.SemiBold);
    Border pomoResetBtn;
    readonly TextBlock lblPomoTime = AmbxstUi.MakeText("25 : 00", 20, Brushes.White, FontWeights.Bold);
    readonly Border pomoProgTrack = new Border { Height = 3, Margin = new Thickness(0, 6, 0, 8), ClipToBounds = true };
    readonly Border pomoProgFill = new Border { Height = 3, HorizontalAlignment = HorizontalAlignment.Left };
    Border pomoMinusBtn, pomoStartBtn, pomoPlusBtn;
    TextBlock lblPomoStart;
    AmbxstToggleSwitch swPomoAuto, swPomoSyncMedia;
    readonly TextBlock lblPomoAuto = AmbxstUi.MakeText("Auto", 10.5, Brushes.LightGray, FontWeights.Medium);
    readonly TextBlock lblPomoSync = AmbxstUi.MakeText("Sync Media", 10.5, Brushes.LightGray, FontWeights.Medium);

    int workMinutes = 25;
    int breakMinutes = 5;
    int totalSeconds = 25 * 60;
    int remainSeconds = 25 * 60;
    bool pomoRunning;
    bool isBreakPhase;
    int lastWeekDay = -1;

    public AmbxstDesktopWidgets(IAmbxstHostActions actions)
    {
        this.actions = actions;
        this.pal = actions.GetPalette();
        this.opacity = actions.GetOpacity();

        Orientation = Orientation.Vertical;
        Width = 244;
        HorizontalAlignment = HorizontalAlignment.Right;
        VerticalAlignment = VerticalAlignment.Top;

        BuildWeekCard();
        BuildSkyCard();
        BuildPomoCard();

        Children.Add(weekCard);
        Children.Add(skyCard);
        Children.Add(pomoCard);

        ApplyVisualStyle(pal, opacity);
        RefreshEverySecond();
    }

    void BuildWeekCard()
    {
        var sp = new StackPanel { Orientation = Orientation.Vertical };
        sp.Children.Add(lblWeekMonth);
        sp.Children.Add(weekDaysGrid);
        weekCard.Child = sp;
    }

    void BuildSkyCard()
    {
        var sp = new StackPanel { Orientation = Orientation.Vertical };
        var hdr = new Grid();
        hdr.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        hdr.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        lblSkyTime.VerticalAlignment = VerticalAlignment.Center;
        lblSkyPhase.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(lblSkyTime, 0);
        Grid.SetColumn(lblSkyPhase, 1);
        hdr.Children.Add(lblSkyTime);
        hdr.Children.Add(lblSkyPhase);

        skyCanvas.Children.Add(skyArcPath);
        skyCanvas.Children.Add(skyOrbGlow);
        skyCanvas.Children.Add(skyOrbCore);
        skyGraphicBox.Child = skyCanvas;

        sp.Children.Add(hdr);
        sp.Children.Add(skyGraphicBox);
        sp.Children.Add(skyDaysStrip);
        skyCard.Child = sp;
    }

    void BuildPomoCard()
    {
        var sp = new StackPanel { Orientation = Orientation.Vertical };

        var hdr = new Grid { Margin = new Thickness(0, 0, 0, 6) };
        hdr.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        hdr.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        pomoModeBadge.HorizontalAlignment = HorizontalAlignment.Left;
        pomoModeBadge.Child = lblPomoMode;
        pomoResetBtn = AmbxstUi.MakeIconBtn("reboot", 24, 12, pal, delegate { ResetPomodoro(); });
        pomoResetBtn.ToolTip = "Reset Timer";
        Grid.SetColumn(pomoModeBadge, 0);
        Grid.SetColumn(pomoResetBtn, 1);
        hdr.Children.Add(pomoModeBadge);
        hdr.Children.Add(pomoResetBtn);

        lblPomoTime.FontFamily = new FontFamily("Consolas");
        lblPomoTime.HorizontalAlignment = HorizontalAlignment.Center;

        pomoProgTrack.Child = pomoProgFill;

        var btnRow = new Grid { Margin = new Thickness(0, 0, 0, 8) };
        btnRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(46) });
        btnRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(6) });
        btnRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        btnRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(6) });
        btnRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(46) });

        pomoMinusBtn = AmbxstUi.MakePillBtn("-1m", 28, pal, false, delegate
        {
            if (!pomoRunning)
            {
                if (isBreakPhase) { breakMinutes = Math.Max(1, breakMinutes - 1); totalSeconds = breakMinutes * 60; }
                else { workMinutes = Math.Max(1, workMinutes - 1); totalSeconds = workMinutes * 60; }
                remainSeconds = totalSeconds;
                UpdatePomoDisplay();
            }
        });
        lblPomoStart = AmbxstUi.MakeText("START WORK", 10.5, Brushes.White, FontWeights.Bold);
        lblPomoStart.HorizontalAlignment = HorizontalAlignment.Center;
        lblPomoStart.VerticalAlignment = VerticalAlignment.Center;
        pomoStartBtn = new Border { Height = 28, Cursor = Cursors.Hand, Child = lblPomoStart };
        pomoStartBtn.MouseLeftButtonDown += delegate(object s, MouseButtonEventArgs e)
        {
            e.Handled = true;
            TogglePomoRun();
        };
        pomoPlusBtn = AmbxstUi.MakePillBtn("+1m", 28, pal, false, delegate
        {
            if (!pomoRunning)
            {
                if (isBreakPhase) { breakMinutes = Math.Min(30, breakMinutes + 1); totalSeconds = breakMinutes * 60; }
                else { workMinutes = Math.Min(90, workMinutes + 1); totalSeconds = workMinutes * 60; }
                remainSeconds = totalSeconds;
                UpdatePomoDisplay();
            }
        });

        Grid.SetColumn(pomoMinusBtn, 0);
        Grid.SetColumn(pomoStartBtn, 2);
        Grid.SetColumn(pomoPlusBtn, 4);
        btnRow.Children.Add(pomoMinusBtn);
        btnRow.Children.Add(pomoStartBtn);
        btnRow.Children.Add(pomoPlusBtn);

        var foot = new Grid();
        foot.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        foot.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var autoRow = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        lblPomoAuto.VerticalAlignment = VerticalAlignment.Center;
        lblPomoAuto.Margin = new Thickness(0, 0, 6, 0);
        swPomoAuto = new AmbxstToggleSwitch(true, pal);
        autoRow.Children.Add(lblPomoAuto);
        autoRow.Children.Add(swPomoAuto);

        var syncRow = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
        lblPomoSync.VerticalAlignment = VerticalAlignment.Center;
        lblPomoSync.Margin = new Thickness(0, 0, 6, 0);
        swPomoSyncMedia = new AmbxstToggleSwitch(false, pal);
        syncRow.Children.Add(lblPomoSync);
        syncRow.Children.Add(swPomoSyncMedia);

        Grid.SetColumn(autoRow, 0);
        Grid.SetColumn(syncRow, 1);
        foot.Children.Add(autoRow);
        foot.Children.Add(syncRow);

        sp.Children.Add(hdr);
        sp.Children.Add(lblPomoTime);
        sp.Children.Add(pomoProgTrack);
        sp.Children.Add(btnRow);
        sp.Children.Add(foot);
        pomoCard.Child = sp;
    }

    void TogglePomoRun()
    {
        pomoRunning = !pomoRunning;
        if (swPomoSyncMedia != null && swPomoSyncMedia.IsChecked)
            actions.MediaCommand("playpause", 0);
        UpdatePomoDisplay();
    }

    void ResetPomodoro()
    {
        pomoRunning = false;
        isBreakPhase = false;
        totalSeconds = workMinutes * 60;
        remainSeconds = totalSeconds;
        UpdatePomoDisplay();
    }

    public void RefreshEverySecond()
    {
        DateTime now = DateTime.Now;
        if (now.DayOfYear != lastWeekDay)
        {
            lastWeekDay = now.DayOfYear;
            RebuildWeekCalendar(now);
            RebuildSkyDays(now);
        }

        lblSkyTime.Text = actions.GetUse12h()
            ? now.ToString("hh:mm tt", CultureInfo.InvariantCulture)
            : now.ToString("HH:mm", CultureInfo.InvariantCulture);

        double hourDec = now.Hour + now.Minute / 60.0;
        string phase;
        bool isDay = hourDec >= 6.0 && hourDec <= 19.5;
        if (hourDec >= 6.0 && hourDec < 9.0) phase = "Morning Light";
        else if (hourDec >= 9.0 && hourDec < 16.5) phase = "Daylight";
        else if (hourDec >= 16.5 && hourDec < 19.5) phase = "Golden Hour";
        else if (hourDec >= 19.5 && hourDec < 21.5) phase = "Twilight";
        else phase = "Night Sky";
        lblSkyPhase.Text = phase;

        UpdateSolarArc(hourDec, isDay);

        if (pomoRunning)
        {
            remainSeconds--;
            if (remainSeconds <= 0)
            {
                if (swPomoAuto != null && swPomoAuto.IsChecked)
                {
                    isBreakPhase = !isBreakPhase;
                    totalSeconds = (isBreakPhase ? breakMinutes : workMinutes) * 60;
                    remainSeconds = totalSeconds;
                    actions.PostNotchNotice("Pomodoro", isBreakPhase ? "Break time started!" : "Back to Work Session!");
                }
                else
                {
                    pomoRunning = false;
                    remainSeconds = 0;
                    actions.PostNotchNotice("Pomodoro", isBreakPhase ? "Break finished!" : "Work session completed!");
                }
                if (swPomoSyncMedia != null && swPomoSyncMedia.IsChecked)
                    actions.MediaCommand("playpause", 0);
            }
        }
        UpdatePomoDisplay();
    }

    void UpdateSolarArc(double hourDec, bool isDay)
    {
        double w = 216.0;
        double h = 64.0;
        double t = isDay ? (hourDec - 6.0) / 13.5 : ((hourDec >= 19.5 ? hourDec - 19.5 : hourDec + 4.5) / 10.5);
        t = Math.Max(0.05, Math.Min(0.95, t));

        var pf = new PathFigure { StartPoint = new Point(12, h - 10) };
        pf.Segments.Add(new QuadraticBezierSegment(new Point(w * 0.5, 4), new Point(w - 12, h - 10), true));
        var pg = new PathGeometry();
        pg.Figures.Add(pf);
        skyArcPath.Data = pg;

        // Evaluate quadratic Bezier point at t
        double u = 1.0 - t;
        double x = u * u * 12.0 + 2 * u * t * (w * 0.5) + t * t * (w - 12.0);
        double y = u * u * (h - 10.0) + 2 * u * t * 4.0 + t * t * (h - 10.0);

        Canvas.SetLeft(skyOrbGlow, x - 9.0);
        Canvas.SetTop(skyOrbGlow, y - 9.0);
        Canvas.SetLeft(skyOrbCore, x - 5.0);
        Canvas.SetTop(skyOrbCore, y - 5.0);

        Color orbCol = isDay ? Color.FromRgb(255, 224, 130) : Color.FromRgb(210, 225, 255);
        skyOrbCore.Fill = AmbxstPalette.Brush(orbCol);
        skyOrbGlow.Fill = AmbxstPalette.Brush(orbCol, 0.30);

        Color cTop = isDay ? Color.FromRgb(36, 74, 132) : Color.FromRgb(18, 22, 46);
        Color cBot = isDay ? Color.FromRgb(74, 118, 178) : Color.FromRgb(38, 44, 82);
        var lg = new LinearGradientBrush(cTop, cBot, new Point(0, 0), new Point(0, 1));
        lg.Freeze();
        skyGraphicBox.Background = lg;
    }

    void RebuildWeekCalendar(DateTime now)
    {
        lblWeekMonth.Text = now.ToString("MMMM", CultureInfo.InvariantCulture);
        weekDaysGrid.Children.Clear();
        int offset = ((int)now.DayOfWeek + 6) % 7;
        DateTime monday = now.Date.AddDays(-offset);
        string[] names = { "Mo", "Tu", "We", "Th", "Fr", "Sa", "Su" };

        for (int i = 0; i < 7; i++)
        {
            DateTime d = monday.AddDays(i);
            bool isToday = d.Date == now.Date;

            var col = new StackPanel { Orientation = Orientation.Vertical, HorizontalAlignment = HorizontalAlignment.Center };
            var lblDow = AmbxstUi.MakeText(names[i], 9.5, AmbxstPalette.Brush(pal.TextMuted), FontWeights.Medium);
            lblDow.HorizontalAlignment = HorizontalAlignment.Center;
            lblDow.Margin = new Thickness(0, 0, 0, 3);

            var lblDay = AmbxstUi.MakeText(d.Day.ToString(CultureInfo.InvariantCulture), 10.5,
                AmbxstPalette.Brush(isToday ? pal.OnAccent : pal.Text),
                isToday ? FontWeights.Bold : FontWeights.SemiBold);
            lblDay.HorizontalAlignment = HorizontalAlignment.Center;
            lblDay.VerticalAlignment = VerticalAlignment.Center;

            var dayPill = new Border
            {
                Width = 22,
                Height = 22,
                CornerRadius = new CornerRadius(pal.SurfaceStyle == "win95_bevel" ? 0 : 11),
                Background = isToday ? AmbxstPalette.Brush(pal.Accent) : Brushes.Transparent,
                Child = lblDay
            };
            col.Children.Add(lblDow);
            col.Children.Add(dayPill);
            weekDaysGrid.Children.Add(col);
        }
    }

    void RebuildSkyDays(DateTime now)
    {
        skyDaysStrip.Children.Clear();
        for (int i = 0; i < 5; i++)
        {
            DateTime d = now.AddDays(i);
            var col = new StackPanel { Orientation = Orientation.Vertical, HorizontalAlignment = HorizontalAlignment.Center };
            var lbl = AmbxstUi.MakeText(i == 0 ? "Today" : d.ToString("ddd", CultureInfo.InvariantCulture), 9.5,
                AmbxstPalette.Brush(i == 0 ? pal.Accent : pal.TextMuted),
                i == 0 ? FontWeights.Bold : FontWeights.Medium);
            lbl.HorizontalAlignment = HorizontalAlignment.Center;
            var dayNum = AmbxstUi.MakeText(d.ToString("dd", CultureInfo.InvariantCulture), 10,
                AmbxstPalette.Brush(pal.Text), FontWeights.SemiBold);
            dayNum.HorizontalAlignment = HorizontalAlignment.Center;
            col.Children.Add(lbl);
            col.Children.Add(dayNum);
            skyDaysStrip.Children.Add(col);
        }
    }

    void UpdatePomoDisplay()
    {
        lblPomoMode.Text = isBreakPhase ? "Break Time" : "Work Session";
        int mins = remainSeconds / 60;
        int secs = remainSeconds % 60;
        lblPomoTime.Text = string.Format(CultureInfo.InvariantCulture, "{0:00} : {1:00}", mins, secs);
        lblPomoStart.Text = pomoRunning ? "PAUSE" : (isBreakPhase ? "START BREAK" : "START WORK");
        double frac = totalSeconds > 0 ? Math.Max(0.0, Math.Min(1.0, (double)remainSeconds / totalSeconds)) : 1.0;
        pomoProgFill.Width = Math.Max(4.0, 218.0 * frac);
    }

    public void ApplyVisualStyle(AmbxstPalette palette, double op)
    {
        pal = palette;
        opacity = op;
        double r = pal.SurfaceStyle == "win95_bevel" ? 0.0 : pal.CornerRadius;

        Border[] cards = { weekCard, skyCard, pomoCard };
        for (int i = 0; i < cards.Length; i++)
        {
            cards[i].CornerRadius = new CornerRadius(r);
            cards[i].Background = AmbxstPalette.MakeSurfaceBrush(pal, opacity);
            cards[i].Effect = AmbxstPalette.MakeShadow(pal);
            AmbxstPalette.ApplySurfaceBorder(cards[i], pal, opacity, false);
        }

        lblWeekMonth.Foreground = AmbxstPalette.Brush(pal.Text);
        lblSkyTime.Foreground = AmbxstPalette.Brush(pal.Text);
        lblSkyPhase.Foreground = AmbxstPalette.Brush(pal.TextMuted);
        skyGraphicBox.CornerRadius = new CornerRadius(pal.SurfaceStyle == "win95_bevel" ? 0 : Math.Max(6, r - 4));
        skyArcPath.Stroke = AmbxstPalette.Brush(Colors.White, 0.35);

        pomoModeBadge.CornerRadius = new CornerRadius(pal.SurfaceStyle == "win95_bevel" ? 0 : 7);
        pomoModeBadge.Background = AmbxstPalette.Brush(pal.BgControl, 0.85);
        lblPomoMode.Foreground = AmbxstPalette.Brush(pal.TextMuted);
        lblPomoTime.Foreground = AmbxstPalette.Brush(pal.Text);
        pomoProgTrack.CornerRadius = new CornerRadius(pal.SurfaceStyle == "win95_bevel" ? 0 : 2);
        pomoProgTrack.Background = AmbxstPalette.Brush(pal.BgControl);
        pomoProgFill.CornerRadius = new CornerRadius(pal.SurfaceStyle == "win95_bevel" ? 0 : 2);
        pomoProgFill.Background = AmbxstPalette.Brush(pal.Accent);

        pomoStartBtn.CornerRadius = new CornerRadius(pal.SurfaceStyle == "win95_bevel" ? 0 : 8);
        pomoStartBtn.Background = AmbxstPalette.Brush(pal.Accent);
        lblPomoStart.Foreground = AmbxstPalette.Brush(pal.OnAccent);

        pomoResetBtn.Background = AmbxstPalette.Brush(pal.BgControl, 0.85);
        pomoResetBtn.Child = AmbxstIcons.MakeIcon("reboot", AmbxstPalette.Brush(pal.Text), 12);
        AmbxstPalette.ApplySurfaceBorder(pomoResetBtn, pal, opacity, false);

        pomoMinusBtn.Background = AmbxstPalette.Brush(pal.BgControl, 0.85);
        pomoPlusBtn.Background = AmbxstPalette.Brush(pal.BgControl, 0.85);
        var mLbl = pomoMinusBtn.Child as TextBlock; if (mLbl != null) mLbl.Foreground = AmbxstPalette.Brush(pal.Text);
        var pLbl = pomoPlusBtn.Child as TextBlock; if (pLbl != null) pLbl.Foreground = AmbxstPalette.Brush(pal.Text);

        lblPomoAuto.Foreground = AmbxstPalette.Brush(pal.TextMuted);
        lblPomoSync.Foreground = AmbxstPalette.Brush(pal.TextMuted);
        if (swPomoAuto != null) swPomoAuto.ApplyPalette(pal);
        if (swPomoSyncMedia != null) swPomoSyncMedia.ApplyPalette(pal);

        RebuildWeekCalendar(DateTime.Now);
        RebuildSkyDays(DateTime.Now);
    }
}

sealed class AmbxstSettingsPanel : Border
{
    readonly IAmbxstHostActions actions;
    AmbxstPalette pal;
    double opacity = 0.94;
    string activeCat = "bar"; // "presets", "bar", "dock", "notch", "theme", "system"

    readonly Grid rootGrid = new Grid();
    readonly StackPanel catStack = new StackPanel { Orientation = Orientation.Vertical };
    readonly Dictionary<string, Border> catBtns = new Dictionary<string, Border>(StringComparer.OrdinalIgnoreCase);
    readonly ScrollViewer pageScroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Padding = new Thickness(12, 4, 8, 4) };
    readonly StackPanel pageStack = new StackPanel { Orientation = Orientation.Vertical };
    readonly TextBlock hdrTitle = AmbxstUi.MakeText("Ambxst Settings", 13.5, Brushes.White, FontWeights.Bold);
    Border closeBtn;

    public AmbxstSettingsPanel(IAmbxstHostActions actions)
    {
        this.actions = actions;
        this.pal = actions.GetPalette();
        this.opacity = actions.GetOpacity();

        Width = 560;
        Height = 400;
        Padding = new Thickness(14);
        HorizontalAlignment = HorizontalAlignment.Right;
        VerticalAlignment = VerticalAlignment.Bottom;

        rootGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(148) });
        rootGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        // Left categories
        var leftCol = new Border { Padding = new Thickness(0, 0, 10, 0) };
        string[,] cats = {
            { "presets", "palette", "Presets" },
            { "bar", "widgets", "Bar" },
            { "dock", "apps", "Dock" },
            { "notch", "sparkles", "Notch & Widgets" },
            { "theme", "sun", "Theme" },
            { "system", "settings", "System" }
        };
        for (int i = 0; i < 6; i++)
        {
            string cid = cats[i, 0];
            string ico = cats[i, 1];
            string lbl = cats[i, 2];
            var row = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            row.Children.Add(AmbxstIcons.MakeIcon(ico, Brushes.White, 14));
            var t = AmbxstUi.MakeText(lbl, 11.5, Brushes.White, FontWeights.SemiBold);
            t.Margin = new Thickness(8, 0, 0, 0);
            t.VerticalAlignment = VerticalAlignment.Center;
            row.Children.Add(t);
            var btn = new Border { Height = 32, Padding = new Thickness(10, 0, 10, 0), Margin = new Thickness(0, 0, 0, 4), Cursor = Cursors.Hand, Child = row };
            string captured = cid;
            btn.MouseLeftButtonDown += delegate(object s, MouseButtonEventArgs e)
            {
                e.Handled = true;
                activeCat = captured;
                RebuildPage();
                RefreshCategoryButtons();
            };
            catBtns[cid] = btn;
            catStack.Children.Add(btn);
        }
        leftCol.Child = catStack;
        Grid.SetColumn(leftCol, 0);
        rootGrid.Children.Add(leftCol);

        // Right column: header + scrollable page
        var rightGrid = new Grid();
        rightGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        rightGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        var hdr = new Grid { Margin = new Thickness(12, 0, 0, 8) };
        hdr.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        hdr.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        hdrTitle.VerticalAlignment = VerticalAlignment.Center;
        closeBtn = AmbxstUi.MakeIconBtn("close", 26, 12, pal, delegate { actions.ToggleAmbxstSettings(); });
        Grid.SetColumn(hdrTitle, 0);
        Grid.SetColumn(closeBtn, 1);
        hdr.Children.Add(hdrTitle);
        hdr.Children.Add(closeBtn);
        Grid.SetRow(hdr, 0);

        pageScroll.Content = pageStack;
        Grid.SetRow(pageScroll, 1);
        rightGrid.Children.Add(hdr);
        rightGrid.Children.Add(pageScroll);

        Grid.SetColumn(rightGrid, 1);
        rootGrid.Children.Add(rightGrid);
        Child = rootGrid;

        ApplyVisualStyle(pal, opacity);
        RebuildPage();
    }

    public void Refresh()
    {
        RebuildPage();
    }

    void RebuildPage()
    {
        pageStack.Children.Clear();
        if (activeCat == "presets")
        {
            hdrTitle.Text = "Ambxst Presets";
            var grid = new UniformGrid { Columns = 2 };
            string cur = actions.GetPresetId();
            for (int i = 0; i < AmbxstPalette.PresetIds.Length; i++)
            {
                string pid = AmbxstPalette.PresetIds[i];
                string pname = AmbxstPalette.PresetLabels[i];
                AmbxstPresetDef def = AmbxstPalette.GetPresetDef(pid);
                bool sel = string.Equals(pid, cur, StringComparison.OrdinalIgnoreCase);

                var row = new StackPanel { Orientation = Orientation.Vertical };
                var top = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
                top.Children.Add(MakeSwatch(def.BgBase));
                top.Children.Add(MakeSwatch(def.Accent));
                top.Children.Add(MakeSwatch(def.AccentStrong));
                var nm = AmbxstUi.MakeText(pname, 11.5, AmbxstPalette.Brush(sel ? pal.OnAccent : pal.Text), FontWeights.Bold);
                nm.Margin = new Thickness(4, 0, 0, 0);
                top.Children.Add(nm);

                string meta = def.DefaultBarPos.ToUpperInvariant() + " · " + def.DefaultBarStyle.ToUpperInvariant();
                if (def.DefaultDockIntegrated) meta += " · DOCK";
                var sub = AmbxstUi.MakeText(meta, 9.5, AmbxstPalette.Brush(sel ? pal.OnAccent : pal.TextMuted), FontWeights.Normal);
                sub.Margin = new Thickness(0, 3, 0, 0);

                row.Children.Add(top);
                row.Children.Add(sub);

                var card = new Border
                {
                    Margin = new Thickness(0, 0, 6, 6),
                    Padding = new Thickness(10, 8, 10, 8),
                    CornerRadius = new CornerRadius(pal.SurfaceStyle == "win95_bevel" ? 0 : 9),
                    Background = sel ? AmbxstPalette.Brush(pal.Accent) : AmbxstPalette.Brush(pal.BgControl, 0.85),
                    Cursor = Cursors.Hand,
                    Child = row
                };
                AmbxstPalette.ApplySurfaceBorder(card, pal, opacity, sel);
                string captured = pid;
                card.MouseLeftButtonDown += delegate(object s, MouseButtonEventArgs e)
                {
                    e.Handled = true;
                    actions.ApplyPreset(captured, true);
                    RebuildPage();
                };
                grid.Children.Add(card);
            }
            pageStack.Children.Add(grid);
        }
        else if (activeCat == "bar")
        {
            hdrTitle.Text = "Bar";
            AddSectionTitle("Bar Position");
            AddSegmented(new string[,] { { "top", "↑ Top" }, { "bottom", "↓ Bottom" }, { "left", "← Left" }, { "right", "→ Right" } },
                actions.GetBarPos(), delegate(string k) { actions.SetBarPos(k); RebuildPage(); });

            AddSectionTitle("Bar Style");
            AddSegmented(new string[,] { { "attached", "Attached" }, { "floating", "Floating" } },
                actions.GetBarStyle(), delegate(string k) { actions.SetBarStyle(k); RebuildPage(); });

            AddSectionTitle("Pill Style");
            AddSegmented(new string[,] { { "default", "Default" }, { "squished", "Squished" } },
                actions.GetPillStyle(), delegate(string k) { actions.SetPillStyle(k); RebuildPage(); });

            AddToggleRow("Show Bar", actions.GetShowBar(), delegate(bool v) { actions.SetShowBar(v); });
            AddToggleRow("Use 12h Format", actions.GetUse12h(), delegate(bool v) { actions.SetUse12h(v); });
            AddToggleRow("Auto-hide Bar", actions.GetBarAutohide(), delegate(bool v) { actions.SetBarAutohide(v); });
            AddToggleRow("Reserve Screen Space (AppBar)", actions.GetReserveSpace(), delegate(bool v) { actions.SetReserveSpace(v); });
        }
        else if (activeCat == "dock")
        {
            hdrTitle.Text = "Dock";
            AddToggleRow("Show Dock", actions.GetShowDock(), delegate(bool v) { actions.SetShowDock(v); });
            AddToggleRow("Integrated in Bottom Bar", actions.GetDockIntegrated(), delegate(bool v) { actions.SetDockIntegrated(v); });
            AddToggleRow("Dock Auto-hide", actions.GetDockAutohide(), delegate(bool v) { actions.SetDockAutohide(v); });
            AddToggleRow("Smart Hide on Window Overlap", actions.GetDockSmartHide(), delegate(bool v) { actions.SetDockSmartHide(v); });
        }
        else if (activeCat == "notch")
        {
            hdrTitle.Text = "Notch & Widgets";
            AddToggleRow("Show Top Dynamic Notch", actions.GetShowNotch(), delegate(bool v) { actions.SetShowNotch(v); });
            AddToggleRow("Auto-hide Notch", actions.GetNotchAutohide(), delegate(bool v) { actions.SetNotchAutohide(v); });
            AddToggleRow("Show Desktop Widgets (Calendar, Sky, Pomodoro)", actions.GetShowWidgets(), delegate(bool v) { actions.SetShowWidgets(v); });
            AddToggleRow("Do Not Disturb (Silence Notch Banners)", actions.GetDndEnabled(), delegate(bool v) { actions.SetDndEnabled(v); });
        }
        else if (activeCat == "theme")
        {
            hdrTitle.Text = "Theme & Effects";
            AddToggleRow("OLED Pure Black", actions.GetOled(), delegate(bool v) { actions.SetOled(v); });
            AddToggleRow("Light Mode", actions.GetLightMode(), delegate(bool v) { actions.SetLightMode(v); });
            AddToggleRow("Dynamic Wallpaper Tint", actions.GetTintEnabled(), delegate(bool v) { actions.SetTintEnabled(v); });
            AddSliderRow("Panel Opacity", 0.35, 1.0, actions.GetOpacity(), delegate(double v) { actions.SetOpacity(v); });
            AddToggleRow("Hyprland Window Gaps", actions.GetHyprGaps(), delegate(bool v) { actions.SetHyprGaps(v); });
            AddToggleRow("Hyprland Auto-Tile (Master/Stack)", actions.GetHyprAutoTile(), delegate(bool v) { actions.SetHyprAutoTile(v); });
            AddToggleRow("Blue Light Filter", actions.GetBlueLight(), delegate(bool v) { actions.SetBlueLight(v); });
        }
        else
        {
            hdrTitle.Text = "System";
            AddToggleRow("Hide Windows Taskbar", actions.IsHideTaskbarEnabled(), delegate(bool v) { actions.ToggleHideTaskbar(); });
            AddToggleRow("Win Key -> Launcher", actions.IsWinKeyEnabled(), delegate(bool v) { actions.ToggleWinKey(); });
            AddToggleRow("Focus Follows Mouse (Hover)", actions.GetFocusFollowsMouse(), delegate(bool v) { actions.SetFocusFollowsMouse(v); });
            var btn = AmbxstUi.MakePillBtn("Open DiyarDesk Settings", 32, pal, true, delegate { actions.OpenSettings(); });
            btn.HorizontalAlignment = HorizontalAlignment.Left;
            btn.Margin = new Thickness(0, 10, 0, 0);
            pageStack.Children.Add(btn);
        }
    }

    Border MakeSwatch(Color c)
    {
        return new Border
        {
            Width = 10,
            Height = 10,
            CornerRadius = new CornerRadius(5),
            Background = AmbxstPalette.Brush(c),
            BorderBrush = AmbxstPalette.Brush(Colors.White, 0.35),
            BorderThickness = new Thickness(0.8),
            Margin = new Thickness(0, 0, 3, 0)
        };
    }

    void AddSectionTitle(string text)
    {
        var t = AmbxstUi.MakeText(text, 11, AmbxstPalette.Brush(pal.TextMuted), FontWeights.SemiBold);
        t.Margin = new Thickness(0, 4, 0, 6);
        pageStack.Children.Add(t);
    }

    void AddSegmented(string[,] items, string activeKey, Action<string> onSelect)
    {
        int n = items.GetLength(0);
        var ug = new UniformGrid { Columns = n, Margin = new Thickness(0, 0, 0, 10) };
        for (int i = 0; i < n; i++)
        {
            string k = items[i, 0];
            string l = items[i, 1];
            bool sel = string.Equals(k, activeKey, StringComparison.OrdinalIgnoreCase);
            var btn = AmbxstUi.MakePillBtn(l, 30, pal, sel, delegate { onSelect(k); });
            btn.Margin = new Thickness(i == 0 ? 0 : 4, 0, 0, 0);
            ug.Children.Add(btn);
        }
        pageStack.Children.Add(ug);
    }

    void AddToggleRow(string label, bool initial, Action<bool> onChanged)
    {
        var grid = new Grid { Margin = new Thickness(0, 5, 0, 5) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var lbl = AmbxstUi.MakeText(label, 11.5, AmbxstPalette.Brush(pal.Text), FontWeights.Medium);
        lbl.VerticalAlignment = VerticalAlignment.Center;
        var sw = new AmbxstToggleSwitch(initial, pal);
        sw.Toggled += onChanged;
        Grid.SetColumn(lbl, 0);
        Grid.SetColumn(sw, 1);
        grid.Children.Add(lbl);
        grid.Children.Add(sw);
        pageStack.Children.Add(grid);
    }

    void AddSliderRow(string label, double min, double max, double initial, Action<double> onChanged)
    {
        var sp = new StackPanel { Orientation = Orientation.Vertical, Margin = new Thickness(0, 6, 0, 6) };
        var lbl = AmbxstUi.MakeText(label, 11.5, AmbxstPalette.Brush(pal.Text), FontWeights.Medium);
        lbl.Margin = new Thickness(0, 0, 0, 4);
        var sl = new AmbxstSlider(min, max, initial, pal);
        sl.ValueChanged += onChanged;
        sp.Children.Add(lbl);
        sp.Children.Add(sl);
        pageStack.Children.Add(sp);
    }

    void RefreshCategoryButtons()
    {
        double r = pal.SurfaceStyle == "win95_bevel" ? 0.0 : 8.0;
        foreach (KeyValuePair<string, Border> kv in catBtns)
        {
            bool sel = string.Equals(kv.Key, activeCat, StringComparison.OrdinalIgnoreCase);
            kv.Value.CornerRadius = new CornerRadius(r);
            kv.Value.Background = sel ? AmbxstPalette.Brush(pal.Accent) : Brushes.Transparent;
            var sp = kv.Value.Child as StackPanel;
            if (sp != null && sp.Children.Count >= 2)
            {
                string ico = kv.Key == "presets" ? "palette" : (kv.Key == "bar" ? "widgets" : (kv.Key == "dock" ? "apps" : (kv.Key == "notch" ? "sparkles" : (kv.Key == "theme" ? "sun" : "settings"))));
                sp.Children.RemoveAt(0);
                sp.Children.Insert(0, AmbxstIcons.MakeIcon(ico, AmbxstPalette.Brush(sel ? pal.OnAccent : pal.TextMuted), 14));
                var tb = sp.Children[1] as TextBlock;
                if (tb != null) tb.Foreground = AmbxstPalette.Brush(sel ? pal.OnAccent : pal.Text);
            }
        }
    }

    public void ApplyVisualStyle(AmbxstPalette palette, double op)
    {
        pal = palette;
        opacity = op;
        double r = pal.SurfaceStyle == "win95_bevel" ? 0.0 : pal.CornerRadius;
        CornerRadius = new CornerRadius(r);
        Background = AmbxstPalette.MakeSurfaceBrush(pal, opacity);
        Effect = AmbxstPalette.MakeShadow(pal);
        AmbxstPalette.ApplySurfaceBorder(this, pal, opacity, false);
        hdrTitle.Foreground = AmbxstPalette.Brush(pal.Text);

        closeBtn.Background = AmbxstPalette.Brush(pal.BgControl, 0.85);
        closeBtn.Child = AmbxstIcons.MakeIcon("close", AmbxstPalette.Brush(pal.Text), 12);
        AmbxstPalette.ApplySurfaceBorder(closeBtn, pal, opacity, false);

        RefreshCategoryButtons();
        RebuildPage();
    }
}

sealed class AmbxstDesktopWidgetsWindow : Window, IDisposable
{
    [DllImport("user32.dll")] static extern int GetWindowLong(IntPtr h, int idx);
    [DllImport("user32.dll")] static extern int SetWindowLong(IntPtr h, int idx, int val);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")] static extern IntPtr SetWindowLongPtr(IntPtr h, int idx, IntPtr val);

    [StructLayout(LayoutKind.Sequential)]
    struct WINDOWPOS
    {
        public IntPtr hwnd;
        public IntPtr hwndInsertAfter;
        public int x;
        public int y;
        public int cx;
        public int cy;
        public uint flags;
    }

    static readonly IntPtr HWND_BOTTOM = new IntPtr(1);
    const int GWLP_HWNDPARENT = -8;
    const int GWL_EXSTYLE = -20;
    const int WS_EX_TOOLWINDOW = 0x00000080;
    const int WS_EX_APPWINDOW = 0x00040000;
    const int WS_EX_NOACTIVATE = 0x08000000;
    const int WM_MOUSEACTIVATE = 0x0021;
    const int MA_NOACTIVATE = 3;
    const int WM_WINDOWPOSCHANGING = 0x0046;
    const uint SWP_NOZORDER = 0x0004;

    readonly AmbxstDesktopWidgets widgets;
    IntPtr hwnd = IntPtr.Zero;
    HwndSource hwndSource;
    Guid lastPinnedDesktop = Guid.Empty;
    double lastRightDip = 14.0;
    double lastTopDip = 50.0;
    bool disposed;

    public AmbxstDesktopWidgetsWindow(IAmbxstHostActions actions)
    {
        widgets = new AmbxstDesktopWidgets(actions);
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        Topmost = false;
        ShowInTaskbar = false;
        ShowActivated = false;
        ResizeMode = ResizeMode.NoResize;
        SizeToContent = SizeToContent.WidthAndHeight;
        Content = widgets;

        SourceInitialized += OnSourceInitialized;
    }

    void OnSourceInitialized(object sender, EventArgs e)
    {
        hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero) return;
        try { SetWindowLongPtr(hwnd, GWLP_HWNDPARENT, IntPtr.Zero); } catch { }
        int ex = GetWindowLong(hwnd, GWL_EXSTYLE);
        ex = (ex | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE) & ~WS_EX_APPWINDOW;
        SetWindowLong(hwnd, GWL_EXSTYLE, ex);

        hwndSource = HwndSource.FromHwnd(hwnd);
        if (hwndSource != null) hwndSource.AddHook(WndProc);

        SyncPosition(lastRightDip, lastTopDip);
        SendToBottom();
    }

    IntPtr WndProc(IntPtr h, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WM_MOUSEACTIVATE)
        {
            handled = true;
            return new IntPtr(MA_NOACTIVATE);
        }
        if (msg == WM_WINDOWPOSCHANGING && lParam != IntPtr.Zero)
        {
            try
            {
                var wp = (WINDOWPOS)Marshal.PtrToStructure(lParam, typeof(WINDOWPOS));
                wp.hwndInsertAfter = HWND_BOTTOM;
                wp.flags &= ~SWP_NOZORDER;
                Marshal.StructureToPtr(wp, lParam, false);
            }
            catch { }
        }
        return IntPtr.Zero;
    }

    public void SendToBottom()
    {
        if (hwnd == IntPtr.Zero || disposed || !IsVisible) return;
        try
        {
            Native.SetWindowPos(hwnd, HWND_BOTTOM, 0, 0, 0, 0, 0x0001 | 0x0002 | Native.SWP_NOACTIVATE);
        }
        catch { }
    }

    public void EnsureBottomAndDesktop()
    {
        if (hwnd == IntPtr.Zero || disposed || !IsVisible) return;
        SendToBottom();
        Guid cur = VirtualDesktopHelper.GetCurrentDesktopGuid();
        if (cur != Guid.Empty && cur != lastPinnedDesktop)
        {
            if (!VirtualDesktopHelper.IsWindowOnCurrentDesktop(hwnd))
                VirtualDesktopHelper.MoveToCurrentDesktop(hwnd, cur);
            lastPinnedDesktop = cur;
        }
    }

    public void SyncPosition(double rightMarginDip, double topMarginDip)
    {
        lastRightDip = rightMarginDip;
        lastTopDip = topMarginDip;
        if (disposed) return;
        var scr = System.Windows.Forms.Screen.PrimaryScreen;
        if (scr == null) return;
        var b = scr.Bounds;
        double sx = 1.0, sy = 1.0;
        var src = PresentationSource.FromVisual(this);
        if (src != null && src.CompositionTarget != null)
        {
            Matrix m = src.CompositionTarget.TransformFromDevice;
            sx = m.M11;
            sy = m.M22;
        }
        double scrRightDip = b.Right * sx;
        double scrTopDip = b.Top * sy;
        Left = scrRightDip - 244.0 - rightMarginDip;
        Top = scrTopDip + topMarginDip;
        SendToBottom();
    }

    public void SetVisible(bool show)
    {
        if (disposed) return;
        if (show)
        {
            if (!IsVisible) Show();
            SyncPosition(lastRightDip, lastTopDip);
            EnsureBottomAndDesktop();
        }
        else
        {
            if (IsVisible) Hide();
        }
    }

    public void ApplyVisualStyle(AmbxstPalette palette, double op)
    {
        if (disposed) return;
        widgets.ApplyVisualStyle(palette, op);
        SendToBottom();
    }

    public void RefreshEverySecond()
    {
        if (disposed || !IsVisible) return;
        widgets.RefreshEverySecond();
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        if (hwndSource != null) { try { hwndSource.RemoveHook(WndProc); } catch { } hwndSource = null; }
        try { Close(); } catch { }
    }
}
#endif
