using System;
using System.Diagnostics;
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
    private DockWindow? _dock;
    private SettingsWindow? _settingsWindow;
    private Forms.NotifyIcon? _tray;

    public DockSettings Settings { get; private set; } = new();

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

        _dock = new DockWindow(Settings);
        _dock.Show();

        CreateTray();

        SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;
        SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;
    }

    protected override void OnExit(ExitEventArgs e)
    {
        SystemEvents.UserPreferenceChanged -= OnUserPreferenceChanged;
        SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;
        _dock?.Cleanup();
        if (_tray != null)
        {
            _tray.Visible = false;
            _tray.Dispose();
        }
        try { Settings.Save(); } catch (Exception ex) { Log.Write("Save on exit failed: " + ex.Message); }
        base.OnExit(e);
    }

    private void OnUserPreferenceChanged(object? sender, UserPreferenceChangedEventArgs e)
    {
        if (e.Category is UserPreferenceCategory.General or UserPreferenceCategory.Color or UserPreferenceCategory.VisualStyle)
            Dispatcher.BeginInvoke(() => _dock?.ApplySettings());
    }

    private void OnDisplaySettingsChanged(object? sender, EventArgs e) =>
        Dispatcher.BeginInvoke(() => _dock?.ApplySettings());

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
        menu.Items.Add("Settings…", null, (_, _) => ShowSettings());
        menu.Items.Add("Show / hide dock", null, (_, _) => _dock?.ToggleUserHidden());
        menu.Items.Add("Open data folder", null, (_, _) => AppLauncher.Open(DockSettings.DataDirectory));
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add($"WinDock {VersionString}", null, null!).Enabled = false;
        menu.Items.Add("Exit", null, (_, _) => Shutdown());
        _tray.ContextMenuStrip = menu;
        _tray.MouseClick += (_, e) =>
        {
            if (e.Button == Forms.MouseButtons.Left) ShowSettings();
        };
    }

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

    public void ShowSettings(string? selectItemId = null, string? tab = null)
    {
        if (_dock == null) return;
        if (_settingsWindow == null || !_settingsWindow.IsLoaded)
        {
            _settingsWindow = new SettingsWindow(Settings, _dock);
            _settingsWindow.Closed += (_, _) => _settingsWindow = null;
            _settingsWindow.Show();
        }
        if (selectItemId != null) _settingsWindow.SelectItem(selectItemId);
        if (tab != null) _settingsWindow.SelectTab(tab);
        if (_settingsWindow.WindowState == WindowState.Minimized) _settingsWindow.WindowState = WindowState.Normal;
        _settingsWindow.Activate();
    }

    /// <summary>Replace all settings (import / reset) and rebuild the dock.</summary>
    public void ReplaceSettings(DockSettings s)
    {
        s.Normalize();
        Settings = s;
        Settings.Save();
        _dock?.ReplaceSettings(s);
    }
}
