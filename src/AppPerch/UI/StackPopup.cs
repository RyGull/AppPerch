using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Threading;
using AppPerch.Models;
using AppPerch.Native;
using AppPerch.Services;

namespace AppPerch.UI;

/// <summary>Pop-out view of a folder's contents: grid, fan (bottom dock) or list.</summary>
public sealed class StackPopup : Window
{
    private const int MaxItems = 300;
    private const int FanMax = 12;

    private readonly DockTheme _theme;
    private readonly NativeMethods.RECT _anchor;
    private readonly DockEdge _edge;
    private readonly MonitorInfo _monitor;
    private readonly string _folder;
    private readonly StackView _view;
    private bool _closing;
    private bool _dragging;
    private double _fanColumnCenter = -1;
    private IntPtr _hwnd;

    public DockItem Item { get; }
    public IntPtr Handle => _hwnd;

    public StackPopup(DockItem item, DockTheme theme, NativeMethods.RECT anchorPx, DockEdge edge, MonitorInfo monitor)
    {
        Item = item;
        _theme = theme;
        _anchor = anchorPx;
        _edge = edge;
        _monitor = monitor;
        _folder = Environment.ExpandEnvironmentVariables(item.Target ?? string.Empty);
        _view = item.StackView == StackView.Fan && edge != DockEdge.Bottom ? StackView.List : item.StackView;

        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        Topmost = true;
        SizeToContent = SizeToContent.WidthAndHeight;
        Left = -32000;
        Top = -32000;
        Title = item.DisplayName;
        UseLayoutRounding = true;
        RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.HighQuality);

        var entries = Directory.Exists(_folder) ? ListFolder(_folder, item.StackSort, item.StackSortDescending, MaxItems) : new List<string>();
        Content = _view switch
        {
            StackView.Fan => BuildFan(entries),
            StackView.List => Framed(BuildList(entries)),
            _ => Framed(BuildGrid(entries)),
        };

        SourceInitialized += (_, _) =>
        {
            _hwnd = new WindowInteropHelper(this).Handle;
            long ex = NativeMethods.GetWindowLong(_hwnd, NativeMethods.GWL_EXSTYLE);
            NativeMethods.SetWindowLong(_hwnd, NativeMethods.GWL_EXSTYLE, ex | NativeMethods.WS_EX_TOOLWINDOW);
        };
        Loaded += (_, _) => Dispatcher.BeginInvoke(PositionNearAnchor, DispatcherPriority.Loaded);
        Deactivated += (_, _) =>
        {
            if (!_dragging) SafeClose();
        };
        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) SafeClose();
        };
    }

    private void SafeClose()
    {
        if (_closing) return;
        _closing = true;
        Dispatcher.BeginInvoke(Close);
    }

    protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        _closing = true;
        base.OnClosing(e);
    }

    // ---------------------------------------------------------------- content

    public static List<string> ListFolder(string folder, StackSort sort, bool descending, int max)
    {
        try
        {
            var di = new DirectoryInfo(folder);
            IEnumerable<FileSystemInfo> items = di.EnumerateFileSystemInfos()
                .Where(f => (f.Attributes & (FileAttributes.Hidden | FileAttributes.System)) == 0);

            items = sort switch
            {
                StackSort.DateModified => items.OrderByDescending(f => f.LastWriteTimeUtc),
                StackSort.DateCreated => items.OrderByDescending(f => f.CreationTimeUtc),
                StackSort.Kind => items.OrderBy(f => f is DirectoryInfo ? 0 : 1).ThenBy(f => f.Extension, StringComparer.OrdinalIgnoreCase).ThenBy(f => f.Name, StringComparer.CurrentCultureIgnoreCase),
                _ => items.OrderBy(f => f is DirectoryInfo ? 0 : 1).ThenBy(f => f.Name, StringComparer.CurrentCultureIgnoreCase),
            };
            // Date sorts are newest-first by default; "descending" flips whichever natural order applies.
            var list = items.Select(f => f.FullName).ToList();
            if (descending) list.Reverse();
            return list.Take(max).ToList();
        }
        catch (Exception ex)
        {
            Log.Write($"List folder '{folder}' failed: {ex.Message}");
            return new List<string>();
        }
    }

    private Brush PanelBrush => new SolidColorBrush(_theme.IsDark ? Color.FromArgb(0xF2, 0x24, 0x24, 0x26) : Color.FromArgb(0xF5, 0xF9, 0xF9, 0xF9));
    private Brush TextBrush => new SolidColorBrush(_theme.IsDark ? Colors.White : Color.FromRgb(0x1A, 0x1A, 0x1A));
    private Brush SubtleBrush => new SolidColorBrush(_theme.IsDark ? Color.FromArgb(0x99, 255, 255, 255) : Color.FromArgb(0x99, 0, 0, 0));
    private Brush HoverBrush => new SolidColorBrush(_theme.IsDark ? Color.FromArgb(0x26, 255, 255, 255) : Color.FromArgb(0x18, 0, 0, 0));

    private UIElement Framed(UIElement body)
    {
        var header = new DockPanel { Margin = new Thickness(6, 0, 4, 8), LastChildFill = true };
        var open = new Button
        {
            Content = "Open in Explorer ›",
            Padding = new Thickness(10, 3, 10, 3),
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Foreground = new SolidColorBrush(DockTheme.AccentColor),
            Cursor = Cursors.Hand,
        };
        open.Click += (_, _) =>
        {
            AppLauncher.Open(_folder);
            SafeClose();
        };
        DockPanel.SetDock(open, System.Windows.Controls.Dock.Right);
        header.Children.Add(open);
        header.Children.Add(new TextBlock
        {
            Text = Item.DisplayName,
            FontSize = 15,
            FontWeight = FontWeights.SemiBold,
            Foreground = TextBrush,
            VerticalAlignment = VerticalAlignment.Center,
        });

        var stack = new StackPanel();
        stack.Children.Add(header);
        stack.Children.Add(body);

        var border = new Border
        {
            Background = PanelBrush,
            BorderBrush = new SolidColorBrush(_theme.Border.A > 0 ? _theme.Border : Color.FromArgb(0x30, 128, 128, 128)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(10),
            Margin = new Thickness(18),
            Child = stack,
            Effect = new DropShadowEffect { BlurRadius = 24, ShadowDepth = 4, Opacity = 0.35, Direction = 270 },
        };
        AnimateIn(border, 0);
        return border;
    }

    private UIElement Empty() => new TextBlock
    {
        Text = Directory.Exists(_folder) ? "This folder is empty." : "Folder not found.",
        Foreground = SubtleBrush,
        Margin = new Thickness(12, 16, 12, 16),
    };

    private UIElement BuildGrid(List<string> entries)
    {
        if (entries.Count == 0) return Empty();
        int cols = Math.Clamp((int)Math.Ceiling(Math.Sqrt(entries.Count)), 3, 7);
        var wrap = new WrapPanel { Width = cols * 92 };
        foreach (var p in entries) wrap.Children.Add(GridCell(p));
        return new ScrollViewer
        {
            Content = wrap,
            MaxHeight = Math.Min(480, _monitor.WorkArea.Height / _monitor.Scale * 0.6),
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        };
    }

    private FrameworkElement GridCell(string path)
    {
        var img = new Image { Width = 52, Height = 52, Margin = new Thickness(0, 6, 0, 4) };
        LoadIconLater(img, path, 96);
        var text = new TextBlock
        {
            Text = DisplayName(path),
            Foreground = TextBrush,
            FontSize = 11.5,
            TextAlignment = TextAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxHeight = 32,
            Width = 84,
        };
        var panel = new StackPanel();
        panel.Children.Add(img);
        panel.Children.Add(text);
        return Clickable(new Border { Width = 88, Height = 100, Margin = new Thickness(2), CornerRadius = new CornerRadius(8), Child = panel }, path);
    }

    private UIElement BuildList(List<string> entries)
    {
        if (entries.Count == 0) return Empty();
        var list = new StackPanel { Width = 300 };
        foreach (var p in entries)
        {
            var img = new Image { Width = 24, Height = 24, Margin = new Thickness(6, 3, 10, 3) };
            LoadIconLater(img, p, 48);
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            row.Children.Add(img);
            row.Children.Add(new TextBlock
            {
                Text = DisplayName(p),
                Foreground = TextBrush,
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Width = 250,
            });
            list.Children.Add(Clickable(new Border { CornerRadius = new CornerRadius(6), Child = row, Padding = new Thickness(2) }, p));
        }
        return new ScrollViewer
        {
            Content = list,
            MaxHeight = Math.Min(560, _monitor.WorkArea.Height / _monitor.Scale * 0.7),
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        };
    }

    /// <summary>Items arc upward from the dock icon with labels on the left, newest closest to the dock.</summary>
    private UIElement BuildFan(List<string> entries)
    {
        if (entries.Count == 0) return Framed(Empty());
        var shown = entries.Take(FanMax).ToList();
        const double step = 58, icon = 48, labelWidth = 220;
        var canvas = new Canvas();
        double maxX = 0;
        int n = shown.Count + (entries.Count > FanMax ? 1 : 0);
        double height = n * step + 20;

        for (int i = 0; i < shown.Count; i++)
        {
            double curve = Math.Pow(i / (double)Math.Max(1, n - 1), 2) * 46; // drift right as it rises
            double y = height - (i + 1) * step;
            var row = FanRow(shown[i], icon, labelWidth);
            Canvas.SetLeft(row, curve);
            Canvas.SetTop(row, y);
            row.RenderTransform = new RotateTransform(-(i / (double)Math.Max(1, n)) * 8, labelWidth + icon / 2, icon / 2);
            canvas.Children.Add(row);
            AnimateIn(row, i * 0.018);
            maxX = Math.Max(maxX, curve + labelWidth + icon + 12);
        }
        if (entries.Count > FanMax)
        {
            var more = new Button
            {
                Content = $"Show all {entries.Count} in Explorer…",
                Padding = new Thickness(10, 4, 10, 4),
            };
            more.Click += (_, _) => { AppLauncher.Open(_folder); SafeClose(); };
            Canvas.SetLeft(more, labelWidth - 120);
            Canvas.SetTop(more, 4);
            canvas.Children.Add(more);
        }
        canvas.Width = maxX + 60;
        canvas.Height = height;
        _fanColumnCenter = labelWidth + 8 + icon / 2 + 10;
        return new Border { Child = canvas, Padding = new Thickness(10, 0, 0, 0), Background = Brushes.Transparent };
    }

    private FrameworkElement FanRow(string path, double icon, double labelWidth)
    {
        var label = new Border
        {
            Background = new SolidColorBrush(_theme.LabelBg),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(8, 3, 8, 3),
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock
            {
                Text = DisplayName(path),
                Foreground = new SolidColorBrush(_theme.LabelFg),
                FontSize = 12,
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxWidth = labelWidth - 20,
            },
        };
        var labelHost = new Grid { Width = labelWidth };
        labelHost.Children.Add(label);
        var img = new Image { Width = icon, Height = icon, Margin = new Thickness(8, 0, 0, 0) };
        img.Effect = new DropShadowEffect { BlurRadius = 8, ShadowDepth = 2, Opacity = 0.4 };
        LoadIconLater(img, path, 96);
        var row = new StackPanel { Orientation = Orientation.Horizontal, Height = icon };
        row.Children.Add(labelHost);
        row.Children.Add(img);
        return Clickable(new Border { Child = row, Background = Brushes.Transparent }, path, hoverFill: false);
    }

    private static string DisplayName(string path)
    {
        var name = Path.GetFileName(path);
        return name.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".url", StringComparison.OrdinalIgnoreCase)
            ? Path.GetFileNameWithoutExtension(name)
            : name;
    }

    private void LoadIconLater(Image img, string path, int size)
    {
        Dispatcher.BeginInvoke(() =>
        {
            if (_closing) return;
            img.Source = IconService.GetShellItemImage(path, size, thumbnail: true) ?? IconService.Get(path);
        }, DispatcherPriority.Background);
    }

    private FrameworkElement Clickable(Border b, string path, bool hoverFill = true)
    {
        b.Cursor = Cursors.Hand;
        b.ToolTip = path;
        if (b.Background == null) b.Background = Brushes.Transparent;
        var normal = b.Background;
        if (hoverFill)
        {
            b.MouseEnter += (_, _) => b.Background = HoverBrush;
            b.MouseLeave += (_, _) => b.Background = normal;
        }
        else
        {
            b.MouseEnter += (_, _) => b.Opacity = 0.85;
            b.MouseLeave += (_, _) => b.Opacity = 1;
        }

        Point? down = null;
        b.MouseLeftButtonDown += (_, e) => down = e.GetPosition(this);
        b.MouseMove += (_, e) =>
        {
            if (down == null || e.LeftButton != MouseButtonState.Pressed) return;
            var p = e.GetPosition(this);
            if (Math.Abs(p.X - down.Value.X) < 6 && Math.Abs(p.Y - down.Value.Y) < 6) return;
            down = null;
            // Drag the file out to Explorer, the desktop, or another app.
            _dragging = true;
            try
            {
                DragDrop.DoDragDrop(b, new DataObject(DataFormats.FileDrop, new[] { path }),
                    DragDropEffects.Copy | DragDropEffects.Move | DragDropEffects.Link);
            }
            finally
            {
                _dragging = false;
            }
            SafeClose();
        };
        b.MouseLeftButtonUp += (_, _) =>
        {
            if (down == null) return;
            down = null;
            if ((Keyboard.Modifiers & ModifierKeys.Control) != 0) AppLauncher.OpenLocation(path);
            else AppLauncher.Open(path);
            SafeClose();
        };
        b.MouseRightButtonUp += (_, e) =>
        {
            var menu = new ContextMenu();
            var open = new MenuItem { Header = "Open" };
            open.Click += (_, _) => { AppLauncher.Open(path); SafeClose(); };
            var loc = new MenuItem { Header = "Show in folder" };
            loc.Click += (_, _) => { AppLauncher.OpenLocation(path); SafeClose(); };
            var copy = new MenuItem { Header = "Copy path" };
            copy.Click += (_, _) => Clipboard.SetText(path);
            menu.Items.Add(open);
            menu.Items.Add(loc);
            menu.Items.Add(copy);
            menu.IsOpen = true;
            e.Handled = true;
        };
        return b;
    }

    private static void AnimateIn(FrameworkElement el, double delay)
    {
        el.Opacity = 0;
        var tt = new TranslateTransform(0, 10);
        if (el.RenderTransform is Transform existing && existing != Transform.Identity)
            el.RenderTransform = new TransformGroup { Children = { existing, tt } };
        else
            el.RenderTransform = tt;
        var dur = TimeSpan.FromMilliseconds(170);
        var begin = TimeSpan.FromSeconds(delay);
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        el.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, dur) { BeginTime = begin, EasingFunction = ease });
        tt.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(10, 0, dur) { BeginTime = begin, EasingFunction = ease });
    }

    // ---------------------------------------------------------------- placement

    private void PositionNearAnchor()
    {
        if (_hwnd == IntPtr.Zero) return;
        double s = VisualTreeHelper.GetDpi(this).DpiScaleX;
        int w = (int)Math.Ceiling(ActualWidth * s), h = (int)Math.Ceiling(ActualHeight * s);
        var work = _monitor.WorkArea;
        int cx = (_anchor.Left + _anchor.Right) / 2, cy = (_anchor.Top + _anchor.Bottom) / 2;
        int gap = (int)(4 * s);
        int x, y;

        switch (_edge)
        {
            case DockEdge.Top:
                x = cx - w / 2;
                y = _anchor.Bottom + gap;
                break;
            case DockEdge.Left:
                x = _anchor.Right + gap;
                y = cy - h / 2;
                break;
            case DockEdge.Right:
                x = _anchor.Left - gap - w;
                y = cy - h / 2;
                break;
            default:
                x = _fanColumnCenter > 0 ? cx - (int)(_fanColumnCenter * s) : cx - w / 2;
                y = _anchor.Top - gap - h;
                break;
        }
        x = Math.Clamp(x, work.Left, Math.Max(work.Left, work.Right - w));
        y = Math.Clamp(y, _monitor.Bounds.Top, Math.Max(_monitor.Bounds.Top, _monitor.Bounds.Bottom - h));
        NativeMethods.SetWindowPos(_hwnd, NativeMethods.HWND_TOPMOST, x, y, 0, 0, NativeMethods.SWP_NOSIZE);
    }
}
