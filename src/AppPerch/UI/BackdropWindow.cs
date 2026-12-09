using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using AppPerch.Models;
using AppPerch.Native;
using AppPerch.Services;

namespace AppPerch.UI;

/// <summary>
/// A borderless, non-layered window sized exactly to the dock shelf that carries the
/// DWM blur/acrylic/mica material. It lives directly beneath the (layered, transparent)
/// icon window, because a blur applied to the icon window would cover its whole rect,
/// including the transparent zoom headroom.
/// </summary>
public sealed class BackdropWindow : Window
{
    private IntPtr _hwnd;
    private BackdropStyle _style = BackdropStyle.None;
    private Color _tint;
    private bool _dark;
    private int _radiusPx;
    private NativeMethods.RECT _lastRect;

    public IntPtr Handle => _hwnd;

    public BackdropWindow()
    {
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        ShowActivated = false;
        AllowsTransparency = false;
        Background = Brushes.Transparent;
        Topmost = true;
        Width = 10;
        Height = 10;
        Left = -32000;
        Top = -32000;
        Title = "AppPerch Backdrop";
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        _hwnd = new WindowInteropHelper(this).Handle;
        var src = HwndSource.FromHwnd(_hwnd);
        if (src?.CompositionTarget != null) src.CompositionTarget.BackgroundColor = Colors.Transparent;
        src?.AddHook(WndProc);

        long ex = NativeMethods.GetWindowLong(_hwnd, NativeMethods.GWL_EXSTYLE);
        ex |= NativeMethods.WS_EX_TOOLWINDOW | NativeMethods.WS_EX_NOACTIVATE;
        ex &= ~NativeMethods.WS_EX_APPWINDOW;
        NativeMethods.SetWindowLong(_hwnd, NativeMethods.GWL_EXSTYLE, ex);

        int one = 1;
        NativeMethods.DwmSetWindowAttribute(_hwnd, NativeMethods.DWMWA_EXCLUDED_FROM_PEEK, ref one, sizeof(int));
        NativeMethods.DwmSetWindowAttribute(_hwnd, NativeMethods.DWMWA_TRANSITIONS_FORCEDISABLED, ref one, sizeof(int));
        ApplyMaterial();
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == NativeMethods.WM_MOUSEACTIVATE)
        {
            handled = true;
            return new IntPtr(NativeMethods.MA_NOACTIVATE);
        }
        return IntPtr.Zero;
    }

    /// <summary>Whether the material will be drawn by DWM (true) or the dock must draw the fill itself.</summary>
    public static bool IsDwmStyle(BackdropStyle s) => s is BackdropStyle.Acrylic or BackdropStyle.Mica or BackdropStyle.Blur;

    /// <summary>Corner radius DWM will actually draw on Windows 11 (system-defined, ~8px).</summary>
    public static double EffectiveRadius(DockTheme theme) =>
        IsDwmStyle(theme.Backdrop) && SystemTheme.IsWindows11 ? Math.Min(theme.CornerRadius, 8) : theme.CornerRadius;

    public void Configure(DockTheme theme, double scale)
    {
        _style = theme.Backdrop;
        _tint = theme.Bg;
        _dark = theme.IsDark;
        _radiusPx = (int)Math.Round(theme.CornerRadius * scale);
        if (_hwnd != IntPtr.Zero) ApplyMaterial();
    }

    private void ApplyMaterial()
    {
        int dark = _dark ? 1 : 0;
        NativeMethods.DwmSetWindowAttribute(_hwnd, NativeMethods.DWMWA_USE_IMMERSIVE_DARK_MODE, ref dark, sizeof(int));

        // Reset both mechanisms, then enable the one we want.
        SetAccent(NativeMethods.AccentState.ACCENT_DISABLED, 0);
        if (SystemTheme.SupportsSystemBackdrop)
        {
            int none = NativeMethods.DWMSBT_NONE;
            NativeMethods.DwmSetWindowAttribute(_hwnd, NativeMethods.DWMWA_SYSTEMBACKDROP_TYPE, ref none, sizeof(int));
        }

        var margins = new NativeMethods.MARGINS { Left = -1, Right = -1, Top = -1, Bottom = -1 };
        NativeMethods.DwmExtendFrameIntoClientArea(_hwnd, ref margins);

        // Tint: accent policy colour is AABBGGRR. Alpha 0 makes the blur invisible, so floor at 1.
        byte a = Math.Max((byte)1, _tint.A);
        uint abgr = ((uint)a << 24) | ((uint)_tint.B << 16) | ((uint)_tint.G << 8) | _tint.R;

        switch (_style)
        {
            case BackdropStyle.Mica when SystemTheme.SupportsSystemBackdrop:
            {
                int mica = NativeMethods.DWMSBT_MAINWINDOW;
                NativeMethods.DwmSetWindowAttribute(_hwnd, NativeMethods.DWMWA_SYSTEMBACKDROP_TYPE, ref mica, sizeof(int));
                Background = new SolidColorBrush(_tint);
                break;
            }
            case BackdropStyle.Mica:
            case BackdropStyle.Acrylic:
                SetAccent(NativeMethods.AccentState.ACCENT_ENABLE_ACRYLICBLURBEHIND, abgr);
                Background = Brushes.Transparent;
                break;
            case BackdropStyle.Blur:
                SetAccent(NativeMethods.AccentState.ACCENT_ENABLE_BLURBEHIND, abgr);
                Background = new SolidColorBrush(_tint);
                break;
        }

        if (SystemTheme.IsWindows11)
        {
            int pref = _radiusPx <= 1 ? NativeMethods.DWMWCP_DONOTROUND
                : _radiusPx <= 5 ? NativeMethods.DWMWCP_ROUNDSMALL : NativeMethods.DWMWCP_ROUND;
            NativeMethods.DwmSetWindowAttribute(_hwnd, NativeMethods.DWMWA_WINDOW_CORNER_PREFERENCE, ref pref, sizeof(int));
            // Hide DWM's 1px window border: the dock draws its own themed border.
            int noBorder = unchecked((int)0xFFFFFFFE); // DWMWA_COLOR_NONE
            NativeMethods.DwmSetWindowAttribute(_hwnd, NativeMethods.DWMWA_BORDER_COLOR, ref noBorder, sizeof(int));
        }
        _lastRect = default;
    }

    private void SetAccent(NativeMethods.AccentState state, uint abgr)
    {
        var accent = new NativeMethods.AccentPolicy
        {
            AccentState = state,
            AccentFlags = state == NativeMethods.AccentState.ACCENT_DISABLED ? 0 : 2,
            GradientColor = abgr,
        };
        int size = Marshal.SizeOf(accent);
        IntPtr ptr = Marshal.AllocHGlobal(size);
        try
        {
            Marshal.StructureToPtr(accent, ptr, false);
            var data = new NativeMethods.WindowCompositionAttributeData { Attribute = 19, Data = ptr, SizeOfData = size };
            NativeMethods.SetWindowCompositionAttribute(_hwnd, ref data);
        }
        finally
        {
            Marshal.FreeHGlobal(ptr);
        }
    }

    /// <summary>Re-inserts the backdrop directly beneath the dock after the dock's z-order changed.</summary>
    public void Restack(IntPtr dock, bool topmost)
    {
        if (_hwnd == IntPtr.Zero || !NativeMethods.IsWindowVisible(_hwnd)) return;
        // Leaving the topmost band needs an explicit NOTOPMOST first; then slot in under the dock.
        if (!topmost)
            NativeMethods.SetWindowPos(_hwnd, NativeMethods.HWND_NOTOPMOST, 0, 0, 0, 0,
                NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE);
        NativeMethods.SetWindowPos(_hwnd, dock, 0, 0, 0, 0,
            NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_NOOWNERZORDER);
    }

    /// <summary>Moves the backdrop to a screen rect (physical px) directly beneath <paramref name="above"/>.</summary>
    public void Place(NativeMethods.RECT r, IntPtr above, bool visible)
    {
        if (_hwnd == IntPtr.Zero) return;
        if (!visible || r.Width <= 0 || r.Height <= 0)
        {
            if (NativeMethods.IsWindowVisible(_hwnd)) NativeMethods.ShowWindow(_hwnd, NativeMethods.SW_HIDE);
            _lastRect = default;
            return;
        }

        if (r.Left == _lastRect.Left && r.Top == _lastRect.Top && r.Right == _lastRect.Right && r.Bottom == _lastRect.Bottom && NativeMethods.IsWindowVisible(_hwnd))
            return;
        bool sizeChanged = r.Width != _lastRect.Width || r.Height != _lastRect.Height;
        NativeMethods.SetWindowPos(_hwnd, above, r.Left, r.Top, r.Width, r.Height,
            NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_SHOWWINDOW | NativeMethods.SWP_NOOWNERZORDER);

        // Windows 10 has no DWM corner rounding: clip with a region.
        if (sizeChanged && !SystemTheme.IsWindows11 && _radiusPx > 1)
        {
            IntPtr rgn = NativeMethods.CreateRoundRectRgn(0, 0, r.Width + 1, r.Height + 1, _radiusPx * 2, _radiusPx * 2);
            NativeMethods.SetWindowRgn(_hwnd, rgn, true); // system owns rgn afterwards
        }
        _lastRect = r;
    }
}
