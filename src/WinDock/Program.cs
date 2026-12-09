using System;
using System.Linq;
using System.Threading;
using System.Windows;
using WinDock.Services;

namespace WinDock;

public static class Program
{
    private const string MutexName = @"Local\WinDock.SingleInstance";
    private const string ActivateEventName = @"Local\WinDock.Activate";

    [STAThread]
    public static int Main(string[] args)
    {
        // Elevated helper mode (one UAC prompt from Settings or the installer): install the sensor service.
        if (args.Contains(SensorService.InstallArg, StringComparer.OrdinalIgnoreCase))
            return SensorService.InstallElevated();

        // The dock never runs elevated: clean up the old admin mode and restart with normal rights.
        if (Elevation.CanDropElevation)
            return Elevation.LeaveElevation(() => Mutex.TryOpenExisting(MutexName, out var m) && Dispose(m));

        Mutex mutex;
        bool first;
        try
        {
            mutex = new Mutex(true, MutexName, out first);
        }
        catch (UnauthorizedAccessException)
        {
            // Held by an elevated WinDock from before 0.7 that's still running.
            SignalRunningInstance();
            return 0;
        }

        using (mutex)
        {
            if (!first)
            {
                SignalRunningInstance();
                return 0;
            }

            using var activate = new EventWaitHandle(false, EventResetMode.AutoReset, ActivateEventName);

            var app = new App();
            app.DispatcherUnhandledException += (_, e) =>
            {
                Log.Write("Unhandled UI exception: " + e.Exception);
                e.Handled = true;
            };
            AppDomain.CurrentDomain.UnhandledException += (_, e) => Log.Write("Unhandled exception: " + e.ExceptionObject);

            var listener = new Thread(() =>
            {
                while (activate.WaitOne())
                    app.Dispatcher.BeginInvoke(() => app.ShowSettings());
            })
            { IsBackground = true, Name = "WinDock activation listener" };
            listener.Start();

            int code = app.Run();
            try { mutex.ReleaseMutex(); } catch (ApplicationException) { }
            return code;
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
}
