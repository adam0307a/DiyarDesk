// Deskland · 桌面宿主（原型）
//
// 做四件事：
//   1. 把一个无边框窗口挂到桌面图标下面（壁纸层），里面用 WebView2 显示当前主题的页面（如 prototype/flat.html?wallpaper=1）
//   0. 设置窗口（prototype/settings.html）：选主题、调参数，实时同步到壁纸并保存到 settings.json；一键分享（壁纸页面画一张打好马赛克的桌面图）
//   2. 每 400ms 读取桌面图标的真实位置（桌面 ListView 的跨进程消息），有变化才发给页面
//   3. 前台窗口最大化 / 全屏时暂停动画；托盘图标可以暂停、重新载入、退出（退出后恢复原壁纸）
//   4. 资源管理器重建壁纸层时（例如按 Win+D），我们的窗口会被连带销毁 → 自动重新挂载
//
// 用 Windows 自带的 .NET Framework 编译器编译（C# 5 语法），见 build.ps1。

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

static class Program
{
    public static readonly string ExitEventName = "DesklandHost_Exit" + InstallProfile.Suffix;
    public static readonly string MenuEventName = "DesklandHost_Menu" + InstallProfile.Suffix;
    public static readonly string SettingsEventName = "DesklandHost_Settings" + InstallProfile.Suffix;
    public static bool DebugMode = !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("DESKLAND_DEBUG"));

    // 通知正在运行的实例（退出 / 弹出菜单）
    static void Signal(string name)
    {
        Native.AllowSetForegroundWindow(-1);            // 让运行中的实例能把菜单弹到最前面
        EventWaitHandle ev;
        if (EventWaitHandle.TryOpenExisting(name, out ev)) ev.Set();
    }

    static string ExtractPresetArg(string[] args)
    {
        for (int i = 0; i < args.Length; i++)
        {
            if (args[i] == "--apply-preset" && i + 1 < args.Length && !string.IsNullOrEmpty(args[i + 1]))
                return args[i + 1];
            string a = args[i] ?? "";
            if (!a.StartsWith("-") && a.EndsWith(".deskland-preset", StringComparison.OrdinalIgnoreCase) && File.Exists(a))
                return a;
        }
        return null;
    }

    [STAThread]
    static void Main(string[] args)
    {
        // DiyarDesk.exe --exit ：通知正在运行的实例正常退出（恢复原壁纸）
        // DiyarDesk.exe --menu ：让正在运行的实例在鼠标位置弹出菜单
        // DiyarDesk.exe --settings ：让正在运行的实例打开设置窗口
        if (args.Length > 0 && args[0] == "--exit") { Signal(ExitEventName); return; }
        if (args.Length > 0 && args[0] == "--menu") { Signal(MenuEventName); return; }
        if (args.Length > 0 && args[0] == "--settings") { Signal(SettingsEventName); return; }
        if (args.Length > 0 && args[0] == "--ctl") { Environment.ExitCode = IpcControlClient.Run(args); return; }
        if (args.Length > 0 && args[0] == "--exit-installed") { Environment.ExitCode = InstallProfile.StopInstalled(); return; }
        if (args.Length > 0)
        {
            string a0 = args[0].Trim().ToLowerInvariant();
            if (a0 == "/s" || a0 == "-s" || a0 == "--screensaver")
            {
                if (!Native.SetProcessDpiAwarenessContext(new IntPtr(-4))) Native.SetProcessDPIAware();
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                Settings.Load();
                string scrPageDir = Path.GetFullPath(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, @"..\..\prototype"));
                string scrPage = Themes.PageFor(scrPageDir, Settings.Theme) ?? Themes.PageFor(scrPageDir, Themes.FirstReadyBuiltIn(scrPageDir)) ?? "flat.html";
                Application.Run(new ScreenSaverForm(scrPageDir, scrPage));
                return;
            }
            if (a0.StartsWith("/p") || a0.StartsWith("-p")) return;
            if (a0.StartsWith("/c") || a0.StartsWith("-c")) { Signal(SettingsEventName); return; }
        }
        // Preview never migrates or shares the development edition's settings.                                 // 老名字（Habitat Wallpaper）下的数据目录、开机自启项搬过来
        bool fromAutostart = Array.IndexOf(args, "--autostart") >= 0;
        string startupPreset = ExtractPresetArg(args);
        if (fromAutostart) AutoStartCheck.MarkLaunched();  // 开机自启跑起来了（不管后面是不是已经在运行）
        bool created;
        var mutex = new Mutex(true, "DesklandHost_Singleton" + InstallProfile.Suffix, out created);
        if (!created)
        {
            if (!string.IsNullOrEmpty(startupPreset) && IpcControlClient.TryApplyPreset(startupPreset)) return;
            if (!fromAutostart) Signal(SettingsEventName); // 已经在运行：再次双击程序 = 打开设置（开机自启那次就悄悄退出）
            return;
        }
        // 按物理像素工作：桌面图标坐标、屏幕尺寸都是物理像素
        if (!Native.SetProcessDpiAwarenessContext(new IntPtr(-4))) Native.SetProcessDPIAware();
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        // 任何意外都写进日志，不弹框也不静默退出
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        Application.ThreadException += delegate(object s, ThreadExceptionEventArgs e) { Log.Write("未处理的异常：" + e.Exception); };
        AppDomain.CurrentDomain.UnhandledException += delegate(object s, UnhandledExceptionEventArgs e) { Log.Write("致命异常：" + e.ExceptionObject); };
        string exeDir = AppDomain.CurrentDomain.BaseDirectory;
        string pageDir = Path.GetFullPath(Path.Combine(exeDir, @"..\..\prototype"));
        // 24H2+ 的挂法：默认做 Progman 的分层子窗口（换系统壁纸时会闪一下）；
        //   --defview：挂进图标层里、图标列表之下（实验：实测画不出来）；--legacy：挂进 WorkerW（换壁纸时会被连带销毁）
        string attach = "progman";
        bool autostart = false;                           // --autostart：开机自动启动，不弹设置窗口
        for (int i = 0; i < args.Length; i++)
        {
            string a = args[i];
            if (a == "--apply-preset") { i++; continue; }
            if (a == "--legacy") attach = "legacy";
            else if (a == "--defview") attach = "defview";
            else if (a == "--autostart") autostart = true;
            else if (a == "--debug") DebugMode = true;
            else if (!a.StartsWith("--") && !a.EndsWith(".deskland-preset", StringComparison.OrdinalIgnoreCase)) pageDir = a;
        }
        WallpaperForm.AttachMode = attach;
        Application.Run(new HostContext(pageDir, !autostart, startupPreset));
        GC.KeepAlive(mutex);
    }
}

static class Log
{
    public static readonly string DataDir = InstallProfile.DataDir;
    public static readonly string FilePath = Path.Combine(DataDir, "host.log");
    const long MaxLogBytes = 2L * 1024L * 1024L;
    static readonly object Sync = new object();

    public static void Write(string msg)
    {
        try
        {
            lock (Sync)
            {
                Directory.CreateDirectory(DataDir);
                if (File.Exists(FilePath))
                {
                    var fi = new FileInfo(FilePath);
                    if (fi.Length >= MaxLogBytes)
                    {
                        string backup = FilePath + ".1";
                        if (File.Exists(backup)) File.Delete(backup);
                        File.Move(FilePath, backup);
                    }
                }
                File.AppendAllText(FilePath, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss ") + msg + "\r\n");
            }
        }
        catch { }
    }
}

static class Json
{
    static readonly JavaScriptSerializer S = new JavaScriptSerializer();
    public static object Parse(string s) { return S.DeserializeObject(s); }
    public static string Stringify(object o) { return S.Serialize(o); }
    public static Dictionary<string, object> Obj(params object[] kv)
    {
        var d = new Dictionary<string, object>();
        for (int i = 0; i + 1 < kv.Length; i += 2) d[(string)kv[i]] = kv[i + 1];
        return d;
    }
}

// 用户设置：当前主题 + 每个主题的参数（只存用户改过的，没改过的用主题默认值）
// 保存在 %LOCALAPPDATA%\Deskland\settings.json
static class Settings
{
    static readonly string FilePath = Path.Combine(Log.DataDir, "settings.json");
    static readonly string BackupPath = FilePath + ".bak";
    static readonly string TempPath = FilePath + ".tmp";
    static readonly object SaveLock = new object();
    static bool mainFileDamaged;
    public static string Theme = "papercut";
    public static string Lang = "auto";                // 界面语言："auto"（跟随系统）或 I18n.Supported 里的一种
    public static Dictionary<string, Dictionary<string, object>> Params = new Dictionary<string, Dictionary<string, object>>();
    public static List<Dictionary<string, object>> VirtualIcons = new List<Dictionary<string, object>>();
    public static object VirtualBarCollapsed = null;
    public static string VirtualBarMode = "auto";
    public static bool LowMode = false;
    public static bool DisableAutoPause = false;
    public static string DisplayMode = "primary"; // primary | independent | span | duplicate
    public static bool SolarSync = false;
    public static bool WindowAware = false;
    public static bool PlaylistEnabled = false;
    public static int PlaylistIntervalMin = 30;
    public static bool SystemBridge = false;
    public static bool PreferMpv = false;
    public static bool RustOpenGl = true;
    public static bool WelcomeDismissed = false;
    public static bool FocusRulesEnabled = false;
    public static string FocusRuleApps = "obs64.exe, blender.exe, valorant.exe, cs2.exe";
    public static string LastWebViewTheme = "";
    public static bool IconIslands = false;
    public static string TransitionStyle = "grow";
    public static double TransitionDuration = 1.25;
    public static readonly double[] ValidTransitionDurations = { 0.45, 0.85, 1.25, 1.80, 2.40 };
    public static readonly string[] ValidTransitions = { "grow", "wipe", "wave", "outer", "center", "fade", "random", "none" };

    public static double ClampTransitionDuration(double sec)
    {
        if (double.IsNaN(sec) || double.IsInfinity(sec)) return 1.25;
        return Math.Max(0.20, Math.Min(2.50, sec));
    }
    public static bool CaelestiaShell = false;
    public static string CaelestiaScheme = "caelestia";
    public static bool CaelestiaAppBar = false;
    public static bool CaelestiaHideTaskbar = false;
    public static bool CaelestiaWinKey = true;
    public static string CaelestiaWsHotkey = "alt";
    public static readonly string[] ValidCaelestiaWsHotkeys = { "alt", "altshift", "ctrlaltf", "off" };
    public static bool Ml4wShell = false;
    public static string Ml4wScheme = "ml4w";
    public static double Ml4wOpacity = 0.78;
    public static bool Ml4wBlur = true;
    public static bool Ml4wTransparentBorder = false;
    public static bool Ml4wUpdateThemeFromWallpaper = false;
    public static bool Ml4wBlueLight = false;
    public static bool Ml4wShowTopBar = true;
    public static bool Ml4wBarAutohide = false;
    public static bool Ml4wReserveTopSpace = false;
    public static bool Ml4wShowDock = true;
    public static bool Ml4wDockAutohide = false;
    public static bool Ml4wDockSmartHide = true;
    public static bool Ml4wHyprGaps = false;
    public static bool Ml4wHyprAutoTile = false;
    public static int Ml4wHyprOuterGap = 14;
    public static int Ml4wHyprInnerGap = 10;
    public static string Ml4wWsTransition = "slide";
    public static readonly string[] ValidMl4wWsTransitions = { "slide", "slidevert", "zoom", "fade", "off" };
    public static bool Ml4wBarCompact = false;
    public static string Ml4wWallpaperFolder = "";
    public static string Ml4wPinnedApps = "";
    public static bool AmbxstShell = false;
    public static string AmbxstPreset = "ambxst";
    public static string AmbxstBarPos = "top";
    public static readonly string[] ValidAmbxstBarPos = { "top", "bottom", "left", "right" };
    public static string AmbxstBarStyle = "attached";
    public static string AmbxstPillStyle = "default";
    public static bool AmbxstDockIntegrated = false;
    public static bool AmbxstShowBar = true;
    public static bool AmbxstBarAutohide = false;
    public static bool AmbxstReserveSpace = false;
    public static bool AmbxstShowDock = true;
    public static bool AmbxstDockAutohide = false;
    public static bool AmbxstDockSmartHide = true;
    public static bool AmbxstShowNotch = true;
    public static bool AmbxstNotchAutohide = true;
    public static bool AmbxstShowWidgets = false;
    public static bool AmbxstUse12h = false;
    public static bool AmbxstOled = false;
    public static bool AmbxstLight = false;
    public static bool AmbxstTint = false;
    public static double AmbxstOpacity = 0.94;
    public static bool AmbxstFocusFollowsMouse = true;

    public static int ClampMl4wOuterGap(int v)
    {
        return Math.Max(0, Math.Min(48, v));
    }

    public static int ClampMl4wInnerGap(int v)
    {
        return Math.Max(0, Math.Min(32, v));
    }

    public static double ClampMl4wOpacity(double v)
    {
        if (double.IsNaN(v) || double.IsInfinity(v)) return 0.78;
        return Math.Max(0.20, Math.Min(1.0, v));
    }

    public static List<Dictionary<string, object>> SanitizeVirtualIcons(object raw)
    {
        var result = new List<Dictionary<string, object>>();
        var arr = raw as object[];
        if (arr == null)
        {
            var lst = raw as System.Collections.ArrayList;
            if (lst != null) arr = lst.ToArray();
        }
        if (arr == null) return result;
        int limit = Math.Min(arr.Length, 64);
        for (int i = 0; i < limit; i++)
        {
            var item = arr[i] as Dictionary<string, object>;
            if (item == null) continue;
            try
            {
                int x = (int)Math.Round(Convert.ToDouble(item["x"]));
                int y = (int)Math.Round(Convert.ToDouble(item["y"]));
                int w = item.ContainsKey("w") ? Math.Max(24, Math.Min(256, (int)Math.Round(Convert.ToDouble(item["w"])))) : 76;
                int h = item.ContainsKey("h") ? Math.Max(24, Math.Min(256, (int)Math.Round(Convert.ToDouble(item["h"])))) : 86;
                string type = item.ContainsKey("type") ? item["type"] as string : "folder";
                if (type != "folder" && type != "txt" && type != "pdf" && type != "xlsx" && type != "png" && type != "zip") type = "folder";
                string name = item.ContainsKey("name") ? item["name"] as string : null;
                if (string.IsNullOrWhiteSpace(name)) name = "Yeni Klasör";
                name = name.Trim();
                if (name.Length > 48) name = name.Substring(0, 48);
                result.Add(Json.Obj("name", name, "type", type, "x", x, "y", y, "w", w, "h", h));
            }
            catch { }
        }
        return result;
    }

    static Dictionary<string, object> ReadRoot(string path)
    {
        if (!File.Exists(path)) return null;
        try
        {
            var root = Json.Parse(File.ReadAllText(path, Encoding.UTF8)) as Dictionary<string, object>;
            if (root == null) Log.Write("Settings file is empty or not a JSON object: " + path);
            return root;
        }
        catch (Exception ex)
        {
            Log.Write("Settings file could not be read (" + path + "): " + ex.Message);
            return null;
        }
    }

    // Write to a temp file, flush it to disk, then swap it in atomically.
    // A crash or power loss leaves either the old or the new settings.json, never a truncated file.
    static void WriteAtomic(string json)
    {
        lock (SaveLock)
        {
            byte[] data = new UTF8Encoding(false).GetBytes(json);
            using (var fs = new FileStream(TempPath, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                fs.Write(data, 0, data.Length);
                fs.Flush(true);
            }
            if (!File.Exists(FilePath)) File.Move(TempPath, FilePath);
            else File.Replace(TempPath, FilePath, mainFileDamaged ? null : BackupPath, true);
            mainFileDamaged = false;
        }
    }

    public static void Load()
    {
        try
        {
            var root = ReadRoot(FilePath);
            if (root == null)
            {
                mainFileDamaged = File.Exists(FilePath);
                root = ReadRoot(BackupPath);
                if (root == null) return;
                Log.Write("Settings restored from backup: " + BackupPath);
            }
            object v;
            if (root.TryGetValue("theme", out v) && v is string) Theme = (string)v;
            if (root.TryGetValue("lang", out v) && v is string) Lang = (string)v;
            if (root.TryGetValue("params", out v) && v is Dictionary<string, object>)
                foreach (var kv in (Dictionary<string, object>)v)
                {
                    var d = kv.Value as Dictionary<string, object>;
                    if (d != null) Params[kv.Key] = d;
                }
            if (root.TryGetValue("virtualIcons", out v)) VirtualIcons = SanitizeVirtualIcons(v);
            if (root.TryGetValue("virtualBarCollapsed", out v) && (v is bool || v == null)) VirtualBarCollapsed = v;
            if (root.TryGetValue("virtualBarMode", out v) && v is string)
            {
                string mode = (string)v;
                if (mode == "auto" || mode == "always" || mode == "off") VirtualBarMode = mode;
            }
            if (root.TryGetValue("lowMode", out v) && v is bool) LowMode = (bool)v;
            if (root.TryGetValue("disableAutoPause", out v) && v is bool) DisableAutoPause = (bool)v;
            if (root.TryGetValue("displayMode", out v) && v is string)
            {
                string dm = (string)v;
                if (dm == "primary" || dm == "independent" || dm == "span" || dm == "duplicate") DisplayMode = dm;
            }
            if (root.TryGetValue("solarSync", out v) && v is bool) SolarSync = (bool)v;
            if (root.TryGetValue("windowAware", out v) && v is bool) WindowAware = (bool)v;
            if (root.TryGetValue("playlistEnabled", out v) && v is bool) PlaylistEnabled = (bool)v;
            if (root.TryGetValue("playlistIntervalMin", out v) && (v is int || v is long || v is double))
            {
                int iv = Convert.ToInt32(v);
                if (iv != -1 && iv < 1) iv = 1;
                if (iv > 1440) iv = 1440;
                PlaylistIntervalMin = iv;
            }
            if (root.TryGetValue("systemBridge", out v) && v is bool) SystemBridge = (bool)v;
            if (root.TryGetValue("preferMpv", out v) && v is bool) PreferMpv = (bool)v;
            if (root.TryGetValue("rustOpenGl", out v) && v is bool) RustOpenGl = (bool)v;
            if (root.TryGetValue("welcomeDismissed", out v) && v is bool) WelcomeDismissed = (bool)v;
            if (root.TryGetValue("focusRulesEnabled", out v) && v is bool) FocusRulesEnabled = (bool)v;
            if (root.TryGetValue("focusRuleApps", out v) && v is string) FocusRuleApps = (string)v;
            if (root.TryGetValue("lastWebViewTheme", out v) && v is string) LastWebViewTheme = (string)v;
            if (root.TryGetValue("iconIslands", out v) && v is bool) IconIslands = (bool)v;
            if (root.TryGetValue("transitionStyle", out v) && v is string)
            {
                string ts = ((string)v).Trim().ToLowerInvariant();
                if (Array.IndexOf(ValidTransitions, ts) >= 0) TransitionStyle = ts;
            }
            if (root.TryGetValue("transitionDuration", out v) && v != null)
            {
                try { TransitionDuration = ClampTransitionDuration(Convert.ToDouble(v, System.Globalization.CultureInfo.InvariantCulture)); } catch { }
            }
            if (root.TryGetValue("caelestiaShell", out v) && v is bool) CaelestiaShell = (bool)v;
            if (root.TryGetValue("caelestiaScheme", out v) && v is string && !string.IsNullOrEmpty((string)v)) CaelestiaScheme = ((string)v).Trim().ToLowerInvariant();
            if (root.TryGetValue("caelestiaAppBar", out v) && v is bool) CaelestiaAppBar = (bool)v;
            if (root.TryGetValue("caelestiaHideTaskbar", out v) && v is bool) CaelestiaHideTaskbar = (bool)v;
            if (root.TryGetValue("caelestiaWinKey", out v) && v is bool) CaelestiaWinKey = (bool)v;
            if (root.TryGetValue("caelestiaWsHotkey", out v) && v is string)
            {
                string ws = ((string)v).Trim().ToLowerInvariant();
                if (Array.IndexOf(ValidCaelestiaWsHotkeys, ws) >= 0) CaelestiaWsHotkey = ws;
            }
            if (root.TryGetValue("ml4wShell", out v) && v is bool) Ml4wShell = (bool)v;
            if (root.TryGetValue("ml4wScheme", out v) && v is string && !string.IsNullOrEmpty((string)v)) Ml4wScheme = ((string)v).Trim().ToLowerInvariant();
            if (root.TryGetValue("ml4wOpacity", out v) && v != null)
            {
                try { Ml4wOpacity = ClampMl4wOpacity(Convert.ToDouble(v, System.Globalization.CultureInfo.InvariantCulture)); } catch { }
            }
            if (root.TryGetValue("ml4wBlur", out v) && v is bool) Ml4wBlur = (bool)v;
            if (root.TryGetValue("ml4wTransparentBorder", out v) && v is bool) Ml4wTransparentBorder = (bool)v;
            if (root.TryGetValue("ml4wUpdateThemeFromWallpaper", out v) && v is bool) Ml4wUpdateThemeFromWallpaper = (bool)v;
            if (root.TryGetValue("ml4wBlueLight", out v) && v is bool) Ml4wBlueLight = (bool)v;
            if (root.TryGetValue("ml4wShowTopBar", out v) && v is bool) Ml4wShowTopBar = (bool)v;
            if (root.TryGetValue("ml4wBarAutohide", out v) && v is bool) Ml4wBarAutohide = (bool)v;
            if (root.TryGetValue("ml4wReserveTopSpace", out v) && v is bool) Ml4wReserveTopSpace = (bool)v;
            if (root.TryGetValue("ml4wShowDock", out v) && v is bool) Ml4wShowDock = (bool)v;
            if (root.TryGetValue("ml4wDockAutohide", out v) && v is bool) Ml4wDockAutohide = (bool)v;
            if (root.TryGetValue("ml4wDockSmartHide", out v) && v is bool) Ml4wDockSmartHide = (bool)v;
            if (root.TryGetValue("ml4wHyprGaps", out v) && v is bool) Ml4wHyprGaps = (bool)v;
            if (root.TryGetValue("ml4wHyprAutoTile", out v) && v is bool) Ml4wHyprAutoTile = (bool)v;
            if (root.TryGetValue("ml4wHyprOuterGap", out v) && v != null)
            {
                try { Ml4wHyprOuterGap = ClampMl4wOuterGap(Convert.ToInt32(v, System.Globalization.CultureInfo.InvariantCulture)); } catch { }
            }
            if (root.TryGetValue("ml4wHyprInnerGap", out v) && v != null)
            {
                try { Ml4wHyprInnerGap = ClampMl4wInnerGap(Convert.ToInt32(v, System.Globalization.CultureInfo.InvariantCulture)); } catch { }
            }
            if (root.TryGetValue("ml4wWsTransition", out v) && v is string)
            {
                string wst = ((string)v).Trim().ToLowerInvariant();
                if (Array.IndexOf(ValidMl4wWsTransitions, wst) >= 0) Ml4wWsTransition = wst;
            }
            if (root.TryGetValue("ml4wBarCompact", out v) && v is bool) Ml4wBarCompact = (bool)v;
            if (root.TryGetValue("ml4wWallpaperFolder", out v) && v is string) Ml4wWallpaperFolder = (string)v;
            if (root.TryGetValue("ml4wPinnedApps", out v) && v is string) Ml4wPinnedApps = (string)v;
            if (root.TryGetValue("ambxstShell", out v) && v is bool) AmbxstShell = (bool)v;
            if (root.TryGetValue("ambxstPreset", out v) && v is string && !string.IsNullOrEmpty((string)v)) AmbxstPreset = ((string)v).Trim().ToLowerInvariant();
            if (root.TryGetValue("ambxstBarPos", out v) && v is string)
            {
                string bp = ((string)v).Trim().ToLowerInvariant();
                if (Array.IndexOf(ValidAmbxstBarPos, bp) >= 0) AmbxstBarPos = bp;
            }
            if (root.TryGetValue("ambxstBarStyle", out v) && v is string)
            {
                string bs = ((string)v).Trim().ToLowerInvariant();
                if (bs == "attached" || bs == "floating") AmbxstBarStyle = bs;
            }
            if (root.TryGetValue("ambxstPillStyle", out v) && v is string)
            {
                string ps = ((string)v).Trim().ToLowerInvariant();
                if (ps == "default" || ps == "squished") AmbxstPillStyle = ps;
            }
            if (root.TryGetValue("ambxstDockIntegrated", out v) && v is bool) AmbxstDockIntegrated = (bool)v;
            if (root.TryGetValue("ambxstShowBar", out v) && v is bool) AmbxstShowBar = (bool)v;
            if (root.TryGetValue("ambxstBarAutohide", out v) && v is bool) AmbxstBarAutohide = (bool)v;
            if (root.TryGetValue("ambxstReserveSpace", out v) && v is bool) AmbxstReserveSpace = (bool)v;
            if (root.TryGetValue("ambxstShowDock", out v) && v is bool) AmbxstShowDock = (bool)v;
            if (root.TryGetValue("ambxstDockAutohide", out v) && v is bool) AmbxstDockAutohide = (bool)v;
            if (root.TryGetValue("ambxstDockSmartHide", out v) && v is bool) AmbxstDockSmartHide = (bool)v;
            if (root.TryGetValue("ambxstShowNotch", out v) && v is bool) AmbxstShowNotch = (bool)v;
            if (root.TryGetValue("ambxstNotchAutohide", out v) && v is bool) AmbxstNotchAutohide = (bool)v;
            if (root.TryGetValue("ambxstShowWidgets", out v) && v is bool) AmbxstShowWidgets = (bool)v;
            if (root.TryGetValue("ambxstUse12h", out v) && v is bool) AmbxstUse12h = (bool)v;
            if (root.TryGetValue("ambxstOled", out v) && v is bool) AmbxstOled = (bool)v;
            if (root.TryGetValue("ambxstLight", out v) && v is bool) AmbxstLight = (bool)v;
            if (root.TryGetValue("ambxstTint", out v) && v is bool) AmbxstTint = (bool)v;
            if (root.TryGetValue("ambxstOpacity", out v) && v != null)
            {
                try { AmbxstOpacity = ClampMl4wOpacity(Convert.ToDouble(v, System.Globalization.CultureInfo.InvariantCulture)); } catch { }
            }
            if (root.TryGetValue("ambxstFocusFollowsMouse", out v) && v is bool) AmbxstFocusFollowsMouse = (bool)v;
            Log.Write("已读取设置：主题 " + Theme);
        }
        catch (Exception ex) { Log.Write("读取设置失败（将使用默认值）：" + ex.Message); }
    }

    public static void Save()
    {
        try
        {
            Directory.CreateDirectory(Log.DataDir);
            WriteAtomic(Json.Stringify(Json.Obj(
                "version", 1,
                "theme", Theme,
                "lang", Lang,
                "params", Params,
                "virtualIcons", VirtualIcons,
                "virtualBarCollapsed", VirtualBarCollapsed,
                "virtualBarMode", VirtualBarMode,
                "lowMode", LowMode,
                "disableAutoPause", DisableAutoPause,
                "displayMode", DisplayMode,
                "solarSync", SolarSync,
                "windowAware", WindowAware,
                "playlistEnabled", PlaylistEnabled,
                "playlistIntervalMin", PlaylistIntervalMin,
                "systemBridge", SystemBridge,
                "preferMpv", PreferMpv,
                "rustOpenGl", RustOpenGl,
                "welcomeDismissed", WelcomeDismissed,
                "focusRulesEnabled", FocusRulesEnabled,
                "focusRuleApps", FocusRuleApps,
                "lastWebViewTheme", LastWebViewTheme,
                "iconIslands", IconIslands,
                "transitionStyle", TransitionStyle,
                "transitionDuration", TransitionDuration,
                "caelestiaShell", CaelestiaShell,
                "caelestiaScheme", CaelestiaScheme,
                "caelestiaAppBar", CaelestiaAppBar,
                "caelestiaHideTaskbar", CaelestiaHideTaskbar,
                "caelestiaWinKey", CaelestiaWinKey,
                "caelestiaWsHotkey", CaelestiaWsHotkey,
                "ml4wShell", Ml4wShell,
                "ml4wScheme", Ml4wScheme,
                "ml4wOpacity", Ml4wOpacity,
                "ml4wBlur", Ml4wBlur,
                "ml4wTransparentBorder", Ml4wTransparentBorder,
                "ml4wUpdateThemeFromWallpaper", Ml4wUpdateThemeFromWallpaper,
                "ml4wBlueLight", Ml4wBlueLight,
                "ml4wShowTopBar", Ml4wShowTopBar,
                "ml4wBarAutohide", Ml4wBarAutohide,
                "ml4wReserveTopSpace", Ml4wReserveTopSpace,
                "ml4wShowDock", Ml4wShowDock,
                "ml4wDockAutohide", Ml4wDockAutohide,
                "ml4wDockSmartHide", Ml4wDockSmartHide,
                "ml4wHyprGaps", Ml4wHyprGaps,
                "ml4wHyprAutoTile", Ml4wHyprAutoTile,
                "ml4wHyprOuterGap", Ml4wHyprOuterGap,
                "ml4wHyprInnerGap", Ml4wHyprInnerGap,
                "ml4wWsTransition", Ml4wWsTransition,
                "ml4wBarCompact", Ml4wBarCompact,
                "ml4wWallpaperFolder", Ml4wWallpaperFolder,
                "ml4wPinnedApps", Ml4wPinnedApps,
                "ambxstShell", AmbxstShell,
                "ambxstPreset", AmbxstPreset,
                "ambxstBarPos", AmbxstBarPos,
                "ambxstBarStyle", AmbxstBarStyle,
                "ambxstPillStyle", AmbxstPillStyle,
                "ambxstDockIntegrated", AmbxstDockIntegrated,
                "ambxstShowBar", AmbxstShowBar,
                "ambxstBarAutohide", AmbxstBarAutohide,
                "ambxstReserveSpace", AmbxstReserveSpace,
                "ambxstShowDock", AmbxstShowDock,
                "ambxstDockAutohide", AmbxstDockAutohide,
                "ambxstDockSmartHide", AmbxstDockSmartHide,
                "ambxstShowNotch", AmbxstShowNotch,
                "ambxstNotchAutohide", AmbxstNotchAutohide,
                "ambxstShowWidgets", AmbxstShowWidgets,
                "ambxstUse12h", AmbxstUse12h,
                "ambxstOled", AmbxstOled,
                "ambxstLight", AmbxstLight,
                "ambxstTint", AmbxstTint,
                "ambxstOpacity", AmbxstOpacity,
                "ambxstFocusFollowsMouse", AmbxstFocusFollowsMouse)));
        }
        catch (Exception ex) { Log.Write("保存设置失败：" + ex.Message); }
    }

    public static Dictionary<string, object> For(string theme)
    {
        Dictionary<string, object> d;
        if (!Params.TryGetValue(theme, out d)) Params[theme] = d = new Dictionary<string, object>();
        return d;
    }
}

// 界面语言（2026-10-14）：文字表在 prototype/i18n/<语言>.json——ui 给设置页、host 给托盘菜单和提示框、themes 给主题名和参数（简体中文的主题文字就是 themes.json 本身）。
// 设置里的"语言"默认"跟随系统"：用 Windows 的界面语言；不支持的语言用英文
static class I18n
{
    // 增加语言时同步设置页 LANGS 与体验版导出的语言列表。
    public static readonly string[] Supported = { "zh-CN", "zh-TW", "en", "tr", "de", "fr", "ja", "ko" };
    public static string Code = "zh-CN", Sys = "en";     // 现在用的语言；"跟随系统"时会用的语言
    static Dictionary<string, object> curRoot, enRoot, zhRoot;
    static Dictionary<string, object> cur, en, zh;
    static Dictionary<string, object> curUi, enUi, zhUi;
    static Dictionary<string, object> curThemes, enThemes;
    static string lastPageDir;

    public static string FromCulture(System.Globalization.CultureInfo c)
    {
        string n = c.Name.ToLowerInvariant(), two = c.TwoLetterISOLanguageName;
        bool zhHant = n.StartsWith("zh") && (n.Contains("hant") || n.EndsWith("-tw") || n.EndsWith("-hk") || n.EndsWith("-mo"));
        string want = n.StartsWith("zh") ? (zhHant ? "zh-TW" : "zh-CN") : two == "pt" ? "pt-BR" : two;
        if (Array.IndexOf(Supported, want) >= 0) return want;
        return n.StartsWith("zh") ? "zh-CN" : "en";       // 繁体中文还没做：先用简体
    }

    static Dictionary<string, object> Sub(Dictionary<string, object> root, string key)
    {
        object o;
        return root != null && root.TryGetValue(key, out o) ? o as Dictionary<string, object> : null;
    }

    public static void Load(string pageDir, string setting)
    {
        lastPageDir = pageDir;
        Sys = FromCulture(System.Globalization.CultureInfo.CurrentUICulture);
        Code = Array.IndexOf(Supported, setting) >= 0 ? setting : Sys;
        zhRoot = ReadRoot(pageDir, "zh-CN");
        enRoot = ReadRoot(pageDir, "en");
        curRoot = Code == "zh-CN" ? zhRoot : Code == "en" ? enRoot : ReadRoot(pageDir, Code);
        zh = Sub(zhRoot, "host"); en = Sub(enRoot, "host"); cur = Sub(curRoot, "host");
        zhUi = Sub(zhRoot, "ui"); enUi = Sub(enRoot, "ui"); curUi = Sub(curRoot, "ui");
        enThemes = Sub(enRoot, "themes"); curThemes = Sub(curRoot, "themes");
        Log.Write("界面语言：" + Code + "（设置：" + setting + "，系统：" + Sys + "）");
    }

    static Dictionary<string, object> ReadRoot(string pageDir, string code)
    {
        try
        {
            return Json.Parse(File.ReadAllText(Path.Combine(Path.Combine(pageDir, "i18n"), code + ".json"), Encoding.UTF8)) as Dictionary<string, object>;
        }
        catch (Exception ex) { Log.Write("读取语言文件失败（" + code + "）：" + ex.Message); return null; }
    }

    public static string LangDisplayName(string code)
    {
        if (string.IsNullOrEmpty(code) || code == "auto")
        {
            string sysName = LangDisplayName(Sys);
            return Ui("langAutoWith", "name", sysName);
        }
        if (!string.IsNullOrEmpty(lastPageDir))
        {
            var r = code == "zh-CN" ? zhRoot : (code == "en" ? enRoot : (code == Code ? curRoot : ReadRoot(lastPageDir, code)));
            object n;
            if (r != null && r.TryGetValue("name", out n) && n is string && !string.IsNullOrEmpty((string)n))
                return (string)n;
        }
        return code;
    }

    static string FormatTemplate(string str, string[] kv)
    {
        for (int i = 0; i + 1 < kv.Length; i += 2) str = str.Replace("{" + kv[i] + "}", kv[i + 1]);
        return str;
    }

    // 取一句话（host 表）：当前语言 → 英文 → 简体中文；{名字} 换成后面成对给的值
    public static string T(string key, params string[] kv)
    {
        object v = null;
        bool found = (cur != null && cur.TryGetValue(key, out v)) || (en != null && en.TryGetValue(key, out v)) || (zh != null && zh.TryGetValue(key, out v));
        return FormatTemplate(found ? (v as string ?? key) : key, kv);
    }

    // 取界面文本（ui 表）：当前语言 → 英文 → 简体中文
    public static string Ui(string key, params string[] kv)
    {
        object v = null;
        bool found = (curUi != null && curUi.TryGetValue(key, out v)) || (enUi != null && enUi.TryGetValue(key, out v)) || (zhUi != null && zhUi.TryGetValue(key, out v));
        return FormatTemplate(found ? (v as string ?? key) : key, kv);
    }

    static Dictionary<string, object> ThemeEntry(Dictionary<string, object> map, string id)
    {
        object o;
        return map != null && !string.IsNullOrEmpty(id) && map.TryGetValue(id, out o) ? o as Dictionary<string, object> : null;
    }

    static string ThemeStr(string id, string field, string fallback)
    {
        if (Code == "zh-CN") return fallback ?? "";
        object v;
        var ce = ThemeEntry(curThemes, id);
        if (ce != null && ce.TryGetValue(field, out v) && v is string && !string.IsNullOrEmpty((string)v)) return (string)v;
        var ee = ThemeEntry(enThemes, id);
        if (ee != null && ee.TryGetValue(field, out v) && v is string && !string.IsNullOrEmpty((string)v)) return (string)v;
        return fallback ?? "";
    }

    public static string ThemeName(string id, string fallback) { return ThemeStr(id, "name", fallback); }
    public static string ThemeDesc(string id, string fallback) { return ThemeStr(id, "desc", fallback); }

    static object[] AsArray(object raw)
    {
        var arr = raw as object[];
        if (arr != null) return arr;
        var al = raw as System.Collections.ArrayList;
        return al != null ? al.ToArray() : null;
    }

    public static string ThemeGroup(string id, int idx, string fallback)
    {
        if (Code == "zh-CN" || idx < 0) return fallback ?? "";
        object raw;
        var ce = ThemeEntry(curThemes, id);
        if (ce != null && ce.TryGetValue("groups", out raw))
        {
            var arr = AsArray(raw);
            if (arr != null && idx < arr.Length && arr[idx] is string && !string.IsNullOrEmpty((string)arr[idx]))
                return (string)arr[idx];
        }
        var ee = ThemeEntry(enThemes, id);
        if (ee != null && ee.TryGetValue("groups", out raw))
        {
            var arr = AsArray(raw);
            if (arr != null && idx < arr.Length && arr[idx] is string && !string.IsNullOrEmpty((string)arr[idx]))
                return (string)arr[idx];
        }
        return fallback ?? "";
    }

    static Dictionary<string, object> ParamEntry(Dictionary<string, object> map, string id, string key)
    {
        var te = ThemeEntry(map, id);
        if (te == null) return null;
        object po;
        if (!te.TryGetValue("params", out po)) return null;
        var pd = po as Dictionary<string, object>;
        object ko;
        return pd != null && pd.TryGetValue(key, out ko) ? ko as Dictionary<string, object> : null;
    }

    static string ParamStr(string id, string key, string field, string fallback)
    {
        if (Code == "zh-CN") return fallback ?? "";
        object v;
        var cp = ParamEntry(curThemes, id, key);
        if (cp != null && cp.TryGetValue(field, out v) && v is string && !string.IsNullOrEmpty((string)v)) return (string)v;
        var ep = ParamEntry(enThemes, id, key);
        if (ep != null && ep.TryGetValue(field, out v) && v is string && !string.IsNullOrEmpty((string)v)) return (string)v;
        return fallback ?? "";
    }

    public static string ThemeParamLabel(string id, string key, string fallback) { return ParamStr(id, key, "label", fallback); }
    public static string ThemeParamHint(string id, string key, string fallback) { return ParamStr(id, key, "hint", fallback); }

    public static string ThemeParamOption(string id, string key, int idx, string fallback)
    {
        if (Code == "zh-CN" || idx < 0) return fallback ?? "";
        object raw;
        var cp = ParamEntry(curThemes, id, key);
        if (cp != null && cp.TryGetValue("options", out raw))
        {
            var arr = AsArray(raw);
            if (arr != null && idx < arr.Length && arr[idx] is string && !string.IsNullOrEmpty((string)arr[idx]))
                return (string)arr[idx];
        }
        var ep = ParamEntry(enThemes, id, key);
        if (ep != null && ep.TryGetValue("options", out raw))
        {
            var arr = AsArray(raw);
            if (arr != null && idx < arr.Length && arr[idx] is string && !string.IsNullOrEmpty((string)arr[idx]))
                return (string)arr[idx];
        }
        return fallback ?? "";
    }
}

// 整个程序的生命周期：托盘图标常驻；壁纸窗口没了就重新建一个
// 打开菜单的方式：托盘图标左键 / 右键、快捷键 Ctrl+Alt+H（或 --menu）
// 打开设置的方式：双击程序（没运行就先启动再打开）、双击托盘图标、菜单 → 设置…（或 --settings）
class HostContext : ApplicationContext
{
    public const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run", RunName = "DesklandPreview";
    static readonly MethodInfo ShowTrayMenu =
        typeof(NotifyIcon).GetMethod("ShowContextMenu", BindingFlags.Instance | BindingFlags.NonPublic);

    readonly string pageDir;
    readonly NotifyIcon tray;
    readonly MenuItem pauseItem, switcherItem, caelestiaItem, ml4wItem, ml4wSidebarItem, ambxstItem, ambxstDashItem, nextThemeItem, lowModeItem, rustGlItem, autoStartItem, saveIconsItem, restoreIconsItem, settingsItem, reloadItem, exitItem;
    readonly System.Windows.Forms.Timer watch;
    readonly EventWaitHandle exitEvent, menuEvent, settingsEvent;
    readonly HotkeyWindow hotkey = new HotkeyWindow();
    readonly Queue<DateTime> restarts = new Queue<DateTime>();
    WallpaperForm form, dead;
    readonly List<WallpaperForm> extraForms = new List<WallpaperForm>();
    readonly LanSyncServer lanSync = new LanSyncServer();
    readonly WinResourceWatchdog resourceWatchdog = new WinResourceWatchdog(1536, 3);
    readonly WinMpvBackend mpvBackend = new WinMpvBackend();
    readonly WinSystemBridge sysBridge = new WinSystemBridge();
    readonly System.Windows.Forms.Timer audioTimer = new System.Windows.Forms.Timer();
    bool lastAudioNonZero;
    DateTime lastSysBridgePush = DateTime.MinValue;
    int lastSmartSlot = -1;
    readonly Control uiInvoker = new Control();
    IpcControlServer ipcServer;
    SettingsForm settingsWin;
    NativeSettingsForm nativeSettingsWin;
    ThemeSwitcherOverlay themeSwitcher;
#if HAS_WPF_VIDEO
    CaelestiaShellWindow caelestiaShell;
    Ml4wShellWindow ml4wShell;
    AmbxstShellWindow ambxstShell;
#endif
    DateTime nextStart = DateTime.MaxValue, saveDue = DateTime.MaxValue;
    DateTime lastPlaylistSwitch = DateTime.UtcNow, lastEnvPush = DateTime.MinValue, lastRulePoll = DateTime.MinValue;
    readonly DateTime startupUtc = DateTime.UtcNow;
    bool startupMarkedStable;
    string lastEnvJson = "";
    readonly Random rng = new Random();
    bool manualPause, wallpaperPaused, exiting;
    string autoStartSw;                                 // 开机自启没跑起来（只在手动打开时检查）：正在运行的安全软件名（没认出来是 ""）；没问题是 null
    string lastDiagnostics;
    string updateVersion, updateUrl, updateStatus = "", updateError = "";
    double updateProgress = -1;                         // -1 = 当前阶段没有可显示的百分比

    public HostContext(string pageDir, bool showSettings, string startupPreset = null)
    {
        this.pageDir = pageDir;
        Log.Write("启动，页面目录：" + pageDir + (showSettings ? "" : "（开机自动启动）"));
        if (showSettings) autoStartSw = AutoStartCheck.Detect(IsAutoStart());
        Settings.Load();
        StartupCrashSentinel.BeginStartup(pageDir);
        I18n.Load(pageDir, Settings.Lang);
        exitEvent = new EventWaitHandle(false, EventResetMode.AutoReset, Program.ExitEventName);
        menuEvent = new EventWaitHandle(false, EventResetMode.AutoReset, Program.MenuEventName);
        settingsEvent = new EventWaitHandle(false, EventResetMode.AutoReset, Program.SettingsEventName);

        // 快捷键 Ctrl+Alt+H：菜单，Ctrl+Alt+T：tema karuseli，Ctrl+Alt+←/→：hızlı tema geçişi
        bool hotkeyOk = hotkey.Register(1, Native.MOD_CONTROL | Native.MOD_ALT | Native.MOD_NOREPEAT, Keys.H);
        bool swHotkeyOk = hotkey.Register(2, Native.MOD_CONTROL | Native.MOD_ALT | Native.MOD_NOREPEAT, Keys.T);
        bool nextHotkeyOk = hotkey.Register(3, Native.MOD_CONTROL | Native.MOD_ALT | Native.MOD_NOREPEAT, Keys.Right);
        bool prevHotkeyOk = hotkey.Register(4, Native.MOD_CONTROL | Native.MOD_ALT | Native.MOD_NOREPEAT, Keys.Left);
        bool csHotkeyOk = hotkey.Register(5, Native.MOD_CONTROL | Native.MOD_ALT | Native.MOD_NOREPEAT, Keys.C);
        bool csLaunchOk = hotkey.Register(6, Native.MOD_CONTROL | Native.MOD_ALT | Native.MOD_NOREPEAT, Keys.Space);
        bool csDashOk = hotkey.Register(7, Native.MOD_CONTROL | Native.MOD_ALT | Native.MOD_NOREPEAT, Keys.D);
        bool csSessOk = hotkey.Register(8, Native.MOD_CONTROL | Native.MOD_ALT | Native.MOD_NOREPEAT, Keys.P);
        bool csUtilOk = hotkey.Register(9, Native.MOD_CONTROL | Native.MOD_ALT | Native.MOD_NOREPEAT, Keys.U);
        bool mlToggleOk = hotkey.Register(15, Native.MOD_CONTROL | Native.MOD_ALT | Native.MOD_NOREPEAT, Keys.M);
        bool mlSideOk = hotkey.Register(16, Native.MOD_CONTROL | Native.MOD_ALT | Native.MOD_NOREPEAT, Keys.S);
        bool mlWpOk = hotkey.Register(17, Native.MOD_CONTROL | Native.MOD_ALT | Native.MOD_NOREPEAT, Keys.W);
        bool axToggleOk = hotkey.Register(18, Native.MOD_CONTROL | Native.MOD_ALT | Native.MOD_NOREPEAT, Keys.A);
        bool axNotchOk = hotkey.Register(19, Native.MOD_CONTROL | Native.MOD_ALT | Native.MOD_NOREPEAT, Keys.N);
        hotkey.PressedId += delegate(int hid)
        {
            if (hid == 1) ShowMenu();
            else if (hid == 2) ToggleThemeSwitcher();
            else if (hid == 3) StepThemeWithOsd(1);
            else if (hid == 4) StepThemeWithOsd(-1);
            else if (hid == 5) SetCaelestiaShell(!Settings.CaelestiaShell);
            else if (hid == 6) { if (Settings.AmbxstShell) OpenAmbxstPanel("launcher"); else if (Settings.Ml4wShell) OpenMl4wPanel("launcher"); else OpenCaelestiaDrawer("launcher"); }
            else if (hid == 7) { if (Settings.AmbxstShell) OpenAmbxstPanel("home"); else if (Settings.Ml4wShell) OpenMl4wPanel("dock"); else OpenCaelestiaDrawer("dashboard"); }
            else if (hid == 8) { if (Settings.AmbxstShell) OpenAmbxstPanel("power"); else if (Settings.Ml4wShell) OpenMl4wPanel("power"); else OpenCaelestiaDrawer("session"); }
            else if (hid == 9) { if (Settings.AmbxstShell) OpenAmbxstPanel("themes"); else if (Settings.Ml4wShell) OpenMl4wPanel("wallpaper"); else OpenCaelestiaDrawer("utilities"); }
            else if (hid >= 10 && hid <= 14) SwitchCaelestiaWorkspace(hid - 10);
            else if (hid == 15) SetMl4wShell(!Settings.Ml4wShell);
            else if (hid == 16) OpenMl4wPanel("sidebar");
            else if (hid == 17) OpenMl4wPanel("wallpaper");
            else if (hid == 18) SetAmbxstShell(!Settings.AmbxstShell);
            else if (hid == 19) OpenAmbxstPanel("home");
        };
        Log.Write(hotkeyOk ? "快捷键 Ctrl+Alt+H 已注册" : "快捷键 Ctrl+Alt+H 注册失败（可能被其他程序占用）");
        Log.Write("Kısayollar: Ctrl+Alt+T=" + swHotkeyOk + ", Ctrl+Alt+Right=" + nextHotkeyOk + ", Ctrl+Alt+Left=" + prevHotkeyOk
            + ", Caelestia(C/Space/D/P/U)=" + csHotkeyOk + "/" + csLaunchOk + "/" + csDashOk + "/" + csSessOk + "/" + csUtilOk
            + ", ML4W(M/S/W)=" + mlToggleOk + "/" + mlSideOk + "/" + mlWpOk
            + ", Ambxst(A/N)=" + axToggleOk + "/" + axNotchOk);

        pauseItem = new MenuItem(I18n.T("trayPause"), delegate
        {
            manualPause = !manualPause;
            pauseItem.Checked = manualPause;
            ForEachWallpaper(delegate(WallpaperForm w) { w.SetManualPause(manualPause); });
        });
        switcherItem = new MenuItem(I18n.Ui("trayThemeSwitcher"), delegate { ToggleThemeSwitcher(); });
        caelestiaItem = new MenuItem(I18n.Ui("trayCaelestiaShell"), delegate { SetCaelestiaShell(!Settings.CaelestiaShell); });
        caelestiaItem.Checked = Settings.CaelestiaShell;
        ml4wItem = new MenuItem(I18n.Ui("trayMl4wShell"), delegate { SetMl4wShell(!Settings.Ml4wShell); });
        ml4wItem.Checked = Settings.Ml4wShell;
        ml4wSidebarItem = new MenuItem(I18n.Ui("ml4wShell") + ": " + I18n.Ui("ml4wOpenSidebar") + " (Ctrl+Alt+S)", delegate { OpenMl4wPanel("sidebar"); });
        ml4wSidebarItem.Visible = Settings.Ml4wShell;
        ambxstItem = new MenuItem(I18n.Ui("trayAmbxstShell"), delegate { SetAmbxstShell(!Settings.AmbxstShell); });
        ambxstItem.Checked = Settings.AmbxstShell;
        ambxstDashItem = new MenuItem(I18n.Ui("ambxstShell") + ": " + I18n.Ui("ambxstOpenHome") + " (Ctrl+Alt+N)", delegate { OpenAmbxstPanel("home"); });
        ambxstDashItem.Visible = Settings.AmbxstShell;
#if !HAS_WPF_VIDEO
        caelestiaItem.Enabled = false;
        ml4wItem.Enabled = false;
        ml4wSidebarItem.Visible = false;
        ambxstItem.Enabled = false;
        ambxstDashItem.Visible = false;
#endif
        nextThemeItem = new MenuItem(I18n.Ui("trayNextTheme"), delegate { StepThemeWithOsd(1); });
        lowModeItem = new MenuItem(I18n.T("trayLowMode"), delegate { SetLowMode(!Settings.LowMode); });
        lowModeItem.Checked = Settings.LowMode;
        rustGlItem = new MenuItem(I18n.Ui("rustOpenGl"), delegate { SetRustOpenGl(!Settings.RustOpenGl); });
        rustGlItem.Checked = Settings.RustOpenGl && NativeGlHost.IsAvailable();
        rustGlItem.Enabled = NativeGlHost.IsAvailable();
        autoStartItem = new MenuItem(I18n.T("trayAutostart"), delegate { SetAutoStart(!autoStartItem.Checked); });
        autoStartItem.Checked = IsAutoStart();
        if (autoStartItem.Checked && AutoStartValue() != "")
        {
            try
            {
                if (CreateAutoStartShortcut())
                {
                    DeleteRunAutoStart();
                    Log.Write("开机自动启动已迁移到当前用户启动文件夹");
                }
                else if (AutoStartValue().IndexOf("--autostart") < 0)
                    using (RegistryKey k = Registry.CurrentUser.CreateSubKey(RunKey))   // 回退项缺参数时补上
                        k.SetValue(RunName, "\"" + Application.ExecutablePath + "\" --autostart");
            }
            catch (Exception ex) { Log.Write("迁移开机自动启动失败，保留原启动项：" + ex.Message); }
        }
        settingsItem = new MenuItem(I18n.T("traySettings"), delegate { OpenSettings(); });
        settingsItem.DefaultItem = true;                // 粗体：主入口
        saveIconsItem = new MenuItem(I18n.Ui("iconSnapSave"), delegate
        {
            int c; string rk, err;
            SaveIconSnapshot(out c, out rk, out err, true);
        });
        restoreIconsItem = new MenuItem(I18n.Ui("iconSnapRestore"), delegate
        {
            int r, ts; string rk, err;
            RestoreIconSnapshot(out r, out ts, out rk, out err, true);
        });
        var snapInit = DesktopIconSnapshotStore.GetStatus();
        restoreIconsItem.Enabled = snapInit.ContainsKey("hasSnapshot") && snapInit["hasSnapshot"] is bool && (bool)snapInit["hasSnapshot"];

        tray = new NotifyIcon();
        tray.Icon = AppIcon.Create();
        tray.Text = "DiyarDesk";
        tray.ContextMenu = new ContextMenu(new[] {
            settingsItem,
            switcherItem,
            caelestiaItem,
            ml4wItem,
            ml4wSidebarItem,
            ambxstItem,
            ambxstDashItem,
            pauseItem,
            nextThemeItem,
            lowModeItem,
            rustGlItem,
            reloadItem = new MenuItem(I18n.T("trayReload"), delegate { if (form != null) form.Reload(); }),
            autoStartItem,
            new MenuItem("-"),
            saveIconsItem,
            restoreIconsItem,
            new MenuItem("-"),
            exitItem = new MenuItem(I18n.T("trayExit"), delegate { Exit(); }),
        });
        tray.MouseUp += delegate(object s, MouseEventArgs e) { if (e.Button == MouseButtons.Left) ShowMenu(); };
        tray.DoubleClick += delegate { OpenSettings(); };   // 双击托盘图标：直接打开设置
        tray.Visible = true;
        ShowWelcomeOnce(hotkeyOk);

        watch = new System.Windows.Forms.Timer();
        watch.Interval = 500;
        watch.Tick += delegate { Watch(); };
        watch.Start();
        audioTimer.Interval = 50;
        audioTimer.Tick += delegate { PollAudioLevel(); };
        if (Settings.SystemBridge) audioTimer.Start();
        IntPtr _invHandle = uiInvoker.Handle;
        ipcServer = new IpcControlServer(DispatchIpc);
        ipcServer.Start();
        lanSync.HandoffReceived = delegate(Dictionary<string, object> payload)
        {
            try
            {
                if (!exiting && uiInvoker.IsHandleCreated)
                    uiInvoker.BeginInvoke((Action)delegate { ApplyLanHandoff(payload); });
            }
            catch { }
        };
        StartForm();
        if (Settings.CaelestiaShell) SetCaelestiaShell(true);
        else if (Settings.Ml4wShell) SetMl4wShell(true);
        else if (Settings.AmbxstShell) SetAmbxstShell(true);
        if (!string.IsNullOrEmpty(startupPreset))
        {
            string appliedName, applyErr;
            if (!ApplyPresetFile(startupPreset, out appliedName, out applyErr))
                Log.Write("Başlangıç reçetesi uygulanamadı: " + (applyErr ?? ""));
        }
        if (showSettings) OpenSettings();                // 用户双击程序启动：直接打开设置
    }

    // 换了界面语言：托盘菜单的文字跟着换
    void ApplyTrayTexts()
    {
        settingsItem.Text = I18n.T("traySettings");
        if (switcherItem != null) switcherItem.Text = I18n.Ui("trayThemeSwitcher");
        if (caelestiaItem != null) caelestiaItem.Text = I18n.Ui("trayCaelestiaShell");
        if (ml4wItem != null) ml4wItem.Text = I18n.Ui("trayMl4wShell");
        if (ml4wSidebarItem != null) ml4wSidebarItem.Text = I18n.Ui("ml4wShell") + ": " + I18n.Ui("ml4wOpenSidebar") + " (Ctrl+Alt+S)";
        if (ambxstItem != null) ambxstItem.Text = I18n.Ui("trayAmbxstShell");
        if (ambxstDashItem != null) ambxstDashItem.Text = I18n.Ui("ambxstShell") + ": " + I18n.Ui("ambxstOpenHome") + " (Ctrl+Alt+N)";
        pauseItem.Text = I18n.T("trayPause");
        if (nextThemeItem != null) nextThemeItem.Text = I18n.Ui("trayNextTheme");
        lowModeItem.Text = I18n.T("trayLowMode");
        if (rustGlItem != null) rustGlItem.Text = I18n.Ui("rustOpenGl");
        reloadItem.Text = I18n.T("trayReload");
        autoStartItem.Text = I18n.T("trayAutostart");
        if (saveIconsItem != null) saveIconsItem.Text = I18n.Ui("iconSnapSave");
        if (restoreIconsItem != null) restoreIconsItem.Text = I18n.Ui("iconSnapRestore");
        exitItem.Text = I18n.T("trayExit");
    }

    static string FriendlyIconSnapshotError(string err)
    {
        if (err == "autoArrange") return I18n.Ui("iconSnapAutoArrange");
        if (err == "none") return I18n.Ui("iconSnapNone");
        if (err == "unavailable" || string.IsNullOrEmpty(err)) return I18n.Ui("iconSnapUnavailable");
        return err;
    }

    public bool SaveIconSnapshot(out int count, out string resKey, out string err, bool showBalloon)
    {
        bool ok = DesktopIconSnapshotStore.SaveCurrent(out count, out resKey, out err);
        var st = DesktopIconSnapshotStore.GetStatus();
        if (restoreIconsItem != null)
            restoreIconsItem.Enabled = st.ContainsKey("hasSnapshot") && st["hasSnapshot"] is bool && (bool)st["hasSnapshot"];
        if (settingsWin != null && !settingsWin.IsDisposed)
            settingsWin.Post(Json.Stringify(Json.Obj("t", "iconSnapshotStatus", "status", st)));
        if (nativeSettingsWin != null && !nativeSettingsWin.IsDisposed)
            nativeSettingsWin.RefreshIconSnapshotButtons();
        if (ok)
        {
            Log.Write("Masaüstü ikon düzeni yedeklendi: " + count + " (" + resKey + ")");
            if (showBalloon && tray != null && tray.Visible)
            {
                string msg = I18n.Ui("iconSnapSaved", "n", count.ToString()).Replace("{res}", resKey);
                tray.ShowBalloonTip(3500, "DiyarDesk", msg, ToolTipIcon.Info);
            }
        }
        else if (showBalloon && tray != null && tray.Visible)
        {
            tray.ShowBalloonTip(4000, "DiyarDesk", FriendlyIconSnapshotError(err), ToolTipIcon.Warning);
        }
        return ok;
    }

    public bool RestoreIconSnapshot(out int restored, out int totalSaved, out string resKey, out string err, bool showBalloon)
    {
        bool ok = DesktopIconSnapshotStore.RestoreForCurrentScreen(out restored, out totalSaved, out resKey, out err);
        var st = DesktopIconSnapshotStore.GetStatus();
        if (restoreIconsItem != null)
            restoreIconsItem.Enabled = st.ContainsKey("hasSnapshot") && st["hasSnapshot"] is bool && (bool)st["hasSnapshot"];
        if (settingsWin != null && !settingsWin.IsDisposed)
            settingsWin.Post(Json.Stringify(Json.Obj("t", "iconSnapshotStatus", "status", st)));
        if (nativeSettingsWin != null && !nativeSettingsWin.IsDisposed)
            nativeSettingsWin.RefreshIconSnapshotButtons();
        if (ok)
        {
            Log.Write("Masaüstü ikonları geri yüklendi: " + restored + "/" + totalSaved + " (" + resKey + ")");
            if (showBalloon && tray != null && tray.Visible)
            {
                string msg = I18n.Ui("iconSnapRestored", "n", restored.ToString()).Replace("{res}", resKey);
                tray.ShowBalloonTip(3500, "DiyarDesk", msg, ToolTipIcon.Info);
            }
        }
        else if (showBalloon && tray != null && tray.Visible)
        {
            tray.ShowBalloonTip(4500, "DiyarDesk", FriendlyIconSnapshotError(err), ToolTipIcon.Warning);
        }
        return ok;
    }

    static void ApplyProcessPriority(bool low)
    {
        try { Process.GetCurrentProcess().PriorityClass = low ? ProcessPriorityClass.BelowNormal : ProcessPriorityClass.Normal; }
        catch { }
    }

    void ForEachWallpaper(Action<WallpaperForm> act)
    {
        if (form != null) act(form);
        for (int i = 0; i < extraForms.Count; i++)
            if (extraForms[i] != null && !extraForms[i].IsDisposed) act(extraForms[i]);
    }

    // 仅统计 DiyarDesk 自身拥有的 WebView2 进程树占用的物理内存（不计入系统其他应用）。
    static long WebView2MemBytes()
    {
        return WebViewProcessGuard.OwnWebView2MemBytes();
    }

    public static int OwnHostRamMb()
    {
        try
        {
            using (var p = Process.GetCurrentProcess())
            {
                p.Refresh();
                return (int)Math.Round(p.WorkingSet64 / 1048576.0);
            }
        }
        catch { return 0; }
    }

    public static int TotalHostRamMb()
    {
        long hostBytes = 0;
        try
        {
            using (var p = Process.GetCurrentProcess())
            {
                p.Refresh();
                hostBytes = p.WorkingSet64;
            }
        }
        catch { }
        return (int)Math.Round((hostBytes + WebView2MemBytes()) / 1048576.0);
    }

    // 释放壁纸 WebView2 后其浏览器进程异步退出，最多等 ~2 秒让内存真正回落，返回回落后的字节数。
    static long WaitWebView2Drop(long before, int timeoutMs)
    {
        int waited = 0;
        const int step = 100;
        long now = before;
        while (waited < timeoutMs)
        {
            now = WebView2MemBytes();
            if (now < before) break;
            System.Threading.Thread.Sleep(step);
            waited += step;
        }
        return now;
    }

    // 设置界面“立即释放 WebView2 内存”按钮：释放壁纸 WebView2（仅在 Rust OpenGL 激活时），
    // 测量前后内存差并回报给设置窗口展示。
    void ReleaseWebView2Memory()
    {
        long before = WebView2MemBytes();
        ForEachWallpaper(delegate(WallpaperForm w) { w.ReleaseWallpaperWebView(); });
        long after = WaitWebView2Drop(before, 2000);
        long freed = before - after;
        if (freed < 0) freed = 0;
        if (settingsWin != null)
            settingsWin.Post(Json.Stringify(Json.Obj("t", "webview2Released",
                "freedMb", Math.Round(freed / 1048576.0, 1),
                "afterMb", Math.Round(after / 1048576.0, 1))));
        Log.Write("WebView2 bellek boşaltma: ~" + Math.Round(freed / 1048576.0, 1) + " MB boşaldı");
    }

    void ShutdownExtraForms()
    {
        for (int i = 0; i < extraForms.Count; i++)
        {
            try { if (extraForms[i] != null && !extraForms[i].IsDisposed) extraForms[i].Shutdown(); } catch { }
            try { if (extraForms[i] != null) extraForms[i].Dispose(); } catch { }
        }
        extraForms.Clear();
    }

    void SyncNativeSettingsGlobals()
    {
        if (nativeSettingsWin != null && !nativeSettingsWin.IsDisposed)
            nativeSettingsWin.SyncGlobalControlsFromSettings();
    }

    void SetLowMode(bool enabled)
    {
        Settings.LowMode = enabled;
        lowModeItem.Checked = enabled;
        ApplyProcessPriority(enabled && wallpaperPaused);
        SaveSoon();
        ForEachWallpaper(delegate(WallpaperForm w) { w.SetLowMode(enabled); });
        if (settingsWin != null) settingsWin.Post(Json.Stringify(Json.Obj("t", "lowMode", "v", enabled)));
        SyncNativeSettingsGlobals();
        Log.Write(enabled ? "已开启低功耗模式（Low Mode）" : "已关闭低功耗模式");
    }

    void SetDisableAutoPause(bool enabled)
    {
        Settings.DisableAutoPause = enabled;
        SaveSoon();
        ForEachWallpaper(delegate(WallpaperForm w) { w.SetDisableAutoPause(enabled); });
        if (settingsWin != null) settingsWin.Post(Json.Stringify(Json.Obj("t", "disableAutoPause", "v", enabled)));
        SyncNativeSettingsGlobals();
        Log.Write(enabled ? "已关闭自动暂停（最大化/全屏保持运行）" : "已开启自动暂停");
    }

    void SetDisplayMode(string mode)
    {
        if (mode != "primary" && mode != "independent" && mode != "span" && mode != "duplicate") return;
        if (mode == Settings.DisplayMode) return;
        Settings.DisplayMode = mode;
        SaveSoon();
        ShutdownExtraForms();
        if (form != null)
        {
            var old = form;
            form = null;
            old.HandleDestroyed -= OnFormGone;
            try { old.Shutdown(); } catch { }
            try { old.Dispose(); } catch { }
        }
        StartForm();
        if (settingsWin != null) settingsWin.Post(Json.Stringify(Json.Obj("t", "displayMode", "v", mode)));
        SyncNativeSettingsGlobals();
        Log.Write("多屏显示模式已切换为：" + mode);
    }

    void PushEnvironment(bool force)
    {
        if (!force && (DateTime.UtcNow - lastEnvPush).TotalSeconds < 60) return;
        lastEnvPush = DateTime.UtcNow;
        string msg = EnvironmentHelper.BuildSolarMessage(Settings.SolarSync);
        if (!force && msg == lastEnvJson) return;
        lastEnvJson = msg;
        ForEachWallpaper(delegate(WallpaperForm w) { w.Post(msg); });
    }

    void SetSolarSync(bool enabled)
    {
        Settings.SolarSync = enabled;
        SaveSoon();
        PushEnvironment(true);
        if (settingsWin != null) settingsWin.Post(Json.Stringify(Json.Obj("t", "solarSync", "v", enabled)));
        SyncNativeSettingsGlobals();
        Log.Write(enabled ? "已开启昼夜节律同步（Solar Sync）" : "已关闭昼夜节律同步");
    }

    void SetWindowAware(bool enabled)
    {
        Settings.WindowAware = enabled;
        SaveSoon();
        if (settingsWin != null) settingsWin.Post(Json.Stringify(Json.Obj("t", "windowAware", "v", enabled)));
        SyncNativeSettingsGlobals();
        Log.Write(enabled ? "已开启窗口感知场景（Window-Aware）" : "已关闭窗口感知场景");
    }

    int CurrentSmartSlot()
    {
        int hr = DateTime.Now.Hour;
        if (hr >= 8 && hr < 18) return 0;
        if (hr >= 18 && hr < 22) return 1;
        return 2;
    }

    void ApplySmartDayRoutine(bool force)
    {
        int slot = CurrentSmartSlot();
        if (!force && slot == lastSmartSlot) return;
        lastSmartSlot = slot;
        string[] picks = slot == 0
            ? new[] { "material-impulse-gl", "papercut" }
            : (slot == 1 ? new[] { "istanbul", "papercut" } : new[] { "polarnight", "aurora" });
        for (int i = 0; i < picks.Length; i++)
        {
            string cand = picks[i];
            if (ThemeAllowed(cand) && (!Settings.RustOpenGl || WallpaperForm.IsNativeGlTheme(cand)))
            {
                if (!string.Equals(Settings.Theme, cand, StringComparison.OrdinalIgnoreCase))
                    SwitchThemeById(cand);
                return;
            }
        }
    }

    void SetPlaylist(bool? enabled, int? intervalMin)
    {
        if (enabled.HasValue) Settings.PlaylistEnabled = enabled.Value;
        if (intervalMin.HasValue && (intervalMin.Value == -1 || intervalMin.Value >= 1))
        {
            int iv = intervalMin.Value;
            if (iv > 1440) iv = 1440;
            Settings.PlaylistIntervalMin = iv;
        }
        lastSmartSlot = -1;
        lastPlaylistSwitch = DateTime.UtcNow;
        SaveSoon();
        if (settingsWin != null)
            settingsWin.Post(Json.Stringify(Json.Obj("t", "playlistState", "enabled", Settings.PlaylistEnabled, "intervalMin", Settings.PlaylistIntervalMin)));
        SyncNativeSettingsGlobals();
        if (Settings.PlaylistEnabled && Settings.PlaylistIntervalMin == -1)
            ApplySmartDayRoutine(true);
    }

    void SyncMpvVideo()
    {
        mpvBackend.Stop();
        if (!Settings.PreferMpv || form == null || form.IsDisposed) return;
        string vpath = WinMpvBackend.FindThemeVideo(Settings.Theme);
        if (string.IsNullOrEmpty(vpath) || string.IsNullOrEmpty(WinMpvBackend.FindMpvExe())) return;
        form.StopNativeVideo();
        var p = Settings.For(Settings.Theme);
        double spd = 1.0, bright = 1.0;
        object v;
        if (p.TryGetValue("speed", out v)) try { spd = Convert.ToDouble(v); } catch { }
        if (p.TryGetValue("brightness", out v)) try { bright = Convert.ToDouble(v); } catch { }
        mpvBackend.Start(vpath, form.Handle, spd, bright);
    }

    void PollAudioLevel()
    {
        if (exiting || form == null || manualPause || wallpaperPaused || !Settings.SystemBridge) return;
        float peak = sysBridge.SampleAudioPeak();
        bool nonZero = peak > 0.004f;
        if (nonZero || lastAudioNonZero)
        {
            lastAudioNonZero = nonZero;
            string msg = Json.Stringify(Json.Obj("t", "audioLevel", "peak", Math.Round((double)peak, 3)));
            ForEachWallpaper(delegate(WallpaperForm w) { w.Post(msg); });
        }
    }

    void SetSystemBridge(bool enabled)
    {
        Settings.SystemBridge = enabled;
        audioTimer.Enabled = enabled;
        if (!enabled && lastAudioNonZero)
        {
            lastAudioNonZero = false;
            ForEachWallpaper(delegate(WallpaperForm w) { w.Post("{\"t\":\"audioLevel\",\"peak\":0}"); });
        }
        SaveSoon();
        if (settingsWin != null && !settingsWin.IsDisposed)
            settingsWin.Post(Json.Stringify(Json.Obj("t", "systemBridge", "v", enabled)));
        SyncNativeSettingsGlobals();
        Log.Write(enabled ? "已开启本地系统/音频桥接" : "已关闭本地系统/音频桥接");
    }

    void SetPreferMpv(bool enabled)
    {
        Settings.PreferMpv = enabled;
        SaveSoon();
        string page = Themes.PageFor(pageDir, Settings.Theme);
        if (!string.IsNullOrEmpty(page) && Themes.PageExists(pageDir, page))
            ForEachWallpaper(delegate(WallpaperForm w) { w.LoadPage(page, Settings.Theme); });
        SyncMpvVideo();
        if (settingsWin != null) settingsWin.Post(Json.Stringify(Json.Obj("t", "preferMpv", "v", enabled)));
        Log.Write(enabled ? "已启用 mpv 硬件视频后端" : "已切回 WebView2 视频播放");
    }

    void SetRustOpenGl(bool enabled)
    {
        bool glAvailable = NativeGlHost.IsAvailable();
        if (enabled && !glAvailable) enabled = false;
        Settings.RustOpenGl = enabled;
        if (rustGlItem != null) rustGlItem.Checked = enabled;

        if (enabled && !WallpaperForm.IsNativeGlTheme(Settings.Theme) && !WallpaperForm.IsNativeVideoTheme(Settings.Theme))
        {
            string prev = Settings.Theme;
            string fallback = Themes.FirstReadyBuiltIn(pageDir);
            if (!WallpaperForm.IsNativeGlTheme(fallback)) fallback = "papercut";
            Settings.LastWebViewTheme = prev;
            Log.Write("Rust OpenGL aktif: özel WebView temasından yerleşik OpenGL temasına geçildi (" + prev + " -> " + fallback + ")");
            Settings.Theme = fallback;
            if (tray != null && tray.Visible)
            {
                string msg = I18n.Ui("rustGlFallbackNotice", "from", I18n.ThemeName(prev, prev)).Replace("{to}", I18n.ThemeName(fallback, fallback));
                tray.ShowBalloonTip(4500, "DiyarDesk", msg, ToolTipIcon.Info);
            }
        }
        else if (!enabled && !string.IsNullOrEmpty(Settings.LastWebViewTheme) && ThemeAllowed(Settings.LastWebViewTheme))
        {
            string prev = Settings.LastWebViewTheme;
            Settings.LastWebViewTheme = "";
            Settings.Theme = prev;
            Log.Write("WebView2 moduna dönüşte önceki özel tema geri yüklendi: " + prev);
            if (tray != null && tray.Visible)
                tray.ShowBalloonTip(3500, "DiyarDesk", I18n.Ui("rustGlRestoredNotice", "name", I18n.ThemeName(prev, prev)), ToolTipIcon.Info);
        }
        SaveSoon();

        string page = Themes.PageFor(pageDir, Settings.Theme);
        if (!string.IsNullOrEmpty(page) && Themes.PageExists(pageDir, page))
        {
            ForEachWallpaper(delegate(WallpaperForm w) { w.LoadPage(page, Settings.Theme); });
        }

        if (enabled)
        {
            // Defer switching SettingsForm -> NativeSettingsForm to the next message-loop tick
            // so WebView2's WebMessageReceived callback unwinds cleanly before disposing itself.
            bool reopenNative = (settingsWin != null && !settingsWin.IsDisposed)
                || (nativeSettingsWin != null && !nativeSettingsWin.IsDisposed);
            uiInvoker.BeginInvoke((MethodInvoker)delegate
            {
                if (exiting || !Settings.RustOpenGl) return;
                Rectangle? prevBounds = null;
                if (settingsWin != null && !settingsWin.IsDisposed)
                {
                    if (settingsWin.WindowState == FormWindowState.Normal) prevBounds = settingsWin.Bounds;
                    var oldWeb = settingsWin;
                    settingsWin = null;
                    try { oldWeb.DisposeWebViewTree(); } catch { }
                    try { oldWeb.Close(); } catch { }
                    try { oldWeb.Dispose(); } catch { }
                }
                // Guarantee ALL DiyarDesk WebView2 processes (wallpaper + settings) terminate.
                WebViewProcessGuard.ScheduleTerminateAllOwn("Rust OpenGL etkinleştirildi");
                if (reopenNative)
                {
                    OpenNativeSettings(prevBounds);
                }
            });
            Log.Write("Rust OpenGL 3.3 modu etkinleştirildi: tüm DiyarDesk WebView2 süreçleri sonlandırılıyor");
        }
        else
        {
            bool reopenWeb = (nativeSettingsWin != null && !nativeSettingsWin.IsDisposed);
            if (reopenWeb)
            {
                uiInvoker.BeginInvoke((MethodInvoker)delegate
                {
                    if (exiting || Settings.RustOpenGl) return;
                    Rectangle? prevBounds = null;
                    if (nativeSettingsWin != null && !nativeSettingsWin.IsDisposed)
                    {
                        if (nativeSettingsWin.WindowState == FormWindowState.Normal) prevBounds = nativeSettingsWin.Bounds;
                        var oldNat = nativeSettingsWin;
                        nativeSettingsWin = null;
                        try { oldNat.Close(); } catch { }
                        try { oldNat.Dispose(); } catch { }
                    }
                    OpenWebSettings(prevBounds);
                });
            }
            else if (settingsWin != null && !settingsWin.IsDisposed)
            {
                bool nativeActive = form != null && form.NativeGlActive;
                double wvMemMb = Math.Round(WebView2MemBytes() / 1048576.0, 1);
                settingsWin.Post(Json.Stringify(Json.Obj("t", "rustOpenGl", "v", false,
                    "nativeActive", nativeActive, "webview2MemMb", wvMemMb)));
            }
            Log.Write("WebView2 duvar kağıdı motoruna geri dönüldü");
        }
    }

    void SyncLockscreen()
    {
        if (form == null)
        {
            if (settingsWin != null) settingsWin.Post(Json.Stringify(Json.Obj("t", "lockscreenSynced", "ok", false, "msg", I18n.T("errNotReady"))));
            return;
        }
        form.RequestSnapshot(delegate(string thumb, string png, string err)
        {
            if (err != null || string.IsNullOrEmpty(png))
            {
                if (settingsWin != null) settingsWin.Post(Json.Stringify(Json.Obj("t", "lockscreenSynced", "ok", false, "msg", err ?? I18n.T("errNoImage"))));
                return;
            }
            try
            {
                int comma = png.IndexOf(',');
                byte[] bytes = Convert.FromBase64String(comma >= 0 ? png.Substring(comma + 1) : png);
                string outPath = Path.Combine(Log.DataDir, "lockscreen.png");
                Directory.CreateDirectory(Log.DataDir);
                File.WriteAllBytes(outPath, bytes);
                Log.Write("锁屏静态图已保存：" + outPath);
                if (settingsWin != null) settingsWin.Post(Json.Stringify(Json.Obj("t", "lockscreenSynced", "ok", true, "path", outPath)));
            }
            catch (Exception ex)
            {
                Log.Write("保存锁屏静态图失败：" + ex.Message);
                if (settingsWin != null) settingsWin.Post(Json.Stringify(Json.Obj("t", "lockscreenSynced", "ok", false, "msg", ex.Message)));
            }
        });
    }

    List<string> ReadyThemeIds()
    {
        var ids = new List<string>();
        var builtIn = Themes.LoadBuiltIn(pageDir);
        for (int i = 0; i < builtIn.Count; i++)
        {
            object idObj, stObj;
            if (builtIn[i].TryGetValue("id", out idObj) && idObj is string &&
                builtIn[i].TryGetValue("status", out stObj) && string.Equals(stObj as string, "ready", StringComparison.OrdinalIgnoreCase))
            {
                string id = (string)idObj;
                if (ThemeAllowed(id)) ids.Add(id);
            }
        }
        var custom = CustomThemes.Load();
        for (int i = 0; i < custom.Count; i++)
        {
            object idObj;
            if (custom[i].TryGetValue("id", out idObj) && idObj is string)
                ids.Add((string)idObj);
        }
        return ids;
    }

    bool SwitchThemeById(string id)
    {
        return SwitchThemeById(id, 0);
    }

    bool SwitchThemeById(string id, int transitionDir)
    {
        if (string.IsNullOrEmpty(id) || !ThemeAllowed(id)) return false;
        string page = Themes.PageFor(pageDir, id);
        if (string.IsNullOrEmpty(page) || !Themes.PageExists(pageDir, page)) return false;
        Settings.Theme = id;
        lastPlaylistSwitch = DateTime.UtcNow;
        SaveSoon();
        ForEachWallpaper(delegate(WallpaperForm w) { w.LoadPage(page, id, transitionDir); });
        SyncMpvVideo();
        if (settingsWin != null) settingsWin.Post(Json.Stringify(Json.Obj("t", "themeChanged", "id", id)));
        if (nativeSettingsWin != null && !nativeSettingsWin.IsDisposed) nativeSettingsWin.SelectThemeUi(id);
#if HAS_WPF_VIDEO
        if (caelestiaShell != null) caelestiaShell.NotifyWallpaperChanged(id);
        if (ml4wShell != null) ml4wShell.NotifyWallpaperChanged(id, null);
        if (ambxstShell != null) ambxstShell.NotifyWallpaperChanged(id, null);
#endif
        Log.Write("切换主题：" + id);
        return true;
    }

    Dictionary<string, object> DispatchIpc(Dictionary<string, object> req)
    {
        if (exiting) return Json.Obj("ok", false, "error", "host exiting");
        Dictionary<string, object> resp = null;
        try
        {
            if (uiInvoker.IsHandleCreated && uiInvoker.InvokeRequired)
            {
                uiInvoker.Invoke((MethodInvoker)delegate { resp = HandleIpcOnUi(req); });
            }
            else
            {
                resp = HandleIpcOnUi(req);
            }
        }
        catch (Exception ex)
        {
            resp = Json.Obj("ok", false, "error", ex.Message);
        }
        return resp ?? Json.Obj("ok", false, "error", "no response");
    }

    Dictionary<string, object> HandleIpcOnUi(Dictionary<string, object> req)
    {
        object cmdObj;
        string cmd = (req.TryGetValue("cmd", out cmdObj) && cmdObj is string) ? ((string)cmdObj).Trim().ToLowerInvariant() : "";
        if (cmd == "status")
        {
            int wvCount = WebViewProcessGuard.OwnWebView2ProcessCount();
            return Json.Obj(
                "ok", true,
                "theme", Settings.Theme,
                "paused", manualPause,
                "lowMode", Settings.LowMode,
                "rustOpenGl", Settings.RustOpenGl,
                "ownWebView2Count", wvCount,
                "nativeSettingsOpen", nativeSettingsWin != null && !nativeSettingsWin.IsDisposed,
                "webSettingsOpen", settingsWin != null && !settingsWin.IsDisposed,
                "displayMode", Settings.DisplayMode,
                "solarSync", Settings.SolarSync,
                "windowAware", Settings.WindowAware,
                "playlistEnabled", Settings.PlaylistEnabled,
                "playlistIntervalMin", Settings.PlaylistIntervalMin,
                "transitionStyle", Settings.TransitionStyle,
                "transitionDuration", Settings.TransitionDuration,
                "caelestiaShell", Settings.CaelestiaShell,
                "caelestiaScheme", Settings.CaelestiaScheme,
                "ml4wShell", Settings.Ml4wShell,
                "ml4wScheme", Settings.Ml4wScheme,
                "ambxstShell", Settings.AmbxstShell,
                "ambxstPreset", Settings.AmbxstPreset,
                "ambxstBarPos", Settings.AmbxstBarPos,
                "message", "theme=" + Settings.Theme + " rustOpenGl=" + Settings.RustOpenGl + " ownWebView2=" + wvCount + " nativeSettings=" + (nativeSettingsWin != null && !nativeSettingsWin.IsDisposed));
        }
        if (cmd == "ambxst")
        {
            object actObj, argObj;
            string act = req.TryGetValue("action", out actObj) ? (actObj as string ?? "toggle").Trim().ToLowerInvariant() : "toggle";
            string arg = req.TryGetValue("arg", out argObj) ? (argObj as string ?? "").Trim().ToLowerInvariant() : "";
            if (act == "on") SetAmbxstShell(true);
            else if (act == "off") SetAmbxstShell(false);
            else if (act == "toggle") SetAmbxstShell(!Settings.AmbxstShell);
            else if (act == "home" || act == "themes" || act == "system" || act == "launcher" || act == "power" || act == "settings" || act == "widgets")
                OpenAmbxstPanel(act);
            else if (act == "preset" && !string.IsNullOrEmpty(arg)) SetAmbxstPreset(arg, true);
            else if (act == "bar" && !string.IsNullOrEmpty(arg)) SetAmbxstBarPos(arg);
            else if (act == "oled")
            {
                Settings.AmbxstOled = !Settings.AmbxstOled;
                SaveSoon();
#if HAS_WPF_VIDEO
                if (ambxstShell != null) ambxstShell.ApplyVisualStyle();
#endif
                BroadcastAmbxstState();
            }
            else if (act == "light")
            {
                Settings.AmbxstLight = !Settings.AmbxstLight;
                if (Settings.AmbxstLight) Settings.AmbxstOled = false;
                SaveSoon();
#if HAS_WPF_VIDEO
                if (ambxstShell != null) ambxstShell.ApplyVisualStyle();
#endif
                BroadcastAmbxstState();
            }
            else if (act == "taskbar") SetCaelestiaHideTaskbar(!Settings.CaelestiaHideTaskbar);
            else if (act == "winkey") SetCaelestiaWinKey(!Settings.CaelestiaWinKey);
            else if (act == "focusmouse")
            {
                Settings.AmbxstFocusFollowsMouse = !Settings.AmbxstFocusFollowsMouse;
                SaveSoon();
                BroadcastAmbxstState();
            }
            else if (act != "status") return Json.Obj("ok", false, "error", "unknown ambxst action: " + act);
            return Json.Obj("ok", true, "ambxstShell", Settings.AmbxstShell, "ambxstPreset", Settings.AmbxstPreset,
                "ambxstBarPos", Settings.AmbxstBarPos, "ambxstBarStyle", Settings.AmbxstBarStyle,
                "ambxstOled", Settings.AmbxstOled, "ambxstLight", Settings.AmbxstLight,
                "hideTaskbar", Settings.CaelestiaHideTaskbar, "winKey", Settings.CaelestiaWinKey,
                "message", "ambxst=" + Settings.AmbxstShell + " preset=" + Settings.AmbxstPreset + " bar=" + Settings.AmbxstBarPos);
        }
        if (cmd == "ml4w")
        {
            object actObj, argObj;
            string act = req.TryGetValue("action", out actObj) ? (actObj as string ?? "toggle").Trim().ToLowerInvariant() : "toggle";
            string arg = req.TryGetValue("arg", out argObj) ? (argObj as string ?? "").Trim().ToLowerInvariant() : "";
            if (act == "on") SetMl4wShell(true);
            else if (act == "off") SetMl4wShell(false);
            else if (act == "toggle") SetMl4wShell(!Settings.Ml4wShell);
            else if (act == "sidebar" || act == "control" || act == "wallpaper" || act == "launcher" || act == "dock" || act == "power" || act == "welcome" || act == "keybinds" || act == "calendar")
                OpenMl4wPanel(act);
            else if (act == "scheme" && !string.IsNullOrEmpty(arg)) SetMl4wScheme(arg);
            else if (act == "opacity" && !string.IsNullOrEmpty(arg))
            {
                double op;
                if (double.TryParse(arg, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out op))
                    SetMl4wOpacity(op > 1.5 ? op / 100.0 : op);
            }
            else if (act == "blur") SetMl4wBlur(!Settings.Ml4wBlur);
            else if (act == "bluelight") SetMl4wBlueLight(!Settings.Ml4wBlueLight);
            else if (act == "taskbar") SetCaelestiaHideTaskbar(!Settings.CaelestiaHideTaskbar);
            else if (act == "winkey") SetCaelestiaWinKey(!Settings.CaelestiaWinKey);
            else if (act == "focusmouse")
            {
                Settings.AmbxstFocusFollowsMouse = !Settings.AmbxstFocusFollowsMouse;
                SaveSoon();
                BroadcastAmbxstState();
            }
            else if (act == "appbar")
            {
                SetMl4wReserveTopSpace(!Settings.Ml4wReserveTopSpace);
#if HAS_WPF_VIDEO
                if (ml4wShell != null) ml4wShell.SyncAppBar();
#endif
            }
            else if (act == "smartdock")
            {
                SetMl4wDockSmartHide(!Settings.Ml4wDockSmartHide);
#if HAS_WPF_VIDEO
                if (ml4wShell != null) ml4wShell.SyncDockMode();
#endif
            }
            else if (act == "hyprgaps")
            {
                SetMl4wHyprGaps(!Settings.Ml4wHyprGaps);
#if HAS_WPF_VIDEO
                if (ml4wShell != null) ml4wShell.SyncHyprGaps(true);
#endif
            }
            else if (act == "hyprtile")
            {
                SetMl4wHyprAutoTile(!Settings.Ml4wHyprAutoTile);
#if HAS_WPF_VIDEO
                if (ml4wShell != null) ml4wShell.SyncHyprGaps(true);
#endif
            }
            else if (act == "outergap" && !string.IsNullOrEmpty(arg))
            {
                int og;
                if (int.TryParse(arg, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out og))
                {
                    SetMl4wHyprOuterGap(og);
#if HAS_WPF_VIDEO
                    if (ml4wShell != null) ml4wShell.SyncHyprGaps(true);
#endif
                }
            }
            else if (act == "innergap" && !string.IsNullOrEmpty(arg))
            {
                int ig;
                if (int.TryParse(arg, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out ig))
                {
                    SetMl4wHyprInnerGap(ig);
#if HAS_WPF_VIDEO
                    if (ml4wShell != null) ml4wShell.SyncHyprGaps(true);
#endif
                }
            }
            else if (act == "wstransition" && !string.IsNullOrEmpty(arg))
            {
                SetMl4wWsTransition(arg);
            }
            else if (act == "barautohide")
            {
                SetMl4wBarAutohide(!Settings.Ml4wBarAutohide);
#if HAS_WPF_VIDEO
                if (ml4wShell != null) ml4wShell.SyncBarAutohide();
#endif
            }
            else if (act != "status") return Json.Obj("ok", false, "error", "unknown ml4w action: " + act);
            return Json.Obj("ok", true, "ml4wShell", Settings.Ml4wShell, "ml4wScheme", Settings.Ml4wScheme,
                "ml4wOpacity", Settings.Ml4wOpacity, "ml4wBlur", Settings.Ml4wBlur,
                "ml4wTransparentBorder", Settings.Ml4wTransparentBorder, "ml4wBlueLight", Settings.Ml4wBlueLight,
                "ml4wReserveTopSpace", Settings.Ml4wReserveTopSpace, "ml4wDockSmartHide", Settings.Ml4wDockSmartHide,
                "ml4wHyprGaps", Settings.Ml4wHyprGaps, "ml4wHyprAutoTile", Settings.Ml4wHyprAutoTile,
                "ml4wHyprOuterGap", Settings.Ml4wHyprOuterGap, "ml4wHyprInnerGap", Settings.Ml4wHyprInnerGap,
                "ml4wWsTransition", Settings.Ml4wWsTransition,
                "hideTaskbar", Settings.CaelestiaHideTaskbar, "winKey", Settings.CaelestiaWinKey, "appBar", Settings.Ml4wReserveTopSpace,
                "message", "ml4w=" + Settings.Ml4wShell + " scheme=" + Settings.Ml4wScheme + " opacity=" + Settings.Ml4wOpacity.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture) + " hideTaskbar=" + Settings.CaelestiaHideTaskbar);
        }
        if (cmd == "caelestia")
        {
            object actObj, argObj;
            string act = req.TryGetValue("action", out actObj) ? (actObj as string ?? "toggle").Trim().ToLowerInvariant() : "toggle";
            string arg = req.TryGetValue("arg", out argObj) ? (argObj as string ?? "").Trim().ToLowerInvariant() : "";
            if (act == "on") SetCaelestiaShell(true);
            else if (act == "off") SetCaelestiaShell(false);
            else if (act == "toggle") SetCaelestiaShell(!Settings.CaelestiaShell);
            else if (act == "dash" || act == "dashboard") OpenCaelestiaDrawer("dashboard");
            else if (act == "launcher") OpenCaelestiaDrawer("launcher");
            else if (act == "session") OpenCaelestiaDrawer("session");
            else if (act == "utilities") OpenCaelestiaDrawer("utilities");
            else if (act == "appbar") SetCaelestiaAppBar(!Settings.CaelestiaAppBar);
            else if (act == "taskbar") SetCaelestiaHideTaskbar(!Settings.CaelestiaHideTaskbar);
            else if (act == "winkey") SetCaelestiaWinKey(!Settings.CaelestiaWinKey);
            else if (act == "focusmouse")
            {
                Settings.AmbxstFocusFollowsMouse = !Settings.AmbxstFocusFollowsMouse;
                SaveSoon();
                BroadcastAmbxstState();
            }
            else if (act == "scheme" && !string.IsNullOrEmpty(arg)) SetCaelestiaScheme(arg);
            else if (act == "wskey" && !string.IsNullOrEmpty(arg)) SetCaelestiaWsHotkey(arg);
            else if (act == "hyprgaps")
            {
                SetMl4wHyprGaps(!Settings.Ml4wHyprGaps);
#if HAS_WPF_VIDEO
                if (caelestiaShell != null) caelestiaShell.SyncHyprGaps(true);
#endif
            }
            else if (act == "hyprtile")
            {
                SetMl4wHyprAutoTile(!Settings.Ml4wHyprAutoTile);
#if HAS_WPF_VIDEO
                if (caelestiaShell != null) caelestiaShell.SyncHyprGaps(true);
#endif
            }
            else if (act == "outergap" && !string.IsNullOrEmpty(arg))
            {
                int og;
                if (int.TryParse(arg, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out og))
                {
                    SetMl4wHyprOuterGap(og);
#if HAS_WPF_VIDEO
                    if (caelestiaShell != null) caelestiaShell.SyncHyprGaps(true);
#endif
                }
            }
            else if (act == "innergap" && !string.IsNullOrEmpty(arg))
            {
                int ig;
                if (int.TryParse(arg, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out ig))
                {
                    SetMl4wHyprInnerGap(ig);
#if HAS_WPF_VIDEO
                    if (caelestiaShell != null) caelestiaShell.SyncHyprGaps(true);
#endif
                }
            }
            else if (act == "wstransition" && !string.IsNullOrEmpty(arg))
            {
                SetMl4wWsTransition(arg);
            }
            else if (act != "status") return Json.Obj("ok", false, "error", "unknown caelestia action: " + act);
            return Json.Obj("ok", true, "caelestiaShell", Settings.CaelestiaShell, "caelestiaScheme", Settings.CaelestiaScheme, "caelestiaAppBar", Settings.CaelestiaAppBar,
                "caelestiaHideTaskbar", Settings.CaelestiaHideTaskbar, "caelestiaWinKey", Settings.CaelestiaWinKey,
                "caelestiaWsHotkey", Settings.CaelestiaWsHotkey,
                "hyprGaps", Settings.Ml4wHyprGaps, "hyprAutoTile", Settings.Ml4wHyprAutoTile,
                "hyprOuterGap", Settings.Ml4wHyprOuterGap, "hyprInnerGap", Settings.Ml4wHyprInnerGap,
                "wsTransition", Settings.Ml4wWsTransition,
                "message", "caelestia=" + Settings.CaelestiaShell + " scheme=" + Settings.CaelestiaScheme + " hideTaskbar=" + Settings.CaelestiaHideTaskbar + " winKey=" + Settings.CaelestiaWinKey + " wsHotkey=" + Settings.CaelestiaWsHotkey);
        }
        if (cmd == "switcher")
        {
            ToggleThemeSwitcher();
            return Json.Obj("ok", true, "open", themeSwitcher != null && themeSwitcher.IsInteractiveOpen, "theme", Settings.Theme, "message", "switcher toggled");
        }
        if (cmd == "next")
        {
            StepThemeWithOsd(1);
            return Json.Obj("ok", true, "theme", Settings.Theme, "message", "theme=" + Settings.Theme);
        }
        if (cmd == "prev")
        {
            StepThemeWithOsd(-1);
            return Json.Obj("ok", true, "theme", Settings.Theme, "message", "theme=" + Settings.Theme);
        }
        if (cmd == "transition")
        {
            object stObj, durObj;
            string st = req.TryGetValue("style", out stObj) ? (stObj as string ?? "status").Trim().ToLowerInvariant() : "status";
            if (st != "status")
            {
                if (Array.IndexOf(Settings.ValidTransitions, st) < 0)
                    return Json.Obj("ok", false, "error", "unknown transition style: " + st);
                SetTransitionStyle(st);
            }
            if (req.TryGetValue("duration", out durObj) && durObj != null)
            {
                try { SetTransitionDuration(Convert.ToDouble(durObj, System.Globalization.CultureInfo.InvariantCulture)); } catch { }
            }
            return Json.Obj("ok", true, "transitionStyle", Settings.TransitionStyle, "transitionDuration", Settings.TransitionDuration,
                "message", "transition=" + Settings.TransitionStyle + " (" + Settings.TransitionDuration.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture) + "s)");
        }
        if (cmd == "setwp")
        {
            object tidObj;
            string tid = req.TryGetValue("theme", out tidObj) ? tidObj as string : null;
            if (!SwitchThemeById(tid)) return Json.Obj("ok", false, "error", "unknown or unavailable theme: " + (tid ?? ""));
            return Json.Obj("ok", true, "theme", tid, "message", "theme=" + tid);
        }
        if (cmd == "setprop")
        {
            object keyObj, valObj, tidObj;
            string key = req.TryGetValue("key", out keyObj) ? keyObj as string : null;
            string tid = (req.TryGetValue("theme", out tidObj) && tidObj is string && !string.IsNullOrEmpty((string)tidObj)) ? (string)tidObj : Settings.Theme;
            req.TryGetValue("value", out valObj);
            if (string.IsNullOrEmpty(key) || !ThemeAllowed(tid)) return Json.Obj("ok", false, "error", "invalid theme or key");
            Settings.For(tid)[key] = valObj;
            if (tid == Settings.Theme)
            {
                string msg = Json.Stringify(Json.Obj("t", "settings", "v", Json.Obj(key, valObj)));
                ForEachWallpaper(delegate(WallpaperForm w) { w.Post(msg); });
            }
            SaveSoon();
            return Json.Obj("ok", true, "theme", tid, "key", key, "value", valObj, "message", tid + "." + key + "=" + Convert.ToString(valObj));
        }
        if (cmd == "pause" || cmd == "play" || cmd == "toggle")
        {
            manualPause = (cmd == "pause") ? true : (cmd == "play" ? false : !manualPause);
            pauseItem.Checked = manualPause;
            ForEachWallpaper(delegate(WallpaperForm w) { w.SetManualPause(manualPause); });
            return Json.Obj("ok", true, "paused", manualPause, "message", manualPause ? "paused" : "playing");
        }
        if (cmd == "random")
        {
            var ids = ReadyThemeIds();
            if (ids.Count == 0) return Json.Obj("ok", false, "error", "no ready themes");
            var choices = new List<string>();
            for (int i = 0; i < ids.Count; i++) if (ids[i] != Settings.Theme) choices.Add(ids[i]);
            if (choices.Count == 0) choices = ids;
            string pick = choices[rng.Next(choices.Count)];
            SwitchThemeById(pick);
            return Json.Obj("ok", true, "theme", pick, "message", "theme=" + pick);
        }
        if (cmd == "lowmode")
        {
            object stObj; string st = req.TryGetValue("state", out stObj) ? (stObj as string ?? "toggle") : "toggle";
            bool target = st == "toggle" ? !Settings.LowMode : st == "on";
            SetLowMode(target);
            return Json.Obj("ok", true, "lowMode", target, "message", "lowMode=" + target);
        }
        if (cmd == "solar")
        {
            object stObj; string st = req.TryGetValue("state", out stObj) ? (stObj as string ?? "toggle") : "toggle";
            bool target = st == "toggle" ? !Settings.SolarSync : st == "on";
            SetSolarSync(target);
            return Json.Obj("ok", true, "solarSync", target, "message", "solarSync=" + target);
        }
        if (cmd == "window-aware")
        {
            object stObj; string st = req.TryGetValue("state", out stObj) ? (stObj as string ?? "toggle") : "toggle";
            bool target = st == "toggle" ? !Settings.WindowAware : st == "on";
            SetWindowAware(target);
            return Json.Obj("ok", true, "windowAware", target, "message", "windowAware=" + target);
        }
        if (cmd == "playlist")
        {
            object actObj, ivObj;
            string act = req.TryGetValue("action", out actObj) ? (actObj as string ?? "status") : "status";
            int? iv = null;
            if (req.TryGetValue("interval", out ivObj) && (ivObj is int || ivObj is long || ivObj is double))
                iv = Convert.ToInt32(ivObj);
            if (act == "on") SetPlaylist(true, iv);
            else if (act == "off") SetPlaylist(false, iv);
            else if (act == "next")
            {
                var ids = ReadyThemeIds();
                if (ids.Count > 1)
                {
                    int idx = ids.IndexOf(Settings.Theme);
                    SwitchThemeById(ids[(idx + 1) % ids.Count]);
                }
            }
            return Json.Obj("ok", true, "playlistEnabled", Settings.PlaylistEnabled, "playlistIntervalMin", Settings.PlaylistIntervalMin, "theme", Settings.Theme,
                "message", "playlist=" + Settings.PlaylistEnabled + " interval=" + Settings.PlaylistIntervalMin + "m theme=" + Settings.Theme);
        }
        if (cmd == "reload")
        {
            ForEachWallpaper(delegate(WallpaperForm w) { w.Reload(); });
            return Json.Obj("ok", true, "message", "reloaded");
        }
        if (cmd == "system-bridge")
        {
            object stObj; string st = req.TryGetValue("state", out stObj) ? (stObj as string ?? "toggle") : "toggle";
            bool target = st == "toggle" ? !Settings.SystemBridge : st == "on";
            SetSystemBridge(target);
            return Json.Obj("ok", true, "systemBridge", target, "message", "systemBridge=" + target);
        }
        if (cmd == "mpv")
        {
            object stObj; string st = req.TryGetValue("state", out stObj) ? (stObj as string ?? "toggle") : "toggle";
            bool target = st == "toggle" ? !Settings.PreferMpv : st == "on";
            SetPreferMpv(target);
            return Json.Obj("ok", true, "preferMpv", target, "message", "preferMpv=" + target);
        }
        if (cmd == "rust-gl")
        {
            object stObj; string st = req.TryGetValue("state", out stObj) ? (stObj as string ?? "toggle") : "toggle";
            bool target = st == "toggle" ? !Settings.RustOpenGl : st == "on";
            SetRustOpenGl(target);
            return Json.Obj("ok", true, "rustOpenGl", Settings.RustOpenGl, "message", "rustOpenGl=" + Settings.RustOpenGl);
        }
        if (cmd == "focus-rules")
        {
            object stObj; string st = req.TryGetValue("state", out stObj) ? (stObj as string ?? "toggle") : "toggle";
            if (st != "status")
            {
                bool target = st == "toggle" ? !Settings.FocusRulesEnabled : st == "on";
                SetFocusRules(target, null);
            }
            return Json.Obj("ok", true, "focusRulesEnabled", Settings.FocusRulesEnabled, "focusRuleApps", Settings.FocusRuleApps,
                "message", "focusRules=" + Settings.FocusRulesEnabled);
        }
        if (cmd == "icon-islands")
        {
            object stObj; string st = req.TryGetValue("state", out stObj) ? (stObj as string ?? "toggle") : "toggle";
            if (st != "status")
            {
                bool target = st == "toggle" ? !Settings.IconIslands : st == "on";
                SetIconIslands(target);
            }
            return Json.Obj("ok", true, "iconIslands", Settings.IconIslands,
                "message", "iconIslands=" + Settings.IconIslands);
        }
        if (cmd == "lockscreen-sync")
        {
            SyncLockscreen();
            return Json.Obj("ok", true, "message", "lockscreen sync requested");
        }
        if (cmd == "apply-preset")
        {
            object pObj;
            string pPath = req.TryGetValue("path", out pObj) ? (pObj as string) : null;
            string appliedName, applyErr;
            if (!ApplyPresetFile(pPath, out appliedName, out applyErr))
                return Json.Obj("ok", false, "error", applyErr ?? "invalid preset");
            return Json.Obj("ok", true, "theme", Settings.Theme, "name", appliedName, "message", "preset=" + appliedName);
        }
        if (cmd == "icon-snapshot")
        {
            object actObj;
            string act = req.TryGetValue("action", out actObj) ? (actObj as string ?? "status").ToLowerInvariant() : "status";
            if (act == "save")
            {
                int count; string rk, err;
                if (!SaveIconSnapshot(out count, out rk, out err, false))
                    return Json.Obj("ok", false, "error", FriendlyIconSnapshotError(err));
                return Json.Obj("ok", true, "action", "save", "count", count, "resKey", rk,
                    "message", "saved " + count + " icons (" + rk + ")");
            }
            if (act == "restore")
            {
                int restored, totalSaved; string rk, err;
                if (!RestoreIconSnapshot(out restored, out totalSaved, out rk, out err, false))
                    return Json.Obj("ok", false, "error", FriendlyIconSnapshotError(err));
                return Json.Obj("ok", true, "action", "restore", "restored", restored, "totalSaved", totalSaved, "resKey", rk,
                    "message", "restored " + restored + " icons (" + rk + ")");
            }
            var st = DesktopIconSnapshotStore.GetStatus();
            st["ok"] = true;
            st["message"] = "hasSnapshot=" + Convert.ToString(st["hasSnapshot"]) + " count=" + Convert.ToString(st["count"]) + " resKey=" + Convert.ToString(st["resKey"]);
            return st;
        }
        if (cmd == "exit")
        {
            uiInvoker.BeginInvoke((MethodInvoker)delegate { Exit(); });
            return Json.Obj("ok", true, "message", "exiting");
        }
        return Json.Obj("ok", false, "error", "unknown command: " + cmd);
    }

    // ---------------------------------------------------------------- 设置窗口
    public void OpenSettings()
    {
        if (exiting) return;
        if (Settings.RustOpenGl && NativeGlHost.IsAvailable())
            OpenNativeSettings(null);
        else
            OpenWebSettings(null);
    }

    void OpenNativeSettings(Rectangle? bounds)
    {
        if (exiting) return;
        if (settingsWin != null && !settingsWin.IsDisposed)
        {
            var old = settingsWin;
            settingsWin = null;
            try { old.DisposeWebViewTree(); } catch { }
            try { old.Close(); } catch { }
        }
        if (nativeSettingsWin == null || nativeSettingsWin.IsDisposed)
        {
            nativeSettingsWin = new NativeSettingsForm(pageDir, this);
            nativeSettingsWin.FormClosed += delegate { nativeSettingsWin = null; };
            if (bounds.HasValue)
            {
                nativeSettingsWin.StartPosition = FormStartPosition.Manual;
                nativeSettingsWin.Bounds = bounds.Value;
            }
            Log.Write("Yerel (0 WebView2) ayar penceresi açıldı");
        }
        if (nativeSettingsWin.WindowState == FormWindowState.Minimized) nativeSettingsWin.WindowState = FormWindowState.Normal;
        nativeSettingsWin.Show();
        Native.ShowWindow(nativeSettingsWin.Handle, Native.SW_RESTORE);
        nativeSettingsWin.Activate();
    }

    void OpenWebSettings(Rectangle? bounds)
    {
        if (exiting) return;
        if (nativeSettingsWin != null && !nativeSettingsWin.IsDisposed)
        {
            var old = nativeSettingsWin;
            nativeSettingsWin = null;
            try { old.Close(); } catch { }
        }
        if (settingsWin == null || settingsWin.IsDisposed)
        {
            settingsWin = new SettingsForm(pageDir, this);
            settingsWin.FormClosed += delegate { settingsWin = null; };
            if (bounds.HasValue)
            {
                settingsWin.StartPosition = FormStartPosition.Manual;
                settingsWin.Bounds = bounds.Value;
            }
            Log.Write("打开设置窗口");
        }
        if (settingsWin.WindowState == FormWindowState.Minimized) settingsWin.WindowState = FormWindowState.Normal;
        settingsWin.Show();
        // 外部以 SW_HIDE 启动时，WinForms 的 Visible 状态可能已是 true，
        // 但原生窗口仍被隐藏；Activate / 再次 Show 不会修复，必须显式还原。
        // SW_RESTORE 同时处理隐藏和最小化，SW_SHOW 不会展开已最小化的窗口。
        Native.ShowWindow(settingsWin.Handle, Native.SW_RESTORE);
        settingsWin.Activate();
    }

    // NativeSettingsForm public hooks (zero WebView2 path)
    public void SetRustOpenGlFromUi(bool enabled) { SetRustOpenGl(enabled); }
    public void SetLowModeFromUi(bool enabled) { SetLowMode(enabled); }
    public void SetDisableAutoPauseFromUi(bool enabled) { SetDisableAutoPause(enabled); }
    public void SetDisplayModeFromUi(string mode) { SetDisplayMode(mode); }
    public void SetSolarSyncFromUi(bool enabled) { SetSolarSync(enabled); }
    public void SetWindowAwareFromUi(bool enabled) { SetWindowAware(enabled); }
    public void SetPlaylistFromUi(bool enabled, int intervalMin) { SetPlaylist(enabled, intervalMin); }
    public void SetAutoStartFromUi(bool on) { SetAutoStart(on); SyncNativeSettingsGlobals(); }
    public bool IsAutoStartEnabled() { return IsAutoStart(); }
    public string GetLastIconsJson() { return form != null ? (form.LastIcons ?? "") : ""; }
    public void DismissWelcomeFromUi() { Settings.WelcomeDismissed = true; SaveSoon(); }
    public void SetFocusRulesFromUi(bool enabled) { SetFocusRules(enabled, null); }
    public void SetIconIslandsFromUi(bool enabled) { SetIconIslands(enabled); }
    public void SetSystemBridgeFromUi(bool enabled) { SetSystemBridge(enabled); }

    void SetIconIslands(bool enabled)
    {
        Settings.IconIslands = enabled;
        SaveSoon();
        string msg = Json.Stringify(Json.Obj("t", "iconIslands", "v", enabled));
        ForEachWallpaper(delegate(WallpaperForm w) { w.Post(msg); });
        if (settingsWin != null && !settingsWin.IsDisposed)
            settingsWin.Post(msg);
        SyncNativeSettingsGlobals();
        Log.Write(enabled ? "Akıllı İkon Adaları etkinleştirildi" : "Akıllı İkon Adaları devre dışı bırakıldı");
    }

    void SetFocusRules(bool? enabled, string appsCsv)
    {
        if (enabled.HasValue) Settings.FocusRulesEnabled = enabled.Value;
        if (appsCsv != null) Settings.FocusRuleApps = appsCsv.Trim();
        lastRulePoll = DateTime.MinValue;
        if (!Settings.FocusRulesEnabled)
            ForEachWallpaper(delegate(WallpaperForm w) { w.SetRulePause(false, ""); });
        SaveSoon();
        if (settingsWin != null && !settingsWin.IsDisposed)
            settingsWin.Post(Json.Stringify(Json.Obj("t", "focusRules", "enabled", Settings.FocusRulesEnabled, "apps", Settings.FocusRuleApps)));
        SyncNativeSettingsGlobals();
    }

    public void SetLangFromUi(string lang)
    {
        if (string.IsNullOrEmpty(lang)) return;
        Settings.Lang = lang;
        SaveSoon();
        I18n.Load(pageDir, Settings.Lang);
        ApplyTrayTexts();
        if (settingsWin != null && !settingsWin.IsDisposed)
            settingsWin.Post(Json.Stringify(Json.Obj("t", "lang", "v", Settings.Lang, "eff", I18n.Code, "sys", I18n.Sys)));
        if (nativeSettingsWin != null && !nativeSettingsWin.IsDisposed)
            nativeSettingsWin.ApplyLocalizedTexts();
    }

    public void SwitchThemeFromNative(string id)
    {
        if (string.IsNullOrEmpty(id) || !ThemeAllowed(id)) return;
        string page = Themes.PageFor(pageDir, id);
        if (string.IsNullOrEmpty(page) || !Themes.PageExists(pageDir, page)) return;
        if (id == Settings.Theme) return;
        Settings.Theme = id;
        lastPlaylistSwitch = DateTime.UtcNow;
        SaveSoon();
        ForEachWallpaper(delegate(WallpaperForm w) { w.LoadPage(page, id, 0); });
#if HAS_WPF_VIDEO
        if (caelestiaShell != null) caelestiaShell.NotifyWallpaperChanged(id);
        if (ml4wShell != null) ml4wShell.NotifyWallpaperChanged(id, null);
        if (ambxstShell != null) ambxstShell.NotifyWallpaperChanged(id, null);
#endif
        Log.Write("切换主题（Native UI）：" + id);
    }

    public void SetCaelestiaShellFromUi(bool enabled) { SetCaelestiaShell(enabled); }
    public void SetCaelestiaSchemeFromUi(string scheme) { SetCaelestiaScheme(scheme); }
    public void SetCaelestiaWsHotkeyFromUi(string preset) { SetCaelestiaWsHotkey(preset); }
    public void SetCaelestiaHideTaskbarFromUi(bool enabled) { SetCaelestiaHideTaskbar(enabled); }
    public void SetCaelestiaWinKeyFromUi(bool enabled) { SetCaelestiaWinKey(enabled); }
    public void SetMl4wShellFromUi(bool enabled) { SetMl4wShell(enabled); }
    public void SetMl4wSchemeFromUi(string scheme) { SetMl4wScheme(scheme); }
    public void SetAmbxstShellFromUi(bool enabled) { SetAmbxstShell(enabled); }
    public void SetAmbxstPresetFromUi(string preset) { SetAmbxstPreset(preset, true); }
    public void SetAmbxstBarPosFromUi(string pos) { SetAmbxstBarPos(pos); }
    public void SaveAmbxstFromShell() { SaveSoon(); BroadcastAmbxstState(); }

    void BroadcastCaelestiaState()
    {
        if (settingsWin != null && !settingsWin.IsDisposed)
        {
            settingsWin.Post(Json.Stringify(Json.Obj("t", "caelestiaState",
                "enabled", Settings.CaelestiaShell,
                "scheme", Settings.CaelestiaScheme,
                "appBar", Settings.CaelestiaAppBar,
                "hideTaskbar", Settings.CaelestiaHideTaskbar,
                "winKey", Settings.CaelestiaWinKey,
                "wsHotkey", Settings.CaelestiaWsHotkey)));
        }
        SyncNativeSettingsGlobals();
    }

    void BroadcastMl4wState()
    {
        if (settingsWin != null && !settingsWin.IsDisposed)
        {
            settingsWin.Post(Json.Stringify(Json.Obj("t", "ml4wState",
                "enabled", Settings.Ml4wShell,
                "scheme", Settings.Ml4wScheme,
                "opacity", Settings.Ml4wOpacity,
                "blur", Settings.Ml4wBlur,
                "transparentBorder", Settings.Ml4wTransparentBorder,
                "blueLight", Settings.Ml4wBlueLight,
                "showTopBar", Settings.Ml4wShowTopBar,
                "showDock", Settings.Ml4wShowDock,
                "hideTaskbar", Settings.CaelestiaHideTaskbar,
                "winKey", Settings.CaelestiaWinKey,
                "wsHotkey", Settings.CaelestiaWsHotkey)));
        }
        SyncNativeSettingsGlobals();
    }

    void BroadcastAmbxstState()
    {
        if (settingsWin != null && !settingsWin.IsDisposed)
        {
            settingsWin.Post(Json.Stringify(Json.Obj("t", "ambxstState",
                "enabled", Settings.AmbxstShell,
                "preset", Settings.AmbxstPreset,
                "barPos", Settings.AmbxstBarPos,
                "barStyle", Settings.AmbxstBarStyle,
                "oled", Settings.AmbxstOled,
                "light", Settings.AmbxstLight,
                "hideTaskbar", Settings.CaelestiaHideTaskbar,
                "winKey", Settings.CaelestiaWinKey)));
        }
        SyncNativeSettingsGlobals();
    }

    void RefreshCaelestiaWorkspaceHotkeys()
    {
        for (int id = 10; id <= 14; id++) hotkey.Unregister(id);
#if HAS_WPF_VIDEO
        string preset = (Settings.CaelestiaWsHotkey ?? "alt").Trim().ToLowerInvariant();
        if ((!Settings.CaelestiaShell && !Settings.Ml4wShell && !Settings.AmbxstShell) || preset == "off") return;

        uint mods = Native.MOD_ALT | Native.MOD_NOREPEAT;
        Keys[] keys = new Keys[] { Keys.D1, Keys.D2, Keys.D3, Keys.D4, Keys.D5 };
        if (preset == "altshift")
        {
            mods = Native.MOD_ALT | Native.MOD_SHIFT | Native.MOD_NOREPEAT;
        }
        else if (preset == "ctrlaltf")
        {
            mods = Native.MOD_CONTROL | Native.MOD_ALT | Native.MOD_NOREPEAT;
            keys = new Keys[] { Keys.F1, Keys.F2, Keys.F3, Keys.F4, Keys.F5 };
        }
        int okCount = 0;
        for (int i = 0; i < 5; i++)
        {
            if (hotkey.Register(10 + i, mods, keys[i])) okCount++;
        }
        Log.Write("Shell workspace hotkeys (" + preset + "): " + okCount + "/5 registered");
#endif
    }

    public void SwitchCaelestiaWorkspace(int index)
    {
        if (exiting) return;
#if HAS_WPF_VIDEO
        if (ambxstShell != null && Settings.AmbxstShell) ambxstShell.SwitchWorkspace(index);
        else if (ml4wShell != null && Settings.Ml4wShell) ml4wShell.SwitchWorkspace(index);
        else if (caelestiaShell != null && Settings.CaelestiaShell) caelestiaShell.SwitchWorkspace(index);
        else WinVirtualDesktopBridge.SwitchToIndex(index);
#endif
    }

    public void SetCaelestiaShell(bool enabled)
    {
        if (exiting) return;
#if HAS_WPF_VIDEO
        if (enabled && Settings.Ml4wShell) SetMl4wShell(false);
        if (enabled && Settings.AmbxstShell) SetAmbxstShell(false);
        Settings.CaelestiaShell = enabled;
        SaveSoon();
        if (caelestiaItem != null) caelestiaItem.Checked = enabled;
        RefreshCaelestiaWorkspaceHotkeys();
        BroadcastCaelestiaState();
        if (enabled)
        {
            if (caelestiaShell == null) caelestiaShell = new CaelestiaShellWindow(this, pageDir);
            caelestiaShell.ShowShell();
        }
        else if (caelestiaShell != null)
        {
            caelestiaShell.HideShellInternal();
        }
        Log.Write("Caelestia Shell: " + (enabled ? "enabled" : "disabled"));
#else
        Settings.CaelestiaShell = false;
        if (caelestiaItem != null) caelestiaItem.Checked = false;
        RefreshCaelestiaWorkspaceHotkeys();
        BroadcastCaelestiaState();
#endif
    }

    public void SetMl4wShell(bool enabled)
    {
        if (exiting) return;
#if HAS_WPF_VIDEO
        if (enabled && Settings.CaelestiaShell) SetCaelestiaShell(false);
        if (enabled && Settings.AmbxstShell) SetAmbxstShell(false);
        Settings.Ml4wShell = enabled;
        SaveSoon();
        if (ml4wItem != null) ml4wItem.Checked = enabled;
        if (ml4wSidebarItem != null) ml4wSidebarItem.Visible = enabled;
        RefreshCaelestiaWorkspaceHotkeys();
        BroadcastMl4wState();
        if (enabled)
        {
            if (ml4wShell == null) ml4wShell = new Ml4wShellWindow(this, pageDir);
            ml4wShell.ShowShell();
        }
        else if (ml4wShell != null)
        {
            ml4wShell.HideShellInternal();
        }
        Log.Write("ML4W Shell: " + (enabled ? "enabled" : "disabled"));
#else
        Settings.Ml4wShell = false;
        if (ml4wItem != null) ml4wItem.Checked = false;
        RefreshCaelestiaWorkspaceHotkeys();
        BroadcastMl4wState();
#endif
    }

    public void SetAmbxstShell(bool enabled)
    {
        if (exiting) return;
#if HAS_WPF_VIDEO
        if (enabled && Settings.CaelestiaShell) SetCaelestiaShell(false);
        if (enabled && Settings.Ml4wShell) SetMl4wShell(false);
        Settings.AmbxstShell = enabled;
        SaveSoon();
        if (ambxstItem != null) ambxstItem.Checked = enabled;
        if (ambxstDashItem != null) ambxstDashItem.Visible = enabled;
        RefreshCaelestiaWorkspaceHotkeys();
        BroadcastAmbxstState();
        if (enabled)
        {
            try
            {
                if (ambxstShell == null) ambxstShell = new AmbxstShellWindow(this, pageDir);
                ambxstShell.ShowShell();
            }
            catch (Exception ex)
            {
                Log.Write("Ambxst Shell başlatma hatası: " + ex);
                if (ambxstShell != null) { try { ambxstShell.Dispose(); } catch { } ambxstShell = null; }
                Settings.AmbxstShell = false;
                SaveSoon();
                if (ambxstItem != null) ambxstItem.Checked = false;
                if (ambxstDashItem != null) ambxstDashItem.Visible = false;
                RefreshCaelestiaWorkspaceHotkeys();
                BroadcastAmbxstState();
                return;
            }
        }
        else if (ambxstShell != null)
        {
            ambxstShell.HideShellInternal();
        }
        Log.Write("Ambxst Shell: " + (enabled ? "enabled" : "disabled"));
#else
        Settings.AmbxstShell = false;
        if (ambxstItem != null) ambxstItem.Checked = false;
        RefreshCaelestiaWorkspaceHotkeys();
        BroadcastAmbxstState();
#endif
    }

    public void OpenAmbxstPanel(string panel)
    {
        if (exiting) return;
#if HAS_WPF_VIDEO
        if (!Settings.AmbxstShell) SetAmbxstShell(true);
        if (ambxstShell != null) ambxstShell.OpenPanel(panel);
#endif
    }

    public void SetAmbxstPreset(string preset, bool applyLayoutDefaults)
    {
        if (string.IsNullOrEmpty(preset)) return;
        string norm = preset.Trim().ToLowerInvariant();
        Settings.AmbxstPreset = norm;
#if HAS_WPF_VIDEO
        if (ambxstShell != null)
            ambxstShell.ApplyPresetInternal(norm, applyLayoutDefaults);
        else if (applyLayoutDefaults)
        {
            AmbxstPresetDef def = AmbxstPalette.GetPresetDef(norm);
            Settings.AmbxstPreset = def.Id;
            Settings.AmbxstBarPos = def.DefaultBarPos;
            Settings.AmbxstBarStyle = def.DefaultBarStyle;
            Settings.AmbxstDockIntegrated = def.DefaultDockIntegrated;
            Settings.AmbxstShowWidgets = def.DefaultShowWidgets;
            Settings.AmbxstPillStyle = def.DefaultPillStyle;
            Settings.AmbxstOled = def.IsOled;
            Settings.AmbxstLight = def.IsLight;
            Settings.AmbxstOpacity = def.DefaultOpacity;
        }
#endif
        SaveSoon();
        BroadcastAmbxstState();
    }

    public void SetAmbxstBarPos(string pos)
    {
        string norm = (pos ?? "top").Trim().ToLowerInvariant();
        if (Array.IndexOf(Settings.ValidAmbxstBarPos, norm) < 0) norm = "top";
        Settings.AmbxstBarPos = norm;
        SaveSoon();
#if HAS_WPF_VIDEO
        if (ambxstShell != null) ambxstShell.ApplyVisualStyle();
#endif
        BroadcastAmbxstState();
    }

    public void OpenMl4wPanel(string panel)
    {
        if (exiting) return;
#if HAS_WPF_VIDEO
        if (!Settings.Ml4wShell) SetMl4wShell(true);
        if (ml4wShell != null) ml4wShell.TogglePanel(panel);
#endif
    }

    public void SetMl4wScheme(string scheme)
    {
        if (string.IsNullOrEmpty(scheme)) return;
        Settings.Ml4wScheme = scheme.Trim().ToLowerInvariant();
        SaveSoon();
#if HAS_WPF_VIDEO
        if (ml4wShell != null) ml4wShell.ApplySchemeById(Settings.Ml4wScheme);
#endif
        BroadcastMl4wState();
    }

    public void SetMl4wOpacity(double opacity)
    {
        Settings.Ml4wOpacity = Settings.ClampMl4wOpacity(opacity);
        SaveSoon();
#if HAS_WPF_VIDEO
        if (ml4wShell != null) ml4wShell.ApplyVisualStyle();
#endif
        BroadcastMl4wState();
    }

    public void SetMl4wBlur(bool enabled)
    {
        Settings.Ml4wBlur = enabled;
        SaveSoon();
#if HAS_WPF_VIDEO
        if (ml4wShell != null) ml4wShell.ApplyVisualStyle();
#endif
        BroadcastMl4wState();
    }

    public void SetMl4wTransparentBorder(bool enabled)
    {
        Settings.Ml4wTransparentBorder = enabled;
        SaveSoon();
#if HAS_WPF_VIDEO
        if (ml4wShell != null) ml4wShell.ApplyVisualStyle();
#endif
        BroadcastMl4wState();
    }

    public void SetMl4wUpdateThemeFromWallpaper(bool enabled)
    {
        Settings.Ml4wUpdateThemeFromWallpaper = enabled;
        SaveSoon();
        BroadcastMl4wState();
    }

    public void SetMl4wBlueLight(bool enabled)
    {
        Settings.Ml4wBlueLight = enabled;
        SaveSoon();
        BroadcastMl4wState();
    }

    public void SetMl4wShowTopBar(bool enabled)
    {
        Settings.Ml4wShowTopBar = enabled;
        SaveSoon();
        BroadcastMl4wState();
    }

    public void SetMl4wShowDock(bool enabled)
    {
        Settings.Ml4wShowDock = enabled;
        SaveSoon();
        BroadcastMl4wState();
    }

    public void SetMl4wDockAutohide(bool enabled)
    {
        Settings.Ml4wDockAutohide = enabled;
        SaveSoon();
    }

    public void SetMl4wBarAutohide(bool enabled)
    {
        Settings.Ml4wBarAutohide = enabled;
        SaveSoon();
    }

    public void SetMl4wReserveTopSpace(bool enabled)
    {
        Settings.Ml4wReserveTopSpace = enabled;
        SaveSoon();
    }

    public void SetMl4wDockSmartHide(bool enabled)
    {
        Settings.Ml4wDockSmartHide = enabled;
        SaveSoon();
    }

    public void SetMl4wHyprGaps(bool enabled)
    {
        Settings.Ml4wHyprGaps = enabled;
        SaveSoon();
    }

    public void SetMl4wHyprAutoTile(bool enabled)
    {
        Settings.Ml4wHyprAutoTile = enabled;
        SaveSoon();
    }

    public void SetMl4wHyprOuterGap(int px)
    {
        Settings.Ml4wHyprOuterGap = Settings.ClampMl4wOuterGap(px);
        SaveSoon();
    }

    public void SetMl4wHyprInnerGap(int px)
    {
        Settings.Ml4wHyprInnerGap = Settings.ClampMl4wInnerGap(px);
        SaveSoon();
    }

    public void SetMl4wWsTransition(string style)
    {
        string norm = (style ?? "slide").Trim().ToLowerInvariant();
        if (Array.IndexOf(Settings.ValidMl4wWsTransitions, norm) < 0) norm = "slide";
        Settings.Ml4wWsTransition = norm;
        SaveSoon();
    }

    public void SetMl4wBarCompact(bool enabled)
    {
        Settings.Ml4wBarCompact = enabled;
        SaveSoon();
    }

    public void SetMl4wWallpaperFolder(string path)
    {
        Settings.Ml4wWallpaperFolder = path ?? "";
        SaveSoon();
    }

    public void SetMl4wPinnedApps(string pinnedSerialized)
    {
        Settings.Ml4wPinnedApps = pinnedSerialized ?? "";
        SaveSoon();
    }

    public void StepThemeFromShell(int delta)
    {
        if (exiting) return;
        StepThemeWithOsd(delta == 0 ? 1 : delta);
    }

    public void ApplyLocalWallpaperFileFromShell(string filePath)
    {
        if (exiting || string.IsNullOrEmpty(filePath) || !File.Exists(filePath)) return;
        try
        {
            string stem = Path.GetFileNameWithoutExtension(filePath) ?? "";
            var existing = CustomThemes.Load();
            Dictionary<string, object> matched = null;
            for (int i = 0; i < existing.Count; i++)
            {
                string nm = existing[i].ContainsKey("name") ? existing[i]["name"] as string : "";
                if (!string.IsNullOrEmpty(stem) && string.Equals(nm, stem, StringComparison.OrdinalIgnoreCase))
                {
                    matched = existing[i];
                    break;
                }
            }
            var themeObj = matched != null ? matched : CustomThemes.ImportFile(filePath, pageDir, null, false);
            string newId = themeObj["id"] as string;
            string newPage = themeObj.ContainsKey("page") ? themeObj["page"] as string : null;
            if (!string.IsNullOrEmpty(newId) && !string.IsNullOrEmpty(newPage))
            {
                Settings.Theme = newId;
                lastPlaylistSwitch = DateTime.UtcNow;
                SaveSoon();
                ForEachWallpaper(delegate(WallpaperForm w) { w.LoadPage(newPage, newId); });
                SyncMpvVideo();
                if (settingsWin != null && !settingsWin.IsDisposed)
                {
                    if (matched == null)
                        settingsWin.Post(Json.Stringify(Json.Obj("t", "themeImported", "theme", themeObj, "select", true)));
                    else
                        settingsWin.Post(Json.Stringify(Json.Obj("t", "themeChanged", "id", newId)));
                }
                if (nativeSettingsWin != null && !nativeSettingsWin.IsDisposed)
                    nativeSettingsWin.ReloadThemesAndSelect(newId);
#if HAS_WPF_VIDEO
                if (caelestiaShell != null) caelestiaShell.NotifyWallpaperChanged(newId);
                if (ml4wShell != null) ml4wShell.NotifyWallpaperChanged(newId, filePath);
                if (ambxstShell != null) ambxstShell.NotifyWallpaperChanged(newId, filePath);
#endif
                Log.Write("ML4W yerel duvar kağıdı uygulandı: " + newId);
            }
        }
        catch (Exception ex) { Log.Write("ML4W yerel duvar kağıdı hatası: " + ex.Message); }
    }

    public void OpenCaelestiaDrawer(string drawer)
    {
        if (exiting) return;
#if HAS_WPF_VIDEO
        if (!Settings.CaelestiaShell) SetCaelestiaShell(true);
        if (caelestiaShell != null) caelestiaShell.ToggleDrawer(drawer);
#endif
    }

    public void SetCaelestiaScheme(string scheme)
    {
        if (string.IsNullOrEmpty(scheme)) return;
        Settings.CaelestiaScheme = scheme.Trim().ToLowerInvariant();
        SaveSoon();
#if HAS_WPF_VIDEO
        if (caelestiaShell != null) caelestiaShell.ApplySchemeById(Settings.CaelestiaScheme);
#endif
        BroadcastCaelestiaState();
    }

    public void SetCaelestiaAppBar(bool enabled)
    {
        Settings.CaelestiaAppBar = enabled;
        SaveSoon();
#if HAS_WPF_VIDEO
        if (caelestiaShell != null && Settings.CaelestiaShell) caelestiaShell.ShowShell();
        if (ml4wShell != null && Settings.Ml4wShell) ml4wShell.ShowShell();
        if (ambxstShell != null && Settings.AmbxstShell) ambxstShell.ShowShell();
#endif
        BroadcastCaelestiaState();
        BroadcastMl4wState();
        BroadcastAmbxstState();
    }

    public void SetCaelestiaHideTaskbar(bool enabled)
    {
        Settings.CaelestiaHideTaskbar = enabled;
        SaveSoon();
#if HAS_WPF_VIDEO
        if (caelestiaShell != null) caelestiaShell.SyncTaskbarHidden();
        if (ml4wShell != null) ml4wShell.SyncTaskbarHidden();
        if (ambxstShell != null) ambxstShell.SyncTaskbarHidden();
#endif
        BroadcastCaelestiaState();
        BroadcastMl4wState();
        BroadcastAmbxstState();
    }

    public void SetCaelestiaWinKey(bool enabled)
    {
        Settings.CaelestiaWinKey = enabled;
        SaveSoon();
#if HAS_WPF_VIDEO
        if (caelestiaShell != null) caelestiaShell.SyncSuperKeyHook();
        if (ml4wShell != null) ml4wShell.SyncSuperKeyHook();
        if (ambxstShell != null) ambxstShell.SyncSuperKeyHook();
#endif
        BroadcastCaelestiaState();
        BroadcastMl4wState();
        BroadcastAmbxstState();
    }

    public void SetCaelestiaWsHotkey(string preset)
    {
        string norm = (preset ?? "alt").Trim().ToLowerInvariant();
        if (Array.IndexOf(Settings.ValidCaelestiaWsHotkeys, norm) < 0) norm = "alt";
        Settings.CaelestiaWsHotkey = norm;
        SaveSoon();
        RefreshCaelestiaWorkspaceHotkeys();
#if HAS_WPF_VIDEO
        if (caelestiaShell != null) caelestiaShell.RefreshWorkspaceTooltip();
#endif
        BroadcastCaelestiaState();
        BroadcastMl4wState();
    }

    public void ToggleManualPauseFromShell()
    {
        manualPause = !manualPause;
        if (pauseItem != null) pauseItem.Checked = manualPause;
        ForEachWallpaper(delegate(WallpaperForm w) { w.SetManualPause(manualPause); });
    }

    public void ReloadFromShell()
    {
        if (form != null) form.Reload();
    }

    public void OpenSettingsFromShell()
    {
        OpenSettings();
    }

    public bool IsManualPaused()
    {
        return manualPause;
    }

    public void SwitchThemeFromSwitcher(string id, int transitionDir)
    {
        SwitchThemeById(id, transitionDir);
    }

    public string GetTransitionStyle()
    {
        return Settings.TransitionStyle;
    }

    public double GetTransitionDuration()
    {
        return Settings.TransitionDuration;
    }

    public void SetTransitionStyleFromUi(string style)
    {
        SetTransitionStyle(style);
    }

    public void SetTransitionDurationFromUi(double sec)
    {
        SetTransitionDuration(sec);
    }

    void SetTransitionStyle(string style)
    {
        string clean = (style ?? "grow").Trim().ToLowerInvariant();
        if (Array.IndexOf(Settings.ValidTransitions, clean) < 0) return;
        Settings.TransitionStyle = clean;
        SaveSoon();
        SyncNativeSettingsGlobals();
        if (themeSwitcher != null && !themeSwitcher.IsDisposed)
            themeSwitcher.NotifyTransitionStyleChanged();
        Log.Write("Tema geçiş efekti: " + clean);
    }

    void SetTransitionDuration(double sec)
    {
        double clean = Settings.ClampTransitionDuration(sec);
        Settings.TransitionDuration = clean;
        SaveSoon();
        SyncNativeSettingsGlobals();
        if (themeSwitcher != null && !themeSwitcher.IsDisposed)
            themeSwitcher.NotifyTransitionStyleChanged();
        Log.Write("Tema geçiş süresi: " + clean.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture) + "s");
    }

    List<string> SwitcherThemeIds()
    {
        var ids = ReadyThemeIds();
        if (Settings.RustOpenGl)
        {
            var nativeIds = new List<string>();
            for (int i = 0; i < ids.Count; i++)
                if (WallpaperForm.IsNativeGlTheme(ids[i]) || WallpaperForm.IsNativeVideoTheme(ids[i]))
                    nativeIds.Add(ids[i]);
            if (nativeIds.Count > 1) return nativeIds;
        }
        return ids;
    }

    public List<SwitcherThemeItem> BuildSwitcherItems()
    {
        var items = new List<SwitcherThemeItem>();
        var allowedIds = new HashSet<string>(SwitcherThemeIds(), StringComparer.OrdinalIgnoreCase);

        var allDefs = new List<Dictionary<string, object>>();
        allDefs.AddRange(Themes.LoadBuiltIn(pageDir));
        var customDefs = CustomThemes.Load();
        for (int i = 0; i < customDefs.Count; i++) allDefs.Add(customDefs[i]);

        for (int i = 0; i < allDefs.Count; i++)
        {
            var th = allDefs[i];
            string id = th.ContainsKey("id") ? (th["id"] as string ?? "") : "";
            string status = th.ContainsKey("status") ? (th["status"] as string ?? "") : "";
            if (string.IsNullOrEmpty(id) || !string.Equals(status, "ready", StringComparison.OrdinalIgnoreCase)) continue;
            if (!allowedIds.Contains(id)) continue;

            string rawName = th.ContainsKey("name") ? (th["name"] as string ?? id) : id;
            string rawDesc = th.ContainsKey("desc") ? (th["desc"] as string ?? "") : "";
            string cat = th.ContainsKey("category") ? (th["category"] as string ?? "") : "";
            string thumbCss = th.ContainsKey("thumb") ? (th["thumb"] as string ?? "") : "";
            bool adaptive = th.ContainsKey("adaptive") && th["adaptive"] is bool && (bool)th["adaptive"];
            bool isCustom = id.StartsWith("custom-", StringComparison.OrdinalIgnoreCase) || string.Equals(cat, "custom", StringComparison.OrdinalIgnoreCase);

            Color[] grad = ThemeThumbHelper.ParseGradient(thumbCss);
            items.Add(new SwitcherThemeItem
            {
                Id = id,
                Name = isCustom ? rawName : I18n.ThemeName(id, rawName),
                Desc = isCustom ? rawDesc : I18n.ThemeDesc(id, rawDesc),
                Category = cat,
                ThumbCss = thumbCss,
                IsNativeGl = WallpaperForm.IsNativeGlTheme(id),
                IsNativeVideo = WallpaperForm.IsNativeVideoTheme(id),
                IsAdaptive = adaptive,
                IsCustom = isCustom,
                Gradient = grad,
                AccentColor = ThemeThumbHelper.PickAccentColor(grad)
            });
        }
        return items;
    }

    public void ToggleThemeSwitcher()
    {
        if (exiting) return;
        if (themeSwitcher == null || themeSwitcher.IsDisposed)
            themeSwitcher = new ThemeSwitcherOverlay(this, pageDir);
        if (themeSwitcher.IsInteractiveOpen)
            themeSwitcher.BeginClose();
        else
            themeSwitcher.OpenInteractive();
    }

    public void StepThemeWithOsd(int delta)
    {
        if (exiting) return;
        var ids = SwitcherThemeIds();
        if (ids.Count <= 1) return;
        int cur = ids.IndexOf(Settings.Theme);
        if (cur < 0) cur = 0;
        int dir = delta >= 0 ? 1 : -1;
        int nextIdx = ((cur + dir) % ids.Count + ids.Count) % ids.Count;
        string targetId = ids[nextIdx];
        if (SwitchThemeById(targetId, dir))
        {
            if (themeSwitcher == null || themeSwitcher.IsDisposed)
                themeSwitcher = new ThemeSwitcherOverlay(this, pageDir);
            themeSwitcher.ShowOsdStep(targetId, dir);
        }
    }

    public void SetParamFromNative(string theme, string key, object val)
    {
        if (string.IsNullOrEmpty(theme) || string.IsNullOrEmpty(key)) return;
        var p = Settings.For(theme);
        if (key == "audioFile" && string.IsNullOrEmpty(val as string))
        {
            object oldVal;
            if (p.TryGetValue("audioFile", out oldVal)) CleanupAudioFile(oldVal as string);
        }
        p[key] = val;
        if (theme == Settings.Theme)
        {
            string msg = Json.Stringify(Json.Obj("t", "settings", "v", Json.Obj(key, val)));
            ForEachWallpaper(delegate(WallpaperForm w) { w.Post(msg); });
        }
        SaveSoon();
    }

    public void ResetThemeFromNative(string theme)
    {
        if (string.IsNullOrEmpty(theme)) return;
        Settings.Params.Remove(theme);
        if (theme == Settings.Theme)
            ForEachWallpaper(delegate(WallpaperForm w) { w.Post("{\"t\":\"reset\"}"); });
        SaveSoon();
        Log.Write("恢复默认设置（Native UI）：" + theme);
    }

    public void PickAudioFromNative(string theme, Form owner)
    {
        PickAudioWithOwner(theme, owner);
    }

    public void ExportDiagnosticsFromNative(Form owner)
    {
        try
        {
            lastDiagnostics = Diagnostics.Export(form);
            Log.Write("诊断日志已导出：" + lastDiagnostics);
            try { Process.Start("explorer.exe", "/select,\"" + lastDiagnostics + "\""); } catch { }
        }
        catch (Exception ex)
        {
            Log.Write("导出诊断日志失败：" + ex.Message);
            MessageBox.Show(owner, ex.Message, "DiyarDesk", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    public void ExportPresetFromNative(Form owner)
    {
        try
        {
            using (var dlg = new System.Windows.Forms.SaveFileDialog())
            {
                dlg.Title = I18n.Ui("exportPreset");
                dlg.Filter = "DiyarDesk Preset (*.deskland-preset;*.json)|*.deskland-preset;*.json";
                dlg.DefaultExt = "deskland-preset";
                dlg.FileName = (Settings.Theme ?? "preset") + ".deskland-preset";
                if (dlg.ShowDialog(owner) != DialogResult.OK) return;
                var payload = Json.Obj(
                    "format", "diyardesk-preset",
                    "version", 1,
                    "name", I18n.ThemeName(Settings.Theme, Settings.Theme),
                    "theme", Settings.Theme,
                    "params", Settings.For(Settings.Theme),
                    "solarSync", Settings.SolarSync,
                    "windowAware", Settings.WindowAware,
                    "lowMode", Settings.LowMode);
                File.WriteAllText(dlg.FileName, Json.Stringify(payload), Encoding.UTF8);
            }
        }
        catch (Exception ex)
        {
            MessageBox.Show(owner, ex.Message, "DiyarDesk", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    public void SwitchNextTheme()
    {
        var ids = SwitcherThemeIds();
        if (ids.Count <= 1) return;
        int idx = ids.IndexOf(Settings.Theme);
        if (idx < 0) idx = 0;
        string next = ids[(idx + 1) % ids.Count];
        SwitchThemeById(next, 1);
    }

    public void SwitchPrevTheme()
    {
        var ids = SwitcherThemeIds();
        if (ids.Count <= 1) return;
        int idx = ids.IndexOf(Settings.Theme);
        if (idx < 0) idx = 0;
        string prev = ids[(idx - 1 + ids.Count) % ids.Count];
        SwitchThemeById(prev, -1);
    }

    bool ChooseImportEngine(string filePath, Form owner, out string chosenEngine, out bool allowNative)
    {
        chosenEngine = "web";
        allowNative = false;
        var scan = CustomThemes.InspectImportSource(filePath);
        if (scan.Engines.Count > 0) chosenEngine = scan.Engines[0];

        if (scan.RequiresNativeTrust)
        {
            string kindNote = scan.HasRustSource && !scan.HasPrebuiltBinary
                ? I18n.T("nativePluginNoteSource")
                : I18n.T("nativePluginNoteBinary");
            string prompt = I18n.T("nativePluginPrompt", "name", scan.Name, "note", kindNote);
            DialogResult ans = MessageBox.Show(owner, prompt, "DiyarDesk", MessageBoxButtons.YesNo, MessageBoxIcon.Warning);
            if (ans == DialogResult.Yes)
            {
                chosenEngine = "opengl-rust";
                allowNative = true;
                return true;
            }
            string fallback = null;
            for (int i = 0; i < scan.Engines.Count; i++)
            {
                if (scan.Engines[i] != "opengl-rust") { fallback = scan.Engines[i]; break; }
            }
            if (string.IsNullOrEmpty(fallback)) return false;
            chosenEngine = fallback;
            return true;
        }

        if (scan.Engines.Contains("opengl-glsl"))
            chosenEngine = (Settings.RustOpenGl || !scan.Engines.Contains("web")) ? "opengl-glsl" : "web";
        return true;
    }

    public bool HandleDroppedPath(string filePath, out string summary, out string err)
    {
        summary = "";
        err = null;
        if (string.IsNullOrEmpty(filePath) || !File.Exists(filePath))
        {
            err = "File not found";
            return false;
        }
        string ext = (Path.GetExtension(filePath) ?? "").ToLowerInvariant();
        if (ext == ".deskland-preset" || ext == ".json")
        {
            string appliedName;
            if (!ApplyPresetFile(filePath, out appliedName, out err)) return false;
            summary = I18n.Ui("dropPresetApplied", "name", appliedName);
            return true;
        }
        try
        {
            Form owner = (nativeSettingsWin != null && !nativeSettingsWin.IsDisposed) ? (Form)nativeSettingsWin : (Form)settingsWin;
            string chosenEngine;
            bool allowNative;
            if (!ChooseImportEngine(filePath, owner, out chosenEngine, out allowNative))
                return false;
            var themeObj = CustomThemes.ImportFile(filePath, pageDir, chosenEngine, allowNative);
            string newId = themeObj["id"] as string;
            string newName = (themeObj.ContainsKey("name") ? themeObj["name"] as string : null) ?? newId;
            string newPage = themeObj.ContainsKey("page") ? themeObj["page"] as string : null;
            bool canNative = WallpaperForm.IsNativeGlTheme(newId) || WallpaperForm.IsNativeVideoTheme(newId);
            if (!Settings.RustOpenGl || canNative)
            {
                Settings.Theme = newId;
                SaveSoon();
                ForEachWallpaper(delegate(WallpaperForm w) { w.LoadPage(newPage, newId); });
            }
            if (settingsWin != null && !settingsWin.IsDisposed)
                settingsWin.Post(Json.Stringify(Json.Obj("t", "themeImported", "theme", themeObj, "select", !Settings.RustOpenGl || canNative)));
            if (nativeSettingsWin != null && !nativeSettingsWin.IsDisposed)
                nativeSettingsWin.ReloadThemesAndSelect(Settings.Theme);
            summary = I18n.Ui("dropThemeImported", "name", newName);
            Log.Write("Sürükle-bırak ile tema içe aktarıldı: " + newId);
            return true;
        }
        catch (Exception ex)
        {
            err = ex.Message;
            return false;
        }
    }

    void ApplyLanHandoff(Dictionary<string, object> payload)
    {
        if (exiting || payload == null) return;
        try
        {
            object rawTid;
            string tid = payload.TryGetValue("activeTheme", out rawTid) ? (rawTid as string) : null;
            if (string.IsNullOrEmpty(tid) || !ThemeAllowed(tid)) return;
            object rawParams;
            if (payload.TryGetValue("params", out rawParams) && rawParams is Dictionary<string, object>)
            {
                var pmap = Settings.For(tid);
                foreach (var kv in (Dictionary<string, object>)rawParams)
                    pmap[kv.Key] = kv.Value;
            }
            bool same = string.Equals(Settings.Theme, tid, StringComparison.OrdinalIgnoreCase);
            SwitchThemeById(tid);
            if (same)
            {
                string msg = SettingsMessage();
                ForEachWallpaper(delegate(WallpaperForm w) { w.Post(msg); });
            }
            Settings.Save();
            if (nativeSettingsWin != null && !nativeSettingsWin.IsDisposed)
            {
                nativeSettingsWin.SyncGlobalControlsFromSettings();
                nativeSettingsWin.SelectThemeUi(tid);
            }
            if (settingsWin != null && !settingsWin.IsDisposed)
            {
                settingsWin.Post(Json.Stringify(Json.Obj("t", "lanSyncResult", "ok", true, "theme", tid)));
            }
            if (tray != null && tray.Visible)
                tray.ShowBalloonTip(3000, "DiyarDesk", I18n.Ui("lanSyncDone") + " (" + I18n.ThemeName(tid, tid) + ")", ToolTipIcon.Info);
            Log.Write("LAN handoff uygulandı: " + tid);
        }
        catch (Exception ex) { Log.Write("LAN handoff hatası: " + ex.Message); }
    }

    public bool ApplyPresetFile(string filePath, out string appliedName, out string err)
    {
        appliedName = "";
        err = null;
        try
        {
            if (string.IsNullOrEmpty(filePath) || !File.Exists(filePath))
            {
                err = "Preset file not found";
                return false;
            }
            var fi = new FileInfo(filePath);
            if (fi.Length > 262144)
            {
                err = "Preset file too large";
                return false;
            }
            var root = Json.Parse(File.ReadAllText(filePath, Encoding.UTF8)) as Dictionary<string, object>;
            if (root == null || !root.ContainsKey("theme"))
            {
                err = "Missing theme";
                return false;
            }
            string tid = root["theme"] as string;
            if (string.IsNullOrEmpty(tid) || !ThemeAllowed(tid))
            {
                err = "Unknown theme: " + (tid ?? "");
                return false;
            }
            object rawParams;
            if (root.TryGetValue("params", out rawParams) && rawParams is Dictionary<string, object>)
            {
                var pmap = Settings.For(tid);
                foreach (var kv in (Dictionary<string, object>)rawParams)
                    pmap[kv.Key] = kv.Value;
            }
            object sv;
            if (root.TryGetValue("solarSync", out sv) && sv is bool) SetSolarSync((bool)sv);
            if (root.TryGetValue("windowAware", out sv) && sv is bool) SetWindowAware((bool)sv);
            if (root.TryGetValue("lowMode", out sv) && sv is bool) SetLowMode((bool)sv);
            bool switched = !string.Equals(Settings.Theme, tid, StringComparison.OrdinalIgnoreCase);
            SwitchThemeById(tid);
            if (!switched)
            {
                string msg = SettingsMessage();
                ForEachWallpaper(delegate(WallpaperForm w) { w.Post(msg); });
            }
            Settings.Save();
            object rawName;
            string pName = root.TryGetValue("name", out rawName) ? (rawName as string) : null;
            appliedName = !string.IsNullOrEmpty(pName) ? pName : I18n.ThemeName(tid, tid);
            if (nativeSettingsWin != null && !nativeSettingsWin.IsDisposed)
            {
                nativeSettingsWin.SyncGlobalControlsFromSettings();
                nativeSettingsWin.SelectThemeUi(tid);
            }
            if (settingsWin != null && !settingsWin.IsDisposed)
                settingsWin.Post(Json.Stringify(Json.Obj("t", "presetImportPayload", "data", root)));
            if (tray != null && tray.Visible)
                tray.ShowBalloonTip(3500, "DiyarDesk", I18n.Ui("presetImported", "name", appliedName), ToolTipIcon.Info);
            Log.Write("Reçete uygulandı: " + tid + " (" + appliedName + ")");
            return true;
        }
        catch (Exception ex)
        {
            err = ex.Message;
            return false;
        }
    }

    public void ImportPresetFromNative(Form owner)
    {
        try
        {
            using (var dlg = new System.Windows.Forms.OpenFileDialog())
            {
                dlg.Title = I18n.Ui("importPreset");
                dlg.Filter = "DiyarDesk Preset (*.deskland-preset;*.json)|*.deskland-preset;*.json|All Files (*.*)|*.*";
                if (dlg.ShowDialog(owner) != DialogResult.OK) return;
                string appliedName, err;
                if (!ApplyPresetFile(dlg.FileName, out appliedName, out err))
                    MessageBox.Show(owner, I18n.Ui("presetImportError", "msg", err ?? "error"), "DiyarDesk", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }
        catch (Exception ex)
        {
            MessageBox.Show(owner, I18n.Ui("presetImportError", "msg", ex.Message), "DiyarDesk", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    string SettingsMessage()
    {
        var p = new Dictionary<string, object>(Settings.For(Settings.Theme));
        p["iconIslands"] = Settings.IconIslands ? 1 : 0;
        return Json.Stringify(Json.Obj("t", "settings", "v", p));
    }

    string VirtualStateMessage()
    {
        return Json.Stringify(Json.Obj(
            "t", "virtualState",
            "icons", Settings.VirtualIcons,
            "collapsed", Settings.VirtualBarCollapsed,
            "mode", Settings.VirtualBarMode));
    }

    string UpdateStateMessage()
    {
        return Json.Stringify(Json.Obj("t", "updateState", "version", updateVersion,
            "status", updateStatus, "progress", updateProgress, "error", updateError));
    }

    void PostUpdateState()
    {
        if (settingsWin != null) settingsWin.Post(UpdateStateMessage());
    }

    // 仅用于开发联调或非商店更新源；商店版始终使用 StoreContext，不接受网页传入地址。
    public void OfferUpdate(string version, string url)
    {
        Uri uri;
        if (string.IsNullOrWhiteSpace(version) || !Uri.TryCreate(url, UriKind.Absolute, out uri) || uri.Scheme != Uri.UriSchemeHttps)
            throw new ArgumentException("更新信息需要版本号和有效的 HTTPS 地址");
        updateVersion = version.Trim();
        updateUrl = uri.AbsoluteUri;
        updateStatus = "available";
        updateProgress = -1;
        updateError = "";
        PostUpdateState();
    }

    void SaveSoon() { saveDue = DateTime.Now.AddMilliseconds(600); }

    bool ThemeAllowed(string id)
    {
        return Themes.Allowed(pageDir, id, delegate(string product) { return false; });
    }

    // 设置页发来的消息：hello / set / reset / theme / autostart / lang / updateProgram
    public void OnSettingsMessage(string s)
    {
        var m = Json.Parse(s) as Dictionary<string, object>;
        if (m == null || settingsWin == null) return;
        object t;
        m.TryGetValue("t", out t);
        switch (t as string)
        {
            case "hello":
                Rectangle scr = Screen.PrimaryScreen.Bounds;
                bool nativeActive = form != null && form.NativeGlActive;
                double wvMemMb = Math.Round(WebView2MemBytes() / 1048576.0, 1);
                bool caelestiaAvail = false;
#if HAS_WPF_VIDEO
                caelestiaAvail = true;
#endif
                settingsWin.Post(Json.Stringify(Json.Obj("t", "init", "theme", Settings.Theme, "params", Settings.Params,
                    "screen", Json.Obj("w", scr.Width, "h", scr.Height), "autostart", IsAutoStart(),
                    "autostartWarn", autoStartSw != null, "autostartSw", autoStartSw ?? "",
                    "lang", Settings.Lang, "langEff", I18n.Code, "langSys", I18n.Sys,
                    "customBase", WebCustomHelper.CustomBaseUrl, "customThemes", CustomThemes.Load(),
                    "virtualBarMode", Settings.VirtualBarMode, "lowMode", Settings.LowMode, "disableAutoPause", Settings.DisableAutoPause,
                    "displayMode", Settings.DisplayMode, "solarSync", Settings.SolarSync, "windowAware", Settings.WindowAware,
                    "playlistEnabled", Settings.PlaylistEnabled, "playlistIntervalMin", Settings.PlaylistIntervalMin,
                    "systemBridge", Settings.SystemBridge, "preferMpv", Settings.PreferMpv,
                    "rustOpenGl", Settings.RustOpenGl, "rustGlAvailable", NativeGlHost.IsAvailable(),
                    "nativeActive", nativeActive, "webview2MemMb", wvMemMb, "ramMb", TotalHostRamMb(),
                    "canIconSnapshot", true, "iconSnapshot", DesktopIconSnapshotStore.GetStatus(),
                    "focusRulesEnabled", Settings.FocusRulesEnabled, "focusRuleApps", Settings.FocusRuleApps,
                    "iconIslands", Settings.IconIslands,
                    "caelestiaAvailable", caelestiaAvail, "caelestiaShell", Settings.CaelestiaShell,
                    "caelestiaScheme", Settings.CaelestiaScheme, "caelestiaAppBar", Settings.CaelestiaAppBar,
                    "caelestiaHideTaskbar", Settings.CaelestiaHideTaskbar, "caelestiaWinKey", Settings.CaelestiaWinKey,
                    "caelestiaWsHotkey", Settings.CaelestiaWsHotkey,
                    "ml4wAvailable", caelestiaAvail, "ml4wShell", Settings.Ml4wShell,
                    "ml4wScheme", Settings.Ml4wScheme, "ml4wOpacity", Settings.Ml4wOpacity,
                    "ml4wBlur", Settings.Ml4wBlur, "ml4wTransparentBorder", Settings.Ml4wTransparentBorder,
                    "ml4wBlueLight", Settings.Ml4wBlueLight,
                    "ambxstAvailable", caelestiaAvail, "ambxstShell", Settings.AmbxstShell,
                    "ambxstPreset", Settings.AmbxstPreset, "ambxstBarPos", Settings.AmbxstBarPos,
                    "ambxstBarStyle", Settings.AmbxstBarStyle, "ambxstOled", Settings.AmbxstOled,
                    "ambxstLight", Settings.AmbxstLight)));
                if (updateVersion != null) PostUpdateState();
                if (form != null && form.LastIcons != "") settingsWin.Post(form.LastIcons);
                break;
            case "set":
            {
                string theme = m["theme"] as string, key = m["key"] as string;
                if (theme == null || key == null) return;
                var p = Settings.For(theme);
                if (key == "audioFile" && string.IsNullOrEmpty(m["value"] as string))
                {
                    object oldVal;
                    if (p.TryGetValue("audioFile", out oldVal)) CleanupAudioFile(oldVal as string);
                }
                p[key] = m["value"];
                if (theme == Settings.Theme)
                {
                    string msg = Json.Stringify(Json.Obj("t", "settings", "v", Json.Obj(key, m["value"])));
                    ForEachWallpaper(delegate(WallpaperForm w) { w.Post(msg); });
                }
                SaveSoon();
                break;
            }
            case "pickAudio":
                PickAudio(m["theme"] as string);
                break;
            case "importTheme":
                ImportTheme();
                break;
            case "removeTheme":
                RemoveTheme(m.ContainsKey("id") ? m["id"] as string : null);
                break;
            case "reset":
            {
                string theme = m["theme"] as string;
                if (theme == null) return;
                Settings.Params.Remove(theme);
                if (theme == Settings.Theme) ForEachWallpaper(delegate(WallpaperForm w) { w.Post("{\"t\":\"reset\"}"); });
                SaveSoon();
                Log.Write("恢复默认设置：" + theme);
                break;
            }
            case "theme":
            {
                string id = m["id"] as string;
                if (id == null || !ThemeAllowed(id))
                {
                    settingsWin.Post(Json.Stringify(Json.Obj("t", "themeChanged", "id", Settings.Theme)));
                    Log.Write("拒绝未授权或未知主题切换：" + (id ?? "null"));
                    return;
                }
                string page = Themes.PageFor(pageDir, id);
                if (page == null || !Themes.PageExists(pageDir, page))
                {
                    settingsWin.Post(Json.Stringify(Json.Obj("t", "themeChanged", "id", Settings.Theme)));
                    Log.Write("拒绝缺失页面的主题切换：" + id);
                    return;
                }
                if (id == Settings.Theme) return;
                Settings.Theme = id;
                SaveSoon();
                ForEachWallpaper(delegate(WallpaperForm w) { w.LoadPage(page, id); });
                Log.Write("切换主题：" + id);
                break;
            }
            case "autostartWarnSeen":
                autoStartSw = null;
                break;
            case "lang":                                    // 换界面语言：存下来，托盘菜单跟着换，告诉设置页实际用哪种
            {
                object v;
                if (!m.TryGetValue("v", out v) || !(v is string)) return;
                Settings.Lang = (string)v;
                SaveSoon();
                I18n.Load(pageDir, Settings.Lang);
                ApplyTrayTexts();
                settingsWin.Post(Json.Stringify(Json.Obj("t", "lang", "v", Settings.Lang, "eff", I18n.Code, "sys", I18n.Sys)));
                break;
            }
            case "virtualBarMode":
            {
                object v;
                if (!m.TryGetValue("v", out v) || !(v is string)) return;
                string mode = (string)v;
                if (mode != "auto" && mode != "always" && mode != "off") return;
                Settings.VirtualBarMode = mode;
                SaveSoon();
                if (form != null) form.Post(VirtualStateMessage());
                break;
            }
            case "share":
            {
                if (form == null) { PostShareResult(false, null, I18n.T("errNotReady")); break; }
                object sOpts = null;
                m.TryGetValue("opts", out sOpts);
                form.RequestSnapshot(OnShareImage, sOpts);
                break;
            }
            case "shareVideo":
            {
                if (form == null) { PostShareResult(false, null, I18n.T("errNotReady")); break; }
                object vOpts = null;
                m.TryGetValue("opts", out vOpts);
                form.RequestRecording(OnShareVideo, vOpts);
                break;
            }
            case "openShare":
                if (lastShare != null && File.Exists(lastShare)) Process.Start(lastShare);
                break;
            case "openWebsite":
                Process.Start("https://deskland.app/");
                break;
            case "revealShare":
                if (lastShare != null && File.Exists(lastShare)) Process.Start("explorer.exe", "/select,\"" + lastShare + "\"");
                break;
            case "exportDiagnostics":
                try
                {
                    lastDiagnostics = Diagnostics.Export(form);
                    Log.Write("诊断日志已导出：" + lastDiagnostics);
                    if (settingsWin != null) settingsWin.Post(Json.Stringify(Json.Obj("t", "diagExported", "ok", true, "path", lastDiagnostics)));
                }
                catch (Exception ex)
                {
                    Log.Write("导出诊断日志失败：" + ex.Message);
                    if (settingsWin != null) settingsWin.Post(Json.Stringify(Json.Obj("t", "diagExported", "ok", false, "msg", ex.Message)));
                }
                break;
            case "exportPreset":
                try
                {
                    object pObj;
                    if (!m.TryGetValue("payload", out pObj) || pObj == null) break;
                    using (var dlg = new System.Windows.Forms.SaveFileDialog())
                    {
                        dlg.Title = I18n.Ui("exportPreset");
                        dlg.Filter = "DiyarDesk Preset (*.deskland-preset;*.json)|*.deskland-preset;*.json";
                        dlg.DefaultExt = "deskland-preset";
                        dlg.FileName = (Settings.Theme ?? "preset") + ".deskland-preset";
                        if (dlg.ShowDialog(settingsWin) != DialogResult.OK) break;
                        File.WriteAllText(dlg.FileName, Json.Stringify(pObj), Encoding.UTF8);
                        if (settingsWin != null) settingsWin.Post(Json.Stringify(Json.Obj("t", "presetExported", "ok", true, "path", dlg.FileName)));
                    }
                }
                catch (Exception ex)
                {
                    if (settingsWin != null) settingsWin.Post(Json.Stringify(Json.Obj("t", "presetExported", "ok", false, "msg", ex.Message)));
                }
                break;
            case "saveIconSnapshot":
            {
                int count; string rk, err;
                bool ok = SaveIconSnapshot(out count, out rk, out err, false);
                if (settingsWin != null && !settingsWin.IsDisposed)
                {
                    settingsWin.Post(Json.Stringify(Json.Obj(
                        "t", "iconSnapshotResult", "action", "save", "ok", ok,
                        "count", count, "resKey", rk,
                        "msg", ok ? "" : FriendlyIconSnapshotError(err),
                        "status", DesktopIconSnapshotStore.GetStatus())));
                }
                break;
            }
            case "restoreIconSnapshot":
            {
                int restored, totalSaved; string rk, err;
                bool ok = RestoreIconSnapshot(out restored, out totalSaved, out rk, out err, false);
                if (settingsWin != null && !settingsWin.IsDisposed)
                {
                    settingsWin.Post(Json.Stringify(Json.Obj(
                        "t", "iconSnapshotResult", "action", "restore", "ok", ok,
                        "count", restored, "resKey", rk,
                        "msg", ok ? "" : FriendlyIconSnapshotError(err),
                        "status", DesktopIconSnapshotStore.GetStatus())));
                }
                break;
            }
            case "revealDiagnostics":
                if (lastDiagnostics != null && File.Exists(lastDiagnostics))
                    Process.Start("explorer.exe", "/select,\"" + lastDiagnostics + "\"");
                break;
            case "updateProgram":
                if (updateUrl != null) Process.Start(updateUrl);
                break;
            case "autostart":
                SetAutoStart(m["v"] is bool && (bool)m["v"]);
                settingsWin.Post(Json.Stringify(Json.Obj("t", "autostart", "v", IsAutoStart())));
                break;
            case "lowMode":
                SetLowMode(m.ContainsKey("v") && m["v"] is bool && (bool)m["v"]);
                break;
            case "disableAutoPause":
                SetDisableAutoPause(m.ContainsKey("v") && m["v"] is bool && (bool)m["v"]);
                break;
            case "focusRules":
            {
                bool? en = (m.ContainsKey("enabled") && m["enabled"] is bool) ? (bool?)((bool)m["enabled"]) : null;
                string apps = m.ContainsKey("apps") ? (m["apps"] as string) : null;
                SetFocusRules(en, apps);
                break;
            }
            case "displayMode":
                SetDisplayMode(m.ContainsKey("v") ? m["v"] as string : null);
                break;
            case "startLanPair":
                try
                {
                    var info = lanSync.Start();
                    info["t"] = "lanPairState";
                    info["ok"] = true;
                    Log.Write("LAN 配对已启动：" + info["host"] + ":" + info["port"]);
                    if (settingsWin != null) settingsWin.Post(Json.Stringify(info));
                }
                catch (Exception ex)
                {
                    Log.Write("启动 LAN 配对失败：" + ex.Message);
                    if (settingsWin != null) settingsWin.Post(Json.Stringify(Json.Obj("t", "lanPairState", "ok", false, "active", false, "msg", ex.Message)));
                }
                break;
            case "stopLanPair":
                lanSync.Stop();
                if (settingsWin != null) settingsWin.Post(Json.Stringify(Json.Obj("t", "lanPairState", "ok", true, "active", false)));
                break;
            case "solarSync":
            {
                object sv;
                if (m.TryGetValue("v", out sv) && sv is bool) SetSolarSync((bool)sv);
                break;
            }
            case "windowAware":
            {
                object wv;
                if (m.TryGetValue("v", out wv) && wv is bool) SetWindowAware((bool)wv);
                break;
            }
            case "playlist":
            {
                object ev, iv;
                bool? en = (m.TryGetValue("enabled", out ev) && ev is bool) ? (bool?)((bool)ev) : null;
                int? mins = (m.TryGetValue("intervalMin", out iv) && (iv is int || iv is long || iv is double)) ? (int?)Convert.ToInt32(iv) : null;
                SetPlaylist(en, mins);
                break;
            }
            case "systemBridge":
            {
                object sbv;
                if (m.TryGetValue("v", out sbv) && sbv is bool) SetSystemBridge((bool)sbv);
                break;
            }
            case "iconIslands":
            {
                object iv;
                if (m.TryGetValue("v", out iv) && iv is bool) SetIconIslands((bool)iv);
                break;
            }
            case "preferMpv":
            {
                object mpvv;
                if (m.TryGetValue("v", out mpvv) && mpvv is bool) SetPreferMpv((bool)mpvv);
                break;
            }
            case "rustOpenGl":
            {
                object glv;
                if (m.TryGetValue("v", out glv) && glv is bool) SetRustOpenGl((bool)glv);
                break;
            }
            case "releaseWebView2":
                ReleaseWebView2Memory();
                break;
            case "syncLockscreen":
                SyncLockscreen();
                break;
            case "caelestiaShell":
            {
                object csv;
                if (m.TryGetValue("v", out csv) && csv is bool) SetCaelestiaShell((bool)csv);
                break;
            }
            case "caelestiaScheme":
            {
                object csc;
                if (m.TryGetValue("v", out csc) && csc is string) SetCaelestiaScheme((string)csc);
                break;
            }
            case "caelestiaAppBar":
            {
                object cab;
                if (m.TryGetValue("v", out cab) && cab is bool) SetCaelestiaAppBar((bool)cab);
                break;
            }
            case "caelestiaDrawer":
            {
                object cdr;
                if (m.TryGetValue("v", out cdr) && cdr is string) OpenCaelestiaDrawer((string)cdr);
                break;
            }
            case "caelestiaWsHotkey":
            {
                object cwv;
                if (m.TryGetValue("v", out cwv) && cwv is string) SetCaelestiaWsHotkey((string)cwv);
                break;
            }
            case "caelestiaHideTaskbar":
            {
                object cht;
                if (m.TryGetValue("v", out cht) && cht is bool) SetCaelestiaHideTaskbar((bool)cht);
                break;
            }
            case "caelestiaWinKey":
            {
                object cwk;
                if (m.TryGetValue("v", out cwk) && cwk is bool) SetCaelestiaWinKey((bool)cwk);
                break;
            }
            case "ml4wShell":
            {
                object msv;
                if (m.TryGetValue("v", out msv) && msv is bool) SetMl4wShell((bool)msv);
                break;
            }
            case "ml4wScheme":
            {
                object msc;
                if (m.TryGetValue("v", out msc) && msc is string) SetMl4wScheme((string)msc);
                break;
            }
            case "ml4wPanel":
            {
                object mpn;
                if (m.TryGetValue("v", out mpn) && mpn is string) OpenMl4wPanel((string)mpn);
                break;
            }
            case "ml4wOpacity":
            {
                object mop;
                if (m.TryGetValue("v", out mop) && mop != null)
                {
                    try { SetMl4wOpacity(Convert.ToDouble(mop, System.Globalization.CultureInfo.InvariantCulture)); } catch { }
                }
                break;
            }
            case "ml4wBlur":
            {
                object mbl;
                if (m.TryGetValue("v", out mbl) && mbl is bool) SetMl4wBlur((bool)mbl);
                break;
            }
            case "ml4wTransparentBorder":
            {
                object mtb;
                if (m.TryGetValue("v", out mtb) && mtb is bool) SetMl4wTransparentBorder((bool)mtb);
                break;
            }
            case "ml4wBlueLight":
            {
                object mbf;
                if (m.TryGetValue("v", out mbf) && mbf is bool) SetMl4wBlueLight((bool)mbf);
                break;
            }
            case "ambxstShell":
            {
                object asv;
                if (m.TryGetValue("v", out asv) && asv is bool) SetAmbxstShell((bool)asv);
                break;
            }
            case "ambxstPreset":
            {
                object apr;
                if (m.TryGetValue("v", out apr) && apr is string) SetAmbxstPreset((string)apr, true);
                break;
            }
            case "ambxstBarPos":
            {
                object abp;
                if (m.TryGetValue("v", out abp) && abp is string) SetAmbxstBarPos((string)abp);
                break;
            }
            case "ambxstPanel":
            {
                object apn;
                if (m.TryGetValue("v", out apn) && apn is string) OpenAmbxstPanel((string)apn);
                break;
            }
        }
    }

    static string AudioDir()
    {
        return Path.Combine(InstallProfile.DataDir, "audio");
    }

    static void CleanupAudioFile(string oldName)
    {
        if (string.IsNullOrEmpty(oldName)) return;
        try
        {
            string dir = Path.GetFullPath(AudioDir());
            string target = Path.GetFullPath(Path.Combine(dir, Path.GetFileName(oldName)));
            if (target.StartsWith(dir + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) && File.Exists(target))
                File.Delete(target);
        }
        catch { }
    }

    void PickAudio(string theme)
    {
        PickAudioWithOwner(theme, settingsWin);
    }

    void PickAudioWithOwner(string theme, IWin32Window owner)
    {
        if (string.IsNullOrEmpty(theme) || !ThemeAllowed(theme)) return;
        string chosen = null;
        using (var dlg = new System.Windows.Forms.OpenFileDialog())
        {
            dlg.Filter = "Audio (*.mp3;*.wav;*.ogg;*.opus;*.flac;*.m4a;*.aac;*.webm)|*.mp3;*.wav;*.ogg;*.opus;*.flac;*.m4a;*.aac;*.webm|All Files (*.*)|*.*";
            dlg.RestoreDirectory = true;
            if (dlg.ShowDialog(owner) != DialogResult.OK) return;
            chosen = dlg.FileName;
        }
        if (string.IsNullOrEmpty(chosen) || !File.Exists(chosen)) return;
        string dir = AudioDir();
        string ext = (Path.GetExtension(chosen) ?? "").ToLowerInvariant();
        if (string.IsNullOrEmpty(ext)) ext = ".audio";
        string safeName = theme + "_" + DateTime.UtcNow.Ticks.ToString() + ext;
        string origName = Path.GetFileName(chosen);
        try
        {
            Directory.CreateDirectory(dir);
            File.Copy(chosen, Path.Combine(dir, safeName), true);
        }
        catch (Exception ex)
        {
            Log.Write("复制音频失败：" + ex.Message);
            return;
        }
        var p = Settings.For(theme);
        object prev;
        if (p.TryGetValue("audioFile", out prev)) CleanupAudioFile(prev as string);
        p["audioFile"] = safeName;
        p["audioName"] = origName;
        p["audioPlay"] = 1;
        SaveSoon();
        if (settingsWin != null && !settingsWin.IsDisposed)
            settingsWin.Post(Json.Stringify(Json.Obj("t", "audioPicked", "theme", theme, "file", safeName, "name", origName, "play", 1)));
        if (nativeSettingsWin != null && !nativeSettingsWin.IsDisposed)
            nativeSettingsWin.NotifyAudioPicked(origName, 1);
        if (theme == Settings.Theme && form != null)
            form.Post(Json.Stringify(Json.Obj("t", "settings", "v", Json.Obj("audioFile", safeName, "audioName", origName, "audioPlay", 1))));
    }

    void ImportTheme()
    {
        if (settingsWin == null) return;
        string chosen = null;
        using (var dlg = new System.Windows.Forms.OpenFileDialog())
        {
            string title = I18n.T("importTheme");
            dlg.Title = string.IsNullOrEmpty(title) || title == "importTheme" ? "Import theme" : title;
            dlg.Filter = "Theme packages, HTML, GLSL, images, videos (*.zip;*.deskland;*.html;*.htm;*.glsl;*.frag;*.png;*.jpg;*.jpeg;*.webp;*.gif;*.svg;*.avif;*.bmp;*.mp4;*.webm;*.mkv;*.mov)|*.zip;*.deskland;*.html;*.htm;*.glsl;*.frag;*.png;*.jpg;*.jpeg;*.webp;*.gif;*.svg;*.avif;*.bmp;*.mp4;*.webm;*.mkv;*.mov|All Files (*.*)|*.*";
            dlg.RestoreDirectory = true;
            if (dlg.ShowDialog(settingsWin) != DialogResult.OK) return;
            chosen = dlg.FileName;
        }
        if (string.IsNullOrEmpty(chosen)) return;
        try
        {
            string chosenEngine;
            bool allowNative;
            if (!ChooseImportEngine(chosen, settingsWin, out chosenEngine, out allowNative)) return;
            var themeObj = CustomThemes.ImportFile(chosen, pageDir, chosenEngine, allowNative);
            string newId = themeObj["id"] as string;
            string newPage = themeObj["page"] as string;
            Settings.Theme = newId;
            SaveSoon();
            ForEachWallpaper(delegate(WallpaperForm w) { w.LoadPage(newPage, newId); });
            settingsWin.Post(Json.Stringify(Json.Obj("t", "themeImported", "theme", themeObj, "select", true)));
            if (nativeSettingsWin != null && !nativeSettingsWin.IsDisposed)
                nativeSettingsWin.ReloadThemesAndSelect(Settings.Theme);
            Log.Write("已导入自定义主题：" + newId);
        }
        catch (Exception ex)
        {
            Log.Write("导入主题失败：" + ex);
            settingsWin.Post(Json.Stringify(Json.Obj("t", "importError", "msg", ex.Message)));
        }
    }

    public void ImportThemeFromNative(Form owner)
    {
        if (owner == null || owner.IsDisposed) return;
        string chosen = null;
        using (var dlg = new System.Windows.Forms.OpenFileDialog())
        {
            string title = I18n.Ui("importTheme");
            dlg.Title = string.IsNullOrEmpty(title) || title == "importTheme" ? "Import theme" : title;
            dlg.Filter = "Theme packages, GLSL, videos, HTML, images (*.zip;*.deskland;*.glsl;*.frag;*.mp4;*.webm;*.mkv;*.mov;*.html;*.htm;*.png;*.jpg;*.jpeg;*.webp;*.gif;*.svg;*.avif;*.bmp)|*.zip;*.deskland;*.glsl;*.frag;*.mp4;*.webm;*.mkv;*.mov;*.html;*.htm;*.png;*.jpg;*.jpeg;*.webp;*.gif;*.svg;*.avif;*.bmp|All Files (*.*)|*.*";
            dlg.RestoreDirectory = true;
            if (dlg.ShowDialog(owner) != DialogResult.OK) return;
            chosen = dlg.FileName;
        }
        if (string.IsNullOrEmpty(chosen)) return;
        try
        {
            string chosenEngine;
            bool allowNative;
            if (!ChooseImportEngine(chosen, owner, out chosenEngine, out allowNative)) return;

            var themeObj = CustomThemes.ImportFile(chosen, pageDir, chosenEngine, allowNative);
            string newId = themeObj["id"] as string;
            string newName = (themeObj.ContainsKey("name") ? themeObj["name"] as string : null) ?? newId;
            string newPage = themeObj.ContainsKey("page") ? themeObj["page"] as string : null;
            bool canNative = WallpaperForm.IsNativeGlTheme(newId) || WallpaperForm.IsNativeVideoTheme(newId);

            if (canNative || !Settings.RustOpenGl)
            {
                Settings.Theme = newId;
                SaveSoon();
                ForEachWallpaper(delegate(WallpaperForm w) { w.LoadPage(newPage, newId); });
                if (nativeSettingsWin != null && !nativeSettingsWin.IsDisposed)
                    nativeSettingsWin.ReloadThemesAndSelect(newId);
                if (settingsWin != null && !settingsWin.IsDisposed)
                    settingsWin.Post(Json.Stringify(Json.Obj("t", "themeImported", "theme", themeObj, "select", true)));
            }
            else
            {
                if (settingsWin != null && !settingsWin.IsDisposed)
                    settingsWin.Post(Json.Stringify(Json.Obj("t", "themeImported", "theme", themeObj, "select", false)));
                string msg = "\"" + newName + "\" içe aktarıldı.\n\nBu tema HTML/WebView2 tabanlıdır. Şimdi WebView2 moduna geçip bu temayı açmak ister misiniz?";
                if (MessageBox.Show(owner, msg, "DiyarDesk", MessageBoxButtons.YesNo, MessageBoxIcon.Information) == DialogResult.Yes)
                {
                    Settings.Theme = newId;
                    Settings.LastWebViewTheme = "";
                    SetRustOpenGl(false);
                    ForEachWallpaper(delegate(WallpaperForm w) { w.LoadPage(newPage, newId); });
                }
            }
            Log.Write("Native arayüzden tema içe aktarıldı: " + newId + " (" + chosenEngine + ")");
        }
        catch (Exception ex)
        {
            Log.Write("Native arayüz tema içe aktarma hatası: " + ex);
            MessageBox.Show(owner, ex.Message, "DiyarDesk", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    public bool RemoveThemeFromNative(string themeId, Form owner)
    {
        if (string.IsNullOrEmpty(themeId)) return false;
        var th = CustomThemes.FindById(themeId);
        if (th == null) return false;
        string rawName = th.ContainsKey("name") ? (th["name"] as string ?? themeId) : themeId;
        string displayName = I18n.ThemeName(themeId, rawName);
        string title = I18n.Ui("removeThemeConfirmTitle");
        if (string.IsNullOrEmpty(title) || title == "removeThemeConfirmTitle") title = "Remove imported theme?";
        string body = I18n.Ui("removeThemeConfirmBody", "name", displayName);
        if (string.IsNullOrEmpty(body) || body == "removeThemeConfirmBody")
            body = "Remove \"" + displayName + "\"?";
        if (MessageBox.Show(owner, body, title, MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes)
            return false;
        RemoveTheme(themeId);
        return true;
    }

    void RemoveTheme(string themeId)
    {
        if (string.IsNullOrEmpty(themeId)) return;
        if (!CustomThemes.Remove(themeId)) return;
        Settings.Params.Remove(themeId);
        if (Settings.Theme == themeId)
        {
            string fallback = Themes.FirstReadyBuiltIn(pageDir);
            if (Settings.RustOpenGl && !WallpaperForm.IsNativeGlTheme(fallback) && !WallpaperForm.IsNativeVideoTheme(fallback))
                fallback = "papercut";
            Settings.Theme = fallback;
            string page = Themes.PageFor(pageDir, fallback);
            ForEachWallpaper(delegate(WallpaperForm w) { w.LoadPage(page, fallback); });
        }
        SaveSoon();
        if (nativeSettingsWin != null && !nativeSettingsWin.IsDisposed)
            nativeSettingsWin.ReloadThemesAndSelect(Settings.Theme);
        if (settingsWin != null && !settingsWin.IsDisposed)
            settingsWin.Post(Json.Stringify(Json.Obj("t", "themeRemoved", "id", themeId, "active", Settings.Theme)));
        Log.Write("已移除自定义主题：" + themeId);
    }

    // ---- 一键分享：壁纸页面画好的图 → 存到"图片\Deskland"，复制到剪贴板，缩略图发回设置页 ----
    string lastShare;                                   // 最近一张分享图的路径（设置页只能让我们打开这一张）
    void OnShareImage(string thumb, string png, string err)
    {
        if (err != null || png == null) { PostShareResult(false, null, err ?? I18n.T("errNoImage")); Log.Write("生成分享图失败：" + err); return; }
        try
        {
            int comma = png.IndexOf(',');
            byte[] bytes = Convert.FromBase64String(comma >= 0 ? png.Substring(comma + 1) : png);
            string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "DiyarDesk");
            Directory.CreateDirectory(dir);
            string path = Path.Combine(dir, "DiyarDesk " + DateTime.Now.ToString("yyyy-MM-dd HHmmss") + ".png");
            File.WriteAllBytes(path, bytes);
            lastShare = path;
            try
            {
                using (var ms = new MemoryStream(bytes))
                using (var img = Image.FromStream(ms))
                {
                    var data = new DataObject();
                    data.SetImage(new Bitmap(img));                       // 一般的程序（聊天软件等）认这个
                    data.SetData("PNG", false, new MemoryStream(bytes));  // 认 PNG 的程序（浏览器、Office）用这个，更清楚
                    Clipboard.SetDataObject(data, true);
                }
            }
            catch (Exception ex) { Log.Write("复制分享图到剪贴板失败：" + ex.Message); }
            Log.Write("已生成分享图：" + path);
            if (settingsWin != null)
                settingsWin.Post(Json.Stringify(Json.Obj("t", "shareResult", "ok", true, "thumb", thumb, "path", path)));
        }
        catch (Exception ex)
        {
            Log.Write("保存分享图失败：" + ex);
            PostShareResult(false, null, ex.Message);
        }
    }
    void PostShareResult(bool ok, string path, string msg)
    {
        if (settingsWin != null) settingsWin.Post(Json.Stringify(Json.Obj("t", "shareResult", "ok", ok, "path", path, "msg", msg)));
    }
    // 分享动画：存成 MP4（不支持时是 WebM），把文件放到剪贴板（在聊天窗口里直接粘贴就能发出去），
    // 设置页用 https://share.local/文件名 直接播放
    void OnShareVideo(string mime, string poster, string video, string err)
    {
        if (err != null || video == null) { PostShareResult(false, null, err ?? I18n.T("errNoVideo")); Log.Write("录分享动画失败：" + err); return; }
        try
        {
            int comma = video.IndexOf(',');
            byte[] bytes = Convert.FromBase64String(comma >= 0 ? video.Substring(comma + 1) : video);
            string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "DiyarDesk");
            Directory.CreateDirectory(dir);
            string name = "DiyarDesk " + DateTime.Now.ToString("yyyy-MM-dd HHmmss") + (mime == "video/webm" ? ".webm" : ".mp4");
            string path = Path.Combine(dir, name);
            File.WriteAllBytes(path, bytes);
            lastShare = path;
            try
            {
                var files = new System.Collections.Specialized.StringCollection();
                files.Add(path);
                Clipboard.SetFileDropList(files);
            }
            catch (Exception ex) { Log.Write("复制分享动画到剪贴板失败：" + ex.Message); }
            Log.Write("已录好分享动画：" + path + "（" + (bytes.Length / 1024) + " KB）");
            if (settingsWin != null)
            {
                settingsWin.MapShareFolder(dir);
                settingsWin.Post(Json.Stringify(Json.Obj("t", "shareResult", "ok", true, "kind", "video", "thumb", poster, "path", path,
                    "url", "https://share.local/" + Uri.EscapeDataString(name))));
            }
        }
        catch (Exception ex)
        {
            Log.Write("保存分享动画失败：" + ex);
            PostShareResult(false, null, ex.Message);
        }
    }

    // 在鼠标位置弹出托盘菜单（NotifyIcon 自带的弹出逻辑会处理前台窗口，菜单点别处能正常收起）
    void ShowMenu()
    {
        if (exiting) return;
        autoStartItem.Checked = IsAutoStart();
        if (ShowTrayMenu != null) ShowTrayMenu.Invoke(tray, null);
    }

    // 第一次运行时弹一条系统通知：告诉用户菜单在哪
    void ShowWelcomeOnce(bool hotkeyOk)
    {
        try
        {
            string flag = Path.Combine(Log.DataDir, "welcome.shown");
            if (File.Exists(flag)) return;
            Directory.CreateDirectory(Log.DataDir);
            tray.ShowBalloonTip(10000, I18n.T("welcomeTitle"),
                I18n.T("welcomeBody", "hotkey", hotkeyOk ? I18n.T("welcomeHotkey") : ""), ToolTipIcon.Info);
            File.WriteAllText(flag, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
        }
        catch (Exception ex) { Log.Write("首次提示失败：" + ex.Message); }
    }

    // 开机自动启动：优先用当前用户“启动”文件夹里的快捷方式；旧 Run 项启动时迁移。
    // 不使用需要额外权限的任务计划；快捷方式创建失败时仍保留 Run 项作为回退。
    static string AutoStartShortcutPath
    {
        get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Startup), "DiyarDesk.lnk"); }
    }

    static string LegacyAutoStartShortcutPath
    {
        get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Startup), "Deskland.lnk"); }
    }

    static object OpenShortcutAt(string lnkPath)
    {
        object shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell"));
        try
        {
            return shell.GetType().InvokeMember("CreateShortcut", BindingFlags.InvokeMethod,
                null, shell, new object[] { lnkPath });
        }
        finally { Marshal.FinalReleaseComObject(shell); }
    }

    static bool ShortcutPointsToApp(string lnkPath)
    {
        if (!File.Exists(lnkPath)) return false;
        object link = null;
        try
        {
            link = OpenShortcutAt(lnkPath);
            string target = link.GetType().InvokeMember("TargetPath", BindingFlags.GetProperty,
                null, link, null) as string;
            string arguments = link.GetType().InvokeMember("Arguments", BindingFlags.GetProperty,
                null, link, null) as string;
            return string.Equals(target, Application.ExecutablePath, StringComparison.OrdinalIgnoreCase)
                && arguments != null && arguments.IndexOf("--autostart", StringComparison.OrdinalIgnoreCase) >= 0;
        }
        catch { return false; }
        finally { if (link != null) Marshal.FinalReleaseComObject(link); }
    }

    static bool AutoStartShortcutEnabled()
    {
        return ShortcutPointsToApp(AutoStartShortcutPath) || ShortcutPointsToApp(LegacyAutoStartShortcutPath);
    }

    static bool CreateAutoStartShortcut()
    {
        object link = null;
        try
        {
            link = OpenShortcutAt(AutoStartShortcutPath);
            link.GetType().InvokeMember("TargetPath", BindingFlags.SetProperty,
                null, link, new object[] { Application.ExecutablePath });
            link.GetType().InvokeMember("Arguments", BindingFlags.SetProperty,
                null, link, new object[] { "--autostart" });
            link.GetType().InvokeMember("WorkingDirectory", BindingFlags.SetProperty,
                null, link, new object[] { Path.GetDirectoryName(Application.ExecutablePath) });
            link.GetType().InvokeMember("IconLocation", BindingFlags.SetProperty,
                null, link, new object[] { Application.ExecutablePath + ",0" });
            link.GetType().InvokeMember("Description", BindingFlags.SetProperty,
                null, link, new object[] { "DiyarDesk" });
            link.GetType().InvokeMember("Save", BindingFlags.InvokeMethod, null, link, null);
            if (File.Exists(AutoStartShortcutPath))
            {
                try { if (File.Exists(LegacyAutoStartShortcutPath)) File.Delete(LegacyAutoStartShortcutPath); } catch { }
                return true;
            }
            return false;
        }
        catch (Exception ex) { Log.Write("创建启动文件夹快捷方式失败：" + ex.Message); return false; }
        finally { if (link != null) Marshal.FinalReleaseComObject(link); }
    }

    static string AutoStartValue()
    {
        if (InstallProfile.Isolated) return "";
        using (RegistryKey k = Registry.CurrentUser.OpenSubKey(RunKey))
        {
            string v = k == null ? null : k.GetValue(RunName) as string;
            return v ?? "";
        }
    }

    static void DeleteRunAutoStart()
    {
        using (RegistryKey k = Registry.CurrentUser.OpenSubKey(RunKey, true))
            if (k != null) k.DeleteValue(RunName, false);
    }

    static bool IsAutoStart()
    {
        return AutoStartShortcutEnabled()
            || AutoStartValue().IndexOf(Application.ExecutablePath, StringComparison.OrdinalIgnoreCase) >= 0;
    }

    void SetAutoStart(bool on)
    {
        if (InstallProfile.Isolated) return;
        try
        {
            if (on)
            {
                bool shortcut = CreateAutoStartShortcut();
                if (shortcut) DeleteRunAutoStart();
                else
                    using (RegistryKey k = Registry.CurrentUser.CreateSubKey(RunKey))
                        k.SetValue(RunName, "\"" + Application.ExecutablePath + "\" --autostart");
                AutoStartCheck.MarkEnabled();
                Log.Write(shortcut ? "已开启开机自动启动（当前用户启动文件夹）" : "已开启开机自动启动（传统启动项回退）");
            }
            else
            {
                DeleteRunAutoStart();
                if (File.Exists(AutoStartShortcutPath)) File.Delete(AutoStartShortcutPath);
                if (File.Exists(LegacyAutoStartShortcutPath)) File.Delete(LegacyAutoStartShortcutPath);
                Log.Write(IsAutoStart() ? "关闭开机自动启动失败，启动项仍存在" : "已关闭开机自动启动");
            }
        }
        catch (Exception ex) { Log.Write("设置开机自动启动失败：" + ex.Message); }
        autoStartItem.Checked = IsAutoStart();
        SyncNativeSettingsGlobals();
    }

    void StartForm()
    {
        nextStart = DateTime.MaxValue;
        if (!ThemeAllowed(Settings.Theme)) Settings.Theme = ThemeAllowed("papercut") ? "papercut" : (ThemeAllowed("software-world") ? "software-world" : (ThemeAllowed("beach") ? "beach" : "meadow"));
        string page = ThemeAllowed(Settings.Theme) ? Themes.PageFor(pageDir, Settings.Theme) : null;
        if (string.IsNullOrEmpty(page) || !Themes.PageExists(pageDir, page))
        {
            string fallback = Themes.FirstReadyBuiltIn(pageDir);
            string fallbackPage = Themes.PageFor(pageDir, fallback);
            if (!string.IsNullOrEmpty(fallbackPage) && Themes.PageExists(pageDir, fallbackPage))
            {
                Log.Write("主题页面不存在（" + (Settings.Theme ?? "") + "），已回退到内置主题：" + fallback);
                Settings.Theme = fallback;
                page = fallbackPage;
                SaveSoon();
            }
        }
        if (page == null)
        {
            Log.Write("没有可加载的已授权主题，5 秒后重试");
            nextStart = DateTime.Now.AddSeconds(5);
            return;
        }
        ShutdownExtraForms();
        bool spanAll = Settings.DisplayMode == "span" && Screen.AllScreens.Length > 1;
        bool duplicateIcons = Settings.DisplayMode == "duplicate";
        form = new WallpaperForm(pageDir, page, manualPause, Settings.LowMode, Settings.DisableAutoPause,
            spanAll ? null : Screen.PrimaryScreen, spanAll, duplicateIcons);
        form.SettingsJson = SettingsMessage;
        form.VirtualStateJson = VirtualStateMessage;
        form.AudioPlayChanged += delegate(bool play)
        {
            string theme = Settings.Theme;
            int val = play ? 1 : 0;
            Settings.For(theme)["audioPlay"] = val;
            SaveSoon();
            if (settingsWin != null)
                settingsWin.Post(Json.Stringify(Json.Obj("t", "audioPlay", "theme", theme, "play", val)));
            if (nativeSettingsWin != null && !nativeSettingsWin.IsDisposed)
                nativeSettingsWin.NotifyAudioPlayChanged(val);
        };
        form.VirtualIconsSaved += delegate(object raw)
        {
            Settings.VirtualIcons = Settings.SanitizeVirtualIcons(raw);
            SaveSoon();
        };
        form.VirtualBarCollapsedSaved += delegate(object val)
        {
            if (val is bool || val == null)
            {
                Settings.VirtualBarCollapsed = val;
                SaveSoon();
            }
        };
        form.IconsChanged += delegate(string json)
        {
            if (settingsWin != null) settingsWin.Post(json);
            if (nativeSettingsWin != null && !nativeSettingsWin.IsDisposed) nativeSettingsWin.OnIconsChanged(json);
        };
        form.PauseChanged += delegate(bool paused)
        {
            wallpaperPaused = paused;
            ApplyProcessPriority(Settings.LowMode && paused);
        };
        form.RecordProgress += delegate(string p) { if (settingsWin != null) settingsWin.Post("{\"t\":\"recProgress\",\"p\":" + p + "}"); };
        form.HandleDestroyed += OnFormGone;
        form.Show();

        if (Settings.DisplayMode == "independent" || Settings.DisplayMode == "duplicate")
        {
            Screen[] screens = Screen.AllScreens;
            for (int i = 0; i < screens.Length; i++)
            {
                if (screens[i].Primary) continue;
                try
                {
                    var extra = new WallpaperForm(pageDir, page, manualPause, Settings.LowMode, Settings.DisableAutoPause,
                        screens[i], false, duplicateIcons);
                    extra.SettingsJson = SettingsMessage;
                    extra.VirtualStateJson = VirtualStateMessage;
                    extraForms.Add(extra);
                    extra.Show();
                }
                catch (Exception ex) { Log.Write("副屏壁纸启动失败：" + ex.Message); }
            }
        }
    }

    void OnFormGone(object sender, EventArgs e)
    {
        var f = (WallpaperForm)sender;
        if (f != form) return;
        form = null;
        wallpaperPaused = false;
        ApplyProcessPriority(false);
        dead = f;                                        // 稍后在计时器里释放，避免在销毁回调里重入
        if (exiting) return;
        if (f.Fatal) { Exit(); return; }

        // 1 分钟内反复被销毁：不再重试，避免和资源管理器打架
        restarts.Enqueue(DateTime.Now);
        while (restarts.Count > 0 && (DateTime.Now - restarts.Peek()).TotalSeconds > 60) restarts.Dequeue();
        if (restarts.Count > 5)
        {
            Log.Write("壁纸窗口 1 分钟内被销毁超过 5 次，停止重试");
            MessageBox.Show(I18n.T("errRebuilt") + "\n\n" + I18n.T("errSeeLog", "path", Log.FilePath), "DiyarDesk");
            Exit();
            return;
        }
        Log.Write("壁纸窗口被销毁（资源管理器重建了壁纸层），1 秒后重新挂载");
        nextStart = DateTime.Now.AddSeconds(1);
    }

    void Watch()
    {
        if (dead != null) { try { dead.Dispose(); } catch { } dead = null; }
        if (exitEvent.WaitOne(0)) { Exit(); return; }
        if (menuEvent.WaitOne(0)) ShowMenu();
        if (settingsEvent.WaitOne(0)) OpenSettings();
        if (DateTime.Now >= saveDue) { saveDue = DateTime.MaxValue; Settings.Save(); }
        if (form == null && !exiting && DateTime.Now >= nextStart) StartForm();
        if (!startupMarkedStable && !exiting && form != null && (DateTime.UtcNow - startupUtc).TotalSeconds >= 12.0)
        {
            startupMarkedStable = true;
            StartupCrashSentinel.MarkStable();
        }
        if (!exiting && form != null)
        {
            PushEnvironment(false);
            string wdTrip = resourceWatchdog.Poll(form.BrowserProcessId);
            if (wdTrip != null)
            {
                Log.Write("失控脚本资源保护触发（" + wdTrip + "），正在重载壁纸");
                ForEachWallpaper(delegate(WallpaperForm w) { w.Reload(); });
            }
            if (Settings.SystemBridge && !manualPause && !wallpaperPaused && (DateTime.UtcNow - lastSysBridgePush).TotalSeconds >= 2.0)
            {
                lastSysBridgePush = DateTime.UtcNow;
                string statsJson = sysBridge.SampleJson();
                ForEachWallpaper(delegate(WallpaperForm w) { w.Post(statsJson); });
            }
            if ((DateTime.UtcNow - lastRulePoll).TotalSeconds >= 3.0)
            {
                lastRulePoll = DateTime.UtcNow;
                string hit = (Settings.FocusRulesEnabled && !Settings.DisableAutoPause)
                    ? FocusRuleDetector.CheckActiveRule(Settings.FocusRuleApps)
                    : null;
                ForEachWallpaper(delegate(WallpaperForm w) { w.SetRulePause(hit != null, hit ?? ""); });
            }
            if (Settings.PlaylistEnabled && !manualPause)
            {
                if (Settings.PlaylistIntervalMin == -1)
                {
                    ApplySmartDayRoutine(false);
                }
                else if ((DateTime.UtcNow - lastPlaylistSwitch).TotalMinutes >= Settings.PlaylistIntervalMin)
                {
                    var ids = ReadyThemeIds();
                    if (ids.Count > 1)
                    {
                        int idx = ids.IndexOf(Settings.Theme);
                        SwitchThemeById(ids[(idx + 1) % ids.Count]);
                    }
                    else
                    {
                        lastPlaylistSwitch = DateTime.UtcNow;
                    }
                }
            }
        }
    }

    void Exit()
    {
        if (exiting) return;
        exiting = true;
        StartupCrashSentinel.MarkStable();
        watch.Stop();
        try { audioTimer.Stop(); audioTimer.Dispose(); } catch { }
        try { sysBridge.Dispose(); } catch { }
        if (saveDue != DateTime.MaxValue) Settings.Save();
        if (nativeSettingsWin != null) { try { nativeSettingsWin.Close(); } catch { } }
        if (settingsWin != null) { try { settingsWin.DisposeWebViewTree(); settingsWin.Close(); } catch { } }
        if (themeSwitcher != null && !themeSwitcher.IsDisposed) { try { themeSwitcher.Close(); themeSwitcher.Dispose(); } catch { } }
#if HAS_WPF_VIDEO
        if (caelestiaShell != null) { try { caelestiaShell.Dispose(); } catch { } caelestiaShell = null; }
        if (ml4wShell != null) { try { ml4wShell.Dispose(); } catch { } ml4wShell = null; }
        if (ambxstShell != null) { try { ambxstShell.Dispose(); } catch { } ambxstShell = null; }
#endif
        hotkey.Dispose();
        tray.Visible = false;
        if (ipcServer != null) ipcServer.Stop();
        mpvBackend.Stop();
        try { uiInvoker.Dispose(); } catch { }
        lanSync.Stop();
        ShutdownExtraForms();
        if (form != null) form.Shutdown();
        WebViewProcessGuard.ScheduleTerminateAllOwn("Uygulama çıkışı");
        Log.Write("退出");
        ExitThread();
    }
}

// 接收全局快捷键的隐藏窗口（只收消息，不显示）
class HotkeyWindow : NativeWindow, IDisposable
{
    public event EventHandler Pressed;
    public event Action<int> PressedId;
    readonly HashSet<int> registeredIds = new HashSet<int>();

    public HotkeyWindow()
    {
        var cp = new CreateParams();
        cp.Parent = new IntPtr(-3);                     // HWND_MESSAGE：纯消息窗口
        CreateHandle(cp);
    }

    public bool Register(uint modifiers, Keys key)
    {
        return Register(1, modifiers, key);
    }

    public bool Register(int id, uint modifiers, Keys key)
    {
        if (registeredIds.Contains(id))
        {
            Native.UnregisterHotKey(Handle, id);
            registeredIds.Remove(id);
        }
        bool ok = Native.RegisterHotKey(Handle, id, modifiers, (uint)key);
        if (ok) registeredIds.Add(id);
        return ok;
    }

    public void Unregister(int id)
    {
        if (!registeredIds.Contains(id)) return;
        Native.UnregisterHotKey(Handle, id);
        registeredIds.Remove(id);
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == 0x0312 /* WM_HOTKEY */)
        {
            int id = m.WParam.ToInt32();
            if (PressedId != null) PressedId(id);
            if (id == 1 && Pressed != null) Pressed(this, EventArgs.Empty);
        }
        base.WndProc(ref m);
    }

    public void Dispose()
    {
        foreach (int id in registeredIds)
            Native.UnregisterHotKey(Handle, id);
        registeredIds.Clear();
        if (Handle != IntPtr.Zero) DestroyHandle();
    }
}
