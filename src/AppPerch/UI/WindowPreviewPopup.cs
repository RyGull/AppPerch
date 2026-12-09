using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using AppPerch.Models;
using AppPerch.Native;
using AppPerch.Services;

namespace AppPerch.UI;

/// <summary>
/// Live window thumbnails (DWM) above a running app's icon. DWM thumbnails can't composite into
/// layered windows, so this is a normal (non-layered) popup window.
/// </summary>
public sealed class WindowPreviewPopup : Window
{
    private const double MaxThumbW = 220, MaxThumbH = 140;

    private IntPtr _hwnd;
    private readonly List<(IntPtr thumb, FrameworkElement host, AppWindow win)> _thumbs = new();
    private readonly StackPanel _panel = new();
    private Action<AppWindow>? _onActivate, _onClose;
    private List<IntPtr> _shownHandles = new();
    private NativeMethods.RECT _anchor;
    private DockEdge _edge;
    private MonitorInfo? _monitor;

    public bool IsShowing { get; private set; }
    public DockEntry? Owner_ { get; private set; }
    public IntPtr Handle => _hwnd;

    public WindowPreviewPopup()
    {
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        AllowsTransparency = false;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        SizeToContent = SizeToContent.WidthAndHeight;
        Left = -32000;
        Top = -32000;
        Title = "AppPerch Preview";
        Content = new Border { Padding = new Thickness(8), Child = _panel };
        SourceInitialized += (_, _) =>
        {
            _hwnd = new WindowInteropHelper(this).Handle;
            long ex = NativeMethods.GetWindowLong(_hwnd, NativeMethods.GWL_EXSTYLE);
            NativeMethods.SetWindowLong(_hwnd, NativeMethods.GWL_EXSTYLE,
                ex | NativeMethods.WS_EX_TOOLWINDOW | NativeMethods.WS_EX_NOACTIVATE);
            HwndSource.FromHwnd(_hwnd)?.AddHook((IntPtr h, int msg, IntPtr w, IntPtr l, ref bool handled) =>
            {
                if (msg == NativeMethods.WM_MOUSEACTIVATE)
                {
                    handled = true;
                    return new IntPtr(NativeMethods.MA_NOACTIVATE);
                }
                return IntPtr.Zero;
            });
            if (SystemTheme.IsWindows11)
            {
                int round = NativeMethods.DWMWCP_ROUND;
                NativeMethods.DwmSetWindowAttribute(_hwnd, NativeMethods.DWMWA_WINDOW_CORNER_PREFERENCE, ref round, sizeof(int));
            }
        };
        SizeChanged += (_, _) =>
        {
            if (IsShowing) Dispatcher.BeginInvoke(Reposition, DispatcherPriority.Render);
        };
    }

    public void EnsureCreated() => new WindowInteropHelper(this).EnsureHandle();

    public bool SameWindows(List<AppWindow> wins) => wins.Select(w => w.Handle).SequenceEqual(_shownHandles);

    public bool ContainsScreenPoint(int x, int y)
    {
        if (!IsShowing || _hwnd == IntPtr.Zero) return false;
        NativeMethods.GetWindowRect(_hwnd, out var r);
        // Include the gap between the dock icon and the popup so moving onto it doesn't dismiss it.
        int pad = 16;
        return x >= r.Left - pad && x < r.Right + pad && y >= r.Top - pad && y < r.Bottom + pad;
    }

    public void ShowPreviews(DockEntry owner, List<AppWindow> windows, NativeMethods.RECT anchorPx, DockEdge edge,
        MonitorInfo monitor, DockTheme theme, Action<AppWindow> onActivate, Action<AppWindow> onClose)
    {
        UnregisterAll();
        Owner_ = owner;
        _onActivate = onActivate;
        _onClose = onClose;
        _anchor = anchorPx;
        _edge = edge;
        _monitor = monitor;
        _shownHandles = windows.Select(w => w.Handle).ToList();

        bool dark = theme.IsDark;
        Background = new SolidColorBrush(dark ? Color.FromRgb(0x26, 0x26, 0x28) : Color.FromRgb(0xF6, 0xF6, 0xF6));
        if (_hwnd != IntPtr.Zero)
        {
            int d = dark ? 1 : 0;
            NativeMethods.DwmSetWindowAttribute(_hwnd, NativeMethods.DWMWA_USE_IMMERSIVE_DARK_MODE, ref d, sizeof(int));
        }
        var fg = new SolidColorBrush(dark ? Colors.White : Color.FromRgb(0x1A, 0x1A, 0x1A));
        var hover = new SolidColorBrush(dark ? Color.FromArgb(0x30, 255, 255, 255) : Color.FromArgb(0x20, 0, 0, 0));

        _panel.Orientation = edge is DockEdge.Left or DockEdge.Right ? Orientation.Vertical : Orientation.Horizontal;
        _panel.Children.Clear();

        foreach (var w in windows.Take(8))
        {
            var size = ThumbSize(w);
            var host = new Border { Width = size.Width, Height = size.Height, Background = Brushes.Transparent };
            var title = new TextBlock
            {
                Text = string.IsNullOrWhiteSpace(w.Title) ? owner.Item.DisplayName : w.Title,
                Foreground = fg,
                FontSize = 12,
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(2, 0, 6, 0),
            };
            var close = new Button
            {
                Content = "✕",
                Width = 22,
                Height = 22,
                Padding = new Thickness(0),
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                Foreground = fg,
                Cursor = Cursors.Hand,
                ToolTip = "Close window",
            };
            var win = w;
            close.Click += (_, e) =>
            {
                e.Handled = true;
                _onClose?.Invoke(win);
                var remaining = windows.Where(x => x.Handle != win.Handle).ToList();
                if (remaining.Count == 0) HidePreviews();
                else ShowPreviews(owner, remaining, _anchor, _edge, _monitor!, theme, _onActivate!, _onClose!);
            };

            var header = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
            DockPanel.SetDock(close, System.Windows.Controls.Dock.Right);
            header.Children.Add(close);
            header.Children.Add(title);

            var stack = new StackPanel();
            stack.Children.Add(header);
            stack.Children.Add(host);
            var card = new Border
            {
                Child = stack,
                Padding = new Thickness(8),
                Margin = new Thickness(3),
                CornerRadius = new CornerRadius(8),
                Background = Brushes.Transparent,
                Width = Math.Max(size.Width + 16, 140),
                Cursor = Cursors.Hand,
            };
            card.MouseEnter += (_, _) => card.Background = hover;
            card.MouseLeave += (_, _) => card.Background = Brushes.Transparent;
            card.MouseLeftButtonUp += (_, _) => _onActivate?.Invoke(win);
            _panel.Children.Add(card);
            _thumbs.Add((IntPtr.Zero, host, w));
        }

        if (!IsVisible) Show();
        IsShowing = true;
        UpdateLayout();
        Reposition();
        Dispatcher.BeginInvoke(RegisterThumbnails, DispatcherPriority.Loaded);
    }

    private Size ThumbSize(AppWindow w)
    {
        var r = NativeMethods.GetVisibleWindowRect(w.Handle);
        double sw = Math.Max(1, r.Width), sh = Math.Max(1, r.Height);
        if (w.IsMinimized || r.Width <= 0 || r.Height <= 0) { sw = 16; sh = 10; }
        double k = Math.Min(MaxThumbW / sw, MaxThumbH / sh);
        return new Size(Math.Max(80, sw * k), Math.Max(50, sh * k));
    }

    private void RegisterThumbnails()
    {
        if (!IsShowing || _hwnd == IntPtr.Zero) return;
        double s = VisualTreeHelper.GetDpi(this).DpiScaleX;
        for (int i = 0; i < _thumbs.Count; i++)
        {
            var (thumb, host, win) = _thumbs[i];
            if (thumb == IntPtr.Zero && NativeMethods.DwmRegisterThumbnail(_hwnd, win.Handle, out thumb) != 0) continue;

            var origin = host.TransformToAncestor(this).Transform(new Point(0, 0));
            int x = (int)Math.Round(origin.X * s), y = (int)Math.Round(origin.Y * s);
            int w = (int)Math.Round(host.ActualWidth * s), h = (int)Math.Round(host.ActualHeight * s);

            // Letterbox inside the host keeping the source aspect ratio.
            if (NativeMethods.DwmQueryThumbnailSourceSize(thumb, out var src) == 0 && src.cx > 0 && src.cy > 0)
            {
                double k = Math.Min((double)w / src.cx, (double)h / src.cy);
                int tw = (int)(src.cx * k), th = (int)(src.cy * k);
                x += (w - tw) / 2;
                y += (h - th) / 2;
                w = tw;
                h = th;
            }

            var props = new NativeMethods.DWM_THUMBNAIL_PROPERTIES
            {
                dwFlags = NativeMethods.DWM_TNP_RECTDESTINATION | NativeMethods.DWM_TNP_VISIBLE | NativeMethods.DWM_TNP_OPACITY | NativeMethods.DWM_TNP_SOURCECLIENTAREAONLY,
                rcDestination = new NativeMethods.RECT(x, y, x + w, y + h),
                opacity = 255,
                fVisible = true,
                fSourceClientAreaOnly = false,
            };
            NativeMethods.DwmUpdateThumbnailProperties(thumb, ref props);
            _thumbs[i] = (thumb, host, win);
        }
    }

    private void Reposition()
    {
        if (_hwnd == IntPtr.Zero || _monitor == null) return;
        double s = VisualTreeHelper.GetDpi(this).DpiScaleX;
        int w = (int)Math.Ceiling(ActualWidth * s), h = (int)Math.Ceiling(ActualHeight * s);
        int cx = (_anchor.Left + _anchor.Right) / 2, cy = (_anchor.Top + _anchor.Bottom) / 2;
        int gap = (int)(10 * s);
        int x, y;
        switch (_edge)
        {
            case DockEdge.Top: x = cx - w / 2; y = _anchor.Bottom + gap; break;
            case DockEdge.Left: x = _anchor.Right + gap; y = cy - h / 2; break;
            case DockEdge.Right: x = _anchor.Left - gap - w; y = cy - h / 2; break;
            default: x = cx - w / 2; y = _anchor.Top - gap - h; break;
        }
        var b = _monitor.Bounds;
        x = Math.Clamp(x, b.Left + 4, Math.Max(b.Left + 4, b.Right - w - 4));
        y = Math.Clamp(y, b.Top + 4, Math.Max(b.Top + 4, b.Bottom - h - 4));
        NativeMethods.SetWindowPos(_hwnd, NativeMethods.HWND_TOPMOST, x, y, 0, 0,
            NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_SHOWWINDOW);
        RegisterThumbnails();
    }

    public void HidePreviews()
    {
        if (!IsShowing) return;
        IsShowing = false;
        Owner_ = null;
        _shownHandles.Clear();
        UnregisterAll();
        _panel.Children.Clear();
        Hide();
    }

    private void UnregisterAll()
    {
        foreach (var (thumb, _, _) in _thumbs)
            if (thumb != IntPtr.Zero) NativeMethods.DwmUnregisterThumbnail(thumb);
        _thumbs.Clear();
    }

    protected override void OnClosed(EventArgs e)
    {
        UnregisterAll();
        base.OnClosed(e);
    }
}
