// Hyprland-style outer/inner window gaps and optional master-stack auto-tiling for ML4W Shell.
// Strictly C# 5 compatible (.NET Framework 4.x csc.exe).

#if HAS_WPF_VIDEO
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;

sealed class Ml4wHyprGapsManager
{
    [DllImport("user32.dll")]
    static extern short GetAsyncKeyState(int vKey);

    [DllImport("user32.dll")]
    static extern int GetWindowTextLength(IntPtr hWnd);

    [DllImport("user32.dll")]
    static extern IntPtr GetWindow(IntPtr hWnd, uint uCmd);

    const int VK_LBUTTON = 0x01;
    const uint GW_OWNER = 4;
    const int WS_EX_APPWINDOW = 0x00040000;
    const uint SWP_NOZORDER = 0x0004;
    const uint SWP_NOACTIVATE = 0x0010;
    const uint SWP_ASYNCWINDOWPOS = 0x4000;
    const int SW_MAXIMIZE = 3;
    const int SW_RESTORE = 9;

    struct SavedWindowState
    {
        public Native.RECT RawRect;
        public bool WasMaximized;
        public Rectangle LastTargetVis;
    }

    readonly Dictionary<IntPtr, SavedWindowState> savedStates = new Dictionary<IntPtr, SavedWindowState>();

    public static Rectangle ComputeWorkArea(
        Screen scr,
        double scaleX,
        double scaleY,
        int outerGapDip,
        bool showTopBar,
        bool barAutohide,
        bool showDock,
        bool dockAutohide,
        bool taskbarHidden)
    {
        if (scr == null) return Rectangle.Empty;
        Rectangle b = scr.Bounds;
        int outerX = (int)Math.Round(Math.Max(0, outerGapDip) * scaleX);
        int outerY = (int)Math.Round(Math.Max(0, outerGapDip) * scaleY);

        int topReserved = (showTopBar && !barAutohide) ? (int)Math.Round(48.0 * scaleY) : 0;
        int taskbarH = taskbarHidden ? 0 : Math.Max(0, b.Bottom - scr.WorkingArea.Bottom);
        int dockReserved = (showDock && !dockAutohide) ? (int)Math.Round(62.0 * scaleY) : 0;

        int left = b.Left + outerX;
        int top = b.Top + topReserved + outerY;
        int right = b.Right - outerX;
        int bottom = b.Bottom - taskbarH - dockReserved - outerY;

        int w = Math.Max(320, right - left);
        int h = Math.Max(240, bottom - top);
        return new Rectangle(left, top, w, h);
    }

    public static Rectangle ComputeWorkAreaWithInsets(
        Screen scr,
        double scaleX,
        double scaleY,
        int outerGapDip,
        double leftInsetDip,
        double topInsetDip,
        double rightInsetDip,
        double bottomInsetDip,
        bool taskbarHidden)
    {
        if (scr == null) return Rectangle.Empty;
        Rectangle b = scr.Bounds;
        int outerX = (int)Math.Round(Math.Max(0, outerGapDip) * scaleX);
        int outerY = (int)Math.Round(Math.Max(0, outerGapDip) * scaleY);

        int insetL = (int)Math.Round(Math.Max(0.0, leftInsetDip) * scaleX);
        int insetT = (int)Math.Round(Math.Max(0.0, topInsetDip) * scaleY);
        int insetR = (int)Math.Round(Math.Max(0.0, rightInsetDip) * scaleX);
        int insetB = (int)Math.Round(Math.Max(0.0, bottomInsetDip) * scaleY);
        int taskbarH = taskbarHidden ? 0 : Math.Max(0, b.Bottom - scr.WorkingArea.Bottom);

        int left = b.Left + insetL + outerX;
        int top = b.Top + insetT + outerY;
        int right = b.Right - insetR - outerX;
        int bottom = b.Bottom - Math.Max(taskbarH, insetB) - outerY;

        int w = Math.Max(320, right - left);
        int h = Math.Max(240, bottom - top);
        return new Rectangle(left, top, w, h);
    }

    static bool IsShellOrSystemClass(string cls)
    {
        return cls == "Progman"
            || cls == "WorkerW"
            || cls == "Shell_TrayWnd"
            || cls == "Shell_SecondaryTrayWnd"
            || cls == "ApplicationManager_DesktopShellWindow"
            || cls == "Windows.UI.Core.CoreWindow"
            || cls == "TaskListThumbnailWnd"
            || cls == "MultitaskingViewFrame"
            || cls == "XamlExplorerHostIslandWindow"
            || cls == "SearchHost"
            || cls == "NotifyIconOverflowWindow"
            || cls == "EdgeUiInputTopWndClass"
            || cls == "topbar";
    }

    static bool TryGetVisibleRect(IntPtr h, out Native.RECT rawR, out Rectangle visRect)
    {
        rawR = new Native.RECT();
        visRect = Rectangle.Empty;
        if (!Native.GetWindowRect(h, out rawR)) return false;
        Native.RECT dwmR;
        if (Native.DwmGetWindowAttribute(h, 9 /* DWMWA_EXTENDED_FRAME_BOUNDS */, out dwmR, Marshal.SizeOf(typeof(Native.RECT))) == 0
            && dwmR.Right > dwmR.Left && dwmR.Bottom > dwmR.Top)
        {
            visRect = Rectangle.FromLTRB(dwmR.Left, dwmR.Top, dwmR.Right, dwmR.Bottom);
        }
        else
        {
            if (rawR.Right <= rawR.Left || rawR.Bottom <= rawR.Top) return false;
            visRect = Rectangle.FromLTRB(rawR.Left, rawR.Top, rawR.Right, rawR.Bottom);
        }
        return visRect.Width > 0 && visRect.Height > 0;
    }

    static bool IsManageableWindow(IntPtr h, Screen scr, uint selfPid)
    {
        if (h == IntPtr.Zero || scr == null || !Native.IsWindow(h) || !Native.IsWindowVisible(h) || Native.IsIconic(h))
            return false;

        uint pid = 0;
        Native.GetWindowThreadProcessId(h, out pid);
        if (pid == 0 || pid == selfPid) return false;

        int ex = Native.GetWindowLong(h, Native.GWL_EXSTYLE);
        bool appWin = (ex & WS_EX_APPWINDOW) != 0;
        bool toolWin = (ex & Native.WS_EX_TOOLWINDOW) != 0;
        if (toolWin && !appWin) return false;
        if (!appWin && GetWindow(h, GW_OWNER) != IntPtr.Zero) return false;

        int cloaked = 0;
        if (Native.DwmGetWindowAttribute(h, Native.DWMWA_CLOAKED, out cloaked, 4) == 0 && cloaked != 0)
            return false;

        try
        {
            if (!VirtualDesktopHelper.IsWindowOnCurrentDesktop(h)) return false;
        }
        catch { }

        if (GetWindowTextLength(h) <= 0) return false;

        var clsSb = new StringBuilder(64);
        Native.GetClassName(h, clsSb, clsSb.Capacity);
        if (IsShellOrSystemClass(clsSb.ToString())) return false;

        int style = Native.GetWindowLong(h, Native.GWL_STYLE);
        if ((style & Native.WS_THICKFRAME) == 0) return false;

        Native.RECT rawR;
        Rectangle vis;
        if (!TryGetVisibleRect(h, out rawR, out vis)) return false;
        if (vis.Width < 160 || vis.Height < 120) return false;

        int cx = vis.Left + vis.Width / 2;
        int cy = vis.Top + vis.Height / 2;
        if (!scr.Bounds.Contains(cx, cy)) return false;

        Rectangle b = scr.Bounds;
        bool coversAll = vis.Left <= b.Left + 2 && vis.Top <= b.Top + 2
            && vis.Right >= b.Right - 2 && vis.Bottom >= b.Bottom - 2;
        if (coversAll && !Native.IsZoomed(h)) return false;

        return true;
    }

    static int ClampPad(int v)
    {
        if (v < -24) return -24;
        if (v > 24) return 24;
        return v;
    }

    void PlaceWindowExactVisibleRect(IntPtr h, Rectangle targetVis)
    {
        if (targetVis.Width < 240 || targetVis.Height < 180) return;

        Native.RECT rawR;
        Rectangle visR;
        if (!TryGetVisibleRect(h, out rawR, out visR)) return;

        SavedWindowState st;
        if (!savedStates.TryGetValue(h, out st))
        {
            st = new SavedWindowState
            {
                RawRect = rawR,
                WasMaximized = Native.IsZoomed(h),
                LastTargetVis = Rectangle.Empty
            };
            savedStates[h] = st;
        }

        if (Native.IsZoomed(h))
        {
            Native.ShowWindow(h, SW_RESTORE);
            if (!TryGetVisibleRect(h, out rawR, out visR)) return;
        }

        if (Math.Abs(visR.Left - targetVis.Left) <= 2
            && Math.Abs(visR.Top - targetVis.Top) <= 2
            && Math.Abs(visR.Right - targetVis.Right) <= 2
            && Math.Abs(visR.Bottom - targetVis.Bottom) <= 2)
        {
            st.LastTargetVis = targetVis;
            savedStates[h] = st;
            return;
        }

        int padL = ClampPad(visR.Left - rawR.Left);
        int padT = ClampPad(visR.Top - rawR.Top);
        int padR = ClampPad(rawR.Right - visR.Right);
        int padB = ClampPad(rawR.Bottom - visR.Bottom);

        int nx = targetVis.Left - padL;
        int ny = targetVis.Top - padT;
        int nw = Math.Max(240, targetVis.Width + padL + padR);
        int nh = Math.Max(180, targetVis.Height + padT + padB);

        Native.SetWindowPos(h, IntPtr.Zero, nx, ny, nw, nh, SWP_NOZORDER | SWP_NOACTIVATE | SWP_ASYNCWINDOWPOS);
        st.LastTargetVis = targetVis;
        savedStates[h] = st;
    }

    public void Tick(
        Screen scr,
        uint selfPid,
        double scaleX,
        double scaleY,
        bool enabled,
        bool autoTile,
        int outerGapDip,
        int innerGapDip,
        bool showTopBar,
        bool barAutohide,
        bool showDock,
        bool dockAutohide,
        bool taskbarHidden,
        bool force)
    {
        if (!enabled || scr == null)
        {
            RestoreAll();
            return;
        }
        Rectangle work = ComputeWorkArea(scr, scaleX, scaleY, outerGapDip, showTopBar, barAutohide, showDock, dockAutohide, taskbarHidden);
        TickInternal(scr, selfPid, scaleX, scaleY, work, autoTile, innerGapDip, force);
    }

    public void TickWithInsets(
        Screen scr,
        uint selfPid,
        double scaleX,
        double scaleY,
        bool enabled,
        bool autoTile,
        int outerGapDip,
        int innerGapDip,
        double leftInsetDip,
        double topInsetDip,
        double rightInsetDip,
        double bottomInsetDip,
        bool taskbarHidden,
        bool force)
    {
        if (!enabled || scr == null)
        {
            RestoreAll();
            return;
        }
        Rectangle work = ComputeWorkAreaWithInsets(scr, scaleX, scaleY, outerGapDip, leftInsetDip, topInsetDip, rightInsetDip, bottomInsetDip, taskbarHidden);
        TickInternal(scr, selfPid, scaleX, scaleY, work, autoTile, innerGapDip, force);
    }

    void TickInternal(
        Screen scr,
        uint selfPid,
        double scaleX,
        double scaleY,
        Rectangle work,
        bool autoTile,
        int innerGapDip,
        bool force)
    {
        if (!force && (GetAsyncKeyState(VK_LBUTTON) & 0x8000) != 0)
            return;

        // Purge dead handles
        if (savedStates.Count > 0)
        {
            var dead = new List<IntPtr>();
            foreach (var kv in savedStates)
            {
                if (!Native.IsWindow(kv.Key)) dead.Add(kv.Key);
            }
            for (int i = 0; i < dead.Count; i++) savedStates.Remove(dead[i]);
        }

        if (work.Width < 320 || work.Height < 240) return;

        var wins = new List<IntPtr>();
        var seen = new HashSet<IntPtr>();
        Native.EnumWindows(delegate(IntPtr h, IntPtr l)
        {
            if (wins.Count >= 16) return false;
            if (!seen.Add(h)) return true;
            if (IsManageableWindow(h, scr, selfPid)) wins.Add(h);
            return true;
        }, IntPtr.Zero);

        if (wins.Count == 0) return;

        if (autoTile)
        {
            int innerX = (int)Math.Round(Math.Max(0, innerGapDip) * scaleX);
            int innerY = (int)Math.Round(Math.Max(0, innerGapDip) * scaleY);
            if (wins.Count == 1)
            {
                PlaceWindowExactVisibleRect(wins[0], work);
            }
            else if (wins.Count == 2)
            {
                int wLeft = (work.Width - innerX) / 2;
                int wRight = work.Width - innerX - wLeft;
                PlaceWindowExactVisibleRect(wins[0], new Rectangle(work.Left, work.Top, wLeft, work.Height));
                PlaceWindowExactVisibleRect(wins[1], new Rectangle(work.Left + wLeft + innerX, work.Top, wRight, work.Height));
            }
            else
            {
                int wMaster = (work.Width - innerX) / 2;
                int wStack = work.Width - innerX - wMaster;
                int stackX = work.Left + wMaster + innerX;
                PlaceWindowExactVisibleRect(wins[0], new Rectangle(work.Left, work.Top, wMaster, work.Height));

                int rightCount = Math.Min(3, wins.Count - 1);
                int totalGapY = innerY * (rightCount - 1);
                int cellH = Math.Max(180, (work.Height - totalGapY) / rightCount);
                for (int i = 0; i < rightCount; i++)
                {
                    int cy = work.Top + i * (cellH + innerY);
                    int ch = (i == rightCount - 1) ? Math.Max(180, work.Bottom - cy) : cellH;
                    PlaceWindowExactVisibleRect(wins[i + 1], new Rectangle(stackX, cy, wStack, ch));
                }
                if (wins.Count > 4)
                {
                    int lastY = work.Top + (rightCount - 1) * (cellH + innerY);
                    int lastH = Math.Max(180, work.Bottom - lastY);
                    var lastRect = new Rectangle(stackX, lastY, wStack, lastH);
                    for (int i = 4; i < wins.Count; i++)
                        PlaceWindowExactVisibleRect(wins[i], lastRect);
                }
            }
            return;
        }

        // Framed / Monocle Gaps mode: keep maximized or overflowing/active windows cleanly framed inside workArea
        IntPtr fg = Native.GetForegroundWindow();
        for (int i = 0; i < wins.Count; i++)
        {
            IntPtr h = wins[i];
            if (Native.IsZoomed(h))
            {
                PlaceWindowExactVisibleRect(h, work);
                continue;
            }
            Native.RECT rawR;
            Rectangle visR;
            if (!TryGetVisibleRect(h, out rawR, out visR)) continue;

            bool overflows = visR.Left < work.Left - 2
                || visR.Top < work.Top - 2
                || visR.Right > work.Right + 2
                || visR.Bottom > work.Bottom + 2;

            SavedWindowState st;
            bool isManaged = savedStates.TryGetValue(h, out st);
            bool staleTarget = isManaged && st.LastTargetVis != work;
            if (overflows || staleTarget || (force && (isManaged || h == fg)))
            {
                PlaceWindowExactVisibleRect(h, work);
            }
        }
    }

    public void RestoreAll()
    {
        if (savedStates.Count == 0) return;
        foreach (var kv in savedStates)
        {
            IntPtr h = kv.Key;
            SavedWindowState st = kv.Value;
            if (!Native.IsWindow(h)) continue;
            try
            {
                int w = Math.Max(240, st.RawRect.Right - st.RawRect.Left);
                int hh = Math.Max(180, st.RawRect.Bottom - st.RawRect.Top);
                Native.SetWindowPos(h, IntPtr.Zero, st.RawRect.Left, st.RawRect.Top, w, hh, SWP_NOZORDER | SWP_NOACTIVATE);
                if (st.WasMaximized && !Native.IsIconic(h))
                    Native.ShowWindow(h, SW_MAXIMIZE);
            }
            catch { }
        }
        savedStates.Clear();
    }
}

static class Ml4wScreenCapture
{
    [DllImport("user32.dll")]
    static extern IntPtr GetDC(IntPtr hWnd);

    [DllImport("user32.dll")]
    static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);

    [DllImport("gdi32.dll")]
    static extern IntPtr CreateCompatibleDC(IntPtr hdc);

    [DllImport("gdi32.dll")]
    static extern IntPtr CreateCompatibleBitmap(IntPtr hdc, int cx, int cy);

    [DllImport("gdi32.dll")]
    static extern IntPtr SelectObject(IntPtr hdc, IntPtr h);

    [DllImport("gdi32.dll")]
    static extern bool BitBlt(IntPtr hdcDest, int x, int y, int cx, int cy, IntPtr hdcSrc, int x1, int y1, int rop);

    [DllImport("gdi32.dll")]
    static extern bool DeleteObject(IntPtr ho);

    [DllImport("gdi32.dll")]
    static extern bool DeleteDC(IntPtr hdc);

    [DllImport("dwmapi.dll")]
    static extern int DwmFlush();

    [DllImport("user32.dll", SetLastError = true)]
    static extern bool SetWindowDisplayAffinity(IntPtr hWnd, uint dwAffinity);

    const uint WDA_NONE = 0x00000000;
    const uint WDA_EXCLUDEFROMCAPTURE = 0x00000011;
    const int SRCCOPY = 0x00CC0020;

    public static bool SetExcludedFromCapture(IntPtr hwnd, bool exclude)
    {
        if (hwnd == IntPtr.Zero) return false;
        try { return SetWindowDisplayAffinity(hwnd, exclude ? WDA_EXCLUDEFROMCAPTURE : WDA_NONE); }
        catch { return false; }
    }

    public static void WaitFrames(int count)
    {
        for (int i = 0; i < count; i++)
        {
            try { DwmFlush(); }
            catch { System.Threading.Thread.Sleep(16); }
        }
    }

    public static System.Windows.Media.Imaging.BitmapSource CapturePrimaryScreen(Screen scr)
    {
        if (scr == null) return null;
        Rectangle b = scr.Bounds;
        if (b.Width <= 0 || b.Height <= 0) return null;

        IntPtr screenDc = IntPtr.Zero;
        IntPtr memDc = IntPtr.Zero;
        IntPtr hBmp = IntPtr.Zero;
        IntPtr oldObj = IntPtr.Zero;
        try
        {
            screenDc = GetDC(IntPtr.Zero);
            if (screenDc == IntPtr.Zero) return null;
            memDc = CreateCompatibleDC(screenDc);
            if (memDc == IntPtr.Zero) return null;
            hBmp = CreateCompatibleBitmap(screenDc, b.Width, b.Height);
            if (hBmp == IntPtr.Zero) return null;

            oldObj = SelectObject(memDc, hBmp);
            if (!BitBlt(memDc, 0, 0, b.Width, b.Height, screenDc, b.Left, b.Top, SRCCOPY))
                return null;

            System.Windows.Media.Imaging.BitmapSource bs = System.Windows.Interop.Imaging.CreateBitmapSourceFromHBitmap(
                hBmp, IntPtr.Zero, System.Windows.Int32Rect.Empty,
                System.Windows.Media.Imaging.BitmapSizeOptions.FromEmptyOptions());
            if (bs != null && bs.CanFreeze) bs.Freeze();
            return bs;
        }
        catch { return null; }
        finally
        {
            if (memDc != IntPtr.Zero && oldObj != IntPtr.Zero) SelectObject(memDc, oldObj);
            if (hBmp != IntPtr.Zero) DeleteObject(hBmp);
            if (memDc != IntPtr.Zero) DeleteDC(memDc);
            if (screenDc != IntPtr.Zero) ReleaseDC(IntPtr.Zero, screenDc);
        }
    }
}
#endif
