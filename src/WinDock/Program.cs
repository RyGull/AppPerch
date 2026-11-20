using System;
using System.Threading;
using System.Windows;
using System.Windows.Threading;
using WinDock.Services;

namespace WinDock;

public static class Program
{
    private const string MutexName = @"Local\WinDock.SingleInstance";
    private const string ActivateEventName = @"Local\WinDock.Activate";

    [STAThread]
    public static int Main(string[] args)
    {
        using var mutex = new Mutex(true, MutexName, out bool first);
        if (!first)
        {
            // Second launch: ask the running dock to open its settings, then exit.
            try
            {
                using var ev = EventWaitHandle.OpenExisting(ActivateEventName);
                ev.Set();
            }
            catch
            {
                // Running instance is still starting up.
            }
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

        return app.Run();
    }
}
