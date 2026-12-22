using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace AppPerch.Models;

public enum DockEdge { Bottom, Top, Left, Right }

public enum AutoHideMode
{
    /// <summary>Always visible.</summary>
    Never,
    /// <summary>Hide when the cursor leaves; show when it touches the screen edge.</summary>
    AutoHide,
    /// <summary>Hide only when the foreground window overlaps the dock.</summary>
    Intelligent,
    /// <summary>Reserve screen space like the taskbar (AppBar) so maximized windows stop short of the dock.</summary>
    ReserveSpace,
}

public enum DockLayer { Topmost, Normal, Desktop }

/// <summary>What brings a dock that sits behind windows to the front.</summary>
public enum RaiseTrigger { ScreenEdge, Hover }

public enum MultiWindowClick { Cycle, ShowList, MinimizeAll }

public enum ZoomStyle { Smooth, Parabolic, None }

public enum LaunchAnimation { Bounce, Pulse, None }

/// <summary>What a dock icon does when its app flashes its taskbar button (FlashWindowEx).</summary>
public enum AttentionAlert { Bounce, Pulse, HighlightOnly, Off }

public sealed class DockSettings
{
    // General
    public int SchemaVersion { get; set; } = 1;
    public bool StartWithWindows { get; set; }
    /// <summary>App-wide (main dock): look for a new release at start and once a day.</summary>
    public bool CheckForUpdates { get; set; } = true;
    /// <summary>App-wide (main dock): install a new release as soon as it's found instead of offering it.</summary>
    public bool InstallUpdatesAutomatically { get; set; }
    /// <summary>-1 = primary monitor, otherwise index into the monitor list.</summary>
    public int MonitorIndex { get; set; } = -1;
    public DockEdge Edge { get; set; } = DockEdge.Bottom;
    /// <summary>Offset from centre along the edge, as a percentage (-50..50).</summary>
    public double CenterOffsetPercent { get; set; }
    /// <summary>Gap between dock and the screen edge in DIPs.</summary>
    public double EdgeMargin { get; set; } = 6;
    public DockLayer Layer { get; set; } = DockLayer.Topmost;
    public string ToggleHotkey { get; set; } = "Ctrl+Alt+D";
    public bool LockItems { get; set; }
    /// <summary>When the layer isn't "always on top", hovering the dock brings it above other windows until the cursor leaves.</summary>
    public bool RaiseOnHover { get; set; } = true;
    /// <summary>How long the cursor must rest on the dock before it's brought to the front.</summary>
    public int RaiseDelayMs { get; set; } = 500;
    public RaiseTrigger RaiseTrigger { get; set; } = RaiseTrigger.ScreenEdge;

    // Behaviour
    public AutoHideMode AutoHide { get; set; } = AutoHideMode.Never;
    public int HideDelayMs { get; set; } = 600;
    public int ShowDelayMs { get; set; } = 150;
    public bool ShowRunningApps { get; set; } = true;
    public bool ClickActiveToMinimize { get; set; } = true;
    public MultiWindowClick MultiWindowClick { get; set; } = MultiWindowClick.Cycle;
    public bool MiddleClickNewInstance { get; set; } = true;
    public LaunchAnimation LaunchAnimation { get; set; } = LaunchAnimation.Bounce;
    public bool HideOnFullscreen { get; set; } = true;
    public bool ShowWindowPreviews { get; set; } = true;
    public int PreviewDelayMs { get; set; } = 650;
    /// <summary>Scroll the mouse wheel over a running app to cycle its windows.</summary>
    public bool WheelCyclesWindows { get; set; } = true;
    /// <summary>Bounce or pulse an app's icon, then keep it highlighted, while the app asks for attention.</summary>
    public AttentionAlert AttentionAlert { get; set; } = AttentionAlert.Bounce;

    // Appearance
    public string ThemeName { get; set; } = "Fluent Dark";
    public bool FollowSystemTheme { get; set; } = true;
    public bool UseAccentColor { get; set; } = true;
    public double IconSize { get; set; } = 48;
    public double IconSpacing { get; set; } = 8;
    public ZoomStyle Zoom { get; set; } = ZoomStyle.Smooth;
    /// <summary>Peak scale under the cursor (1.0 disables magnification).</summary>
    public double ZoomFactor { get; set; } = 1.7;
    /// <summary>How many neighbouring icons the zoom spreads across, in icon widths.</summary>
    public double ZoomRange { get; set; } = 2.5;
    /// <summary>Easing speed of zoom animation (0.05 slow .. 1 instant).</summary>
    public double AnimationSpeed { get; set; } = 0.35;
    /// <summary>Grow the shelf with magnified icons (macOS-style). Off keeps the shelf still, which avoids blur-window lag.</summary>
    public bool StretchShelfOnZoom { get; set; }
    public bool ShowLabels { get; set; } = true;
    public bool ShowIndicators { get; set; } = true;
    public bool ShowWindowCountBadge { get; set; } = true;
    public double Opacity { get; set; } = 1.0;
    public bool TemperatureFahrenheit { get; set; }
    /// <summary>
    /// Network widget shows bits per second (Mb/s, as internet plans and speed tests quote them) instead
    /// of bytes (MB/s). On by default; settings files always store it, so existing docks keep their choice.
    /// </summary>
    public bool NetworkBits { get; set; } = true;

    public List<DockItem> Items { get; set; } = new();

    // ---------- persistence ----------
    [JsonIgnore]
    public static string DataDirectory =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "AppPerch");

    [JsonIgnore]
    public static string SettingsPath => Path.Combine(DataDirectory, "settings.json");

    [JsonIgnore]
    public static string ThemesDirectory => Path.Combine(DataDirectory, "Themes");

    [JsonIgnore]
    public static string IconsDirectory => Path.Combine(DataDirectory, "Icons");

    public static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() },
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    [JsonIgnore]
    public static string DocksDirectory => Path.Combine(DataDirectory, "docks");

    /// <summary>File this dock's settings live in. Null = the main dock (settings.json).</summary>
    [JsonIgnore]
    public string? FilePath { get; set; }

    [JsonIgnore]
    public bool IsPrimary => FilePath == null || string.Equals(FilePath, SettingsPath, StringComparison.OrdinalIgnoreCase);

    [JsonIgnore]
    public string DisplayName => (IsPrimary ? "Main" : Edge.ToString()) + " dock"
        + (MonitorIndex >= 0 ? $" (monitor {MonitorIndex + 1})" : "");

    /// <summary>Loads the main dock's settings (creating defaults on first run).</summary>
    public static DockSettings Load()
    {
        var s = LoadFile(SettingsPath);
        if (s != null)
        {
            if (s.Items.Any(i => string.Equals(i.IconPath, AppIconPath, StringComparison.OrdinalIgnoreCase))) WriteAppIcon();
            return s;
        }
        var d = CreateDefault();
        d.Save();
        return d;
    }

    /// <summary>Loads every extra dock from %APPDATA%\AppPerch\docks\*.json.</summary>
    public static List<DockSettings> LoadExtraDocks()
    {
        var list = new List<DockSettings>();
        try
        {
            if (!Directory.Exists(DocksDirectory)) return list;
            foreach (var f in Directory.GetFiles(DocksDirectory, "*.json").OrderBy(f => File.GetCreationTimeUtc(f)))
            {
                var s = LoadFile(f);
                if (s != null) list.Add(s);
            }
        }
        catch (Exception ex)
        {
            Services.Log.Write("Loading extra docks failed: " + ex.Message);
        }
        return list;
    }

    private static DockSettings? LoadFile(string path)
    {
        try
        {
            if (!File.Exists(path)) return null;
            var s = JsonSerializer.Deserialize<DockSettings>(File.ReadAllText(path), JsonOptions);
            if (s == null) return null;
            s.FilePath = path;
            s.Normalize();
            return s;
        }
        catch (Exception ex)
        {
            // Corrupt settings: keep a copy for the user and skip / start fresh.
            try { File.Copy(path, path + ".corrupt", true); } catch { }
            Services.Log.Write($"Settings load failed ({path}): {ex.Message}");
            return null;
        }
    }

    /// <summary>A new extra dock: no running apps (those stay on the main dock), no hotkey, a clock to start with.</summary>
    public static DockSettings CreateExtraDock(DockEdge edge, int monitorIndex)
    {
        var s = new DockSettings
        {
            Edge = edge,
            MonitorIndex = monitorIndex,
            ShowRunningApps = false,
            ToggleHotkey = string.Empty,
            FilePath = Path.Combine(DocksDirectory, $"dock-{Guid.NewGuid():N}.json"),
        };
        s.Items.Add(DockItem.CreateWidget(WidgetKind.Clock));
        s.Normalize();
        return s;
    }

    /// <summary>%APPDATA% path of AppPerch's own icon, as the project-page item stores it.</summary>
    private static readonly string AppIconPath = Path.Combine("%APPDATA%", "AppPerch", "Icons", "AppPerch.png");

    /// <summary>
    /// Writes AppPerch's own icon (embedded PNG) to the Icons folder for the project-page item and returns
    /// it as an %APPDATA% path, so the item survives the profile moving. Rewrites the file when it differs
    /// from the embedded icon, so an upgrade with a new icon updates the item. Null if it can't be written.
    /// </summary>
    private static string? WriteAppIcon()
    {
        const string name = "AppPerch.png";
        try
        {
            using var res = typeof(DockSettings).Assembly.GetManifestResourceStream(name);
            if (res == null) return null;
            var bytes = new byte[res.Length];
            res.ReadExactly(bytes);
            string file = Path.Combine(IconsDirectory, name);
            if (!File.Exists(file) || !File.ReadAllBytes(file).AsSpan().SequenceEqual(bytes))
            {
                Directory.CreateDirectory(IconsDirectory);
                File.WriteAllBytes(file, bytes);
            }
            return AppIconPath;
        }
        catch (Exception ex)
        {
            Services.Log.Write("Couldn't write the AppPerch icon: " + ex.Message);
            return null;
        }
    }

    public void Save()
    {
        var path = FilePath ?? SettingsPath;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(this, JsonOptions));
        File.Move(tmp, path, true);
    }

    public void DeleteFile()
    {
        if (IsPrimary || FilePath == null) return;
        try { File.Delete(FilePath); } catch (Exception ex) { Services.Log.Write("Delete dock failed: " + ex.Message); }
    }

    public DockSettings Clone()
    {
        var json = JsonSerializer.Serialize(this, JsonOptions);
        var c = JsonSerializer.Deserialize<DockSettings>(json, JsonOptions)!;
        c.FilePath = FilePath;
        return c;
    }

    public void Normalize()
    {
        IconSize = Math.Clamp(IconSize, 16, 256);
        IconSpacing = Math.Clamp(IconSpacing, 0, 64);
        ZoomFactor = Math.Clamp(ZoomFactor, 1.0, 3.0);
        ZoomRange = Math.Clamp(ZoomRange, 1.0, 6.0);
        AnimationSpeed = Math.Clamp(AnimationSpeed, 0.05, 1.0);
        Opacity = Math.Clamp(Opacity, 0.2, 1.0);
        CenterOffsetPercent = Math.Clamp(CenterOffsetPercent, -50, 50);
        EdgeMargin = Math.Clamp(EdgeMargin, 0, 200);
        HideDelayMs = Math.Clamp(HideDelayMs, 0, 10000);
        ShowDelayMs = Math.Clamp(ShowDelayMs, 0, 5000);
        RaiseDelayMs = Math.Clamp(RaiseDelayMs, 0, 5000);
        Items ??= new();
        foreach (var i in Items) if (string.IsNullOrEmpty(i.Id)) i.Id = Guid.NewGuid().ToString("N");
    }

    /// <summary>Project page, first item on a new main dock. Change it when the project gets its own website.</summary>
    public const string ProjectUrl = "https://github.com/RyGull/AppPerch";

    public static DockSettings CreateDefault()
    {
        var s = new DockSettings();
        string win = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        s.Items.Add(new DockItem { Kind = DockItemKind.App, Target = ProjectUrl, Label = "AppPerch on GitHub", IconPath = WriteAppIcon() });
        s.Items.Add(DockItem.App(Path.Combine(win, "explorer.exe"), "File Explorer"));
        s.Items.Add(DockItem.App("ms-settings:", "Settings"));
        s.Items.Add(DockItem.App(Path.Combine(win, "System32", "notepad.exe"), "Notepad"));
        s.Items.Add(DockItem.App(Path.Combine(win, "System32", "cmd.exe"), "Command Prompt"));
        s.Items.Add(new DockItem { Kind = DockItemKind.Separator });
        s.Items.Add(DockItem.Stack(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) + "\\Downloads", "Downloads"));
        s.Items.Add(DockItem.Stack(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "Documents"));
        s.Items.Add(new DockItem { Kind = DockItemKind.Separator });
        s.Items.Add(DockItem.CreateWidget(WidgetKind.Clock));
        s.Items.Add(DockItem.CreateWidget(WidgetKind.RecycleBin));
        s.Normalize();
        return s;
    }
}
