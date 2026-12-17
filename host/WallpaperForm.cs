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
    string mappedCustomHost;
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
            mappedCustomHost = null;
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
                bool isCustomGl = CustomThemes.IsCustomGlThemeId(themeId);
                ThemeCapabilities caps = isCustomGl
                    ? ThemeCapabilities.ForCustom()
                    : ThemeCapabilities.ForBuiltIn(allowMoveIcons);
                try { OnWallJsonMessage(msg, caps, "native-gl:" + (themeId ?? "")); }
                catch (Exception ex) { Log.Write("[THEME] GL message dispatch error: " + ex.Message); }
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

    string PrepareWallpaperNavigationUrl(CoreWebView2 core)
    {
        string newHost, newFolder;
        string baseUrl = WebCustomHelper.IsolatedPageUrl(page, out newHost, out newFolder);
        if (core != null)
        {
            if (!string.IsNullOrEmpty(mappedCustomHost) && !string.Equals(mappedCustomHost, newHost, StringComparison.OrdinalIgnoreCase))
            {
                try { core.ClearVirtualHostNameToFolderMapping(mappedCustomHost); } catch { }
                mappedCustomHost = null;
            }
            if (!string.IsNullOrEmpty(newHost) && !string.IsNullOrEmpty(newFolder))
            {
                Directory.CreateDirectory(newFolder);
                core.SetVirtualHostNameToFolderMapping(newHost, newFolder, CoreWebView2HostResourceAccessKind.Allow);
                mappedCustomHost = newHost;
            }
        }
        return baseUrl + "?wallpaper=1" + (lowMode ? "&low=1" : "");
    }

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
        try { web.CoreWebView2.Navigate(PrepareWallpaperNavigationUrl(web.CoreWebView2)); }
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

    struct ThemeCapabilities
    {
        public bool AllowUiRects;
        public bool AllowAudioPlay;
        public bool AllowVirtualIcons;
        public bool AllowTextFocus;
        public bool AllowMediaSubscribe;
        public bool AllowMediaCmd;
        public bool AllowMoveIcons;

        public static ThemeCapabilities ForBuiltIn(bool allowMoveIcons)
        {
            return new ThemeCapabilities
            {
                AllowUiRects = true,
                AllowAudioPlay = true,
                AllowVirtualIcons = true,
                AllowTextFocus = true,
                AllowMediaSubscribe = true,
                AllowMediaCmd = true,
                AllowMoveIcons = allowMoveIcons
            };
        }

        public static ThemeCapabilities ForCustom()
        {
            return new ThemeCapabilities
            {
                AllowUiRects = false,
                AllowAudioPlay = false,
                AllowVirtualIcons = false,
                AllowTextFocus = false,
                AllowMediaSubscribe = false,
                AllowMediaCmd = false,
                AllowMoveIcons = false
            };
        }
    }

    void OnWallJsonMessage(string msg, ThemeCapabilities caps, string originLabel)
    {
        var m = Json.Parse(msg) as Dictionary<string, object>;
        if (m == null) return;
        object tObj;
        if (!m.TryGetValue("t", out tObj) || !(tObj is string)) return;
        string kind = (string)tObj;
        if (kind == "uiRect" || kind == "uiRects")
        {
            if (!caps.AllowUiRects) { Log.Write("[THEME] Blocked '" + kind + "' from restricted origin: " + (originLabel ?? "unknown")); return; }
            UpdateUiRectGroup(kind, m);
        }
        else if (kind == "setAudioPlay")
        {
            if (!caps.AllowAudioPlay) { Log.Write("[THEME] Blocked '" + kind + "' from restricted origin: " + (originLabel ?? "unknown")); return; }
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
            if (!caps.AllowVirtualIcons) { Log.Write("[THEME] Blocked '" + kind + "' from restricted origin: " + (originLabel ?? "unknown")); return; }
            object vObj;
            if (m.TryGetValue("v", out vObj) && VirtualIconsSaved != null) VirtualIconsSaved(vObj);
        }
        else if (kind == "saveVirtualBarCollapsed")
        {
            if (!caps.AllowVirtualIcons) { Log.Write("[THEME] Blocked '" + kind + "' from restricted origin: " + (originLabel ?? "unknown")); return; }
            object vObj;
            if (m.TryGetValue("v", out vObj) && VirtualBarCollapsedSaved != null) VirtualBarCollapsedSaved(vObj);
        }
        else if (kind == "textFocus")
        {
            if (!caps.AllowTextFocus) { Log.Write("[THEME] Blocked '" + kind + "' from restricted origin: " + (originLabel ?? "unknown")); return; }
            object vObj;
            bool focused = m.TryGetValue("v", out vObj) && vObj is bool && (bool)vObj;
            SetUiTextFocus(focused);
        }
        else if (kind == "mediaSubscribe")
        {
            if (!caps.AllowMediaSubscribe) { Log.Write("[THEME] Blocked '" + kind + "' from restricted origin: " + (originLabel ?? "unknown")); return; }
            object vObj;
            bool sub = !m.TryGetValue("v", out vObj) || !(vObj is bool) || (bool)vObj;
            SetMediaSubscribed(sub);
        }
        else if (kind == "mediaCmd")
        {
            if (!caps.AllowMediaCmd) { Log.Write("[THEME] Blocked '" + kind + "' from restricted origin: " + (originLabel ?? "unknown")); return; }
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
            if (!caps.AllowMoveIcons) { Log.Write("[THEME] Blocked '" + kind + "' from restricted origin: " + (originLabel ?? "unknown")); return; }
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
                    "moveIcons", allowMoveIcons,
                    "orbitUi", allowMoveIcons,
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
                bool trustedBuiltIn = WebViewSecurity.IsBuiltInOrigin(a.Source)
                    && (page == null || !page.StartsWith("__custom/", StringComparison.Ordinal));
                ThemeCapabilities caps = trustedBuiltIn
                    ? ThemeCapabilities.ForBuiltIn(allowMoveIcons)
                    : ThemeCapabilities.ForCustom();
                try { OnWallJsonMessage(msg, caps, a.Source); }
                catch (Exception ex) { Log.Write("[THEME] Web message dispatch error: " + ex.Message); }
            }
        };
        core.NavigationStarting += delegate
        {
            allowMoveIcons = false;
            reader.ResetOrbitalPositions();
        };
        if (glHost == null || !glHost.IsRunning)
        {
            core.Navigate(PrepareWallpaperNavigationUrl(core));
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
