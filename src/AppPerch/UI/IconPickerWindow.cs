using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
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

/// <summary>A candidate icon: a loose image file, or icon #Index inside an .exe/.dll.</summary>
public sealed record IconCandidate(string Path, int Index, bool IsResource)
{
    public string Description => IsResource ? $"{System.IO.Path.GetFileName(Path)} #{Index}" : System.IO.Path.GetFileName(Path);
}

/// <summary>
/// "Fix icon…": collects every icon it can find for an item (icons embedded in the program's exe/dlls,
/// .ico/.png files in its folder, Store app logo assets, the shortcut's own icon) and lets the user pick one.
/// Thumbnails load progressively on the dispatcher so big folders don't freeze the window.
/// </summary>
public sealed class IconPickerWindow : Window
{
    private const int MaxFiles = 60, MaxIconsPerFile = 40, MaxCandidates = 400;
    private static readonly string[] ImageExts = { ".ico", ".png" };
    private static readonly string[] ResourceExts = { ".exe", ".dll" };

    private readonly WrapPanel _grid = new() { Margin = new Thickness(4) };
    private readonly TextBlock _status = new() { Margin = new Thickness(4, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
    private readonly Queue<IconCandidate> _pending = new();
    private int _shown;
    private bool _closed;

    /// <summary>The chosen icon: (path, index), or ("", 0) for "reset to default". Null if cancelled.</summary>
    public (string path, int index)? Result { get; private set; }

    public IconPickerWindow(DockItem item, string? exeHint)
    {
        Title = $"Fix icon – {item.DisplayName}";
        Width = 720;
        Height = 560;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI");
        Topmost = true;

        var browse = new Button { Content = "Browse…", Padding = new Thickness(12, 4, 12, 4), Margin = new Thickness(0, 0, 8, 0) };
        browse.Click += (_, _) =>
        {
            var p = DockWindow.PickIcon(ProgramFolder(item, exeHint));
            if (p == null) return;
            Result = (p, 0);
            Close();
        };
        var reset = new Button { Content = "Use default icon", Padding = new Thickness(12, 4, 12, 4), Margin = new Thickness(0, 0, 8, 0) };
        reset.Click += (_, _) =>
        {
            Result = (string.Empty, 0);
            Close();
        };
        var cancel = new Button { Content = "Cancel", Padding = new Thickness(12, 4, 12, 4), IsCancel = true };
        cancel.Click += (_, _) => Close();

        var bar = new DockPanel { Margin = new Thickness(10) };
        var right = new StackPanel { Orientation = Orientation.Horizontal };
        right.Children.Add(browse);
        right.Children.Add(reset);
        right.Children.Add(cancel);
        DockPanel.SetDock(right, System.Windows.Controls.Dock.Right);
        bar.Children.Add(right);
        bar.Children.Add(_status);

        var root = new DockPanel();
        DockPanel.SetDock(bar, System.Windows.Controls.Dock.Bottom);
        root.Children.Add(bar);
        root.Children.Add(new ScrollViewer { Content = _grid, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        Content = root;

        SourceInitialized += (_, _) =>
        {
            int dark = SystemTheme.AppsUseLightTheme() ? 0 : 1;
            NativeMethods.DwmSetWindowAttribute(new WindowInteropHelper(this).Handle, NativeMethods.DWMWA_USE_IMMERSIVE_DARK_MODE, ref dark, sizeof(int));
        };
        Closed += (_, _) => _closed = true;

        _status.Text = "Searching the program's folder…";
        System.Threading.Tasks.Task.Run(() =>
        {
            List<IconCandidate> found;
            try { found = FindCandidates(item, exeHint).Take(MaxCandidates).ToList(); }
            catch (Exception ex)
            {
                Log.Write("Icon search failed: " + ex.Message);
                found = new List<IconCandidate>();
            }
            Dispatcher.BeginInvoke(() =>
            {
                foreach (var c in found) _pending.Enqueue(c);
                LoadNext();
            }, DispatcherPriority.Background);
        });
    }

    private void LoadNext()
    {
        if (_closed) return;
        // A few per tick keeps the window responsive while thumbnails stream in.
        for (int n = 0; n < 6 && _pending.Count > 0; n++)
        {
            var c = _pending.Dequeue();
            var img = c.IsResource ? IconService.LoadIconResource(c.Path, c.Index) : IconService.LoadImageFile(c.Path);
            if (img == null) continue;
            _grid.Children.Add(Tile(c, img));
            _shown++;
        }
        if (_pending.Count > 0)
        {
            _status.Text = $"Found {_shown} icons… still searching";
            Dispatcher.BeginInvoke(LoadNext, DispatcherPriority.Background);
        }
        else
        {
            _status.Text = _shown == 0
                ? "No icons found in the program's folder. Use Browse… to pick any .ico, .png, .exe or .dll."
                : $"{_shown} icons found. Click one to use it.";
        }
    }

    private FrameworkElement Tile(IconCandidate c, ImageSource img)
    {
        var panel = new StackPanel { Width = 96 };
        panel.Children.Add(new Image { Source = img, Width = 56, Height = 56, Margin = new Thickness(0, 8, 0, 4) });
        RenderOptions.SetBitmapScalingMode(panel, BitmapScalingMode.HighQuality);
        panel.Children.Add(new TextBlock
        {
            Text = c.Description,
            FontSize = 10.5,
            TextAlignment = TextAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Margin = new Thickness(2, 0, 2, 6),
            Foreground = Brushes.Gray,
        });
        var border = new Border
        {
            Child = panel,
            Margin = new Thickness(3),
            CornerRadius = new CornerRadius(8),
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(1),
            BorderBrush = Brushes.Transparent,
            Cursor = Cursors.Hand,
            ToolTip = c.IsResource ? $"{c.Path}, icon {c.Index}" : c.Path,
        };
        var hover = new SolidColorBrush(Color.FromArgb(0x30, 0x80, 0x80, 0x80));
        border.MouseEnter += (_, _) => { border.Background = hover; border.BorderBrush = new SolidColorBrush(DockTheme.AccentColor); };
        border.MouseLeave += (_, _) => { border.Background = Brushes.Transparent; border.BorderBrush = Brushes.Transparent; };
        border.MouseLeftButtonUp += (_, _) =>
        {
            Result = (c.Path, c.IsResource ? c.Index : 0);
            Close();
        };
        return border;
    }

    // ---------------------------------------------------------------- discovery

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern uint ExtractIconEx(string file, int index, IntPtr[]? large, IntPtr[]? small, uint count);

    public static IEnumerable<IconCandidate> FindCandidates(DockItem item, string? exeHint)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var resources = new List<string>();
        var images = new List<string>();
        var folders = new List<string>();

        void AddFile(string? f)
        {
            if (string.IsNullOrWhiteSpace(f)) return;
            f = IconService.CleanPath(f);
            if (!File.Exists(f) || !seen.Add(f)) return;
            var ext = Path.GetExtension(f).ToLowerInvariant();
            if (ResourceExts.Contains(ext)) resources.Add(f);
            else if (ImageExts.Contains(ext)) images.Add(f);
        }

        void AddFolder(string? d)
        {
            if (string.IsNullOrWhiteSpace(d) || !Directory.Exists(d)) return;
            if (!folders.Contains(d, StringComparer.OrdinalIgnoreCase)) folders.Add(d);
        }

        // 1. The item's own files: shortcut icon location, target exe, the running process's exe.
        var target = item.Target != null ? IconService.CleanPath(item.Target) : null;
        if (target != null && target.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase) && File.Exists(target))
        {
            var lnk = ShortcutResolver.Read(target);
            if (lnk != null)
            {
                AddFile(lnk.IconPath);
                AddFile(lnk.Target);
                AddFolder(Path.GetDirectoryName(lnk.Target));
            }
        }
        foreach (var f in new[] { target, item.MatchPath, exeHint })
        {
            if (f == null || !File.Exists(IconService.CleanPath(f))) continue;
            AddFile(f);
            AddFolder(Path.GetDirectoryName(IconService.CleanPath(f)));
        }
        if (target != null && Directory.Exists(target)) AddFolder(target); // stacks

        // 2. Store / MSIX apps keep their logos as PNGs in the package's Assets / Images folders.
        foreach (var d in folders.ToList())
        {
            if (!d.Contains(@"\WindowsApps\", StringComparison.OrdinalIgnoreCase)) continue;
            var pkgRoot = d;
            while (pkgRoot.Length > 3 && !Path.GetFileName(Path.GetDirectoryName(pkgRoot) ?? "").Equals("WindowsApps", StringComparison.OrdinalIgnoreCase))
                pkgRoot = Path.GetDirectoryName(pkgRoot) ?? pkgRoot;
            AddFolder(pkgRoot);
        }

        // 3. Scan the program folders (and up to two levels below) for more exe/dll/ico/png files.
        int files = 0;
        foreach (var dir in folders)
        {
            foreach (var f in SafeEnumerate(dir, depth: 2))
            {
                if (files >= MaxFiles * 4) break;
                var ext = Path.GetExtension(f).ToLowerInvariant();
                if (ImageExts.Contains(ext) || ResourceExts.Contains(ext))
                {
                    AddFile(f);
                    files++;
                }
            }
        }

        // Images: prefer the large logo variants Store packages ship (…targetsize-256, …scale-400).
        foreach (var img in images.OrderByDescending(ImageRank).Take(MaxFiles))
            yield return new IconCandidate(img, 0, false);

        foreach (var res in resources.Take(MaxFiles))
        {
            int count;
            try { count = (int)ExtractIconEx(res, -1, null, null, 0); }
            catch { continue; }
            for (int i = 0; i < Math.Min(count, MaxIconsPerFile); i++)
                yield return new IconCandidate(res, i, true);
        }
    }

    /// <summary>
    /// The folder Browse… should open in: the program's install folder (shortcut target, target exe or
    /// running exe). For Store apps, the package root, which holds the Assets logos. Stacks use their folder.
    /// </summary>
    public static string? ProgramFolder(DockItem item, string? exeHint)
    {
        var target = item.Target != null ? IconService.CleanPath(item.Target) : null;
        if (target != null && Directory.Exists(target)) return target;

        var candidates = new List<string?>();
        if (target != null && target.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase) && File.Exists(target))
            candidates.Add(ShortcutResolver.Read(target)?.Target);
        candidates.Add(target);
        candidates.Add(item.MatchPath);
        candidates.Add(exeHint);

        foreach (var c in candidates)
        {
            if (string.IsNullOrWhiteSpace(c)) continue;
            var file = IconService.CleanPath(c);
            if (!File.Exists(file)) continue;
            var dir = Path.GetDirectoryName(file);
            if (dir == null) continue;
            if (dir.Contains(@"\WindowsApps\", StringComparison.OrdinalIgnoreCase))
            {
                while (dir.Length > 3 && !Path.GetFileName(Path.GetDirectoryName(dir) ?? "").Equals("WindowsApps", StringComparison.OrdinalIgnoreCase))
                    dir = Path.GetDirectoryName(dir) ?? dir;
            }
            return dir;
        }
        return null;
    }

    private static int ImageRank(string path)
    {
        var n = Path.GetFileName(path).ToLowerInvariant();
        int score = 0;
        if (n.Contains("targetsize-256")) score += 50;
        else if (n.Contains("targetsize-96") || n.Contains("targetsize-64")) score += 30;
        if (n.Contains("scale-400") || n.Contains("scale-200")) score += 20;
        if (n.Contains("logo") || n.Contains("icon") || n.Contains("app")) score += 10;
        if (n.Contains("contrast") || n.Contains("lightunplated")) score -= 15;
        if (n.EndsWith(".ico")) score += 25;
        return score;
    }

    private static IEnumerable<string> SafeEnumerate(string dir, int depth)
    {
        string[] entries;
        try { entries = Directory.GetFiles(dir); }
        catch { yield break; }
        foreach (var f in entries) yield return f;
        if (depth <= 0) yield break;
        string[] subs;
        try { subs = Directory.GetDirectories(dir); }
        catch { yield break; }
        foreach (var s in subs)
            foreach (var f in SafeEnumerate(s, depth - 1))
                yield return f;
    }
}
