// Click-through warm amber Blue Light Filter overlay for ML4W Shell.
// Strictly C# 5 compatible (.NET Framework 4.x csc.exe).

#if HAS_WPF_VIDEO
using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;

sealed class Ml4wBlueLightOverlay : Window, IDisposable
{
    [DllImport("user32.dll")] static extern int GetWindowLong(IntPtr h, int idx);
    [DllImport("user32.dll")] static extern int SetWindowLong(IntPtr h, int idx, int val);

    const int GWL_EXSTYLE = -20;
    const int WS_EX_TRANSPARENT = 0x00000020;
    const int WS_EX_TOOLWINDOW = 0x00000080;
    const int WS_EX_LAYERED = 0x00080000;
    const int WS_EX_NOACTIVATE = 0x08000000;

    IntPtr hwnd = IntPtr.Zero;
    bool disposed;

    public Ml4wBlueLightOverlay()
    {
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = new SolidColorBrush(Color.FromArgb(46, 255, 148, 40));
        Topmost = true;
        ShowInTaskbar = false;
        ShowActivated = false;
        ResizeMode = ResizeMode.NoResize;
        IsHitTestVisible = false;
        SourceInitialized += OnSourceInitialized;
    }

    void OnSourceInitialized(object sender, EventArgs e)
    {
        hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd != IntPtr.Zero)
        {
            int ex = GetWindowLong(hwnd, GWL_EXSTYLE);
            ex |= WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE | WS_EX_TRANSPARENT | WS_EX_LAYERED;
            SetWindowLong(hwnd, GWL_EXSTYLE, ex);
        }
        SyncBounds();
    }

    public void SyncBounds()
    {
        if (disposed) return;
        var scr = System.Windows.Forms.Screen.PrimaryScreen;
        if (scr == null) return;
        var b = scr.Bounds;
        double sx = 1.0, sy = 1.0;
        var src = PresentationSource.FromVisual(this);
        if (src != null && src.CompositionTarget != null)
        {
            Matrix m = src.CompositionTarget.TransformFromDevice;
            sx = m.M11;
            sy = m.M22;
        }
        Left = b.Left * sx;
        Top = b.Top * sy;
        Width = b.Width * sx;
        Height = b.Height * sy;
    }

    public void SetEnabled(bool enabled)
    {
        if (disposed) return;
        if (enabled)
        {
            if (!IsVisible) Show();
            SyncBounds();
        }
        else
        {
            if (IsVisible) Hide();
        }
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        try { Close(); } catch { }
    }
}
#endif
