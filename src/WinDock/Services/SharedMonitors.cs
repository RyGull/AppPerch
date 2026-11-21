using System.Collections.Generic;
using System.Linq;

namespace WinDock.Services;

/// <summary>
/// GPU, temperature and network monitors shared by every dock. Each dock reports what it needs; a monitor
/// runs while at least one dock needs it. Two docks must not open LibreHardwareMonitor / PawnIO twice,
/// and one dock removing its widget must not stop a monitor another dock still shows.
/// </summary>
public static class SharedMonitors
{
    private static readonly Dictionary<object, (bool gpu, bool temps, bool net)> Wants = new();

    public static GpuMonitor Gpu { get; } = new();
    public static HardwareSensors Sensors { get; } = new();
    public static NetworkMonitor Network { get; } = new();

    public static void Update(object owner, bool gpu, bool temps, bool net)
    {
        Wants[owner] = (gpu, temps, net);
        Apply();
    }

    public static void Release(object owner)
    {
        Wants.Remove(owner);
        Apply();
    }

    private static void Apply()
    {
        if (Wants.Values.Any(w => w.gpu)) Gpu.Start(); else Gpu.Stop();
        if (Wants.Values.Any(w => w.temps)) Sensors.Start(); else Sensors.Stop();
        if (Wants.Values.Any(w => w.net)) Network.Start(); else Network.Stop();
    }

    public static void DisposeAll()
    {
        Wants.Clear();
        Gpu.Dispose();
        Sensors.Dispose();
        Network.Dispose();
    }
}
