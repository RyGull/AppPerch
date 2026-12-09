using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Input;
using WinDock.Models;
using WinDock.Native;
using WinDock.Services;

namespace WinDock.UI;

public sealed partial class DockWindow
{
    private DockEntry? _pressEntry;
    private double _pressU, _pressV;
    private DockEntry? _dragEntry;
    private bool _externalDragActive;
    private int _dropIndex = -1;
    private DockEntry? _dropTarget;

    // preview hover tracking
    private DockEntry? _previewCandidate;
    private double _previewCandidateSince;
    private double _previewLeftAt = -1;

    private void HookInput()
    {
        _surface.MouseLeftButtonDown += (_, e) =>
        {
            var (u, v) = CursorUV();
            _pressEntry = HitTest(u);
            _pressU = u;
            _pressV = v;
            _surface.CaptureMouse();
            e.Handled = true;
        };

        _surface.MouseMove += (_, _) =>
        {
            if (_pressEntry == null || Mouse.LeftButton != MouseButtonState.Pressed) return;
            var (u, v) = CursorUV();
            _mouseU = u;
            _mouseV = v;
            if (_dragEntry == null)
            {
                bool moved = Math.Abs(u - _pressU) > 6 || Math.Abs(v - _pressV) > 8;
                if (moved && _pressEntry.IsPinned && !_settings.LockItems)
                {
                    _dragEntry = _pressEntry;
                    _preview.HidePreviews();
                    RequestFrame();
                }
            }
            else
            {
                UpdateCrossDockTarget();
                if (_crossTarget == null) UpdateReorder(u);
                RequestFrame();
            }
        };

        _surface.MouseLeftButtonUp += (_, e) =>
        {
            _surface.ReleaseMouseCapture();
            var (u, _) = CursorUV();
            if (_dragEntry != null)
            {
                FinishDrag();
            }
            else if (_pressEntry != null && HitTest(u) == _pressEntry)
            {
                OnEntryClicked(_pressEntry, Keyboard.Modifiers);
            }
            _pressEntry = null;
            e.Handled = true;
        };

        _surface.MouseRightButtonUp += (_, e) =>
        {
            var (u, _) = CursorUV();
            ShowContextMenu(HitTest(u));
            e.Handled = true;
        };

        _surface.MouseDown += (_, e) =>
        {
            if (e.ChangedButton != MouseButton.Middle || !_settings.MiddleClickNewInstance) return;
            var (u, _) = CursorUV();
            var entry = HitTest(u);
            if (entry?.Item.Kind == DockItemKind.App)
            {
                if (AppLauncher.Launch(entry.Item)) StartBounce(entry);
            }
            e.Handled = true;
        };

        _surface.MouseWheel += (_, e) =>
        {
            if (!_settings.WheelCyclesWindows) return;
            var (u, _) = CursorUV();
            var entry = HitTest(u);
            if (entry == null || entry.Windows.Count == 0) return;
            CycleWindows(entry, e.Delta < 0 ? 1 : -1);
            e.Handled = true;
        };

        _surface.DragEnter += OnExternalDragOver;
        _surface.DragOver += OnExternalDragOver;
        _surface.DragLeave += (_, _) =>
        {
            // DragLeave also fires when crossing transparent pixels; only end once the cursor has left the zone.
            var (u, v) = CursorUV();
            if (!IsInHoverZone(u, v)) EndExternalDrag();
        };
        _surface.Drop += OnExternalDrop;
    }

    private (double u, double v) CursorUV()
    {
        NativeMethods.GetCursorPos(out var pt);
        return ScreenToUV(pt.X, pt.Y);
    }

    private DockEntry? HitTest(double u)
    {
        double half = _settings.IconSpacing / 2;
        foreach (var e in _entries)
            if (u >= e.CurStart - half && u < e.CurStart + e.CurLength + half) return e;
        return null;
    }

    // ---------------------------------------------------------------- clicks

    private void OnEntryClicked(DockEntry entry, ModifierKeys mods)
    {
        var item = entry.Item;
        switch (item.Kind)
        {
            case DockItemKind.App:
                if ((mods & ModifierKeys.Shift) != 0 || entry.Windows.Count == 0)
                {
                    bool admin = (mods & (ModifierKeys.Control | ModifierKeys.Shift)) == (ModifierKeys.Control | ModifierKeys.Shift);
                    if (AppLauncher.Launch(item, forceAdmin: admin)) StartBounce(entry);
                    return;
                }
                ActivateRunning(entry);
                return;

            case DockItemKind.Stack:
                ToggleStack(entry);
                return;

            case DockItemKind.Widget:
                OnWidgetClicked(entry);
                return;
        }
    }

    private void ActivateRunning(DockEntry entry)
    {
        var fg = _tracker.ForegroundWindow;
        var wins = entry.Windows;
        var active = wins.FirstOrDefault(w => w.Handle == fg);

        if (wins.Count == 1)
        {
            var w = wins[0];
            if (active != null && !w.IsMinimized && _settings.ClickActiveToMinimize) WindowTracker.Minimize(w);
            else WindowTracker.Activate(w);
            return;
        }

        switch (_settings.MultiWindowClick)
        {
            case MultiWindowClick.ShowList:
                ShowWindowListMenu(entry);
                break;
            case MultiWindowClick.MinimizeAll:
                if (active != null) foreach (var w in wins) WindowTracker.Minimize(w);
                else foreach (var w in wins.AsEnumerable().Reverse()) WindowTracker.Activate(w);
                break;
            default:
                CycleWindows(entry, 1);
                break;
        }
        _tracker.Refresh();
    }

    private void CycleWindows(DockEntry entry, int direction)
    {
        var wins = entry.Windows;
        if (wins.Count == 0) return;
        int idx = wins.FindIndex(w => w.Handle == _tracker.ForegroundWindow);
        // EnumWindows returns z-order, so index 0 is the most recently used window.
        int next = idx < 0 ? 0 : ((idx + direction) % wins.Count + wins.Count) % wins.Count;
        WindowTracker.Activate(wins[next]);
    }

    private void OnWidgetClicked(DockEntry entry)
    {
        switch (entry.Item.Widget)
        {
            case WidgetKind.Clock: OpenClockTarget(entry.Item.ClockClick); break;
            case WidgetKind.CpuTemp:
            case WidgetKind.GpuTemp:
            case WidgetKind.MemoryTemp: ShowContextMenu(entry); break;
            case WidgetKind.Network: AppLauncher.Open("ms-settings:network-status"); break;
            case WidgetKind.Snip: StartSnip(); break;
            case WidgetKind.KillSwitch: ToggleKillSwitch(entry.Item); break;
            case WidgetKind.Cpu:
            case WidgetKind.Gpu:
            case WidgetKind.CpuCombo:
            case WidgetKind.GpuCombo:
            case WidgetKind.MemoryCombo:
            case WidgetKind.Memory: AppLauncher.Open("taskmgr.exe"); break;
            case WidgetKind.RecycleBin: RecycleBin.Open(); break;
            case WidgetKind.Power: ShowContextMenu(entry); break;
            case WidgetKind.ShowDesktop: PowerActions.ShowDesktop(); break;
            case WidgetKind.Battery: AppLauncher.Open("ms-settings:batterysaver"); break;
        }
    }

    public static void OpenClockTarget(ClockClick target)
    {
        switch (target)
        {
            case ClockClick.OutlookCalendar: AppLauncher.Open("outlookcal:"); break;
            case ClockClick.ClockApp: AppLauncher.Open("ms-clock:"); break;
            default: ShowCalendarFlyout(); break;
        }
    }

    /// <summary>
    /// Opens the taskbar calendar. Windows 11: Win+N ("notification center and calendar", Microsoft's
    /// shortcut list). Windows 10: Win+Alt+D (date/time flyout). The Windows key is an extended key and
    /// must be sent with KEYEVENTF_EXTENDEDKEY or some builds ignore the combination.
    /// </summary>
    private static void ShowCalendarFlyout()
    {
        const byte VK_MENU = 0x12, VK_D = 0x44, VK_N = 0x4E;
        if (SystemTheme.IsWindows11) SendWinCombo(VK_N);
        else SendWinCombo(VK_MENU, VK_D);
    }

    /// <summary>Starts a screen snip with Win+Shift+S, the standard snipping shortcut on Windows 10 and 11.</summary>
    public static void StartSnip()
    {
        const byte VK_SHIFT = 0x10, VK_S = 0x53;
        SendWinCombo(VK_SHIFT, VK_S);
    }

    // ---------------------------------------------------------------- network kill switch

    private bool _adapterRefreshRunning;

    private void RefreshAdapters()
    {
        if (_adapterRefreshRunning) return;
        _adapterRefreshRunning = true;
        System.Threading.Tasks.Task.Run(NetworkKillSwitch.ListPhysical).ContinueWith(t =>
        {
            Dispatcher.BeginInvoke(() =>
            {
                _adapterRefreshRunning = false;
                if (t.IsCompletedSuccessfully) _widgetState.Adapters = t.Result;
                _surface.InvalidateVisual();
            });
        });
    }

    /// <summary>
    /// Cut: disable the enabled physical Ethernet (and optionally Wi-Fi) adapters and remember them.
    /// Restore: re-enable exactly the remembered adapters, never ones the user had disabled themselves.
    /// </summary>
    private async void ToggleKillSwitch(DockItem item)
    {
        if (_widgetState.KillSwitchBusy) return;
        _widgetState.KillSwitchBusy = true;
        _surface.InvalidateVisual();
        try
        {
            if (item.KillSwitchDisabled is { Count: > 0 } killed)
            {
                if ((await NetworkKillSwitch.SetEnabledAsync(killed, enable: true)).ok)
                {
                    item.KillSwitchDisabled = null;
                    SaveAndRebuild();
                }
            }
            else
            {
                var adapters = await System.Threading.Tasks.Task.Run(NetworkKillSwitch.ListPhysical);
                var targets = adapters.Where(a => !a.Disabled && (!a.IsWifi || item.KillSwitchWifi)).Select(a => a.Name).ToList();
                if (targets.Count == 0)
                {
                    MessageBox.Show("No enabled Ethernet" + (item.KillSwitchWifi ? " or Wi-Fi" : "") + " adapters were found to disable.", "WinDock");
                    return;
                }
                var (ok, switched) = await NetworkKillSwitch.SetEnabledAsync(targets, enable: false);
                if (ok && switched.Count > 0)
                {
                    item.KillSwitchDisabled = switched;
                    SaveAndRebuild();
                }
                else if (ok)
                    MessageBox.Show("None of the adapters could be disabled safely. See the log for details.", "WinDock");
            }
        }
        finally
        {
            _widgetState.KillSwitchBusy = false;
            _widgetState.Adapters = null; // re-read now
            RefreshAdapters();
        }
    }

    public static void OpenSnippingTool()
    {
        // Snipping Tool's package app ID on Windows 10/11; snippingtool.exe as a fallback.
        if (!Elevation.ShellExecuteUnelevated("explorer.exe", @"shell:AppsFolder\Microsoft.ScreenSketch_8wekyb3d8bbwe!App", null))
            AppLauncher.Open(@"shell:AppsFolder\Microsoft.ScreenSketch_8wekyb3d8bbwe!App");
    }

    /// <summary>
    /// Presses Win + the given keys and releases them in reverse order. The Windows key is an extended
    /// key and must be sent with KEYEVENTF_EXTENDEDKEY, or some builds ignore the combination.
    /// </summary>
    private static void SendWinCombo(params byte[] keys)
    {
        const byte VK_LWIN = 0x5B;
        const uint EXT = 0x1, KEYUP = 0x2;
        NativeMethods.keybd_event(VK_LWIN, 0x5B, EXT, UIntPtr.Zero);
        foreach (var k in keys) NativeMethods.keybd_event(k, 0, 0, UIntPtr.Zero);
        for (int i = keys.Length - 1; i >= 0; i--) NativeMethods.keybd_event(keys[i], 0, KEYUP, UIntPtr.Zero);
        NativeMethods.keybd_event(VK_LWIN, 0x5B, EXT | KEYUP, UIntPtr.Zero);
    }

    // ---------------------------------------------------------------- reorder drag

    private void UpdateReorder(double u)
    {
        if (_dragEntry == null || IsRemoveDrag()) return;
        var items = _settings.Items;
        int from = items.IndexOf(_dragEntry.Item);
        if (from < 0) return;

        // Count pinned entries (excluding the dragged one) whose centre is left of the cursor.
        int to = 0;
        foreach (var e in _entries)
        {
            if (!e.IsPinned || e == _dragEntry) continue;
            if (u > e.CurStart + e.CurLength / 2) to++;
        }
        if (to != from)
        {
            items.RemoveAt(from);
            items.Insert(Math.Clamp(to, 0, items.Count), _dragEntry.Item);
            RebuildEntries();
        }
    }

    private bool IsRemoveDrag() => _dragEntry != null && _crossTarget == null && _mouseV > EdgeGap + ShelfThickness + IconSize * 1.3;

    // ---------------------------------------------------------------- drag between docks

    private DockWindow? _crossTarget;

    /// <summary>While dragging a pinned item, finds another dock under the cursor and shows its drop marker.</summary>
    private void UpdateCrossDockTarget()
    {
        NativeMethods.GetCursorPos(out var pt);
        DockWindow? target = null;
        foreach (var d in App.Instance.Docks)
            if (d != this && d.IsScreenPointOverDock(pt.X, pt.Y)) { target = d; break; }

        if (target != _crossTarget) _crossTarget?.ClearCrossDockPreview();
        _crossTarget = target;
        _crossTarget?.ShowCrossDockPreview(pt.X, pt.Y);
    }

    /// <summary>True if a screen point is over this dock's shelf (or just above it).</summary>
    public bool IsScreenPointOverDock(int x, int y)
    {
        if (!IsVisible || _hideProgress > 0.5) return false; // auto-hidden: its edge reveal brings it out first
        if (!_windowRectPx.Contains(x, y)) return false;
        var (u, v) = ScreenToUV(x, y);
        return u >= _restSpanStart - IconSize && u <= _restSpanEnd + IconSize && v >= -1 && v <= EdgeGap + ShelfThickness + IconSize;
    }

    public void ShowCrossDockPreview(int x, int y)
    {
        var (u, v) = ScreenToUV(x, y);
        _externalDragActive = true;
        _hovering = true;
        _mouseU = u;
        _mouseV = v;
        (_, _dropIndex) = DropTargetAt(u, hasFiles: false);
        _dropTarget = null;
        RequestFrame();
    }

    public void ClearCrossDockPreview() => EndExternalDrag();

    /// <summary>Receives an item dragged from another dock and inserts it where it was dropped.</summary>
    public void AcceptCrossDockItem(DockItem item, int x, int y)
    {
        var (u, _) = ScreenToUV(x, y);
        var (_, index) = DropTargetAt(u, hasFiles: false);
        _settings.Items.Insert(Math.Clamp(index, 0, _settings.Items.Count), item);
        EndExternalDrag();
        SaveAndRebuild();
    }

    private void FinishDrag()
    {
        if (_dragEntry == null) return;
        if (_crossTarget != null && !_crossTarget.Settings.LockItems)
        {
            NativeMethods.GetCursorPos(out var pt);
            var item = _dragEntry.Item;
            _settings.Items.Remove(item);
            _crossTarget.AcceptCrossDockItem(item, pt.X, pt.Y);
            _crossTarget = null;
            _dragEntry = null;
            SaveAndRebuild();
            return;
        }
        _crossTarget?.ClearCrossDockPreview();
        _crossTarget = null;
        if (IsRemoveDrag())
        {
            StartPoof(_dragEntry.IconRect, _dragEntry.Icon);
            _settings.Items.Remove(_dragEntry.Item);
        }
        _dragEntry = null;
        SaveAndRebuild();
    }

    public void SaveAndRebuild()
    {
        try { _settings.Save(); } catch (Exception ex) { Log.Write("Save failed: " + ex.Message); }
        RebuildEntries();
        RequestFrame();
    }

    // ---------------------------------------------------------------- Explorer drag & drop

    private void OnExternalDragOver(object sender, DragEventArgs e)
    {
        if (!ShellDrop.HasShellData(e.Data))
        {
            e.Effects = DragDropEffects.None;
            e.Handled = true;
            return;
        }
        _externalDragActive = true;
        var (u, v) = CursorUV();
        _mouseU = u;
        _mouseV = v;
        _hovering = true;

        (_dropTarget, _dropIndex) = DropTargetAt(u, e.Data.GetDataPresent(DataFormats.FileDrop));

        e.Effects = _dropTarget != null ? DragDropEffects.Copy : _settings.LockItems ? DragDropEffects.None : DragDropEffects.Link;
        e.Handled = true;
        RequestFrame();
    }

    private void OnExternalDrop(object sender, DragEventArgs e)
    {
        try
        {
            HandleDroppedItems(ShellDrop.Read(e.Data), _dropTarget, _dropIndex);
        }
        finally
        {
            EndExternalDrag();
            e.Handled = true;
        }
    }

    /// <summary>
    /// Shared by the OLE drop (normal rights) and WM_DROPFILES (admin mode) paths: open the files with
    /// <paramref name="openWith"/>, or pin them at <paramref name="index"/>.
    /// </summary>
    private void HandleDroppedItems(List<ShellDropItem> dropped, DockEntry? openWith, int index)
    {
        if (dropped.Count == 0) return;
        if (openWith != null)
        {
            var files = dropped.Where(d => d.IsFileSystem).Select(d => d.Target).ToArray();
            if (files.Length > 0) AppLauncher.OpenWith(openWith.Item, files);
            StartBounce(openWith);
            return;
        }
        if (_settings.LockItems) return;

        index = Math.Clamp(index < 0 ? _settings.Items.Count : index, 0, _settings.Items.Count);
        foreach (var d in dropped)
        {
            DockItem item;
            if (!d.IsFileSystem)
                item = new DockItem { Kind = DockItemKind.App, Target = d.Target, Label = d.DisplayName }; // This PC, Control Panel, Store apps…
            else if (Directory.Exists(d.Target))
                item = DockItem.Stack(d.Target);
            else
                item = CreateAppItem(d.Target);
            _settings.Items.Insert(index++, item);
        }
        SaveAndRebuild();
    }

    /// <summary>Where a drop at <paramref name="u"/> lands: an app to open files with, or an insertion index among pinned items.</summary>
    private (DockEntry? openWith, int index) DropTargetAt(double u, bool hasFiles)
    {
        DockEntry? openWith = null;
        var hit = HitTest(u);
        if (hasFiles && hit != null && hit.Item.Kind == DockItemKind.App && !ShellDrop.IsVirtualTarget(hit.Item.Target))
        {
            // Middle 60% of an app icon = "open with"; edges = insert.
            double rel = (u - hit.CurStart) / Math.Max(1, hit.CurLength);
            if (rel > 0.2 && rel < 0.8) openWith = hit;
        }
        int index = 0;
        foreach (var en in _entries)
        {
            if (!en.IsPinned) break;
            if (u > en.CurStart + en.CurLength / 2) index++;
        }
        return (openWith, index);
    }

    // ---------------------------------------------------------------- admin mode: legacy file drop

    /// <summary>
    /// Windows blocks OLE drag-and-drop from Explorer (normal rights) into an elevated window. The older
    /// WM_DROPFILES mechanism still works if the window accepts files and its message filter lets
    /// WM_DROPFILES, WM_COPYDATA and WM_COPYGLOBALDATA through. The OLE target is revoked so Explorer
    /// falls back to it. There's no drag-over feedback this way: the item lands where it's released.
    /// </summary>
    private void EnableElevatedFileDrop()
    {
        if (!Elevation.IsElevated || _hwnd == IntPtr.Zero) return;
        foreach (var msg in new[] { NativeMethods.WM_DROPFILES, NativeMethods.WM_COPYDATA, NativeMethods.WM_COPYGLOBALDATA })
            NativeMethods.ChangeWindowMessageFilterEx(_hwnd, msg, NativeMethods.MSGFLT_ALLOW, IntPtr.Zero);
        _surface.AllowDrop = false;
        NativeMethods.RevokeDragDrop(_hwnd);
        NativeMethods.DragAcceptFiles(_hwnd, true);
    }

    private void OnWmDropFiles(IntPtr hDrop)
    {
        try
        {
            uint count = NativeMethods.DragQueryFile(hDrop, 0xFFFFFFFF, null, 0);
            var dropped = new List<ShellDropItem>();
            for (uint i = 0; i < count; i++)
            {
                uint len = NativeMethods.DragQueryFile(hDrop, i, null, 0);
                var sb = new System.Text.StringBuilder((int)len + 1);
                NativeMethods.DragQueryFile(hDrop, i, sb, (uint)sb.Capacity);
                var f = sb.ToString();
                // WM_DROPFILES is let through from normal-rights processes, so any of them can send one: only take real paths.
                if (f.IndexOf('"') >= 0 || !(File.Exists(f) || Directory.Exists(f))) continue;
                dropped.Add(new ShellDropItem(f, Path.GetFileNameWithoutExtension(f.TrimEnd('\\')), true));
            }
            NativeMethods.DragQueryPoint(hDrop, out var pt);
            NativeMethods.ClientToScreen(_hwnd, ref pt);
            var (u, _) = ScreenToUV(pt.X, pt.Y);
            var (openWith, index) = DropTargetAt(u, hasFiles: true);
            HandleDroppedItems(dropped, openWith, index);
        }
        catch (Exception ex)
        {
            Log.Write("File drop failed: " + ex.Message);
        }
        finally
        {
            NativeMethods.DragFinish(hDrop);
        }
    }

    private void EndExternalDrag()
    {
        _externalDragActive = false;
        _dropTarget = null;
        _dropIndex = -1;
        RequestFrame();
    }

    /// <summary>Builds an app item; for shortcuts, keeps the .lnk as the target so its arguments/icon still apply.</summary>
    public static DockItem CreateAppItem(string path)
    {
        var item = DockItem.App(path);
        if (path.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase))
            item.Label = Path.GetFileNameWithoutExtension(path);
        else if (path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                var desc = System.Diagnostics.FileVersionInfo.GetVersionInfo(path).FileDescription;
                if (!string.IsNullOrWhiteSpace(desc) && desc.Length <= 40) item.Label = desc.Trim();
            }
            catch
            {
                // Keep the filename.
            }
        }
        return item;
    }

    // ---------------------------------------------------------------- live window previews

    private void UpdatePreviewHover(bool inZone)
    {
        if (!_settings.ShowWindowPreviews || _dragEntry != null || _menuOpenCount > 0 || _openStack != null || _externalDragActive)
        {
            if (_preview.IsShowing) _preview.HidePreviews();
            _previewCandidate = null;
            return;
        }

        NativeMethods.GetCursorPos(out var pt);
        bool overPreview = _preview.IsShowing && _preview.ContainsScreenPoint(pt.X, pt.Y);
        int hi = inZone ? HoveredIndex() : -1;
        var hovered = hi >= 0 ? _entries[hi] : null;
        if (hovered != null && !hovered.IsRunning) hovered = null;

        if (overPreview)
        {
            _previewLeftAt = -1;
            return;
        }

        if (hovered != _previewCandidate)
        {
            _previewCandidate = hovered;
            _previewCandidateSince = Now;
            if (hovered != null && _preview.IsShowing)
                ShowPreviewFor(hovered); // switch immediately when already open
        }

        if (hovered == null)
        {
            if (_preview.IsShowing)
            {
                if (_previewLeftAt < 0) _previewLeftAt = Now;
                else if (Now - _previewLeftAt > 0.35) _preview.HidePreviews();
            }
            return;
        }

        _previewLeftAt = -1;
        if (!_preview.IsShowing && (Now - _previewCandidateSince) * 1000 >= _settings.PreviewDelayMs)
            ShowPreviewFor(hovered);
        else if (_preview.IsShowing && _preview.Owner_ == hovered && !_preview.SameWindows(hovered.Windows))
            ShowPreviewFor(hovered);
    }

    private void ShowPreviewFor(DockEntry entry)
    {
        var anchor = ToScreen(entry.IconRect);
        _preview.ShowPreviews(entry, entry.Windows, anchor, _settings.Edge, _monitor, _theme,
            onActivate: w =>
            {
                WindowTracker.Activate(w);
                _preview.HidePreviews();
            },
            onClose: w =>
            {
                WindowTracker.Close(w);
                Dispatcher.BeginInvoke(() => { _tracker.Refresh(); }, System.Windows.Threading.DispatcherPriority.Background);
            });
        RequestFrame();
    }
}
