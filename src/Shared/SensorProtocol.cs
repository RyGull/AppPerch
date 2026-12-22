using System;
using System.IO;

namespace AppPerch.Sensors;

/// <summary>
/// What the dock and the sensor host (AppPerchSensors.exe) agree on. The host runs as SYSTEM from
/// Program Files and writes one JSON line per sample to a named pipe that interactive users may only read.
/// </summary>
public static class SensorProtocol
{
    /// <summary>Bump when a reading's fields change incompatibly. The dock ignores a host with another version.</summary>
    public const int Version = 1;

    public const string PipeName = "AppPerch.Sensors.v1";
    public const string TaskName = "AppPerch Sensors";
    public const string ExeName = "AppPerchSensors.exe";

    /// <summary>The longest line a client will accept. A reading is a few hundred bytes.</summary>
    public const int MaxLineBytes = 8192;

    public const int SampleIntervalMs = 1500;

    /// <summary>
    /// %ProgramFiles%\AppPerch. Comes from the known-folder API, not the environment, and only
    /// administrators can write there, which is what lets the host start elevated without a prompt.
    /// </summary>
    public static string InstallDirectory =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "AppPerch");

    public static string ExePath => Path.Combine(InstallDirectory, ExeName);

    /// <summary>The service's log. Written by SYSTEM, readable by users.</summary>
    public static string LogPath => Path.Combine(InstallDirectory, "sensors.log");

    /// <summary>How long a hardware group may take to open before readings say it's stuck.</summary>
    public const int ProbeTimeoutMs = 15000;

    // JSON property names of a reading line.
    public const string P_Protocol = "v";
    public const string P_HostVersion = "host";
    public const string P_Status = "status";
    public const string P_Error = "error";
    public const string P_Cpu = "cpu";
    public const string P_Gpu = "gpu";
    public const string P_GpuHotSpot = "gpuHot";
    public const string P_Memory = "mem";
    public const string P_CpuName = "cpuName";
    public const string P_GpuName = "gpuName";
    /// <summary>Optional, added in 1.3.3: hardware the service is stuck on, e.g. "CPU, memory". Older docks ignore it.</summary>
    public const string P_Stalled = "stalled";

    // Values of P_Status.
    public const string S_Starting = "starting";
    public const string S_Running = "running";
    public const string S_DriverMissing = "driverMissing";
    public const string S_Failed = "failed";
}
