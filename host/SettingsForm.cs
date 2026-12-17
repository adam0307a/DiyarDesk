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
