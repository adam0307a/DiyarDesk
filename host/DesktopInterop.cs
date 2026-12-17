using System;
using System.Diagnostics;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;
using Microsoft.Win32;

struct DesktopIcon
{
    public Native.RECT Rect;
    public string Name;
}

struct MoveIconTarget
{
    public int Index, X, Y;
    public string Name;
}

struct HomeIconInfo
{
    public Native.RECT Rect;
    public Native.POINT Pos;
    public string Name;
}

// 通过桌面 ListView 的跨进程消息读取图标矩形与名称（图标 + 文字，物理像素，屏幕坐标），并支持在轨道主题中临时移动图标位置
class IconReader : IDisposable
{
    const int AllocBytes = 1024;
    const int TextOffset = 128;
    const int MaxTextChars = 260;
    const int LvmGetItemPosition = 0x1010;
    const int LvmSetItemPosition32 = 0x1031;
    const int LvmSetExtendedListViewStyle = 0x1036;
    const int LvmGetExtendedListViewStyle = 0x1037;
    const uint LvsExSnapToGrid = 0x00080000;
    const int LvsAutoArrange = 0x0100;

    readonly object sync = new object();
    readonly object moveLock = new object();
    readonly AutoResetEvent moveSignal = new AutoResetEvent(false);
    readonly Dictionary<int, Native.POINT> lastMovedPts = new Dictionary<int, Native.POINT>();
    readonly ShellIconReader shellReader = new ShellIconReader();
    IntPtr listView, proc, mem;
    bool orbitalActive, snapGridWasOn, snapGridDisabled, autoArrangeWasOn, autoArrangeDisabled;
    List<HomeIconInfo> homeIcons;
    Thread moveWorker;
    List<MoveIconTarget> pendingTargets;
    Rectangle pendingScreen, pendingWorkArea;
    bool hasPendingMove, workerStopping;
    int moveEpoch, pendingEpoch;

    public int CurrentMoveEpoch
    {
        get { return Thread.VolatileRead(ref moveEpoch); }
    }

    public static IntPtr FindListView()
    {
        IntPtr defView = IntPtr.Zero;
        IntPtr progman = Native.FindWindow("Progman", null);
        if (progman != IntPtr.Zero) defView = Native.FindWindowEx(progman, IntPtr.Zero, "SHELLDLL_DefView", null);
        if (defView == IntPtr.Zero)
        {
            Native.EnumWindows(delegate(IntPtr h, IntPtr l)
            {
                IntPtr d = Native.FindWindowEx(h, IntPtr.Zero, "SHELLDLL_DefView", null);
                if (d != IntPtr.Zero) { defView = d; return false; }
                return true;
            }, IntPtr.Zero);
        }
        return defView == IntPtr.Zero ? IntPtr.Zero : Native.FindWindowEx(defView, IntPtr.Zero, "SysListView32", null);
    }

    bool Open()
    {
        Close();
        listView = FindListView();
        if (listView == IntPtr.Zero) return false;
        uint pid;
        Native.GetWindowThreadProcessId(listView, out pid);
        proc = Native.OpenProcess(0x0008 | 0x0010 | 0x0020, false, pid);   // VM_OPERATION | VM_READ | VM_WRITE
        if (proc == IntPtr.Zero) return false;
        mem = Native.VirtualAllocEx(proc, IntPtr.Zero, new IntPtr(AllocBytes), 0x1000 | 0x2000, 0x04);
        return mem != IntPtr.Zero;
    }

    string ReadItemText(int index, IntPtr textPtr, byte[] buf)
    {
        var lv = new Native.LVITEMW();
        lv.mask = 0x0001;                                // LVIF_TEXT
        lv.iItem = index;
        lv.iSubItem = 0;
        lv.pszText = textPtr;
        lv.cchTextMax = MaxTextChars;
        IntPtr n;
        if (!Native.WriteProcessMemory(proc, mem, ref lv, Marshal.SizeOf(typeof(Native.LVITEMW)), out n)) return "";
        int len = (int)Native.SendMessage(listView, 0x1073 /* LVM_GETITEMTEXTW */, new IntPtr(index), mem);
        if (len <= 0) return "";
        if (len >= MaxTextChars) len = MaxTextChars - 1;
        int bytes = len * 2;
        if (!Native.ReadProcessMemory(proc, textPtr, buf, bytes, out n)) return "";
        int got = Math.Min(bytes, (int)n);
        int end = got - (got % 2);
        for (int j = 0; j + 1 < end; j += 2)
        {
            if (buf[j] == 0 && buf[j + 1] == 0) { end = j; break; }
        }
        return end <= 0 ? "" : Encoding.Unicode.GetString(buf, 0, end);
    }

    bool ReadLiveItemRectAndName(int index, Native.POINT origin, IntPtr textPtr, byte[] textBuf, out Native.RECT rect, out string name)
    {
        rect = new Native.RECT();
        name = "";
        IntPtr n;
        if (!Native.WriteProcessMemory(proc, mem, ref rect, 16, out n)) return false;
        Native.SendMessage(listView, 0x100E /* LVM_GETITEMRECT */, new IntPtr(index), mem);
        if (!Native.ReadProcessMemory(proc, mem, out rect, 16, out n)) return false;
        rect.Left += origin.X; rect.Right += origin.X; rect.Top += origin.Y; rect.Bottom += origin.Y;
        name = ReadItemText(index, textPtr, textBuf);
        return true;
    }

    bool CaptureHomeIcons()
    {
        if (listView == IntPtr.Zero || mem == IntPtr.Zero || !Native.IsWindow(listView)) { if (!Open()) return false; }
        if (!Native.IsWindowVisible(listView)) return false;
        int count = (int)Native.SendMessage(listView, 0x1004 /* LVM_GETITEMCOUNT */, IntPtr.Zero, IntPtr.Zero);
        if (count <= 0) return false;
        var origin = new Native.POINT();
        Native.ClientToScreen(listView, ref origin);
        IntPtr textPtr = new IntPtr(mem.ToInt64() + TextOffset);
        var textBuf = new byte[MaxTextChars * 2];
        var captured = new List<HomeIconInfo>(count);
        for (int i = 0; i < count; i++)
        {
            Native.RECT r;
            string name;
            if (!ReadLiveItemRectAndName(i, origin, textPtr, textBuf, out r, out name)) { Close(); return false; }
            var pos = new Native.POINT();
            IntPtr n;
            Native.SendMessage(listView, LvmGetItemPosition, new IntPtr(i), mem);
            if (!Native.ReadProcessMemory(proc, mem, out pos, 8, out n)) { Close(); return false; }
            captured.Add(new HomeIconInfo { Rect = r, Pos = pos, Name = name });
        }
        homeIcons = captured;
        uint exStyle = (uint)Native.SendMessage(listView, LvmGetExtendedListViewStyle, IntPtr.Zero, IntPtr.Zero).ToInt64();
        snapGridWasOn = (exStyle & LvsExSnapToGrid) != 0;
        if (snapGridWasOn)
        {
            IntPtr res;
            Native.SendMessageTimeout(listView, LvmSetExtendedListViewStyle, new IntPtr(unchecked((int)LvsExSnapToGrid)), IntPtr.Zero, 0x0002, 40, out res);
            snapGridDisabled = true;
        }
        int style = Native.GetWindowLong(listView, Native.GWL_STYLE);
        autoArrangeWasOn = (style & LvsAutoArrange) != 0;
        if (autoArrangeWasOn)
        {
            Native.SetWindowLong(listView, Native.GWL_STYLE, style & ~LvsAutoArrange);
            autoArrangeDisabled = true;
        }
        orbitalActive = true;
        lastMovedPts.Clear();
        return true;
    }

    public void QueueMoveIcons(List<MoveIconTarget> targets, Rectangle screen, Rectangle workArea, int expectedEpoch)
    {
        if (targets == null || targets.Count == 0) return;
        lock (moveLock)
        {
            if (workerStopping || expectedEpoch != moveEpoch) return;
            if (moveWorker == null)
            {
                moveWorker = new Thread(MoveWorkerLoop);
                moveWorker.IsBackground = true;
                moveWorker.Name = "DesklandIconMover";
                moveWorker.Start();
            }
            pendingTargets = targets;
            pendingScreen = screen;
            pendingWorkArea = workArea;
            pendingEpoch = expectedEpoch;
            hasPendingMove = true;
        }
        try { moveSignal.Set(); } catch { }
    }

    void MoveWorkerLoop()
    {
        while (true)
        {
            try { moveSignal.WaitOne(); }
            catch { break; }
            List<MoveIconTarget> targets;
            Rectangle scr, wa;
            int epoch;
            lock (moveLock)
            {
                if (workerStopping) break;
                if (!hasPendingMove) continue;
                targets = pendingTargets;
                scr = pendingScreen;
                wa = pendingWorkArea;
                epoch = pendingEpoch;
                hasPendingMove = false;
                pendingTargets = null;
            }
            if (targets != null && targets.Count > 0 && epoch == Thread.VolatileRead(ref moveEpoch))
            {
                try { ApplyMoveIconsSync(targets, scr, wa, epoch); }
                catch { }
            }
        }
    }

    void ApplyMoveIconsSync(List<MoveIconTarget> targets, Rectangle screen, Rectangle workingArea, int expectedEpoch)
    {
        if (targets == null || targets.Count == 0) return;
        if (expectedEpoch != Thread.VolatileRead(ref moveEpoch)) return;
        // 用户正在拖拽 / 按住鼠标或右键菜单打开时让出控制权，避免打断原生桌面操作
        if ((Native.GetAsyncKeyState(0x01) & 0x8000) != 0 || (Native.GetAsyncKeyState(0x02) & 0x8000) != 0) return;
        if (Native.FindWindow("#32768", null) != IntPtr.Zero) return;

        lock (sync)
        {
            if (expectedEpoch != Thread.VolatileRead(ref moveEpoch)) return;
            if (listView == IntPtr.Zero || mem == IntPtr.Zero || !Native.IsWindow(listView)) { if (!Open()) return; }
            if (!Native.IsWindowVisible(listView)) return;
            if (!orbitalActive || homeIcons == null)
            {
                if (!CaptureHomeIcons()) return;
            }
            int liveCount = (int)Native.SendMessage(listView, 0x1004 /* LVM_GETITEMCOUNT */, IntPtr.Zero, IntPtr.Zero);
            if (liveCount != homeIcons.Count)
            {
                ResetOrbitalPositionsLocked();
                return;
            }

            var origin = new Native.POINT();
            Native.ClientToScreen(listView, ref origin);
            Rectangle clampArea = workingArea;
            if (!clampArea.IntersectsWith(screen)) clampArea = screen;

            for (int i = 0; i < targets.Count; i++)
            {
                MoveIconTarget t = targets[i];
                int idx = t.Index;
                if (!string.IsNullOrEmpty(t.Name) &&
                    (idx < 0 || idx >= homeIcons.Count || !string.Equals(homeIcons[idx].Name, t.Name, StringComparison.Ordinal)))
                {
                    idx = -1;
                    for (int hIdx = 0; hIdx < homeIcons.Count; hIdx++)
                    {
                        if (string.Equals(homeIcons[hIdx].Name, t.Name, StringComparison.Ordinal))
                        {
                            idx = hIdx;
                            break;
                        }
                    }
                }
                if (idx < 0 || idx >= homeIcons.Count) continue;
                HomeIconInfo home = homeIcons[idx];
                int w = Math.Max(48, home.Rect.Right - home.Rect.Left);
                int h = Math.Max(48, home.Rect.Bottom - home.Rect.Top);
                int halfW = w / 2, halfH = h / 2;
                int minX = clampArea.Left + halfW;
                int maxX = Math.Max(minX, clampArea.Right - halfW);
                int minY = clampArea.Top + halfH;
                int maxY = Math.Max(minY, clampArea.Bottom - halfH);

                int targetScreenX = Math.Max(minX, Math.Min(maxX, screen.X + t.X));
                int targetScreenY = Math.Max(minY, Math.Min(maxY, screen.Y + t.Y));

                int homeCxScreen = (home.Rect.Left + home.Rect.Right) / 2;
                int homeCyScreen = (home.Rect.Top + home.Rect.Bottom) / 2;
                int homePosScreenX = home.Pos.X + origin.X;
                int homePosScreenY = home.Pos.Y + origin.Y;
                int centerOffsetX = homeCxScreen - homePosScreenX;
                int centerOffsetY = homeCyScreen - homePosScreenY;

                var pt = new Native.POINT();
                pt.X = (targetScreenX - origin.X) - centerOffsetX;
                pt.Y = (targetScreenY - origin.Y) - centerOffsetY;

                Native.POINT prev;
                if (lastMovedPts.TryGetValue(idx, out prev) && prev.X == pt.X && prev.Y == pt.Y) continue;

                IntPtr n, res;
                if (!Native.WriteProcessMemory(proc, mem, ref pt, 8, out n))
                {
                    orbitalActive = false; homeIcons = null; snapGridDisabled = false; autoArrangeDisabled = false;
                    lastMovedPts.Clear();
                    Close();
                    return;
                }
                Native.SendMessageTimeout(listView, LvmSetItemPosition32, new IntPtr(idx), mem, 0x0002, 40, out res);
                lastMovedPts[idx] = pt;
            }
        }
    }

    public void ResetOrbitalPositions()
    {
        lock (moveLock)
        {
            moveEpoch++;
            hasPendingMove = false;
            pendingTargets = null;
        }
        lock (sync)
        {
            ResetOrbitalPositionsLocked();
        }
    }

    void ResetOrbitalPositionsLocked()
    {
        if (!orbitalActive && !snapGridDisabled && !autoArrangeDisabled && homeIcons == null) return;
        if (listView != IntPtr.Zero && mem != IntPtr.Zero && Native.IsWindow(listView))
        {
            IntPtr res;
            if (homeIcons != null)
            {
                int liveCount = (int)Native.SendMessage(listView, 0x1004 /* LVM_GETITEMCOUNT */, IntPtr.Zero, IntPtr.Zero);
                int nItems = Math.Min(liveCount, homeIcons.Count);
                for (int i = 0; i < nItems; i++)
                {
                    Native.POINT pt = homeIcons[i].Pos;
                    IntPtr n;
                    if (!Native.WriteProcessMemory(proc, mem, ref pt, 8, out n)) break;
                    Native.SendMessageTimeout(listView, LvmSetItemPosition32, new IntPtr(i), mem, 0x0002, 40, out res);
                }
            }
            if (snapGridDisabled)
            {
                Native.SendMessageTimeout(listView, LvmSetExtendedListViewStyle,
                    new IntPtr(unchecked((int)LvsExSnapToGrid)),
                    snapGridWasOn ? new IntPtr(unchecked((int)LvsExSnapToGrid)) : IntPtr.Zero,
                    0x0002, 40, out res);
            }
            if (autoArrangeDisabled)
            {
                int style = Native.GetWindowLong(listView, Native.GWL_STYLE);
                Native.SetWindowLong(listView, Native.GWL_STYLE, autoArrangeWasOn ? (style | LvsAutoArrange) : (style & ~LvsAutoArrange));
            }
        }
        orbitalActive = false;
        snapGridDisabled = false;
        snapGridWasOn = false;
        autoArrangeDisabled = false;
        autoArrangeWasOn = false;
        homeIcons = null;
        lastMovedPts.Clear();
    }

    public List<DesktopIcon> Read(out bool visible)
    {
        lock (sync)
        {
            visible = false;
            if (!orbitalActive)
            {
                IntPtr lv = (listView != IntPtr.Zero && Native.IsWindow(listView)) ? listView : FindListView();
                if (lv == IntPtr.Zero) return null;
                listView = lv;
                visible = Native.IsWindowVisible(lv);
                if (!visible) return new List<DesktopIcon>();
                List<DesktopIcon> comIcons;
                if (shellReader.TryRead(lv, out comIcons)) return comIcons;
            }
            if (listView == IntPtr.Zero || mem == IntPtr.Zero || !Native.IsWindow(listView)) { if (!Open()) return null; }
            visible = Native.IsWindowVisible(listView);
            var result = new List<DesktopIcon>();
            if (!visible)
            {
                if (orbitalActive) ResetOrbitalPositionsLocked();
                return result;                   // 用户隐藏了桌面图标 → 全是海
            }
            int count = (int)Native.SendMessage(listView, 0x1004 /* LVM_GETITEMCOUNT */, IntPtr.Zero, IntPtr.Zero);
            if (orbitalActive && homeIcons != null)
            {
                if (count == homeIcons.Count)
                {
                    IntPtr tp = new IntPtr(mem.ToInt64() + TextOffset);
                    var tb = new byte[MaxTextChars * 2];
                    bool namesMatch = true;
                    for (int i = 0; i < count; i++)
                    {
                        if (!string.Equals(ReadItemText(i, tp, tb), homeIcons[i].Name, StringComparison.Ordinal))
                        {
                            namesMatch = false;
                            break;
                        }
                    }
                    if (namesMatch)
                    {
                        for (int i = 0; i < homeIcons.Count; i++)
                            result.Add(new DesktopIcon { Rect = homeIcons[i].Rect, Name = homeIcons[i].Name });
                        return result;
                    }
                }
                ResetOrbitalPositionsLocked();
            }
            var origin = new Native.POINT();
            Native.ClientToScreen(listView, ref origin);
            IntPtr textPtr = new IntPtr(mem.ToInt64() + TextOffset);
            var textBuf = new byte[MaxTextChars * 2];
            for (int i = 0; i < count; i++)
            {
                Native.RECT r;                 // Left = LVIR_BOUNDS（0）：图标 + 文字的整体范围
                string name;
                if (!ReadLiveItemRectAndName(i, origin, textPtr, textBuf, out r, out name)) { Close(); return null; }
                var item = new DesktopIcon();
                item.Rect = r;
                item.Name = name;
                result.Add(item);
            }
            return result;
        }
    }

    void Close()
    {
        if (mem != IntPtr.Zero && proc != IntPtr.Zero) Native.VirtualFreeEx(proc, mem, IntPtr.Zero, 0x8000);
        if (proc != IntPtr.Zero) Native.CloseHandle(proc);
        mem = proc = IntPtr.Zero;
    }

    public void Dispose()
    {
        Thread worker;
        lock (moveLock)
        {
            workerStopping = true;
            hasPendingMove = false;
            pendingTargets = null;
            worker = moveWorker;
            moveWorker = null;
        }
        try { moveSignal.Set(); } catch { }
        if (worker != null && worker.IsAlive)
        {
            try { worker.Join(300); } catch { }
        }
        ResetOrbitalPositions();
        lock (sync) { Close(); shellReader.Dispose(); }
        try { moveSignal.Close(); } catch { }
    }
}

static class VirtualDesktopHelper
{
    [ComImport]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    [Guid("a5cd92ff-29be-454c-8d04-d82879fb3f1b")]
    interface IVirtualDesktopManager
    {
        [PreserveSig]
        int IsWindowOnCurrentVirtualDesktop(IntPtr topLevelWindow, [MarshalAs(UnmanagedType.Bool)] out bool onCurrentDesktop);
        [PreserveSig]
        int GetWindowDesktopId(IntPtr topLevelWindow, out Guid desktopId);
        [PreserveSig]
        int MoveWindowToDesktop(IntPtr topLevelWindow, [In] ref Guid desktopId);
    }

    static readonly Guid ClsidVirtualDesktopManager = new Guid("aa509086-5ca9-4c25-8f95-589d3c07b48a");
    static IVirtualDesktopManager manager;
    static bool managerInitTried;

    static IVirtualDesktopManager GetManager()
    {
        if (managerInitTried) return manager;
        managerInitTried = true;
        try
        {
            Type t = Type.GetTypeFromCLSID(ClsidVirtualDesktopManager, false);
            if (t != null) manager = Activator.CreateInstance(t) as IVirtualDesktopManager;
        }
        catch { manager = null; }
        return manager;
    }

    public static Guid GetCurrentDesktopGuid()
    {
        try
        {
            using (RegistryKey rk = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\VirtualDesktops"))
            {
                if (rk != null)
                {
                    byte[] b = rk.GetValue("CurrentVirtualDesktop") as byte[];
                    if (b != null && b.Length == 16) return new Guid(b);
                }
            }
        }
        catch { }
        try
        {
            int sid = Process.GetCurrentProcess().SessionId;
            using (RegistryKey rk = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\SessionInfo\" + sid + @"\VirtualDesktops"))
            {
                if (rk != null)
                {
                    byte[] b = rk.GetValue("CurrentVirtualDesktop") as byte[];
                    if (b != null && b.Length == 16) return new Guid(b);
                }
            }
        }
        catch { }
        return Guid.Empty;
    }

    public static bool IsWindowOnCurrentDesktop(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return true;
        IVirtualDesktopManager m = GetManager();
        if (m == null) return true;
        try
        {
            bool onCur;
            int hr = m.IsWindowOnCurrentVirtualDesktop(hwnd, out onCur);
            return hr == 0 ? onCur : true;
        }
        catch { return true; }
    }

    public static bool MoveToCurrentDesktop(IntPtr hwnd, Guid desktopId)
    {
        if (hwnd == IntPtr.Zero) return false;
        if (desktopId == Guid.Empty) desktopId = GetCurrentDesktopGuid();
        if (desktopId == Guid.Empty) return false;
        IVirtualDesktopManager m = GetManager();
        if (m == null) return false;
        try
        {
            return m.MoveWindowToDesktop(hwnd, ref desktopId) == 0;
        }
        catch { return false; }
    }
}

static class Native
{
    public const int GWL_STYLE = -16, GWL_EXSTYLE = -20, WS_EX_LAYERED = 0x00080000, WS_EX_NOREDIRECTIONBITMAP = 0x00200000;
    public const int WS_EX_TOOLWINDOW = 0x00000080, WS_EX_APPWINDOW = 0x00040000, WS_EX_NOACTIVATE = 0x08000000;
    public const uint LWA_ALPHA = 0x2, SWP_NOSIZE = 0x0001, SWP_NOMOVE = 0x0002, SWP_NOZORDER = 0x0004;
    public const int DWMWA_CLOAKED = 14;
    public const uint EVENT_SYSTEM_DESKTOPSWITCH = 0x0020, EVENT_OBJECT_CLOAKED = 0x8017, EVENT_OBJECT_UNCLOAKED = 0x8018;
    public const int SM_REMOTESESSION = 0x1000;
    public const uint SPI_GETCLIENTAREAANIMATION = 0x1042;
    [StructLayout(LayoutKind.Sequential)]
    public struct SYSTEM_POWER_STATUS
    {
        public byte ACLineStatus;
        public byte BatteryFlag;
        public byte BatteryLifePercent;
        public byte SystemStatusFlag;
        public int BatteryLifeTime;
        public int BatteryFullLifeTime;
    }
    [DllImport("user32.dll")] public static extern int GetSystemMetrics(int nIndex);
    [DllImport("user32.dll", SetLastError = true)] public static extern bool SystemParametersInfo(uint uiAction, uint uiParam, out bool pvParam, uint fWinIni);
    [DllImport("kernel32.dll")] public static extern bool GetSystemPowerStatus(out SYSTEM_POWER_STATUS status);
    public const uint MOD_ALT = 0x1, MOD_CONTROL = 0x2, MOD_SHIFT = 0x4, MOD_NOREPEAT = 0x4000;
    public const int SW_SHOW = 5, SW_RESTORE = 9;
    [DllImport("user32.dll")] public static extern bool RegisterHotKey(IntPtr h, int id, uint modifiers, uint vk);
    [DllImport("dwmapi.dll")] public static extern int DwmSetWindowAttribute(IntPtr h, int attr, ref int val, int size);
    [DllImport("user32.dll")] public static extern bool UnregisterHotKey(IntPtr h, int id);
    [DllImport("user32.dll")] public static extern bool AllowSetForegroundWindow(int pid);
    [DllImport("user32.dll")] public static extern uint GetDpiForSystem();
    [DllImport("wtsapi32.dll", CharSet = CharSet.Unicode)] public static extern bool WTSQuerySessionInformation(IntPtr server, int session, int infoClass, out IntPtr buffer, out int bytes);
    [DllImport("wtsapi32.dll")] public static extern void WTSFreeMemory(IntPtr p);
    public delegate void WinEventDelegate(IntPtr hook, uint ev, IntPtr hwnd, int idObject, int idChild, uint thread, uint time);
    [DllImport("user32.dll")] public static extern bool SetLayeredWindowAttributes(IntPtr h, uint key, byte alpha, uint flags);
    [DllImport("user32.dll")] public static extern IntPtr GetWindow(IntPtr h, uint cmd);
    [DllImport("user32.dll")] public static extern IntPtr SetWinEventHook(uint min, uint max, IntPtr mod, WinEventDelegate proc, uint pid, uint tid, uint flags);
    [DllImport("user32.dll")] public static extern bool UnhookWinEvent(IntPtr hook);
    public const int WS_CHILD = 0x40000000, WS_VISIBLE = 0x10000000, WS_POPUP = unchecked((int)0x80000000);
    public const int WS_CAPTION = 0x00C00000, WS_THICKFRAME = 0x00040000;
    public const uint SWP_NOACTIVATE = 0x0010, SWP_SHOWWINDOW = 0x0040, SWP_FRAMECHANGED = 0x0020;
    public const int WH_KEYBOARD_LL = 13, WH_MOUSE_LL = 14, WM_MOUSEMOVE = 0x0200, WM_LBUTTONDOWN = 0x0201, WM_LBUTTONUP = 0x0202, WM_RBUTTONDOWN = 0x0204;
    public const int WM_KEYDOWN = 0x0100, WM_KEYUP = 0x0101, WM_SYSKEYDOWN = 0x0104, WM_SYSKEYUP = 0x0105;
    public const uint WM_QUIT = 0x0012, WM_APP_SET_KEYHOOK = 0x8001, PM_NOREMOVE = 0x0000;
    [StructLayout(LayoutKind.Sequential)] public struct MSG { public IntPtr hwnd; public uint message; public IntPtr wParam; public IntPtr lParam; public uint time; public POINT pt; }
    [DllImport("kernel32.dll")] public static extern uint GetCurrentThreadId();
    [DllImport("user32.dll")] public static extern int GetMessage(out MSG lpMsg, IntPtr hWnd, uint wMsgFilterMin, uint wMsgFilterMax);
    [DllImport("user32.dll")] public static extern bool PeekMessage(out MSG lpMsg, IntPtr hWnd, uint wMsgFilterMin, uint wMsgFilterMax, uint wRemoveMsg);
    [DllImport("user32.dll")] public static extern bool PostThreadMessage(uint idThread, uint msg, IntPtr wParam, IntPtr lParam);
    public delegate IntPtr LowLevelMouseProc(int nCode, IntPtr wParam, IntPtr lParam);
    public delegate IntPtr LowLevelKeyboardProc(int nCode, IntPtr wParam, IntPtr lParam);
    [StructLayout(LayoutKind.Sequential)] public struct MSLLHOOKSTRUCT { public POINT pt; public uint mouseData, flags, time; public IntPtr dwExtraInfo; }
    [StructLayout(LayoutKind.Sequential)] public struct KBDLLHOOKSTRUCT { public uint vkCode, scanCode, flags, time; public IntPtr dwExtraInfo; }
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr GetModuleHandle(string lpModuleName);
    [DllImport("user32.dll", SetLastError = true)] public static extern IntPtr SetWindowsHookEx(int idHook, LowLevelMouseProc lpfn, IntPtr hMod, uint dwThreadId);
    [DllImport("user32.dll", SetLastError = true)] public static extern IntPtr SetWindowsHookEx(int idHook, LowLevelKeyboardProc lpfn, IntPtr hMod, uint dwThreadId);
    [DllImport("user32.dll")] public static extern short GetKeyState(int nVirtKey);
    [DllImport("user32.dll")] public static extern IntPtr GetKeyboardLayout(uint idThread);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int ToUnicodeEx(uint wVirtKey, uint wScanCode, byte[] lpKeyState, [Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pwszBuff, int cchBuff, uint wFlags, IntPtr dwhkl);
    [DllImport("user32.dll")] public static extern bool UnhookWindowsHookEx(IntPtr hhk);
    [DllImport("user32.dll")] public static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] public static extern IntPtr WindowFromPoint(POINT pt);
    [DllImport("user32.dll")] public static extern IntPtr GetParent(IntPtr h);
    [DllImport("user32.dll")] public static extern bool IsChild(IntPtr parent, IntPtr child);

    [StructLayout(LayoutKind.Sequential)] public struct RECT { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] public struct POINT { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] public struct LVITEMW
    {
        public uint mask;
        public int iItem, iSubItem;
        public uint state, stateMask;
        public IntPtr pszText;
        public int cchTextMax, iImage;
        public IntPtr lParam;
        public int iGroupId;
        public uint cColumns;
        public IntPtr puColumns;
        public IntPtr piColFmt;
        public int iGroup;
    }
    public delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

    [DllImport("user32.dll")] public static extern bool SetProcessDpiAwarenessContext(IntPtr value);
    [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr FindWindow(string cls, string title);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string cls, string title);
    [DllImport("user32.dll")] public static extern bool EnumWindows(EnumWindowsProc cb, IntPtr lParam);
    [DllImport("user32.dll")] public static extern IntPtr SendMessageTimeout(IntPtr h, uint msg, IntPtr w, IntPtr l, uint flags, uint timeout, out IntPtr result);
    [DllImport("user32.dll")] public static extern IntPtr SendMessage(IntPtr h, uint msg, IntPtr w, IntPtr l);
    [DllImport("user32.dll")] public static extern IntPtr SetParent(IntPtr child, IntPtr parent);
    [DllImport("user32.dll")] public static extern int GetWindowLong(IntPtr h, int index);
    [DllImport("user32.dll")] public static extern int SetWindowLong(IntPtr h, int index, int value);
    [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);
    [DllImport("user32.dll")] public static extern bool ScreenToClient(IntPtr h, ref POINT p);
    [DllImport("user32.dll")] public static extern bool ClientToScreen(IntPtr h, ref POINT p);
    [DllImport("user32.dll")] public static extern bool IsWindow(IntPtr h);
    [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")] public static extern bool IsIconic(IntPtr h);
    [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr h, int cmd);
    [DllImport("user32.dll")] public static extern bool IsZoomed(IntPtr h);
    [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetClassName(IntPtr h, StringBuilder sb, int max);
    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out RECT r);
    [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("user32.dll")] public static extern bool RedrawWindow(IntPtr h, IntPtr rect, IntPtr rgn, uint flags);
    [DllImport("user32.dll")] public static extern short GetAsyncKeyState(int vKey);
    [DllImport("dwmapi.dll")] public static extern int DwmGetWindowAttribute(IntPtr h, int attribute, out int value, int size);
    [DllImport("dwmapi.dll")] public static extern int DwmGetWindowAttribute(IntPtr h, int attribute, out RECT value, int size);
    [DllImport("kernel32.dll")] public static extern IntPtr OpenProcess(uint access, bool inherit, uint pid);
    [DllImport("kernel32.dll")] public static extern bool CloseHandle(IntPtr h);
    [DllImport("kernel32.dll")] public static extern IntPtr VirtualAllocEx(IntPtr proc, IntPtr addr, IntPtr size, uint type, uint protect);
    [DllImport("kernel32.dll")] public static extern bool VirtualFreeEx(IntPtr proc, IntPtr addr, IntPtr size, uint type);
    [DllImport("kernel32.dll")] public static extern bool WriteProcessMemory(IntPtr proc, IntPtr addr, ref RECT buf, int size, out IntPtr written);
    [DllImport("kernel32.dll")] public static extern bool WriteProcessMemory(IntPtr proc, IntPtr addr, ref POINT buf, int size, out IntPtr written);
    [DllImport("kernel32.dll")] public static extern bool WriteProcessMemory(IntPtr proc, IntPtr addr, ref LVITEMW buf, int size, out IntPtr written);
    [DllImport("kernel32.dll")] public static extern bool ReadProcessMemory(IntPtr proc, IntPtr addr, out RECT buf, int size, out IntPtr read);
    [DllImport("kernel32.dll")] public static extern bool ReadProcessMemory(IntPtr proc, IntPtr addr, out POINT buf, int size, out IntPtr read);
    [DllImport("kernel32.dll")] public static extern bool ReadProcessMemory(IntPtr proc, IntPtr addr, [Out] byte[] buf, int size, out IntPtr read);

    public const uint TH32CS_SNAPPROCESS = 0x00000002;
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    public struct PROCESSENTRY32W
    {
        public uint dwSize;
        public uint cntUsage;
        public uint th32ProcessID;
        public IntPtr th32DefaultHeapID;
        public uint th32ModuleID;
        public uint cntThreads;
        public uint th32ParentProcessID;
        public int pcPriClassBase;
        public uint dwFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string szExeFile;
    }
    [DllImport("kernel32.dll", SetLastError = true)] public static extern IntPtr CreateToolhelp32Snapshot(uint dwFlags, uint th32ProcessID);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] public static extern bool Process32FirstW(IntPtr hSnapshot, ref PROCESSENTRY32W lppe);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] public static extern bool Process32NextW(IntPtr hSnapshot, ref PROCESSENTRY32W lppe);
}

// Deskland Preview has its own data and instance identity; isolated profiles support installation QA.
static class InstallProfile
{
    public static readonly string Override = Environment.GetEnvironmentVariable("DESKLAND_PROFILE_DIR");
    public static readonly bool Isolated = !string.IsNullOrEmpty(Override);
    public static readonly string DataDir = Isolated ? Path.GetFullPath(Override) : Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DesklandPreview");
    public static readonly string Suffix = MakeSuffix();
    static string MakeSuffix()
    {
        if (!Isolated) return "_Preview";
        using (var hash = System.Security.Cryptography.SHA256.Create())
            return "_Preview_" + BitConverter.ToString(hash.ComputeHash(Encoding.UTF8.GetBytes(DataDir.ToUpperInvariant()))).Replace("-", "").Substring(0, 24);
    }

    // An installer may only close the instance using this exact executable path.
    public static int StopInstalled()
    {
        string[] procNames = new[] { "DiyarDesk", "Deskland" };
        for (int i = 0; i < procNames.Length; i++)
        {
            foreach (Process process in Process.GetProcessesByName(procNames[i]))
            {
                using (process)
                {
                    if (process.Id == Process.GetCurrentProcess().Id) continue;
                    try
                    {
                        if (!string.Equals(process.MainModule.FileName, Application.ExecutablePath, StringComparison.OrdinalIgnoreCase)) continue;
                        EventWaitHandle ev;
                        if (!EventWaitHandle.TryOpenExisting(Program.ExitEventName, out ev)) return 1;
                        using (ev) ev.Set();
                        if (!process.WaitForExit(10000)) return 1;
                    }
                    catch (InvalidOperationException) { }
                    catch { return 1; }
                }
            }
        }
        return 0;
    }
}
