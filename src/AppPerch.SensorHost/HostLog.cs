using System;
using System.IO;
using System.Text;
using AppPerch.Sensors;

namespace AppPerch.SensorHost;

/// <summary>
/// The service's own log, next to the exe in %ProgramFiles%\AppPerch (only administrators can write
/// there, users can read it). Events only, never one line per sample. Kept to about 512 KB.
/// </summary>
internal static class HostLog
{
    private const long MaxBytes = 512 * 1024;
    private static readonly object Gate = new();

    public static void Write(string message)
    {
        lock (Gate)
        {
            try
            {
                string path = SensorProtocol.LogPath;
                var info = new FileInfo(path);
                if (info.Exists && info.Length > MaxBytes)
                    File.Move(path, Path.ChangeExtension(path, ".old.log"), true);
                using var f = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete);
                byte[] line = Encoding.UTF8.GetBytes($"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}  {message}\r\n");
                f.Write(line, 0, line.Length);
            }
            catch (Exception)
            {
                // logging must never stop the service
            }
        }
    }
}
