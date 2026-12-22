using System;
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
/// Layered and click-through (WS_EX_TRANSPARENT), never activated, so it can't take the cursor or focus
/// from the dock or from the foreground app.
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

    public WidgetPanelWindow()
    {
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        IsHitTestVisible = false;
        Focusable = false;
        SizeToContent = SizeToContent.WidthAndHeight;
        UseLayoutRounding = true;
        Left = -32000;
        Top = -32000;
        Title = "AppPerch Widget Panel";
        _host.Effect = new DropShadowEffect { BlurRadius = 18, ShadowDepth = 3, Direction = 270, Opacity = 0.35, Color = Colors.Black };
        Content = _host;
        SourceInitialized += (_, _) =>
        {
            _hwnd = new WindowInteropHelper(this).Handle;
            long ex = NativeMethods.GetWindowLong(_hwnd, NativeMethods.GWL_EXSTYLE);
            NativeMethods.SetWindowLong(_hwnd, NativeMethods.GWL_EXSTYLE,
                ex | NativeMethods.WS_EX_TOOLWINDOW | NativeMethods.WS_EX_NOACTIVATE | NativeMethods.WS_EX_TRANSPARENT);
            int one = 1;
            NativeMethods.DwmSetWindowAttribute(_hwnd, NativeMethods.DWMWA_EXCLUDED_FROM_PEEK, ref one, sizeof(int));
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
        _host.Set(panel);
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

    /// <summary>Draws the panel with room for the shadow around it.</summary>
    private sealed class PanelHost : FrameworkElement
    {
        private WidgetPanel? _panel;

        public void Set(WidgetPanel panel)
        {
            bool resized = _panel == null || _panel.Size != panel.Size;
            _panel = panel;
            if (resized) InvalidateMeasure();
            InvalidateVisual();
        }

        protected override Size MeasureOverride(Size availableSize) =>
            _panel == null ? new Size(0, 0) : new Size(_panel.Size.Width + ShadowMargin * 2, _panel.Size.Height + ShadowMargin * 2);

        protected override void OnRender(DrawingContext dc)
        {
            if (_panel == null) return;
            dc.PushTransform(new TranslateTransform(ShadowMargin, ShadowMargin));
            dc.DrawDrawing(_panel.Drawing);
            dc.Pop();
        }
    }
}
