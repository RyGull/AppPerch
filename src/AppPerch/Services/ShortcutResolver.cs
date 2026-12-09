using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using AppPerch.Native;

namespace AppPerch.Services;

public sealed record ShortcutInfo(string Target, string Arguments, string WorkingDirectory, string IconPath, int IconIndex);

public static class ShortcutResolver
{
    public static ShortcutInfo? Read(string lnkPath)
    {
        if (!OperatingSystem.IsWindows()) return null;
        object? obj = null;
        try
        {
            obj = new NativeMethods.ShellLinkCoClass();
            ((NativeMethods.IPersistFile)obj).Load(lnkPath, 0);
            var link = (NativeMethods.IShellLinkW)obj;

            var target = new StringBuilder(1024);
            link.GetPath(target, target.Capacity, IntPtr.Zero, 0);
            var args = new StringBuilder(2048);
            link.GetArguments(args, args.Capacity);
            var wd = new StringBuilder(1024);
            link.GetWorkingDirectory(wd, wd.Capacity);
            var icon = new StringBuilder(1024);
            link.GetIconLocation(icon, icon.Capacity, out int iconIndex);

            return new ShortcutInfo(target.ToString(), args.ToString(), wd.ToString(),
                Environment.ExpandEnvironmentVariables(icon.ToString()), iconIndex);
        }
        catch (Exception ex)
        {
            Log.Write($"Shortcut read failed '{lnkPath}': {ex.Message}");
            return null;
        }
        finally
        {
            if (obj != null) Marshal.FinalReleaseComObject(obj);
        }
    }

    /// <summary>
    /// The executable a dock item should be matched against when looking for running windows.
    /// Returns null for things that aren't a local executable (URIs, folders, store apps).
    /// </summary>
    public static string? ResolveMatchPath(string? target)
    {
        if (string.IsNullOrWhiteSpace(target)) return null;
        try
        {
            var expanded = Environment.ExpandEnvironmentVariables(target);
            if (expanded.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase))
            {
                var info = Read(expanded);
                if (info != null && info.Target.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                    return Path.GetFullPath(info.Target);
                return null;
            }
            if (expanded.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                return Path.GetFullPath(expanded);
        }
        catch
        {
            // Malformed path: no match path.
        }
        return null;
    }
}
