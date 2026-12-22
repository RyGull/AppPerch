using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using AppPerch.Models;
using AppPerch.Services;
using AppPerch.UI;

namespace AppPerch.Widgets;

public sealed class WidgetState
{
    public DateTime Now { get; set; } = DateTime.Now;
    public double Cpu { get; private set; }
    public List<double> CpuHistory { get; } = new();
    public double MemoryLoad { get; set; }
    public ulong MemoryUsed { get; set; }
    public ulong MemoryTotal { get; set; }
    public long RecycleItems { get; set; } = -1;
    public long RecycleBytes { get; set; }
    public ImageSource? RecycleIcon { get; set; }
    public (double level, bool charging)? Battery { get; set; }

    /// <summary>GPU busiest-engine utilisation 0..1; NaN = not available.</summary>
    public double Gpu { get; private set; } = double.NaN;
    public List<double> GpuHistory { get; } = new();
    public long GpuDedicatedBytes { get; private set; }

    public void PushGpu(double v, long dedicatedBytes)
    {
        Gpu = v;
        GpuDedicatedBytes = dedicatedBytes;
        if (double.IsNaN(v)) return;
        GpuHistory.Add(v);
        if (GpuHistory.Count > 30) GpuHistory.RemoveAt(0);
    }

    /// <summary>Physical adapters for the kill switch (refreshed in the background); null until first read.</summary>
    public List<NetAdapter>? Adapters { get; set; }
    public bool KillSwitchBusy { get; set; }

    /// <summary>Default playback device: level 0..1 and mute; null = no device.</summary>
    public (double level, bool muted)? Volume { get; set; }
    public string? VolumeDevice { get; set; }

    public ImageSource? SnipIcon { get; set; }
    public bool SnipIconTried { get; set; }

    /// <summary>Recycle-bin "emptied" animation progress 0..1, or -1 when idle (set per frame).</summary>
    public double BinAnim { get; set; } = -1;
    /// <summary>Unit vector pointing away from the docked screen edge (set per frame).</summary>
    public (double dx, double dy) Outward { get; set; } = (0, -1);

    public double CpuTemp { get; set; } = double.NaN;
    public double GpuTemp { get; set; } = double.NaN;
    public double GpuHotSpot { get; set; } = double.NaN;
    public double MemoryTemp { get; set; } = double.NaN;
    public string? CpuName { get; set; }
    public string? GpuName { get; set; }
    public SensorStatus SensorStatus { get; set; }
    public bool Fahrenheit { get; set; }

    public double NetDown { get; private set; }
    public double NetUp { get; private set; }
    public bool NetworkBits { get; set; }
    public List<double> NetDownHistory { get; } = new();
    public List<double> NetUpHistory { get; } = new();

    public void PushNetwork(double down, double up)
    {
        NetDown = down;
        NetUp = up;
        NetDownHistory.Add(down);
        NetUpHistory.Add(up);
        if (NetDownHistory.Count > 30) NetDownHistory.RemoveAt(0);
        if (NetUpHistory.Count > 30) NetUpHistory.RemoveAt(0);
    }

    public void PushCpu(double v)
    {
        Cpu = v;
        CpuHistory.Add(v);
        if (CpuHistory.Count > 30) CpuHistory.RemoveAt(0);
    }
}

/// <summary>Draws live widgets into an icon-sized rect. All geometry scales with the rect so zoom just works.</summary>
public static class WidgetRenderer
{
    public static void Draw(DrawingContext dc, DockEntry e, Rect r, DockTheme theme, WidgetState s, double pixelsPerDip)
    {
        // A custom icon overrides the built-in drawing (except live text widgets).
        if (e.Icon != null && e.Item.Widget is WidgetKind.RecycleBin or WidgetKind.Power or WidgetKind.ShowDesktop or WidgetKind.Snip)
        {
            dc.DrawImage(e.Icon, r);
            return;
        }

        switch (e.Item.Widget)
        {
            case WidgetKind.Clock: DrawClock(dc, e, r, theme, s, pixelsPerDip); break;
            case WidgetKind.Cpu: DrawGauge(dc, r, theme, s.Cpu, "CPU", pixelsPerDip, s.CpuHistory); break;
            case WidgetKind.Gpu: DrawGauge(dc, r, theme, s.Gpu, "GPU", pixelsPerDip, s.GpuHistory); break;
            case WidgetKind.Memory: DrawGauge(dc, r, theme, s.MemoryLoad, "RAM", pixelsPerDip, null); break;
            case WidgetKind.RecycleBin: DrawRecycleBin(dc, r, theme, s, pixelsPerDip); break;
            case WidgetKind.Power: DrawPower(dc, r, theme); break;
            case WidgetKind.ShowDesktop: DrawShowDesktop(dc, r, theme); break;
            case WidgetKind.Battery: DrawBattery(dc, r, theme, s, pixelsPerDip); break;
            case WidgetKind.CpuTemp: DrawTemp(dc, r, theme, s.CpuTemp, "CPU", 70, 85, s.Fahrenheit, pixelsPerDip); break;
            case WidgetKind.GpuTemp: DrawTemp(dc, r, theme, s.GpuTemp, "GPU", 70, 83, s.Fahrenheit, pixelsPerDip); break;
            case WidgetKind.MemoryTemp: DrawTemp(dc, r, theme, s.MemoryTemp, "RAM", 55, 70, s.Fahrenheit, pixelsPerDip); break;
            case WidgetKind.Network: DrawNetwork(dc, r, theme, s, s.NetworkBits, pixelsPerDip); break;
            case WidgetKind.CpuCombo: DrawCombo(dc, r, theme, s.Cpu, s.CpuTemp, "CPU", 70, 85, s, pixelsPerDip, s.CpuHistory); break;
            case WidgetKind.GpuCombo: DrawCombo(dc, r, theme, s.Gpu, s.GpuTemp, "GPU", 70, 83, s, pixelsPerDip, s.GpuHistory); break;
            case WidgetKind.Snip: DrawSnip(dc, r, theme, s); break;
            case WidgetKind.KillSwitch: DrawKillSwitch(dc, r, theme, e.Item, s, pixelsPerDip); break;
            case WidgetKind.MemoryCombo: DrawCombo(dc, r, theme, s.MemoryLoad, s.MemoryTemp, "RAM", 55, 70, s, pixelsPerDip, null); break;
            case WidgetKind.Volume: DrawVolume(dc, r, theme, s, pixelsPerDip); break;
            case WidgetKind.Weather: DrawWeather(dc, r, theme, e.Item, s, pixelsPerDip); break;
            case WidgetKind.Media: DrawMedia(dc, r, theme, pixelsPerDip); break;
        }
    }

    public static string Tooltip(DockItem item, WidgetState s) => item.Widget switch
    {
        WidgetKind.Clock => s.Now.ToString("dddd, d MMMM yyyy", CultureInfo.CurrentCulture),
        WidgetKind.CpuTemp => TempTip("CPU", s.CpuTemp, s, s.CpuName),
        WidgetKind.GpuTemp => TempTip("GPU", s.GpuTemp, s, s.GpuName) + (double.IsNaN(s.GpuHotSpot) ? "" : $", hot spot {FormatTemp(s.GpuHotSpot, s.Fahrenheit)}"),
        WidgetKind.MemoryTemp => TempTip("Memory", s.MemoryTemp, s, null),
        WidgetKind.Network => $"Download {NetworkMonitor.Format(s.NetDown, s.NetworkBits)}, upload {NetworkMonitor.Format(s.NetUp, s.NetworkBits)}",
        WidgetKind.Cpu => $"CPU {s.Cpu:P0}",
        WidgetKind.Gpu => double.IsNaN(s.Gpu)
            ? "GPU usage not available on this system"
            : $"GPU {s.Gpu:P0} (busiest engine)" + (s.GpuDedicatedBytes > 0 ? $" – {s.GpuDedicatedBytes / 1073741824.0:0.0} GB VRAM in use" : ""),
        WidgetKind.Memory => $"Memory {s.MemoryLoad:P0} – {Gb(s.MemoryUsed)} of {Gb(s.MemoryTotal)}",
        WidgetKind.RecycleBin => s.RecycleItems > 0 ? $"Recycle Bin – {s.RecycleItems} item(s), {Mb(s.RecycleBytes)}" : "Recycle Bin – empty",
        WidgetKind.Battery => s.Battery is { } b ? $"Battery {b.level:P0}{(b.charging ? " (charging)" : "")}" : "No battery",
        WidgetKind.Volume => s.Volume is { } v
            ? (v.muted ? "Volume muted" : $"Volume {v.level:P0}") + (s.VolumeDevice != null ? $" – {s.VolumeDevice}" : "")
            : "No playback device",
        WidgetKind.Weather => WeatherService.Get(item) is { } w
            ? $"{item.WeatherPlace}: {FormatTemp(w.Temperature, s.Fahrenheit)}, {WeatherService.Describe(w.Code)}"
            : item.WeatherPlace ?? "Weather – no location set",
        WidgetKind.Media => MediaService.Current is { } m && (m.Title.Length > 0 || m.Artist.Length > 0)
            ? (m.Artist.Length > 0 ? $"{m.Title} – {m.Artist}" : m.Title)
            : "Nothing playing",
        _ => item.DisplayName,
    };

    /// <summary>Multi-line detail card shown when hovering a widget (first line is the title).</summary>
    public static string HoverText(DockItem item, WidgetState s)
    {
        string Temp(double c) => double.IsNaN(c) ? "unavailable" + TempReason(s) : FormatTemp(c, s.Fahrenheit);
        string Pct(double v) => double.IsNaN(v) ? "unavailable" : $"{v:P0}";
        switch (item.Widget)
        {
            case WidgetKind.Cpu:
            case WidgetKind.CpuTemp:
            case WidgetKind.CpuCombo:
                return $"CPU{(s.CpuName != null ? " – " + s.CpuName : "")}\nUsage  {Pct(s.Cpu)}\nTemperature  {Temp(s.CpuTemp)}";
            case WidgetKind.Gpu:
            case WidgetKind.GpuTemp:
            case WidgetKind.GpuCombo:
                var g = $"GPU{(s.GpuName != null ? " – " + s.GpuName : "")}\nUsage  {Pct(s.Gpu)} (busiest engine)\nTemperature  {Temp(s.GpuTemp)}";
                if (!double.IsNaN(s.GpuHotSpot)) g += $"\nHot spot  {FormatTemp(s.GpuHotSpot, s.Fahrenheit)}";
                if (s.GpuDedicatedBytes > 0) g += $"\nVideo memory  {s.GpuDedicatedBytes / 1073741824.0:0.0} GB in use";
                return g;
            case WidgetKind.Memory:
            case WidgetKind.MemoryTemp:
            case WidgetKind.MemoryCombo:
                return $"Memory\nUsage  {Pct(s.MemoryLoad)} ({Gb(s.MemoryUsed)} of {Gb(s.MemoryTotal)})\nTemperature  {Temp(s.MemoryTemp)}";
            case WidgetKind.KillSwitch:
            {
                bool killed = item.KillSwitchDisabled is { Count: > 0 };
                var lines = new List<string> { killed ? "Network KILLED – click to restore" : "Network kill switch – click to cut" };
                if (s.Adapters == null) lines.Add("Reading adapters…");
                else
                {
                    foreach (var a in s.Adapters.Where(a => !a.IsWifi || item.KillSwitchWifi))
                        lines.Add($"{a.Name}  {(a.Disabled ? "disabled" : a.Connected ? "connected" : "enabled, not connected")}");
                    if (!item.KillSwitchWifi && s.Adapters.Any(a => a.IsWifi)) lines.Add("Wi-Fi not included (right-click to include)");
                }
                lines.Add("Each toggle asks for administrator permission");
                return string.Join("\n", lines);
            }
            case WidgetKind.Network:
                return $"Network\nDownload  {NetworkMonitor.Format(s.NetDown, s.NetworkBits)}\nUpload  {NetworkMonitor.Format(s.NetUp, s.NetworkBits)}";
            case WidgetKind.Clock:
                return $"{s.Now.ToString("dddd", CultureInfo.CurrentCulture)}\n{s.Now.ToString("D", CultureInfo.CurrentCulture)}";
            case WidgetKind.Weather:
            {
                if (item.WeatherLatitude == null) return "Weather\nNo location set\nRight-click → Set location…";
                var w = WeatherService.Get(item);
                if (w == null)
                    return $"Weather – {item.WeatherPlace}\n" + (WeatherService.Error(item) is { } err ? $"Not available: {err}" : "Loading…");
                string wind = s.Fahrenheit ? $"{w.WindKmh / 1.609344:0} mph" : $"{w.WindKmh:0} km/h";
                return $"Weather – {item.WeatherPlace}\n{WeatherService.Describe(w.Code)}" +
                       $"\nNow  {FormatTemp(w.Temperature, s.Fahrenheit)} (feels like {FormatTemp(w.FeelsLike, s.Fahrenheit)})" +
                       $"\nToday  {FormatTemp(w.High, s.Fahrenheit)} / {FormatTemp(w.Low, s.Fahrenheit)}" +
                       $"\nHumidity  {w.Humidity}%, wind {wind}" +
                       $"\nUpdated {w.FetchedAt.ToLocalTime():t} from Open-Meteo";
            }
            case WidgetKind.Media:
            {
                if (MediaService.Current is not { } m || (m.Title.Length == 0 && m.Artist.Length == 0))
                    return "Now playing\nNothing is playing";
                var lines = $"Now playing{(m.AppName.Length > 0 ? " – " + m.AppName : "")}\n{(m.Title.Length > 0 ? m.Title : "Untitled")}";
                if (m.Artist.Length > 0) lines += $"\n{m.Artist}";
                return lines + (m.Playing ? "\nClick to pause, middle-click for the next track" : "\nPaused – click to play");
            }
            case WidgetKind.Volume:
                if (s.Volume is not { } vol) return "Volume\nNo playback device";
                return $"Volume\nLevel  {vol.level:P0}{(vol.muted ? " (muted)" : "")}" +
                       (s.VolumeDevice != null ? $"\nDevice  {s.VolumeDevice}" : "") +
                       "\nScroll to change, click to mute";
            default:
                return Tooltip(item, s);
        }
    }

    private static string TempReason(WidgetState s) => s.SensorStatus switch
    {
        SensorStatus.NotInstalled => " (needs sensor service)",
        SensorStatus.NotRunning => " (sensor service not running)",
        SensorStatus.Outdated => " (update sensor service)",
        SensorStatus.DriverMissing => " (needs PawnIO driver)",
        SensorStatus.Starting => " (starting…)",
        _ => "",
    };

    /// <summary>
    /// Usage + temperature in one tile: outer 270° ring = usage, inner ring = temperature (colour-coded),
    /// usage number in the middle, temperature underneath, label in the ring's gap.
    /// </summary>
    private static void DrawCombo(DrawingContext dc, Rect r, DockTheme theme, double usage, double celsius, string label,
        double warm, double hot, WidgetState s, double ppd, List<double>? history)
    {
        Tile(dc, r, theme);
        var fg = Fg(theme);
        var track = new SolidColorBrush(Color.FromArgb(0x38, fg.R, fg.G, fg.B));
        var center = new Point(r.Left + r.Width / 2, r.Top + r.Height / 2);
        bool noUsage = double.IsNaN(usage), noTemp = double.IsNaN(celsius);
        var loadColor = noUsage ? fg : usage > 0.9 ? Color.FromRgb(0xE8, 0x4B, 0x3C) : usage > 0.7 ? Color.FromRgb(0xF2, 0xA6, 0x1D) : theme.WidgetAcc;
        var tempColor = noTemp ? fg : TempColor(celsius, warm, hot);

        if (history is { Count: > 1 })
        {
            double max = 1;
            Spark(dc, r, history, max, Color.FromArgb(0x30, loadColor.R, loadColor.G, loadColor.B));
        }

        double outerR = r.Width * 0.38, outerT = r.Width * 0.075;
        double innerR = r.Width * 0.27, innerT = r.Width * 0.055;
        Pen P(Brush b, double t) => new(b, t) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
        DrawGaugeArc(dc, center, outerR, 1, P(track, outerT));
        DrawGaugeArc(dc, center, innerR, 1, P(track, innerT));
        if (!noUsage) DrawGaugeArc(dc, center, outerR, Math.Clamp(usage, 0.01, 1), P(new SolidColorBrush(loadColor), outerT));
        if (!noTemp) DrawGaugeArc(dc, center, innerR, Math.Clamp((celsius - 20) / 80, 0.02, 1), P(new SolidColorBrush(tempColor), innerT));

        string pct = noUsage ? "–" : $"{usage * 100:0}%";
        Centered(dc, Text(pct, r.Height * 0.16, fg, FontWeights.SemiBold, ppd), center.X, center.Y - r.Height * 0.055);
        string t = noTemp ? "–°" : s.Fahrenheit ? $"{celsius * 9 / 5 + 32:0}°" : $"{celsius:0}°";
        Centered(dc, Text(t, r.Height * 0.12, noTemp ? Color.FromArgb(0x90, fg.R, fg.G, fg.B) : tempColor, FontWeights.SemiBold, ppd),
            center.X, center.Y + r.Height * 0.09);
        Centered(dc, Text(label, r.Height * 0.1, fg, FontWeights.Normal, ppd), center.X, r.Bottom - r.Height * 0.12);
    }

    private static string TempTip(string what, double c, WidgetState s, string? name)
    {
        if (!double.IsNaN(c)) return $"{what} temperature {FormatTemp(c, s.Fahrenheit)}" + (name != null ? $" ({name})" : "");
        return $"{what} temperature unavailable – " + s.SensorStatus switch
        {
            SensorStatus.NotInstalled => "install the sensor service (Settings → Widgets)",
            SensorStatus.NotRunning => "the sensor service isn't running",
            SensorStatus.Outdated => "update the sensor service (Settings → Widgets)",
            SensorStatus.DriverMissing => "install the PawnIO sensor driver (Settings → Widgets)",
            SensorStatus.Starting => "sensors are starting",
            SensorStatus.Failed => "sensors failed to start (see Settings → Widgets)",
            _ => what == "Memory" ? "no DIMM temperature sensor found (most DDR4 modules have none)" : "no sensor found",
        };
    }

    private static string Gb(ulong b) => $"{b / 1073741824.0:0.0} GB";

    private static string Mb(long b) => b > 1073741824 ? $"{b / 1073741824.0:0.0} GB" : $"{b / 1048576.0:0} MB";

    private static void Tile(DrawingContext dc, Rect r, DockTheme theme)
    {
        double rad = r.Width * 0.22;
        var top = theme.IsDark ? Color.FromArgb(0xF0, 0x3A, 0x3A, 0x3E) : Color.FromArgb(0xF5, 0xFF, 0xFF, 0xFF);
        var bottom = theme.IsDark ? Color.FromArgb(0xF0, 0x24, 0x24, 0x28) : Color.FromArgb(0xF5, 0xE8, 0xE8, 0xEC);
        var fill = new LinearGradientBrush(top, bottom, 90);
        var pen = new Pen(new SolidColorBrush(theme.IsDark ? Color.FromArgb(0x40, 255, 255, 255) : Color.FromArgb(0x30, 0, 0, 0)), Math.Max(0.6, r.Width / 80));
        dc.DrawRoundedRectangle(fill, pen, r, rad, rad);
    }

    private static Color Fg(DockTheme theme) => theme.IsDark ? Colors.White : Color.FromRgb(0x1A, 0x1A, 0x1A);

    private static FormattedText Text(string s, double size, Color c, FontWeight w, double ppd) =>
        new(s, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
            new Typeface(new FontFamily("Segoe UI Variable Display, Segoe UI"), FontStyles.Normal, w, FontStretches.Normal),
            Math.Max(1, size), new SolidColorBrush(c), ppd);

    private static void Centered(DrawingContext dc, FormattedText ft, double cx, double cy) =>
        dc.DrawText(ft, new Point(cx - ft.Width / 2, cy - ft.Height / 2));

    /// <summary>Time text and AM/PM designator for a clock item (designator empty when not shown).</summary>
    public static (string time, string ampm) ClockText(DockItem item, DateTime now)
    {
        var dtf = CultureInfo.CurrentCulture.DateTimeFormat;
        string sys = dtf.ShortTimePattern;
        bool sysHas12h = sys.Contains('t');
        bool showAmPm = item.ShowAmPm ?? sysHas12h;

        string fmt;
        if (!string.IsNullOrWhiteSpace(item.Format))
            fmt = item.Format!.Replace(" tt", "").Replace("tt", "").Trim();
        else if (showAmPm && !sysHas12h)
            fmt = "h:mm"; // AM/PM forced on while Windows uses a 24-hour format
        else
            fmt = sys.Replace(" tt", "").Replace("tt ", "").Replace("tt", "").Trim();

        string time;
        try { time = now.ToString(fmt, CultureInfo.CurrentCulture); }
        catch (FormatException) { time = now.ToString("HH:mm", CultureInfo.CurrentCulture); }

        string ampm = string.Empty;
        if (showAmPm)
        {
            ampm = now.ToString("tt", CultureInfo.CurrentCulture);
            if (string.IsNullOrEmpty(ampm)) ampm = now.ToString("tt", CultureInfo.InvariantCulture); // 24h cultures have no designators
        }
        return (time, ampm);
    }

    private static void DrawClock(DrawingContext dc, DockEntry e, Rect r, DockTheme theme, WidgetState s, double ppd)
    {
        Tile(dc, r, theme);
        var fg = Fg(theme);
        var (time, ampm) = ClockText(e.Item, s.Now);

        // Header band in the accent colour with the weekday, like a calendar tile.
        double band = r.Height * 0.28;
        var bandRect = new Rect(r.Left, r.Top, r.Width, band);
        dc.PushClip(new RectangleGeometry(r, r.Width * 0.22, r.Width * 0.22));
        dc.DrawRectangle(new SolidColorBrush(theme.WidgetAcc), null, bandRect);
        dc.Pop();
        Centered(dc, Text(s.Now.ToString("ddd d", CultureInfo.CurrentCulture).ToUpperInvariant(), band * 0.58, Colors.White, FontWeights.SemiBold, ppd),
            r.Left + r.Width / 2, r.Top + band / 2);

        double body = r.Height - band;
        double cx = r.Left + r.Width / 2;
        if (string.IsNullOrEmpty(ampm))
        {
            var ft = Text(time, r.Height * 0.36, fg, FontWeights.SemiBold, ppd);
            if (ft.Width > r.Width * 0.9) ft.SetFontSize(r.Height * 0.36 * r.Width * 0.9 / ft.Width);
            Centered(dc, ft, cx, r.Top + band + body / 2);
        }
        else
        {
            var ft = Text(time, r.Height * 0.32, fg, FontWeights.SemiBold, ppd);
            if (ft.Width > r.Width * 0.9) ft.SetFontSize(r.Height * 0.32 * r.Width * 0.9 / ft.Width);
            Centered(dc, ft, cx, r.Top + band + body * 0.40);
            var sub = Color.FromArgb(0xB0, fg.R, fg.G, fg.B);
            Centered(dc, Text(ampm, r.Height * 0.15, sub, FontWeights.SemiBold, ppd), cx, r.Top + band + body * 0.80);
        }
    }

    private static Color TempColor(double c, double warm, double hot) =>
        c >= hot ? Color.FromRgb(0xE8, 0x4B, 0x3C) : c >= warm ? Color.FromRgb(0xF2, 0xA6, 0x1D) : Color.FromRgb(0x3C, 0xC4, 0x7A);

    public static string FormatTemp(double celsius, bool fahrenheit) =>
        double.IsNaN(celsius) ? "–" : fahrenheit ? $"{celsius * 9 / 5 + 32:0}°F" : $"{celsius:0}°C";

    /// <summary>Temperature gauge: arc spans 20–100 °C, coloured by warm/hot thresholds.</summary>
    private static void DrawTemp(DrawingContext dc, Rect r, DockTheme theme, double celsius, string label, double warm, double hot, bool fahrenheit, double ppd)
    {
        Tile(dc, r, theme);
        var fg = Fg(theme);
        var center = new Point(r.Left + r.Width / 2, r.Top + r.Height / 2);
        double radius = r.Width * 0.34, thick = r.Width * 0.09;
        bool na = double.IsNaN(celsius);
        var acc = na ? fg : TempColor(celsius, warm, hot);

        // 270° gauge opening at the bottom.
        DrawGaugeArc(dc, center, radius, 1, new Pen(new SolidColorBrush(Color.FromArgb(0x40, fg.R, fg.G, fg.B)), thick) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round });
        if (!na)
            DrawGaugeArc(dc, center, radius, Math.Clamp((celsius - 20) / 80, 0.02, 1),
                new Pen(new SolidColorBrush(acc), thick) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round });

        string value = na ? "–" : fahrenheit ? $"{celsius * 9 / 5 + 32:0}°" : $"{celsius:0}°";
        Centered(dc, Text(value, r.Height * 0.22, fg, FontWeights.SemiBold, ppd), center.X, center.Y - r.Height * 0.02);
        Centered(dc, Text(label, r.Height * 0.12, fg, FontWeights.Normal, ppd), center.X, r.Bottom - r.Height * 0.17);
    }

    private static void DrawGaugeArc(DrawingContext dc, Point c, double radius, double fraction, Pen pen)
    {
        const double sweepTotal = 270;
        double a0 = (135) * Math.PI / 180;               // bottom-left
        double a1 = (135 + sweepTotal * fraction) * Math.PI / 180;
        var p0 = new Point(c.X + radius * Math.Cos(a0), c.Y + radius * Math.Sin(a0));
        var p1 = new Point(c.X + radius * Math.Cos(a1), c.Y + radius * Math.Sin(a1));
        var g = new StreamGeometry();
        using (var ctx = g.Open())
        {
            ctx.BeginFigure(p0, false, false);
            ctx.ArcTo(p1, new Size(radius, radius), 0, sweepTotal * fraction > 180, SweepDirection.Clockwise, true, true);
        }
        g.Freeze();
        dc.DrawGeometry(null, pen, g);
    }

    /// <summary>Network tile: download and upload rates over a dual sparkline.</summary>
    private static void DrawNetwork(DrawingContext dc, Rect r, DockTheme theme, WidgetState s, bool bits, double ppd)
    {
        Tile(dc, r, theme);
        var fg = Fg(theme);
        var down = theme.WidgetAcc;
        var up = Color.FromRgb(0x3C, 0xC4, 0x7A);

        double max = 1;
        foreach (var v in s.NetDownHistory) max = Math.Max(max, v);
        foreach (var v in s.NetUpHistory) max = Math.Max(max, v);
        Spark(dc, r, s.NetDownHistory, max, Color.FromArgb(0x40, down.R, down.G, down.B));
        Spark(dc, r, s.NetUpHistory, max, Color.FromArgb(0x40, up.R, up.G, up.B));

        void Row(string arrow, double rate, Color c, double y)
        {
            var text = NetworkMonitor.Format(rate, bits);
            double size = r.Height * 0.15;
            var ft = Text($"{arrow} {text}", size, fg, FontWeights.SemiBold, ppd);
            if (ft.Width > r.Width * 0.9)
            {
                size *= r.Width * 0.9 / ft.Width;
                ft = Text($"{arrow} {text}", size, fg, FontWeights.SemiBold, ppd);
            }
            var a = Text(arrow, size, c, FontWeights.SemiBold, ppd); // coloured arrow drawn over the white one
            double x = r.Left + (r.Width - ft.Width) / 2;
            dc.DrawText(ft, new Point(x, y - ft.Height / 2));
            dc.DrawText(a, new Point(x, y - ft.Height / 2));
        }
        Row("↓", s.NetDown, down, r.Top + r.Height * 0.36);
        Row("↑", s.NetUp, up, r.Top + r.Height * 0.64);
    }

    private static void Spark(DrawingContext dc, Rect r, List<double> history, double max, Color c)
    {
        if (history.Count < 2) return;
        var g = new StreamGeometry();
        using (var ctx = g.Open())
        {
            double left = r.Left + r.Width * 0.08, w = r.Width * 0.84, bottom = r.Bottom - r.Height * 0.1, h = r.Height * 0.7;
            ctx.BeginFigure(new Point(left, bottom), true, true);
            for (int i = 0; i < history.Count; i++)
                ctx.LineTo(new Point(left + w * i / (history.Count - 1), bottom - h * history[i] / max), true, true);
            ctx.LineTo(new Point(left + w, bottom), true, true);
        }
        g.Freeze();
        dc.DrawGeometry(new SolidColorBrush(c), null, g);
    }

    private static void DrawGauge(DrawingContext dc, Rect r, DockTheme theme, double value, string label, double ppd, List<double>? history)
    {
        Tile(dc, r, theme);
        var fg = Fg(theme);
        bool na = double.IsNaN(value);
        if (na) value = 0;
        var acc = value > 0.9 ? Color.FromRgb(0xE8, 0x4B, 0x3C) : value > 0.7 ? Color.FromRgb(0xF2, 0xA6, 0x1D) : theme.WidgetAcc;

        // Sparkline behind the ring.
        if (history is { Count: > 1 })
        {
            var g = new StreamGeometry();
            using (var c = g.Open())
            {
                double left = r.Left + r.Width * 0.1, w = r.Width * 0.8, bottom = r.Bottom - r.Height * 0.12, h = r.Height * 0.5;
                c.BeginFigure(new Point(left, bottom), true, true);
                for (int i = 0; i < history.Count; i++)
                    c.LineTo(new Point(left + w * i / (history.Count - 1), bottom - h * history[i]), true, true);
                c.LineTo(new Point(left + w, bottom), true, true);
            }
            g.Freeze();
            dc.DrawGeometry(new SolidColorBrush(Color.FromArgb(0x38, acc.R, acc.G, acc.B)), null, g);
        }

        double thick = r.Width * 0.09;
        var center = new Point(r.Left + r.Width / 2, r.Top + r.Height / 2);
        double radius = r.Width * 0.34;
        dc.DrawEllipse(null, new Pen(new SolidColorBrush(Color.FromArgb(0x40, fg.R, fg.G, fg.B)), thick), center, radius, radius);
        DrawArc(dc, center, radius, Math.Clamp(value, 0, 1), new Pen(new SolidColorBrush(acc), thick) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round });

        Centered(dc, Text(na ? "–" : $"{value * 100:0}", r.Height * 0.22, fg, FontWeights.SemiBold, ppd), center.X, center.Y - r.Height * 0.02);
        Centered(dc, Text(label, r.Height * 0.12, fg, FontWeights.Normal, ppd), center.X, center.Y + r.Height * 0.16);
    }

    private static void DrawArc(DrawingContext dc, Point c, double radius, double fraction, Pen pen)
    {
        if (fraction <= 0.001) return;
        if (fraction >= 0.999)
        {
            dc.DrawEllipse(null, pen, c, radius, radius);
            return;
        }
        double a0 = -Math.PI / 2, a1 = a0 + fraction * 2 * Math.PI;
        var p0 = new Point(c.X + radius * Math.Cos(a0), c.Y + radius * Math.Sin(a0));
        var p1 = new Point(c.X + radius * Math.Cos(a1), c.Y + radius * Math.Sin(a1));
        var g = new StreamGeometry();
        using (var ctx = g.Open())
        {
            ctx.BeginFigure(p0, false, false);
            ctx.ArcTo(p1, new Size(radius, radius), 0, fraction > 0.5, SweepDirection.Clockwise, true, true);
        }
        g.Freeze();
        dc.DrawGeometry(null, pen, g);
    }

    private static void DrawRecycleBin(DrawingContext dc, Rect r, DockTheme theme, WidgetState s, double ppd)
    {
        if (s.RecycleIcon == null)
        {
            // SIID_RECYCLER = 31, SIID_RECYCLERFULL = 32
            s.RecycleIcon = IconService.LoadStock(s.RecycleItems > 0 ? 32u : 31u)
                ?? IconService.GetShellItemImage(RecycleBin.ShellPath);
        }
        if (s.RecycleIcon == null) return;

        double t = s.BinAnim;
        if (t < 0)
        {
            dc.DrawImage(s.RecycleIcon, r);
            return;
        }

        // Emptied: the bin rattles (decaying wobble + a squash), scraps of paper burst out away from the
        // screen edge and fade, then it settles as the empty icon.
        var c = new Point(r.Left + r.Width / 2, r.Bottom - r.Height * 0.1);
        double wobble = Math.Sin(t * Math.PI * 7) * 11 * Math.Pow(1 - t, 1.6);
        double squash = 1 + Math.Sin(Math.Min(1, t * 3) * Math.PI) * 0.08;
        dc.PushTransform(new RotateTransform(wobble, c.X, c.Y));
        dc.PushTransform(new ScaleTransform(1 / squash, squash, c.X, c.Y));
        dc.DrawImage(s.RecycleIcon, r);
        dc.Pop();
        dc.Pop();

        var (ox, oy) = s.Outward;
        double px = -oy, py = ox; // perpendicular, for sideways spread
        var mouth = new Point(r.Left + r.Width / 2 + ox * r.Height * 0.25, r.Top + r.Height / 2 + oy * r.Height * 0.25);
        var paper = theme.IsDark ? Color.FromRgb(0xF4, 0xF4, 0xF0) : Color.FromRgb(0xFF, 0xFF, 0xFF);
        var edge = new Pen(new SolidColorBrush(Color.FromArgb(0x60, 0x80, 0x80, 0x80)), Math.Max(0.5, r.Width / 90));
        for (int i = 0; i < 7; i++)
        {
            double delay = i * 0.045;
            double pt = Math.Clamp((t - delay) / 0.75, 0, 1);
            if (pt <= 0 || pt >= 1) continue;
            double side = (i - 3) / 3.0;                        // -1 .. 1
            double up = r.Height * (0.55 + 0.35 * Math.Abs(Math.Sin(i * 1.7))) * Math.Sin(pt * Math.PI * 0.9);
            double across = r.Width * 0.55 * side * pt;
            var pos = new Point(mouth.X + ox * up + px * across, mouth.Y + oy * up + py * across);
            double size = r.Width * (0.11 + 0.04 * ((i * 37) % 3));
            byte a = (byte)(255 * (1 - pt));
            dc.PushTransform(new RotateTransform(pt * 360 * (i % 2 == 0 ? 1 : -1) + i * 40, pos.X, pos.Y));
            dc.DrawRoundedRectangle(new SolidColorBrush(Color.FromArgb(a, paper.R, paper.G, paper.B)),
                a > 40 ? edge : null, new Rect(pos.X - size / 2, pos.Y - size / 2, size, size * 0.8), size * 0.15, size * 0.15);
            dc.Pop();
        }
    }

    private static void DrawPower(DrawingContext dc, Rect r, DockTheme theme)
    {
        Tile(dc, r, theme);
        var c = new Point(r.Left + r.Width / 2, r.Top + r.Height / 2 + r.Height * 0.03);
        double radius = r.Width * 0.24;
        var pen = new Pen(new SolidColorBrush(theme.WidgetAcc), r.Width * 0.075) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
        // Open ring with a gap at the top, plus the vertical stroke.
        double gap = 0.62; // radians each side of top
        double a0 = -Math.PI / 2 + gap, a1 = -Math.PI / 2 - gap + 2 * Math.PI;
        var g = new StreamGeometry();
        using (var ctx = g.Open())
        {
            ctx.BeginFigure(new Point(c.X + radius * Math.Cos(a0), c.Y + radius * Math.Sin(a0)), false, false);
            ctx.ArcTo(new Point(c.X + radius * Math.Cos(a1), c.Y + radius * Math.Sin(a1)), new Size(radius, radius), 0, true, SweepDirection.Clockwise, true, true);
        }
        g.Freeze();
        dc.DrawGeometry(null, pen, g);
        dc.DrawLine(pen, new Point(c.X, c.Y - radius * 1.15), new Point(c.X, c.Y - radius * 0.25));
    }

    /// <summary>Snipping Tool's own icon when the shell provides it, otherwise a drawn pair of scissors.</summary>
    private static void DrawSnip(DrawingContext dc, Rect r, DockTheme theme, WidgetState s)
    {
        if (!s.SnipIconTried)
        {
            s.SnipIconTried = true;
            s.SnipIcon = IconService.GetShellItemImage(@"shell:AppsFolder\Microsoft.ScreenSketch_8wekyb3d8bbwe!App");
        }
        if (s.SnipIcon != null)
        {
            dc.DrawImage(s.SnipIcon, r);
            return;
        }

        Tile(dc, r, theme);
        var acc = theme.WidgetAcc;
        var fg = Fg(theme);
        var blade = new Pen(new SolidColorBrush(fg), r.Width * 0.06) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
        var ring = new Pen(new SolidColorBrush(acc), r.Width * 0.055);
        double cx = r.Left + r.Width / 2;
        var pivot = new Point(cx, r.Top + r.Height * 0.5);
        // Two blades crossing at the pivot, opening towards the top.
        dc.DrawLine(blade, new Point(cx - r.Width * 0.16, r.Top + r.Height * 0.66), new Point(cx + r.Width * 0.2, r.Top + r.Height * 0.2));
        dc.DrawLine(blade, new Point(cx + r.Width * 0.16, r.Top + r.Height * 0.66), new Point(cx - r.Width * 0.2, r.Top + r.Height * 0.2));
        dc.DrawEllipse(new SolidColorBrush(fg), null, pivot, r.Width * 0.035, r.Width * 0.035);
        // Finger rings.
        double ringR = r.Width * 0.1;
        dc.DrawEllipse(null, ring, new Point(cx - r.Width * 0.2, r.Top + r.Height * 0.74), ringR, ringR);
        dc.DrawEllipse(null, ring, new Point(cx + r.Width * 0.2, r.Top + r.Height * 0.74), ringR, ringR);
    }

    /// <summary>Kill switch: green globe while the network is live; red tile with a slash when killed.</summary>
    private static void DrawKillSwitch(DrawingContext dc, Rect r, DockTheme theme, DockItem item, WidgetState s, double ppd)
    {
        bool killed = item.KillSwitchDisabled is { Count: > 0 };
        var green = Color.FromRgb(0x2F, 0xB3, 0x5E);
        double rad = r.Width * 0.22;
        if (killed)
        {
            dc.DrawRoundedRectangle(new LinearGradientBrush(Color.FromRgb(0xE5, 0x4B, 0x3C), Color.FromRgb(0xA8, 0x23, 0x18), 90),
                new Pen(new SolidColorBrush(Color.FromArgb(0x60, 255, 255, 255)), Math.Max(0.6, r.Width / 80)), r, rad, rad);
        }
        else Tile(dc, r, theme);

        var c = new Point(r.Left + r.Width / 2, r.Top + r.Height * 0.43);
        double gr = r.Width * 0.24;
        var stroke = killed ? Colors.White : green;
        var pen = new Pen(new SolidColorBrush(stroke), r.Width * 0.05);
        // Globe: circle, equator, meridian ellipse.
        dc.DrawEllipse(null, pen, c, gr, gr);
        dc.DrawEllipse(null, pen, c, gr * 0.45, gr);
        dc.DrawLine(pen, new Point(c.X - gr, c.Y), new Point(c.X + gr, c.Y));
        if (killed)
        {
            var slash = new Pen(Brushes.White, r.Width * 0.075) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
            dc.DrawLine(slash, new Point(c.X - gr * 1.15, c.Y + gr * 1.15), new Point(c.X + gr * 1.15, c.Y - gr * 1.15));
        }

        string label = s.KillSwitchBusy ? "…" : killed ? "KILLED" : "LIVE";
        var ft = Text(label, r.Height * 0.13, killed ? Colors.White : green, FontWeights.Bold, ppd);
        Centered(dc, ft, c.X, r.Bottom - r.Height * 0.16);
    }

    private static void DrawShowDesktop(DrawingContext dc, Rect r, DockTheme theme)
    {
        Tile(dc, r, theme);
        var fg = Fg(theme);
        var pen = new Pen(new SolidColorBrush(fg), r.Width * 0.05) { LineJoin = PenLineJoin.Round, StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
        var screen = new Rect(r.Left + r.Width * 0.2, r.Top + r.Height * 0.24, r.Width * 0.6, r.Height * 0.4);
        dc.DrawRoundedRectangle(new SolidColorBrush(Color.FromArgb(0xC0, theme.WidgetAcc.R, theme.WidgetAcc.G, theme.WidgetAcc.B)), pen, screen, r.Width * 0.03, r.Width * 0.03);
        double cx = r.Left + r.Width / 2;
        dc.DrawLine(pen, new Point(cx, screen.Bottom), new Point(cx, screen.Bottom + r.Height * 0.1));
        dc.DrawLine(pen, new Point(cx - r.Width * 0.14, screen.Bottom + r.Height * 0.12), new Point(cx + r.Width * 0.14, screen.Bottom + r.Height * 0.12));
    }

    /// <summary>Speaker with one to three sound waves by level, or a red cross when muted; level underneath.</summary>
    private static void DrawVolume(DrawingContext dc, Rect r, DockTheme theme, WidgetState s, double ppd)
    {
        Tile(dc, r, theme);
        var fg = Fg(theme);
        var red = Color.FromRgb(0xE8, 0x4B, 0x3C);
        bool muted = s.Volume is { muted: true };
        double level = s.Volume?.level ?? 0;

        double w = r.Width, cy = r.Top + r.Height * 0.42;
        double left = r.Left + w * 0.2;
        var body = new SolidColorBrush(s.Volume == null ? Color.FromArgb(0x90, fg.R, fg.G, fg.B) : fg);
        // Speaker: a small box and a cone opening to the right.
        var g = new StreamGeometry();
        using (var ctx = g.Open())
        {
            ctx.BeginFigure(new Point(left, cy - w * 0.08), true, true);
            ctx.LineTo(new Point(left + w * 0.1, cy - w * 0.08), true, false);
            ctx.LineTo(new Point(left + w * 0.24, cy - w * 0.19), true, false);
            ctx.LineTo(new Point(left + w * 0.24, cy + w * 0.19), true, false);
            ctx.LineTo(new Point(left + w * 0.1, cy + w * 0.08), true, false);
            ctx.LineTo(new Point(left, cy + w * 0.08), true, false);
        }
        g.Freeze();
        dc.DrawGeometry(body, new Pen(body, w * 0.02) { LineJoin = PenLineJoin.Round }, g);

        double wx = left + w * 0.3;
        if (muted)
        {
            var x = new Pen(new SolidColorBrush(red), w * 0.055) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
            double d = w * 0.09, cx = wx + w * 0.11;
            dc.DrawLine(x, new Point(cx - d, cy - d), new Point(cx + d, cy + d));
            dc.DrawLine(x, new Point(cx - d, cy + d), new Point(cx + d, cy - d));
        }
        else if (s.Volume != null)
        {
            int waves = level <= 0.001 ? 0 : level < 0.34 ? 1 : level < 0.67 ? 2 : 3;
            var on = new Pen(new SolidColorBrush(theme.WidgetAcc), w * 0.05) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
            var off = new Pen(new SolidColorBrush(Color.FromArgb(0x38, fg.R, fg.G, fg.B)), w * 0.05) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
            for (int i = 0; i < 3; i++)
            {
                double radius = w * (0.08 + 0.08 * i);
                const double a = 0.85; // half-angle of each wave, radians
                var arc = new StreamGeometry();
                using (var ctx = arc.Open())
                {
                    ctx.BeginFigure(new Point(wx + radius * Math.Cos(-a), cy + radius * Math.Sin(-a)), false, false);
                    ctx.ArcTo(new Point(wx + radius * Math.Cos(a), cy + radius * Math.Sin(a)), new Size(radius, radius), 0, false, SweepDirection.Clockwise, true, false);
                }
                arc.Freeze();
                dc.DrawGeometry(null, i < waves ? on : off, arc);
            }
        }

        string text = s.Volume == null ? "–" : muted ? "Muted" : $"{level * 100:0}%";
        Centered(dc, Text(text, r.Height * 0.16, muted ? red : fg, FontWeights.SemiBold, ppd), r.Left + r.Width / 2, r.Top + r.Height * 0.8);
    }

    /// <summary>Weather symbol for the current conditions with the temperature underneath.</summary>
    private static void DrawWeather(DrawingContext dc, Rect r, DockTheme theme, DockItem item, WidgetState s, double ppd)
    {
        Tile(dc, r, theme);
        var fg = Fg(theme);
        var dim = Color.FromArgb(0x90, fg.R, fg.G, fg.B);
        var center = new Point(r.Left + r.Width / 2, r.Top + r.Height * 0.38);
        double size = r.Width * 0.5;

        if (item.WeatherLatitude == null)
        {
            dc.PushOpacity(0.45);
            DrawWeatherSymbol(dc, center, size, 2, true, theme);
            dc.Pop();
            Centered(dc, Text("Set place", r.Height * 0.12, dim, FontWeights.SemiBold, ppd), center.X, r.Top + r.Height * 0.8);
            return;
        }

        var w = WeatherService.Get(item);
        if (w == null)
        {
            dc.PushOpacity(0.45);
            DrawWeatherSymbol(dc, center, size, 3, true, theme);
            dc.Pop();
            Centered(dc, Text("–°", r.Height * 0.2, dim, FontWeights.SemiBold, ppd), center.X, r.Top + r.Height * 0.78);
            return;
        }

        DrawWeatherSymbol(dc, center, size, w.Code, w.IsDay, theme);
        double t = s.Fahrenheit ? w.Temperature * 9 / 5 + 32 : w.Temperature;
        Centered(dc, Text($"{t:0}°", r.Height * 0.22, fg, FontWeights.SemiBold, ppd), center.X, r.Top + r.Height * 0.78);
    }

    /// <summary>Sun or moon, cloud, rain, snow, fog or lightning for a WMO weather code, in a box of the given size.</summary>
    private static void DrawWeatherSymbol(DrawingContext dc, Point c, double size, int code, bool isDay, DockTheme theme)
    {
        var sunColor = Color.FromRgb(0xFF, 0xC2, 0x2E);
        var moonColor = Color.FromRgb(0xE8, 0xE2, 0xB8);
        var cloudColor = theme.IsDark ? Color.FromRgb(0xE4, 0xE8, 0xEE) : Color.FromRgb(0x9A, 0xA4, 0xB1);
        var rainColor = Color.FromRgb(0x3E, 0x9B, 0xF0);
        bool clear = code is 0 or 1, partly = code == 2;
        bool fog = code is 45 or 48;
        bool rain = code is >= 51 and <= 67 or >= 80 and <= 82;
        bool snow = code is >= 71 and <= 77 or 85 or 86;
        bool thunder = code >= 95;

        void Sun(Point p, double rad)
        {
            var b = new SolidColorBrush(sunColor);
            var ray = new Pen(b, rad * 0.28) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
            for (int i = 0; i < 8; i++)
            {
                double a = i * Math.PI / 4;
                dc.DrawLine(ray, new Point(p.X + Math.Cos(a) * rad * 1.35, p.Y + Math.Sin(a) * rad * 1.35),
                    new Point(p.X + Math.Cos(a) * rad * 1.75, p.Y + Math.Sin(a) * rad * 1.75));
            }
            dc.DrawEllipse(b, null, p, rad, rad);
        }

        void Moon(Point p, double rad)
        {
            var moon = new CombinedGeometry(GeometryCombineMode.Exclude,
                new EllipseGeometry(p, rad, rad), new EllipseGeometry(new Point(p.X + rad * 0.55, p.Y - rad * 0.35), rad * 0.85, rad * 0.85));
            dc.DrawGeometry(new SolidColorBrush(moonColor), null, moon);
        }

        void Cloud(Point p, double w)
        {
            var b = new SolidColorBrush(cloudColor);
            double h = w * 0.36;
            dc.DrawRoundedRectangle(b, null, new Rect(p.X - w / 2, p.Y - h / 2, w, h), h / 2, h / 2);
            dc.DrawEllipse(b, null, new Point(p.X - w * 0.14, p.Y - h * 0.45), w * 0.22, w * 0.22);
            dc.DrawEllipse(b, null, new Point(p.X + w * 0.13, p.Y - h * 0.55), w * 0.27, w * 0.27);
        }

        if (clear)
        {
            if (isDay) Sun(c, size * 0.22); else Moon(c, size * 0.32);
            return;
        }

        var cloudAt = new Point(c.X, c.Y + size * (rain || snow || thunder ? -0.06 : 0.06));
        if (partly)
        {
            var behind = new Point(c.X + size * 0.16, c.Y - size * 0.16);
            if (isDay) Sun(behind, size * 0.16); else Moon(behind, size * 0.24);
        }
        Cloud(cloudAt, size * (partly ? 0.78 : 0.9));

        double below = cloudAt.Y + size * 0.22;
        if (rain)
        {
            var pen = new Pen(new SolidColorBrush(rainColor), size * 0.07) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
            for (int i = -1; i <= 1; i++)
                dc.DrawLine(pen, new Point(c.X + i * size * 0.22, below), new Point(c.X + i * size * 0.22 - size * 0.06, below + size * 0.18));
        }
        else if (snow)
        {
            var flake = new SolidColorBrush(theme.IsDark ? Colors.White : rainColor);
            for (int i = -1; i <= 1; i++)
                dc.DrawEllipse(flake, null, new Point(c.X + i * size * 0.22, below + size * (i == 0 ? 0.14 : 0.06)), size * 0.055, size * 0.055);
        }
        else if (thunder)
        {
            var bolt = new StreamGeometry();
            using (var ctx = bolt.Open())
            {
                ctx.BeginFigure(new Point(c.X + size * 0.04, below - size * 0.04), true, true);
                ctx.LineTo(new Point(c.X - size * 0.12, below + size * 0.14), true, false);
                ctx.LineTo(new Point(c.X, below + size * 0.14), true, false);
                ctx.LineTo(new Point(c.X - size * 0.06, below + size * 0.3), true, false);
                ctx.LineTo(new Point(c.X + size * 0.14, below + size * 0.08), true, false);
                ctx.LineTo(new Point(c.X + size * 0.02, below + size * 0.08), true, false);
            }
            bolt.Freeze();
            dc.DrawGeometry(new SolidColorBrush(sunColor), null, bolt);
        }
        else if (fog)
        {
            var pen = new Pen(new SolidColorBrush(cloudColor), size * 0.06) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
            dc.DrawLine(pen, new Point(c.X - size * 0.38, below + size * 0.04), new Point(c.X + size * 0.3, below + size * 0.04));
            dc.DrawLine(pen, new Point(c.X - size * 0.26, below + size * 0.16), new Point(c.X + size * 0.4, below + size * 0.16));
        }
    }

    /// <summary>Album art (or a music note) with a play/pause badge showing the current state.</summary>
    private static void DrawMedia(DrawingContext dc, Rect r, DockTheme theme, double ppd)
    {
        var m = MediaService.Current;
        double rad = r.Width * 0.22;
        if (m?.Art != null)
        {
            dc.PushClip(new RectangleGeometry(r, rad, rad));
            var art = m.Art;
            double scale = Math.Max(r.Width / Math.Max(1, art.Width), r.Height / Math.Max(1, art.Height));
            double aw = art.Width * scale, ah = art.Height * scale;
            dc.DrawImage(art, new Rect(r.Left + (r.Width - aw) / 2, r.Top + (r.Height - ah) / 2, aw, ah));
            dc.Pop();
            dc.DrawRoundedRectangle(null, new Pen(new SolidColorBrush(Color.FromArgb(0x40, 255, 255, 255)), Math.Max(0.6, r.Width / 80)), r, rad, rad);
        }
        else
        {
            Tile(dc, r, theme);
            var fg = Fg(theme);
            var note = m == null ? Color.FromArgb(0x70, fg.R, fg.G, fg.B) : theme.WidgetAcc;
            Centered(dc, Text("♫", r.Height * 0.48, note, FontWeights.Normal, ppd), r.Left + r.Width / 2, r.Top + r.Height * 0.46);
        }
        if (m == null) return;

        // State badge in the corner: pause bars while playing, a play triangle while paused.
        double b = r.Width * 0.36;
        var bc = new Point(r.Right - b * 0.62, r.Bottom - b * 0.62);
        dc.DrawEllipse(new SolidColorBrush(Color.FromArgb(0xC8, 0x10, 0x10, 0x14)), new Pen(new SolidColorBrush(Color.FromArgb(0x60, 255, 255, 255)), Math.Max(0.6, r.Width / 90)), bc, b / 2, b / 2);
        var white = Brushes.White;
        if (m.Playing)
        {
            double bw = b * 0.13, bh = b * 0.42;
            dc.DrawRectangle(white, null, new Rect(bc.X - bw * 1.5, bc.Y - bh / 2, bw, bh));
            dc.DrawRectangle(white, null, new Rect(bc.X + bw * 0.5, bc.Y - bh / 2, bw, bh));
        }
        else
        {
            double th = b * 0.44;
            var tri = new StreamGeometry();
            using (var ctx = tri.Open())
            {
                ctx.BeginFigure(new Point(bc.X - th * 0.35, bc.Y - th / 2), true, true);
                ctx.LineTo(new Point(bc.X + th * 0.5, bc.Y), true, false);
                ctx.LineTo(new Point(bc.X - th * 0.35, bc.Y + th / 2), true, false);
            }
            tri.Freeze();
            dc.DrawGeometry(white, null, tri);
        }
    }

    private static void DrawBattery(DrawingContext dc, Rect r, DockTheme theme, WidgetState s, double ppd)
    {
        Tile(dc, r, theme);
        var fg = Fg(theme);
        var body = new Rect(r.Left + r.Width * 0.18, r.Top + r.Height * 0.34, r.Width * 0.58, r.Height * 0.32);
        var pen = new Pen(new SolidColorBrush(fg), r.Width * 0.035);
        dc.DrawRoundedRectangle(null, pen, body, r.Width * 0.04, r.Width * 0.04);
        dc.DrawRoundedRectangle(new SolidColorBrush(fg), null,
            new Rect(body.Right + r.Width * 0.02, body.Top + body.Height * 0.3, r.Width * 0.05, body.Height * 0.4), 1, 1);

        if (s.Battery is { } b)
        {
            var color = b.level < 0.15 ? Color.FromRgb(0xE8, 0x4B, 0x3C) : b.charging ? Color.FromRgb(0x3C, 0xC4, 0x5A) : theme.WidgetAcc;
            var inner = new Rect(body.Left + pen.Thickness * 1.5, body.Top + pen.Thickness * 1.5,
                Math.Max(0, (body.Width - pen.Thickness * 3) * b.level), body.Height - pen.Thickness * 3);
            dc.DrawRoundedRectangle(new SolidColorBrush(color), null, inner, r.Width * 0.02, r.Width * 0.02);
            Centered(dc, Text($"{b.level * 100:0}%", r.Height * 0.16, fg, FontWeights.SemiBold, ppd), r.Left + r.Width / 2, r.Top + r.Height * 0.8);
            if (b.charging)
                Centered(dc, Text("⚡", r.Height * 0.2, fg, FontWeights.Normal, ppd), r.Left + r.Width / 2, r.Top + r.Height * 0.2);
        }
        else
        {
            Centered(dc, Text("AC", r.Height * 0.16, fg, FontWeights.SemiBold, ppd), r.Left + r.Width / 2, r.Top + r.Height * 0.8);
        }
    }
}
