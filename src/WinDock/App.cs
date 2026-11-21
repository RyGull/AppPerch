using System;
using System.Diagnostics;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Windows;
using Microsoft.Win32;
using WinDock.Models;
using WinDock.Services;
using WinDock.UI;
using Forms = System.Windows.Forms;

namespace WinDock;

public sealed class App : Application
{
    private readonly List<DockWindow> _docks = new();
    private readonly Dictionary<DockWindow, SettingsWindow> _settingsWindows = new();
    private Forms.NotifyIcon? _tray;

    /// <summary>The main dock's settings, which also hold the app-wide options (start at sign-in, admin mode).</summary>
    public DockSettings Settings { get; private set; } = new();

    public IReadOnlyList<DockWindow> Docks => _docks;

    public static App Instance => (App)Current;

    public static string VersionString =>
        Assembly.GetExecutingAssembly().GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0]
        ?? Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "0.0.0";

    public App()
    {
        ShutdownMode = ShutdownMode.OnExplicitShutdown;
    }

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        Log.Write($"WinDock {VersionString} starting");

        Settings = DockSettings.Load();

        // "Run as administrator": hand over to an elevated instance (the logon task avoids a UAC prompt).
        if (Settings.RunAsAdmin && !Elevation.IsElevated)
        {
            if ((Elevation.AdminTaskExists() && Elevation.RunAdminTask()) || Elevation.RelaunchElevated())
            {
                Shutdown();
                return;
            }
            Log.Write("Elevation declined; running with normal rights.");
        }

        // Start-at-sign-in is the Run key (normal) or the admin logon task (elevated). Those are the source
        // of truth because the installer writes the Run key; keep the setting in sync with them.
        Settings.StartWithWindows = StartupService.IsEnabled();
        StartupService.Apply(Settings.StartWithWindows, Settings.RunAsAdmin);

        OpenDock(Settings);
        foreach (var extra in DockSettings.LoadExtraDocks()) OpenDock(extra);

        CreateTray();

        SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;
        SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;
        SystemEvents.PowerModeChanged += OnPowerModeChanged;
        SystemEvents.SessionSwitch += OnSessionSwitch;
    }

    // Transparent (layered) WPF windows can come back blank after sleep or a lock/RDP session switch.
    private void OnPowerModeChanged(object? sender, PowerModeChangedEventArgs e)
    {
        if (e.Mode == PowerModes.Resume) Dispatcher.BeginInvoke(() => _docks.ForEach(d => d.Refresh()));
    }

    private void OnSessionSwitch(object? sender, SessionSwitchEventArgs e)
    {
        if (e.Reason is SessionSwitchReason.SessionUnlock or SessionSwitchReason.ConsoleConnect or SessionSwitchReason.RemoteConnect)
            Dispatcher.BeginInvoke(() => _docks.ForEach(d => d.Refresh()));
    }

    private DockWindow OpenDock(DockSettings s)
    {
        var dock = new DockWindow(s);
        _docks.Add(dock);
        dock.Show();
        return dock;
    }

    protected override void OnExit(ExitEventArgs e)
    {
        SystemEvents.UserPreferenceChanged -= OnUserPreferenceChanged;
        SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;
        SystemEvents.PowerModeChanged -= OnPowerModeChanged;
        SystemEvents.SessionSwitch -= OnSessionSwitch;
        foreach (var d in _docks)
        {
            d.Cleanup();
            try { d.Settings.Save(); } catch (Exception ex) { Log.Write("Save on exit failed: " + ex.Message); }
        }
        SharedMonitors.DisposeAll();
        if (_tray != null)
        {
            _tray.Visible = false;
            _tray.Dispose();
        }
        base.OnExit(e);
    }

    private void OnUserPreferenceChanged(object? sender, UserPreferenceChangedEventArgs e)
    {
        if (e.Category is UserPreferenceCategory.General or UserPreferenceCategory.Color or UserPreferenceCategory.VisualStyle)
            Dispatcher.BeginInvoke(() => _docks.ForEach(d => d.ApplySettings()));
    }

    private void OnDisplaySettingsChanged(object? sender, EventArgs e) =>
        Dispatcher.BeginInvoke(() => _docks.ForEach(d => d.ApplySettings()));

    // ---------------------------------------------------------------- docks

    /// <summary>Adds a dock on the given edge (default: the first edge no dock uses yet).</summary>
    public DockWindow AddDock(DockEdge? edge = null, int monitorIndex = -1)
    {
        var used = _docks.Where(d => d.Settings.MonitorIndex == monitorIndex).Select(d => d.Settings.Edge).ToHashSet();
        var chosen = edge ?? new[] { DockEdge.Top, DockEdge.Bottom, DockEdge.Left, DockEdge.Right }.FirstOrDefault(x => !used.Contains(x), DockEdge.Top);
        var s = DockSettings.CreateExtraDock(chosen, monitorIndex);
        s.Save();
        var dock = OpenDock(s);
        ShowSettings(dock);
        return dock;
    }

    /// <summary>Removes an extra dock and deletes its settings file. The main dock can't be removed.</summary>
    public void RemoveDock(DockWindow dock)
    {
        if (dock.Settings.IsPrimary)
        {
            MessageBox.Show("The main dock can't be removed. You can remove extra docks, or hide this one with the show/hide hotkey.", "WinDock");
            return;
        }
        if (MessageBox.Show($"Remove the {dock.Settings.DisplayName} and its items?", "WinDock",
                MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        if (_settingsWindows.TryGetValue(dock, out var w)) w.Close();
        _docks.Remove(dock);
        dock.Cleanup();
        dock.Close();
        dock.Settings.DeleteFile();
    }

    // ---------------------------------------------------------------- tray

    private void CreateTray()
    {
        _tray = new Forms.NotifyIcon
        {
            Text = "WinDock",
            Visible = true,
        };
        try
        {
            _tray.Icon = System.Drawing.Icon.ExtractAssociatedIcon(Environment.ProcessPath!);
        }
        catch
        {
            _tray.Icon = System.Drawing.SystemIcons.Application;
        }

        var menu = new Forms.ContextMenuStrip();
        menu.Opening += (_, _) => BuildTrayMenu(menu);
        BuildTrayMenu(menu);
        _tray.ContextMenuStrip = menu;
        _tray.MouseClick += (_, e) =>
        {
            if (e.Button == Forms.MouseButtons.Left) ShowSettings();
        };
    }

    private void BuildTrayMenu(Forms.ContextMenuStrip menu)
    {
        menu.Items.Clear();
        foreach (var d in _docks.ToList())
            menu.Items.Add($"{d.Settings.DisplayName} settings…", null, (_, _) => ShowSettings(d));
        menu.Items.Add("New dock", null, (_, _) => AddDock());
        menu.Items.Add("Show / hide docks", null, (_, _) => _docks.ForEach(d => d.ToggleUserHidden()));
        menu.Items.Add("Open data folder", null, (_, _) => AppLauncher.Open(DockSettings.DataDirectory));
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add($"WinDock {VersionString}", null, null!).Enabled = false;
        menu.Items.Add("Exit", null, (_, _) => Shutdown());
    }

    // ---------------------------------------------------------------- admin mode / settings

    /// <summary>Turns admin mode on/off and restarts WinDock at the right integrity level.</summary>
    public void SetRunAsAdmin(bool enabled)
    {
        if (enabled == Settings.RunAsAdmin && enabled == Elevation.IsElevated) return;
        Settings.RunAsAdmin = enabled;
        Settings.Save();
        if (enabled && !Elevation.IsElevated)
        {
            if (Elevation.RelaunchElevated()) Shutdown();
            else
            {
                Settings.RunAsAdmin = false; // UAC cancelled
                Settings.Save();
                MessageBox.Show("WinDock is still running with normal rights because the administrator prompt was cancelled.", "WinDock");
            }
        }
        else if (!enabled && Elevation.IsElevated)
        {
            StartupService.Apply(Settings.StartWithWindows, runAsAdmin: false); // swap the logon task for the Run key while we can
            if (Elevation.RelaunchUnelevated()) Shutdown();
        }
    }

    /// <summary>Opens the settings window for a dock (the main dock by default).</summary>
    public void ShowSettings(DockWindow? dock = null, string? selectItemId = null, string? tab = null)
    {
        dock ??= _docks.FirstOrDefault();
        if (dock == null) return;
        if (!_settingsWindows.TryGetValue(dock, out var w) || !w.IsLoaded)
        {
            w = new SettingsWindow(dock.Settings, dock);
            _settingsWindows[dock] = w;
            w.Closed += (_, _) =>
            {
                if (_settingsWindows.TryGetValue(dock, out var cur) && cur == w) _settingsWindows.Remove(dock);
            };
            w.Show();
        }
        if (selectItemId != null) w.SelectItem(selectItemId);
        if (tab != null) w.SelectTab(tab);
        if (w.WindowState == WindowState.Minimized) w.WindowState = WindowState.Normal;
        w.Activate();
    }

    /// <summary>Replace one dock's settings (import / reset), keeping which file it lives in.</summary>
    public void ReplaceSettings(DockWindow dock, DockSettings s)
    {
        s.Normalize();
        s.FilePath = dock.Settings.FilePath;
        if (dock.Settings.IsPrimary)
        {
            // App-wide options stay as they are.
            s.StartWithWindows = Settings.StartWithWindows;
            s.RunAsAdmin = Settings.RunAsAdmin;
            Settings = s;
        }
        s.Save();
        dock.ReplaceSettings(s);
    }
}
