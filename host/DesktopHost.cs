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

// Startup crash sentinel (Safe Mode): if DiyarDesk fails to stay up for 12 s on
// two consecutive launches within 3 minutes (for example due to a broken custom
// WebGL shader or GPU driver crash), automatically fall back to a safe built-in
// theme on the next startup so the user is never trapped in a crash loop.
static class StartupCrashSentinel
{
    static readonly string FilePath = Path.Combine(InstallProfile.DataDir, "startup.sentinel");
    const int CrashThreshold = 2;
    const long WindowSeconds = 180;

    static long NowUnixSeconds()
    {
        return (long)(DateTime.UtcNow - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalSeconds;
    }

    public static bool BeginStartup(string pageDir)
    {
        bool fellBack = false;
        long now = NowUnixSeconds();
        int prevCount = 0;
        long prevTs = 0;
        string prevTheme = "";
        try
        {
            if (File.Exists(FilePath))
            {
                string[] lines = File.ReadAllLines(FilePath);
                if (lines.Length >= 1) int.TryParse(lines[0].Trim(), out prevCount);
                if (lines.Length >= 2) long.TryParse(lines[1].Trim(), out prevTs);
                if (lines.Length >= 3) prevTheme = lines[2].Trim();
            }
        }
        catch { prevCount = 0; prevTs = 0; }

        bool withinWindow = prevTs > 0 && (now - prevTs) >= 0 && (now - prevTs) <= WindowSeconds;
        int nextCount = withinWindow ? (prevCount + 1) : 1;

        if (withinWindow && prevCount >= CrashThreshold)
        {
            string safeTheme = Themes.FirstReadyBuiltIn(pageDir);
            if (string.IsNullOrEmpty(safeTheme)) safeTheme = "meadow";
            if (Settings.RustOpenGl && !WallpaperForm.IsNativeGlTheme(safeTheme) && !WallpaperForm.IsNativeVideoTheme(safeTheme))
                safeTheme = "papercut";

            string oldTheme = string.IsNullOrEmpty(Settings.Theme) ? prevTheme : Settings.Theme;
            if (!string.Equals(oldTheme, safeTheme, StringComparison.OrdinalIgnoreCase))
            {
                Settings.Theme = safeTheme;
                Settings.Save();
                fellBack = true;
                Log.Write("Safe Mode: detected " + prevCount + " consecutive startup crashes (theme '"
                    + oldTheme + "'), automatically fell back to built-in theme '" + safeTheme + "'");
            }
            else
            {
                Log.Write("Safe Mode: detected " + prevCount + " consecutive startup crashes on '"
                    + oldTheme + "', resetting crash sentinel");
            }
            nextCount = 1;
        }

        try
        {
            Directory.CreateDirectory(InstallProfile.DataDir);
            string payload = nextCount.ToString() + "\n" + now.ToString() + "\n" + (Settings.Theme ?? "");
            File.WriteAllText(FilePath, payload);
        }
        catch { }

        return fellBack;
    }

    public static void MarkStable()
    {
        try
        {
            if (File.Exists(FilePath)) File.Delete(FilePath);
        }
        catch { }
    }
}

static class PowerHelper
{
    public static bool IsRemoteSession()
    {
        try { return Native.GetSystemMetrics(Native.SM_REMOTESESSION) != 0; }
        catch { return false; }
    }

    public static bool IsReducedMotion()
    {
        try
        {
            bool anim = true;
            if (Native.SystemParametersInfo(Native.SPI_GETCLIENTAREAANIMATION, 0, out anim, 0))
                return !anim;
        }
        catch { }
        return false;
    }

    public static void QueryPower(out bool onBattery, out bool batterySaver)
    {
        onBattery = false;
        batterySaver = false;
        try
        {
            Native.SYSTEM_POWER_STATUS st;
            if (Native.GetSystemPowerStatus(out st))
            {
                onBattery = st.ACLineStatus == 0;
                batterySaver = (st.SystemStatusFlag & 1) != 0;
            }
        }
        catch { }
    }
}

static class Diagnostics
{
    static string Sanitize(string text)
    {
        if (string.IsNullOrEmpty(text)) return "";
        string profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (!string.IsNullOrEmpty(profile))
            text = text.Replace(profile, "%USERPROFILE%");
        return text;
    }

    public static string Export(WallpaperForm form)
    {
        string dir = Path.Combine(Log.DataDir, "diagnostics");
        Directory.CreateDirectory(dir);
        string stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");
        string outPath = Path.Combine(dir, "diyardesk-diagnostics-" + stamp + ".txt");

        bool onBattery, batterySaver;
        PowerHelper.QueryPower(out onBattery, out batterySaver);
        var sb = new StringBuilder();
        sb.AppendLine("=== DiyarDesk Diagnostics Report ===");
        sb.AppendLine("Generated (UTC): " + DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ"));
        sb.AppendLine("App Version:     " + Application.ProductVersion);
        sb.AppendLine("OS Version:      " + Environment.OSVersion.VersionString);
        sb.AppendLine("64-bit OS/Proc:  " + Environment.Is64BitOperatingSystem + " / " + Environment.Is64BitProcess);
        sb.AppendLine("Primary Screen:  " + Screen.PrimaryScreen.Bounds + " (WorkingArea=" + Screen.PrimaryScreen.WorkingArea + ")");
        sb.AppendLine("System DPI:      " + Native.GetDpiForSystem());
        sb.AppendLine("Active Theme:    " + Settings.Theme);
        sb.AppendLine("Language:        " + I18n.Code + " (setting=" + Settings.Lang + ")");
        sb.AppendLine("Low Mode:        " + Settings.LowMode);
        sb.AppendLine("Auto-Pause Off:  " + Settings.DisableAutoPause);
        sb.AppendLine("Attach Mode:     " + WallpaperForm.AttachMode + (form != null ? " (24H2NoRedir=" + form.Is24H2NoRedirectionBitmap + ", raised=" + form.IsRaisedDesktop + ")" : ""));
        sb.AppendLine("WebView2 Ver:    " + (form != null && !string.IsNullOrEmpty(form.WebViewVersion) ? form.WebViewVersion : "(unknown)"));
        sb.AppendLine("Power State:     onBattery=" + onBattery + ", batterySaver=" + batterySaver + ", remoteSession=" + PowerHelper.IsRemoteSession() + ", reducedMotion=" + PowerHelper.IsReducedMotion());
        sb.AppendLine();
        sb.AppendLine("=== Recent host.log (last 200 lines) ===");
        try
        {
            if (File.Exists(Log.FilePath))
            {
                string[] lines = File.ReadAllLines(Log.FilePath, Encoding.UTF8);
                int start = Math.Max(0, lines.Length - 200);
                for (int i = start; i < lines.Length; i++) sb.AppendLine(lines[i]);
            }
            else
            {
                sb.AppendLine("(log file does not exist yet)");
            }
        }
        catch (Exception ex) { sb.AppendLine("(could not read log: " + ex.Message + ")"); }

        File.WriteAllText(outPath, Sanitize(sb.ToString()), new UTF8Encoding(false));
        return outPath;
    }
}

// 2026-10-10 改名（Habitat Wallpaper → Deskland）：老用户的东西照旧能用
//   - 数据目录 %LOCALAPPDATA%\HabitatWallpaper（设置、开机自启的记录、WebView2 缓存）整个搬到 %LOCALAPPDATA%\Deskland；
//     旧程序还开着、WebView2 的文件被占着搬不动时，只把设置这些小文件拷过去
//   - 用户开着开机自启：注册表 Run 项里的 HabitatWallpaper 换成指向 Deskland.exe 的 Deskland（用户原来的选择照旧，不会替没开的人打开）
static class Rename
{
    const string OldName = "HabitatWallpaper";
    public static void Migrate()
    {
        string oldDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), OldName);
        try
        {
            if (Directory.Exists(oldDir) && !Directory.Exists(Log.DataDir))
            {
                try { Directory.Move(oldDir, Log.DataDir); }
                catch
                {
                    Directory.CreateDirectory(Log.DataDir);
                    foreach (string src in Directory.GetFiles(oldDir))
                        if (!src.EndsWith(".log", StringComparison.OrdinalIgnoreCase)) File.Copy(src, Path.Combine(Log.DataDir, Path.GetFileName(src)), false);
                }
                Log.Write("改名：数据目录从 " + oldDir + " 搬到 " + Log.DataDir);
            }
        }
        catch (Exception ex) { Log.Write("改名：搬数据目录失败：" + ex.Message); }
        try
        {
            using (RegistryKey k = Registry.CurrentUser.OpenSubKey(HostContext.RunKey, true))
            {
                if (k != null && k.GetValue(OldName) != null)
                {
                    k.DeleteValue(OldName, false);
                    k.SetValue(HostContext.RunName, "\"" + Application.ExecutablePath + "\" --autostart");
                    Log.Write("改名：开机自启的启动项 " + OldName + " 换成 " + HostContext.RunName);
                }
            }
        }
        catch (Exception ex) { Log.Write("改名：换开机自启的启动项失败：" + ex.Message); }
    }
}

// 开机自启有没有被拦（比如被火绒、360 的"启动项管理"禁止了：注册表里的启动项还在，但登录时不让运行）：
// 每次带 --autostart 启动时记下时间；用户手动打开程序时，如果开着开机自启、本次登录已经过了 3 分钟，
// 却没有本次登录之后的自启记录 → 登录时那次没跑起来
static class AutoStartCheck
{
    static string LastPath { get { return Path.Combine(Log.DataDir, "autostart.last"); } }
    static string EnabledPath { get { return Path.Combine(Log.DataDir, "autostart.enabled"); } }

    static void Stamp(string path)
    {
        try { Directory.CreateDirectory(Log.DataDir); File.WriteAllText(path, DateTime.UtcNow.Ticks.ToString()); } catch { }
    }
    static DateTime ReadStamp(string path)
    {
        try { return new DateTime(long.Parse(File.ReadAllText(path).Trim()), DateTimeKind.Utc); } catch { return DateTime.MinValue; }
    }
    public static void MarkLaunched() { Stamp(LastPath); }
    public static void MarkEnabled() { Stamp(EnabledPath); }

    // 本次登录的时间（UTC）：WTSQuerySessionInformation(WTSSessionInfo) 里的 LogonTime
    public static DateTime LogonTimeUtc()
    {
        IntPtr buf; int bytes;
        if (!Native.WTSQuerySessionInformation(IntPtr.Zero, -1, 24, out buf, out bytes)) return DateTime.MinValue;
        try { return bytes >= 216 ? DateTime.FromFileTimeUtc(Marshal.ReadInt64(buf, 200)) : DateTime.MinValue; }
        catch { return DateTime.MinValue; }
        finally { Native.WTSFreeMemory(buf); }
    }

    // 正在运行的安全软件（只用来在提示里点名，方便用户去对的地方改）
    public static string SecuritySoftware()
    {
        string[,] known = { { "HipsTray", "火绒" }, { "HipsDaemon", "火绒" }, { "360Tray", "360 安全卫士" }, { "360sd", "360 杀毒" },
                            { "QQPCTray", "腾讯电脑管家" }, { "kxetray", "金山毒霸" }, { "2345SafeTray", "2345 安全卫士" } };
        for (int i = 0; i < known.GetLength(0); i++)
            if (Process.GetProcessesByName(known[i, 0]).Length > 0) return known[i, 1];
        return "";
    }

    // 没问题返回 null；被拦了返回正在运行的安全软件名（没认出来是 ""），提示文字由设置页按界面语言拼
    public static string Detect(bool autoStartOn)
    {
        if (!autoStartOn) return null;
        DateTime logon = LogonTimeUtc();
        if (logon == DateTime.MinValue || (DateTime.UtcNow - logon).TotalMinutes < 3) return null;   // 刚登录：开机启动项可能还没轮到
        if (ReadStamp(EnabledPath) > logon) return null;                                           // 这次登录之后才打开的开机自启
        if (ReadStamp(LastPath) > logon) return null;                                              // 这次登录时自启过了
        string sw = SecuritySoftware();
        Log.Write("这次登录时开机自启没有运行（登录于 " + logon.ToLocalTime().ToString("yyyy-MM-dd HH:mm") + "）" + (sw != "" ? "，正在运行的安全软件：" + sw : ""));
        return sw;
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
    public static bool RustOpenGl = false;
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

    public static void Load()
    {
        try
        {
            if (!File.Exists(FilePath)) return;
            var root = Json.Parse(File.ReadAllText(FilePath, Encoding.UTF8)) as Dictionary<string, object>;
            if (root == null) return;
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
            Log.Write("已读取设置：主题 " + Theme);
        }
        catch (Exception ex) { Log.Write("读取设置失败（将使用默认值）：" + ex.Message); }
    }

    public static void Save()
    {
        try
        {
            Directory.CreateDirectory(Log.DataDir);
            File.WriteAllText(FilePath, Json.Stringify(Json.Obj(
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
                "caelestiaWsHotkey", CaelestiaWsHotkey)), new UTF8Encoding(false));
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

static class FocusRuleDetector
{
    static bool IsSubkeyInUse(RegistryKey sub)
    {
        if (sub == null) return false;
        try
        {
            object startObj = sub.GetValue("LastUsedTimeStart");
            object stopObj = sub.GetValue("LastUsedTimeStop");
            if (startObj == null || stopObj == null) return false;
            long start = Convert.ToInt64(startObj);
            long stop = Convert.ToInt64(stopObj);
            return start > 0L && stop == 0L;
        }
        catch { return false; }
    }

    static bool IsCapabilityActive(string cap)
    {
        try
        {
            using (var root = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\" + cap, false))
            {
                if (root == null) return false;
                string[] names = root.GetSubKeyNames();
                for (int i = 0; i < names.Length; i++)
                {
                    if (string.Equals(names[i], "NonPackaged", StringComparison.OrdinalIgnoreCase))
                    {
                        using (var np = root.OpenSubKey("NonPackaged", false))
                        {
                            if (np == null) continue;
                            string[] npNames = np.GetSubKeyNames();
                            for (int j = 0; j < npNames.Length; j++)
                            {
                                using (var appKey = np.OpenSubKey(npNames[j], false))
                                {
                                    if (IsSubkeyInUse(appKey)) return true;
                                }
                            }
                        }
                    }
                    else
                    {
                        using (var sub = root.OpenSubKey(names[i], false))
                        {
                            if (IsSubkeyInUse(sub)) return true;
                        }
                    }
                }
            }
        }
        catch { }
        return false;
    }

    public static string CheckActiveRule(string appsCsv)
    {
        if (IsCapabilityActive("microphone") || IsCapabilityActive("webcam"))
            return "Meeting/MicCam";

        if (string.IsNullOrWhiteSpace(appsCsv)) return null;
        string[] rawList = appsCsv.Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries);
        var targets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < rawList.Length; i++)
        {
            string s = rawList[i].Trim().ToLowerInvariant();
            if (string.IsNullOrEmpty(s)) continue;
            if (!s.EndsWith(".exe")) s = s + ".exe";
            targets.Add(s);
        }
        if (targets.Count == 0) return null;

        IntPtr snap = Native.CreateToolhelp32Snapshot(Native.TH32CS_SNAPPROCESS, 0);
        if (snap == IntPtr.Zero || snap == new IntPtr(-1)) return null;
        try
        {
            var pe = new Native.PROCESSENTRY32W();
            pe.dwSize = (uint)Marshal.SizeOf(typeof(Native.PROCESSENTRY32W));
            if (Native.Process32FirstW(snap, ref pe))
            {
                do
                {
                    string exe = (pe.szExeFile ?? "").Trim().ToLowerInvariant();
                    if (!string.IsNullOrEmpty(exe) && targets.Contains(exe))
                        return "App:" + exe;
                }
                while (Native.Process32NextW(snap, ref pe));
            }
        }
        catch { }
        finally { Native.CloseHandle(snap); }
        return null;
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
    readonly MenuItem pauseItem, switcherItem, caelestiaItem, nextThemeItem, lowModeItem, rustGlItem, autoStartItem, saveIconsItem, restoreIconsItem, settingsItem, reloadItem, exitItem;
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
        hotkey.PressedId += delegate(int hid)
        {
            if (hid == 1) ShowMenu();
            else if (hid == 2) ToggleThemeSwitcher();
            else if (hid == 3) StepThemeWithOsd(1);
            else if (hid == 4) StepThemeWithOsd(-1);
            else if (hid == 5) SetCaelestiaShell(!Settings.CaelestiaShell);
            else if (hid == 6) OpenCaelestiaDrawer("launcher");
            else if (hid == 7) OpenCaelestiaDrawer("dashboard");
            else if (hid == 8) OpenCaelestiaDrawer("session");
            else if (hid == 9) OpenCaelestiaDrawer("utilities");
            else if (hid >= 10 && hid <= 14) SwitchCaelestiaWorkspace(hid - 10);
        };
        Log.Write(hotkeyOk ? "快捷键 Ctrl+Alt+H 已注册" : "快捷键 Ctrl+Alt+H 注册失败（可能被其他程序占用）");
        Log.Write("Kısayollar: Ctrl+Alt+T=" + swHotkeyOk + ", Ctrl+Alt+Right=" + nextHotkeyOk + ", Ctrl+Alt+Left=" + prevHotkeyOk
            + ", Caelestia(C/Space/D/P/U)=" + csHotkeyOk + "/" + csLaunchOk + "/" + csDashOk + "/" + csSessOk + "/" + csUtilOk);

        pauseItem = new MenuItem(I18n.T("trayPause"), delegate
        {
            manualPause = !manualPause;
            pauseItem.Checked = manualPause;
            ForEachWallpaper(delegate(WallpaperForm w) { w.SetManualPause(manualPause); });
        });
        switcherItem = new MenuItem(I18n.Ui("trayThemeSwitcher"), delegate { ToggleThemeSwitcher(); });
        caelestiaItem = new MenuItem(I18n.Ui("trayCaelestiaShell"), delegate { SetCaelestiaShell(!Settings.CaelestiaShell); });
        caelestiaItem.Checked = Settings.CaelestiaShell;
#if !HAS_WPF_VIDEO
        caelestiaItem.Enabled = false;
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
                "message", "theme=" + Settings.Theme + " rustOpenGl=" + Settings.RustOpenGl + " ownWebView2=" + wvCount + " nativeSettings=" + (nativeSettingsWin != null && !nativeSettingsWin.IsDisposed));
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
            else if (act == "scheme" && !string.IsNullOrEmpty(arg)) SetCaelestiaScheme(arg);
            else if (act == "wskey" && !string.IsNullOrEmpty(arg)) SetCaelestiaWsHotkey(arg);
            else if (act != "status") return Json.Obj("ok", false, "error", "unknown caelestia action: " + act);
            return Json.Obj("ok", true, "caelestiaShell", Settings.CaelestiaShell, "caelestiaScheme", Settings.CaelestiaScheme, "caelestiaAppBar", Settings.CaelestiaAppBar,
                "caelestiaHideTaskbar", Settings.CaelestiaHideTaskbar, "caelestiaWinKey", Settings.CaelestiaWinKey,
                "caelestiaWsHotkey", Settings.CaelestiaWsHotkey,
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
#endif
        Log.Write("切换主题（Native UI）：" + id);
    }

    public void SetCaelestiaShellFromUi(bool enabled) { SetCaelestiaShell(enabled); }
    public void SetCaelestiaSchemeFromUi(string scheme) { SetCaelestiaScheme(scheme); }
    public void SetCaelestiaWsHotkeyFromUi(string preset) { SetCaelestiaWsHotkey(preset); }
    public void SetCaelestiaHideTaskbarFromUi(bool enabled) { SetCaelestiaHideTaskbar(enabled); }
    public void SetCaelestiaWinKeyFromUi(bool enabled) { SetCaelestiaWinKey(enabled); }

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

    void RefreshCaelestiaWorkspaceHotkeys()
    {
        for (int id = 10; id <= 14; id++) hotkey.Unregister(id);
#if HAS_WPF_VIDEO
        string preset = (Settings.CaelestiaWsHotkey ?? "alt").Trim().ToLowerInvariant();
        if (!Settings.CaelestiaShell || preset == "off") return;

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
        Log.Write("Caelestia workspace hotkeys (" + preset + "): " + okCount + "/5 registered");
#endif
    }

    public void SwitchCaelestiaWorkspace(int index)
    {
        if (exiting) return;
#if HAS_WPF_VIDEO
        if (caelestiaShell != null && Settings.CaelestiaShell) caelestiaShell.SwitchWorkspace(index);
        else WinVirtualDesktopBridge.SwitchToIndex(index);
#endif
    }

    public void SetCaelestiaShell(bool enabled)
    {
        if (exiting) return;
#if HAS_WPF_VIDEO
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
#endif
        BroadcastCaelestiaState();
    }

    public void SetCaelestiaHideTaskbar(bool enabled)
    {
        Settings.CaelestiaHideTaskbar = enabled;
        SaveSoon();
#if HAS_WPF_VIDEO
        if (caelestiaShell != null) caelestiaShell.SyncTaskbarHidden();
#endif
        BroadcastCaelestiaState();
    }

    public void SetCaelestiaWinKey(bool enabled)
    {
        Settings.CaelestiaWinKey = enabled;
        SaveSoon();
#if HAS_WPF_VIDEO
        if (caelestiaShell != null) caelestiaShell.SyncSuperKeyHook();
#endif
        BroadcastCaelestiaState();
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
                ? "Bu paket Cargo ile yerel kod (.dll) derleyip çalıştıracaktır."
                : "Bu paket yerel çalıştırılabilir kod (.dll) içermektedir.";
            string prompt = "\"" + scan.Name + "\" yerel Rust + OpenGL 3.3 eklentisi olarak içe aktarılsın mı?\n\n" + kindNote;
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
                    "caelestiaWsHotkey", Settings.CaelestiaWsHotkey)));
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

static class WebCustomHelper
{
    public const string CustomHost = "custom.local";
    public const string CustomBaseUrl = "https://" + CustomHost + "/";

    public static void Attach(CoreWebView2 core, string pageDir)
    {
        // WebView2's SetVirtualHostNameToFolderMapping bypasses WebResourceRequested for mapped hosts (app.local),
        // so custom themes are mapped to their own virtual host (custom.local -> %LOCALAPPDATA%\DesklandPreview\themes).
        Directory.CreateDirectory(CustomThemes.Dir);
        core.SetVirtualHostNameToFolderMapping(CustomHost, CustomThemes.Dir, CoreWebView2HostResourceAccessKind.Allow);
    }

    public static string EncodePathSegments(string relPath)
    {
        if (string.IsNullOrEmpty(relPath)) return "";
        string[] segs = relPath.Replace('\\', '/').Split('/');
        var encoded = new List<string>(segs.Length);
        for (int i = 0; i < segs.Length; i++)
        {
            if (string.IsNullOrEmpty(segs[i])) continue;
            string s = segs[i];
            try { s = Uri.UnescapeDataString(s); } catch { }
            encoded.Add(Uri.EscapeDataString(s));
        }
        return string.Join("/", encoded.ToArray());
    }

    public static string PageUrl(string page)
    {
        if (!string.IsNullOrEmpty(page) && page.StartsWith("__custom/", StringComparison.Ordinal))
            return CustomBaseUrl + EncodePathSegments(page.Substring("__custom/".Length));
        return "https://app.local/" + EncodePathSegments(page);
    }
}

// 托盘和设置窗口共用 Deskland 图标；构建脚本会把图标复制到程序目录。
static class AppIcon
{
    public static Icon Create()
    {
        return new Icon(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "DesklandPreview.ico"));
    }

    static GraphicsPath RoundRect(Rectangle r, int radius)
    {
        int d = radius * 2;
        var p = new GraphicsPath();
        p.AddArc(r.X, r.Y, d, d, 180, 90);
        p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        p.CloseFigure();
        return p;
    }
}

// 设置窗口：普通的桌面窗口，里面用 WebView2 显示 prototype/settings.html
static class WebViewConfig
{
    public const string BrowserArguments =
        "--autoplay-policy=no-user-gesture-required"
        + " --disable-background-timer-throttling"
        + " --disable-renderer-backgrounding"
        + " --disable-backgrounding-occluded-windows";

        public static CoreWebView2CreationProperties CreateProperties()
        {
            var props = new CoreWebView2CreationProperties();
            props.UserDataFolder = Path.Combine(Log.DataDir, "WebView2");
            props.AdditionalBrowserArguments = BrowserArguments;
            return props;
        }

        // 壁纸用独立的缓存/进程目录：这样进入 Rust OpenGL 模式释放壁纸 WebView2 时，
        //  its 浏览器进程能独立退出（不受设置窗口共享进程影响），真正把内存还给系统。
        public static CoreWebView2CreationProperties CreateWallpaperProperties()
        {
            var props = new CoreWebView2CreationProperties();
            props.UserDataFolder = Path.Combine(Log.DataDir, "WebView2-Wall");
            props.AdditionalBrowserArguments = BrowserArguments;
            return props;
        }
}

// Tracks and deterministically terminates ONLY DiyarDesk's own WebView2 process trees
// (never touching other Windows apps' msedgewebview2.exe processes such as Widgets/Teams).
static class WebViewProcessGuard
{
    static readonly object Sync = new object();
    static readonly HashSet<uint> TrackedBrowserPids = new HashSet<uint>();
    static int Generation;

    public static void RegisterBrowserPid(uint pid)
    {
        if (pid == 0) return;
        lock (Sync)
        {
            TrackedBrowserPids.Add(pid);
            Generation++;
        }
    }

    public static void UnregisterBrowserPid(uint pid)
    {
        if (pid == 0) return;
        lock (Sync)
        {
            TrackedBrowserPids.Remove(pid);
        }
    }

    public static int CurrentGeneration
    {
        get { lock (Sync) return Generation; }
    }

    struct ProcInfo
    {
        public uint Pid;
        public uint ParentPid;
        public string ExeName;
    }

    static List<ProcInfo> SnapshotProcesses()
    {
        var list = new List<ProcInfo>(256);
        IntPtr snap = Native.CreateToolhelp32Snapshot(Native.TH32CS_SNAPPROCESS, 0);
        if (snap == IntPtr.Zero || snap == new IntPtr(-1)) return list;
        try
        {
            var pe = new Native.PROCESSENTRY32W();
            pe.dwSize = (uint)Marshal.SizeOf(typeof(Native.PROCESSENTRY32W));
            if (Native.Process32FirstW(snap, ref pe))
            {
                do
                {
                    list.Add(new ProcInfo { Pid = pe.th32ProcessID, ParentPid = pe.th32ParentProcessID, ExeName = pe.szExeFile ?? "" });
                } while (Native.Process32NextW(snap, ref pe));
            }
        }
        catch { }
        finally { Native.CloseHandle(snap); }
        return list;
    }

    static bool IsWebView2Exe(string name)
    {
        if (string.IsNullOrEmpty(name)) return false;
        return string.Equals(name, "msedgewebview2.exe", StringComparison.OrdinalIgnoreCase)
            || string.Equals(name, "msedgewebview2", StringComparison.OrdinalIgnoreCase);
    }

    // Collects all msedgewebview2.exe PIDs whose ancestor chain reaches any PID in rootPids.
    public static HashSet<uint> CollectWebViewPidsUnder(IEnumerable<uint> rootPids)
    {
        var roots = new HashSet<uint>();
        if (rootPids != null)
        {
            foreach (uint r in rootPids) if (r != 0) roots.Add(r);
        }
        var result = new HashSet<uint>();
        if (roots.Count == 0) return result;

        var procs = SnapshotProcesses();
        var children = new Dictionary<uint, List<ProcInfo>>();
        var byPid = new Dictionary<uint, ProcInfo>();
        for (int i = 0; i < procs.Count; i++)
        {
            var p = procs[i];
            byPid[p.Pid] = p;
            List<ProcInfo> list;
            if (!children.TryGetValue(p.ParentPid, out list))
            {
                list = new List<ProcInfo>();
                children[p.ParentPid] = list;
            }
            list.Add(p);
        }

        var visited = new HashSet<uint>();
        var queue = new Queue<uint>();
        foreach (uint r in roots)
        {
            if (visited.Add(r)) queue.Enqueue(r);
            ProcInfo info;
            if (byPid.TryGetValue(r, out info) && IsWebView2Exe(info.ExeName))
                result.Add(r);
        }

        while (queue.Count > 0)
        {
            uint cur = queue.Dequeue();
            List<ProcInfo> kids;
            if (!children.TryGetValue(cur, out kids)) continue;
            for (int i = 0; i < kids.Count; i++)
            {
                var k = kids[i];
                if (IsWebView2Exe(k.ExeName))
                {
                    result.Add(k.Pid);
                    if (visited.Add(k.Pid)) queue.Enqueue(k.Pid);
                }
            }
        }
        return result;
    }

    public static HashSet<uint> CollectAllOwnWebViewPids()
    {
        var roots = new List<uint>();
        try { roots.Add((uint)Process.GetCurrentProcess().Id); } catch { }
        lock (Sync)
        {
            foreach (uint pid in TrackedBrowserPids) roots.Add(pid);
        }
        return CollectWebViewPidsUnder(roots);
    }

    public static long OwnWebView2MemBytes()
    {
        var pids = CollectAllOwnWebViewPids();
        long total = 0;
        foreach (uint pid in pids)
        {
            try
            {
                using (Process p = Process.GetProcessById((int)pid))
                {
                    if (!p.HasExited && IsWebView2Exe(p.ProcessName))
                        total += p.WorkingSet64;
                }
            }
            catch { }
        }
        return total;
    }

    public static int OwnWebView2ProcessCount()
    {
        return CollectAllOwnWebViewPids().Count;
    }

    static bool AnyAlive(HashSet<uint> pids)
    {
        foreach (uint pid in pids)
        {
            try
            {
                using (Process p = Process.GetProcessById((int)pid))
                {
                    if (!p.HasExited && IsWebView2Exe(p.ProcessName)) return true;
                }
            }
            catch { }
        }
        return false;
    }

    static int KillPids(HashSet<uint> pids)
    {
        int killed = 0;
        foreach (uint pid in pids)
        {
            try
            {
                using (Process p = Process.GetProcessById((int)pid))
                {
                    if (!p.HasExited && IsWebView2Exe(p.ProcessName))
                    {
                        p.Kill();
                        killed++;
                    }
                }
            }
            catch { }
        }
        return killed;
    }

    // Disposes one specific WebView2 browser tree (wait briefly for graceful exit, then kill leftovers).
    public static void ScheduleTerminateBrowserTree(uint browserPid, HashSet<uint> preCapturedPids)
    {
        UnregisterBrowserPid(browserPid);
        var targets = new HashSet<uint>();
        if (preCapturedPids != null)
            foreach (uint p in preCapturedPids) targets.Add(p);
        if (browserPid != 0)
        {
            targets.Add(browserPid);
            foreach (uint p in CollectWebViewPidsUnder(new uint[] { browserPid }))
                targets.Add(p);
        }
        if (targets.Count == 0) return;

        ThreadPool.QueueUserWorkItem(delegate
        {
            try
            {
                GC.Collect();
                GC.WaitForPendingFinalizers();
                for (int i = 0; i < 8; i++)
                {
                    if (!AnyAlive(targets)) break;
                    Thread.Sleep(50);
                }
                if (browserPid != 0)
                {
                    foreach (uint p in CollectWebViewPidsUnder(new uint[] { browserPid }))
                        targets.Add(p);
                }
                int killed = KillPids(targets);
                if (killed > 0) Log.Write("WebView2 artık süreçleri sonlandırıldı: " + killed + " adet (root PID=" + browserPid + ")");
            }
            catch { }
        });
    }

    // Terminates ALL DiyarDesk-owned msedgewebview2.exe processes (both wallpaper & settings).
    // Only kills newly-discovered children if no new WebView2 session started in the meantime.
    public static void ScheduleTerminateAllOwn(string reason)
    {
        int gen;
        var initial = CollectAllOwnWebViewPids();
        lock (Sync)
        {
            gen = Generation;
            TrackedBrowserPids.Clear();
        }

        ThreadPool.QueueUserWorkItem(delegate
        {
            try
            {
                GC.Collect();
                GC.WaitForPendingFinalizers();
                for (int i = 0; i < 9; i++)
                {
                    if (CurrentGeneration != gen) return;
                    var now = CollectAllOwnWebViewPids();
                    foreach (uint p in now) initial.Add(p);
                    if (!AnyAlive(initial)) break;
                    Thread.Sleep(50);
                }
                if (CurrentGeneration != gen) return;
                foreach (uint p in CollectAllOwnWebViewPids()) initial.Add(p);
                int killed = KillPids(initial);
                Thread.Sleep(80);
                int remaining = (CurrentGeneration == gen) ? OwnWebView2ProcessCount() : -1;
                Log.Write("Tüm DiyarDesk WebView2 süreçleri temizlendi (" + (reason ?? "") + "): zorla sonlandırılan=" + killed + ", kalan=" + remaining);
            }
            catch { }
        });
    }
}

static class WebViewSecurity
{
    static readonly HashSet<string> AllowedHosts = new HashSet<string>(
        new string[] { "app.local", "custom.local", "audio.local", "share.local" },
        StringComparer.OrdinalIgnoreCase);

    static readonly HashSet<string> AllowedMessageHosts = new HashSet<string>(
        new string[] { "app.local", "custom.local" },
        StringComparer.OrdinalIgnoreCase);

    const string CspPolicy =
        "default-src 'self' https://app.local https://custom.local https://audio.local https://share.local data: blob:; "
        + "script-src 'self' https://app.local https://custom.local 'unsafe-inline' 'unsafe-eval' data: blob:; "
        + "style-src 'self' https://app.local https://custom.local 'unsafe-inline' data: blob:; "
        + "img-src 'self' https://app.local https://custom.local https://share.local data: blob:; "
        + "media-src 'self' https://app.local https://custom.local https://audio.local https://share.local data: blob:; "
        + "font-src 'self' https://app.local https://custom.local data: blob:; "
        + "connect-src 'self' https://app.local https://custom.local https://audio.local https://share.local data: blob:; "
        + "frame-src 'self' https://app.local https://custom.local data: blob:; "
        + "object-src 'none'; "
        + "base-uri 'self'; "
        + "form-action 'none';";

    static readonly string CspInjectJs =
        "(function(){try{"
        + "if(document.querySelector('meta[http-equiv=\"Content-Security-Policy\"]'))return;"
        + "var m=document.createElement('meta');"
        + "m.setAttribute('http-equiv','Content-Security-Policy');"
        + "m.setAttribute('content'," + Json.Stringify(CspPolicy) + ");"
        + "(document.head||document.documentElement).insertBefore(m,(document.head||document.documentElement).firstChild);"
        + "}catch(e){}})();";

    public static bool IsAllowedLocalUri(string uri)
    {
        if (string.IsNullOrEmpty(uri)) return false;
        Uri parsed;
        if (!Uri.TryCreate(uri, UriKind.Absolute, out parsed)) return false;
        string scheme = parsed.Scheme.ToLowerInvariant();
        if (scheme == "about" || scheme == "data" || scheme == "blob") return true;
        if (scheme == "https" && AllowedHosts.Contains(parsed.Host)) return true;
        return false;
    }

    public static bool IsAllowedMessageSource(string source)
    {
        if (string.IsNullOrEmpty(source)) return false;
        Uri parsed;
        if (!Uri.TryCreate(source, UriKind.Absolute, out parsed)) return false;
        return string.Equals(parsed.Scheme, "https", StringComparison.OrdinalIgnoreCase)
            && AllowedMessageHosts.Contains(parsed.Host);
    }

    public static bool IsSafeExternalHttpUri(string uri)
    {
        if (string.IsNullOrEmpty(uri)) return false;
        Uri parsed;
        if (!Uri.TryCreate(uri, UriKind.Absolute, out parsed)) return false;
        string scheme = parsed.Scheme.ToLowerInvariant();
        return (scheme == "http" || scheme == "https") && !AllowedHosts.Contains(parsed.Host);
    }

    public static void OpenExternalUrl(string uri)
    {
        if (!IsSafeExternalHttpUri(uri)) return;
        try { Process.Start(new ProcessStartInfo(uri) { UseShellExecute = true }); }
        catch (Exception ex) { Log.Write("打开外部链接失败：" + ex.Message); }
    }

    public static void Harden(CoreWebView2 core, bool allowExternalLinks)
    {
        core.Settings.AreDefaultContextMenusEnabled = false;
        core.Settings.AreDefaultScriptDialogsEnabled = false;
        core.Settings.AreHostObjectsAllowed = false;
        core.Settings.AreDevToolsEnabled = Program.DebugMode;
        core.Settings.IsStatusBarEnabled = false;
        core.Settings.IsZoomControlEnabled = false;

        core.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All);
        core.WebResourceRequested += delegate(object s, CoreWebView2WebResourceRequestedEventArgs a)
        {
            if (IsAllowedLocalUri(a.Request.Uri)) return;
            a.Response = core.Environment.CreateWebResourceResponse(null, 403, "Blocked", "Content-Type: text/plain");
        };
        core.NavigationStarting += delegate(object s, CoreWebView2NavigationStartingEventArgs a)
        {
            if (IsAllowedLocalUri(a.Uri)) return;
            a.Cancel = true;
            if (allowExternalLinks) OpenExternalUrl(a.Uri);
        };
        core.FrameNavigationStarting += delegate(object s, CoreWebView2NavigationStartingEventArgs a)
        {
            if (IsAllowedLocalUri(a.Uri)) return;
            a.Cancel = true;
        };
        core.NewWindowRequested += delegate(object s, CoreWebView2NewWindowRequestedEventArgs a)
        {
            a.Handled = true;
            if (allowExternalLinks) OpenExternalUrl(a.Uri);
        };
    }

    public static System.Threading.Tasks.Task InjectCspAsync(CoreWebView2 core)
    {
        return core.AddScriptToExecuteOnDocumentCreatedAsync(CspInjectJs);
    }
}

class SettingsForm : Form
{
    WebView2 web;
    readonly HostContext host;
    readonly string pageDir;
    uint browserPid;
    bool webDisposed;
    System.Windows.Forms.Timer memTimer;

    public SettingsForm(string pageDir, HostContext host)
    {
        this.pageDir = pageDir;
        this.host = host;
        Text = "DiyarDesk";
        AccessibleName = "DiyarDesk";
        ShowIcon = true;
        Icon = AppIcon.Create();
        StartPosition = FormStartPosition.CenterScreen;
        float s = Native.GetDpiForSystem() / 96f;       // 进程按物理像素工作，窗口尺寸要自己按缩放比例算
        ClientSize = new Size((int)(1120 * s), (int)(800 * s));     // 左边主题排三列，右边上面预览、下面参数
        MinimumSize = new Size((int)(940 * s), (int)(680 * s));
        BackColor = Color.White;

        web = new WebView2();
        web.Dock = DockStyle.Fill;
        web.DefaultBackgroundColor = BackColor;
        web.CreationProperties = WebViewConfig.CreateProperties();
        Controls.Add(web);
    }

    // 标题栏（系统原生那条）刷成和页面底色一样：settings.html 跟随系统深浅色（浅 #ffffff / 深 #171717），
    // 标题栏也按系统深浅色取同一个颜色。DWMWA_CAPTION_COLOR / 深色模式要 Win11，旧系统调用失败就保持系统原样
    void ThemeTitleBar()
    {
        bool light = true;
        try
        {
            object v = Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme", 1);
            light = v == null || Convert.ToInt32(v) != 0;
        }
        catch { }
        int dark = light ? 0 : 1;
        int color = light ? 0x00FFFFFF : 0x00171717;      // COLORREF 是 0x00BBGGRR
        Native.DwmSetWindowAttribute(Handle, 20, ref dark, 4);    // DWMWA_USE_IMMERSIVE_DARK_MODE：标题文字、按钮跟着深浅色
        Native.DwmSetWindowAttribute(Handle, 35, ref color, 4);   // DWMWA_CAPTION_COLOR
    }
    protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); ThemeTitleBar(); }
    protected override void WndProc(ref Message m)
    {
        if (m.Msg == 0x001A /* WM_SETTINGCHANGE */) ThemeTitleBar();   // 系统切深浅色时标题栏跟着换
        else if (m.Msg == 0x02E0 /* WM_DPICHANGED */ && m.LParam != IntPtr.Zero)
        {
            try
            {
                var suggested = (Native.RECT)Marshal.PtrToStructure(m.LParam, typeof(Native.RECT));
                Native.SetWindowPos(Handle, IntPtr.Zero, suggested.Left, suggested.Top,
                    suggested.Right - suggested.Left, suggested.Bottom - suggested.Top,
                    Native.SWP_NOACTIVATE | Native.SWP_NOZORDER);
            }
            catch { }
        }
        base.WndProc(ref m);
    }

    protected override async void OnShown(EventArgs e)
    {
        base.OnShown(e);
        try
        {
            if (web == null || webDisposed || IsDisposed) return;
            await web.EnsureCoreWebView2Async(null);
            if (IsDisposed || webDisposed || web == null)
            {
                DisposeWebViewTree();
                return;
            }
            var core = web.CoreWebView2;
            try
            {
                browserPid = core.BrowserProcessId;
                WebViewProcessGuard.RegisterBrowserPid(browserPid);
            }
            catch { }
            core.SetVirtualHostNameToFolderMapping("app.local", pageDir, CoreWebView2HostResourceAccessKind.Allow);
            string audioDir = Path.Combine(InstallProfile.DataDir, "audio");
            Directory.CreateDirectory(audioDir);
            core.SetVirtualHostNameToFolderMapping("audio.local", audioDir, CoreWebView2HostResourceAccessKind.Allow);
            WebCustomHelper.Attach(core, pageDir);
            WebViewSecurity.Harden(core, true);
            try { await WebViewSecurity.InjectCspAsync(core); } catch { }
            if (IsDisposed || webDisposed || web == null)
            {
                DisposeWebViewTree();
                return;
            }
            core.WebMessageReceived += delegate(object s, CoreWebView2WebMessageReceivedEventArgs a)
            {
                if (!WebViewSecurity.IsAllowedMessageSource(a.Source)) return;
                try { host.OnSettingsMessage(a.TryGetWebMessageAsString()); }
                catch (Exception ex) { Log.Write("处理设置消息失败：" + ex.Message); }
            };
            string settingsUrl = "https://app.local/settings.html?v=" + Uri.EscapeDataString(Application.ProductVersion);
            Log.Write("设置页面：" + settingsUrl);
            core.Navigate(settingsUrl);
            if (memTimer == null)
            {
                memTimer = new System.Windows.Forms.Timer();
                memTimer.Interval = 2500;
                memTimer.Tick += delegate
                {
                    if (IsDisposed || webDisposed || web == null || web.CoreWebView2 == null) return;
                    double wvMb = Math.Round(WebViewProcessGuard.OwnWebView2MemBytes() / 1048576.0, 1);
                    Post(Json.Stringify(Json.Obj("t", "memStats",
                        "ramMb", HostContext.TotalHostRamMb(),
                        "hostMb", HostContext.OwnHostRamMb(),
                        "webview2Mb", wvMb)));
                };
                memTimer.Start();
            }
        }
        catch (Exception ex)
        {
            if (IsDisposed || webDisposed) return;
            Log.Write("设置窗口启动失败：" + ex);
            MessageBox.Show(I18n.T("errSettings", "msg", ex.Message), "DiyarDesk");
            Close();
        }
    }

    public void DisposeWebViewTree()
    {
        if (memTimer != null)
        {
            try { memTimer.Stop(); memTimer.Dispose(); } catch { }
            memTimer = null;
        }
        if (webDisposed) return;
        webDisposed = true;
        uint pid = browserPid;
        try { if (pid == 0 && web != null && web.CoreWebView2 != null) pid = web.CoreWebView2.BrowserProcessId; } catch { }
        HashSet<uint> prePids = pid != 0 ? WebViewProcessGuard.CollectWebViewPidsUnder(new uint[] { pid }) : null;
        if (web != null)
        {
            var w = web;
            web = null;
            try { Controls.Remove(w); } catch { }
            try { w.Dispose(); } catch { }
        }
        browserPid = 0;
        WebViewProcessGuard.ScheduleTerminateBrowserTree(pid, prePids);
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        DisposeWebViewTree();
        base.OnFormClosed(e);
    }

    public void Post(string json)
    {
        // 设置窗口是临时窗口：它的 WebView2 失效就先不发（关掉重开即恢复），别把异常抛回壁纸的轮询
        try { if (!IsDisposed && !webDisposed && web != null && web.CoreWebView2 != null) web.CoreWebView2.PostWebMessageAsString(json); }
        catch { }
    }

    // 分享的图片 / 动画所在的文件夹：映射成 https://share.local/，设置页可以直接显示、播放
    bool shareMapped;
    public void MapShareFolder(string dir)
    {
        if (shareMapped || IsDisposed || webDisposed || web == null || web.CoreWebView2 == null) return;
        web.CoreWebView2.SetVirtualHostNameToFolderMapping("share.local", dir, CoreWebView2HostResourceAccessKind.Allow);
        shareMapped = true;
    }
}

class WallpaperForm : Form
{
    WebView2 web;
    readonly System.Windows.Forms.Timer iconTimer, fgTimer, winTimer;
    readonly string pageDir;
    readonly IconReader reader = new IconReader();
    readonly Screen targetScreen;
    readonly bool spanAll;
    readonly bool duplicateIcons;
    Rectangle screen;
    IntPtr parentHwnd, insertAfter;
    string lastIcons = "";
    string lastWindows = "";
    int lastPause = -1;
    bool manualPause, lowMode, disableAutoPause, shuttingDown, allowMoveIcons;
    bool sessionLocked, lastOnBattery, lastReducedMotion, hasPerfSent;
    bool systemEventsBound;
    long lastMoveIconsMs;

    public bool Fatal { get; private set; }
    public bool Is24H2NoRedirectionBitmap { get; private set; }
    public bool IsRaisedDesktop { get { return raised; } }
    public string WebViewVersion { get; private set; }

    string page;                                        // 当前主题的页面（themes.json 里的 page）
    string themeId;                                     // 当前主题 ID（供 Rust OpenGL 引擎切换）
    int pendingTransitionDir;
    public Func<string> SettingsJson;                   // 页面就绪时先发给它的设置消息
    public Func<string> VirtualStateJson;
    public event Action<bool> AudioPlayChanged;
    public event Action<object> VirtualIconsSaved;
    public event Action<object> VirtualBarCollapsedSaved;
    public event Action<string> IconsChanged;           // 图标变化时转给设置窗口的预览
    public event Action<bool> PauseChanged;
    public string LastIcons { get { return lastIcons; } }
    protected override bool ShowWithoutActivation { get { return true; } }

    protected override CreateParams CreateParams
    {
        get
        {
            CreateParams cp = base.CreateParams;
            cp.ExStyle = (cp.ExStyle & ~Native.WS_EX_APPWINDOW)
                | Native.WS_EX_TOOLWINDOW
                | Native.WS_EX_NOACTIVATE;
            return cp;
        }
    }

    public WallpaperForm(string pageDir, string page, bool manualPause, bool lowMode, bool disableAutoPause = false,
        Screen targetScreen = null, bool spanAll = false, bool duplicateIcons = false)
    {
        this.pageDir = pageDir;
        this.page = page;
        this.themeId = Settings.Theme ?? "";
        this.manualPause = manualPause;
        this.lowMode = lowMode;
        this.disableAutoPause = disableAutoPause;
        this.targetScreen = targetScreen;
        this.spanAll = spanAll;
        this.duplicateIcons = duplicateIcons;
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        screen = Screen.PrimaryScreen.Bounds;
        Bounds = screen;
        ClientSize = screen.Size;
        BackColor = Color.FromArgb(26, 163, 196);
        Text = "DesklandWindow";

        iconTimer = new System.Windows.Forms.Timer();
        iconTimer.Interval = lowMode ? 1500 : 400;
        iconTimer.Tick += delegate { PollIcons(); };
        fgTimer = new System.Windows.Forms.Timer();
        fgTimer.Interval = lowMode ? 1000 : 500;
        fgTimer.Tick += delegate { PollForeground(); };
        winTimer = new System.Windows.Forms.Timer();
        winTimer.Interval = lowMode ? 320 : 120;
        winTimer.Tick += delegate { PollWindows(); };
    }

    uint webBrowserPid;

    WebView2 CreateWebViewControl()
    {
        var c = new WebView2();
        c.Bounds = new Rectangle(0, 0, screen.Width, screen.Height);
        c.Dock = DockStyle.Fill;
        c.DefaultBackgroundColor = BackColor;
        c.CreationProperties = WebViewConfig.CreateWallpaperProperties();
        return c;
    }

    WebView2 EnsureWebViewControl()
    {
        if (web == null || web.IsDisposed)
        {
            web = CreateWebViewControl();
            Controls.Add(web);
        }
        return web;
    }

    public bool NativeGlActive { get { return glHost != null && glHost.IsRunning; } }
    public bool NativeVideoActive { get { return videoHost != null && videoHost.IsRunning; } }

    // 进入 Rust OpenGL 或 Yerel Video 模式时调用：隐藏并彻底释放壁纸 WebView2，并确保其浏览器进程树完全退出。
    public void ReleaseWallpaperWebView()
    {
        if (shuttingDown || IsDisposed) return;
        if ((glHost == null || !glHost.IsRunning) && (videoHost == null || !videoHost.IsRunning)) return;
        uint pid = webBrowserPid;
        if (web != null)
        {
            try { if (pid == 0 && web.CoreWebView2 != null) pid = web.CoreWebView2.BrowserProcessId; } catch { }
            HashSet<uint> prePids = pid != 0 ? WebViewProcessGuard.CollectWebViewPidsUnder(new uint[] { pid }) : null;
            var old = web;
            web = null;
            webInitialized = false;
            hookWebReady = false;
            webBrowserPid = 0;
            try { old.Visible = false; } catch { }
            try { Controls.Remove(old); } catch { }
            try { old.Dispose(); } catch { }
            if (pid != 0 || (prePids != null && prePids.Count > 0))
            {
                WebViewProcessGuard.ScheduleTerminateBrowserTree(pid, prePids);
                Log.Write("壁纸 WebView2 已释放（Rust OpenGL 模式，root PID=" + pid + "），其浏览器进程树正在终止");
            }
        }
        else if (pid != 0)
        {
            webBrowserPid = 0;
            WebViewProcessGuard.ScheduleTerminateBrowserTree(pid, null);
        }
    }

    public uint BrowserProcessId
    {
        get
        {
            try { return (web != null && !web.IsDisposed && web.CoreWebView2 != null) ? web.CoreWebView2.BrowserProcessId : 0u; }
            catch { return 0u; }
        }
    }

    bool rulePause;
    string rulePauseReason = "";
    public void SetRulePause(bool v, string reason)
    {
        if (rulePause == v && rulePauseReason == (reason ?? "")) return;
        rulePause = v;
        rulePauseReason = reason ?? "";
        lastPause = -1;
        PollForeground();
    }
    public void SetManualPause(bool v) { manualPause = v; PollForeground(); }
    public void SetDisableAutoPause(bool v) { disableAutoPause = v; lastPause = -1; PollForeground(); }

    void ApplyWebViewLowMode(bool enabled)
    {
        if (web == null || web.CoreWebView2 == null) return;
        try
        {
            web.CoreWebView2.MemoryUsageTargetLevel = (enabled && lastPause == 1)
                ? CoreWebView2MemoryUsageTargetLevel.Low
                : CoreWebView2MemoryUsageTargetLevel.Normal;
        }
        catch { }
    }

    public void SetLowMode(bool v)
    {
        lowMode = v;
        iconTimer.Interval = v ? 1500 : 400;
        fgTimer.Interval = v ? 1000 : 500;
        winTimer.Interval = v ? 320 : 120;
        ApplyWebViewLowMode(v);
        if (glHost != null) glHost.SetLowMode(v);
        Post(Json.Stringify(Json.Obj("t", "lowMode", "v", v)));
        lastPause = -1;
        PollForeground();
    }

    // ---- 一键分享：请页面画一张打好马赛克的桌面图（页面不截屏，只用图标的位置） ----
    Action<string, string, string> snapshotDone;           // (缩略图, 整张 PNG, 出错信息)
    System.Windows.Forms.Timer snapshotTimeout;
    public void RequestSnapshot(Action<string, string, string> done, object opts = null)
    {
        if (web == null || web.CoreWebView2 == null) { done(null, null, I18n.T("errNotReady")); return; }
        if (snapshotDone != null) { done(null, null, I18n.T("errBusyImage")); return; }
        snapshotDone = done;
        snapshotTimeout = new System.Windows.Forms.Timer();
        snapshotTimeout.Interval = 20000;
        snapshotTimeout.Tick += delegate { FinishSnapshot(null, null, I18n.T("errImageTimeout")); };
        snapshotTimeout.Start();
        string payload = opts != null ? Json.Stringify(Json.Obj("t", "snapshot", "opts", opts)) : "{\"t\":\"snapshot\"}";
        try { web.CoreWebView2.PostWebMessageAsString(payload); }
        catch (InvalidOperationException ex) { FinishSnapshot(null, null, I18n.T("errNotReady")); WebDead(ex); }
        catch (COMException ex) { FinishSnapshot(null, null, I18n.T("errNotReady")); WebDead(ex); }
    }
    void OnSnapshot(string msg)
    {
        string[] p = msg.Split(new[] { '|' }, 3);
        if (p.Length < 3) FinishSnapshot(null, null, I18n.T("errBadData"));
        else if (p[1] == "error") FinishSnapshot(null, null, p[2]);
        else FinishSnapshot(p[1], p[2], null);
    }
    void FinishSnapshot(string thumb, string png, string err)
    {
        if (snapshotTimeout != null) { snapshotTimeout.Stop(); snapshotTimeout.Dispose(); snapshotTimeout = null; }
        var done = snapshotDone;
        snapshotDone = null;
        if (done != null) done(thumb, png, err);
    }

    // ---- 分享动画：按当前图标布局录制主题动画，途中发进度，录完发 "record|格式|封面|整段视频" ----
    Action<string, string, string, string> recordDone;    // (格式, 封面, 整段视频, 出错信息)
    System.Windows.Forms.Timer recordTimeout;
    public event Action<string> RecordProgress;            // 0..1（字符串）
    public void RequestRecording(Action<string, string, string, string> done, object opts = null)
    {
        if (web == null || web.CoreWebView2 == null) { done(null, null, null, I18n.T("errNotReady")); return; }
        if (recordDone != null) { done(null, null, null, I18n.T("errBusyVideo")); return; }
        recordDone = done;
        recordTimeout = new System.Windows.Forms.Timer();
        recordTimeout.Interval = 45000;
        recordTimeout.Tick += delegate { FinishRecord(null, null, null, I18n.T("errVideoTimeout")); };
        recordTimeout.Start();
        string payload = opts != null ? Json.Stringify(Json.Obj("t", "record", "opts", opts)) : "{\"t\":\"record\"}";
        try { web.CoreWebView2.PostWebMessageAsString(payload); }
        catch (InvalidOperationException ex) { FinishRecord(null, null, null, I18n.T("errNotReady")); WebDead(ex); }
        catch (COMException ex) { FinishRecord(null, null, null, I18n.T("errNotReady")); WebDead(ex); }
    }
    void OnRecord(string msg)
    {
        string[] p = msg.Split(new[] { '|' }, 4);
        if (p.Length >= 3 && p[1] == "error") FinishRecord(null, null, null, msg.Substring(13));
        else if (p.Length < 4) FinishRecord(null, null, null, I18n.T("errBadData"));
        else FinishRecord(p[1], p[2], p[3], null);
    }
    void FinishRecord(string mime, string poster, string video, string err)
    {
        if (recordTimeout != null) { recordTimeout.Stop(); recordTimeout.Dispose(); recordTimeout = null; }
        var done = recordDone;
        recordDone = null;
        if (done != null) done(mime, poster, video, err);
    }
    public void Reload()
    {
        reader.ResetOrbitalPositions();
        if (glHost != null && glHost.IsRunning)
        {
            if (SettingsJson != null) glHost.PostJson(SettingsJson());
            lastIcons = ""; lastPause = -1; PollIcons(); PollForeground();
            return;
        }
        if (web == null || web.CoreWebView2 == null) return;
        try { web.CoreWebView2.Reload(); }
        catch (InvalidOperationException ex) { WebDead(ex); }
        catch (COMException ex) { WebDead(ex); }
    }
    public void Post(string json)
    {
        if (glHost != null && glHost.IsRunning)
        {
            glHost.PostJson(json);
            return;
        }
        if (videoHost != null && videoHost.IsRunning)
        {
            try
            {
                var m = Json.Parse(json) as Dictionary<string, object>;
                if (m != null)
                {
                    object tObj;
                    string kind = m.TryGetValue("t", out tObj) ? tObj as string : null;
                    if (kind == "pause")
                    {
                        object vObj;
                        if (m.TryGetValue("v", out vObj) && vObj is bool)
                            videoHost.SetPaused((bool)vObj);
                    }
                    else if (kind == "settings")
                    {
                        var dict = m.ContainsKey("params") ? m["params"] as Dictionary<string, object> : Settings.For(themeId);
                        double spd = 1.0, bright = 1.0;
                        object v;
                        if (dict != null && dict.TryGetValue("speed", out v)) try { spd = Convert.ToDouble(v); } catch { }
                        if (dict != null && dict.TryGetValue("brightness", out v)) try { bright = Convert.ToDouble(v); } catch { }
                        videoHost.UpdateParams(spd, bright);
                    }
                }
            }
            catch { }
            return;
        }
        if (web == null || web.CoreWebView2 == null) return;
        try { web.CoreWebView2.PostWebMessageAsString(json); }
        catch (InvalidOperationException ex) { WebDead(ex); }
        catch (COMException ex) { WebDead(ex); }
    }

    static bool IsNativeGlPage(string p)
    {
        return string.Equals(p, "material-impulse-gl.html", StringComparison.OrdinalIgnoreCase)
            || string.Equals(p, "ai-mascots.html", StringComparison.OrdinalIgnoreCase)
            || string.Equals(p, "cat-shore.html", StringComparison.OrdinalIgnoreCase)
            || string.Equals(p, "persephone.html", StringComparison.OrdinalIgnoreCase)
            || string.Equals(p, "eye-within-words.html", StringComparison.OrdinalIgnoreCase)
            || string.Equals(p, "cosmic-eye.html", StringComparison.OrdinalIgnoreCase)
            || string.Equals(p, "ascii-clownfish.html", StringComparison.OrdinalIgnoreCase)
            || string.Equals(p, "ascii-jellyfish.html", StringComparison.OrdinalIgnoreCase)
            || string.Equals(p, "ascii-shark.html", StringComparison.OrdinalIgnoreCase)
            || string.Equals(p, "ascii-lotus.html", StringComparison.OrdinalIgnoreCase)
            || string.Equals(p, "ascii-cat-knight.html", StringComparison.OrdinalIgnoreCase)
            || string.Equals(p, "turkish-flag.html", StringComparison.OrdinalIgnoreCase)
            || string.Equals(p, "lull-focus.html", StringComparison.OrdinalIgnoreCase);
    }

    static readonly HashSet<string> NativeGlThemes = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "material-impulse-gl", "material-impulse", "liquidglass", "thinking-orbs", "solar-system",
        "studio-glass", "beach", "meadow", "desert", "rosebrook", "glade", "zen-archipelago",
        "aurora", "polarnight", "quietsnow", "winter", "neumorph", "claymorph", "neobrutalism",
        "voxelcraft", "papercut", "istanbul", "software-world", "rift", "strike", "pocket", "roach",
        "ai-mascots", "cat-shore", "persephone", "eye-within-words", "cosmic-eye",
        "ascii-clownfish", "ascii-jellyfish", "ascii-shark", "ascii-lotus", "ascii-cat-knight",
        "turkish-flag", "lull-focus"
    };

    public static bool IsNativeGlTheme(string tid)
    {
        return !string.IsNullOrEmpty(tid) && (NativeGlThemes.Contains(tid) || CustomThemes.IsCustomGlThemeId(tid));
    }

    public static bool IsNativeVideoTheme(string tid)
    {
        string vpath = WinMpvBackend.FindThemeVideo(tid);
        if (string.IsNullOrEmpty(vpath)) return false;
        return NativeVideoHost.IsAvailable()
            || (Settings.PreferMpv && !string.IsNullOrEmpty(WinMpvBackend.FindMpvExe()));
    }

    static bool ShouldUseExternalMpv(string tid)
    {
        return Settings.PreferMpv
            && !string.IsNullOrEmpty(WinMpvBackend.FindMpvExe())
            && !string.IsNullOrEmpty(WinMpvBackend.FindThemeVideo(tid));
    }

    static bool ShouldUseNativeVideo(string tid)
    {
        return NativeVideoHost.IsAvailable()
            && (Settings.RustOpenGl || Settings.PreferMpv)
            && !ShouldUseExternalMpv(tid)
            && !string.IsNullOrEmpty(WinMpvBackend.FindThemeVideo(tid));
    }

    static bool ShouldUseNativeGl(string pageName, string tid)
    {
        if (!NativeGlHost.IsAvailable()) return false;
        if (CustomThemes.IsCustomGlThemeId(tid)) return true;
        if (IsNativeGlPage(pageName)) return true;
        if (!Settings.RustOpenGl) return false;
        return !string.IsNullOrEmpty(tid) && NativeGlThemes.Contains(tid);
    }

    static bool IsImpulseThemeId(string tid)
    {
        return string.Equals(tid, "material-impulse", StringComparison.OrdinalIgnoreCase)
            || string.Equals(tid, "material-impulse-gl", StringComparison.OrdinalIgnoreCase);
    }

    void SyncNativeGlThemeState()
    {
        if (glHost == null || !glHost.IsRunning) return;
        string tid = !string.IsNullOrEmpty(themeId) ? themeId : (Settings.Theme ?? "material-impulse-gl");
        bool isSolar = string.Equals(tid, "solar-system", StringComparison.OrdinalIgnoreCase);
        allowMoveIcons = isSolar && (targetScreen == null || targetScreen.Primary || spanAll);
        if (!allowMoveIcons) reader.ResetOrbitalPositions();
        Rectangle wa = Screen.PrimaryScreen.WorkingArea;
        int wLeft = Math.Max(0, wa.Left - screen.Left);
        int wTop = Math.Max(0, wa.Top - screen.Top);
        int wRight = Math.Max(0, screen.Right - wa.Right);
        int wBottom = Math.Max(0, screen.Bottom - wa.Bottom);
        glHost.PostJson(Json.Stringify(Json.Obj(
            "t", "hostCaps",
            "moveIcons", allowMoveIcons,
            "orbitUi", allowMoveIcons,
            "lang", I18n.Code,
            "workInsets", new object[] { wLeft, wTop, wRight, wBottom }
        )));
        glHost.SetLowMode(lowMode);
        glHost.PostJson(Json.Stringify(Json.Obj("t", "lowMode", "v", lowMode)));
        string trKind = Settings.TransitionStyle ?? "grow";
        glHost.PostJson(Json.Stringify(Json.Obj(
            "t", "theme",
            "id", tid,
            "transition", Json.Obj(
                "kind", trKind,
                "duration", Settings.TransitionDuration,
                "angle", 30.0,
                "dir", pendingTransitionDir,
                "origin", new object[] { 0.5, 0.5 }
            )
        )));
        pendingTransitionDir = 0;
        string customGlMsg = CustomThemes.BuildCustomGlMessage(tid);
        if (!string.IsNullOrEmpty(customGlMsg)) glHost.PostJson(customGlMsg);
        glHost.PostJson(EnvironmentHelper.BuildSolarMessage(Settings.SolarSync));
        if (SettingsJson != null) glHost.PostJson(SettingsJson());
        SetMediaSubscribed(IsImpulseThemeId(tid) || string.Equals(tid, "lull-focus", StringComparison.OrdinalIgnoreCase));
        lastIcons = ""; lastWindows = ""; lastPause = -1;
        PollIcons(); PollWindows(); PollForeground();
    }

    bool StartNativeGl()
    {
        if (shuttingDown || IsDisposed || !NativeGlHost.IsAvailable()) return false;
        if (glHost != null && glHost.IsRunning)
        {
            SyncNativeGlThemeState();
            return true;
        }
        RefreshUiScale();
        StopNativeGl();
        var host = new NativeGlHost();
        host.EventReceived += delegate(string msg)
        {
            if (!shuttingDown && !IsDisposed && !string.IsNullOrEmpty(msg) && msg.StartsWith("{"))
            {
                try { OnWallJsonMessage(msg); } catch { }
            }
        };
        if (!host.Start(this, (float)uiScale))
        {
            host.Dispose();
            return false;
        }
        glHost = host;
        ReleaseWallpaperWebView();
        SyncNativeGlThemeState();
        return true;
    }

    void StopNativeGl()
    {
        if (glHost != null)
        {
            try { glHost.Dispose(); } catch { }
            glHost = null;
        }
        if (web != null && !web.IsDisposed && (videoHost == null || !videoHost.IsRunning))
            web.Visible = true;
    }

    bool StartNativeVideo(string tid)
    {
        if (shuttingDown || IsDisposed || !NativeVideoHost.IsAvailable()) return false;
        string vpath = WinMpvBackend.FindThemeVideo(tid);
        if (string.IsNullOrEmpty(vpath)) return false;
        var p = Settings.For(tid);
        double spd = 1.0, bright = 1.0;
        object v;
        if (p.TryGetValue("speed", out v)) try { spd = Convert.ToDouble(v); } catch { }
        if (p.TryGetValue("brightness", out v)) try { bright = Convert.ToDouble(v); } catch { }

        if (videoHost == null)
        {
            videoHost = new NativeVideoHost();
            videoHost.PlaybackFailed += delegate
            {
                PostToUi(delegate
                {
                    if (shuttingDown || IsDisposed) return;
                    StopNativeVideo();
                    if (!ShouldUseNativeGl(page, themeId))
                        LoadPage(page, themeId);
                });
            };
        }
        if (!videoHost.Start(this, vpath, spd, bright))
        {
            StopNativeVideo();
            return false;
        }
        StopNativeGl();
        ReleaseWallpaperWebView();
        lastPause = -1;
        PollForeground();
        Log.Write("Yerel donanim video motoru baslatildi (0 WebView2): " + Path.GetFileName(vpath));
        return true;
    }

    public void StopNativeVideo()
    {
        if (videoHost != null)
        {
            try { videoHost.Dispose(); } catch { }
            videoHost = null;
        }
        if (web != null && !web.IsDisposed && (glHost == null || !glHost.IsRunning))
            web.Visible = true;
    }

    // WebView2 运行时后台更新 / 浏览器进程被杀后，CoreWebView2 不为 null 但已 disposed，任何调用都抛异常
    // （前面的 null 检查挡不住这种状态）。按"壁纸窗口被系统销毁"的既有路径处理：拆掉本窗口，HostContext 1 秒后自动重建
    void WebDead(Exception ex)
    {
        if (shuttingDown) return;
        Log.Write("WebView2 失效（运行时更新或进程退出），重新挂载壁纸窗口：" + ex.Message);
        Shutdown();
    }
    string PageUrl { get { return WebCustomHelper.PageUrl(page) + "?wallpaper=1" + (lowMode ? "&low=1" : ""); } }

    // 切换主题：换页面；新页面就绪后会重新收到设置和图标
    public async void LoadPage(string newPage, string newThemeId = null, int transitionDir = 0)
    {
        allowMoveIcons = false;
        reader.ResetOrbitalPositions();
        uiRectGroups.Clear();
        RebuildUiRectSnapshot();
        SetUiTextFocus(false);
        uiMouseCaptured = false;
        page = newPage;
        themeId = !string.IsNullOrEmpty(newThemeId) ? newThemeId : (Settings.Theme ?? "");
        pendingTransitionDir = transitionDir;

        if (ShouldUseNativeGl(newPage, themeId))
        {
            StopNativeVideo();
            if (StartNativeGl()) return;
        }
        if (ShouldUseNativeVideo(themeId) && StartNativeVideo(themeId))
        {
            return;
        }
        StopNativeGl();
        StopNativeVideo();
        EnsureWebViewControl();
        if (web.CoreWebView2 == null)
        {
            try { await InitWebViewAsync(); }
            catch (Exception ex) { Log.Write("WebView2 geç başlatma hatası: " + ex.Message); }
            return;
        }
        try { web.CoreWebView2.Navigate(PageUrl); }
        catch (InvalidOperationException ex) { WebDead(ex); }
        catch (COMException ex) { WebDead(ex); }
    }

    static bool TryParseRectItem(object raw, out Rectangle rect)
    {
        rect = Rectangle.Empty;
        var arr = raw as object[];
        if (arr == null)
        {
            var lst = raw as System.Collections.ArrayList;
            if (lst != null) arr = lst.ToArray();
        }
        if (arr == null || arr.Length < 4) return false;
        try
        {
            int x = (int)Math.Floor(Convert.ToDouble(arr[0]));
            int y = (int)Math.Floor(Convert.ToDouble(arr[1]));
            int w = (int)Math.Ceiling(Convert.ToDouble(arr[2]));
            int h = (int)Math.Ceiling(Convert.ToDouble(arr[3]));
            if (w <= 0 || h <= 0) return false;
            rect = new Rectangle(x, y, w, h);
            return true;
        }
        catch { return false; }
    }

    void UpdateUiRectGroup(string kind, Dictionary<string, object> data)
    {
        object srcObj;
        string src = data.TryGetValue("src", out srcObj) && srcObj is string ? (string)srcObj : "default";
        object raw;
        if (!data.TryGetValue("r", out raw) || raw == null) { uiRectGroups.Remove(src); RebuildUiRectSnapshot(); return; }
        var rects = new List<Rectangle>();
        if (kind == "uiRects")
        {
            var arr = raw as object[];
            if (arr == null)
            {
                var lst = raw as System.Collections.ArrayList;
                if (lst != null) arr = lst.ToArray();
            }
            if (arr != null)
            {
                for (int i = 0; i < arr.Length; i++)
                {
                    Rectangle r;
                    if (TryParseRectItem(arr[i], out r)) rects.Add(r);
                }
            }
        }
        else
        {
            Rectangle r;
            if (TryParseRectItem(raw, out r)) rects.Add(r);
        }
        if (rects.Count > 0) uiRectGroups[src] = rects;
        else uiRectGroups.Remove(src);
        RebuildUiRectSnapshot();
    }

    void OnWallJsonMessage(string msg)
    {
        var m = Json.Parse(msg) as Dictionary<string, object>;
        if (m == null) return;
        object tObj;
        if (!m.TryGetValue("t", out tObj) || !(tObj is string)) return;
        string kind = (string)tObj;
        if (kind == "uiRect" || kind == "uiRects")
        {
            UpdateUiRectGroup(kind, m);
        }
        else if (kind == "setAudioPlay")
        {
            object vObj;
            bool play = false;
            if (m.TryGetValue("v", out vObj) && vObj != null)
            {
                if (vObj is bool) play = (bool)vObj;
                else try { play = Convert.ToInt32(vObj) != 0; } catch { }
            }
            if (AudioPlayChanged != null) AudioPlayChanged(play);
        }
        else if (kind == "saveVirtualIcons")
        {
            object vObj;
            if (m.TryGetValue("v", out vObj) && VirtualIconsSaved != null) VirtualIconsSaved(vObj);
        }
        else if (kind == "saveVirtualBarCollapsed")
        {
            object vObj;
            if (m.TryGetValue("v", out vObj) && VirtualBarCollapsedSaved != null) VirtualBarCollapsedSaved(vObj);
        }
        else if (kind == "textFocus")
        {
            object vObj;
            bool focused = m.TryGetValue("v", out vObj) && vObj is bool && (bool)vObj;
            SetUiTextFocus(focused);
        }
        else if (kind == "mediaSubscribe")
        {
            object vObj;
            bool sub = !m.TryGetValue("v", out vObj) || !(vObj is bool) || (bool)vObj;
            SetMediaSubscribed(sub);
        }
        else if (kind == "mediaCmd")
        {
            object actObj, posObj;
            string act = m.TryGetValue("action", out actObj) ? actObj as string : null;
            double pos = 0;
            if (m.TryGetValue("pos", out posObj) && posObj != null)
            {
                try { pos = Convert.ToDouble(posObj); } catch { pos = 0; }
            }
            if (mediaBridge != null) mediaBridge.HandleCommand(act, pos);
        }
        else if (kind == "moveIcons")
        {
            HandleMoveIconsMessage(m);
        }
    }

    void HandleMoveIconsMessage(Dictionary<string, object> m)
    {
        if (!allowMoveIcons) return;
        object resetObj;
        bool reset = m.TryGetValue("reset", out resetObj) && resetObj is bool && (bool)resetObj;
        if (reset)
        {
            reader.ResetOrbitalPositions();
            return;
        }
        object rawIcons;
        if (!m.TryGetValue("icons", out rawIcons) || rawIcons == null)
        {
            reader.ResetOrbitalPositions();
            return;
        }
        var arr = rawIcons as object[];
        if (arr == null)
        {
            var lst = rawIcons as System.Collections.ArrayList;
            if (lst != null) arr = lst.ToArray();
        }
        if (arr == null || arr.Length == 0)
        {
            reader.ResetOrbitalPositions();
            return;
        }
        var targets = new List<MoveIconTarget>(arr.Length);
        for (int i = 0; i < arr.Length; i++)
        {
            var spec = arr[i] as Dictionary<string, object>;
            if (spec == null) continue;
            object idxObj, xObj, yObj, nameObj;
            if (!spec.TryGetValue("index", out idxObj) || !spec.TryGetValue("x", out xObj) || !spec.TryGetValue("y", out yObj)) continue;
            string nm = spec.TryGetValue("name", out nameObj) ? nameObj as string : null;
            try
            {
                targets.Add(new MoveIconTarget
                {
                    Index = Convert.ToInt32(idxObj),
                    X = Convert.ToInt32(xObj),
                    Y = Convert.ToInt32(yObj),
                    Name = nm
                });
            }
            catch { }
        }
        if (targets.Count == 0)
        {
            reader.ResetOrbitalPositions();
            return;
        }
        long nowMs = DateTime.UtcNow.Ticks / 10000L;
        int minIntervalMs = lowMode ? 60 : 30;
        if (nowMs - lastMoveIconsMs < minIntervalMs) return;
        lastMoveIconsMs = nowMs;
        reader.QueueMoveIcons(targets, screen, Screen.PrimaryScreen.WorkingArea, reader.CurrentMoveEpoch);
    }

    async System.Threading.Tasks.Task InitWebViewAsync()
    {
        if (webInitialized || shuttingDown || IsDisposed || (glHost != null && glHost.IsRunning)) return;
        EnsureWebViewControl();
        webInitialized = true;
        var curWeb = web;
        await curWeb.EnsureCoreWebView2Async(null);
        if (shuttingDown || IsDisposed || curWeb != web || curWeb.IsDisposed || (glHost != null && glHost.IsRunning))
        {
            try
            {
                if (curWeb != null && !curWeb.IsDisposed && curWeb.CoreWebView2 != null)
                {
                    uint p = curWeb.CoreWebView2.BrowserProcessId;
                    WebViewProcessGuard.ScheduleTerminateBrowserTree(p, WebViewProcessGuard.CollectWebViewPidsUnder(new uint[] { p }));
                }
            }
            catch { }
            ReleaseWallpaperWebView();
            return;
        }
        var core = curWeb.CoreWebView2;
        hookWebReady = core != null;
        try
        {
            webBrowserPid = core.BrowserProcessId;
            WebViewProcessGuard.RegisterBrowserPid(webBrowserPid);
        }
        catch { }
        core.SetVirtualHostNameToFolderMapping("app.local", pageDir, CoreWebView2HostResourceAccessKind.Allow);
        string audioDir = Path.Combine(InstallProfile.DataDir, "audio");
        Directory.CreateDirectory(audioDir);
        core.SetVirtualHostNameToFolderMapping("audio.local", audioDir, CoreWebView2HostResourceAccessKind.Allow);
        WebCustomHelper.Attach(core, pageDir);
        WebViewSecurity.Harden(core, false);
        try { await WebViewSecurity.InjectCspAsync(core); } catch { }
        if (shuttingDown || IsDisposed || curWeb != web || (glHost != null && glHost.IsRunning)) { ReleaseWallpaperWebView(); return; }
        ApplyWebViewLowMode(lowMode);
        string lowJsPath = Path.Combine(pageDir, "low-mode.js");
        if (File.Exists(lowJsPath))
        {
            try { await core.AddScriptToExecuteOnDocumentCreatedAsync(File.ReadAllText(lowJsPath, Encoding.UTF8)); }
            catch { }
        }
        if (shuttingDown || IsDisposed || curWeb != web || (glHost != null && glHost.IsRunning)) { ReleaseWallpaperWebView(); return; }
        core.WebMessageReceived += delegate(object s, CoreWebView2WebMessageReceivedEventArgs a)
        {
            if (!WebViewSecurity.IsAllowedMessageSource(a.Source)) return;
            string msg = null;
            try { msg = a.TryGetWebMessageAsString(); } catch { }
            if (msg == null) return;
            if (msg.StartsWith("snapshot|")) { OnSnapshot(msg); return; }
            if (msg.StartsWith("recprogress|")) { if (RecordProgress != null) RecordProgress(msg.Substring(12)); return; }
            if (msg.StartsWith("record|")) { OnRecord(msg); return; }
            if (msg == "ready")
            {
                allowMoveIcons = string.Equals(page, "solar-system.html", StringComparison.OrdinalIgnoreCase);
                if (!allowMoveIcons) reader.ResetOrbitalPositions();
                Rectangle wa = Screen.PrimaryScreen.WorkingArea;
                int wLeft = Math.Max(0, wa.Left - screen.Left);
                int wTop = Math.Max(0, wa.Top - screen.Top);
                int wRight = Math.Max(0, screen.Right - wa.Right);
                int wBottom = Math.Max(0, screen.Bottom - wa.Bottom);
                core.PostWebMessageAsString(Json.Stringify(Json.Obj(
                    "t", "hostCaps",
                    "moveIcons", true,
                    "orbitUi", true,
                    "lang", I18n.Code,
                    "workInsets", new object[] { wLeft, wTop, wRight, wBottom }
                )));
                if (VirtualStateJson != null) core.PostWebMessageAsString(VirtualStateJson());
                core.PostWebMessageAsString(Json.Stringify(Json.Obj("t", "lowMode", "v", lowMode)));
                SyncPowerPerf(true);
                core.PostWebMessageAsString(EnvironmentHelper.BuildSolarMessage(Settings.SolarSync));
                if (SettingsJson != null) core.PostWebMessageAsString(SettingsJson());
                lastIcons = ""; lastWindows = ""; lastPause = -1; PollIcons(); PollWindows(); PollForeground();
                return;
            }
            if (msg.StartsWith("{"))
            {
                try { OnWallJsonMessage(msg); } catch { }
            }
        };
        core.NavigationStarting += delegate
        {
            allowMoveIcons = false;
            reader.ResetOrbitalPositions();
        };
        if (glHost == null || !glHost.IsRunning)
        {
            core.Navigate(PageUrl);
        }
        WebViewVersion = core.Environment.BrowserVersionString;
        Log.Write("WebView2 就绪：" + WebViewVersion);
    }

    protected override async void OnShown(EventArgs e)
    {
        base.OnShown(e);
        try
        {
            if (!Themes.PageExists(pageDir, page))
            {
                Fail(I18n.T("errNoPage", "path", Themes.PageDisplayPath(pageDir, page)));
                return;
            }
            if (!AttachToDesktop())
            {
                Fail(I18n.T("errNoDesktop"));
                return;
            }
            bool usedGl = ShouldUseNativeGl(page, themeId) && StartNativeGl();
            if (!usedGl)
            {
                await InitWebViewAsync();
            }
            if (shuttingDown || IsDisposed) return;
            EnsureWallpaperBounds();
            StartWindowTrackHooks();
            BindSystemEvents();
            iconTimer.Start();
            fgTimer.Start();
            winTimer.Start();
        }
        catch (Exception ex)
        {
            if (shuttingDown || IsDisposed) return;       // 启动途中窗口被系统销毁：交给 HostContext 重试
            Log.Write("启动失败：" + ex);
            Fail(I18n.T("errStart", "msg", ex.Message));
        }
    }

    void Fail(string msg)
    {
        Log.Write(msg);
        MessageBox.Show(msg + "\n\n" + I18n.T("errSeeLog", "path", Log.FilePath), "DiyarDesk");
        Fatal = true;
        Shutdown();
    }

    // ---------------------------------------------------------------- 挂到壁纸层
    // 两种桌面结构：
    //   · Windows 11 24H2 起（"抬高的桌面"）：Progman 下依次是 图标层（SHELLDLL_DefView）→ 系统壁纸层（WorkerW）。
    //     系统壁纸层会在换壁纸（幻灯片 / 聚焦）时被销毁重建，所以我们不挂进它里面，而是做 Progman 的
    //     分层子窗口（WS_EX_LAYERED，alpha 255），排在图标层正下方、系统壁纸层之上，并持续守住这个顺序。
    //     （Progman 没有可供普通子窗口绘制的表面，所以必须是分层窗口；分层子窗口需要 app.manifest 声明支持 Win8+）
    //   · 旧版：图标层在某个顶层 WorkerW 里，它后面紧跟着负责画壁纸的顶层 WorkerW → 挂进这个 WorkerW
    public static string AttachMode = "progman";
    bool raised;
    IntPtr zAnchor;                                     // 我们要紧跟在它下面的窗口（图标列表 / 图标层）
    IntPtr winEventHook;
    Native.WinEventDelegate winEventProc;               // 保持引用，防止被 GC
    IntPtr desktopSwitchHook;
    Native.WinEventDelegate desktopSwitchProc;
    Guid lastVirtualDesktop = Guid.Empty;
    System.Windows.Forms.Timer vdSettleTimer;
    int vdSettleRemaining;
    bool reattachingDesktop;
    IntPtr winLocHook, winStateHook;
    Native.WinEventDelegate winTrackProc;               // 实时跟踪顶层窗口移动/大小/开关
    int lastWinPollTick;
    readonly Dictionary<string, List<Rectangle>> uiRectGroups = new Dictionary<string, List<Rectangle>>();
    volatile Rectangle[] uiRectSnapshot = new Rectangle[0];
    readonly object hookLock = new object();
    Thread hookThread;
    uint hookThreadId;
    IntPtr cachedFormHandle;
    IntPtr mouseHook, keyHook;
    Native.LowLevelMouseProc mouseHookProc;
    Native.LowLevelKeyboardProc keyHookProc;
    volatile bool uiTextFocused;
    volatile bool hookWebReady;
    IntPtr focusedFgHwnd;
    MediaBridge mediaBridge;
    NativeGlHost glHost;
    NativeVideoHost videoHost;
    bool webInitialized;
    double uiScale = 1.0;
    bool uiMouseCaptured, desktopMouseDown;
    int lastDownTick = -1, lastClickCount = 1, lastHoverTick;
    Native.POINT lastDownPt;
    System.Windows.Forms.Timer recoveryTimer;
    bool recoveryForceGl;
    string recoveryReason;

    void RebuildUiRectSnapshot()
    {
        int total = 0;
        foreach (var kv in uiRectGroups) total += kv.Value.Count;
        if (total == 0) { uiRectSnapshot = new Rectangle[0]; return; }
        var arr = new Rectangle[total];
        int idx = 0;
        foreach (var kv in uiRectGroups)
        {
            var list = kv.Value;
            for (int i = 0; i < list.Count; i++) arr[idx++] = list[i];
        }
        uiRectSnapshot = arr;
    }

    void PostToUi(Action action)
    {
        if (shuttingDown || IsDisposed) return;
        try
        {
            if (IsHandleCreated) BeginInvoke(action);
        }
        catch { }
    }

    bool HasAnyUiRect()
    {
        Rectangle[] snap = uiRectSnapshot;
        return snap != null && snap.Length > 0;
    }

    bool IsPointInUi(int cssX, int cssY)
    {
        Rectangle[] snap = uiRectSnapshot;
        if (snap == null) return false;
        for (int i = 0; i < snap.Length; i++)
        {
            Rectangle r = snap[i];
            if (cssX >= r.Left && cssX <= r.Right && cssY >= r.Top && cssY <= r.Bottom) return true;
        }
        return false;
    }

    bool IsDesktopHit(Native.POINT pt)
    {
        IntPtr formHwnd = cachedFormHandle;
        IntPtr h = Native.WindowFromPoint(pt);
        for (int depth = 0; depth < 5 && h != IntPtr.Zero; depth++)
        {
            if (formHwnd != IntPtr.Zero && (h == formHwnd || Native.IsChild(formHwnd, h))) return true;
            var sb = new StringBuilder(64);
            Native.GetClassName(h, sb, sb.Capacity);
            string cls = sb.ToString();
            if (cls == "SysListView32" || cls == "SHELLDLL_DefView" || cls == "Progman" || cls == "WorkerW") return true;
            h = Native.GetParent(h);
        }
        return false;
    }

    void DispatchWebMouse(string type, int x, int y, string button, int clickCount, int buttons)
    {
        if (shuttingDown || IsDisposed) return;
        if (glHost != null && glHost.IsRunning)
        {
            int k = type == "mousePressed" ? 1 : (type == "mouseReleased" ? 2 : 0);
            glHost.DispatchMouse(k, x, y);
            return;
        }
        if (web == null || web.CoreWebView2 == null) return;
        try
        {
            string payload = Json.Stringify(Json.Obj(
                "type", type,
                "x", x,
                "y", y,
                "button", button,
                "clickCount", clickCount,
                "buttons", buttons));
            web.CoreWebView2.CallDevToolsProtocolMethodAsync("Input.dispatchMouseEvent", payload);
        }
        catch { }
    }

    IntPtr OnMouseHook(int nCode, IntPtr wParam, IntPtr lParam)
    {
        var gh = glHost;
        bool glActive = gh != null && gh.IsRunning;
        if (nCode < 0 || shuttingDown || IsDisposed || (!glActive && !hookWebReady))
            return Native.CallNextHookEx(mouseHook, nCode, wParam, lParam);

        int msg = wParam.ToInt32();
        if (msg == Native.WM_RBUTTONDOWN)
        {
            if (uiTextFocused)
            {
                var rhs = (Native.MSLLHOOKSTRUCT)Marshal.PtrToStructure(lParam, typeof(Native.MSLLHOOKSTRUCT));
                double rscale = uiScale > 0 ? uiScale : 1.0;
                int rcx = (int)Math.Round((rhs.pt.X - screen.X) / rscale);
                int rcy = (int)Math.Round((rhs.pt.Y - screen.Y) / rscale);
                if (!HasAnyUiRect() || !IsPointInUi(rcx, rcy) || !IsDesktopHit(rhs.pt))
                    PostToUi(delegate { BlurUiText(); });
            }
            return Native.CallNextHookEx(mouseHook, nCode, wParam, lParam);
        }
        if (msg != Native.WM_LBUTTONDOWN && msg != Native.WM_LBUTTONUP && msg != Native.WM_MOUSEMOVE)
            return Native.CallNextHookEx(mouseHook, nCode, wParam, lParam);

        var hs = (Native.MSLLHOOKSTRUCT)Marshal.PtrToStructure(lParam, typeof(Native.MSLLHOOKSTRUCT));
        double scale = uiScale > 0 ? uiScale : 1.0;
        int cssX = (int)Math.Round((hs.pt.X - screen.X) / scale);
        int cssY = (int)Math.Round((hs.pt.Y - screen.Y) / scale);

        if (msg == Native.WM_LBUTTONDOWN)
        {
            if (HasAnyUiRect() && IsPointInUi(cssX, cssY) && IsDesktopHit(hs.pt))
            {
                int now = Environment.TickCount;
                int dblMs = SystemInformation.DoubleClickTime;
                bool isDbl = lastDownTick >= 0 && unchecked(now - lastDownTick) <= dblMs
                    && Math.Abs(hs.pt.X - lastDownPt.X) <= 6 && Math.Abs(hs.pt.Y - lastDownPt.Y) <= 6;
                lastClickCount = isDbl ? 2 : 1;
                lastDownTick = now;
                lastDownPt = hs.pt;
                uiMouseCaptured = true;
                int cc = lastClickCount;
                PostToUi(delegate { DispatchWebMouse("mousePressed", cssX, cssY, "left", cc, 1); });
                return (IntPtr)1;
            }
            if (uiTextFocused)
            {
                PostToUi(delegate { BlurUiText(); });
            }
            if (lastPause != 1 && screen.Contains(hs.pt.X, hs.pt.Y) && IsDesktopHit(hs.pt))
            {
                desktopMouseDown = true;
                PostToUi(delegate { DispatchWebMouse("mousePressed", cssX, cssY, "left", 1, 1); });
            }
        }
        else if (msg == Native.WM_MOUSEMOVE)
        {
            if (uiMouseCaptured)
            {
                PostToUi(delegate { DispatchWebMouse("mouseMoved", cssX, cssY, "left", 0, 1); });
            }
            else if (desktopMouseDown)
            {
                PostToUi(delegate { DispatchWebMouse("mouseMoved", cssX, cssY, "left", 0, 1); });
            }
            else if (lastPause != 1 && screen.Contains(hs.pt.X, hs.pt.Y))
            {
                int now = Environment.TickCount;
                int minMoveMs = lowMode ? 45 : 20;
                bool allowHover = IsDesktopHit(hs.pt)
                    || string.Equals(themeId, "quietsnow", StringComparison.OrdinalIgnoreCase);
                if (unchecked(now - lastHoverTick) >= minMoveMs && allowHover)
                {
                    lastHoverTick = now;
                    bool down = desktopMouseDown;
                    PostToUi(delegate { DispatchWebMouse("mouseMoved", cssX, cssY, down ? "left" : "none", 0, down ? 1 : 0); });
                }
            }
        }
        else if (msg == Native.WM_LBUTTONUP)
        {
            if (uiMouseCaptured)
            {
                uiMouseCaptured = false;
                int cc = lastClickCount;
                PostToUi(delegate { DispatchWebMouse("mouseReleased", cssX, cssY, "left", cc, 0); });
                return (IntPtr)1;
            }
            if (desktopMouseDown)
            {
                desktopMouseDown = false;
                PostToUi(delegate { DispatchWebMouse("mouseReleased", cssX, cssY, "left", 1, 0); });
            }
        }
        return Native.CallNextHookEx(mouseHook, nCode, wParam, lParam);
    }

    void RefreshUiScale()
    {
        try
        {
            using (Graphics g = Graphics.FromHwnd(Handle)) { uiScale = g.DpiX / 96.0; }
        }
        catch { uiScale = Native.GetDpiForSystem() / 96.0; }
        if (uiScale <= 0.1) uiScale = 1.0;
    }

    // Run WH_MOUSE_LL and WH_KEYBOARD_LL on a dedicated lightweight Win32 message-pump
    // thread so heavy UI-thread transitions (OpenGL <-> WebView2 creation/teardown) never
    // trigger Windows' 300ms LowLevelHooksTimeout and silently unhook desktop interactions.
    void StartMouseHook()
    {
        cachedFormHandle = IsHandleCreated ? Handle : IntPtr.Zero;
        RefreshUiScale();
        lock (hookLock)
        {
            if (hookThread != null && hookThread.IsAlive) return;
            var ready = new ManualResetEvent(false);
            hookThread = new Thread(delegate() { HookThreadLoop(ready); });
            hookThread.IsBackground = true;
            hookThread.Name = "DesklandInputHook";
            hookThread.Start();
            try { ready.WaitOne(500); } catch { }
            try { ready.Close(); } catch { }
        }
    }

    void HookThreadLoop(ManualResetEvent ready)
    {
        Native.MSG msg;
        Native.PeekMessage(out msg, IntPtr.Zero, 0, 0, Native.PM_NOREMOVE);
        hookThreadId = Native.GetCurrentThreadId();
        mouseHookProc = OnMouseHook;
        keyHookProc = OnKeyboardHook;
        mouseHook = Native.SetWindowsHookEx(Native.WH_MOUSE_LL, mouseHookProc, Native.GetModuleHandle(null), 0);
        try { ready.Set(); } catch { }

        try
        {
            while (Native.GetMessage(out msg, IntPtr.Zero, 0, 0) > 0)
            {
                if (msg.message == Native.WM_APP_SET_KEYHOOK)
                {
                    bool enable = msg.wParam != IntPtr.Zero;
                    if (enable)
                    {
                        if (keyHook == IntPtr.Zero)
                            keyHook = Native.SetWindowsHookEx(Native.WH_KEYBOARD_LL, keyHookProc, Native.GetModuleHandle(null), 0);
                    }
                    else
                    {
                        if (keyHook != IntPtr.Zero)
                        {
                            Native.UnhookWindowsHookEx(keyHook);
                            keyHook = IntPtr.Zero;
                        }
                    }
                }
            }
        }
        finally
        {
            if (keyHook != IntPtr.Zero)
            {
                Native.UnhookWindowsHookEx(keyHook);
                keyHook = IntPtr.Zero;
            }
            if (mouseHook != IntPtr.Zero)
            {
                Native.UnhookWindowsHookEx(mouseHook);
                mouseHook = IntPtr.Zero;
            }
            hookThreadId = 0;
        }
    }

    bool IsDesktopForeground()
    {
        IntPtr formHwnd = cachedFormHandle;
        IntPtr fg = Native.GetForegroundWindow();
        if (fg == IntPtr.Zero || (formHwnd != IntPtr.Zero && (fg == formHwnd || Native.IsChild(formHwnd, fg)))) return true;
        var sb = new StringBuilder(64);
        Native.GetClassName(fg, sb, sb.Capacity);
        string cls = sb.ToString();
        return cls == "Progman" || cls == "WorkerW" || cls == "SHELLDLL_DefView" || cls == "SysListView32";
    }

    void SetUiTextFocus(bool focused)
    {
        if (shuttingDown || IsDisposed) focused = false;
        uiTextFocused = focused;
        try
        {
            if (web != null && web.CoreWebView2 != null)
            {
                web.CoreWebView2.CallDevToolsProtocolMethodAsync(
                    "Emulation.setFocusEmulationEnabled",
                    Json.Stringify(Json.Obj("enabled", focused)));
            }
        }
        catch { }

        if (focused)
        {
            try
            {
                IntPtr desk = parentHwnd != IntPtr.Zero ? parentHwnd : Native.FindWindow("Progman", null);
                if (desk != IntPtr.Zero) Native.SetForegroundWindow(desk);
            }
            catch { }
            focusedFgHwnd = Native.GetForegroundWindow();
            uint tid = hookThreadId;
            if (tid != 0) Native.PostThreadMessage(tid, Native.WM_APP_SET_KEYHOOK, new IntPtr(1), IntPtr.Zero);
        }
        else
        {
            focusedFgHwnd = IntPtr.Zero;
            StopKeyHook();
        }
    }

    void BlurUiText()
    {
        if (!uiTextFocused && keyHook == IntPtr.Zero) return;
        SetUiTextFocus(false);
        try { Post(Json.Stringify(Json.Obj("t", "blurInput"))); } catch { }
    }

    void StopKeyHook()
    {
        uiTextFocused = false;
        uint tid = hookThreadId;
        if (tid != 0) Native.PostThreadMessage(tid, Native.WM_APP_SET_KEYHOOK, IntPtr.Zero, IntPtr.Zero);
    }

    void DispatchWebText(string text)
    {
        if (shuttingDown || IsDisposed || string.IsNullOrEmpty(text)) return;
        if (glHost != null && glHost.IsRunning)
        {
            glHost.DispatchKey(0, 0, text);
            return;
        }
        if (web == null || web.CoreWebView2 == null) return;
        try
        {
            web.CoreWebView2.CallDevToolsProtocolMethodAsync(
                "Input.insertText",
                Json.Stringify(Json.Obj("text", text)));
        }
        catch { }
    }

    void DispatchWebKey(string key, string code, int vk, int modifiers, string text, string[] commands)
    {
        if (shuttingDown || IsDisposed) return;
        if (glHost != null && glHost.IsRunning)
        {
            glHost.DispatchKey(1, vk, null);
            return;
        }
        if (web == null || web.CoreWebView2 == null) return;
        try
        {
            var down = Json.Obj(
                "type", string.IsNullOrEmpty(text) ? "rawKeyDown" : "keyDown",
                "key", key,
                "code", code,
                "windowsVirtualKeyCode", vk,
                "nativeVirtualKeyCode", vk,
                "modifiers", modifiers);
            if (!string.IsNullOrEmpty(text))
            {
                down["text"] = text;
                down["unmodifiedText"] = text;
            }
            if (commands != null && commands.Length > 0)
            {
                down["commands"] = commands;
            }
            web.CoreWebView2.CallDevToolsProtocolMethodAsync("Input.dispatchKeyEvent", Json.Stringify(down));

            var up = Json.Obj(
                "type", "keyUp",
                "key", key,
                "code", code,
                "windowsVirtualKeyCode", vk,
                "nativeVirtualKeyCode", vk,
                "modifiers", modifiers);
            web.CoreWebView2.CallDevToolsProtocolMethodAsync("Input.dispatchKeyEvent", Json.Stringify(up));
        }
        catch { }
    }

    static bool IsModifierVk(int vk)
    {
        return vk == 0x10 || vk == 0x11 || vk == 0x12 || vk == 0x14 || vk == 0x90 || vk == 0x91
            || vk == 0x5B || vk == 0x5C || (vk >= 0xA0 && vk <= 0xA5);
    }

    static string TranslateVkToUnicode(uint vk, uint scanCode)
    {
        byte[] state = new byte[256];
        if ((Native.GetAsyncKeyState(0x10) & 0x8000) != 0) state[0x10] = 0x80;
        if ((Native.GetAsyncKeyState(0xA0) & 0x8000) != 0) state[0xA0] = 0x80;
        if ((Native.GetAsyncKeyState(0xA1) & 0x8000) != 0) state[0xA1] = 0x80;
        if ((Native.GetAsyncKeyState(0x11) & 0x8000) != 0) state[0x11] = 0x80;
        if ((Native.GetAsyncKeyState(0xA2) & 0x8000) != 0) state[0xA2] = 0x80;
        if ((Native.GetAsyncKeyState(0xA3) & 0x8000) != 0) state[0xA3] = 0x80;
        if ((Native.GetAsyncKeyState(0x12) & 0x8000) != 0) state[0x12] = 0x80;
        if ((Native.GetAsyncKeyState(0xA4) & 0x8000) != 0) state[0xA4] = 0x80;
        if ((Native.GetAsyncKeyState(0xA5) & 0x8000) != 0) state[0xA5] = 0x80;
        if ((Native.GetKeyState(0x14) & 0x0001) != 0) state[0x14] = 0x01; // CapsLock

        uint fgPid;
        IntPtr fg = Native.GetForegroundWindow();
        uint fgTid = fg != IntPtr.Zero ? Native.GetWindowThreadProcessId(fg, out fgPid) : 0;
        IntPtr hkl = Native.GetKeyboardLayout(fgTid);
        var sb = new StringBuilder(8);
        int rc = Native.ToUnicodeEx(vk, scanCode, state, sb, sb.Capacity, 0x04, hkl);
        if (rc > 0)
        {
            string s = sb.ToString(0, rc);
            if (s.Length > 0 && !char.IsControl(s[0])) return s;
        }
        return null;
    }

    IntPtr OnKeyboardHook(int nCode, IntPtr wParam, IntPtr lParam)
    {
        var gh = glHost;
        bool glActive = gh != null && gh.IsRunning;
        if (nCode < 0 || !uiTextFocused || shuttingDown || IsDisposed || (!glActive && !hookWebReady) || !HasAnyUiRect())
            return Native.CallNextHookEx(keyHook, nCode, wParam, lParam);

        int msg = wParam.ToInt32();
        if (msg != Native.WM_KEYDOWN && msg != Native.WM_SYSKEYDOWN)
            return Native.CallNextHookEx(keyHook, nCode, wParam, lParam);

        var ks = (Native.KBDLLHOOKSTRUCT)Marshal.PtrToStructure(lParam, typeof(Native.KBDLLHOOKSTRUCT));
        if ((ks.flags & 0x10) != 0) // LLKHF_INJECTED
            return Native.CallNextHookEx(keyHook, nCode, wParam, lParam);

        int vk = (int)ks.vkCode;
        if (IsModifierVk(vk))
            return Native.CallNextHookEx(keyHook, nCode, wParam, lParam);

        IntPtr fgNow = Native.GetForegroundWindow();
        if (!IsDesktopForeground() && (focusedFgHwnd == IntPtr.Zero || fgNow != focusedFgHwnd))
        {
            PostToUi(delegate { BlurUiText(); });
            return Native.CallNextHookEx(keyHook, nCode, wParam, lParam);
        }

        bool ctrl = (Native.GetAsyncKeyState(0x11) & 0x8000) != 0;
        bool alt = (Native.GetAsyncKeyState(0x12) & 0x8000) != 0;
        bool shift = (Native.GetAsyncKeyState(0x10) & 0x8000) != 0;
        bool win = (Native.GetAsyncKeyState(0x5B) & 0x8000) != 0 || (Native.GetAsyncKeyState(0x5C) & 0x8000) != 0;

        // Never intercept OS shortcuts (Win+*, Alt+Tab, Alt+F4, Ctrl+Alt+Del, F1..F12)
        if (win || (alt && !ctrl) || (vk == 0x2E && ctrl && alt) || (vk >= 0x70 && vk <= 0x87))
            return Native.CallNextHookEx(keyHook, nCode, wParam, lParam);

        int mods = (alt ? 1 : 0) | (ctrl ? 2 : 0) | (shift ? 8 : 0);

        if (vk == 0x1B) // Escape
        {
            PostToUi(delegate { BlurUiText(); });
            return (IntPtr)1;
        }

        // Ctrl editing shortcuts (only when AltGr is not active)
        if (ctrl && !alt)
        {
            if (vk == 0x56) // Ctrl+V
            {
                PostToUi(delegate
                {
                    try
                    {
                        if (Clipboard.ContainsText()) DispatchWebText(Clipboard.GetText());
                    }
                    catch { }
                });
                return (IntPtr)1;
            }
            if (vk == 0x41) { PostToUi(delegate { DispatchWebKey("a", "KeyA", 0x41, 2, null, new[] { "selectAll" }); }); return (IntPtr)1; }
            if (vk == 0x43) { PostToUi(delegate { DispatchWebKey("c", "KeyC", 0x43, 2, null, new[] { "copy" }); }); return (IntPtr)1; }
            if (vk == 0x58) { PostToUi(delegate { DispatchWebKey("x", "KeyX", 0x58, 2, null, new[] { "cut" }); }); return (IntPtr)1; }
            if (vk == 0x5A) { PostToUi(delegate { DispatchWebKey("z", "KeyZ", 0x5A, 2, null, new[] { "undo" }); }); return (IntPtr)1; }
            return Native.CallNextHookEx(keyHook, nCode, wParam, lParam);
        }

        // Navigation & editing control keys
        string spKey = null, spCode = null, spText = null;
        switch (vk)
        {
            case 0x08: spKey = "Backspace"; spCode = "Backspace"; break;
            case 0x09: spKey = "Tab"; spCode = "Tab"; break;
            case 0x0D: spKey = "Enter"; spCode = "Enter"; spText = "\r"; break;
            case 0x2E: spKey = "Delete"; spCode = "Delete"; break;
            case 0x25: spKey = "ArrowLeft"; spCode = "ArrowLeft"; break;
            case 0x26: spKey = "ArrowUp"; spCode = "ArrowUp"; break;
            case 0x27: spKey = "ArrowRight"; spCode = "ArrowRight"; break;
            case 0x28: spKey = "ArrowDown"; spCode = "ArrowDown"; break;
            case 0x24: spKey = "Home"; spCode = "Home"; break;
            case 0x23: spKey = "End"; spCode = "End"; break;
        }
        if (spKey != null)
        {
            string k = spKey, c = spCode, t = spText;
            int m = mods;
            PostToUi(delegate { DispatchWebKey(k, c, vk, m, t, null); });
            return (IntPtr)1;
        }

        // Printable text (supports Turkish Q/F, Shift, CapsLock, AltGr symbols)
        string ch = TranslateVkToUnicode(ks.vkCode, ks.scanCode);
        if (!string.IsNullOrEmpty(ch))
        {
            string txt = ch;
            PostToUi(delegate { DispatchWebText(txt); });
            return (IntPtr)1;
        }

        return Native.CallNextHookEx(keyHook, nCode, wParam, lParam);
    }

    void BindSystemEvents()
    {
        if (systemEventsBound) return;
        systemEventsBound = true;
        SystemEvents.SessionSwitch += OnSessionSwitch;
        SystemEvents.PowerModeChanged += OnPowerModeChanged;
        SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;
    }

    void UnbindSystemEvents()
    {
        if (!systemEventsBound) return;
        systemEventsBound = false;
        try { SystemEvents.SessionSwitch -= OnSessionSwitch; } catch { }
        try { SystemEvents.PowerModeChanged -= OnPowerModeChanged; } catch { }
        try { SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged; } catch { }
    }

    void OnSessionSwitch(object sender, SessionSwitchEventArgs e)
    {
        if (e.Reason == SessionSwitchReason.SessionLock
            || e.Reason == SessionSwitchReason.RemoteDisconnect
            || e.Reason == SessionSwitchReason.ConsoleDisconnect)
        {
            sessionLocked = true;
        }
        else if (e.Reason == SessionSwitchReason.SessionUnlock
            || e.Reason == SessionSwitchReason.RemoteConnect
            || e.Reason == SessionSwitchReason.ConsoleConnect)
        {
            sessionLocked = false;
        }
        try { if (!shuttingDown && IsHandleCreated) BeginInvoke((Action)delegate { PollForeground(); }); } catch { }
    }

    void ScheduleGraphicsRecovery(string reason, bool forceGlRestart, int delayMs)
    {
        if (shuttingDown || IsDisposed) return;
        recoveryReason = reason;
        if (forceGlRestart) recoveryForceGl = true;
        if (recoveryTimer == null)
        {
            recoveryTimer = new System.Windows.Forms.Timer();
            recoveryTimer.Tick += delegate
            {
                recoveryTimer.Stop();
                RunGraphicsRecovery();
            };
        }
        recoveryTimer.Stop();
        recoveryTimer.Interval = Math.Max(200, delayMs);
        recoveryTimer.Start();
    }

    void RunGraphicsRecovery()
    {
        if (shuttingDown || IsDisposed || !IsHandleCreated) return;
        bool forceGl = recoveryForceGl;
        string reason = recoveryReason ?? "SystemEvent";
        recoveryForceGl = false;
        recoveryReason = null;

        RefreshUiScale();
        EnsureWallpaperBounds();
        EnsureZOrder();

        if (ShouldUseNativeGl(page, themeId))
        {
            if (forceGl || glHost == null || !glHost.IsRunning)
            {
                Log.Write("Graphics recovery (" + reason + "): refreshing Native OpenGL 3.3 surface");
                StopNativeGl();
                StartNativeGl();
            }
            else
            {
                glHost.Resize((float)uiScale);
                lastIcons = "";
                lastPause = -1;
                PollIcons();
                PollForeground();
            }
            return;
        }

        if (web != null && !web.IsDisposed)
        {
            try { web.Invalidate(true); } catch { }
            lastIcons = "";
            lastPause = -1;
            PollIcons();
            PollForeground();
        }
    }

    void OnPowerModeChanged(object sender, PowerModeChangedEventArgs e)
    {
        if (e.Mode == PowerModes.Suspend) sessionLocked = true;
        else if (e.Mode == PowerModes.Resume) sessionLocked = false;
        PostToUi(delegate
        {
            bool prevBattery = lastOnBattery;
            bool hadPerf = hasPerfSent;
            SyncPowerPerf(false);
            PollForeground();
            if (e.Mode == PowerModes.Resume)
            {
                // Re-establish OpenGL/WebView2 surface after sleep/hibernation GPU reset.
                ScheduleGraphicsRecovery("PowerResume", true, 1200);
            }
            else if (e.Mode == PowerModes.StatusChange)
            {
                // Hybrid GPU laptops (iGPU <-> dGPU) may switch adapters on AC/battery change.
                bool onBattery, batterySaver;
                PowerHelper.QueryPower(out onBattery, out batterySaver);
                if (!hadPerf || onBattery != prevBattery)
                    ScheduleGraphicsRecovery(onBattery ? "BatteryMode" : "AcPowerMode", false, 800);
            }
        });
    }

    void OnDisplaySettingsChanged(object sender, EventArgs e)
    {
        PostToUi(delegate
        {
            RefreshUiScale();
            EnsureWallpaperBounds();
            EnsureZOrder();
            if (glHost != null && glHost.IsRunning)
                glHost.Resize((float)uiScale);
            else if (ShouldUseNativeGl(page, themeId))
                ScheduleGraphicsRecovery("DisplayChanged", true, 500);
            lastIcons = "";
            PollIcons();
        });
    }

    void SyncPowerPerf(bool force)
    {
        if (web == null || web.CoreWebView2 == null) return;
        bool onBattery, batterySaver;
        PowerHelper.QueryPower(out onBattery, out batterySaver);
        bool reducedMotion = PowerHelper.IsReducedMotion();
        if (!force && hasPerfSent && onBattery == lastOnBattery && reducedMotion == lastReducedMotion) return;
        hasPerfSent = true;
        lastOnBattery = onBattery;
        lastReducedMotion = reducedMotion;
        Post(Json.Stringify(Json.Obj(
            "t", "perf",
            "adaptiveFps", true,
            "onBattery", onBattery,
            "reducedMotion", reducedMotion
        )));
    }

    void SetMediaSubscribed(bool sub)
    {
        if (shuttingDown || IsDisposed) sub = false;
        if (sub)
        {
            if (mediaBridge == null)
            {
                mediaBridge = new MediaBridge();
                mediaBridge.StateChanged += delegate(string json)
                {
                    if (shuttingDown || IsDisposed) return;
                    try { BeginInvoke((Action)delegate { Post(json); }); } catch { }
                };
                mediaBridge.Start();
            }
            else
            {
                mediaBridge.RequestRefresh();
            }
        }
        else if (mediaBridge != null)
        {
            try { mediaBridge.Dispose(); } catch { }
            mediaBridge = null;
        }
    }

    void StopMouseHook()
    {
        uiMouseCaptured = false;
        desktopMouseDown = false;
        if (recoveryTimer != null)
        {
            try { recoveryTimer.Stop(); recoveryTimer.Dispose(); } catch { }
            recoveryTimer = null;
        }
        StopKeyHook();
        SetMediaSubscribed(false);
        StopNativeGl();
        Thread t;
        uint tid;
        lock (hookLock)
        {
            t = hookThread;
            tid = hookThreadId;
            hookThread = null;
        }
        if (tid != 0)
        {
            try { Native.PostThreadMessage(tid, Native.WM_QUIT, IntPtr.Zero, IntPtr.Zero); } catch { }
        }
        if (t != null && t.IsAlive && t != Thread.CurrentThread)
        {
            try { t.Join(500); } catch { }
        }
        cachedFormHandle = IntPtr.Zero;
    }

    static IntPtr FindClassicWorker()
    {
        IntPtr host = IntPtr.Zero;
        Native.EnumWindows(delegate(IntPtr h, IntPtr l)
        {
            if (Native.FindWindowEx(h, IntPtr.Zero, "SHELLDLL_DefView", null) != IntPtr.Zero) { host = h; return false; }
            return true;
        }, IntPtr.Zero);
        return host != IntPtr.Zero ? Native.FindWindowEx(IntPtr.Zero, host, "WorkerW", null) : IntPtr.Zero;
    }

    // 请资源管理器生成壁纸层（只发一次 0xD,1；再发 0xD,0 会把刚生成的壁纸层删掉），最多等 2 秒
    static void RequestWorkerW(IntPtr progman, Func<bool> ready)
    {
        IntPtr res;
        Native.SendMessageTimeout(progman, 0x052C, new IntPtr(0xD), new IntPtr(1), 0, 1000, out res);
        for (int i = 0; i < 20 && !ready(); i++) Thread.Sleep(100);
    }

    Rectangle ResolveTargetBounds()
    {
        if (spanAll) return SystemInformation.VirtualScreen;
        if (targetScreen != null)
        {
            Screen[] all = Screen.AllScreens;
            for (int i = 0; i < all.Length; i++)
                if (all[i].DeviceName == targetScreen.DeviceName) return all[i].Bounds;
            return targetScreen.Bounds;
        }
        return Screen.PrimaryScreen.Bounds;
    }

    bool AttachToDesktop()
    {
        if (reattachingDesktop || shuttingDown || IsDisposed) return false;
        reattachingDesktop = true;
        try
        {
            if (winEventHook != IntPtr.Zero) { Native.UnhookWinEvent(winEventHook); winEventHook = IntPtr.Zero; }
            if (desktopSwitchHook != IntPtr.Zero) { Native.UnhookWinEvent(desktopSwitchHook); desktopSwitchHook = IntPtr.Zero; }

            screen = ResolveTargetBounds();          // 进程是 DPI 感知的 → 物理像素
            IntPtr progman = Native.FindWindow("Progman", null);
            if (progman == IntPtr.Zero) { Log.Write("找不到 Progman"); return false; }
            int progmanEx = Native.GetWindowLong(progman, Native.GWL_EXSTYLE);
            Is24H2NoRedirectionBitmap = (progmanEx & Native.WS_EX_NOREDIRECTIONBITMAP) != 0;
            IntPtr defView = Native.FindWindowEx(progman, IntPtr.Zero, "SHELLDLL_DefView", null);
            if (defView == IntPtr.Zero && Is24H2NoRedirectionBitmap)
            {
                RequestWorkerW(progman, delegate { return Native.FindWindowEx(progman, IntPtr.Zero, "SHELLDLL_DefView", null) != IntPtr.Zero; });
                defView = Native.FindWindowEx(progman, IntPtr.Zero, "SHELLDLL_DefView", null);
            }
            string mode;
            raised = defView != IntPtr.Zero;

            if (raised)
            {
                if (Native.FindWindowEx(progman, IntPtr.Zero, "WorkerW", null) == IntPtr.Zero)
                    RequestWorkerW(progman, delegate { return Native.FindWindowEx(progman, IntPtr.Zero, "WorkerW", null) != IntPtr.Zero; });
                IntPtr listView = Native.FindWindowEx(defView, IntPtr.Zero, "SysListView32", null);
                if (AttachMode == "legacy" && !Is24H2NoRedirectionBitmap)
                {
                    parentHwnd = Native.FindWindowEx(progman, IntPtr.Zero, "WorkerW", null);
                    if (parentHwnd == IntPtr.Zero) { Log.Write("找不到 WorkerW"); return false; }
                    insertAfter = IntPtr.Zero; raised = false; mode = "24H2+ 旧做法：WorkerW 子窗口";
                }
                else if (AttachMode == "defview" && listView != IntPtr.Zero)
                {
                    // 实验：挂进图标层里、图标列表之下（换壁纸时不会被重排，但实测在 24H2 上画不出来）
                    parentHwnd = defView; insertAfter = listView; zAnchor = listView;
                    mode = "24H2+：图标层（DefView）的分层子窗口，位于图标列表之下";
                }
                else
                {
                    parentHwnd = progman; insertAfter = defView; zAnchor = defView;
                    mode = Is24H2NoRedirectionBitmap
                        ? "Win11 24H2+ (WS_EX_NOREDIRECTIONBITMAP)：Progman 分层子窗口，位于图标层之下"
                        : "24H2+：Progman 的分层子窗口，位于图标层之下";
                }
            }
            else
            {
                IntPtr worker = FindClassicWorker();
                if (worker == IntPtr.Zero)
                {
                    RequestWorkerW(progman, delegate { return FindClassicWorker() != IntPtr.Zero; });
                    worker = FindClassicWorker();
                }
                if (worker == IntPtr.Zero) { Log.Write("找不到 WorkerW / SHELLDLL_DefView"); return false; }
                parentHwnd = worker; insertAfter = IntPtr.Zero; zAnchor = IntPtr.Zero; mode = "经典：顶层 WorkerW 子窗口";
            }

            int ex = Native.GetWindowLong(Handle, Native.GWL_EXSTYLE);
            ex = (ex & ~Native.WS_EX_APPWINDOW) | Native.WS_EX_TOOLWINDOW | Native.WS_EX_NOACTIVATE;
            if (raised) ex |= Native.WS_EX_LAYERED;
            Native.SetWindowLong(Handle, Native.GWL_EXSTYLE, ex);
            if (raised) Native.SetLayeredWindowAttributes(Handle, 0, 255, Native.LWA_ALPHA);

            int style = Native.GetWindowLong(Handle, Native.GWL_STYLE);
            style = (style & ~(Native.WS_POPUP | Native.WS_CAPTION | Native.WS_THICKFRAME)) | Native.WS_CHILD | Native.WS_VISIBLE;
            Native.SetWindowLong(Handle, Native.GWL_STYLE, style);
            Native.SetParent(Handle, parentHwnd);

            var pt = new Native.POINT { X = screen.X, Y = screen.Y };
            Native.ScreenToClient(parentHwnd, ref pt);
            Native.SetWindowPos(Handle, insertAfter, pt.X, pt.Y, screen.Width, screen.Height,
                Native.SWP_NOACTIVATE | Native.SWP_SHOWWINDOW | Native.SWP_FRAMECHANGED);
            lastVirtualDesktop = VirtualDesktopHelper.GetCurrentDesktopGuid();
            EnsureWallpaperBounds();
            EnsureZOrder();
            StartMouseHook();

            if (raised)
            {
                // 资源管理器新建 / 重排壁纸层时立刻修正顺序（换壁纸时它会把新的 WorkerW 插到我们上面）
                uint pid;
                Native.GetWindowThreadProcessId(progman, out pid);
                winEventProc = delegate(IntPtr hook, uint ev, IntPtr hwnd, int idObject, int idChild, uint thread, uint time)
                {
                    if (idObject == 0 && !shuttingDown && IsHandleCreated) EnsureZOrder();
                };
                winEventHook = Native.SetWinEventHook(0x8000 /* OBJECT_CREATE */, 0x8004 /* OBJECT_REORDER */, IntPtr.Zero,
                    winEventProc, pid, 0, 0 /* WINEVENT_OUTOFCONTEXT */);
            }

            desktopSwitchProc = delegate(IntPtr hook, uint ev, IntPtr hwnd, int idObject, int idChild, uint thread, uint time)
            {
                if (!shuttingDown && IsHandleCreated)
                    PostToUi(delegate { CheckVirtualDesktopSwitch(true); });
            };
            desktopSwitchHook = Native.SetWinEventHook(Native.EVENT_SYSTEM_DESKTOPSWITCH, Native.EVENT_SYSTEM_DESKTOPSWITCH,
                IntPtr.Zero, desktopSwitchProc, 0, 0, 0 /* WINEVENT_OUTOFCONTEXT */);

            Log.Write(string.Format("已挂载（{0}），屏幕 {1}", mode, screen));
            return true;
        }
        finally
        {
            reattachingDesktop = false;
        }
    }

    void EnsureWallpaperBounds()
    {
        if (shuttingDown || IsDisposed || !IsHandleCreated || parentHwnd == IntPtr.Zero) return;
        Rectangle cur = ResolveTargetBounds();
        bool screenChanged = cur != screen;
        if (screenChanged) screen = cur;

        Native.RECT r;
        bool sizeBad = !Native.GetWindowRect(Handle, out r)
            || (r.Right - r.Left) != screen.Width
            || (r.Bottom - r.Top) != screen.Height;
        if (screenChanged || sizeBad)
        {
            var pt = new Native.POINT { X = screen.X, Y = screen.Y };
            Native.ScreenToClient(parentHwnd, ref pt);
            Native.SetWindowPos(Handle, insertAfter, pt.X, pt.Y, screen.Width, screen.Height,
                Native.SWP_NOACTIVATE | Native.SWP_SHOWWINDOW | Native.SWP_FRAMECHANGED);
        }
        if (web != null && (web.Width != screen.Width || web.Height != screen.Height || web.Left != 0 || web.Top != 0))
        {
            web.Dock = DockStyle.None;
            web.Bounds = new Rectangle(0, 0, screen.Width, screen.Height);
            web.Dock = DockStyle.Fill;
        }
    }

    void StartWindowTrackHooks()
    {
        if (winLocHook != IntPtr.Zero || winStateHook != IntPtr.Zero) return;
        winTrackProc = delegate(IntPtr hook, uint ev, IntPtr hwnd, int idObject, int idChild, uint thread, uint time)
        {
            if (shuttingDown || IsDisposed || lastPause == 1) return;
            if (idObject != 0 || idChild != 0 || hwnd == IntPtr.Zero || hwnd == Handle || hwnd == parentHwnd || hwnd == zAnchor) return;
            int now = Environment.TickCount;
            int minGap = lowMode ? 48 : 12; // ~80 Hz while dragging for near-zero snow lag
            if (ev == 0x800B /* EVENT_OBJECT_LOCATIONCHANGE */ && unchecked(now - lastWinPollTick) < minGap)
                return;
            lastWinPollTick = now;
            PollWindows();
        };
        winLocHook = Native.SetWinEventHook(0x800B /* EVENT_OBJECT_LOCATIONCHANGE */, 0x800B, IntPtr.Zero,
            winTrackProc, 0, 0, 0 /* WINEVENT_OUTOFCONTEXT */);
        winStateHook = Native.SetWinEventHook(0x0003 /* EVENT_SYSTEM_FOREGROUND */, 0x0017 /* EVENT_SYSTEM_MINIMIZEEND */, IntPtr.Zero,
            winTrackProc, 0, 0, 0 /* WINEVENT_OUTOFCONTEXT */);
    }

    void StopWindowTrackHooks()
    {
        if (winLocHook != IntPtr.Zero) { Native.UnhookWinEvent(winLocHook); winLocHook = IntPtr.Zero; }
        if (winStateHook != IntPtr.Zero) { Native.UnhookWinEvent(winStateHook); winStateHook = IntPtr.Zero; }
    }

    // 守住顺序：紧跟在 zAnchor（图标列表 / 图标层）下面；Progman 挂法还要把系统壁纸层推到最底（被打乱才修）
    int zFixes;
    void EnsureZOrder()
    {
        if (shuttingDown || IsDisposed || !IsHandleCreated) return;
        if (parentHwnd == IntPtr.Zero || !Native.IsWindow(parentHwnd) || Native.GetParent(Handle) != parentHwnd)
        {
            if (!reattachingDesktop) AttachToDesktop();
            return;
        }
        if (!raised) return;
        if (AttachMode == "progman")
        {
            IntPtr curDefView = Native.FindWindowEx(parentHwnd, IntPtr.Zero, "SHELLDLL_DefView", null);
            if (curDefView != IntPtr.Zero && curDefView != zAnchor)
            {
                zAnchor = curDefView;
                insertAfter = curDefView;
            }
        }
        if (zAnchor == IntPtr.Zero || !Native.IsWindow(zAnchor))
        {
            if (!reattachingDesktop) AttachToDesktop();
            return;
        }
        bool fixedAny = false;
        if (!Native.IsWindowVisible(Handle) || Native.GetWindow(zAnchor, 2 /* GW_HWNDNEXT */) != Handle)
        {
            Native.SetWindowPos(Handle, zAnchor, 0, 0, 0, 0,
                Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE | Native.SWP_SHOWWINDOW);
            fixedAny = true;
        }
        if (AttachMode == "progman")
        {
            for (IntPtr w = Native.FindWindowEx(parentHwnd, IntPtr.Zero, "WorkerW", null); w != IntPtr.Zero;
                 w = Native.FindWindowEx(parentHwnd, w, "WorkerW", null))
            {
                if (Native.GetWindow(w, 2) != IntPtr.Zero)   // 不在最底下 → 推到最底下
                {
                    Native.SetWindowPos(w, new IntPtr(1) /* HWND_BOTTOM */, 0, 0, 0, 0, Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE);
                    fixedAny = true;
                }
            }
        }
        if (fixedAny && ++zFixes <= 20) Log.Write("修正了桌面层级（资源管理器重排了窗口）");
    }

    void ScheduleVirtualDesktopSettle()
    {
        vdSettleRemaining = 3;
        if (vdSettleTimer == null)
        {
            vdSettleTimer = new System.Windows.Forms.Timer();
            vdSettleTimer.Interval = 350;
            vdSettleTimer.Tick += delegate
            {
                if (shuttingDown || IsDisposed || !IsHandleCreated || vdSettleRemaining <= 0)
                {
                    if (vdSettleTimer != null) vdSettleTimer.Stop();
                    return;
                }
                vdSettleRemaining--;
                EnsureWallpaperBounds();
                EnsureZOrder();
                if (raised) Native.SetLayeredWindowAttributes(Handle, 0, 255, Native.LWA_ALPHA);
                Native.RedrawWindow(Handle, IntPtr.Zero, IntPtr.Zero, 0x1 | 0x4 | 0x80 | 0x100);
                if (vdSettleRemaining <= 0 && vdSettleTimer != null) vdSettleTimer.Stop();
            };
        }
        vdSettleTimer.Stop();
        vdSettleTimer.Start();
    }

    void CheckVirtualDesktopSwitch(bool forceRefresh)
    {
        if (shuttingDown || IsDisposed || !IsHandleCreated) return;
        Guid cur = VirtualDesktopHelper.GetCurrentDesktopGuid();
        bool changed = (cur != Guid.Empty && lastVirtualDesktop != Guid.Empty && cur != lastVirtualDesktop);
        if (lastVirtualDesktop == Guid.Empty && cur != Guid.Empty)
            lastVirtualDesktop = cur;

        int cloaked = 0;
        bool isCloaked = (Native.DwmGetWindowAttribute(Handle, Native.DWMWA_CLOAKED, out cloaked, 4) == 0 && cloaked != 0);
        bool offDesktop = !VirtualDesktopHelper.IsWindowOnCurrentDesktop(Handle);

        if (changed || forceRefresh || isCloaked || offDesktop)
        {
            if (cur != Guid.Empty) lastVirtualDesktop = cur;
            if (changed)
                Log.Write("Sanal masaüstü değişti: " + cur.ToString("B") + " (cloaked=" + isCloaked + ", offDesktop=" + offDesktop + ")");
            if ((isCloaked || offDesktop) && !reattachingDesktop)
            {
                Native.SetParent(Handle, IntPtr.Zero);
                int style = Native.GetWindowLong(Handle, Native.GWL_STYLE);
                style = (style & ~Native.WS_CHILD) | Native.WS_POPUP;
                Native.SetWindowLong(Handle, Native.GWL_STYLE, style);
                VirtualDesktopHelper.MoveToCurrentDesktop(Handle, cur);
                AttachToDesktop();
            }
            EnsureWallpaperBounds();
            EnsureZOrder();
            if (raised) Native.SetLayeredWindowAttributes(Handle, 0, 255, Native.LWA_ALPHA);
            Native.RedrawWindow(Handle, IntPtr.Zero, IntPtr.Zero, 0x1 | 0x4 | 0x80 | 0x100);
            if (glHost != null && glHost.IsRunning)
                glHost.Resize((float)uiScale);
            lastPause = -1;
            PollForeground();
            if (changed || forceRefresh)
                ScheduleVirtualDesktopSettle();
        }
    }

    // ---------------------------------------------------------------- 读取桌面图标
    void PollIcons()
    {
        CheckVirtualDesktopSwitch(false);
        EnsureWallpaperBounds();
        EnsureZOrder();
        bool glActive = glHost != null && glHost.IsRunning;
        if (!glActive && (web == null || web.CoreWebView2 == null)) return;
        bool visible;
        List<DesktopIcon> items = reader.Read(out visible);
        if (items == null) return;
        Rectangle primaryBounds = Screen.PrimaryScreen.Bounds;
        bool useDuplicate = duplicateIcons && targetScreen != null && !targetScreen.Primary;
        bool filterToMonitor = !spanAll && !duplicateIcons && targetScreen != null && !targetScreen.Primary;
        double sx = useDuplicate && primaryBounds.Width > 0 ? (double)screen.Width / primaryBounds.Width : 1.0;
        double sy = useDuplicate && primaryBounds.Height > 0 ? (double)screen.Height / primaryBounds.Height : 1.0;
        var filtered = new List<DesktopIcon>(items.Count);
        for (int i = 0; i < items.Count; i++)
        {
            Native.RECT r = items[i].Rect;
            if (filterToMonitor)
            {
                int cx = (r.Left + r.Right) / 2, cy = (r.Top + r.Bottom) / 2;
                if (!screen.Contains(cx, cy)) continue;
            }
            filtered.Add(items[i]);
        }
        var sb = new StringBuilder();
        sb.Append("{\"t\":\"icons\",\"vis\":").Append(visible ? "true" : "false").Append(",\"r\":[");
        for (int i = 0; i < filtered.Count; i++)
        {
            Native.RECT r = filtered[i].Rect;
            if (i > 0) sb.Append(',');
            if (useDuplicate)
            {
                sb.Append('[').Append((int)Math.Round((r.Left - primaryBounds.X) * sx)).Append(',')
                  .Append((int)Math.Round((r.Top - primaryBounds.Y) * sy)).Append(',')
                  .Append((int)Math.Round((r.Right - primaryBounds.X) * sx)).Append(',')
                  .Append((int)Math.Round((r.Bottom - primaryBounds.Y) * sy)).Append(']');
            }
            else
            {
                sb.Append('[').Append(r.Left - screen.X).Append(',').Append(r.Top - screen.Y).Append(',')
                  .Append(r.Right - screen.X).Append(',').Append(r.Bottom - screen.Y).Append(']');
            }
        }
        sb.Append("],\"n\":[");
        for (int i = 0; i < filtered.Count; i++)
        {
            if (i > 0) sb.Append(',');
            sb.Append(Json.Stringify(filtered[i].Name ?? ""));
        }
        sb.Append("]}");
        string json = sb.ToString();
        if (json == lastIcons) return;
        lastIcons = json;
        if (IconsChanged != null) IconsChanged(json);
        Post(json);
        Log.Write(string.Format("图标变化：{0} 个，可见={1}", items.Count, visible));
    }

    // ---------------------------------------------------------------- 可见顶层窗口矩形（供雪花/雨滴等主题在窗口边缘堆积与滑落）
    static bool IsIgnoredWindowClass(string cls)
    {
        return cls == "Progman" || cls == "WorkerW"
            || cls == "Shell_TrayWnd" || cls == "Shell_SecondaryTrayWnd"
            || cls == "Windows.UI.Core.CoreWindow"
            || cls == "ApplicationManager_DesktopShellWindow"
            || cls == "ForegroundStaging" || cls == "MultitaskingViewFrame"
            || cls == "EdgeUiInputTopWndClass" || cls == "DummyDwmListenerWindow"
            || cls == "TaskListThumbnailWnd" || cls == "NotifyIconOverflowWindow"
            || cls == "IME" || cls == "MSCTFIME UI";
    }

    void PollWindows()
    {
        bool glActive = glHost != null && glHost.IsRunning;
        if ((!glActive && (web == null || web.CoreWebView2 == null)) || lastPause == 1) return;
        var sb = new StringBuilder(512);
        sb.Append("{\"t\":\"windows\",\"r\":[");
        int count = 0;
        var clsBuf = new StringBuilder(64);
        int rectSize = Marshal.SizeOf(typeof(Native.RECT));
        Native.EnumWindows(delegate(IntPtr h, IntPtr l)
        {
            if (count >= 24) return false;
            if (h == Handle || !Native.IsWindowVisible(h) || Native.IsIconic(h) || Native.IsZoomed(h))
                return true;
            int ex = Native.GetWindowLong(h, Native.GWL_EXSTYLE);
            if ((ex & 0x00000080 /* WS_EX_TOOLWINDOW */) != 0) return true;
            int st = Native.GetWindowLong(h, Native.GWL_STYLE);
            if ((st & Native.WS_CHILD) != 0) return true;
            int cloaked = 0;
            if (Native.DwmGetWindowAttribute(h, 14 /* DWMWA_CLOAKED */, out cloaked, 4) == 0 && cloaked != 0)
                return true;
            clsBuf.Length = 0;
            Native.GetClassName(h, clsBuf, clsBuf.Capacity);
            string cls = clsBuf.ToString();
            if (string.IsNullOrEmpty(cls) || IsIgnoredWindowClass(cls)) return true;

            Native.RECT wr;
            if (Native.DwmGetWindowAttribute(h, 9 /* DWMWA_EXTENDED_FRAME_BOUNDS */, out wr, rectSize) != 0)
            {
                if (!Native.GetWindowRect(h, out wr)) return true;
            }
            int ww = wr.Right - wr.Left;
            int wh = wr.Bottom - wr.Top;
            if (ww < 120 || wh < 80) return true;
            if (wr.Right <= screen.Left || wr.Left >= screen.Right || wr.Bottom <= screen.Top || wr.Top >= screen.Bottom)
                return true;
            // Skip full-screen / monitor-covering windows
            if (wr.Left <= screen.Left && wr.Top <= screen.Top && wr.Right >= screen.Right && wr.Bottom >= screen.Bottom)
                return true;

            if (count > 0) sb.Append(',');
            sb.Append('[').Append(h.ToInt64()).Append(',')
              .Append(wr.Left - screen.Left).Append(',')
              .Append(wr.Top - screen.Top).Append(',')
              .Append(wr.Right - screen.Left).Append(',')
              .Append(wr.Bottom - screen.Top).Append(']');
            count++;
            return true;
        }, IntPtr.Zero);
        sb.Append("]}");
        string json = sb.ToString();
        if (json == lastWindows) return;
        lastWindows = json;
        Post(json);
    }

    static readonly uint SelfPid = (uint)Process.GetCurrentProcess().Id;

    // Multi-window Grid coverage check (Lively-style 95% occlusion pause):
    // Detects when 2+ side-by-side tiled windows completely cover the desktop
    // even though no single window is maximized or fullscreen.
    bool IsScreenCoveredByGrid(Rectangle targetBounds, int thresholdPct)
    {
        if (targetBounds.Width < 64 || targetBounds.Height < 64) return false;

        Rectangle sampleArea = targetBounds;
        try
        {
            Rectangle wa = Screen.FromRectangle(targetBounds).WorkingArea;
            Rectangle inter = Rectangle.Intersect(targetBounds, wa);
            if (inter.Width >= (targetBounds.Width * 3) / 4 && inter.Height >= (targetBounds.Height * 3) / 4)
                sampleArea = inter;
            else if (targetBounds.Height > 120)
                sampleArea = new Rectangle(targetBounds.X, targetBounds.Y, targetBounds.Width, targetBounds.Height - 48);
        }
        catch { }

        const int Cols = 8;
        const int Rows = 6;
        const int Total = Cols * Rows; // 48 sample points -> fits in a single ulong bitmask
        int needed = (Total * thresholdPct + 99) / 100;

        int[] xs = new int[Cols];
        int[] ys = new int[Rows];
        for (int c = 0; c < Cols; c++)
            xs[c] = sampleArea.Left + (int)(((c + 0.5) * sampleArea.Width) / Cols);
        for (int r = 0; r < Rows; r++)
            ys[r] = sampleArea.Top + (int)(((r + 0.5) * sampleArea.Height) / Rows);

        ulong coveredMask = 0UL;
        int coveredCount = 0;
        var clsBuf = new StringBuilder(64);
        int rectSize = Marshal.SizeOf(typeof(Native.RECT));

        Native.EnumWindows(delegate(IntPtr h, IntPtr l)
        {
            if (h == Handle || !Native.IsWindowVisible(h) || Native.IsIconic(h))
                return true;

            clsBuf.Length = 0;
            Native.GetClassName(h, clsBuf, clsBuf.Capacity);
            string cls = clsBuf.ToString();
            if (string.IsNullOrEmpty(cls)) return true;

            // EnumWindows walks top-to-bottom in Z-order: once we reach the desktop
            // layer (Progman or the WorkerW hosting SHELLDLL_DefView during Win+D),
            // any remaining windows sit BEHIND the desktop and must not trigger pause.
            if (cls == "Progman") return false;
            if (cls == "WorkerW" && Native.FindWindowEx(h, IntPtr.Zero, "SHELLDLL_DefView", null) != IntPtr.Zero)
                return false;

            if (IsIgnoredWindowClass(cls)) return true;

            uint wpid = 0;
            Native.GetWindowThreadProcessId(h, out wpid);
            if (wpid == SelfPid) return true;

            int st = Native.GetWindowLong(h, Native.GWL_STYLE);
            if ((st & Native.WS_CHILD) != 0) return true;

            int ex = Native.GetWindowLong(h, Native.GWL_EXSTYLE);
            if ((ex & 0x00000080 /* WS_EX_TOOLWINDOW */) != 0) return true;
            if ((ex & 0x00000020 /* WS_EX_TRANSPARENT */) != 0) return true;
            if ((ex & 0x08000000 /* WS_EX_NOACTIVATE */) != 0) return true;

            int cloaked = 0;
            if (Native.DwmGetWindowAttribute(h, 14 /* DWMWA_CLOAKED */, out cloaked, 4) == 0 && cloaked != 0)
                return true;

            Native.RECT wr;
            if (Native.DwmGetWindowAttribute(h, 9 /* DWMWA_EXTENDED_FRAME_BOUNDS */, out wr, rectSize) != 0)
            {
                if (!Native.GetWindowRect(h, out wr)) return true;
            }
            if ((wr.Right - wr.Left) < 120 || (wr.Bottom - wr.Top) < 80) return true;
            if (wr.Right <= sampleArea.Left || wr.Left >= sampleArea.Right
                || wr.Bottom <= sampleArea.Top || wr.Top >= sampleArea.Bottom)
                return true;

            for (int r = 0; r < Rows; r++)
            {
                int py = ys[r];
                if (py < wr.Top || py >= wr.Bottom) continue;
                int rowBase = r * Cols;
                for (int c = 0; c < Cols; c++)
                {
                    ulong bit = 1UL << (rowBase + c);
                    if ((coveredMask & bit) != 0UL) continue;
                    int px = xs[c];
                    if (px >= wr.Left && px < wr.Right)
                    {
                        coveredMask |= bit;
                        coveredCount++;
                        if (coveredCount >= needed) return false;
                    }
                }
            }
            return true;
        }, IntPtr.Zero);

        return coveredCount >= needed;
    }

    // ---------------------------------------------------------------- 最大化 / 全屏 / 锁屏 / 省电时暂停
    void PollForeground()
    {
        CheckVirtualDesktopSwitch(false);
        bool glActive = glHost != null && glHost.IsRunning;
        bool vidActive = videoHost != null && videoHost.IsRunning;
        if (!glActive && !vidActive && (web == null || web.CoreWebView2 == null)) return;
        SyncPowerPerf(false);
        IntPtr curFg = Native.GetForegroundWindow();
        if (uiTextFocused && !IsDesktopForeground() && (focusedFgHwnd == IntPtr.Zero || curFg != focusedFgHwnd))
            BlurUiText();
        bool pause = manualPause;
        string pauseBy = "";
        if (!pause && sessionLocked) { pause = true; pauseBy = "SessionLock"; }
        if (!pause && !disableAutoPause && rulePause) { pause = true; pauseBy = "FocusRule:" + rulePauseReason; }
        if (!pause && !disableAutoPause && PowerHelper.IsRemoteSession()) { pause = true; pauseBy = "RemoteSession"; }
        if (!pause && !disableAutoPause)
        {
            bool onBattery, batterySaver;
            PowerHelper.QueryPower(out onBattery, out batterySaver);
            if (batterySaver) { pause = true; pauseBy = "BatterySaver"; }
        }
        IntPtr fg = Native.GetForegroundWindow();
        int cloaked = 0;
        if (!pause && !disableAutoPause && fg != IntPtr.Zero && fg != Handle && Native.IsWindowVisible(fg)
            && (Native.DwmGetWindowAttribute(fg, 14 /* DWMWA_CLOAKED */, out cloaked, 4) != 0 || cloaked == 0))
        {
            var cls = new StringBuilder(64);
            Native.GetClassName(fg, cls, 64);
            string c = cls.ToString();
            if (c != "Progman" && c != "WorkerW" && c != "Shell_TrayWnd" && c != "Shell_SecondaryTrayWnd")
            {
                Native.RECT wr;
                Native.GetWindowRect(fg, out wr);
                bool covers = wr.Left <= screen.Left && wr.Top <= screen.Top && wr.Right >= screen.Right && wr.Bottom >= screen.Bottom;
                int cx = (wr.Left + wr.Right) / 2, cy = (wr.Top + wr.Bottom) / 2;
                bool lowCovers = false;
                if (lowMode)
                {
                    int iw = Math.Max(0, Math.Min(screen.Right, wr.Right) - Math.Max(screen.Left, wr.Left));
                    int ih = Math.Max(0, Math.Min(screen.Bottom, wr.Bottom) - Math.Max(screen.Top, wr.Top));
                    long scrArea = Math.Max(1L, (long)screen.Width * screen.Height);
                    if ((long)iw * ih * 100L >= scrArea * 65L) lowCovers = true;
                }
                if (screen.Contains(cx, cy) && (covers || Native.IsZoomed(fg) || lowCovers)) { pause = true; pauseBy = c; }
            }
        }
        if (!pause && !disableAutoPause && IsScreenCoveredByGrid(screen, lowMode ? 80 : 95))
        {
            pause = true;
            pauseBy = lowMode ? "GridCoverage>=80%" : "GridCoverage>=95%";
        }
        int p = pause ? 1 : 0;
        if (p == lastPause) return;
        lastPause = p;
        ApplyWebViewLowMode(lowMode);
        if (PauseChanged != null) PauseChanged(pause);
        Post("{\"t\":\"pause\",\"v\":" + (pause ? "true" : "false") + "}");
        Log.Write(pause ? "暂停（有窗口最大化 / 全屏，或手动暂停）" + (pauseBy == "" ? "" : "，前台窗口类 " + pauseBy) : "继续播放");
    }

    // ---------------------------------------------------------------- 退出：拆掉窗口，让资源管理器重画原壁纸
    public void Shutdown()
    {
        if (shuttingDown) return;
        shuttingDown = true;
        UnbindSystemEvents();
        StopMouseHook();
        StopWindowTrackHooks();
        iconTimer.Stop(); fgTimer.Stop(); winTimer.Stop();
        if (vdSettleTimer != null) { try { vdSettleTimer.Stop(); vdSettleTimer.Dispose(); } catch { } vdSettleTimer = null; }
        if (winEventHook != IntPtr.Zero) { Native.UnhookWinEvent(winEventHook); winEventHook = IntPtr.Zero; }
        if (desktopSwitchHook != IntPtr.Zero) { Native.UnhookWinEvent(desktopSwitchHook); desktopSwitchHook = IntPtr.Zero; }
        StopNativeVideo();
        StopNativeGl();
        reader.ResetOrbitalPositions();
        reader.Dispose();
        IntPtr parent = parentHwnd;
        uint pid = webBrowserPid;
        if (web != null)
        {
            try { if (pid == 0 && web.CoreWebView2 != null) pid = web.CoreWebView2.BrowserProcessId; } catch { }
            HashSet<uint> prePids = pid != 0 ? WebViewProcessGuard.CollectWebViewPidsUnder(new uint[] { pid }) : null;
            try { web.Dispose(); } catch { }
            web = null;
            hookWebReady = false;
            webBrowserPid = 0;
            if (pid != 0 || (prePids != null && prePids.Count > 0))
                WebViewProcessGuard.ScheduleTerminateBrowserTree(pid, prePids);
        }
        if (IsHandleCreated) { Native.SetParent(Handle, IntPtr.Zero); Hide(); }
        // 不改动壁纸设置（幻灯片 / 聚焦壁纸也不受影响），只让资源管理器重画
        if (parent != IntPtr.Zero && Native.IsWindow(parent))
            Native.RedrawWindow(parent, IntPtr.Zero, IntPtr.Zero, 0x1 | 0x4 | 0x80 | 0x100);
        Close();
    }

    protected override void OnHandleDestroyed(EventArgs e)
    {
        UnbindSystemEvents();
        StopMouseHook();
        StopWindowTrackHooks();
        if (winEventHook != IntPtr.Zero) { Native.UnhookWinEvent(winEventHook); winEventHook = IntPtr.Zero; }
        if (desktopSwitchHook != IntPtr.Zero) { Native.UnhookWinEvent(desktopSwitchHook); desktopSwitchHook = IntPtr.Zero; }
        if (vdSettleTimer != null) { try { vdSettleTimer.Stop(); vdSettleTimer.Dispose(); } catch { } vdSettleTimer = null; }
        iconTimer.Stop(); fgTimer.Stop(); winTimer.Stop();
        if (vdSettleTimer != null) { try { vdSettleTimer.Stop(); vdSettleTimer.Dispose(); } catch { } vdSettleTimer = null; }
        if (winEventHook != IntPtr.Zero) { Native.UnhookWinEvent(winEventHook); winEventHook = IntPtr.Zero; }
        if (desktopSwitchHook != IntPtr.Zero) { Native.UnhookWinEvent(desktopSwitchHook); desktopSwitchHook = IntPtr.Zero; }
        StopNativeVideo();
        StopNativeGl();
        reader.ResetOrbitalPositions();
        reader.Dispose();
        base.OnHandleDestroyed(e);
    }
}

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
