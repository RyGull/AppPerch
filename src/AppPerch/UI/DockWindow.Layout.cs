using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using AppPerch.Models;
using AppPerch.Native;
using AppPerch.Services;
using AppPerch.Widgets;

namespace AppPerch.UI;

public sealed partial class DockWindow
{
    private readonly List<DockEntry> _entries = new();
    private bool _hovering;
    private double _mouseU, _mouseV;
    private double _anchorU;
    private double _restSpanStart, _restSpanEnd;
    private double _shelfStartU, _shelfEndU;
    private NativeMethods.RECT _shelfScreenRect;
    private bool _rendering;
    private double _lastFrameTime;
    private bool _firstBuild = true;

    private const double BounceDuration = 2.4;

    // ---------------------------------------------------------------- entries

    private void RebuildEntries()
    {
        var old = new Dictionary<string, DockEntry>();
        foreach (var e in _entries) old[e.Key] = e;

        var list = new List<DockEntry>();
        var claimed = new HashSet<IntPtr>();

        foreach (var item in _settings.Items)
        {
            if (!old.TryGetValue(item.Id, out var e) || !ReferenceEquals(e.Item, item))
            {
                e = new DockEntry(item, true, item.Id) { Appear = _firstBuild ? 1 : 0 };
                e.LoadIcon();
            }

            if (item.Kind == DockItemKind.App)
            {
                if (item.MatchPath == null && item.Target != null && !IsStoreTarget(item.Target))
                    item.MatchPath = ShortcutResolver.ResolveMatchPath(item.Target);
                e.Windows = WindowsForItem(item).Where(w => !claimed.Contains(w.Handle)).ToList();
                foreach (var w in e.Windows) claimed.Add(w.Handle);
            }
            list.Add(e);
        }

        if (_settings.ShowRunningApps)
        {
            var groups = _tracker.Windows.Where(w => !claimed.Contains(w.Handle))
                // Packaged (Store/MSIX) apps group by package app ID: their exe often has no icon and can't be launched directly.
                .GroupBy(w => _tracker.AumidFor(w) is { } id ? "aumid:" + id : w.ExePath, StringComparer.OrdinalIgnoreCase)
                .ToList();
            if (groups.Count > 0)
            {
                if (list.Count > 0 && !list[^1].IsSeparator)
                {
                    const string sepKey = "sep:running";
                    list.Add(old.TryGetValue(sepKey, out var sep) ? sep
                        : new DockEntry(new DockItem { Kind = DockItemKind.Separator }, false, sepKey) { IsAutoSeparator = true, Appear = 1 });
                }
                foreach (var g in groups)
                {
                    string key = "run:" + g.Key.ToLowerInvariant();
                    if (!old.TryGetValue(key, out var e))
                    {
                        var item = RunningAppItem(g.Key, g.First().ExePath);
                        e = new DockEntry(item, false, key) { Appear = _firstBuild ? 1 : 0 };
                        e.LoadIcon();
                    }
                    e.Windows = g.ToList();
                    list.Add(e);
                }
            }
        }

        // Stop launch bounce as soon as the app shows a window.
        foreach (var e in list)
            if (e.IsRunning && e.BounceUntil > 0 && Now - e.BounceStart > 0.5) e.BounceUntil = Math.Min(e.BounceUntil, Now + 0.35);

        _entries.Clear();
        _entries.AddRange(list);
        _firstBuild = false;
        UpdateAttention();
        RefreshStackPreviews(force: false);
        if (Math.Abs(DesiredLength() - WindowLength) > 0.5) PositionWindow();
        RequestFrame();
    }

    /// <summary>Item for an unpinned running app: packaged apps use shell:AppsFolder\AUMID (proper icon, name, launchable).</summary>
    private static DockItem RunningAppItem(string groupKey, string exePath)
    {
        if (groupKey.StartsWith("aumid:", StringComparison.OrdinalIgnoreCase))
        {
            var target = @"shell:AppsFolder\" + groupKey.Substring("aumid:".Length);
            return new DockItem
            {
                Kind = DockItemKind.App,
                Target = target,
                Label = IconService.GetShellDisplayName(target),
                MatchPath = exePath,
            };
        }
        var item = new DockItem { Kind = DockItemKind.App, Target = exePath, MatchPath = exePath };
        try
        {
            var desc = System.Diagnostics.FileVersionInfo.GetVersionInfo(exePath).FileDescription;
            if (!string.IsNullOrWhiteSpace(desc) && desc.Length <= 40) item.Label = desc.Trim();
        }
        catch
        {
            // Protected or missing file: keep the exe name.
        }
        return item;
    }

    private static bool IsStoreTarget(string target) =>
        target.StartsWith(@"shell:AppsFolder\", StringComparison.OrdinalIgnoreCase);

    private IEnumerable<AppWindow> WindowsForItem(DockItem item)
    {
        if (item.Target != null && IsStoreTarget(item.Target))
        {
            var aumid = item.Target.Substring(@"shell:AppsFolder\".Length);
            return _tracker.Windows.Where(w => string.Equals(_tracker.AumidFor(w), aumid, StringComparison.OrdinalIgnoreCase)
                || (item.MatchPath != null && string.Equals(w.ExePath, item.MatchPath, StringComparison.OrdinalIgnoreCase)));
        }
        return _tracker.WindowsFor(item.MatchPath);
    }

    // ---------------------------------------------------------------- animation loop

    private void RequestFrame()
    {
        if (_rendering || _cleanedUp) return;
        _rendering = true;
        _lastFrameTime = Now;
        CompositionTarget.Rendering += OnRenderingFrame;
    }

    private void StopRendering()
    {
        if (!_rendering) return;
        _rendering = false;
        CompositionTarget.Rendering -= OnRenderingFrame;
    }

    private void OnRenderingFrame(object? sender, EventArgs e)
    {
        double now = Now;
        double dt = Math.Clamp(now - _lastFrameTime, 0, 0.1);
        _lastFrameTime = now;

        bool active = Step(dt);
        _surface.InvalidateVisual();
        PlaceBackdrop();
        if (_widgetPanel.IsShowing) PlaceWidgetPanel();
        if (!active) StopRendering();
    }

    /// <summary>
    /// Advances animation and lays the dock out. Returns true while anything is still moving.
    /// Icon sizes are a direct function of the cursor position sampled this frame; only the overall
    /// "zoom presence" (entering / leaving the dock) is eased. Easing each icon separately while the
    /// row is anchored to a live cursor makes sizes and positions disagree, which shows as wobble.
    /// </summary>
    private bool Step(double dt)
    {
        bool moving = false;
        double S = IconSize, SP = _settings.IconSpacing;
        double len = WindowLength;
        if (len <= 0) return false;

        // Sample the cursor every frame (the 30 Hz poll timer would make the row step).
        if ((_hovering || _dragEntry != null) && !_externalDragActive && NativeMethods.GetCursorPos(out var pt))
        {
            var (mu, mv) = ScreenToUV(pt.X, pt.Y);
            if (Math.Abs(mu - _mouseU) > 0.01 || Math.Abs(mv - _mouseV) > 0.01) _lastMouseMove = Now;
            _mouseU = mu;
            _mouseV = mv;
        }

        // hide / show slide
        if (Math.Abs(_hideProgress - _hideTarget) > 0.0005)
        {
            double speed = dt / 0.18;
            _hideProgress = _hideTarget > _hideProgress
                ? Math.Min(_hideTarget, _hideProgress + speed)
                : Math.Max(_hideTarget, _hideProgress - speed);
            moving = true;
        }

        // rest layout, centred in the (dock-sized) window
        double total = 0;
        foreach (var e in _entries)
        {
            if (e.Appear < 1)
            {
                e.Appear = Math.Min(1, e.Appear + dt * 5);
                moving = true;
            }
            e.RestLength = RestLengthOf(e) * EaseOut(e.Appear);
            total += e.RestLength;
        }
        if (_entries.Count > 1) total += SP * (_entries.Count - 1);
        if (_entries.Count == 0) total = S;

        double start = (len - total) / 2;
        double x = start;
        foreach (var e in _entries)
        {
            e.RestStart = x;
            x += e.RestLength + SP;
        }
        _restSpanStart = start - Pad;
        _restSpanEnd = start + total + Pad;

        // global zoom presence: 0 = at rest, 1 = fully magnified
        bool zoom = _hovering && _dragEntry == null && _menuOpenCount == 0 && MaxScale > 1.001 && !_externalDragActive;
        double presenceTarget = zoom ? 1 : 0;
        if (Math.Abs(_zoomPresence - presenceTarget) > 0.001)
        {
            double k = 1 - Math.Pow(1 - _settings.AnimationSpeed, dt * 60);
            _zoomPresence += (presenceTarget - _zoomPresence) * k;
            moving = true;
        }
        else _zoomPresence = presenceTarget;

        if (_hovering) _anchorU = _mouseU;
        double unit = S + SP;
        foreach (var e in _entries)
        {
            double f = 0;
            if (!e.IsSeparator && MaxScale > 1.001)
            {
                double center = e.RestStart + e.RestLength / 2;
                double d = Math.Abs(_anchorU - center) / unit / _settings.ZoomRange;
                f = d >= 1 ? 0 : _settings.Zoom == ZoomStyle.Parabolic ? 1 - d * d : (Math.Cos(Math.PI * d) + 1) / 2;
            }
            e.TargetScale = 1 + (MaxScale - 1) * f;
            e.Scale = 1 + (e.TargetScale - 1) * _zoomPresence;

            if (e.BounceUntil > Now) moving = true;
            else if (e.BounceUntil > 0) e.BounceUntil = -1;
            if (AttentionAnimating(e)) moving = true;
        }

        // current layout, anchored so the point under the cursor stays put
        var cur = new double[_entries.Count];
        double cx = 0;
        for (int i = 0; i < _entries.Count; i++)
        {
            var e = _entries[i];
            e.CurLength = e.IsSeparator ? e.RestLength : e.RestLength * e.Scale;
            cur[i] = cx;
            cx += e.CurLength + SP;
        }
        double curTotal = _entries.Count > 0 ? cx - SP : S;

        double offset = start;
        if (_entries.Count > 0)
        {
            double a = _anchorU;
            if (a <= start) offset = start;
            else if (a >= start + total) offset = start + total - curTotal;
            else
            {
                for (int i = 0; i < _entries.Count; i++)
                {
                    var e = _entries[i];
                    double gap = i < _entries.Count - 1 ? SP : 0; // the last slot has no trailing gap
                    double slot = e.RestLength + gap;
                    if (a < e.RestStart + slot || i == _entries.Count - 1)
                    {
                        double t = Math.Clamp((a - e.RestStart) / slot, 0, 1);
                        double p = cur[i] + t * (e.CurLength + gap);
                        offset = a - p;
                        break;
                    }
                }
            }
            offset = Math.Clamp(offset, 2, Math.Max(2, len - curTotal - 2));
        }

        double hideShift = _hideProgress * (EdgeGap + ShelfThickness + 6);
        double iconBase = EdgeGap + Pad - hideShift;
        for (int i = 0; i < _entries.Count; i++)
        {
            var e = _entries[i];
            e.CurStart = offset + cur[i];
            double size = e.IsSeparator ? 0 : S * e.Scale * EaseOut(e.Appear);
            double lift = Math.Max(BounceOffset(e), AttentionBounceOffset(e));
            e.IconRect = UVRect(e.CurStart + (e.CurLength - size) / 2, iconBase + lift, size, size);
        }

        _rowStartU = (_entries.Count > 0 ? _entries[0].CurStart : offset) - Pad;
        _rowEndU = (_entries.Count > 0 ? _entries[^1].CurStart + _entries[^1].CurLength : offset + S) + Pad;

        // The shelf stays at its resting size unless the user opts in: resizing it every frame makes
        // the separate DWM blur window trail the icons.
        bool stretch = _settings.StretchShelfOnZoom;
        _shelfStartU = stretch ? _rowStartU : _restSpanStart;
        _shelfEndU = stretch ? _rowEndU : _restSpanEnd;

        // shelf rect at rest (used for "intelligent" hide overlap tests)
        _shelfScreenRect = ToScreen(UVRect(_restSpanStart, EdgeGap, _restSpanEnd - _restSpanStart, ShelfThickness));

        // Keep frames coming briefly after the cursor stops so motion never falls back to poll rate.
        if (_hovering && Now - _lastMouseMove < 0.4) moving = true;
        if (EffectsActive()) moving = true;
        if (_binAnimStart >= 0 && Now - _binAnimStart < BinAnimDuration) moving = true;

        return moving || _dragEntry != null;
    }

    private double _zoomPresence;
    private double _lastMouseMove;
    private double _rowStartU, _rowEndU;

    private double RestLengthOf(DockEntry e) => e.IsSeparator ? Math.Max(2, IconSize * 0.16) + _settings.IconSpacing : IconSize;

    /// <summary>
    /// Length of the dock window along the edge (DIPs): the resting row plus the most it can grow
    /// while magnified. Keeping the layered window this small instead of spanning the whole edge cuts
    /// the per-frame copy WPF makes for transparent windows by several times.
    /// </summary>
    private double DesiredLength()
    {
        double S = IconSize, SP = _settings.IconSpacing;
        double total = 0;
        foreach (var e in _entries) total += RestLengthOf(e);
        total += SP * Math.Max(0, _entries.Count - 1);
        if (_entries.Count == 0) total = S;
        double growth = MaxScale > 1.001 ? S * (MaxScale - 1) * (2 * _settings.ZoomRange + 1) : 0;
        double label = IsHorizontal && _settings.ShowLabels ? 160 : 0; // room for a label wider than an end icon
        return total + 2 * Pad + growth + label + 16;
    }

    private static double EaseOut(double t) => 1 - Math.Pow(1 - Math.Clamp(t, 0, 1), 3);

    private double BounceOffset(DockEntry e)
    {
        if (e.BounceUntil <= Now || _settings.LaunchAnimation != LaunchAnimation.Bounce) return 0;
        double t = Now - e.BounceStart;
        double decay = Math.Max(0, 1 - t / BounceDuration);
        return Math.Abs(Math.Sin(t * Math.PI * 1.6)) * IconSize * 0.45 * decay;
    }

    private void StartBounce(DockEntry e)
    {
        if (_settings.LaunchAnimation == LaunchAnimation.None) return;
        e.BounceStart = Now;
        e.BounceUntil = Now + BounceDuration;
        RequestFrame();
    }

    /// <summary>Hover zone: the shelf at rest, extended over the zoomed icons while already hovering.</summary>
    private bool IsInHoverZone(double u, double v)
    {
        if (_hideProgress > 0.5 && !_hovering) return false;
        double zoneV = _hovering
            ? EdgeGap + Pad + IconSize * MaxScale + 10
            : EdgeGap + ShelfThickness;
        double s0 = Math.Min(_restSpanStart, _rowStartU) - 4;
        double s1 = Math.Max(_restSpanEnd, _rowEndU) + 4;
        return u >= s0 && u <= s1 && v >= -1 && v <= zoneV;
    }

    private Rect ShelfRect()
    {
        double hideShift = _hideProgress * (EdgeGap + ShelfThickness + 6);
        return UVRect(_shelfStartU, EdgeGap - hideShift, _shelfEndU - _shelfStartU, ShelfThickness);
    }

    private void PlaceBackdrop()
    {
        bool dwm = BackdropWindow.IsDwmStyle(_theme.Backdrop);
        bool visible = dwm && IsVisible && _hideProgress < 0.999;
        _backdrop.Place(ToScreen(ShelfRect()), _hwnd, visible);
    }

    // ---------------------------------------------------------------- widgets & stacks

    private readonly WidgetState _widgetState = new();
    private static GpuMonitor _gpu => SharedMonitors.Gpu;
    private static SensorClient _sensors => SharedMonitors.Sensors;
    private static NetworkMonitor _net => SharedMonitors.Network;

    public SensorClient Sensors => _sensors;
    private int _widgetTick;

    private void UpdateWidgets()
    {
        _widgetTick++;
        bool needCpu = false, needMem = false, needBin = false, needBattery = false, needGpu = false, needTemps = false, needNet = false, needKill = false, needVolume = false, needMedia = false;
        foreach (var e in _entries)
        {
            if (e.Item.Kind != DockItemKind.Widget) continue;
            switch (e.Item.Widget)
            {
                case WidgetKind.Cpu: needCpu = true; needTemps |= SensorService.IsInstalled; break;
                case WidgetKind.Gpu: needGpu = true; needTemps |= SensorService.IsInstalled; break;
                case WidgetKind.Memory: needMem = true; needTemps |= SensorService.IsInstalled; break;
                case WidgetKind.CpuCombo: needCpu = true; needTemps = true; break;
                case WidgetKind.GpuCombo: needGpu = true; needTemps = true; break;
                case WidgetKind.MemoryCombo: needMem = true; needTemps = true; break;
                case WidgetKind.RecycleBin: needBin = true; break;
                case WidgetKind.Battery: needBattery = true; break;
                // Temperature widgets also sample usage: their hover panel shows both.
                case WidgetKind.CpuTemp: needCpu = true; needTemps = true; break;
                case WidgetKind.GpuTemp: needGpu = true; needTemps = true; break;
                case WidgetKind.MemoryTemp: needMem = true; needTemps = true; break;
                case WidgetKind.Network: needNet = true; break;
                case WidgetKind.KillSwitch: needKill = true; break;
                case WidgetKind.Volume: needVolume = true; break;
                case WidgetKind.Media: needMedia = true; break;
                case WidgetKind.Weather: WeatherService.Get(e.Item); break; // refreshes every 15 minutes
            }
        }

        _widgetState.Now = DateTime.Now;
        SharedMonitors.Update(this, needGpu, needTemps, needNet);
        if (needCpu) _widgetState.PushCpu(SystemMetrics.CpuUsage());
        if (needGpu)
        {
            _widgetState.PushGpu(_gpu.IsSupported ? _gpu.Utilization : double.NaN, _gpu.DedicatedBytes);
        }
        if (needMem)
        {
            var (load, used, totalBytes) = SystemMetrics.Memory();
            _widgetState.PushMemory(load, used, totalBytes);
        }
        if (needBin && (_widgetTick % 3 == 0 || _widgetState.RecycleItems < 0 || _forceBinRefresh))
        {
            _forceBinRefresh = false;
            var (items, bytes) = RecycleBin.Query();
            bool changed = (items > 0) != (_widgetState.RecycleItems > 0);
            // Emptied (from the dock or from Explorer): play the empty animation.
            if (_widgetState.RecycleItems > 0 && items == 0) StartBinEmptyAnimation();
            _widgetState.RecycleItems = items;
            _widgetState.RecycleBytes = bytes;
            if (changed) _widgetState.RecycleIcon = null;
        }
        if (needBattery && _widgetTick % 10 == 1) _widgetState.Battery = SystemMetrics.Battery();
        if (needKill && (_widgetState.Adapters == null || _widgetTick % 4 == 0)) RefreshAdapters();
        if (needVolume) ReadVolume();
        if (needMedia) MediaService.Get();

        _widgetState.Fahrenheit = _settings.TemperatureFahrenheit;
        _widgetState.NetworkBits = _settings.NetworkBits;
        if (needTemps)
        {
            _widgetState.SensorStatus = _sensors.Status;
            _widgetState.CpuTemp = _sensors.CpuTemp;
            _widgetState.GpuTemp = _sensors.GpuTemp;
            _widgetState.GpuHotSpot = _sensors.GpuHotSpot;
            _widgetState.MemoryTemp = _sensors.MemoryTemp;
            _widgetState.CpuName = _sensors.CpuName;
            _widgetState.GpuName = _sensors.GpuName;
        }
        if (needNet)
        {
            _widgetState.PushNetwork(_net.DownBytesPerSec, _net.UpBytesPerSec);
        }

        if (_widgetTick % 5 == 0) RefreshStackPreviews(force: false);

        _panelDirty = true;
        _surface.InvalidateVisual();
    }

    private void ReadVolume()
    {
        _widgetState.Volume = AudioVolume.Read();
        _widgetState.VolumeDevice = AudioVolume.DeviceName;
    }

    /// <summary>Volume widget: wheel notches change the level in 2% steps (as Windows' volume keys do).</summary>
    private void AdjustVolume(int wheelDelta)
    {
        AudioVolume.Adjust(wheelDelta / 120.0 * 0.02);
        ReadVolume();
        _panelDirty = true;
        _surface.InvalidateVisual();
    }

    private void ToggleMute()
    {
        AudioVolume.ToggleMute();
        ReadVolume();
        _panelDirty = true;
        _surface.InvalidateVisual();
    }

    private void RefreshStackPreviews(bool force)
    {
        foreach (var e in _entries)
        {
            if (e.Item.Kind != DockItemKind.Stack || e.Item.StackShowFolderIcon || string.IsNullOrEmpty(e.Item.Target)) continue;
            try
            {
                var dir = Environment.ExpandEnvironmentVariables(e.Item.Target);
                if (!Directory.Exists(dir)) continue;
                var stamp = Directory.GetLastWriteTimeUtc(dir);
                if (!force && stamp == e.StackStamp && e.StackPreview.Count > 0) continue;
                e.StackStamp = stamp;
                var newest = StackPopup.ListFolder(dir, StackSort.DateModified, false, 3);
                e.StackPreview = newest
                    .Select(p => IconService.GetShellItemImage(p, 128, thumbnail: true) ?? IconService.Get(p))
                    .Where(i => i != null).Cast<ImageSource>().ToList();
            }
            catch (Exception ex)
            {
                Log.Write("Stack preview failed: " + ex.Message);
            }
        }
    }
}
