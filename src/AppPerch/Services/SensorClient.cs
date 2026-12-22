using System;
using System.IO;
using System.IO.Pipes;
using System.Security.Principal;
using System.Text.Json;
using System.Threading;
using AppPerch.Sensors;

namespace AppPerch.Services;

public enum SensorStatus { Off, NotInstalled, NotRunning, Starting, Running, DriverMissing, Failed, Outdated }

/// <summary>
/// CPU / GPU / memory temperatures from the sensor service (AppPerchSensors.exe, running as SYSTEM).
/// Reads its pipe on a background thread and only trusts a pipe owned by SYSTEM or Administrators: any
/// program can create a pipe with this name, but one running with normal rights can't give it that owner.
/// </summary>
public sealed class SensorClient : IDisposable
{
    private readonly object _gate = new();
    private Thread? _thread;
    private CancellationTokenSource? _cts;
    private NamedPipeClientStream? _pipe;

    public SensorStatus Status { get; private set; } = SensorStatus.Off;
    public string? Error { get; private set; }

    /// <summary>Hardware the service is stuck opening or reading (e.g. "CPU, memory"); null if none. Services before 1.3.3 never set it.</summary>
    public string? Stalled { get; private set; }

    /// <summary>The service's version as it reports it; null until connected.</summary>
    public string? HostVersion { get; private set; }

    /// <summary>Celsius; NaN when unavailable.</summary>
    public double CpuTemp { get; private set; } = double.NaN;
    public double GpuTemp { get; private set; } = double.NaN;
    public double GpuHotSpot { get; private set; } = double.NaN;
    public double MemoryTemp { get; private set; } = double.NaN;
    public string? CpuName { get; private set; }
    public string? GpuName { get; private set; }

    public void Start()
    {
        lock (_gate)
        {
            if (_thread != null) return;
            _cts = new CancellationTokenSource();
            var token = _cts.Token;
            Status = SensorStatus.Starting;
            _thread = new Thread(() => Loop(token)) { IsBackground = true, Name = "AppPerch sensor client" };
            _thread.Start();
        }
    }

    public void Stop()
    {
        lock (_gate)
        {
            if (_thread == null) return;
            _cts?.Cancel();
            try { _pipe?.Dispose(); } catch { } // unblocks a pending read
            _thread = null;
            _cts = null;
            Status = SensorStatus.Off;
            ClearReadings();
        }
    }

    /// <summary>Drops the connection and connects again (after installing or updating the service).</summary>
    public void Restart()
    {
        Stop();
        Start();
    }

    private void ClearReadings()
    {
        CpuTemp = GpuTemp = GpuHotSpot = MemoryTemp = double.NaN;
        Stalled = null;
    }

    private void Loop(CancellationToken token)
    {
        DateTime lastRunAttempt = DateTime.MinValue;
        while (!token.IsCancellationRequested)
        {
            if (!SensorService.IsInstalled)
            {
                Status = SensorStatus.NotInstalled;
                HostVersion = null;
                ClearReadings();
                token.WaitHandle.WaitOne(3000);
                continue;
            }

            var pipe = new NamedPipeClientStream(".", SensorProtocol.PipeName, PipeDirection.In, PipeOptions.None);
            lock (_gate)
            {
                if (token.IsCancellationRequested) { pipe.Dispose(); return; }
                _pipe = pipe;
            }
            try
            {
                try
                {
                    pipe.Connect(2000);
                }
                catch (Exception ex) when (ex is TimeoutException or IOException)
                {
                    Status = SensorStatus.NotRunning;
                    ClearReadings();
                    // Started at boot; if it isn't running (stopped, crashed past its restarts), start it.
                    if (DateTime.UtcNow - lastRunAttempt > TimeSpan.FromSeconds(30))
                    {
                        lastRunAttempt = DateTime.UtcNow;
                        TaskSchedulerCom.Run(SensorProtocol.TaskName);
                    }
                    token.WaitHandle.WaitOne(3000);
                    continue;
                }

                if (!IsTrustedServer(pipe, out string owner))
                {
                    Status = SensorStatus.Failed;
                    Error = $"Another program is using the sensor service's pipe name (pipe owner {owner}).";
                    Log.Write("Sensor pipe has an untrusted owner: " + owner);
                    ClearReadings();
                    token.WaitHandle.WaitOne(15000);
                    continue;
                }

                ReadReadings(pipe, token);
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException)
            {
                // service stopped or restarted, or Stop() closed the pipe
            }
            finally
            {
                lock (_gate) if (_pipe == pipe) _pipe = null;
                pipe.Dispose();
            }

            if (!token.IsCancellationRequested)
            {
                Status = SensorStatus.NotRunning;
                ClearReadings();
                token.WaitHandle.WaitOne(1000);
            }
        }
    }

    private static bool IsTrustedServer(NamedPipeClientStream pipe, out string owner)
    {
        owner = "unknown";
        try
        {
            if (pipe.GetAccessControl().GetOwner(typeof(SecurityIdentifier)) is not SecurityIdentifier sid) return false;
            owner = sid.Value;
            return sid.IsWellKnown(WellKnownSidType.LocalSystemSid) || sid.IsWellKnown(WellKnownSidType.BuiltinAdministratorsSid);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or InvalidOperationException or IOException)
        {
            return false;
        }
    }

    private void ReadReadings(Stream pipe, CancellationToken token)
    {
        var line = new MemoryStream();
        var buf = new byte[1024];
        while (!token.IsCancellationRequested)
        {
            int n = pipe.Read(buf, 0, buf.Length);
            if (n <= 0) return;
            int start = 0;
            for (int i = 0; i < n; i++)
            {
                if (buf[i] != (byte)'\n') continue;
                line.Write(buf, start, i - start);
                Apply(line.GetBuffer().AsSpan(0, (int)line.Length));
                line.SetLength(0);
                start = i + 1;
            }
            line.Write(buf, start, n - start);
            if (line.Length > SensorProtocol.MaxLineBytes) throw new IOException("Sensor reading too long.");
        }
    }

    private void Apply(ReadOnlySpan<byte> json)
    {
        try
        {
            var r = new Utf8JsonReader(json);
            using var doc = JsonDocument.ParseValue(ref r);
            var root = doc.RootElement;
            HostVersion = Str(root, SensorProtocol.P_HostVersion);
            if (!root.TryGetProperty(SensorProtocol.P_Protocol, out var v) || !v.TryGetInt32(out int proto) || proto != SensorProtocol.Version)
            {
                Status = SensorStatus.Outdated;
                ClearReadings();
                return;
            }
            Error = Str(root, SensorProtocol.P_Error);
            Stalled = Str(root, SensorProtocol.P_Stalled);
            CpuTemp = Num(root, SensorProtocol.P_Cpu);
            GpuTemp = Num(root, SensorProtocol.P_Gpu);
            GpuHotSpot = Num(root, SensorProtocol.P_GpuHotSpot);
            MemoryTemp = Num(root, SensorProtocol.P_Memory);
            CpuName = Str(root, SensorProtocol.P_CpuName) ?? CpuName;
            GpuName = Str(root, SensorProtocol.P_GpuName) ?? GpuName;
            Status = Str(root, SensorProtocol.P_Status) switch
            {
                SensorProtocol.S_Running => SensorStatus.Running,
                SensorProtocol.S_DriverMissing => SensorStatus.DriverMissing,
                SensorProtocol.S_Failed => SensorStatus.Failed,
                _ => SensorStatus.Starting,
            };
        }
        catch (JsonException ex)
        {
            Log.Write("Bad sensor reading: " + ex.Message);
        }

        static string? Str(JsonElement e, string name) =>
            e.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.String ? p.GetString() : null;

        static double Num(JsonElement e, string name) =>
            e.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.Number ? p.GetDouble() : double.NaN;
    }

    public void Dispose() => Stop();
}
