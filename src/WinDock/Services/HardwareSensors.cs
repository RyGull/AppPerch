using System;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using LibreHardwareMonitor.Hardware;
using Microsoft.Win32;

namespace WinDock.Services;

public enum SensorStatus { Off, NeedsAdmin, Starting, Running, DriverMissing, Failed }

/// <summary>
/// CPU / GPU / memory temperatures via LibreHardwareMonitor. CPU and DIMM sensors need the PawnIO
/// driver and an elevated process; GPU temperatures (NVAPI / ADL / IGCL) work elevated even without
/// PawnIO. Updates run on a background thread because LHM's hardware polling can take tens of ms.
/// </summary>
public sealed class HardwareSensors : IDisposable
{
    private const string PawnIoUninstallKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\PawnIO";

    private readonly object _gate = new();
    private Computer? _computer;
    private Timer? _timer;
    private bool _opening;

    public SensorStatus Status { get; private set; } = SensorStatus.Off;
    public string? Error { get; private set; }

    /// <summary>Celsius; NaN when unavailable.</summary>
    public double CpuTemp { get; private set; } = double.NaN;
    public double GpuTemp { get; private set; } = double.NaN;
    public double GpuHotSpot { get; private set; } = double.NaN;
    public double MemoryTemp { get; private set; } = double.NaN;
    public string? CpuName { get; private set; }
    public string? GpuName { get; private set; }

    public static bool IsPawnIoInstalled()
    {
        using var k = Registry.LocalMachine.OpenSubKey(PawnIoUninstallKey);
        return k != null;
    }

    public void Start()
    {
        lock (_gate)
        {
            if (_timer != null || _opening) return;
            if (!Elevation.IsElevated)
            {
                Status = SensorStatus.NeedsAdmin;
                return;
            }
            _opening = true;
            Status = SensorStatus.Starting;
        }

        Task.Run(() =>
        {
            try
            {
                var c = new Computer { IsCpuEnabled = true, IsGpuEnabled = true, IsMemoryEnabled = true };
                c.Open();
                lock (_gate)
                {
                    _computer = c;
                    _opening = false;
                    Status = IsPawnIoInstalled() ? SensorStatus.Running : SensorStatus.DriverMissing;
                    _timer = new Timer(_ => Sample(), null, 0, 1500);
                }
            }
            catch (Exception ex)
            {
                lock (_gate)
                {
                    _opening = false;
                    Status = SensorStatus.Failed;
                    Error = ex.Message;
                }
                Log.Write("Hardware sensors failed to start: " + ex);
            }
        });
    }

    public void Stop()
    {
        lock (_gate)
        {
            _timer?.Dispose();
            _timer = null;
            try { _computer?.Close(); } catch { }
            _computer = null;
            if (Status != SensorStatus.NeedsAdmin) Status = SensorStatus.Off;
            CpuTemp = GpuTemp = GpuHotSpot = MemoryTemp = double.NaN;
        }
    }

    public void Restart()
    {
        Stop();
        Start();
    }

    private void Sample()
    {
        lock (_gate)
        {
            if (_computer == null) return;
            try
            {
                double cpu = double.NaN, gpu = double.NaN, hot = double.NaN, mem = double.NaN;
                foreach (var hw in _computer.Hardware)
                {
                    hw.Update();
                    foreach (var sub in hw.SubHardware) sub.Update();
                    var temps = hw.Sensors.Concat(hw.SubHardware.SelectMany(s => s.Sensors))
                        .Where(s => s.SensorType == SensorType.Temperature && s.Value.HasValue && s.Value > 0 && s.Value < 150)
                        .ToList();
                    if (temps.Count == 0) continue;

                    switch (hw.HardwareType)
                    {
                        case HardwareType.Cpu:
                            // Intel: "CPU Package"; AMD: "Core (Tctl/Tdie)"; otherwise the hottest core.
                            var pkg = temps.FirstOrDefault(s => s.Name.Contains("Package", StringComparison.OrdinalIgnoreCase))
                                      ?? temps.FirstOrDefault(s => s.Name.Contains("Tctl", StringComparison.OrdinalIgnoreCase))
                                      ?? temps.FirstOrDefault(s => s.Name.Contains("Tdie", StringComparison.OrdinalIgnoreCase));
                            double v = pkg?.Value ?? temps.Max(s => s.Value!.Value);
                            cpu = double.IsNaN(cpu) ? v : Math.Max(cpu, v);
                            CpuName = hw.Name;
                            break;
                        case HardwareType.GpuNvidia:
                        case HardwareType.GpuAmd:
                        case HardwareType.GpuIntel:
                            var core = temps.FirstOrDefault(s => s.Name.Equals("GPU Core", StringComparison.OrdinalIgnoreCase))
                                       ?? temps.FirstOrDefault(s => s.Name.Contains("Core", StringComparison.OrdinalIgnoreCase))
                                       ?? temps[0];
                            var hs = temps.FirstOrDefault(s => s.Name.Contains("Hot Spot", StringComparison.OrdinalIgnoreCase));
                            // Prefer a discrete GPU's reading over an integrated one.
                            if (double.IsNaN(gpu) || hw.HardwareType != HardwareType.GpuIntel)
                            {
                                gpu = core.Value!.Value;
                                hot = hs?.Value ?? double.NaN;
                                GpuName = hw.Name;
                            }
                            break;
                        case HardwareType.Memory:
                            double m = temps.Max(s => s.Value!.Value);
                            mem = double.IsNaN(mem) ? m : Math.Max(mem, m);
                            break;
                    }
                }
                CpuTemp = cpu;
                GpuTemp = gpu;
                GpuHotSpot = hot;
                MemoryTemp = mem;
            }
            catch (Exception ex)
            {
                Log.Write("Sensor sample failed: " + ex.Message);
            }
        }
    }

    /// <summary>
    /// Installs the PawnIO driver with winget (official package namazso.PawnIO; winget downloads the
    /// signed installer from the publisher and checks its hash). Returns winget's exit code, or null if
    /// winget isn't available.
    /// </summary>
    public static async Task<int?> InstallPawnIoAsync()
    {
        try
        {
            using var p = Process.Start(new ProcessStartInfo("winget.exe",
                "install --id namazso.PawnIO -e --silent --accept-package-agreements --accept-source-agreements --disable-interactivity")
            {
                UseShellExecute = true, // shows winget's console so the user can see progress; UAC appears for the driver
            });
            if (p == null) return null;
            await p.WaitForExitAsync();
            return p.ExitCode;
        }
        catch (Exception ex)
        {
            Log.Write("winget not available: " + ex.Message);
            return null;
        }
    }

    public void Dispose() => Stop();
}
