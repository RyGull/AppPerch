using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using AppPerch.Models;
using AppPerch.Native;
using AppPerch.Services;

namespace AppPerch.UI;

/// <summary>
/// "Add from installed apps": every app in Start → All apps, including Store apps that can't be dragged.
/// Searchable; clicking an app adds it (the window stays open so several can be added).
/// </summary>
public sealed class AppPickerWindow : Window
{
    private readonly Action<InstalledApp> _onAdd;
    private readonly TextBox _search = new() { Padding = new Thickness(6, 4, 6, 4), FontSize = 14 };
    private readonly StackPanel _list = new();
    private readonly TextBlock _status = new() { Margin = new Thickness(10, 6, 10, 6), Foreground = Brushes.Gray };
    private readonly List<(InstalledApp app, FrameworkElement row, Image icon)> _rows = new();
    private readonly HashSet<string> _added = new(StringComparer.OrdinalIgnoreCase);
    private bool _closed;

    public AppPickerWindow(Action<InstalledApp> onAdd, IEnumerable<string> alreadyPinned)
    {
        _onAdd = onAdd;
        foreach (var t in alreadyPinned) _added.Add(t);

        Title = "Add from installed apps";
        Width = 520;
        Height = 640;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI");
        Topmost = true;

        var searchLabel = new TextBlock { Text = "Search", Margin = new Thickness(0, 0, 0, 4), Foreground = Brushes.Gray };
        var top = new StackPanel { Margin = new Thickness(10) };
        top.Children.Add(searchLabel);
        top.Children.Add(_search);
        _search.TextChanged += (_, _) => ApplyFilter();

        var close = new Button { Content = "Done", Padding = new Thickness(16, 4, 16, 4), Margin = new Thickness(10), HorizontalAlignment = HorizontalAlignment.Right, IsCancel = true };
        close.Click += (_, _) => Close();
        var bottom = new DockPanel();
        DockPanel.SetDock(close, System.Windows.Controls.Dock.Right);
        bottom.Children.Add(close);
        bottom.Children.Add(_status);

        var root = new DockPanel();
        DockPanel.SetDock(top, System.Windows.Controls.Dock.Top);
        DockPanel.SetDock(bottom, System.Windows.Controls.Dock.Bottom);
        root.Children.Add(top);
        root.Children.Add(bottom);
        root.Children.Add(new ScrollViewer { Content = _list, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        Content = root;

        SourceInitialized += (_, _) =>
        {
            int dark = SystemTheme.AppsUseLightTheme() ? 0 : 1;
            NativeMethods.DwmSetWindowAttribute(new WindowInteropHelper(this).Handle, NativeMethods.DWMWA_USE_IMMERSIVE_DARK_MODE, ref dark, sizeof(int));
        };
        Loaded += async (_, _) =>
        {
            _search.Focus();
            _status.Text = "Loading apps…";
            var apps = await InstalledApps.ListAsync();
            if (_closed) return;
            foreach (var a in apps) AddRow(a);
            ApplyFilter();
            LoadIconsProgressively();
        };
        Closed += (_, _) => _closed = true;
        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) Close();
        };
    }

    private void AddRow(InstalledApp app)
    {
        var icon = new Image { Width = 28, Height = 28, Margin = new Thickness(8, 4, 12, 4) };
        RenderOptions.SetBitmapScalingMode(icon, BitmapScalingMode.HighQuality);
        var name = new TextBlock { Text = app.Name, VerticalAlignment = VerticalAlignment.Center, FontSize = 13.5, TextTrimming = TextTrimming.CharacterEllipsis };
        var state = new TextBlock { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 12, 0), Foreground = Brushes.Gray };
        bool pinned = _added.Contains(app.Target);
        state.Text = pinned ? "On dock" : "Add";

        var row = new DockPanel { LastChildFill = true };
        DockPanel.SetDock(icon, System.Windows.Controls.Dock.Left);
        DockPanel.SetDock(state, System.Windows.Controls.Dock.Right);
        row.Children.Add(icon);
        row.Children.Add(state);
        row.Children.Add(name);

        var border = new Border
        {
            Child = row,
            Margin = new Thickness(6, 1, 6, 1),
            CornerRadius = new CornerRadius(6),
            Background = Brushes.Transparent,
            Cursor = Cursors.Hand,
            ToolTip = app.ExePath ?? app.Target,
        };
        var hover = new SolidColorBrush(Color.FromArgb(0x26, 0x80, 0x80, 0x80));
        border.MouseEnter += (_, _) => border.Background = hover;
        border.MouseLeave += (_, _) => border.Background = Brushes.Transparent;
        border.MouseLeftButtonUp += (_, _) =>
        {
            if (_added.Contains(app.Target)) return;
            _onAdd(app);
            _added.Add(app.Target);
            state.Text = "Added ✓";
            state.Foreground = new SolidColorBrush(DockTheme.AccentColor);
        };
        _list.Children.Add(border);
        _rows.Add((app, border, icon));
    }

    private void ApplyFilter()
    {
        var q = _search.Text.Trim();
        int shown = 0;
        foreach (var (app, row, _) in _rows)
        {
            bool match = q.Length == 0 || app.Name.Contains(q, StringComparison.CurrentCultureIgnoreCase);
            row.Visibility = match ? Visibility.Visible : Visibility.Collapsed;
            if (match) shown++;
        }
        _status.Text = _rows.Count == 0 ? "No apps found." : $"{shown} of {_rows.Count} apps. Click an app to add it.";
    }

    /// <summary>Icons load a few per dispatcher tick so the list is usable immediately.</summary>
    private void LoadIconsProgressively()
    {
        int i = 0;
        void Next()
        {
            if (_closed) return;
            for (int n = 0; n < 8 && i < _rows.Count; n++, i++)
            {
                var (app, _, img) = _rows[i];
                img.Source = IconService.GetShellItemImage(app.Target, 64) ?? (app.ExePath != null ? IconService.Get(app.ExePath) : null);
            }
            if (i < _rows.Count) Dispatcher.BeginInvoke(Next, DispatcherPriority.Background);
        }
        Dispatcher.BeginInvoke(Next, DispatcherPriority.Background);
    }
}
