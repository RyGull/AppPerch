using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows;
using AppPerch.Native;
using AppPerch.Services;

namespace AppPerch;

public static class Program
{
    private const string MutexName = @"Local\AppPerch.SingleInstance";
    private const string ActivateEventName = @"Local\AppPerch.Activate";

    /// <summary>A copy younger than this may still be starting up, so it is never treated as stuck.</summary>
    private static readonly TimeSpan StartupGrace = TimeSpan.FromSeconds(60);

    /// <summary>True when this launch follows an update (the installer or a portable swap passed --updated).</summary>
    public static bool LaunchedAfterUpdate { get; private set; }

    /// <summary>CI check (--smoke-test): start normally, open Settings on every tab, then exit with 0 if nothing failed.</summary>
    public const string SmokeTestArg = "--smoke-test";
    public static bool SmokeTest { get; private set; }

    /// <summary>Unhandled exceptions so far. They're logged and swallowed so the dock keeps running; the smoke test fails on any.</summary>
    public static int UnhandledErrors;

    [STAThread]
    public static int Main(string[] args)
    {
        // Elevated helper mode (one UAC prompt from Settings or the installer): install the sensor service.
        if (args.Contains(SensorService.InstallArg, StringComparer.OrdinalIgnoreCase))
            return SensorService.InstallElevated();

        SmokeTest = args.Contains(SmokeTestArg, StringComparer.OrdinalIgnoreCase);

        // The dock never runs elevated: restart with normal rights. Not in the smoke test, which must
        // check this process (CI runners have no split token anyway, so nothing changes there).
        if (Elevation.CanDropElevation && !SmokeTest)
            return Elevation.LeaveElevation(() => Mutex.TryOpenExisting(MutexName, out var m) && Dispose(m));

        LaunchedAfterUpdate = args.Contains(UpdateService.UpdatedArg, StringComparer.OrdinalIgnoreCase);
        WaitForReplacedInstance(args);

        Mutex mutex;
        bool first;
        try
        {
            mutex = new Mutex(true, MutexName, out first);
        }
        catch (UnauthorizedAccessException)
        {
            // Held by an elevated instance (it restarts itself with normal rights).
            SignalRunningInstance();
            return 0;
        }

        if (!first)
        {
            mutex.Dispose();
            if (!EndStuckInstances())
            {
                SignalRunningInstance();
                return 0;
            }
            try
            {
                mutex = new Mutex(true, MutexName, out first);
            }
            catch (UnauthorizedAccessException)
            {
                SignalRunningInstance();
                return 0;
            }
            if (!first)
            {
                mutex.Dispose();
                SignalRunningInstance();
                return 0;
            }
        }

        using (mutex)
        {
            using var activate = new EventWaitHandle(false, EventResetMode.AutoReset, ActivateEventName);

            var app = new App();
            app.DispatcherUnhandledException += (_, e) =>
            {
                Log.Write("Unhandled UI exception: " + e.Exception);
                Interlocked.Increment(ref UnhandledErrors);
                e.Handled = true;
            };
            AppDomain.CurrentDomain.UnhandledException += (_, e) =>
            {
                Log.Write("Unhandled exception: " + e.ExceptionObject);
                Interlocked.Increment(ref UnhandledErrors);
            };

            var listener = new Thread(() =>
            {
                while (activate.WaitOne())
                    app.Dispatcher.BeginInvoke(() => app.ShowSettings());
            })
            { IsBackground = true, Name = "AppPerch activation listener" };
            listener.Start();

            int code = app.Run();
            Log.Write("AppPerch exited");
            try { mutex.ReleaseMutex(); } catch (ApplicationException) { }
            return code;
        }
    }

    /// <summary>
    /// A portable update starts the new exe while the old one is still exiting, and passes its process id.
    /// Wait for it (up to 20 s, past the old copy's 10 s exit watchdog) so the single-instance lock is free.
    /// </summary>
    private static void WaitForReplacedInstance(string[] args)
    {
        int i = Array.FindIndex(args, a => a.Equals(UpdateService.WaitPidArg, StringComparison.OrdinalIgnoreCase));
        if (i < 0 || i + 1 >= args.Length || !int.TryParse(args[i + 1], out int pid) || pid == Environment.ProcessId) return;
        try
        {
            using var p = Process.GetProcessById(pid);
            if (!string.Equals(p.ProcessName, Path.GetFileNameWithoutExtension(Environment.ProcessPath), StringComparison.OrdinalIgnoreCase)) return;
            if (!p.WaitForExit(20000)) Log.Write($"Previous AppPerch (PID {pid}) still running after an update.");
        }
        catch (ArgumentException)
        {
            // Already gone.
        }
        catch (Exception ex)
        {
            Log.Write($"Couldn't wait for the previous AppPerch (PID {pid}): {ex.Message}");
        }
    }

    private static bool Dispose(IDisposable d)
    {
        d.Dispose();
        return true;
    }

    private static void SignalRunningInstance()
    {
        try
        {
            using var ev = EventWaitHandle.OpenExisting(ActivateEventName);
            ev.Set();
        }
        catch
        {
            // Running instance is still starting up, or isn't reachable from this integrity level.
        }
    }

    /// <summary>
    /// Ends other copies of this exe in this session that hold the single-instance lock but have no working
    /// UI: no WPF window left, or a UI thread that doesn't answer. Seen after Exit, when WPF's shutdown
    /// stalled after AppPerch's own cleanup had finished, so every relaunch handed off to a copy that could
    /// no longer show anything. A working copy always has its dock windows, even when the docks are hidden.
    /// Copies younger than <see cref="StartupGrace"/> are left alone. Returns true if one was ended.
    /// </summary>
    private static bool EndStuckInstances()
    {
        string? myPath = Environment.ProcessPath;
        if (myPath == null) return false;
        int myId = Environment.ProcessId;
        int mySession;
        using (var me = Process.GetCurrentProcess()) mySession = me.SessionId;
        bool ended = false;

        foreach (var p in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(myPath)))
        {
            using (p)
            {
                try
                {
                    if (p.Id == myId || p.SessionId != mySession) continue;
                    if (!string.Equals(p.MainModule?.FileName, myPath, StringComparison.OrdinalIgnoreCase)) continue;
                    if (DateTime.Now - p.StartTime < StartupGrace) continue;
                    if (HasWorkingUi(p.Id)) continue;

                    Log.Write($"AppPerch PID {p.Id} (started {p.StartTime:yyyy-MM-dd HH:mm:ss}) holds the single-instance lock with no working UI; ending it.");
                    p.Kill();
                    if (p.WaitForExit(5000)) ended = true;
                    else Log.Write($"AppPerch PID {p.Id} didn't exit after being ended.");
                }
                catch (Exception ex)
                {
                    Log.Write($"Couldn't check or end AppPerch PID {p.Id}: {ex.Message}");
                }
            }
        }
        return ended;
    }

    /// <summary>True if the process has a top-level WPF window whose thread answers within a few seconds.</summary>
    private static bool HasWorkingUi(int pid)
    {
        var windows = new List<IntPtr>();
        NativeMethods.EnumWindows((hwnd, _) =>
        {
            NativeMethods.GetWindowThreadProcessId(hwnd, out uint owner);
            if (owner == (uint)pid && NativeMethods.GetWindowClass(hwnd).StartsWith("HwndWrapper[", StringComparison.Ordinal))
                windows.Add(hwnd);
            return true;
        }, IntPtr.Zero);
        if (windows.Count == 0) return false;

        const uint WM_NULL = 0x0000, SMTO_ABORTIFHUNG = 0x0002;
        return NativeMethods.SendMessageTimeout(windows[0], WM_NULL, IntPtr.Zero, IntPtr.Zero, SMTO_ABORTIFHUNG, 5000, out _) != IntPtr.Zero;
    }
}
