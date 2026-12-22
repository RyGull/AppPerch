using System;
using System.Linq;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Threading;
using AppPerch.Models;
using AppPerch.Native;
using AppPerch.Widgets;

namespace AppPerch.UI;

/// <summary>
/// The large hover panel for a widget. A separate window, so the panel isn't limited to the dock window's
/// headroom or length: it sits beside the hovered icon on any edge and stays on the dock's monitor.
/// Never activated, so it can't take focus from the foreground app. Panels without controls are
/// click-through (WS_EX_TRANSPARENT); a panel with controls (now playing) takes the mouse and reports
/// clicks and slider drags through <see cref="ControlUsed"/>.
/// </summary>
public sealed class WidgetPanelWindow : Window
{
    /// <summary>Room around the card for its shadow, in DIPs.</summary>
    private const double ShadowMargin = 14;

    private IntPtr _hwnd;
    private readonly PanelHost _host = new();
    private NativeMethods.RECT _anchor;
    private DockEdge _edge;
    private MonitorInfo? _monitor;

    public bool IsShowing { get; private set; }
    public DockEntry? Owner_ { get; private set; }
    public IntPtr Handle => _hwnd;
    public bool IsInteractive => _host.Panel?.IsInteractive == true;
    /// <summary>A slider is being dragged (the mouse is captured, so it may be outside the panel).</summary>
    public bool IsDragging => _host.Dragging != null;

    /// <summary>A control was clicked (value 0) or a slider moved (value = new fraction 0..1).</summary>
    public event Action<string, double>? ControlUsed;

    public WidgetPanelWindow()
    {
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        Focusable = false;
        SizeToContent = SizeToContent.WidthAndHeight;
        UseLayoutRounding = true;
        Left = -32000;
        Top = -32000;
        Title = "AppPerch Widget Panel";
        _host.Effect = new DropShadowEffect { BlurRadius = 18, ShadowDepth = 3, Direction = 270, Opacity = 0.35, Color = Colors.Black };
        Content = _host;
        _host.ControlUsed += (id, v) => ControlUsed?.Invoke(id, v);
        SourceInitialized += (_, _) =>
        {
            _hwnd = new WindowInteropHelper(this).Handle;
            long ex = NativeMethods.GetWindowLong(_hwnd, NativeMethods.GWL_EXSTYLE);
            NativeMethods.SetWindowLong(_hwnd, NativeMethods.GWL_EXSTYLE,
                ex | NativeMethods.WS_EX_TOOLWINDOW | NativeMethods.WS_EX_NOACTIVATE | NativeMethods.WS_EX_TRANSPARENT);
            int one = 1;
            NativeMethods.DwmSetWindowAttribute(_hwnd, NativeMethods.DWMWA_EXCLUDED_FROM_PEEK, ref one, sizeof(int));
            HwndSource.FromHwnd(_hwnd)?.AddHook((IntPtr h, int msg, IntPtr w, IntPtr l, ref bool handled) =>
            {
                if (msg == NativeMethods.WM_MOUSEACTIVATE)
                {
                    handled = true;
                    return new IntPtr(NativeMethods.MA_NOACTIVATE);
                }
                return IntPtr.Zero;
            });
        };
        // New content or a DPI change resizes the window; keep it anchored to the icon.
        SizeChanged += (_, _) =>
        {
            if (IsShowing) Dispatcher.BeginInvoke(Reposition, DispatcherPriority.Render);
        };
    }

    public void EnsureCreated() => new WindowInteropHelper(this).EnsureHandle();

    /// <summary>Sets what the panel shows. Call <see cref="Place"/> to show it.</summary>
    public void SetContent(DockEntry owner, WidgetPanel panel)
    {
        Owner_ = owner;
        bool wasInteractive = IsInteractive;
        _host.Set(panel);
        if (_hwnd != IntPtr.Zero && (wasInteractive != panel.IsInteractive || !IsShowing))
        {
            long ex = NativeMethods.GetWindowLong(_hwnd, NativeMethods.GWL_EXSTYLE);
            ex = panel.IsInteractive ? ex & ~NativeMethods.WS_EX_TRANSPARENT : ex | NativeMethods.WS_EX_TRANSPARENT;
            NativeMethods.SetWindowLong(_hwnd, NativeMethods.GWL_EXSTYLE, ex);
        }
        IsHitTestVisible = panel.IsInteractive;
    }

    /// <summary>The cursor is on the panel or within <paramref name="padDips"/> of it (the gap to the icon).</summary>
    public bool ContainsCursor(double padDips)
    {
        if (!IsShowing || _hwnd == IntPtr.Zero || _host.Panel == null || !NativeMethods.GetCursorPos(out var pt)) return false;
        NativeMethods.GetWindowRect(_hwnd, out var r);
        double s = VisualTreeHelper.GetDpi(this).DpiScaleX;
        int inset = (int)Math.Round((ShadowMargin - padDips) * s);
        return pt.X >= r.Left + inset && pt.X < r.Right - inset && pt.Y >= r.Top + inset && pt.Y < r.Bottom - inset;
    }

    /// <summary>Shows the panel beside the icon at <paramref name="anchorPx"/> (screen px), or moves it there.</summary>
    public void Place(NativeMethods.RECT anchorPx, DockEdge edge, MonitorInfo monitor)
    {
        bool moved = !IsShowing || anchorPx.Left != _anchor.Left || anchorPx.Top != _anchor.Top
            || anchorPx.Right != _anchor.Right || anchorPx.Bottom != _anchor.Bottom || edge != _edge || monitor != _monitor;
        _anchor = anchorPx;
        _edge = edge;
        _monitor = monitor;
        if (!IsShowing)
        {
            IsShowing = true;
            Show();
        }
        if (moved) Reposition();
    }

    public void HidePanel()
    {
        if (!IsShowing) return;
        IsShowing = false;
        Owner_ = null;
        _host.EndDrag();
        Hide();
    }

    private void Reposition()
    {
        if (!IsShowing || _hwnd == IntPtr.Zero || _monitor == null) return;
        double s = VisualTreeHelper.GetDpi(this).DpiScaleX;
        int w = (int)Math.Ceiling(ActualWidth * s), h = (int)Math.Ceiling(ActualHeight * s);
        int m = (int)Math.Round(ShadowMargin * s);
        int cx = (_anchor.Left + _anchor.Right) / 2, cy = (_anchor.Top + _anchor.Bottom) / 2;
        int gap = (int)Math.Round(10 * s) - m; // the card, not the shadow margin, keeps 10 DIPs from the icon
        int x, y;
        switch (_edge)
        {
            case DockEdge.Top: x = cx - w / 2; y = _anchor.Bottom + gap; break;
            case DockEdge.Left: x = _anchor.Right + gap; y = cy - h / 2; break;
            case DockEdge.Right: x = _anchor.Left - gap - w; y = cy - h / 2; break;
            default: x = cx - w / 2; y = _anchor.Top - gap - h; break;
        }
        // Keep the card itself on the monitor; the transparent shadow margin may run off it.
        var b = _monitor.Bounds;
        x = Math.Clamp(x, b.Left + 4 - m, Math.Max(b.Left + 4 - m, b.Right - w - 4 + m));
        y = Math.Clamp(y, b.Top + 4 - m, Math.Max(b.Top + 4 - m, b.Bottom - h - 4 + m));
        NativeMethods.SetWindowPos(_hwnd, NativeMethods.HWND_TOPMOST, x, y, 0, 0,
            NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_SHOWWINDOW);
    }

    /// <summary>Draws the panel with room for the shadow around it, and runs its controls.</summary>
    private sealed class PanelHost : FrameworkElement
    {
        private string? _hover;

        public WidgetPanel? Panel { get; private set; }
        public string? Dragging { get; private set; }
        public event Action<string, double>? ControlUsed;

        public PanelHost()
        {
            Cursor = System.Windows.Input.Cursors.Arrow;
        }

        public void Set(WidgetPanel panel)
        {
            bool resized = Panel == null || Panel.Size != panel.Size;
            Panel = panel;
            if (resized) InvalidateMeasure();
            InvalidateVisual();
        }

        public void EndDrag()
        {
            Dragging = null;
            _hover = null;
            if (IsMouseCaptured) ReleaseMouseCapture();
        }

        protected override Size MeasureOverride(Size availableSize) =>
            Panel == null ? new Size(0, 0) : new Size(Panel.Size.Width + ShadowMargin * 2, Panel.Size.Height + ShadowMargin * 2);

        // Only the card takes the mouse, not the shadow margin.
        protected override HitTestResult? HitTestCore(PointHitTestParameters p) =>
            Panel != null && new Rect(ShadowMargin, ShadowMargin, Panel.Size.Width, Panel.Size.Height).Contains(p.HitPoint)
                ? new PointHitTestResult(this, p.HitPoint) : null;

        protected override void OnRender(DrawingContext dc)
        {
            if (Panel == null) return;
            dc.PushTransform(new TranslateTransform(ShadowMargin, ShadowMargin));
            dc.DrawDrawing(Panel.Drawing);
            var hot = Panel.Hotspots.FirstOrDefault(h => h.Id == (Dragging ?? _hover));
            if (hot != null && !hot.IsSlider)
            {
                double r = Math.Min(hot.Bounds.Width, hot.Bounds.Height) / 2;
                dc.DrawRoundedRectangle(new SolidColorBrush(Panel.Highlight), null, hot.Bounds, r, r);
            }
            dc.Pop();
        }

        private PanelHotspot? At(System.Windows.Input.MouseEventArgs e, out Point p)
        {
            p = e.GetPosition(this);
            p.Offset(-ShadowMargin, -ShadowMargin);
            var pt = p;
            return Panel?.Hotspots.FirstOrDefault(h => h.Bounds.Contains(pt));
        }

        private static double Fraction(PanelHotspot h, Point p) => Math.Clamp((p.X - h.Bounds.Left - 8) / Math.Max(1, h.Bounds.Width - 16), 0, 1);

        protected override void OnMouseMove(System.Windows.Input.MouseEventArgs e)
        {
            var h = At(e, out var p);
            if (Dragging != null)
            {
                var slider = Panel?.Hotspots.FirstOrDefault(x => x.Id == Dragging);
                if (slider != null) ControlUsed?.Invoke(slider.Id, Fraction(slider, p));
                return;
            }
            if (h?.Id != _hover)
            {
                _hover = h?.Id;
                Cursor = h != null ? System.Windows.Input.Cursors.Hand : System.Windows.Input.Cursors.Arrow;
                InvalidateVisual();
            }
        }

        protected override void OnMouseLeave(System.Windows.Input.MouseEventArgs e)
        {
            if (_hover == null) return;
            _hover = null;
            InvalidateVisual();
        }

        protected override void OnMouseLeftButtonDown(System.Windows.Input.MouseButtonEventArgs e)
        {
            var h = At(e, out var p);
            if (h == null) return;
            e.Handled = true;
            if (h.IsSlider)
            {
                Dragging = h.Id;
                CaptureMouse();
                ControlUsed?.Invoke(h.Id, Fraction(h, p));
            }
            else ControlUsed?.Invoke(h.Id, 0);
        }

        protected override void OnMouseLeftButtonUp(System.Windows.Input.MouseButtonEventArgs e)
        {
            if (Dragging == null) return;
            Dragging = null;
            ReleaseMouseCapture();
            InvalidateVisual();
        }

        protected override void OnLostMouseCapture(System.Windows.Input.MouseEventArgs e) => Dragging = null;

        protected override void OnMouseWheel(System.Windows.Input.MouseWheelEventArgs e)
        {
            var h = At(e, out _) ?? Panel?.Hotspots.FirstOrDefault(x => x.IsSlider);
            if (h is not { IsSlider: true }) return;
            e.Handled = true;
            ControlUsed?.Invoke(h.Id, Math.Clamp(h.Value + e.Delta / 120.0 * 0.02, 0, 1));
        }
    }
}
