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

    public static bool IsSafeSubdomainLabel(string label)
    {
        if (string.IsNullOrEmpty(label) || label.Length > 63) return false;
        if (label[0] == '-' || label[label.Length - 1] == '-') return false;
        for (int i = 0; i < label.Length; i++)
        {
            char c = label[i];
            bool ok = (c >= 'a' && c <= 'z') || (c >= '0' && c <= '9') || c == '-';
            if (!ok) return false;
        }
        return true;
    }

    public static bool TrySplitCustomPage(string page, out string themeId, out string relEntry)
    {
        themeId = null;
        relEntry = null;
        if (string.IsNullOrEmpty(page) || !page.StartsWith("__custom/", StringComparison.Ordinal))
            return false;
        string rest = page.Substring("__custom/".Length).Replace('\\', '/');
        int slash = rest.IndexOf('/');
        if (slash <= 0 || slash >= rest.Length - 1) return false;
        string tid = rest.Substring(0, slash);
        string rel = rest.Substring(slash + 1);
        if (string.IsNullOrEmpty(tid) || tid == "." || tid == ".." || string.IsNullOrEmpty(rel))
            return false;
        string[] segs = rel.Split('/');
        for (int i = 0; i < segs.Length; i++)
        {
            if (segs[i] == "..") return false;
        }
        themeId = tid;
        relEntry = rel;
        return true;
    }

    public static string IsolatedPageUrl(string page, out string customHost, out string customFolder)
    {
        customHost = null;
        customFolder = null;
        string tid, rel;
        if (TrySplitCustomPage(page, out tid, out rel))
        {
            string lowerTid = tid.ToLowerInvariant();
            if (IsSafeSubdomainLabel(lowerTid))
            {
                string rootDir = Path.GetFullPath(CustomThemes.Dir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                string themeDir = Path.GetFullPath(Path.Combine(rootDir, tid));
                if (themeDir.StartsWith(rootDir + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) && Directory.Exists(themeDir))
                {
                    customHost = lowerTid + "." + CustomHost;
                    customFolder = themeDir;
                    return "https://" + customHost + "/" + EncodePathSegments(rel);
                }
            }
        }
        if (!string.IsNullOrEmpty(page) && page.StartsWith("__custom/", StringComparison.Ordinal))
        {
            customHost = CustomHost;
            customFolder = CustomThemes.Dir;
        }
        return PageUrl(page);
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

    public static bool IsCustomSubdomainHost(string host)
    {
        if (string.IsNullOrEmpty(host)) return false;
        string suffix = "." + WebCustomHelper.CustomHost;
        if (!host.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)) return false;
        string label = host.Substring(0, host.Length - suffix.Length).ToLowerInvariant();
        return WebCustomHelper.IsSafeSubdomainLabel(label);
    }

    public static bool IsBuiltInOrigin(string uri)
    {
        if (string.IsNullOrEmpty(uri)) return false;
        Uri parsed;
        if (!Uri.TryCreate(uri, UriKind.Absolute, out parsed)) return false;
        return string.Equals(parsed.Scheme, "https", StringComparison.OrdinalIgnoreCase)
            && string.Equals(parsed.Host, "app.local", StringComparison.OrdinalIgnoreCase);
    }

    public static bool IsCustomOrigin(string uri)
    {
        if (string.IsNullOrEmpty(uri)) return false;
        Uri parsed;
        if (!Uri.TryCreate(uri, UriKind.Absolute, out parsed)) return false;
        if (!string.Equals(parsed.Scheme, "https", StringComparison.OrdinalIgnoreCase)) return false;
        return string.Equals(parsed.Host, WebCustomHelper.CustomHost, StringComparison.OrdinalIgnoreCase)
            || IsCustomSubdomainHost(parsed.Host);
    }

    public static bool IsAllowedLocalUri(string uri)
    {
        if (string.IsNullOrEmpty(uri)) return false;
        Uri parsed;
        if (!Uri.TryCreate(uri, UriKind.Absolute, out parsed)) return false;
        string scheme = parsed.Scheme.ToLowerInvariant();
        if (scheme == "about" || scheme == "data" || scheme == "blob") return true;
        if (scheme == "https" && (AllowedHosts.Contains(parsed.Host) || IsCustomSubdomainHost(parsed.Host))) return true;
        return false;
    }

    public static bool IsAllowedMessageSource(string source)
    {
        if (string.IsNullOrEmpty(source)) return false;
        Uri parsed;
        if (!Uri.TryCreate(source, UriKind.Absolute, out parsed)) return false;
        return string.Equals(parsed.Scheme, "https", StringComparison.OrdinalIgnoreCase)
            && (AllowedMessageHosts.Contains(parsed.Host) || IsCustomSubdomainHost(parsed.Host));
    }

    public static bool IsSafeExternalHttpUri(string uri)
    {
        if (string.IsNullOrEmpty(uri)) return false;
        Uri parsed;
        if (!Uri.TryCreate(uri, UriKind.Absolute, out parsed)) return false;
        string scheme = parsed.Scheme.ToLowerInvariant();
        return (scheme == "http" || scheme == "https")
            && !AllowedHosts.Contains(parsed.Host)
            && !IsCustomSubdomainHost(parsed.Host);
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
