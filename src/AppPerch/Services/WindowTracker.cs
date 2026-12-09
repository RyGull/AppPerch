using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Windows.Threading;
using AppPerch.Native;

namespace AppPerch.Services;

public sealed class AppWindow
{
    public IntPtr Handle { get; init; }
    public uint ProcessId { get; init; }
    public string ExePath { get; init; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public bool IsMinimized { get; set; }
}

/// <summary>
/// Tracks top-level "taskbar" windows using the same rules Alt+Tab uses:
/// visible, not cloaked, not a tool window, unowned (or WS_EX_APPWINDOW), has a title.
/// Polling keeps it robust against shell quirks; one pass is well under a millisecond.
/// </summary>
public sealed class WindowTracker : IDisposable
{
    private readonly DispatcherTimer _timer;
    private readonly Dictionary<uint, string> _pidPathCache = new();
    private readonly uint _ownPid = (uint)Environment.ProcessId;
    private string _lastSignature = string.Empty;

    public IReadOnlyList<AppWindow> Windows { get; private set; } = Array.Empty<AppWindow>();
    public IntPtr ForegroundWindow { get; private set; }

    /// <summary>Raised on the UI thread when the window set, titles or foreground window change.</summary>
    public event EventHandler? Changed;

    public WindowTracker(int intervalMs = 700)
    {
        _timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(intervalMs) };
        _timer.Tick += (_, _) => Refresh();
    }

    public void Start()
    {
        Refresh();
        _timer.Start();
    }

    public void Refresh()
    {
        var list = new List<AppWindow>();
        IntPtr shell = NativeMethods.GetShellWindow();

        NativeMethods.EnumWindows((hwnd, _) =>
        {
            if (hwnd == shell || !IsTaskbarWindow(hwnd)) return true;

            NativeMethods.GetWindowThreadProcessId(hwnd, out uint pid);
            if (pid == _ownPid) return true;

            uint realPid = pid;
            string? path = GetPath(pid);
            if (path != null && path.EndsWith("ApplicationFrameHost.exe", StringComparison.OrdinalIgnoreCase))
            {
                // UWP: the frame belongs to ApplicationFrameHost; the app is the CoreWindow child.
                realPid = FindUwpChildPid(hwnd, pid);
                if (realPid == pid) return true; // suspended / not yet hosted
                path = GetPath(realPid);
            }
            if (string.IsNullOrEmpty(path)) return true;

            list.Add(new AppWindow
            {
                Handle = hwnd,
                ProcessId = realPid,
                ExePath = path,
                Title = NativeMethods.GetWindowTitle(hwnd),
                IsMinimized = NativeMethods.IsIconic(hwnd),
            });
            return true;
        }, IntPtr.Zero);

        var fg = NativeMethods.GetForegroundWindow();
        var sig = string.Join("|", list.Select(w => $"{w.Handle}:{w.Title}:{w.IsMinimized}")) + "#" + fg;

        // Drop dead pids from the cache occasionally.
        if (_pidPathCache.Count > 512) _pidPathCache.Clear();

        Windows = list;
        ForegroundWindow = fg;
        if (sig != _lastSignature)
        {
            _lastSignature = sig;
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    public IEnumerable<AppWindow> WindowsFor(string? exePath)
    {
        if (string.IsNullOrEmpty(exePath)) return Enumerable.Empty<AppWindow>();
        return Windows.Where(w => string.Equals(w.ExePath, exePath, StringComparison.OrdinalIgnoreCase));
    }

    private readonly Dictionary<uint, string?> _pidAumidCache = new();

    /// <summary>AppUserModelID of a window's process (Store apps), cached per pid.</summary>
    public string? AumidFor(AppWindow w)
    {
        if (_pidAumidCache.TryGetValue(w.ProcessId, out var id)) return id;
        if (_pidAumidCache.Count > 512) _pidAumidCache.Clear();
        id = NativeMethods.GetProcessAumid(w.ProcessId);
        _pidAumidCache[w.ProcessId] = id;
        return id;
    }

    private string? GetPath(uint pid)
    {
        if (_pidPathCache.TryGetValue(pid, out var p)) return p;
        p = NativeMethods.GetProcessPath(pid);
        if (p != null) _pidPathCache[pid] = p;
        return p;
    }

    private static uint FindUwpChildPid(IntPtr frame, uint framePid)
    {
        uint found = framePid;
        NativeMethods.EnumChildWindows(frame, (child, _) =>
        {
            NativeMethods.GetWindowThreadProcessId(child, out uint cpid);
            if (cpid != framePid)
            {
                found = cpid;
                return false;
            }
            return true;
        }, IntPtr.Zero);
        return found;
    }

    public static bool IsTaskbarWindow(IntPtr hwnd)
    {
        if (!NativeMethods.IsWindowVisible(hwnd)) return false;
        long ex = NativeMethods.GetWindowLong(hwnd, NativeMethods.GWL_EXSTYLE);
        bool appWindow = (ex & NativeMethods.WS_EX_APPWINDOW) != 0;
        if ((ex & NativeMethods.WS_EX_TOOLWINDOW) != 0 && !appWindow) return false;
        if ((ex & NativeMethods.WS_EX_NOACTIVATE) != 0 && !appWindow) return false;
        if (NativeMethods.GetWindow(hwnd, NativeMethods.GW_OWNER) != IntPtr.Zero && !appWindow) return false;
        if (NativeMethods.IsCloaked(hwnd)) return false;
        if (NativeMethods.GetWindowTextLength(hwnd) == 0) return false;
        var cls = NativeMethods.GetWindowClass(hwnd);
        if (cls is "Windows.UI.Core.CoreWindow" or "Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd")
            return false;
        return true;
    }

    // ---------- window actions ----------
    public static void Activate(AppWindow w) => NativeMethods.ForceForeground(w.Handle);

    public static void Minimize(AppWindow w) => NativeMethods.ShowWindowAsync(w.Handle, NativeMethods.SW_MINIMIZE);

    public static void Close(AppWindow w) => NativeMethods.PostMessage(w.Handle, NativeMethods.WM_CLOSE, IntPtr.Zero, IntPtr.Zero);

    public static void Kill(AppWindow w)
    {
        try
        {
            using var p = Process.GetProcessById((int)w.ProcessId);
            p.Kill();
        }
        catch (Exception ex)
        {
            Log.Write("Kill failed: " + ex.Message);
        }
    }

    public void Dispose() => _timer.Stop();
}
