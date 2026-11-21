using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Media;
using Microsoft.Win32;
using WinDock.Native;

namespace WinDock.Services;

public static class StartupService
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "WinDock";

    private static bool RunKeyEnabled()
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKey);
        return key?.GetValue(ValueName) is string;
    }

    /// <summary>Starts at sign-in if either the Run key (normal) or the admin logon task (elevated) is registered.</summary>
    public static bool IsEnabled() => RunKeyEnabled() || Elevation.AdminTaskExists();

    /// <summary>
    /// Registers start-at-sign-in the right way for the current mode. Elevated + admin mode uses a
    /// highest-privilege logon task (no UAC prompt at sign-in); otherwise the HKCU Run key. The admin
    /// task can only be created or removed from an elevated process.
    /// </summary>
    public static void Apply(bool enabled, bool runAsAdmin)
    {
        bool elevated = Elevation.IsElevated;
        if (enabled && runAsAdmin && elevated)
        {
            if (Elevation.CreateAdminTask()) SetRunKey(false);
            else SetRunKey(true);
            return;
        }
        if (elevated && (!enabled || !runAsAdmin)) Elevation.DeleteAdminTask();
        SetRunKey(enabled);
    }

    private static void SetRunKey(bool enabled)
    {
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(RunKey);
            var command = $"\"{Environment.ProcessPath}\"";
            if (enabled)
            {
                if (!string.Equals(key.GetValue(ValueName) as string, command, StringComparison.OrdinalIgnoreCase))
                    key.SetValue(ValueName, command);
            }
            else
                key.DeleteValue(ValueName, false);
        }
        catch (Exception ex)
        {
            Log.Write("Startup registration failed: " + ex.Message);
        }
    }
}

public static class SystemTheme
{
    public static bool AppsUseLightTheme()
    {
        using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
        return key?.GetValue("AppsUseLightTheme") is int v && v == 1;
    }

    public static Color GetAccentColor()
    {
        // HKCU\...\Explorer\Accent\AccentColorMenu is the user's chosen accent (ABGR).
        using (var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\Accent"))
        {
            if (key?.GetValue("AccentColorMenu") is int abgr)
            {
                uint u = unchecked((uint)abgr);
                return Color.FromRgb((byte)(u & 0xFF), (byte)((u >> 8) & 0xFF), (byte)((u >> 16) & 0xFF));
            }
        }
        if (NativeMethods.DwmGetColorizationColor(out uint argb, out _) == 0)
            return Color.FromRgb((byte)((argb >> 16) & 0xFF), (byte)((argb >> 8) & 0xFF), (byte)(argb & 0xFF));
        return Color.FromRgb(0x00, 0x78, 0xD4);
    }

    /// <summary>Windows 11 22H2+ supports DWMWA_SYSTEMBACKDROP_TYPE.</summary>
    public static bool SupportsSystemBackdrop => Environment.OSVersion.Version.Build >= 22621;

    public static bool IsWindows11 => Environment.OSVersion.Version.Build >= 22000;
}

public static class SystemMetrics
{
    private static long _prevIdle, _prevTotal;

    /// <summary>CPU usage 0..1 since the previous call.</summary>
    public static double CpuUsage()
    {
        if (!NativeMethods.GetSystemTimes(out long idle, out long kernel, out long user)) return 0;
        long total = kernel + user; // kernel time includes idle
        long dIdle = idle - _prevIdle, dTotal = total - _prevTotal;
        _prevIdle = idle;
        _prevTotal = total;
        if (dTotal <= 0) return 0;
        return Math.Clamp(1.0 - (double)dIdle / dTotal, 0, 1);
    }

    /// <summary>Memory load 0..1 plus used/total bytes.</summary>
    public static (double load, ulong used, ulong total) Memory()
    {
        var m = new NativeMethods.MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<NativeMethods.MEMORYSTATUSEX>() };
        if (!NativeMethods.GlobalMemoryStatusEx(ref m)) return (0, 0, 0);
        return (m.dwMemoryLoad / 100.0, m.ullTotalPhys - m.ullAvailPhys, m.ullTotalPhys);
    }

    /// <summary>Battery 0..1, or null when there's no battery.</summary>
    public static (double level, bool charging)? Battery()
    {
        var s = System.Windows.Forms.SystemInformation.PowerStatus;
        if (s.BatteryChargeStatus.HasFlag(System.Windows.Forms.BatteryChargeStatus.NoSystemBattery)) return null;
        return (s.BatteryLifePercent, s.PowerLineStatus == System.Windows.Forms.PowerLineStatus.Online);
    }
}

public static class RecycleBin
{
    public static (long items, long bytes) Query()
    {
        var info = new NativeMethods.SHQUERYRBINFO { cbSize = Marshal.SizeOf<NativeMethods.SHQUERYRBINFO>() };
        return NativeMethods.SHQueryRecycleBin(null, ref info) == 0 ? (info.i64NumItems, info.i64Size) : (0, 0);
    }

    public static void Empty(IntPtr owner)
    {
        // Flags 0: confirmation dialog + progress + sound, same as Explorer.
        NativeMethods.SHEmptyRecycleBin(owner, null, 0);
    }

    public static void Open() => AppLauncher.Open("shell:RecycleBinFolder");

    public const string ShellPath = "::{645FF040-5081-101B-9F08-00AA002F954E}";
}

public static class PowerActions
{
    public static void Lock() => NativeMethods.LockWorkStation();

    public static void Sleep() => NativeMethods.SetSuspendState(false, false, false);

    public static void SignOut() => NativeMethods.ExitWindowsEx(0, 0);

    public static void Restart() => Run("shutdown.exe", "/r /t 0");

    public static void Shutdown() => Run("shutdown.exe", "/s /t 0");

    public static void ShowDesktop()
    {
        // Shell.Application.ToggleDesktop is what the taskbar's "Show desktop" corner uses.
        try
        {
            var t = Type.GetTypeFromProgID("Shell.Application");
            if (t == null) return;
            object? shell = Activator.CreateInstance(t);
            if (shell == null) return;
            t.InvokeMember("ToggleDesktop", System.Reflection.BindingFlags.InvokeMethod, null, shell, null);
            Marshal.FinalReleaseComObject(shell);
        }
        catch (Exception ex)
        {
            Log.Write("ToggleDesktop failed: " + ex.Message);
        }
    }

    private static void Run(string exe, string args)
    {
        try
        {
            Process.Start(new ProcessStartInfo(exe, args) { CreateNoWindow = true, UseShellExecute = false })?.Dispose();
        }
        catch (Exception ex)
        {
            Log.Write($"{exe} failed: {ex.Message}");
        }
    }
}
