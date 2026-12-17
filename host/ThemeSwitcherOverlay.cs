// Hyprland / Quickshell-inspired Floating Glass Quick Theme Switcher Carousel + Quick-Step OSD.
// Pure native C# 5 + GDI+ per-pixel alpha UpdateLayeredWindow (0 WebView2, 60 FPS spring physics).

using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Windows.Forms;

sealed class SwitcherThemeItem
{
    public string Id;
    public string Name;
    public string Desc;
    public string Category;
    public string ThumbCss;
    public bool IsNativeGl;
    public bool IsNativeVideo;
    public bool IsAdaptive;
    public bool IsCustom;
    public Color AccentColor;
    public Color[] Gradient;
    public Bitmap Thumb;
    public bool ThumbAttempted;
}

static class ThemeThumbHelper
{
    static readonly Regex HexColorRx = new Regex(@"#([0-9a-fA-F]{6}|[0-9a-fA-F]{3})\b", RegexOptions.Compiled);
    static readonly Regex RgbColorRx = new Regex(@"rgba?\(\s*(\d+)\s*,\s*(\d+)\s*,\s*(\d+)", RegexOptions.Compiled);
    static readonly Regex ThumbUrlRx = new Regex(@"url\(\s*['""]?([^'""\)\?]+)", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    public static Color[] ParseGradient(string thumb)
    {
        var cols = new List<Color>();
        if (!string.IsNullOrEmpty(thumb))
        {
            foreach (Match m in HexColorRx.Matches(thumb))
            {
                string h = m.Groups[1].Value;
                try
                {
                    if (h.Length == 3)
                        h = new string(new char[] { h[0], h[0], h[1], h[1], h[2], h[2] });
                    int r = int.Parse(h.Substring(0, 2), NumberStyles.HexNumber);
                    int g = int.Parse(h.Substring(2, 2), NumberStyles.HexNumber);
                    int b = int.Parse(h.Substring(4, 2), NumberStyles.HexNumber);
                    cols.Add(Color.FromArgb(r, g, b));
                }
                catch { }
                if (cols.Count >= 3) break;
            }
            if (cols.Count < 2)
            {
                foreach (Match m in RgbColorRx.Matches(thumb))
                {
                    try
                    {
                        int r = Math.Min(255, int.Parse(m.Groups[1].Value));
                        int g = Math.Min(255, int.Parse(m.Groups[2].Value));
                        int b = Math.Min(255, int.Parse(m.Groups[3].Value));
                        cols.Add(Color.FromArgb(r, g, b));
                    }
                    catch { }
                    if (cols.Count >= 3) break;
                }
            }
        }
        if (cols.Count == 0) return new Color[] { Color.FromArgb(24, 52, 92), Color.FromArgb(56, 189, 248) };
        if (cols.Count == 1) return new Color[] { cols[0], ControlPaint.Light(cols[0], 0.25f) };
        return cols.ToArray();
    }

    public static Color PickAccentColor(Color[] grad)
    {
        if (grad == null || grad.Length == 0) return Color.FromArgb(56, 189, 248);
        Color best = grad[grad.Length - 1];
        float bestScore = -1f;
        for (int i = 0; i < grad.Length; i++)
        {
            Color c = grad[i];
            float max = Math.Max(c.R, Math.Max(c.G, c.B)) / 255f;
            float min = Math.Min(c.R, Math.Min(c.G, c.B)) / 255f;
            float sat = max > 0.01f ? (max - min) / max : 0f;
            float score = sat * 0.7f + max * 0.3f;
            if (score > bestScore)
            {
                bestScore = score;
                best = c;
            }
        }
        int r = Math.Max(80, (int)best.R);
        int g = Math.Max(80, (int)best.G);
        int b = Math.Max(80, (int)best.B);
        if (r == g && g == b) return Color.FromArgb(92, 198, 250);
        return Color.FromArgb(r, g, b);
    }

    public static string ResolveThumbPath(string pageDir, string id, string thumbCss)
    {
        string relPath = null;
        if (!string.IsNullOrEmpty(thumbCss))
        {
            var m = ThumbUrlRx.Match(thumbCss);
            if (m.Success) relPath = m.Groups[1].Value.Trim();
        }
        if (!string.IsNullOrEmpty(relPath))
        {
            if (relPath.StartsWith("__custom/", StringComparison.Ordinal))
            {
                string fullPath, mime;
                if (CustomThemes.ResolveFile(relPath, out fullPath, out mime)) return fullPath;
            }
            else if (!string.IsNullOrEmpty(pageDir))
            {
                string cand = Path.Combine(pageDir, relPath.Replace('/', Path.DirectorySeparatorChar));
                if (File.Exists(cand)) return cand;
            }
        }
        if (!string.IsNullOrEmpty(pageDir) && !string.IsNullOrEmpty(id))
        {
            string fallbackWebp = Path.Combine(Path.Combine(pageDir, "thumbs"), id + ".webp");
            if (File.Exists(fallbackWebp)) return fallbackWebp;
        }
        return null;
    }

    public static Bitmap DecodeThumbScaled(string filePath, int maxWidth)
    {
        if (string.IsNullOrEmpty(filePath) || !File.Exists(filePath)) return null;
#if HAS_WIC_WEBP
        try
        {
            using (var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            {
                var dec = System.Windows.Media.Imaging.BitmapDecoder.Create(
                    fs,
                    System.Windows.Media.Imaging.BitmapCreateOptions.None,
                    System.Windows.Media.Imaging.BitmapCacheOption.OnLoad);
                if (dec.Frames.Count > 0)
                {
                    System.Windows.Media.Imaging.BitmapSource src = dec.Frames[0];
                    if (src.PixelWidth > maxWidth && src.PixelWidth > 0)
                    {
                        double sc = (double)maxWidth / src.PixelWidth;
                        src = new System.Windows.Media.Imaging.TransformedBitmap(src, new System.Windows.Media.ScaleTransform(sc, sc));
                    }
                    var fmt = new System.Windows.Media.Imaging.FormatConvertedBitmap(src, System.Windows.Media.PixelFormats.Bgra32, null, 0);
                    int w = fmt.PixelWidth;
                    int h = fmt.PixelHeight;
                    var bmp = new Bitmap(w, h, PixelFormat.Format32bppArgb);
                    var data = bmp.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
                    try
                    {
                        fmt.CopyPixels(System.Windows.Int32Rect.Empty, data.Scan0, data.Stride * h, data.Stride);
                    }
                    finally
                    {
                        bmp.UnlockBits(data);
                    }
                    return bmp;
                }
            }
        }
        catch { }
#endif
        try
        {
            using (var img = Image.FromFile(filePath))
                return new Bitmap(img);
        }
        catch { return null; }
    }
}

sealed class ThemeSwitcherOverlay : Form
{
    const int WS_EX_LAYERED = 0x00080000;
    const int WS_EX_TOOLWINDOW = 0x00000080;
    const int WS_EX_TOPMOST = 0x00000008;
    const byte AC_SRC_OVER = 0x00;
    const byte AC_SRC_ALPHA = 0x01;
    const uint ULW_ALPHA = 0x00000002;
    const int SW_SHOWNOACTIVATE = 4;
    const int VK_CONTROL = 0x11;
    const int VK_MENU = 0x12;
    static readonly IntPtr HWND_TOPMOST = new IntPtr(-1);

    [StructLayout(LayoutKind.Sequential)]
    struct POINT { public int X, Y; }

    [StructLayout(LayoutKind.Sequential)]
    struct SIZE { public int Width, Height; }

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    struct BLENDFUNCTION
    {
        public byte BlendOp;
        public byte BlendFlags;
        public byte SourceConstantAlpha;
        public byte AlphaFormat;
    }

    [DllImport("user32.dll", SetLastError = true)]
    static extern bool UpdateLayeredWindow(IntPtr hwnd, IntPtr hdcDst, ref POINT pptDst, ref SIZE psize,
        IntPtr hdcSrc, ref POINT pptSrc, int crKey, ref BLENDFUNCTION pblend, uint dwFlags);

    [DllImport("user32.dll")]
    static extern short GetAsyncKeyState(int vKey);

    [DllImport("user32.dll")]
    static extern IntPtr GetDC(IntPtr hWnd);

    [DllImport("user32.dll")]
    static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);

    [DllImport("gdi32.dll")]
    static extern IntPtr CreateCompatibleDC(IntPtr hdc);

    [DllImport("gdi32.dll")]
    static extern bool DeleteDC(IntPtr hdc);

    [DllImport("gdi32.dll")]
    static extern IntPtr SelectObject(IntPtr hdc, IntPtr hObject);

    [DllImport("gdi32.dll")]
    static extern bool DeleteObject(IntPtr hObject);

    static bool IsCtrlAltHeld()
    {
        return (GetAsyncKeyState(VK_CONTROL) & 0x8000) != 0
            && (GetAsyncKeyState(VK_MENU) & 0x8000) != 0;
    }

    sealed class HitRegion
    {
        public RectangleF Rect;
        public string Kind; // "card", "cat", "trans", "prev", "next", "clearSearch"
        public int Index;
        public string Tag;
    }

    readonly HostContext host;
    readonly string pageDir;
    readonly System.Windows.Forms.Timer animTimer;
    readonly System.Windows.Forms.Timer osdTimer;
    readonly System.Windows.Forms.Timer holdPollTimer;
    readonly List<SwitcherThemeItem> allItems = new List<SwitcherThemeItem>();
    readonly List<SwitcherThemeItem> filteredItems = new List<SwitcherThemeItem>();
    readonly List<HitRegion> hitRegions = new List<HitRegion>();
    readonly Dictionary<string, Bitmap> thumbCache = new Dictionary<string, Bitmap>(StringComparer.OrdinalIgnoreCase);

    Bitmap surfaceBmp;
    float dpiScale = 1f;
    int dockW, dockH, marginPx;
    RectangleF dockRect;

    bool interactiveMode;
    bool holdCtrlAltMode;
    bool closingAnim;
    float openAnim;
    DateTime openedUtc = DateTime.MinValue;
    DateTime lastTickUtc = DateTime.UtcNow;
    DateTime transitionFlashUntilUtc = DateTime.MinValue;

    string activeCategory = "all";
    string searchQuery = "";
    int selectedIndex;
    float visualPos;
    int lastStepDir = 1;
    string hoveredKind = "";
    int hoveredIndex = -1;
    string hoveredTag = "";

    Font fTitle, fCardTitle, fSub, fPill, fBadge, fChevron, fSmall;

    public ThemeSwitcherOverlay(HostContext host, string pageDir)
    {
        this.host = host;
        this.pageDir = pageDir;

        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        TopMost = true;
        StartPosition = FormStartPosition.Manual;
        KeyPreview = true;
        DoubleBuffered = false;

        animTimer = new System.Windows.Forms.Timer();
        animTimer.Interval = 16;
        animTimer.Tick += OnAnimTick;

        osdTimer = new System.Windows.Forms.Timer();
        osdTimer.Interval = 1450;
        osdTimer.Tick += delegate
        {
            osdTimer.Stop();
            if (!interactiveMode && !holdCtrlAltMode && Visible)
                BeginClose();
        };

        holdPollTimer = new System.Windows.Forms.Timer();
        holdPollTimer.Interval = 30;
        holdPollTimer.Tick += delegate
        {
            if (!Visible || closingAnim || interactiveMode || !holdCtrlAltMode)
            {
                holdPollTimer.Stop();
                holdCtrlAltMode = false;
                return;
            }
            if (!IsCtrlAltHeld())
            {
                holdPollTimer.Stop();
                holdCtrlAltMode = false;
                BeginClose();
            }
        };

        EnsureFonts(1f);
    }

    protected override CreateParams CreateParams
    {
        get
        {
            CreateParams cp = base.CreateParams;
            cp.ExStyle = (cp.ExStyle & ~Native.WS_EX_APPWINDOW)
                | WS_EX_LAYERED
                | WS_EX_TOOLWINDOW
                | WS_EX_TOPMOST;
            return cp;
        }
    }

    protected override bool ShowWithoutActivation
    {
        get { return !interactiveMode; }
    }

    void EnsureFonts(float s)
    {
        if (Math.Abs(dpiScale - s) < 0.02f && fTitle != null) return;
        dpiScale = s;
        DisposeFonts();
        fTitle = new Font("Segoe UI", 13.5f * s, FontStyle.Bold, GraphicsUnit.Point);
        fCardTitle = new Font("Segoe UI", 10f * s, FontStyle.Bold, GraphicsUnit.Point);
        fSub = new Font("Segoe UI", 9f * s, FontStyle.Regular, GraphicsUnit.Point);
        fPill = new Font("Segoe UI", 8.5f * s, FontStyle.Bold, GraphicsUnit.Point);
        fBadge = new Font("Segoe UI", 7.6f * s, FontStyle.Bold, GraphicsUnit.Point);
        fChevron = new Font("Segoe UI", 16f * s, FontStyle.Bold, GraphicsUnit.Point);
        fSmall = new Font("Segoe UI", 8f * s, FontStyle.Regular, GraphicsUnit.Point);
    }

    void DisposeFonts()
    {
        if (fTitle != null) { fTitle.Dispose(); fTitle = null; }
        if (fCardTitle != null) { fCardTitle.Dispose(); fCardTitle = null; }
        if (fSub != null) { fSub.Dispose(); fSub = null; }
        if (fPill != null) { fPill.Dispose(); fPill = null; }
        if (fBadge != null) { fBadge.Dispose(); fBadge = null; }
        if (fChevron != null) { fChevron.Dispose(); fChevron = null; }
        if (fSmall != null) { fSmall.Dispose(); fSmall = null; }
    }

    public bool IsInteractiveOpen
    {
        get { return Visible && !closingAnim && interactiveMode; }
    }

    public void OpenInteractive()
    {
        bool wasVisible = Visible && !closingAnim;
        interactiveMode = true;
        holdCtrlAltMode = false;
        closingAnim = false;
        osdTimer.Stop();
        holdPollTimer.Stop();

        ReloadDeck(true);
        ConfigureGeometryForCursorScreen();
        if (!wasVisible)
        {
            openAnim = 0.06f;
            visualPos = selectedIndex;
        }
        openedUtc = DateTime.UtcNow;
        ShowAndFocus();
        StartAnimLoop();
    }

    public void ShowOsdStep(string activeThemeId, int dir)
    {
        bool keepInteractive = Visible && !closingAnim && interactiveMode;
        if (!keepInteractive)
            interactiveMode = false;

        closingAnim = false;
        lastStepDir = dir >= 0 ? 1 : -1;

        if (!Visible || allItems.Count == 0)
        {
            ReloadDeck(false);
            ConfigureGeometryForCursorScreen();
            openAnim = 0.10f;
            int idx = FindFilteredIndex(activeThemeId);
            if (idx >= 0)
            {
                selectedIndex = idx;
                visualPos = WrapPrevVisualPos(idx, lastStepDir, filteredItems.Count);
            }
        }
        else
        {
            if (!string.IsNullOrEmpty(activeCategory) && activeCategory != "all")
            {
                activeCategory = "all";
                searchQuery = "";
                ApplyFilter(activeThemeId);
            }
            int idx = FindFilteredIndex(activeThemeId);
            if (idx >= 0) selectedIndex = idx;
        }

        if (keepInteractive)
        {
            osdTimer.Stop();
            holdPollTimer.Stop();
            holdCtrlAltMode = false;
            RenderAndPresent();
            StartAnimLoop();
            return;
        }

        osdTimer.Stop();
        holdPollTimer.Stop();
        if (IsCtrlAltHeld())
        {
            holdCtrlAltMode = true;
            holdPollTimer.Start();
        }
        else
        {
            holdCtrlAltMode = false;
            osdTimer.Start();
        }
        ShowNoActivate();
        StartAnimLoop();
    }

    public void NotifyTransitionStyleChanged()
    {
        transitionFlashUntilUtc = DateTime.UtcNow.AddMilliseconds(900);
        if (Visible)
        {
            RenderAndPresent();
            StartAnimLoop();
        }
    }

    public void BeginClose()
    {
        if (!Visible || closingAnim) return;
        closingAnim = true;
        holdCtrlAltMode = false;
        osdTimer.Stop();
        holdPollTimer.Stop();
        StartAnimLoop();
    }

    void ShowAndFocus()
    {
        RenderAndPresent();
        if (!Visible) Show();
        Native.SetWindowPos(Handle, HWND_TOPMOST, Left, Top, Width, Height, Native.SWP_NOSIZE | Native.SWP_NOMOVE | Native.SWP_SHOWWINDOW);
        Activate();
        Native.SetForegroundWindow(Handle);
        Focus();
    }

    void ShowNoActivate()
    {
        RenderAndPresent();
        if (!Visible)
            Native.ShowWindow(Handle, SW_SHOWNOACTIVATE);
        Native.SetWindowPos(Handle, HWND_TOPMOST, Left, Top, Width, Height,
            Native.SWP_NOSIZE | Native.SWP_NOMOVE | Native.SWP_NOACTIVATE | Native.SWP_SHOWWINDOW);
    }

    void ReloadDeck(bool resetFilters)
    {
        if (resetFilters)
        {
            activeCategory = "all";
            searchQuery = "";
        }
        allItems.Clear();
        var fresh = host.BuildSwitcherItems();
        if (fresh != null) allItems.AddRange(fresh);
        ApplyFilter(Settings.Theme);
        if (selectedIndex >= 0 && selectedIndex < filteredItems.Count)
            visualPos = selectedIndex;
        else
            visualPos = 0f;
    }

    void ConfigureGeometryForCursorScreen()
    {
        Screen scr = Screen.FromPoint(Cursor.Position);
        Rectangle wa = scr.WorkingArea;
        float s = Native.GetDpiForSystem() / 96f;
        if (s < 1f) s = 1f;
        if (s > 2.25f) s = 2.25f;

        int maxDockW = (int)Math.Floor(wa.Width * 0.88f);
        int targetDockW = Math.Min((int)Math.Round(1020f * s), maxDockW);
        targetDockW = Math.Max(640, targetDockW);
        float effScale = Math.Min(s, targetDockW / 1020f);
        if (effScale < 0.72f) effScale = 0.72f;
        EnsureFonts(effScale);

        dockW = targetDockW;
        dockH = (int)Math.Round(396f * effScale);
        marginPx = (int)Math.Round(28f * effScale);

        int totalW = dockW + marginPx * 2;
        int totalH = dockH + marginPx * 2;
        dockRect = new RectangleF(marginPx, marginPx, dockW, dockH);

        int left = wa.Left + (wa.Width - totalW) / 2;
        int top = wa.Top + (int)Math.Round((wa.Height - totalH) * 0.38f);
        if (top < wa.Top + 8) top = wa.Top + 8;

        if (surfaceBmp == null || surfaceBmp.Width != totalW || surfaceBmp.Height != totalH)
        {
            if (surfaceBmp != null) surfaceBmp.Dispose();
            surfaceBmp = new Bitmap(totalW, totalH, PixelFormat.Format32bppPArgb);
        }
        SetBounds(left, top, totalW, totalH);
    }

    void ApplyFilter(string preferThemeId)
    {
        string prevId = preferThemeId;
        if (string.IsNullOrEmpty(prevId) && selectedIndex >= 0 && selectedIndex < filteredItems.Count)
            prevId = filteredItems[selectedIndex].Id;

        filteredItems.Clear();
        string q = (searchQuery ?? "").Trim();
        bool hasQ = q.Length > 0;
        for (int i = 0; i < allItems.Count; i++)
        {
            var it = allItems[i];
            if (!string.Equals(activeCategory, "all", StringComparison.OrdinalIgnoreCase))
            {
                if (string.Equals(activeCategory, "custom", StringComparison.OrdinalIgnoreCase))
                {
                    if (!it.IsCustom && !string.Equals(it.Category, "custom", StringComparison.OrdinalIgnoreCase))
                        continue;
                }
                else if (!string.Equals(it.Category, activeCategory, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }
            }
            if (hasQ)
            {
                bool hit = (it.Name != null && it.Name.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0)
                    || (it.Id != null && it.Id.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0)
                    || (it.Desc != null && it.Desc.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0)
                    || (it.Category != null && it.Category.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0);
                if (!hit) continue;
            }
            filteredItems.Add(it);
        }

        int found = FindFilteredIndex(prevId);
        if (found >= 0) selectedIndex = found;
        else selectedIndex = 0;
        visualPos = selectedIndex;
    }

    int FindFilteredIndex(string themeId)
    {
        if (string.IsNullOrEmpty(themeId)) return -1;
        for (int i = 0; i < filteredItems.Count; i++)
            if (string.Equals(filteredItems[i].Id, themeId, StringComparison.OrdinalIgnoreCase))
                return i;
        return -1;
    }

    static float WrapPrevVisualPos(int targetIdx, int dir, int count)
    {
        if (count <= 1) return targetIdx;
        if (count >= 4) return targetIdx - dir;
        int prev = (targetIdx - dir + count) % count;
        return prev;
    }

    void StepSelection(int delta)
    {
        int n = filteredItems.Count;
        if (n <= 0) return;
        lastStepDir = delta >= 0 ? 1 : -1;
        if (n == 1)
        {
            selectedIndex = 0;
            return;
        }
        int next = ((selectedIndex + delta) % n + n) % n;
        if (n >= 4)
        {
            // Keep visualPos continuous across wrap boundaries
            float diff = ShortestWrappedDelta(visualPos, next, n);
            if (Math.Abs(diff - delta) > n * 0.5f)
                visualPos = next - delta;
        }
        selectedIndex = next;
        StartAnimLoop();
    }

    static float ShortestWrappedDelta(float from, int to, int count)
    {
        if (count <= 1) return to - from;
        float d = to - from;
        if (count < 4) return d;
        float half = count * 0.5f;
        while (d > half) d -= count;
        while (d < -half) d += count;
        return d;
    }

    void StartAnimLoop()
    {
        lastTickUtc = DateTime.UtcNow;
        if (!animTimer.Enabled) animTimer.Start();
    }

    void OnAnimTick(object sender, EventArgs e)
    {
        DateTime now = DateTime.UtcNow;
        float dt = (float)(now - lastTickUtc).TotalSeconds;
        lastTickUtc = now;
        if (dt <= 0f) dt = 0.016f;
        if (dt > 0.06f) dt = 0.06f;

        bool needMore = false;
        if (closingAnim)
        {
            openAnim -= dt * 7.5f;
            if (openAnim <= 0.01f)
            {
                openAnim = 0f;
                animTimer.Stop();
                Hide();
                closingAnim = false;
                return;
            }
            needMore = true;
        }
        else if (openAnim < 0.999f)
        {
            openAnim += (1f - openAnim) * Math.Min(1f, dt * 16f);
            if (openAnim > 0.995f) openAnim = 1f;
            else needMore = true;
        }

        int n = filteredItems.Count;
        if (n > 0)
        {
            float d = (n >= 4) ? ShortestWrappedDelta(visualPos, selectedIndex, n) : (selectedIndex - visualPos);
            if (Math.Abs(d) > 0.0025f)
            {
                visualPos += d * Math.Min(1f, dt * 15.5f);
                if (n >= 4)
                {
                    while (visualPos < 0f) visualPos += n;
                    while (visualPos >= n) visualPos -= n;
                }
                needMore = true;
            }
            else
            {
                visualPos = selectedIndex;
            }
        }

        if (now < transitionFlashUntilUtc) needMore = true;

        RenderAndPresent();
        if (!needMore) animTimer.Stop();
    }

    Bitmap GetItemThumb(SwitcherThemeItem item)
    {
        if (item == null) return null;
        if (item.Thumb != null) return item.Thumb;
        if (item.ThumbAttempted) return null;
        item.ThumbAttempted = true;
        string p = ThemeThumbHelper.ResolveThumbPath(pageDir, item.Id, item.ThumbCss);
        if (string.IsNullOrEmpty(p)) return null;
        Bitmap cached;
        if (thumbCache.TryGetValue(p, out cached))
        {
            item.Thumb = cached;
            return cached;
        }
        Bitmap bmp = ThemeThumbHelper.DecodeThumbScaled(p, 420);
        thumbCache[p] = bmp;
        item.Thumb = bmp;
        return bmp;
    }

    static string UiOr(string key, string fallback)
    {
        string v = I18n.Ui(key);
        return (string.IsNullOrEmpty(v) || v == key) ? fallback : v;
    }

    static string TransitionDisplayName(string style)
    {
        string s = (style ?? "grow").Trim().ToLowerInvariant();
        if (s == "wipe") return UiOr("transitionWipe", "Wipe");
        if (s == "wave") return UiOr("transitionWave", "Wave");
        if (s == "outer") return UiOr("transitionOuter", "Outer");
        if (s == "center") return UiOr("transitionCenter", "Center");
        if (s == "fade") return UiOr("transitionFade", "Fade");
        if (s == "random") return UiOr("transitionRandom", "Random");
        if (s == "none") return UiOr("transitionNone", "Off");
        return UiOr("transitionGrow", "Grow");
    }

    void CycleTransition(int delta)
    {
        string[] list = Settings.ValidTransitions;
        string cur = host.GetTransitionStyle();
        int idx = Array.IndexOf(list, cur);
        if (idx < 0) idx = 0;
        int next = ((idx + delta) % list.Length + list.Length) % list.Length;
        host.SetTransitionStyleFromUi(list[next]);
        transitionFlashUntilUtc = DateTime.UtcNow.AddMilliseconds(900);
        RenderAndPresent();
        StartAnimLoop();
    }

    void CycleTransitionSpeed(int delta)
    {
        double[] durs = Settings.ValidTransitionDurations;
        double cur = host.GetTransitionDuration();
        int idx = 0;
        double best = double.MaxValue;
        for (int i = 0; i < durs.Length; i++)
        {
            double diff = Math.Abs(durs[i] - cur);
            if (diff < best) { best = diff; idx = i; }
        }
        int next = ((idx + delta) % durs.Length + durs.Length) % durs.Length;
        host.SetTransitionDurationFromUi(durs[next]);
        transitionFlashUntilUtc = DateTime.UtcNow.AddMilliseconds(900);
        RenderAndPresent();
        StartAnimLoop();
    }

    List<string[]> BuildCategoryTabs()
    {
        bool hasCustom = false;
        for (int i = 0; i < allItems.Count; i++)
        {
            if (allItems[i].IsCustom || string.Equals(allItems[i].Category, "custom", StringComparison.OrdinalIgnoreCase))
            {
                hasCustom = true;
                break;
            }
        }
        var tabs = new List<string[]>();
        tabs.Add(new string[] { "all", UiOr("catAll", "All") });
        tabs.Add(new string[] { "widgets", UiOr("catWidgets", "Widgets") });
        tabs.Add(new string[] { "design3d", UiOr("catDesign3d", "3D") });
        tabs.Add(new string[] { "nature", UiOr("catNature", "Nature") });
        tabs.Add(new string[] { "art", UiOr("catArt", "Art") });
        if (hasCustom) tabs.Add(new string[] { "custom", UiOr("catCustom", "Custom") });
        return tabs;
    }

    void CycleCategory(int delta)
    {
        var tabs = BuildCategoryTabs();
        int cur = 0;
        for (int i = 0; i < tabs.Count; i++)
            if (string.Equals(tabs[i][0], activeCategory, StringComparison.OrdinalIgnoreCase)) { cur = i; break; }
        int next = ((cur + delta) % tabs.Count + tabs.Count) % tabs.Count;
        activeCategory = tabs[next][0];
        ApplyFilter(null);
        RenderAndPresent();
        StartAnimLoop();
    }

    void ApplySelected(bool closeAfter)
    {
        if (selectedIndex < 0 || selectedIndex >= filteredItems.Count) return;
        var item = filteredItems[selectedIndex];
        host.SwitchThemeFromSwitcher(item.Id, lastStepDir);
        if (closeAfter)
            BeginClose();
        else
            RenderAndPresent();
    }

    static GraphicsPath RoundedRectPath(RectangleF r, float radius)
    {
        float d = Math.Min(radius * 2f, Math.Min(r.Width, r.Height));
        var gp = new GraphicsPath();
        if (d <= 1f) { gp.AddRectangle(r); return gp; }
        gp.AddArc(r.X, r.Y, d, d, 180, 90);
        gp.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        gp.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        gp.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        gp.CloseFigure();
        return gp;
    }

    void RenderAndPresent()
    {
        if (surfaceBmp == null || IsDisposed) return;

        hitRegions.Clear();
        float s = dpiScale;
        float e = Math.Max(0f, Math.Min(1f, openAnim));
        float eased = 1f - (float)Math.Pow(1f - e, 3.0);
        float yLift = (1f - eased) * 18f * s;

        using (Graphics g = Graphics.FromImage(surfaceBmp))
        {
            g.Clear(Color.Transparent);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;

            RectangleF dr = new RectangleF(dockRect.X, dockRect.Y + yLift, dockRect.Width, dockRect.Height);
            float dockRad = 26f * s;

            SwitcherThemeItem centerItem = (selectedIndex >= 0 && selectedIndex < filteredItems.Count)
                ? filteredItems[selectedIndex]
                : null;
            Color accent = centerItem != null ? centerItem.AccentColor : Color.FromArgb(56, 189, 248);

            // Soft multi-pass drop shadow
            for (int pass = 4; pass >= 1; pass--)
            {
                float pad = pass * 4.5f * s;
                RectangleF sr = new RectangleF(dr.X - pad * 0.5f, dr.Y + pad * 0.45f, dr.Width + pad, dr.Height + pad);
                using (var sp = RoundedRectPath(sr, dockRad + pad * 0.35f))
                using (var sb = new SolidBrush(Color.FromArgb(20 + (5 - pass) * 9, 0, 0, 0)))
                    g.FillPath(sb, sp);
            }

            // Glass dock body
            using (var dockPath = RoundedRectPath(dr, dockRad))
            {
                using (var bgBrush = new LinearGradientBrush(
                    new PointF(dr.X, dr.Y),
                    new PointF(dr.X, dr.Bottom),
                    Color.FromArgb(236, 19, 23, 32),
                    Color.FromArgb(242, 12, 15, 22)))
                {
                    g.FillPath(bgBrush, dockPath);
                }

                // Subtle radial accent wash tied to centered theme
                g.SetClip(dockPath);
                using (var glowPath = new GraphicsPath())
                {
                    float gw = dr.Width * 0.65f;
                    float gh = dr.Height * 0.85f;
                    glowPath.AddEllipse(dr.X + (dr.Width - gw) * 0.5f, dr.Y - gh * 0.2f, gw, gh);
                    using (var pgb = new PathGradientBrush(glowPath))
                    {
                        pgb.CenterColor = Color.FromArgb(46, accent);
                        pgb.SurroundColors = new Color[] { Color.FromArgb(0, accent) };
                        g.FillPath(pgb, glowPath);
                    }
                }
                g.ResetClip();

                // Crisp rim highlight
                using (var borderPen = new Pen(Color.FromArgb(54, 255, 255, 255), 1.15f * s))
                    g.DrawPath(borderPen, dockPath);
                using (var accentPen = new Pen(Color.FromArgb(72, accent), 1f * s))
                {
                    RectangleF inner = new RectangleF(dr.X + 1.5f * s, dr.Y + 1.5f * s, dr.Width - 3f * s, dr.Height - 3f * s);
                    using (var ip = RoundedRectPath(inner, dockRad - 1.5f * s))
                        g.DrawPath(accentPen, ip);
                }
            }

            // ---- Top Header Row ----
            float topY = dr.Y + 16f * s;
            float leftX = dr.X + 22f * s;
            float rightX = dr.Right - 22f * s;

            // Left: Brand / Live Search Pill
            bool hasSearch = !string.IsNullOrEmpty(searchQuery);
            string leftText = hasSearch
                ? (searchQuery + "  (" + filteredItems.Count + ")")
                : UiOr("switcherTitle", "Theme Switcher");
            SizeF leftSz = g.MeasureString(leftText, hasSearch ? fPill : fCardTitle);
            float pillH = 26f * s;
            if (hasSearch)
            {
                RectangleF sPill = new RectangleF(leftX, topY, Math.Min(230f * s, leftSz.Width + 28f * s), pillH);
                using (var sp = RoundedRectPath(sPill, pillH * 0.5f))
                using (var sb = new SolidBrush(Color.FromArgb(70, accent)))
                using (var sPen = new Pen(Color.FromArgb(170, accent), 1f * s))
                {
                    g.FillPath(sb, sp);
                    g.DrawPath(sPen, sp);
                }
                using (var br = new SolidBrush(Color.White))
                    g.DrawString(leftText, fPill, br, new RectangleF(sPill.X + 12f * s, sPill.Y, sPill.Width - 22f * s, pillH),
                        new StringFormat { LineAlignment = StringAlignment.Center, Trimming = StringTrimming.EllipsisCharacter });
                hitRegions.Add(new HitRegion { Rect = sPill, Kind = "clearSearch", Index = 0 });
            }
            else
            {
                using (var dotBr = new SolidBrush(accent))
                    g.FillEllipse(dotBr, leftX, topY + 8f * s, 9f * s, 9f * s);
                using (var br = new SolidBrush(Color.FromArgb(240, 244, 250)))
                    g.DrawString(leftText, fCardTitle, br, leftX + 16f * s, topY + 3f * s);
            }

            // Right: swww Transition Style + Speed Pills
            string trLabel = "✦ " + TransitionDisplayName(host.GetTransitionStyle());
            SizeF trSz = g.MeasureString(trLabel, fPill);
            float trW = trSz.Width + 22f * s;
            RectangleF trRect = new RectangleF(rightX - trW, topY, trW, pillH);
            bool trFlash = DateTime.UtcNow < transitionFlashUntilUtc;
            bool trHover = hoveredKind == "trans";
            using (var tp = RoundedRectPath(trRect, pillH * 0.5f))
            using (var tb = new SolidBrush(trFlash ? Color.FromArgb(115, accent) : (trHover ? Color.FromArgb(62, 255, 255, 255) : Color.FromArgb(30, 255, 255, 255))))
            using (var tPen = new Pen(trFlash ? accent : Color.FromArgb(75, 255, 255, 255), 1f * s))
            {
                g.FillPath(tb, tp);
                g.DrawPath(tPen, tp);
            }
            using (var tbTxt = new SolidBrush(Color.FromArgb(236, 242, 250)))
                g.DrawString(trLabel, fPill, tbTxt, trRect, new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center });
            hitRegions.Add(new HitRegion { Rect = trRect, Kind = "trans", Index = 0 });

            string spdLabel = "⏱ " + host.GetTransitionDuration().ToString("0.##", CultureInfo.InvariantCulture) + "s";
            SizeF spdSz = g.MeasureString(spdLabel, fPill);
            float spdW = spdSz.Width + 18f * s;
            RectangleF spdRect = new RectangleF(trRect.Left - 6f * s - spdW, topY, spdW, pillH);
            bool spdHover = hoveredKind == "transSpeed";
            using (var sp = RoundedRectPath(spdRect, pillH * 0.5f))
            using (var sb = new SolidBrush(trFlash ? Color.FromArgb(90, accent) : (spdHover ? Color.FromArgb(62, 255, 255, 255) : Color.FromArgb(26, 255, 255, 255))))
            using (var sPen = new Pen(trFlash ? accent : Color.FromArgb(65, 255, 255, 255), 1f * s))
            {
                g.FillPath(sb, sp);
                g.DrawPath(sPen, sp);
            }
            using (var sbTxt = new SolidBrush(Color.FromArgb(230, 238, 248)))
                g.DrawString(spdLabel, fPill, sbTxt, spdRect, new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center });
            hitRegions.Add(new HitRegion { Rect = spdRect, Kind = "transSpeed", Index = 0 });

            // Center: Category Pills (only in interactive mode or when dock is wide enough)
            var tabs = BuildCategoryTabs();
            float tabsTotalW = 0f;
            float[] tabWidths = new float[tabs.Count];
            for (int i = 0; i < tabs.Count; i++)
            {
                float w = g.MeasureString(tabs[i][1], fPill).Width + 18f * s;
                tabWidths[i] = w;
                tabsTotalW += w + (i > 0 ? 5f * s : 0f);
            }
            float availCatLeft = leftX + Math.Max(155f * s, leftSz.Width + 28f * s);
            float availCatRight = spdRect.Left - 12f * s;
            if (availCatRight - availCatLeft >= tabsTotalW)
            {
                float cx = availCatLeft + ((availCatRight - availCatLeft) - tabsTotalW) * 0.5f;
                for (int i = 0; i < tabs.Count; i++)
                {
                    string catId = tabs[i][0];
                    bool isSel = string.Equals(catId, activeCategory, StringComparison.OrdinalIgnoreCase);
                    bool isHov = hoveredKind == "cat" && hoveredTag == catId;
                    RectangleF cr = new RectangleF(cx, topY + 1f * s, tabWidths[i], pillH - 2f * s);
                    using (var cp = RoundedRectPath(cr, cr.Height * 0.5f))
                    using (var cb = new SolidBrush(isSel ? Color.FromArgb(75, accent) : (isHov ? Color.FromArgb(42, 255, 255, 255) : Color.FromArgb(18, 255, 255, 255))))
                    {
                        g.FillPath(cb, cp);
                        if (isSel)
                        {
                            using (var cPen = new Pen(Color.FromArgb(175, accent), 1f * s))
                                g.DrawPath(cPen, cp);
                        }
                    }
                    using (var cTxt = new SolidBrush(isSel ? Color.White : Color.FromArgb(190, 200, 214)))
                        g.DrawString(tabs[i][1], fPill, cTxt, cr, new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center });
                    hitRegions.Add(new HitRegion { Rect = cr, Kind = "cat", Index = i, Tag = catId });
                    cx += tabWidths[i] + 5f * s;
                }
            }

            // ---- Coverflow Carousel ----
            float carouselTop = dr.Y + 56f * s;
            float baseCardW = Math.Min(316f * s, dr.Width * 0.34f);
            float baseCardH = baseCardW * 0.60f;
            float centerX = dr.X + dr.Width * 0.5f;
            float centerY = carouselTop + baseCardH * 0.5f + 6f * s;

            int count = filteredItems.Count;
            if (count == 0)
            {
                RectangleF emptyR = new RectangleF(dr.X + 40f * s, carouselTop, dr.Width - 80f * s, baseCardH);
                using (var br = new SolidBrush(Color.FromArgb(180, 192, 210)))
                    g.DrawString(UiOr("switcherNoMatch", "No themes match your filter"), fTitle, br, emptyR,
                        new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center });
            }
            else
            {
                // Eagerly decode only visible neighbors [-3..+3]
                for (int off = -3; off <= 3; off++)
                {
                    int idx = ((selectedIndex + off) % count + count) % count;
                    GetItemThumb(filteredItems[idx]);
                }

                // Collect visible card slots with signed circular offset from visualPos
                var drawSlots = new List<KeyValuePair<int, float>>();
                if (count < 4)
                {
                    for (int i = 0; i < count; i++)
                        drawSlots.Add(new KeyValuePair<int, float>(i, i - visualPos));
                }
                else
                {
                    var used = new HashSet<int>();
                    int baseIdx = (int)Math.Round(visualPos);
                    for (int off = -2; off <= 2; off++)
                    {
                        int idx = ((baseIdx + off) % count + count) % count;
                        if (used.Contains(idx)) continue;
                        used.Add(idx);
                        float d = ShortestWrappedDelta(visualPos, idx, count);
                        if (Math.Abs(d) <= 2.45f)
                            drawSlots.Add(new KeyValuePair<int, float>(idx, d));
                    }
                }
                // Painter's order: farthest cards first, center hero last
                drawSlots.Sort(delegate(KeyValuePair<int, float> a, KeyValuePair<int, float> b)
                {
                    return Math.Abs(b.Value).CompareTo(Math.Abs(a.Value));
                });

                using (var clipPath = RoundedRectPath(new RectangleF(dr.X + 12f * s, carouselTop - 8f * s, dr.Width - 24f * s, baseCardH + 34f * s), 16f * s))
                {
                    g.SetClip(clipPath);
                    for (int si = 0; si < drawSlots.Count; si++)
                    {
                        int idx = drawSlots[si].Key;
                        float d = drawSlots[si].Value;
                        float absD = Math.Abs(d);
                        float scale = absD < 1f
                            ? (1f - 0.25f * absD)
                            : Math.Max(0.50f, 0.75f - 0.21f * (absD - 1f));
                        float cw = baseCardW * scale;
                        float ch = baseCardH * scale;

                        float offsetX;
                        if (absD <= 1f)
                            offsetX = d * (baseCardW * 0.80f);
                        else
                            offsetX = Math.Sign(d) * (baseCardW * 0.80f + (absD - 1f) * (baseCardW * 0.56f));

                        float cx = centerX + offsetX;
                        float cy = centerY + Math.Min(12f * s, absD * 7f * s);
                        RectangleF cr = new RectangleF(cx - cw * 0.5f, cy - ch * 0.5f, cw, ch);
                        float cardRad = 15f * s * scale;
                        float dimAlpha = Math.Max(0.32f, 1f - absD * 0.30f);

                        DrawThemeCard(g, filteredItems[idx], cr, cardRad, s, scale, absD < 0.35f, dimAlpha, hoveredKind == "card" && hoveredIndex == idx);
                        hitRegions.Add(new HitRegion { Rect = cr, Kind = "card", Index = idx });
                    }
                    g.ResetClip();
                }

                // Left & Right Navigation Chevrons
                if (count > 1)
                {
                    float chevSize = 36f * s;
                    RectangleF prevR = new RectangleF(dr.X + 16f * s, centerY - chevSize * 0.5f, chevSize, chevSize);
                    RectangleF nextR = new RectangleF(dr.Right - 16f * s - chevSize, centerY - chevSize * 0.5f, chevSize, chevSize);
                    DrawChevron(g, prevR, "‹", hoveredKind == "prev", accent, s);
                    DrawChevron(g, nextR, "›", hoveredKind == "next", accent, s);
                    hitRegions.Add(new HitRegion { Rect = prevR, Kind = "prev", Index = -1 });
                    hitRegions.Add(new HitRegion { Rect = nextR, Kind = "next", Index = 1 });
                }

                // Selected Theme Name + Index + Description
                if (centerItem != null)
                {
                    float metaY = carouselTop + baseCardH + 22f * s;
                    string countStr = (selectedIndex + 1) + " / " + count;
                    string titleLine = centerItem.Name ?? centerItem.Id;
                    using (var titleBr = new SolidBrush(Color.White))
                    using (var sf = new StringFormat { Alignment = StringAlignment.Center, Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap })
                    {
                        RectangleF tr = new RectangleF(dr.X + 36f * s, metaY, dr.Width - 72f * s, 26f * s);
                        g.DrawString(titleLine + "   ·   " + countStr, fTitle, titleBr, tr, sf);
                    }
                    if (!string.IsNullOrEmpty(centerItem.Desc))
                    {
                        using (var descBr = new SolidBrush(Color.FromArgb(174, 186, 204)))
                        using (var sf = new StringFormat { Alignment = StringAlignment.Center, Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap })
                        {
                            RectangleF dsr = new RectangleF(dr.X + 48f * s, metaY + 26f * s, dr.Width - 96f * s, 20f * s);
                            g.DrawString(centerItem.Desc, fSub, descBr, dsr, sf);
                        }
                    }
                }
            }

            // ---- Bottom Progress Rail & Keyboard Legend ----
            float footY = dr.Bottom - 40f * s;
            float railW = Math.Min(260f * s, dr.Width * 0.36f);
            RectangleF railBg = new RectangleF(dr.X + (dr.Width - railW) * 0.5f, footY, railW, 3.5f * s);
            using (var rbp = RoundedRectPath(railBg, 2f * s))
            using (var rbb = new SolidBrush(Color.FromArgb(42, 255, 255, 255)))
                g.FillPath(rbb, rbp);
            if (count > 0)
            {
                float segW = Math.Max(16f * s, railW / Math.Max(1, count));
                float tPos = count > 1 ? (visualPos / Math.Max(1, count - 1)) : 0f;
                tPos = Math.Max(0f, Math.Min(1f, tPos));
                float fillX = railBg.X + tPos * (railW - segW);
                RectangleF railFg = new RectangleF(fillX, railBg.Y, segW, railBg.Height);
                using (var rfp = RoundedRectPath(railFg, 2f * s))
                using (var rfb = new SolidBrush(accent))
                    g.FillPath(rfb, rfp);
            }

            string legend = interactiveMode
                ? (UiOr("switcherHintArrows", "← → Switch") + "   ·   "
                   + UiOr("switcherHintEffect", "↑ ↓ Effect") + "   ·   "
                   + UiOr("switcherHintPreview", "Space Preview") + "   ·   "
                   + UiOr("switcherHintApply", "Enter Apply") + "   ·   "
                   + UiOr("switcherHintClose", "Esc Close") + "   ·   "
                   + UiOr("switcherSearchHint", "Type to search"))
                : ("Ctrl+Alt+←/→   ·   Ctrl+Alt+T " + UiOr("switcherTitle", "Theme Switcher"));
            using (var legBr = new SolidBrush(Color.FromArgb(148, 160, 178)))
            using (var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center, Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap })
                g.DrawString(legend, fSmall, legBr, new RectangleF(dr.X + 20f * s, footY + 9f * s, dr.Width - 40f * s, 22f * s), sf);
        }

        PresentBitmap(surfaceBmp, (byte)Math.Round(255f * eased));
    }

    void DrawChevron(Graphics g, RectangleF r, string glyph, bool hovered, Color accent, float s)
    {
        using (var p = RoundedRectPath(r, r.Height * 0.5f))
        using (var bg = new SolidBrush(hovered ? Color.FromArgb(150, accent) : Color.FromArgb(140, 20, 24, 34)))
        using (var pen = new Pen(hovered ? Color.White : Color.FromArgb(72, 255, 255, 255), 1f * s))
        {
            g.FillPath(bg, p);
            g.DrawPath(pen, p);
        }
        using (var tb = new SolidBrush(Color.White))
            g.DrawString(glyph, fChevron, tb, new RectangleF(r.X, r.Y - 2f * s, r.Width, r.Height),
                new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center });
    }

    void DrawThemeCard(Graphics g, SwitcherThemeItem item, RectangleF cr, float rad, float s, float scale, bool isCenter, float alphaFactor, bool hovered)
    {
        int shadowAlpha = isCenter ? 130 : 75;
        RectangleF sr = new RectangleF(cr.X + 2f * s, cr.Y + 6f * s * scale, cr.Width, cr.Height + 2f * s);
        using (var sp = RoundedRectPath(sr, rad))
        using (var sb = new SolidBrush(Color.FromArgb(shadowAlpha, 0, 0, 0)))
            g.FillPath(sb, sp);

        if (isCenter)
        {
            RectangleF halo = new RectangleF(cr.X - 4f * s, cr.Y - 4f * s, cr.Width + 8f * s, cr.Height + 8f * s);
            using (var hp = RoundedRectPath(halo, rad + 3f * s))
            using (var hPen = new Pen(Color.FromArgb(92, item.AccentColor), 4f * s))
                g.DrawPath(hPen, hp);
        }

        using (var cardPath = RoundedRectPath(cr, rad))
        {
            g.SetClip(cardPath);
            Color c0 = item.Gradient != null && item.Gradient.Length > 0 ? item.Gradient[0] : Color.FromArgb(24, 48, 86);
            Color c1 = item.Gradient != null && item.Gradient.Length > 1 ? item.Gradient[item.Gradient.Length - 1] : Color.FromArgb(56, 189, 248);
            using (var grad = new LinearGradientBrush(cr, c0, c1, 35f))
                g.FillRectangle(grad, cr);

            if (item.Thumb != null)
            {
                // Center-crop 16:10 fill
                float imgAsp = (float)item.Thumb.Width / Math.Max(1, item.Thumb.Height);
                float boxAsp = cr.Width / Math.Max(1f, cr.Height);
                RectangleF src;
                if (imgAsp > boxAsp)
                {
                    float sw = item.Thumb.Height * boxAsp;
                    src = new RectangleF((item.Thumb.Width - sw) * 0.5f, 0f, sw, item.Thumb.Height);
                }
                else
                {
                    float sh = item.Thumb.Width / boxAsp;
                    src = new RectangleF(0f, (item.Thumb.Height - sh) * 0.5f, item.Thumb.Width, sh);
                }
                g.DrawImage(item.Thumb, cr, src, GraphicsUnit.Pixel);
            }

            // Soft top glass sheen + bottom readability gradient
            using (var sheen = new LinearGradientBrush(
                new PointF(cr.X, cr.Y),
                new PointF(cr.X, cr.Y + cr.Height * 0.45f),
                Color.FromArgb(34, 255, 255, 255),
                Color.FromArgb(0, 255, 255, 255)))
                g.FillRectangle(sheen, cr.X, cr.Y, cr.Width, cr.Height * 0.45f);

            if (!isCenter)
            {
                int veil = (int)Math.Round((1f - alphaFactor) * 195f);
                if (hovered) veil = Math.Max(0, veil - 45);
                if (veil > 0)
                {
                    using (var vb = new SolidBrush(Color.FromArgb(Math.Min(190, veil), 10, 12, 18)))
                        g.FillRectangle(vb, cr);
                }
                using (var bot = new LinearGradientBrush(
                    new PointF(cr.X, cr.Bottom - cr.Height * 0.46f),
                    new PointF(cr.X, cr.Bottom),
                    Color.FromArgb(0, 10, 12, 18),
                    Color.FromArgb(195, 10, 12, 18)))
                    g.FillRectangle(bot, cr.X, cr.Bottom - cr.Height * 0.46f, cr.Width, cr.Height * 0.46f);

                using (var nb = new SolidBrush(Color.FromArgb(225, 238, 244, 252)))
                using (var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Far, Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap })
                    g.DrawString(item.Name ?? item.Id, fPill, nb, new RectangleF(cr.X + 8f * s, cr.Y, cr.Width - 16f * s, cr.Height - 8f * s), sf);
            }
            else
            {
                // Badges on center hero card
                float bx = cr.X + 10f * s;
                float by = cr.Y + 10f * s;
                string engLabel = item.IsNativeGl ? "Rust GL" : (item.IsNativeVideo ? "Video" : "Web");
                bx += DrawBadgePill(g, bx, by, engLabel, Color.FromArgb(185, 16, 20, 28), Color.FromArgb(150, item.AccentColor), Color.White, s) + 6f * s;
                if (item.IsAdaptive)
                    DrawBadgePill(g, bx, by, UiOr("adaptive", "Adaptive"), Color.FromArgb(175, 16, 20, 28), Color.FromArgb(85, 255, 255, 255), Color.FromArgb(225, 238, 250), s);

                if (string.Equals(item.Id, Settings.Theme, StringComparison.OrdinalIgnoreCase))
                {
                    string act = UiOr("switcherActive", "ACTIVE");
                    float aw = g.MeasureString(act, fBadge).Width + 14f * s;
                    DrawBadgePill(g, cr.Right - 10f * s - aw, by, act, Color.FromArgb(220, item.AccentColor), Color.White, Color.FromArgb(12, 16, 24), s);
                }
            }
            g.ResetClip();

            // Card border
            Color bCol = isCenter
                ? item.AccentColor
                : (hovered ? Color.FromArgb(165, 255, 255, 255) : Color.FromArgb(62, 255, 255, 255));
            using (var cPen = new Pen(bCol, (isCenter ? 2.2f : 1.0f) * s))
                g.DrawPath(cPen, cardPath);
        }
    }

    float DrawBadgePill(Graphics g, float x, float y, string text, Color bg, Color border, Color fg, float s)
    {
        SizeF sz = g.MeasureString(text, fBadge);
        float w = sz.Width + 14f * s;
        float h = 20f * s;
        RectangleF r = new RectangleF(x, y, w, h);
        using (var p = RoundedRectPath(r, h * 0.5f))
        using (var b = new SolidBrush(bg))
        using (var pen = new Pen(border, 1f * s))
        {
            g.FillPath(b, p);
            g.DrawPath(pen, p);
        }
        using (var tb = new SolidBrush(fg))
            g.DrawString(text, fBadge, tb, r, new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center });
        return w;
    }

    void PresentBitmap(Bitmap bmp, byte masterAlpha)
    {
        if (bmp == null || !IsHandleCreated || IsDisposed) return;
        IntPtr screenDc = GetDC(IntPtr.Zero);
        IntPtr memDc = CreateCompatibleDC(screenDc);
        IntPtr hBitmap = IntPtr.Zero;
        IntPtr oldBitmap = IntPtr.Zero;
        try
        {
            hBitmap = bmp.GetHbitmap(Color.FromArgb(0));
            oldBitmap = SelectObject(memDc, hBitmap);
            var size = new SIZE { Width = bmp.Width, Height = bmp.Height };
            var srcPt = new POINT { X = 0, Y = 0 };
            var dstPt = new POINT { X = Left, Y = Top };
            var blend = new BLENDFUNCTION
            {
                BlendOp = AC_SRC_OVER,
                BlendFlags = 0,
                SourceConstantAlpha = masterAlpha,
                AlphaFormat = AC_SRC_ALPHA
            };
            UpdateLayeredWindow(Handle, screenDc, ref dstPt, ref size, memDc, ref srcPt, 0, ref blend, ULW_ALPHA);
        }
        finally
        {
            if (oldBitmap != IntPtr.Zero) SelectObject(memDc, oldBitmap);
            if (hBitmap != IntPtr.Zero) DeleteObject(hBitmap);
            DeleteDC(memDc);
            ReleaseDC(IntPtr.Zero, screenDc);
        }
    }

    HitRegion HitTestAt(Point pt)
    {
        // Reverse order so top-most / center card wins over occluded side cards
        for (int i = hitRegions.Count - 1; i >= 0; i--)
        {
            if (hitRegions[i].Rect.Contains(pt.X, pt.Y))
                return hitRegions[i];
        }
        return null;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        var hr = HitTestAt(e.Location);
        string nk = hr != null ? hr.Kind : "";
        int ni = hr != null ? hr.Index : -1;
        string nt = hr != null ? (hr.Tag ?? "") : "";
        if (nk != hoveredKind || ni != hoveredIndex || nt != hoveredTag)
        {
            hoveredKind = nk;
            hoveredIndex = ni;
            hoveredTag = nt;
            Cursor = hr != null ? Cursors.Hand : Cursors.Default;
            if (!animTimer.Enabled) RenderAndPresent();
        }
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (!interactiveMode)
        {
            interactiveMode = true;
            holdCtrlAltMode = false;
            osdTimer.Stop();
            holdPollTimer.Stop();
            openedUtc = DateTime.UtcNow;
            ShowAndFocus();
        }
        if (e.Button != MouseButtons.Left) return;

        var hr = HitTestAt(e.Location);
        if (hr == null)
        {
            if (!dockRect.Contains(e.Location)) BeginClose();
            return;
        }
        if (hr.Kind == "prev")
        {
            StepSelection(-1);
        }
        else if (hr.Kind == "next")
        {
            StepSelection(1);
        }
        else if (hr.Kind == "trans")
        {
            CycleTransition(1);
        }
        else if (hr.Kind == "transSpeed")
        {
            CycleTransitionSpeed(1);
        }
        else if (hr.Kind == "clearSearch")
        {
            searchQuery = "";
            ApplyFilter(null);
            RenderAndPresent();
        }
        else if (hr.Kind == "cat")
        {
            activeCategory = hr.Tag ?? "all";
            ApplyFilter(null);
            RenderAndPresent();
        }
        else if (hr.Kind == "card")
        {
            if (hr.Index == selectedIndex)
            {
                ApplySelected(true);
            }
            else
            {
                int n = filteredItems.Count;
                float d = (n >= 4) ? ShortestWrappedDelta(selectedIndex, hr.Index, n) : (hr.Index - selectedIndex);
                lastStepDir = d >= 0 ? 1 : -1;
                selectedIndex = hr.Index;
                StartAnimLoop();
            }
        }
    }

    protected override void OnMouseDoubleClick(MouseEventArgs e)
    {
        base.OnMouseDoubleClick(e);
        var hr = HitTestAt(e.Location);
        if (hr != null && hr.Kind == "card")
        {
            selectedIndex = hr.Index;
            ApplySelected(true);
        }
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        base.OnMouseWheel(e);
        if (e.Delta > 0) StepSelection(-1);
        else if (e.Delta < 0) StepSelection(1);
    }

    protected override bool IsInputKey(Keys keyData)
    {
        Keys k = keyData & Keys.KeyCode;
        if (k == Keys.Left || k == Keys.Right || k == Keys.Up || k == Keys.Down || k == Keys.Tab)
            return true;
        return base.IsInputKey(keyData);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (!interactiveMode) return;

        if (e.KeyCode == Keys.Left || e.KeyCode == Keys.PageUp)
        {
            StepSelection(-1);
            e.Handled = true;
        }
        else if (e.KeyCode == Keys.Right || e.KeyCode == Keys.PageDown)
        {
            StepSelection(1);
            e.Handled = true;
        }
        else if (e.KeyCode == Keys.Home)
        {
            if (filteredItems.Count > 0) { selectedIndex = 0; StartAnimLoop(); }
            e.Handled = true;
        }
        else if (e.KeyCode == Keys.End)
        {
            if (filteredItems.Count > 0) { selectedIndex = filteredItems.Count - 1; StartAnimLoop(); }
            e.Handled = true;
        }
        else if (e.KeyCode == Keys.Up)
        {
            CycleTransition(-1);
            e.Handled = true;
        }
        else if (e.KeyCode == Keys.Down)
        {
            CycleTransition(1);
            e.Handled = true;
        }
        else if (e.KeyCode == Keys.Tab)
        {
            CycleCategory(e.Shift ? -1 : 1);
            e.Handled = true;
        }
        else if (e.KeyCode == Keys.Enter)
        {
            ApplySelected(true);
            e.Handled = true;
        }
        else if (e.KeyCode == Keys.Space)
        {
            ApplySelected(false);
            e.Handled = true;
        }
        else if (e.KeyCode == Keys.Back)
        {
            if (searchQuery.Length > 0)
            {
                searchQuery = searchQuery.Substring(0, searchQuery.Length - 1);
                ApplyFilter(null);
                RenderAndPresent();
            }
            e.Handled = true;
        }
        else if (e.KeyCode == Keys.Escape)
        {
            if (!string.IsNullOrEmpty(searchQuery))
            {
                searchQuery = "";
                ApplyFilter(null);
                RenderAndPresent();
            }
            else
            {
                BeginClose();
            }
            e.Handled = true;
        }
    }

    protected override void OnKeyPress(KeyPressEventArgs e)
    {
        base.OnKeyPress(e);
        if (!interactiveMode) return;
        if (char.IsControl(e.KeyChar) || e.KeyChar == ' ') return;
        if (searchQuery.Length < 28)
        {
            searchQuery += e.KeyChar;
            ApplyFilter(null);
            RenderAndPresent();
            e.Handled = true;
        }
    }

    protected override void OnDeactivate(EventArgs e)
    {
        base.OnDeactivate(e);
        if (interactiveMode && Visible && !closingAnim && (DateTime.UtcNow - openedUtc).TotalMilliseconds > 220)
            BeginClose();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            animTimer.Stop();
            animTimer.Dispose();
            osdTimer.Stop();
            osdTimer.Dispose();
            holdPollTimer.Stop();
            holdPollTimer.Dispose();
            if (surfaceBmp != null) { surfaceBmp.Dispose(); surfaceBmp = null; }
            foreach (var kv in thumbCache)
                if (kv.Value != null) kv.Value.Dispose();
            thumbCache.Clear();
            DisposeFonts();
        }
        base.Dispose(disposing);
    }
}
