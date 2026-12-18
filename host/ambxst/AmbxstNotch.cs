// Ambxst Top Dynamic Notch, Notification Banner, and 5-Tab Dashboard
// (Home, Themes & Wallpapers, System Monitor, App Launcher, Tools & Power).
// Strictly C# 5 compatible (.NET Framework 4.x csc.exe).

#if HAS_WPF_VIDEO
using System;
using System.Collections.Generic;
using System.Diagnostics;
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

interface IAmbxstHostActions
{
    AmbxstPalette GetPalette();
    double GetOpacity();
    void SetOpacity(double v);

    string GetPresetId();
    void ApplyPreset(string presetId, bool applyLayoutDefaults);

    string GetBarPos();
    void SetBarPos(string pos);
    string GetBarStyle();
    void SetBarStyle(string style);
    string GetPillStyle();
    void SetPillStyle(string style);
    bool GetDockIntegrated();
    void SetDockIntegrated(bool v);
    bool GetShowBar();
    void SetShowBar(bool v);
    bool GetBarAutohide();
    void SetBarAutohide(bool v);
    bool GetReserveSpace();
    void SetReserveSpace(bool v);

    bool GetShowDock();
    void SetShowDock(bool v);
    bool GetDockAutohide();
    void SetDockAutohide(bool v);
    bool GetDockSmartHide();
    void SetDockSmartHide(bool v);

    bool GetShowNotch();
    void SetShowNotch(bool v);
    bool GetNotchAutohide();
    void SetNotchAutohide(bool v);
    bool GetShowWidgets();
    void SetShowWidgets(bool v);
    bool GetUse12h();
    void SetUse12h(bool v);

    bool GetOled();
    void SetOled(bool v);
    bool GetLightMode();
    void SetLightMode(bool v);
    bool GetTintEnabled();
    void SetTintEnabled(bool v);

    bool GetHyprGaps();
    void SetHyprGaps(bool v);
    bool GetHyprAutoTile();
    void SetHyprAutoTile(bool v);
    bool GetBlueLight();
    void SetBlueLight(bool v);

    bool IsHideTaskbarEnabled();
    void ToggleHideTaskbar();
    bool IsWinKeyEnabled();
    void ToggleWinKey();
    bool GetFocusFollowsMouse();
    void SetFocusFollowsMouse(bool v);

    bool GetDndEnabled();
    void SetDndEnabled(bool v);
    bool GetGameModeEnabled();
    void SetGameModeEnabled(bool v);

    List<SwitcherThemeItem> GetWallpaperItems();
    string GetActiveThemeId();
    string GetPageDir();
    void SwitchWallpaper(string themeId);

    void MediaCommand(string act, double seekSec);
    void OpenSettings();
    void ToggleAmbxstSettings();
    void ToggleNotchTab(string tab);
    void CloseNotch();
    void RequestInputFocus(UIElement target);
    void PostNotchNotice(string title, string body);
}

sealed class AmbxstNotchControl : StackPanel
{
    sealed class NotifEntry
    {
        public string Title;
        public string Body;
        public string TimeStr;
    }

    sealed class LauncherRow
    {
        public string Kind; // "app", "calc"
        public string Title;
        public string Subtitle;
        public string Payload;
        public WinAppEntry App;
    }

    readonly IAmbxstHostActions actions;
    readonly WinAudioController audio;
    readonly WinBrightnessController brightness;
    readonly WinAppIndexer appIndexer;

    AmbxstPalette pal;
    double opacity = 0.94;
    bool expanded;
    string activeTab = "home"; // "home", "themes", "system", "launcher", "power"
    double wavePhase;
    DateTime calMonth = new DateTime(DateTime.Now.Year, DateTime.Now.Month, 1);
    int telemIntervalMs = 1000;
    int telemAccumMs;

    // Compact notch pill
    readonly Border compactPill = new Border { HorizontalAlignment = HorizontalAlignment.Center, Cursor = Cursors.Hand };
    readonly Border compactArtBd = new Border { Width = 22, Height = 22, CornerRadius = new CornerRadius(11), ClipToBounds = true, VerticalAlignment = VerticalAlignment.Center };
    readonly Image compactArtImg = new Image { Stretch = Stretch.UniformToFill };
    readonly ContentPresenter compactMascotHost = new ContentPresenter { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center };
    readonly Border compactPlayBtn = new Border { Width = 22, Height = 22, CornerRadius = new CornerRadius(11), Cursor = Cursors.Hand, VerticalAlignment = VerticalAlignment.Center };
    readonly ContentPresenter compactPlayIcon = new ContentPresenter { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
    readonly Canvas compactWaveCanvas = new Canvas { Width = 94, Height = 18, VerticalAlignment = VerticalAlignment.Center, ClipToBounds = true };
    readonly Polyline compactWaveLine = new Polyline { StrokeThickness = 1.8, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round };
    readonly TextBlock compactTrackLbl = AmbxstUi.MakeText("Ambxst", 11, Brushes.White, FontWeights.SemiBold);
    readonly Border compactExpandIconBd = new Border { Width = 20, Height = 20, CornerRadius = new CornerRadius(10), VerticalAlignment = VerticalAlignment.Center };

    // Inline notification banner below compact notch
    readonly Border noticeBanner = new Border
    {
        HorizontalAlignment = HorizontalAlignment.Center,
        Margin = new Thickness(0, 6, 0, 0),
        Padding = new Thickness(12, 7, 12, 7),
        MaxWidth = 380,
        Visibility = Visibility.Collapsed
    };
    readonly TextBlock noticeTitleLbl = AmbxstUi.MakeText("", 11, Brushes.White, FontWeights.Bold);
    readonly TextBlock noticeBodyLbl = AmbxstUi.MakeText("", 11, Brushes.LightGray, FontWeights.Normal);
    readonly DispatcherTimer noticeHideTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3.2) };

    // Expanded dashboard container
    readonly Border expandedPanel = new Border
    {
        Width = 780,
        Height = 362,
        HorizontalAlignment = HorizontalAlignment.Center,
        Visibility = Visibility.Collapsed
    };
    readonly Grid expandedRoot = new Grid();
    readonly StackPanel railStack = new StackPanel { Orientation = Orientation.Vertical };
    readonly Dictionary<string, Border> railButtons = new Dictionary<string, Border>(StringComparer.OrdinalIgnoreCase);
    readonly Grid tabContentHost = new Grid { Margin = new Thickness(10, 0, 0, 0) };

    // Tab views
    readonly Grid homePane = new Grid();
    readonly Grid themesPane = new Grid { Visibility = Visibility.Collapsed };
    readonly Grid systemPane = new Grid { Visibility = Visibility.Collapsed };
    readonly Grid launcherPane = new Grid { Visibility = Visibility.Collapsed };
    readonly StackPanel powerPane = new StackPanel { Orientation = Orientation.Vertical, Visibility = Visibility.Collapsed, VerticalAlignment = VerticalAlignment.Center };

    // Home Tab widgets
    readonly Border mediaCard = new Border { Padding = new Thickness(12), ClipToBounds = true };
    readonly Canvas mediaRingCanvas = new Canvas { Width = 114, Height = 114, HorizontalAlignment = HorizontalAlignment.Center };
    readonly Ellipse mediaRingBg = new Ellipse { Width = 104, Height = 104, StrokeThickness = 3.0 };
    readonly Polyline mediaWaveRing = new Polyline { StrokeThickness = 2.6, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round };
    readonly Border mediaArtCircle = new Border { Width = 86, Height = 86, CornerRadius = new CornerRadius(43), ClipToBounds = true };
    readonly Image mediaArtImg = new Image { Stretch = Stretch.UniformToFill };
    readonly ContentPresenter mediaArtFallback = new ContentPresenter { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
    readonly TextBlock lblMediaTitle = AmbxstUi.MakeText("No Media Playing", 12.5, Brushes.White, FontWeights.Bold);
    readonly TextBlock lblMediaArtist = AmbxstUi.MakeText("Play audio to sync controls", 11, Brushes.Gray, FontWeights.Normal);
    readonly TextBlock lblMediaTime = AmbxstUi.MakeText("0:00 / 0:00", 10, Brushes.Gray, FontWeights.Medium);
    Border btnMediaPrev, btnMediaPlay, btnMediaNext, btnMediaShuffle;

    Border togWifi, togBt, togDnd, togCoffee, togGame;
    readonly Border calCard = new Border { Padding = new Thickness(10) };
    readonly TextBlock lblCalMonth = AmbxstUi.MakeText("", 11.5, Brushes.White, FontWeights.SemiBold);
    readonly UniformGrid calGrid = new UniformGrid { Columns = 7, Rows = 7 };

    readonly Border notifCard = new Border { Padding = new Thickness(10) };
    readonly StackPanel notifListStack = new StackPanel { Orientation = Orientation.Vertical };
    readonly StackPanel notifEmptyWatermark = new StackPanel { Orientation = Orientation.Vertical, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
    readonly List<NotifEntry> notifications = new List<NotifEntry>();

    readonly Border rightRailCard = new Border { Padding = new Thickness(6, 8, 6, 8) };
    AmbxstVerticalSlider homeVolSlider;
    Border btnRailBrightOrMode, btnRailSpkMute, btnRailMicMute;

    // Themes & Wallpapers Tab
    readonly Border themeSearchBoxBd = new Border { Height = 30, Padding = new Thickness(9, 0, 9, 0) };
    readonly TextBox themeSearchBox = new TextBox { Background = Brushes.Transparent, BorderThickness = new Thickness(0), FontFamily = new FontFamily("Segoe UI"), FontSize = 11.5, VerticalAlignment = VerticalAlignment.Center };
    readonly TextBlock themeSearchPlaceholder = AmbxstUi.MakeText("Search presets or wallpapers...", 11.5, Brushes.Gray, FontWeights.Normal);
    Border btnOledPill, btnTintPill, btnLightPill, btnDarkPill;
    readonly WrapPanel presetChipsPanel = new WrapPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 6) };
    readonly UniformGrid wallpaperGrid = new UniformGrid { Columns = 4, VerticalAlignment = VerticalAlignment.Top };
    readonly Dictionary<string, BitmapSource> thumbCache = new Dictionary<string, BitmapSource>(StringComparer.OrdinalIgnoreCase);

    // System Monitor Tab
    readonly Border sysProfileCard = new Border { Padding = new Thickness(12) };
    readonly TextBlock lblSysUser = AmbxstUi.MakeText("", 12.5, Brushes.White, FontWeights.Bold);
    readonly TextBlock lblSysOs = AmbxstUi.MakeText("", 10.5, Brushes.Gray, FontWeights.Normal);
    readonly TextBlock lblSysCpuVal = AmbxstUi.MakeText("0%", 10.5, Brushes.White, FontWeights.SemiBold);
    readonly TextBlock lblSysRamVal = AmbxstUi.MakeText("0 GB", 10.5, Brushes.White, FontWeights.SemiBold);
    readonly TextBlock lblSysDiskVal = AmbxstUi.MakeText("0%", 10.5, Brushes.White, FontWeights.SemiBold);
    readonly TextBlock lblSysNetVal = AmbxstUi.MakeText("0 KB/s", 10.5, Brushes.White, FontWeights.SemiBold);
    readonly Border barSysCpu = new Border { Height = 6, HorizontalAlignment = HorizontalAlignment.Left };
    readonly Border barSysRam = new Border { Height = 6, HorizontalAlignment = HorizontalAlignment.Left };
    readonly Border barSysDisk = new Border { Height = 6, HorizontalAlignment = HorizontalAlignment.Left };
    readonly Border barSysNet = new Border { Height = 6, HorizontalAlignment = HorizontalAlignment.Left };
    readonly Border sysChartCard = new Border { Padding = new Thickness(10) };
    readonly Canvas sysChartCanvas = new Canvas { ClipToBounds = true };
    readonly Polyline lineChartCpu = new Polyline { StrokeThickness = 2.0 };
    readonly Polyline lineChartRam = new Polyline { StrokeThickness = 2.0 };
    readonly Polyline lineChartNet = new Polyline { StrokeThickness = 1.6 };
    readonly TextBlock lblTelemInterval = AmbxstUi.MakeText("1000ms", 10.5, Brushes.White, FontWeights.SemiBold);

    // App Launcher Tab
    readonly Border launchSearchBd = new Border { Height = 36, Padding = new Thickness(12, 0, 12, 0), Margin = new Thickness(0, 0, 0, 8) };
    readonly TextBox launchSearchBox = new TextBox { Background = Brushes.Transparent, BorderThickness = new Thickness(0), FontFamily = new FontFamily("Segoe UI"), FontSize = 13, VerticalAlignment = VerticalAlignment.Center };
    readonly TextBlock launchPlaceholder = AmbxstUi.MakeText("Search applications or =math...", 12.5, Brushes.Gray, FontWeights.Normal);
    readonly StackPanel launchResultsStack = new StackPanel { Orientation = Orientation.Vertical };
    readonly List<LauncherRow> launchRows = new List<LauncherRow>();
    readonly Dictionary<string, ImageSource> appIconCache = new Dictionary<string, ImageSource>(StringComparer.OrdinalIgnoreCase);
    int launchSelectedIdx;

    // Power & Tools Tab
    readonly WrapPanel toolsRow = new WrapPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 0, 0, 22) };
    readonly StackPanel powerRow = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
    readonly List<Border> toolCardBorders = new List<Border>();
    readonly List<Border> powerCircleBorders = new List<Border>();

    CaelestiaMediaSnapshot lastMedia = new CaelestiaMediaSnapshot();
    string lastArtDataUrl = "";
    BitmapSource cachedArtBmp;

    public bool IsExpanded { get { return expanded; } }
    public string ActiveTab { get { return activeTab; } }
    public bool IsNoticeVisible { get { return noticeBanner.Visibility == Visibility.Visible; } }
    public event Action NoticeHidden;

    public AmbxstNotchControl(IAmbxstHostActions actions, WinAudioController audio, WinBrightnessController brightness, WinAppIndexer appIndexer)
    {
        this.actions = actions;
        this.audio = audio;
        this.brightness = brightness;
        this.appIndexer = appIndexer;
        this.pal = actions.GetPalette();
        this.opacity = actions.GetOpacity();

        Orientation = Orientation.Vertical;
        HorizontalAlignment = HorizontalAlignment.Center;

        noticeHideTimer.Tick += delegate
        {
            noticeHideTimer.Stop();
            noticeBanner.Visibility = Visibility.Collapsed;
            var h = NoticeHidden;
            if (h != null) h();
        };

        BuildCompactNotch();
        BuildNoticeBanner();
        BuildExpandedPanel();

        Children.Add(compactPill);
        Children.Add(expandedPanel);
        Children.Add(noticeBanner);

        ApplyVisualStyle(pal, opacity);
        UpdateWaveVisual();
    }

    void BuildCompactNotch()
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };

        compactArtBd.Child = compactMascotHost;
        compactArtBd.Margin = new Thickness(0, 0, 7, 0);

        compactPlayBtn.Child = compactPlayIcon;
        compactPlayBtn.Margin = new Thickness(0, 0, 7, 0);
        compactPlayBtn.MouseLeftButtonDown += delegate(object s, MouseButtonEventArgs e)
        {
            e.Handled = true;
            actions.MediaCommand("playpause", 0);
        };

        compactWaveCanvas.Children.Add(compactWaveLine);
        compactWaveCanvas.Margin = new Thickness(0, 0, 8, 0);

        compactTrackLbl.MaxWidth = 135;
        compactTrackLbl.VerticalAlignment = VerticalAlignment.Center;
        compactTrackLbl.Margin = new Thickness(0, 0, 7, 0);

        compactExpandIconBd.MouseLeftButtonDown += delegate(object s, MouseButtonEventArgs e)
        {
            e.Handled = true;
            actions.ToggleNotchTab("home");
        };

        row.Children.Add(compactArtBd);
        row.Children.Add(compactPlayBtn);
        row.Children.Add(compactWaveCanvas);
        row.Children.Add(compactTrackLbl);
        row.Children.Add(compactExpandIconBd);

        compactPill.Child = row;
        compactPill.MouseLeftButtonDown += delegate(object s, MouseButtonEventArgs e)
        {
            e.Handled = true;
            actions.ToggleNotchTab(activeTab);
        };
    }

    void BuildNoticeBanner()
    {
        var sp = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        var ico = AmbxstIcons.MakeAmbxstMascot(Brushes.White, Brushes.Black, 18);
        ico.Margin = new Thickness(0, 0, 8, 0);
        var txtCol = new StackPanel { Orientation = Orientation.Vertical };
        txtCol.Children.Add(noticeTitleLbl);
        txtCol.Children.Add(noticeBodyLbl);
        sp.Children.Add(ico);
        sp.Children.Add(txtCol);
        noticeBanner.Child = sp;
    }

    void BuildExpandedPanel()
    {
        expandedRoot.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(46) });
        expandedRoot.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        // Left vertical icon rail (Home, Themes, System, Launcher, Power, bottom Settings)
        var railGrid = new Grid();
        railGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        railGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        string[,] tabs = {
            { "home", "home", "Dashboard Home" },
            { "themes", "palette", "Presets & Wallpapers" },
            { "system", "heart", "System Monitor" },
            { "launcher", "sparkles", "App Launcher" },
            { "power", "power", "Tools & Power" }
        };
        for (int i = 0; i < 5; i++)
        {
            string tabId = tabs[i, 0];
            string icoName = tabs[i, 1];
            string tip = tabs[i, 2];
            var btn = new Border
            {
                Width = 36,
                Height = 36,
                Margin = new Thickness(0, 0, 0, 6),
                Cursor = Cursors.Hand,
                ToolTip = tip
            };
            btn.MouseLeftButtonDown += delegate(object s, MouseButtonEventArgs e)
            {
                e.Handled = true;
                SwitchTab(tabId);
            };
            railButtons[tabId] = btn;
            railStack.Children.Add(btn);
        }
        Grid.SetRow(railStack, 0);
        railGrid.Children.Add(railStack);

        var bottomBtns = new StackPanel { Orientation = Orientation.Vertical };
        var gearBtn = new Border { Width = 36, Height = 36, Margin = new Thickness(0, 4, 0, 0), Cursor = Cursors.Hand, ToolTip = "Ambxst Settings" };
        gearBtn.MouseLeftButtonDown += delegate(object s, MouseButtonEventArgs e)
        {
            e.Handled = true;
            actions.ToggleAmbxstSettings();
        };
        railButtons["__settings__"] = gearBtn;
        bottomBtns.Children.Add(gearBtn);
        Grid.SetRow(bottomBtns, 1);
        railGrid.Children.Add(bottomBtns);

        Grid.SetColumn(railGrid, 0);
        expandedRoot.Children.Add(railGrid);

        BuildHomeTab();
        BuildThemesTab();
        BuildSystemTab();
        BuildLauncherTab();
        BuildPowerTab();

        tabContentHost.Children.Add(homePane);
        tabContentHost.Children.Add(themesPane);
        tabContentHost.Children.Add(systemPane);
        tabContentHost.Children.Add(launcherPane);
        tabContentHost.Children.Add(powerPane);

        Grid.SetColumn(tabContentHost, 1);
        expandedRoot.Children.Add(tabContentHost);

        expandedPanel.Padding = new Thickness(12);
        expandedPanel.Child = expandedRoot;
    }

    void BuildHomeTab()
    {
        homePane.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(206) });
        homePane.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(8) });
        homePane.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(234) });
        homePane.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(8) });
        homePane.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        homePane.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(8) });
        homePane.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(44) });

        // Col 0: Media Player Card with wavy circular ring
        var mStack = new StackPanel { Orientation = Orientation.Vertical, VerticalAlignment = VerticalAlignment.Center };
        Canvas.SetLeft(mediaRingBg, 5);
        Canvas.SetTop(mediaRingBg, 5);
        mediaRingCanvas.Children.Add(mediaRingBg);
        mediaRingCanvas.Children.Add(mediaWaveRing);
        Canvas.SetLeft(mediaArtCircle, 14);
        Canvas.SetTop(mediaArtCircle, 14);
        mediaArtCircle.Child = mediaArtFallback;
        mediaRingCanvas.Children.Add(mediaArtCircle);

        lblMediaTitle.HorizontalAlignment = HorizontalAlignment.Center;
        lblMediaTitle.Margin = new Thickness(0, 10, 0, 2);
        lblMediaArtist.HorizontalAlignment = HorizontalAlignment.Center;
        lblMediaTime.HorizontalAlignment = HorizontalAlignment.Center;
        lblMediaTime.Margin = new Thickness(0, 4, 0, 10);

        var ctrlRow = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
        btnMediaPrev = MakeSmallActionBtn("prev", 28, delegate { actions.MediaCommand("prev", 0); });
        btnMediaPlay = MakeSmallActionBtn("play", 34, delegate { actions.MediaCommand("playpause", 0); });
        btnMediaNext = MakeSmallActionBtn("next", 28, delegate { actions.MediaCommand("next", 0); });
        btnMediaShuffle = MakeSmallActionBtn("shuffle", 28, delegate { actions.PostNotchNotice("Media", "Queue command sent"); });
        btnMediaPrev.Margin = new Thickness(0, 0, 6, 0);
        btnMediaPlay.Margin = new Thickness(0, 0, 6, 0);
        btnMediaNext.Margin = new Thickness(0, 0, 6, 0);
        ctrlRow.Children.Add(btnMediaPrev);
        ctrlRow.Children.Add(btnMediaPlay);
        ctrlRow.Children.Add(btnMediaNext);
        ctrlRow.Children.Add(btnMediaShuffle);

        mStack.Children.Add(mediaRingCanvas);
        mStack.Children.Add(lblMediaTitle);
        mStack.Children.Add(lblMediaArtist);
        mStack.Children.Add(lblMediaTime);
        mStack.Children.Add(ctrlRow);
        mediaCard.Child = mStack;
        Grid.SetColumn(mediaCard, 0);
        homePane.Children.Add(mediaCard);

        // Col 2: Quick Toggles Row + Full Month Calendar
        var midGrid = new Grid();
        midGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        midGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(8) });
        midGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        var togRow = new UniformGrid { Columns = 5, Height = 38 };
        togWifi = MakeQuickToggle("wifi", "Wi-Fi Settings", delegate { WinPowerActions.OpenWifiSettings(); });
        togBt = MakeQuickToggle("bluetooth", "Bluetooth Settings", delegate
        {
            try { Process.Start(new ProcessStartInfo("ms-settings:bluetooth") { UseShellExecute = true }); } catch { }
        });
        togDnd = MakeQuickToggle("dnd", "Do Not Disturb", delegate
        {
            actions.SetDndEnabled(!actions.GetDndEnabled());
            RefreshQuickToggleStates();
        });
        togCoffee = MakeQuickToggle("coffee", "Keep Awake (Caffeine)", delegate
        {
            WinPowerActions.SetKeepAwake(!WinPowerActions.KeepAwakeActive);
            RefreshQuickToggleStates();
            actions.PostNotchNotice("Caffeine", WinPowerActions.KeepAwakeActive ? "Keep-awake enabled" : "Keep-awake disabled");
        });
        togGame = MakeQuickToggle("gamepad", "Game / Focus Mode", delegate
        {
            actions.SetGameModeEnabled(!actions.GetGameModeEnabled());
            RefreshQuickToggleStates();
        });
        togRow.Children.Add(togWifi);
        togRow.Children.Add(togBt);
        togRow.Children.Add(togDnd);
        togRow.Children.Add(togCoffee);
        togRow.Children.Add(togGame);
        Grid.SetRow(togRow, 0);
        midGrid.Children.Add(togRow);

        var calWrap = new Grid();
        calWrap.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        calWrap.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        var calHdr = new Grid { Margin = new Thickness(0, 0, 0, 6) };
        calHdr.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        calHdr.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        calHdr.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        lblCalMonth.VerticalAlignment = VerticalAlignment.Center;
        var prevMoBtn = MakeSmallActionBtn("arrow_left", 22, delegate { calMonth = calMonth.AddMonths(-1); RebuildCalendar(); });
        var nextMoBtn = MakeSmallActionBtn("arrow_right", 22, delegate { calMonth = calMonth.AddMonths(1); RebuildCalendar(); });
        prevMoBtn.Margin = new Thickness(0, 0, 4, 0);
        Grid.SetColumn(lblCalMonth, 0);
        Grid.SetColumn(prevMoBtn, 1);
        Grid.SetColumn(nextMoBtn, 2);
        calHdr.Children.Add(lblCalMonth);
        calHdr.Children.Add(prevMoBtn);
        calHdr.Children.Add(nextMoBtn);
        Grid.SetRow(calHdr, 0);
        Grid.SetRow(calGrid, 1);
        calWrap.Children.Add(calHdr);
        calWrap.Children.Add(calGrid);
        calCard.Child = calWrap;
        Grid.SetRow(calCard, 2);
        midGrid.Children.Add(calCard);

        Grid.SetColumn(midGrid, 2);
        homePane.Children.Add(midGrid);

        // Col 4: Notifications Feed
        var notifWrap = new Grid();
        notifWrap.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        notifWrap.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        var nHdr = new Grid { Margin = new Thickness(0, 0, 0, 6) };
        nHdr.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        nHdr.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var nTitle = AmbxstUi.MakeText("Notifications", 11.5, Brushes.White, FontWeights.SemiBold);
        nTitle.VerticalAlignment = VerticalAlignment.Center;
        var nClear = MakeSmallActionBtn("close", 22, delegate { notifications.Clear(); RebuildNotificationsList(); });
        nClear.ToolTip = "Clear notifications";
        Grid.SetColumn(nTitle, 0);
        Grid.SetColumn(nClear, 1);
        nHdr.Children.Add(nTitle);
        nHdr.Children.Add(nClear);
        Grid.SetRow(nHdr, 0);

        var nBodyHost = new Grid();
        var nScroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = notifListStack };
        nBodyHost.Children.Add(notifEmptyWatermark);
        nBodyHost.Children.Add(nScroll);
        Grid.SetRow(nBodyHost, 1);
        notifWrap.Children.Add(nHdr);
        notifWrap.Children.Add(nBodyHost);
        notifCard.Child = notifWrap;
        Grid.SetColumn(notifCard, 4);
        homePane.Children.Add(notifCard);

        // Col 6: Vertical Audio / Brightness Control Rail
        var railV = new Grid();
        railV.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        railV.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        railV.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        railV.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        btnRailBrightOrMode = MakeSmallActionBtn("sun", 28, delegate
        {
            actions.SetLightMode(!actions.GetLightMode());
        });
        btnRailBrightOrMode.ToolTip = "Toggle Light / Dark";
        btnRailBrightOrMode.Margin = new Thickness(0, 0, 0, 6);
        Grid.SetRow(btnRailBrightOrMode, 0);

        homeVolSlider = new AmbxstVerticalSlider(0.5, pal);
        homeVolSlider.Margin = new Thickness(0, 4, 0, 6);
        homeVolSlider.ValueChanged += delegate(double v)
        {
            audio.SetSpeakerVolume((float)v);
        };
        Grid.SetRow(homeVolSlider, 1);

        btnRailSpkMute = MakeSmallActionBtn("volume", 28, delegate
        {
            float v; bool m;
            if (audio.GetSpeaker(out v, out m)) audio.SetSpeakerMuted(!m);
        });
        btnRailSpkMute.ToolTip = "Mute Speaker";
        btnRailSpkMute.Margin = new Thickness(0, 0, 0, 5);
        Grid.SetRow(btnRailSpkMute, 2);

        btnRailMicMute = MakeSmallActionBtn("mic", 28, delegate
        {
            float v; bool m;
            if (audio.GetMic(out v, out m)) audio.SetMicMuted(!m);
        });
        btnRailMicMute.ToolTip = "Mute Microphone";
        Grid.SetRow(btnRailMicMute, 3);

        railV.Children.Add(btnRailBrightOrMode);
        railV.Children.Add(homeVolSlider);
        railV.Children.Add(btnRailSpkMute);
        railV.Children.Add(btnRailMicMute);
        rightRailCard.Child = railV;
        Grid.SetColumn(rightRailCard, 6);
        homePane.Children.Add(rightRailCard);

        RebuildCalendar();
        RebuildNotificationsList();
    }

    void BuildThemesTab()
    {
        themesPane.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        themesPane.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        themesPane.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        // Top controls row (matches Screenshot 1)
        var topRow = new Grid { Margin = new Thickness(0, 0, 0, 6) };
        topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(8) });
        topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(6) });
        topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(6) });
        topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(6) });
        topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var sGrid = new Grid();
        themeSearchPlaceholder.VerticalAlignment = VerticalAlignment.Center;
        themeSearchPlaceholder.IsHitTestVisible = false;
        themeSearchBox.PreviewMouseLeftButtonDown += delegate { actions.RequestInputFocus(themeSearchBox); };
        themeSearchBox.TextChanged += delegate
        {
            themeSearchPlaceholder.Visibility = string.IsNullOrEmpty(themeSearchBox.Text) ? Visibility.Visible : Visibility.Collapsed;
            RebuildThemesAndWallpapers();
        };
        sGrid.Children.Add(themeSearchPlaceholder);
        sGrid.Children.Add(themeSearchBox);
        themeSearchBoxBd.Child = sGrid;
        Grid.SetColumn(themeSearchBoxBd, 0);
        topRow.Children.Add(themeSearchBoxBd);

        btnOledPill = AmbxstUi.MakePillBtn("OLED", 30, pal, actions.GetOled(), delegate { actions.SetOled(!actions.GetOled()); });
        Grid.SetColumn(btnOledPill, 2);
        topRow.Children.Add(btnOledPill);

        btnTintPill = AmbxstUi.MakePillBtn("Tint", 30, pal, actions.GetTintEnabled(), delegate { actions.SetTintEnabled(!actions.GetTintEnabled()); });
        Grid.SetColumn(btnTintPill, 4);
        topRow.Children.Add(btnTintPill);

        btnLightPill = MakeSmallActionBtn("sun", 30, delegate { actions.SetLightMode(true); });
        btnLightPill.ToolTip = "Light Mode";
        Grid.SetColumn(btnLightPill, 6);
        topRow.Children.Add(btnLightPill);

        btnDarkPill = MakeSmallActionBtn("moon", 30, delegate { actions.SetLightMode(false); });
        btnDarkPill.ToolTip = "Dark Mode";
        Grid.SetColumn(btnDarkPill, 8);
        topRow.Children.Add(btnDarkPill);

        Grid.SetRow(topRow, 0);
        themesPane.Children.Add(topRow);

        Grid.SetRow(presetChipsPanel, 1);
        themesPane.Children.Add(presetChipsPanel);

        var wpScroll = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Content = wallpaperGrid
        };
        Grid.SetRow(wpScroll, 2);
        themesPane.Children.Add(wpScroll);
    }

    void BuildSystemTab()
    {
        systemPane.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(250) });
        systemPane.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(10) });
        systemPane.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var leftStack = new StackPanel { Orientation = Orientation.Vertical };
        var userRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 12) };
        var avatarBd = new Border { Width = 40, Height = 40, CornerRadius = new CornerRadius(20), Margin = new Thickness(0, 0, 10, 0) };
        avatarBd.Child = AmbxstIcons.MakeAmbxstMascot(Brushes.White, Brushes.Black, 24);
        var userTextCol = new StackPanel { Orientation = Orientation.Vertical, VerticalAlignment = VerticalAlignment.Center };
        lblSysUser.Text = Environment.UserName + " @ " + Environment.MachineName;
        lblSysOs.Text = "Windows Desktop · Uptime 0h";
        userTextCol.Children.Add(lblSysUser);
        userTextCol.Children.Add(lblSysOs);
        userRow.Children.Add(avatarBd);
        userRow.Children.Add(userTextCol);
        leftStack.Children.Add(userRow);

        leftStack.Children.Add(MakeSysMetricRow("CPU", lblSysCpuVal, barSysCpu));
        leftStack.Children.Add(MakeSysMetricRow("RAM", lblSysRamVal, barSysRam));
        leftStack.Children.Add(MakeSysMetricRow("Disk (C:)", lblSysDiskVal, barSysDisk));
        leftStack.Children.Add(MakeSysMetricRow("Network", lblSysNetVal, barSysNet));

        sysProfileCard.Child = leftStack;
        Grid.SetColumn(sysProfileCard, 0);
        systemPane.Children.Add(sysProfileCard);

        var rightGrid = new Grid();
        rightGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        rightGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        sysChartCanvas.Children.Add(lineChartCpu);
        sysChartCanvas.Children.Add(lineChartRam);
        sysChartCanvas.Children.Add(lineChartNet);
        Grid.SetRow(sysChartCanvas, 0);
        rightGrid.Children.Add(sysChartCanvas);

        var chartFoot = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 8, 0, 0) };
        var btnMinus = AmbxstUi.MakePillBtn("-", 24, pal, false, delegate
        {
            telemIntervalMs = Math.Max(500, telemIntervalMs - 500);
            lblTelemInterval.Text = telemIntervalMs + "ms";
        });
        lblTelemInterval.VerticalAlignment = VerticalAlignment.Center;
        lblTelemInterval.Margin = new Thickness(10, 0, 10, 0);
        var btnPlus = AmbxstUi.MakePillBtn("+", 24, pal, false, delegate
        {
            telemIntervalMs = Math.Min(4000, telemIntervalMs + 500);
            lblTelemInterval.Text = telemIntervalMs + "ms";
        });
        chartFoot.Children.Add(btnMinus);
        chartFoot.Children.Add(lblTelemInterval);
        chartFoot.Children.Add(btnPlus);
        Grid.SetRow(chartFoot, 1);
        rightGrid.Children.Add(chartFoot);

        sysChartCard.Child = rightGrid;
        Grid.SetColumn(sysChartCard, 2);
        systemPane.Children.Add(sysChartCard);
    }

    StackPanel MakeSysMetricRow(string label, TextBlock valLbl, Border fillBar)
    {
        var sp = new StackPanel { Orientation = Orientation.Vertical, Margin = new Thickness(0, 0, 0, 11) };
        var hdr = new Grid { Margin = new Thickness(0, 0, 0, 4) };
        hdr.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        hdr.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var l = AmbxstUi.MakeText(label, 11, AmbxstPalette.Brush(pal.TextMuted), FontWeights.SemiBold);
        Grid.SetColumn(l, 0);
        Grid.SetColumn(valLbl, 1);
        hdr.Children.Add(l);
        hdr.Children.Add(valLbl);

        var track = new Border { Height = 6, CornerRadius = new CornerRadius(3), Background = AmbxstPalette.Brush(pal.BgControl), ClipToBounds = true };
        fillBar.CornerRadius = new CornerRadius(3);
        fillBar.Width = 20;
        track.Child = fillBar;

        sp.Children.Add(hdr);
        sp.Children.Add(track);
        return sp;
    }

    void BuildLauncherTab()
    {
        launcherPane.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        launcherPane.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        var sGrid = new Grid();
        launchPlaceholder.VerticalAlignment = VerticalAlignment.Center;
        launchPlaceholder.IsHitTestVisible = false;
        launchSearchBox.PreviewMouseLeftButtonDown += delegate { actions.RequestInputFocus(launchSearchBox); };
        launchSearchBox.PreviewKeyDown += OnLauncherKeyDown;
        launchSearchBox.TextChanged += delegate
        {
            launchPlaceholder.Visibility = string.IsNullOrEmpty(launchSearchBox.Text) ? Visibility.Visible : Visibility.Collapsed;
            launchSelectedIdx = 0;
            RebuildLauncherResults();
        };
        sGrid.Children.Add(launchPlaceholder);
        sGrid.Children.Add(launchSearchBox);
        launchSearchBd.Child = sGrid;
        Grid.SetRow(launchSearchBd, 0);
        launcherPane.Children.Add(launchSearchBd);

        var scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = launchResultsStack };
        Grid.SetRow(scroll, 1);
        launcherPane.Children.Add(scroll);
    }

    void BuildPowerTab()
    {
        string[,] tools = {
            { "camera", "Screenshot", "snip" },
            { "calc", "Calculator", "calc" },
            { "cpu", "Task Manager", "taskmgr" },
            { "terminal", "Terminal", "term" },
            { "settings", "DiyarDesk Settings", "settings" }
        };
        for (int i = 0; i < 5; i++)
        {
            string icon = tools[i, 0];
            string lbl = tools[i, 1];
            string cmd = tools[i, 2];
            var card = new Border { Padding = new Thickness(12, 8, 12, 8), Margin = new Thickness(5), Cursor = Cursors.Hand };
            var sp = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            sp.Children.Add(AmbxstIcons.MakeIcon(icon, AmbxstPalette.Brush(pal.Text), 15));
            var t = AmbxstUi.MakeText(lbl, 11.5, AmbxstPalette.Brush(pal.Text), FontWeights.SemiBold);
            t.Margin = new Thickness(7, 0, 0, 0);
            t.VerticalAlignment = VerticalAlignment.Center;
            sp.Children.Add(t);
            card.Child = sp;
            card.Background = AmbxstPalette.Brush(pal.BgControl, 0.85);
            AmbxstPalette.ApplySurfaceBorder(card, pal, 0.9, false);
            string captured = cmd;
            card.MouseLeftButtonDown += delegate(object s, MouseButtonEventArgs e)
            {
                e.Handled = true;
                ExecuteQuickTool(captured);
            };
            toolCardBorders.Add(card);
            toolsRow.Children.Add(card);
        }

        string[,] pwr = {
            { "lock", "Lock", "lock" },
            { "sleep", "Sleep", "sleep" },
            { "logout", "Sign Out", "logout" },
            { "reboot", "Reboot", "reboot" },
            { "power", "Shut Down", "shutdown" }
        };
        for (int i = 0; i < 5; i++)
        {
            string icon = pwr[i, 0];
            string lbl = pwr[i, 1];
            string act = pwr[i, 2];
            var col = new StackPanel { Orientation = Orientation.Vertical, Margin = new Thickness(12, 0, 12, 0), Cursor = Cursors.Hand };
            var circle = new Border { Width = 54, Height = 54, CornerRadius = new CornerRadius(27), Margin = new Thickness(0, 0, 0, 6), Tag = act };
            circle.Background = AmbxstPalette.Brush(pal.BgControl, 0.90);
            AmbxstPalette.ApplySurfaceBorder(circle, pal, 0.9, false);
            circle.Child = AmbxstIcons.MakeIcon(icon, AmbxstPalette.Brush(act == "shutdown" ? pal.Error : pal.Text), 22);
            var t = AmbxstUi.MakeText(lbl, 11, AmbxstPalette.Brush(pal.Text), FontWeights.SemiBold);
            t.HorizontalAlignment = HorizontalAlignment.Center;
            col.Children.Add(circle);
            col.Children.Add(t);
            powerCircleBorders.Add(circle);
            string capturedAct = act;
            col.MouseLeftButtonDown += delegate(object s, MouseButtonEventArgs e)
            {
                e.Handled = true;
                actions.CloseNotch();
                if (capturedAct == "lock") WinPowerActions.Lock();
                else if (capturedAct == "sleep") WinPowerActions.Sleep();
                else if (capturedAct == "logout") WinPowerActions.Logout();
                else if (capturedAct == "reboot") WinPowerActions.Reboot();
                else if (capturedAct == "shutdown") WinPowerActions.Shutdown();
            };
            powerRow.Children.Add(col);
        }

        powerPane.Children.Add(toolsRow);
        powerPane.Children.Add(powerRow);
    }

    void ExecuteQuickTool(string cmd)
    {
        actions.CloseNotch();
        try
        {
            if (cmd == "snip") WinPowerActions.OpenSnippingTool();
            else if (cmd == "calc") Process.Start(new ProcessStartInfo("calc.exe") { UseShellExecute = true });
            else if (cmd == "taskmgr") Process.Start(new ProcessStartInfo("taskmgr.exe") { UseShellExecute = true });
            else if (cmd == "term")
            {
                try { Process.Start(new ProcessStartInfo("wt.exe") { UseShellExecute = true }); }
                catch { Process.Start(new ProcessStartInfo("cmd.exe") { UseShellExecute = true }); }
            }
            else if (cmd == "settings") actions.OpenSettings();
        }
        catch { }
    }

    Border MakeSmallActionBtn(string iconName, double size, Action onClick)
    {
        return AmbxstUi.MakeIconBtn(iconName, size, Math.Round(size * 0.48), pal, onClick);
    }

    Border MakeQuickToggle(string iconName, string tip, Action onClick)
    {
        var bd = AmbxstUi.MakeIconBtn(iconName, 36, 15, pal, onClick);
        bd.ToolTip = tip;
        bd.Margin = new Thickness(2, 0, 2, 0);
        return bd;
    }

    public void SetExpanded(bool open, string tab)
    {
        expanded = open;
        if (!string.IsNullOrEmpty(tab)) activeTab = tab.ToLowerInvariant();
        compactPill.Visibility = expanded ? Visibility.Collapsed : Visibility.Visible;
        expandedPanel.Visibility = expanded ? Visibility.Visible : Visibility.Collapsed;
        if (expanded)
        {
            noticeHideTimer.Stop();
            noticeBanner.Visibility = Visibility.Collapsed;
            SwitchTab(activeTab);
        }
    }

    public void SwitchTab(string tab)
    {
        activeTab = string.IsNullOrEmpty(tab) ? "home" : tab.ToLowerInvariant();
        homePane.Visibility = activeTab == "home" ? Visibility.Visible : Visibility.Collapsed;
        themesPane.Visibility = activeTab == "themes" ? Visibility.Visible : Visibility.Collapsed;
        systemPane.Visibility = activeTab == "system" ? Visibility.Visible : Visibility.Collapsed;
        launcherPane.Visibility = activeTab == "launcher" ? Visibility.Visible : Visibility.Collapsed;
        powerPane.Visibility = activeTab == "power" ? Visibility.Visible : Visibility.Collapsed;

        RefreshRailStyles();
        if (activeTab == "themes") RebuildThemesAndWallpapers();
        else if (activeTab == "launcher")
        {
            appIndexer.EnsureIndexedAsync();
            launchSearchBox.Text = "";
            launchSelectedIdx = 0;
            RebuildLauncherResults();
            actions.RequestInputFocus(launchSearchBox);
            Dispatcher.BeginInvoke(DispatcherPriority.Input, (Action)delegate
            {
                launchSearchBox.Focus();
                Keyboard.Focus(launchSearchBox);
            });
        }
    }

    public void PostNotice(string title, string body)
    {
        notifications.Insert(0, new NotifEntry
        {
            Title = title ?? "Ambxst",
            Body = body ?? "",
            TimeStr = DateTime.Now.ToString("HH:mm")
        });
        if (notifications.Count > 24) notifications.RemoveAt(notifications.Count - 1);
        RebuildNotificationsList();

        if (!expanded && !actions.GetDndEnabled() && actions.GetShowNotch())
        {
            noticeTitleLbl.Text = title ?? "Ambxst";
            noticeBodyLbl.Text = body ?? "";
            noticeBanner.Visibility = Visibility.Visible;
            noticeHideTimer.Stop();
            noticeHideTimer.Start();
        }
    }

    public void UpdateMedia(CaelestiaMediaSnapshot snap)
    {
        lastMedia = snap ?? new CaelestiaMediaSnapshot();
        string title = !string.IsNullOrEmpty(lastMedia.Title) ? lastMedia.Title : "Ambxst";
        string artist = !string.IsNullOrEmpty(lastMedia.Artist) ? lastMedia.Artist : "Ready";
        compactTrackLbl.Text = lastMedia.Active ? (title + (string.IsNullOrEmpty(lastMedia.Artist) ? "" : " · " + lastMedia.Artist)) : "Ambxst";
        lblMediaTitle.Text = lastMedia.Active ? title : "No Media Playing";
        lblMediaArtist.Text = lastMedia.Active ? artist : "Play audio to sync controls";
        lblMediaTime.Text = FormatSec(lastMedia.PosSec) + " / " + FormatSec(lastMedia.DurSec);

        if (!string.Equals(lastArtDataUrl, lastMedia.ArtDataUrl ?? "", StringComparison.Ordinal))
        {
            lastArtDataUrl = lastMedia.ArtDataUrl ?? "";
            cachedArtBmp = DecodeDataUrlBitmap(lastArtDataUrl);
            if (cachedArtBmp != null)
            {
                compactArtImg.Source = cachedArtBmp;
                compactArtBd.Child = compactArtImg;
                mediaArtImg.Source = cachedArtBmp;
                mediaArtCircle.Child = mediaArtImg;
            }
            else
            {
                compactArtBd.Child = compactMascotHost;
                mediaArtCircle.Child = mediaArtFallback;
            }
        }

        string playIco = lastMedia.Playing ? "pause" : "play";
        compactPlayIcon.Content = AmbxstIcons.MakeIcon(playIco, AmbxstPalette.Brush(pal.Text), 10);
        if (btnMediaPlay != null)
            btnMediaPlay.Child = AmbxstIcons.MakeIcon(playIco, AmbxstPalette.Brush(pal.OnAccent), 15);
    }

    public void TickAnimationAndAudio(double dtSec)
    {
        if (lastMedia != null && lastMedia.Playing)
            wavePhase += dtSec * 5.2;
        UpdateWaveVisual();

        if (expanded && activeTab == "home" && homeVolSlider != null && !homeVolSlider.IsDragging)
        {
            float v; bool m;
            if (audio.GetSpeaker(out v, out m))
                homeVolSlider.Value = m ? 0.0 : v;
            RefreshRailMuteIcons();
        }
    }

    public void UpdateTelemetry(WinPerformanceMonitor perf, int dtMs)
    {
        if (!expanded || activeTab != "system" || perf == null) return;
        telemAccumMs += dtMs;
        if (telemAccumMs < telemIntervalMs) return;
        telemAccumMs = 0;

        lblSysOs.Text = string.Format(CultureInfo.InvariantCulture, "Windows · Up {0}h {1}m", (int)perf.Uptime.TotalHours, perf.Uptime.Minutes);
        lblSysCpuVal.Text = string.Format(CultureInfo.InvariantCulture, "{0:0}%", perf.CpuPct);
        lblSysRamVal.Text = string.Format(CultureInfo.InvariantCulture, "{0:0.0} / {1:0.0} GB ({2:0}%)", perf.MemUsedGb, perf.MemTotalGb, perf.MemPct);
        lblSysDiskVal.Text = string.Format(CultureInfo.InvariantCulture, "{0:0}%", perf.DiskPrimaryPct);
        lblSysNetVal.Text = string.Format(CultureInfo.InvariantCulture, "↓ {0:0}  ↑ {1:0} KB/s", perf.NetDownKbs, perf.NetUpKbs);

        double maxBar = 216.0;
        barSysCpu.Width = Math.Max(4.0, maxBar * Math.Min(1.0, perf.CpuPct / 100.0));
        barSysRam.Width = Math.Max(4.0, maxBar * Math.Min(1.0, perf.MemPct / 100.0));
        barSysDisk.Width = Math.Max(4.0, maxBar * Math.Min(1.0, perf.DiskPrimaryPct / 100.0));
        double netNorm = Math.Min(1.0, (perf.NetDownKbs + perf.NetUpKbs) / 2048.0);
        barSysNet.Width = Math.Max(4.0, maxBar * netNorm);

        UpdateTelemetryChart(perf);
    }

    void UpdateTelemetryChart(WinPerformanceMonitor perf)
    {
        double w = sysChartCanvas.ActualWidth;
        double h = sysChartCanvas.ActualHeight;
        if (w < 40 || h < 40) { w = 440; h = 260; }

        lineChartCpu.Points = BuildSeriesPoints(perf.CpuHistory, 100.0, w, h);
        lineChartRam.Points = BuildSeriesPoints(perf.MemHistory, 100.0, w, h);
        float maxNet = 50f;
        for (int i = 0; i < perf.NetDownHistory.Length; i++)
            if (perf.NetDownHistory[i] > maxNet) maxNet = perf.NetDownHistory[i];
        lineChartNet.Points = BuildSeriesPoints(perf.NetDownHistory, maxNet, w, h);
    }

    static PointCollection BuildSeriesPoints(float[] arr, double maxVal, double w, double h)
    {
        var pts = new PointCollection();
        if (arr == null || arr.Length < 2) return pts;
        for (int i = 0; i < arr.Length; i++)
        {
            double x = (double)i / (arr.Length - 1) * w;
            double norm = Math.Max(0.0, Math.Min(1.0, arr[i] / maxVal));
            double y = h - 8.0 - norm * (h - 16.0);
            pts.Add(new Point(x, y));
        }
        return pts;
    }

    void UpdateWaveVisual()
    {
        // Compact horizontal wave
        var pts = new PointCollection();
        bool playing = lastMedia != null && lastMedia.Playing;
        double amp = playing ? 3.2 : 0.4;
        for (int i = 0; i <= 24; i++)
        {
            double x = i * (94.0 / 24.0);
            double y = 9.0 + Math.Sin(i * 0.65 - wavePhase) * amp;
            pts.Add(new Point(x, y));
        }
        compactWaveLine.Points = pts;

        // Circular wavy progress ring on Home tab
        if (expanded && activeTab == "home")
        {
            var rPts = new PointCollection();
            double frac = (lastMedia != null && lastMedia.DurSec > 0.5)
                ? Math.Max(0.04, Math.Min(1.0, lastMedia.PosSec / lastMedia.DurSec))
                : (playing ? 0.65 : 0.25);
            int steps = Math.Max(8, (int)Math.Round(72 * frac));
            double cx = 57.0, cy = 57.0, baseR = 52.0;
            for (int i = 0; i <= steps; i++)
            {
                double ang = -Math.PI * 0.5 + (2.0 * Math.PI * i / 72.0);
                double ripple = playing ? Math.Sin(i * 0.9 - wavePhase) * 2.2 : 0.0;
                double r = baseR + ripple;
                rPts.Add(new Point(cx + Math.Cos(ang) * r, cy + Math.Sin(ang) * r));
            }
            mediaWaveRing.Points = rPts;
        }
    }

    void RebuildCalendar()
    {
        calGrid.Children.Clear();
        lblCalMonth.Text = calMonth.ToString("MMMM yyyy", CultureInfo.InvariantCulture);
        string[] dows = { "Mo", "Tu", "We", "Th", "Fr", "Sa", "Su" };
        for (int i = 0; i < 7; i++)
        {
            var t = AmbxstUi.MakeText(dows[i], 9.5, AmbxstPalette.Brush(pal.TextMuted), FontWeights.SemiBold);
            t.HorizontalAlignment = HorizontalAlignment.Center;
            t.VerticalAlignment = VerticalAlignment.Center;
            calGrid.Children.Add(t);
        }

        DateTime first = new DateTime(calMonth.Year, calMonth.Month, 1);
        int offset = ((int)first.DayOfWeek + 6) % 7;
        int days = DateTime.DaysInMonth(calMonth.Year, calMonth.Month);
        DateTime today = DateTime.Today;

        for (int i = 0; i < 42; i++)
        {
            int dayNum = i - offset + 1;
            if (dayNum < 1 || dayNum > days)
            {
                calGrid.Children.Add(new Border());
                continue;
            }
            bool isToday = calMonth.Year == today.Year && calMonth.Month == today.Month && dayNum == today.Day;
            var t = AmbxstUi.MakeText(dayNum.ToString(CultureInfo.InvariantCulture), 10,
                AmbxstPalette.Brush(isToday ? pal.OnAccent : pal.Text),
                isToday ? FontWeights.Bold : FontWeights.Normal);
            t.HorizontalAlignment = HorizontalAlignment.Center;
            t.VerticalAlignment = VerticalAlignment.Center;
            var cell = new Border
            {
                Width = 22,
                Height = 22,
                CornerRadius = new CornerRadius(pal.SurfaceStyle == "win95_bevel" ? 0 : 11),
                Background = isToday ? AmbxstPalette.Brush(pal.Accent) : Brushes.Transparent,
                Child = t
            };
            calGrid.Children.Add(cell);
        }
    }

    void RebuildNotificationsList()
    {
        notifListStack.Children.Clear();
        notifEmptyWatermark.Visibility = notifications.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        for (int i = 0; i < notifications.Count; i++)
        {
            NotifEntry n = notifications[i];
            var card = new Border
            {
                CornerRadius = new CornerRadius(pal.SurfaceStyle == "win95_bevel" ? 0 : 8),
                Padding = new Thickness(8, 6, 8, 6),
                Margin = new Thickness(0, 0, 0, 5),
                Background = AmbxstPalette.Brush(pal.BgControl, 0.78)
            };
            var sp = new StackPanel { Orientation = Orientation.Vertical };
            var hdr = new Grid();
            hdr.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            hdr.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var tl = AmbxstUi.MakeText(n.Title, 10.5, AmbxstPalette.Brush(pal.Text), FontWeights.SemiBold);
            var tm = AmbxstUi.MakeText(n.TimeStr, 9.5, AmbxstPalette.Brush(pal.TextMuted), FontWeights.Normal);
            Grid.SetColumn(tl, 0);
            Grid.SetColumn(tm, 1);
            hdr.Children.Add(tl);
            hdr.Children.Add(tm);
            var bd = AmbxstUi.MakeText(n.Body, 10, AmbxstPalette.Brush(pal.TextMuted), FontWeights.Normal);
            sp.Children.Add(hdr);
            if (!string.IsNullOrEmpty(n.Body)) sp.Children.Add(bd);
            card.Child = sp;
            notifListStack.Children.Add(card);
        }
    }

    public void RebuildThemesAndWallpapers()
    {
        string q = (themeSearchBox.Text ?? "").Trim().ToLowerInvariant();
        string curPreset = actions.GetPresetId();

        presetChipsPanel.Children.Clear();
        for (int i = 0; i < AmbxstPalette.PresetIds.Length; i++)
        {
            string pid = AmbxstPalette.PresetIds[i];
            string plabel = AmbxstPalette.PresetLabels[i];
            if (!string.IsNullOrEmpty(q) && !plabel.ToLowerInvariant().Contains(q) && !pid.ToLowerInvariant().Contains(q))
                continue;

            AmbxstPresetDef def = AmbxstPalette.GetPresetDef(pid);
            bool active = string.Equals(pid, curPreset, StringComparison.OrdinalIgnoreCase);

            var sp = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            var dot = new Border
            {
                Width = 9,
                Height = 9,
                CornerRadius = new CornerRadius(4.5),
                Background = AmbxstPalette.Brush(def.Accent),
                BorderBrush = AmbxstPalette.Brush(def.BgBase),
                BorderThickness = new Thickness(1),
                Margin = new Thickness(0, 0, 5, 0)
            };
            var lbl = AmbxstUi.MakeText(plabel, 10.5, AmbxstPalette.Brush(active ? pal.OnAccent : pal.Text), FontWeights.SemiBold);
            sp.Children.Add(dot);
            sp.Children.Add(lbl);

            var chip = new Border
            {
                Height = 25,
                Padding = new Thickness(8, 0, 8, 0),
                Margin = new Thickness(0, 0, 5, 5),
                CornerRadius = new CornerRadius(pal.SurfaceStyle == "win95_bevel" ? 0 : 7),
                Background = active ? AmbxstPalette.Brush(pal.Accent) : AmbxstPalette.Brush(pal.BgControl, 0.85),
                Cursor = Cursors.Hand,
                Child = sp
            };
            AmbxstPalette.ApplySurfaceBorder(chip, pal, 0.9, active);
            string capturedPid = pid;
            chip.MouseLeftButtonDown += delegate(object s, MouseButtonEventArgs e)
            {
                e.Handled = true;
                actions.ApplyPreset(capturedPid, true);
            };
            presetChipsPanel.Children.Add(chip);
        }

        wallpaperGrid.Children.Clear();
        List<SwitcherThemeItem> items = actions.GetWallpaperItems();
        string pageDir = actions.GetPageDir();
        string activeWp = actions.GetActiveThemeId() ?? "";
        int shown = 0;
        for (int i = 0; i < items.Count && shown < 40; i++)
        {
            SwitcherThemeItem item = items[i];
            if (!string.IsNullOrEmpty(q) && !(item.Name ?? "").ToLowerInvariant().Contains(q) && !(item.Id ?? "").ToLowerInvariant().Contains(q))
                continue;
            shown++;

            bool isCur = string.Equals(item.Id, activeWp, StringComparison.OrdinalIgnoreCase);
            var inner = new Grid { ClipToBounds = true };
            BitmapSource bmp = LoadThemeThumb(pageDir, item.Id);
            if (bmp != null)
                inner.Children.Add(new Image { Source = bmp, Stretch = Stretch.UniformToFill });
            else
                inner.Children.Add(new Border { Background = BuildGradientBrush(item.Gradient) });

            var shade = new Border { Background = AmbxstPalette.Brush(Colors.Black, 0.45), VerticalAlignment = VerticalAlignment.Bottom, Padding = new Thickness(4, 2, 4, 2) };
            var nm = AmbxstUi.MakeText(isCur ? "CURRENT" : (item.Name ?? item.Id), 9.5, Brushes.White, FontWeights.Bold);
            nm.HorizontalAlignment = HorizontalAlignment.Center;
            shade.Child = nm;
            inner.Children.Add(shade);

            var card = new Border
            {
                Height = 64,
                Margin = new Thickness(3),
                CornerRadius = new CornerRadius(pal.SurfaceStyle == "win95_bevel" ? 0 : 8),
                BorderThickness = new Thickness(isCur ? 2.0 : 1.0),
                BorderBrush = isCur ? AmbxstPalette.Brush(pal.Accent) : AmbxstPalette.Brush(pal.Border, 0.45),
                Cursor = Cursors.Hand,
                ClipToBounds = true,
                Child = inner
            };
            string capturedId = item.Id;
            card.MouseLeftButtonDown += delegate(object s, MouseButtonEventArgs e)
            {
                e.Handled = true;
                actions.SwitchWallpaper(capturedId);
                RebuildThemesAndWallpapers();
            };
            wallpaperGrid.Children.Add(card);
        }
    }

    void OnLauncherKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Down)
        {
            if (launchRows.Count > 0) { launchSelectedIdx = (launchSelectedIdx + 1) % launchRows.Count; RefreshLauncherHighlight(); }
            e.Handled = true;
        }
        else if (e.Key == Key.Up)
        {
            if (launchRows.Count > 0) { launchSelectedIdx = (launchSelectedIdx - 1 + launchRows.Count) % launchRows.Count; RefreshLauncherHighlight(); }
            e.Handled = true;
        }
        else if (e.Key == Key.Enter)
        {
            if (launchRows.Count > 0 && launchSelectedIdx >= 0 && launchSelectedIdx < launchRows.Count)
                ExecuteLauncherRow(launchRows[launchSelectedIdx]);
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            actions.CloseNotch();
            e.Handled = true;
        }
    }

    void RebuildLauncherResults()
    {
        launchRows.Clear();
        launchResultsStack.Children.Clear();
        string q = (launchSearchBox.Text ?? "").Trim();

        string mathResult;
        if (WinExpressionEvaluator.TryEvaluate(q, out mathResult))
        {
            launchRows.Add(new LauncherRow { Kind = "calc", Title = "= " + mathResult, Subtitle = "Click or press Enter to copy result", Payload = mathResult });
        }

        List<WinAppEntry> apps = appIndexer.Search(q, 14);
        for (int i = 0; i < apps.Count; i++)
        {
            launchRows.Add(new LauncherRow { Kind = "app", Title = apps[i].Name, Subtitle = apps[i].LaunchPath, App = apps[i] });
        }

        for (int i = 0; i < launchRows.Count; i++)
        {
            LauncherRow row = launchRows[i];
            bool sel = i == launchSelectedIdx;
            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(28) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            FrameworkElement icoEl;
            ImageSource appBmp = row.App != null ? GetAppIcon(row.App.LaunchPath) : null;
            if (appBmp != null)
                icoEl = new Image { Width = 20, Height = 20, Source = appBmp, VerticalAlignment = VerticalAlignment.Center };
            else
                icoEl = AmbxstIcons.MakeIcon(row.Kind == "calc" ? "calc" : "apps", AmbxstPalette.Brush(sel ? pal.OnAccent : pal.Text), 16);

            var txtCol = new StackPanel { Orientation = Orientation.Vertical, Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            txtCol.Children.Add(AmbxstUi.MakeText(row.Title, 12, AmbxstPalette.Brush(sel ? pal.OnAccent : pal.Text), FontWeights.SemiBold));
            txtCol.Children.Add(AmbxstUi.MakeText(row.Subtitle, 10, AmbxstPalette.Brush(sel ? pal.OnAccent : pal.TextMuted), FontWeights.Normal));

            Grid.SetColumn(icoEl, 0);
            Grid.SetColumn(txtCol, 1);
            grid.Children.Add(icoEl);
            grid.Children.Add(txtCol);

            var bd = new Border
            {
                Padding = new Thickness(10, 6, 10, 6),
                Margin = new Thickness(0, 0, 0, 4),
                CornerRadius = new CornerRadius(pal.SurfaceStyle == "win95_bevel" ? 0 : 9),
                Background = sel ? AmbxstPalette.Brush(pal.Accent) : AmbxstPalette.Brush(pal.BgControl, 0.55),
                Cursor = Cursors.Hand,
                Child = grid
            };
            LauncherRow captured = row;
            bd.MouseLeftButtonDown += delegate(object s, MouseButtonEventArgs e)
            {
                e.Handled = true;
                ExecuteLauncherRow(captured);
            };
            launchResultsStack.Children.Add(bd);
        }
    }

    void RefreshLauncherHighlight()
    {
        RebuildLauncherResults();
    }

    void ExecuteLauncherRow(LauncherRow row)
    {
        if (row == null) return;
        actions.CloseNotch();
        if (row.Kind == "calc")
        {
            try { System.Windows.Clipboard.SetText(row.Payload ?? ""); } catch { }
            actions.PostNotchNotice("Calculator", "Copied: " + row.Payload);
        }
        else if (row.App != null)
        {
            WinAppIndexer.Launch(row.App);
        }
    }

    void RefreshRailStyles()
    {
        foreach (KeyValuePair<string, Border> kv in railButtons)
        {
            bool sel = string.Equals(kv.Key, activeTab, StringComparison.OrdinalIgnoreCase);
            string ico = kv.Key == "__settings__" ? "settings" : (kv.Key == "themes" ? "palette" : (kv.Key == "system" ? "heart" : (kv.Key == "launcher" ? "sparkles" : (kv.Key == "power" ? "power" : "home"))));
            kv.Value.CornerRadius = new CornerRadius(pal.SurfaceStyle == "win95_bevel" ? 0 : 10);
            kv.Value.Background = sel ? AmbxstPalette.Brush(pal.Accent) : AmbxstPalette.Brush(pal.BgControl, 0.72);
            kv.Value.Child = AmbxstIcons.MakeIcon(ico, AmbxstPalette.Brush(sel ? pal.OnAccent : pal.Text), 17);
        }
    }

    void RefreshQuickToggleStates()
    {
        if (togDnd != null)
        {
            bool on = actions.GetDndEnabled();
            togDnd.Background = on ? AmbxstPalette.Brush(pal.Accent) : AmbxstPalette.Brush(pal.BgControl, 0.85);
            togDnd.Child = AmbxstIcons.MakeIcon("dnd", AmbxstPalette.Brush(on ? pal.OnAccent : pal.Text), 15);
        }
        if (togCoffee != null)
        {
            bool on = WinPowerActions.KeepAwakeActive;
            togCoffee.Background = on ? AmbxstPalette.Brush(pal.Accent) : AmbxstPalette.Brush(pal.BgControl, 0.85);
            togCoffee.Child = AmbxstIcons.MakeIcon("coffee", AmbxstPalette.Brush(on ? pal.OnAccent : pal.Text), 15);
        }
        if (togGame != null)
        {
            bool on = actions.GetGameModeEnabled();
            togGame.Background = on ? AmbxstPalette.Brush(pal.Accent) : AmbxstPalette.Brush(pal.BgControl, 0.85);
            togGame.Child = AmbxstIcons.MakeIcon("gamepad", AmbxstPalette.Brush(on ? pal.OnAccent : pal.Text), 15);
        }
    }

    void RefreshRailMuteIcons()
    {
        float v; bool m;
        if (btnRailSpkMute != null && audio.GetSpeaker(out v, out m))
        {
            btnRailSpkMute.Background = m ? AmbxstPalette.Brush(pal.Error, 0.85) : AmbxstPalette.Brush(pal.BgControl, 0.85);
            btnRailSpkMute.Child = AmbxstIcons.MakeIcon(m ? "mute" : "volume", AmbxstPalette.Brush(m ? Colors.White : pal.Text), 14);
        }
        if (btnRailMicMute != null && audio.GetMic(out v, out m))
        {
            btnRailMicMute.Background = m ? AmbxstPalette.Brush(pal.Error, 0.85) : AmbxstPalette.Brush(pal.BgControl, 0.85);
            btnRailMicMute.Child = AmbxstIcons.MakeIcon(m ? "mic_off" : "mic", AmbxstPalette.Brush(m ? Colors.White : pal.Text), 14);
        }
    }

    public void ApplyVisualStyle(AmbxstPalette palette, double op)
    {
        pal = palette;
        opacity = op;
        bool isSquished = string.Equals(actions.GetPillStyle(), "squished", StringComparison.OrdinalIgnoreCase);
        bool isAttachedTop = string.Equals(actions.GetBarStyle(), "attached", StringComparison.OrdinalIgnoreCase)
            && string.Equals(actions.GetBarPos(), "top", StringComparison.OrdinalIgnoreCase);

        double r = pal.SurfaceStyle == "win95_bevel" ? 0.0 : pal.CornerRadius;
        compactPill.Height = isSquished ? 28.0 : 34.0;
        compactPill.Padding = new Thickness(10, 0, 10, 0);
        compactPill.CornerRadius = isAttachedTop ? new CornerRadius(0, 0, r, r) : new CornerRadius(r);
        compactPill.Background = AmbxstPalette.MakeSurfaceBrush(pal, opacity);
        compactPill.Effect = AmbxstPalette.MakeShadow(pal);
        AmbxstPalette.ApplySurfaceBorder(compactPill, pal, opacity, false);

        compactMascotHost.Content = AmbxstIcons.MakeAmbxstMascot(AmbxstPalette.Brush(pal.Accent), AmbxstPalette.Brush(pal.BgBase), 16);
        compactPlayBtn.Background = AmbxstPalette.Brush(pal.BgControl, 0.90);
        compactWaveLine.Stroke = AmbxstPalette.Brush(pal.MediaAccent);
        compactTrackLbl.Foreground = AmbxstPalette.Brush(pal.Text);
        compactExpandIconBd.Background = AmbxstPalette.Brush(pal.BgControl, 0.70);
        compactExpandIconBd.Child = AmbxstIcons.MakeIcon("apps", AmbxstPalette.Brush(pal.TextMuted), 11);

        noticeBanner.CornerRadius = new CornerRadius(r);
        noticeBanner.Background = AmbxstPalette.MakeSurfaceBrush(pal, Math.Min(1.0, opacity + 0.04));
        noticeBanner.Effect = AmbxstPalette.MakeShadow(pal);
        AmbxstPalette.ApplySurfaceBorder(noticeBanner, pal, opacity, false);
        noticeTitleLbl.Foreground = AmbxstPalette.Brush(pal.Text);
        noticeBodyLbl.Foreground = AmbxstPalette.Brush(pal.TextMuted);

        expandedPanel.CornerRadius = isAttachedTop ? new CornerRadius(0, 0, r, r) : new CornerRadius(r);
        expandedPanel.Background = AmbxstPalette.MakeSurfaceBrush(pal, opacity);
        expandedPanel.Effect = AmbxstPalette.MakeShadow(pal);
        AmbxstPalette.ApplySurfaceBorder(expandedPanel, pal, opacity, false);

        Border[] innerCards = { mediaCard, calCard, notifCard, rightRailCard, sysProfileCard, sysChartCard };
        for (int i = 0; i < innerCards.Length; i++)
        {
            innerCards[i].CornerRadius = new CornerRadius(pal.SurfaceStyle == "win95_bevel" ? 0 : Math.Max(8, r - 2));
            innerCards[i].Background = AmbxstPalette.Brush(pal.BgElevated, pal.IsLight ? 0.85 : 0.75);
            AmbxstPalette.ApplySurfaceBorder(innerCards[i], pal, opacity, false);
        }

        mediaRingBg.Stroke = AmbxstPalette.Brush(pal.BgControl, 0.85);
        mediaWaveRing.Stroke = AmbxstPalette.Brush(pal.MediaAccent);
        mediaArtFallback.Content = AmbxstIcons.MakeAmbxstMascot(AmbxstPalette.Brush(pal.Accent), AmbxstPalette.Brush(pal.BgBase), 44);
        mediaArtCircle.Background = AmbxstPalette.Brush(pal.BgControl);
        lblMediaTitle.Foreground = AmbxstPalette.Brush(pal.Text);
        lblMediaArtist.Foreground = AmbxstPalette.Brush(pal.TextMuted);
        lblMediaTime.Foreground = AmbxstPalette.Brush(pal.TextMuted);

        if (btnMediaPlay != null) btnMediaPlay.Background = AmbxstPalette.Brush(pal.Accent);
        if (btnMediaPrev != null) { btnMediaPrev.Background = AmbxstPalette.Brush(pal.BgControl); btnMediaPrev.Child = AmbxstIcons.MakeIcon("prev", AmbxstPalette.Brush(pal.Text), 13); }
        if (btnMediaNext != null) { btnMediaNext.Background = AmbxstPalette.Brush(pal.BgControl); btnMediaNext.Child = AmbxstIcons.MakeIcon("next", AmbxstPalette.Brush(pal.Text), 13); }
        if (btnMediaShuffle != null) { btnMediaShuffle.Background = AmbxstPalette.Brush(pal.BgControl); btnMediaShuffle.Child = AmbxstIcons.MakeIcon("shuffle", AmbxstPalette.Brush(pal.Text), 13); }

        lblCalMonth.Foreground = AmbxstPalette.Brush(pal.Text);
        notifEmptyWatermark.Children.Clear();
        notifEmptyWatermark.Children.Add(AmbxstIcons.MakeAmbxstMascot(AmbxstPalette.Brush(pal.TextMuted, 0.28), AmbxstPalette.Brush(pal.BgElevated), 42));

        if (homeVolSlider != null) homeVolSlider.ApplyPalette(pal);

        themeSearchBoxBd.CornerRadius = new CornerRadius(pal.SurfaceStyle == "win95_bevel" ? 0 : 8);
        themeSearchBoxBd.Background = AmbxstPalette.Brush(pal.BgControl, 0.85);
        AmbxstPalette.ApplySurfaceBorder(themeSearchBoxBd, pal, opacity, false);
        themeSearchBox.Foreground = AmbxstPalette.Brush(pal.Text);
        themeSearchBox.CaretBrush = AmbxstPalette.Brush(pal.Accent);
        themeSearchPlaceholder.Foreground = AmbxstPalette.Brush(pal.TextMuted);

        launchSearchBd.CornerRadius = new CornerRadius(pal.SurfaceStyle == "win95_bevel" ? 0 : 10);
        launchSearchBd.Background = AmbxstPalette.Brush(pal.BgControl, 0.90);
        AmbxstPalette.ApplySurfaceBorder(launchSearchBd, pal, opacity, false);
        launchSearchBox.Foreground = AmbxstPalette.Brush(pal.Text);
        launchSearchBox.CaretBrush = AmbxstPalette.Brush(pal.Accent);
        launchPlaceholder.Foreground = AmbxstPalette.Brush(pal.TextMuted);

        lblSysUser.Foreground = AmbxstPalette.Brush(pal.Text);
        lblSysOs.Foreground = AmbxstPalette.Brush(pal.TextMuted);
        lblSysCpuVal.Foreground = AmbxstPalette.Brush(pal.Text);
        lblSysRamVal.Foreground = AmbxstPalette.Brush(pal.Text);
        lblSysDiskVal.Foreground = AmbxstPalette.Brush(pal.Text);
        lblSysNetVal.Foreground = AmbxstPalette.Brush(pal.Text);
        barSysCpu.Background = AmbxstPalette.Brush(pal.Error);
        barSysRam.Background = AmbxstPalette.Brush(pal.Success);
        barSysDisk.Background = AmbxstPalette.Brush(pal.Warn);
        barSysNet.Background = AmbxstPalette.Brush(pal.Accent);
        lineChartCpu.Stroke = AmbxstPalette.Brush(pal.Error);
        lineChartRam.Stroke = AmbxstPalette.Brush(pal.Success);
        lineChartNet.Stroke = AmbxstPalette.Brush(pal.Warn);

        if (btnOledPill != null)
        {
            bool oledOn = actions.GetOled();
            btnOledPill.Background = oledOn ? AmbxstPalette.Brush(pal.Accent) : AmbxstPalette.Brush(pal.BgControl, 0.85);
            AmbxstPalette.ApplySurfaceBorder(btnOledPill, pal, 0.9, oledOn);
            var tb = btnOledPill.Child as TextBlock;
            if (tb != null) tb.Foreground = AmbxstPalette.Brush(oledOn ? pal.OnAccent : pal.Text);
        }
        if (btnTintPill != null)
        {
            bool tintOn = actions.GetTintEnabled();
            btnTintPill.Background = tintOn ? AmbxstPalette.Brush(pal.Accent) : AmbxstPalette.Brush(pal.BgControl, 0.85);
            AmbxstPalette.ApplySurfaceBorder(btnTintPill, pal, 0.9, tintOn);
            var tb = btnTintPill.Child as TextBlock;
            if (tb != null) tb.Foreground = AmbxstPalette.Brush(tintOn ? pal.OnAccent : pal.Text);
        }
        if (btnLightPill != null)
        {
            btnLightPill.Background = AmbxstPalette.Brush(pal.BgControl, 0.85);
            AmbxstPalette.ApplySurfaceBorder(btnLightPill, pal, 0.9, false);
            btnLightPill.Child = AmbxstIcons.MakeIcon("sun", AmbxstPalette.Brush(pal.Text), 14);
        }
        if (btnDarkPill != null)
        {
            btnDarkPill.Background = AmbxstPalette.Brush(pal.BgControl, 0.85);
            AmbxstPalette.ApplySurfaceBorder(btnDarkPill, pal, 0.9, false);
            btnDarkPill.Child = AmbxstIcons.MakeIcon("moon", AmbxstPalette.Brush(pal.Text), 14);
        }
        for (int i = 0; i < toolCardBorders.Count; i++)
        {
            var c = toolCardBorders[i];
            c.Background = AmbxstPalette.Brush(pal.BgControl, 0.85);
            c.CornerRadius = new CornerRadius(pal.SurfaceStyle == "win95_bevel" ? 0 : Math.Min(10.0, r));
            AmbxstPalette.ApplySurfaceBorder(c, pal, 0.9, false);
            var sp = c.Child as StackPanel;
            if (sp != null && sp.Children.Count >= 2)
            {
                var tb = sp.Children[1] as TextBlock;
                if (tb != null) tb.Foreground = AmbxstPalette.Brush(pal.Text);
            }
        }
        for (int i = 0; i < powerCircleBorders.Count; i++)
        {
            var c = powerCircleBorders[i];
            c.Background = AmbxstPalette.Brush(pal.BgControl, 0.90);
            c.CornerRadius = new CornerRadius(pal.SurfaceStyle == "win95_bevel" ? 0 : 27);
            AmbxstPalette.ApplySurfaceBorder(c, pal, 0.9, false);
            var parentCol = c.Parent as StackPanel;
            if (parentCol != null && parentCol.Children.Count >= 2)
            {
                var tb = parentCol.Children[1] as TextBlock;
                if (tb != null) tb.Foreground = AmbxstPalette.Brush(pal.Text);
            }
        }

        RefreshRailStyles();
        RefreshQuickToggleStates();
        RefreshRailMuteIcons();
        RebuildCalendar();
        RebuildNotificationsList();
        if (expanded && activeTab == "themes") RebuildThemesAndWallpapers();
        UpdateMedia(lastMedia);
    }

    static string FormatSec(double s)
    {
        if (s < 0) s = 0;
        int tot = (int)Math.Floor(s);
        return (tot / 60).ToString(CultureInfo.InvariantCulture) + ":" + (tot % 60).ToString("00", CultureInfo.InvariantCulture);
    }

    static BitmapSource DecodeDataUrlBitmap(string dataUrl)
    {
        if (string.IsNullOrEmpty(dataUrl)) return null;
        try
        {
            int idx = dataUrl.IndexOf("base64,", StringComparison.OrdinalIgnoreCase);
            if (idx < 0) return null;
            byte[] bytes = Convert.FromBase64String(dataUrl.Substring(idx + 7));
            using (var ms = new MemoryStream(bytes))
            {
                var bi = new BitmapImage();
                bi.BeginInit();
                bi.CacheOption = BitmapCacheOption.OnLoad;
                bi.DecodePixelWidth = 140;
                bi.StreamSource = ms;
                bi.EndInit();
                bi.Freeze();
                return bi;
            }
        }
        catch { return null; }
    }

    BitmapSource LoadThemeThumb(string pageDir, string themeId)
    {
        if (string.IsNullOrEmpty(pageDir) || string.IsNullOrEmpty(themeId)) return null;
        BitmapSource cached;
        if (thumbCache.TryGetValue(themeId, out cached)) return cached;
        string[] exts = { ".webp", ".jpg", ".png" };
        for (int i = 0; i < exts.Length; i++)
        {
            string p = System.IO.Path.Combine(System.IO.Path.Combine(pageDir, "thumbs"), themeId + exts[i]);
            if (File.Exists(p))
            {
                try
                {
                    using (var fs = new FileStream(p, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                    {
                        var dec = BitmapDecoder.Create(fs, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
                        if (dec.Frames.Count > 0)
                        {
                            BitmapSource src = dec.Frames[0];
                            if (src.PixelWidth > 160 && src.PixelWidth > 0)
                            {
                                double sc = 160.0 / src.PixelWidth;
                                src = new TransformedBitmap(src, new ScaleTransform(sc, sc));
                            }
                            src.Freeze();
                            thumbCache[themeId] = src;
                            return src;
                        }
                    }
                }
                catch { }
            }
        }
        return null;
    }

    static Brush BuildGradientBrush(System.Drawing.Color[] grad)
    {
        if (grad == null || grad.Length == 0)
            return AmbxstPalette.Brush(Color.FromRgb(28, 28, 36));
        if (grad.Length == 1)
            return AmbxstPalette.Brush(Color.FromRgb(grad[0].R, grad[0].G, grad[0].B));
        Color c0 = Color.FromRgb(grad[0].R, grad[0].G, grad[0].B);
        Color c1 = Color.FromRgb(grad[grad.Length - 1].R, grad[grad.Length - 1].G, grad[grad.Length - 1].B);
        var lg = new LinearGradientBrush(c0, c1, new Point(0, 0), new Point(1, 1));
        lg.Freeze();
        return lg;
    }

    ImageSource GetAppIcon(string exePath)
    {
        if (string.IsNullOrEmpty(exePath)) return null;
        ImageSource cached;
        if (appIconCache.TryGetValue(exePath, out cached)) return cached;
        try
        {
            if (File.Exists(exePath))
            {
                using (var ico = System.Drawing.Icon.ExtractAssociatedIcon(exePath))
                {
                    if (ico != null)
                    {
                        var src = System.Windows.Interop.Imaging.CreateBitmapSourceFromHIcon(
                            ico.Handle, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                        src.Freeze();
                        appIconCache[exePath] = src;
                        return src;
                    }
                }
            }
        }
        catch { }
        appIconCache[exePath] = null;
        return null;
    }
}
#endif
