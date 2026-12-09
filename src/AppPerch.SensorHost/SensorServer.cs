using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Reflection;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using LibreHardwareMonitor.Hardware;
using Microsoft.Win32;
using AppPerch.Sensors;

namespace AppPerch.SensorHost;

/// <summary>
/// Serves temperature readings on a named pipe. Clients can only read: the pipe's ACL gives interactive
/// users read access and nothing else (no write, no new instances), and the server never reads from a
/// client. Hardware is only polled while at least one client is connected.
/// </summary>
internal static class SensorServer
{
    private const int MaxClients = 8;
    private const string PawnIoUninstallKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\PawnIO";

    private static readonly object Gate = new();
    private static Computer? _computer;
    private static bool _opening;
    private static int _clients;
    private static string _status = SensorProtocol.S_Starting;
    private static string? _error;
    private static double _cpu = double.NaN, _gpu = double.NaN, _hot = double.NaN, _mem = double.NaN;
    private static string? _cpuName, _gpuName;
    private static DateTime _lastDriverCheck;

    private static readonly string HostVersion =
        Assembly.GetExecutingAssembly().GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0] ?? "0.0.0";

    public static int Run()
    {
        using var sampler = new Timer(_ => Sample(), null, 0, SensorProtocol.SampleIntervalMs);
        bool first = true;
        while (true)
        {
            NamedPipeServerStream server;
            try
            {
                // FirstPipeInstance: fail instead of joining a pipe someone else created under this name.
                server = NamedPipeServerStreamAcl.Create(SensorProtocol.PipeName, PipeDirection.Out, MaxClients,
                    PipeTransmissionMode.Byte, PipeOptions.Asynchronous | (first ? PipeOptions.FirstPipeInstance : PipeOptions.None),
                    0, 4096, CreateSecurity());
            }
            catch (UnauthorizedAccessException)
            {
                return first ? 1 : 0; // another server owns the name
            }
            catch (IOException)
            {
                if (first) return 1;
                Thread.Sleep(500); // all instances busy
                continue;
            }
            first = false;

            try
            {
                server.WaitForConnection();
            }
            catch (IOException)
            {
                server.Dispose();
                continue;
            }
            // The connected instance stays open while the next one is created, so the name is never free.
            _ = Task.Run(() => Serve(server));
        }
    }

    /// <summary>
    /// Owner SYSTEM (clients check this: a normal-rights process can't create a pipe owned by SYSTEM or
    /// Administrators). Interactive users may read and query it, nothing else: no writing, no new instances.
    /// </summary>
    private static PipeSecurity CreateSecurity()
    {
        var ps = new PipeSecurity();
        ps.SetOwner(new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null));
        ps.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null), PipeAccessRights.FullControl, AccessControlType.Allow));
        ps.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null), PipeAccessRights.FullControl, AccessControlType.Allow));
        ps.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.InteractiveSid, null),
            PipeAccessRights.Read | PipeAccessRights.WriteAttributes | PipeAccessRights.Synchronize, AccessControlType.Allow));
        return ps;
    }

    private static void Serve(NamedPipeServerStream pipe)
    {
        lock (Gate)
        {
            _clients++;
            EnsureOpen();
        }
        try
        {
            using (pipe)
            {
                while (pipe.IsConnected)
                {
                    byte[] line;
                    lock (Gate) line = Reading();
                    pipe.Write(line, 0, line.Length);
                    pipe.Flush();
                    Thread.Sleep(SensorProtocol.SampleIntervalMs);
                }
            }
        }
        catch (IOException)
        {
            // client went away
        }
        catch (ObjectDisposedException)
        {
        }
        finally
        {
            lock (Gate)
            {
                _clients--;
                if (_clients == 0) Close();
            }
        }
    }

    private static byte[] Reading()
    {
        using var ms = new MemoryStream();
        using (var w = new Utf8JsonWriter(ms))
        {
            w.WriteStartObject();
            w.WriteNumber(SensorProtocol.P_Protocol, SensorProtocol.Version);
            w.WriteString(SensorProtocol.P_HostVersion, HostVersion);
            w.WriteString(SensorProtocol.P_Status, _status);
            if (_error != null) w.WriteString(SensorProtocol.P_Error, _error);
            Num(w, SensorProtocol.P_Cpu, _cpu);
            Num(w, SensorProtocol.P_Gpu, _gpu);
            Num(w, SensorProtocol.P_GpuHotSpot, _hot);
            Num(w, SensorProtocol.P_Memory, _mem);
            if (_cpuName != null) w.WriteString(SensorProtocol.P_CpuName, _cpuName);
            if (_gpuName != null) w.WriteString(SensorProtocol.P_GpuName, _gpuName);
            w.WriteEndObject();
        }
        ms.WriteByte((byte)'\n');
        return ms.ToArray();

        static void Num(Utf8JsonWriter w, string name, double v)
        {
            if (!double.IsNaN(v)) w.WriteNumber(name, Math.Round(v, 1));
        }
    }

    private static bool IsPawnIoInstalled()
    {
        using var k = Registry.LocalMachine.OpenSubKey(PawnIoUninstallKey);
        return k != null;
    }

    /// <summary>Opens LibreHardwareMonitor in the background. Call with Gate held.</summary>
    private static void EnsureOpen()
    {
        if (_computer != null || _opening) return;
        _opening = true;
        _status = SensorProtocol.S_Starting;
        _error = null;
        Task.Run(() =>
        {
            try
            {
                var c = new Computer { IsCpuEnabled = true, IsGpuEnabled = true, IsMemoryEnabled = true };
                c.Open();
                lock (Gate)
                {
                    _opening = false;
                    if (_clients == 0)
                    {
                        c.Close();
                        return;
                    }
                    _computer = c;
                    _status = IsPawnIoInstalled() ? SensorProtocol.S_Running : SensorProtocol.S_DriverMissing;
                    _lastDriverCheck = DateTime.UtcNow;
                }
            }
            catch (Exception ex)
            {
                lock (Gate)
                {
                    _opening = false;
                    _status = SensorProtocol.S_Failed;
                    _error = ex.Message;
                }
            }
        });
    }

    /// <summary>Call with Gate held.</summary>
    private static void Close()
    {
        try { _computer?.Close(); } catch (Exception) { }
        _computer = null;
        _cpu = _gpu = _hot = _mem = double.NaN;
        _status = SensorProtocol.S_Starting;
    }

    private static void Sample()
    {
        lock (Gate)
        {
            if (_computer == null) return;

            // PawnIO installed after the sensors opened: reopen so CPU and memory sensors appear.
            if (_status == SensorProtocol.S_DriverMissing && DateTime.UtcNow - _lastDriverCheck > TimeSpan.FromSeconds(20))
            {
                _lastDriverCheck = DateTime.UtcNow;
                if (IsPawnIoInstalled())
                {
                    Close();
                    EnsureOpen();
                    return;
                }
            }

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
                            _cpuName = hw.Name;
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
                                _gpuName = hw.Name;
                            }
                            break;
                        case HardwareType.Memory:
                            // Each DIMM's live reading is "DIMM #n". LHM also reports the sensor's configured
                            // limits (e.g. "Thermal Sensor Critical High Limit", often 85 °C) and its resolution
                            // as temperature sensors; those aren't readings.
                            var live = temps.Where(s => s.Name.StartsWith("DIMM", StringComparison.OrdinalIgnoreCase)).ToList();
                            if (live.Count == 0) break;
                            double m = live.Max(s => s.Value!.Value);
                            mem = double.IsNaN(mem) ? m : Math.Max(mem, m);
                            break;
                    }
                }
                _cpu = cpu;
                _gpu = gpu;
                _hot = hot;
                _mem = mem;
            }
            catch (Exception ex)
            {
                _error = ex.Message;
            }
        }
    }
}
