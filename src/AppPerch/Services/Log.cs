using System;
using System.IO;

namespace AppPerch.Services;

internal static class Log
{
    private static readonly object Gate = new();

    public static string PathName =>
        System.IO.Path.Combine(Models.DockSettings.DataDirectory, "appperch.log");

    public static void Write(string message)
    {
        try
        {
            lock (Gate)
            {
                Directory.CreateDirectory(Models.DockSettings.DataDirectory);
                var fi = new FileInfo(PathName);
                if (fi.Exists && fi.Length > 1_000_000) fi.Delete();
                File.AppendAllText(PathName, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {message}{Environment.NewLine}");
            }
        }
        catch
        {
            // Logging must never take the dock down.
        }
    }
}
