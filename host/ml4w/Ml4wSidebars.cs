// ML4W Left Wallpaper Selector Sidebar & Right Control Center Sidebar for DiyarDesk.
// Strictly C# 5 compatible (.NET Framework 4.x csc.exe).

#if HAS_WPF_VIDEO
using System;
using System.Collections.Generic;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;

interface IMl4wHostActions
{
    void SwitchWallpaper(string themeId);
    void ApplyLocalWallpaperFile(string filePath);
    List<SwitcherThemeItem> GetWallpaperItems();
    string GetActiveThemeId();
    string GetPageDir();
    string GetTransitionStyle();
    void SetTransitionStyle(string style);
    string GetDisplayMode();
    void SetDisplayMode(string mode);
    void CycleRandomWallpaper();
    void ReloadWallpaper();
    string GetWallpaperFolder();
    void SetWallpaperFolder(string path);

    Ml4wPalette GetPalette();
    double GetOpacity();
    void SetOpacity(double v);
    bool GetBlur();
    void SetBlur(bool v);
    bool GetTransparentBorder();
    void SetTransparentBorder(bool v);
    bool GetUpdateThemeFromWallpaper();
    void SetUpdateThemeFromWallpaper(bool v);
    bool GetBlueLightFilter();
    void SetBlueLightFilter(bool v);
    void CycleColorScheme();
    void ToggleLightDark();
    void SetColorScheme(string id);

    bool GetShowTopBar();
    void SetShowTopBar(bool v);
    bool GetBarAutohide();
    void SetBarAutohide(bool v);
    bool GetShowDock();
    void SetShowDock(bool v);
    bool GetDockAutohide();
    void SetDockAutohide(bool v);
    bool GetDockSmartHide();
    void SetDockSmartHide(bool v);
    bool GetHyprGaps();
    void SetHyprGaps(bool v);
    bool GetHyprAutoTile();
    void SetHyprAutoTile(bool v);
    int GetHyprOuterGap();
    void SetHyprOuterGap(int px);
    int GetHyprInnerGap();
    void SetHyprInnerGap(int px);
    void RetileHyprWindows();
    string GetWsTransition();
    void CycleWsTransition();
    bool GetBarCompact();
    void SetBarCompact(bool v);
    bool IsHideTaskbarEnabled();
    void ToggleHideTaskbar();
    bool IsWinKeyEnabled();
    void ToggleWinKey();
    bool IsAppBarEnabled();
    void ToggleAppBar();
    bool IsWallpaperPaused();
    void ToggleWallpaperPause();

    void TogglePanel(string panel);
    void CloseModals();
    void OpenSettings();
    void OpenThemeSwitcher();
    void MediaCommand(string act, double seekSec);
    void ShowToast(string title, string body, string icon);
    void HideShell();
    void RequestInputFocus(UIElement target);
    void TogglePinApp(string launchPath, string displayName);
}

sealed class Ml4wWallpaperSidebar : Border
{
    readonly IMl4wHostActions actions;
    Ml4wPalette pal;
    double opacity = 0.78;
    bool blur = true;
    bool transparentBorder;

    readonly Border searchBoxBorder;
    readonly TextBox searchBox;
    readonly TextBlock searchPlaceholder;
    readonly Border clearSearchBtn;
    readonly Border settingsGearBtn;
    readonly TextBlock lblFolderTitle, lblFolderPath, lblTransitionTitle, lblMonitorTitle, lblPosTitle, lblAutoTheme;
    readonly Border folderBar, folderPickBtn, folderResetBtn;
    readonly Ml4wDropdown ddTransition, ddMonitor, ddPosition;
    readonly Border autoThemeCheckBox;
    readonly ContentPresenter autoThemeCheckIcon;
    readonly UniformGrid thumbGrid;
    readonly ScrollViewer scrollViewer;

    readonly Dictionary<string, BitmapSource> thumbCache = new Dictionary<string, BitmapSource>(StringComparer.OrdinalIgnoreCase);
    readonly List<KeyValuePair<string, Border>> cardBorders = new List<KeyValuePair<string, Border>>();
    string currentQuery = "";
    string activeLocalFile = "";

    static readonly string[] ImageExtensions = { ".png", ".jpg", ".jpeg", ".webp", ".bmp" };

    public Ml4wWallpaperSidebar(IMl4wHostActions actions)
    {
        this.actions = actions;
        this.pal = actions.GetPalette();
        Width = 310;
        CornerRadius = new CornerRadius(14);
        BorderThickness = new Thickness(1);
        Padding = new Thickness(12);

        var rootGrid = new Grid();
        rootGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        rootGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        rootGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        rootGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        rootGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        rootGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        // Row 0: Search bar + Settings gear button
        var topRow = new Grid { Margin = new Thickness(0, 0, 0, 10) };
        topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        searchBoxBorder = new Border
        {
            Height = 32,
            CornerRadius = new CornerRadius(8),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(9, 0, 6, 0),
            Margin = new Thickness(0, 0, 8, 0)
        };
        var sGrid = new Grid();
        sGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        sGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        sGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var sIcon = new ContentPresenter
        {
            Content = Ml4wIcons.MakeIcon("search", Ml4wPalette.Brush(pal.TextMuted), 13),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 6, 0)
        };
        var textHost = new Grid { VerticalAlignment = VerticalAlignment.Center };
        searchPlaceholder = Ml4wUiHelpers.MakeText("Search Image", 11.5, Ml4wPalette.Brush(pal.TextMuted), FontWeights.Normal);
        searchPlaceholder.VerticalAlignment = VerticalAlignment.Center;
        searchPlaceholder.IsHitTestVisible = false;

        searchBox = new TextBox
        {
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            FontFamily = new FontFamily("Segoe UI"),
            FontSize = 11.5,
            VerticalAlignment = VerticalAlignment.Center,
            CaretBrush = Ml4wPalette.Brush(pal.Accent)
        };
        searchBox.PreviewMouseLeftButtonDown += delegate { actions.RequestInputFocus(searchBox); };
        searchBox.GotKeyboardFocus += delegate { actions.RequestInputFocus(searchBox); };
        searchBox.TextChanged += delegate
        {
            currentQuery = (searchBox.Text ?? "").Trim();
            searchPlaceholder.Visibility = string.IsNullOrEmpty(currentQuery) ? Visibility.Visible : Visibility.Collapsed;
            clearSearchBtn.Visibility = string.IsNullOrEmpty(currentQuery) ? Visibility.Collapsed : Visibility.Visible;
            RebuildCards();
        };
        textHost.Children.Add(searchPlaceholder);
        textHost.Children.Add(searchBox);

        clearSearchBtn = new Border
        {
            Width = 20,
            Height = 20,
            CornerRadius = new CornerRadius(10),
            Background = Brushes.Transparent,
            Cursor = Cursors.Hand,
            Visibility = Visibility.Collapsed,
            Child = Ml4wIcons.MakeIcon("close", Ml4wPalette.Brush(pal.TextMuted), 10)
        };
        clearSearchBtn.MouseLeftButtonDown += delegate(object s, MouseButtonEventArgs e)
        {
            e.Handled = true;
            searchBox.Text = "";
        };

        Grid.SetColumn(sIcon, 0);
        Grid.SetColumn(textHost, 1);
        Grid.SetColumn(clearSearchBtn, 2);
        sGrid.Children.Add(sIcon);
        sGrid.Children.Add(textHost);
        sGrid.Children.Add(clearSearchBtn);
        searchBoxBorder.Child = sGrid;

        settingsGearBtn = Ml4wUiHelpers.MakeIconTile("settings", 32, 15, 8, pal, delegate { actions.OpenSettings(); });
        settingsGearBtn.ToolTip = "Open DiyarDesk Settings";

        Grid.SetColumn(searchBoxBorder, 0);
        Grid.SetColumn(settingsGearBtn, 1);
        topRow.Children.Add(searchBoxBorder);
        topRow.Children.Add(settingsGearBtn);
        Grid.SetRow(topRow, 0);
        rootGrid.Children.Add(topRow);

        // Row 1: Wallpaper Folder
        var folderWrap = new StackPanel { Orientation = Orientation.Vertical, Margin = new Thickness(0, 0, 0, 10) };
        lblFolderTitle = Ml4wUiHelpers.MakeText("Wallpaper Folder", 11, Ml4wPalette.Brush(pal.TextMuted), FontWeights.SemiBold);
        lblFolderTitle.Margin = new Thickness(2, 0, 0, 4);

        var folderRow = new Grid();
        folderRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        folderRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        folderRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        folderBar = new Border
        {
            Height = 28,
            CornerRadius = new CornerRadius(7),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(9, 0, 9, 0),
            Margin = new Thickness(0, 0, 6, 0),
            Cursor = Cursors.Hand
        };
        lblFolderPath = Ml4wUiHelpers.MakeText("DiyarDesk Themes (Built-in)", 11, Ml4wPalette.Brush(pal.Text), FontWeights.Medium);
        lblFolderPath.VerticalAlignment = VerticalAlignment.Center;
        folderBar.Child = lblFolderPath;
        folderBar.MouseLeftButtonDown += delegate(object s, MouseButtonEventArgs e) { e.Handled = true; BrowseWallpaperFolder(); };

        folderPickBtn = Ml4wUiHelpers.MakeIconTile("folder", 28, 13, 7, pal, BrowseWallpaperFolder);
        folderPickBtn.Margin = new Thickness(0, 0, 4, 0);
        folderPickBtn.ToolTip = "Choose local wallpaper folder";

        folderResetBtn = Ml4wUiHelpers.MakeIconTile("refresh", 28, 13, 7, pal, delegate
        {
            activeLocalFile = "";
            actions.SetWallpaperFolder("");
            UpdateFolderDisplay();
            RebuildCards();
        });
        folderResetBtn.ToolTip = "Reset to DiyarDesk built-in themes";

        Grid.SetColumn(folderBar, 0);
        Grid.SetColumn(folderPickBtn, 1);
        Grid.SetColumn(folderResetBtn, 2);
        folderRow.Children.Add(folderBar);
        folderRow.Children.Add(folderPickBtn);
        folderRow.Children.Add(folderResetBtn);

        folderWrap.Children.Add(lblFolderTitle);
        folderWrap.Children.Add(folderRow);
        Grid.SetRow(folderWrap, 1);
        rootGrid.Children.Add(folderWrap);

        // Row 2: Transition Effect
        var transWrap = new StackPanel { Orientation = Orientation.Vertical, Margin = new Thickness(0, 0, 0, 10) };
        lblTransitionTitle = Ml4wUiHelpers.MakeText("Transition Effect", 11, Ml4wPalette.Brush(pal.TextMuted), FontWeights.SemiBold);
        lblTransitionTitle.Margin = new Thickness(2, 0, 0, 4);
        ddTransition = new Ml4wDropdown(pal);
        var transItems = new List<KeyValuePair<string, string>>
        {
            new KeyValuePair<string, string>("grow", "grow"),
            new KeyValuePair<string, string>("wipe", "wipe"),
            new KeyValuePair<string, string>("wave", "wave"),
            new KeyValuePair<string, string>("outer", "outer"),
            new KeyValuePair<string, string>("center", "center"),
            new KeyValuePair<string, string>("fade", "fade"),
            new KeyValuePair<string, string>("random", "random"),
            new KeyValuePair<string, string>("none", "none")
        };
        ddTransition.SetItems(transItems, actions.GetTransitionStyle());
        ddTransition.SelectionChanged += delegate(string key) { actions.SetTransitionStyle(key); };
        transWrap.Children.Add(lblTransitionTitle);
        transWrap.Children.Add(ddTransition);
        Grid.SetRow(transWrap, 2);
        rootGrid.Children.Add(transWrap);

        // Row 3: Output Monitor + Wallpaper Positioning
        var twoCol = new Grid { Margin = new Thickness(0, 0, 0, 10) };
        twoCol.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        twoCol.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(8) });
        twoCol.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var monCol = new StackPanel { Orientation = Orientation.Vertical };
        lblMonitorTitle = Ml4wUiHelpers.MakeText("Output Monitor", 10.5, Ml4wPalette.Brush(pal.TextMuted), FontWeights.SemiBold);
        lblMonitorTitle.Margin = new Thickness(2, 0, 0, 4);
        ddMonitor = new Ml4wDropdown(pal);
        ddMonitor.SetItems(new List<KeyValuePair<string, string>>
        {
            new KeyValuePair<string, string>("primary", "Primary"),
            new KeyValuePair<string, string>("independent", "All"),
            new KeyValuePair<string, string>("span", "Span"),
            new KeyValuePair<string, string>("duplicate", "Duplicate")
        }, actions.GetDisplayMode());
        ddMonitor.SelectionChanged += delegate(string key) { actions.SetDisplayMode(key); };
        monCol.Children.Add(lblMonitorTitle);
        monCol.Children.Add(ddMonitor);
        Grid.SetColumn(monCol, 0);

        var posCol = new StackPanel { Orientation = Orientation.Vertical };
        lblPosTitle = Ml4wUiHelpers.MakeText("Wallpaper Positioning", 10.5, Ml4wPalette.Brush(pal.TextMuted), FontWeights.SemiBold);
        lblPosTitle.Margin = new Thickness(2, 0, 0, 4);
        ddPosition = new Ml4wDropdown(pal);
        ddPosition.SetItems(new List<KeyValuePair<string, string>>
        {
            new KeyValuePair<string, string>("center", "center"),
            new KeyValuePair<string, string>("fill", "fill"),
            new KeyValuePair<string, string>("fit", "fit")
        }, "center");
        posCol.Children.Add(lblPosTitle);
        posCol.Children.Add(ddPosition);
        Grid.SetColumn(posCol, 2);

        twoCol.Children.Add(monCol);
        twoCol.Children.Add(posCol);
        Grid.SetRow(twoCol, 3);
        rootGrid.Children.Add(twoCol);

        // Row 4: Update theming from wallpaper checkbox
        var chkRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Margin = new Thickness(2, 0, 0, 10),
            Cursor = Cursors.Hand
        };
        autoThemeCheckIcon = new ContentPresenter
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        autoThemeCheckBox = new Border
        {
            Width = 16,
            Height = 16,
            CornerRadius = new CornerRadius(4),
            BorderThickness = new Thickness(1),
            Margin = new Thickness(0, 0, 8, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Child = autoThemeCheckIcon
        };
        lblAutoTheme = Ml4wUiHelpers.MakeText("Update theming from wallpaper", 11.5, Ml4wPalette.Brush(pal.Text), FontWeights.Medium);
        lblAutoTheme.VerticalAlignment = VerticalAlignment.Center;
        chkRow.Children.Add(autoThemeCheckBox);
        chkRow.Children.Add(lblAutoTheme);
        chkRow.MouseLeftButtonDown += delegate(object s, MouseButtonEventArgs e)
        {
            e.Handled = true;
            bool next = !actions.GetUpdateThemeFromWallpaper();
            actions.SetUpdateThemeFromWallpaper(next);
            SyncCheckboxVisual();
        };
        Grid.SetRow(chkRow, 4);
        rootGrid.Children.Add(chkRow);

        // Row 5: Scrollable 2-column thumbnail grid
        thumbGrid = new UniformGrid { Columns = 2, VerticalAlignment = VerticalAlignment.Top };
        scrollViewer = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Content = thumbGrid
        };
        Grid.SetRow(scrollViewer, 5);
        rootGrid.Children.Add(scrollViewer);

        Child = rootGrid;
        UpdateFolderDisplay();
        SyncCheckboxVisual();
        RebuildCards();
        ApplyVisualStyle(pal, opacity, blur, transparentBorder);
    }

    void BrowseWallpaperFolder()
    {
        try
        {
            using (var dlg = new System.Windows.Forms.FolderBrowserDialog())
            {
                dlg.Description = "Select a folder containing wallpaper images";
                string cur = actions.GetWallpaperFolder();
                if (!string.IsNullOrEmpty(cur) && Directory.Exists(cur))
                    dlg.SelectedPath = cur;
                else
                    dlg.SelectedPath = Environment.GetFolderPath(Environment.SpecialFolder.MyPictures);
                if (dlg.ShowDialog() == System.Windows.Forms.DialogResult.OK && !string.IsNullOrEmpty(dlg.SelectedPath))
                {
                    actions.SetWallpaperFolder(dlg.SelectedPath);
                    UpdateFolderDisplay();
                    RebuildCards();
                }
            }
        }
        catch { }
    }

    void UpdateFolderDisplay()
    {
        string folder = actions.GetWallpaperFolder();
        if (string.IsNullOrEmpty(folder) || !Directory.Exists(folder))
            lblFolderPath.Text = "DiyarDesk Themes (Built-in)";
        else
            lblFolderPath.Text = folder;
    }

    void SyncCheckboxVisual()
    {
        if (pal == null) return;
        bool on = actions.GetUpdateThemeFromWallpaper();
        autoThemeCheckBox.Background = on ? Ml4wPalette.Brush(pal.Accent) : Ml4wPalette.Brush(pal.BgControl, 0.9);
        autoThemeCheckBox.BorderBrush = Ml4wPalette.Brush(on ? pal.Accent : pal.Border, on ? 1.0 : 0.55);
        autoThemeCheckIcon.Content = on ? Ml4wIcons.MakeIcon("check", Ml4wPalette.Brush(pal.OnAccent), 11) : null;
    }

    public void RefreshItems()
    {
        ddTransition.SetSelectedKey(actions.GetTransitionStyle());
        ddMonitor.SetSelectedKey(actions.GetDisplayMode());
        UpdateFolderDisplay();
        SyncCheckboxVisual();
        RebuildCards();
    }

    public void RefreshActiveHighlight()
    {
        if (pal == null) return;
        string activeId = actions.GetActiveThemeId() ?? "";
        string folder = actions.GetWallpaperFolder();
        bool localMode = !string.IsNullOrEmpty(folder) && Directory.Exists(folder);
        for (int i = 0; i < cardBorders.Count; i++)
        {
            string key = cardBorders[i].Key;
            Border card = cardBorders[i].Value;
            bool sel = localMode
                ? (!string.IsNullOrEmpty(activeLocalFile) && string.Equals(key, activeLocalFile, StringComparison.OrdinalIgnoreCase))
                : string.Equals(key, activeId, StringComparison.OrdinalIgnoreCase);
            card.BorderThickness = new Thickness(sel ? 2 : 1);
            card.BorderBrush = sel ? Ml4wPalette.Brush(pal.Accent) : Ml4wPalette.Brush(pal.Border, 0.32);
        }
    }

    void RebuildCards()
    {
        thumbGrid.Children.Clear();
        cardBorders.Clear();
        string q = (currentQuery ?? "").ToLowerInvariant();
        string folder = actions.GetWallpaperFolder();
        if (!string.IsNullOrEmpty(folder) && Directory.Exists(folder))
        {
            BuildLocalImageCards(folder, q);
            return;
        }

        List<SwitcherThemeItem> items = actions.GetWallpaperItems();
        string pageDir = actions.GetPageDir();
        string activeId = actions.GetActiveThemeId() ?? "";

        for (int i = 0; i < items.Count; i++)
        {
            SwitcherThemeItem item = items[i];
            if (!string.IsNullOrEmpty(q))
            {
                bool hit = (item.Name ?? "").ToLowerInvariant().Contains(q)
                    || (item.Id ?? "").ToLowerInvariant().Contains(q);
                if (!hit) continue;
            }
            bool sel = string.Equals(item.Id, activeId, StringComparison.OrdinalIgnoreCase);
            BitmapSource bmp = LoadThemeThumb(pageDir, item.Id);
            Brush fallbackBg = BuildGradientBrush(item.Gradient);
            string capturedId = item.Id;
            Border card = MakeThumbCard(capturedId, item.Name ?? item.Id, bmp, fallbackBg, sel, delegate
            {
                activeLocalFile = "";
                actions.SwitchWallpaper(capturedId);
                RefreshActiveHighlight();
            });
            cardBorders.Add(new KeyValuePair<string, Border>(capturedId, card));
            thumbGrid.Children.Add(card);
        }
    }

    void BuildLocalImageCards(string folder, string q)
    {
        try
        {
            string[] files = Directory.GetFiles(folder);
            int added = 0;
            for (int i = 0; i < files.Length && added < 60; i++)
            {
                string f = files[i];
                string ext = (Path.GetExtension(f) ?? "").ToLowerInvariant();
                if (Array.IndexOf(ImageExtensions, ext) < 0) continue;
                string name = Path.GetFileName(f) ?? "";
                if (!string.IsNullOrEmpty(q) && !name.ToLowerInvariant().Contains(q)) continue;

                bool sel = !string.IsNullOrEmpty(activeLocalFile) && string.Equals(f, activeLocalFile, StringComparison.OrdinalIgnoreCase);
                BitmapSource bmp = DecodeImageScaled(f, 180);
                string capturedPath = f;
                Border card = MakeThumbCard(capturedPath, name, bmp, Ml4wPalette.Brush(pal.BgControl), sel, delegate
                {
                    activeLocalFile = capturedPath;
                    actions.ApplyLocalWallpaperFile(capturedPath);
                    RefreshActiveHighlight();
                });
                cardBorders.Add(new KeyValuePair<string, Border>(capturedPath, card));
                thumbGrid.Children.Add(card);
                added++;
            }
        }
        catch { }
    }

    Border MakeThumbCard(string key, string label, BitmapSource bmp, Brush fallbackBg, bool selected, Action onClick)
    {
        var inner = new Grid { ClipToBounds = true };
        if (bmp != null)
        {
            var img = new Image
            {
                Source = bmp,
                Stretch = Stretch.UniformToFill,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            inner.Children.Add(img);
        }
        else
        {
            inner.Children.Add(new Border { Background = fallbackBg });
        }

        var fade = new LinearGradientBrush(
            Color.FromArgb(0, 0, 0, 0),
            Color.FromArgb(205, 6, 12, 14),
            new Point(0, 0.35), new Point(0, 1.0));
        fade.Freeze();
        inner.Children.Add(new Border { Background = fade, IsHitTestVisible = false });

        var txt = Ml4wUiHelpers.MakeText(label, 10, Ml4wPalette.Brush(Colors.White), FontWeights.SemiBold);
        txt.HorizontalAlignment = HorizontalAlignment.Center;
        txt.VerticalAlignment = VerticalAlignment.Bottom;
        txt.Margin = new Thickness(5, 0, 5, 5);
        inner.Children.Add(txt);

        var card = new Border
        {
            Height = 84,
            Margin = new Thickness(4),
            CornerRadius = new CornerRadius(8),
            BorderThickness = new Thickness(selected ? 2 : 1),
            BorderBrush = selected ? Ml4wPalette.Brush(pal.Accent) : Ml4wPalette.Brush(pal.Border, 0.32),
            Background = Ml4wPalette.Brush(pal.BgControl),
            Cursor = Cursors.Hand,
            ClipToBounds = true,
            Child = inner
        };
        card.MouseEnter += delegate
        {
            if (card.BorderThickness.Left < 1.5)
                card.BorderBrush = Ml4wPalette.Brush(pal.Accent, 0.72);
        };
        card.MouseLeave += delegate
        {
            if (card.BorderThickness.Left < 1.5)
                card.BorderBrush = Ml4wPalette.Brush(pal.Border, 0.32);
        };
        card.MouseLeftButtonDown += delegate(object s, MouseButtonEventArgs e)
        {
            e.Handled = true;
            if (onClick != null) onClick();
        };
        return card;
    }

    BitmapSource LoadThemeThumb(string pageDir, string themeId)
    {
        if (string.IsNullOrEmpty(pageDir) || string.IsNullOrEmpty(themeId)) return null;
        string[] exts = { ".webp", ".jpg", ".png" };
        for (int i = 0; i < exts.Length; i++)
        {
            string p = Path.Combine(Path.Combine(pageDir, "thumbs"), themeId + exts[i]);
            if (File.Exists(p))
            {
                BitmapSource s = DecodeImageScaled(p, 180);
                if (s != null) return s;
            }
        }
        return null;
    }

    BitmapSource DecodeImageScaled(string filePath, int maxWidth)
    {
        BitmapSource cached;
        if (thumbCache.TryGetValue(filePath, out cached)) return cached;
        try
        {
            using (var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            {
                var dec = BitmapDecoder.Create(fs, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
                if (dec.Frames.Count > 0)
                {
                    BitmapSource src = dec.Frames[0];
                    if (src.PixelWidth > maxWidth && src.PixelWidth > 0)
                    {
                        double sc = (double)maxWidth / src.PixelWidth;
                        src = new TransformedBitmap(src, new ScaleTransform(sc, sc));
                    }
                    src.Freeze();
                    if (thumbCache.Count > 120) thumbCache.Clear();
                    thumbCache[filePath] = src;
                    return src;
                }
            }
        }
        catch { }
        return null;
    }

    static Brush BuildGradientBrush(System.Drawing.Color[] grad)
    {
        if (grad == null || grad.Length == 0)
            return Ml4wPalette.Brush(Color.FromRgb(18, 34, 38));
        if (grad.Length == 1)
            return Ml4wPalette.Brush(Color.FromRgb(grad[0].R, grad[0].G, grad[0].B));
        Color c0 = Color.FromRgb(grad[0].R, grad[0].G, grad[0].B);
        Color c1 = Color.FromRgb(grad[grad.Length - 1].R, grad[grad.Length - 1].G, grad[grad.Length - 1].B);
        var lg = new LinearGradientBrush(c0, c1, new Point(0, 0), new Point(1, 1));
        lg.Freeze();
        return lg;
    }

    public void ApplyVisualStyle(Ml4wPalette p, double op, bool bl, bool tb)
    {
        pal = p;
        opacity = op;
        blur = bl;
        transparentBorder = tb;

        Background = Ml4wPalette.MakePanelBackground(p, op, bl);
        BorderBrush = Ml4wPalette.MakePanelBorder(p, op, tb);
        Effect = Ml4wPalette.MakePanelShadow(p, bl);

        searchBoxBorder.Background = Ml4wPalette.Brush(p.BgControl, 0.88);
        searchBoxBorder.BorderBrush = Ml4wPalette.Brush(p.Border, 0.50);
        searchBox.Foreground = Ml4wPalette.Brush(p.Text);
        searchBox.CaretBrush = Ml4wPalette.Brush(p.Accent);
        searchPlaceholder.Foreground = Ml4wPalette.Brush(p.TextMuted);

        lblFolderTitle.Foreground = Ml4wPalette.Brush(p.TextMuted);
        lblTransitionTitle.Foreground = Ml4wPalette.Brush(p.TextMuted);
        lblMonitorTitle.Foreground = Ml4wPalette.Brush(p.TextMuted);
        lblPosTitle.Foreground = Ml4wPalette.Brush(p.TextMuted);
        lblAutoTheme.Foreground = Ml4wPalette.Brush(p.Text);

        folderBar.Background = Ml4wPalette.Brush(p.BgControl, 0.86);
        folderBar.BorderBrush = Ml4wPalette.Brush(p.Border, 0.45);
        lblFolderPath.Foreground = Ml4wPalette.Brush(p.Text);

        settingsGearBtn.Background = Ml4wPalette.Brush(p.BgControl, 0.85);
        settingsGearBtn.BorderBrush = Ml4wPalette.Brush(p.Border, 0.38);
        settingsGearBtn.Child = Ml4wIcons.MakeIcon("settings", Ml4wPalette.Brush(p.Text), 15);

        folderPickBtn.Background = Ml4wPalette.Brush(p.BgControl, 0.85);
        folderPickBtn.BorderBrush = Ml4wPalette.Brush(p.Border, 0.38);
        folderPickBtn.Child = Ml4wIcons.MakeIcon("folder", Ml4wPalette.Brush(p.Text), 13);

        folderResetBtn.Background = Ml4wPalette.Brush(p.BgControl, 0.85);
        folderResetBtn.BorderBrush = Ml4wPalette.Brush(p.Border, 0.38);
        folderResetBtn.Child = Ml4wIcons.MakeIcon("refresh", Ml4wPalette.Brush(p.Text), 13);

        ddTransition.ApplyPalette(p);
        ddMonitor.ApplyPalette(p);
        ddPosition.ApplyPalette(p);
        SyncCheckboxVisual();
        RefreshActiveHighlight();
    }
}

sealed class Ml4wControlSidebar : Border
{
    readonly IMl4wHostActions actions;
    readonly WinAudioController audio;
    readonly WinBrightnessController brightness;
    Ml4wPalette pal;
    double opacity = 0.78;
    bool blur = true;
    bool transparentBorder;

    // Header buttons
    readonly Border btnContrast, btnPalette, btnCamera, btnKeybinds;
    readonly Border btnWelcome, btnSettings, btnHyprMod;

    // Accordion sections
    readonly Ml4wAccordionSection secSound, secBrightness, secAppearance, secHyprland, secWidgets, secSystem;

    // Sound section
    readonly Ml4wDropdown ddAudioDevice;
    readonly Border spkMuteBtn, micMuteBtn;
    readonly Ml4wSliderControl spkSlider, micSlider;
    readonly Border mediaStrip;
    readonly TextBlock lblMediaTitle, lblMediaArtist;
    readonly Border mediaPrevBtn, mediaPlayBtn, mediaNextBtn;
    DateTime lastDeviceRefreshUtc = DateTime.MinValue;
    string lastDeviceSig = "";

    // Brightness section
    readonly Grid briSliderRow;
    readonly Ml4wSliderControl briSlider;
    readonly TextBlock lblBriPct, lblBlueLight;
    readonly Ml4wToggleSwitch swBlueLight;

    // Appearance section
    readonly TextBlock lblWpRow, lblThemeRow, lblThemeValue, lblOpacityRow, lblOpacityPct, lblBlurRow, lblTransBorderRow;
    readonly Border wpPickerBtn, wpRandomBtn, wpReloadBtn, themeCycleBtn;
    readonly Ml4wSliderControl opacitySlider;
    readonly Ml4wToggleSwitch swBlur, swTransBorder;

    // Hyprland Mode section
    readonly TextBlock lblHyprGaps, lblHyprTile, lblOuterGapRow, lblOuterGapVal, lblInnerGapRow, lblInnerGapVal, lblWsTransRow, lblWsTransVal;
    readonly Ml4wToggleSwitch swHyprGaps, swHyprTile;
    readonly Ml4wSliderControl outerGapSlider, innerGapSlider;
    readonly Border wsTransCycleBtn, btnRetileNow;

    // Widgets section
    readonly TextBlock lblTopBar, lblBarAuto, lblDock, lblDockSmart, lblDockAuto, lblBarCompact, lblPauseWp;
    readonly Ml4wToggleSwitch swTopBar, swBarAuto, swDock, swDockSmart, swDockAuto, swBarCompact, swPauseWp;

    // System section
    readonly TextBlock lblCpuMetric, lblRamMetric, lblDiskMetric, lblNetMetric;
    readonly Border cpuBarFill, ramBarFill, diskBarFill;
    readonly TextBlock lblHideTaskbar, lblWinKey, lblAppBar;
    readonly Ml4wToggleSwitch swHideTaskbar, swWinKey, swAppBar;
    readonly Border[] powerBtns = new Border[5];
    readonly Border disableShellBtn;

    public Ml4wControlSidebar(IMl4wHostActions actions, WinAudioController audio, WinBrightnessController brightness)
    {
        this.actions = actions;
        this.audio = audio;
        this.brightness = brightness;
        this.pal = actions.GetPalette();
        this.opacity = actions.GetOpacity();
        this.blur = actions.GetBlur();
        this.transparentBorder = actions.GetTransparentBorder();

        Width = 304;
        CornerRadius = new CornerRadius(14);
        BorderThickness = new Thickness(1);
        Padding = new Thickness(14, 12, 14, 12);

        var outer = new Grid();
        outer.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        outer.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        outer.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        // Top action icons + Keybinds pill
        var headerRow = new Grid { Margin = new Thickness(0, 0, 0, 10) };
        headerRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        headerRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        headerRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var leftIcons = new StackPanel { Orientation = Orientation.Horizontal };
        btnContrast = Ml4wUiHelpers.MakeIconTile("contrast", 28, 14, 8, pal, delegate { actions.ToggleLightDark(); });
        btnContrast.Margin = new Thickness(0, 0, 6, 0);
        btnContrast.ToolTip = "Toggle Light / Dark theme";

        btnPalette = Ml4wUiHelpers.MakeIconTile("palette", 28, 14, 8, pal, delegate { actions.CycleColorScheme(); });
        btnPalette.Margin = new Thickness(0, 0, 6, 0);
        btnPalette.ToolTip = "Cycle color scheme";

        btnCamera = Ml4wUiHelpers.MakeIconTile("camera", 28, 14, 8, pal, delegate
        {
            actions.CloseModals();
            WinPowerActions.OpenSnippingTool();
        });
        btnCamera.ToolTip = "Screen capture (Snipping Tool)";

        leftIcons.Children.Add(btnContrast);
        leftIcons.Children.Add(btnPalette);
        leftIcons.Children.Add(btnCamera);
        Grid.SetColumn(leftIcons, 0);

        btnKeybinds = Ml4wUiHelpers.MakeOutlinePillBtn("Keybinds", 28, pal, delegate { actions.TogglePanel("keybinds"); });
        Grid.SetColumn(btnKeybinds, 2);
        headerRow.Children.Add(leftIcons);
        headerRow.Children.Add(btnKeybinds);
        Grid.SetRow(headerRow, 0);
        outer.Children.Add(headerRow);

        // Quick Action Pill Row: Welcome | Settings | HyprMod
        var pillsGrid = new Grid { Margin = new Thickness(0, 0, 0, 10) };
        pillsGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        pillsGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(6) });
        pillsGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        pillsGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(6) });
        pillsGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        btnWelcome = Ml4wUiHelpers.MakeOutlinePillBtn("Welcome", 28, pal, delegate { actions.TogglePanel("welcome"); });
        btnSettings = Ml4wUiHelpers.MakeOutlinePillBtn("Settings", 28, pal, delegate { actions.OpenSettings(); });
        btnHyprMod = Ml4wUiHelpers.MakeOutlinePillBtn("DiyarMod", 28, pal, delegate { actions.OpenThemeSwitcher(); });
        Grid.SetColumn(btnWelcome, 0);
        Grid.SetColumn(btnSettings, 2);
        Grid.SetColumn(btnHyprMod, 4);
        pillsGrid.Children.Add(btnWelcome);
        pillsGrid.Children.Add(btnSettings);
        pillsGrid.Children.Add(btnHyprMod);
        Grid.SetRow(pillsGrid, 1);
        outer.Children.Add(pillsGrid);

        // Scrollable Accordion Stack
        var sectionsStack = new StackPanel { Orientation = Orientation.Vertical };

        // ---- Sound ----
        secSound = new Ml4wAccordionSection("Sound", true, pal);
        ddAudioDevice = new Ml4wDropdown(pal);
        ddAudioDevice.Margin = new Thickness(0, 0, 0, 8);
        ddAudioDevice.SelectionChanged += delegate(string devId)
        {
            if (audio != null && !string.IsNullOrEmpty(devId))
            {
                if (audio.SetDefaultOutputDevice(devId))
                {
                    lastDeviceRefreshUtc = DateTime.MinValue;
                    actions.ShowToast("Audio Output", "Default playback device updated", "volume_high");
                }
            }
        };
        secSound.Body.Children.Add(ddAudioDevice);

        spkMuteBtn = Ml4wUiHelpers.MakeIconTile("volume_high", 24, 13, 6, pal, delegate
        {
            if (audio == null) return;
            float v; bool m;
            if (audio.GetSpeaker(out v, out m))
                audio.SetSpeakerMuted(!m);
        });
        spkSlider = new Ml4wSliderControl(0.0, 1.0, 0.5, pal);
        spkSlider.ValueChanged += delegate(double v)
        {
            if (audio != null) audio.SetSpeakerVolume((float)v);
        };
        secSound.Body.Children.Add(MakeSliderRow(spkMuteBtn, spkSlider, null));

        micMuteBtn = Ml4wUiHelpers.MakeIconTile("mic", 24, 13, 6, pal, delegate
        {
            if (audio == null) return;
            float v; bool m;
            if (audio.GetMic(out v, out m))
                audio.SetMicMuted(!m);
        });
        micSlider = new Ml4wSliderControl(0.0, 1.0, 0.5, pal);
        micSlider.ValueChanged += delegate(double v)
        {
            if (audio != null) audio.SetMicVolume((float)v);
        };
        secSound.Body.Children.Add(MakeSliderRow(micMuteBtn, micSlider, null));

        // Compact media strip (visible only when active media exists)
        mediaStrip = new Border
        {
            Margin = new Thickness(0, 6, 0, 0),
            CornerRadius = new CornerRadius(8),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(8, 6, 8, 6),
            Visibility = Visibility.Collapsed
        };
        var mGrid = new Grid();
        mGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        mGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var mText = new StackPanel { Orientation = Orientation.Vertical, VerticalAlignment = VerticalAlignment.Center };
        lblMediaTitle = Ml4wUiHelpers.MakeText("No Media", 11, Ml4wPalette.Brush(pal.Text), FontWeights.SemiBold);
        lblMediaArtist = Ml4wUiHelpers.MakeText("", 10, Ml4wPalette.Brush(pal.TextMuted), FontWeights.Normal);
        mText.Children.Add(lblMediaTitle);
        mText.Children.Add(lblMediaArtist);
        var mBtns = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 0, 0) };
        mediaPrevBtn = Ml4wUiHelpers.MakeIconTile("prev", 22, 11, 6, pal, delegate { actions.MediaCommand("prev", 0); });
        mediaPlayBtn = Ml4wUiHelpers.MakeIconTile("play", 24, 11, 6, pal, delegate { actions.MediaCommand("toggle", 0); });
        mediaNextBtn = Ml4wUiHelpers.MakeIconTile("next", 22, 11, 6, pal, delegate { actions.MediaCommand("next", 0); });
        mediaPrevBtn.Margin = new Thickness(0, 0, 3, 0);
        mediaPlayBtn.Margin = new Thickness(0, 0, 3, 0);
        mBtns.Children.Add(mediaPrevBtn);
        mBtns.Children.Add(mediaPlayBtn);
        mBtns.Children.Add(mediaNextBtn);
        Grid.SetColumn(mText, 0);
        Grid.SetColumn(mBtns, 1);
        mGrid.Children.Add(mText);
        mGrid.Children.Add(mBtns);
        mediaStrip.Child = mGrid;
        secSound.Body.Children.Add(mediaStrip);
        sectionsStack.Children.Add(secSound);

        // ---- Brightness ----
        secBrightness = new Ml4wAccordionSection("Brightness", true, pal);
        var briIcon = Ml4wUiHelpers.MakeIconTile("sun", 24, 13, 6, pal, null);
        briIcon.Cursor = Cursors.Arrow;
        briSlider = new Ml4wSliderControl(0.0, 100.0, 80.0, pal);
        lblBriPct = Ml4wUiHelpers.MakeText("80%", 10.5, Ml4wPalette.Brush(pal.TextMuted), FontWeights.SemiBold);
        briSlider.ValueChanged += delegate(double v)
        {
            int pct = (int)Math.Round(v);
            lblBriPct.Text = pct.ToString() + "%";
            if (brightness != null && brightness.Supported) brightness.SetBrightness(pct);
        };
        briSliderRow = MakeSliderRow(briIcon, briSlider, lblBriPct);
        briSliderRow.Visibility = (brightness != null && brightness.Supported) ? Visibility.Visible : Visibility.Collapsed;
        secBrightness.Body.Children.Add(briSliderRow);

        swBlueLight = new Ml4wToggleSwitch(actions.GetBlueLightFilter(), pal);
        swBlueLight.Toggled += delegate(bool on) { actions.SetBlueLightFilter(on); };
        secBrightness.Body.Children.Add(MakeToggleRow("Blue Light Filter", swBlueLight, out lblBlueLight));
        sectionsStack.Children.Add(secBrightness);

        // ---- Appearance ----
        secAppearance = new Ml4wAccordionSection("Appearance", true, pal);
        // Wallpaper quick icons row
        var wpRow = new Grid { Margin = new Thickness(2, 4, 2, 4) };
        wpRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        wpRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        lblWpRow = Ml4wUiHelpers.MakeText("Wallpaper", 11.5, Ml4wPalette.Brush(pal.TextMuted), FontWeights.Medium);
        lblWpRow.VerticalAlignment = VerticalAlignment.Center;
        var wpBtns = new StackPanel { Orientation = Orientation.Horizontal };
        wpPickerBtn = Ml4wUiHelpers.MakeIconTile("wallpaper", 26, 13, 6, pal, delegate { actions.TogglePanel("wallpaper"); });
        wpPickerBtn.Margin = new Thickness(0, 0, 4, 0);
        wpPickerBtn.ToolTip = "Open wallpaper picker";
        wpRandomBtn = Ml4wUiHelpers.MakeIconTile("random", 26, 13, 6, pal, delegate { actions.CycleRandomWallpaper(); });
        wpRandomBtn.Margin = new Thickness(0, 0, 4, 0);
        wpRandomBtn.ToolTip = "Random wallpaper";
        wpReloadBtn = Ml4wUiHelpers.MakeIconTile("refresh", 26, 13, 6, pal, delegate { actions.ReloadWallpaper(); });
        wpReloadBtn.ToolTip = "Reload wallpaper";
        wpBtns.Children.Add(wpPickerBtn);
        wpBtns.Children.Add(wpRandomBtn);
        wpBtns.Children.Add(wpReloadBtn);
        Grid.SetColumn(lblWpRow, 0);
        Grid.SetColumn(wpBtns, 1);
        wpRow.Children.Add(lblWpRow);
        wpRow.Children.Add(wpBtns);
        secAppearance.Body.Children.Add(wpRow);

        // Theme cycle row
        var themeRow = new Grid { Margin = new Thickness(2, 4, 2, 4) };
        themeRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        themeRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        lblThemeRow = Ml4wUiHelpers.MakeText("Theme", 11.5, Ml4wPalette.Brush(pal.TextMuted), FontWeights.Medium);
        lblThemeRow.VerticalAlignment = VerticalAlignment.Center;
        var themeRight = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        lblThemeValue = Ml4wUiHelpers.MakeText(pal.Name, 11, Ml4wPalette.Brush(pal.Accent), FontWeights.SemiBold);
        lblThemeValue.VerticalAlignment = VerticalAlignment.Center;
        lblThemeValue.Margin = new Thickness(0, 0, 8, 0);
        themeCycleBtn = Ml4wUiHelpers.MakeIconTile("settings", 26, 13, 6, pal, delegate { actions.CycleColorScheme(); });
        themeCycleBtn.ToolTip = "Switch ML4W color scheme";
        themeRight.Children.Add(lblThemeValue);
        themeRight.Children.Add(themeCycleBtn);
        Grid.SetColumn(lblThemeRow, 0);
        Grid.SetColumn(themeRight, 1);
        themeRow.Children.Add(lblThemeRow);
        themeRow.Children.Add(themeRight);
        secAppearance.Body.Children.Add(themeRow);

        // Opacity slider row
        var opRow = new Grid { Margin = new Thickness(2, 4, 2, 4) };
        opRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        opRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        opRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        lblOpacityRow = Ml4wUiHelpers.MakeText("Opacity", 11.5, Ml4wPalette.Brush(pal.TextMuted), FontWeights.Medium);
        lblOpacityRow.VerticalAlignment = VerticalAlignment.Center;
        lblOpacityRow.Margin = new Thickness(0, 0, 10, 0);
        opacitySlider = new Ml4wSliderControl(0.20, 1.0, opacity, pal);
        opacitySlider.Margin = new Thickness(0, 0, 8, 0);
        lblOpacityPct = Ml4wUiHelpers.MakeText(((int)Math.Round(opacity * 100)).ToString() + "%", 11, Ml4wPalette.Brush(pal.Text), FontWeights.SemiBold);
        lblOpacityPct.VerticalAlignment = VerticalAlignment.Center;
        opacitySlider.ValueChanged += delegate(double v)
        {
            lblOpacityPct.Text = ((int)Math.Round(v * 100.0)).ToString() + "%";
            actions.SetOpacity(v);
        };
        Grid.SetColumn(lblOpacityRow, 0);
        Grid.SetColumn(opacitySlider, 1);
        Grid.SetColumn(lblOpacityPct, 2);
        opRow.Children.Add(lblOpacityRow);
        opRow.Children.Add(opacitySlider);
        opRow.Children.Add(lblOpacityPct);
        secAppearance.Body.Children.Add(opRow);

        swBlur = new Ml4wToggleSwitch(blur, pal);
        swBlur.Toggled += delegate(bool on) { actions.SetBlur(on); };
        secAppearance.Body.Children.Add(MakeToggleRow("Blur", swBlur, out lblBlurRow));

        swTransBorder = new Ml4wToggleSwitch(transparentBorder, pal);
        swTransBorder.Toggled += delegate(bool on) { actions.SetTransparentBorder(on); };
        secAppearance.Body.Children.Add(MakeToggleRow("Transparent Border", swTransBorder, out lblTransBorderRow));

        swHideTaskbar = new Ml4wToggleSwitch(actions.IsHideTaskbarEnabled(), pal);
        swHideTaskbar.Toggled += delegate { actions.ToggleHideTaskbar(); };
        secAppearance.Body.Children.Add(MakeToggleRow("Hide Windows Taskbar", swHideTaskbar, out lblHideTaskbar));
        sectionsStack.Children.Add(secAppearance);

        // ---- Hyprland Mode ----
        secHyprland = new Ml4wAccordionSection("Hyprland Mode", actions.GetHyprGaps(), pal);
        swHyprGaps = new Ml4wToggleSwitch(actions.GetHyprGaps(), pal);
        swHyprGaps.Toggled += delegate(bool on) { actions.SetHyprGaps(on); };
        secHyprland.Body.Children.Add(MakeToggleRow("Hyprland Gaps Mode", swHyprGaps, out lblHyprGaps));

        swHyprTile = new Ml4wToggleSwitch(actions.GetHyprAutoTile(), pal);
        swHyprTile.Toggled += delegate(bool on) { actions.SetHyprAutoTile(on); };
        secHyprland.Body.Children.Add(MakeToggleRow("Auto-Tile Windows", swHyprTile, out lblHyprTile));

        var ogRow = new Grid { Margin = new Thickness(2, 4, 2, 4) };
        ogRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        ogRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        ogRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        lblOuterGapRow = Ml4wUiHelpers.MakeText("Outer Gap", 11.5, Ml4wPalette.Brush(pal.TextMuted), FontWeights.Medium);
        lblOuterGapRow.VerticalAlignment = VerticalAlignment.Center;
        lblOuterGapRow.Margin = new Thickness(0, 0, 10, 0);
        outerGapSlider = new Ml4wSliderControl(0.0, 48.0, actions.GetHyprOuterGap(), pal);
        outerGapSlider.Margin = new Thickness(0, 0, 8, 0);
        lblOuterGapVal = Ml4wUiHelpers.MakeText(actions.GetHyprOuterGap().ToString() + " px", 11, Ml4wPalette.Brush(pal.Text), FontWeights.SemiBold);
        lblOuterGapVal.VerticalAlignment = VerticalAlignment.Center;
        outerGapSlider.ValueChanged += delegate(double v)
        {
            int px = (int)Math.Round(v);
            lblOuterGapVal.Text = px.ToString() + " px";
            actions.SetHyprOuterGap(px);
        };
        Grid.SetColumn(lblOuterGapRow, 0);
        Grid.SetColumn(outerGapSlider, 1);
        Grid.SetColumn(lblOuterGapVal, 2);
        ogRow.Children.Add(lblOuterGapRow);
        ogRow.Children.Add(outerGapSlider);
        ogRow.Children.Add(lblOuterGapVal);
        secHyprland.Body.Children.Add(ogRow);

        var igRow = new Grid { Margin = new Thickness(2, 4, 2, 4) };
        igRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        igRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        igRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        lblInnerGapRow = Ml4wUiHelpers.MakeText("Inner Gap", 11.5, Ml4wPalette.Brush(pal.TextMuted), FontWeights.Medium);
        lblInnerGapRow.VerticalAlignment = VerticalAlignment.Center;
        lblInnerGapRow.Margin = new Thickness(0, 0, 10, 0);
        innerGapSlider = new Ml4wSliderControl(0.0, 32.0, actions.GetHyprInnerGap(), pal);
        innerGapSlider.Margin = new Thickness(0, 0, 8, 0);
        lblInnerGapVal = Ml4wUiHelpers.MakeText(actions.GetHyprInnerGap().ToString() + " px", 11, Ml4wPalette.Brush(pal.Text), FontWeights.SemiBold);
        lblInnerGapVal.VerticalAlignment = VerticalAlignment.Center;
        innerGapSlider.ValueChanged += delegate(double v)
        {
            int px = (int)Math.Round(v);
            lblInnerGapVal.Text = px.ToString() + " px";
            actions.SetHyprInnerGap(px);
        };
        Grid.SetColumn(lblInnerGapRow, 0);
        Grid.SetColumn(innerGapSlider, 1);
        Grid.SetColumn(lblInnerGapVal, 2);
        igRow.Children.Add(lblInnerGapRow);
        igRow.Children.Add(innerGapSlider);
        igRow.Children.Add(lblInnerGapVal);
        secHyprland.Body.Children.Add(igRow);

        var wsTrRow = new Grid { Margin = new Thickness(2, 4, 2, 4) };
        wsTrRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        wsTrRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        wsTrRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        lblWsTransRow = Ml4wUiHelpers.MakeText("Workspace Effect", 11.5, Ml4wPalette.Brush(pal.TextMuted), FontWeights.Medium);
        lblWsTransRow.VerticalAlignment = VerticalAlignment.Center;
        lblWsTransRow.Margin = new Thickness(0, 0, 8, 0);
        lblWsTransVal = Ml4wUiHelpers.MakeText(FormatWsTransitionLabel(actions.GetWsTransition()), 11, Ml4wPalette.Brush(pal.Accent), FontWeights.SemiBold);
        lblWsTransVal.HorizontalAlignment = HorizontalAlignment.Right;
        lblWsTransVal.VerticalAlignment = VerticalAlignment.Center;
        lblWsTransVal.Margin = new Thickness(0, 0, 8, 0);
        wsTransCycleBtn = Ml4wUiHelpers.MakeIconTile("sparkles", 26, 13, 6, pal, delegate
        {
            actions.CycleWsTransition();
            lblWsTransVal.Text = FormatWsTransitionLabel(actions.GetWsTransition());
        });
        wsTransCycleBtn.ToolTip = "Cycle workspace switch transition effect";
        Grid.SetColumn(lblWsTransRow, 0);
        Grid.SetColumn(lblWsTransVal, 1);
        Grid.SetColumn(wsTransCycleBtn, 2);
        wsTrRow.Children.Add(lblWsTransRow);
        wsTrRow.Children.Add(lblWsTransVal);
        wsTrRow.Children.Add(wsTransCycleBtn);
        secHyprland.Body.Children.Add(wsTrRow);

        btnRetileNow = Ml4wUiHelpers.MakeOutlinePillBtn("Retile Windows", 28, pal, delegate { actions.RetileHyprWindows(); });
        btnRetileNow.Margin = new Thickness(2, 6, 2, 2);
        secHyprland.Body.Children.Add(btnRetileNow);
        sectionsStack.Children.Add(secHyprland);

        // ---- Widgets ----
        secWidgets = new Ml4wAccordionSection("Widgets", false, pal);
        swTopBar = new Ml4wToggleSwitch(actions.GetShowTopBar(), pal);
        swTopBar.Toggled += delegate(bool on) { actions.SetShowTopBar(on); };
        secWidgets.Body.Children.Add(MakeToggleRow("Top Status Bar", swTopBar, out lblTopBar));

        swBarAuto = new Ml4wToggleSwitch(actions.GetBarAutohide(), pal);
        swBarAuto.Toggled += delegate(bool on) { actions.SetBarAutohide(on); };
        secWidgets.Body.Children.Add(MakeToggleRow("Top Bar Autohide", swBarAuto, out lblBarAuto));

        swDock = new Ml4wToggleSwitch(actions.GetShowDock(), pal);
        swDock.Toggled += delegate(bool on) { actions.SetShowDock(on); };
        secWidgets.Body.Children.Add(MakeToggleRow("Bottom Dock", swDock, out lblDock));

        swDockSmart = new Ml4wToggleSwitch(actions.GetDockSmartHide(), pal);
        swDockSmart.Toggled += delegate(bool on) { actions.SetDockSmartHide(on); };
        secWidgets.Body.Children.Add(MakeToggleRow("Smart Dock Hide", swDockSmart, out lblDockSmart));

        swDockAuto = new Ml4wToggleSwitch(actions.GetDockAutohide(), pal);
        swDockAuto.Toggled += delegate(bool on) { actions.SetDockAutohide(on); };
        secWidgets.Body.Children.Add(MakeToggleRow("Dock Autohide", swDockAuto, out lblDockAuto));

        swBarCompact = new Ml4wToggleSwitch(actions.GetBarCompact(), pal);
        swBarCompact.Toggled += delegate(bool on) { actions.SetBarCompact(on); };
        secWidgets.Body.Children.Add(MakeToggleRow("Compact Hover Bar", swBarCompact, out lblBarCompact));

        swPauseWp = new Ml4wToggleSwitch(actions.IsWallpaperPaused(), pal);
        swPauseWp.Toggled += delegate { actions.ToggleWallpaperPause(); };
        secWidgets.Body.Children.Add(MakeToggleRow("Pause Wallpaper", swPauseWp, out lblPauseWp));
        sectionsStack.Children.Add(secWidgets);

        // ---- System ----
        secSystem = new Ml4wAccordionSection("System", false, pal);
        secSystem.Body.Children.Add(MakeMetricBar("CPU", out lblCpuMetric, out cpuBarFill));
        secSystem.Body.Children.Add(MakeMetricBar("RAM", out lblRamMetric, out ramBarFill));
        secSystem.Body.Children.Add(MakeMetricBar("Disk", out lblDiskMetric, out diskBarFill));
        lblNetMetric = Ml4wUiHelpers.MakeText("Network: --", 10.5, Ml4wPalette.Brush(pal.TextMuted), FontWeights.Normal);
        lblNetMetric.Margin = new Thickness(2, 2, 2, 6);
        secSystem.Body.Children.Add(lblNetMetric);

        swWinKey = new Ml4wToggleSwitch(actions.IsWinKeyEnabled(), pal);
        swWinKey.Toggled += delegate { actions.ToggleWinKey(); };
        secSystem.Body.Children.Add(MakeToggleRow("Win Key -> Launcher", swWinKey, out lblWinKey));

        swAppBar = new Ml4wToggleSwitch(actions.IsAppBarEnabled(), pal);
        swAppBar.Toggled += delegate { actions.ToggleAppBar(); };
        secSystem.Body.Children.Add(MakeToggleRow("Reserve Top Bar Space", swAppBar, out lblAppBar));

        var pwrRow = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 6, 0, 6) };
        string[] pIcons = { "lock", "sleep", "logout", "reboot", "shutdown" };
        string[] pTips = { "Lock Workstation", "Sleep", "Sign Out", "Reboot", "Shutdown" };
        Action[] pActs =
        {
            delegate { WinPowerActions.Lock(); },
            delegate { WinPowerActions.Sleep(); },
            delegate { WinPowerActions.Logout(); },
            delegate { WinPowerActions.Reboot(); },
            delegate { WinPowerActions.Shutdown(); }
        };
        for (int i = 0; i < 5; i++)
        {
            Border pb = Ml4wUiHelpers.MakeIconTile(pIcons[i], 34, 15, 8, pal, pActs[i]);
            pb.ToolTip = pTips[i];
            pb.Margin = new Thickness(3, 0, 3, 0);
            powerBtns[i] = pb;
            pwrRow.Children.Add(pb);
        }
        secSystem.Body.Children.Add(pwrRow);

        disableShellBtn = Ml4wUiHelpers.MakeOutlinePillBtn("Disable ML4W Shell", 26, pal, delegate { actions.HideShell(); });
        disableShellBtn.Margin = new Thickness(0, 2, 0, 0);
        secSystem.Body.Children.Add(disableShellBtn);
        sectionsStack.Children.Add(secSystem);

        var sv = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Content = sectionsStack
        };
        Grid.SetRow(sv, 2);
        outer.Children.Add(sv);

        Child = outer;
        ApplyVisualStyle(pal, opacity, blur, transparentBorder);
    }

    Grid MakeSliderRow(Border leftBtn, Ml4wSliderControl slider, TextBlock rightLbl)
    {
        var g = new Grid { Margin = new Thickness(2, 3, 2, 3) };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        if (rightLbl != null)
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        leftBtn.Margin = new Thickness(0, 0, 8, 0);
        Grid.SetColumn(leftBtn, 0);
        Grid.SetColumn(slider, 1);
        g.Children.Add(leftBtn);
        g.Children.Add(slider);
        if (rightLbl != null)
        {
            rightLbl.VerticalAlignment = VerticalAlignment.Center;
            rightLbl.Margin = new Thickness(8, 0, 0, 0);
            Grid.SetColumn(rightLbl, 2);
            g.Children.Add(rightLbl);
        }
        return g;
    }

    Grid MakeToggleRow(string label, Ml4wToggleSwitch toggle, out TextBlock lbl)
    {
        var g = new Grid { Margin = new Thickness(2, 4, 2, 4), Cursor = Cursors.Hand };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        lbl = Ml4wUiHelpers.MakeText(label, 11.5, Ml4wPalette.Brush(pal.TextMuted), FontWeights.Medium);
        lbl.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(lbl, 0);
        Grid.SetColumn(toggle, 1);
        g.Children.Add(lbl);
        g.Children.Add(toggle);
        return g;
    }

    StackPanel MakeMetricBar(string name, out TextBlock valLbl, out Border fillBd)
    {
        var sp = new StackPanel { Orientation = Orientation.Vertical, Margin = new Thickness(2, 2, 2, 5) };
        var top = new Grid();
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var nLbl = Ml4wUiHelpers.MakeText(name, 10.5, Ml4wPalette.Brush(pal.TextMuted), FontWeights.SemiBold);
        valLbl = Ml4wUiHelpers.MakeText("0%", 10.5, Ml4wPalette.Brush(pal.Text), FontWeights.SemiBold);
        Grid.SetColumn(nLbl, 0);
        Grid.SetColumn(valLbl, 1);
        top.Children.Add(nLbl);
        top.Children.Add(valLbl);

        var track = new Border
        {
            Height = 4,
            CornerRadius = new CornerRadius(2),
            Margin = new Thickness(0, 3, 0, 0),
            Background = Ml4wPalette.Brush(pal.BgControl, 0.9)
        };
        fillBd = new Border
        {
            Height = 4,
            Width = 8,
            CornerRadius = new CornerRadius(2),
            HorizontalAlignment = HorizontalAlignment.Left,
            Background = Ml4wPalette.Brush(pal.Accent)
        };
        track.Child = fillBd;
        sp.Children.Add(top);
        sp.Children.Add(track);
        return sp;
    }

    public void SyncToggles()
    {
        swBlueLight.IsChecked = actions.GetBlueLightFilter();
        swBlur.IsChecked = actions.GetBlur();
        swTransBorder.IsChecked = actions.GetTransparentBorder();
        swTopBar.IsChecked = actions.GetShowTopBar();
        swBarAuto.IsChecked = actions.GetBarAutohide();
        swDock.IsChecked = actions.GetShowDock();
        swDockSmart.IsChecked = actions.GetDockSmartHide();
        swDockAuto.IsChecked = actions.GetDockAutohide();
        swHyprGaps.IsChecked = actions.GetHyprGaps();
        swHyprTile.IsChecked = actions.GetHyprAutoTile();
        if (!outerGapSlider.IsDragging)
        {
            int og = actions.GetHyprOuterGap();
            outerGapSlider.Value = og;
            lblOuterGapVal.Text = og.ToString() + " px";
        }
        if (!innerGapSlider.IsDragging)
        {
            int ig = actions.GetHyprInnerGap();
            innerGapSlider.Value = ig;
            lblInnerGapVal.Text = ig.ToString() + " px";
        }
        lblWsTransVal.Text = FormatWsTransitionLabel(actions.GetWsTransition());
        swBarCompact.IsChecked = actions.GetBarCompact();
        swPauseWp.IsChecked = actions.IsWallpaperPaused();
        swHideTaskbar.IsChecked = actions.IsHideTaskbarEnabled();
        swWinKey.IsChecked = actions.IsWinKeyEnabled();
        swAppBar.IsChecked = actions.IsAppBarEnabled();
        if (!opacitySlider.IsDragging)
        {
            double op = actions.GetOpacity();
            opacitySlider.Value = op;
            lblOpacityPct.Text = ((int)Math.Round(op * 100.0)).ToString() + "%";
        }
        if (pal != null) lblThemeValue.Text = pal.Name;
    }

    public void RefreshLiveState(WinPerformanceMonitor perf, CaelestiaMediaSnapshot media)
    {
        if (audio != null)
        {
            if ((DateTime.UtcNow - lastDeviceRefreshUtc).TotalSeconds >= 4.0)
            {
                lastDeviceRefreshUtc = DateTime.UtcNow;
                List<WinAudioDeviceInfo> devs = audio.ListOutputDevices();
                var sigBuilder = new System.Text.StringBuilder();
                var ddItems = new List<KeyValuePair<string, string>>();
                string activeId = "";
                for (int i = 0; i < devs.Count; i++)
                {
                    ddItems.Add(new KeyValuePair<string, string>(devs[i].Id, devs[i].Name));
                    if (devs[i].IsDefault) activeId = devs[i].Id;
                    sigBuilder.Append(devs[i].Id).Append('|').Append(devs[i].IsDefault ? '1' : '0').Append(';');
                }
                string sig = sigBuilder.ToString();
                if (!string.Equals(sig, lastDeviceSig, StringComparison.Ordinal))
                {
                    lastDeviceSig = sig;
                    ddAudioDevice.SetItems(ddItems, activeId);
                }
            }

            float spkV, micV;
            bool spkM, micM;
            if (audio.GetSpeaker(out spkV, out spkM))
            {
                if (!spkSlider.IsDragging) spkSlider.Value = spkV;
                string ic = spkM || spkV < 0.01f ? "volume_mute" : (spkV < 0.45f ? "volume_low" : "volume_high");
                spkMuteBtn.Child = Ml4wIcons.MakeIcon(ic, Ml4wPalette.Brush(spkM ? pal.Error : pal.Text), 13);
            }
            if (audio.GetMic(out micV, out micM))
            {
                if (!micSlider.IsDragging) micSlider.Value = micV;
                micMuteBtn.Child = Ml4wIcons.MakeIcon(micM ? "mic_off" : "mic", Ml4wPalette.Brush(micM ? pal.Error : pal.Text), 13);
            }
        }

        if (brightness != null && brightness.Supported)
        {
            briSliderRow.Visibility = Visibility.Visible;
            if (!briSlider.IsDragging)
            {
                int b = brightness.GetBrightness();
                briSlider.Value = b;
                lblBriPct.Text = b.ToString() + "%";
            }
        }
        else
        {
            briSliderRow.Visibility = Visibility.Collapsed;
        }

        if (media != null && media.Active)
        {
            mediaStrip.Visibility = Visibility.Visible;
            lblMediaTitle.Text = string.IsNullOrEmpty(media.Title) ? "Playing Media" : media.Title;
            lblMediaArtist.Text = media.Artist ?? "";
            mediaPlayBtn.Child = Ml4wIcons.MakeIcon(media.Playing ? "pause" : "play", Ml4wPalette.Brush(pal.Accent), 11);
        }
        else
        {
            mediaStrip.Visibility = Visibility.Collapsed;
        }

        if (perf != null)
        {
            lblCpuMetric.Text = Math.Round(perf.CpuPct).ToString() + "%";
            cpuBarFill.Width = Math.Max(4.0, (Math.Max(0, Math.Min(100, perf.CpuPct)) / 100.0) * 264.0);
            lblRamMetric.Text = perf.MemUsedGb.ToString("0.0") + " / " + perf.MemTotalGb.ToString("0.0") + " GB (" + Math.Round(perf.MemPct) + "%)";
            ramBarFill.Width = Math.Max(4.0, (Math.Max(0, Math.Min(100, perf.MemPct)) / 100.0) * 264.0);
            lblDiskMetric.Text = Math.Round(perf.DiskPrimaryPct).ToString() + "%";
            diskBarFill.Width = Math.Max(4.0, (Math.Max(0, Math.Min(100, perf.DiskPrimaryPct)) / 100.0) * 264.0);
            lblNetMetric.Text = perf.NetConnected
                ? (perf.IsWifi && !string.IsNullOrEmpty(perf.WifiSsid) ? "Wi-Fi: " + perf.WifiSsid : perf.NetAdapter) + " (" + perf.NetIp + ")"
                : "Network: Offline";
        }
        SyncToggles();
    }

    public void ApplyVisualStyle(Ml4wPalette p, double op, bool bl, bool tb)
    {
        pal = p;
        opacity = op;
        blur = bl;
        transparentBorder = tb;

        Background = Ml4wPalette.MakePanelBackground(p, op, bl);
        BorderBrush = Ml4wPalette.MakePanelBorder(p, op, tb);
        Effect = Ml4wPalette.MakePanelShadow(p, bl);

        ApplyIconTile(btnContrast, "contrast", p.Text);
        ApplyIconTile(btnPalette, "palette", p.Text);
        ApplyIconTile(btnCamera, "camera", p.Text);
        ApplyPillBtn(btnKeybinds, p);
        ApplyPillBtn(btnWelcome, p);
        ApplyPillBtn(btnSettings, p);
        ApplyPillBtn(btnHyprMod, p);
        ApplyPillBtn(btnRetileNow, p);
        ApplyPillBtn(disableShellBtn, p);

        secSound.ApplyPalette(p);
        secBrightness.ApplyPalette(p);
        secAppearance.ApplyPalette(p);
        secHyprland.ApplyPalette(p);
        secWidgets.ApplyPalette(p);
        secSystem.ApplyPalette(p);

        ddAudioDevice.ApplyPalette(p);
        spkSlider.ApplyPalette(p);
        micSlider.ApplyPalette(p);
        briSlider.ApplyPalette(p);
        opacitySlider.ApplyPalette(p);
        outerGapSlider.ApplyPalette(p);
        innerGapSlider.ApplyPalette(p);

        ApplyIconTile(spkMuteBtn, "volume_high", p.Text);
        ApplyIconTile(micMuteBtn, "mic", p.Text);
        ApplyIconTile(mediaPrevBtn, "prev", p.Text);
        ApplyIconTile(mediaPlayBtn, "play", p.Accent);
        ApplyIconTile(mediaNextBtn, "next", p.Text);
        ApplyIconTile(wpPickerBtn, "wallpaper", p.Text);
        ApplyIconTile(wpRandomBtn, "random", p.Text);
        ApplyIconTile(wpReloadBtn, "refresh", p.Text);
        ApplyIconTile(themeCycleBtn, "settings", p.Text);
        ApplyIconTile(wsTransCycleBtn, "sparkles", p.Accent);

        mediaStrip.Background = Ml4wPalette.Brush(p.BgControl, 0.85);
        mediaStrip.BorderBrush = Ml4wPalette.Brush(p.Border, 0.35);
        lblMediaTitle.Foreground = Ml4wPalette.Brush(p.Text);
        lblMediaArtist.Foreground = Ml4wPalette.Brush(p.TextMuted);

        lblBriPct.Foreground = Ml4wPalette.Brush(p.TextMuted);
        lblBlueLight.Foreground = Ml4wPalette.Brush(p.TextMuted);
        lblWpRow.Foreground = Ml4wPalette.Brush(p.TextMuted);
        lblThemeRow.Foreground = Ml4wPalette.Brush(p.TextMuted);
        lblThemeValue.Foreground = Ml4wPalette.Brush(p.Accent);
        lblThemeValue.Text = p.Name;
        lblOpacityRow.Foreground = Ml4wPalette.Brush(p.TextMuted);
        lblOpacityPct.Foreground = Ml4wPalette.Brush(p.Text);
        lblBlurRow.Foreground = Ml4wPalette.Brush(p.TextMuted);
        lblTransBorderRow.Foreground = Ml4wPalette.Brush(p.TextMuted);
        lblHyprGaps.Foreground = Ml4wPalette.Brush(p.TextMuted);
        lblHyprTile.Foreground = Ml4wPalette.Brush(p.TextMuted);
        lblOuterGapRow.Foreground = Ml4wPalette.Brush(p.TextMuted);
        lblOuterGapVal.Foreground = Ml4wPalette.Brush(p.Text);
        lblInnerGapRow.Foreground = Ml4wPalette.Brush(p.TextMuted);
        lblInnerGapVal.Foreground = Ml4wPalette.Brush(p.Text);
        lblWsTransRow.Foreground = Ml4wPalette.Brush(p.TextMuted);
        lblWsTransVal.Foreground = Ml4wPalette.Brush(p.Accent);
        lblWsTransVal.Text = FormatWsTransitionLabel(actions.GetWsTransition());
        lblTopBar.Foreground = Ml4wPalette.Brush(p.TextMuted);
        lblBarAuto.Foreground = Ml4wPalette.Brush(p.TextMuted);
        lblDock.Foreground = Ml4wPalette.Brush(p.TextMuted);
        lblDockSmart.Foreground = Ml4wPalette.Brush(p.TextMuted);
        lblDockAuto.Foreground = Ml4wPalette.Brush(p.TextMuted);
        lblBarCompact.Foreground = Ml4wPalette.Brush(p.TextMuted);
        lblPauseWp.Foreground = Ml4wPalette.Brush(p.TextMuted);
        lblHideTaskbar.Foreground = Ml4wPalette.Brush(p.TextMuted);
        lblWinKey.Foreground = Ml4wPalette.Brush(p.TextMuted);
        lblAppBar.Foreground = Ml4wPalette.Brush(p.TextMuted);
        lblCpuMetric.Foreground = Ml4wPalette.Brush(p.Text);
        lblRamMetric.Foreground = Ml4wPalette.Brush(p.Text);
        lblDiskMetric.Foreground = Ml4wPalette.Brush(p.Text);
        lblNetMetric.Foreground = Ml4wPalette.Brush(p.TextMuted);
        cpuBarFill.Background = Ml4wPalette.Brush(p.Accent);
        ramBarFill.Background = Ml4wPalette.Brush(p.Accent);
        diskBarFill.Background = Ml4wPalette.Brush(p.Accent);

        swBlueLight.ApplyPalette(p);
        swBlur.ApplyPalette(p);
        swTransBorder.ApplyPalette(p);
        swHyprGaps.ApplyPalette(p);
        swHyprTile.ApplyPalette(p);
        swTopBar.ApplyPalette(p);
        swBarAuto.ApplyPalette(p);
        swDock.ApplyPalette(p);
        swDockSmart.ApplyPalette(p);
        swDockAuto.ApplyPalette(p);
        swBarCompact.ApplyPalette(p);
        swPauseWp.ApplyPalette(p);
        swHideTaskbar.ApplyPalette(p);
        swWinKey.ApplyPalette(p);
        swAppBar.ApplyPalette(p);

        string[] pIcons = { "lock", "sleep", "logout", "reboot", "shutdown" };
        for (int i = 0; i < 5; i++)
            ApplyIconTile(powerBtns[i], pIcons[i], i == 4 ? p.Error : p.Text);
    }

    static void ApplyIconTile(Border bd, string iconName, Color fg)
    {
        if (bd == null) return;
        bd.Child = Ml4wIcons.MakeIcon(iconName, Ml4wPalette.Brush(fg), bd.Width > 30 ? 15 : 13);
    }

    static void ApplyPillBtn(Border bd, Ml4wPalette p)
    {
        if (bd == null) return;
        bd.Background = Ml4wPalette.Brush(p.BgControl, 0.72);
        bd.BorderBrush = Ml4wPalette.Brush(p.Border, 0.48);
        var tb = bd.Child as TextBlock;
        if (tb != null) tb.Foreground = Ml4wPalette.Brush(p.Text);
    }

    static string FormatWsTransitionLabel(string id)
    {
        string k = (id ?? "slide").Trim().ToLowerInvariant();
        if (k == "slidevert") return "Vertical";
        if (k == "zoom") return "Zoom";
        if (k == "fade") return "Fade";
        if (k == "off") return "Off";
        return "Slide";
    }
}
#endif
