using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using AppPerch.Models;
using AppPerch.Native;
using AppPerch.Services;
using AppPerch.Widgets;

namespace AppPerch.UI;

/// <summary>
/// The dock: a transparent, layered, non-activating window spanning the chosen screen edge.
/// Everything is drawn by <see cref="DockSurface"/>; fully transparent pixels are click-through,
/// so only the shelf and (while hovering) the zoom zone receive input.
/// </summary>
public sealed partial class DockWindow : Window
{
    private const int HotkeyId = 0xD0C;

    private DockSettings _settings;
    private DockTheme _theme = DockTheme.BuiltIn[0];
    private readonly DockSurface _surface;
    private readonly BackdropWindow _backdrop;
    private readonly WindowTracker _tracker;
    private readonly WindowPreviewPopup _preview;
    private readonly WidgetPanelWindow _widgetPanel;
    private readonly DispatcherTimer _pollTimer;
    private readonly DispatcherTimer _widgetTimer;
    private readonly Stopwatch _clock = Stopwatch.StartNew();

    private IntPtr _hwnd;
    private HwndSource? _source;
    private MonitorInfo _monitor = Monitors.Select(-1);
    private NativeMethods.RECT _windowRectPx;
    private bool _appBarRegistered;
    private uint _appBarMessage;
    private bool _hotkeyRegistered;

    // hide state
    private double _hideProgress;   // 0 shown … 1 hidden
    private bool _userHidden;
    private double _lastInZoneTime;
    private double _edgeTouchStart = -1;
    private bool _fullscreenActive;
    private bool _overlapped;

    // popups that keep the dock open
    private int _menuOpenCount;
    private StackPopup? _openStack;

    private bool IsHorizontal => _settings.Edge is DockEdge.Bottom or DockEdge.Top;

    private double Now => _clock.Elapsed.TotalSeconds;

    public DockSettings Settings => _settings;

    public DockWindow(DockSettings settings)
    {
        _settings = settings;

        Title = "AppPerch";
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        Left = -32000;
        Top = -32000;
        Width = 400;
        Height = 120;
        UseLayoutRounding = true;

        _surface = new DockSurface(Render) { AllowDrop = true, Focusable = false };
        RenderOptions.SetBitmapScalingMode(_surface, BitmapScalingMode.HighQuality);
        Content = _surface;
        HookInput();

        _backdrop = new BackdropWindow();
        _preview = new WindowPreviewPopup();
        _widgetPanel = new WidgetPanelWindow();
        _widgetPanel.ControlUsed += OnPanelControl;
        _tracker = new WindowTracker();
        _tracker.Changed += (_, _) =>
        {
            RebuildEntries();
            RequestFrame();
        };

        _pollTimer = new DispatcherTimer(DispatcherPriority.Input) { Interval = TimeSpan.FromMilliseconds(33) };
        _pollTimer.Tick += (_, _) => Poll();

        _widgetTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(1) };
        _widgetTimer.Tick += (_, _) => UpdateWidgets();

        SourceInitialized += OnSourceInitialized;
        DpiChanged += (_, _) => Dispatcher.BeginInvoke(PositionWindow, DispatcherPriority.Background);
        Closed += (_, _) => Cleanup();
    }

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        _hwnd = new WindowInteropHelper(this).Handle;
        _source = HwndSource.FromHwnd(_hwnd);
        _source?.AddHook(WndProc);

        long ex = NativeMethods.GetWindowLong(_hwnd, NativeMethods.GWL_EXSTYLE);
        ex |= NativeMethods.WS_EX_TOOLWINDOW | NativeMethods.WS_EX_NOACTIVATE;
        ex &= ~NativeMethods.WS_EX_APPWINDOW;
        NativeMethods.SetWindowLong(_hwnd, NativeMethods.GWL_EXSTYLE, ex);

        int one = 1;
        NativeMethods.DwmSetWindowAttribute(_hwnd, NativeMethods.DWMWA_EXCLUDED_FROM_PEEK, ref one, sizeof(int));

        _backdrop.Show();
        // The blur window owns the icon window. Windows always keeps an owned window above its owner and
        // moves them together, so the blur can never end up in front of the icons. Re-stacking each frame
        // wasn't enough: WPF re-asserts Topmost on the backdrop by itself, and that hid the icons behind the blur.
        NativeMethods.SetWindowLongPtr(_hwnd, -8 /* GWLP_HWNDPARENT */, _backdrop.Handle);
        _preview.EnsureCreated();
        _widgetPanel.EnsureCreated();

        ApplySettings();
        RegisterShellHook();
        _tracker.Start();
        _pollTimer.Start();
        _widgetTimer.Start();
        UpdateWidgets();
    }

    private bool _cleanedUp;

    /// <summary>Releases the AppBar slot, hotkey and helper windows. Safe to call more than once.</summary>
    public void Cleanup()
    {
        if (_cleanedUp) return;
        _cleanedUp = true;
        _pollTimer.Stop();
        _widgetTimer.Stop();
        _tracker.Dispose();
        SharedMonitors.Release(this);
        StopRendering();
        UnregisterAppBar();
        UnregisterHotkey();
        UnregisterShellHook();
        _preview.Close();
        _widgetPanel.Close();
        // Detach before closing the owner: destroying an owner destroys the windows it owns.
        if (_hwnd != IntPtr.Zero) NativeMethods.SetWindowLongPtr(_hwnd, -8, IntPtr.Zero);
        _backdrop.Close();
    }

    /// <summary>Smoke test: draws every widget kind, with its hover panel and menu title, into an off-screen visual.</summary>
    public void SmokeRenderWidgets()
    {
        var visual = new DrawingVisual();
        using var dc = visual.RenderOpen();
        double x = 0;
        foreach (var kind in Enum.GetValues<WidgetKind>())
        {
            var item = DockItem.CreateWidget(kind);
            var entry = new DockEntry(item, true, item.Id);
            WidgetRenderer.Draw(dc, entry, new Rect(x, 0, 64, 64), _theme, _widgetState, DipScale);
            _ = WidgetRenderer.BuildPanel(item, _widgetState, _theme, DipScale);
            _ = WidgetRenderer.Tooltip(item, _widgetState);
            x += 70;
        }
    }

    /// <summary>After sleep / resume or a session switch, re-place both layers and repaint.</summary>
    public void Refresh()
    {
        ApplySettings();
        _surface.InvalidateVisual();
        PlaceBackdrop();
    }

    // ---------------------------------------------------------------- settings

    public void ReplaceSettings(DockSettings s)
    {
        _settings = s;
        ApplySettings();
    }

    /// <summary>Re-reads settings, theme, monitor and system colours, and rebuilds everything.</summary>
    public void ApplySettings()
    {
        if (_hwnd == IntPtr.Zero) return;
        _settings.Normalize();

        DockTheme.AccentColor = _settings.UseAccentColor ? SystemTheme.GetAccentColor() : Color.FromRgb(0x00, 0x78, 0xD4);
        _theme = ResolveTheme();
        _panelDirty = true;

        _monitor = Monitors.Select(_settings.MonitorIndex);
        Opacity = _settings.Opacity;

        bool topmost = _settings.Layer == DockLayer.Topmost;
        Topmost = topmost;
        _backdrop.Topmost = topmost;
        _backdrop.Configure(_theme, _monitor.Scale);

        if (_settings.AutoHide == AutoHideMode.ReserveSpace) RegisterAppBar(); else UnregisterAppBar();
        RegisterHotkey();

        IconService.ClearCache();
        foreach (var e in _entries) e.LoadIcon();
        _widgetState.RecycleIcon = null;
        RebuildEntries();
        PositionWindow();

        if (_settings.Layer == DockLayer.Desktop)
            NativeMethods.SetWindowPos(_hwnd, NativeMethods.HWND_BOTTOM, 0, 0, 0, 0,
                NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE);

        RequestFrame();
    }

    private DockTheme ResolveTheme()
    {
        var all = DockTheme.LoadAll();
        var name = _settings.ThemeName;
        if (_settings.FollowSystemTheme && name is "Fluent Dark" or "Fluent Light")
            name = SystemTheme.AppsUseLightTheme() ? "Fluent Light" : "Fluent Dark";
        return all.FirstOrDefault(t => t.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) ?? all[0];
    }

    public DockTheme CurrentTheme => _theme;

    // ---------------------------------------------------------------- geometry

    private double IconSize => _settings.IconSize;
    private double Pad => _theme.Padding;
    private double EdgeGap => _settings.EdgeMargin;
    private double ShelfThickness => IconSize + Pad * 2;
    private double MaxScale => _settings.Zoom == ZoomStyle.None ? 1.0 : _settings.ZoomFactor;

    /// <summary>Space beyond the shelf for zoomed icons, bounce and labels.</summary>
    private double Headroom
    {
        get
        {
            double zoom = IconSize * (MaxScale - 1);
            double bounce = IconSize * 0.6;
            // Room for the one-line label (widget panels are a window of their own); beside side docks it runs sideways.
            double label = _settings.ShowLabels ? (IsHorizontal ? 40 : 260) : 8;
            return Math.Max(zoom, bounce) + label;
        }
    }

    private double WindowThickness => EdgeGap + ShelfThickness + Headroom;

    /// <summary>The rect the dock is laid out in: monitor work area, or the AppBar slot.</summary>
    private NativeMethods.RECT LayoutArea()
    {
        return _settings.AutoHide == AutoHideMode.ReserveSpace && _appBarRegistered ? _appBarArea : _monitor.WorkArea;
    }

    private void PositionWindow()
    {
        if (_hwnd == IntPtr.Zero) return;
        if (_appBarRegistered) NegotiateAppBar();

        var area = LayoutArea();
        double scale = _monitor.Scale;
        int thick = (int)Math.Ceiling(WindowThickness * scale);
        bool horiz = IsHorizontal;
        int areaStart = horiz ? area.Left : area.Top;
        int areaLen = horiz ? area.Width : area.Height;
        int len = Math.Min(areaLen, (int)Math.Ceiling(DesiredLength() * scale));
        double center = areaStart + areaLen / 2.0 + _settings.CenterOffsetPercent / 100.0 * areaLen;
        int s0 = Math.Clamp((int)Math.Round(center - len / 2.0), areaStart, areaStart + areaLen - len);
        NativeMethods.RECT r = _settings.Edge switch
        {
            DockEdge.Bottom => new(s0, area.Bottom - thick, s0 + len, area.Bottom),
            DockEdge.Top => new(s0, area.Top, s0 + len, area.Top + thick),
            DockEdge.Left => new(area.Left, s0, area.Left + thick, s0 + len),
            _ => new(area.Right - thick, s0, area.Right, s0 + len),
        };
        _windowRectPx = r;

        IntPtr after = _settings.Layer == DockLayer.Topmost || _raised ? NativeMethods.HWND_TOPMOST
            : _settings.Layer == DockLayer.Desktop ? NativeMethods.HWND_BOTTOM : NativeMethods.HWND_NOTOPMOST;
        NativeMethods.SetWindowPos(_hwnd, after, r.Left, r.Top, r.Width, r.Height, NativeMethods.SWP_NOACTIVATE);
        RequestFrame();
    }

    /// <summary>WPF's DIP scale for this window (tracks per-monitor DPI).</summary>
    private double DipScale => VisualTreeHelper.GetDpi(this).DpiScaleX;

    /// <summary>Converts a screen point (px) to (u, v): u along the edge, v outward from the edge, in DIPs.</summary>
    private (double u, double v) ScreenToUV(int sx, int sy)
    {
        double s = DipScale;
        double x = (sx - _windowRectPx.Left) / s;
        double y = (sy - _windowRectPx.Top) / s;
        double w = _windowRectPx.Width / s, h = _windowRectPx.Height / s;
        return _settings.Edge switch
        {
            DockEdge.Bottom => (x, h - y),
            DockEdge.Top => (x, y),
            DockEdge.Left => (y, x),
            _ => (y, w - x),
        };
    }

    /// <summary>Maps a (u, v) box to a window-space rect in DIPs.</summary>
    private Rect UVRect(double u, double v, double lenU, double lenV)
    {
        double w = WindowWidth, h = WindowHeight;
        return _settings.Edge switch
        {
            DockEdge.Bottom => new Rect(u, h - v - lenV, lenU, lenV),
            DockEdge.Top => new Rect(u, v, lenU, lenV),
            DockEdge.Left => new Rect(v, u, lenV, lenU),
            _ => new Rect(w - v - lenV, u, lenV, lenU),
        };
    }

    // Window size in DIPs, from the rect we set (WPF's ActualWidth lags a layout pass behind a resize).
    private double WindowWidth => _windowRectPx.Width / DipScale;
    private double WindowHeight => _windowRectPx.Height / DipScale;
    private double WindowLength => IsHorizontal ? WindowWidth : WindowHeight;

    /// <summary>Window-space DIP rect → screen px rect.</summary>
    private NativeMethods.RECT ToScreen(Rect r)
    {
        double s = DipScale;
        return new NativeMethods.RECT(
            _windowRectPx.Left + (int)Math.Round(r.Left * s),
            _windowRectPx.Top + (int)Math.Round(r.Top * s),
            _windowRectPx.Left + (int)Math.Round(r.Right * s),
            _windowRectPx.Top + (int)Math.Round(r.Bottom * s));
    }

    // ---------------------------------------------------------------- polling / auto-hide

    private void Poll()
    {
        DismissMenusIfNeeded();
        if (!NativeMethods.GetCursorPos(out var pt)) return;
        var (u, v) = ScreenToUV(pt.X, pt.Y);
        bool onMonitor = _monitor.Bounds.Contains(pt.X, pt.Y);
        bool rawInZone = onMonitor && IsInHoverZone(u, v);
        // Only react to the cursor when the dock is the window under it. The poll reads the global cursor, so
        // without this a window covering the dock (Normal / Desktop layer) still zoomed the icons and opened
        // previews while the user worked in it. Auto-hide and raise-on-hover keep the raw test: the raise
        // trigger is meant to fire through a covering window, and that's how the dock gets back in front.
        bool inZone = rawInZone && (_hovering && _dragEntry != null || IsDockUnderCursor(pt));

        if (inZone != _hovering)
        {
            // Entering / leaving only; while hovering the frame loop samples the cursor itself.
            _hovering = inZone;
            if (inZone)
            {
                _mouseU = u;
                _mouseV = v;
                _lastMouseMove = Now;
            }
            RequestFrame();
        }
        else if (inZone && !_rendering && Math.Abs(u - _mouseU) > 0.01)
        {
            _lastMouseMove = Now;
            RequestFrame();
        }
        if (rawInZone) _lastInZoneTime = Now;

        UpdatePreviewHover(inZone);
        UpdateWidgetPanel();
        UpdateHideTarget(rawInZone, onMonitor, u, v);
        UpdateRaise(rawInZone, onMonitor, u, v);
    }

    /// <summary>
    /// The top-level window at the cursor is this dock (or its backdrop, stack or preview). WindowFromPoint
    /// skips alpha-0 pixels of layered windows and click-through overlays, so another dock's empty area or a
    /// transparent overlay doesn't count as covering; a real window over the shelf does.
    /// </summary>
    private bool IsDockUnderCursor(NativeMethods.POINT pt)
    {
        var root = NativeMethods.GetAncestor(NativeMethods.WindowFromPoint(pt), 2 /* GA_ROOT */);
        return IsOwnWindow(root);
    }

    private bool KeepOpen => _menuOpenCount > 0 || _openStack != null || _dragEntry != null || _externalDragActive || PanelKeepsDockOpen;

    private void UpdateHideTarget(bool inZone, bool onMonitor, double u, double v)
    {
        var fg = NativeMethods.GetForegroundWindow();
        UpdateFullscreenState(_settings.HideOnFullscreen && IsFullscreen(fg));

        bool hide;
        if (_userHidden) hide = true;
        else if (KeepOpen) hide = false;
        // Full-screen app (video, game, presentation): stay out of the way entirely, like the taskbar does.
        // Mouse reveals are off here because a player's controls sit exactly where the dock's edge trigger is.
        // The show/hide hotkey still brings the dock up until full screen ends.
        else if (_fullscreenActive) hide = !_fullscreenOverride;
        else
        {
            switch (_settings.AutoHide)
            {
                case AutoHideMode.AutoHide:
                    hide = AutoHideDecision(inZone, onMonitor, u, v);
                    break;
                case AutoHideMode.Intelligent:
                    _overlapped = IsOverlapped(fg);
                    hide = _overlapped && AutoHideDecision(inZone, onMonitor, u, v);
                    break;
                default:
                    hide = false;
                    break;
            }
        }

        _hideTarget = hide ? 1 : 0;
        if (Math.Abs(_hideTarget - _hideProgress) > 0.001) RequestFrame();
    }

    private double _hideTarget;

    private bool AutoHideDecision(bool inZone, bool onMonitor, double u, double v)
    {
        bool currentlyHidden = _hideProgress > 0.5;
        if (!currentlyHidden)
        {
            // Visible: hide once the cursor has been away for HideDelay.
            return !inZone && (Now - _lastInZoneTime) * 1000 >= _settings.HideDelayMs;
        }

        // Hidden: reveal when the cursor rests on the dock's edge within its span.
        bool atEdge = onMonitor && IsOnDockEdge(u, v, 2.5, 30);
        if (!atEdge)
        {
            _edgeTouchStart = -1;
            return true;
        }
        if (_edgeTouchStart < 0) _edgeTouchStart = Now;
        if ((Now - _edgeTouchStart) * 1000 >= _settings.ShowDelayMs)
        {
            _lastInZoneTime = Now;
            return false;
        }
        return true;
    }

    /// <summary>
    /// The cursor is on the dock's edge strip: up to <paramref name="depth"/> DIPs out from the edge, within its span.
    /// v below -1 means the cursor is past the edge the dock sits on, i.e. on a taskbar (or another AppBar) between
    /// the work area and the screen edge. That never counts: the hover zone stops at v = -1, so a dock revealed from
    /// there would hide again at once and bounce for as long as the cursor stayed on the taskbar.
    /// </summary>
    private bool IsOnDockEdge(double u, double v, double depth, double slack) =>
        v >= -1 && v <= depth && u >= _restSpanStart - slack && u <= _restSpanEnd + slack;

    private bool IsOwnWindow(IntPtr hwnd) =>
        hwnd == _hwnd || hwnd == _backdrop.Handle || (_openStack != null && hwnd == _openStack.Handle) || hwnd == _preview.Handle || hwnd == _widgetPanel.Handle;

    private bool IsDesktopWindow(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero || hwnd == NativeMethods.GetShellWindow() || hwnd == NativeMethods.GetDesktopWindow()) return true;
        var cls = NativeMethods.GetWindowClass(hwnd);
        return cls is "Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd";
    }

    private bool IsFullscreen(IntPtr fg)
    {
        if (IsOwnWindow(fg) || IsDesktopWindow(fg)) return false;
        if (NativeMethods.MonitorFromWindow(fg, NativeMethods.MONITOR_DEFAULTTONEAREST) != _monitor.Handle) return false;
        NativeMethods.GetWindowRect(fg, out var r);
        var b = _monitor.Bounds;
        return r.Left <= b.Left && r.Top <= b.Top && r.Right >= b.Right && r.Bottom >= b.Bottom;
    }

    private bool IsOverlapped(IntPtr fg)
    {
        if (IsOwnWindow(fg) || IsDesktopWindow(fg) || NativeMethods.IsIconic(fg)) return false;
        var r = NativeMethods.GetVisibleWindowRect(fg);
        return r.Intersects(_shelfScreenRect);
    }

    // ---------------------------------------------------------------- raise on hover

    private bool _raised;
    private double _raiseCandidateSince = -1;
    private IntPtr _lowerBelow;

    /// <summary>
    /// For the Normal / Desktop layers: lift the dock above everything while it's hovered (after the show
    /// delay, so passing over it doesn't pop it up), then put it back behind the window it was under.
    /// </summary>
    private void UpdateRaise(bool inZone, bool onMonitor, double u, double v)
    {
        if (_settings.Layer == DockLayer.Topmost || !_settings.RaiseOnHover)
        {
            if (_raised) Lower();
            return;
        }
        if (_fullscreenActive)
        {
            // Never pop over a full-screen app from the mouse; only the hotkey override raises it.
            _raiseCandidateSince = -1;
            if (_raised && !_fullscreenOverride && !KeepOpen) Lower();
            return;
        }
        // While the dock is behind a window, "over the dock" is just the bottom strip of that window, where
        // people work (text boxes, scrollbars). By default only the screen edge raises it, like auto-hide's
        // reveal; once raised, ordinary hovering keeps it in front.
        bool trigger = _settings.RaiseTrigger == RaiseTrigger.Hover
            ? inZone
            : onMonitor && IsOnDockEdge(u, v, EdgeGap + 3, 8);
        if (trigger || (_raised && (inZone || KeepOpen)))
        {
            if (_raised) return;
            if (_raiseCandidateSince < 0) _raiseCandidateSince = Now;
            if ((Now - _raiseCandidateSince) * 1000 >= _settings.RaiseDelayMs) Raise();
        }
        else
        {
            _raiseCandidateSince = -1;
            if (_raised && Now - _lastInZoneTime > 0.35) Lower();
        }
    }

    private void Raise()
    {
        // Remember the window above us so we can return beneath it.
        var fg = NativeMethods.GetForegroundWindow();
        _lowerBelow = IsOwnWindow(fg) || IsDesktopWindow(fg) ? IntPtr.Zero : fg;
        NativeMethods.SetWindowPos(_hwnd, NativeMethods.HWND_TOPMOST, 0, 0, 0, 0,
            NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE);
        _backdrop.Restack(_hwnd, topmost: true);
        _raised = true;
    }

    private void Lower()
    {
        _raised = false;
        const uint flags = NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE;
        NativeMethods.SetWindowPos(_hwnd, NativeMethods.HWND_NOTOPMOST, 0, 0, 0, 0, flags);
        if (_settings.Layer == DockLayer.Desktop)
            NativeMethods.SetWindowPos(_hwnd, NativeMethods.HWND_BOTTOM, 0, 0, 0, 0, flags);
        else
        {
            // Back under whatever is in front now (or the window that was in front when we rose).
            var fg = NativeMethods.GetForegroundWindow();
            var above = !IsOwnWindow(fg) && !IsDesktopWindow(fg) && NativeMethods.IsWindow(fg) ? fg
                : NativeMethods.IsWindow(_lowerBelow) ? _lowerBelow : IntPtr.Zero;
            if (above != IntPtr.Zero && !NativeMethods.IsIconic(above))
                NativeMethods.SetWindowPos(_hwnd, above, 0, 0, 0, 0, flags);
        }
        _backdrop.Restack(_hwnd, topmost: false);
    }

    // ---------------------------------------------------------------- full-screen detection

    private bool _fullscreenOverride;
    private bool _fullscreenCandidate;
    private double _fullscreenCandidateSince;

    /// <summary>
    /// Debounced: the raw full-screen test has to hold for a moment before the dock reacts, so a player's
    /// overlay controls or a brief focus change can't make the dock flicker in and out.
    /// </summary>
    private void UpdateFullscreenState(bool raw)
    {
        if (raw != _fullscreenCandidate)
        {
            _fullscreenCandidate = raw;
            _fullscreenCandidateSince = Now;
        }
        double settle = raw ? 0.25 : 0.6; // hide quickly, come back a little more cautiously
        if (_fullscreenActive != _fullscreenCandidate && Now - _fullscreenCandidateSince >= settle)
        {
            _fullscreenActive = _fullscreenCandidate;
            if (!_fullscreenActive) _fullscreenOverride = false;
            else if (_raised) Lower();
        }
    }

    public void ToggleUserHidden()
    {
        if (_fullscreenActive)
        {
            // Over a full-screen app the hotkey shows the dock (in front) until full screen ends.
            _fullscreenOverride = !_fullscreenOverride;
            if (_fullscreenOverride && !_raised && _settings.Layer != DockLayer.Topmost) Raise();
            if (!_fullscreenOverride && _raised) Lower();
            RequestFrame();
            return;
        }
        _userHidden = !_userHidden;
        _hideTarget = _userHidden ? 1 : 0;
        RequestFrame();
    }

    // ---------------------------------------------------------------- AppBar (reserve space)

    private NativeMethods.RECT _appBarArea;

    private void RegisterAppBar()
    {
        if (_appBarRegistered || _hwnd == IntPtr.Zero) return;
        _appBarMessage = NativeMethods.RegisterWindowMessage("AppPerchAppBarMessage");
        var abd = NewAppBarData();
        abd.uCallbackMessage = _appBarMessage;
        _appBarRegistered = NativeMethods.SHAppBarMessage(NativeMethods.ABM_NEW, ref abd) != 0;
        if (_appBarRegistered) NegotiateAppBar();
    }

    private void UnregisterAppBar()
    {
        if (!_appBarRegistered) return;
        var abd = NewAppBarData();
        NativeMethods.SHAppBarMessage(NativeMethods.ABM_REMOVE, ref abd);
        _appBarRegistered = false;
    }

    private NativeMethods.APPBARDATA NewAppBarData() => new()
    {
        cbSize = System.Runtime.InteropServices.Marshal.SizeOf<NativeMethods.APPBARDATA>(),
        hWnd = _hwnd,
    };

    /// <summary>Asks the shell for a strip along our edge (it moves us off other appbars, e.g. the taskbar).</summary>
    private void NegotiateAppBar()
    {
        var abd = NewAppBarData();
        var b = _monitor.Bounds;
        int reserve = (int)Math.Ceiling((EdgeGap + ShelfThickness) * _monitor.Scale);
        abd.uEdge = _settings.Edge switch
        {
            DockEdge.Top => NativeMethods.ABE_TOP,
            DockEdge.Left => NativeMethods.ABE_LEFT,
            DockEdge.Right => NativeMethods.ABE_RIGHT,
            _ => NativeMethods.ABE_BOTTOM,
        };
        abd.rc = b;
        NativeMethods.SHAppBarMessage(NativeMethods.ABM_QUERYPOS, ref abd);
        switch (_settings.Edge)
        {
            case DockEdge.Top: abd.rc.Bottom = abd.rc.Top + reserve; break;
            case DockEdge.Left: abd.rc.Right = abd.rc.Left + reserve; break;
            case DockEdge.Right: abd.rc.Left = abd.rc.Right - reserve; break;
            default: abd.rc.Top = abd.rc.Bottom - reserve; break;
        }
        NativeMethods.SHAppBarMessage(NativeMethods.ABM_SETPOS, ref abd);

        // Our layout area is the reserved strip extended inward by the headroom (transparent, click-through).
        var strip = abd.rc;
        var work = _monitor.WorkArea;
        _appBarArea = _settings.Edge switch
        {
            DockEdge.Top => new(strip.Left, strip.Top, strip.Right, Math.Max(strip.Bottom, work.Bottom)),
            DockEdge.Left => new(strip.Left, strip.Top, Math.Max(strip.Right, work.Right), strip.Bottom),
            DockEdge.Right => new(Math.Min(strip.Left, work.Left), strip.Top, strip.Right, strip.Bottom),
            _ => new(strip.Left, Math.Min(strip.Top, work.Top), strip.Right, strip.Bottom),
        };
    }

    // ---------------------------------------------------------------- hotkey

    private void RegisterHotkey()
    {
        UnregisterHotkey();
        if (!HotkeyParser.TryParse(_settings.ToggleHotkey, out uint mods, out uint vk)) return;
        _hotkeyRegistered = NativeMethods.RegisterHotKey(_hwnd, HotkeyId, mods | 0x4000 /* MOD_NOREPEAT */, vk);
        if (!_hotkeyRegistered) Log.Write($"Hotkey '{_settings.ToggleHotkey}' is already in use.");
    }

    private void UnregisterHotkey()
    {
        if (_hotkeyRegistered) NativeMethods.UnregisterHotKey(_hwnd, HotkeyId);
        _hotkeyRegistered = false;
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (HandleShellHook(msg, wParam, lParam)) return IntPtr.Zero;
        if (msg == NativeMethods.WM_MOUSEACTIVATE)
        {
            handled = true;
            return new IntPtr(NativeMethods.MA_NOACTIVATE);
        }
        if (msg == (int)NativeMethods.WM_HOTKEY && wParam.ToInt32() == HotkeyId)
        {
            ToggleUserHidden();
            handled = true;
        }
        else if (_appBarRegistered && msg == (int)_appBarMessage)
        {
            if (wParam.ToInt32() == NativeMethods.ABN_POSCHANGED)
                Dispatcher.BeginInvoke(PositionWindow, DispatcherPriority.Background);
            handled = true;
        }
        return IntPtr.Zero;
    }
}

public static class HotkeyParser
{
    public static bool TryParse(string? text, out uint modifiers, out uint vk)
    {
        modifiers = 0;
        vk = 0;
        if (string.IsNullOrWhiteSpace(text)) return false;
        foreach (var raw in text.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            switch (raw.ToLowerInvariant())
            {
                case "ctrl": case "control": modifiers |= 0x2; break;
                case "alt": modifiers |= 0x1; break;
                case "shift": modifiers |= 0x4; break;
                case "win": case "windows": modifiers |= 0x8; break;
                default:
                    if (!Enum.TryParse<Key>(raw, true, out var key))
                    {
                        if (raw.Length == 1 && char.IsDigit(raw[0])) key = Key.D0 + (raw[0] - '0');
                        else return false;
                    }
                    vk = (uint)KeyInterop.VirtualKeyFromKey(key);
                    break;
            }
        }
        return vk != 0 && modifiers != 0;
    }
}
