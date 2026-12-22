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
/// client. Hardware is opened when the first client connects and only polled while one is connected.
/// </summary>
/// <remarks>
/// Opening LibreHardwareMonitor probes the hardware, and a probe can hang (another hardware monitor holding
/// the bus, or security software stalling the driver). So the CPU, GPU and memory groups are added one at a
/// time on their own threads, readings report a group that takes longer than
/// <see cref="SensorProtocol.ProbeTimeoutMs"/> as stuck, and the others work meanwhile. Sampling runs on its
/// own thread outside <see cref="Gate"/>, so a hung read can't stop the pipe from answering. Once opened, the
/// hardware stays open (a group that's still probing can't be closed safely); it's reopened only when PawnIO
/// is installed after the start.
/// </remarks>
internal static class SensorServer
{
    private const int MaxClients = 8;
    private const int UpdateStallMs = 10000;
    private const string PawnIoUninstallKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\PawnIO";

    /// <summary>One step of opening the hardware. Fields are guarded by <see cref="Gate"/>.</summary>
    private sealed class Probe(string name)
    {
        public readonly string Name = name;
        public bool Pending, Done, StallLogged;
        public DateTime Started;
        public string? Error;
    }

    private sealed class Attempt
    {
        public readonly Computer Computer = new();
        public readonly Probe Startup = new("startup"), Cpu = new("CPU"), Gpu = new("GPU"), Memory = new("memory");
        public Probe[] Probes => [Startup, Cpu, Gpu, Memory];
        public bool AnyPending => Probes.Any(p => p.Pending);
    }

    private static readonly object Gate = new();
    private static Attempt? _attempt;
    private static int _clients;
    private static bool _driverPresent;
    private static DateTime _lastDriverCheck;
    private static string? _updating;          // hardware category being read right now
    private static DateTime _updateStarted;
    private static bool _updateStallLogged;
    private static string? _sampleError;
    private static double _cpu = double.NaN, _gpu = double.NaN, _hot = double.NaN, _mem = double.NaN;
    private static string? _cpuName, _gpuName;

    private static readonly string HostVersion =
        Assembly.GetExecutingAssembly().GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0] ?? "0.0.0";

    public static int Run()
    {
        HostLog.Write($"AppPerch sensor service {HostVersion} started");
        new Thread(SampleLoop) { IsBackground = true, Name = "Sampler" }.Start();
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
                if (first) HostLog.Write("Another process already owns the pipe name; exiting");
                return first ? 1 : 0; // another server owns the name
            }
            catch (IOException ex)
            {
                if (first)
                {
                    HostLog.Write("Couldn't create the pipe: " + ex.Message);
                    return 1;
                }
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
                if (_clients == 0) ClearReadings();
            }
        }
    }

    /// <summary>Call with Gate held.</summary>
    private static byte[] Reading()
    {
        var (status, error, stalled) = State();
        using var ms = new MemoryStream();
        using (var w = new Utf8JsonWriter(ms))
        {
            w.WriteStartObject();
            w.WriteNumber(SensorProtocol.P_Protocol, SensorProtocol.Version);
            w.WriteString(SensorProtocol.P_HostVersion, HostVersion);
            w.WriteString(SensorProtocol.P_Status, status);
            if (error != null) w.WriteString(SensorProtocol.P_Error, error);
            if (stalled != null) w.WriteString(SensorProtocol.P_Stalled, stalled);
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

    /// <summary>Status, error and stuck hardware for a reading. Call with Gate held.</summary>
    private static (string status, string? error, string? stalled) State()
    {
        var a = _attempt;
        if (a == null) return (SensorProtocol.S_Starting, null, null);

        var now = DateTime.UtcNow;
        var stalled = a.Probes.Where(p => p.Pending && (now - p.Started).TotalMilliseconds > SensorProtocol.ProbeTimeoutMs)
            .Select(p => p.Name).ToList();
        if (_updating != null && (now - _updateStarted).TotalMilliseconds > UpdateStallMs && !stalled.Contains(_updating))
            stalled.Add(_updating);
        string? stall = stalled.Count > 0 ? string.Join(", ", stalled) : null;

        var errors = a.Probes.Where(p => p.Error != null).Select(p => $"{p.Name}: {p.Error}").ToList();
        string? error = errors.Count > 0 ? string.Join("; ", errors) : _sampleError;

        if (a.Startup.Error != null) return (SensorProtocol.S_Failed, error, stall);
        if (!a.Cpu.Done && !a.Gpu.Done && !a.Memory.Done)
        {
            bool allFailed = a.Cpu.Error != null && a.Gpu.Error != null && a.Memory.Error != null;
            return (allFailed ? SensorProtocol.S_Failed : SensorProtocol.S_Starting, error, stall);
        }
        return (_driverPresent ? SensorProtocol.S_Running : SensorProtocol.S_DriverMissing, error, stall);
    }

    private static bool IsPawnIoInstalled()
    {
        using var k = Registry.LocalMachine.OpenSubKey(PawnIoUninstallKey);
        return k != null;
    }

    /// <summary>Starts opening the hardware unless it's open or opening. A failed attempt is retried. Call with Gate held.</summary>
    private static void EnsureOpen()
    {
        if (_attempt is { } old)
        {
            bool failed = old.Startup.Error != null || (old.Cpu.Error != null && old.Gpu.Error != null && old.Memory.Error != null);
            if (!failed || old.AnyPending) return;
            try { if (old.Startup.Done) old.Computer.Close(); } catch (Exception) { }
        }
        var a = new Attempt();
        _attempt = a;
        new Thread(() => OpenAll(a)) { IsBackground = true, Name = "Open sensors" }.Start();
    }

    private static void OpenAll(Attempt a)
    {
        bool pawn = IsPawnIoInstalled();
        lock (Gate)
        {
            _driverPresent = pawn;
            _lastDriverCheck = DateTime.UtcNow;
        }
        HostLog.Write("Opening sensors; PawnIO driver " + (pawn ? "installed" : "not installed"));
        if (!RunProbe(a, a.Startup, () => a.Computer.Open())) return;

        var cpu = new Thread(() => RunProbe(a, a.Cpu, () => a.Computer.IsCpuEnabled = true)) { IsBackground = true, Name = "Open CPU" };
        var mem = new Thread(() => RunProbe(a, a.Memory, () => a.Computer.IsMemoryEnabled = true)) { IsBackground = true, Name = "Open memory" };
        cpu.Start();
        mem.Start();
        // With the CPU enabled, LHM's GPU group looks up the Intel CPUs and, if the CPU group isn't there yet,
        // builds one itself while holding the lock that every reading needs. IsCpuEnabled only turns true once
        // the CPU group is in, so waiting here keeps a stuck CPU probe from taking the GPU and all readings with it.
        if (!cpu.Join(SensorProtocol.ProbeTimeoutMs))
            HostLog.Write("Opening the GPU without waiting for the CPU; Intel integrated graphics won't be read");
        RunProbe(a, a.Gpu, () => a.Computer.IsGpuEnabled = true);

        cpu.Join();
        mem.Join();
        try
        {
            var hw = a.Computer.Hardware.Select(h => $"{h.HardwareType} \"{h.Name}\"").ToList();
            HostLog.Write("Hardware: " + (hw.Count > 0 ? string.Join(", ", hw) : "none"));
        }
        catch (Exception ex)
        {
            HostLog.Write("Listing hardware failed: " + ex.Message);
        }
    }

    private static bool RunProbe(Attempt a, Probe p, Action open)
    {
        var started = DateTime.UtcNow;
        lock (Gate)
        {
            p.Pending = true;
            p.Started = started;
        }
        try
        {
            open();
            double s = (DateTime.UtcNow - started).TotalSeconds;
            lock (Gate)
            {
                p.Pending = false;
                p.Done = true;
            }
            HostLog.Write($"Opened {p.Name} in {s:0.0} s" + (p.StallLogged ? " (late)" : ""));
            return true;
        }
        catch (Exception ex)
        {
            lock (Gate)
            {
                p.Pending = false;
                p.Error = ex.Message;
            }
            HostLog.Write($"Opening {p.Name} failed: {ex}");
            return false;
        }
    }

    private static void ClearReadings() => _cpu = _gpu = _hot = _mem = double.NaN;

    private static void SampleLoop()
    {
        while (true)
        {
            Thread.Sleep(SensorProtocol.SampleIntervalMs);
            Attempt? a, reopen = null;
            lock (Gate)
            {
                LogStalls();
                a = _attempt;
                if (_clients == 0 || a == null || !a.Startup.Done) continue;

                // PawnIO installed after the sensors opened: reopen so CPU and memory sensors appear.
                if (!_driverPresent && DateTime.UtcNow - _lastDriverCheck > TimeSpan.FromSeconds(20))
                {
                    _lastDriverCheck = DateTime.UtcNow;
                    if (IsPawnIoInstalled() && !a.AnyPending)
                    {
                        reopen = a;
                        _attempt = null;
                        ClearReadings();
                    }
                }
            }

            if (reopen != null)
            {
                HostLog.Write("PawnIO driver installed; reopening sensors");
                try { reopen.Computer.Close(); } catch (Exception ex) { HostLog.Write("Closing sensors failed: " + ex.Message); }
                lock (Gate) if (_clients > 0) EnsureOpen();
                continue;
            }
            Sample(a);
        }
    }

    /// <summary>Logs each stuck probe or read once. Call with Gate held.</summary>
    private static void LogStalls()
    {
        var now = DateTime.UtcNow;
        if (_attempt != null)
            foreach (var p in _attempt.Probes)
                if (p.Pending && !p.StallLogged && (now - p.Started).TotalMilliseconds > SensorProtocol.ProbeTimeoutMs)
                {
                    p.StallLogged = true;
                    HostLog.Write($"Opening {p.Name} has taken over {SensorProtocol.ProbeTimeoutMs / 1000} s and may be stuck. " +
                                  "Another hardware monitor or security software can block it.");
                }
        if (_updating != null && !_updateStallLogged && (now - _updateStarted).TotalMilliseconds > UpdateStallMs)
        {
            _updateStallLogged = true;
            HostLog.Write($"Reading {_updating} has taken over {UpdateStallMs / 1000} s and may be stuck.");
        }
    }

    private static string Category(HardwareType t) => t switch
    {
        HardwareType.Cpu => "CPU",
        HardwareType.GpuNvidia or HardwareType.GpuAmd or HardwareType.GpuIntel => "GPU",
        HardwareType.Memory => "memory",
        _ => t.ToString(),
    };

    /// <summary>Reads the hardware outside Gate, so a hung read can't stop the pipe from answering.</summary>
    private static void Sample(Attempt a)
    {
        double cpu = double.NaN, gpu = double.NaN, hot = double.NaN, mem = double.NaN;
        string? cpuName = null, gpuName = null, error = null;
        foreach (var hw in a.Computer.Hardware)
        {
            lock (Gate)
            {
                _updating = Category(hw.HardwareType);
                _updateStarted = DateTime.UtcNow;
            }
            List<ISensor> temps;
            try
            {
                hw.Update();
                foreach (var sub in hw.SubHardware) sub.Update();
                temps = hw.Sensors.Concat(hw.SubHardware.SelectMany(s => s.Sensors))
                    .Where(s => s.SensorType == SensorType.Temperature && s.Value.HasValue && s.Value > 0 && s.Value < 150)
                    .ToList();
            }
            catch (Exception ex)
            {
                error = $"{hw.Name}: {ex.Message}";
                continue;
            }
            finally
            {
                lock (Gate)
                {
                    if (_updateStallLogged)
                        HostLog.Write($"Reading {_updating} finished after {(DateTime.UtcNow - _updateStarted).TotalSeconds:0.0} s");
                    _updating = null;
                    _updateStallLogged = false;
                }
            }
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
                    cpuName = hw.Name;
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
                        gpuName = hw.Name;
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

        lock (Gate)
        {
            if (_attempt != a || _clients == 0) return; // reopened, or every client left, while reading
            _cpu = cpu;
            _gpu = gpu;
            _hot = hot;
            _mem = mem;
            _cpuName = cpuName ?? _cpuName;
            _gpuName = gpuName ?? _gpuName;
            if (error != _sampleError && error != null) HostLog.Write("Reading failed: " + error);
            _sampleError = error;
        }
    }
}
