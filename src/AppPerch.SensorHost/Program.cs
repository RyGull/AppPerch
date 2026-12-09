using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using AppPerch.Sensors;

namespace AppPerch.SensorHost;

public static class Program
{
    public const string UninstallArg = "--uninstall";

    public static int Main(string[] args)
    {
        if (args.Contains(UninstallArg, StringComparer.OrdinalIgnoreCase)) return Uninstall();
        return SensorServer.Run();
    }

    /// <summary>
    /// Removes the task and the install folder. Run elevated, from the installed copy, by the dock's
    /// Settings or the AppPerch uninstaller.
    /// </summary>
    private static int Uninstall()
    {
        string self = Environment.ProcessPath ?? "";
        if (!string.Equals(self, SensorProtocol.ExePath, StringComparison.OrdinalIgnoreCase)) return 3;

        TaskSchedulerCom.Stop(SensorProtocol.TaskName);
        if (!TaskSchedulerCom.Delete(SensorProtocol.TaskName)) return 4;
        WaitForOtherInstances(self, TimeSpan.FromSeconds(10));

        // This exe is still running, so the folder is removed by a short-lived cmd.exe once it exits.
        // Paths are fixed (System32 from the API, the install folder from the known-folder API).
        string cmd = Path.Combine(Environment.SystemDirectory, "cmd.exe");
        string ping = Path.Combine(Environment.SystemDirectory, "PING.EXE");
        var psi = new ProcessStartInfo(cmd, $"/d /c \"\"{ping}\" -n 3 127.0.0.1 >nul & rmdir /s /q \"{SensorProtocol.InstallDirectory}\"\"")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = Environment.SystemDirectory,
        };
        Process.Start(psi)?.Dispose();
        return 0;
    }

    private static void WaitForOtherInstances(string exe, TimeSpan timeout)
    {
        var until = DateTime.UtcNow + timeout;
        int me = Environment.ProcessId;
        while (DateTime.UtcNow < until)
        {
            var others = Process.GetProcessesByName(Path.GetFileNameWithoutExtension(SensorProtocol.ExeName))
                .Where(p => p.Id != me && string.Equals(NativeProcess.ImagePath(p.Id), exe, StringComparison.OrdinalIgnoreCase))
                .ToList();
            if (others.Count == 0) return;
            foreach (var p in others) p.WaitForExit(500);
        }
    }
}
