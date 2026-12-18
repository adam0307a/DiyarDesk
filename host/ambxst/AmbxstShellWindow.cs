// Unified Ambxst-style Desktop Shell Window for DiyarDesk (Windows).
// 4-Edge Adaptive Bar (Top/Bottom/Left/Right, Attached/Floating), Integrated or Floating Dock,
// Top Dynamic Notch & 5-Tab Dashboard, Right Desktop Widgets,
// 10 Screenshot Presets + Dynamic Wallpaper, Hyprland Gaps & Blue Light Overlay.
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
using System.Windows.Threading;
using Microsoft.Win32;

sealed class AmbxstShellWindow : Window, IAmbxstHostActions, IDisposable
{
    [DllImport("user32.dll")] static extern int GetWindowLong(IntPtr h, int idx);
    [DllImport("user32.dll")] static extern int SetWindowLong(IntPtr h, int idx, int val);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")] static extern IntPtr SetWindowLongPtr(IntPtr h, int idx, IntPtr val);

    const int GWLP_HWNDPARENT = -8;
    const int GWL_EXSTYLE = -20;
    const int WS_EX_TOOLWINDOW = 0x00000080;
    const int WS_EX_APPWINDOW = 0x00040000;
    const int WS_EX_NOACTIVATE = 0x08000000;

    readonly HostContext host;
    readonly string pageDir;
    readonly uint selfPid;

    readonly WinAudioController audio = new WinAudioController();
    readonly WinBrightnessController brightness = new WinBrightnessController();
    readonly WinForegroundTracker fgTracker = new WinForegroundTracker();
    readonly WinFocusFollowsMouse focusFollowsMouse = new WinFocusFollowsMouse();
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
    readonly DispatcherTimer barAutoHideTimer;
    readonly DispatcherTimer dockAutoHideTimer;
    readonly DispatcherTimer notchAutoHideTimer;

    AmbxstPalette pal;
    System.Drawing.Color lastDynamicSeed = System.Drawing.Color.FromArgb(244, 168, 150);
    IntPtr hwnd = IntPtr.Zero;
    bool disposed;
    bool hiddenForFullscreen;
    bool barHovered;
    bool barHiddenByAuto;
    bool dockHovered;
    bool dockHiddenByAuto;
    bool dockOccludedByWindow;
    bool notchHovered;
    bool notchHiddenByAuto;
    bool notchOccludedByWindow;
    bool dndEnabled;
    bool gameModeEnabled;
    bool settingsOpen;
    bool lastTaskbarDenied;
    IntPtr lastFgHwnd = IntPtr.Zero;
    Guid lastPinnedDesktop = Guid.Empty;
    DateTime lastFastUtc = DateTime.UtcNow;

    // Root & Backdrop layers
    readonly Grid rootGrid = new Grid();
    readonly Grid clickCatcher = new Grid { Background = new SolidColorBrush(Color.FromArgb(1, 0, 0, 0)), Visibility = Visibility.Collapsed };

    // 4-Edge Bar hosts (Attached full-span vs Floating split start/end pills)
    readonly Grid barHostGrid = new Grid();
    readonly Border attachedBar = new Border();
    readonly Border floatingStartPill = new Border();
    readonly Border floatingEndPill = new Border();
    readonly Border barRevealStrip = new Border { Background = new SolidColorBrush(Color.FromArgb(1, 0, 0, 0)), Visibility = Visibility.Collapsed };
    readonly TranslateTransform barShift = new TranslateTransform(0, 0);

    // Live bar controls updated on ticks
    readonly Border[] wsPills = new Border[5];
    readonly TextBlock[] wsLabels = new TextBlock[5];
    int activeWsIndex;
    TextBlock lblBarClock, lblBarCpu, lblBarVol;
    Border barVolChip, barNetChip;
    readonly StackPanel integratedDockStack = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };

    // Floating Bottom Dock
    readonly Border floatingDock = new Border
    {
        Height = 48,
        Padding = new Thickness(8, 0, 8, 0),
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Bottom
    };
    readonly TranslateTransform dockShift = new TranslateTransform(0, 0);
    readonly Border dockRevealStrip = new Border
    {
        Width = 340,
        Height = 10,
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Bottom,
        Background = new SolidColorBrush(Color.FromArgb(1, 0, 0, 0)),
        Visibility = Visibility.Collapsed
    };
    readonly StackPanel floatingDockStack = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
    readonly Border dockContextMenu = new Border
    {
        Padding = new Thickness(6),
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Bottom,
        Visibility = Visibility.Collapsed
    };
    readonly Dictionary<string, ImageSource> appIconCache = new Dictionary<string, ImageSource>(StringComparer.OrdinalIgnoreCase);
    string lastDockSig = "";

    // Top Dynamic Notch, Right Desktop Widgets (dedicated HWND_BOTTOM window), Floating Ambxst Settings
    readonly AmbxstNotchControl notch;
    readonly TranslateTransform notchShift = new TranslateTransform(0, 0);
    readonly Border notchRevealStrip = new Border
    {
        Width = 340,
        Height = 8,
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Top,
        Background = new SolidColorBrush(Color.FromArgb(1, 0, 0, 0)),
        Visibility = Visibility.Collapsed
    };
    readonly AmbxstDesktopWidgetsWindow widgetsWindow;
    readonly AmbxstSettingsPanel settingsPanel;

    public AmbxstShellWindow(HostContext host, string pageDir)
    {
        this.host = host;
        this.pageDir = pageDir;
        this.selfPid = (uint)System.Diagnostics.Process.GetCurrentProcess().Id;
        this.lastDynamicSeed = ResolveWallpaperAccent(Settings.Theme);
        this.pal = AmbxstPalette.ResolvePalette(
            Settings.AmbxstPreset, lastDynamicSeed,
            Settings.AmbxstOled, Settings.AmbxstLight, Settings.AmbxstTint);

        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        Topmost = true;
        ShowInTaskbar = false;
        ResizeMode = ResizeMode.NoResize;
        ShowActivated = false;

        System.Windows.Forms.Integration.ElementHost.EnableModelessKeyboardInterop(this);

        notch = new AmbxstNotchControl(this, audio, brightness, appIndexer);
        notch.NoticeHidden += delegate
        {
            if (ShouldNotchAutoHide() && !notchHovered && !notch.IsExpanded)
                notchAutoHideTimer.Start();
        };
        widgetsWindow = new AmbxstDesktopWidgetsWindow(this);
        settingsPanel = new AmbxstSettingsPanel(this);
        settingsPanel.Visibility = Visibility.Collapsed;

        fastTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(90) };
        fastTimer.Tick += OnFastTick;

        medTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
        medTimer.Tick += OnMedTick;

        telemTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1000) };
        telemTimer.Tick += OnTelemTick;

        barAutoHideTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(950) };
        barAutoHideTimer.Tick += delegate
        {
            barAutoHideTimer.Stop();
            if (Settings.AmbxstBarAutohide && Settings.AmbxstShowBar && !barHovered && !notch.IsExpanded && !settingsOpen)
                SetBarHiddenByAuto(true);
        };

        dockAutoHideTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(950) };
        dockAutoHideTimer.Tick += delegate
        {
            dockAutoHideTimer.Stop();
            if ((Settings.AmbxstDockAutohide || (Settings.AmbxstDockSmartHide && dockOccludedByWindow)) && !dockHovered && dockContextMenu.Visibility != Visibility.Visible)
                SetDockHiddenByAuto(true);
        };

        notchAutoHideTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(850) };
        notchAutoHideTimer.Tick += delegate
        {
            notchAutoHideTimer.Stop();
            if (ShouldNotchAutoHide() && !notchHovered && !notch.IsExpanded && !notch.IsNoticeVisible)
                SetNotchHiddenByAuto(true);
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
                if (!disposed && Settings.AmbxstShell && Settings.CaelestiaWinKey && !hiddenForFullscreen)
                    ToggleNotchTab("launcher");
            });
        });

        appIndexer.EnsureIndexedAsync();
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        base.OnPreviewKeyDown(e);
        if (e.Key == Key.Escape && (notch.IsExpanded || settingsOpen || dockContextMenu.Visibility == Visibility.Visible))
        {
            CloseAllOverlays();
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
            SyncWidgetsWindow();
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
        clickCatcher.MouseLeftButtonDown += delegate { CloseAllOverlays(); };
        rootGrid.Children.Add(clickCatcher);

        barHostGrid.RenderTransform = barShift;
        barHostGrid.Children.Add(attachedBar);
        barHostGrid.Children.Add(floatingStartPill);
        barHostGrid.Children.Add(floatingEndPill);
        rootGrid.Children.Add(barRevealStrip);
        rootGrid.Children.Add(barHostGrid);

        barHostGrid.MouseEnter += delegate
        {
            barHovered = true;
            barAutoHideTimer.Stop();
            SetBarHiddenByAuto(false);
        };
        barHostGrid.MouseLeave += delegate
        {
            barHovered = false;
            if (Settings.AmbxstBarAutohide && Settings.AmbxstShowBar && !notch.IsExpanded && !settingsOpen)
                barAutoHideTimer.Start();
        };
        barRevealStrip.MouseEnter += delegate
        {
            barHovered = true;
            barAutoHideTimer.Stop();
            SetBarHiddenByAuto(false);
        };

        floatingDock.RenderTransform = dockShift;
        floatingDock.Child = floatingDockStack;
        floatingDock.MouseEnter += delegate
        {
            dockHovered = true;
            dockAutoHideTimer.Stop();
            SetDockHiddenByAuto(false);
        };
        floatingDock.MouseLeave += delegate
        {
            dockHovered = false;
            if (Settings.AmbxstDockAutohide || (Settings.AmbxstDockSmartHide && dockOccludedByWindow))
                dockAutoHideTimer.Start();
        };
        dockRevealStrip.MouseEnter += delegate
        {
            dockHovered = true;
            dockAutoHideTimer.Stop();
            SetDockHiddenByAuto(false);
        };
        rootGrid.Children.Add(dockRevealStrip);
        rootGrid.Children.Add(floatingDock);
        rootGrid.Children.Add(dockContextMenu);

        notch.RenderTransform = notchShift;
        notch.MouseEnter += delegate
        {
            notchHovered = true;
            notchAutoHideTimer.Stop();
            SetNotchHiddenByAuto(false);
        };
        notch.MouseLeave += delegate
        {
            notchHovered = false;
            if (ShouldNotchAutoHide() && !notch.IsExpanded && !notch.IsNoticeVisible)
                notchAutoHideTimer.Start();
        };
        notchRevealStrip.MouseEnter += delegate
        {
            notchHovered = false;
            notchAutoHideTimer.Stop();
            SetNotchHiddenByAuto(false);
            if (ShouldNotchAutoHide() && !notch.IsExpanded && !notch.IsNoticeVisible)
                notchAutoHideTimer.Start();
        };
        rootGrid.Children.Add(notchRevealStrip);
        rootGrid.Children.Add(notch);
        rootGrid.Children.Add(settingsPanel);

        Content = rootGrid;
    }

    void RebuildBarLayout()
    {
        string pos = (Settings.AmbxstBarPos ?? "top").Trim().ToLowerInvariant();
        string style = (Settings.AmbxstBarStyle ?? "attached").Trim().ToLowerInvariant();
        bool isVertical = pos == "left" || pos == "right";
        bool isAttached = style == "attached";
        bool dockInBottom = pos == "bottom" && Settings.AmbxstDockIntegrated;
        double r = pal.SurfaceStyle == "win95_bevel" ? 0.0 : pal.CornerRadius;

        var oldDockParent = integratedDockStack.Parent as Panel;
        if (oldDockParent != null) oldDockParent.Children.Remove(integratedDockStack);

        attachedBar.Child = null;
        floatingStartPill.Child = null;
        floatingEndPill.Child = null;

        attachedBar.Visibility = (Settings.AmbxstShowBar && isAttached) ? Visibility.Visible : Visibility.Collapsed;
        floatingStartPill.Visibility = (Settings.AmbxstShowBar && !isAttached) ? Visibility.Visible : Visibility.Collapsed;
        floatingEndPill.Visibility = (Settings.AmbxstShowBar && !isAttached) ? Visibility.Visible : Visibility.Collapsed;

        // Clear any stale margins/alignments
        barHostGrid.HorizontalAlignment = isVertical ? (pos == "left" ? HorizontalAlignment.Left : HorizontalAlignment.Right) : HorizontalAlignment.Stretch;
        barHostGrid.VerticalAlignment = isVertical ? VerticalAlignment.Stretch : (pos == "top" ? VerticalAlignment.Top : VerticalAlignment.Bottom);

        UIElement startGroup = BuildStartGroup(isVertical);
        UIElement endGroup = BuildEndGroup(isVertical);

        if (isAttached)
        {
            attachedBar.CornerRadius = new CornerRadius(0);
            attachedBar.Background = AmbxstPalette.MakeSurfaceBrush(pal, Settings.AmbxstOpacity);
            AmbxstPalette.ApplySurfaceBorder(attachedBar, pal, Settings.AmbxstOpacity, false);
            attachedBar.Effect = null;

            if (isVertical)
            {
                attachedBar.Width = 42;
                attachedBar.Height = double.NaN;
                attachedBar.Padding = new Thickness(0, 8, 0, 8);
                attachedBar.HorizontalAlignment = pos == "left" ? HorizontalAlignment.Left : HorizontalAlignment.Right;
                attachedBar.VerticalAlignment = VerticalAlignment.Stretch;
                attachedBar.BorderThickness = pos == "left" ? new Thickness(0, 0, pal.BorderWidth, 0) : new Thickness(pal.BorderWidth, 0, 0, 0);

                var vg = new Grid();
                vg.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                vg.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
                vg.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                Grid.SetRow(startGroup, 0);
                Grid.SetRow(endGroup, 2);
                vg.Children.Add(startGroup);
                vg.Children.Add(endGroup);
                attachedBar.Child = vg;
            }
            else
            {
                attachedBar.Height = 36;
                attachedBar.Width = double.NaN;
                attachedBar.Padding = new Thickness(10, 0, 10, 0);
                attachedBar.HorizontalAlignment = HorizontalAlignment.Stretch;
                attachedBar.VerticalAlignment = pos == "top" ? VerticalAlignment.Top : VerticalAlignment.Bottom;
                attachedBar.BorderThickness = pos == "top" ? new Thickness(0, 0, 0, pal.BorderWidth) : new Thickness(0, pal.BorderWidth, 0, 0);

                var hg = new Grid();
                hg.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                hg.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                hg.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                Grid.SetColumn(startGroup, 0);
                Grid.SetColumn(endGroup, 2);
                hg.Children.Add(startGroup);
                if (dockInBottom)
                {
                    integratedDockStack.HorizontalAlignment = HorizontalAlignment.Center;
                    Grid.SetColumn(integratedDockStack, 1);
                    hg.Children.Add(integratedDockStack);
                }
                hg.Children.Add(endGroup);
                attachedBar.Child = hg;
            }
        }
        else
        {
            // Floating split pills
            double pillR = pal.SurfaceStyle == "win95_bevel" ? 0.0 : Math.Min(14.0, r);
            floatingStartPill.CornerRadius = new CornerRadius(pillR);
            floatingEndPill.CornerRadius = new CornerRadius(pillR);
            floatingStartPill.Background = AmbxstPalette.MakeSurfaceBrush(pal, Settings.AmbxstOpacity);
            floatingEndPill.Background = AmbxstPalette.MakeSurfaceBrush(pal, Settings.AmbxstOpacity);
            AmbxstPalette.ApplySurfaceBorder(floatingStartPill, pal, Settings.AmbxstOpacity, false);
            AmbxstPalette.ApplySurfaceBorder(floatingEndPill, pal, Settings.AmbxstOpacity, false);
            floatingStartPill.Effect = AmbxstPalette.MakeShadow(pal);
            floatingEndPill.Effect = AmbxstPalette.MakeShadow(pal);

            if (isVertical)
            {
                double xSide = 8.0;
                floatingStartPill.Width = 40;
                floatingEndPill.Width = 40;
                floatingStartPill.Height = double.NaN;
                floatingEndPill.Height = double.NaN;
                floatingStartPill.Padding = new Thickness(0, 8, 0, 8);
                floatingEndPill.Padding = new Thickness(0, 8, 0, 8);
                floatingStartPill.HorizontalAlignment = pos == "left" ? HorizontalAlignment.Left : HorizontalAlignment.Right;
                floatingEndPill.HorizontalAlignment = pos == "left" ? HorizontalAlignment.Left : HorizontalAlignment.Right;
                floatingStartPill.VerticalAlignment = VerticalAlignment.Top;
                floatingEndPill.VerticalAlignment = VerticalAlignment.Bottom;
                floatingStartPill.Margin = new Thickness(pos == "left" ? xSide : 0, 10, pos == "right" ? xSide : 0, 0);
                floatingEndPill.Margin = new Thickness(pos == "left" ? xSide : 0, 0, pos == "right" ? xSide : 0, 10);
            }
            else
            {
                double yEdge = 8.0;
                floatingStartPill.Height = 34;
                floatingEndPill.Height = 34;
                floatingStartPill.Width = double.NaN;
                floatingEndPill.Width = double.NaN;
                floatingStartPill.Padding = new Thickness(8, 0, 8, 0);
                floatingEndPill.Padding = new Thickness(8, 0, 8, 0);
                floatingStartPill.HorizontalAlignment = HorizontalAlignment.Left;
                floatingEndPill.HorizontalAlignment = HorizontalAlignment.Right;
                floatingStartPill.VerticalAlignment = pos == "top" ? VerticalAlignment.Top : VerticalAlignment.Bottom;
                floatingEndPill.VerticalAlignment = pos == "top" ? VerticalAlignment.Top : VerticalAlignment.Bottom;
                floatingStartPill.Margin = new Thickness(10, pos == "top" ? yEdge : 0, 0, pos == "bottom" ? yEdge : 0);
                floatingEndPill.Margin = new Thickness(0, pos == "top" ? yEdge : 0, 10, pos == "bottom" ? yEdge : 0);
            }

            floatingStartPill.Child = startGroup;
            floatingEndPill.Child = endGroup;
        }

        // Reveal strip along active edge
        barRevealStrip.HorizontalAlignment = isVertical ? (pos == "left" ? HorizontalAlignment.Left : HorizontalAlignment.Right) : HorizontalAlignment.Stretch;
        barRevealStrip.VerticalAlignment = isVertical ? VerticalAlignment.Stretch : (pos == "top" ? VerticalAlignment.Top : VerticalAlignment.Bottom);
        barRevealStrip.Width = isVertical ? 8 : double.NaN;
        barRevealStrip.Height = isVertical ? double.NaN : 8;

        RefreshWorkspaceVisual();
    }

    UIElement BuildStartGroup(bool vertical)
    {
        var sp = new StackPanel
        {
            Orientation = vertical ? Orientation.Vertical : Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center
        };

        var mascotBtn = AmbxstUi.MakeIconBtn("ambxst", 26, 15, pal, delegate { ToggleNotchTab("home"); });
        mascotBtn.ToolTip = "Ambxst Dashboard (Ctrl+Alt+N)";
        mascotBtn.Margin = vertical ? new Thickness(0, 0, 0, 6) : new Thickness(0, 0, 6, 0);
        sp.Children.Add(mascotBtn);

        var launchBtn = AmbxstUi.MakeIconBtn("apps", 24, 13, pal, delegate { ToggleNotchTab("launcher"); });
        launchBtn.ToolTip = "App Launcher (Ctrl+Alt+Space)";
        launchBtn.Margin = vertical ? new Thickness(0, 0, 0, 6) : new Thickness(0, 0, 6, 0);
        sp.Children.Add(launchBtn);

        var wsStack = new StackPanel
        {
            Orientation = vertical ? Orientation.Vertical : Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = vertical ? new Thickness(0, 2, 0, 6) : new Thickness(2, 0, 6, 0)
        };
        for (int i = 0; i < 5; i++)
        {
            int idx = i;
            var lbl = AmbxstUi.MakeText((i + 1).ToString(CultureInfo.InvariantCulture), 9.5, AmbxstPalette.Brush(pal.TextMuted), FontWeights.Bold);
            lbl.HorizontalAlignment = HorizontalAlignment.Center;
            lbl.VerticalAlignment = VerticalAlignment.Center;
            var pill = new Border
            {
                Width = 18,
                Height = 18,
                Margin = vertical ? new Thickness(0, 2, 0, 2) : new Thickness(2, 0, 2, 0),
                Cursor = Cursors.Hand,
                Child = lbl
            };
            pill.MouseLeftButtonDown += delegate(object s, MouseButtonEventArgs e)
            {
                e.Handled = true;
                SwitchWorkspace(idx);
            };
            wsLabels[i] = lbl;
            wsPills[i] = pill;
            wsStack.Children.Add(pill);
        }
        sp.Children.Add(wsStack);

        var themeBtn = AmbxstUi.MakeIconBtn("palette", 24, 13, pal, delegate { ToggleNotchTab("themes"); });
        themeBtn.ToolTip = "Presets & Wallpapers";
        themeBtn.Margin = vertical ? new Thickness(0, 0, 0, 6) : new Thickness(0, 0, 4, 0);
        sp.Children.Add(themeBtn);

        var widBtn = AmbxstUi.MakeIconBtn("widgets", 24, 13, pal, delegate { SetShowWidgets(!Settings.AmbxstShowWidgets); });
        widBtn.ToolTip = "Toggle Desktop Widgets";
        sp.Children.Add(widBtn);

        return sp;
    }

    UIElement BuildEndGroup(bool vertical)
    {
        var sp = new StackPanel
        {
            Orientation = vertical ? Orientation.Vertical : Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center
        };

        barNetChip = AmbxstUi.MakeIconBtn("wifi", 24, 13, pal, delegate { WinPowerActions.OpenWifiSettings(); });
        barNetChip.ToolTip = "Network Settings";
        barNetChip.Margin = vertical ? new Thickness(0, 0, 0, 5) : new Thickness(0, 0, 4, 0);
        sp.Children.Add(barNetChip);

        lblBarVol = AmbxstUi.MakeText("50%", 10.5, AmbxstPalette.Brush(pal.Text), FontWeights.SemiBold);
        if (vertical)
        {
            barVolChip = AmbxstUi.MakeIconBtn("volume", 24, 13, pal, ToggleMuteSpeaker);
        }
        else
        {
            var vRow = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            vRow.Children.Add(AmbxstIcons.MakeIcon("volume", AmbxstPalette.Brush(pal.Text), 13));
            lblBarVol.Margin = new Thickness(4, 0, 0, 0);
            lblBarVol.VerticalAlignment = VerticalAlignment.Center;
            vRow.Children.Add(lblBarVol);
            barVolChip = new Border
            {
                Height = 24,
                Padding = new Thickness(7, 0, 7, 0),
                CornerRadius = new CornerRadius(pal.SurfaceStyle == "win95_bevel" ? 0 : 7),
                Background = AmbxstPalette.Brush(pal.BgControl, 0.85),
                Cursor = Cursors.Hand,
                Child = vRow
            };
            AmbxstPalette.ApplySurfaceBorder(barVolChip, pal, Settings.AmbxstOpacity, false);
            barVolChip.MouseLeftButtonDown += delegate(object s, MouseButtonEventArgs e) { e.Handled = true; ToggleMuteSpeaker(); };
        }
        barVolChip.MouseWheel += delegate(object s, MouseWheelEventArgs e)
        {
            e.Handled = true;
            float v; bool m;
            if (audio.GetSpeaker(out v, out m))
                audio.SetSpeakerVolume(Math.Max(0f, Math.Min(1f, v + (e.Delta > 0 ? 0.04f : -0.04f))));
        };
        barVolChip.ToolTip = "Volume (click to mute, scroll to adjust)";
        barVolChip.Margin = vertical ? new Thickness(0, 0, 0, 5) : new Thickness(0, 0, 4, 0);
        sp.Children.Add(barVolChip);

        if (!vertical)
        {
            lblBarCpu = AmbxstUi.MakeText("0%", 10.5, AmbxstPalette.Brush(pal.Text), FontWeights.SemiBold);
            var cRow = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            cRow.Children.Add(AmbxstIcons.MakeIcon("cpu", AmbxstPalette.Brush(pal.Text), 13));
            lblBarCpu.Margin = new Thickness(4, 0, 0, 0);
            lblBarCpu.VerticalAlignment = VerticalAlignment.Center;
            cRow.Children.Add(lblBarCpu);
            var cpuChip = new Border
            {
                Height = 24,
                Padding = new Thickness(7, 0, 7, 0),
                Margin = new Thickness(0, 0, 4, 0),
                CornerRadius = new CornerRadius(pal.SurfaceStyle == "win95_bevel" ? 0 : 7),
                Background = AmbxstPalette.Brush(pal.BgControl, 0.85),
                Cursor = Cursors.Hand,
                Child = cRow,
                ToolTip = "System Monitor"
            };
            AmbxstPalette.ApplySurfaceBorder(cpuChip, pal, Settings.AmbxstOpacity, false);
            cpuChip.MouseLeftButtonDown += delegate(object s, MouseButtonEventArgs e) { e.Handled = true; ToggleNotchTab("system"); };
            sp.Children.Add(cpuChip);
        }
        else
        {
            lblBarCpu = null;
        }

        var gearBtn = AmbxstUi.MakeIconBtn("settings", 24, 13, pal, delegate { ToggleAmbxstSettings(); });
        gearBtn.ToolTip = "Ambxst Settings";
        gearBtn.Margin = vertical ? new Thickness(0, 0, 0, 6) : new Thickness(0, 0, 4, 0);
        sp.Children.Add(gearBtn);

        lblBarClock = AmbxstUi.MakeText(FormatBarClock(vertical), 11, AmbxstPalette.Brush(pal.Text), FontWeights.Bold);
        lblBarClock.TextAlignment = TextAlignment.Center;
        lblBarClock.HorizontalAlignment = HorizontalAlignment.Center;
        lblBarClock.VerticalAlignment = VerticalAlignment.Center;
        var clkBtn = new Border
        {
            Padding = vertical ? new Thickness(4, 4, 4, 4) : new Thickness(8, 2, 8, 2),
            Margin = vertical ? new Thickness(0, 0, 0, 6) : new Thickness(0, 0, 4, 0),
            CornerRadius = new CornerRadius(pal.SurfaceStyle == "win95_bevel" ? 0 : 7),
            Background = AmbxstPalette.Brush(pal.BgControl, 0.85),
            Cursor = Cursors.Hand,
            Child = lblBarClock,
            ToolTip = "Open Calendar & Home"
        };
        AmbxstPalette.ApplySurfaceBorder(clkBtn, pal, Settings.AmbxstOpacity, false);
        clkBtn.MouseLeftButtonDown += delegate(object s, MouseButtonEventArgs e) { e.Handled = true; ToggleNotchTab("home"); };
        sp.Children.Add(clkBtn);

        var pwrBtn = AmbxstUi.MakeIconBtn("power", 24, 13, pal, delegate { ToggleNotchTab("power"); });
        pwrBtn.ToolTip = "Power & Tools";
        sp.Children.Add(pwrBtn);

        return sp;
    }

    void ToggleMuteSpeaker()
    {
        float v; bool m;
        if (audio.GetSpeaker(out v, out m))
            audio.SetSpeakerMuted(!m);
    }

    string FormatBarClock(bool vertical)
    {
        DateTime now = DateTime.Now;
        if (vertical)
            return now.ToString(Settings.AmbxstUse12h ? "hh\nmm" : "HH\nmm", CultureInfo.InvariantCulture);
        return now.ToString(Settings.AmbxstUse12h ? "hh:mm tt" : "HH:mm", CultureInfo.InvariantCulture);
    }

    void RefreshWorkspaceVisual()
    {
        bool sq = pal.SurfaceStyle == "win95_bevel";
        for (int i = 0; i < 5; i++)
        {
            if (wsPills[i] == null || wsLabels[i] == null) continue;
            bool act = i == activeWsIndex;
            wsPills[i].CornerRadius = new CornerRadius(sq ? 0 : 9);
            wsPills[i].Background = act ? AmbxstPalette.Brush(pal.Accent) : AmbxstPalette.Brush(pal.BgControl, 0.60);
            wsLabels[i].Foreground = AmbxstPalette.Brush(act ? pal.OnAccent : pal.TextMuted);
        }
    }

    void SetBarHiddenByAuto(bool hide)
    {
        barHiddenByAuto = hide;
        barRevealStrip.Visibility = (Settings.AmbxstShowBar && Settings.AmbxstBarAutohide && hide) ? Visibility.Visible : Visibility.Collapsed;

        string pos = (Settings.AmbxstBarPos ?? "top").Trim().ToLowerInvariant();
        double dx = pos == "left" ? (hide ? -56.0 : 0.0) : (pos == "right" ? (hide ? 56.0 : 0.0) : 0.0);
        double dy = pos == "top" ? (hide ? -56.0 : 0.0) : (pos == "bottom" ? (hide ? 56.0 : 0.0) : 0.0);

        barShift.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(dx, TimeSpan.FromMilliseconds(180)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
        barShift.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(dy, TimeSpan.FromMilliseconds(180)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
    }

    void SetDockHiddenByAuto(bool hide)
    {
        dockHiddenByAuto = hide;
        bool useFloatingDock = IsFloatingDockVisible();
        bool canReveal = useFloatingDock && (Settings.AmbxstDockAutohide || Settings.AmbxstDockSmartHide);
        dockRevealStrip.Visibility = (canReveal && hide) ? Visibility.Visible : Visibility.Collapsed;
        floatingDock.IsHitTestVisible = !hide;
        dockShift.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(hide ? 72.0 : 0.0, TimeSpan.FromMilliseconds(180)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
        floatingDock.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(hide ? 0.0 : 1.0, TimeSpan.FromMilliseconds(160)));
    }

    bool ShouldNotchAutoHide()
    {
        return Settings.AmbxstShowNotch && (Settings.AmbxstNotchAutohide || notchOccludedByWindow);
    }

    void SetNotchHiddenByAuto(bool hide)
    {
        if (hide && (notch.IsExpanded || notch.IsNoticeVisible)) hide = false;
        notchHiddenByAuto = hide;
        notchRevealStrip.Visibility = (Settings.AmbxstShowNotch && hide) ? Visibility.Visible : Visibility.Collapsed;
        notch.IsHitTestVisible = !hide;
        notchShift.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(hide ? -56.0 : 0.0, TimeSpan.FromMilliseconds(180)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
        notch.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(hide ? 0.0 : 1.0, TimeSpan.FromMilliseconds(160)));
    }

    void SyncWidgetsWindow()
    {
        if (disposed || widgetsWindow == null) return;
        string pos = (Settings.AmbxstBarPos ?? "top").Trim().ToLowerInvariant();
        double widTop = (Settings.AmbxstShowBar && pos == "top") ? 50.0 : 14.0;
        double widRight = (Settings.AmbxstShowBar && pos == "right") ? 54.0 : 14.0;
        widgetsWindow.SyncPosition(widRight, widTop);
        bool show = Settings.AmbxstShell && Settings.AmbxstShowWidgets && IsVisible && !hiddenForFullscreen;
        widgetsWindow.SetVisible(show);
    }

    bool IsFloatingDockVisible()
    {
        if (!Settings.AmbxstShowDock) return false;
        string pos = (Settings.AmbxstBarPos ?? "top").Trim().ToLowerInvariant();
        if (pos == "bottom" && Settings.AmbxstDockIntegrated && Settings.AmbxstShowBar) return false;
        return true;
    }

    public void ApplyVisualStyle()
    {
        if (disposed) return;
        pal = AmbxstPalette.ResolvePalette(
            Settings.AmbxstPreset, lastDynamicSeed,
            Settings.AmbxstOled, Settings.AmbxstLight, Settings.AmbxstTint);

        string pos = (Settings.AmbxstBarPos ?? "top").Trim().ToLowerInvariant();
        string style = (Settings.AmbxstBarStyle ?? "attached").Trim().ToLowerInvariant();
        double r = pal.SurfaceStyle == "win95_bevel" ? 0.0 : pal.CornerRadius;

        RebuildBarLayout();

        // Top Notch placement
        notch.Visibility = Settings.AmbxstShowNotch ? Visibility.Visible : Visibility.Collapsed;
        double notchTop = (Settings.AmbxstShowBar && pos == "top" && style == "attached") ? 0.0 : (pos == "top" && style == "floating" && Settings.AmbxstShowBar ? 8.0 : 4.0);
        notch.Margin = new Thickness(0, notchTop, 0, 0);
        notch.ApplyVisualStyle(pal, Settings.AmbxstOpacity);
        if (!Settings.AmbxstShowNotch || notch.IsExpanded) SetNotchHiddenByAuto(false);
        else if (Settings.AmbxstNotchAutohide && !notchHovered && !notchHiddenByAuto && !notch.IsNoticeVisible) notchAutoHideTimer.Start();

        // Right Desktop Widgets (dedicated desktop-layer HWND_BOTTOM window)
        widgetsWindow.ApplyVisualStyle(pal, Settings.AmbxstOpacity);
        SyncWidgetsWindow();

        // Floating Dock styling & placement
        bool floatDockVis = IsFloatingDockVisible();
        floatingDock.Visibility = floatDockVis ? Visibility.Visible : Visibility.Collapsed;
        floatingDock.CornerRadius = new CornerRadius(pal.SurfaceStyle == "win95_bevel" ? 0.0 : Math.Min(16.0, r));
        floatingDock.Background = AmbxstPalette.MakeSurfaceBrush(pal, Settings.AmbxstOpacity);
        floatingDock.Effect = AmbxstPalette.MakeShadow(pal);
        AmbxstPalette.ApplySurfaceBorder(floatingDock, pal, Settings.AmbxstOpacity, false);

        dockContextMenu.CornerRadius = new CornerRadius(pal.SurfaceStyle == "win95_bevel" ? 0.0 : Math.Min(12.0, r));
        dockContextMenu.Background = AmbxstPalette.MakeSurfaceBrush(pal, Math.Min(1.0, Settings.AmbxstOpacity + 0.04));
        dockContextMenu.Effect = AmbxstPalette.MakeShadow(pal);
        AmbxstPalette.ApplySurfaceBorder(dockContextMenu, pal, Settings.AmbxstOpacity, false);

        // Floating Ambxst Settings window
        double setRight = (Settings.AmbxstShowBar && pos == "right") ? 56.0 : 16.0;
        double setBot = (Settings.AmbxstShowBar && pos == "bottom") ? 52.0 : 20.0;
        settingsPanel.Margin = new Thickness(0, 0, setRight, setBot);
        settingsPanel.ApplyVisualStyle(pal, Settings.AmbxstOpacity);

        SyncTaskbarHidden();
        SyncAppBar();
        RefreshDock(true);
    }

    // ---- Dock Rendering (Floating or Integrated Bottom Bar) ----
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
                list.Add(new PinnedAppEntry { Name = Path.GetFileNameWithoutExtension(line), Path = line });
        }
        return list;
    }

    void RefreshDock(bool forceRebuild)
    {
        if (!Settings.AmbxstShowDock) return;
        string pos = (Settings.AmbxstBarPos ?? "top").Trim().ToLowerInvariant();
        bool integrated = pos == "bottom" && Settings.AmbxstDockIntegrated && Settings.AmbxstShowBar;
        StackPanel target = integrated ? integratedDockStack : floatingDockStack;

        List<ForegroundAppInfo> wins = fgTracker.EnumOpenWindows(selfPid, 10);
        List<PinnedAppEntry> pinned = ParsePinnedApps();

        var sig = new System.Text.StringBuilder();
        sig.Append(integrated ? "I:" : "F:");
        for (int i = 0; i < pinned.Count; i++) sig.Append("P:").Append(pinned[i].Path).Append(';');
        for (int i = 0; i < wins.Count; i++)
            sig.Append(wins[i].Hwnd.ToInt64()).Append(':').Append(wins[i].IsActive ? '1' : '0').Append(':').Append(wins[i].IsMinimized ? 'm' : 'n').Append(';');
        string curSig = sig.ToString();
        if (!forceRebuild && string.Equals(curSig, lastDockSig, StringComparison.Ordinal)) return;
        lastDockSig = curSig;

        integratedDockStack.Children.Clear();
        floatingDockStack.Children.Clear();

        var matchedHwnds = new HashSet<IntPtr>();
        int itemSize = integrated ? 28 : 36;
        int iconSize = integrated ? 18 : 22;

        for (int i = 0; i < pinned.Count; i++)
        {
            PinnedAppEntry p = pinned[i];
            string pProc = Path.GetFileNameWithoutExtension(p.Path);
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
            target.Children.Add(MakeDockItem(p.Name, p.Path, matchWin, true, itemSize, iconSize));
        }

        for (int w = 0; w < wins.Count; w++)
        {
            if (matchedHwnds.Contains(wins[w].Hwnd)) continue;
            target.Children.Add(MakeDockItem(wins[w].Title, wins[w].ExePath, wins[w], false, itemSize, iconSize));
        }
    }

    Border MakeDockItem(string title, string launchPath, ForegroundAppInfo win, bool isPinned, int boxSize, int iconSize)
    {
        bool isRunning = win != null;
        bool isActive = win != null && win.IsActive;

        var inner = new Grid { Width = boxSize, Height = boxSize };
        ImageSource ico = ResolveAppIcon(win, launchPath);
        UIElement iconEl;
        if (ico != null)
        {
            iconEl = new Image { Source = ico, Width = iconSize, Height = iconSize, Stretch = Stretch.Uniform };
        }
        else
        {
            string ch = string.IsNullOrEmpty(title) ? "A" : title.Substring(0, 1).ToUpperInvariant();
            var t = AmbxstUi.MakeText(ch, 11, AmbxstPalette.Brush(pal.Accent), FontWeights.Bold);
            t.HorizontalAlignment = HorizontalAlignment.Center;
            t.VerticalAlignment = VerticalAlignment.Center;
            iconEl = t;
        }
        var icoHost = new Border
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 0, 2),
            Child = iconEl
        };
        inner.Children.Add(icoHost);

        if (isRunning)
        {
            var dot = new Border
            {
                Width = isActive ? 11 : 4,
                Height = 3,
                CornerRadius = new CornerRadius(1.5),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Bottom,
                Margin = new Thickness(0, 0, 0, 1),
                Background = AmbxstPalette.Brush(isActive ? pal.Accent : pal.TextMuted)
            };
            inner.Children.Add(dot);
        }

        var btn = new Border
        {
            Width = boxSize + 2,
            Height = boxSize + 2,
            CornerRadius = new CornerRadius(pal.SurfaceStyle == "win95_bevel" ? 0 : 8),
            Margin = new Thickness(2, 0, 2, 0),
            Cursor = Cursors.Hand,
            Background = isActive ? AmbxstPalette.Brush(pal.Accent, 0.18) : Brushes.Transparent,
            BorderBrush = isActive ? AmbxstPalette.Brush(pal.Accent, 0.55) : Brushes.Transparent,
            BorderThickness = new Thickness(1),
            ToolTip = title,
            Child = inner
        };
        btn.MouseEnter += delegate { if (!isActive) btn.Background = AmbxstPalette.Brush(pal.BgHover, 0.78); };
        btn.MouseLeave += delegate { if (!isActive) btn.Background = Brushes.Transparent; };
        btn.MouseLeftButtonDown += delegate(object s, MouseButtonEventArgs e)
        {
            e.Handled = true;
            HideDockContext();
            if (win != null)
            {
                bool denied;
                WinForegroundTracker.ActivateOrToggleWindow(win.Hwnd, out denied);
                if (denied)
                    PostNotchNotice("Elevated Window", "Requires elevated rights to switch");
                EnsureTopmost();
                RefreshDock(true);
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
            stack.Children.Add(MakeContextRow("Close Window", delegate
            {
                HideDockContext();
                bool d;
                WinForegroundTracker.CloseWindow(win.Hwnd, out d);
            }));
        }
        stack.Children.Add(MakeContextRow("Ambxst Settings", delegate
        {
            HideDockContext();
            ToggleAmbxstSettings();
        }));
        dockContextMenu.Child = stack;
        dockContextMenu.Visibility = Visibility.Visible;
        SyncInputMask();
    }

    Border MakeContextRow(string label, Action onClick)
    {
        var txt = AmbxstUi.MakeText(label, 11.5, AmbxstPalette.Brush(pal.Text), FontWeights.Medium);
        var bd = new Border
        {
            CornerRadius = new CornerRadius(pal.SurfaceStyle == "win95_bevel" ? 0 : 6),
            Padding = new Thickness(10, 6, 10, 6),
            Cursor = Cursors.Hand,
            Child = txt
        };
        bd.MouseEnter += delegate { bd.Background = AmbxstPalette.Brush(pal.BgHover, 0.85); };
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

    void TogglePinApp(string launchPath, string displayName)
    {
        if (string.IsNullOrEmpty(launchPath)) return;
        List<PinnedAppEntry> list = ParsePinnedApps();
        int found = -1;
        for (int i = 0; i < list.Count; i++)
        {
            if (string.Equals(list[i].Path, launchPath, StringComparison.OrdinalIgnoreCase)
                || string.Equals(Path.GetFileNameWithoutExtension(list[i].Path), Path.GetFileNameWithoutExtension(launchPath), StringComparison.OrdinalIgnoreCase))
            {
                found = i;
                break;
            }
        }
        if (found >= 0) list.RemoveAt(found);
        else list.Add(new PinnedAppEntry { Name = string.IsNullOrEmpty(displayName) ? Path.GetFileNameWithoutExtension(launchPath) : displayName, Path = launchPath });

        var sb = new System.Text.StringBuilder();
        for (int i = 0; i < list.Count; i++)
        {
            if (i > 0) sb.Append(';');
            sb.Append(list[i].Name).Append('|').Append(list[i].Path);
        }
        host.SetMl4wPinnedApps(sb.ToString());
        lastDockSig = "";
        RefreshDock(true);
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
                    string sys32 = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), path);
                    string winDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), path);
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

    // ---- Shell Lifecycle, Input Mask, Taskbar, AppBar, Timers ----
    void SyncInputMask()
    {
        bool anyOpen = notch.IsExpanded || settingsOpen || dockContextMenu.Visibility == Visibility.Visible;
        clickCatcher.Visibility = anyOpen ? Visibility.Visible : Visibility.Collapsed;
        bool needsTextFocus = notch.IsExpanded && (notch.ActiveTab == "launcher" || notch.ActiveTab == "themes");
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
        SyncWidgetsWindow();
        EnsurePinnedToCurrentDesktop();
        if (Settings.AmbxstBarAutohide && Settings.AmbxstShowBar && barAutoHideTimer != null) barAutoHideTimer.Start();
        if (Settings.AmbxstDockAutohide && IsFloatingDockVisible() && dockAutoHideTimer != null) dockAutoHideTimer.Start();
        if (Settings.AmbxstNotchAutohide && Settings.AmbxstShowNotch && notchAutoHideTimer != null) notchAutoHideTimer.Start();
    }

    public void HideShellInternal()
    {
        if (disposed) return;
        hyprGaps.RestoreAll();
        CloseAllOverlays();
        appBar.Remove();
        taskbarCtrl.Restore();
        superKeyHook.Stop();
        blueLightOverlay.SetEnabled(false);
        widgetsWindow.SetVisible(false);
        if (IsVisible) Hide();
    }

    public void SyncTaskbarHidden()
    {
        if (disposed) return;
        bool wantHide = Settings.AmbxstShell && Settings.CaelestiaHideTaskbar && IsVisible && !hiddenForFullscreen;
        string pos = (Settings.AmbxstBarPos ?? "top").Trim().ToLowerInvariant();
        bool hasBotBar = Settings.AmbxstShowBar && pos == "bottom";
        double dockBot = wantHide ? (hasBotBar ? 44.0 : 10.0) : (hasBotBar ? 46.0 : 54.0);
        floatingDock.Margin = new Thickness(0, 0, 0, dockBot);
        dockRevealStrip.Margin = new Thickness(0, 0, 0, wantHide ? 0 : 44);
        dockContextMenu.Margin = new Thickness(0, 0, 0, dockBot + 56.0);

        if (wantHide)
        {
            bool denied;
            taskbarCtrl.SetHidden(true, out denied);
            lastTaskbarDenied = denied;
        }
        else
        {
            lastTaskbarDenied = false;
            taskbarCtrl.Restore();
        }
    }

    public void SyncSuperKeyHook()
    {
        if (!disposed && Settings.AmbxstShell && Settings.CaelestiaWinKey && IsVisible && !hiddenForFullscreen)
        {
            superKeyHook.SetPaused(false);
            superKeyHook.Start();
        }
        else
        {
            superKeyHook.Stop();
        }
    }

    public void SyncAppBar()
    {
        if (disposed) return;
        if (Settings.AmbxstReserveSpace && Settings.AmbxstShowBar && !Settings.AmbxstBarAutohide && IsVisible && !hiddenForFullscreen)
        {
            var scr = System.Windows.Forms.Screen.PrimaryScreen;
            double sx = 1.0, sy = 1.0;
            var src = PresentationSource.FromVisual(this);
            if (src != null && src.CompositionTarget != null)
            {
                sx = src.CompositionTarget.TransformToDevice.M11;
                sy = src.CompositionTarget.TransformToDevice.M22;
            }
            string pos = (Settings.AmbxstBarPos ?? "top").Trim().ToLowerInvariant();
            double margin = string.Equals(Settings.AmbxstBarStyle, "floating", StringComparison.OrdinalIgnoreCase) ? 10.0 : 2.0;
            if (pos == "left") appBar.SetReservedLeftWidth(scr, (int)Math.Round((42.0 + margin) * sx));
            else if (pos == "right") appBar.SetReservedRightWidth(scr, (int)Math.Round((42.0 + margin) * sx));
            else if (pos == "bottom") appBar.SetReservedBottomHeight(scr, (int)Math.Round((36.0 + margin) * sy));
            else appBar.SetReservedTopHeight(scr, (int)Math.Round((36.0 + margin) * sy));
        }
        else
        {
            appBar.Remove();
        }
    }

    public void ToggleNotchTab(string tab)
    {
        if (disposed) return;
        string t = string.IsNullOrEmpty(tab) ? "home" : tab.Trim().ToLowerInvariant();
        if (notch.IsExpanded && string.Equals(notch.ActiveTab, t, StringComparison.OrdinalIgnoreCase))
        {
            notch.SetExpanded(false, t);
            if (ShouldNotchAutoHide() && !notchHovered && !notch.IsNoticeVisible) notchAutoHideTimer.Start();
        }
        else
        {
            settingsOpen = false;
            settingsPanel.Visibility = Visibility.Collapsed;
            notchAutoHideTimer.Stop();
            SetNotchHiddenByAuto(false);
            notch.SetExpanded(true, t);
        }
        SyncInputMask();
    }

    public void CloseNotch()
    {
        notch.SetExpanded(false, notch.ActiveTab);
        if (ShouldNotchAutoHide() && !notchHovered && !notch.IsNoticeVisible) notchAutoHideTimer.Start();
        SyncInputMask();
    }

    public void ToggleAmbxstSettings()
    {
        if (disposed) return;
        settingsOpen = !settingsOpen;
        if (settingsOpen)
        {
            notch.SetExpanded(false, notch.ActiveTab);
            settingsPanel.Refresh();
            settingsPanel.Visibility = Visibility.Visible;
        }
        else
        {
            settingsPanel.Visibility = Visibility.Collapsed;
        }
        SyncInputMask();
    }

    public void OpenPanel(string panel)
    {
        string p = (panel ?? "home").Trim().ToLowerInvariant();
        if (p == "settings") ToggleAmbxstSettings();
        else if (p == "widgets") SetShowWidgets(!Settings.AmbxstShowWidgets);
        else ToggleNotchTab(p);
    }

    void CloseAllOverlays()
    {
        settingsOpen = false;
        settingsPanel.Visibility = Visibility.Collapsed;
        notch.SetExpanded(false, notch.ActiveTab);
        if (ShouldNotchAutoHide() && !notchHovered && !notch.IsNoticeVisible) notchAutoHideTimer.Start();
        HideDockContext();
        SyncInputMask();
    }

    public void SwitchWorkspace(int index)
    {
        if (disposed) return;
        int clamped = Math.Max(0, Math.Min(4, index));
        activeWsIndex = clamped;
        RefreshWorkspaceVisual();
        WinVirtualDesktopBridge.SwitchToIndex(clamped);
    }

    public void NotifyWallpaperChanged(string themeId, string localImagePath)
    {
        if (disposed) return;
        if (!string.IsNullOrEmpty(localImagePath))
            lastDynamicSeed = Ml4wPalette.ExtractDominantColor(localImagePath);
        else
            lastDynamicSeed = ResolveWallpaperAccent(themeId);

        if (string.Equals(Settings.AmbxstPreset, "dynamic", StringComparison.OrdinalIgnoreCase) || Settings.AmbxstTint)
            ApplyVisualStyle();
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
        catch { return System.Drawing.Color.FromArgb(244, 168, 150); }
    }

    void OnFastTick(object sender, EventArgs e)
    {
        if (disposed || !Settings.AmbxstShell) return;
        DateTime nowUtc = DateTime.UtcNow;
        double dtSec = Math.Max(0.02, Math.Min(0.25, (nowUtc - lastFastUtc).TotalSeconds));
        lastFastUtc = nowUtc;

        var scr = System.Windows.Forms.Screen.PrimaryScreen;
        bool fs = WinForegroundTracker.IsForegroundFullscreen(scr, selfPid);
        if (fs != hiddenForFullscreen)
        {
            hiddenForFullscreen = fs;
            rootGrid.Visibility = fs ? Visibility.Collapsed : Visibility.Visible;
            blueLightOverlay.SetEnabled(!fs && Settings.Ml4wBlueLight);
            SyncWidgetsWindow();
            SyncTaskbarHidden();
            SyncSuperKeyHook();
            SyncAppBar();
            if (!fs) EnsureTopmost();
        }
        if (fs) return;

        IntPtr fg = Native.GetForegroundWindow();
        if (fg != lastFgHwnd)
        {
            lastFgHwnd = fg;
            EnsureTopmost();
            widgetsWindow.SendToBottom();
        }

        if (Settings.Ml4wHyprGaps)
            ApplyHyprGaps(false);
        else
            hyprGaps.RestoreAll();

        bool floatDockVis = IsFloatingDockVisible();
        bool shouldSmartDuck = floatDockVis && !Settings.AmbxstDockAutohide && Settings.AmbxstDockSmartHide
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

        bool shouldDuckNotch = Settings.AmbxstShowNotch && !notch.IsExpanded && !Settings.AmbxstNotchAutohide
            && ((Settings.AmbxstBarAutohide && barHiddenByAuto)
                || (!Settings.AmbxstReserveSpace && !Settings.Ml4wHyprGaps
                    && WinForegroundTracker.DoesForegroundOverlapRect(scr, selfPid, GetNotchPhysicalRect(scr))));
        if (shouldDuckNotch != notchOccludedByWindow)
        {
            notchOccludedByWindow = shouldDuckNotch;
            if (shouldDuckNotch)
            {
                if (!notchHovered && !notch.IsNoticeVisible) SetNotchHiddenByAuto(true);
            }
            else if (!Settings.AmbxstNotchAutohide)
            {
                notchAutoHideTimer.Stop();
                if (notchHiddenByAuto) SetNotchHiddenByAuto(false);
            }
        }

        bool overlayBlockingHover = notch.IsExpanded || settingsOpen || dockContextMenu.Visibility == Visibility.Visible;
        if (focusFollowsMouse.Tick(selfPid, Settings.AmbxstFocusFollowsMouse, overlayBlockingHover))
        {
            EnsureTopmost();
            widgetsWindow.SendToBottom();
        }

        notch.TickAnimationAndAudio(dtSec);
    }

    System.Drawing.Rectangle GetNotchPhysicalRect(System.Windows.Forms.Screen scr)
    {
        if (scr == null) return System.Drawing.Rectangle.Empty;
        double scaleX = 1.0, scaleY = 1.0;
        var src = PresentationSource.FromVisual(this);
        if (src != null && src.CompositionTarget != null)
        {
            scaleX = src.CompositionTarget.TransformToDevice.M11;
            scaleY = src.CompositionTarget.TransformToDevice.M22;
        }
        double wDip = notch.ActualWidth > 60 ? notch.ActualWidth : 310.0;
        int pw = (int)Math.Round(wDip * scaleX);
        int ph = (int)Math.Round(42.0 * scaleY);
        var b = scr.Bounds;
        return new System.Drawing.Rectangle(b.Left + (b.Width - pw) / 2, b.Top, pw, ph);
    }

    System.Drawing.Rectangle GetDockPhysicalRect(System.Windows.Forms.Screen scr)
    {
        if (scr == null) return System.Drawing.Rectangle.Empty;
        double scaleX = 1.0, scaleY = 1.0;
        var src = PresentationSource.FromVisual(this);
        if (src != null && src.CompositionTarget != null)
        {
            scaleX = src.CompositionTarget.TransformToDevice.M11;
            scaleY = src.CompositionTarget.TransformToDevice.M22;
        }
        double wDip = floatingDock.ActualWidth > 40 ? floatingDock.ActualWidth : 280.0;
        int pw = (int)Math.Round(wDip * scaleX);
        int ph = (int)Math.Round(54.0 * scaleY);
        int bm = (int)Math.Round(floatingDock.Margin.Bottom * scaleY);
        var b = scr.Bounds;
        return new System.Drawing.Rectangle(b.Left + (b.Width - pw) / 2, b.Bottom - bm - ph, pw, ph);
    }

    void OnMedTick(object sender, EventArgs e)
    {
        if (disposed || !Settings.AmbxstShell || hiddenForFullscreen) return;
        if (IsVisible && Settings.AmbxstShell && Settings.CaelestiaHideTaskbar)
            taskbarCtrl.EnforceHidden();

        string pos = (Settings.AmbxstBarPos ?? "top").Trim().ToLowerInvariant();
        bool vertical = pos == "left" || pos == "right";
        if (lblBarClock != null) lblBarClock.Text = FormatBarClock(vertical);

        int count, curIdx;
        Guid curGuid;
        WinVirtualDesktopBridge.GetState(out count, out curIdx, out curGuid);
        if (curIdx != activeWsIndex)
        {
            activeWsIndex = curIdx;
            RefreshWorkspaceVisual();
        }
        if (curGuid != Guid.Empty && curGuid != lastPinnedDesktop)
        {
            lastPinnedDesktop = curGuid;
            if (!VirtualDesktopHelper.IsWindowOnCurrentDesktop(hwnd))
                VirtualDesktopHelper.MoveToCurrentDesktop(hwnd, curGuid);
        }
        widgetsWindow.EnsureBottomAndDesktop();
        RefreshDock(false);
    }

    void OnTelemTick(object sender, EventArgs e)
    {
        if (disposed || !Settings.AmbxstShell || hiddenForFullscreen) return;
        EnsurePinnedToCurrentDesktop();
        perf.Sample();

        if (lblBarCpu != null) lblBarCpu.Text = ((int)Math.Round(perf.CpuPct)).ToString(CultureInfo.InvariantCulture) + "%";
        float sv; bool sm;
        if (lblBarVol != null && audio.GetSpeaker(out sv, out sm))
            lblBarVol.Text = sm ? "Mute" : ((int)Math.Round(sv * 100f)).ToString(CultureInfo.InvariantCulture) + "%";

        if (Settings.AmbxstShowWidgets)
            widgetsWindow.RefreshEverySecond();
        notch.UpdateTelemetry(perf, 1000);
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
            if (m.TryGetValue("pos", out v)) try { mediaSnap.PosSec = Convert.ToDouble(v, CultureInfo.InvariantCulture); } catch { }
            if (m.TryGetValue("dur", out v)) try { mediaSnap.DurSec = Convert.ToDouble(v, CultureInfo.InvariantCulture); } catch { }
            notch.UpdateMedia(mediaSnap);
        });
    }

    void ApplyHyprGaps(bool force)
    {
        if (disposed) return;
        if (!Settings.Ml4wHyprGaps || !Settings.AmbxstShell || !IsVisible || hiddenForFullscreen)
        {
            if (!Settings.Ml4wHyprGaps) hyprGaps.RestoreAll();
            return;
        }
        var scr = System.Windows.Forms.Screen.PrimaryScreen;
        double scaleX = 1.0, scaleY = 1.0;
        var src = PresentationSource.FromVisual(this);
        if (src != null && src.CompositionTarget != null)
        {
            scaleX = src.CompositionTarget.TransformToDevice.M11;
            scaleY = src.CompositionTarget.TransformToDevice.M22;
        }
        string pos = (Settings.AmbxstBarPos ?? "top").Trim().ToLowerInvariant();
        double barThickness = (Settings.AmbxstShowBar && !Settings.AmbxstBarAutohide) ? 44.0 : 0.0;
        double leftIn = pos == "left" ? barThickness : 0.0;
        double rightIn = pos == "right" ? barThickness : 0.0;
        double topIn = pos == "top" ? barThickness : (Settings.AmbxstShowNotch && !Settings.AmbxstNotchAutohide ? 38.0 : 0.0);
        double botIn = pos == "bottom" ? barThickness : (IsFloatingDockVisible() && !Settings.AmbxstDockAutohide ? 58.0 : 0.0);

        hyprGaps.TickWithInsets(
            scr, selfPid, scaleX, scaleY,
            Settings.Ml4wHyprGaps, Settings.Ml4wHyprAutoTile,
            Settings.Ml4wHyprOuterGap, Settings.Ml4wHyprInnerGap,
            leftIn, topIn, rightIn, botIn,
            Settings.CaelestiaHideTaskbar, force);
    }

    // ---- IAmbxstHostActions ----
    public AmbxstPalette GetPalette() { return pal; }
    public double GetOpacity() { return Settings.AmbxstOpacity; }
    public void SetOpacity(double v)
    {
        Settings.AmbxstOpacity = Settings.ClampMl4wOpacity(v);
        host.SaveAmbxstFromShell();
        ApplyVisualStyle();
    }

    public string GetPresetId() { return Settings.AmbxstPreset ?? "ambxst"; }
    public void ApplyPreset(string presetId, bool applyLayoutDefaults)
    {
        host.SetAmbxstPreset(presetId, applyLayoutDefaults);
    }

    public void ApplyPresetInternal(string presetId, bool applyLayoutDefaults)
    {
        AmbxstPresetDef def = AmbxstPalette.GetPresetDef(presetId);
        Settings.AmbxstPreset = def.Id;
        if (applyLayoutDefaults)
        {
            Settings.AmbxstBarPos = def.DefaultBarPos;
            Settings.AmbxstBarStyle = def.DefaultBarStyle;
            Settings.AmbxstDockIntegrated = def.DefaultDockIntegrated;
            Settings.AmbxstShowWidgets = def.DefaultShowWidgets;
            Settings.AmbxstPillStyle = def.DefaultPillStyle;
            Settings.AmbxstOled = def.IsOled;
            Settings.AmbxstLight = def.IsLight;
            Settings.AmbxstOpacity = def.DefaultOpacity;
        }
        ApplyVisualStyle();
        if (settingsOpen) settingsPanel.Refresh();
        PostNotchNotice("Preset Loaded", "Preset \"" + def.Name + "\" loaded!");
    }

    public string GetBarPos() { return Settings.AmbxstBarPos ?? "top"; }
    public void SetBarPos(string pos) { host.SetAmbxstBarPos(pos); }

    public string GetBarStyle() { return Settings.AmbxstBarStyle ?? "attached"; }
    public void SetBarStyle(string style)
    {
        string s = (style ?? "attached").Trim().ToLowerInvariant();
        if (s != "floating") s = "attached";
        Settings.AmbxstBarStyle = s;
        host.SaveAmbxstFromShell();
        ApplyVisualStyle();
    }

    public string GetPillStyle() { return Settings.AmbxstPillStyle ?? "default"; }
    public void SetPillStyle(string style)
    {
        string s = (style ?? "default").Trim().ToLowerInvariant();
        if (s != "squished") s = "default";
        Settings.AmbxstPillStyle = s;
        host.SaveAmbxstFromShell();
        ApplyVisualStyle();
    }

    public bool GetDockIntegrated() { return Settings.AmbxstDockIntegrated; }
    public void SetDockIntegrated(bool v) { Settings.AmbxstDockIntegrated = v; host.SaveAmbxstFromShell(); ApplyVisualStyle(); }
    public bool GetShowBar() { return Settings.AmbxstShowBar; }
    public void SetShowBar(bool v) { Settings.AmbxstShowBar = v; host.SaveAmbxstFromShell(); ApplyVisualStyle(); }
    public bool GetBarAutohide() { return Settings.AmbxstBarAutohide; }
    public void SetBarAutohide(bool v)
    {
        Settings.AmbxstBarAutohide = v;
        host.SaveAmbxstFromShell();
        SyncAppBar();
        if (!v) SetBarHiddenByAuto(false);
        else barAutoHideTimer.Start();
    }
    public bool GetReserveSpace() { return Settings.AmbxstReserveSpace; }
    public void SetReserveSpace(bool v) { Settings.AmbxstReserveSpace = v; host.SaveAmbxstFromShell(); SyncAppBar(); }

    public bool GetShowDock() { return Settings.AmbxstShowDock; }
    public void SetShowDock(bool v) { Settings.AmbxstShowDock = v; host.SaveAmbxstFromShell(); ApplyVisualStyle(); }
    public bool GetDockAutohide() { return Settings.AmbxstDockAutohide; }
    public void SetDockAutohide(bool v)
    {
        Settings.AmbxstDockAutohide = v;
        host.SaveAmbxstFromShell();
        if (!v && !(Settings.AmbxstDockSmartHide && dockOccludedByWindow)) SetDockHiddenByAuto(false);
        else if (v) dockAutoHideTimer.Start();
    }
    public bool GetDockSmartHide() { return Settings.AmbxstDockSmartHide; }
    public void SetDockSmartHide(bool v)
    {
        Settings.AmbxstDockSmartHide = v;
        if (!v) dockOccludedByWindow = false;
        host.SaveAmbxstFromShell();
        if (!v && !Settings.AmbxstDockAutohide) SetDockHiddenByAuto(false);
    }

    public bool GetShowNotch() { return Settings.AmbxstShowNotch; }
    public void SetShowNotch(bool v) { Settings.AmbxstShowNotch = v; host.SaveAmbxstFromShell(); ApplyVisualStyle(); }
    public bool GetNotchAutohide() { return Settings.AmbxstNotchAutohide; }
    public void SetNotchAutohide(bool v)
    {
        Settings.AmbxstNotchAutohide = v;
        host.SaveAmbxstFromShell();
        if (Settings.Ml4wHyprGaps) ApplyHyprGaps(true);
        if (!v && !notchOccludedByWindow)
        {
            notchAutoHideTimer.Stop();
            SetNotchHiddenByAuto(false);
        }
        else if (v && Settings.AmbxstShowNotch && !notch.IsExpanded && !notchHovered && !notch.IsNoticeVisible)
        {
            notchAutoHideTimer.Start();
        }
    }
    public bool GetShowWidgets() { return Settings.AmbxstShowWidgets; }
    public void SetShowWidgets(bool v) { Settings.AmbxstShowWidgets = v; host.SaveAmbxstFromShell(); ApplyVisualStyle(); }
    public bool GetUse12h() { return Settings.AmbxstUse12h; }
    public void SetUse12h(bool v) { Settings.AmbxstUse12h = v; host.SaveAmbxstFromShell(); ApplyVisualStyle(); }

    public bool GetOled() { return Settings.AmbxstOled; }
    public void SetOled(bool v) { Settings.AmbxstOled = v; host.SaveAmbxstFromShell(); ApplyVisualStyle(); }
    public bool GetLightMode() { return Settings.AmbxstLight; }
    public void SetLightMode(bool v)
    {
        Settings.AmbxstLight = v;
        if (v) Settings.AmbxstOled = false;
        host.SaveAmbxstFromShell();
        ApplyVisualStyle();
    }
    public bool GetTintEnabled() { return Settings.AmbxstTint; }
    public void SetTintEnabled(bool v) { Settings.AmbxstTint = v; host.SaveAmbxstFromShell(); ApplyVisualStyle(); }

    public bool GetHyprGaps() { return Settings.Ml4wHyprGaps; }
    public void SetHyprGaps(bool v)
    {
        Settings.Ml4wHyprGaps = v;
        host.SaveAmbxstFromShell();
        if (!v) hyprGaps.RestoreAll();
        else ApplyHyprGaps(true);
    }
    public bool GetHyprAutoTile() { return Settings.Ml4wHyprAutoTile; }
    public void SetHyprAutoTile(bool v) { Settings.Ml4wHyprAutoTile = v; host.SaveAmbxstFromShell(); if (Settings.Ml4wHyprGaps) ApplyHyprGaps(true); }
    public bool GetBlueLight() { return Settings.Ml4wBlueLight; }
    public void SetBlueLight(bool v)
    {
        Settings.Ml4wBlueLight = v;
        host.SaveAmbxstFromShell();
        blueLightOverlay.SetEnabled(v && IsVisible && !hiddenForFullscreen);
    }

    public bool IsHideTaskbarEnabled() { return Settings.CaelestiaHideTaskbar; }
    public void ToggleHideTaskbar() { host.SetCaelestiaHideTaskbar(!Settings.CaelestiaHideTaskbar); }
    public bool IsWinKeyEnabled() { return Settings.CaelestiaWinKey; }
    public void ToggleWinKey() { host.SetCaelestiaWinKey(!Settings.CaelestiaWinKey); }
    public bool GetFocusFollowsMouse() { return Settings.AmbxstFocusFollowsMouse; }
    public void SetFocusFollowsMouse(bool v)
    {
        Settings.AmbxstFocusFollowsMouse = v;
        host.SaveAmbxstFromShell();
        PostNotchNotice("Focus Follows Mouse", v ? "Hover-to-focus enabled" : "Hover-to-focus disabled");
    }

    public bool GetDndEnabled() { return dndEnabled; }
    public void SetDndEnabled(bool v) { dndEnabled = v; }
    public bool GetGameModeEnabled() { return gameModeEnabled; }
    public void SetGameModeEnabled(bool v) { gameModeEnabled = v; PostNotchNotice("Focus Mode", v ? "Game/Focus Mode active" : "Game/Focus Mode off"); }

    public List<SwitcherThemeItem> GetWallpaperItems() { return host.BuildSwitcherItems(); }
    public string GetActiveThemeId() { return Settings.Theme; }
    public string GetPageDir() { return pageDir; }
    public void SwitchWallpaper(string themeId) { host.SwitchThemeFromSwitcher(themeId, 1); }

    public void MediaCommand(string act, double seekSec) { mediaBridge.HandleCommand(act, seekSec); }
    public void OpenSettings() { host.OpenSettingsFromShell(); }
    public void PostNotchNotice(string title, string body)
    {
        notch.PostNotice(title, body);
        if (notch.IsNoticeVisible)
        {
            notchAutoHideTimer.Stop();
            SetNotchHiddenByAuto(false);
        }
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        hyprGaps.RestoreAll();
        SystemEvents.DisplaySettingsChanged -= OnDisplayChanged;
        fastTimer.Stop();
        medTimer.Stop();
        telemTimer.Stop();
        barAutoHideTimer.Stop();
        dockAutoHideTimer.Stop();
        notchAutoHideTimer.Stop();
        widgetsWindow.Dispose();
        blueLightOverlay.Dispose();
        appBar.Dispose();
        taskbarCtrl.Restore();
        taskbarCtrl.Dispose();
        superKeyHook.Dispose();
        mediaBridge.Dispose();
        audio.Dispose();
        try { Close(); } catch { }
    }
}
#endif
