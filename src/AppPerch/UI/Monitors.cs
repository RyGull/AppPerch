using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using AppPerch.Native;

namespace AppPerch.UI;

public sealed class MonitorInfo
{
    public IntPtr Handle { get; init; }
    public NativeMethods.RECT Bounds { get; init; }
    public NativeMethods.RECT WorkArea { get; init; }
    public bool IsPrimary { get; init; }
    public string DeviceName { get; init; } = string.Empty;
    public double Scale { get; init; } = 1.0;

    public override string ToString() =>
        $"{(IsPrimary ? "Primary – " : "")}{DeviceName.Replace(@"\\.\", "")} ({Bounds.Width}×{Bounds.Height}, {Scale * 100:0}%)";
}

public static class Monitors
{
    public static List<MonitorInfo> GetAll()
    {
        var list = new List<MonitorInfo>();
        NativeMethods.EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (IntPtr h, IntPtr _, ref NativeMethods.RECT _, IntPtr _) =>
        {
            var mi = new NativeMethods.MONITORINFOEX { cbSize = Marshal.SizeOf<NativeMethods.MONITORINFOEX>() };
            if (NativeMethods.GetMonitorInfo(h, ref mi))
            {
                double scale = 1.0;
                try
                {
                    if (NativeMethods.GetDpiForMonitor(h, 0, out uint dx, out _) == 0) scale = dx / 96.0;
                }
                catch (DllNotFoundException)
                {
                    // Pre-8.1: system DPI only.
                }
                list.Add(new MonitorInfo
                {
                    Handle = h,
                    Bounds = mi.rcMonitor,
                    WorkArea = mi.rcWork,
                    IsPrimary = (mi.dwFlags & NativeMethods.MONITORINFOF_PRIMARY) != 0,
                    DeviceName = mi.szDevice,
                    Scale = scale,
                });
            }
            return true;
        }, IntPtr.Zero);

        // Stable order: primary first, then left-to-right.
        list.Sort((a, b) =>
        {
            if (a.IsPrimary != b.IsPrimary) return a.IsPrimary ? -1 : 1;
            int c = a.Bounds.Left.CompareTo(b.Bounds.Left);
            return c != 0 ? c : a.Bounds.Top.CompareTo(b.Bounds.Top);
        });
        return list;
    }

    public static MonitorInfo Select(int index)
    {
        var all = GetAll();
        if (all.Count == 0)
            return new MonitorInfo { Bounds = new NativeMethods.RECT(0, 0, 1920, 1080), WorkArea = new NativeMethods.RECT(0, 0, 1920, 1040), IsPrimary = true };
        if (index >= 0 && index < all.Count) return all[index];
        return all[0];
    }
}
