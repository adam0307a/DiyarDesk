// Interactive Material 3 Drawers, Popouts, Launcher, Dashboard, OSD, Session & Toasts
// for DiyarDesk's Caelestia-style desktop shell. Strictly C# 5 compatible.

#if HAS_WPF_VIDEO
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;

interface ICaelestiaHostActions
{
    void SwitchWallpaper(string themeId);
    void SetColorScheme(string schemeId);
    void CycleColorScheme();
    void OpenSettings();
    void OpenThemeSwitcher();
    void ToggleWallpaperPause();
    void ToggleLowMode();
    void ToggleAppBar();
    void ToggleHideTaskbar();
    void ReloadWallpaper();
    void HideShell();
    void MediaCommand(string act, double seekSec);
    void ShowToast(string title, string body, string icon);
    void CloseAllDrawers();
    List<SwitcherThemeItem> GetWallpaperItems();
    string GetActiveThemeId();
    string GetActiveSchemeId();
    string GetPageDir();
    bool IsWallpaperPaused();
    bool IsLowMode();
    bool IsAppBarEnabled();
    bool IsHideTaskbarEnabled();
    bool GetHyprGaps();
    void ToggleHyprGaps();
    bool GetHyprAutoTile();
    void ToggleHyprAutoTile();
    int GetHyprOuterGap();
    void StepHyprOuterGap(int delta);
    int GetHyprInnerGap();
    void StepHyprInnerGap(int delta);
    string GetWsTransition();
    void CycleWsTransition();
}

sealed class CaelestiaMediaSnapshot
{
    public bool Active;
    public bool Playing;
    public string Title = "";
    public string Artist = "";
    public string Album = "";
    public double PosSec;
    public double DurSec;
    public string ArtDataUrl = "";
}

static class CaelestiaUiHelpers
{
    public static Border MakeRoundedBox(Color bg, double radius, Thickness pad)
    {
        return new Border
        {
            Background = CaelestiaPalette.Brush(bg),
            CornerRadius = new CornerRadius(radius),
            Padding = pad
        };
    }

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

    public static BitmapImage DecodeDataUrl(string dataUrl, int decodeWidth)
    {
        if (string.IsNullOrEmpty(dataUrl)) return null;
        int comma = dataUrl.IndexOf(',');
        if (comma < 0) return null;
        try
        {
            byte[] bytes = Convert.FromBase64String(dataUrl.Substring(comma + 1));
            using (var ms = new MemoryStream(bytes))
            {
                var bi = new BitmapImage();
                bi.BeginInit();
                bi.CacheOption = BitmapCacheOption.OnLoad;
                if (decodeWidth > 0) bi.DecodePixelWidth = decodeWidth;
                bi.StreamSource = ms;
                bi.EndInit();
                bi.Freeze();
                return bi;
            }
        }
        catch { return null; }
    }

    public static BitmapImage LoadThumbFile(string path, int decodeWidth)
    {
        if (string.IsNullOrEmpty(path) || !File.Exists(path)) return null;
        try
        {
            var bi = new BitmapImage();
            bi.BeginInit();
            bi.CacheOption = BitmapCacheOption.OnLoad;
            if (decodeWidth > 0) bi.DecodePixelWidth = decodeWidth;
            bi.UriSource = new Uri(path, UriKind.Absolute);
            bi.EndInit();
            bi.Freeze();
            return bi;
        }
        catch { return null; }
    }

    public static string FormatDuration(double sec)
    {
        if (sec < 0) sec = 0;
        int total = (int)Math.Floor(sec);
        int m = total / 60;
        int s = total % 60;
        return m.ToString(CultureInfo.InvariantCulture) + ":" + s.ToString("00", CultureInfo.InvariantCulture);
    }

    public static Button MakeCircleIconBtn(string iconName, double btnSize, double iconSize, Brush bg, Brush hoverBg, Brush fg, Action onClick)
    {
        var icon = CaelestiaIcons.MakeIcon(iconName, fg, iconSize);
        var bd = new Border
        {
            Width = btnSize,
            Height = btnSize,
            CornerRadius = new CornerRadius(btnSize * 0.5),
            Background = bg,
            Child = icon
        };
        var btn = new Button
        {
            Content = bd,
            Width = btnSize,
            Height = btnSize,
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Cursor = Cursors.Hand,
            Focusable = false,
            Template = CreateFlatTemplate()
        };
        btn.MouseEnter += delegate { bd.Background = hoverBg; };
        btn.MouseLeave += delegate { bd.Background = bg; };
        btn.Click += delegate { if (onClick != null) onClick(); };
        return btn;
    }

    public static ControlTemplate CreateFlatTemplate()
    {
        var fef = new FrameworkElementFactory(typeof(ContentPresenter));
        fef.SetValue(ContentPresenter.HorizontalAlignmentProperty, HorizontalAlignment.Center);
        fef.SetValue(ContentPresenter.VerticalAlignmentProperty, VerticalAlignment.Center);
        return new ControlTemplate(typeof(Button)) { VisualTree = fef };
    }
}

sealed class CaelestiaDashboardDrawer : Border
{
    readonly ICaelestiaHostActions actions;
    CaelestiaPalette pal;
    int activeTab; // 0=Dash, 1=Media, 2=Performance
    DateTime calMonth = new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1);

    readonly Border[] tabBtns = new Border[3];
    readonly TextBlock[] tabLabels = new TextBlock[3];
    readonly Grid contentHost = new Grid();
    readonly Grid dashPane = new Grid();
    readonly Grid mediaPane = new Grid();
    readonly StackPanel perfPane = new StackPanel();

    // Dash tab dynamic elements
    TextBlock lblSolarPhase, lblSolarSeason, lblSolarDate;
    Border solarIconBox;
    TextBlock lblUserTitle, lblUserHost, lblUserUptime;
    TextBlock lblClockH, lblClockM;
    TextBlock lblCalHeader;
    Grid calGrid;
    System.Windows.Shapes.Path ringCpu, ringRam, ringDisk;
    TextBlock lblRingCpu, lblRingRam, lblRingDisk;
    System.Windows.Shapes.Path dashMediaArc;
    Ellipse dashMediaCover;
    TextBlock lblDashMediaTitle, lblDashMediaArtist;
    Border dashPlayBtnBd;

    // Media tab dynamic elements
    Border mediaTabCoverBd;
    TextBlock lblMediaTabTitle, lblMediaTabArtist, lblMediaTabAlbum, lblMediaPos, lblMediaDur;
    Border mediaSeekTrack, mediaSeekFill, mediaTabPlayBd;
    readonly Rectangle[] vizBars = new Rectangle[24];
    readonly float[] vizSmoothed = new float[24];
    double lastMediaDur;
    float lastAudioPeak;
    string lastArtUrl = "";
    BitmapImage cachedArt;
    CaelestiaBongoCat bongoCat;

    // Performance tab dynamic elements
    TextBlock lblPerfCpuVal, lblPerfCpuSub, lblPerfRamVal, lblPerfRamSub, lblPerfNetVal, lblPerfNetSub, lblPerfBattVal, lblPerfBattSub;
    System.Windows.Shapes.Path sparkCpuLine, sparkCpuFill, sparkRamLine, sparkRamFill, sparkNetDownLine, sparkNetUpLine;
    StackPanel drivesStack;
    Border battTankFill;

    public CaelestiaDashboardDrawer(ICaelestiaHostActions actions)
    {
        this.actions = actions;
        this.pal = CaelestiaPalette.GetById("caelestia", System.Drawing.Color.Empty);
        Padding = new Thickness(16, 12, 16, 16);
        CornerRadius = new CornerRadius(0, 0, 26, 26);

        var rootStack = new StackPanel { Orientation = Orientation.Vertical };
        rootStack.Children.Add(BuildTabStrip());
        rootStack.Children.Add(contentHost);

        BuildDashPane();
        BuildMediaPane();
        BuildPerfPane();

        contentHost.Children.Add(dashPane);
        contentHost.Children.Add(mediaPane);
        contentHost.Children.Add(perfPane);

        Child = rootStack;
        SelectTab(0);
        ApplyPalette(pal);
    }

    UIElement BuildTabStrip()
    {
        string[] names = { "Dash", "Media", "Performance" };
        var bar = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 0, 0, 12)
        };
        for (int i = 0; i < 3; i++)
        {
            int idx = i;
            var txt = CaelestiaUiHelpers.MakeText(names[i], 12.5, Brushes.White, FontWeights.SemiBold);
            var bd = new Border
            {
                CornerRadius = new CornerRadius(14),
                Padding = new Thickness(18, 6, 18, 6),
                Margin = new Thickness(4, 0, 4, 0),
                Cursor = Cursors.Hand,
                Child = txt
            };
            bd.MouseLeftButtonDown += delegate { SelectTab(idx); };
            tabBtns[i] = bd;
            tabLabels[i] = txt;
            bar.Children.Add(bd);
        }
        return bar;
    }

    public void SelectTab(int idx)
    {
        activeTab = Math.Max(0, Math.Min(2, idx));
        dashPane.Visibility = activeTab == 0 ? Visibility.Visible : Visibility.Collapsed;
        mediaPane.Visibility = activeTab == 1 ? Visibility.Visible : Visibility.Collapsed;
        perfPane.Visibility = activeTab == 2 ? Visibility.Visible : Visibility.Collapsed;
        RefreshTabStyles();
    }

    void RefreshTabStyles()
    {
        for (int i = 0; i < 3; i++)
        {
            bool sel = i == activeTab;
            tabBtns[i].Background = sel
                ? CaelestiaPalette.Brush(pal.PrimaryContainer)
                : CaelestiaPalette.Brush(pal.SurfaceContainerHigh, 0.55);
            tabLabels[i].Foreground = sel
                ? CaelestiaPalette.Brush(pal.OnPrimaryContainer)
                : CaelestiaPalette.Brush(pal.OnSurfaceVariant);
        }
    }

    void BuildDashPane()
    {
        dashPane.Width = 760;
        for (int c = 0; c < 6; c++)
            dashPane.ColumnDefinitions.Add(new ColumnDefinition { Width = c == 5 ? new GridLength(178) : new GridLength(1, GridUnitType.Star) });
        dashPane.RowDefinitions.Add(new RowDefinition { Height = new GridLength(108) });
        dashPane.RowDefinitions.Add(new RowDefinition { Height = new GridLength(176) });

        // Row 0, Col 0-1: Solar / Atmosphere Card
        var solarCard = new Border { CornerRadius = new CornerRadius(24), Margin = new Thickness(0, 0, 8, 8), Padding = new Thickness(14) };
        var solarGrid = new Grid();
        solarGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        solarGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        solarIconBox = new Border { Width = 44, Height = 44, CornerRadius = new CornerRadius(22), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0) };
        var solarInfo = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        lblSolarPhase = CaelestiaUiHelpers.MakeText("Daylight", 14, Brushes.White, FontWeights.Bold);
        lblSolarSeason = CaelestiaUiHelpers.MakeText("Winter · 52%", 11.5, Brushes.Gray, FontWeights.Medium);
        lblSolarDate = CaelestiaUiHelpers.MakeText(DateTime.Now.ToString("ddd, MMM dd"), 11, Brushes.Gray, FontWeights.Normal);
        solarInfo.Children.Add(lblSolarPhase);
        solarInfo.Children.Add(lblSolarSeason);
        solarInfo.Children.Add(lblSolarDate);
        Grid.SetColumn(solarIconBox, 0);
        Grid.SetColumn(solarInfo, 1);
        solarGrid.Children.Add(solarIconBox);
        solarGrid.Children.Add(solarInfo);
        solarCard.Child = solarGrid;
        Grid.SetRow(solarCard, 0); Grid.SetColumn(solarCard, 0); Grid.SetColumnSpan(solarCard, 2);
        dashPane.Children.Add(solarCard);

        // Row 0, Col 2-4: User + Uptime Card
        var userCard = new Border { CornerRadius = new CornerRadius(22), Margin = new Thickness(0, 0, 8, 8), Padding = new Thickness(14) };
        var userRow = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        var avatarWrap = new Grid { Width = 66, Height = 54, Margin = new Thickness(0, 0, 12, 0) };
        var logoBadge = new Border { Width = 36, Height = 36, CornerRadius = new CornerRadius(18), HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center };
        logoBadge.Child = CaelestiaIcons.MakeIcon("logo", Brushes.White, 18);
        var pfpPill = new Border { Width = 46, Height = 46, CornerRadius = new CornerRadius(23), HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
        pfpPill.Child = CaelestiaUiHelpers.MakeText(
            string.IsNullOrEmpty(Environment.UserName) ? "U" : Environment.UserName.Substring(0, 1).ToUpperInvariant(),
            17, Brushes.White, FontWeights.Bold);
        ((TextBlock)pfpPill.Child).HorizontalAlignment = HorizontalAlignment.Center;
        ((TextBlock)pfpPill.Child).VerticalAlignment = VerticalAlignment.Center;
        avatarWrap.Children.Add(logoBadge);
        avatarWrap.Children.Add(pfpPill);
        var userText = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        lblUserTitle = CaelestiaUiHelpers.MakeText(Environment.UserName, 14.5, Brushes.White, FontWeights.Bold);
        lblUserHost = CaelestiaUiHelpers.MakeText("@" + Environment.MachineName, 11.5, Brushes.Gray, FontWeights.Normal);
        lblUserUptime = CaelestiaUiHelpers.MakeText("Up 0h 0m", 11, Brushes.Gray, FontWeights.SemiBold);
        userText.Children.Add(lblUserTitle);
        userText.Children.Add(lblUserHost);
        userText.Children.Add(lblUserUptime);
        userRow.Children.Add(avatarWrap);
        userRow.Children.Add(userText);
        userCard.Child = userRow;
        Grid.SetRow(userCard, 0); Grid.SetColumn(userCard, 2); Grid.SetColumnSpan(userCard, 3);
        dashPane.Children.Add(userCard);

        // Row 1, Col 0: Stacked DateTime Card
        var dtCard = new Border { CornerRadius = new CornerRadius(18), Margin = new Thickness(0, 0, 8, 0), Padding = new Thickness(8) };
        var dtStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center };
        lblClockH = CaelestiaUiHelpers.MakeText("00", 29, Brushes.White, FontWeights.Bold);
        lblClockH.HorizontalAlignment = HorizontalAlignment.Center;
        lblClockH.Margin = new Thickness(0, 0, 0, -4);
        var dots = CaelestiaUiHelpers.MakeText("•••", 16, Brushes.Pink, FontWeights.Bold);
        dots.HorizontalAlignment = HorizontalAlignment.Center;
        lblClockM = CaelestiaUiHelpers.MakeText("00", 29, Brushes.White, FontWeights.Bold);
        lblClockM.HorizontalAlignment = HorizontalAlignment.Center;
        lblClockM.Margin = new Thickness(0, -4, 0, 0);
        dtStack.Children.Add(lblClockH);
        dtStack.Children.Add(dots);
        dtStack.Children.Add(lblClockM);
        dtCard.Child = dtStack;
        Grid.SetRow(dtCard, 1); Grid.SetColumn(dtCard, 0);
        dashPane.Children.Add(dtCard);

        // Row 1, Col 1-3: Interactive Calendar Card
        var calCard = new Border { CornerRadius = new CornerRadius(22), Margin = new Thickness(0, 0, 8, 0), Padding = new Thickness(12, 10, 12, 10) };
        var calStack = new StackPanel();
        var calHead = new Grid { Margin = new Thickness(0, 0, 0, 6) };
        calHead.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        calHead.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        calHead.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var btnCalPrev = MakeMiniBtn("chevron_left", delegate { calMonth = calMonth.AddMonths(-1); RebuildCalendarGrid(); });
        var btnCalNext = MakeMiniBtn("chevron_right", delegate { calMonth = calMonth.AddMonths(1); RebuildCalendarGrid(); });
        lblCalHeader = CaelestiaUiHelpers.MakeText(calMonth.ToString("MMMM yyyy"), 12.5, Brushes.White, FontWeights.SemiBold);
        lblCalHeader.HorizontalAlignment = HorizontalAlignment.Center;
        lblCalHeader.VerticalAlignment = VerticalAlignment.Center;
        lblCalHeader.Cursor = Cursors.Hand;
        lblCalHeader.MouseLeftButtonDown += delegate { calMonth = new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1); RebuildCalendarGrid(); };
        Grid.SetColumn(btnCalPrev, 0); Grid.SetColumn(lblCalHeader, 1); Grid.SetColumn(btnCalNext, 2);
        calHead.Children.Add(btnCalPrev); calHead.Children.Add(lblCalHeader); calHead.Children.Add(btnCalNext);
        calGrid = new Grid();
        for (int c = 0; c < 7; c++) calGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        for (int r = 0; r < 7; r++) calGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(19) });
        calStack.Children.Add(calHead);
        calStack.Children.Add(calGrid);
        calCard.Child = calStack;
        Grid.SetRow(calCard, 1); Grid.SetColumn(calCard, 1); Grid.SetColumnSpan(calCard, 3);
        dashPane.Children.Add(calCard);

        // Row 1, Col 4: Resources 3-Ring Card
        var resCard = new Border { CornerRadius = new CornerRadius(18), Margin = new Thickness(0, 0, 8, 0), Padding = new Thickness(8, 10, 8, 10) };
        var resStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center };
        resStack.Children.Add(MakeRingRow("CPU", out ringCpu, out lblRingCpu));
        resStack.Children.Add(MakeRingRow("RAM", out ringRam, out lblRingRam));
        resStack.Children.Add(MakeRingRow("DSK", out ringDisk, out lblRingDisk));
        resCard.Child = resStack;
        Grid.SetRow(resCard, 1); Grid.SetColumn(resCard, 4);
        dashPane.Children.Add(resCard);

        // Row 0-1, Col 5: Tall Pill Media Card
        var mediaCard = new Border { CornerRadius = new CornerRadius(42), Padding = new Thickness(12, 16, 12, 14) };
        var mediaStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center };
        var artRingBox = new Grid { Width = 128, Height = 128, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 0, 0, 8) };
        var arcTrack = new System.Windows.Shapes.Path { StrokeThickness = 5, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, Data = CaelestiaGeometry.CreateArc(64, 64, 58, -180, 180) };
        dashMediaArc = new System.Windows.Shapes.Path { StrokeThickness = 5, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, Data = CaelestiaGeometry.CreateArc(64, 64, 58, -180, 90) };
        dashMediaCover = new Ellipse { Width = 102, Height = 102, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        artRingBox.Children.Add(arcTrack);
        artRingBox.Children.Add(dashMediaArc);
        artRingBox.Children.Add(dashMediaCover);
        lblDashMediaTitle = CaelestiaUiHelpers.MakeText("No Media", 12.5, Brushes.White, FontWeights.Bold);
        lblDashMediaTitle.HorizontalAlignment = HorizontalAlignment.Center;
        lblDashMediaTitle.MaxWidth = 148;
        lblDashMediaArtist = CaelestiaUiHelpers.MakeText("Idle", 11, Brushes.Gray, FontWeights.Normal);
        lblDashMediaArtist.HorizontalAlignment = HorizontalAlignment.Center;
        lblDashMediaArtist.MaxWidth = 148;
        lblDashMediaArtist.Margin = new Thickness(0, 1, 0, 8);
        var ctrlRow = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
        ctrlRow.Children.Add(MakeMiniBtn("prev", delegate { actions.MediaCommand("prev", 0); }));
        var playBtn = MakeMediaPlayBtn(out dashPlayBtnBd, delegate { actions.MediaCommand("toggle", 0); });
        playBtn.Margin = new Thickness(8, 0, 8, 0);
        ctrlRow.Children.Add(playBtn);
        ctrlRow.Children.Add(MakeMiniBtn("next", delegate { actions.MediaCommand("next", 0); }));
        mediaStack.Children.Add(artRingBox);
        mediaStack.Children.Add(lblDashMediaTitle);
        mediaStack.Children.Add(lblDashMediaArtist);
        mediaStack.Children.Add(ctrlRow);
        mediaCard.Child = mediaStack;
        Grid.SetRow(mediaCard, 0); Grid.SetColumn(mediaCard, 5); Grid.SetRowSpan(mediaCard, 2);
        dashPane.Children.Add(mediaCard);
    }

    UIElement MakeRingRow(string tag, out System.Windows.Shapes.Path arcPath, out TextBlock lbl)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 4, 0, 4), HorizontalAlignment = HorizontalAlignment.Center };
        var g = new Grid { Width = 38, Height = 38 };
        var bgRing = new Ellipse { Width = 34, Height = 34, StrokeThickness = 4.5 };
        arcPath = new System.Windows.Shapes.Path { Width = 38, Height = 38, StrokeThickness = 4.5, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round };
        lbl = CaelestiaUiHelpers.MakeText("0%", 9, Brushes.White, FontWeights.Bold);
        lbl.HorizontalAlignment = HorizontalAlignment.Center;
        lbl.VerticalAlignment = VerticalAlignment.Center;
        g.Children.Add(bgRing);
        g.Children.Add(arcPath);
        g.Children.Add(lbl);
        var tagTxt = CaelestiaUiHelpers.MakeText(tag, 10, Brushes.Gray, FontWeights.SemiBold);
        tagTxt.VerticalAlignment = VerticalAlignment.Center;
        tagTxt.Margin = new Thickness(6, 0, 0, 0);
        row.Children.Add(g);
        row.Children.Add(tagTxt);
        return row;
    }

    Border MakeMiniBtn(string iconName, Action onClick)
    {
        var bd = new Border { Width = 28, Height = 28, CornerRadius = new CornerRadius(14), Cursor = Cursors.Hand };
        bd.Child = CaelestiaIcons.MakeIcon(iconName, Brushes.White, 14);
        bd.MouseLeftButtonDown += delegate(object s, MouseButtonEventArgs e) { e.Handled = true; if (onClick != null) onClick(); };
        return bd;
    }

    Border MakeMediaPlayBtn(out Border holder, Action onClick)
    {
        var bd = new Border { Width = 36, Height = 36, CornerRadius = new CornerRadius(18), Cursor = Cursors.Hand };
        bd.Child = CaelestiaIcons.MakeIcon("play", Brushes.Black, 16);
        bd.MouseLeftButtonDown += delegate(object s, MouseButtonEventArgs e) { e.Handled = true; if (onClick != null) onClick(); };
        holder = bd;
        return bd;
    }

    void BuildMediaPane()
    {
        mediaPane.Width = 760;
        mediaPane.Height = 250;
        var card = new Border { CornerRadius = new CornerRadius(26), Padding = new Thickness(18, 16, 14, 16) };
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(156) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(192) });

        mediaTabCoverBd = new Border { Width = 146, Height = 146, CornerRadius = new CornerRadius(24), VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(mediaTabCoverBd, 0);
        grid.Children.Add(mediaTabCoverBd);

        var center = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(16, 0, 12, 0) };
        lblMediaTabTitle = CaelestiaUiHelpers.MakeText("No Media Playing", 17.5, Brushes.White, FontWeights.Bold);
        lblMediaTabArtist = CaelestiaUiHelpers.MakeText("Start Spotify, Chrome, or VLC", 13, Brushes.Gray, FontWeights.SemiBold);
        lblMediaTabAlbum = CaelestiaUiHelpers.MakeText("", 11.5, Brushes.Gray, FontWeights.Normal);
        lblMediaTabAlbum.Margin = new Thickness(0, 2, 0, 10);

        // Live 24-bar WASAPI Audio Visualiser
        var vizRow = new UniformGrid { Rows = 1, Columns = 24, Height = 40, Margin = new Thickness(0, 0, 0, 10) };
        for (int i = 0; i < 24; i++)
        {
            var r = new Rectangle { Width = 9, Height = 4, RadiusX = 3.5, RadiusY = 3.5, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Bottom };
            vizBars[i] = r;
            vizRow.Children.Add(r);
        }

        // Seek bar
        mediaSeekTrack = new Border { Height = 10, CornerRadius = new CornerRadius(5), Cursor = Cursors.Hand, Margin = new Thickness(0, 0, 0, 6) };
        mediaSeekFill = new Border { Height = 10, CornerRadius = new CornerRadius(5), HorizontalAlignment = HorizontalAlignment.Left, Width = 0 };
        mediaSeekTrack.Child = mediaSeekFill;
        mediaSeekTrack.MouseLeftButtonDown += delegate(object s, MouseButtonEventArgs e)
        {
            if (lastMediaDur > 1.0 && mediaSeekTrack.ActualWidth > 4.0)
            {
                double ratio = Math.Max(0.0, Math.Min(1.0, e.GetPosition(mediaSeekTrack).X / mediaSeekTrack.ActualWidth));
                actions.MediaCommand("seek", ratio * lastMediaDur);
            }
        };

        var timeRow = new Grid { Margin = new Thickness(0, 0, 0, 10) };
        lblMediaPos = CaelestiaUiHelpers.MakeText("0:00", 11, Brushes.Gray, FontWeights.Medium);
        lblMediaDur = CaelestiaUiHelpers.MakeText("0:00", 11, Brushes.Gray, FontWeights.Medium);
        lblMediaDur.HorizontalAlignment = HorizontalAlignment.Right;
        timeRow.Children.Add(lblMediaPos);
        timeRow.Children.Add(lblMediaDur);

        var btns = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
        var bPrev = MakeMiniBtn("prev", delegate { actions.MediaCommand("prev", 0); });
        var bPlay = MakeMediaPlayBtn(out mediaTabPlayBd, delegate { actions.MediaCommand("toggle", 0); });
        bPlay.Margin = new Thickness(10, 0, 10, 0);
        var bNext = MakeMiniBtn("next", delegate { actions.MediaCommand("next", 0); });
        btns.Children.Add(bPrev); btns.Children.Add(bPlay); btns.Children.Add(bNext);

        center.Children.Add(lblMediaTabTitle);
        center.Children.Add(lblMediaTabArtist);
        center.Children.Add(lblMediaTabAlbum);
        center.Children.Add(vizRow);
        center.Children.Add(mediaSeekTrack);
        center.Children.Add(timeRow);
        center.Children.Add(btns);
        Grid.SetColumn(center, 1);
        grid.Children.Add(center);

        bongoCat = new CaelestiaBongoCat
        {
            Width = 186,
            Height = 152,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetColumn(bongoCat, 2);
        grid.Children.Add(bongoCat);

        card.Child = grid;
        mediaPane.Children.Add(card);
    }

    void BuildPerfPane()
    {
        perfPane.Width = 760;
        var topRow = new Grid { Margin = new Thickness(0, 0, 0, 10) };
        topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var cpuCard = MakeSparkCard("CPU", out lblPerfCpuVal, out lblPerfCpuSub, out sparkCpuLine, out sparkCpuFill);
        cpuCard.Margin = new Thickness(0, 0, 8, 0);
        var ramCard = MakeSparkCard("Memory", out lblPerfRamVal, out lblPerfRamSub, out sparkRamLine, out sparkRamFill);
        Grid.SetColumn(cpuCard, 0); Grid.SetColumn(ramCard, 1);
        topRow.Children.Add(cpuCard); topRow.Children.Add(ramCard);

        var botRow = new Grid();
        botRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.1, GridUnitType.Star) });
        botRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.1, GridUnitType.Star) });
        botRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(0.75, GridUnitType.Star) });

        var storCard = new Border { CornerRadius = new CornerRadius(20), Margin = new Thickness(0, 0, 8, 0), Padding = new Thickness(14) };
        var storRoot = new StackPanel();
        storRoot.Children.Add(CaelestiaUiHelpers.MakeText("Storage", 12, Brushes.White, FontWeights.Bold));
        drivesStack = new StackPanel { Margin = new Thickness(0, 6, 0, 0) };
        storRoot.Children.Add(drivesStack);
        storCard.Child = storRoot;

        var netCard = new Border { CornerRadius = new CornerRadius(20), Margin = new Thickness(0, 0, 8, 0), Padding = new Thickness(14) };
        var netRoot = new StackPanel();
        lblPerfNetVal = CaelestiaUiHelpers.MakeText("Network", 13.5, Brushes.White, FontWeights.Bold);
        lblPerfNetSub = CaelestiaUiHelpers.MakeText("0 KB/s ↓  0 KB/s ↑", 11.5, Brushes.Gray, FontWeights.Medium);
        var netGraph = new Grid { Height = 64, Margin = new Thickness(0, 8, 0, 0) };
        sparkNetDownLine = new System.Windows.Shapes.Path { StrokeThickness = 2 };
        sparkNetUpLine = new System.Windows.Shapes.Path { StrokeThickness = 2 };
        netGraph.Children.Add(sparkNetDownLine);
        netGraph.Children.Add(sparkNetUpLine);
        netRoot.Children.Add(lblPerfNetVal);
        netRoot.Children.Add(lblPerfNetSub);
        netRoot.Children.Add(netGraph);
        netCard.Child = netRoot;

        var battCard = new Border { CornerRadius = new CornerRadius(20), Padding = new Thickness(14) };
        var battGrid = new Grid();
        battGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        battGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var tankOuter = new Border { Width = 36, Height = 92, CornerRadius = new CornerRadius(12), ClipToBounds = true, Margin = new Thickness(0, 0, 12, 0) };
        battTankFill = new Border { VerticalAlignment = VerticalAlignment.Bottom, Height = 60, CornerRadius = new CornerRadius(8) };
        tankOuter.Child = battTankFill;
        var battInfo = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        lblPerfBattVal = CaelestiaUiHelpers.MakeText("100%", 18, Brushes.White, FontWeights.Bold);
        lblPerfBattSub = CaelestiaUiHelpers.MakeText("AC Power", 11, Brushes.Gray, FontWeights.Normal);
        battInfo.Children.Add(lblPerfBattVal);
        battInfo.Children.Add(lblPerfBattSub);
        Grid.SetColumn(tankOuter, 0); Grid.SetColumn(battInfo, 1);
        battGrid.Children.Add(tankOuter); battGrid.Children.Add(battInfo);
        battCard.Child = battGrid;

        Grid.SetColumn(storCard, 0); Grid.SetColumn(netCard, 1); Grid.SetColumn(battCard, 2);
        botRow.Children.Add(storCard); botRow.Children.Add(netCard); botRow.Children.Add(battCard);

        perfPane.Children.Add(topRow);
        perfPane.Children.Add(botRow);
    }

    Border MakeSparkCard(string title, out TextBlock valLbl, out TextBlock subLbl, out System.Windows.Shapes.Path line, out System.Windows.Shapes.Path fill)
    {
        var card = new Border { CornerRadius = new CornerRadius(20), Padding = new Thickness(14) };
        var stack = new StackPanel();
        var head = new Grid();
        var tLbl = CaelestiaUiHelpers.MakeText(title, 12, Brushes.Gray, FontWeights.SemiBold);
        valLbl = CaelestiaUiHelpers.MakeText("0%", 19, Brushes.White, FontWeights.Bold);
        valLbl.HorizontalAlignment = HorizontalAlignment.Right;
        head.Children.Add(tLbl); head.Children.Add(valLbl);
        subLbl = CaelestiaUiHelpers.MakeText("", 11, Brushes.Gray, FontWeights.Normal);
        var graph = new Grid { Height = 58, Margin = new Thickness(0, 8, 0, 0) };
        fill = new System.Windows.Shapes.Path();
        line = new System.Windows.Shapes.Path { StrokeThickness = 2.2 };
        graph.Children.Add(fill); graph.Children.Add(line);
        stack.Children.Add(head); stack.Children.Add(subLbl); stack.Children.Add(graph);
        card.Child = stack;
        return card;
    }

    void RebuildCalendarGrid()
    {
        calGrid.Children.Clear();
        lblCalHeader.Text = calMonth.ToString("MMMM yyyy", CultureInfo.CurrentCulture);
        string[] dows = { "Mo", "Tu", "We", "Th", "Fr", "Sa", "Su" };
        for (int c = 0; c < 7; c++)
        {
            var t = CaelestiaUiHelpers.MakeText(dows[c], 10, CaelestiaPalette.Brush(pal.OnSurfaceVariant), FontWeights.SemiBold);
            t.HorizontalAlignment = HorizontalAlignment.Center;
            t.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetRow(t, 0); Grid.SetColumn(t, c);
            calGrid.Children.Add(t);
        }
        int firstDow = ((int)calMonth.DayOfWeek + 6) % 7;
        int days = DateTime.DaysInMonth(calMonth.Year, calMonth.Month);
        DateTime today = DateTime.Today;
        for (int d = 1; d <= days; d++)
        {
            int slot = firstDow + d - 1;
            int row = 1 + (slot / 7);
            int col = slot % 7;
            if (row > 6) break;
            bool isToday = calMonth.Year == today.Year && calMonth.Month == today.Month && d == today.Day;
            var cell = new Border
            {
                Width = 22, Height = 18,
                CornerRadius = new CornerRadius(9),
                Background = isToday ? CaelestiaPalette.Brush(pal.Primary) : Brushes.Transparent,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            var num = CaelestiaUiHelpers.MakeText(d.ToString(CultureInfo.InvariantCulture), 10.5,
                isToday ? CaelestiaPalette.Brush(pal.OnPrimary) : CaelestiaPalette.Brush(pal.OnSurface),
                isToday ? FontWeights.Bold : FontWeights.Normal);
            num.HorizontalAlignment = HorizontalAlignment.Center;
            num.VerticalAlignment = VerticalAlignment.Center;
            cell.Child = num;
            Grid.SetRow(cell, row); Grid.SetColumn(cell, col);
            calGrid.Children.Add(cell);
        }
    }

    public void UpdateVisualizer(float peak, bool playing)
    {
        lastAudioPeak = peak;
        if (bongoCat != null) bongoCat.FeedAudio(peak, playing);
        if (activeTab != 1 || Visibility != Visibility.Visible) return;
        double t = Environment.TickCount / 180.0;
        for (int i = 0; i < vizBars.Length; i++)
        {
            float env = (float)(0.45 + 0.55 * Math.Abs(Math.Sin(t + i * 0.48)));
            float target = (playing || peak > 0.02f) ? Math.Min(1f, Math.Max(0.10f, peak * 1.45f * env + (playing ? 0.14f * env : 0f))) : 0.08f;
            vizSmoothed[i] = vizSmoothed[i] * 0.55f + target * 0.45f;
            vizBars[i].Height = 4.0 + vizSmoothed[i] * 34.0;
        }
    }

    public void UpdateData(WinPerformanceMonitor perf, CaelestiaMediaSnapshot media)
    {
        DateTime now = DateTime.Now;
        lblClockH.Text = now.ToString("HH", CultureInfo.InvariantCulture);
        lblClockM.Text = now.ToString("mm", CultureInfo.InvariantCulture);

        double h = now.Hour + now.Minute / 60.0;
        string phase = h < 5.0 ? "Night" : (h < 8.0 ? "Dawn" : (h < 17.0 ? "Daylight" : (h < 20.0 ? "Dusk" : "Night")));
        int m = now.Month;
        string season = (m >= 3 && m <= 5) ? "Spring" : ((m >= 6 && m <= 8) ? "Summer" : ((m >= 9 && m <= 11) ? "Autumn" : "Winter"));
        double dl = Math.Max(0.0, Math.Min(1.0, Math.Sin(((h - 6.0) / 12.0) * Math.PI)));
        lblSolarPhase.Text = phase;
        lblSolarSeason.Text = season + " · " + ((int)Math.Round(dl * 100.0)) + "% sun";
        lblSolarDate.Text = now.ToString("ddd, MMM dd");

        if (perf != null)
        {
            TimeSpan up = perf.Uptime;
            lblUserUptime.Text = up.Days > 0
                ? ("Up " + up.Days + "d " + up.Hours + "h " + up.Minutes + "m")
                : ("Up " + up.Hours + "h " + up.Minutes + "m");

            ringCpu.Data = CaelestiaGeometry.CreateArc(19, 19, 15, -90, (perf.CpuPct / 100.0) * 360.0);
            lblRingCpu.Text = ((int)Math.Round(perf.CpuPct)) + "%";
            ringRam.Data = CaelestiaGeometry.CreateArc(19, 19, 15, -90, (perf.MemPct / 100.0) * 360.0);
            lblRingRam.Text = ((int)Math.Round(perf.MemPct)) + "%";
            ringDisk.Data = CaelestiaGeometry.CreateArc(19, 19, 15, -90, (perf.DiskPrimaryPct / 100.0) * 360.0);
            lblRingDisk.Text = ((int)Math.Round(perf.DiskPrimaryPct)) + "%";

            lblPerfCpuVal.Text = ((int)Math.Round(perf.CpuPct)) + "%";
            lblPerfCpuSub.Text = perf.CpuBrand + " · " + perf.LogicalCores + " threads";
            sparkCpuLine.Data = CaelestiaGeometry.CreateSparkline(perf.CpuHistory, 326, 56, 100f, false);
            sparkCpuFill.Data = CaelestiaGeometry.CreateSparkline(perf.CpuHistory, 326, 56, 100f, true);

            lblPerfRamVal.Text = ((int)Math.Round(perf.MemPct)) + "%";
            lblPerfRamSub.Text = perf.MemUsedGb.ToString("0.1", CultureInfo.InvariantCulture) + " / " + perf.MemTotalGb.ToString("0.1", CultureInfo.InvariantCulture) + " GB";
            sparkRamLine.Data = CaelestiaGeometry.CreateSparkline(perf.MemHistory, 326, 56, 100f, false);
            sparkRamFill.Data = CaelestiaGeometry.CreateSparkline(perf.MemHistory, 326, 56, 100f, true);

            drivesStack.Children.Clear();
            for (int i = 0; i < perf.Drives.Count && i < 3; i++)
            {
                var d = perf.Drives[i];
                var row = new StackPanel { Margin = new Thickness(0, 0, 0, 6) };
                var top = new Grid();
                top.Children.Add(CaelestiaUiHelpers.MakeText(d.Name + (string.IsNullOrEmpty(d.Label) ? "" : " " + d.Label), 11, CaelestiaPalette.Brush(pal.OnSurface), FontWeights.SemiBold));
                var rtxt = CaelestiaUiHelpers.MakeText(d.UsedGb.ToString("0") + "/" + d.TotalGb.ToString("0") + " GB", 10.5, CaelestiaPalette.Brush(pal.OnSurfaceVariant), FontWeights.Normal);
                rtxt.HorizontalAlignment = HorizontalAlignment.Right;
                top.Children.Add(rtxt);
                var barBg = new Border { Height = 6, CornerRadius = new CornerRadius(3), Background = CaelestiaPalette.Brush(pal.SurfaceContainerHighest), Margin = new Thickness(0, 3, 0, 0) };
                barBg.Child = new Border { Height = 6, CornerRadius = new CornerRadius(3), HorizontalAlignment = HorizontalAlignment.Left, Width = Math.Max(4, (d.Pct / 100.0) * 240.0), Background = CaelestiaPalette.Brush(pal.Tertiary) };
                row.Children.Add(top); row.Children.Add(barBg);
                drivesStack.Children.Add(row);
            }

            lblPerfNetVal.Text = perf.NetConnected ? (string.IsNullOrEmpty(perf.WifiSsid) ? perf.NetAdapter : perf.WifiSsid) : "Disconnected";
            lblPerfNetSub.Text = "↓ " + perf.NetDownKbs.ToString("0.0", CultureInfo.InvariantCulture) + " KB/s   ↑ " + perf.NetUpKbs.ToString("0.0", CultureInfo.InvariantCulture) + " KB/s";
            float netMax = 128f;
            for (int i = 0; i < perf.NetDownHistory.Length; i++)
            {
                if (perf.NetDownHistory[i] > netMax) netMax = perf.NetDownHistory[i];
                if (perf.NetUpHistory[i] > netMax) netMax = perf.NetUpHistory[i];
            }
            sparkNetDownLine.Data = CaelestiaGeometry.CreateSparkline(perf.NetDownHistory, 240, 60, netMax, false);
            sparkNetUpLine.Data = CaelestiaGeometry.CreateSparkline(perf.NetUpHistory, 240, 60, netMax, false);

            lblPerfBattVal.Text = perf.HasBattery ? (perf.BatteryPct + "%") : "AC";
            lblPerfBattSub.Text = perf.HasBattery ? (perf.BatteryCharging ? "Charging" : (perf.BatteryRemainMin > 0 ? (perf.BatteryRemainMin + "m left") : "On battery")) : "Desktop AC";
            battTankFill.Height = Math.Max(8, (perf.BatteryPct / 100.0) * 90.0);
        }

        if (media != null)
        {
            if (media.ArtDataUrl != lastArtUrl)
            {
                lastArtUrl = media.ArtDataUrl ?? "";
                cachedArt = CaelestiaUiHelpers.DecodeDataUrl(lastArtUrl, 240);
            }
            if (cachedArt != null)
            {
                var ib = new ImageBrush(cachedArt) { Stretch = Stretch.UniformToFill };
                dashMediaCover.Fill = ib;
                mediaTabCoverBd.Background = ib;
                mediaTabCoverBd.Child = null;
            }
            else
            {
                dashMediaCover.Fill = CaelestiaPalette.Brush(pal.SurfaceContainerHighest);
                mediaTabCoverBd.Background = CaelestiaPalette.Brush(pal.SurfaceContainerHighest);
                mediaTabCoverBd.Child = CaelestiaIcons.MakeIcon("logo", CaelestiaPalette.Brush(pal.Primary), 46);
            }
            lblDashMediaTitle.Text = string.IsNullOrEmpty(media.Title) ? "No Media" : media.Title;
            lblDashMediaArtist.Text = string.IsNullOrEmpty(media.Artist) ? "Idle" : media.Artist;
            lblMediaTabTitle.Text = string.IsNullOrEmpty(media.Title) ? "Nothing Playing" : media.Title;
            lblMediaTabArtist.Text = string.IsNullOrEmpty(media.Artist) ? "Start Spotify, browser media, or VLC" : media.Artist;
            lblMediaTabAlbum.Text = media.Album ?? "";

            lastMediaDur = media.DurSec;
            double frac = media.DurSec > 0.5 ? Math.Max(0.0, Math.Min(1.0, media.PosSec / media.DurSec)) : 0.0;
            dashMediaArc.Data = CaelestiaGeometry.CreateArc(64, 64, 58, -180, Math.Max(4.0, frac * 180.0));
            lblMediaPos.Text = CaelestiaUiHelpers.FormatDuration(media.PosSec);
            lblMediaDur.Text = CaelestiaUiHelpers.FormatDuration(media.DurSec);
            double trackW = mediaSeekTrack.ActualWidth > 10 ? mediaSeekTrack.ActualWidth : 340;
            mediaSeekFill.Width = frac * trackW;

            string pIcon = media.Playing ? "pause" : "play";
            dashPlayBtnBd.Child = CaelestiaIcons.MakeIcon(pIcon, CaelestiaPalette.Brush(pal.OnPrimary), 16);
            mediaTabPlayBd.Child = CaelestiaIcons.MakeIcon(pIcon, CaelestiaPalette.Brush(pal.OnPrimary), 16);
            if (bongoCat != null) bongoCat.FeedAudio(lastAudioPeak, media.Playing);
        }
    }

    public void ApplyPalette(CaelestiaPalette p)
    {
        pal = p;
        Background = CaelestiaPalette.Brush(p.Surface);
        RefreshTabStyles();
        RebuildCalendarGrid();

        // Style cards inside dashPane
        for (int i = 0; i < dashPane.Children.Count; i++)
        {
            var bd = dashPane.Children[i] as Border;
            if (bd != null) bd.Background = CaelestiaPalette.Brush(p.SurfaceContainer);
        }
        solarIconBox.Background = CaelestiaPalette.Brush(p.PrimaryContainer);
        solarIconBox.Child = CaelestiaIcons.MakeIcon("sun", CaelestiaPalette.Brush(p.OnPrimaryContainer), 22);
        lblSolarPhase.Foreground = CaelestiaPalette.Brush(p.OnSurface);
        lblSolarSeason.Foreground = CaelestiaPalette.Brush(p.Primary);
        lblSolarDate.Foreground = CaelestiaPalette.Brush(p.OnSurfaceVariant);

        lblUserTitle.Foreground = CaelestiaPalette.Brush(p.OnSurface);
        lblUserHost.Foreground = CaelestiaPalette.Brush(p.OnSurfaceVariant);
        lblUserUptime.Foreground = CaelestiaPalette.Brush(p.Tertiary);

        lblClockH.Foreground = CaelestiaPalette.Brush(p.Secondary);
        lblClockM.Foreground = CaelestiaPalette.Brush(p.Secondary);
        lblCalHeader.Foreground = CaelestiaPalette.Brush(p.Primary);

        ringCpu.Stroke = CaelestiaPalette.Brush(p.Primary);
        ringRam.Stroke = CaelestiaPalette.Brush(p.Secondary);
        ringDisk.Stroke = CaelestiaPalette.Brush(p.Tertiary);
        lblRingCpu.Foreground = CaelestiaPalette.Brush(p.OnSurface);
        lblRingRam.Foreground = CaelestiaPalette.Brush(p.OnSurface);
        lblRingDisk.Foreground = CaelestiaPalette.Brush(p.OnSurface);

        dashMediaArc.Stroke = CaelestiaPalette.Brush(p.Primary);
        lblDashMediaTitle.Foreground = CaelestiaPalette.Brush(p.OnSurface);
        lblDashMediaArtist.Foreground = CaelestiaPalette.Brush(p.OnSurfaceVariant);
        dashPlayBtnBd.Background = CaelestiaPalette.Brush(p.Primary);

        // Media Tab
        if (mediaPane.Children.Count > 0 && mediaPane.Children[0] is Border)
            ((Border)mediaPane.Children[0]).Background = CaelestiaPalette.Brush(p.SurfaceContainer);
        lblMediaTabTitle.Foreground = CaelestiaPalette.Brush(p.OnSurface);
        lblMediaTabArtist.Foreground = CaelestiaPalette.Brush(p.Primary);
        lblMediaTabAlbum.Foreground = CaelestiaPalette.Brush(p.OnSurfaceVariant);
        mediaSeekTrack.Background = CaelestiaPalette.Brush(p.SurfaceContainerHighest);
        mediaSeekFill.Background = CaelestiaPalette.Brush(p.Primary);
        lblMediaPos.Foreground = CaelestiaPalette.Brush(p.OnSurfaceVariant);
        lblMediaDur.Foreground = CaelestiaPalette.Brush(p.OnSurfaceVariant);
        mediaTabPlayBd.Background = CaelestiaPalette.Brush(p.Primary);
        for (int i = 0; i < vizBars.Length; i++)
            vizBars[i].Fill = CaelestiaPalette.Brush(i % 2 == 0 ? p.Primary : p.Tertiary, 0.85);
        if (bongoCat != null) bongoCat.ApplyPalette(p);

        // Performance Tab
        for (int i = 0; i < perfPane.Children.Count; i++)
        {
            var g = perfPane.Children[i] as Grid;
            if (g == null) continue;
            for (int j = 0; j < g.Children.Count; j++)
            {
                var bd = g.Children[j] as Border;
                if (bd != null) bd.Background = CaelestiaPalette.Brush(p.SurfaceContainer);
            }
        }
        lblPerfCpuVal.Foreground = CaelestiaPalette.Brush(p.Primary);
        lblPerfCpuSub.Foreground = CaelestiaPalette.Brush(p.OnSurfaceVariant);
        sparkCpuLine.Stroke = CaelestiaPalette.Brush(p.Primary);
        sparkCpuFill.Fill = CaelestiaPalette.Brush(p.Primary, 0.18);

        lblPerfRamVal.Foreground = CaelestiaPalette.Brush(p.Secondary);
        lblPerfRamSub.Foreground = CaelestiaPalette.Brush(p.OnSurfaceVariant);
        sparkRamLine.Stroke = CaelestiaPalette.Brush(p.Secondary);
        sparkRamFill.Fill = CaelestiaPalette.Brush(p.Secondary, 0.18);

        lblPerfNetVal.Foreground = CaelestiaPalette.Brush(p.OnSurface);
        lblPerfNetSub.Foreground = CaelestiaPalette.Brush(p.Tertiary);
        sparkNetDownLine.Stroke = CaelestiaPalette.Brush(p.Primary);
        sparkNetUpLine.Stroke = CaelestiaPalette.Brush(p.Tertiary);

        lblPerfBattVal.Foreground = CaelestiaPalette.Brush(p.OnSurface);
        lblPerfBattSub.Foreground = CaelestiaPalette.Brush(p.OnSurfaceVariant);
        battTankFill.Background = CaelestiaPalette.Brush(p.Success);
    }

    public void StopAnimations()
    {
        if (bongoCat != null) bongoCat.Stop();
    }
}

sealed class CaelestiaLauncherDrawer : Border
{
    sealed class LauncherRowItem
    {
        public string Kind; // "calc", "app", "wall", "scheme", "cmd"
        public string Title;
        public string Subtitle;
        public string IconName;
        public WinAppEntry App;
        public SwitcherThemeItem Wall;
        public string Tag;
        public Color SwatchColor;
    }

    readonly ICaelestiaHostActions actions;
    readonly WinAppIndexer indexer;
    readonly List<LauncherRowItem> visibleRows = new List<LauncherRowItem>();
    readonly Dictionary<string, BitmapImage> thumbCache = new Dictionary<string, BitmapImage>(StringComparer.OrdinalIgnoreCase);

    CaelestiaPalette pal;
    int selectedIdx;
    string modePrefix = ""; // "", ">wall ", ">scheme ", ">"

    readonly StackPanel chipRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 10) };
    readonly ScrollViewer listScroll = new ScrollViewer { MaxHeight = 360, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    readonly StackPanel listStack = new StackPanel();
    readonly Border searchBarBd = new Border { CornerRadius = new CornerRadius(24), Padding = new Thickness(14, 10, 14, 10), Margin = new Thickness(0, 10, 0, 0) };
    readonly TextBox searchBox = new TextBox();
    readonly TextBlock placeholder = CaelestiaUiHelpers.MakeText("Type \">\" for commands, or math to calculate...", 13, Brushes.Gray, FontWeights.Normal);

    public CaelestiaLauncherDrawer(ICaelestiaHostActions actions, WinAppIndexer indexer)
    {
        this.actions = actions;
        this.indexer = indexer;
        this.pal = CaelestiaPalette.GetById("caelestia", System.Drawing.Color.Empty);

        Width = 600;
        Padding = new Thickness(16, 16, 16, 14);
        CornerRadius = new CornerRadius(28, 28, 0, 0);

        var root = new StackPanel { Orientation = Orientation.Vertical };
        BuildModeChips();
        listScroll.Content = listStack;

        var searchGrid = new Grid();
        searchGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        searchGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var searchIcon = CaelestiaIcons.MakeIcon("search", Brushes.White, 18);
        searchIcon.Margin = new Thickness(0, 0, 10, 0);

        searchBox.Background = Brushes.Transparent;
        searchBox.BorderThickness = new Thickness(0);
        searchBox.FontFamily = new FontFamily("Segoe UI");
        searchBox.FontSize = 14;
        searchBox.CaretBrush = Brushes.White;
        searchBox.VerticalContentAlignment = VerticalAlignment.Center;
        searchBox.TextChanged += delegate
        {
            placeholder.Visibility = string.IsNullOrEmpty(searchBox.Text) ? Visibility.Visible : Visibility.Collapsed;
            RebuildResults();
        };
        searchBox.PreviewKeyDown += OnSearchKeyDown;
        placeholder.IsHitTestVisible = false;
        placeholder.VerticalAlignment = VerticalAlignment.Center;

        var tbWrap = new Grid();
        tbWrap.Children.Add(placeholder);
        tbWrap.Children.Add(searchBox);

        Grid.SetColumn(searchIcon, 0); Grid.SetColumn(tbWrap, 1);
        searchGrid.Children.Add(searchIcon); searchGrid.Children.Add(tbWrap);
        searchBarBd.Child = searchGrid;

        root.Children.Add(chipRow);
        root.Children.Add(listScroll);
        root.Children.Add(searchBarBd);
        Child = root;

        ApplyPalette(pal);
    }

    void BuildModeChips()
    {
        string[,] chips = { { "Apps", "" }, { ">wall", ">wall " }, { ">scheme", ">scheme " }, { ">cmd", ">" } };
        for (int i = 0; i < 4; i++)
        {
            string lbl = chips[i, 0];
            string pfx = chips[i, 1];
            var txt = CaelestiaUiHelpers.MakeText(lbl, 11.5, Brushes.White, FontWeights.SemiBold);
            var bd = new Border
            {
                CornerRadius = new CornerRadius(12),
                Padding = new Thickness(12, 5, 12, 5),
                Margin = new Thickness(0, 0, 6, 0),
                Cursor = Cursors.Hand,
                Tag = pfx,
                Child = txt
            };
            bd.MouseLeftButtonDown += delegate
            {
                modePrefix = pfx;
                searchBox.Text = pfx;
                searchBox.CaretIndex = searchBox.Text.Length;
                FocusInput();
            };
            chipRow.Children.Add(bd);
        }
    }

    public void OnOpened()
    {
        indexer.EnsureIndexedAsync();
        modePrefix = "";
        searchBox.Text = "";
        RebuildResults();
        Dispatcher.BeginInvoke(DispatcherPriority.Input, (Action)delegate { FocusInput(); });
    }

    public void FocusInput()
    {
        searchBox.Focus();
        Keyboard.Focus(searchBox);
    }

    void OnSearchKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Down)
        {
            if (visibleRows.Count > 0) { selectedIdx = (selectedIdx + 1) % visibleRows.Count; RefreshRowSelection(); }
            e.Handled = true;
        }
        else if (e.Key == Key.Up)
        {
            if (visibleRows.Count > 0) { selectedIdx = (selectedIdx - 1 + visibleRows.Count) % visibleRows.Count; RefreshRowSelection(); }
            e.Handled = true;
        }
        else if (e.Key == Key.Enter)
        {
            ExecuteSelected();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            if (!string.IsNullOrEmpty(searchBox.Text))
                searchBox.Text = "";
            else
                actions.CloseAllDrawers();
            e.Handled = true;
        }
    }

    void RebuildResults()
    {
        visibleRows.Clear();
        string raw = searchBox.Text ?? "";
        string trimmed = raw.Trim();

        string calcRes;
        if (WinExpressionEvaluator.TryEvaluate(trimmed, out calcRes))
        {
            visibleRows.Add(new LauncherRowItem
            {
                Kind = "calc",
                Title = "= " + calcRes,
                Subtitle = "Press Enter to copy result to clipboard",
                IconName = "calc",
                Tag = calcRes
            });
        }

        if (trimmed.StartsWith(">wall", StringComparison.OrdinalIgnoreCase))
        {
            string q = trimmed.Length > 5 ? trimmed.Substring(5).Trim() : "";
            var walls = actions.GetWallpaperItems();
            for (int i = 0; i < walls.Count; i++)
            {
                var w = walls[i];
                if (!string.IsNullOrEmpty(q)
                    && w.Name.IndexOf(q, StringComparison.OrdinalIgnoreCase) < 0
                    && w.Id.IndexOf(q, StringComparison.OrdinalIgnoreCase) < 0)
                    continue;
                visibleRows.Add(new LauncherRowItem
                {
                    Kind = "wall",
                    Title = w.Name,
                    Subtitle = (w.IsNativeGl ? "Rust OpenGL" : "Web") + (string.Equals(w.Id, actions.GetActiveThemeId(), StringComparison.OrdinalIgnoreCase) ? " · Active" : ""),
                    Wall = w,
                    Tag = w.Id
                });
                if (visibleRows.Count >= 12) break;
            }
        }
        else if (trimmed.StartsWith(">scheme", StringComparison.OrdinalIgnoreCase))
        {
            string q = trimmed.Length > 7 ? trimmed.Substring(7).Trim() : "";
            string curScheme = actions.GetActiveSchemeId();
            for (int i = 0; i < CaelestiaPalette.SchemeIds.Length; i++)
            {
                string sid = CaelestiaPalette.SchemeIds[i];
                var p = CaelestiaPalette.GetById(sid, System.Drawing.Color.FromArgb(80, 180, 240));
                if (!string.IsNullOrEmpty(q) && p.Name.IndexOf(q, StringComparison.OrdinalIgnoreCase) < 0 && sid.IndexOf(q, StringComparison.OrdinalIgnoreCase) < 0)
                    continue;
                visibleRows.Add(new LauncherRowItem
                {
                    Kind = "scheme",
                    Title = p.Name,
                    Subtitle = string.Equals(sid, curScheme, StringComparison.OrdinalIgnoreCase) ? "Active M3 Scheme" : ("Switch shell palette to " + p.Name),
                    IconName = "palette",
                    Tag = sid,
                    SwatchColor = p.Primary
                });
            }
        }
        else if (trimmed.StartsWith(">"))
        {
            string q = trimmed.Substring(1).Trim().ToLowerInvariant();
            string[,] cmds = {
                { "wall", "Switch DiyarDesk wallpaper", "wallpaper" },
                { "scheme", "Change Material 3 colour scheme", "palette" },
                { "switcher", "Open floating theme carousel", "sparkles" },
                { "settings", "Open DiyarDesk settings", "settings" },
                { "awake", "Toggle Keep Awake (prevent sleep)", "coffee" },
                { "snip", "Open Windows Snipping Tool", "snip" },
                { "appbar", "Toggle Windows desktop space reserve", "layout" },
                { "hypr", "Toggle Hyprland Gaps Mode", "layout" },
                { "tile", "Toggle Hyprland Auto-Tile", "layout" },
                { "wseffect", "Cycle workspace switch animation", "sparkles" },
                { "reload", "Reload active wallpaper", "reboot" },
                { "lock", "Lock workstation", "lock" },
                { "sleep", "Suspend PC to sleep", "sleep" },
                { "logout", "Sign out of Windows session", "logout" },
                { "reboot", "Restart computer", "reboot" },
                { "shutdown", "Shut down computer", "shutdown" }
            };
            for (int i = 0; i < cmds.GetLength(0); i++)
            {
                if (!string.IsNullOrEmpty(q) && cmds[i, 0].IndexOf(q, StringComparison.OrdinalIgnoreCase) < 0
                    && cmds[i, 1].IndexOf(q, StringComparison.OrdinalIgnoreCase) < 0)
                    continue;
                visibleRows.Add(new LauncherRowItem
                {
                    Kind = "cmd",
                    Title = ">" + cmds[i, 0],
                    Subtitle = cmds[i, 1],
                    IconName = cmds[i, 2],
                    Tag = cmds[i, 0]
                });
            }
        }
        else
        {
            var apps = indexer.Search(trimmed, 10);
            for (int i = 0; i < apps.Count; i++)
            {
                visibleRows.Add(new LauncherRowItem
                {
                    Kind = "app",
                    Title = apps[i].Name,
                    Subtitle = apps[i].Subtitle,
                    IconName = "window",
                    App = apps[i]
                });
            }
        }

        selectedIdx = 0;
        RenderRows();
    }

    void RenderRows()
    {
        listStack.Children.Clear();
        for (int i = 0; i < visibleRows.Count; i++)
        {
            int idx = i;
            var item = visibleRows[i];
            var row = new Border
            {
                Height = 52,
                CornerRadius = new CornerRadius(14),
                Padding = new Thickness(12, 6, 12, 6),
                Margin = new Thickness(0, 0, 0, 4),
                Cursor = Cursors.Hand
            };
            var g = new Grid();
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            UIElement lead;
            if (item.Kind == "wall" && item.Wall != null)
            {
                var thumbBox = new Border { Width = 62, Height = 38, CornerRadius = new CornerRadius(9), Margin = new Thickness(0, 0, 12, 0), Background = CaelestiaPalette.Brush(pal.SurfaceContainerHigh) };
                string tp = ThemeThumbHelper.ResolveThumbPath(actions.GetPageDir(), item.Wall.Id, item.Wall.ThumbCss);
                BitmapImage bi = null;
                if (!string.IsNullOrEmpty(tp) && !thumbCache.TryGetValue(tp, out bi))
                {
                    bi = CaelestiaUiHelpers.LoadThumbFile(tp, 160);
                    thumbCache[tp] = bi;
                }
                if (bi != null) thumbBox.Background = new ImageBrush(bi) { Stretch = Stretch.UniformToFill };
                lead = thumbBox;
            }
            else if (item.Kind == "scheme")
            {
                lead = new Border
                {
                    Width = 34, Height = 34, CornerRadius = new CornerRadius(17),
                    Margin = new Thickness(0, 0, 12, 0),
                    Background = CaelestiaPalette.Brush(item.SwatchColor),
                    Child = CaelestiaIcons.MakeIcon("palette", CaelestiaPalette.Brush(pal.Surface), 16)
                };
            }
            else
            {
                lead = new Border
                {
                    Width = 34, Height = 34, CornerRadius = new CornerRadius(17),
                    Margin = new Thickness(0, 0, 12, 0),
                    Background = CaelestiaPalette.Brush(pal.SurfaceContainerHigh),
                    Child = CaelestiaIcons.MakeIcon(item.IconName, CaelestiaPalette.Brush(pal.Primary), 17)
                };
            }

            var txtStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            txtStack.Children.Add(CaelestiaUiHelpers.MakeText(item.Title, 13.5, CaelestiaPalette.Brush(pal.OnSurface), FontWeights.SemiBold));
            txtStack.Children.Add(CaelestiaUiHelpers.MakeText(item.Subtitle, 11, CaelestiaPalette.Brush(pal.OnSurfaceVariant), FontWeights.Normal));

            Grid.SetColumn(lead, 0); Grid.SetColumn(txtStack, 1);
            g.Children.Add(lead); g.Children.Add(txtStack);
            row.Child = g;

            row.MouseEnter += delegate { selectedIdx = idx; RefreshRowSelection(); };
            row.MouseLeftButtonDown += delegate { selectedIdx = idx; ExecuteSelected(); };
            listStack.Children.Add(row);
        }
        RefreshRowSelection();
    }

    void RefreshRowSelection()
    {
        for (int i = 0; i < listStack.Children.Count; i++)
        {
            var bd = listStack.Children[i] as Border;
            if (bd == null) continue;
            bool sel = i == selectedIdx;
            bd.Background = sel ? CaelestiaPalette.Brush(pal.PrimaryContainer, 0.72) : Brushes.Transparent;
        }
    }

    void ExecuteSelected()
    {
        if (selectedIdx < 0 || selectedIdx >= visibleRows.Count) return;
        var item = visibleRows[selectedIdx];
        if (item.Kind == "calc")
        {
            try { Clipboard.SetText(item.Tag); } catch { }
            actions.ShowToast("Calculator", "Copied " + item.Tag + " to clipboard", "calc");
            actions.CloseAllDrawers();
        }
        else if (item.Kind == "app" && item.App != null)
        {
            actions.CloseAllDrawers();
            WinAppIndexer.Launch(item.App);
        }
        else if (item.Kind == "wall")
        {
            actions.SwitchWallpaper(item.Tag);
            actions.ShowToast("Wallpaper", "Switched to " + item.Title, "wallpaper");
            actions.CloseAllDrawers();
        }
        else if (item.Kind == "scheme")
        {
            actions.SetColorScheme(item.Tag);
            actions.ShowToast("Colour Scheme", item.Title + " applied", "palette");
            actions.CloseAllDrawers();
        }
        else if (item.Kind == "cmd")
        {
            string cmd = item.Tag;
            if (cmd == "wall") { searchBox.Text = ">wall "; searchBox.CaretIndex = searchBox.Text.Length; return; }
            if (cmd == "scheme") { searchBox.Text = ">scheme "; searchBox.CaretIndex = searchBox.Text.Length; return; }
            actions.CloseAllDrawers();
            if (cmd == "switcher") actions.OpenThemeSwitcher();
            else if (cmd == "settings") actions.OpenSettings();
            else if (cmd == "awake") { bool next = !WinPowerActions.KeepAwakeActive; WinPowerActions.SetKeepAwake(next); actions.ShowToast("Keep Awake", next ? "Enabled" : "Disabled", "coffee"); }
            else if (cmd == "snip") WinPowerActions.OpenSnippingTool();
            else if (cmd == "appbar") actions.ToggleAppBar();
            else if (cmd == "hypr") actions.ToggleHyprGaps();
            else if (cmd == "tile") actions.ToggleHyprAutoTile();
            else if (cmd == "wseffect") actions.CycleWsTransition();
            else if (cmd == "reload") actions.ReloadWallpaper();
            else if (cmd == "lock") WinPowerActions.Lock();
            else if (cmd == "sleep") WinPowerActions.Sleep();
            else if (cmd == "logout") WinPowerActions.Logout();
            else if (cmd == "reboot") WinPowerActions.Reboot();
            else if (cmd == "shutdown") WinPowerActions.Shutdown();
        }
    }

    public void ApplyPalette(CaelestiaPalette p)
    {
        pal = p;
        Background = CaelestiaPalette.Brush(p.Surface);
        searchBarBd.Background = CaelestiaPalette.Brush(p.SurfaceContainerHigh);
        searchBox.Foreground = CaelestiaPalette.Brush(p.OnSurface);
        searchBox.CaretBrush = CaelestiaPalette.Brush(p.Primary);
        placeholder.Foreground = CaelestiaPalette.Brush(p.OnSurfaceVariant, 0.75);
        for (int i = 0; i < chipRow.Children.Count; i++)
        {
            var bd = chipRow.Children[i] as Border;
            if (bd == null) continue;
            bd.Background = CaelestiaPalette.Brush(p.SurfaceContainer);
            if (bd.Child is TextBlock) ((TextBlock)bd.Child).Foreground = CaelestiaPalette.Brush(p.OnSurfaceVariant);
        }
        RenderRows();
    }
}

sealed class CaelestiaSessionDrawer : Border
{
    readonly ICaelestiaHostActions actions;
    CaelestiaPalette pal;
    readonly List<Border> btnBorders = new List<Border>();
    readonly List<string> btnIcons = new List<string>();
    readonly TextBlock lblHint = CaelestiaUiHelpers.MakeText("Session", 11.5, Brushes.White, FontWeights.SemiBold);
    string armedAction = "";
    DateTime armedUntil = DateTime.MinValue;

    public CaelestiaSessionDrawer(ICaelestiaHostActions actions)
    {
        this.actions = actions;
        this.pal = CaelestiaPalette.GetById("caelestia", System.Drawing.Color.Empty);
        Padding = new Thickness(14);
        CornerRadius = new CornerRadius(28, 0, 0, 28);

        var stack = new StackPanel { Orientation = Orientation.Vertical, HorizontalAlignment = HorizontalAlignment.Center };
        lblHint.HorizontalAlignment = HorizontalAlignment.Center;
        lblHint.Margin = new Thickness(0, 0, 0, 10);
        stack.Children.Add(lblHint);

        AddSessionButton(stack, "lock", "Lock", false, delegate { actions.CloseAllDrawers(); WinPowerActions.Lock(); });
        AddSessionButton(stack, "logout", "Log Out", true, delegate { WinPowerActions.Logout(); });
        AddSessionButton(stack, "shutdown", "Shut Down", true, delegate { WinPowerActions.Shutdown(); });
        AddSessionButton(stack, "sleep", "Sleep", false, delegate { actions.CloseAllDrawers(); WinPowerActions.Sleep(); });
        AddSessionButton(stack, "reboot", "Reboot", true, delegate { WinPowerActions.Reboot(); });

        Child = stack;
        ApplyPalette(pal);
    }

    void AddSessionButton(StackPanel stack, string iconName, string label, bool confirmTwice, Action exec)
    {
        var bd = new Border
        {
            Width = 62, Height = 62,
            CornerRadius = new CornerRadius(31),
            Margin = new Thickness(0, 0, 0, 10),
            Cursor = Cursors.Hand
        };
        bd.MouseEnter += delegate
        {
            bd.CornerRadius = new CornerRadius(18);
            bd.Background = CaelestiaPalette.Brush(pal.PrimaryContainer);
            lblHint.Text = label;
        };
        bd.MouseLeave += delegate
        {
            bd.CornerRadius = new CornerRadius(31);
            bd.Background = CaelestiaPalette.Brush(pal.SurfaceContainerHigh);
            lblHint.Text = "Session";
        };
        bd.MouseLeftButtonDown += delegate(object s, MouseButtonEventArgs e)
        {
            e.Handled = true;
            if (confirmTwice && (armedAction != label || DateTime.UtcNow > armedUntil))
            {
                armedAction = label;
                armedUntil = DateTime.UtcNow.AddSeconds(4.0);
                bd.Background = CaelestiaPalette.Brush(pal.ErrorContainer);
                actions.ShowToast(label, "Click " + label + " again to confirm", iconName);
                return;
            }
            armedAction = "";
            actions.CloseAllDrawers();
            exec();
        };
        btnBorders.Add(bd);
        btnIcons.Add(iconName);
        stack.Children.Add(bd);
    }

    public void ApplyPalette(CaelestiaPalette p)
    {
        pal = p;
        Background = CaelestiaPalette.Brush(p.Surface);
        lblHint.Foreground = CaelestiaPalette.Brush(p.OnSurfaceVariant);
        for (int i = 0; i < btnBorders.Count; i++)
        {
            btnBorders[i].Background = CaelestiaPalette.Brush(p.SurfaceContainerHigh);
            Color ic = (btnIcons[i] == "shutdown") ? p.Error : p.OnSurface;
            btnBorders[i].Child = CaelestiaIcons.MakeIcon(btnIcons[i], CaelestiaPalette.Brush(ic), 26);
        }
    }
}

sealed class CaelestiaOsdDrawer : Border
{
    readonly WinAudioController audio;
    readonly WinBrightnessController brightness;
    readonly Action onUserInteract;
    CaelestiaPalette pal;

    readonly TextBlock lblSpkPct = new TextBlock { FontSize = 10, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 0, 0, 5) };
    readonly Border spkTrack = new Border { Width = 32, Height = 152, CornerRadius = new CornerRadius(16), ClipToBounds = true, Cursor = Cursors.Hand };
    readonly Border spkFill = new Border { VerticalAlignment = VerticalAlignment.Bottom, CornerRadius = new CornerRadius(14) };
    readonly Border spkIconWrap = new Border { Width = 32, Height = 26, Cursor = Cursors.Hand, Margin = new Thickness(0, 6, 0, 0) };

    readonly TextBlock lblMicPct = new TextBlock { FontSize = 10, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 0, 0, 5) };
    readonly Border micTrack = new Border { Width = 32, Height = 152, CornerRadius = new CornerRadius(16), ClipToBounds = true, Cursor = Cursors.Hand };
    readonly Border micFill = new Border { VerticalAlignment = VerticalAlignment.Bottom, CornerRadius = new CornerRadius(14) };
    readonly Border micIconWrap = new Border { Width = 32, Height = 26, Cursor = Cursors.Hand, Margin = new Thickness(0, 6, 0, 0) };

    readonly StackPanel briCol = new StackPanel { Orientation = Orientation.Vertical, Margin = new Thickness(10, 0, 0, 0) };
    readonly TextBlock lblBriPct = new TextBlock { FontSize = 10, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 0, 0, 5) };
    readonly Border briTrack = new Border { Width = 32, Height = 152, CornerRadius = new CornerRadius(16), ClipToBounds = true, Cursor = Cursors.Hand };
    readonly Border briFill = new Border { VerticalAlignment = VerticalAlignment.Bottom, CornerRadius = new CornerRadius(14) };
    readonly Border briIconWrap = new Border { Width = 32, Height = 26, Margin = new Thickness(0, 6, 0, 0) };

    bool dragSpk, dragMic, dragBri;

    public bool IsInteracting { get { return dragSpk || dragMic || dragBri || IsMouseOver; } }

    public CaelestiaOsdDrawer(WinAudioController audio, WinBrightnessController brightness, Action onUserInteract)
    {
        this.audio = audio;
        this.brightness = brightness;
        this.onUserInteract = onUserInteract;
        this.pal = CaelestiaPalette.GetById("caelestia", System.Drawing.Color.Empty);

        Padding = new Thickness(14);
        CornerRadius = new CornerRadius(26, 0, 0, 26);

        var row = new StackPanel { Orientation = Orientation.Horizontal };
        spkTrack.Child = spkFill;
        micTrack.Child = micFill;
        briTrack.Child = briFill;

        var spkCol = new StackPanel { Orientation = Orientation.Vertical };
        spkCol.Children.Add(lblSpkPct); spkCol.Children.Add(spkTrack); spkCol.Children.Add(spkIconWrap);

        var micCol = new StackPanel { Orientation = Orientation.Vertical, Margin = new Thickness(10, 0, 0, 0) };
        micCol.Children.Add(lblMicPct); micCol.Children.Add(micTrack); micCol.Children.Add(micIconWrap);

        briCol.Children.Add(lblBriPct); briCol.Children.Add(briTrack); briCol.Children.Add(briIconWrap);
        briCol.Visibility = brightness.Supported ? Visibility.Visible : Visibility.Collapsed;

        row.Children.Add(spkCol); row.Children.Add(micCol); row.Children.Add(briCol);
        Child = row;

        MouseEnter += delegate { if (onUserInteract != null) onUserInteract(); };
        MouseMove += delegate { if (onUserInteract != null) onUserInteract(); };

        WireVerticalDrag(spkTrack, delegate(bool d) { dragSpk = d; }, delegate(float v)
        {
            audio.SetSpeakerVolume(v);
            UpdateSpeakerVisual(v, false);
            if (onUserInteract != null) onUserInteract();
        }, delegate
        {
            float cur = 0.5f; bool cm = false;
            audio.GetSpeaker(out cur, out cm);
            return cur;
        });
        WireVerticalDrag(micTrack, delegate(bool d) { dragMic = d; }, delegate(float v)
        {
            audio.SetMicVolume(v);
            UpdateMicVisual(v, false);
            if (onUserInteract != null) onUserInteract();
        }, delegate
        {
            float cur = 0.5f; bool cm = false;
            audio.GetMic(out cur, out cm);
            return cur;
        });
        WireVerticalDrag(briTrack, delegate(bool d) { dragBri = d; }, delegate(float v)
        {
            int bv = (int)Math.Round(v * 100f);
            brightness.SetBrightness(bv);
            UpdateBriVisual(bv);
            if (onUserInteract != null) onUserInteract();
        }, delegate
        {
            return brightness.GetBrightness() / 100f;
        });

        spkIconWrap.MouseLeftButtonDown += delegate(object s, MouseButtonEventArgs e)
        {
            e.Handled = true;
            float v; bool m;
            if (audio.GetSpeaker(out v, out m))
            {
                audio.SetSpeakerMuted(!m);
                UpdateSpeakerVisual(v, !m);
            }
            if (onUserInteract != null) onUserInteract();
        };
        micIconWrap.MouseLeftButtonDown += delegate(object s, MouseButtonEventArgs e)
        {
            e.Handled = true;
            float v; bool m;
            if (audio.GetMic(out v, out m))
            {
                audio.SetMicMuted(!m);
                UpdateMicVisual(v, !m);
            }
            if (onUserInteract != null) onUserInteract();
        };

        ApplyPalette(pal);
        RefreshValues();
    }

    static void WireVerticalDrag(Border track, Action<bool> setDrag, Action<float> onVal, Func<float> getCurrent)
    {
        Action<MouseEventArgs> applyPt = delegate(MouseEventArgs e)
        {
            double h = track.ActualHeight > 1.0 ? track.ActualHeight : 152.0;
            double y = e.GetPosition(track).Y;
            float val = (float)Math.Max(0.0, Math.Min(1.0, 1.0 - (y / h)));
            onVal(val);
        };
        track.MouseLeftButtonDown += delegate(object s, MouseButtonEventArgs e)
        {
            e.Handled = true;
            setDrag(true);
            track.CaptureMouse();
            applyPt(e);
        };
        track.MouseMove += delegate(object s, MouseEventArgs e)
        {
            if (track.IsMouseCaptured)
            {
                e.Handled = true;
                applyPt(e);
            }
        };
        track.MouseLeftButtonUp += delegate(object s, MouseButtonEventArgs e)
        {
            e.Handled = true;
            setDrag(false);
            if (track.IsMouseCaptured) track.ReleaseMouseCapture();
        };
        track.LostMouseCapture += delegate
        {
            setDrag(false);
        };
        track.MouseWheel += delegate(object s, MouseWheelEventArgs e)
        {
            e.Handled = true;
            float cur = getCurrent != null ? getCurrent() : 0.5f;
            float next = (float)Math.Max(0.0, Math.Min(1.0, cur + (e.Delta > 0 ? 0.05f : -0.05f)));
            onVal(next);
        };
    }

    void UpdateSpeakerVisual(float sv, bool sm)
    {
        double h = spkTrack.ActualHeight > 1.0 ? spkTrack.ActualHeight : 152.0;
        spkFill.Height = Math.Max(8, (sm ? 0f : sv) * h);
        lblSpkPct.Text = sm ? "Mute" : (((int)Math.Round(sv * 100f)) + "%");
        spkIconWrap.Child = CaelestiaIcons.MakeIcon(sm || sv < 0.01f ? "volume_mute" : (sv < 0.45f ? "volume_low" : "volume_high"),
            CaelestiaPalette.Brush(sm ? pal.Error : pal.OnSurface), 18);
    }

    void UpdateMicVisual(float mv, bool mm)
    {
        double h = micTrack.ActualHeight > 1.0 ? micTrack.ActualHeight : 152.0;
        micFill.Height = Math.Max(8, (mm ? 0f : mv) * h);
        lblMicPct.Text = mm ? "Mute" : (((int)Math.Round(mv * 100f)) + "%");
        micIconWrap.Child = CaelestiaIcons.MakeIcon(mm ? "mic_off" : "mic",
            CaelestiaPalette.Brush(mm ? pal.Error : pal.OnSurface), 18);
    }

    void UpdateBriVisual(int bv)
    {
        double h = briTrack.ActualHeight > 1.0 ? briTrack.ActualHeight : 152.0;
        briFill.Height = Math.Max(8, (Math.Max(0, Math.Min(100, bv)) / 100.0) * h);
        lblBriPct.Text = bv + "%";
        briIconWrap.Child = CaelestiaIcons.MakeIcon("sun", CaelestiaPalette.Brush(pal.OnSurface), 18);
    }

    public void RefreshValues()
    {
        float sv; bool sm;
        if (!dragSpk && audio.GetSpeaker(out sv, out sm)) UpdateSpeakerVisual(sv, sm);
        float mv; bool mm;
        if (!dragMic && audio.GetMic(out mv, out mm)) UpdateMicVisual(mv, mm);
        if (!dragBri && brightness.Supported) UpdateBriVisual(brightness.GetBrightness());
    }

    public void ApplyPalette(CaelestiaPalette p)
    {
        pal = p;
        Background = CaelestiaPalette.Brush(p.Surface);
        lblSpkPct.Foreground = CaelestiaPalette.Brush(p.Primary);
        lblMicPct.Foreground = CaelestiaPalette.Brush(p.Secondary);
        lblBriPct.Foreground = CaelestiaPalette.Brush(p.Tertiary);
        spkTrack.Background = CaelestiaPalette.Brush(p.SurfaceContainerHighest);
        micTrack.Background = CaelestiaPalette.Brush(p.SurfaceContainerHighest);
        briTrack.Background = CaelestiaPalette.Brush(p.SurfaceContainerHighest);
        spkFill.Background = CaelestiaPalette.Brush(p.Primary);
        micFill.Background = CaelestiaPalette.Brush(p.Secondary);
        briFill.Background = CaelestiaPalette.Brush(p.Tertiary);
        RefreshValues();
    }
}

sealed class CaelestiaUtilitiesDrawer : Border
{
    readonly ICaelestiaHostActions actions;
    readonly WinAudioController audio;
    readonly WinPerformanceMonitor perf;
    CaelestiaPalette pal;

    Border awakeCard, taskbarCard, hyprCard, wifiCard, captureCard, togglesCard;
    Border awakePill, taskbarPill, hyprPill, wifiBadge, wifiIconHost;
    Border btnHyprTile, btnOutMinus, btnOutPlus, btnInMinus, btnInPlus, btnWsFx;
    TextBlock lblAwakeTitle, lblAwakeState, lblTaskbarTitle, lblTaskbarState, lblHyprTitle, lblHyprState;
    TextBlock lblHyprTile, lblOutGap, lblInGap, lblWsFx;
    TextBlock lblWifiTitle, lblWifiState, lblWifiBadge;
    readonly Border[] toggleBtns = new Border[8];
    readonly TextBlock[] toggleLabels = new TextBlock[8];

    public CaelestiaUtilitiesDrawer(ICaelestiaHostActions actions, WinAudioController audio, WinPerformanceMonitor perf)
    {
        this.actions = actions;
        this.audio = audio;
        this.perf = perf;
        this.pal = CaelestiaPalette.GetById("caelestia", System.Drawing.Color.Empty);

        Width = 340;
        Padding = new Thickness(14);
        CornerRadius = new CornerRadius(0, 26, 26, 0);

        var root = new StackPanel { Orientation = Orientation.Vertical };

        // 1. Keep Awake Card
        awakeCard = new Border { CornerRadius = new CornerRadius(18), Padding = new Thickness(12), Margin = new Thickness(0, 0, 0, 10), Cursor = Cursors.Hand };
        var awGrid = new Grid();
        awGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        awGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        awGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var awIcon = CaelestiaIcons.MakeIcon("coffee", Brushes.White, 20);
        awIcon.Margin = new Thickness(0, 0, 10, 0);
        var awTxt = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        lblAwakeTitle = CaelestiaUiHelpers.MakeText("Keep Awake", 13, Brushes.White, FontWeights.SemiBold);
        lblAwakeState = CaelestiaUiHelpers.MakeText("Off · Standard sleep", 11, Brushes.Gray, FontWeights.Normal);
        awTxt.Children.Add(lblAwakeTitle); awTxt.Children.Add(lblAwakeState);
        awakePill = new Border { Width = 44, Height = 24, CornerRadius = new CornerRadius(12), VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(awIcon, 0); Grid.SetColumn(awTxt, 1); Grid.SetColumn(awakePill, 2);
        awGrid.Children.Add(awIcon); awGrid.Children.Add(awTxt); awGrid.Children.Add(awakePill);
        awakeCard.Child = awGrid;
        awakeCard.MouseLeftButtonDown += delegate(object s, MouseButtonEventArgs e)
        {
            e.Handled = true;
            bool next = !WinPowerActions.KeepAwakeActive;
            WinPowerActions.SetKeepAwake(next);
            RefreshState();
            actions.ShowToast("Keep Awake", next ? "Display & system stay awake" : "Default power policy restored", "coffee");
        };

        // 2. Hide Windows Taskbar Card
        taskbarCard = new Border { CornerRadius = new CornerRadius(18), Padding = new Thickness(12), Margin = new Thickness(0, 0, 0, 10), Cursor = Cursors.Hand };
        var tbGrid = new Grid();
        tbGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        tbGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        tbGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var tbIcon = CaelestiaIcons.MakeIcon("window", Brushes.White, 20);
        tbIcon.Margin = new Thickness(0, 0, 10, 0);
        var tbTxt = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        lblTaskbarTitle = CaelestiaUiHelpers.MakeText("Hide Windows Taskbar", 13, Brushes.White, FontWeights.SemiBold);
        lblTaskbarState = CaelestiaUiHelpers.MakeText("Visible · Auto-restores on exit", 11, Brushes.Gray, FontWeights.Normal);
        tbTxt.Children.Add(lblTaskbarTitle); tbTxt.Children.Add(lblTaskbarState);
        taskbarPill = new Border { Width = 44, Height = 24, CornerRadius = new CornerRadius(12), VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(tbIcon, 0); Grid.SetColumn(tbTxt, 1); Grid.SetColumn(taskbarPill, 2);
        tbGrid.Children.Add(tbIcon); tbGrid.Children.Add(tbTxt); tbGrid.Children.Add(taskbarPill);
        taskbarCard.Child = tbGrid;
        taskbarCard.MouseLeftButtonDown += delegate(object s, MouseButtonEventArgs e)
        {
            e.Handled = true;
            actions.ToggleHideTaskbar();
            RefreshState();
        };

        // 2b. Hyprland Gaps & Transitions Card
        hyprCard = new Border { CornerRadius = new CornerRadius(18), Padding = new Thickness(12), Margin = new Thickness(0, 0, 0, 10) };
        var hyRoot = new StackPanel { Orientation = Orientation.Vertical };
        var hyTop = new Grid { Cursor = Cursors.Hand };
        hyTop.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        hyTop.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        hyTop.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var hyIcon = CaelestiaIcons.MakeIcon("layout", Brushes.White, 20);
        hyIcon.Margin = new Thickness(0, 0, 10, 0);
        var hyTxt = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        lblHyprTitle = CaelestiaUiHelpers.MakeText("Hyprland Mode", 13, Brushes.White, FontWeights.SemiBold);
        lblHyprState = CaelestiaUiHelpers.MakeText("Off · Standard windows", 11, Brushes.Gray, FontWeights.Normal);
        hyTxt.Children.Add(lblHyprTitle); hyTxt.Children.Add(lblHyprState);
        hyprPill = new Border { Width = 44, Height = 24, CornerRadius = new CornerRadius(12), VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(hyIcon, 0); Grid.SetColumn(hyTxt, 1); Grid.SetColumn(hyprPill, 2);
        hyTop.Children.Add(hyIcon); hyTop.Children.Add(hyTxt); hyTop.Children.Add(hyprPill);
        hyTop.MouseLeftButtonDown += delegate(object s, MouseButtonEventArgs e)
        {
            e.Handled = true;
            actions.ToggleHyprGaps();
            RefreshState();
        };

        var hyControls = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 9, 0, 0) };
        btnHyprTile = MakeCompactChip("Tile", out lblHyprTile, delegate { actions.ToggleHyprAutoTile(); RefreshState(); });
        btnHyprTile.ToolTip = "Auto-Tile Windows";
        btnHyprTile.Margin = new Thickness(0, 0, 5, 0);

        btnOutMinus = MakeMiniBtn("-", delegate { actions.StepHyprOuterGap(-4); RefreshState(); });
        lblOutGap = CaelestiaUiHelpers.MakeText("O:14", 10.5, Brushes.White, FontWeights.SemiBold);
        lblOutGap.VerticalAlignment = VerticalAlignment.Center;
        lblOutGap.Margin = new Thickness(4, 0, 4, 0);
        btnOutPlus = MakeMiniBtn("+", delegate { actions.StepHyprOuterGap(4); RefreshState(); });
        btnOutPlus.Margin = new Thickness(0, 0, 6, 0);

        btnInMinus = MakeMiniBtn("-", delegate { actions.StepHyprInnerGap(-2); RefreshState(); });
        lblInGap = CaelestiaUiHelpers.MakeText("I:10", 10.5, Brushes.White, FontWeights.SemiBold);
        lblInGap.VerticalAlignment = VerticalAlignment.Center;
        lblInGap.Margin = new Thickness(4, 0, 4, 0);
        btnInPlus = MakeMiniBtn("+", delegate { actions.StepHyprInnerGap(2); RefreshState(); });
        btnInPlus.Margin = new Thickness(0, 0, 6, 0);

        btnWsFx = MakeCompactChip("Slide", out lblWsFx, delegate { actions.CycleWsTransition(); RefreshState(); });
        btnWsFx.ToolTip = "Workspace switch animation";

        hyControls.Children.Add(btnHyprTile);
        hyControls.Children.Add(btnOutMinus);
        hyControls.Children.Add(lblOutGap);
        hyControls.Children.Add(btnOutPlus);
        hyControls.Children.Add(btnInMinus);
        hyControls.Children.Add(lblInGap);
        hyControls.Children.Add(btnInPlus);
        hyControls.Children.Add(btnWsFx);
        hyRoot.Children.Add(hyTop);
        hyRoot.Children.Add(hyControls);
        hyprCard.Child = hyRoot;

        // 3. Connected Wi-Fi / Network Card
        wifiCard = new Border { CornerRadius = new CornerRadius(18), Padding = new Thickness(12), Margin = new Thickness(0, 0, 0, 10), Cursor = Cursors.Hand };
        var wfGrid = new Grid();
        wfGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        wfGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        wfGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        wifiIconHost = new Border { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) };
        var wfTxt = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        lblWifiTitle = CaelestiaUiHelpers.MakeText("Wi-Fi", 13, Brushes.White, FontWeights.SemiBold);
        lblWifiState = CaelestiaUiHelpers.MakeText("Checking network...", 11, Brushes.Gray, FontWeights.Normal);
        wfTxt.Children.Add(lblWifiTitle); wfTxt.Children.Add(lblWifiState);
        wifiBadge = new Border { CornerRadius = new CornerRadius(11), Padding = new Thickness(9, 4, 9, 4), VerticalAlignment = VerticalAlignment.Center };
        lblWifiBadge = CaelestiaUiHelpers.MakeText("--", 11, Brushes.White, FontWeights.Bold);
        wifiBadge.Child = lblWifiBadge;
        Grid.SetColumn(wifiIconHost, 0); Grid.SetColumn(wfTxt, 1); Grid.SetColumn(wifiBadge, 2);
        wfGrid.Children.Add(wifiIconHost); wfGrid.Children.Add(wfTxt); wfGrid.Children.Add(wifiBadge);
        wifiCard.Child = wfGrid;
        wifiCard.MouseLeftButtonDown += delegate(object s, MouseButtonEventArgs e)
        {
            e.Handled = true;
            actions.CloseAllDrawers();
            WinPowerActions.OpenWifiSettings();
        };

        // 2. Screen Capture Card
        captureCard = new Border { CornerRadius = new CornerRadius(18), Padding = new Thickness(12), Margin = new Thickness(0, 0, 0, 10) };
        var capRow = new Grid();
        capRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        capRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var btnSnip = MakeActionTile("snip", "Snip Region", delegate { actions.CloseAllDrawers(); WinPowerActions.OpenSnippingTool(); });
        btnSnip.Margin = new Thickness(0, 0, 6, 0);
        var btnFull = MakeActionTile("camera", "Full Capture", delegate
        {
            actions.CloseAllDrawers();
            string path;
            if (WinPowerActions.CaptureFullScreen(out path))
                actions.ShowToast("Screenshot Saved", System.IO.Path.GetFileName(path) + " (copied)", "camera");
        });
        Grid.SetColumn(btnSnip, 0); Grid.SetColumn(btnFull, 1);
        capRow.Children.Add(btnSnip); capRow.Children.Add(btnFull);
        captureCard.Child = capRow;

        // 3. Quick Toggles 2x4 Grid
        togglesCard = new Border { CornerRadius = new CornerRadius(18), Padding = new Thickness(10) };
        var tg = new Grid();
        for (int c = 0; c < 4; c++) tg.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        for (int r = 0; r < 2; r++) tg.RowDefinitions.Add(new RowDefinition { Height = new GridLength(56) });

        string[,] defs = {
            { "layout", "AppBar" },
            { "volume_mute", "Mute" },
            { "pause", "Pause WP" },
            { "sparkles", "Eco" },
            { "wallpaper", "Carousel" },
            { "palette", "Scheme" },
            { "settings", "Settings" },
            { "close", "Hide Shell" }
        };
        for (int i = 0; i < 8; i++)
        {
            int idx = i;
            var bd = new Border { CornerRadius = new CornerRadius(14), Margin = new Thickness(3), Cursor = Cursors.Hand, Padding = new Thickness(4) };
            var st = new StackPanel { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center };
            var ic = CaelestiaIcons.MakeIcon(defs[i, 0], Brushes.White, 17);
            var lb = CaelestiaUiHelpers.MakeText(defs[i, 1], 10, Brushes.White, FontWeights.SemiBold);
            lb.HorizontalAlignment = HorizontalAlignment.Center;
            lb.Margin = new Thickness(0, 4, 0, 0);
            st.Children.Add(ic); st.Children.Add(lb);
            bd.Child = st;
            bd.MouseLeftButtonDown += delegate { HandleToggleClick(idx); };
            Grid.SetRow(bd, i / 4); Grid.SetColumn(bd, i % 4);
            tg.Children.Add(bd);
            toggleBtns[i] = bd;
            toggleLabels[i] = lb;
        }
        togglesCard.Child = tg;

        root.Children.Add(awakeCard);
        root.Children.Add(taskbarCard);
        root.Children.Add(hyprCard);
        root.Children.Add(wifiCard);
        root.Children.Add(captureCard);
        root.Children.Add(togglesCard);
        Child = root;
        ApplyPalette(pal);
    }

    Border MakeCompactChip(string text, out TextBlock lbl, Action onClick)
    {
        lbl = CaelestiaUiHelpers.MakeText(text, 10.5, Brushes.White, FontWeights.SemiBold);
        var bd = new Border { CornerRadius = new CornerRadius(9), Padding = new Thickness(7, 4, 7, 4), Cursor = Cursors.Hand, Child = lbl };
        bd.MouseLeftButtonDown += delegate(object s, MouseButtonEventArgs e) { e.Handled = true; onClick(); };
        return bd;
    }

    Border MakeMiniBtn(string text, Action onClick)
    {
        var tx = CaelestiaUiHelpers.MakeText(text, 11, Brushes.White, FontWeights.Bold);
        tx.HorizontalAlignment = HorizontalAlignment.Center;
        tx.VerticalAlignment = VerticalAlignment.Center;
        var bd = new Border { Width = 20, Height = 22, CornerRadius = new CornerRadius(7), Cursor = Cursors.Hand, Child = tx };
        bd.MouseLeftButtonDown += delegate(object s, MouseButtonEventArgs e) { e.Handled = true; onClick(); };
        return bd;
    }

    static string FormatWsFxShort(string id)
    {
        string k = (id ?? "slide").Trim().ToLowerInvariant();
        if (k == "slidevert") return "Vert";
        if (k == "zoom") return "Zoom";
        if (k == "fade") return "Fade";
        if (k == "off") return "Off";
        return "Slide";
    }

    Border MakeActionTile(string icon, string label, Action onClick)
    {
        var bd = new Border { CornerRadius = new CornerRadius(12), Padding = new Thickness(10, 8, 10, 8), Cursor = Cursors.Hand };
        var st = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
        var ic = CaelestiaIcons.MakeIcon(icon, CaelestiaPalette.Brush(pal.Primary), 16);
        ic.Margin = new Thickness(0, 0, 8, 0);
        var tx = CaelestiaUiHelpers.MakeText(label, 12, CaelestiaPalette.Brush(pal.OnSurface), FontWeights.SemiBold);
        st.Children.Add(ic); st.Children.Add(tx);
        bd.Child = st;
        bd.MouseLeftButtonDown += delegate { onClick(); };
        return bd;
    }

    void HandleToggleClick(int idx)
    {
        if (idx == 0) actions.ToggleAppBar();
        else if (idx == 1)
        {
            float v; bool m;
            if (audio.GetSpeaker(out v, out m)) audio.SetSpeakerMuted(!m);
        }
        else if (idx == 2) actions.ToggleWallpaperPause();
        else if (idx == 3) actions.ToggleLowMode();
        else if (idx == 4) { actions.CloseAllDrawers(); actions.OpenThemeSwitcher(); }
        else if (idx == 5) actions.CycleColorScheme();
        else if (idx == 6) { actions.CloseAllDrawers(); actions.OpenSettings(); }
        else if (idx == 7) actions.HideShell();
        RefreshState();
    }

    public void RefreshState()
    {
        bool aw = WinPowerActions.KeepAwakeActive;
        if (aw)
        {
            TimeSpan d = DateTime.UtcNow - WinPowerActions.KeepAwakeSinceUtc;
            lblAwakeState.Text = "Active (" + ((int)d.TotalMinutes) + "m " + d.Seconds + "s)";
            awakePill.Background = CaelestiaPalette.Brush(pal.Primary);
        }
        else
        {
            lblAwakeState.Text = "Off · Standard sleep";
            awakePill.Background = CaelestiaPalette.Brush(pal.SurfaceContainerHighest);
        }

        bool tbHidden = actions.IsHideTaskbarEnabled();
        lblTaskbarState.Text = tbHidden ? "Hidden · Fullscreen Caelestia" : "Visible · Auto-restores on exit";
        taskbarPill.Background = CaelestiaPalette.Brush(tbHidden ? pal.Primary : pal.SurfaceContainerHighest);

        bool hyOn = actions.GetHyprGaps();
        bool hyTile = actions.GetHyprAutoTile();
        int og = actions.GetHyprOuterGap();
        int ig = actions.GetHyprInnerGap();
        string fx = FormatWsFxShort(actions.GetWsTransition());
        lblHyprState.Text = hyOn ? ("Outer " + og + "px · Inner " + ig + "px · " + fx) : ("Off · Effect: " + fx);
        hyprPill.Background = CaelestiaPalette.Brush(hyOn ? pal.Primary : pal.SurfaceContainerHighest);
        btnHyprTile.Background = CaelestiaPalette.Brush(hyTile ? pal.PrimaryContainer : pal.SurfaceContainerHigh);
        lblHyprTile.Foreground = CaelestiaPalette.Brush(hyTile ? pal.OnPrimaryContainer : pal.OnSurfaceVariant);
        lblOutGap.Text = "O:" + og;
        lblInGap.Text = "I:" + ig;
        lblWsFx.Text = fx;
        btnWsFx.Background = CaelestiaPalette.Brush(fx != "Off" ? pal.SecondaryContainer : pal.SurfaceContainerHigh);
        lblWsFx.Foreground = CaelestiaPalette.Brush(fx != "Off" ? pal.OnSurface : pal.OnSurfaceVariant);

        if (perf != null && wifiIconHost != null)
        {
            wifiIconHost.Child = CaelestiaIcons.MakeIcon(
                perf.IsWifi ? "wifi" : "ethernet",
                CaelestiaPalette.Brush(perf.NetConnected ? pal.Secondary : pal.Outline), 20);
            if (!perf.NetConnected)
            {
                lblWifiTitle.Text = "Disconnected";
                lblWifiState.Text = "No active Wi-Fi or Ethernet";
                lblWifiBadge.Text = "OFF";
                wifiBadge.Background = CaelestiaPalette.Brush(pal.SurfaceContainerHighest);
                lblWifiBadge.Foreground = CaelestiaPalette.Brush(pal.OnSurfaceVariant);
            }
            else if (perf.IsWifi)
            {
                string ssid = !string.IsNullOrEmpty(perf.WifiSsid) ? perf.WifiSsid : perf.NetAdapter;
                lblWifiTitle.Text = ssid;
                string meta = "Wi-Fi";
                if (perf.WifiSignalPct > 0) meta += " · " + perf.WifiSignalPct + "%";
                if (!string.IsNullOrEmpty(perf.WifiBand)) meta += " · " + perf.WifiBand;
                if (!string.IsNullOrEmpty(perf.NetIp)) meta += " · " + perf.NetIp;
                lblWifiState.Text = meta;
                lblWifiBadge.Text = perf.WifiSignalPct > 0 ? (perf.WifiSignalPct + "%") : "Wi-Fi";
                wifiBadge.Background = CaelestiaPalette.Brush(pal.PrimaryContainer);
                lblWifiBadge.Foreground = CaelestiaPalette.Brush(pal.OnPrimaryContainer);
            }
            else
            {
                lblWifiTitle.Text = perf.NetAdapter;
                lblWifiState.Text = "Ethernet · " + (string.IsNullOrEmpty(perf.NetIp) ? "Connected" : perf.NetIp);
                lblWifiBadge.Text = "LAN";
                wifiBadge.Background = CaelestiaPalette.Brush(pal.SecondaryContainer);
                lblWifiBadge.Foreground = CaelestiaPalette.Brush(pal.OnSurface);
            }
        }

        float sv; bool sm = false;
        audio.GetSpeaker(out sv, out sm);
        bool[] states = { actions.IsAppBarEnabled(), sm, actions.IsWallpaperPaused(), actions.IsLowMode(), false, false, false, false };
        for (int i = 0; i < 8; i++)
        {
            bool on = states[i];
            toggleBtns[i].Background = on ? CaelestiaPalette.Brush(pal.PrimaryContainer) : CaelestiaPalette.Brush(pal.SurfaceContainerHigh);
            toggleLabels[i].Foreground = on ? CaelestiaPalette.Brush(pal.OnPrimaryContainer) : CaelestiaPalette.Brush(pal.OnSurfaceVariant);
        }
    }

    public void ApplyPalette(CaelestiaPalette p)
    {
        pal = p;
        Background = CaelestiaPalette.Brush(p.Surface);
        awakeCard.Background = CaelestiaPalette.Brush(p.SurfaceContainer);
        taskbarCard.Background = CaelestiaPalette.Brush(p.SurfaceContainer);
        hyprCard.Background = CaelestiaPalette.Brush(p.SurfaceContainer);
        wifiCard.Background = CaelestiaPalette.Brush(p.SurfaceContainer);
        captureCard.Background = CaelestiaPalette.Brush(p.SurfaceContainer);
        togglesCard.Background = CaelestiaPalette.Brush(p.SurfaceContainer);
        lblAwakeTitle.Foreground = CaelestiaPalette.Brush(p.OnSurface);
        lblAwakeState.Foreground = CaelestiaPalette.Brush(p.OnSurfaceVariant);
        lblTaskbarTitle.Foreground = CaelestiaPalette.Brush(p.OnSurface);
        lblTaskbarState.Foreground = CaelestiaPalette.Brush(p.OnSurfaceVariant);
        lblHyprTitle.Foreground = CaelestiaPalette.Brush(p.OnSurface);
        lblHyprState.Foreground = CaelestiaPalette.Brush(p.OnSurfaceVariant);
        lblOutGap.Foreground = CaelestiaPalette.Brush(p.OnSurface);
        lblInGap.Foreground = CaelestiaPalette.Brush(p.OnSurface);
        Border[] miniBtns = { btnOutMinus, btnOutPlus, btnInMinus, btnInPlus };
        for (int i = 0; i < miniBtns.Length; i++)
        {
            miniBtns[i].Background = CaelestiaPalette.Brush(p.SurfaceContainerHigh);
            var tx = miniBtns[i].Child as TextBlock;
            if (tx != null) tx.Foreground = CaelestiaPalette.Brush(p.OnSurface);
        }
        lblWifiTitle.Foreground = CaelestiaPalette.Brush(p.OnSurface);
        lblWifiState.Foreground = CaelestiaPalette.Brush(p.OnSurfaceVariant);
        if (captureCard.Child is Grid)
        {
            var g = (Grid)captureCard.Child;
            for (int i = 0; i < g.Children.Count; i++)
            {
                var b = g.Children[i] as Border;
                if (b != null) b.Background = CaelestiaPalette.Brush(p.SurfaceContainerHigh);
            }
        }
        RefreshState();
    }
}

sealed class CaelestiaBarPopout : Border
{
    readonly WinAudioController audio;
    readonly WinForegroundTracker fgTracker;
    readonly Action onClosePopout;
    readonly Action<string, string, string> onToast;
    CaelestiaPalette pal;
    string mode = "audio";

    readonly StackPanel audioView = new StackPanel();
    readonly StackPanel netView = new StackPanel();
    readonly StackPanel battView = new StackPanel();
    readonly StackPanel winView = new StackPanel();

    // Audio controls
    Border spkSliderTrack, spkSliderFill, micSliderTrack, micSliderFill;
    TextBlock lblSpkPct, lblMicPct;

    // Network
    TextBlock lblNetTitle, lblNetMeta, lblNetSpeed, lblWifiBtnText;
    Border btnOpenWifi;

    // Battery
    TextBlock lblBattTitle, lblBattMeta;
    Border battBarFill;

    // Active Window
    TextBlock lblWinTitle, lblWinMeta, lblMaxBtn;
    StackPanel winBtnRow;
    IntPtr targetHwnd;
    ForegroundAppInfo pinnedWinInfo;

    public CaelestiaBarPopout(WinAudioController audio, WinForegroundTracker fgTracker, Action onClosePopout, Action<string, string, string> onToast)
    {
        this.audio = audio;
        this.fgTracker = fgTracker;
        this.onClosePopout = onClosePopout;
        this.onToast = onToast;
        this.pal = CaelestiaPalette.GetById("caelestia", System.Drawing.Color.Empty);

        Width = 300;
        Padding = new Thickness(16);
        CornerRadius = new CornerRadius(0, 24, 24, 0);

        BuildAudioView();
        BuildNetView();
        BuildBattView();
        BuildWinView();

        var root = new Grid();
        root.Children.Add(audioView);
        root.Children.Add(netView);
        root.Children.Add(battView);
        root.Children.Add(winView);
        Child = root;
        ApplyPalette(pal);
    }

    void BuildAudioView()
    {
        audioView.Children.Add(CaelestiaUiHelpers.MakeText("Audio Mixer", 14, Brushes.White, FontWeights.Bold));
        audioView.Children.Add(MakeSliderRow("Output Volume", out lblSpkPct, out spkSliderTrack, out spkSliderFill,
            delegate(float v) { audio.SetSpeakerVolume(v); Refresh(null); },
            delegate { float cv = 0.5f; bool cm = false; audio.GetSpeaker(out cv, out cm); return cv; },
            delegate { Refresh(null); }));
        audioView.Children.Add(MakeSliderRow("Microphone", out lblMicPct, out micSliderTrack, out micSliderFill,
            delegate(float v) { audio.SetMicVolume(v); Refresh(null); },
            delegate { float cv = 0.5f; bool cm = false; audio.GetMic(out cv, out cm); return cv; },
            delegate { Refresh(null); }));
    }

    UIElement MakeSliderRow(string title, out TextBlock pctLbl, out Border track, out Border fill, Action<float> onVal, Func<float> getCurrent, Action onRelease)
    {
        var box = new StackPanel { Margin = new Thickness(0, 10, 0, 0) };
        var head = new Grid { Margin = new Thickness(0, 0, 0, 6) };
        head.Children.Add(CaelestiaUiHelpers.MakeText(title, 12, CaelestiaPalette.Brush(pal.OnSurfaceVariant), FontWeights.SemiBold));
        pctLbl = CaelestiaUiHelpers.MakeText("50%", 12, Brushes.White, FontWeights.Bold);
        pctLbl.HorizontalAlignment = HorizontalAlignment.Right;
        head.Children.Add(pctLbl);

        var tr = new Border { Height = 16, CornerRadius = new CornerRadius(8), Cursor = Cursors.Hand, ClipToBounds = true };
        var fl = new Border { Height = 16, CornerRadius = new CornerRadius(8), HorizontalAlignment = HorizontalAlignment.Left, Width = 120 };
        TextBlock localLbl = pctLbl;
        tr.Child = fl;
        Action<float> setVisualAndApply = delegate(float v)
        {
            double w = tr.ActualWidth > 10.0 ? tr.ActualWidth : 268.0;
            fl.Width = Math.Max(4.0, v * w);
            localLbl.Text = ((int)Math.Round(v * 100f)) + "%";
            onVal(v);
        };
        Action<MouseEventArgs> applyPt = delegate(MouseEventArgs e)
        {
            double w = tr.ActualWidth > 10.0 ? tr.ActualWidth : 268.0;
            float v = (float)Math.Max(0.0, Math.Min(1.0, e.GetPosition(tr).X / w));
            setVisualAndApply(v);
        };
        tr.MouseLeftButtonDown += delegate(object s, MouseButtonEventArgs e) { e.Handled = true; tr.CaptureMouse(); applyPt(e); };
        tr.MouseMove += delegate(object s, MouseEventArgs e) { if (tr.IsMouseCaptured) { e.Handled = true; applyPt(e); } };
        tr.MouseLeftButtonUp += delegate(object s, MouseButtonEventArgs e) { e.Handled = true; if (tr.IsMouseCaptured) tr.ReleaseMouseCapture(); };
        tr.LostMouseCapture += delegate { if (onRelease != null) onRelease(); };
        tr.MouseWheel += delegate(object s, MouseWheelEventArgs e)
        {
            e.Handled = true;
            float cur = getCurrent != null ? getCurrent() : 0.5f;
            float next = (float)Math.Max(0.0, Math.Min(1.0, cur + (e.Delta > 0 ? 0.05f : -0.05f)));
            setVisualAndApply(next);
        };

        track = tr; fill = fl;
        box.Children.Add(head); box.Children.Add(tr);
        return box;
    }

    void BuildNetView()
    {
        lblNetTitle = CaelestiaUiHelpers.MakeText("Network", 14, Brushes.White, FontWeights.Bold);
        lblNetMeta = CaelestiaUiHelpers.MakeText("", 11.5, Brushes.Gray, FontWeights.Normal);
        lblNetSpeed = CaelestiaUiHelpers.MakeText("", 12, Brushes.Pink, FontWeights.SemiBold);
        lblNetMeta.Margin = new Thickness(0, 4, 0, 6);

        btnOpenWifi = new Border { CornerRadius = new CornerRadius(12), Padding = new Thickness(12, 7, 12, 7), Margin = new Thickness(0, 10, 0, 0), HorizontalAlignment = HorizontalAlignment.Left, Cursor = Cursors.Hand };
        var wfRow = new StackPanel { Orientation = Orientation.Horizontal };
        var wfIc = CaelestiaIcons.MakeIcon("wifi", CaelestiaPalette.Brush(pal.Primary), 14);
        wfIc.Margin = new Thickness(0, 0, 7, 0);
        lblWifiBtnText = CaelestiaUiHelpers.MakeText("Wi-Fi Networks", 11.5, Brushes.White, FontWeights.SemiBold);
        wfRow.Children.Add(wfIc);
        wfRow.Children.Add(lblWifiBtnText);
        btnOpenWifi.Child = wfRow;
        btnOpenWifi.MouseEnter += delegate { btnOpenWifi.Background = CaelestiaPalette.Brush(pal.SurfaceContainerHighest); };
        btnOpenWifi.MouseLeave += delegate { btnOpenWifi.Background = CaelestiaPalette.Brush(pal.SurfaceContainerHigh); };
        btnOpenWifi.MouseLeftButtonDown += delegate(object s, MouseButtonEventArgs e)
        {
            e.Handled = true;
            if (onClosePopout != null) onClosePopout();
            WinPowerActions.OpenWifiSettings();
        };

        netView.Children.Add(lblNetTitle); netView.Children.Add(lblNetMeta); netView.Children.Add(lblNetSpeed); netView.Children.Add(btnOpenWifi);
    }

    void BuildBattView()
    {
        lblBattTitle = CaelestiaUiHelpers.MakeText("Power", 14, Brushes.White, FontWeights.Bold);
        lblBattMeta = CaelestiaUiHelpers.MakeText("", 11.5, Brushes.Gray, FontWeights.Normal);
        lblBattMeta.Margin = new Thickness(0, 4, 0, 8);
        var bg = new Border { Height = 12, CornerRadius = new CornerRadius(6), Background = CaelestiaPalette.Brush(pal.SurfaceContainerHigh) };
        battBarFill = new Border { Height = 12, CornerRadius = new CornerRadius(6), HorizontalAlignment = HorizontalAlignment.Left, Width = 180 };
        bg.Child = battBarFill;
        battView.Children.Add(lblBattTitle); battView.Children.Add(lblBattMeta); battView.Children.Add(bg);
    }

    void NotifyWinDenied()
    {
        if (onToast != null)
            onToast("Permission Denied", "Admin (elevated) window cannot be controlled", "window");
    }

    void BuildWinView()
    {
        lblWinTitle = CaelestiaUiHelpers.MakeText("Active Window", 14, Brushes.White, FontWeights.Bold);
        lblWinMeta = CaelestiaUiHelpers.MakeText("", 11.5, Brushes.Gray, FontWeights.Normal);
        lblWinMeta.Margin = new Thickness(0, 4, 0, 12);
        winBtnRow = new StackPanel { Orientation = Orientation.Horizontal };
        TextBlock dummy;
        winBtnRow.Children.Add(MakeWinBtn("minimize", "Min", out dummy, delegate
        {
            IntPtr h = targetHwnd != IntPtr.Zero ? targetHwnd : (fgTracker.LastValid != null ? fgTracker.LastValid.Hwnd : IntPtr.Zero);
            bool denied;
            if (!WinForegroundTracker.Minimize(h, out denied)) { if (denied) NotifyWinDenied(); return; }
            if (onClosePopout != null) onClosePopout();
        }));
        winBtnRow.Children.Add(MakeWinBtn("maximize", "Max", out lblMaxBtn, delegate
        {
            IntPtr h = targetHwnd != IntPtr.Zero ? targetHwnd : (fgTracker.LastValid != null ? fgTracker.LastValid.Hwnd : IntPtr.Zero);
            bool wasZoomed = h != IntPtr.Zero && Native.IsZoomed(h);
            bool denied;
            if (!WinForegroundTracker.ToggleMaximize(h, out denied)) { if (denied) NotifyWinDenied(); return; }
            if (lblMaxBtn != null)
                lblMaxBtn.Text = wasZoomed ? "Max" : "Restore";
        }));
        winBtnRow.Children.Add(MakeWinBtn("close", "Close", out dummy, delegate
        {
            IntPtr h = targetHwnd != IntPtr.Zero ? targetHwnd : (fgTracker.LastValid != null ? fgTracker.LastValid.Hwnd : IntPtr.Zero);
            bool denied;
            if (!WinForegroundTracker.CloseWindow(h, out denied)) { if (denied) NotifyWinDenied(); return; }
            if (onClosePopout != null) onClosePopout();
        }));
        winView.Children.Add(lblWinTitle); winView.Children.Add(lblWinMeta); winView.Children.Add(winBtnRow);
    }

    Border MakeWinBtn(string icon, string text, out TextBlock labelOut, Action onClick)
    {
        var bd = new Border { CornerRadius = new CornerRadius(12), Padding = new Thickness(10, 6, 10, 6), Margin = new Thickness(0, 0, 6, 0), Cursor = Cursors.Hand };
        var st = new StackPanel { Orientation = Orientation.Horizontal };
        var ic = CaelestiaIcons.MakeIcon(icon, CaelestiaPalette.Brush(pal.Primary), 14);
        ic.Margin = new Thickness(0, 0, 6, 0);
        labelOut = CaelestiaUiHelpers.MakeText(text, 11.5, CaelestiaPalette.Brush(pal.OnSurface), FontWeights.SemiBold);
        st.Children.Add(ic);
        st.Children.Add(labelOut);
        bd.Child = st;
        bd.MouseEnter += delegate { bd.Background = CaelestiaPalette.Brush(pal.SurfaceContainerHighest); };
        bd.MouseLeave += delegate { bd.Background = CaelestiaPalette.Brush(pal.SurfaceContainerHigh); };
        bd.MouseLeftButtonDown += delegate(object s, MouseButtonEventArgs e)
        {
            e.Handled = true;
            onClick();
        };
        return bd;
    }

    public string CurrentMode { get { return mode; } }

    public void SetMode(string m, WinPerformanceMonitor perf)
    {
        mode = m ?? "audio";
        pinnedWinInfo = null;
        audioView.Visibility = mode == "audio" ? Visibility.Visible : Visibility.Collapsed;
        netView.Visibility = mode == "network" ? Visibility.Visible : Visibility.Collapsed;
        battView.Visibility = mode == "battery" ? Visibility.Visible : Visibility.Collapsed;
        winView.Visibility = mode == "activeWindow" ? Visibility.Visible : Visibility.Collapsed;
        Refresh(perf);
    }

    public void SetTargetWindow(ForegroundAppInfo info, WinPerformanceMonitor perf)
    {
        pinnedWinInfo = info;
        mode = "activeWindow";
        audioView.Visibility = Visibility.Collapsed;
        netView.Visibility = Visibility.Collapsed;
        battView.Visibility = Visibility.Collapsed;
        winView.Visibility = Visibility.Visible;
        Refresh(perf);
    }

    public void Refresh(WinPerformanceMonitor perf)
    {
        if (mode == "audio")
        {
            float sv; bool sm;
            if (!spkSliderTrack.IsMouseCaptured && audio.GetSpeaker(out sv, out sm))
            {
                double w = spkSliderTrack.ActualWidth > 10.0 ? spkSliderTrack.ActualWidth : 268.0;
                lblSpkPct.Text = sm ? "Muted" : (((int)Math.Round(sv * 100f)) + "%");
                spkSliderFill.Width = (sm ? 0f : sv) * w;
            }
            float mv; bool mm;
            if (!micSliderTrack.IsMouseCaptured && audio.GetMic(out mv, out mm))
            {
                double w = micSliderTrack.ActualWidth > 10.0 ? micSliderTrack.ActualWidth : 268.0;
                lblMicPct.Text = mm ? "Muted" : (((int)Math.Round(mv * 100f)) + "%");
                micSliderFill.Width = (mm ? 0f : mv) * w;
            }
        }
        else if (mode == "network" && perf != null)
        {
            lblNetTitle.Text = perf.NetConnected ? (string.IsNullOrEmpty(perf.WifiSsid) ? perf.NetAdapter : perf.WifiSsid) : "Disconnected";
            string netKind = perf.IsWifi ? "Wi-Fi" : "Ethernet";
            if (perf.IsWifi && perf.WifiSignalPct > 0) netKind += " · " + perf.WifiSignalPct + "%";
            if (perf.IsWifi && !string.IsNullOrEmpty(perf.WifiBand)) netKind += " · " + perf.WifiBand;
            lblNetMeta.Text = perf.NetConnected ? ("IPv4: " + perf.NetIp + " · " + netKind) : "No active network interface";
            lblNetSpeed.Text = "↓ " + perf.NetDownKbs.ToString("0.0", CultureInfo.InvariantCulture) + " KB/s   ↑ " + perf.NetUpKbs.ToString("0.0", CultureInfo.InvariantCulture) + " KB/s";
        }
        else if (mode == "battery" && perf != null)
        {
            lblBattTitle.Text = perf.HasBattery ? ("Battery · " + perf.BatteryPct + "%") : "AC Power";
            lblBattMeta.Text = perf.HasBattery ? (perf.BatteryCharging ? "Plugged in, charging" : (perf.BatteryRemainMin > 0 ? (perf.BatteryRemainMin + " minutes remaining") : "Discharging")) : "Desktop power supply";
            battBarFill.Width = Math.Max(8, (perf.BatteryPct / 100.0) * 268.0);
        }
        else if (mode == "activeWindow")
        {
            var info = (pinnedWinInfo != null && pinnedWinInfo.Hwnd != IntPtr.Zero && Native.IsWindow(pinnedWinInfo.Hwnd))
                ? pinnedWinInfo
                : fgTracker.LastValid;
            targetHwnd = info != null ? info.Hwnd : IntPtr.Zero;
            bool hasWin = targetHwnd != IntPtr.Zero && Native.IsWindow(targetHwnd);
            lblWinTitle.Text = info != null ? info.Title : "Desktop";
            lblWinMeta.Text = hasWin
                ? (info.ProcessName + ".exe · PID " + info.Pid + " · " + info.RamMb + " MB RAM")
                : "No active window on this workspace";
            if (winBtnRow != null)
                winBtnRow.Visibility = hasWin ? Visibility.Visible : Visibility.Collapsed;
            if (hasWin && lblMaxBtn != null)
                lblMaxBtn.Text = Native.IsZoomed(targetHwnd) ? "Restore" : "Max";
        }
    }

    public void ApplyPalette(CaelestiaPalette p)
    {
        pal = p;
        Background = CaelestiaPalette.Brush(p.Surface);
        spkSliderTrack.Background = CaelestiaPalette.Brush(p.SurfaceContainerHighest);
        micSliderTrack.Background = CaelestiaPalette.Brush(p.SurfaceContainerHighest);
        spkSliderFill.Background = CaelestiaPalette.Brush(p.Primary);
        micSliderFill.Background = CaelestiaPalette.Brush(p.Secondary);
        lblSpkPct.Foreground = CaelestiaPalette.Brush(p.Primary);
        lblMicPct.Foreground = CaelestiaPalette.Brush(p.Secondary);
        lblNetTitle.Foreground = CaelestiaPalette.Brush(p.OnSurface);
        lblNetMeta.Foreground = CaelestiaPalette.Brush(p.OnSurfaceVariant);
        lblNetSpeed.Foreground = CaelestiaPalette.Brush(p.Tertiary);
        if (btnOpenWifi != null) btnOpenWifi.Background = CaelestiaPalette.Brush(p.SurfaceContainerHigh);
        if (lblWifiBtnText != null) lblWifiBtnText.Foreground = CaelestiaPalette.Brush(p.OnSurface);
        lblBattTitle.Foreground = CaelestiaPalette.Brush(p.OnSurface);
        lblBattMeta.Foreground = CaelestiaPalette.Brush(p.OnSurfaceVariant);
        battBarFill.Background = CaelestiaPalette.Brush(p.Success);
        lblWinTitle.Foreground = CaelestiaPalette.Brush(p.OnSurface);
        lblWinMeta.Foreground = CaelestiaPalette.Brush(p.OnSurfaceVariant);
        if (winBtnRow != null)
        {
            for (int i = 0; i < winBtnRow.Children.Count; i++)
                if (winBtnRow.Children[i] is Border) ((Border)winBtnRow.Children[i]).Background = CaelestiaPalette.Brush(p.SurfaceContainerHigh);
        }
    }
}

sealed class CaelestiaToastHost : StackPanel
{
    CaelestiaPalette pal;

    public CaelestiaToastHost()
    {
        Orientation = Orientation.Vertical;
        HorizontalAlignment = HorizontalAlignment.Right;
        VerticalAlignment = VerticalAlignment.Bottom;
        pal = CaelestiaPalette.GetById("caelestia", System.Drawing.Color.Empty);
    }

    public void ApplyPalette(CaelestiaPalette p)
    {
        pal = p;
    }

    public void Show(string title, string body, string iconName)
    {
        if (Children.Count >= 4) Children.RemoveAt(0);
        var card = new Border
        {
            Background = CaelestiaPalette.Brush(pal.SurfaceContainerHigh),
            BorderBrush = CaelestiaPalette.Brush(pal.Primary, 0.55),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(18),
            Padding = new Thickness(14, 10, 14, 10),
            Margin = new Thickness(0, 0, 0, 8),
            MinWidth = 240,
            MaxWidth = 340
        };
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        var icWrap = new Border
        {
            Width = 32, Height = 32, CornerRadius = new CornerRadius(16),
            Background = CaelestiaPalette.Brush(pal.PrimaryContainer),
            Margin = new Thickness(0, 0, 10, 0),
            Child = CaelestiaIcons.MakeIcon(iconName, CaelestiaPalette.Brush(pal.OnPrimaryContainer), 16)
        };
        var txt = new StackPanel { VerticalAlignment = VerticalAlignment.Center, MaxWidth = 260 };
        txt.Children.Add(CaelestiaUiHelpers.MakeText(title, 12.5, CaelestiaPalette.Brush(pal.OnSurface), FontWeights.Bold));
        if (!string.IsNullOrEmpty(body))
            txt.Children.Add(CaelestiaUiHelpers.MakeText(body, 11, CaelestiaPalette.Brush(pal.OnSurfaceVariant), FontWeights.Normal));
        row.Children.Add(icWrap); row.Children.Add(txt);
        card.Child = row;
        Children.Add(card);

        var t = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3.2) };
        t.Tick += delegate
        {
            t.Stop();
            Children.Remove(card);
        };
        t.Start();
    }
}
#endif
