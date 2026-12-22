using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using AppPerch.Models;
using AppPerch.Native;
using AppPerch.Services;

namespace AppPerch.UI;

/// <summary>
/// Settings UI, one window for every dock: the picker at the top chooses which dock the tabs edit.
/// App-wide options (start at sign-in, sensors) show whichever dock is picked. Every change applies live
/// (debounced) and is saved immediately.
/// </summary>
public sealed class SettingsWindow : Window
{
    private DockSettings _s = null!;
    private DockWindow _dock = null!;
    private readonly DispatcherTimer _applyTimer;
    private readonly TabControl _tabs = new();
    private readonly ComboBox _dockPicker = new() { MinWidth = 260, Margin = new Thickness(8, 0, 8, 0), VerticalContentAlignment = VerticalAlignment.Center };
    private readonly Button _removeDock;
    private bool _pickerLoading;

    /// <summary>Timers started by the current dock's pages; stopped when another dock is shown.</summary>
    private readonly List<DispatcherTimer> _pageTimers = new();
    private ListBox? _itemList;
    private StackPanel? _itemTools;
    private TextBlock? _itemsLockedNote;
    private ContentControl? _itemEditor;
    private ContentControl? _themeEditorHost;
    private ComboBox? _themeCombo;
    private bool _loading;

    private static readonly Brush Subtle = new SolidColorBrush(Color.FromArgb(0x99, 0x80, 0x80, 0x80));

    public SettingsWindow(DockWindow dock)
    {
        Title = "AppPerch Settings";
        Width = 820;
        Height = 680;
        MinWidth = 640;
        MinHeight = 480;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI");
        FontSize = 13;

        _applyTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(160) };
        _applyTimer.Tick += (_, _) => SaveNow();

        _dockPicker.SelectionChanged += (_, _) =>
        {
            if (!_pickerLoading && _dockPicker.SelectedItem is ComboBoxItem { Tag: DockWindow d }) ShowDock(d);
        };
        _removeDock = Btn("Remove dock", () => App.Instance.RemoveDock(_dock));
        var bar = new DockPanel { Margin = new Thickness(0, 0, 0, 8), LastChildFill = false };
        var label = new TextBlock { Text = "Dock", VerticalAlignment = VerticalAlignment.Center, FontWeight = FontWeights.SemiBold };
        var add = Btn("New dock", () => App.Instance.AddDock(null, _s.MonitorIndex));
        foreach (var el in new UIElement[] { label, _dockPicker, add, _removeDock })
        {
            DockPanel.SetDock(el, System.Windows.Controls.Dock.Left);
            bar.Children.Add(el);
        }
        DockPanel.SetDock(bar, System.Windows.Controls.Dock.Top);

        _tabs.Padding = new Thickness(0);
        var root = new DockPanel();
        root.Children.Add(bar);
        root.Children.Add(_tabs);
        Content = new Border { Padding = new Thickness(10), Child = root };

        ShowDock(dock);
        SourceInitialized += (_, _) => ApplyWindowChrome();
        Activated += (_, _) => UpdateItemsLock(); // the lock may have been toggled from the dock's menu
        Closed += (_, _) =>
        {
            SaveNow();
            StopPageTimers();
        };
    }

    /// <summary>The dock the tabs are editing.</summary>
    public DockWindow CurrentDock => _dock;

    /// <summary>Shows another dock's settings (saving any pending change first). Keeps the selected tab.</summary>
    public void ShowDock(DockWindow dock, bool force = false)
    {
        if (!force && _dock == dock && _tabs.Items.Count > 0)
        {
            RefreshDockPicker();
            return;
        }
        SaveNow();
        StopPageTimers();
        int tab = Math.Max(0, _tabs.SelectedIndex);
        _dock = dock;
        _s = dock.Settings;

        _tabs.Items.Clear();
        _tabs.Items.Add(Tab("General", BuildGeneral()));
        _tabs.Items.Add(Tab("Behavior", BuildBehavior()));
        _tabs.Items.Add(Tab("Appearance", BuildAppearance()));
        _tabs.Items.Add(Tab("Items", BuildItems()));
        _tabs.Items.Add(Tab("Widgets", BuildWidgets()));
        _tabs.Items.Add(Tab("About", BuildAbout()));
        _tabs.SelectedIndex = Math.Min(tab, _tabs.Items.Count - 1);
        RefreshDockPicker();
    }

    /// <summary>Docks were added, removed or replaced: refresh the picker, and move off a dock that's gone.</summary>
    public void OnDocksChanged()
    {
        var docks = App.Instance.Docks;
        if (!docks.Contains(_dock)) ShowDock(docks.First(d => d.Settings.IsPrimary), force: true);
        else if (_dock.Settings != _s) ShowDock(_dock, force: true); // settings object replaced (import)
        else RefreshDockPicker();
    }

    private void RefreshDockPicker()
    {
        _pickerLoading = true;
        _dockPicker.Items.Clear();
        var docks = App.Instance.Docks.OrderByDescending(d => d.Settings.IsPrimary).ToList();
        var names = docks.Select(d => d.Settings.DisplayName).ToList();
        for (int i = 0; i < docks.Count; i++)
        {
            // Two extra docks on the same edge and monitor would read the same: number them.
            string name = names.Count(n => n == names[i]) > 1 ? $"{names[i]} #{names.Take(i + 1).Count(n => n == names[i])}" : names[i];
            var item = new ComboBoxItem { Content = name, Tag = docks[i] };
            _dockPicker.Items.Add(item);
            if (docks[i] == _dock) _dockPicker.SelectedItem = item;
        }
        _removeDock.IsEnabled = !_s.IsPrimary;
        _removeDock.ToolTip = _s.IsPrimary ? "The main dock can't be removed." : null;
        _pickerLoading = false;
    }

    /// <summary>Saves and applies a pending change now instead of after the debounce.</summary>
    private void SaveNow()
    {
        if (!_applyTimer.IsEnabled) return;
        _applyTimer.Stop();
        try { _s.Save(); } catch (Exception ex) { Log.Write("Save failed: " + ex.Message); }
        _dock.ApplySettings();
        RefreshItemList(keepSelection: true);
        RefreshDockPicker(); // the edge or monitor may have changed the dock's name
    }

    private void StopPageTimers()
    {
        foreach (var t in _pageTimers) t.Stop();
        _pageTimers.Clear();
    }

    private void ApplyWindowChrome()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        bool light = SystemTheme.AppsUseLightTheme();
        int dark = light ? 0 : 1;
        NativeMethods.DwmSetWindowAttribute(hwnd, NativeMethods.DWMWA_USE_IMMERSIVE_DARK_MODE, ref dark, sizeof(int));
    }

    private void Changed()
    {
        if (_loading) return;
        _applyTimer.Stop();
        _applyTimer.Start();
    }

    // ---------------------------------------------------------------- control helpers

    private static TabItem Tab(string header, UIElement content) => new()
    {
        Header = new TextBlock { Text = header, Padding = new Thickness(10, 4, 10, 4) },
        Content = content,
    };

    private static ScrollViewer Page(params UIElement[] children)
    {
        var panel = new StackPanel { Margin = new Thickness(18, 12, 18, 18), MaxWidth = 700, HorizontalAlignment = HorizontalAlignment.Left };
        foreach (var c in children) panel.Children.Add(c);
        return new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    }

    private static TextBlock Header(string text) => new()
    {
        Text = text,
        FontSize = 16,
        FontWeight = FontWeights.SemiBold,
        Margin = new Thickness(0, 16, 0, 6),
    };

    private static TextBlock Note(string text) => new()
    {
        Text = text,
        Foreground = Subtle,
        TextWrapping = TextWrapping.Wrap,
        Margin = new Thickness(0, 0, 0, 8),
        FontSize = 12,
    };

    private static Grid Row(string label, UIElement control, string? tip = null)
    {
        var g = new Grid { Margin = new Thickness(0, 4, 0, 4) };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(230) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var l = new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap, ToolTip = tip };
        Grid.SetColumn(control, 1);
        g.Children.Add(l);
        g.Children.Add(control);
        return g;
    }

    private CheckBox Check(string label, Func<bool> get, Action<bool> set, string? tip = null)
    {
        var cb = new CheckBox { Content = label, IsChecked = get(), Margin = new Thickness(0, 5, 0, 5), ToolTip = tip };
        cb.Checked += (_, _) => { set(true); Changed(); };
        cb.Unchecked += (_, _) => { set(false); Changed(); };
        return cb;
    }

    private Grid SliderRow(string label, double min, double max, double step, Func<double> get, Action<double> set, string fmt = "0")
    {
        var value = new TextBlock { Width = 56, VerticalAlignment = VerticalAlignment.Center, TextAlignment = TextAlignment.Right };
        var slider = new Slider
        {
            Minimum = min,
            Maximum = max,
            Value = get(),
            TickFrequency = step,
            IsSnapToTickEnabled = true,
            VerticalAlignment = VerticalAlignment.Center,
        };
        value.Text = slider.Value.ToString(fmt);
        slider.ValueChanged += (_, e) =>
        {
            value.Text = e.NewValue.ToString(fmt);
            set(e.NewValue);
            Changed();
        };
        var dp = new DockPanel();
        DockPanel.SetDock(value, System.Windows.Controls.Dock.Right);
        dp.Children.Add(value);
        dp.Children.Add(slider);
        return Row(label, dp);
    }

    private static string Humanize(string s) => Regex.Replace(s, "(?<=[a-z])([A-Z])", " $1");

    private Grid EnumRow<T>(string label, Func<T> get, Action<T> set, Func<T, string>? name = null) where T : struct, Enum
    {
        var combo = new ComboBox { MinWidth = 220, HorizontalAlignment = HorizontalAlignment.Left };
        foreach (var v in Enum.GetValues<T>())
            combo.Items.Add(new ComboBoxItem { Content = name?.Invoke(v) ?? Humanize(v.ToString()), Tag = v });
        combo.SelectedItem = combo.Items.Cast<ComboBoxItem>().FirstOrDefault(i => i.Tag is T t && t.Equals(get()));
        combo.SelectionChanged += (_, _) =>
        {
            if (combo.SelectedItem is ComboBoxItem { Tag: T v })
            {
                set(v);
                Changed();
            }
        };
        return Row(label, combo);
    }

    private Grid TextRow(string label, Func<string?> get, Action<string> set, string? tip = null, Func<string?>? browse = null)
    {
        var tb = new TextBox { Text = get() ?? string.Empty, VerticalContentAlignment = VerticalAlignment.Center, Padding = new Thickness(4, 2, 4, 2) };
        tb.TextChanged += (_, _) =>
        {
            set(tb.Text);
            Changed();
        };
        if (browse == null) return Row(label, tb, tip);

        var btn = new Button { Content = "Browse…", Margin = new Thickness(6, 0, 0, 0), Padding = new Thickness(10, 2, 10, 2) };
        btn.Click += (_, _) =>
        {
            var r = browse();
            if (r != null) tb.Text = r;
        };
        var dp = new DockPanel();
        DockPanel.SetDock(btn, System.Windows.Controls.Dock.Right);
        dp.Children.Add(btn);
        dp.Children.Add(tb);
        return Row(label, dp, tip);
    }

    private static Button Btn(string text, Action click)
    {
        var b = new Button { Content = text, Padding = new Thickness(12, 4, 12, 4), Margin = new Thickness(0, 4, 8, 4) };
        b.Click += (_, _) => click();
        return b;
    }

    private static WrapPanel Buttons(params Button[] buttons)
    {
        var w = new WrapPanel();
        foreach (var b in buttons) w.Children.Add(b);
        return w;
    }

    // ---------------------------------------------------------------- General

    private UIElement BuildGeneral()
    {
        var monitors = new ComboBox { MinWidth = 320, HorizontalAlignment = HorizontalAlignment.Left };
        monitors.Items.Add(new ComboBoxItem { Content = "Primary monitor", Tag = -1 });
        var all = Monitors.GetAll();
        for (int i = 0; i < all.Count; i++) monitors.Items.Add(new ComboBoxItem { Content = $"{i + 1}: {all[i]}", Tag = i });
        monitors.SelectedItem = monitors.Items.Cast<ComboBoxItem>().FirstOrDefault(i => (int)i.Tag == _s.MonitorIndex) ?? monitors.Items[0];
        monitors.SelectionChanged += (_, _) =>
        {
            if (monitors.SelectedItem is ComboBoxItem { Tag: int idx })
            {
                _s.MonitorIndex = idx;
                Changed();
            }
        };

        return Page(
            Header("Startup"),
            Check("Start AppPerch when I sign in", () => App.Instance.Settings.StartWithWindows, v =>
            {
                App.Instance.Settings.StartWithWindows = v;
                App.Instance.Settings.Save();
                StartupService.Apply(v);
            }),
            Header("Position"),
            Row("Monitor", monitors),
            EnumRow("Screen edge", () => _s.Edge, v => _s.Edge = v),
            SliderRow("Offset from centre (%)", -50, 50, 1, () => _s.CenterOffsetPercent, v => _s.CenterOffsetPercent = v),
            SliderRow("Gap from screen edge", 0, 60, 1, () => _s.EdgeMargin, v => _s.EdgeMargin = v),
            EnumRow("Window layer", () => _s.Layer, v => _s.Layer = v, v => v switch
            {
                DockLayer.Topmost => "Always on top",
                DockLayer.Normal => "Normal",
                _ => "On the desktop (behind windows)",
            }),
            Check("Bring the dock to the front while hovering it", () => _s.RaiseOnHover, v => _s.RaiseOnHover = v,
                "With \"Normal\" or \"On the desktop\" layers: hovering lifts the dock above other windows until the cursor leaves."),
            EnumRow("Bring to front when", () => _s.RaiseTrigger, v => _s.RaiseTrigger = v, v => v switch
            {
                RaiseTrigger.ScreenEdge => "Mouse touches the screen edge by the dock",
                _ => "Mouse is anywhere over the dock",
            }),
            SliderRow("Bring-to-front delay (ms)", 0, 3000, 50, () => _s.RaiseDelayMs, v => _s.RaiseDelayMs = (int)v),
            Note("How long the cursor has to rest on the dock before it comes to the front. Moving off the dock resets it."),
            Header("Keyboard"),
            TextRow("Show / hide hotkey", () => _s.ToggleHotkey, v => _s.ToggleHotkey = v,
                "e.g. Ctrl+Alt+D, Win+Shift+Space. Leave empty to disable."),
            Note("Combine Ctrl, Alt, Shift or Win with a key. If another app already uses the combination it is ignored (see the log)."),
            Header("Items"),
            Check("Lock items (prevent dragging, adding and removing)", () => _s.LockItems, v => { _s.LockItems = v; UpdateItemsLock(); }),
            Header("Backup"),
            Buttons(
                Btn("Export all docks…", ExportSettings),
                Btn("Import…", ImportSettings),
                Btn("Reset this dock to defaults", ResetSettings),
                Btn("Open data folder", () => AppLauncher.Open(DockSettings.DataDirectory))),
            Note("Export saves every dock, with its items and settings, and the custom themes they use, in one file. " +
                 "Importing it replaces all docks. A single dock's settings file (settings.json or docks\\*.json) replaces the dock picked above. " +
                 "Custom icon images aren't included."));
    }

    private void ExportSettings()
    {
        SaveNow();
        var dlg = new SaveFileDialog { Filter = "AppPerch backup (*.json)|*.json", FileName = $"appperch-backup-{DateTime.Now:yyyy-MM-dd}.json" };
        if (dlg.ShowDialog(this) != true) return;
        try
        {
            DockBackup.Create(App.Instance.Docks.Select(d => d.Settings), App.VersionString).Write(dlg.FileName);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, "Couldn't export:\n" + ex.Message, "AppPerch", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void ImportSettings()
    {
        var dlg = new OpenFileDialog { Filter = "AppPerch backup or settings (*.json)|*.json" };
        if (dlg.ShowDialog(this) != true) return;
        try
        {
            SaveNow();
            var (backup, single) = DockBackup.Read(dlg.FileName);
            if (backup != null)
            {
                int now = App.Instance.Docks.Count, then = backup.Docks.Count;
                string msg = $"Replace all {now} dock{(now == 1 ? "" : "s")} with the {then} dock{(then == 1 ? "" : "s")} in this backup?";
                if (backup.Themes.Count > 0) msg += $"\n\nIts custom themes ({string.Join(", ", backup.Themes.Select(t => t.Name))}) are saved too, replacing themes with the same name.";
                if (MessageBox.Show(this, msg, "AppPerch", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
                if (!ReviewImport(backup.Docks)) return;
                App.Instance.ReplaceAllDocks(backup);
            }
            else
            {
                if (MessageBox.Show(this, $"This file holds a single dock's settings. Replace the {_s.DisplayName} with it?",
                        "AppPerch", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
                if (!ReviewImport(new[] { single! })) return;
                App.Instance.ReplaceSettings(_dock, single!);
                ShowDock(_dock, force: true);
            }
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, "Couldn't import:\n" + ex.Message, "AppPerch", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    /// <summary>
    /// Warns about network paths and run-as-administrator items in imported settings (see
    /// <see cref="ImportReview"/>). Returns false to cancel; "No" strips them before importing.
    /// </summary>
    private bool ReviewImport(IReadOnlyCollection<DockSettings> docks)
    {
        var question = ImportReview.Describe(ImportReview.Scan(docks));
        if (question == null) return true;
        switch (MessageBox.Show(this, question, "AppPerch – check before importing", MessageBoxButton.YesNoCancel, MessageBoxImage.Warning, MessageBoxResult.No))
        {
            case MessageBoxResult.Yes:
                return true;
            case MessageBoxResult.No:
                ImportReview.Strip(docks);
                return true;
            default:
                return false;
        }
    }

    private void ResetSettings()
    {
        if (MessageBox.Show(this, $"Reset the {_s.DisplayName}'s settings and items to defaults?", "AppPerch", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
            return;
        App.Instance.ReplaceSettings(_dock, _s.IsPrimary ? DockSettings.CreateDefault() : DockSettings.CreateExtraDock(_s.Edge, _s.MonitorIndex));
        ShowDock(_dock, force: true);
    }

    // ---------------------------------------------------------------- Behavior

    private UIElement BuildBehavior()
    {
        return Page(
            Header("Visibility"),
            EnumRow("Auto-hide", () => _s.AutoHide, v => _s.AutoHide = v, v => v switch
            {
                AutoHideMode.Never => "Always visible",
                AutoHideMode.AutoHide => "Auto-hide",
                AutoHideMode.Intelligent => "Hide when a window overlaps",
                _ => "Reserve screen space (like the taskbar)",
            }),
            SliderRow("Hide delay (ms)", 0, 3000, 50, () => _s.HideDelayMs, v => _s.HideDelayMs = (int)v),
            SliderRow("Show delay (ms)", 0, 1500, 25, () => _s.ShowDelayMs, v => _s.ShowDelayMs = (int)v),
            Check("Hide while a full-screen app is in front", () => _s.HideOnFullscreen, v => _s.HideOnFullscreen = v),
            Note("Over full-screen video, games and slideshows the dock stays hidden and the mouse won't bring it up. " +
                 "Press the show/hide hotkey (General → Keyboard) to show it until full screen ends."),
            Header("Running apps"),
            Check("Show running apps that aren't pinned", () => _s.ShowRunningApps, v => _s.ShowRunningApps = v),
            Check("Clicking the active app minimizes it", () => _s.ClickActiveToMinimize, v => _s.ClickActiveToMinimize = v),
            EnumRow("Clicking an app with several windows", () => _s.MultiWindowClick, v => _s.MultiWindowClick = v, v => v switch
            {
                MultiWindowClick.Cycle => "Cycle through windows",
                MultiWindowClick.ShowList => "Show a window list",
                _ => "Minimize / restore all",
            }),
            Check("Middle-click opens a new instance", () => _s.MiddleClickNewInstance, v => _s.MiddleClickNewInstance = v),
            Check("Mouse wheel over an app cycles its windows", () => _s.WheelCyclesWindows, v => _s.WheelCyclesWindows = v),
            Check("Show live window previews on hover", () => _s.ShowWindowPreviews, v => _s.ShowWindowPreviews = v),
            SliderRow("Preview delay (ms)", 100, 2000, 50, () => _s.PreviewDelayMs, v => _s.PreviewDelayMs = (int)v),
            EnumRow("When an app needs attention", () => _s.AttentionAlert, v => _s.AttentionAlert = v, v => v switch
            {
                AttentionAlert.Bounce => "Bounce, then highlight",
                AttentionAlert.Pulse => "Pulse, then highlight",
                AttentionAlert.HighlightOnly => "Highlight only",
                _ => "Do nothing",
            }),
            Note("Apps ask for attention by flashing their taskbar button, for example on a new chat message or an incoming call. " +
                 "The icon stays highlighted in orange until you switch to the app."),
            Header("Launching"),
            EnumRow("Launch animation", () => _s.LaunchAnimation, v => _s.LaunchAnimation = v),
            Note("Shift+click: new instance. Ctrl+Shift+click: run as administrator. Drop files onto an app to open them with it; drop files or folders between icons to pin them."));
    }

    // ---------------------------------------------------------------- Appearance

    private UIElement BuildAppearance()
    {
        _themeCombo = new ComboBox { MinWidth = 240, HorizontalAlignment = HorizontalAlignment.Left };
        FillThemeCombo();
        _themeCombo.SelectionChanged += (_, _) =>
        {
            if (_loading || _themeCombo.SelectedItem is not string name) return;
            _s.ThemeName = name;
            Changed();
            Dispatcher.BeginInvoke(RebuildThemeEditor, DispatcherPriority.Background);
        };

        _themeEditorHost = new ContentControl();
        RebuildThemeEditor();

        return Page(
            Header("Theme"),
            Row("Theme", _themeCombo),
            Check("Switch Fluent Light / Dark with Windows", () => _s.FollowSystemTheme, v => _s.FollowSystemTheme = v),
            Check("Use the Windows accent colour", () => _s.UseAccentColor, v => _s.UseAccentColor = v),
            Buttons(
                Btn("Open themes folder", () =>
                {
                    Directory.CreateDirectory(DockSettings.ThemesDirectory);
                    AppLauncher.Open(DockSettings.ThemesDirectory);
                }),
                Btn("Reload themes", () =>
                {
                    FillThemeCombo();
                    Changed();
                })),
            Header("Icons"),
            SliderRow("Icon size", 24, 128, 1, () => _s.IconSize, v => _s.IconSize = v),
            SliderRow("Spacing", 0, 32, 1, () => _s.IconSpacing, v => _s.IconSpacing = v),
            SliderRow("Dock opacity", 0.2, 1, 0.05, () => _s.Opacity, v => _s.Opacity = v, "0.00"),
            Check("Show labels on hover", () => _s.ShowLabels, v => _s.ShowLabels = v),
            Check("Show running indicators", () => _s.ShowIndicators, v => _s.ShowIndicators = v),
            Check("Show window-count badge", () => _s.ShowWindowCountBadge, v => _s.ShowWindowCountBadge = v),
            Header("Magnification"),
            EnumRow("Zoom curve", () => _s.Zoom, v => _s.Zoom = v, v => v switch
            {
                ZoomStyle.Smooth => "Smooth (cosine)",
                ZoomStyle.Parabolic => "Parabolic (sharper peak)",
                _ => "Off",
            }),
            SliderRow("Zoom amount", 1, 3, 0.05, () => _s.ZoomFactor, v => _s.ZoomFactor = v, "0.00×"),
            SliderRow("Zoom width (icons)", 1, 6, 0.25, () => _s.ZoomRange, v => _s.ZoomRange = v, "0.00"),
            SliderRow("Animation speed", 0.05, 1, 0.05, () => _s.AnimationSpeed, v => _s.AnimationSpeed = v, "0.00"),
            Check("Stretch the shelf while magnifying", () => _s.StretchShelfOnZoom, v => _s.StretchShelfOnZoom = v),
            Note("With Acrylic, Mica or Blur backgrounds a stretching shelf can trail the icons slightly; solid and gradient themes stretch smoothly."),
            Header("Theme editor"),
            Note("Editing a built-in theme saves a copy named \"<theme> (Custom)\" in the themes folder. Colours are #AARRGGBB or #RRGGBB; \"accent\" means the Windows accent colour."),
            _themeEditorHost);
    }

    private void FillThemeCombo()
    {
        if (_themeCombo == null) return;
        _loading = true;
        _themeCombo.Items.Clear();
        foreach (var t in DockTheme.LoadAll()) _themeCombo.Items.Add(t.Name);
        _themeCombo.SelectedItem = _themeCombo.Items.Cast<string>().FirstOrDefault(n => n.Equals(_s.ThemeName, StringComparison.OrdinalIgnoreCase));
        _loading = false;
    }

    private DockTheme _editTheme = DockTheme.BuiltIn[0];

    private void RebuildThemeEditor()
    {
        if (_themeEditorHost == null) return;
        var all = DockTheme.LoadAll();
        _editTheme = all.FirstOrDefault(t => t.Name.Equals(_s.ThemeName, StringComparison.OrdinalIgnoreCase)) ?? all[0];
        var t = _editTheme;

        var panel = new StackPanel();
        panel.Children.Add(ThemeEnum("Background material", () => t.Backdrop, v => t.Backdrop = v));
        panel.Children.Add(Note("Acrylic / Blur / Mica are drawn by Windows. Mica needs Windows 11 22H2+, otherwise it falls back to Acrylic."));
        panel.Children.Add(ThemeText("Background colour", () => t.BackgroundColor, v => t.BackgroundColor = v));
        panel.Children.Add(ThemeText("Gradient end colour", () => t.BackgroundColor2, v => t.BackgroundColor2 = v));
        panel.Children.Add(ThemeText("Border colour", () => t.BorderColor, v => t.BorderColor = v));
        panel.Children.Add(ThemeSlider("Border thickness", 0, 4, 0.5, () => t.BorderThickness, v => t.BorderThickness = v));
        panel.Children.Add(ThemeSlider("Corner radius", 0, 40, 1, () => t.CornerRadius, v => t.CornerRadius = v));
        panel.Children.Add(ThemeSlider("Padding", 2, 24, 1, () => t.Padding, v => t.Padding = v));
        panel.Children.Add(ThemeEnum("Running indicator", () => t.Indicator, v => t.Indicator = v));
        panel.Children.Add(ThemeText("Indicator colour", () => t.IndicatorColor, v => t.IndicatorColor = v));
        panel.Children.Add(ThemeText("Active indicator colour", () => t.ActiveIndicatorColor, v => t.ActiveIndicatorColor = v));
        panel.Children.Add(ThemeText("Label background", () => t.LabelBackground, v => t.LabelBackground = v));
        panel.Children.Add(ThemeText("Label text", () => t.LabelForeground, v => t.LabelForeground = v));
        panel.Children.Add(ThemeText("Separator colour", () => t.SeparatorColor, v => t.SeparatorColor = v));
        panel.Children.Add(ThemeText("Widget accent", () => t.WidgetAccent, v => t.WidgetAccent = v));
        panel.Children.Add(ThemeCheck("Dark theme (widget and popup colours)", () => t.IsDark, v => t.IsDark = v));
        panel.Children.Add(ThemeCheck("Top highlight line", () => t.TopHighlight, v => t.TopHighlight = v));
        panel.Children.Add(ThemeCheck("Icon shadow", () => t.IconShadow, v => t.IconShadow = v));
        panel.Children.Add(ThemeCheck("Reflection (bottom dock)", () => t.Reflection, v => t.Reflection = v));
        panel.Children.Add(ThemeSlider("Reflection opacity", 0, 1, 0.05, () => t.ReflectionOpacity, v => t.ReflectionOpacity = v, "0.00"));
        panel.Children.Add(Buttons(Btn("Save as new theme…", SaveThemeAs)));
        _themeEditorHost.Content = panel;
    }

    /// <summary>Persists theme edits; built-ins are forked into a "(Custom)" copy first.</summary>
    private void ThemeEdited()
    {
        if (DockTheme.BuiltIn.Any(b => b.Name.Equals(_editTheme.Name, StringComparison.OrdinalIgnoreCase)))
        {
            _editTheme.Name += " (Custom)";
            _s.ThemeName = _editTheme.Name;
            _editTheme.SaveToThemesFolder();
            FillThemeCombo();
        }
        else
        {
            _editTheme.SaveToThemesFolder();
        }
        Changed();
    }

    private Grid ThemeText(string label, Func<string> get, Action<string> set) =>
        TextRow(label, get, v =>
        {
            set(v);
            if (!_loading) ThemeEdited();
        });

    private Grid ThemeSlider(string label, double min, double max, double step, Func<double> get, Action<double> set, string fmt = "0.#") =>
        SliderRow(label, min, max, step, get, v =>
        {
            set(v);
            ThemeEdited();
        }, fmt);

    private Grid ThemeEnum<T>(string label, Func<T> get, Action<T> set) where T : struct, Enum =>
        EnumRow(label, get, v =>
        {
            set(v);
            ThemeEdited();
        });

    private CheckBox ThemeCheck(string label, Func<bool> get, Action<bool> set) =>
        Check(label, get, v =>
        {
            set(v);
            ThemeEdited();
        });

    private void SaveThemeAs()
    {
        var name = Prompt.Show(this, "Theme name", "Save theme as", _editTheme.Name.Replace(" (Custom)", "") + " 2");
        if (string.IsNullOrWhiteSpace(name)) return;
        var copy = _editTheme.Clone();
        copy.Name = name.Trim();
        copy.SaveToThemesFolder();
        _s.ThemeName = copy.Name;
        FillThemeCombo();
        RebuildThemeEditor();
        Changed();
    }

    // ---------------------------------------------------------------- Items

    private UIElement BuildItems()
    {
        _itemList = new ListBox { MinWidth = 250 };
        _itemList.SelectionChanged += (_, _) => ShowItemEditor();
        RefreshItemList(keepSelection: false);

        var widgetCombo = new ComboBox { MinWidth = 130, Margin = new Thickness(0, 4, 6, 4) };
        foreach (var k in Enum.GetValues<WidgetKind>()) widgetCombo.Items.Add(new ComboBoxItem { Content = DockItem.CreateWidget(k).DisplayName, Tag = k });
        widgetCombo.SelectedIndex = 0;

        var left = new DockPanel { Margin = new Thickness(12) };
        var tools = new StackPanel();
        _itemTools = tools;
        tools.Children.Add(Buttons(
            Btn("Installed app…", () => { _dock.AddFromInstalledApps(InsertIndex()); }),
            Btn("App file…", () => { _dock.AddApplication(InsertIndex()); RefreshItemList(true); }),
            Btn("Add stack…", () => { _dock.AddStack(InsertIndex()); RefreshItemList(true); }),
            Btn("Separator", () => InsertItem(new DockItem { Kind = DockItemKind.Separator }))));
        var widgetRow = new StackPanel { Orientation = Orientation.Horizontal };
        widgetRow.Children.Add(widgetCombo);
        widgetRow.Children.Add(Btn("Add widget", () =>
        {
            if (widgetCombo.SelectedItem is ComboBoxItem { Tag: WidgetKind k }) InsertItem(DockItem.CreateWidget(k));
        }));
        tools.Children.Add(widgetRow);
        tools.Children.Add(Buttons(
            Btn("▲ Up", () => MoveSelected(-1)),
            Btn("▼ Down", () => MoveSelected(1)),
            Btn("Remove", RemoveSelected)));
        DockPanel.SetDock(tools, System.Windows.Controls.Dock.Bottom);
        left.Children.Add(tools);
        _itemsLockedNote = Note("Items are locked. Turn off Lock items on the Behavior tab to add, move or remove them.");
        DockPanel.SetDock(_itemsLockedNote, System.Windows.Controls.Dock.Bottom);
        left.Children.Add(_itemsLockedNote);
        left.Children.Add(_itemList);
        UpdateItemsLock();

        _itemEditor = new ContentControl { Margin = new Thickness(12) };
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(300) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var editorScroll = new ScrollViewer { Content = _itemEditor, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        Grid.SetColumn(editorScroll, 1);
        grid.Children.Add(left);
        grid.Children.Add(editorScroll);
        return grid;
    }

    /// <summary>Greys out the add / move / remove buttons while the dock's items are locked. Item properties stay editable.</summary>
    private void UpdateItemsLock()
    {
        if (_itemTools != null) _itemTools.IsEnabled = !_s.LockItems;
        if (_itemsLockedNote != null) _itemsLockedNote.Visibility = _s.LockItems ? Visibility.Visible : Visibility.Collapsed;
    }

    private int InsertIndex() => _itemList?.SelectedIndex >= 0 ? _itemList.SelectedIndex + 1 : _s.Items.Count;

    private void InsertItem(DockItem item)
    {
        if (_s.LockItems) return;
        _s.Items.Insert(Math.Clamp(InsertIndex(), 0, _s.Items.Count), item);
        _dock.SaveAndRebuild();
        RefreshItemList(false);
        _itemList!.SelectedIndex = _s.Items.IndexOf(item);
    }

    private void MoveSelected(int delta)
    {
        if (_itemList == null || _s.LockItems) return;
        int i = _itemList.SelectedIndex, j = i + delta;
        if (i < 0 || j < 0 || j >= _s.Items.Count) return;
        (_s.Items[i], _s.Items[j]) = (_s.Items[j], _s.Items[i]);
        _dock.SaveAndRebuild();
        RefreshItemList(false);
        _itemList.SelectedIndex = j;
    }

    private void RemoveSelected()
    {
        if (_itemList == null || _itemList.SelectedIndex < 0 || _s.LockItems) return;
        int i = _itemList.SelectedIndex;
        _s.Items.RemoveAt(i);
        _dock.SaveAndRebuild();
        RefreshItemList(false);
        _itemList.SelectedIndex = Math.Min(i, _s.Items.Count - 1);
    }

    public void SelectTab(string header)
    {
        foreach (TabItem t in _tabs.Items)
            if (t.Header is TextBlock tb && tb.Text.Equals(header, StringComparison.OrdinalIgnoreCase))
                _tabs.SelectedItem = t;
    }

    // ---------------------------------------------------------------- Widgets / sensors

    private TextBlock? _sensorStatus;
    private Button? _installService, _removeService, _installDriver;
    private bool _sensorBusy;

    private UIElement BuildWidgets()
    {
        _sensorStatus = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 8) };
        _installService = Btn("Install sensor service…", InstallService);
        _removeService = Btn("Remove sensor service…", RemoveService);
        _installDriver = Btn("Install PawnIO sensor driver…", InstallDriver);
        UpdateSensorStatus();
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        timer.Tick += (_, _) => UpdateSensorStatus();
        timer.Start();
        _pageTimers.Add(timer);

        return Page(
            Header("Hardware sensors"),
            _sensorStatus,
            Buttons(_installService, _removeService, _installDriver),
            Note("CPU, GPU and memory temperatures need administrator rights to read, so they come from a small sensor " +
                 "service (AppPerchSensors.exe) installed in Program Files and started with Windows. AppPerch itself always " +
                 "runs with your normal rights. Installing, updating or removing the service asks for administrator permission once."),
            Note("CPU and memory temperatures also need the PawnIO driver, installed with winget (package namazso.PawnIO). " +
                 "GPU temperature works without it. Memory temperature needs DIMMs with a temperature sensor (mostly DDR5); " +
                 "most DDR4 modules don't have one."),
            Header("Units"),
            Check("Show temperatures in °F", () => _s.TemperatureFahrenheit, v => _s.TemperatureFahrenheit = v),
            Check("Show network speeds in bits (Mb/s, like internet plans and speed tests) instead of bytes (MB/s)", () => _s.NetworkBits, v => _s.NetworkBits = v),
            Header("Available widgets"),
            Note("Clock (with AM/PM), CPU / GPU / memory usage, CPU / GPU / memory temperature, combined usage + temperature " +
                 "widgets for CPU, GPU and memory, network up/down, Recycle Bin, power, show desktop and battery. Hover any " +
                 "stats widget for a detail card. Add them from the Items tab or right-click the dock → Dock → Add widget."));
    }

    private void UpdateSensorStatus()
    {
        if (_sensorStatus == null || _installService == null || _removeService == null || _installDriver == null) return;
        var sensors = _dock.Sensors;
        bool installed = SensorService.IsInstalled;
        bool outdated = installed && (sensors.Status == SensorStatus.Outdated
                                      || (sensors.HostVersion != null && sensors.HostVersion != App.VersionString));
        _installService.Content = !installed ? "Install sensor service…" : outdated ? "Update sensor service…" : "Sensor service installed";
        _installService.IsEnabled = !_sensorBusy && (!installed || outdated);
        _removeService.IsEnabled = !_sensorBusy && installed;

        bool pawn = SensorService.IsPawnIoInstalled();
        _installDriver.IsEnabled = !_sensorBusy && !pawn;
        _installDriver.Content = pawn ? "PawnIO driver installed" : "Install PawnIO sensor driver…";

        string version = sensors.HostVersion != null ? $" (service {sensors.HostVersion})" : "";
        _sensorStatus.Text = sensors.Status switch
        {
            SensorStatus.Running => $"Sensors running{version}. CPU {Fmt(sensors.CpuTemp)}, GPU {Fmt(sensors.GpuTemp)}, memory {Fmt(sensors.MemoryTemp)}.",
            SensorStatus.DriverMissing => $"Running without the PawnIO driver{version}: GPU {Fmt(sensors.GpuTemp)}; CPU and memory temperatures need PawnIO.",
            SensorStatus.NotInstalled => "The sensor service isn't installed.",
            SensorStatus.NotRunning => "The sensor service is installed but not running. AppPerch tries to start it every 30 seconds.",
            SensorStatus.Outdated => $"The sensor service{version} is from another AppPerch version. Update it to see temperatures.",
            SensorStatus.Starting => "Sensors starting…",
            SensorStatus.Failed => "Sensors failed: " + sensors.Error,
            _ => installed
                ? "Sensor service installed. Readings start when a temperature widget is on the dock."
                : "The sensor service isn't installed.",
        };
        if (sensors.Stalled != null && sensors.Status is SensorStatus.Starting or SensorStatus.Running or SensorStatus.DriverMissing or SensorStatus.Failed)
            _sensorStatus.Text += $" The service is stuck reading the {sensors.Stalled} hardware. Another hardware monitor " +
                                  "(such as HWiNFO, or a tool a Rainmeter skin reads from) or security software may be blocking it. " +
                                  $"Details: {AppPerch.Sensors.SensorProtocol.LogPath}";
        else if (sensors.Status == SensorStatus.Failed && SensorService.IsInstalled)
            _sensorStatus.Text += $" Details: {AppPerch.Sensors.SensorProtocol.LogPath}";
        if (outdated && sensors.Status != SensorStatus.Outdated)
            _sensorStatus.Text += $" AppPerch is {App.VersionString}: update the service to match.";
        string Fmt(double c) => Widgets.WidgetRenderer.FormatTemp(c, _s.TemperatureFahrenheit);
    }

    private async void InstallService()
    {
        _sensorBusy = true;
        UpdateSensorStatus();
        try
        {
            string? error = await SensorService.InstallAsync();
            if (!string.IsNullOrEmpty(error))
                MessageBox.Show(this, error, "AppPerch", MessageBoxButton.OK, MessageBoxImage.Warning);
            _dock.Sensors.Restart();
        }
        finally
        {
            _sensorBusy = false;
            UpdateSensorStatus();
        }
    }

    private async void RemoveService()
    {
        if (MessageBox.Show(this, "Remove the sensor service? Temperature widgets will show no readings until it's installed again.",
                "AppPerch", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        _sensorBusy = true;
        UpdateSensorStatus();
        try
        {
            string? error = await SensorService.UninstallAsync();
            if (!string.IsNullOrEmpty(error))
                MessageBox.Show(this, error, "AppPerch", MessageBoxButton.OK, MessageBoxImage.Warning);
            _dock.Sensors.Restart();
        }
        finally
        {
            _sensorBusy = false;
            UpdateSensorStatus();
        }
    }

    private async void InstallDriver()
    {
        _sensorBusy = true;
        UpdateSensorStatus();
        try
        {
            int? code = await SensorService.InstallPawnIoAsync();
            if (code == null)
            {
                MessageBox.Show(this,
                    "winget (App Installer) isn't available on this PC.\n\nInstall PawnIO from its official releases page " +
                    "(github.com/namazso/PawnIO.Setup/releases). The sensor service picks it up within a minute.",
                    "AppPerch", MessageBoxButton.OK, MessageBoxImage.Information);
            }
            else if (!SensorService.IsPawnIoInstalled())
            {
                MessageBox.Show(this, $"PawnIO didn't install (winget exit code {code}). See the winget window for details.",
                    "AppPerch", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }
        finally
        {
            _sensorBusy = false;
            UpdateSensorStatus();
        }
    }

    public void SelectItem(string id)
    {
        _tabs.SelectedIndex = 3;
        int idx = _s.Items.FindIndex(i => i.Id == id);
        // The item may have been added from the dock while Settings was open (e.g. a new weather widget's
        // "Set location…"), so bring the list up to date first.
        if (_itemList != null && _itemList.Items.Count != _s.Items.Count) RefreshItemList(keepSelection: false);
        if (_itemList != null && idx >= 0) _itemList.SelectedIndex = idx;
    }

    private void RefreshItemList(bool keepSelection)
    {
        if (_itemList == null) return;
        int sel = _itemList.SelectedIndex;
        _loading = true;
        _itemList.Items.Clear();
        foreach (var item in _s.Items)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(2) };
            ImageSource? icon = item.Kind switch
            {
                DockItemKind.App or DockItemKind.Stack => IconService.Get(item.Target, item.IconPath, item.IconIndex),
                _ => null,
            };
            row.Children.Add(new Image { Source = icon, Width = 20, Height = 20, Margin = new Thickness(0, 0, 8, 0) });
            string kind = item.Kind switch
            {
                DockItemKind.Separator => "────────",
                DockItemKind.Widget => $"{item.DisplayName} (widget)",
                DockItemKind.Stack => $"{item.DisplayName} (stack)",
                _ => item.DisplayName,
            };
            row.Children.Add(new TextBlock { Text = kind, VerticalAlignment = VerticalAlignment.Center });
            _itemList.Items.Add(new ListBoxItem { Content = row, Tag = item });
        }
        if (keepSelection && sel >= 0 && sel < _itemList.Items.Count) _itemList.SelectedIndex = sel;
        _loading = false;
    }

    private void ShowItemEditor()
    {
        if (_itemEditor == null || _loading) return;
        if (_itemList?.SelectedItem is not ListBoxItem { Tag: DockItem item })
        {
            _itemEditor.Content = Note("Select an item to edit it.");
            return;
        }

        _loading = true;
        var p = new StackPanel();
        p.Children.Add(Header(item.Kind switch
        {
            DockItemKind.App => "Application",
            DockItemKind.Stack => "Folder stack",
            DockItemKind.Widget => "Widget",
            _ => "Separator",
        }));

        if (item.Kind != DockItemKind.Separator)
        {
            p.Children.Add(TextRow("Label", () => item.Label, v => item.Label = string.IsNullOrWhiteSpace(v) ? null : v,
                "Leave empty to use the file name."));
            p.Children.Add(TextRow("Custom icon", () => item.IconPath, v => item.IconPath = string.IsNullOrWhiteSpace(v) ? null : v,
                ".png, .ico, .exe or .dll. Leave empty for the default icon.", () => DockWindow.PickIcon(IconPickerWindow.ProgramFolder(item, null))));
            p.Children.Add(TextRow("Icon index", () => item.IconIndex.ToString(), v => item.IconIndex = int.TryParse(v, out var n) ? n : 0,
                "Resource index inside an .exe/.dll icon file."));
        }

        switch (item.Kind)
        {
            case DockItemKind.App:
                p.Children.Add(TextRow("Target", () => item.Target, v =>
                {
                    item.Target = v;
                    item.MatchPath = ShortcutResolver.ResolveMatchPath(v);
                }, "Program, shortcut, document, URL, ms-settings: URI or shell:AppsFolder\\<AppID>.", BrowseFile));
                p.Children.Add(TextRow("Arguments", () => item.Arguments, v => item.Arguments = v));
                p.Children.Add(TextRow("Start in", () => item.WorkingDirectory, v => item.WorkingDirectory = string.IsNullOrWhiteSpace(v) ? null : v,
                    browse: BrowseFolder));
                p.Children.Add(Check("Always run as administrator", () => item.RunAsAdmin, v => item.RunAsAdmin = v));
                p.Children.Add(TextRow("Match running windows of", () => item.MatchPath, v => item.MatchPath = string.IsNullOrWhiteSpace(v) ? null : v,
                    "The .exe whose windows belong to this icon. Filled in automatically from the target.", BrowseFile));
                break;
            case DockItemKind.Stack:
                p.Children.Add(TextRow("Folder", () => item.Target, v => item.Target = v, browse: BrowseFolder));
                p.Children.Add(EnumRow("View", () => item.StackView, v => item.StackView = v));
                p.Children.Add(EnumRow("Sort by", () => item.StackSort, v => item.StackSort = v));
                p.Children.Add(Check("Reverse sort order", () => item.StackSortDescending, v => item.StackSortDescending = v));
                p.Children.Add(Check("Show the folder icon instead of newest items", () => item.StackShowFolderIcon, v => item.StackShowFolderIcon = v));
                break;
            case DockItemKind.Widget:
                p.Children.Add(EnumRow("Widget", () => item.Widget, v => item.Widget = v));
                if (item.Widget == WidgetKind.Clock)
                {
                    p.Children.Add(TextRow("Time format", () => item.Format, v => item.Format = string.IsNullOrWhiteSpace(v) ? null : v,
                        ".NET format, e.g. HH:mm, h:mm, HH:mm:ss. Empty = Windows short time."));
                    var ampm = new ComboBox { MinWidth = 220, HorizontalAlignment = HorizontalAlignment.Left };
                    ampm.Items.Add(new ComboBoxItem { Content = "Follow Windows time format", Tag = "auto" });
                    ampm.Items.Add(new ComboBoxItem { Content = "Show AM/PM", Tag = "on" });
                    ampm.Items.Add(new ComboBoxItem { Content = "Hide AM/PM", Tag = "off" });
                    string cur = item.ShowAmPm == null ? "auto" : item.ShowAmPm.Value ? "on" : "off";
                    ampm.SelectedItem = ampm.Items.Cast<ComboBoxItem>().First(i => (string)i.Tag == cur);
                    ampm.SelectionChanged += (_, _) =>
                    {
                        item.ShowAmPm = (ampm.SelectedItem as ComboBoxItem)?.Tag switch { "on" => true, "off" => false, _ => null };
                        Changed();
                    };
                    p.Children.Add(Row("AM/PM", ampm));
                    p.Children.Add(EnumRow("Clicking opens", () => item.ClockClick, v => item.ClockClick = v, v => v switch
                    {
                        ClockClick.CalendarFlyout => "Windows calendar flyout",
                        ClockClick.OutlookCalendar => "Outlook calendar",
                        _ => "Clock app",
                    }));
                }
                else if (item.Widget == WidgetKind.Weather)
                    AddWeatherLocationEditor(p, item);
                break;
            default:
                p.Children.Add(Note("Separators group icons. Drag them like any other item."));
                break;
        }
        _itemEditor.Content = p;
        _loading = false;
    }

    /// <summary>Weather widget: search for a place by name or postal code and pick one of the matches.</summary>
    private void AddWeatherLocationEditor(Panel p, DockItem item)
    {
        var status = new TextBlock
        {
            Text = item.WeatherPlace != null ? "Location: " + item.WeatherPlace : "No location set yet.",
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 4, 0, 4),
        };
        var box = new TextBox { VerticalContentAlignment = VerticalAlignment.Center, Padding = new Thickness(4, 2, 4, 2) };
        var results = new ComboBox { Visibility = Visibility.Collapsed };
        Button? find = null;

        async void Search()
        {
            var query = box.Text.Trim();
            if (query.Length < 2) return;
            status.Text = "Searching…";
            find!.IsEnabled = false;
            try
            {
                var places = await WeatherService.SearchAsync(query);
                results.Items.Clear();
                foreach (var place in places) results.Items.Add(place);
                results.Visibility = places.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
                if (places.Count == 0) status.Text = $"No places found for \"{query}\". Try a city name, or add the country after a comma.";
                else results.SelectedIndex = 0; // sets the location; pick another match from the list if it's the wrong place
            }
            catch (Exception ex)
            {
                Log.Write("Place search failed: " + ex.Message);
                status.Text = "Search failed: couldn't reach Open-Meteo.";
            }
            finally
            {
                find.IsEnabled = true;
            }
        }

        results.SelectionChanged += (_, _) =>
        {
            if (results.SelectedItem is not WeatherPlace place) return;
            item.WeatherPlace = place.Name;
            item.WeatherLatitude = Math.Round(place.Latitude, 4);
            item.WeatherLongitude = Math.Round(place.Longitude, 4);
            status.Text = "Location: " + place.Name;
            Changed();
        };
        box.KeyDown += (_, e) =>
        {
            if (e.Key == System.Windows.Input.Key.Enter) Search();
        };
        // Same layout as the Browse rows: the button keeps its size on the right and the box takes the rest.
        // (In a horizontal StackPanel the box and button were wider than the field column, which clipped the button.)
        find = new Button { Content = "Find", Margin = new Thickness(6, 0, 0, 0), Padding = new Thickness(10, 2, 10, 2) };
        find.Click += (_, _) => Search();
        var row = new DockPanel();
        DockPanel.SetDock(find, System.Windows.Controls.Dock.Right);
        row.Children.Add(find);
        // Greyed-out example inside the empty box (WPF has no placeholder text). It's only a label over the
        // box, so it can never be searched for.
        var hint = new TextBlock
        {
            Text = "e.g. Anytown or 00000",
            Foreground = Subtle,
            Margin = new Thickness(7, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
            IsHitTestVisible = false,
        };
        box.TextChanged += (_, _) => hint.Visibility = box.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        var boxWithHint = new Grid();
        boxWithHint.Children.Add(box);
        boxWithHint.Children.Add(hint);
        row.Children.Add(boxWithHint);
        p.Children.Add(Row("Location", row));
        p.Children.Add(Row("", results));
        p.Children.Add(status);
        p.Children.Add(Note("Type a city or ZIP / postal code and press Find (or Enter), then pick the right match if there are several. Weather comes from Open-Meteo (open-meteo.com), place names from GeoNames. " +
                            "Only the place's coordinates are sent, every 15 minutes while the widget is on a dock. °C or °F follows the widget's right-click menu."));
    }

    /// <summary>
    /// Smoke test: buttons on the shown tab that are cut off by the layout (a cell or panel clipping them),
    /// not counting scrolling. Returns their captions.
    /// </summary>
    /// <summary>Smoke test: the item whose editor is shown, if any.</summary>
    public DockItem? SelectedItem => _itemList?.SelectedIndex is int i and >= 0 && i < _s.Items.Count ? _s.Items[i] : null;

    public List<string> FindClippedButtons()
    {
        UpdateLayout();
        var clipped = new List<string>();
        void Walk(DependencyObject node)
        {
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(node); i++)
            {
                var child = VisualTreeHelper.GetChild(node, i);
                if (child is UIElement { IsVisible: false }) continue;
                if (child is Button b && b.ActualWidth > 0 && IsClipped(b)) clipped.Add(b.Content?.ToString() ?? "(button)");
                Walk(child);
            }
        }
        Walk(this);
        return clipped;
    }

    private static bool IsClipped(FrameworkElement e)
    {
        var bounds = new Rect(0, 0, e.ActualWidth, e.ActualHeight);
        DependencyObject? node = VisualTreeHelper.GetParent(e);
        while (node is Visual && node is not Window)
        {
            if (node is ScrollContentPresenter viewport)
            {
                // Scrolled out of view vertically is fine; sticking out sideways past the viewport is not.
                var r = e.TransformToAncestor(viewport).TransformBounds(bounds);
                return r.Left < -1 || r.Right > viewport.ActualWidth + 1;
            }
            if (node is FrameworkElement fe && LayoutInformation.GetLayoutClip(fe) is { } clip)
            {
                var r = e.TransformToAncestor(fe).TransformBounds(bounds);
                var visible = Rect.Intersect(clip.Bounds, r);
                if (visible.IsEmpty || visible.Width < r.Width - 1 || visible.Height < r.Height - 1) return true;
            }
            node = VisualTreeHelper.GetParent(node);
        }
        return false;
    }

    private string? BrowseFile()
    {
        var dlg = new OpenFileDialog { Filter = "All files (*.*)|*.*", DereferenceLinks = false };
        return dlg.ShowDialog(this) == true ? dlg.FileName : null;
    }

    private string? BrowseFolder()
    {
        var dlg = new OpenFolderDialog();
        return dlg.ShowDialog(this) == true ? dlg.FolderName : null;
    }

    // ---------------------------------------------------------------- About

    private TextBlock? _updateStatus;
    private Button? _checkUpdate, _installUpdate, _updateNotes;

    private UIElement BuildAbout()
    {
        var app = App.Instance;
        _updateStatus = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 4) };
        _checkUpdate = Btn("Check for updates", () => _ = app.CheckForUpdatesAsync(manual: true));
        _installUpdate = Btn("Install update", InstallUpdate);
        _updateNotes = Btn("What's new", () => AppLauncher.Open(app.Updates.Latest?.PageUrl ?? DockSettings.ProjectUrl + "/releases"));
        UpdateUpdateStatus();
        // Polled, not subscribed: page builders must not hold on to long-lived objects (see ShowDock).
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        timer.Tick += (_, _) => UpdateUpdateStatus();
        timer.Start();
        _pageTimers.Add(timer);

        string how = UpdateService.Kind switch
        {
            InstallKind.Installer => "AppPerch runs the new installer in the background. It doesn't need administrator rights and keeps your settings and shortcuts.",
            InstallKind.Portable => "This is a portable copy, so AppPerch replaces its own exe with the new portable build.",
            _ => "This is the framework-dependent build, so AppPerch replaces its own exe with the one from the new zip.",
        };

        return Page(
            Header($"AppPerch {App.VersionString}"),
            Note("A modern, customisable application dock for Windows 10 and 11."),
            Header("Updates"),
            _updateStatus,
            Buttons(_checkUpdate, _installUpdate, _updateNotes),
            Check("Check for updates automatically (at start and once a day)", () => app.Settings.CheckForUpdates, v =>
            {
                app.Settings.CheckForUpdates = v;
                app.Settings.Save();
            }),
            Check("Install updates automatically", () => app.Settings.InstallUpdatesAutomatically, v =>
            {
                app.Settings.InstallUpdatesAutomatically = v;
                app.Settings.Save();
            }, "When an automatic check finds a new version, install it straight away. AppPerch closes for a few seconds and starts again."),
            Note("Updates come from AppPerch's releases on GitHub. A download is used only if it matches the release's checksum list " +
                 "and that list carries a valid signature from AppPerch's release build. " + how + " AppPerch closes during the update " +
                 "and starts again by itself. The temperature sensor service is updated separately on the Widgets tab, because that " +
                 "needs administrator permission."),
            Header("Tips"),
            Note("• Drag icons to reorder; drag one up and away from the dock to remove it.\n" +
                 "• Drop programs, shortcuts or folders onto the dock to pin them (folders become stacks).\n" +
                 "• Drop files onto an app icon to open them with that app.\n" +
                 "• Right-click any icon, or empty shelf space, for options.\n" +
                 "• Themes are JSON files: copy one from the themes folder and edit it."),
            Header("Files"),
            Note("Settings: " + (_s.FilePath ?? DockSettings.SettingsPath)),
            Note("Themes: " + DockSettings.ThemesDirectory),
            Note("Log: " + Log.PathName),
            Buttons(Btn("Open log", () => AppLauncher.Open(Log.PathName))));
    }

    private void UpdateUpdateStatus()
    {
        if (_updateStatus == null || _checkUpdate == null || _installUpdate == null || _updateNotes == null) return;
        var u = App.Instance.Updates;
        string last = u.LastChecked is DateTime t ? $" Last checked {t:g}." : "";
        _updateStatus.Text = u.State switch
        {
            UpdateState.Checking => "Checking for updates…",
            UpdateState.UpToDate => $"AppPerch is up to date.{last}",
            UpdateState.Available => $"AppPerch {u.Latest?.Version} is available. You have {App.VersionString}.",
            UpdateState.Downloading => $"Downloading AppPerch {u.Latest?.Version}… {u.Progress:P0}",
            UpdateState.Installing => $"Installing AppPerch {u.Latest?.Version}. AppPerch will close and start again.",
            UpdateState.Failed => u.Error ?? "The update failed.",
            _ => App.Instance.Settings.CheckForUpdates ? "AppPerch checks for updates a minute after it starts." : "Automatic update checks are off.",
        };
        _checkUpdate.IsEnabled = !u.IsBusy;
        bool available = u.Latest != null && u.State is UpdateState.Available or UpdateState.Failed;
        _installUpdate.Visibility = available || u.State is UpdateState.Downloading or UpdateState.Installing ? Visibility.Visible : Visibility.Collapsed;
        _installUpdate.IsEnabled = available && !u.IsBusy;
        _installUpdate.Content = u.Latest != null ? $"Install {u.Latest.Version}" : "Install update";
        _updateNotes.Visibility = u.Latest != null ? Visibility.Visible : Visibility.Collapsed;
    }

    private void InstallUpdate()
    {
        var u = App.Instance.Updates;
        if (u.Latest == null) return;
        if (MessageBox.Show(this, $"Install AppPerch {u.Latest.Version}? AppPerch closes for a few seconds and starts again.",
                "AppPerch", MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK) return;
        SaveNow();
        _ = u.InstallAsync();
    }
}

/// <summary>Minimal text input dialog.</summary>
public static class Prompt
{
    public static string? Show(Window owner, string label, string title, string initial = "")
    {
        var tb = new TextBox { Text = initial, Margin = new Thickness(0, 6, 0, 12), MinWidth = 280, Padding = new Thickness(4, 2, 4, 2) };
        var ok = new Button { Content = "OK", IsDefault = true, Width = 80, Margin = new Thickness(0, 0, 8, 0) };
        var cancel = new Button { Content = "Cancel", IsCancel = true, Width = 80 };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        buttons.Children.Add(ok);
        buttons.Children.Add(cancel);
        var panel = new StackPanel { Margin = new Thickness(16) };
        panel.Children.Add(new TextBlock { Text = label });
        panel.Children.Add(tb);
        panel.Children.Add(buttons);
        var w = new Window
        {
            Title = title,
            Owner = owner,
            Content = panel,
            SizeToContent = SizeToContent.WidthAndHeight,
            ResizeMode = ResizeMode.NoResize,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ShowInTaskbar = false,
        };
        ok.Click += (_, _) => w.DialogResult = true;
        w.Loaded += (_, _) =>
        {
            tb.Focus();
            tb.SelectAll();
        };
        return w.ShowDialog() == true ? tb.Text : null;
    }
}
