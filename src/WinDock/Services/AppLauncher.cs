using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using WinDock.Models;

namespace WinDock.Services;

public static class AppLauncher
{
    public static bool Launch(DockItem item, bool forceAdmin = false, string? extraArgs = null)
    {
        if (string.IsNullOrWhiteSpace(item.Target)) return false;
        var target = Environment.ExpandEnvironmentVariables(item.Target);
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

    /// <summary>Opens files with the app (drag-and-drop onto an icon).</summary>
    public static void OpenWith(DockItem item, string[] files)
    {
        var quoted = string.Join(" ", Array.ConvertAll(files, f => "\"" + f + "\""));
        Launch(item, extraArgs: quoted);
    }

    public static void Open(string path)
    {
        try
        {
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
            if (File.Exists(p))
                Process.Start("explorer.exe", $"/select,\"{p}\"")?.Dispose();
            else if (Directory.Exists(p))
                Process.Start("explorer.exe", $"\"{p}\"")?.Dispose();
        }
        catch (Exception ex)
        {
            Log.Write("OpenLocation failed: " + ex.Message);
        }
    }
}
