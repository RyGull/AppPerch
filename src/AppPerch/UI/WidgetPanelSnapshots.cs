using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using AppPerch.Models;
using AppPerch.Services;
using AppPerch.Widgets;

namespace AppPerch.UI;

/// <summary>
/// Smoke test: renders every widget's hover panel with sample data, in each built-in theme given, to PNG sheets
/// that CI uploads, so the panels can be checked by eye without a Windows machine.
/// </summary>
public static class WidgetPanelSnapshots
{
    public static void Write(string dir, IEnumerable<string> themeNames)
    {
        Directory.CreateDirectory(dir);
        var state = SampleState();
        var weather = new WeatherReport(9, 6.5, 2, false, 11.5, 4, 71, 14.5, DateTime.UtcNow.AddMinutes(-11));
        var media = new MediaInfo("Midnight Signals", "The Example Band", "Spotify.exe", "Spotify", true, true, true, SampleArt());

        foreach (var name in themeNames)
        {
            var theme = DockTheme.BuiltIn.First(t => t.Name == name);
            var panels = new List<WidgetPanel>();
            foreach (var kind in Enum.GetValues<WidgetKind>())
            {
                // The temperature and combo widgets share the CPU, GPU and memory panels.
                if (kind is WidgetKind.CpuTemp or WidgetKind.GpuTemp or WidgetKind.MemoryTemp
                    or WidgetKind.CpuCombo or WidgetKind.GpuCombo or WidgetKind.MemoryCombo) continue;
                var item = DockItem.CreateWidget(kind);
                if (kind == WidgetKind.Weather)
                {
                    item.WeatherPlace = "Anytown";
                    item.WeatherLatitude = 40;
                    item.WeatherLongitude = -75;
                }
                var p = WidgetRenderer.BuildPanel(item, state, theme, 2.0, weather, media, (0.64, false));
                if (p != null) panels.Add(p);
            }
            // The empty states too: nothing playing, no place set.
            panels.Add(WidgetRenderer.BuildPanel(DockItem.CreateWidget(WidgetKind.Media), state, theme, 2.0, null, null, null)!);
            // Paused, no previous track, muted; and an app whose volume can't be found.
            panels.Add(WidgetRenderer.BuildPanel(DockItem.CreateWidget(WidgetKind.Media), state, theme, 2.0, null,
                media with { Playing = false, CanPrevious = false, AppName = "Brave", Title = "I'M BUILDING MY OWN MULTIPLAYER GAME FROM SCRATCH", Artist = "Example Streamer" }, (0.35, true))!);
            panels.Add(WidgetRenderer.BuildPanel(DockItem.CreateWidget(WidgetKind.Media), state, theme, 2.0, null,
                media with { Art = null, AppName = "Example Player" }, null)!);
            panels.Add(WidgetRenderer.BuildPanel(DockItem.CreateWidget(WidgetKind.Weather), state, theme, 2.0, null, null, null)!);

            File.WriteAllBytes(Path.Combine(dir, $"panels-{name.Replace(' ', '-').ToLowerInvariant()}.png"), Sheet(panels, theme.IsDark));
        }
    }

    /// <summary>Lays the panels out in columns on a wallpaper-like background and encodes a 2× PNG.</summary>
    private static byte[] Sheet(List<WidgetPanel> panels, bool dark)
    {
        const int cols = 4;
        const double gap = 24;
        double colW = panels.Max(p => p.Size.Width);
        var colH = new double[cols];
        var placed = new List<(WidgetPanel p, Point at)>();
        foreach (var p in panels)
        {
            int c = Array.IndexOf(colH, colH.Min());
            placed.Add((p, new Point(gap + c * (colW + gap), gap + colH[c])));
            colH[c] += p.Size.Height + gap;
        }
        double w = gap + cols * (colW + gap), h = gap + colH.Max();

        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            var bg = dark
                ? new LinearGradientBrush(Color.FromRgb(0x1A, 0x14, 0x4A), Color.FromRgb(0x0A, 0x3A, 0x5A), 35)
                : new LinearGradientBrush(Color.FromRgb(0xDD, 0xE8, 0xFF), Color.FromRgb(0xF7, 0xE6, 0xF2), 35);
            dc.DrawRectangle(bg, null, new Rect(0, 0, w, h));
            foreach (var (p, at) in placed)
            {
                dc.PushTransform(new TranslateTransform(at.X, at.Y));
                dc.DrawDrawing(p.Drawing);
                dc.Pop();
            }
        }
        var bmp = new RenderTargetBitmap((int)Math.Ceiling(w * 2), (int)Math.Ceiling(h * 2), 192, 192, PixelFormats.Pbgra32);
        bmp.Render(visual);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(bmp));
        using var ms = new MemoryStream();
        enc.Save(ms);
        return ms.ToArray();
    }

    private static WidgetState SampleState()
    {
        var s = new WidgetState
        {
            Now = DateTime.Now,
            CpuTemp = 62, GpuTemp = 71, GpuHotSpot = 84, MemoryTemp = 44,
            CpuName = "AMD Ryzen 7 7800X3D 8-Core Processor", GpuName = "NVIDIA GeForce RTX 4070 SUPER",
            SensorStatus = SensorStatus.Running,
            RecycleItems = 37, RecycleBytes = 432_000_000,
            Battery = (0.78, true),
            Volume = (0.64, false), VolumeDevice = "Speakers (Realtek High Definition Audio)",
            Adapters = new List<NetAdapter>
            {
                new("Ethernet", "Intel(R) Ethernet Controller I225-V", false, false, true),
                new("Ethernet 2", "Realtek PCIe 2.5GbE", false, false, false),
                new("Wi-Fi", "Intel(R) Wi-Fi 6E AX210", true, false, true),
            },
        };
        double[] cpu = { 12, 15, 14, 22, 30, 28, 19, 17, 25, 41, 55, 48, 33, 27, 22, 20, 18, 24, 31, 29, 26, 22, 19, 21, 28, 35, 30, 26, 24, 23 };
        double[] gpu = { 5, 6, 5, 8, 40, 72, 85, 88, 90, 86, 91, 89, 87, 84, 80, 78, 82, 85, 88, 90, 92, 89, 87, 85, 84, 86, 88, 87, 85, 86 };
        double[] dn = { 1.2, 0.8, 3.5, 12.4, 25.1, 30.2, 28.4, 22.1, 18.5, 9.2, 4.1, 2.2, 1.5, 1.1, 0.9, 0.8, 6.5, 14.2, 18.8, 16.3, 11.2, 7.4, 3.3, 2.1, 1.6, 1.2, 1.0, 0.9, 3.2, 4.8 };
        for (int i = 0; i < 30; i++)
        {
            s.PushCpu(cpu[i] / 100);
            s.PushGpu(gpu[i] / 100, 9_900_000_000);
            s.PushMemory(0.48 + i * 0.0048, (ulong)(34_250_000_000 * (0.48 + i * 0.0048)), 34_250_000_000);
            s.PushNetwork(dn[i] * 1048576, dn[i] * 1048576 * 0.06);
        }
        return s;
    }

    private static ImageSource SampleArt()
    {
        var g = new DrawingGroup();
        using (var dc = g.Open())
        {
            var grad = new LinearGradientBrush(new GradientStopCollection
            {
                new(Color.FromRgb(0xFF, 0x6A, 0x88), 0), new(Color.FromRgb(0x8A, 0x4D, 0xFF), 0.55), new(Color.FromRgb(0x1E, 0x3C, 0x72), 1),
            }, new Point(0, 0), new Point(1, 1));
            dc.DrawRectangle(grad, null, new Rect(0, 0, 96, 96));
            dc.DrawEllipse(new SolidColorBrush(Color.FromArgb(0x2E, 255, 255, 255)), null, new Point(62, 38), 18, 18);
        }
        var img = new DrawingImage(g);
        img.Freeze();
        return img;
    }
}
