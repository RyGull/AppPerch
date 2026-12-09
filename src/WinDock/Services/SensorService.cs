using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security;
using System.Threading.Tasks;
using Microsoft.Win32;
using WinDock.Sensors;

namespace WinDock.Services;

/// <summary>
/// Installs, updates and removes the hardware sensor service: WinDockSensors.exe in %ProgramFiles%\WinDock,
/// started at boot as SYSTEM by the "WinDock Sensors" task. The dock itself always runs with normal rights;
/// each of these steps asks for administrator permission once.
/// </summary>
public static class SensorService
{
    /// <summary>Elevated WinDock.exe mode that installs or updates the service from the embedded copy.</summary>
    public const string InstallArg = "--install-sensors";

    private const string ResourceName = "WinDockSensors.exe";
    private const string PawnIoUninstallKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\PawnIO";

    private static bool _installed;
    private static DateTime _checkedAt;

    /// <summary>Whether the service exe is installed (checked at most every 5 s).</summary>
    public static bool IsInstalled
    {
        get
        {
            if (DateTime.UtcNow - _checkedAt > TimeSpan.FromSeconds(5))
            {
                _installed = File.Exists(SensorProtocol.ExePath);
                _checkedAt = DateTime.UtcNow;
            }
            return _installed;
        }
    }

    private static void Recheck() => _checkedAt = DateTime.MinValue;

    // ---------------------------------------------------------------- from the dock (normal rights)

    /// <summary>
    /// Installs or updates the service: one UAC prompt for WinDock itself in <see cref="InstallArg"/> mode.
    /// Returns null if the prompt was cancelled, otherwise an error message or "" on success.
    /// </summary>
    public static async Task<string?> InstallAsync()
    {
        try
        {
            using var p = Process.Start(new ProcessStartInfo(Environment.ProcessPath!, InstallArg) { UseShellExecute = true, Verb = "runas" });
            if (p == null) return "WinDock couldn't start the installer.";
            await p.WaitForExitAsync();
            Recheck();
            return p.ExitCode switch
            {
                0 => "",
                3 => "This copy of WinDock doesn't include the sensor service.",
                4 => "The sensor service couldn't be copied to Program Files. If it's running, try again in a moment.",
                5 => "The sensor service's scheduled task couldn't be registered.",
                6 => "Installing the sensor service failed. The details are in the log (General → Backup → Open data folder).",
                _ => $"Installing the sensor service failed (code {p.ExitCode}). See the log.",
            };
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            return null;
        }
        catch (Exception ex)
        {
            Log.Write("Sensor service install failed: " + ex.Message);
            return ex.Message;
        }
    }

    /// <summary>Removes the service by running the installed copy with --uninstall (one UAC prompt).</summary>
    public static async Task<string?> UninstallAsync()
    {
        try
        {
            if (!File.Exists(SensorProtocol.ExePath)) return "";
            using var p = Process.Start(new ProcessStartInfo(SensorProtocol.ExePath, "--uninstall")
            {
                UseShellExecute = true,
                Verb = "runas",
                WorkingDirectory = Environment.SystemDirectory,
            });
            if (p == null) return "WinDock couldn't start the uninstaller.";
            await p.WaitForExitAsync();
            await Task.Delay(3500); // the folder is removed a moment after the uninstaller exits
            Recheck();
            return p.ExitCode == 0 ? "" : $"Removing the sensor service failed (code {p.ExitCode}).";
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            return null;
        }
        catch (Exception ex)
        {
            Log.Write("Sensor service uninstall failed: " + ex.Message);
            return ex.Message;
        }
    }

    // ---------------------------------------------------------------- elevated install (WinDock.exe --install-sensors)

    /// <summary>
    /// Runs in an elevated WinDock before any WPF code: copies the embedded WinDockSensors.exe into
    /// Program Files, registers the SYSTEM task and starts it. The exe comes from this process's own
    /// image, so there's no file on disk that could be swapped between the UAC prompt and the copy.
    /// </summary>
    public static int InstallElevated()
    {
        try
        {
            return Install();
        }
        catch (Exception ex)
        {
            Log.Write("Sensor service install failed: " + ex);
            return 6;
        }
    }

    private static int Install()
    {
        if (!Elevation.IsElevated) return 2;
        Elevation.RestrictDllSearch();
        // The old admin task replaced the Run key for start-at-sign-in; put the Run key back.
        // Cleanup only: it must never stop the install.
        try
        {
            if (Elevation.DeleteLegacyAdminTask()) StartupService.SetRunKey(true);
        }
        catch (Exception ex)
        {
            Log.Write("Couldn't check for the old administrator-mode task: " + ex.Message);
        }

        using var res = Assembly.GetExecutingAssembly().GetManifestResourceStream(ResourceName);
        if (res == null) return 3;

        string dir = SensorProtocol.InstallDirectory, exe = SensorProtocol.ExePath;
        try
        {
            TaskSchedulerCom.Stop(SensorProtocol.TaskName);
            WaitForHostExit(TimeSpan.FromSeconds(10));
            Directory.CreateDirectory(dir);
            string tmp = exe + ".new";
            using (var f = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
                res.CopyTo(f);
            // The old copy may still be exiting after the task was stopped.
            for (int i = 0; ; i++)
            {
                try
                {
                    File.Move(tmp, exe, true);
                    break;
                }
                catch (IOException) when (i < 20)
                {
                    System.Threading.Thread.Sleep(500);
                }
                catch (UnauthorizedAccessException) when (i < 20)
                {
                    System.Threading.Thread.Sleep(500);
                }
            }
        }
        catch (Exception ex)
        {
            Log.Write("Sensor service copy failed: " + ex.Message);
            return 4;
        }

        try
        {
            TaskSchedulerCom.RegisterAsSystem(SensorProtocol.TaskName, TaskXml(exe), TaskSddl);
            TaskSchedulerCom.Run(SensorProtocol.TaskName);
        }
        catch (Exception ex)
        {
            Log.Write("Sensor service task registration failed: " + ex.Message);
            return 5;
        }
        Log.Write("Sensor service installed: " + exe);
        return 0;
    }

    /// <summary>Administrators and SYSTEM manage the task; interactive users may only start it (it's already running from boot).</summary>
    private const string TaskSddl = "D:(A;;FA;;;BA)(A;;FA;;;SY)(A;;GRGX;;;IU)";

    private static string TaskXml(string exe) => $"""
        <?xml version="1.0" encoding="UTF-16"?>
        <Task version="1.3" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
          <RegistrationInfo>
            <Description>WinDock hardware sensor service: reads CPU, GPU and memory temperatures for the WinDock dock.</Description>
          </RegistrationInfo>
          <Triggers>
            <BootTrigger><Enabled>true</Enabled></BootTrigger>
          </Triggers>
          <Principals>
            <Principal id="Author"><UserId>S-1-5-18</UserId><RunLevel>HighestAvailable</RunLevel></Principal>
          </Principals>
          <Settings>
            <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>
            <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>
            <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>
            <AllowHardTerminate>true</AllowHardTerminate>
            <StartWhenAvailable>true</StartWhenAvailable>
            <AllowStartOnDemand>true</AllowStartOnDemand>
            <ExecutionTimeLimit>PT0S</ExecutionTimeLimit>
            <Priority>7</Priority>
            <RestartOnFailure><Interval>PT1M</Interval><Count>3</Count></RestartOnFailure>
          </Settings>
          <Actions Context="Author">
            <Exec><Command>{SecurityElement.Escape(exe)}</Command></Exec>
          </Actions>
        </Task>
        """;

    private static void WaitForHostExit(TimeSpan timeout)
    {
        var until = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < until)
        {
            var running = Process.GetProcessesByName(Path.GetFileNameWithoutExtension(SensorProtocol.ExeName))
                .Where(p => string.Equals(NativeProcess.ImagePath(p.Id), SensorProtocol.ExePath, StringComparison.OrdinalIgnoreCase))
                .ToList();
            if (running.Count == 0) return;
            foreach (var p in running) p.WaitForExit(500);
        }
    }

    // ---------------------------------------------------------------- PawnIO driver

    public static bool IsPawnIoInstalled()
    {
        using var k = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64).OpenSubKey(PawnIoUninstallKey);
        return k != null;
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
}
