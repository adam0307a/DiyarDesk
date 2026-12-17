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
