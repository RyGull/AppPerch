using System;
using System.Linq;
using System.Runtime.InteropServices;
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
        // A relaunch (elevated / un-elevated switch, or the admin logon task) waits for the old instance to exit.
        bool relaunch = args.Contains(Elevation.RelaunchArg, StringComparer.OrdinalIgnoreCase);

        Mutex mutex;
        bool first;
        try
        {
            mutex = new Mutex(true, MutexName, out first);
        }
        catch (UnauthorizedAccessException)
        {
            // Created by an elevated instance, which only lets normal-rights processes wait on it and signal it.
            if (!relaunch)
            {
                SignalRunningInstance();
                return 0;
            }
            // Leaving admin mode: wait for the elevated instance to exit, then own its mutex.
            if (!Mutex.TryOpenExisting(MutexName, out var existing))
            {
                SignalRunningInstance();
                return 0;
            }
            mutex = existing;
            try { first = mutex.WaitOne(TimeSpan.FromSeconds(15)); }
            catch (AbandonedMutexException) { first = true; }
        }

        using (mutex)
        {
            if (!first && relaunch)
            {
                try { first = mutex.WaitOne(TimeSpan.FromSeconds(15)); }
                catch (AbandonedMutexException) { first = true; }
            }
            if (!first)
            {
                SignalRunningInstance();
                return 0;
            }

            using var activate = new EventWaitHandle(false, EventResetMode.AutoReset, ActivateEventName);
            if (Elevation.IsElevated)
            {
                // Let normal-rights launches (e.g. the Run key at sign-in) see this instance and open its settings.
                Elevation.AllowMediumIntegrityAccess(mutex.SafeWaitHandle);
                Elevation.AllowMediumIntegrityAccess(activate.SafeWaitHandle);
            }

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
