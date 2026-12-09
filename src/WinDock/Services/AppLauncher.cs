using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows;
using WinDock.Models;

namespace WinDock.Services;

public static class AppLauncher
{
    public static bool Launch(DockItem item, bool forceAdmin = false, string? extraArgs = null)
    {
        if (string.IsNullOrWhiteSpace(item.Target)) return false;
        var target = IconService.CleanPath(item.Target);
        var args = Environment.ExpandEnvironmentVariables(item.Arguments ?? string.Empty);
        if (!string.IsNullOrEmpty(extraArgs)) args = (args + " " + extraArgs).Trim();

        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = target,
                Arguments = args,
                UseShellExecute = true,
            };

            if (!string.IsNullOrWhiteSpace(item.WorkingDirectory))
                psi.WorkingDirectory = Environment.ExpandEnvironmentVariables(item.WorkingDirectory);
            else if (File.Exists(target))
                psi.WorkingDirectory = Path.GetDirectoryName(target) ?? string.Empty;

            if (forceAdmin || item.RunAsAdmin) psi.Verb = "runas";

            // shell:AppsFolder\<AUMID> (Store apps) and virtual folders ("::{CLSID}", e.g. This PC) go through Explorer.
            if (target.StartsWith("shell:", StringComparison.OrdinalIgnoreCase) || target.StartsWith("::", StringComparison.Ordinal))
            {
                psi.FileName = "explorer.exe";
                psi.Arguments = target;
                psi.Verb = string.Empty;
            }

            // From an elevated dock, start apps with the user's normal rights unless admin was asked for.
            // If that isn't possible (Explorer not running), don't start it at all: never with admin rights by accident.
            if (Elevation.IsElevated && psi.Verb != "runas")
            {
                if (Elevation.ShellExecuteUnelevated(psi.FileName, psi.Arguments, psi.WorkingDirectory)) return true;
                ShowUnelevatedFailure(item.DisplayName);
                return false;
            }

            Process.Start(psi)?.Dispose();
            return true;
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            // UAC prompt cancelled.
            return false;
        }
        catch (Exception ex)
        {
            Log.Write($"Launch failed '{target}': {ex.Message}");
            MessageBox.Show($"Couldn't start \"{item.DisplayName}\".\n\n{ex.Message}", "WinDock",
                MessageBoxButton.OK, MessageBoxImage.Warning);
            return false;
        }
    }

    /// <summary>
    /// Opens files with the app (drag-and-drop onto an icon). Only paths that exist are passed on, and a
    /// path can't contain a quote, so a forged drop can't add arguments of its own.
    /// </summary>
    public static void OpenWith(DockItem item, string[] files)
    {
        var real = files.Where(f => f.IndexOf('"') < 0 && (File.Exists(f) || Directory.Exists(f))).ToArray();
        if (real.Length == 0) return;
        var quoted = string.Join(" ", real.Select(f => "\"" + f + "\""));
        Launch(item, extraArgs: quoted);
    }

    private static void ShowUnelevatedFailure(string what)
    {
        Log.Write($"Not started: '{what}' (couldn't start it with normal rights, and WinDock won't start it as administrator).");
        MessageBox.Show($"Couldn't start \"{what}\" with normal rights (Windows Explorer isn't available).\n\n" +
                        "WinDock is running as administrator and won't start it with administrator rights instead. Try again once the desktop is back.",
            "WinDock", MessageBoxButton.OK, MessageBoxImage.Warning);
    }

    public static void Open(string path)
    {
        try
        {
            if (Elevation.IsElevated)
            {
                if (!Elevation.ShellExecuteUnelevated(path, null, null)) ShowUnelevatedFailure(path);
                return;
            }
            Process.Start(new ProcessStartInfo { FileName = path, UseShellExecute = true })?.Dispose();
        }
        catch (Exception ex)
        {
            Log.Write($"Open failed '{path}': {ex.Message}");
        }
    }

    public static void OpenLocation(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return;
        var p = Environment.ExpandEnvironmentVariables(path);
        try
        {
            string args = File.Exists(p) ? $"/select,\"{p}\"" : Directory.Exists(p) ? $"\"{p}\"" : "";
            if (args.Length == 0) return;
            if (Elevation.IsElevated)
            {
                if (!Elevation.ShellExecuteUnelevated("explorer.exe", args, null)) ShowUnelevatedFailure(p);
                return;
            }
            Process.Start("explorer.exe", args)?.Dispose();
        }
        catch (Exception ex)
        {
            Log.Write("OpenLocation failed: " + ex.Message);
        }
    }
}
