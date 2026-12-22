using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using AppPerch.Models;
using AppPerch.Services;

namespace AppPerch.Widgets;

/// <summary>A widget's hover panel, ready to draw: <see cref="Drawing"/> spans (0, 0) to <see cref="Size"/>, in DIPs.</summary>
public sealed record WidgetPanel(Drawing Drawing, Size Size, IReadOnlyList<PanelHotspot> Hotspots, Color Highlight)
{
    /// <summary>Has controls: the panel window takes the mouse instead of letting clicks through.</summary>
    public bool IsInteractive => Hotspots.Count > 0;
}

/// <summary>
/// A control on a panel, in the panel's DIPs. A slider reports the fraction under the mouse; <see cref="Value"/>
/// is its current fraction (for the mouse wheel).
/// </summary>
public sealed record PanelHotspot(string Id, Rect Bounds, bool IsSlider = false, double Value = 0);

/// <summary>
/// Hover panels: the large detail cards shown in <see cref="UI.WidgetPanelWindow"/> while the cursor rests on a widget.
/// Colours come from the theme's label colours and widget accent; everything scales with the theme's label font size.
/// </summary>
public static partial class WidgetRenderer
{
    private static readonly Color Green = Color.FromRgb(0x3C, 0xC4, 0x7A);
    private static readonly Color Amber = Color.FromRgb(0xF2, 0xA6, 0x1D);
    private static readonly Color Red = Color.FromRgb(0xE8, 0x4B, 0x3C);
    private static readonly Color Purple = Color.FromRgb(0xB4, 0x8C, 0xFF);
    private static readonly Color Sun = Color.FromRgb(0xFF, 0xC5, 0x31);

    // Header icons in a 28×28 box, in WPF path markup: (stroked outline, filled parts).
    private static readonly (string stroke, string? fill) IconChip = (
        "M8,6 H20 A2,2 0 0 1 22,8 V20 A2,2 0 0 1 20,22 H8 A2,2 0 0 1 6,20 V8 A2,2 0 0 1 8,6 Z M10,2 V6 M14,2 V6 M18,2 V6 M10,22 V26 M14,22 V26 M18,22 V26 M2,10 H6 M2,14 H6 M2,18 H6 M22,10 H26 M22,14 H26 M22,18 H26",
        "M10,10 H18 V18 H10 Z");
    private static readonly (string, string?) IconGpu = (
        "M4,7 H24 A2,2 0 0 1 26,9 V19 A2,2 0 0 1 24,21 H4 A2,2 0 0 1 2,19 V9 A2,2 0 0 1 4,7 Z M14,14 A4,4 0 1 1 6,14 A4,4 0 1 1 14,14 Z M5,21 V24 M9,21 V24 M13,21 V24",
        "M21,14 A2,2 0 1 1 17,14 A2,2 0 1 1 21,14 Z");
    private static readonly (string, string?) IconRam = (
        "M2,8 H26 V19 H2 Z M6,11 V16 M10,11 V16 M14,11 V16 M18,11 V16 M22,11 V16 M5,19 V22 M9,19 V22 M19,19 V22 M23,19 V22", null);
    private static readonly (string, string?) IconNet = ("M9,4 V22 M4,17 L9,22 L14,17 M19,24 V6 M14,11 L19,6 L24,11", null);
    private static readonly (string, string?) IconClock = ("M25,14 A11,11 0 1 1 3,14 A11,11 0 1 1 25,14 Z M14,7 V14 L19,17", null);
    private static readonly (string, string?) IconPin = (
        "M14,25 C14,25 6,17.5 6,12 A8,8 0 0 1 22,12 C22,17.5 14,25 14,25 Z", "M17,12 A3,3 0 1 1 11,12 A3,3 0 1 1 17,12 Z");
    private static readonly (string, string?) IconSpeaker = ("M18,10 A5,5 0 0 1 18,18 M21,7 A9,9 0 0 1 21,21", "M3,11 H8 L14,6 V22 L8,17 H3 Z");
    private static readonly (string, string?) IconNote = (
        "M11,20 V6 L23,3 V17", "M11,20 A3.5,3 0 1 1 4,20 A3.5,3 0 1 1 11,20 Z M23,17 A3.5,3 0 1 1 16,17 A3.5,3 0 1 1 23,17 Z");
    private static readonly (string, string?) IconBattery = (
        "M4.5,8 H20.5 A2.5,2.5 0 0 1 23,10.5 V17.5 A2.5,2.5 0 0 1 20.5,20 H4.5 A2.5,2.5 0 0 1 2,17.5 V10.5 A2.5,2.5 0 0 1 4.5,8 Z",
        "M24,11 H26.5 V17 H24 Z M5,11 H16 V17 H5 Z");
    private static readonly (string, string?) IconBin = ("M5,8 H23 M11,8 V5 H17 V8 M7,8 L8.5,24 H19.5 L21,8 M12,12 V20 M16,12 V20", null);
    private static readonly (string, string?) IconShield = ("M14,3 L23,7 V13 C23,19 19,23 14,25 C9,23 5,19 5,13 V7 Z M10,14 L13,17 L18,11", null);

    /// <summary>Widgets that get a hover panel. The others are plain buttons and keep the one-line label.</summary>
    public static bool HasPanel(DockItem item) =>
        item.Kind == DockItemKind.Widget && item.Widget is not (WidgetKind.Power or WidgetKind.ShowDesktop or WidgetKind.Snip);

    public static WidgetPanel? BuildPanel(DockItem item, WidgetState s, DockTheme theme, double ppd)
    {
        var media = item.Widget == WidgetKind.Media ? MediaService.Current : null;
        return BuildPanel(item, s, theme, ppd, item.Widget == WidgetKind.Weather ? WeatherService.Get(item) : null, media,
            media != null ? AppAudio.Read(media) : null);
    }

    /// <summary>Builds the panel from explicit weather and media data (the smoke test passes samples).</summary>
    public static WidgetPanel? BuildPanel(DockItem item, WidgetState s, DockTheme theme, double ppd, WeatherReport? weather, MediaInfo? media,
        (double level, bool muted)? appVolume)
    {
        if (!HasPanel(item)) return null;
        var p = new PanelPainter(theme, ppd);
        switch (item.Widget)
        {
            case WidgetKind.Cpu:
            case WidgetKind.CpuTemp:
            case WidgetKind.CpuCombo:
                ProcessorPanel(p, s, IconChip, "CPU", s.CpuName, s.Cpu, s.CpuHistory, s.CpuTemp, 70, 85, p.Accent);
                p.Hint(item.Widget == WidgetKind.CpuTemp ? "Click for options" : "Click for Task Manager");
                break;
            case WidgetKind.Gpu:
            case WidgetKind.GpuTemp:
            case WidgetKind.GpuCombo:
                ProcessorPanel(p, s, IconGpu, "GPU", s.GpuName, s.Gpu, s.GpuHistory, s.GpuTemp, 70, 83, Green);
                if (!double.IsNaN(s.GpuHotSpot)) p.Row("Hot spot", FormatTemp(s.GpuHotSpot, s.Fahrenheit));
                if (s.GpuDedicatedBytes > 0) p.Row("Video memory", $"{s.GpuDedicatedBytes / 1073741824.0:0.0} GB in use");
                p.Hint(item.Widget == WidgetKind.GpuTemp ? "Click for options" : "Click for Task Manager");
                break;
            case WidgetKind.Memory:
            case WidgetKind.MemoryTemp:
            case WidgetKind.MemoryCombo:
                MemoryPanel(p, s);
                p.Hint(item.Widget == WidgetKind.MemoryTemp ? "Click for options" : "Click for Task Manager");
                break;
            case WidgetKind.Network: NetworkPanel(p, s); break;
            case WidgetKind.Clock: ClockPanel(p, item, s); break;
            case WidgetKind.Weather: WeatherPanel(p, item, s, weather); break;
            case WidgetKind.Media: MediaPanel(p, media, appVolume); break;
            case WidgetKind.Volume: VolumePanel(p, s); break;
            case WidgetKind.Battery: BatteryPanel(p, s); break;
            case WidgetKind.RecycleBin: RecycleBinPanel(p, s); break;
            case WidgetKind.KillSwitch: KillSwitchPanel(p, item, s); break;
        }
        return p.Finish();
    }

    private static string ShortTempReason(WidgetState s, bool memory) => s.SensorStatus switch
    {
        SensorStatus.NotInstalled => "needs the sensor service",
        SensorStatus.NotRunning => "sensor service not running",
        SensorStatus.Outdated => "update the sensor service",
        SensorStatus.DriverMissing => "needs the PawnIO driver",
        SensorStatus.Starting => "sensors starting…",
        SensorStatus.Failed => "sensors failed to start",
        _ => memory ? "no memory sensor" : "no sensor found",
    };

    private static void ProcessorPanel(PanelPainter p, WidgetState s, (string, string?) icon, string title, string? name,
        double usage, List<double> history, double celsius, double warm, double hot, Color color)
    {
        p.Header(icon, p.Bright(color), title, name);

        // Usage ring on the left, temperature on the right.
        double ringD = 96;
        bool noUsage = double.IsNaN(usage);
        p.Ring(p.Left, p.Y, ringD, noUsage ? 0 : usage, UsageColor(usage, color), noUsage ? "–" : $"{usage * 100:0}%", "usage");
        double x = p.Left + ringD + 18, w = p.Right - x;
        if (double.IsNaN(celsius))
        {
            p.Big(x, p.Y + 14, "–", "", p.Dim, 40);
            p.Text(x, p.Y + 62, ShortTempReason(s, false), 12, p.Dim, FontWeights.Normal, w);
        }
        else
        {
            var tc = TempColor(celsius, warm, hot);
            var (num, unit) = SplitTemp(celsius, s.Fahrenheit);
            p.Big(x, p.Y + 10, num, unit, tc, 40);
            p.Text(x, p.Y + 56, "temperature", 12, p.Dim, FontWeights.Normal, w);
            p.BarAt(x, p.Y + 76, w, 6, Math.Clamp((celsius - 20) / 80, 0.03, 1), Green, tc);
        }
        p.Y += ringD + 8;

        if (history.Count >= 2)
        {
            p.Spark(history, 1, p.Bright(color), 54);
            p.Caption("Usage, last 30 seconds", $"Peak {history.Max() * 100:0}%");
        }
        else if (noUsage)
        {
            p.Caption($"{title} usage isn't available on this system", null);
        }
    }

    private static Color UsageColor(double v, Color normal) => v > 0.9 ? Red : v > 0.7 ? Amber : normal;

    private static (string num, string unit) SplitTemp(double celsius, bool fahrenheit) =>
        fahrenheit ? ($"{celsius * 9 / 5 + 32:0}", "°F") : ($"{celsius:0}", "°C");

    private static void MemoryPanel(PanelPainter p, WidgetState s)
    {
        p.Header(IconRam, Purple, "Memory", null);
        double ringD = 96;
        p.Ring(p.Left, p.Y, ringD, s.MemoryLoad, UsageColor(s.MemoryLoad, Purple), $"{s.MemoryLoad * 100:0}%", "in use");
        double x = p.Left + ringD + 18;
        p.Big(x, p.Y + 10, $"{s.MemoryUsed / 1073741824.0:0.0}", "GB", p.Fg, 40);
        p.Text(x, p.Y + 56, $"of {Gb(s.MemoryTotal)} in use", 12, p.Dim, FontWeights.Normal, p.Right - x);
        p.Y += ringD + 6;

        p.Bar(s.MemoryLoad, 12, Purple, null);
        p.Caption($"In use {Gb(s.MemoryUsed)}", $"Free {Gb(s.MemoryTotal > s.MemoryUsed ? s.MemoryTotal - s.MemoryUsed : 0)}");
        if (s.MemoryHistory.Count >= 2)
        {
            p.Spark(s.MemoryHistory, 1, Purple, 40);
            p.Caption("Last 30 seconds", null);
        }
        if (!double.IsNaN(s.MemoryTemp))
            p.Row("Temperature", FormatTemp(s.MemoryTemp, s.Fahrenheit), TempColor(s.MemoryTemp, 55, 70));
        else if (s.SensorStatus != SensorStatus.NotInstalled)
            p.Row("Temperature", ShortTempReason(s, true), p.Dim);
    }

    private static (string num, string unit) SplitRate(double bytesPerSec, bool bits)
    {
        var text = NetworkMonitor.Format(bytesPerSec, bits);
        int sp = text.LastIndexOf(' ');
        return sp > 0 ? (text[..sp], text[(sp + 1)..]) : (text, "");
    }

    private static void NetworkPanel(PanelPainter p, WidgetState s)
    {
        var down = p.Bright(p.Accent);
        p.Header(IconNet, down, "Network", null);
        double half = (p.Right - p.Left) / 2;
        p.Text(p.Left, p.Y, "↓ Download", 12, p.Dim, FontWeights.Normal, half);
        p.Text(p.Left + half, p.Y, "↑ Upload", 12, p.Dim, FontWeights.Normal, half);
        var (dn, du) = SplitRate(s.NetDown, s.NetworkBits);
        var (un, uu) = SplitRate(s.NetUp, s.NetworkBits);
        p.Big(p.Left, p.Y + 14, dn, du, down, 30);
        p.Big(p.Left + half, p.Y + 14, un, uu, Green, 30);
        p.Y += 58;

        double max = 1;
        foreach (var v in s.NetDownHistory) max = Math.Max(max, v);
        foreach (var v in s.NetUpHistory) max = Math.Max(max, v);
        if (s.NetDownHistory.Count >= 2)
        {
            p.Spark(s.NetDownHistory, max, down, 64, s.NetUpHistory, Green);
            double peak = s.NetDownHistory.Max();
            p.Caption("Last 30 seconds", $"Peak ↓ {NetworkMonitor.Format(peak, s.NetworkBits)}");
        }
        p.Hint("Click for network settings");
    }

    private static void ClockPanel(PanelPainter p, DockItem item, WidgetState s)
    {
        var now = s.Now;
        var culture = CultureInfo.CurrentCulture;
        var dtf = culture.DateTimeFormat;
        // The title is the weekday, so the date under it leaves the weekday out ("Tuesday, December 22, 2026" → "December 22, 2026").
        string datePattern = System.Text.RegularExpressions.Regex.Replace(dtf.LongDatePattern, @"\s*dddd[,.]?\s*", " ").Trim(' ', ',');
        if (datePattern.Length == 0) datePattern = "D";
        p.Header(IconClock, p.Bright(p.Accent), now.ToString("dddd", culture), now.ToString(datePattern, culture));

        var (time, ampm) = ClockText(item, now);
        p.Big(p.Left, p.Y, time, ampm, p.Fg, 46);
        p.Y += 56;
        int week = culture.Calendar.GetWeekOfYear(now, dtf.CalendarWeekRule, dtf.FirstDayOfWeek);
        var tz = TimeZoneInfo.Local;
        p.Caption($"Week {week} · {(tz.IsDaylightSavingTime(now) ? tz.DaylightName : tz.StandardName)}", null);
        p.Y += 4;

        // Month calendar, today highlighted.
        double cw = (p.Right - p.Left) / 7, ch = 21;
        int fdw = (int)dtf.FirstDayOfWeek;
        for (int i = 0; i < 7; i++)
            p.CenteredText(p.Left + cw * (i + 0.5), p.Y + ch / 2, dtf.ShortestDayNames[(fdw + i) % 7], 11, p.Dim, FontWeights.Normal);
        p.Y += ch;
        var first = new DateTime(now.Year, now.Month, 1);
        int offset = ((int)first.DayOfWeek - fdw + 7) % 7;
        int days = DateTime.DaysInMonth(now.Year, now.Month);
        int rows = (offset + days + 6) / 7;
        var start = first.AddDays(-offset);
        for (int r = 0; r < rows; r++)
        {
            for (int c = 0; c < 7; c++)
            {
                var d = start.AddDays(r * 7 + c);
                double cx = p.Left + cw * (c + 0.5), cy = p.Y + ch / 2;
                bool today = d.Date == now.Date;
                if (today) p.Dc.DrawEllipse(new SolidColorBrush(p.Accent), null, new Point(cx, cy), 10.5, 10.5);
                var col = today ? Colors.White : d.Month != now.Month ? p.Faint : p.Fg;
                p.CenteredText(cx, cy, d.Day.ToString(culture), 12.5, col, today ? FontWeights.SemiBold : FontWeights.Normal);
            }
            p.Y += ch;
        }
        p.Y += 4;
        p.Hint(item.ClockClick switch
        {
            ClockClick.OutlookCalendar => "Click for Outlook calendar",
            ClockClick.ClockApp => "Click for the Clock app",
            _ => "Click for the calendar",
        });
    }

    private static void WeatherPanel(PanelPainter p, DockItem item, WidgetState s, WeatherReport? w)
    {
        if (item.WeatherLatitude == null)
        {
            p.Header(IconPin, Sun, "Weather", null);
            p.Text(p.Left, p.Y, "No place set", 20, p.Fg, FontWeights.SemiBold, p.Right - p.Left);
            p.Y += 30;
            p.Hint("Click to choose a place");
            return;
        }
        if (w == null)
        {
            var err = WeatherService.Error(item);
            p.Header(IconPin, Sun, item.WeatherPlace ?? "Weather", null);
            p.Text(p.Left, p.Y, err != null ? "Not available" : "Loading…", 20, p.Fg, FontWeights.SemiBold, p.Right - p.Left);
            p.Y += 30;
            if (err != null) p.Hint(err);
            return;
        }

        p.Header(IconPin, Sun, item.WeatherPlace ?? "Weather", $"Updated {w.FetchedAt.ToLocalTime():t}");
        double sym = 76;
        DrawWeatherSymbol(p.Dc, new Point(p.Left + sym / 2, p.Y + sym / 2), sym, w.Code, w.IsDay, p.Theme);
        double x = p.Left + sym + 16;
        var (num, unit) = SplitTemp(w.Temperature, s.Fahrenheit);
        p.Big(x, p.Y, num + "°", unit.TrimStart('°'), p.Fg, 46);
        p.Text(x, p.Y + 54, WeatherService.Describe(w.Code), 15, p.Fg, FontWeights.SemiBold, p.Right - x);
        p.Y += sym + 8;

        string T(double c) => SplitTemp(c, s.Fahrenheit).num + "°";
        p.Row("Feels like", T(w.FeelsLike));
        p.Row("Today", $"{T(w.Low)} – {T(w.High)}");
        // Today's range as a cold-to-warm bar with a marker at the current temperature.
        var cold = p.Bright(p.Accent);
        double y = p.Y + 4, bw = p.Right - p.Left;
        p.BarAt(p.Left, y, bw, 6, 1, cold, Amber);
        double f = w.High > w.Low ? Math.Clamp((w.Temperature - w.Low) / (w.High - w.Low), 0, 1) : 0.5;
        p.Dc.DrawEllipse(new SolidColorBrush(p.Fg), new Pen(new SolidColorBrush(p.Bg), 2), new Point(p.Left + 3 + (bw - 6) * f, y + 3), 6, 6);
        p.Y += 18;

        string wind = s.Fahrenheit ? $"{w.WindKmh / 1.609344:0} mph" : $"{w.WindKmh:0} km/h";
        p.Tiles(("Humidity", $"{w.Humidity}%"), ("Wind", wind));
        p.Hint("Open-Meteo · click for Windows Weather");
    }

    public const string MediaPrevious = "media.previous", MediaPlayPause = "media.playpause", MediaNext = "media.next",
        MediaMute = "media.mute", MediaVolume = "media.volume";

    private static void MediaPanel(PanelPainter p, MediaInfo? m, (double level, bool muted)? appVolume)
    {
        var green = Color.FromRgb(0x1D, 0xB9, 0x54);
        if (m == null || (m.Title.Length == 0 && m.Artist.Length == 0))
        {
            p.Header(IconNote, p.Bright(p.Accent), "Now playing", null);
            p.Text(p.Left, p.Y, "Nothing is playing", 20, p.Dim, FontWeights.SemiBold, p.Right - p.Left);
            p.Y += 30;
            p.Hint("Apps that report playback to Windows show here");
            return;
        }

        p.Header(IconNote, m.Playing ? green : p.Bright(p.Accent), "Now playing", m.AppName.Length > 0 ? m.AppName : null);
        double a = 100;
        var art = new Rect(p.Left, p.Y, a, a);
        if (m.Art != null)
        {
            p.Dc.PushClip(new RectangleGeometry(art, 8, 8));
            double scale = Math.Max(a / Math.Max(1, m.Art.Width), a / Math.Max(1, m.Art.Height));
            double aw = m.Art.Width * scale, ah = m.Art.Height * scale;
            p.Dc.DrawImage(m.Art, new Rect(art.Left + (a - aw) / 2, art.Top + (a - ah) / 2, aw, ah));
            p.Dc.Pop();
        }
        else
        {
            p.Dc.DrawRoundedRectangle(new SolidColorBrush(p.Track), null, art, 8, 8);
            p.CenteredText(art.Left + a / 2, art.Top + a / 2, "♫", 44, p.Bright(p.Accent), FontWeights.Normal);
        }

        double x = p.Left + a + 14, w = p.Right - x;
        var title = p.MakeText(m.Title.Length > 0 ? m.Title : "Untitled", 18, p.Fg, FontWeights.SemiBold, w, 2);
        p.Dc.DrawText(title, new Point(x, p.Y - 2));
        if (m.Artist.Length > 0)
            p.Dc.DrawText(p.MakeText(m.Artist, 14, p.Dim, FontWeights.Normal, w, 1), new Point(x, p.Y + title.Height));

        p.Y += a + 10;

        // Transport: previous, play/pause, next, in a row of their own under the art and the text, so a
        // two-line title and the artist never run into them.
        double cy = p.Y + 21, mid = (p.Left + p.Right) / 2;
        var glyph = new SolidColorBrush(p.Fg);
        TransportButton(p, MediaPrevious, new Point(mid - 64, cy), 36, m.CanPrevious, false, dc => DrawSkip(dc, new Point(mid - 64, cy), 9, false, glyph));
        TransportButton(p, MediaPlayPause, new Point(mid, cy), 42, m.CanPlayPause, true, dc => DrawPlayPause(dc, new Point(mid, cy), m.Playing, p.Bg));
        TransportButton(p, MediaNext, new Point(mid + 64, cy), 36, m.CanNext, false, dc => DrawSkip(dc, new Point(mid + 64, cy), 9, true, glyph));
        p.Y += 52;

        // The playing app's own volume (its slider in the Windows volume mixer).
        string who = m.AppName.Length > 0 ? m.AppName : "this app";
        if (appVolume is not { } v)
        {
            p.Caption($"Volume control isn't available for {who}", null);
            return;
        }
        p.Caption($"{who} volume", null);
        double rowY = p.Y + 2, rowH = 30;
        var speaker = new Rect(p.Left - 4, rowY, 36, rowH);
        p.Hotspot(MediaMute, speaker);
        var icon = v.muted ? Red : p.Fg;
        p.Dc.PushTransform(new TranslateTransform(speaker.Left + 5, rowY + 2));
        p.Dc.DrawGeometry(new SolidColorBrush(p.Ink(icon)), null, Geometry.Parse(IconSpeaker.Item2!));
        if (v.muted)
            p.Dc.DrawGeometry(null, new Pen(new SolidColorBrush(Red), 2.2) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round },
                Geometry.Parse("M18,10 L25,18 M25,10 L18,18"));
        else
            p.Dc.DrawGeometry(null, new Pen(new SolidColorBrush(p.Ink(icon)), 2) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round },
                Geometry.Parse(IconSpeaker.Item1));
        p.Dc.Pop();

        var pct = p.MakeText($"{v.level * 100:0}%", 14, v.muted ? p.Dim : p.Fg, FontWeights.SemiBold, 0, 1);
        double sx = speaker.Right + 8, sw = p.Right - 44 - sx;
        double ty = rowY + rowH / 2;
        p.BarAt(sx, ty - 3, sw, 6, v.level, v.muted ? p.Faint : p.Accent, null);
        double kx = sx + sw * Math.Clamp(v.level, 0, 1);
        p.Dc.DrawEllipse(new SolidColorBrush(v.muted ? p.Dim : p.Accent), new Pen(new SolidColorBrush(p.Bg), 2), new Point(kx, ty), 8, 8);
        p.Hotspot(MediaVolume, new Rect(sx - 8, rowY, sw + 16, rowH), slider: true, value: v.level);
        p.Dc.DrawText(pct, new Point(p.Right - pct.Width, ty - pct.Height / 2));
        p.Y = rowY + rowH + 2;
    }

    private static void TransportButton(PanelPainter p, string id, Point c, double size, bool enabled, bool primary, Action<DrawingContext> glyph)
    {
        var bounds = new Rect(c.X - size / 2, c.Y - size / 2, size, size);
        if (primary) p.Dc.DrawEllipse(new SolidColorBrush(enabled ? p.Fg : p.Faint), null, c, size / 2, size / 2);
        if (!enabled) p.Dc.PushOpacity(0.35);
        glyph(p.Dc);
        if (!enabled) p.Dc.Pop();
        if (enabled) p.Hotspot(id, bounds);
    }

    private static void DrawSkip(DrawingContext dc, Point c, double r, bool forward, Brush brush)
    {
        // A bar and a triangle pointing away from it.
        double d = forward ? 1 : -1;
        var g = new StreamGeometry();
        using (var ctx = g.Open())
        {
            ctx.BeginFigure(new Point(c.X - d * r * 0.7, c.Y - r), true, true);
            ctx.LineTo(new Point(c.X + d * r * 0.55, c.Y), true, true);
            ctx.LineTo(new Point(c.X - d * r * 0.7, c.Y + r), true, true);
        }
        g.Freeze();
        dc.DrawGeometry(brush, null, g);
        dc.DrawRoundedRectangle(brush, null, new Rect(c.X + d * r * 0.6 - (forward ? 0 : 2.6), c.Y - r, 2.6, r * 2), 1, 1);
    }

    private static void DrawPlayPause(DrawingContext dc, Point c, bool playing, Color fill)
    {
        var b = new SolidColorBrush(Color.FromRgb(fill.R, fill.G, fill.B));
        if (playing)
        {
            dc.DrawRoundedRectangle(b, null, new Rect(c.X - 6.5, c.Y - 8, 4.5, 16), 1.2, 1.2);
            dc.DrawRoundedRectangle(b, null, new Rect(c.X + 2, c.Y - 8, 4.5, 16), 1.2, 1.2);
        }
        else
        {
            var g = new StreamGeometry();
            using (var ctx = g.Open())
            {
                ctx.BeginFigure(new Point(c.X - 5, c.Y - 9), true, true);
                ctx.LineTo(new Point(c.X + 9, c.Y), true, true);
                ctx.LineTo(new Point(c.X - 5, c.Y + 9), true, true);
            }
            g.Freeze();
            dc.DrawGeometry(b, null, g);
        }
    }

    private static void VolumePanel(PanelPainter p, WidgetState s)
    {
        p.Header(IconSpeaker, p.Bright(p.Accent), "Volume", s.VolumeDevice);
        if (s.Volume is not { } v)
        {
            p.Text(p.Left, p.Y, "No playback device", 20, p.Dim, FontWeights.SemiBold, p.Right - p.Left);
            p.Y += 30;
            return;
        }
        if (v.muted) p.Big(p.Left, p.Y, "Muted", $"{v.level * 100:0}%", Red, 40);
        else p.Big(p.Left, p.Y, $"{v.level * 100:0}", "%", p.Fg, 40);
        p.Y += 50;
        p.Bar(v.level, 12, v.muted ? p.Faint : p.Accent, null);
        p.Hint("Scroll to change · click to " + (v.muted ? "unmute" : "mute"));
    }

    private static void BatteryPanel(PanelPainter p, WidgetState s)
    {
        if (s.Battery is not { } b)
        {
            p.Header(IconBattery, p.Dim, "Battery", null);
            p.Text(p.Left, p.Y, "No battery", 20, p.Fg, FontWeights.SemiBold, p.Right - p.Left);
            p.Y += 28;
            p.Caption("Running on mains power", null);
            return;
        }
        var color = b.level < 0.15 ? Red : b.charging ? Green : p.Accent;
        p.Header(IconBattery, b.charging ? Green : p.Fg, "Battery", b.charging ? "Charging" : "On battery");

        // Battery outline with the charge level, and the percentage beside it.
        var body = new Rect(p.Left, p.Y + 2, 98, 48);
        var outline = Color.FromArgb(0xB0, p.Fg.R, p.Fg.G, p.Fg.B);
        p.Dc.DrawRoundedRectangle(null, new Pen(new SolidColorBrush(outline), 3), body, 8, 8);
        p.Dc.DrawRoundedRectangle(new SolidColorBrush(outline), null, new Rect(body.Right + 3, body.Top + 14, 6, 20), 2, 2);
        p.Dc.DrawRoundedRectangle(new SolidColorBrush(color), null, new Rect(body.Left + 6, body.Top + 6, Math.Max(2, 86 * b.level), 36), 4, 4);
        if (b.charging) p.CenteredText(body.Left + body.Width / 2, body.Top + body.Height / 2, "⚡", 24, Colors.White, FontWeights.Normal);
        p.Big(body.Right + 22, p.Y, $"{b.level * 100:0}", "%", p.Fg, 40);
        p.Y += 58;
        p.Hint("Click for battery settings");
    }

    private static void RecycleBinPanel(PanelPainter p, WidgetState s)
    {
        p.Header(IconBin, p.Bright(p.Accent), "Recycle Bin", null);
        if (s.RecycleItems > 0)
        {
            p.Big(p.Left, p.Y, s.RecycleItems.ToString("N0", CultureInfo.CurrentCulture), s.RecycleItems == 1 ? "item" : "items", p.Fg, 40);
            p.Y += 50;
            p.Row("Size", Mb(s.RecycleBytes));
            p.Hint("Click to open · right-click to empty");
        }
        else
        {
            p.Big(p.Left, p.Y, "Empty", "", p.Fg, 40);
            p.Y += 50;
            p.Hint("Click to open");
        }
    }

    private static void KillSwitchPanel(PanelPainter p, DockItem item, WidgetState s)
    {
        bool killed = item.KillSwitchDisabled is { Count: > 0 };
        p.Header(IconShield, killed ? Red : Green, "Network kill switch", null);

        string badge = s.KillSwitchBusy ? "WORKING…" : killed ? "KILLED" : "LIVE";
        var ft = p.MakeText(badge, 22, Colors.White, FontWeights.Bold, 0, 1);
        var br = new Rect(p.Left, p.Y, ft.Width + 28, 36);
        p.Dc.DrawRoundedRectangle(new SolidColorBrush(s.KillSwitchBusy ? Amber : killed ? Red : Green), null, br, 8, 8);
        p.Dc.DrawText(ft, new Point(br.Left + 14, br.Top + (br.Height - ft.Height) / 2));
        p.Y += br.Height + 4;
        p.Separator();

        if (s.Adapters == null) p.Row("Adapters", "Reading…");
        else
        {
            foreach (var a in s.Adapters)
            {
                bool included = !a.IsWifi || item.KillSwitchWifi;
                var (state, dot) = !included ? ("Not included", Amber)
                    : a.Disabled ? ("Disabled", Red)
                    : a.Connected ? ("Connected", Green)
                    : ("Not connected", p.Faint);
                p.DotRow(dot, a.Name, state);
            }
            if (s.Adapters.Count == 0) p.Row("Adapters", "None found");
        }
        p.Hint(killed ? "Click to restore the network · asks for administrator permission"
                      : "Click to cut the network · asks for administrator permission");
    }

    /// <summary>Lays a panel out top to bottom: <see cref="Y"/> is the next free line, in DIPs, before scaling.</summary>
    private sealed class PanelPainter
    {
        public const double Width = 300, Pad = 16;
        private readonly DrawingGroup _content = new();
        private readonly double _ppd;
        private readonly List<PanelHotspot> _hotspots = new();
        private readonly string _font;

        public DockTheme Theme { get; }
        public DrawingContext Dc { get; }
        public double Y { get; set; } = Pad;
        public double Left => Pad;
        public double Right => Width - Pad;
        public Color Fg { get; }
        public Color Bg { get; }
        public Color Dim { get; }
        public Color Faint { get; }
        public Color Line { get; }
        public Color Track { get; }
        public Color Accent { get; }

        public PanelPainter(DockTheme theme, double ppd)
        {
            Theme = theme;
            _ppd = ppd;
            _font = string.IsNullOrWhiteSpace(theme.LabelFont) ? "Segoe UI Variable Text, Segoe UI" : theme.LabelFont;
            Fg = theme.LabelFg;
            var bg = theme.LabelBg;
            Bg = Color.FromRgb(bg.R, bg.G, bg.B); // opaque: even 5% see-through lets a busy window behind show through the text
            Dim = WithAlpha(Fg, 0xA0);
            Faint = WithAlpha(Fg, 0x60);
            Line = WithAlpha(Fg, 0x24);
            Track = WithAlpha(Fg, 0x1F);
            Accent = theme.WidgetAcc;
            Dc = _content.Open();
        }

        private static Color WithAlpha(Color c, byte a) => Color.FromArgb(a, c.R, c.G, c.B);

        /// <summary>Lighter variant of a colour on dark cards (the default Windows blue is hard to read on near-black).</summary>
        public Color Bright(Color c)
        {
            bool darkCard = Bg.R * 0.299 + Bg.G * 0.587 + Bg.B * 0.114 < 128;
            if (!darkCard) return c;
            double lum = c.R * 0.299 + c.G * 0.587 + c.B * 0.114;
            if (lum >= 140) return c;
            const double k = 0.35;
            return Color.FromRgb((byte)(c.R + (255 - c.R) * k), (byte)(c.G + (255 - c.G) * k), (byte)(c.B + (255 - c.B) * k));
        }

        /// <summary>
        /// Darker variant of a bright, saturated colour on light cards, so coloured text and icons (amber, sky blue,
        /// green) keep their contrast. Greys, white and colours that are already dark pass through.
        /// </summary>
        public Color Ink(Color c)
        {
            bool darkCard = Bg.R * 0.299 + Bg.G * 0.587 + Bg.B * 0.114 < 128;
            if (darkCard) return c;
            int sat = Math.Max(c.R, Math.Max(c.G, c.B)) - Math.Min(c.R, Math.Min(c.G, c.B));
            double lum = c.R * 0.299 + c.G * 0.587 + c.B * 0.114;
            if (sat < 40 || lum < 110) return c;
            double k = Math.Min(0.55, (lum - 95) / lum); // brings the luminance down to about 95
            return Color.FromArgb(c.A, (byte)(c.R * (1 - k)), (byte)(c.G * (1 - k)), (byte)(c.B * (1 - k)));
        }

        public FormattedText MakeText(string s, double size, Color c, FontWeight w, double maxWidth, int maxLines)
        {
            var ft = new FormattedText(s, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
                new Typeface(new FontFamily(_font), FontStyles.Normal, w, FontStretches.Normal), size, new SolidColorBrush(Ink(c)), _ppd);
            if (maxWidth > 0)
            {
                ft.MaxTextWidth = maxWidth;
                ft.Trimming = TextTrimming.CharacterEllipsis;
            }
            ft.MaxLineCount = maxLines;
            return ft;
        }

        public double Text(double x, double y, string s, double size, Color c, FontWeight w, double maxWidth)
        {
            var ft = MakeText(s, size, c, w, maxWidth, 1);
            Dc.DrawText(ft, new Point(x, y));
            return ft.Height;
        }

        public void CenteredText(double cx, double cy, string s, double size, Color c, FontWeight w)
        {
            var ft = MakeText(s, size, c, w, 0, 1);
            Dc.DrawText(ft, new Point(cx - ft.Width / 2, cy - ft.Height / 2));
        }

        public void Header((string stroke, string? fill) icon, Color iconColor, string title, string? sub)
        {
            var brush = new SolidColorBrush(Ink(iconColor));
            double iy = Y + (string.IsNullOrEmpty(sub) ? 0 : 4);
            Dc.PushTransform(new TranslateTransform(Left, iy));
            Dc.DrawGeometry(null, new Pen(brush, 2) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round },
                Geometry.Parse(icon.stroke));
            if (icon.fill != null) Dc.DrawGeometry(brush, null, Geometry.Parse(icon.fill));
            Dc.Pop();

            double x = Left + 38, w = Right - x;
            if (string.IsNullOrEmpty(sub))
            {
                var ft = MakeText(title, 15, Fg, FontWeights.SemiBold, w, 1);
                Dc.DrawText(ft, new Point(x, Y + (28 - ft.Height) / 2));
                Y += 40;
            }
            else
            {
                Text(x, Y, title, 15, Fg, FontWeights.SemiBold, w);
                Text(x, Y + 20, sub, 12, Dim, FontWeights.Normal, w);
                Y += 48;
            }
        }

        /// <summary>A large number with a smaller unit after it. Returns the width.</summary>
        public double Big(double x, double y, string number, string unit, Color c, double size)
        {
            var n = MakeText(number, size, c, FontWeights.SemiBold, Math.Max(1, Right - x), 1);
            Dc.DrawText(n, new Point(x, y));
            double width = n.Width;
            if (unit.Length > 0)
            {
                double us = Math.Round(size * 0.45);
                var u = MakeText(unit, us, Dim, FontWeights.Normal, Math.Max(1, Right - x - n.Width - 4), 1);
                // Sit the unit on the number's baseline.
                Dc.DrawText(u, new Point(x + n.Width + 4, y + n.Baseline - u.Baseline));
                width += 4 + u.Width;
            }
            return width;
        }

        public void Ring(double x, double y, double d, double fraction, Color c, string value, string label)
        {
            double thick = 8;
            var center = new Point(x + d / 2, y + d / 2);
            double r = d / 2 - thick / 2;
            DrawGaugeArc(Dc, center, r, 1, new Pen(new SolidColorBrush(Track), thick) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round });
            if (fraction > 0)
                DrawGaugeArc(Dc, center, r, Math.Clamp(fraction, 0.02, 1),
                    new Pen(new SolidColorBrush(c), thick) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round });
            CenteredText(center.X, center.Y - 2, value, 22, Fg, FontWeights.SemiBold);
            CenteredText(center.X, y + d - 9, label, 11, Dim, FontWeights.Normal);
        }

        public void BarAt(double x, double y, double w, double h, double fraction, Color c, Color? c2)
        {
            var track = new Rect(x, y, w, h);
            Dc.DrawRoundedRectangle(new SolidColorBrush(Track), null, track, h / 2, h / 2);
            double fw = Math.Clamp(fraction, 0, 1) * w;
            if (fw < 1) return;
            Brush fill = c2 is { } end
                ? new LinearGradientBrush(c, end, new Point(0, 0), new Point(1, 0)) { MappingMode = BrushMappingMode.RelativeToBoundingBox }
                : new SolidColorBrush(c);
            Dc.DrawRoundedRectangle(fill, null, new Rect(x, y, Math.Max(h, fw), h), h / 2, h / 2);
        }

        public void Bar(double fraction, double h, Color c, Color? c2)
        {
            BarAt(Left, Y + 2, Right - Left, h, fraction, c, c2);
            Y += h + 6;
        }

        public void Spark(List<double> data, double max, Color c, double h, List<double>? data2 = null, Color c2 = default)
        {
            double w = Right - Left, top = Y + 4, bottom = top + h;
            var dash = new Pen(new SolidColorBrush(Line), 1) { DashStyle = new DashStyle(new double[] { 2, 3 }, 0) };
            for (int i = 1; i < 4; i++)
            {
                double gy = Math.Round(top + h * i / 4) + 0.5;
                Dc.DrawLine(dash, new Point(Left, gy), new Point(Right, gy));
            }
            void Series(List<double> d, Color col)
            {
                if (d.Count < 2) return;
                Point P(int i) => new(Left + w * i / (d.Count - 1), bottom - 2 - Math.Clamp(d[i] / max, 0, 1) * (h - 6));
                var area = new StreamGeometry();
                using (var ctx = area.Open())
                {
                    ctx.BeginFigure(new Point(Left, bottom), true, true);
                    for (int i = 0; i < d.Count; i++) ctx.LineTo(P(i), false, true);
                    ctx.LineTo(new Point(Right, bottom), false, false);
                }
                area.Freeze();
                Dc.DrawGeometry(new SolidColorBrush(WithAlpha(col, 0x38)), null, area);
                var line = new StreamGeometry();
                using (var ctx = line.Open())
                {
                    ctx.BeginFigure(P(0), false, false);
                    for (int i = 1; i < d.Count; i++) ctx.LineTo(P(i), true, true);
                }
                line.Freeze();
                Dc.DrawGeometry(null, new Pen(new SolidColorBrush(col), 2) { LineJoin = PenLineJoin.Round }, line);
            }
            Series(data, c);
            if (data2 != null) Series(data2, c2);
            Y = bottom + 4;
        }

        public void Caption(string left, string? right)
        {
            double h = Text(Left, Y, left, 12, Dim, FontWeights.Normal, right == null ? Right - Left : (Right - Left) * 0.62);
            if (right != null)
            {
                var ft = MakeText(right, 12, Dim, FontWeights.Normal, (Right - Left) * 0.38, 1);
                Dc.DrawText(ft, new Point(Right - ft.Width, Y));
            }
            Y += h + 4;
        }

        public void Row(string key, string value, Color? valueColor = null)
        {
            double h = Text(Left, Y, key, 14, Dim, FontWeights.Normal, (Right - Left) * 0.45);
            var v = MakeText(value, 14, valueColor ?? Fg, FontWeights.SemiBold, (Right - Left) * 0.55, 1);
            Dc.DrawText(v, new Point(Right - v.Width, Y));
            Y += Math.Max(h, v.Height) + 3;
        }

        public void DotRow(Color dot, string key, string value)
        {
            Dc.DrawEllipse(new SolidColorBrush(dot), null, new Point(Left + 4, Y + 10), 4, 4);
            double h = Text(Left + 15, Y, key, 14, Fg, FontWeights.Normal, (Right - Left) * 0.55 - 15);
            var v = MakeText(value, 14, Fg, FontWeights.SemiBold, (Right - Left) * 0.45, 1);
            Dc.DrawText(v, new Point(Right - v.Width, Y));
            Y += Math.Max(h, v.Height) + 3;
        }

        public void Tiles(params (string key, string value)[] tiles)
        {
            double gap = 8, w = (Right - Left - gap * (tiles.Length - 1)) / tiles.Length, h = 50;
            for (int i = 0; i < tiles.Length; i++)
            {
                double x = Left + i * (w + gap);
                Dc.DrawRoundedRectangle(new SolidColorBrush(Track), null, new Rect(x, Y, w, h), 8, 8);
                Text(x + 9, Y + 6, tiles[i].key, 11.5, Dim, FontWeights.Normal, w - 18);
                Text(x + 9, Y + 22, tiles[i].value, 17, Fg, FontWeights.SemiBold, w - 18);
            }
            Y += h + 6;
        }

        public void Hotspot(string id, Rect bounds, bool slider = false, double value = 0) =>
            _hotspots.Add(new PanelHotspot(id, bounds, slider, value));

        public void Separator()
        {
            Dc.DrawRectangle(new SolidColorBrush(Line), null, new Rect(Left, Math.Round(Y + 4), Right - Left, 1));
            Y += 10;
        }

        public void Hint(string text)
        {
            Y += 4;
            var ft = MakeText(text, 12, Dim, FontWeights.Normal, Right - Left, 2);
            ft.Trimming = TextTrimming.CharacterEllipsis;
            Dc.DrawText(ft, new Point(Left, Y));
            Y += ft.Height + 2;
        }

        public WidgetPanel Finish()
        {
            Dc.Close();
            double h = Math.Ceiling(Y + Pad - 4);
            var group = new DrawingGroup();
            using (var dc = group.Open())
            {
                var card = new Rect(0, 0, Width, h);
                dc.DrawRoundedRectangle(new SolidColorBrush(Bg), new Pen(new SolidColorBrush(Theme.Border), 1), Inflate(card, -0.5), 12, 12);
                dc.PushClip(new RectangleGeometry(card, 12, 12));
                dc.DrawDrawing(_content);
                dc.Pop();
            }
            // The theme's label size scales the whole card (12 is the default).
            double k = Math.Clamp(Theme.LabelFontSize / 12.0, 0.85, 1.75);
            if (Math.Abs(k - 1) > 0.01) group.Transform = new ScaleTransform(k, k);
            group.Freeze();
            var hotspots = _hotspots.Select(hs => hs with { Bounds = new Rect(hs.Bounds.X * k, hs.Bounds.Y * k, hs.Bounds.Width * k, hs.Bounds.Height * k) }).ToList();
            return new WidgetPanel(group, new Size(Width * k, h * k), hotspots, WithAlpha(Fg, 0x1C));
        }

        private static Rect Inflate(Rect r, double d)
        {
            r.Inflate(d, d);
            return r;
        }
    }
}
