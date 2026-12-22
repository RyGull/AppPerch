using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using Microsoft.Win32;
using AppPerch.Models;
using AppPerch.Native;
using AppPerch.Services;
using AppPerch.Widgets;

namespace AppPerch.UI;

public sealed partial class DockWindow
{
    private ContextMenu NewMenu()
    {
        var menu = new ContextMenu
        {
            PlacementTarget = _surface,
            Placement = PlacementMode.MousePoint,
            StaysOpen = false,
        };
        menu.Opened += (_, _) =>
        {
            _menuOpenCount++;
            _openMenus.Add(menu);
            _menuOpenedForeground = NativeMethods.GetForegroundWindow();
            _menuButtonsWereDown = AnyMouseButtonDown();
            _preview.HidePreviews();
            RequestFrame();
        };
        menu.Closed += (_, _) =>
        {
            _menuOpenCount = Math.Max(0, _menuOpenCount - 1);
            _openMenus.Remove(menu);
            if (_cleanedUp) return;
            _lastInZoneTime = Now;
            RequestFrame();
            if (_openMenus.Count == 0 && _afterMenusClose != null)
            {
                var action = _afterMenusClose;
                _afterMenusClose = null;
                Dispatcher.BeginInvoke(action, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            }
        };
        return menu;
    }

    private Action? _afterMenusClose;

    /// <summary>
    /// Runs an action that closes windows (Exit, Remove dock) once every menu has closed. An open menu holds
    /// mouse capture, and WPF closes a menu's popup asynchronously; exiting from inside the click handler
    /// could leave the popup holding capture when the dispatcher shut down, which hangs WPF (see App.Exit).
    /// </summary>
    private void AfterMenusClose(Action action)
    {
        if (_openMenus.Count == 0)
        {
            Dispatcher.BeginInvoke(action, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            return;
        }
        _afterMenusClose = action;
        foreach (var m in _openMenus.ToArray()) m.IsOpen = false;

        // Fallback in case a menu never reports Closed.
        var fallback = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        fallback.Tick += (_, _) =>
        {
            fallback.Stop();
            if (_afterMenusClose != action) return;
            _afterMenusClose = null;
            action();
        };
        fallback.Start();
    }

    // ---------------------------------------------------------------- dismissing menus

    private readonly System.Collections.Generic.List<ContextMenu> _openMenus = new();
    private IntPtr _menuOpenedForeground;
    private bool _menuButtonsWereDown;
    private bool _escWasDown;

    private static bool AnyMouseButtonDown() =>
        (NativeMethods.GetAsyncKeyState(0x01) & 0x8000) != 0 ||   // VK_LBUTTON
        (NativeMethods.GetAsyncKeyState(0x02) & 0x8000) != 0 ||   // VK_RBUTTON
        (NativeMethods.GetAsyncKeyState(0x04) & 0x8000) != 0;     // VK_MBUTTON

    /// <summary>
    /// A WPF context menu only closes on an outside click when its owner window is active, and the dock
    /// never activates (so click-to-minimize keeps working). Called from the poll timer: closes open menus
    /// on a click in another app (or on the dock itself), on Esc, or when another app comes to the front.
    /// </summary>
    private void DismissMenusIfNeeded()
    {
        if (_openMenus.Count == 0) return;

        bool down = AnyMouseButtonDown();
        bool pressed = down && !_menuButtonsWereDown;
        _menuButtonsWereDown = down;

        bool esc = (NativeMethods.GetAsyncKeyState(0x1B) & 0x8000) != 0;
        bool escPressed = esc && !_escWasDown;
        _escWasDown = esc;

        bool close = escPressed;
        if (pressed && NativeMethods.GetCursorPos(out var pt))
        {
            var under = NativeMethods.GetAncestor(NativeMethods.WindowFromPoint(pt), 2 /* GA_ROOT */);
            NativeMethods.GetWindowThreadProcessId(under, out uint pid);
            // Another app, the desktop or taskbar, or the dock itself: close. Our own popups (menus/submenus): keep.
            close = pid != (uint)Environment.ProcessId || under == _hwnd || under == _backdrop.Handle;
        }

        var fg = NativeMethods.GetForegroundWindow();
        if (!close && fg != _menuOpenedForeground)
        {
            NativeMethods.GetWindowThreadProcessId(fg, out uint fgPid);
            close = fgPid != (uint)Environment.ProcessId;
        }

        if (close)
            foreach (var m in _openMenus.ToArray()) m.IsOpen = false;
    }

    private static MenuItem Item(string header, Action action, bool enabled = true, bool? check = null)
    {
        var mi = new MenuItem { Header = header, IsEnabled = enabled };
        if (check.HasValue)
        {
            mi.IsCheckable = true;
            mi.IsChecked = check.Value;
        }
        mi.Click += (_, _) => action();
        return mi;
    }

    private static MenuItem Sub(string header, params Control[] children)
    {
        var mi = new MenuItem { Header = header };
        foreach (var c in children) mi.Items.Add(c);
        return mi;
    }

    private void ShowContextMenu(DockEntry? entry)
    {
        var menu = NewMenu();

        if (entry != null)
        {
            switch (entry.Item.Kind)
            {
                case DockItemKind.App: AddAppItems(menu, entry); break;
                case DockItemKind.Stack: AddStackItems(menu, entry); break;
                case DockItemKind.Widget: AddWidgetItems(menu, entry); break;
            }

            if (entry.IsPinned)
            {
                if (menu.Items.Count > 0) menu.Items.Add(new Separator());
                if (!entry.IsSeparator)
                {
                    menu.Items.Add(Item("Properties…", () => App.Instance.ShowSettings(this, entry.Item.Id)));
                    menu.Items.Add(Item("Fix icon…", () => FixIcon(entry)));
                }
                menu.Items.Add(Item(entry.IsSeparator ? "Remove separator" : "Remove from dock", () =>
                {
                    if (!entry.IsSeparator) StartPoof(entry.IconRect, entry.Icon);
                    _settings.Items.Remove(entry.Item);
                    SaveAndRebuild();
                }, enabled: !_settings.LockItems));
            }
            menu.Items.Add(new Separator());
        }

        menu.Items.Add(BuildDockSubmenu(entry));
        menu.IsOpen = true;
    }

    private void AddAppItems(ContextMenu menu, DockEntry entry)
    {
        var item = entry.Item;
        if (entry.Windows.Count > 0)
        {
            foreach (var w in entry.Windows.Take(12))
            {
                var title = string.IsNullOrWhiteSpace(w.Title) ? item.DisplayName : w.Title;
                if (title.Length > 60) title = title[..57] + "…";
                menu.Items.Add(Item((w.IsMinimized ? "◦ " : "• ") + title, () => WindowTracker.Activate(w)));
            }
            menu.Items.Add(new Separator());
        }

        menu.Items.Add(Item(entry.Windows.Count > 0 ? "New window" : "Open", () =>
        {
            if (AppLauncher.Launch(item)) StartBounce(entry);
        }));
        menu.Items.Add(Item("Run as administrator", () =>
        {
            if (AppLauncher.Launch(item, forceAdmin: true)) StartBounce(entry);
        }));
        var location = item.Target != null && File.Exists(Environment.ExpandEnvironmentVariables(item.Target)) ? item.Target : item.MatchPath;
        menu.Items.Add(Item("Open file location", () => AppLauncher.OpenLocation(location), enabled: location != null));

        if (!entry.IsPinned)
        {
            menu.Items.Add(new Separator());
            menu.Items.Add(Item("Fix icon… (pins the app)", () => FixIcon(entry), enabled: !_settings.LockItems));
            menu.Items.Add(Item("Pin to dock", () =>
            {
                if (_settings.LockItems) return;
                var pinned = item.Target!.StartsWith(@"shell:AppsFolder\", StringComparison.OrdinalIgnoreCase)
                    ? new DockItem { Kind = DockItemKind.App, Target = item.Target, Label = item.Label }
                    : CreateAppItem(item.Target!);
                int idx = _settings.Items.FindLastIndex(i => i.Kind == DockItemKind.App);
                _settings.Items.Insert(idx + 1, pinned);
                SaveAndRebuild();
            }, enabled: !_settings.LockItems));
        }

        if (entry.Windows.Count > 0)
        {
            menu.Items.Add(new Separator());
            if (entry.Windows.Count > 1)
            {
                menu.Items.Add(Item("Minimize all", () => entry.Windows.ForEach(WindowTracker.Minimize)));
                menu.Items.Add(Item("Restore all", () => entry.Windows.AsEnumerable().Reverse().ToList().ForEach(WindowTracker.Activate)));
            }
            menu.Items.Add(Item(entry.Windows.Count > 1 ? "Close all windows" : "Close window", () =>
            {
                entry.Windows.ForEach(WindowTracker.Close);
            }));
            menu.Items.Add(Item("End task", () =>
            {
                if (MessageBox.Show($"Force-quit {item.DisplayName}? Unsaved work will be lost.", "AppPerch",
                        MessageBoxButton.YesNo, MessageBoxImage.Warning) == MessageBoxResult.Yes)
                    entry.Windows.Select(w => w.ProcessId).Distinct().ToList()
                        .ForEach(pid => WindowTracker.Kill(entry.Windows.First(w => w.ProcessId == pid)));
            }));
        }
    }

    private void ShowWindowListMenu(DockEntry entry)
    {
        var menu = NewMenu();
        foreach (var w in entry.Windows)
        {
            var title = string.IsNullOrWhiteSpace(w.Title) ? entry.Item.DisplayName : w.Title;
            if (title.Length > 70) title = title[..67] + "…";
            menu.Items.Add(Item(title, () => WindowTracker.Activate(w)));
        }
        menu.IsOpen = true;
    }

    private void AddStackItems(ContextMenu menu, DockEntry entry)
    {
        var item = entry.Item;
        menu.Items.Add(Item("Open folder", () => AppLauncher.Open(Environment.ExpandEnvironmentVariables(item.Target ?? ""))));
        menu.Items.Add(new Separator());
        menu.Items.Add(Sub("View as",
            Item("Grid", () => SetStack(item, v: StackView.Grid), check: item.StackView == StackView.Grid),
            Item("Fan", () => SetStack(item, v: StackView.Fan), check: item.StackView == StackView.Fan),
            Item("List", () => SetStack(item, v: StackView.List), check: item.StackView == StackView.List)));
        menu.Items.Add(Sub("Sort by",
            Item("Name", () => SetStack(item, s: StackSort.Name), check: item.StackSort == StackSort.Name),
            Item("Date modified", () => SetStack(item, s: StackSort.DateModified), check: item.StackSort == StackSort.DateModified),
            Item("Date created", () => SetStack(item, s: StackSort.DateCreated), check: item.StackSort == StackSort.DateCreated),
            Item("Kind", () => SetStack(item, s: StackSort.Kind), check: item.StackSort == StackSort.Kind),
            new Separator(),
            Item("Descending", () => { item.StackSortDescending = !item.StackSortDescending; SaveAndRebuild(); }, check: item.StackSortDescending)));
        menu.Items.Add(Sub("Display as",
            Item("Stack of newest items", () => { item.StackShowFolderIcon = false; SaveAndRebuild(); RefreshStackPreviews(true); }, check: !item.StackShowFolderIcon),
            Item("Folder icon", () => { item.StackShowFolderIcon = true; SaveAndRebuild(); }, check: item.StackShowFolderIcon)));
    }

    private void SetStack(DockItem item, StackView? v = null, StackSort? s = null)
    {
        if (v.HasValue) item.StackView = v.Value;
        if (s.HasValue) item.StackSort = s.Value;
        SaveAndRebuild();
    }

    private void AddWidgetItems(ContextMenu menu, DockEntry entry)
    {
        menu.Items.Add(new MenuItem { Header = WidgetRenderer.Tooltip(entry.Item, _widgetState), IsEnabled = false });
        switch (entry.Item.Widget)
        {
            case WidgetKind.RecycleBin:
                menu.Items.Add(Item("Open Recycle Bin", RecycleBin.Open));
                menu.Items.Add(Item("Empty Recycle Bin", () =>
                {
                    RecycleBin.Empty(_hwnd); // Explorer's own confirmation dialog
                    _forceBinRefresh = true; // the next query sees full -> empty and plays the animation
                    UpdateWidgets();
                }, enabled: _widgetState.RecycleItems > 0));
                break;
            case WidgetKind.Power:
                menu.Items.Add(Item("Lock", PowerActions.Lock));
                menu.Items.Add(Item("Sleep", PowerActions.Sleep));
                menu.Items.Add(Item("Sign out", () => Confirm("Sign out now?", PowerActions.SignOut)));
                menu.Items.Add(Item("Restart", () => Confirm("Restart now?", PowerActions.Restart)));
                menu.Items.Add(Item("Shut down", () => Confirm("Shut down now?", PowerActions.Shutdown)));
                break;
            case WidgetKind.Clock:
                menu.Items.Add(Item("Calendar", () => OpenClockTarget(ClockClick.CalendarFlyout)));
                menu.Items.Add(Item("Outlook calendar", () => OpenClockTarget(ClockClick.OutlookCalendar)));
                menu.Items.Add(Item("Clock app", () => OpenClockTarget(ClockClick.ClockApp)));
                menu.Items.Add(Sub("Click opens",
                    Item("Calendar flyout", () => { entry.Item.ClockClick = ClockClick.CalendarFlyout; SaveAndRebuild(); }, check: entry.Item.ClockClick == ClockClick.CalendarFlyout),
                    Item("Outlook calendar", () => { entry.Item.ClockClick = ClockClick.OutlookCalendar; SaveAndRebuild(); }, check: entry.Item.ClockClick == ClockClick.OutlookCalendar),
                    Item("Clock app", () => { entry.Item.ClockClick = ClockClick.ClockApp; SaveAndRebuild(); }, check: entry.Item.ClockClick == ClockClick.ClockApp)));
                menu.Items.Add(Item("Show AM/PM", () =>
                {
                    bool current = WidgetRenderer.ClockText(entry.Item, DateTime.Now).ampm.Length > 0;
                    entry.Item.ShowAmPm = !current;
                    SaveAndRebuild();
                }, check: WidgetRenderer.ClockText(entry.Item, DateTime.Now).ampm.Length > 0));
                menu.Items.Add(Item("Date & time settings", () => AppLauncher.Open("ms-settings:dateandtime")));
                break;
            case WidgetKind.Cpu:
            case WidgetKind.Gpu:
            case WidgetKind.Memory:
                menu.Items.Add(Item("Task Manager", () => AppLauncher.Open("taskmgr.exe")));
                break;
            case WidgetKind.ShowDesktop:
                menu.Items.Add(Item("Show desktop", PowerActions.ShowDesktop));
                break;
            case WidgetKind.CpuTemp:
            case WidgetKind.GpuTemp:
            case WidgetKind.MemoryTemp:
            case WidgetKind.CpuCombo:
            case WidgetKind.GpuCombo:
            case WidgetKind.MemoryCombo:
                if (entry.Item.Widget is WidgetKind.CpuCombo or WidgetKind.GpuCombo or WidgetKind.MemoryCombo)
                    menu.Items.Add(Item("Task Manager", () => AppLauncher.Open("taskmgr.exe")));
                menu.Items.Add(Item("Show in °F", () => { _settings.TemperatureFahrenheit = !_settings.TemperatureFahrenheit; SaveAndRebuild(); UpdateWidgets(); },
                    check: _settings.TemperatureFahrenheit));
                menu.Items.Add(Item("Sensor settings…", () => App.Instance.ShowSettings(this, tab: "Widgets")));
                break;
            case WidgetKind.Network:
                menu.Items.Add(Item("Show speeds in bits (Mb/s) instead of bytes (MB/s)", () => { _settings.NetworkBits = !_settings.NetworkBits; SaveAndRebuild(); UpdateWidgets(); },
                    check: _settings.NetworkBits));
                menu.Items.Add(Item("Network settings", () => AppLauncher.Open("ms-settings:network-status")));
                break;
            case WidgetKind.KillSwitch:
            {
                var it = entry.Item;
                bool killed = it.KillSwitchDisabled is { Count: > 0 };
                menu.Items.Add(Item(killed ? "Restore network" : "Kill network now", () => ToggleKillSwitch(it)));
                menu.Items.Add(Item("Include Wi-Fi adapters", () => { it.KillSwitchWifi = !it.KillSwitchWifi; SaveAndRebuild(); },
                    enabled: !killed, check: it.KillSwitchWifi));
                if (killed)
                    menu.Items.Add(new MenuItem { Header = "Disabled by AppPerch: " + string.Join(", ", it.KillSwitchDisabled!), IsEnabled = false });
                menu.Items.Add(Item("Network connections", () => AppLauncher.Open("ncpa.cpl")));
                break;
            }
            case WidgetKind.Snip:
                menu.Items.Add(Item("New snip", StartSnip));
                menu.Items.Add(Item("Snip in 3 seconds", () =>
                {
                    var t = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
                    t.Tick += (_, _) => { t.Stop(); StartSnip(); };
                    t.Start();
                }));
                menu.Items.Add(Item("Snip in 10 seconds", () =>
                {
                    var t = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(10) };
                    t.Tick += (_, _) => { t.Stop(); StartSnip(); };
                    t.Start();
                }));
                menu.Items.Add(Item("Open Snipping Tool", OpenSnippingTool));
                break;
            case WidgetKind.Battery:
                menu.Items.Add(Item("Power & battery settings", () => AppLauncher.Open("ms-settings:batterysaver")));
                break;
            case WidgetKind.Volume:
                menu.Items.Add(Item("Mute", ToggleMute, enabled: _widgetState.Volume != null, check: _widgetState.Volume is { muted: true }));
                menu.Items.Add(Item("Volume mixer", () => AppLauncher.Open("ms-settings:apps-volume")));
                menu.Items.Add(Item("Sound settings", () => AppLauncher.Open("ms-settings:sound")));
                break;
            case WidgetKind.Weather:
            {
                var it = entry.Item;
                menu.Items.Add(Item("Open the Weather app", () => AppLauncher.Open("msnweather:")));
                menu.Items.Add(Item("Refresh now", () => { WeatherService.Refresh(it); WeatherService.Get(it); }, enabled: it.WeatherLatitude != null));
                menu.Items.Add(Item("Set location…", () => App.Instance.ShowSettings(this, selectItemId: it.Id, tab: "Items")));
                menu.Items.Add(Item("Show in °F", () => { _settings.TemperatureFahrenheit = !_settings.TemperatureFahrenheit; SaveAndRebuild(); UpdateWidgets(); },
                    check: _settings.TemperatureFahrenheit));
                break;
            }
            case WidgetKind.Media:
            {
                var m = MediaService.Current;
                menu.Items.Add(Item("Previous track", () => _ = MediaService.Previous(), enabled: m?.CanPrevious == true));
                menu.Items.Add(Item(m?.Playing == true ? "Pause" : "Play", () => _ = MediaService.TogglePlayPause(), enabled: m != null));
                menu.Items.Add(Item("Next track", () => _ = MediaService.Next(), enabled: m?.CanNext == true));
                if (m != null && m.AppName.Length > 0)
                    menu.Items.Add(Item($"Show {m.AppName}", () => ShowMediaApp(m.AppId)));
                break;
            }
        }
    }

    /// <summary>Brings the media session's app to the front: its window if it has one, otherwise starts a packaged app.</summary>
    private void ShowMediaApp(string appId)
    {
        var window = _tracker.Windows.FirstOrDefault(w =>
            string.Equals(_tracker.AumidFor(w), appId, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(System.IO.Path.GetFileName(w.ExePath), appId, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(System.IO.Path.GetFileNameWithoutExtension(w.ExePath), appId, StringComparison.OrdinalIgnoreCase));
        if (window != null) WindowTracker.Activate(window);
        else if (appId.Contains('!')) AppLauncher.Open(@"shell:AppsFolder\" + appId);
    }

    private static void Confirm(string text, Action action)
    {
        if (MessageBox.Show(text, "AppPerch", MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes) action();
    }

    private MenuItem BuildDockSubmenu(DockEntry? context)
    {
        int insertAt = context != null && context.IsPinned ? _settings.Items.IndexOf(context.Item) + 1 : _settings.Items.Count;

        var widgets = Enum.GetValues<WidgetKind>()
            .Select(k => (Control)Item(DockItem.CreateWidget(k).DisplayName, () => Insert(insertAt, DockItem.CreateWidget(k)), enabled: !_settings.LockItems))
            .ToArray();

        var dock = Sub("Dock",
            Item("Add from installed apps…", () => AddFromInstalledApps(insertAt), enabled: !_settings.LockItems),
            Item("Add application file…", () => AddApplication(insertAt), enabled: !_settings.LockItems),
            Item("Add folder stack…", () => AddStack(insertAt), enabled: !_settings.LockItems),
            Sub("Add system location", ShellDrop.SystemLocations
                .Select(l => (Control)Item(l.Name, () => Insert(insertAt, new DockItem { Kind = DockItemKind.App, Target = l.Target, Label = l.Name }),
                    enabled: !_settings.LockItems))
                .ToArray()),
            Sub("Add widget", widgets),
            Item("Add separator", () => Insert(insertAt, new DockItem { Kind = DockItemKind.Separator }), enabled: !_settings.LockItems),
            new Separator(),
            Sub("Position",
                Item("Bottom", () => SetEdge(DockEdge.Bottom), check: _settings.Edge == DockEdge.Bottom),
                Item("Top", () => SetEdge(DockEdge.Top), check: _settings.Edge == DockEdge.Top),
                Item("Left", () => SetEdge(DockEdge.Left), check: _settings.Edge == DockEdge.Left),
                Item("Right", () => SetEdge(DockEdge.Right), check: _settings.Edge == DockEdge.Right)),
            Sub("Auto-hide",
                Item("Never", () => SetAutoHide(AutoHideMode.Never), check: _settings.AutoHide == AutoHideMode.Never),
                Item("Auto-hide", () => SetAutoHide(AutoHideMode.AutoHide), check: _settings.AutoHide == AutoHideMode.AutoHide),
                Item("Hide when a window overlaps", () => SetAutoHide(AutoHideMode.Intelligent), check: _settings.AutoHide == AutoHideMode.Intelligent),
                Item("Reserve screen space", () => SetAutoHide(AutoHideMode.ReserveSpace), check: _settings.AutoHide == AutoHideMode.ReserveSpace)),
            Item("Lock items", () => { _settings.LockItems = !_settings.LockItems; SaveAndRebuild(); }, check: _settings.LockItems),
            new Separator(),
            Sub("New dock",
                Item("Top", () => App.Instance.AddDock(DockEdge.Top, _settings.MonitorIndex)),
                Item("Bottom", () => App.Instance.AddDock(DockEdge.Bottom, _settings.MonitorIndex)),
                Item("Left", () => App.Instance.AddDock(DockEdge.Left, _settings.MonitorIndex)),
                Item("Right", () => App.Instance.AddDock(DockEdge.Right, _settings.MonitorIndex))),
            Item("Remove this dock", () => AfterMenusClose(() => App.Instance.RemoveDock(this)), enabled: !_settings.IsPrimary),
            new Separator(),
            Item("Settings…", () => App.Instance.ShowSettings(this)),
            Item("Exit AppPerch", () => AfterMenusClose(() => App.Instance.Exit())));
        return dock;
    }

    private void Insert(int index, DockItem item)
    {
        if (_settings.LockItems) return;
        _settings.Items.Insert(Math.Clamp(index, 0, _settings.Items.Count), item);
        SaveAndRebuild();
    }

    private void SetEdge(DockEdge edge)
    {
        _settings.Edge = edge;
        _settings.Save();
        ApplySettings();
    }

    private void SetAutoHide(AutoHideMode mode)
    {
        _settings.AutoHide = mode;
        _settings.Save();
        ApplySettings();
    }

    /// <summary>Opens the installed-apps picker (Start → All apps, Store apps included).</summary>
    public void AddFromInstalledApps(int index = -1)
    {
        if (_settings.LockItems) return;
        int insertAt = index < 0 ? _settings.Items.Count : index;
        var picker = new AppPickerWindow(app =>
        {
            if (_settings.LockItems) return; // locked while the picker was open
            var item = new DockItem
            {
                Kind = DockItemKind.App,
                Target = app.Target,
                Label = app.Name,
                MatchPath = app.ExePath,
            };
            _settings.Items.Insert(Math.Clamp(insertAt++, 0, _settings.Items.Count), item);
            SaveAndRebuild();
        }, _settings.Items.Where(i => i.Target != null).Select(i => i.Target!));
        picker.Show();
    }

    public void AddApplication(int index = -1)
    {
        if (_settings.LockItems) return;
        var dlg = new OpenFileDialog
        {
            Title = "Add application",
            Filter = "Programs and shortcuts (*.exe;*.lnk;*.url;*.bat;*.cmd;*.ps1)|*.exe;*.lnk;*.url;*.bat;*.cmd;*.ps1|All files (*.*)|*.*",
            DereferenceLinks = false,
            Multiselect = true,
        };
        if (dlg.ShowDialog() != true || _settings.LockItems) return;
        if (index < 0) index = _settings.Items.Count;
        foreach (var f in dlg.FileNames) _settings.Items.Insert(Math.Clamp(index++, 0, _settings.Items.Count), CreateAppItem(f));
        SaveAndRebuild();
    }

    public void AddStack(int index = -1)
    {
        if (_settings.LockItems) return;
        var dlg = new OpenFolderDialog { Title = "Choose a folder for the stack", Multiselect = true };
        if (dlg.ShowDialog() != true || _settings.LockItems) return;
        if (index < 0) index = _settings.Items.Count;
        foreach (var f in dlg.FolderNames) _settings.Items.Insert(Math.Clamp(index++, 0, _settings.Items.Count), DockItem.Stack(f));
        SaveAndRebuild();
    }

    /// <summary>Opens the icon picker for an entry. For an unpinned running app, choosing an icon pins it.</summary>
    private void FixIcon(DockEntry entry)
    {
        if (!entry.IsPinned && _settings.LockItems) return; // choosing an icon would pin it
        var picker = new IconPickerWindow(entry.Item, entry.Windows.FirstOrDefault()?.ExePath ?? entry.Item.MatchPath);
        _menuOpenCount++; // keep the dock shown while the picker is open
        try { picker.ShowDialog(); }
        finally { _menuOpenCount = Math.Max(0, _menuOpenCount - 1); }
        if (picker.Result is not { } chosen) return;

        var (path, index) = chosen;
        // Program folders change on app updates (Store apps get a new versioned folder), so keep a copy of
        // loose images in AppPerch's data folder. Icons inside an .exe/.dll are referenced in place.
        if (path.Length > 0 && !path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && !path.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)
            && !path.StartsWith(DockSettings.IconsDirectory, StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                Directory.CreateDirectory(DockSettings.IconsDirectory);
                var dest = Path.Combine(DockSettings.IconsDirectory, Guid.NewGuid().ToString("N")[..8] + "_" + Path.GetFileName(path));
                File.Copy(path, dest, true);
                path = dest;
            }
            catch (Exception ex)
            {
                Log.Write("Couldn't copy icon: " + ex.Message);
            }
        }

        var item = entry.Item;
        if (!entry.IsPinned)
        {
            item = item.Target!.StartsWith(@"shell:AppsFolder\", StringComparison.OrdinalIgnoreCase)
                ? new DockItem { Kind = DockItemKind.App, Target = item.Target, Label = item.Label }
                : CreateAppItem(item.Target!);
            int idx = _settings.Items.FindLastIndex(i => i.Kind == DockItemKind.App);
            _settings.Items.Insert(idx + 1, item);
        }
        item.IconPath = path.Length == 0 ? null : path;
        item.IconIndex = index;
        IconService.ClearCache();
        foreach (var e in _entries) if (e.Item == item) e.LoadIcon();
        SaveAndRebuild();
    }

    /// <summary>Returns a chosen icon path, empty string for "reset", or null when cancelled.</summary>
    public static string? PickIcon(string? initialDirectory = null)
    {
        var dlg = new OpenFileDialog
        {
            Title = "Choose an icon (cancel keeps the current one)",
            Filter = "Images and icons (*.png;*.ico;*.jpg;*.bmp;*.exe;*.dll)|*.png;*.ico;*.jpg;*.jpeg;*.bmp;*.exe;*.dll|All files (*.*)|*.*",
        };
        if (!string.IsNullOrEmpty(initialDirectory) && Directory.Exists(initialDirectory))
            dlg.InitialDirectory = initialDirectory;
        if (dlg.ShowDialog() != true) return null;

        // Copy loose images into the data folder so the dock survives the original being moved.
        var ext = Path.GetExtension(dlg.FileName).ToLowerInvariant();
        if (ext is ".exe" or ".dll") return dlg.FileName;
        try
        {
            Directory.CreateDirectory(DockSettings.IconsDirectory);
            var dest = Path.Combine(DockSettings.IconsDirectory, Guid.NewGuid().ToString("N")[..8] + "_" + Path.GetFileName(dlg.FileName));
            File.Copy(dlg.FileName, dest, true);
            return dest;
        }
        catch
        {
            return dlg.FileName;
        }
    }

    // ---------------------------------------------------------------- stacks

    private void ToggleStack(DockEntry entry)
    {
        if (_openStack != null)
        {
            bool same = _openStack.Item == entry.Item;
            _openStack.Close();
            if (same) return;
        }
        if (string.IsNullOrWhiteSpace(entry.Item.Target)) return;

        _preview.HidePreviews();
        var popup = new StackPopup(entry.Item, _theme, ToScreen(entry.IconRect), _settings.Edge, _monitor);
        popup.Closed += (_, _) =>
        {
            if (_openStack == popup) _openStack = null;
            _lastInZoneTime = Now;
            RequestFrame();
        };
        _openStack = popup;
        popup.Show();
        popup.Activate();
    }
}
