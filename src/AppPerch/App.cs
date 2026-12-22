using System;
using System.Diagnostics;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Windows;
using Microsoft.Win32;
using AppPerch.Models;
using AppPerch.Native;
using AppPerch.Services;
using AppPerch.UI;
using Forms = System.Windows.Forms;

namespace AppPerch;

public sealed class App : Application
{
    private readonly List<DockWindow> _docks = new();
    private SettingsWindow? _settingsWindow;
    private Forms.NotifyIcon? _tray;

    /// <summary>The main dock's settings, which also hold the app-wide options (start at sign-in).</summary>
    public DockSettings Settings { get; private set; } = new();

    public IReadOnlyList<DockWindow> Docks => _docks;

    public UpdateService Updates { get; private set; } = null!;
    private System.Windows.Threading.DispatcherTimer? _updateTimer;
    private Version? _notifiedVersion;
    private Action? _balloonClick;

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
        Log.Write($"AppPerch {VersionString} starting");

        Settings = DockSettings.Load();
        // Before the tray and any settings window: both read its state.
        Updates = new UpdateService(Dispatcher);

        // Start-at-sign-in is the Run key. That's the source of truth because the installer writes it.
        Settings.StartWithWindows = StartupService.IsEnabled();

        OpenDock(Settings);
        foreach (var extra in DockSettings.LoadExtraDocks()) OpenDock(extra);

        CreateTray();
        StartUpdates();

        SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;
        SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;
        SystemEvents.PowerModeChanged += OnPowerModeChanged;
        SystemEvents.SessionSwitch += OnSessionSwitch;

        if (Program.SmokeTest) RunSmokeTest();
    }

    /// <summary>
    /// CI smoke test (--smoke-test): after startup, checks the docks and tray, opens Settings and shows each
    /// tab, reads the volume, then exits with 0, or 1 if anything failed or threw. Exceptions during startup
    /// are swallowed by the dispatcher handler (see Program), so they're counted there and checked here.
    /// </summary>
    private void RunSmokeTest()
    {
        var failures = new List<string>();
        var steps = new Queue<Action>();
        var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        string? mediaProblem = null;

        // The media widget's WinRT projection must load in the single-file build. Windows may still refuse
        // the session manager on a server image, so only a missing or broken projection fails the test.
        async System.Threading.Tasks.Task ProbeMedia()
        {
            var ex = await MediaService.ProbeAsync();
            if (ex == null) Log.Write("Smoke test: media controls OK");
            else if (ex is FileNotFoundException or FileLoadException or TypeLoadException or TypeInitializationException or MissingMethodException)
                mediaProblem = ex.GetType().Name + ": " + ex.Message;
            else Log.Write("Smoke test: media controls not available on this system: " + ex.Message);
        }
        steps.Enqueue(() =>
        {
            Log.Write("Smoke test: checking docks and tray");
            if (_docks.Count == 0) failures.Add("no dock was opened");
            if (_docks.Any(d => !d.IsVisible)) failures.Add("a dock isn't visible");
            if (_tray?.ContextMenuStrip == null || _tray.ContextMenuStrip.Items.Count == 0) failures.Add("the tray icon has no menu");
            _ = AudioVolume.Read();
            _ = AppAudio.Read(new MediaInfo("", "", "msedge.exe", "Microsoft Edge", false, false, false, null)); // session interop
            foreach (var d in _docks) d.SmokeRenderWidgets();
            _ = ProbeMedia();
            ShowSettings();
            if (_settingsWindow == null) failures.Add("Settings didn't open");
        });
        void CheckLayout(string where)
        {
            var clipped = _settingsWindow?.FindClippedButtons() ?? new List<string>();
            if (clipped.Count > 0) failures.Add($"{where}: buttons cut off by the layout: {string.Join(", ", clipped)}");
        }
        foreach (var tab in new[] { "General", "Behavior", "Appearance", "Items", "Widgets", "About" })
        {
            steps.Enqueue(() =>
            {
                Log.Write($"Smoke test: Settings › {tab}");
                _settingsWindow?.SelectTab(tab);
            });
            steps.Enqueue(() => CheckLayout("Settings › " + tab));
        }
        // Every widget's editor on the Items tab (the weather one has its own controls).
        foreach (var kind in Enum.GetValues<WidgetKind>())
        {
            steps.Enqueue(() =>
            {
                var main = _docks.First(d => d.Settings.IsPrimary);
                var item = DockItem.CreateWidget(kind);
                main.Settings.Items.Add(item);
                main.ApplySettings();
                ShowSettings(main, selectItemId: item.Id, tab: "Items");
            });
            steps.Enqueue(() =>
            {
                Log.Write($"Smoke test: Settings › Items › {kind} widget");
                if (_settingsWindow?.SelectedItem is not { Kind: DockItemKind.Widget } shown || shown.Widget != kind)
                    failures.Add($"Settings › Items didn't show the new {kind} widget");
                CheckLayout($"Settings › Items › {kind} widget");
            });
        }
        // Hover panels: render every panel in both Fluent themes to PNGs for CI to upload, then hover a real
        // widget with the cursor and capture the screen with its panel open.
        string? shots = Environment.GetEnvironmentVariable("APPPERCH_SMOKE_SHOTS");
        steps.Enqueue(() =>
        {
            _settingsWindow?.Close();
            Log.Write("Smoke test: hover panels");
            if (!string.IsNullOrEmpty(shots)) UI.WidgetPanelSnapshots.Write(shots, new[] { "Fluent Dark", "Fluent Light" });
            var target = _docks.First(d => d.Settings.IsPrimary).SmokePanelTarget();
            if (target is { } t) Native.NativeMethods.SetCursorPos(t.x, t.y);
            else failures.Add("no widget with a hover panel on the main dock");
        });
        steps.Enqueue(() => { }); // panel delay, zoom
        steps.Enqueue(() =>
        {
            var main = _docks.First(d => d.Settings.IsPrimary);
            // Depends on the runner's desktop (cursor, window under it), so it's logged, not failed.
            Log.Write(main.WidgetPanelShowing ? "Smoke test: hover panel shown" : "Smoke test: WARNING hover panel didn't open");
            if (!string.IsNullOrEmpty(shots)) CaptureScreen(Path.Combine(shots, "hover-live.png"));
        });
        steps.Enqueue(() =>
        {
            if (mediaProblem != null) failures.Add("media controls: " + mediaProblem);
            timer.Stop();
            _settingsWindow?.Close();
            if (Program.UnhandledErrors > 0) failures.Add($"{Program.UnhandledErrors} unhandled exception(s), see the log");
            Log.Write(failures.Count == 0 ? "Smoke test passed" : "Smoke test FAILED: " + string.Join("; ", failures));
            Exit(failures.Count == 0 ? 0 : 1);
        });

        timer.Tick += (_, _) =>
        {
            try
            {
                steps.Dequeue()();
            }
            catch (Exception ex)
            {
                Log.Write("Smoke test step failed: " + ex);
                failures.Add(ex.GetType().Name + ": " + ex.Message);
                if (steps.Count == 0)
                {
                    // The final step threw before it could exit.
                    timer.Stop();
                    Exit(1);
                }
            }
        };
        timer.Start();
    }

    private static void CaptureScreen(string path)
    {
        var b = System.Windows.Forms.Screen.PrimaryScreen!.Bounds;
        using var bmp = new System.Drawing.Bitmap(b.Width, b.Height);
        using (var g = System.Drawing.Graphics.FromImage(bmp))
            g.CopyFromScreen(b.Left, b.Top, 0, 0, bmp.Size);
        bmp.Save(path, System.Drawing.Imaging.ImageFormat.Png);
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

    /// <summary>
    /// Exit AppPerch (tray and dock menus). Releases mouse capture first: if a WPF window still holds
    /// capture when the dispatcher shuts down, disposing it raises LostMouseCapture after WPF's pen thread
    /// has stopped, and WPF's stylus code waits for that thread forever (PenThreadWorker.WorkerGetTabletsInfo).
    /// The process then lives on with no dock and keeps the single-instance lock. Releasing capture while
    /// everything is still running lets WPF handle the capture change normally.
    /// </summary>
    public void Exit(int exitCode = 0)
    {
        System.Windows.Input.Mouse.Capture(null);
        if (NativeMethods.GetCapture() != IntPtr.Zero) NativeMethods.ReleaseCapture();
        Shutdown(exitCode);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        Log.Write("AppPerch exiting");
        StartExitWatchdog();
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
        _updateTimer?.Stop();
        if (_tray != null)
        {
            _tray.Visible = false;
            _tray.Dispose();
        }
        Log.Write("Exit cleanup done");
        base.OnExit(e);
    }

    /// <summary>
    /// Safety net for shutdowns that still stall inside WPF (see <see cref="Exit"/>), for example a Windows
    /// sign-out while a window holds mouse capture. Cleanup and saving take well under a second, so if the
    /// process is still here 10 seconds after Exit it ends itself. The log shows whether cleanup had finished.
    /// </summary>
    private static void StartExitWatchdog()
    {
        new System.Threading.Thread(() =>
        {
            System.Threading.Thread.Sleep(TimeSpan.FromSeconds(10));
            Log.Write("Shutdown stalled; ending the process.");
            Process.GetCurrentProcess().Kill();
        })
        { IsBackground = true, Name = "AppPerch exit watchdog" }.Start();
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
            MessageBox.Show("The main dock can't be removed. You can remove extra docks, or hide this one with the show/hide hotkey.", "AppPerch");
            return;
        }
        if (MessageBox.Show($"Remove the {dock.Settings.DisplayName} and its items?", "AppPerch",
                MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        CloseDock(dock);
        _settingsWindow?.OnDocksChanged();
    }

    private void CloseDock(DockWindow dock)
    {
        _docks.Remove(dock);
        dock.Cleanup();
        dock.Close();
        dock.Settings.DeleteFile();
    }

    /// <summary>
    /// Restores a full backup: the main dock takes the backup's first dock, extra docks are replaced by the
    /// backup's others, and its custom themes are written to the themes folder (same name = overwritten).
    /// </summary>
    public void ReplaceAllDocks(DockBackup backup)
    {
        foreach (var t in backup.Themes)
        {
            try { t.SaveToThemesFolder(); } catch (Exception ex) { Log.Write($"Theme '{t.Name}' not restored: {ex.Message}"); }
        }

        var main = _docks.First(d => d.Settings.IsPrimary);
        ReplaceSettings(main, backup.Docks[0]);

        foreach (var extra in _docks.Where(d => d != main).ToList()) CloseDock(extra);
        foreach (var s in backup.Docks.Skip(1))
        {
            s.Normalize();
            s.FilePath = Path.Combine(DockSettings.DocksDirectory, $"dock-{Guid.NewGuid():N}.json");
            s.Save();
            OpenDock(s);
        }
        _settingsWindow?.OnDocksChanged();
    }

    // ---------------------------------------------------------------- tray

    private void CreateTray()
    {
        _tray = new Forms.NotifyIcon
        {
            Text = "AppPerch",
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
        _tray.BalloonTipClicked += (_, _) => _balloonClick?.Invoke();
        _tray.MouseClick += (_, e) =>
        {
            if (e.Button == Forms.MouseButtons.Left) ShowSettings();
        };
    }

    private void BuildTrayMenu(Forms.ContextMenuStrip menu)
    {
        menu.Items.Clear();
        menu.Items.Add("Settings…", null, (_, _) => ShowSettings());
        menu.Items.Add("New dock", null, (_, _) => AddDock());
        menu.Items.Add("Show / hide docks", null, (_, _) => _docks.ForEach(d => d.ToggleUserHidden()));
        menu.Items.Add("Open data folder", null, (_, _) => AppLauncher.Open(DockSettings.DataDirectory));
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add($"AppPerch {VersionString}", null, null!).Enabled = false;
        if (Updates.State == UpdateState.Available && Updates.Latest is { } latest)
            menu.Items.Add($"Install AppPerch {latest.Version}…", null, (_, _) => ShowSettings(tab: "About"));
        else
            menu.Items.Add(Updates.IsBusy ? "Checking for updates…" : "Check for updates", null, (_, _) => _ = CheckForUpdatesAsync(manual: true)).Enabled = !Updates.IsBusy;
        menu.Items.Add("Exit", null, (_, _) => Exit());
    }

    // ---------------------------------------------------------------- updates

    private void StartUpdates()
    {
        UpdateService.CleanUpAfterUpdate();

        if (Program.LaunchedAfterUpdate)
        {
            if (SensorService.IsInstalled)
                Notify($"AppPerch updated to {VersionString}",
                    "The temperature sensor service needs updating too. Click to open Settings › Widgets.",
                    () => ShowSettings(tab: "Widgets"));
            else
                Notify($"AppPerch updated to {VersionString}", "Click to see what's new.",
                    () => AppLauncher.Open($"{DockSettings.ProjectUrl}/releases/tag/v{VersionString}"));
        }

        // First check shortly after start (the network may not be up yet at sign-in), then daily.
        _updateTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMinutes(1) };
        _updateTimer.Tick += (_, _) =>
        {
            _updateTimer.Interval = TimeSpan.FromHours(24);
            if (Settings.CheckForUpdates) _ = CheckForUpdatesAsync(manual: false);
        };
        _updateTimer.Start();
    }

    /// <summary>
    /// Checks for a newer release. A new version is offered once per session with a tray notification (or
    /// installed straight away if that's turned on); a manual check also reports "up to date" and errors.
    /// </summary>
    public async System.Threading.Tasks.Task CheckForUpdatesAsync(bool manual)
    {
        var release = await Updates.CheckAsync();
        if (release != null)
        {
            if (!manual && Settings.InstallUpdatesAutomatically)
            {
                await Updates.InstallAsync();
                if (Updates.State == UpdateState.Failed)
                    Notify("AppPerch update failed", Updates.Error ?? "", () => ShowSettings(tab: "About"));
                return;
            }
            if (manual || _notifiedVersion != release.Version)
            {
                _notifiedVersion = release.Version;
                Notify($"AppPerch {release.Version} is available", "Click to see what's new and install it.", () => ShowSettings(tab: "About"));
            }
        }
        else if (manual && _settingsWindow == null)
        {
            if (Updates.State == UpdateState.UpToDate)
                Notify("AppPerch is up to date", $"You have the latest version, {VersionString}.", null);
            else if (Updates.State == UpdateState.Failed)
                Notify("Couldn't check for updates", Updates.Error ?? "", null);
        }
    }

    private void Notify(string title, string text, Action? onClick)
    {
        if (_tray == null) return;
        _balloonClick = onClick;
        _tray.ShowBalloonTip(8000, title, string.IsNullOrEmpty(text) ? " " : text, Forms.ToolTipIcon.Info);
    }

    // ---------------------------------------------------------------- settings

    /// <summary>
    /// Opens the settings window (there is one for all docks) on the given dock. Without a dock it keeps
    /// the dock already shown, or opens on the main dock.
    /// </summary>
    public void ShowSettings(DockWindow? dock = null, string? selectItemId = null, string? tab = null)
    {
        var w = _settingsWindow;
        dock ??= w != null ? w.CurrentDock : _docks.FirstOrDefault(d => d.Settings.IsPrimary) ?? _docks.FirstOrDefault();
        if (dock == null) return;
        if (w == null)
        {
            w = new SettingsWindow(dock);
            _settingsWindow = w;
            w.Closed += (_, _) =>
            {
                if (_settingsWindow == w) _settingsWindow = null;
            };
            w.Show();
        }
        else
            w.ShowDock(dock);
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
            s.CheckForUpdates = Settings.CheckForUpdates;
            s.InstallUpdatesAutomatically = Settings.InstallUpdatesAutomatically;
            Settings = s;
        }
        s.Save();
        dock.ReplaceSettings(s);
    }
}
