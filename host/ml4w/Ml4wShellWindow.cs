// Unified ML4W-style Desktop Shell Window for DiyarDesk (Windows).
// Floating top bar, left wallpaper sidebar, right control center sidebar, bottom dock,
// Walker-style launcher, ISO-week calendar, fastfetch welcome card, OSD, and blue light overlay.
// Strictly C# 5 compatible (.NET Framework 4.x csc.exe).

#if HAS_WPF_VIDEO
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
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

sealed class Ml4wShellWindow : Window, IMl4wHostActions, IDisposable
{
    [DllImport("user32.dll")] static extern int GetWindowLong(IntPtr h, int idx);
    [DllImport("user32.dll")] static extern int SetWindowLong(IntPtr h, int idx, int val);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")] static extern IntPtr SetWindowLongPtr(IntPtr h, int idx, IntPtr val);

    const int GWLP_HWNDPARENT = -8;
    const int GWL_EXSTYLE = -20;
    const int WS_EX_TOOLWINDOW = 0x00000080;
    const int WS_EX_APPWINDOW = 0x00040000;
    const int WS_EX_NOACTIVATE = 0x08000000;
    const double TopBarHeight = 38.0;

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
    readonly Ml4wBlueLightOverlay blueLightOverlay = new Ml4wBlueLightOverlay();

    readonly DispatcherTimer fastTimer;
    readonly DispatcherTimer medTimer;
    readonly DispatcherTimer telemTimer;
    readonly DispatcherTimer osdHideTimer;
    readonly DispatcherTimer barAutoHideTimer;
    readonly DispatcherTimer dockAutoHideTimer;
    readonly DispatcherTimer rightEdgeHoverTimer;
    readonly DispatcherTimer wsSafetyTimer;
    int wsAnimSeq;

    Ml4wPalette pal;
    System.Drawing.Color lastDynamicSeed = System.Drawing.Color.FromArgb(123, 232, 232);
    bool lightDynamicMode;
    IntPtr hwnd = IntPtr.Zero;
    bool disposed;
    bool hiddenForFullscreen;
    bool barHovered;
    bool barHiddenByAuto;
    bool dockHovered;
    bool dockHiddenByAuto;
    bool dockOccludedByWindow;
    bool barOverlayTight;
    bool excludedFromCapture;
    IntPtr lastFgHwnd = IntPtr.Zero;
    Guid lastPinnedDesktop = Guid.Empty;
    float prevSpkVol = -1f;
    bool prevSpkMute;
    float prevMicVol = -1f;
    bool prevMicMute;
    bool lastTaskbarDenied;

    // Active panel state
    bool leftOpen;
    bool rightOpen;
    string activeModal = ""; // "", "launcher", "calendar", "welcome", "keybinds", "power"

    // Root layout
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

    // Top Floating Bar
    readonly Border topBar = new Border
    {
        Height = TopBarHeight,
        CornerRadius = new CornerRadius(12),
        BorderThickness = new Thickness(1),
        Padding = new Thickness(10, 0, 10, 0),
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Top,
        Margin = new Thickness(0, 10, 0, 0)
    };
    readonly TranslateTransform barShift = new TranslateTransform(0, 0);
    readonly Border barRevealStrip = new Border
    {
        Width = 520,
        Height = 6,
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Top,
        Background = new SolidColorBrush(Color.FromArgb(1, 0, 0, 0)),
        Visibility = Visibility.Collapsed
    };
    Border barWpBtn, barLauncherBtn, barClockBtn, barBellBtn, barVolChip, barNetChip, barBattChip, barMlBadgeBtn, barPowerBtn;
    Border barWinCountChip, barCpuChip, barRamChip;
    TextBlock lblWinCount, lblClockTime, lblClockDate, lblCpuChip, lblRamChip, lblVolChip, lblBattChip;
    readonly Border[] wsPills = new Border[5];
    readonly TextBlock[] wsLabels = new TextBlock[5];
    int activeWsIndex;

    // Bottom Floating Dock
    readonly Border bottomDock = new Border
    {
        Height = 50,
        CornerRadius = new CornerRadius(14),
        BorderThickness = new Thickness(1),
        Padding = new Thickness(8, 0, 8, 0),
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Bottom,
        Margin = new Thickness(0, 0, 0, 10)
    };
    readonly TranslateTransform dockShift = new TranslateTransform(0, 0);
    readonly Border dockRevealPill = new Border
    {
        Width = 64,
        Height = 3,
        CornerRadius = new CornerRadius(1.5),
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Bottom,
        Margin = new Thickness(0, 0, 0, 3)
    };
    readonly Border dockRevealStrip = new Border
    {
        Width = 360,
        Height = 10,
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Bottom,
        Background = new SolidColorBrush(Color.FromArgb(1, 0, 0, 0)),
        Visibility = Visibility.Collapsed
    };
    Border dockLauncherBtn, dockDivider;
    readonly StackPanel dockItemsStack = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
    readonly Dictionary<string, ImageSource> appIconCache = new Dictionary<string, ImageSource>(StringComparer.OrdinalIgnoreCase);
    string lastDockSig = "";

    // Floating dock context menu
    readonly Border dockContextMenu = new Border
    {
        CornerRadius = new CornerRadius(10),
        BorderThickness = new Thickness(1),
        Padding = new Thickness(6),
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Bottom,
        Margin = new Thickness(0, 0, 0, 68),
        Visibility = Visibility.Collapsed
    };

    // Sidebars & Modals
    readonly Ml4wWallpaperSidebar leftSidebar;
    readonly TranslateTransform leftShift = new TranslateTransform(-340, 0);
    readonly Ml4wControlSidebar rightSidebar;
    readonly TranslateTransform rightShift = new TranslateTransform(340, 0);
    readonly Border rightEdgeGrip = new Border { Width = 3, Height = 24, CornerRadius = new CornerRadius(1.5), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
    readonly Border rightEdgeHandle = new Border
    {
        Width = 10,
        Height = 56,
        HorizontalAlignment = HorizontalAlignment.Right,
        VerticalAlignment = VerticalAlignment.Center,
        CornerRadius = new CornerRadius(8, 0, 0, 8),
        BorderThickness = new Thickness(1, 1, 0, 1),
        Opacity = 0.45,
        Cursor = Cursors.Hand,
        Visibility = Visibility.Collapsed,
        ToolTip = "ML4W Control Center (Ctrl+Alt+S)"
    };
    readonly Ml4wLauncherModal launcherModal;
    readonly Ml4wCalendarPopup calendarPopup;
    readonly Ml4wWelcomeModal welcomeModal;
    readonly Ml4wKeybindsModal keybindsModal;
    readonly Ml4wPowerModal powerModal;
    readonly Ml4wOsdPill osdPill;
    readonly Ml4wToastHost toastHost;

    public Ml4wShellWindow(HostContext host, string pageDir)
    {
        this.host = host;
        this.pageDir = pageDir;
        this.selfPid = (uint)System.Diagnostics.Process.GetCurrentProcess().Id;
        this.lastDynamicSeed = ResolveWallpaperAccent(Settings.Theme);
        this.pal = Ml4wPalette.GetById(Settings.Ml4wScheme, lastDynamicSeed);

        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        Topmost = true;
        ShowInTaskbar = false;
        ResizeMode = ResizeMode.NoResize;
        ShowActivated = false;

        System.Windows.Forms.Integration.ElementHost.EnableModelessKeyboardInterop(this);

        leftSidebar = new Ml4wWallpaperSidebar(this);
        leftSidebar.HorizontalAlignment = HorizontalAlignment.Left;
        leftSidebar.VerticalAlignment = VerticalAlignment.Stretch;
        leftSidebar.Margin = new Thickness(12, 12, 0, 12);
        leftSidebar.RenderTransform = leftShift;
        leftSidebar.Visibility = Visibility.Collapsed;

        rightSidebar = new Ml4wControlSidebar(this, audio, brightness);
        rightSidebar.HorizontalAlignment = HorizontalAlignment.Right;
        rightSidebar.VerticalAlignment = VerticalAlignment.Stretch;
        rightSidebar.Margin = new Thickness(0, 12, 12, 12);
        rightSidebar.RenderTransform = rightShift;
        rightSidebar.Visibility = Visibility.Collapsed;

        launcherModal = new Ml4wLauncherModal(this, appIndexer);
        launcherModal.HorizontalAlignment = HorizontalAlignment.Center;
        launcherModal.VerticalAlignment = VerticalAlignment.Center;
        launcherModal.Visibility = Visibility.Collapsed;

        calendarPopup = new Ml4wCalendarPopup(pal);
        calendarPopup.HorizontalAlignment = HorizontalAlignment.Center;
        calendarPopup.VerticalAlignment = VerticalAlignment.Top;
        calendarPopup.Margin = new Thickness(0, 56, 0, 0);
        calendarPopup.Visibility = Visibility.Collapsed;

        welcomeModal = new Ml4wWelcomeModal(this);
        welcomeModal.HorizontalAlignment = HorizontalAlignment.Center;
        welcomeModal.VerticalAlignment = VerticalAlignment.Center;
        welcomeModal.Visibility = Visibility.Collapsed;

        keybindsModal = new Ml4wKeybindsModal(this);
        keybindsModal.HorizontalAlignment = HorizontalAlignment.Center;
        keybindsModal.VerticalAlignment = VerticalAlignment.Center;
        keybindsModal.Visibility = Visibility.Collapsed;

        powerModal = new Ml4wPowerModal(this);
        powerModal.HorizontalAlignment = HorizontalAlignment.Center;
        powerModal.VerticalAlignment = VerticalAlignment.Center;
        powerModal.Visibility = Visibility.Collapsed;

        osdPill = new Ml4wOsdPill(pal);
        osdPill.HorizontalAlignment = HorizontalAlignment.Right;
        osdPill.VerticalAlignment = VerticalAlignment.Top;
        osdPill.Margin = new Thickness(0, 58, 16, 0);
        osdPill.Visibility = Visibility.Collapsed;

        toastHost = new Ml4wToastHost(pal);
        toastHost.Margin = new Thickness(0, 0, 16, 16);

        fastTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(80) };
        fastTimer.Tick += OnFastTick;

        medTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(350) };
        medTimer.Tick += OnMedTick;

        telemTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1000) };
        telemTimer.Tick += OnTelemTick;

        osdHideTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(2200) };
        osdHideTimer.Tick += delegate
        {
            osdHideTimer.Stop();
            osdPill.Visibility = Visibility.Collapsed;
        };

        barAutoHideTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(900) };
        barAutoHideTimer.Tick += delegate
        {
            barAutoHideTimer.Stop();
            if (Settings.Ml4wBarAutohide && Settings.Ml4wShowTopBar && !barHovered && activeModal != "calendar" && !leftOpen && !rightOpen)
                SetBarHiddenByAuto(true);
        };

        dockAutoHideTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(900) };
        dockAutoHideTimer.Tick += delegate
        {
            dockAutoHideTimer.Stop();
            if ((Settings.Ml4wDockAutohide || (Settings.Ml4wDockSmartHide && dockOccludedByWindow)) && !dockHovered && dockContextMenu.Visibility != Visibility.Visible)
                SetDockHiddenByAuto(true);
        };

        rightEdgeHoverTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(360) };
        rightEdgeHoverTimer.Tick += delegate
        {
            rightEdgeHoverTimer.Stop();
            if (!disposed && Settings.Ml4wShell && !rightOpen && !hiddenForFullscreen)
                SetRightSidebar(true);
        };

        wsSafetyTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(800) };
        wsSafetyTimer.Tick += delegate
        {
            wsSafetyTimer.Stop();
            ++wsAnimSeq;
            ClearWorkspaceTransition();
        };

        BuildVisualTree();
        ApplyVisualStyle();

        SourceInitialized += OnSourceInitialized;
        SystemEvents.DisplaySettingsChanged += OnDisplayChanged;

        mediaBridge.StateChanged += OnMediaBridgeState;
        mediaBridge.Start();

        fastTimer.Start();
        medTimer.Start();
        telemTimer.Start();

        superKeyHook = new WinSuperKeyHook(delegate
        {
            if (disposed) return;
            Dispatcher.BeginInvoke((Action)delegate
            {
                if (!disposed && Settings.Ml4wShell && Settings.CaelestiaWinKey && !hiddenForFullscreen)
                    TogglePanel("launcher");
            });
        });

        appIndexer.EnsureIndexedAsync();
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        base.OnPreviewKeyDown(e);
        if (e.Key == Key.Escape && (leftOpen || rightOpen || !string.IsNullOrEmpty(activeModal) || dockContextMenu.Visibility == Visibility.Visible))
        {
            if (!string.IsNullOrEmpty(activeModal))
                CloseModalsOnly();
            else
                CloseAllPanels();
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

    void OnDisplayChanged(object sender, EventArgs e)
    {
        Dispatcher.BeginInvoke((Action)delegate
        {
            if (disposed) return;
            SyncBoundsToPrimaryScreen();
            blueLightOverlay.SyncBounds();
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

    void EnsureTopmost()
    {
        if (hwnd == IntPtr.Zero || disposed || !IsVisible || hiddenForFullscreen) return;
        try
        {
            Native.SetWindowPos(hwnd, new IntPtr(-1), 0, 0, 0, 0, 0x0001 | 0x0002 | Native.SWP_NOACTIVATE);
        }
        catch { }
    }

    System.Drawing.Rectangle GetTopBarPhysicalRect(System.Windows.Forms.Screen scr)
    {
        if (scr == null) return System.Drawing.Rectangle.Empty;
        double scaleX = 1.0, scaleY = 1.0;
        var src = PresentationSource.FromVisual(this);
        if (src != null && src.CompositionTarget != null)
        {
            Matrix m = src.CompositionTarget.TransformToDevice;
            scaleX = m.M11;
            scaleY = m.M22;
        }
        double wDip = topBar.ActualWidth > 40 ? topBar.ActualWidth : 520.0;
        int pw = (int)Math.Round(wDip * scaleX);
        int ph = (int)Math.Round((TopBarHeight + 12.0) * scaleY);
        var b = scr.Bounds;
        return new System.Drawing.Rectangle(b.Left + (b.Width - pw) / 2, b.Top, pw, ph);
    }

    void ApplyTopBarOverlayFit(bool tight)
    {
        barOverlayTight = tight;
        if (tight)
        {
            topBar.Height = 34.0;
            topBar.Margin = new Thickness(0, 2, 0, 0);
        }
        else
        {
            topBar.Height = TopBarHeight;
            topBar.Margin = new Thickness(0, 10, 0, 0);
        }
    }

    public void SyncAppBar()
    {
        if (disposed) return;
        if (Settings.Ml4wReserveTopSpace && Settings.Ml4wShowTopBar && !Settings.Ml4wBarAutohide && IsVisible && !hiddenForFullscreen)
        {
            if (barOverlayTight) ApplyTopBarOverlayFit(false);
            var scr = System.Windows.Forms.Screen.PrimaryScreen;
            double scaleY = 1.0;
            var src = PresentationSource.FromVisual(this);
            if (src != null && src.CompositionTarget != null)
                scaleY = src.CompositionTarget.TransformToDevice.M22;
            int physH = (int)Math.Round((TopBarHeight + 14.0) * scaleY);
            appBar.SetReservedTopHeight(scr, physH);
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
        if (cur != Guid.Empty && cur != lastPinnedDesktop)
        {
            if (!VirtualDesktopHelper.IsWindowOnCurrentDesktop(hwnd))
                VirtualDesktopHelper.MoveToCurrentDesktop(hwnd, cur);
            lastPinnedDesktop = cur;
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
        clickCatcher.MouseLeftButtonDown += delegate { CloseAllPanels(); };
        rootGrid.Children.Add(clickCatcher);

        BuildTopBar();
        rootGrid.Children.Add(barRevealStrip);
        rootGrid.Children.Add(topBar);

        BuildBottomDock();
        rootGrid.Children.Add(dockRevealStrip);
        rootGrid.Children.Add(bottomDock);
        rootGrid.Children.Add(dockContextMenu);

        rootGrid.Children.Add(leftSidebar);
        rootGrid.Children.Add(rightSidebar);
        rightEdgeHandle.Child = rightEdgeGrip;
        rightEdgeHandle.MouseEnter += delegate
        {
            rightEdgeHandle.Opacity = 0.95;
            rightEdgeHoverTimer.Stop();
            rightEdgeHoverTimer.Start();
        };
        rightEdgeHandle.MouseLeave += delegate
        {
            rightEdgeHandle.Opacity = 0.45;
            rightEdgeHoverTimer.Stop();
        };
        rightEdgeHandle.MouseLeftButtonDown += delegate(object s, MouseButtonEventArgs e)
        {
            e.Handled = true;
            rightEdgeHoverTimer.Stop();
            SetRightSidebar(true);
        };
        rootGrid.Children.Add(rightEdgeHandle);
        rootGrid.Children.Add(calendarPopup);
        rootGrid.Children.Add(launcherModal);
        rootGrid.Children.Add(welcomeModal);
        rootGrid.Children.Add(keybindsModal);
        rootGrid.Children.Add(powerModal);
        rootGrid.Children.Add(osdPill);
        rootGrid.Children.Add(toastHost);

        Content = rootGrid;
    }

    void BuildTopBar()
    {
        var barRow = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };

        barWpBtn = MakeTopBarChip(null, null, delegate { TogglePanel("wallpaper"); });
        barWpBtn.ToolTip = "Wallpaper Selector (Ctrl+Alt+W)";
        barRow.Children.Add(barWpBtn);

        // Workspace pills 1..5
        var wsWrap = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0, 4, 0) };
        for (int i = 0; i < 5; i++)
        {
            int idx = i;
            var lbl = Ml4wUiHelpers.MakeText((i + 1).ToString(), 11, Ml4wPalette.Brush(pal.TextMuted), FontWeights.SemiBold);
            lbl.HorizontalAlignment = HorizontalAlignment.Center;
            lbl.VerticalAlignment = VerticalAlignment.Center;
            var pill = new Border
            {
                Width = 22,
                Height = 22,
                CornerRadius = new CornerRadius(11),
                Margin = new Thickness(2, 0, 2, 0),
                Cursor = Cursors.Hand,
                Child = lbl
            };
            pill.MouseLeftButtonDown += delegate(object s, MouseButtonEventArgs e)
            {
                e.Handled = true;
                SwitchWorkspace(idx);
            };
            wsPills[i] = pill;
            wsLabels[i] = lbl;
            wsWrap.Children.Add(pill);
        }
        barRow.Children.Add(wsWrap);

        lblWinCount = Ml4wUiHelpers.MakeText("0", 11, Ml4wPalette.Brush(pal.TextMuted), FontWeights.SemiBold);
        barWinCountChip = MakeTopBarChip("window", lblWinCount, delegate { TogglePanel("launcher"); });
        barWinCountChip.ToolTip = "Open windows";
        barRow.Children.Add(barWinCountChip);

        barLauncherBtn = MakeTopBarChip("grid_apps", null, delegate { TogglePanel("launcher"); });
        barLauncherBtn.ToolTip = "App Launcher (Ctrl+Alt+Space)";
        barRow.Children.Add(barLauncherBtn);

        barRow.Children.Add(MakeBarSeparator());

        // Center Clock + Date
        var clockStack = new StackPanel { Orientation = Orientation.Vertical, VerticalAlignment = VerticalAlignment.Center };
        lblClockTime = Ml4wUiHelpers.MakeText(DateTime.Now.ToString("HH:mm"), 12.5, Ml4wPalette.Brush(pal.Text), FontWeights.Bold);
        lblClockTime.HorizontalAlignment = HorizontalAlignment.Center;
        lblClockTime.Margin = new Thickness(0, -1, 0, -2);
        lblClockDate = Ml4wUiHelpers.MakeText(DateTime.Now.ToString("ddd, dd MMM", CultureInfo.InvariantCulture), 9.5, Ml4wPalette.Brush(pal.TextMuted), FontWeights.Medium);
        lblClockDate.HorizontalAlignment = HorizontalAlignment.Center;
        clockStack.Children.Add(lblClockTime);
        clockStack.Children.Add(lblClockDate);
        barClockBtn = new Border
        {
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(10, 2, 10, 2),
            Margin = new Thickness(2, 0, 2, 0),
            Cursor = Cursors.Hand,
            Background = Brushes.Transparent,
            Child = clockStack
        };
        barClockBtn.MouseLeftButtonDown += delegate(object s, MouseButtonEventArgs e)
        {
            e.Handled = true;
            TogglePanel("calendar");
        };
        barRow.Children.Add(barClockBtn);

        barRow.Children.Add(MakeBarSeparator());

        // Right Telemetry + Controls
        barBellBtn = MakeTopBarChip("bell", null, delegate { TogglePanel("sidebar"); });
        barBellBtn.ToolTip = "Control Center (Ctrl+Alt+S)";
        barRow.Children.Add(barBellBtn);

        lblCpuChip = Ml4wUiHelpers.MakeText("0%", 11, Ml4wPalette.Brush(pal.Text), FontWeights.SemiBold);
        barCpuChip = MakeTopBarChip("cpu", lblCpuChip, delegate { TogglePanel("welcome"); });
        barCpuChip.ToolTip = "System Info";
        barRow.Children.Add(barCpuChip);

        lblRamChip = Ml4wUiHelpers.MakeText("0%", 11, Ml4wPalette.Brush(pal.Text), FontWeights.SemiBold);
        barRamChip = MakeTopBarChip("gauge", lblRamChip, delegate { TogglePanel("welcome"); });
        barRamChip.ToolTip = "Memory Usage";
        barRow.Children.Add(barRamChip);

        lblVolChip = Ml4wUiHelpers.MakeText("50%", 11, Ml4wPalette.Brush(pal.Text), FontWeights.SemiBold);
        barVolChip = MakeTopBarChip("volume_high", lblVolChip, delegate
        {
            float v; bool m;
            if (audio.GetSpeaker(out v, out m))
                audio.SetSpeakerMuted(!m);
        });
        barVolChip.MouseWheel += delegate(object s, MouseWheelEventArgs e)
        {
            e.Handled = true;
            float v; bool m;
            if (audio.GetSpeaker(out v, out m))
            {
                float next = Math.Max(0f, Math.Min(1f, v + (e.Delta > 0 ? 0.04f : -0.04f)));
                audio.SetSpeakerVolume(next);
            }
        };
        barVolChip.ToolTip = "Volume (click to mute, scroll to adjust)";
        barRow.Children.Add(barVolChip);

        barNetChip = MakeTopBarChip("wifi", null, delegate { WinPowerActions.OpenWifiSettings(); });
        barNetChip.ToolTip = "Network Settings";
        barRow.Children.Add(barNetChip);

        lblBattChip = Ml4wUiHelpers.MakeText("100%", 11, Ml4wPalette.Brush(pal.Text), FontWeights.SemiBold);
        barBattChip = MakeTopBarChip("battery", lblBattChip, delegate { TogglePanel("sidebar"); });
        barBattChip.Visibility = Visibility.Collapsed;
        barRow.Children.Add(barBattChip);

        barMlBadgeBtn = new Border
        {
            CornerRadius = new CornerRadius(7),
            Margin = new Thickness(4, 0, 2, 0),
            Cursor = Cursors.Hand,
            VerticalAlignment = VerticalAlignment.Center,
            Child = Ml4wIcons.MakeMl4wLogoBadge(pal, 24, 11)
        };
        barMlBadgeBtn.ToolTip = "ML4W Control Center (Ctrl+Alt+S)";
        barMlBadgeBtn.MouseLeftButtonDown += delegate(object s, MouseButtonEventArgs e)
        {
            e.Handled = true;
            TogglePanel("sidebar");
        };
        barRow.Children.Add(barMlBadgeBtn);

        barPowerBtn = MakeTopBarChip("power", null, delegate { TogglePanel("power"); });
        barPowerBtn.ToolTip = "Power Session (Ctrl+Alt+P)";
        barRow.Children.Add(barPowerBtn);

        topBar.RenderTransform = barShift;
        topBar.Child = barRow;
        topBar.MouseEnter += delegate
        {
            barHovered = true;
            barAutoHideTimer.Stop();
            SetBarHiddenByAuto(false);
            RefreshBarCompactVisibility();
        };
        topBar.MouseLeave += delegate
        {
            barHovered = false;
            RefreshBarCompactVisibility();
            if (Settings.Ml4wBarAutohide && Settings.Ml4wShowTopBar && activeModal != "calendar" && !leftOpen && !rightOpen)
                barAutoHideTimer.Start();
        };
        barRevealStrip.MouseEnter += delegate
        {
            barHovered = true;
            barAutoHideTimer.Stop();
            SetBarHiddenByAuto(false);
        };
    }

    void SetBarHiddenByAuto(bool hide)
    {
        barHiddenByAuto = hide;
        barRevealStrip.Visibility = (Settings.Ml4wShowTopBar && Settings.Ml4wBarAutohide && hide) ? Visibility.Visible : Visibility.Collapsed;
        var anim = new DoubleAnimation(hide ? -60.0 : 0.0, TimeSpan.FromMilliseconds(180))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };
        barShift.BeginAnimation(TranslateTransform.YProperty, anim);
    }

    Border MakeTopBarChip(string iconName, TextBlock valueLbl, Action onClick)
    {
        var sp = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        if (!string.IsNullOrEmpty(iconName))
        {
            var cp = new ContentPresenter
            {
                VerticalAlignment = VerticalAlignment.Center,
                Content = Ml4wIcons.MakeIcon(iconName, Ml4wPalette.Brush(pal.Text), 13)
            };
            sp.Children.Add(cp);
        }
        if (valueLbl != null)
        {
            valueLbl.VerticalAlignment = VerticalAlignment.Center;
            if (!string.IsNullOrEmpty(iconName)) valueLbl.Margin = new Thickness(5, 0, 0, 0);
            sp.Children.Add(valueLbl);
        }
        var bd = new Border
        {
            Height = 26,
            CornerRadius = new CornerRadius(7),
            Padding = new Thickness(6, 0, 6, 0),
            Margin = new Thickness(1, 0, 1, 0),
            Background = Brushes.Transparent,
            Cursor = Cursors.Hand,
            VerticalAlignment = VerticalAlignment.Center,
            Child = sp
        };
        bd.MouseEnter += delegate { bd.Background = Ml4wPalette.Brush(pal.BgHover, 0.72); };
        bd.MouseLeave += delegate { bd.Background = Brushes.Transparent; };
        if (onClick != null)
            bd.MouseLeftButtonDown += delegate(object s, MouseButtonEventArgs e) { e.Handled = true; onClick(); };
        return bd;
    }

    Border MakeBarSeparator()
    {
        return new Border
        {
            Width = 1,
            Height = 16,
            Margin = new Thickness(6, 0, 6, 0),
            Background = Ml4wPalette.Brush(pal.Border, 0.30),
            VerticalAlignment = VerticalAlignment.Center
        };
    }

    void BuildBottomDock()
    {
        var dockRow = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };

        dockLauncherBtn = new Border
        {
            Width = 36,
            Height = 36,
            CornerRadius = new CornerRadius(9),
            Cursor = Cursors.Hand,
            Background = Brushes.Transparent,
            Child = Ml4wIcons.MakeIcon("grid_apps", Ml4wPalette.Brush(pal.Accent), 18)
        };
        dockLauncherBtn.ToolTip = "App Launcher (right-click for dock options)";
        dockLauncherBtn.MouseEnter += delegate { dockLauncherBtn.Background = Ml4wPalette.Brush(pal.BgHover, 0.8); };
        dockLauncherBtn.MouseLeave += delegate { dockLauncherBtn.Background = Brushes.Transparent; };
        dockLauncherBtn.MouseLeftButtonDown += delegate(object s, MouseButtonEventArgs e)
        {
            e.Handled = true;
            TogglePanel("launcher");
        };
        dockLauncherBtn.MouseRightButtonDown += delegate(object s, MouseButtonEventArgs e)
        {
            e.Handled = true;
            ShowDockContextForLauncher();
        };

        dockDivider = new Border
        {
            Width = 1,
            Height = 24,
            Margin = new Thickness(6, 0, 6, 0),
            Background = Ml4wPalette.Brush(pal.Border, 0.35),
            VerticalAlignment = VerticalAlignment.Center
        };

        dockRow.Children.Add(dockLauncherBtn);
        dockRow.Children.Add(dockDivider);
        dockRow.Children.Add(dockItemsStack);

        bottomDock.RenderTransform = dockShift;
        bottomDock.Child = dockRow;
        dockRevealStrip.Child = dockRevealPill;

        bottomDock.MouseEnter += delegate
        {
            dockHovered = true;
            dockAutoHideTimer.Stop();
            SetDockHiddenByAuto(false);
        };
        bottomDock.MouseLeave += delegate
        {
            dockHovered = false;
            if (Settings.Ml4wDockAutohide || (Settings.Ml4wDockSmartHide && dockOccludedByWindow))
                dockAutoHideTimer.Start();
        };
        dockRevealStrip.MouseEnter += delegate
        {
            dockHovered = true;
            dockAutoHideTimer.Stop();
            SetDockHiddenByAuto(false);
        };
    }

    System.Drawing.Rectangle GetDockPhysicalRect(System.Windows.Forms.Screen scr)
    {
        if (scr == null) return System.Drawing.Rectangle.Empty;
        double scaleX = 1.0, scaleY = 1.0;
        var src = PresentationSource.FromVisual(this);
        if (src != null && src.CompositionTarget != null)
        {
            Matrix m = src.CompositionTarget.TransformToDevice;
            scaleX = m.M11;
            scaleY = m.M22;
        }
        double wDip = bottomDock.ActualWidth > 40 ? bottomDock.ActualWidth : 300.0;
        double bottomMarginDip = (Settings.Ml4wShell && Settings.CaelestiaHideTaskbar && !hiddenForFullscreen) ? 12.0 : 56.0;
        int pw = (int)Math.Round(wDip * scaleX);
        int ph = (int)Math.Round(56.0 * scaleY);
        int bm = (int)Math.Round(bottomMarginDip * scaleY);
        var b = scr.Bounds;
        return new System.Drawing.Rectangle(b.Left + (b.Width - pw) / 2, b.Bottom - bm - ph, pw, ph);
    }

    void SetDockHiddenByAuto(bool hide)
    {
        dockHiddenByAuto = hide;
        bool canAutoReveal = Settings.Ml4wShowDock && (Settings.Ml4wDockAutohide || Settings.Ml4wDockSmartHide);
        dockRevealStrip.Visibility = (canAutoReveal && hide) ? Visibility.Visible : Visibility.Collapsed;
        bottomDock.IsHitTestVisible = !hide;
        var anim = new DoubleAnimation(hide ? 72.0 : 0.0, TimeSpan.FromMilliseconds(180))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };
        dockShift.BeginAnimation(TranslateTransform.YProperty, anim);
        var fadeAnim = new DoubleAnimation(hide ? 0.0 : 1.0, TimeSpan.FromMilliseconds(160));
        bottomDock.BeginAnimation(UIElement.OpacityProperty, fadeAnim);
    }

    sealed class PinnedAppEntry
    {
        public string Name = "";
        public string Path = "";
    }

    List<PinnedAppEntry> ParsePinnedApps()
    {
        var list = new List<PinnedAppEntry>();
        string raw = Settings.Ml4wPinnedApps ?? "";
        if (string.IsNullOrEmpty(raw))
        {
            list.Add(new PinnedAppEntry { Name = "File Explorer", Path = "explorer.exe" });
            list.Add(new PinnedAppEntry { Name = "PowerShell", Path = "powershell.exe" });
            list.Add(new PinnedAppEntry { Name = "Notepad", Path = "notepad.exe" });
            return list;
        }
        string[] parts = raw.Split(new char[] { '\n', ';' }, StringSplitOptions.RemoveEmptyEntries);
        for (int i = 0; i < parts.Length; i++)
        {
            string line = parts[i].Trim();
            int bar = line.IndexOf('|');
            if (bar > 0)
                list.Add(new PinnedAppEntry { Name = line.Substring(0, bar).Trim(), Path = line.Substring(bar + 1).Trim() });
            else if (!string.IsNullOrEmpty(line))
                list.Add(new PinnedAppEntry { Name = System.IO.Path.GetFileNameWithoutExtension(line), Path = line });
        }
        return list;
    }

    void SavePinnedApps(List<PinnedAppEntry> list)
    {
        var sb = new System.Text.StringBuilder();
        for (int i = 0; i < list.Count; i++)
        {
            if (i > 0) sb.Append(';');
            sb.Append(list[i].Name).Append('|').Append(list[i].Path);
        }
        host.SetMl4wPinnedApps(sb.ToString());
        lastDockSig = "";
        RefreshBottomDock(true);
    }

    public void TogglePinApp(string launchPath, string displayName)
    {
        if (string.IsNullOrEmpty(launchPath)) return;
        List<PinnedAppEntry> list = ParsePinnedApps();
        int found = -1;
        for (int i = 0; i < list.Count; i++)
        {
            if (string.Equals(list[i].Path, launchPath, StringComparison.OrdinalIgnoreCase)
                || string.Equals(System.IO.Path.GetFileNameWithoutExtension(list[i].Path), System.IO.Path.GetFileNameWithoutExtension(launchPath), StringComparison.OrdinalIgnoreCase))
            {
                found = i;
                break;
            }
        }
        if (found >= 0)
            list.RemoveAt(found);
        else
            list.Add(new PinnedAppEntry { Name = string.IsNullOrEmpty(displayName) ? System.IO.Path.GetFileNameWithoutExtension(launchPath) : displayName, Path = launchPath });
        SavePinnedApps(list);
    }

    ImageSource ResolveAppIcon(ForegroundAppInfo app, string fallbackExe)
    {
        string key = app != null
            ? (!string.IsNullOrEmpty(app.ExePath) ? app.ExePath : ("hwnd:" + app.Hwnd.ToInt64()))
            : ("path:" + (fallbackExe ?? ""));
        ImageSource cached;
        if (appIconCache.TryGetValue(key, out cached)) return cached;

        ImageSource bmp = null;
        try
        {
            if (app != null && app.Hwnd != IntPtr.Zero)
            {
                IntPtr hIcon = WinForegroundTracker.GetWindowIconHandle(app.Hwnd);
                if (hIcon != IntPtr.Zero)
                {
                    bmp = Imaging.CreateBitmapSourceFromHIcon(hIcon, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                    bmp.Freeze();
                }
            }
        }
        catch { bmp = null; }

        string path = app != null && !string.IsNullOrEmpty(app.ExePath) ? app.ExePath : fallbackExe;
        if (bmp == null && !string.IsNullOrEmpty(path))
        {
            try
            {
                string full = path;
                if (!File.Exists(full))
                {
                    string sys32 = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), path);
                    string winDir = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), path);
                    if (File.Exists(sys32)) full = sys32;
                    else if (File.Exists(winDir)) full = winDir;
                }
                if (File.Exists(full))
                {
                    using (System.Drawing.Icon ico = System.Drawing.Icon.ExtractAssociatedIcon(full))
                    {
                        if (ico != null && ico.Handle != IntPtr.Zero)
                        {
                            bmp = Imaging.CreateBitmapSourceFromHIcon(ico.Handle, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                            bmp.Freeze();
                        }
                    }
                }
            }
            catch { bmp = null; }
        }

        if (bmp != null)
        {
            if (appIconCache.Count > 96) appIconCache.Clear();
            appIconCache[key] = bmp;
        }
        return bmp;
    }

    void RefreshBottomDock(bool forceRebuild)
    {
        if (!Settings.Ml4wShowDock) return;
        List<ForegroundAppInfo> wins = fgTracker.EnumOpenWindows(selfPid, 10);
        lblWinCount.Text = wins.Count.ToString();

        List<PinnedAppEntry> pinned = ParsePinnedApps();
        var sig = new System.Text.StringBuilder();
        for (int i = 0; i < pinned.Count; i++) sig.Append("P:").Append(pinned[i].Path).Append(';');
        for (int i = 0; i < wins.Count; i++)
            sig.Append(wins[i].Hwnd.ToInt64()).Append(':').Append(wins[i].IsActive ? '1' : '0').Append(':').Append(wins[i].IsMinimized ? 'm' : 'n').Append(';');
        string curSig = sig.ToString();
        if (!forceRebuild && string.Equals(curSig, lastDockSig, StringComparison.Ordinal)) return;
        lastDockSig = curSig;

        dockItemsStack.Children.Clear();
        var matchedHwnds = new HashSet<IntPtr>();

        // 1. Pinned apps (match with open window if running)
        for (int i = 0; i < pinned.Count; i++)
        {
            PinnedAppEntry p = pinned[i];
            string pProc = System.IO.Path.GetFileNameWithoutExtension(p.Path);
            ForegroundAppInfo matchWin = null;
            for (int w = 0; w < wins.Count; w++)
            {
                if (matchedHwnds.Contains(wins[w].Hwnd)) continue;
                if (string.Equals(wins[w].ProcessName, pProc, StringComparison.OrdinalIgnoreCase)
                    || (!string.IsNullOrEmpty(wins[w].ExePath) && string.Equals(wins[w].ExePath, p.Path, StringComparison.OrdinalIgnoreCase)))
                {
                    matchWin = wins[w];
                    matchedHwnds.Add(wins[w].Hwnd);
                    break;
                }
            }
            dockItemsStack.Children.Add(MakeDockItem(p.Name, p.Path, matchWin, true));
        }

        // 2. Remaining open windows
        for (int w = 0; w < wins.Count; w++)
        {
            if (matchedHwnds.Contains(wins[w].Hwnd)) continue;
            dockItemsStack.Children.Add(MakeDockItem(wins[w].Title, wins[w].ExePath, wins[w], false));
        }
    }

    Border MakeDockItem(string title, string launchPath, ForegroundAppInfo win, bool isPinned)
    {
        bool isRunning = win != null;
        bool isActive = win != null && win.IsActive;

        var inner = new Grid { Width = 36, Height = 38 };
        ImageSource ico = ResolveAppIcon(win, launchPath);
        UIElement iconEl;
        if (ico != null)
        {
            iconEl = new Image { Source = ico, Width = 22, Height = 22, Stretch = Stretch.Uniform };
        }
        else
        {
            string ch = string.IsNullOrEmpty(title) ? "A" : title.Substring(0, 1).ToUpperInvariant();
            var t = Ml4wUiHelpers.MakeText(ch, 12, Ml4wPalette.Brush(pal.Accent), FontWeights.Bold);
            t.HorizontalAlignment = HorizontalAlignment.Center;
            t.VerticalAlignment = VerticalAlignment.Center;
            iconEl = t;
        }
        var icoHost = new Border
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 0, 3),
            Child = iconEl
        };
        inner.Children.Add(icoHost);

        if (isRunning)
        {
            var dot = new Border
            {
                Width = isActive ? 12 : 5,
                Height = 3.5,
                CornerRadius = new CornerRadius(1.75),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Bottom,
                Margin = new Thickness(0, 0, 0, 2),
                Background = Ml4wPalette.Brush(isActive ? pal.Accent : pal.TextMuted)
            };
            inner.Children.Add(dot);
        }

        var btn = new Border
        {
            Width = 38,
            Height = 38,
            CornerRadius = new CornerRadius(9),
            Margin = new Thickness(2, 0, 2, 0),
            Cursor = Cursors.Hand,
            BorderThickness = new Thickness(1),
            Background = isActive ? Ml4wPalette.Brush(pal.Accent, 0.16) : Brushes.Transparent,
            BorderBrush = isActive ? Ml4wPalette.Brush(pal.Accent, 0.48) : Brushes.Transparent,
            ToolTip = title,
            Child = inner
        };
        btn.MouseEnter += delegate
        {
            if (!isActive) btn.Background = Ml4wPalette.Brush(pal.BgHover, 0.78);
        };
        btn.MouseLeave += delegate
        {
            if (!isActive) btn.Background = Brushes.Transparent;
        };
        btn.MouseLeftButtonDown += delegate(object s, MouseButtonEventArgs e)
        {
            e.Handled = true;
            HideDockContext();
            if (win != null)
            {
                IntPtr targetHwnd = win.Hwnd;
                bool wasMinimized = Native.IsIconic(targetHwnd);
                bool denied;
                WinForegroundTracker.ActivateOrToggleWindow(targetHwnd, out denied);
                if (denied)
                {
                    ShowToast("Elevated Window", "Requires elevated rights to switch", "window");
                    return;
                }
                EnsureTopmost();
                RefreshBottomDock(true);
                if (!Native.IsIconic(targetHwnd) && (wasMinimized || Native.GetForegroundWindow() != targetHwnd))
                {
                    var retryTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(90) };
                    retryTimer.Tick += delegate
                    {
                        retryTimer.Stop();
                        if (!disposed && Native.IsWindow(targetHwnd) && !Native.IsIconic(targetHwnd))
                        {
                            WinForegroundTracker.RaiseWindowToFront(targetHwnd);
                            EnsureTopmost();
                            RefreshBottomDock(true);
                        }
                    };
                    retryTimer.Start();
                }
            }
            else if (!string.IsNullOrEmpty(launchPath))
            {
                try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(launchPath) { UseShellExecute = true }); }
                catch { }
            }
        };
        btn.MouseRightButtonDown += delegate(object s, MouseButtonEventArgs e)
        {
            e.Handled = true;
            ShowDockContextForItem(title, launchPath, win, isPinned);
        };
        return btn;
    }

    void ShowDockContextForLauncher()
    {
        var stack = new StackPanel { Orientation = Orientation.Vertical, MinWidth = 175 };
        stack.Children.Add(MakeContextRow("Open Control Center", delegate
        {
            HideDockContext();
            SetRightSidebar(true);
        }));
        stack.Children.Add(MakeContextRow("Open Wallpapers", delegate
        {
            HideDockContext();
            SetLeftSidebar(true);
        }));
        stack.Children.Add(MakeContextRow(Settings.Ml4wShowTopBar ? "Hide Top Status Bar" : "Show Top Status Bar", delegate
        {
            HideDockContext();
            SetShowTopBar(!Settings.Ml4wShowTopBar);
        }));
        stack.Children.Add(MakeContextRow(Settings.Ml4wDockSmartHide ? "Disable Smart Dock Hide" : "Enable Smart Dock Hide", delegate
        {
            HideDockContext();
            SetDockSmartHide(!Settings.Ml4wDockSmartHide);
        }));
        stack.Children.Add(MakeContextRow(Settings.Ml4wDockAutohide ? "Disable Dock Autohide" : "Enable Dock Autohide", delegate
        {
            HideDockContext();
            SetDockAutohide(!Settings.Ml4wDockAutohide);
        }));
        stack.Children.Add(MakeContextRow(Settings.Ml4wBarAutohide ? "Disable Top Bar Autohide" : "Enable Top Bar Autohide", delegate
        {
            HideDockContext();
            SetBarAutohide(!Settings.Ml4wBarAutohide);
        }));
        stack.Children.Add(MakeContextRow(Settings.Ml4wReserveTopSpace ? "Disable Reserve Top Space" : "Enable Reserve Top Space", delegate
        {
            HideDockContext();
            ToggleAppBar();
        }));
        stack.Children.Add(MakeContextRow(Settings.Ml4wHyprGaps ? "Disable Hyprland Gaps" : "Enable Hyprland Gaps", delegate
        {
            HideDockContext();
            SetHyprGaps(!Settings.Ml4wHyprGaps);
        }));
        stack.Children.Add(MakeContextRow(Settings.CaelestiaHideTaskbar ? "Show Windows Taskbar" : "Hide Windows Taskbar", delegate
        {
            HideDockContext();
            ToggleHideTaskbar();
        }));
        stack.Children.Add(MakeContextRow("Hide Dock", delegate
        {
            HideDockContext();
            SetShowDock(false);
        }));
        dockContextMenu.Child = stack;
        dockContextMenu.Visibility = Visibility.Visible;
        SyncInputMask();
    }

    void ShowDockContextForItem(string title, string launchPath, ForegroundAppInfo win, bool isPinned)
    {
        var stack = new StackPanel { Orientation = Orientation.Vertical, MinWidth = 165 };
        if (!string.IsNullOrEmpty(launchPath))
        {
            stack.Children.Add(MakeContextRow(isPinned ? "Unpin from Dock" : "Pin to Dock", delegate
            {
                HideDockContext();
                TogglePinApp(launchPath, title);
            }));
        }
        if (win != null)
        {
            stack.Children.Add(MakeContextRow(win.IsMinimized ? "Restore Window" : "Minimize Window", delegate
            {
                HideDockContext();
                bool d;
                WinForegroundTracker.ActivateOrToggleWindow(win.Hwnd, out d);
            }));
            stack.Children.Add(MakeContextRow("Close Window", delegate
            {
                HideDockContext();
                bool d;
                WinForegroundTracker.CloseWindow(win.Hwnd, out d);
                if (d) ShowToast("Elevated Window", "Cannot close elevated window", "window");
            }));
        }
        dockContextMenu.Child = stack;
        dockContextMenu.Visibility = Visibility.Visible;
        SyncInputMask();
    }

    Border MakeContextRow(string label, Action onClick)
    {
        var txt = Ml4wUiHelpers.MakeText(label, 11.5, Ml4wPalette.Brush(pal.Text), FontWeights.Medium);
        var bd = new Border
        {
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(10, 6, 10, 6),
            Cursor = Cursors.Hand,
            Background = Brushes.Transparent,
            Child = txt
        };
        bd.MouseEnter += delegate { bd.Background = Ml4wPalette.Brush(pal.BgHover); };
        bd.MouseLeave += delegate { bd.Background = Brushes.Transparent; };
        bd.MouseLeftButtonDown += delegate(object s, MouseButtonEventArgs e)
        {
            e.Handled = true;
            if (onClick != null) onClick();
        };
        return bd;
    }

    void HideDockContext()
    {
        if (dockContextMenu.Visibility == Visibility.Visible)
        {
            dockContextMenu.Visibility = Visibility.Collapsed;
            SyncInputMask();
        }
    }

    void SyncInputMask()
    {
        bool anyOpen = leftOpen || rightOpen || !string.IsNullOrEmpty(activeModal) || dockContextMenu.Visibility == Visibility.Visible;
        clickCatcher.Visibility = anyOpen ? Visibility.Visible : Visibility.Collapsed;
        bool needsTextFocus = leftOpen || activeModal == "launcher";
        SetNoActivate(!needsTextFocus);
    }

    public void RequestInputFocus(UIElement target)
    {
        if (hwnd == IntPtr.Zero || target == null) return;
        SetNoActivate(false);
        Native.AllowSetForegroundWindow((int)selfPid);
        Native.SetForegroundWindow(hwnd);
        Activate();
        target.Focus();
        Keyboard.Focus(target);
    }

    public void ShowShell()
    {
        if (disposed) return;
        if (!IsVisible) Show();
        EnsureTopmost();
        SyncBoundsToPrimaryScreen();
        SyncAppBar();
        SyncTaskbarHidden();
        SyncSuperKeyHook();
        blueLightOverlay.SetEnabled(Settings.Ml4wBlueLight && !hiddenForFullscreen);
        ApplyVisualStyle();
        EnsurePinnedToCurrentDesktop();
        if (Settings.Ml4wBarAutohide && Settings.Ml4wShowTopBar && barAutoHideTimer != null) barAutoHideTimer.Start();
        if (Settings.Ml4wDockAutohide && Settings.Ml4wShowDock && dockAutoHideTimer != null) dockAutoHideTimer.Start();
        SyncRightEdgeHandle();
    }

    void SyncRightEdgeHandle()
    {
        if (rightEdgeHandle == null) return;
        bool show = Settings.Ml4wShell && !Settings.Ml4wShowTopBar && !rightOpen && !hiddenForFullscreen;
        rightEdgeHandle.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        if (!show && rightEdgeHoverTimer != null) rightEdgeHoverTimer.Stop();
    }

    public void HideShellInternal()
    {
        if (disposed) return;
        hyprGaps.RestoreAll();
        CloseAllPanels();
        appBar.Remove();
        taskbarCtrl.Restore();
        superKeyHook.Stop();
        blueLightOverlay.SetEnabled(false);
        if (IsVisible) Hide();
    }

    public void SyncTaskbarHidden()
    {
        if (disposed) return;
        bool wantHide = Settings.Ml4wShell && Settings.CaelestiaHideTaskbar && IsVisible && !hiddenForFullscreen;
        bottomDock.Margin = new Thickness(0, 0, 0, wantHide ? 12 : 56);
        dockRevealStrip.Margin = new Thickness(0, 0, 0, wantHide ? 0 : 48);
        dockContextMenu.Margin = new Thickness(0, 0, 0, wantHide ? 70 : 114);
        toastHost.Margin = new Thickness(0, 0, 16, wantHide ? 16 : 60);
        if (wantHide)
        {
            bool denied;
            taskbarCtrl.SetHidden(true, out denied);
            lastTaskbarDenied = denied;
            if (denied)
                ShowToast("Windows Taskbar", "Windows Explorer taskbar could not be hidden", "window");
        }
        else
        {
            lastTaskbarDenied = false;
            taskbarCtrl.Restore();
        }
    }

    public void SyncSuperKeyHook()
    {
        if (!disposed && Settings.Ml4wShell && Settings.CaelestiaWinKey && IsVisible && !hiddenForFullscreen)
        {
            superKeyHook.SetPaused(false);
            superKeyHook.Start();
        }
        else
        {
            superKeyHook.Stop();
        }
    }

    public void TogglePanel(string panel)
    {
        if (disposed) return;
        string p = (panel ?? "").Trim().ToLowerInvariant();
        if (p == "wallpaper")
        {
            SetLeftSidebar(!leftOpen);
            return;
        }
        if (p == "sidebar" || p == "control")
        {
            SetRightSidebar(!rightOpen);
            return;
        }
        if (p == "dock")
        {
            SetShowDock(!Settings.Ml4wShowDock);
            return;
        }
        if (p == "launcher" || p == "calendar" || p == "welcome" || p == "keybinds" || p == "power")
        {
            if (activeModal == p) CloseModalsOnly();
            else OpenModal(p);
        }
    }

    void SetLeftSidebar(bool open)
    {
        leftOpen = open;
        HideDockContext();
        if (open)
        {
            leftSidebar.RefreshItems();
            leftSidebar.Visibility = Visibility.Visible;
            var anim = new DoubleAnimation(-330.0, 0.0, TimeSpan.FromMilliseconds(210))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
            };
            leftShift.BeginAnimation(TranslateTransform.XProperty, anim);
        }
        else
        {
            leftSidebar.Visibility = Visibility.Collapsed;
        }
        SyncInputMask();
    }

    void SetRightSidebar(bool open)
    {
        rightOpen = open;
        HideDockContext();
        if (open)
        {
            rightSidebar.RefreshLiveState(perf, mediaSnap);
            rightSidebar.Visibility = Visibility.Visible;
            var anim = new DoubleAnimation(330.0, 0.0, TimeSpan.FromMilliseconds(210))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
            };
            rightShift.BeginAnimation(TranslateTransform.XProperty, anim);
        }
        else
        {
            rightSidebar.Visibility = Visibility.Collapsed;
        }
        SyncRightEdgeHandle();
        SyncInputMask();
    }

    void OpenModal(string name)
    {
        HideDockContext();
        CloseModalsOnly();
        activeModal = name;
        if (name == "launcher")
        {
            launcherModal.OnOpened();
            launcherModal.Visibility = Visibility.Visible;
            SyncInputMask();
            Dispatcher.BeginInvoke((Action)delegate
            {
                if (!disposed && activeModal == "launcher")
                {
                    SetNoActivate(false);
                    Native.AllowSetForegroundWindow((int)selfPid);
                    Native.SetForegroundWindow(hwnd);
                    Activate();
                    launcherModal.FocusInput();
                }
            }, DispatcherPriority.Input);
            return;
        }
        if (name == "calendar")
        {
            calendarPopup.ResetToToday();
            calendarPopup.Visibility = Visibility.Visible;
        }
        else if (name == "welcome")
        {
            welcomeModal.UpdateData(perf, ResolveActiveThemeDisplayName());
            welcomeModal.Visibility = Visibility.Visible;
        }
        else if (name == "keybinds")
        {
            keybindsModal.Visibility = Visibility.Visible;
        }
        else if (name == "power")
        {
            powerModal.Visibility = Visibility.Visible;
        }
        SyncInputMask();
    }

    void CloseModalsOnly()
    {
        activeModal = "";
        launcherModal.Visibility = Visibility.Collapsed;
        calendarPopup.Visibility = Visibility.Collapsed;
        welcomeModal.Visibility = Visibility.Collapsed;
        keybindsModal.Visibility = Visibility.Collapsed;
        powerModal.Visibility = Visibility.Collapsed;
        HideDockContext();
        SyncInputMask();
        if (Settings.Ml4wBarAutohide && Settings.Ml4wShowTopBar && !barHovered && !leftOpen && !rightOpen && barAutoHideTimer != null)
            barAutoHideTimer.Start();
    }

    public void CloseModals()
    {
        CloseModalsOnly();
    }

    void CloseAllPanels()
    {
        leftOpen = false;
        rightOpen = false;
        leftSidebar.Visibility = Visibility.Collapsed;
        rightSidebar.Visibility = Visibility.Collapsed;
        CloseModalsOnly();
        SyncRightEdgeHandle();
        if (Settings.Ml4wBarAutohide && Settings.Ml4wShowTopBar && !barHovered && barAutoHideTimer != null)
            barAutoHideTimer.Start();
    }

    string ResolveActiveThemeDisplayName()
    {
        try
        {
            var th = Themes.Find(pageDir, Settings.Theme);
            if (th != null && th.ContainsKey("name") && th["name"] is string)
                return th["name"] as string;
        }
        catch { }
        return Settings.Theme;
    }

    void OnFastTick(object sender, EventArgs e)
    {
        if (disposed || !Settings.Ml4wShell) return;
        var scr = System.Windows.Forms.Screen.PrimaryScreen;
        bool fs = WinForegroundTracker.IsForegroundFullscreen(scr, selfPid);
        if (fs != hiddenForFullscreen)
        {
            hiddenForFullscreen = fs;
            rootGrid.Visibility = fs ? Visibility.Collapsed : Visibility.Visible;
            blueLightOverlay.SetEnabled(!fs && Settings.Ml4wBlueLight);
            SyncTaskbarHidden();
            SyncSuperKeyHook();
            SyncAppBar();
            SyncRightEdgeHandle();
            if (!fs) EnsureTopmost();
        }
        if (fs) return;

        IntPtr fg = Native.GetForegroundWindow();
        if (fg != lastFgHwnd)
        {
            lastFgHwnd = fg;
            EnsureTopmost();
        }

        bool wantTightBar = !Settings.Ml4wHyprGaps && Settings.Ml4wShowTopBar && !Settings.Ml4wReserveTopSpace && !Settings.Ml4wBarAutohide
            && WinForegroundTracker.DoesForegroundOverlapRect(scr, selfPid, GetTopBarPhysicalRect(scr));
        if (wantTightBar != barOverlayTight)
            ApplyTopBarOverlayFit(wantTightBar);

        if (Settings.Ml4wHyprGaps)
            ApplyHyprGaps(false);
        else
            hyprGaps.RestoreAll();

        bool shouldSmartDuck = Settings.Ml4wShowDock && !Settings.Ml4wDockAutohide && Settings.Ml4wDockSmartHide
            && WinForegroundTracker.DoesForegroundOverlapRect(scr, selfPid, GetDockPhysicalRect(scr));
        if (shouldSmartDuck != dockOccludedByWindow)
        {
            dockOccludedByWindow = shouldSmartDuck;
            if (shouldSmartDuck)
            {
                if (!dockHovered && dockContextMenu.Visibility != Visibility.Visible)
                    SetDockHiddenByAuto(true);
            }
            else
            {
                dockAutoHideTimer.Stop();
                if (dockHiddenByAuto) SetDockHiddenByAuto(false);
            }
        }

        float sv, mv;
        bool sm, mm;
        if (audio.GetSpeaker(out sv, out sm))
        {
            if (prevSpkVol >= 0f && (Math.Abs(sv - prevSpkVol) > 0.015f || sm != prevSpkMute))
            {
                string ic = sm || sv < 0.01f ? "volume_mute" : (sv < 0.45f ? "volume_low" : "volume_high");
                ShowOsd(ic, sv, sm);
            }
            prevSpkVol = sv;
            prevSpkMute = sm;
        }
        if (audio.GetMic(out mv, out mm))
        {
            if (prevMicVol >= 0f && mm != prevMicMute)
                ShowOsd(mm ? "mic_off" : "mic", mv, mm);
            prevMicVol = mv;
            prevMicMute = mm;
        }
    }

    void ShowOsd(string iconName, double normVal, bool muted)
    {
        osdPill.ShowValue(iconName, normVal, muted);
        osdPill.Visibility = Visibility.Visible;
        osdHideTimer.Stop();
        osdHideTimer.Start();
    }

    void OnMedTick(object sender, EventArgs e)
    {
        if (disposed || !Settings.Ml4wShell || hiddenForFullscreen) return;
        if (IsVisible && Settings.Ml4wShell && Settings.CaelestiaHideTaskbar && !hiddenForFullscreen)
            taskbarCtrl.EnforceHidden();
        lblClockTime.Text = DateTime.Now.ToString("HH:mm");
        lblClockDate.Text = DateTime.Now.ToString("ddd, dd MMM", CultureInfo.InvariantCulture);

        int count;
        int curIdx;
        Guid curGuid;
        WinVirtualDesktopBridge.GetState(out count, out curIdx, out curGuid);
        if (curIdx != activeWsIndex)
        {
            activeWsIndex = curIdx;
            RefreshWorkspaceVisual();
        }
        if (curGuid != Guid.Empty)
        {
            if (curGuid != lastPinnedDesktop)
            {
                lastPinnedDesktop = curGuid;
                if (!VirtualDesktopHelper.IsWindowOnCurrentDesktop(hwnd))
                    VirtualDesktopHelper.MoveToCurrentDesktop(hwnd, curGuid);
            }
        }
        RefreshBottomDock(false);
    }

    void OnTelemTick(object sender, EventArgs e)
    {
        if (disposed || !Settings.Ml4wShell || hiddenForFullscreen) return;
        EnsurePinnedToCurrentDesktop();
        perf.Sample();

        lblCpuChip.Text = ((int)Math.Round(perf.CpuPct)).ToString() + "%";
        lblRamChip.Text = ((int)Math.Round(perf.MemPct)).ToString() + "%";

        float sv; bool sm;
        if (audio.GetSpeaker(out sv, out sm))
        {
            lblVolChip.Text = sm ? "Mute" : ((int)Math.Round(sv * 100f)).ToString() + "%";
            string ic = sm || sv < 0.01f ? "volume_mute" : (sv < 0.45f ? "volume_low" : "volume_high");
            UpdateChipIcon(barVolChip, ic, sm ? pal.Error : pal.Text);
        }

        UpdateChipIcon(barNetChip, perf.IsWifi ? "wifi" : "ethernet", perf.NetConnected ? pal.Text : pal.Error);
        if (perf.HasBattery)
        {
            barBattChip.Visibility = Visibility.Visible;
            lblBattChip.Text = perf.BatteryPct.ToString() + "%";
            UpdateChipIcon(barBattChip, perf.BatteryCharging ? "battery_charging" : "battery",
                perf.BatteryPct <= 20 && !perf.BatteryCharging ? pal.Error : pal.Text);
        }
        else
        {
            barBattChip.Visibility = Visibility.Collapsed;
        }
        RefreshBarCompactVisibility();

        if (rightOpen)
            rightSidebar.RefreshLiveState(perf, mediaSnap);
        if (activeModal == "welcome")
            welcomeModal.UpdateData(perf, ResolveActiveThemeDisplayName());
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
            if (rightOpen) rightSidebar.RefreshLiveState(perf, mediaSnap);
        });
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

    bool SetCaptureExcluded(bool exclude)
    {
        if (hwnd == IntPtr.Zero) return false;
        if (exclude == excludedFromCapture) return true;
        bool ok = Ml4wScreenCapture.SetExcludedFromCapture(hwnd, exclude);
        if (ok) excludedFromCapture = exclude;
        return ok;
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
            RefreshWorkspaceVisual();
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
        RefreshWorkspaceVisual();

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
                WinVirtualDesktopBridge.SwitchToIndex(clamped, delegate(int idx, Guid tg)
                {
                    if (Dispatcher.CheckAccess()) OnWorkspaceSwitched(idx, tg, dir, oldSnap, style, launchSeq, canCaptureNew);
                    else Dispatcher.BeginInvoke((Action)delegate { OnWorkspaceSwitched(idx, tg, dir, oldSnap, style, launchSeq, canCaptureNew); });
                });
            };
            preTimer.Start();
        }
        else
        {
            WinVirtualDesktopBridge.SwitchToIndex(clamped, delegate(int idx, Guid tg)
            {
                if (Dispatcher.CheckAccess()) PinAfterSwitch(tg);
                else Dispatcher.BeginInvoke((Action)delegate { PinAfterSwitch(tg); });
            });
        }
    }

    void PinAfterSwitch(Guid tg)
    {
        if (disposed || hwnd == IntPtr.Zero) return;
        Guid cur = tg != Guid.Empty ? tg : VirtualDesktopHelper.GetCurrentDesktopGuid();
        if (cur != Guid.Empty)
        {
            lastPinnedDesktop = cur;
            if (!VirtualDesktopHelper.IsWindowOnCurrentDesktop(hwnd))
                VirtualDesktopHelper.MoveToCurrentDesktop(hwnd, cur);
        }
        EnsureTopmost();
    }

    void OnWorkspaceSwitched(int idx, Guid tg, int dir, BitmapSource oldSnap, string style, int seq, bool canCaptureNew)
    {
        if (disposed || wsAnimSeq != seq)
        {
            SetCaptureExcluded(false);
            return;
        }
        PinAfterSwitch(tg);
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
        RefreshBottomDock(true);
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

    void RefreshWorkspaceVisual()
    {
        if (pal == null) return;
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        for (int i = 0; i < 5; i++)
        {
            bool act = i == activeWsIndex;
            wsPills[i].Background = act ? Ml4wPalette.Brush(pal.Accent) : Ml4wPalette.Brush(pal.BgControl, 0.55);
            wsLabels[i].Foreground = Ml4wPalette.Brush(act ? pal.OnAccent : pal.TextMuted);
            wsLabels[i].FontWeight = act ? FontWeights.Bold : FontWeights.SemiBold;
            wsPills[i].BeginAnimation(FrameworkElement.WidthProperty,
                new DoubleAnimation(act ? 30.0 : 22.0, TimeSpan.FromMilliseconds(160)) { EasingFunction = ease });
        }
    }

    void RefreshBarCompactVisibility()
    {
        bool compactHide = Settings.Ml4wBarCompact && !barHovered;
        Visibility vis = compactHide ? Visibility.Collapsed : Visibility.Visible;
        barWinCountChip.Visibility = vis;
        barCpuChip.Visibility = vis;
        barRamChip.Visibility = vis;
        barNetChip.Visibility = vis;
        if (compactHide) barBattChip.Visibility = Visibility.Collapsed;
        else if (perf.HasBattery) barBattChip.Visibility = Visibility.Visible;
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
        catch { return System.Drawing.Color.FromArgb(123, 232, 232); }
    }

    public void NotifyWallpaperChanged(string themeId, string localImagePath)
    {
        if (disposed) return;
        if (!string.IsNullOrEmpty(localImagePath))
            lastDynamicSeed = Ml4wPalette.ExtractDominantColor(localImagePath);
        else
            lastDynamicSeed = ResolveWallpaperAccent(themeId);

        if (string.Equals(Settings.Ml4wScheme, "dynamic", StringComparison.OrdinalIgnoreCase)
            || Settings.Ml4wUpdateThemeFromWallpaper)
        {
            pal = Ml4wPalette.BuildDynamic(lastDynamicSeed, lightDynamicMode);
            ApplyVisualStyle();
        }
        if (leftOpen)
            leftSidebar.RefreshActiveHighlight();
    }

    public void ApplySchemeById(string schemeId)
    {
        string sid = (schemeId ?? "ml4w").Trim().ToLowerInvariant();
        if (sid == "dynamic")
            pal = Ml4wPalette.BuildDynamic(lastDynamicSeed, lightDynamicMode);
        else
            pal = Ml4wPalette.GetById(sid, lastDynamicSeed);
        ApplyVisualStyle();
    }

    public void ApplyVisualStyle()
    {
        if (pal == null) return;
        double op = Settings.Ml4wOpacity;
        bool bl = Settings.Ml4wBlur;
        bool tb = Settings.Ml4wTransparentBorder;

        // Top bar
        topBar.Visibility = Settings.Ml4wShowTopBar ? Visibility.Visible : Visibility.Collapsed;
        topBar.Background = Ml4wPalette.MakePanelBackground(pal, op, bl);
        topBar.BorderBrush = Ml4wPalette.MakePanelBorder(pal, op, tb);
        topBar.Effect = Ml4wPalette.MakePanelShadow(pal, bl);

        UpdateChipIcon(barWpBtn, "wallpaper", pal.Accent);
        UpdateChipIcon(barWinCountChip, "window", pal.TextMuted);
        lblWinCount.Foreground = Ml4wPalette.Brush(pal.TextMuted);
        UpdateChipIcon(barLauncherBtn, "grid_apps", pal.Text);
        lblClockTime.Foreground = Ml4wPalette.Brush(pal.Text);
        lblClockDate.Foreground = Ml4wPalette.Brush(pal.TextMuted);
        UpdateChipIcon(barBellBtn, "bell", pal.TextMuted);
        UpdateChipIcon(barCpuChip, "cpu", pal.Accent);
        lblCpuChip.Foreground = Ml4wPalette.Brush(pal.Text);
        UpdateChipIcon(barRamChip, "gauge", pal.Accent);
        lblRamChip.Foreground = Ml4wPalette.Brush(pal.Text);
        lblVolChip.Foreground = Ml4wPalette.Brush(pal.Text);
        lblBattChip.Foreground = Ml4wPalette.Brush(pal.Text);
        barMlBadgeBtn.Child = Ml4wIcons.MakeMl4wLogoBadge(pal, 24, 11);
        UpdateChipIcon(barPowerBtn, "power", pal.Error);
        RefreshWorkspaceVisual();
        if (!Settings.Ml4wBarAutohide || !Settings.Ml4wShowTopBar) SetBarHiddenByAuto(false);

        // Bottom dock
        bottomDock.Visibility = Settings.Ml4wShowDock ? Visibility.Visible : Visibility.Collapsed;
        bottomDock.Background = Ml4wPalette.MakePanelBackground(pal, op, bl);
        bottomDock.BorderBrush = Ml4wPalette.MakePanelBorder(pal, op, tb);
        bottomDock.Effect = Ml4wPalette.MakePanelShadow(pal, bl);
        dockLauncherBtn.Child = Ml4wIcons.MakeIcon("grid_apps", Ml4wPalette.Brush(pal.Accent), 18);
        dockDivider.Background = Ml4wPalette.Brush(pal.Border, 0.35);
        dockContextMenu.Background = Ml4wPalette.MakePanelBackground(pal, Math.Max(0.82, op), bl);
        dockContextMenu.BorderBrush = Ml4wPalette.MakePanelBorder(pal, op, tb);
        dockRevealPill.Background = Ml4wPalette.Brush(pal.Accent, 0.55);
        RefreshBottomDock(true);
        if (!Settings.Ml4wDockAutohide && !(Settings.Ml4wDockSmartHide && dockOccludedByWindow))
            SetDockHiddenByAuto(false);

        // Child panels
        leftSidebar.ApplyVisualStyle(pal, op, bl, tb);
        rightSidebar.ApplyVisualStyle(pal, op, bl, tb);
        launcherModal.ApplyVisualStyle(pal, op, bl, tb);
        calendarPopup.ApplyVisualStyle(pal, op, bl, tb);
        welcomeModal.ApplyVisualStyle(pal, op, bl, tb);
        keybindsModal.ApplyVisualStyle(pal, op, bl, tb);
        powerModal.ApplyVisualStyle(pal, op, bl, tb);
        osdPill.ApplyVisualStyle(pal, op, bl, tb);
        toastHost.ApplyVisualStyle(pal, op, bl, tb);
        rightEdgeHandle.Background = Ml4wPalette.MakePanelBackground(pal, Math.Max(0.75, op), bl);
        rightEdgeHandle.BorderBrush = Ml4wPalette.MakePanelBorder(pal, op, tb);
        rightEdgeGrip.Background = Ml4wPalette.Brush(pal.Accent);
        SyncRightEdgeHandle();
    }

    static void UpdateChipIcon(Border chip, string iconName, Color fg)
    {
        if (chip == null) return;
        var sp = chip.Child as StackPanel;
        if (sp != null && sp.Children.Count > 0)
        {
            var cp = sp.Children[0] as ContentPresenter;
            if (cp != null) cp.Content = Ml4wIcons.MakeIcon(iconName, Ml4wPalette.Brush(fg), 13);
        }
    }

    // ---- IMl4wHostActions ----
    public void SwitchWallpaper(string themeId) { host.SwitchThemeFromSwitcher(themeId, 1); }
    public void ApplyLocalWallpaperFile(string filePath) { host.ApplyLocalWallpaperFileFromShell(filePath); }
    public List<SwitcherThemeItem> GetWallpaperItems() { return host.BuildSwitcherItems(); }
    public string GetActiveThemeId() { return Settings.Theme; }
    public string GetPageDir() { return pageDir; }
    public string GetTransitionStyle() { return host.GetTransitionStyle(); }
    public void SetTransitionStyle(string style) { host.SetTransitionStyleFromUi(style); }
    public string GetDisplayMode() { return Settings.DisplayMode; }
    public void SetDisplayMode(string mode) { host.SetDisplayModeFromUi(mode); }
    public void CycleRandomWallpaper() { host.StepThemeFromShell(1); }
    public void ReloadWallpaper() { host.ReloadFromShell(); }
    public string GetWallpaperFolder() { return Settings.Ml4wWallpaperFolder ?? ""; }
    public void SetWallpaperFolder(string path) { host.SetMl4wWallpaperFolder(path); }

    public Ml4wPalette GetPalette() { return pal; }
    public double GetOpacity() { return Settings.Ml4wOpacity; }
    public void SetOpacity(double v) { host.SetMl4wOpacity(v); }
    public bool GetBlur() { return Settings.Ml4wBlur; }
    public void SetBlur(bool v) { host.SetMl4wBlur(v); }
    public bool GetTransparentBorder() { return Settings.Ml4wTransparentBorder; }
    public void SetTransparentBorder(bool v) { host.SetMl4wTransparentBorder(v); }
    public bool GetUpdateThemeFromWallpaper() { return Settings.Ml4wUpdateThemeFromWallpaper; }
    public void SetUpdateThemeFromWallpaper(bool v)
    {
        host.SetMl4wUpdateThemeFromWallpaper(v);
        if (v) NotifyWallpaperChanged(Settings.Theme, null);
    }
    public bool GetBlueLightFilter() { return Settings.Ml4wBlueLight; }
    public void SetBlueLightFilter(bool v)
    {
        host.SetMl4wBlueLight(v);
        blueLightOverlay.SetEnabled(v && !hiddenForFullscreen);
    }
    public void SetColorScheme(string id) { host.SetMl4wScheme(id); }
    public void CycleColorScheme()
    {
        int idx = Array.IndexOf(Ml4wPalette.SchemeIds, (Settings.Ml4wScheme ?? "ml4w").ToLowerInvariant());
        int next = (idx + 1) % Ml4wPalette.SchemeIds.Length;
        string sid = Ml4wPalette.SchemeIds[next];
        SetColorScheme(sid);
        ShowToast("ML4W Theme", pal.Name, "palette");
    }
    public void ToggleLightDark()
    {
        if (string.Equals(Settings.Ml4wScheme, "dynamic", StringComparison.OrdinalIgnoreCase) || Settings.Ml4wUpdateThemeFromWallpaper)
        {
            lightDynamicMode = !lightDynamicMode;
            pal = Ml4wPalette.BuildDynamic(lastDynamicSeed, lightDynamicMode);
            ApplyVisualStyle();
            return;
        }
        if (string.Equals(Settings.Ml4wScheme, "light", StringComparison.OrdinalIgnoreCase))
            SetColorScheme("ml4w");
        else
            SetColorScheme("light");
    }

    public bool GetShowTopBar() { return Settings.Ml4wShowTopBar; }
    public void SetShowTopBar(bool v)
    {
        host.SetMl4wShowTopBar(v);
        SyncAppBar();
        ApplyVisualStyle();
        if (v && Settings.Ml4wBarAutohide && barAutoHideTimer != null) barAutoHideTimer.Start();
        else if (!v)
        {
            SetBarHiddenByAuto(false);
            ShowToast("Top Status Bar Hidden", "Use the right-edge handle, Dock menu, Tray, or Ctrl+Alt+S", "settings");
        }
    }
    public bool GetBarAutohide() { return Settings.Ml4wBarAutohide; }
    public void SetBarAutohide(bool v)
    {
        host.SetMl4wBarAutohide(v);
        SyncBarAutohide();
    }
    public void SyncBarAutohide()
    {
        SyncAppBar();
        if (!Settings.Ml4wBarAutohide || !Settings.Ml4wShowTopBar) SetBarHiddenByAuto(false);
        else if (barAutoHideTimer != null) barAutoHideTimer.Start();
    }
    public bool GetShowDock() { return Settings.Ml4wShowDock; }
    public void SetShowDock(bool v)
    {
        host.SetMl4wShowDock(v);
        ApplyVisualStyle();
        if (!v)
            ShowToast("Bottom Dock Hidden", "Re-enable in Control Center -> Widgets (Ctrl+Alt+S)", "dock");
    }
    public bool GetDockAutohide() { return Settings.Ml4wDockAutohide; }
    public void SetDockAutohide(bool v)
    {
        host.SetMl4wDockAutohide(v);
        SyncDockMode();
        if (v && dockAutoHideTimer != null) dockAutoHideTimer.Start();
    }
    public bool GetDockSmartHide() { return Settings.Ml4wDockSmartHide; }
    public void SetDockSmartHide(bool v)
    {
        host.SetMl4wDockSmartHide(v);
        SyncDockMode();
    }
    public void SyncDockMode()
    {
        if (!Settings.Ml4wDockSmartHide) dockOccludedByWindow = false;
        if (!Settings.Ml4wDockAutohide && !(Settings.Ml4wDockSmartHide && dockOccludedByWindow))
            SetDockHiddenByAuto(false);
    }

    void ApplyHyprGaps(bool force)
    {
        if (disposed) return;
        if (!Settings.Ml4wHyprGaps || !Settings.Ml4wShell || !IsVisible || hiddenForFullscreen)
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
        hyprGaps.Tick(
            scr, selfPid, scaleX, scaleY,
            Settings.Ml4wHyprGaps, Settings.Ml4wHyprAutoTile,
            Settings.Ml4wHyprOuterGap, Settings.Ml4wHyprInnerGap,
            Settings.Ml4wShowTopBar, Settings.Ml4wBarAutohide,
            Settings.Ml4wShowDock, Settings.Ml4wDockAutohide,
            Settings.CaelestiaHideTaskbar, force);
    }

    public bool GetHyprGaps() { return Settings.Ml4wHyprGaps; }
    public void SetHyprGaps(bool v)
    {
        host.SetMl4wHyprGaps(v);
        SyncHyprGaps(true);
        if (v)
            ShowToast("Hyprland Gaps Mode", "Outer " + Settings.Ml4wHyprOuterGap + "px · Inner " + Settings.Ml4wHyprInnerGap + "px", "window");
        else
            ShowToast("Hyprland Gaps Mode", "Disabled — windows restored", "window");
    }
    public bool GetHyprAutoTile() { return Settings.Ml4wHyprAutoTile; }
    public void SetHyprAutoTile(bool v)
    {
        host.SetMl4wHyprAutoTile(v);
        SyncHyprGaps(true);
    }
    public int GetHyprOuterGap() { return Settings.Ml4wHyprOuterGap; }
    public void SetHyprOuterGap(int px)
    {
        host.SetMl4wHyprOuterGap(px);
        if (Settings.Ml4wHyprGaps) ApplyHyprGaps(true);
    }
    public int GetHyprInnerGap() { return Settings.Ml4wHyprInnerGap; }
    public void SetHyprInnerGap(int px)
    {
        host.SetMl4wHyprInnerGap(px);
        if (Settings.Ml4wHyprGaps) ApplyHyprGaps(true);
    }
    public void RetileHyprWindows()
    {
        if (!Settings.Ml4wHyprGaps)
        {
            SetHyprGaps(true);
            return;
        }
        ApplyHyprGaps(true);
        ShowToast("Hyprland Mode", "Windows retiled", "window");
    }
    public void SyncHyprGaps(bool force)
    {
        if (!Settings.Ml4wHyprGaps)
        {
            hyprGaps.RestoreAll();
            return;
        }
        if (barOverlayTight) ApplyTopBarOverlayFit(false);
        ApplyHyprGaps(force);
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

    public bool GetBarCompact() { return Settings.Ml4wBarCompact; }
    public void SetBarCompact(bool v)
    {
        host.SetMl4wBarCompact(v);
        RefreshBarCompactVisibility();
    }
    public bool IsHideTaskbarEnabled() { return Settings.CaelestiaHideTaskbar; }
    public void ToggleHideTaskbar()
    {
        bool next = !Settings.CaelestiaHideTaskbar;
        host.SetCaelestiaHideTaskbar(next);
        if (Settings.Ml4wHyprGaps) ApplyHyprGaps(true);
        if (next && !lastTaskbarDenied) ShowToast("Windows Taskbar", "Taskbar hidden", "window");
        else if (!next) ShowToast("Windows Taskbar", "Taskbar restored", "window");
    }
    public bool IsWinKeyEnabled() { return Settings.CaelestiaWinKey; }
    public void ToggleWinKey() { host.SetCaelestiaWinKey(!Settings.CaelestiaWinKey); }
    public bool IsAppBarEnabled() { return Settings.Ml4wReserveTopSpace; }
    public void ToggleAppBar() { host.SetMl4wReserveTopSpace(!Settings.Ml4wReserveTopSpace); SyncAppBar(); }
    public bool IsWallpaperPaused() { return host.IsManualPaused(); }
    public void ToggleWallpaperPause() { host.ToggleManualPauseFromShell(); }

    public void OpenSettings() { host.OpenSettingsFromShell(); }
    public void OpenThemeSwitcher() { host.ToggleThemeSwitcher(); }
    public void MediaCommand(string act, double seekSec) { mediaBridge.HandleCommand(act, seekSec); }
    public void ShowToast(string title, string body, string icon) { toastHost.Show(title, body, icon); }
    public void HideShell() { host.SetMl4wShell(false); }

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
        barAutoHideTimer.Stop();
        dockAutoHideTimer.Stop();
        rightEdgeHoverTimer.Stop();
        wsSafetyTimer.Stop();
        blueLightOverlay.Dispose();
        appBar.Dispose();
        taskbarCtrl.Dispose();
        superKeyHook.Dispose();
        mediaBridge.Dispose();
        audio.Dispose();
        try { Close(); } catch { }
    }
}
#endif
