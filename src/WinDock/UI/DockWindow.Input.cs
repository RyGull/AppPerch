using System;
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
                UpdateReorder(u);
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

    private bool IsRemoveDrag() => _dragEntry != null && _mouseV > EdgeGap + ShelfThickness + IconSize * 1.3;

    private void FinishDrag()
    {
        if (_dragEntry == null) return;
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

        _dropTarget = null;
        var hit = HitTest(u);
        bool hasFiles = e.Data.GetDataPresent(DataFormats.FileDrop);
        if (hasFiles && hit != null && hit.Item.Kind == DockItemKind.App && !ShellDrop.IsVirtualTarget(hit.Item.Target))
        {
            // Middle 60% of an app icon = "open with"; edges = insert.
            double rel = (u - hit.CurStart) / Math.Max(1, hit.CurLength);
            if (rel > 0.2 && rel < 0.8) _dropTarget = hit;
        }

        _dropIndex = 0;
        foreach (var en in _entries)
        {
            if (!en.IsPinned) break;
            if (u > en.CurStart + en.CurLength / 2) _dropIndex++;
        }

        e.Effects = _dropTarget != null ? DragDropEffects.Copy : _settings.LockItems ? DragDropEffects.None : DragDropEffects.Link;
        e.Handled = true;
        RequestFrame();
    }

    private void OnExternalDrop(object sender, DragEventArgs e)
    {
        try
        {
            var dropped = ShellDrop.Read(e.Data);
            if (dropped.Count == 0) return;
            if (_dropTarget != null)
            {
                var files = dropped.Where(d => d.IsFileSystem).Select(d => d.Target).ToArray();
                if (files.Length > 0) AppLauncher.OpenWith(_dropTarget.Item, files);
                StartBounce(_dropTarget);
                return;
            }
            if (_settings.LockItems) return;

            int index = Math.Clamp(_dropIndex, 0, _settings.Items.Count);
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
        finally
        {
            EndExternalDrag();
            e.Handled = true;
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
