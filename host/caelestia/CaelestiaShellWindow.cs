// Unified Caelestia-style Desktop Shell Window for DiyarDesk (Windows).
// GPU-accelerated WPF frame, left vertical bar, concave fillets, drawers, and OS bridges.
// Strictly C# 5 compatible.

#if HAS_WPF_VIDEO
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using Microsoft.Win32;

sealed class CaelestiaShellWindow : Window, ICaelestiaHostActions, IDisposable
{
    [DllImport("user32.dll")] static extern int GetWindowLong(IntPtr h, int idx);
    [DllImport("user32.dll")] static extern int SetWindowLong(IntPtr h, int idx, int val);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")] static extern IntPtr SetWindowLongPtr(IntPtr h, int idx, IntPtr val);

    const int GWLP_HWNDPARENT = -8;
    const int GWL_EXSTYLE = -20;
    const int WS_EX_TOOLWINDOW = 0x00000080;
    const int WS_EX_APPWINDOW = 0x00040000;
    const int WS_EX_NOACTIVATE = 0x08000000;
    const double BarWidth = 56.0;
    const double FrameThick = 10.0;
    const double CornerRad = 24.0;

    readonly HostContext host;
    readonly string pageDir;
    readonly uint selfPid;

    readonly WinAudioController audio = new WinAudioController();
    readonly WinBrightnessController brightness = new WinBrightnessController();
    readonly WinForegroundTracker fgTracker = new WinForegroundTracker();
    readonly WinPerformanceMonitor perf = new WinPerformanceMonitor();
    readonly WinAppIndexer appIndexer = new WinAppIndexer();
    readonly WinAppBarHelper appBar = new WinAppBarHelper();
    readonly Ml4wHyprGapsManager hyprGaps = new Ml4wHyprGapsManager();
    readonly WinTaskbarController taskbarCtrl = new WinTaskbarController();
    readonly WinSuperKeyHook superKeyHook;
    readonly MediaBridge mediaBridge = new MediaBridge();
    readonly CaelestiaMediaSnapshot mediaSnap = new CaelestiaMediaSnapshot();

    readonly DispatcherTimer fastTimer;
    readonly DispatcherTimer medTimer;
    readonly DispatcherTimer telemTimer;
    readonly DispatcherTimer osdHideTimer;
    readonly DispatcherTimer topDwellTimer;
    readonly DispatcherTimer wsSafetyTimer;
    int wsAnimSeq;
    int activeWsIndex;
    bool excludedFromCapture;

    CaelestiaPalette pal;
    IntPtr hwnd = IntPtr.Zero;
    bool disposed;
    bool hiddenForFullscreen;
    string activeDrawer = ""; // "", "dashboard", "launcher", "session", "utilities", "popout", "osd"
    Guid lastPinnedDesktop = Guid.Empty;
    float prevSpkVol = -1f;
    bool prevSpkMute;
    float prevMicVol = -1f;
    bool prevMicMute;
    bool lastTaskbarDenied;

    // Root layout & frame elements
    readonly Grid rootGrid = new Grid();
    readonly Grid clickCatcher = new Grid();
    readonly Grid wsTransitionHost = new Grid { IsHitTestVisible = false, ClipToBounds = true, Background = Brushes.Black, Visibility = Visibility.Collapsed };
    readonly Grid wsStage = new Grid { CacheMode = new BitmapCache() };
    readonly TranslateTransform wsStageTranslate = new TranslateTransform(0, 0);
    readonly Image wsOldImage = new Image { Stretch = Stretch.Fill, RenderTransformOrigin = new Point(0.5, 0.5), CacheMode = new BitmapCache() };
    readonly TranslateTransform wsOldTranslate = new TranslateTransform(0, 0);
    readonly ScaleTransform wsOldScale = new ScaleTransform(1, 1);
    readonly Image wsNewImage = new Image { Stretch = Stretch.Fill, RenderTransformOrigin = new Point(0.5, 0.5), CacheMode = new BitmapCache() };
    readonly TranslateTransform wsNewTranslate = new TranslateTransform(0, 0);
    readonly ScaleTransform wsNewScale = new ScaleTransform(1, 1);
    readonly Border barStrip = new Border { Width = BarWidth, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Stretch };
    readonly Border topBorder = new Border { Height = FrameThick, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(BarWidth, 0, 0, 0) };
    readonly Border rightBorder = new Border { Width = FrameThick, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Stretch, Margin = new Thickness(0, FrameThick, 0, FrameThick) };
    readonly Border bottomBorder = new Border { Height = FrameThick, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(BarWidth, 0, 0, 0) };
    readonly Path[] frameCorners = new Path[4];

    // Left bar widgets
    Border osIconBtn;
    Border wsPillWrap;
    readonly Border[] wsDots = new Border[5];
    Border taskDockWrap;
    StackPanel taskDockStack;
    string lastTaskDockSig = "";
    readonly Dictionary<string, ImageSource> appIconCache = new Dictionary<string, ImageSource>(StringComparer.OrdinalIgnoreCase);
    Border activeWinBtn;
    TextBlock lblActiveWin;
    Border clockBtn;
    TextBlock lblBarH, lblBarM;
    Border statusPill;
    Border capsDot;
    Border audioIconBtn, netIconBtn, battIconBtn;
    Border utilBtn;
    Border powerBtn;

    // Drawers + concave fillet hosts
    readonly Grid topDrawerHost = new Grid { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(BarWidth * 0.5, FrameThick, 0, 0), Visibility = Visibility.Collapsed };
    readonly Grid botDrawerHost = new Grid { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(BarWidth * 0.5, 0, 0, FrameThick), Visibility = Visibility.Collapsed };
    readonly Grid rightDrawerHost = new Grid { HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, FrameThick, 0), Visibility = Visibility.Collapsed };
    readonly Grid osdDrawerHost = new Grid { HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, FrameThick, 0), Visibility = Visibility.Collapsed };
    readonly Grid utilDrawerHost = new Grid { HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(BarWidth, 0, 0, 68), Visibility = Visibility.Collapsed };
    readonly Grid popoutHost = new Grid { HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(BarWidth, 0, 0, 0), Visibility = Visibility.Collapsed };

    readonly CaelestiaDashboardDrawer dashboard;
    readonly CaelestiaLauncherDrawer launcher;
    readonly CaelestiaSessionDrawer session;
    readonly CaelestiaOsdDrawer osd;
    readonly CaelestiaUtilitiesDrawer utilities;
    readonly CaelestiaBarPopout barPopout;
    readonly CaelestiaToastHost toastHost = new CaelestiaToastHost { Margin = new Thickness(0, 0, FrameThick + 14, FrameThick + 14) };

    readonly List<Path> dynamicFillets = new List<Path>();

    public CaelestiaShellWindow(HostContext host, string pageDir)
    {
        this.host = host;
        this.pageDir = pageDir;
        this.selfPid = (uint)System.Diagnostics.Process.GetCurrentProcess().Id;
        this.pal = CaelestiaPalette.GetById(Settings.CaelestiaScheme, ResolveWallpaperAccent(Settings.Theme));

        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        Topmost = true;
        ShowInTaskbar = false;
        ResizeMode = ResizeMode.NoResize;
        ShowActivated = false;

        System.Windows.Forms.Integration.ElementHost.EnableModelessKeyboardInterop(this);

        dashboard = new CaelestiaDashboardDrawer(this);
        launcher = new CaelestiaLauncherDrawer(this, appIndexer);
        session = new CaelestiaSessionDrawer(this);
        osd = new CaelestiaOsdDrawer(audio, brightness, OnOsdUserInteract);
        utilities = new CaelestiaUtilitiesDrawer(this, audio, perf);
        barPopout = new CaelestiaBarPopout(audio, fgTracker, CloseAllDrawers, ShowToast);

        wsSafetyTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(800) };
        wsSafetyTimer.Tick += delegate
        {
            wsSafetyTimer.Stop();
            ++wsAnimSeq;
            ClearWorkspaceTransition();
        };

        BuildVisualTree();
        ApplyPalette(pal);

        SourceInitialized += OnSourceInitialized;
        SystemEvents.DisplaySettingsChanged += OnDisplayChanged;

        mediaBridge.StateChanged += OnMediaBridgeState;
        mediaBridge.Start();

        fastTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(80) };
        fastTimer.Tick += OnFastTick;
        fastTimer.Start();

        medTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(350) };
        medTimer.Tick += OnMedTick;
        medTimer.Start();

        telemTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1000) };
        telemTimer.Tick += OnTelemTick;
        telemTimer.Start();

        osdHideTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(2400) };
        osdHideTimer.Tick += delegate
        {
            if (activeDrawer == "osd" && osd.IsInteracting)
            {
                osdHideTimer.Stop();
                osdHideTimer.Start();
                return;
            }
            osdHideTimer.Stop();
            if (activeDrawer == "osd") CloseAllDrawers();
        };

        topDwellTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(240) };
        topDwellTimer.Tick += delegate
        {
            topDwellTimer.Stop();
            if (string.IsNullOrEmpty(activeDrawer)) OpenDrawer("dashboard");
        };

        superKeyHook = new WinSuperKeyHook(delegate
        {
            if (disposed) return;
            Dispatcher.BeginInvoke((Action)delegate
            {
                if (!disposed && Settings.CaelestiaShell && Settings.CaelestiaWinKey && !hiddenForFullscreen)
                    ToggleDrawer("launcher");
            });
        });

        appIndexer.EnsureIndexedAsync();
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        base.OnPreviewKeyDown(e);
        if (e.Key == Key.Escape && !string.IsNullOrEmpty(activeDrawer) && activeDrawer != "launcher")
        {
            CloseAllDrawers();
            e.Handled = true;
        }
    }

    void OnSourceInitialized(object sender, EventArgs e)
    {
        hwnd = new WindowInteropHelper(this).Handle;
        try { SetWindowLongPtr(hwnd, GWLP_HWNDPARENT, IntPtr.Zero); } catch { }
        SetNoActivate(true);
        EnsureTopmost();
        SyncBoundsToPrimaryScreen();
        SyncAppBar();
        EnsurePinnedToCurrentDesktop();
    }

    void EnsureTopmost()
    {
        if (hwnd == IntPtr.Zero || disposed || !IsVisible || hiddenForFullscreen) return;
        try { Native.SetWindowPos(hwnd, new IntPtr(-1), 0, 0, 0, 0, 0x0001 | 0x0002 | Native.SWP_NOACTIVATE); }
        catch { }
    }

    void OnDisplayChanged(object sender, EventArgs e)
    {
        Dispatcher.BeginInvoke((Action)delegate
        {
            if (disposed) return;
            SyncBoundsToPrimaryScreen();
            SyncAppBar();
            if (Settings.Ml4wHyprGaps) ApplyHyprGaps(true);
        });
    }

    void SetNoActivate(bool noAct)
    {
        if (hwnd == IntPtr.Zero) return;
        int ex = GetWindowLong(hwnd, GWL_EXSTYLE);
        ex = (ex | WS_EX_TOOLWINDOW) & ~WS_EX_APPWINDOW;
        if (noAct) ex |= WS_EX_NOACTIVATE;
        else ex &= ~WS_EX_NOACTIVATE;
        SetWindowLong(hwnd, GWL_EXSTYLE, ex);
    }

    void SyncBoundsToPrimaryScreen()
    {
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
        Left = b.Left * sx;
        Top = b.Top * sy;
        Width = b.Width * sx;
        Height = b.Height * sy;
    }

    void SyncAppBar()
    {
        if (disposed) return;
        if (Settings.CaelestiaAppBar && IsVisible && !hiddenForFullscreen)
        {
            var scr = System.Windows.Forms.Screen.PrimaryScreen;
            double scaleX = 1.0;
            var src = PresentationSource.FromVisual(this);
            if (src != null && src.CompositionTarget != null)
                scaleX = src.CompositionTarget.TransformToDevice.M11;
            int physW = (int)Math.Round(BarWidth * scaleX);
            appBar.SetReservedLeftWidth(scr, physW);
        }
        else
        {
            appBar.Remove();
        }
    }

    void EnsurePinnedToCurrentDesktop()
    {
        if (hwnd == IntPtr.Zero) return;
        Guid cur = VirtualDesktopHelper.GetCurrentDesktopGuid();
        EnsurePinnedToDesktop(cur);
    }

    void EnsurePinnedToDesktop(Guid targetDesktop)
    {
        if (hwnd == IntPtr.Zero || targetDesktop == Guid.Empty) return;
        if (targetDesktop != lastPinnedDesktop)
        {
            if (!VirtualDesktopHelper.IsWindowOnCurrentDesktop(hwnd))
                VirtualDesktopHelper.MoveToCurrentDesktop(hwnd, targetDesktop);
            lastPinnedDesktop = targetDesktop;
        }
    }

    void BuildVisualTree()
    {
        var oldTg = new TransformGroup();
        oldTg.Children.Add(wsOldScale);
        oldTg.Children.Add(wsOldTranslate);
        wsOldImage.RenderTransform = oldTg;

        var newTg = new TransformGroup();
        newTg.Children.Add(wsNewScale);
        newTg.Children.Add(wsNewTranslate);
        wsNewImage.RenderTransform = newTg;

        wsStage.RenderTransform = wsStageTranslate;
        wsStage.Children.Add(wsNewImage);
        wsStage.Children.Add(wsOldImage);
        wsTransitionHost.Children.Add(wsStage);
        rootGrid.Children.Add(wsTransitionHost);

        clickCatcher.Background = new SolidColorBrush(Color.FromArgb(1, 0, 0, 0));
        clickCatcher.Visibility = Visibility.Collapsed;
        clickCatcher.MouseLeftButtonDown += delegate { CloseAllDrawers(); };
        rootGrid.Children.Add(clickCatcher);

        // Top notch trigger & bottom-right corner trigger
        var topNotchTrigger = new Border
        {
            Width = 220, Height = FrameThick + 4,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(BarWidth * 0.5, 0, 0, 0),
            Background = Brushes.Transparent,
            Cursor = Cursors.Hand
        };
        topNotchTrigger.MouseEnter += delegate { topDwellTimer.Start(); };
        topNotchTrigger.MouseLeave += delegate { topDwellTimer.Stop(); };
        topNotchTrigger.MouseLeftButtonDown += delegate { topDwellTimer.Stop(); ToggleDrawer("dashboard"); };

        // Frame borders
        rootGrid.Children.Add(topBorder);
        rootGrid.Children.Add(rightBorder);
        rootGrid.Children.Add(bottomBorder);
        BuildLeftBar();
        rootGrid.Children.Add(barStrip);

        // 4 concave inner screen corners
        int[] cIdx = { 0, 1, 2, 3 };
        HorizontalAlignment[] hAligns = { HorizontalAlignment.Left, HorizontalAlignment.Right, HorizontalAlignment.Right, HorizontalAlignment.Left };
        VerticalAlignment[] vAligns = { VerticalAlignment.Top, VerticalAlignment.Top, VerticalAlignment.Bottom, VerticalAlignment.Bottom };
        Thickness[] cMargins = {
            new Thickness(BarWidth, FrameThick, 0, 0),
            new Thickness(0, FrameThick, FrameThick, 0),
            new Thickness(0, 0, FrameThick, FrameThick),
            new Thickness(BarWidth, 0, 0, FrameThick)
        };
        for (int i = 0; i < 4; i++)
        {
            var p = new Path
            {
                Width = CornerRad, Height = CornerRad,
                Data = CaelestiaGeometry.CreateConcaveCorner(CornerRad, cIdx[i]),
                HorizontalAlignment = hAligns[i],
                VerticalAlignment = vAligns[i],
                Margin = cMargins[i],
                IsHitTestVisible = false
            };
            frameCorners[i] = p;
            rootGrid.Children.Add(p);
        }

        // Drawers wrapped with concave border fillets
        WrapTopDrawer(topDrawerHost, dashboard);
        WrapBottomDrawer(botDrawerHost, launcher);
        WrapRightDrawer(rightDrawerHost, session);
        WrapRightDrawer(osdDrawerHost, osd);
        WrapLeftPopout(utilDrawerHost, utilities);
        WrapLeftPopout(popoutHost, barPopout);

        rootGrid.Children.Add(topDrawerHost);
        rootGrid.Children.Add(botDrawerHost);
        rootGrid.Children.Add(rightDrawerHost);
        rootGrid.Children.Add(osdDrawerHost);
        rootGrid.Children.Add(utilDrawerHost);
        rootGrid.Children.Add(popoutHost);
        rootGrid.Children.Add(toastHost);
        rootGrid.Children.Add(topNotchTrigger);

        Content = rootGrid;
    }

    Path MakeFillet(int corner, HorizontalAlignment ha, VerticalAlignment va, Thickness margin)
    {
        var p = new Path
        {
            Width = CornerRad, Height = CornerRad,
            Data = CaelestiaGeometry.CreateConcaveCorner(CornerRad, corner),
            HorizontalAlignment = ha, VerticalAlignment = va, Margin = margin,
            IsHitTestVisible = false
        };
        dynamicFillets.Add(p);
        return p;
    }

    void WrapTopDrawer(Grid hostGrid, UIElement inner)
    {
        var sp = new StackPanel { Orientation = Orientation.Horizontal };
        sp.Children.Add(MakeFillet(1, HorizontalAlignment.Left, VerticalAlignment.Top, new Thickness(0)));
        sp.Children.Add(inner);
        sp.Children.Add(MakeFillet(0, HorizontalAlignment.Left, VerticalAlignment.Top, new Thickness(0)));
        hostGrid.Children.Add(sp);
    }

    void WrapBottomDrawer(Grid hostGrid, UIElement inner)
    {
        var sp = new StackPanel { Orientation = Orientation.Horizontal };
        sp.Children.Add(MakeFillet(2, HorizontalAlignment.Left, VerticalAlignment.Bottom, new Thickness(0)));
        sp.Children.Add(inner);
        sp.Children.Add(MakeFillet(3, HorizontalAlignment.Left, VerticalAlignment.Bottom, new Thickness(0)));
        hostGrid.Children.Add(sp);
    }

    void WrapRightDrawer(Grid hostGrid, UIElement inner)
    {
        var sp = new StackPanel { Orientation = Orientation.Vertical };
        sp.Children.Add(MakeFillet(2, HorizontalAlignment.Right, VerticalAlignment.Top, new Thickness(0)));
        sp.Children.Add(inner);
        sp.Children.Add(MakeFillet(1, HorizontalAlignment.Right, VerticalAlignment.Top, new Thickness(0)));
        hostGrid.Children.Add(sp);
    }

    void WrapLeftPopout(Grid hostGrid, UIElement inner)
    {
        var sp = new StackPanel { Orientation = Orientation.Vertical };
        sp.Children.Add(MakeFillet(3, HorizontalAlignment.Left, VerticalAlignment.Top, new Thickness(0)));
        sp.Children.Add(inner);
        sp.Children.Add(MakeFillet(0, HorizontalAlignment.Left, VerticalAlignment.Top, new Thickness(0)));
        hostGrid.Children.Add(sp);
    }

    void BuildLeftBar()
    {
        var grid = new Grid { Margin = new Thickness(0, 12, 0, 12) };
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // 0: OsIcon
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // 1: Workspaces
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) }); // 2: ActiveWindow
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // 3: Clock
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // 4: StatusIcons
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // 5: Utilities
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // 6: Power

        // 0. OsIcon
        osIconBtn = new Border { Width = 38, Height = 38, CornerRadius = new CornerRadius(19), HorizontalAlignment = HorizontalAlignment.Center, Cursor = Cursors.Hand, Margin = new Thickness(0, 0, 0, 10), ToolTip = "App Launcher (Win / Ctrl+Alt+Space)" };
        osIconBtn.MouseLeftButtonDown += delegate { ToggleDrawer("launcher"); };
        Grid.SetRow(osIconBtn, 0);
        grid.Children.Add(osIconBtn);

        // 1. Workspaces capsule
        wsPillWrap = new Border { Width = 34, CornerRadius = new CornerRadius(17), Padding = new Thickness(0, 8, 0, 8), HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 0, 0, 10) };
        var wsStack = new StackPanel { Orientation = Orientation.Vertical, HorizontalAlignment = HorizontalAlignment.Center };
        for (int i = 0; i < 5; i++)
        {
            int wsIdx = i;
            var dot = new Border { Width = 10, Height = 10, CornerRadius = new CornerRadius(5), Margin = new Thickness(0, 4, 0, 4), Cursor = Cursors.Hand };
            dot.MouseLeftButtonDown += delegate { SwitchWorkspace(wsIdx); };
            wsDots[i] = dot;
            wsStack.Children.Add(dot);
        }
        wsPillWrap.Child = wsStack;
        wsPillWrap.MouseWheel += delegate(object s, MouseWheelEventArgs e)
        {
            int next = Math.Max(0, Math.Min(4, activeWsIndex + (e.Delta > 0 ? -1 : 1)));
            SwitchWorkspace(next);
        };
        RefreshWorkspaceTooltip();
        Grid.SetRow(wsPillWrap, 1);
        grid.Children.Add(wsPillWrap);

        // 2. Open Apps Dock + Compact Active Window Pill
        var centerStack = new StackPanel
        {
            Orientation = Orientation.Vertical,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        taskDockWrap = new Border
        {
            Width = 40,
            CornerRadius = new CornerRadius(20),
            Padding = new Thickness(0, 6, 0, 6),
            Margin = new Thickness(0, 4, 0, 8),
            HorizontalAlignment = HorizontalAlignment.Center,
            Visibility = Visibility.Collapsed
        };
        taskDockStack = new StackPanel { Orientation = Orientation.Vertical, HorizontalAlignment = HorizontalAlignment.Center };
        taskDockWrap.Child = taskDockStack;
        centerStack.Children.Add(taskDockWrap);

        activeWinBtn = new Border
        {
            Width = 36, MaxHeight = 148,
            CornerRadius = new CornerRadius(18),
            Padding = new Thickness(6, 10, 6, 10),
            HorizontalAlignment = HorizontalAlignment.Center,
            Cursor = Cursors.Hand
        };
        lblActiveWin = CaelestiaUiHelpers.MakeText("Desktop", 11.0, Brushes.White, FontWeights.SemiBold);
        lblActiveWin.LayoutTransform = new RotateTransform(-90);
        lblActiveWin.HorizontalAlignment = HorizontalAlignment.Center;
        lblActiveWin.VerticalAlignment = VerticalAlignment.Center;
        lblActiveWin.MaxWidth = 116;
        activeWinBtn.Child = lblActiveWin;
        activeWinBtn.MouseLeftButtonDown += delegate { ToggleBarPopout("activeWindow"); };
        centerStack.Children.Add(activeWinBtn);
        Grid.SetRow(centerStack, 2);
        grid.Children.Add(centerStack);

        // 3. Stacked Clock
        clockBtn = new Border { Width = 40, CornerRadius = new CornerRadius(14), Padding = new Thickness(2, 6, 2, 6), HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 8, 0, 8), Cursor = Cursors.Hand };
        var clkStack = new StackPanel { Orientation = Orientation.Vertical, HorizontalAlignment = HorizontalAlignment.Center };
        lblBarH = CaelestiaUiHelpers.MakeText("00", 13.5, Brushes.White, FontWeights.Bold);
        lblBarH.HorizontalAlignment = HorizontalAlignment.Center;
        lblBarM = CaelestiaUiHelpers.MakeText("00", 13.5, Brushes.White, FontWeights.Bold);
        lblBarM.HorizontalAlignment = HorizontalAlignment.Center;
        clkStack.Children.Add(lblBarH); clkStack.Children.Add(lblBarM);
        clockBtn.Child = clkStack;
        clockBtn.MouseLeftButtonDown += delegate { ToggleDrawer("dashboard"); };
        Grid.SetRow(clockBtn, 3);
        grid.Children.Add(clockBtn);

        // 4. StatusIcons pill
        statusPill = new Border { Width = 38, CornerRadius = new CornerRadius(19), Padding = new Thickness(0, 8, 0, 8), HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 0, 0, 10) };
        var stStack = new StackPanel { Orientation = Orientation.Vertical, HorizontalAlignment = HorizontalAlignment.Center };
        capsDot = new Border { Width = 8, Height = 8, CornerRadius = new CornerRadius(4), Margin = new Thickness(0, 2, 0, 6), Visibility = Visibility.Collapsed };
        audioIconBtn = MakeBarIconSlot(delegate { ToggleBarPopout("audio"); });
        audioIconBtn.MouseWheel += delegate(object s, MouseWheelEventArgs e)
        {
            float v; bool m;
            if (audio.GetSpeaker(out v, out m))
            {
                float next = Math.Max(0f, Math.Min(1f, v + (e.Delta > 0 ? 0.05f : -0.05f)));
                audio.SetSpeakerVolume(next);
                ShowOsd();
            }
        };
        netIconBtn = MakeBarIconSlot(delegate { ToggleBarPopout("network"); });
        battIconBtn = MakeBarIconSlot(delegate { ToggleBarPopout("battery"); });
        stStack.Children.Add(capsDot);
        stStack.Children.Add(audioIconBtn);
        stStack.Children.Add(netIconBtn);
        stStack.Children.Add(battIconBtn);
        statusPill.Child = stStack;
        Grid.SetRow(statusPill, 4);
        grid.Children.Add(statusPill);

        // 5. Utilities button (moved off taskbar corner onto left bar)
        utilBtn = new Border { Width = 38, Height = 38, CornerRadius = new CornerRadius(19), HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 0, 0, 8), Cursor = Cursors.Hand, ToolTip = "Utilities (Ctrl+Alt+U)" };
        utilBtn.MouseLeftButtonDown += delegate { ToggleDrawer("utilities"); };
        Grid.SetRow(utilBtn, 5);
        grid.Children.Add(utilBtn);

        // 6. Power button
        powerBtn = new Border { Width = 38, Height = 38, CornerRadius = new CornerRadius(19), HorizontalAlignment = HorizontalAlignment.Center, Cursor = Cursors.Hand, ToolTip = "Session / Power (Ctrl+Alt+P)" };
        powerBtn.MouseLeftButtonDown += delegate(object s, MouseButtonEventArgs e) { e.Handled = true; ToggleDrawer("session"); };
        Grid.SetRow(powerBtn, 6);
        grid.Children.Add(powerBtn);

        barStrip.Child = grid;
    }

    static Border MakeBarIconSlot(Action onClick)
    {
        var bd = new Border { Width = 30, Height = 28, CornerRadius = new CornerRadius(14), Margin = new Thickness(0, 2, 0, 2), Cursor = Cursors.Hand, Background = Brushes.Transparent };
        bd.MouseLeftButtonDown += delegate { onClick(); };
        return bd;
    }

    public bool SyncTaskbarHidden()
    {
        bool hide = Settings.CaelestiaHideTaskbar;
        utilDrawerHost.Margin = new Thickness(BarWidth, 0, 0, hide ? (FrameThick + 8) : 68);
        toastHost.Margin = new Thickness(0, 0, FrameThick + 14, hide ? (FrameThick + 14) : 68);
        if (Settings.CaelestiaShell && hide && IsVisible && !hiddenForFullscreen)
        {
            bool denied;
            taskbarCtrl.SetHidden(true, out denied);
            lastTaskbarDenied = denied;
            if (denied)
                ShowToast("Taskbar Protected", "Elevated taskbar requires running DiyarDesk as Admin", "window");
            return denied;
        }
        lastTaskbarDenied = false;
        taskbarCtrl.Restore();
        return false;
    }

    public void SyncSuperKeyHook()
    {
        if (!disposed && Settings.CaelestiaShell && Settings.CaelestiaWinKey && IsVisible && !hiddenForFullscreen)
        {
            superKeyHook.SetPaused(false);
            superKeyHook.Start();
        }
        else
        {
            superKeyHook.Stop();
        }
    }

    public void ShowShell()
    {
        if (disposed) return;
        hiddenForFullscreen = false;
        Show();
        EnsureTopmost();
        SyncBoundsToPrimaryScreen();
        SyncAppBar();
        SyncTaskbarHidden();
        SyncSuperKeyHook();
        EnsurePinnedToCurrentDesktop();
        if (Settings.Ml4wHyprGaps) ApplyHyprGaps(true);
        OnTelemTick(null, EventArgs.Empty);
    }

    public void HideShellInternal()
    {
        SetCaptureExcluded(false);
        wsSafetyTimer.Stop();
        hyprGaps.RestoreAll();
        CloseAllDrawers();
        appBar.Remove();
        taskbarCtrl.Restore();
        superKeyHook.Stop();
        Hide();
    }

    public void ToggleDrawer(string name)
    {
        if (!IsVisible) ShowShell();
        if (activeDrawer == name) CloseAllDrawers();
        else OpenDrawer(name);
    }

    void ToggleBarPopout(string mode)
    {
        if (activeDrawer == "popout" && barPopout.CurrentMode == mode)
        {
            CloseAllDrawers();
            return;
        }
        barPopout.SetMode(mode, perf);
        OpenDrawer("popout");
    }

    public void OpenDrawer(string name)
    {
        if (!IsVisible) ShowShell();
        CloseDrawerVisualsOnly();
        activeDrawer = name ?? "";

        bool interactive = activeDrawer != "" && activeDrawer != "osd";
        clickCatcher.Visibility = interactive ? Visibility.Visible : Visibility.Collapsed;

        if (activeDrawer == "dashboard")
        {
            dashboard.UpdateData(perf, mediaSnap);
            AnimateDrawerIn(topDrawerHost, 0, -24);
        }
        else if (activeDrawer == "launcher")
        {
            Native.AllowSetForegroundWindow((int)selfPid);
            SetNoActivate(false);
            Activate();
            Native.SetForegroundWindow(hwnd);
            launcher.OnOpened();
            AnimateDrawerIn(botDrawerHost, 0, 24);
        }
        else if (activeDrawer == "session")
        {
            AnimateDrawerIn(rightDrawerHost, 24, 0);
        }
        else if (activeDrawer == "osd")
        {
            osd.RefreshValues();
            AnimateDrawerIn(osdDrawerHost, 24, 0);
            osdHideTimer.Stop();
            osdHideTimer.Start();
        }
        else if (activeDrawer == "utilities")
        {
            utilities.RefreshState();
            AnimateDrawerIn(utilDrawerHost, -24, 0);
        }
        else if (activeDrawer == "popout")
        {
            barPopout.Refresh(perf);
            AnimateDrawerIn(popoutHost, -24, 0);
        }
    }

    void OnOsdUserInteract()
    {
        float sv; bool sm;
        if (audio.GetSpeaker(out sv, out sm)) { prevSpkVol = sv; prevSpkMute = sm; }
        float mv; bool mm;
        if (audio.GetMic(out mv, out mm)) { prevMicVol = mv; prevMicMute = mm; }
        if (activeDrawer == "osd")
        {
            osdHideTimer.Stop();
            osdHideTimer.Start();
        }
    }

    void ShowOsd()
    {
        if (activeDrawer == "launcher" || activeDrawer == "dashboard" || activeDrawer == "session"
            || activeDrawer == "popout" || activeDrawer == "utilities")
            return;
        if (activeDrawer == "osd")
        {
            osd.RefreshValues();
            osdHideTimer.Stop();
            osdHideTimer.Start();
            return;
        }
        OpenDrawer("osd");
    }

    void CloseDrawerVisualsOnly()
    {
        topDrawerHost.Visibility = Visibility.Collapsed;
        botDrawerHost.Visibility = Visibility.Collapsed;
        rightDrawerHost.Visibility = Visibility.Collapsed;
        osdDrawerHost.Visibility = Visibility.Collapsed;
        utilDrawerHost.Visibility = Visibility.Collapsed;
        popoutHost.Visibility = Visibility.Collapsed;
        osdHideTimer.Stop();
        SetNoActivate(true);
    }

    public void CloseAllDrawers()
    {
        activeDrawer = "";
        clickCatcher.Visibility = Visibility.Collapsed;
        CloseDrawerVisualsOnly();
    }

    static void AnimateDrawerIn(FrameworkElement el, double fromX, double fromY)
    {
        el.Visibility = Visibility.Visible;
        var tt = new TranslateTransform(fromX, fromY);
        el.RenderTransform = tt;
        el.Opacity = 0.0;

        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        var dur = new Duration(TimeSpan.FromMilliseconds(220));
        el.BeginAnimation(OpacityProperty, new DoubleAnimation(0.0, 1.0, dur) { EasingFunction = ease });
        if (Math.Abs(fromX) > 0.1)
            tt.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(fromX, 0.0, dur) { EasingFunction = ease });
        if (Math.Abs(fromY) > 0.1)
            tt.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(fromY, 0.0, dur) { EasingFunction = ease });
    }

    void OnFastTick(object sender, EventArgs e)
    {
        if (disposed || !IsVisible) return;
        float sv; bool sm;
        if (audio.GetSpeaker(out sv, out sm))
        {
            if (prevSpkVol >= 0f && (Math.Abs(sv - prevSpkVol) > 0.01f || sm != prevSpkMute))
                ShowOsd();
            prevSpkVol = sv; prevSpkMute = sm;
        }
        float mv; bool mm;
        if (audio.GetMic(out mv, out mm))
        {
            if (prevMicVol >= 0f && (Math.Abs(mv - prevMicVol) > 0.01f || mm != prevMicMute))
                ShowOsd();
            prevMicVol = mv; prevMicMute = mm;
        }
        if (activeDrawer == "osd") osd.RefreshValues();
        if (activeDrawer == "popout" && barPopout.CurrentMode == "audio")
            barPopout.Refresh(perf);
        if (activeDrawer == "dashboard")
            dashboard.UpdateVisualizer(audio.SampleAudioPeak(), mediaSnap.Playing);
        if (Settings.Ml4wHyprGaps && !hiddenForFullscreen)
            ApplyHyprGaps(false);
        else
            hyprGaps.RestoreAll();
    }

    void OnMedTick(object sender, EventArgs e)
    {
        if (disposed) return;
        var scr = System.Windows.Forms.Screen.PrimaryScreen;
        bool fs = WinForegroundTracker.IsForegroundFullscreen(scr, selfPid);
        if (fs != hiddenForFullscreen)
        {
            hiddenForFullscreen = fs;
            superKeyHook.SetPaused(fs);
            if (fs)
            {
                SetCaptureExcluded(false);
                hyprGaps.RestoreAll();
                CloseAllDrawers();
                appBar.Remove();
                Hide();
            }
            else if (Settings.CaelestiaShell)
            {
                Show();
                EnsureTopmost();
                SyncAppBar();
                SyncSuperKeyHook();
                EnsurePinnedToCurrentDesktop();
                if (Settings.Ml4wHyprGaps) ApplyHyprGaps(true);
            }
        }
        if (IsVisible && Settings.CaelestiaShell && Settings.CaelestiaHideTaskbar && !hiddenForFullscreen)
            taskbarCtrl.EnforceHidden();
        if (!IsVisible) return;

        EnsurePinnedToCurrentDesktop();

        DateTime now = DateTime.Now;
        lblBarH.Text = now.ToString("HH", CultureInfo.InvariantCulture);
        lblBarM.Text = now.ToString("mm", CultureInfo.InvariantCulture);

        var fg = fgTracker.Poll(selfPid);
        lblActiveWin.Text = fg.Title;

        RefreshTaskDock(false);
        RefreshWorkspaceVisual(-1, false);

        if (activeDrawer == "popout" && barPopout.CurrentMode == "activeWindow")
            barPopout.Refresh(perf);
    }

    ImageSource ResolveAppIcon(ForegroundAppInfo app)
    {
        if (app == null) return null;
        string key = !string.IsNullOrEmpty(app.ExePath) ? app.ExePath : ("hwnd:" + app.Hwnd.ToInt64());
        ImageSource cached;
        if (appIconCache.TryGetValue(key, out cached)) return cached;

        ImageSource bmp = null;
        try
        {
            IntPtr hIcon = WinForegroundTracker.GetWindowIconHandle(app.Hwnd);
            if (hIcon != IntPtr.Zero)
            {
                bmp = Imaging.CreateBitmapSourceFromHIcon(hIcon, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                bmp.Freeze();
            }
        }
        catch { bmp = null; }

        if (bmp == null && !string.IsNullOrEmpty(app.ExePath) && System.IO.File.Exists(app.ExePath))
        {
            try
            {
                using (System.Drawing.Icon ico = System.Drawing.Icon.ExtractAssociatedIcon(app.ExePath))
                {
                    if (ico != null && ico.Handle != IntPtr.Zero)
                    {
                        bmp = Imaging.CreateBitmapSourceFromHIcon(ico.Handle, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                        bmp.Freeze();
                    }
                }
            }
            catch { bmp = null; }
        }

        if (bmp != null)
        {
            if (appIconCache.Count > 64) appIconCache.Clear();
            appIconCache[key] = bmp;
        }
        return bmp;
    }

    void RefreshTaskDock(bool forceRebuild)
    {
        if (taskDockWrap == null || taskDockStack == null) return;
        List<ForegroundAppInfo> wins = fgTracker.EnumOpenWindows(selfPid, 10);
        var sb = new System.Text.StringBuilder();
        for (int i = 0; i < wins.Count; i++)
        {
            var w = wins[i];
            sb.Append(w.Hwnd.ToInt64()).Append(':')
              .Append(w.IsActive ? '1' : '0')
              .Append(w.IsMinimized ? '1' : '0').Append('|');
        }
        string sig = sb.ToString();
        if (!forceRebuild && sig == lastTaskDockSig) return;
        lastTaskDockSig = sig;

        taskDockWrap.Visibility = wins.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        activeWinBtn.Visibility = wins.Count >= 5 ? Visibility.Collapsed : Visibility.Visible;
        taskDockStack.Children.Clear();

        for (int i = 0; i < wins.Count; i++)
        {
            ForegroundAppInfo app = wins[i];
            var tile = new Border
            {
                Width = 34,
                Height = 32,
                CornerRadius = new CornerRadius(12),
                Margin = new Thickness(0, 2, 0, 2),
                Cursor = Cursors.Hand,
                Opacity = app.IsMinimized ? 0.55 : 1.0,
                Background = app.IsActive ? CaelestiaPalette.Brush(pal.PrimaryContainer) : Brushes.Transparent,
                ToolTip = app.Title + (string.IsNullOrEmpty(app.ProcessName) ? "" : (" (" + app.ProcessName + ")"))
                    + "\nSol tık: Odakla / Küçült · Sağ tık: Min / Max / Kapat · Orta tık: Kapat"
            };

            var row = new Grid();
            var ind = new Border
            {
                Width = 3,
                Height = app.IsActive ? 16 : 6,
                CornerRadius = new CornerRadius(1.5),
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(2, 0, 0, 0),
                Background = app.IsActive ? CaelestiaPalette.Brush(pal.Primary) : CaelestiaPalette.Brush(pal.OnSurfaceVariant, 0.55)
            };
            row.Children.Add(ind);

            ImageSource iconSrc = ResolveAppIcon(app);
            if (iconSrc != null)
            {
                var img = new Image
                {
                    Source = iconSrc,
                    Width = 20,
                    Height = 20,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(3, 0, 0, 0)
                };
                RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
                row.Children.Add(img);
            }
            else
            {
                string ch = !string.IsNullOrEmpty(app.ProcessName)
                    ? app.ProcessName.Substring(0, 1).ToUpperInvariant()
                    : (!string.IsNullOrEmpty(app.Title) ? app.Title.Substring(0, 1).ToUpperInvariant() : "•");
                var mono = CaelestiaUiHelpers.MakeText(ch, 12.5,
                    app.IsActive ? CaelestiaPalette.Brush(pal.OnPrimaryContainer) : CaelestiaPalette.Brush(pal.OnSurface),
                    FontWeights.Bold);
                mono.HorizontalAlignment = HorizontalAlignment.Center;
                mono.VerticalAlignment = VerticalAlignment.Center;
                mono.Margin = new Thickness(3, 0, 0, 0);
                row.Children.Add(mono);
            }
            tile.Child = row;

            bool isActTile = app.IsActive;
            tile.MouseEnter += delegate
            {
                tile.Background = isActTile ? CaelestiaPalette.Brush(pal.PrimaryContainer) : CaelestiaPalette.Brush(pal.SurfaceContainerHighest);
            };
            tile.MouseLeave += delegate
            {
                tile.Background = isActTile ? CaelestiaPalette.Brush(pal.PrimaryContainer) : Brushes.Transparent;
            };
            tile.MouseLeftButtonDown += delegate(object s, MouseButtonEventArgs e)
            {
                e.Handled = true;
                bool denied;
                if (!WinForegroundTracker.ActivateOrToggleWindow(app.Hwnd, out denied) && denied)
                    ShowToast("Permission Denied", "Elevated (Admin) window cannot be focused", "window");
                Dispatcher.BeginInvoke(DispatcherPriority.Background, (Action)delegate { RefreshTaskDock(true); });
            };
            tile.MouseRightButtonDown += delegate(object s, MouseButtonEventArgs e)
            {
                e.Handled = true;
                barPopout.SetTargetWindow(app, perf);
                OpenDrawer("popout");
            };
            tile.MouseDown += delegate(object s, MouseButtonEventArgs e)
            {
                if (e.ChangedButton == MouseButton.Middle)
                {
                    e.Handled = true;
                    bool denied;
                    if (!WinForegroundTracker.CloseWindow(app.Hwnd, out denied) && denied)
                        ShowToast("Permission Denied", "Elevated (Admin) window cannot be closed", "window");
                    Dispatcher.BeginInvoke(DispatcherPriority.Background, (Action)delegate { RefreshTaskDock(true); });
                }
            };

            taskDockStack.Children.Add(tile);
        }
    }

    public static string FormatWsHotkeyLabel(string preset)
    {
        string k = (preset ?? "alt").Trim().ToLowerInvariant();
        if (k == "altshift") return "Alt+Shift+1..5";
        if (k == "ctrlaltf") return "Ctrl+Alt+F1..F5";
        if (k == "off") return "Off";
        return "Alt+1..5";
    }

    public void RefreshWorkspaceTooltip()
    {
        if (wsPillWrap != null)
            wsPillWrap.ToolTip = "Workspaces (" + FormatWsHotkeyLabel(Settings.CaelestiaWsHotkey) + " · Scroll)";
    }

    bool SetCaptureExcluded(bool exclude)
    {
        if (hwnd == IntPtr.Zero) return false;
        if (exclude == excludedFromCapture) return true;
        bool ok = Ml4wScreenCapture.SetExcludedFromCapture(hwnd, exclude);
        if (ok) excludedFromCapture = exclude;
        return ok;
    }

    static DoubleAnimationUsingKeyFrames MakeHyprAnim(double from, double to, int ms)
    {
        var anim = new DoubleAnimationUsingKeyFrames();
        anim.KeyFrames.Add(new DiscreteDoubleKeyFrame(from, KeyTime.FromTimeSpan(TimeSpan.Zero)));
        anim.KeyFrames.Add(new SplineDoubleKeyFrame(to, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(ms)), new KeySpline(0.16, 1.0, 0.30, 1.0)));
        return anim;
    }

    void StopTransitionAnimationsOnly()
    {
        wsSafetyTimer.Stop();
        wsStageTranslate.BeginAnimation(TranslateTransform.XProperty, null);
        wsStageTranslate.BeginAnimation(TranslateTransform.YProperty, null);
        wsOldTranslate.BeginAnimation(TranslateTransform.XProperty, null);
        wsOldTranslate.BeginAnimation(TranslateTransform.YProperty, null);
        wsOldScale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
        wsOldScale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
        wsOldImage.BeginAnimation(UIElement.OpacityProperty, null);
        wsNewTranslate.BeginAnimation(TranslateTransform.XProperty, null);
        wsNewTranslate.BeginAnimation(TranslateTransform.YProperty, null);
        wsNewScale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
        wsNewScale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
        wsNewImage.BeginAnimation(UIElement.OpacityProperty, null);

        wsStageTranslate.X = 0;
        wsStageTranslate.Y = 0;
        wsOldTranslate.X = 0;
        wsOldTranslate.Y = 0;
        wsOldScale.ScaleX = 1.0;
        wsOldScale.ScaleY = 1.0;
        wsOldImage.Opacity = 1.0;
        wsNewTranslate.X = 0;
        wsNewTranslate.Y = 0;
        wsNewScale.ScaleX = 1.0;
        wsNewScale.ScaleY = 1.0;
        wsNewImage.Opacity = 0.0;
    }

    void ClearWorkspaceTransition()
    {
        SetCaptureExcluded(false);
        StopTransitionAnimationsOnly();
        wsTransitionHost.Visibility = Visibility.Collapsed;
        wsOldImage.Source = null;
        wsNewImage.Source = null;
    }

    public void SwitchWorkspace(int index)
    {
        if (disposed) return;
        int clamped = Math.Max(0, Math.Min(4, index));
        int prevIdx = activeWsIndex;
        ++wsAnimSeq;
        ClearWorkspaceTransition();

        if (clamped == prevIdx)
        {
            RefreshWorkspaceVisual(clamped, false);
            return;
        }
        int dir = (clamped > prevIdx) ? 1 : -1;
        string style = (Settings.Ml4wWsTransition ?? "slide").Trim().ToLowerInvariant();
        BitmapSource oldSnap = null;
        bool exclOk = false;
        if (style != "off" && !hiddenForFullscreen && IsVisible)
        {
            exclOk = SetCaptureExcluded(true);
            if (exclOk) Ml4wScreenCapture.WaitFrames(1);
            oldSnap = Ml4wScreenCapture.CapturePrimaryScreen(System.Windows.Forms.Screen.PrimaryScreen);
            if (oldSnap != null)
            {
                wsTransitionHost.Background = Brushes.Black;
                wsOldImage.Source = oldSnap;
                wsOldImage.Opacity = 1.0;
                wsNewImage.Source = null;
                wsNewImage.Opacity = 0.0;
                Panel.SetZIndex(wsNewImage, 0);
                Panel.SetZIndex(wsOldImage, 1);
                wsTransitionHost.Visibility = Visibility.Visible;
                wsTransitionHost.UpdateLayout();
                wsSafetyTimer.Stop();
                wsSafetyTimer.Start();
            }
            else
            {
                SetCaptureExcluded(false);
            }
        }

        activeWsIndex = clamped;
        RefreshWorkspaceVisual(clamped, false);

        int launchSeq = wsAnimSeq;
        if (oldSnap != null && style != "off")
        {
            bool canCaptureNew = exclOk;
            var preTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(24) };
            preTimer.Tick += delegate
            {
                preTimer.Stop();
                if (disposed || wsAnimSeq != launchSeq)
                {
                    SetCaptureExcluded(false);
                    return;
                }
                WinVirtualDesktopBridge.SwitchToIndex(clamped, delegate(int target, Guid targetGuid)
                {
                    if (Dispatcher.CheckAccess()) OnWorkspaceSwitched(target, targetGuid, dir, oldSnap, style, launchSeq, canCaptureNew);
                    else Dispatcher.BeginInvoke((Action)delegate { OnWorkspaceSwitched(target, targetGuid, dir, oldSnap, style, launchSeq, canCaptureNew); });
                });
            };
            preTimer.Start();
        }
        else
        {
            WinVirtualDesktopBridge.SwitchToIndex(clamped, delegate(int target, Guid targetGuid)
            {
                Action applyUi = delegate
                {
                    if (disposed) return;
                    EnsurePinnedToDesktop(targetGuid);
                    EnsureTopmost();
                    RefreshWorkspaceVisual(target, true);
                };
                if (Dispatcher.CheckAccess()) applyUi();
                else Dispatcher.BeginInvoke(applyUi);
            });
        }
    }

    void OnWorkspaceSwitched(int target, Guid targetGuid, int dir, BitmapSource oldSnap, string style, int seq, bool canCaptureNew)
    {
        if (disposed || wsAnimSeq != seq)
        {
            SetCaptureExcluded(false);
            return;
        }
        EnsurePinnedToDesktop(targetGuid);
        EnsureTopmost();
        BitmapSource newSnap = null;
        try
        {
            if (canCaptureNew)
            {
                Ml4wScreenCapture.WaitFrames(2);
                newSnap = Ml4wScreenCapture.CapturePrimaryScreen(System.Windows.Forms.Screen.PrimaryScreen);
            }
        }
        finally
        {
            SetCaptureExcluded(false);
        }
        if (oldSnap != null && style != "off" && !hiddenForFullscreen && IsVisible)
            PlayWorkspaceTransition(oldSnap, newSnap, dir, style, seq);
        else
            ClearWorkspaceTransition();
        RefreshWorkspaceVisual(target, false);
        RefreshTaskDock(true);
    }

    void PlayWorkspaceTransition(BitmapSource oldSnap, BitmapSource newSnap, int dir, string style, int seq)
    {
        StopTransitionAnimationsOnly();
        wsSafetyTimer.Start();

        wsOldImage.Source = oldSnap;
        wsNewImage.Source = newSnap;
        wsTransitionHost.Background = (newSnap != null && (style == "slide" || style == "slidevert"))
            ? (Brush)Brushes.Black
            : Brushes.Transparent;
        wsTransitionHost.Visibility = Visibility.Visible;

        double w = Math.Max(400.0, ActualWidth > 100 ? ActualWidth : 1536.0);
        double h = Math.Max(300.0, ActualHeight > 100 ? ActualHeight : 864.0);

        Action cleanup = delegate
        {
            if (disposed || wsAnimSeq != seq) return;
            ClearWorkspaceTransition();
            if (Settings.Ml4wHyprGaps) ApplyHyprGaps(false);
        };

        if (style == "slide" && newSnap != null)
        {
            double step = w + 14.0;
            Panel.SetZIndex(wsNewImage, 0);
            Panel.SetZIndex(wsOldImage, 1);
            wsOldImage.Opacity = 1.0;
            wsNewImage.Opacity = 1.0;
            wsOldTranslate.X = 0;
            wsNewTranslate.X = dir * step;
            var anim = MakeHyprAnim(0.0, -dir * step, 320);
            anim.Completed += delegate { cleanup(); };
            wsStageTranslate.BeginAnimation(TranslateTransform.XProperty, anim);
        }
        else if (style == "slidevert" && newSnap != null)
        {
            double step = h + 14.0;
            Panel.SetZIndex(wsNewImage, 0);
            Panel.SetZIndex(wsOldImage, 1);
            wsOldImage.Opacity = 1.0;
            wsNewImage.Opacity = 1.0;
            wsOldTranslate.Y = 0;
            wsNewTranslate.Y = dir * step;
            var anim = MakeHyprAnim(0.0, -dir * step, 320);
            anim.Completed += delegate { cleanup(); };
            wsStageTranslate.BeginAnimation(TranslateTransform.YProperty, anim);
        }
        else if (style == "zoom")
        {
            Panel.SetZIndex(wsNewImage, 0);
            Panel.SetZIndex(wsOldImage, 1);
            wsOldImage.Opacity = 1.0;
            if (newSnap != null)
            {
                wsNewImage.Opacity = 0.0;
                wsNewScale.BeginAnimation(ScaleTransform.ScaleXProperty, MakeHyprAnim(1.08, 1.0, 290));
                wsNewScale.BeginAnimation(ScaleTransform.ScaleYProperty, MakeHyprAnim(1.08, 1.0, 290));
                wsNewTranslate.BeginAnimation(TranslateTransform.XProperty, MakeHyprAnim(dir * 96.0, 0.0, 290));
                wsNewImage.BeginAnimation(UIElement.OpacityProperty, MakeHyprAnim(0.0, 1.0, 250));
            }
            var oldSc = MakeHyprAnim(1.0, 0.90, 290);
            oldSc.Completed += delegate { cleanup(); };
            wsOldScale.BeginAnimation(ScaleTransform.ScaleXProperty, oldSc);
            wsOldScale.BeginAnimation(ScaleTransform.ScaleYProperty, MakeHyprAnim(1.0, 0.90, 290));
            wsOldTranslate.BeginAnimation(TranslateTransform.XProperty, MakeHyprAnim(0.0, -dir * 96.0, 290));
            wsOldImage.BeginAnimation(UIElement.OpacityProperty, MakeHyprAnim(1.0, 0.0, 260));
        }
        else if (style == "slide")
        {
            wsOldImage.Opacity = 1.0;
            var tx = MakeHyprAnim(0.0, -dir * w, 280);
            tx.Completed += delegate { cleanup(); };
            wsOldTranslate.BeginAnimation(TranslateTransform.XProperty, tx);
        }
        else if (style == "slidevert")
        {
            wsOldImage.Opacity = 1.0;
            var ty = MakeHyprAnim(0.0, -dir * h, 280);
            ty.Completed += delegate { cleanup(); };
            wsOldTranslate.BeginAnimation(TranslateTransform.YProperty, ty);
        }
        else
        {
            Panel.SetZIndex(wsNewImage, 0);
            Panel.SetZIndex(wsOldImage, 1);
            wsNewImage.Opacity = newSnap != null ? 1.0 : 0.0;
            wsOldImage.Opacity = 1.0;
            var op = MakeHyprAnim(1.0, 0.0, 230);
            op.Completed += delegate { cleanup(); };
            wsOldImage.BeginAnimation(UIElement.OpacityProperty, op);
        }
    }

    void RefreshWorkspaceVisual(int hintActive, bool showToast)
    {
        EnsurePinnedToCurrentDesktop();
        int wsCount, wsActive;
        Guid wsGuid;
        WinVirtualDesktopBridge.GetState(out wsCount, out wsActive, out wsGuid);
        int displayActive = (showToast && hintActive >= 0 && hintActive < 5) ? hintActive : wsActive;
        activeWsIndex = Math.Max(0, Math.Min(4, displayActive));
        int displayCount = Math.Max(wsCount, activeWsIndex + 1);
        for (int i = 0; i < 5; i++)
        {
            bool act = i == activeWsIndex;
            bool exists = i < displayCount;
            wsDots[i].Width = act ? 14 : 10;
            wsDots[i].Height = act ? 24 : 10;
            wsDots[i].CornerRadius = new CornerRadius(act ? 7 : 5);
            wsDots[i].Background = act
                ? CaelestiaPalette.Brush(pal.Primary)
                : (exists ? CaelestiaPalette.Brush(pal.OnSurfaceVariant, 0.55) : CaelestiaPalette.Brush(pal.OutlineVariant, 0.45));
        }
        if (showToast)
            ShowToast("Workspace " + (activeWsIndex + 1), FormatWsHotkeyLabel(Settings.CaelestiaWsHotkey), "layout");
    }

    void OnTelemTick(object sender, EventArgs e)
    {
        if (disposed || !IsVisible) return;
        perf.Sample();

        capsDot.Visibility = perf.CapsLockOn ? Visibility.Visible : Visibility.Collapsed;
        capsDot.Background = CaelestiaPalette.Brush(pal.Tertiary);

        float sv = 0.5f; bool sm = false;
        audio.GetSpeaker(out sv, out sm);
        audioIconBtn.Child = CaelestiaIcons.MakeIcon(
            sm || sv < 0.01f ? "volume_mute" : (sv < 0.45f ? "volume_low" : "volume_high"),
            CaelestiaPalette.Brush(sm ? pal.Error : pal.Secondary), 17);

        netIconBtn.Child = CaelestiaIcons.MakeIcon(
            perf.IsWifi ? "wifi" : "ethernet",
            CaelestiaPalette.Brush(perf.NetConnected ? pal.Secondary : pal.Outline), 17);
        if (!perf.NetConnected)
            netIconBtn.ToolTip = "Network: Offline";
        else if (perf.IsWifi)
        {
            string tip = "Wi-Fi: " + (!string.IsNullOrEmpty(perf.WifiSsid) ? perf.WifiSsid : perf.NetAdapter);
            if (perf.WifiSignalPct > 0) tip += " · " + perf.WifiSignalPct + "%";
            if (!string.IsNullOrEmpty(perf.WifiBand)) tip += " (" + perf.WifiBand + ")";
            netIconBtn.ToolTip = tip;
        }
        else
            netIconBtn.ToolTip = "Ethernet: " + perf.NetAdapter + (string.IsNullOrEmpty(perf.NetIp) ? "" : (" (" + perf.NetIp + ")"));

        battIconBtn.Visibility = perf.HasBattery ? Visibility.Visible : Visibility.Collapsed;
        if (perf.HasBattery)
        {
            battIconBtn.Child = CaelestiaIcons.MakeIcon(
                perf.BatteryCharging ? "battery_charging" : "battery",
                CaelestiaPalette.Brush(perf.BatteryPct <= 20 && !perf.BatteryCharging ? pal.Error : pal.Secondary), 17);
        }

        if (activeDrawer == "dashboard") dashboard.UpdateData(perf, mediaSnap);
        else if (activeDrawer == "popout") barPopout.Refresh(perf);
        else if (activeDrawer == "utilities") utilities.RefreshState();
    }

    void OnMediaBridgeState(string json)
    {
        if (disposed || string.IsNullOrEmpty(json)) return;
        var m = Json.Parse(json) as Dictionary<string, object>;
        if (m == null) return;
        Dispatcher.BeginInvoke((Action)delegate
        {
            if (disposed) return;
            object v;
            mediaSnap.Active = m.TryGetValue("active", out v) && v is bool && (bool)v;
            mediaSnap.Playing = m.TryGetValue("playing", out v) && v is bool && (bool)v;
            mediaSnap.Title = m.TryGetValue("title", out v) ? (v as string ?? "") : "";
            mediaSnap.Artist = m.TryGetValue("artist", out v) ? (v as string ?? "") : "";
            mediaSnap.Album = m.TryGetValue("album", out v) ? (v as string ?? "") : "";
            mediaSnap.ArtDataUrl = m.TryGetValue("art", out v) ? (v as string ?? "") : "";
            if (m.TryGetValue("pos", out v)) try { mediaSnap.PosSec = Convert.ToDouble(v); } catch { }
            if (m.TryGetValue("dur", out v)) try { mediaSnap.DurSec = Convert.ToDouble(v); } catch { }
            if (activeDrawer == "dashboard") dashboard.UpdateData(perf, mediaSnap);
        });
    }

    System.Drawing.Color ResolveWallpaperAccent(string themeId)
    {
        try
        {
            var th = Themes.Find(pageDir, themeId);
            string css = th != null && th.ContainsKey("thumb") ? (th["thumb"] as string ?? "") : "";
            var grad = ThemeThumbHelper.ParseGradient(css);
            return ThemeThumbHelper.PickAccentColor(grad);
        }
        catch { return System.Drawing.Color.FromArgb(255, 176, 202); }
    }

    public void NotifyWallpaperChanged(string themeId)
    {
        if (string.Equals(Settings.CaelestiaScheme, "dynamic", StringComparison.OrdinalIgnoreCase))
            ApplyPalette(CaelestiaPalette.GetById("dynamic", ResolveWallpaperAccent(themeId)));
    }

    public void ApplySchemeById(string schemeId)
    {
        ApplyPalette(CaelestiaPalette.GetById(schemeId, ResolveWallpaperAccent(Settings.Theme)));
    }

    public void ApplyPalette(CaelestiaPalette p)
    {
        pal = p;
        var surfBrush = CaelestiaPalette.Brush(p.Surface);
        barStrip.Background = surfBrush;
        topBorder.Background = surfBrush;
        rightBorder.Background = surfBrush;
        bottomBorder.Background = surfBrush;
        for (int i = 0; i < frameCorners.Length; i++)
            frameCorners[i].Fill = surfBrush;
        for (int i = 0; i < dynamicFillets.Count; i++)
            dynamicFillets[i].Fill = surfBrush;

        osIconBtn.Background = CaelestiaPalette.Brush(p.SurfaceContainer);
        osIconBtn.Child = CaelestiaIcons.MakeIcon("logo", CaelestiaPalette.Brush(p.Primary), 20);
        wsPillWrap.Background = CaelestiaPalette.Brush(p.SurfaceContainer);
        if (taskDockWrap != null) taskDockWrap.Background = CaelestiaPalette.Brush(p.SurfaceContainer);
        activeWinBtn.Background = CaelestiaPalette.Brush(p.SurfaceContainer, 0.72);
        lblActiveWin.Foreground = CaelestiaPalette.Brush(p.OnSurfaceVariant);
        RefreshTaskDock(true);
        clockBtn.Background = CaelestiaPalette.Brush(p.SurfaceContainer);
        lblBarH.Foreground = CaelestiaPalette.Brush(p.Tertiary);
        lblBarM.Foreground = CaelestiaPalette.Brush(p.Tertiary);
        statusPill.Background = CaelestiaPalette.Brush(p.SurfaceContainer);
        utilBtn.Background = CaelestiaPalette.Brush(p.SurfaceContainer);
        utilBtn.Child = CaelestiaIcons.MakeIcon("sliders", CaelestiaPalette.Brush(p.Tertiary), 18);
        powerBtn.Background = CaelestiaPalette.Brush(p.ErrorContainer, 0.65);
        powerBtn.Child = CaelestiaIcons.MakeIcon("power", CaelestiaPalette.Brush(p.Error), 18);

        dashboard.ApplyPalette(p);
        launcher.ApplyPalette(p);
        session.ApplyPalette(p);
        osd.ApplyPalette(p);
        utilities.ApplyPalette(p);
        barPopout.ApplyPalette(p);
        toastHost.ApplyPalette(p);
    }

    // ---- ICaelestiaHostActions ----
    public void SwitchWallpaper(string themeId) { host.SwitchThemeFromSwitcher(themeId, 1); }
    public void SetColorScheme(string schemeId) { host.SetCaelestiaScheme(schemeId); }
    public void CycleColorScheme()
    {
        int idx = Array.IndexOf(CaelestiaPalette.SchemeIds, Settings.CaelestiaScheme);
        int next = (idx + 1) % CaelestiaPalette.SchemeIds.Length;
        string sid = CaelestiaPalette.SchemeIds[next];
        SetColorScheme(sid);
        ShowToast("Colour Scheme", pal.Name, "palette");
    }
    public void OpenSettings() { host.OpenSettingsFromShell(); }
    public void OpenThemeSwitcher() { host.ToggleThemeSwitcher(); }
    public void ToggleWallpaperPause() { host.ToggleManualPauseFromShell(); }
    public void ToggleLowMode() { host.SetLowModeFromUi(!Settings.LowMode); }
    public void ToggleAppBar() { host.SetCaelestiaAppBar(!Settings.CaelestiaAppBar); SyncAppBar(); }
    public void ToggleHideTaskbar()
    {
        bool next = !Settings.CaelestiaHideTaskbar;
        host.SetCaelestiaHideTaskbar(next);
        if (Settings.Ml4wHyprGaps) ApplyHyprGaps(true);
        if (next)
        {
            if (!lastTaskbarDenied) ShowToast("Windows Taskbar", "Taskbar hidden", "window");
        }
        else
        {
            ShowToast("Windows Taskbar", "Taskbar restored", "window");
        }
    }
    void ApplyHyprGaps(bool force)
    {
        if (disposed) return;
        if (!Settings.Ml4wHyprGaps || !Settings.CaelestiaShell || !IsVisible || hiddenForFullscreen)
        {
            if (!Settings.Ml4wHyprGaps) hyprGaps.RestoreAll();
            return;
        }
        var scr = System.Windows.Forms.Screen.PrimaryScreen;
        double scaleX = 1.0, scaleY = 1.0;
        var src = PresentationSource.FromVisual(this);
        if (src != null && src.CompositionTarget != null)
        {
            Matrix m = src.CompositionTarget.TransformToDevice;
            scaleX = m.M11;
            scaleY = m.M22;
        }
        hyprGaps.TickWithInsets(
            scr, selfPid, scaleX, scaleY,
            Settings.Ml4wHyprGaps, Settings.Ml4wHyprAutoTile,
            Settings.Ml4wHyprOuterGap, Settings.Ml4wHyprInnerGap,
            BarWidth, FrameThick, FrameThick, FrameThick,
            Settings.CaelestiaHideTaskbar, force);
    }
    public void SyncHyprGaps(bool force)
    {
        if (!Settings.Ml4wHyprGaps) { hyprGaps.RestoreAll(); return; }
        ApplyHyprGaps(force);
    }
    public bool GetHyprGaps() { return Settings.Ml4wHyprGaps; }
    public void ToggleHyprGaps()
    {
        bool next = !Settings.Ml4wHyprGaps;
        host.SetMl4wHyprGaps(next);
        SyncHyprGaps(true);
        if (next) ShowToast("Hyprland Gaps Mode", "Outer " + Settings.Ml4wHyprOuterGap + "px · Inner " + Settings.Ml4wHyprInnerGap + "px", "layout");
        else ShowToast("Hyprland Gaps Mode", "Disabled — windows restored", "layout");
    }
    public bool GetHyprAutoTile() { return Settings.Ml4wHyprAutoTile; }
    public void ToggleHyprAutoTile()
    {
        bool next = !Settings.Ml4wHyprAutoTile;
        host.SetMl4wHyprAutoTile(next);
        SyncHyprGaps(true);
        ShowToast("Hyprland Auto-Tile", next ? "Enabled" : "Disabled", "layout");
    }
    public int GetHyprOuterGap() { return Settings.Ml4wHyprOuterGap; }
    public void StepHyprOuterGap(int delta)
    {
        host.SetMl4wHyprOuterGap(Settings.Ml4wHyprOuterGap + delta);
        if (Settings.Ml4wHyprGaps) ApplyHyprGaps(true);
    }
    public int GetHyprInnerGap() { return Settings.Ml4wHyprInnerGap; }
    public void StepHyprInnerGap(int delta)
    {
        host.SetMl4wHyprInnerGap(Settings.Ml4wHyprInnerGap + delta);
        if (Settings.Ml4wHyprGaps) ApplyHyprGaps(true);
    }
    public string GetWsTransition() { return Settings.Ml4wWsTransition ?? "slide"; }
    public void CycleWsTransition()
    {
        string cur = (Settings.Ml4wWsTransition ?? "slide").Trim().ToLowerInvariant();
        int idx = Array.IndexOf(Settings.ValidMl4wWsTransitions, cur);
        int nextIdx = (idx + 1) % Settings.ValidMl4wWsTransitions.Length;
        string next = Settings.ValidMl4wWsTransitions[nextIdx];
        host.SetMl4wWsTransition(next);
        string lbl = next == "slidevert" ? "Vertical" : (next == "zoom" ? "Zoom" : (next == "fade" ? "Fade" : (next == "off" ? "Off" : "Slide")));
        ShowToast("Workspace Effect", lbl, "sparkles");
    }

    public void ReloadWallpaper() { host.ReloadFromShell(); }
    public void HideShell() { host.SetCaelestiaShell(false); }
    public void MediaCommand(string act, double seekSec) { mediaBridge.HandleCommand(act, seekSec); }
    public void ShowToast(string title, string body, string icon) { toastHost.Show(title, body, icon); }
    public List<SwitcherThemeItem> GetWallpaperItems() { return host.BuildSwitcherItems(); }
    public string GetActiveThemeId() { return Settings.Theme; }
    public string GetActiveSchemeId() { return Settings.CaelestiaScheme; }
    public string GetPageDir() { return pageDir; }
    public bool IsWallpaperPaused() { return host.IsManualPaused(); }
    public bool IsLowMode() { return Settings.LowMode; }
    public bool IsAppBarEnabled() { return Settings.CaelestiaAppBar; }
    public bool IsHideTaskbarEnabled() { return Settings.CaelestiaHideTaskbar; }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        SetCaptureExcluded(false);
        hyprGaps.RestoreAll();
        SystemEvents.DisplaySettingsChanged -= OnDisplayChanged;
        fastTimer.Stop();
        medTimer.Stop();
        telemTimer.Stop();
        osdHideTimer.Stop();
        topDwellTimer.Stop();
        wsSafetyTimer.Stop();
        if (dashboard != null) dashboard.StopAnimations();
        appBar.Dispose();
        taskbarCtrl.Dispose();
        superKeyHook.Dispose();
        mediaBridge.Dispose();
        audio.Dispose();
        try { Close(); } catch { }
    }
}
#endif
