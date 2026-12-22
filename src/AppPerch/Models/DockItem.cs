using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json.Serialization;

namespace AppPerch.Models;

public enum DockItemKind { App, Stack, Separator, Widget }

public enum WidgetKind { Clock, Cpu, Memory, RecycleBin, Power, ShowDesktop, Battery, Gpu, CpuTemp, GpuTemp, MemoryTemp, Network, CpuCombo, GpuCombo, MemoryCombo, Snip, KillSwitch, Volume, Weather, Media }

public enum ClockClick { CalendarFlyout, OutlookCalendar, ClockApp }

public enum StackView { Grid, Fan, List }

public enum StackSort { Name, DateModified, DateCreated, Kind }

public sealed class DockItem
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public DockItemKind Kind { get; set; }

    /// <summary>Display name. Empty = derive from target.</summary>
    public string? Label { get; set; }

    /// <summary>App: exe, .lnk, URL/URI, shell: path. Stack: folder path.</summary>
    public string? Target { get; set; }
    public string? Arguments { get; set; }
    public string? WorkingDirectory { get; set; }
    public bool RunAsAdmin { get; set; }

    /// <summary>Optional custom icon: .png/.ico/.exe/.dll path. For .exe/.dll, IconIndex picks the resource.</summary>
    public string? IconPath { get; set; }
    public int IconIndex { get; set; }

    // Stacks
    public StackView StackView { get; set; } = StackView.Grid;
    public StackSort StackSort { get; set; } = StackSort.Name;
    public bool StackSortDescending { get; set; }
    /// <summary>Show the folder icon instead of a preview of its newest items.</summary>
    public bool StackShowFolderIcon { get; set; }

    // Widgets
    public WidgetKind Widget { get; set; }
    /// <summary>Clock format string, e.g. "HH:mm" or "h:mm tt".</summary>
    public string? Format { get; set; }

    /// <summary>Clock: show AM/PM (null = follow the Windows time format).</summary>
    public bool? ShowAmPm { get; set; }

    /// <summary>Kill switch: adapters this widget disabled (restored on the next toggle). Null/empty = network live.</summary>
    public List<string>? KillSwitchDisabled { get; set; }

    /// <summary>Kill switch: also disable Wi-Fi adapters, not just Ethernet.</summary>
    public bool KillSwitchWifi { get; set; }

    /// <summary>Weather: place name as shown (e.g. "Dallas, Texas, United States"), and its coordinates.</summary>
    public string? WeatherPlace { get; set; }
    public double? WeatherLatitude { get; set; }
    public double? WeatherLongitude { get; set; }

    /// <summary>Clock: what a click opens.</summary>
    public ClockClick ClockClick { get; set; } = ClockClick.CalendarFlyout;

    /// <summary>
    /// Executable path that running windows are matched against. Cached when the item is
    /// created (resolves .lnk targets) so the window tracker doesn't hit COM on every poll.
    /// </summary>
    public string? MatchPath { get; set; }

    [JsonIgnore]
    public string DisplayName
    {
        get
        {
            if (!string.IsNullOrWhiteSpace(Label)) return Label!;
            return Kind switch
            {
                DockItemKind.Widget => Widget switch
                {
                    WidgetKind.RecycleBin => "Recycle Bin",
                    WidgetKind.ShowDesktop => "Show Desktop",
                    WidgetKind.Cpu => "CPU",
                    WidgetKind.Gpu => "GPU",
                    WidgetKind.CpuTemp => "CPU temperature",
                    WidgetKind.GpuTemp => "GPU temperature",
                    WidgetKind.MemoryTemp => "Memory temperature",
                    WidgetKind.Network => "Network",
                    WidgetKind.CpuCombo => "CPU (usage + temperature)",
                    WidgetKind.GpuCombo => "GPU (usage + temperature)",
                    WidgetKind.MemoryCombo => "Memory (usage + temperature)",
                    WidgetKind.Snip => "Snipping Tool",
                    WidgetKind.KillSwitch => "Network kill switch",
                    WidgetKind.Volume => "Volume",
                    WidgetKind.Weather => "Weather",
                    WidgetKind.Media => "Now playing",
                    _ => Widget.ToString(),
                },
                DockItemKind.Separator => string.Empty,
                _ => NameFromTarget(Target),
            };
        }
    }

    public static string NameFromTarget(string? target)
    {
        if (string.IsNullOrWhiteSpace(target)) return "Item";
        if (target.Contains("://") || target.EndsWith(':')) return target.TrimEnd(':', '/');
        try
        {
            var trimmed = target.TrimEnd('\\', '/');
            var name = Path.GetFileNameWithoutExtension(trimmed);
            return string.IsNullOrEmpty(name) ? trimmed : name;
        }
        catch
        {
            return target;
        }
    }

    public static DockItem App(string target, string? label = null) => new()
    {
        Kind = DockItemKind.App,
        Target = target,
        Label = label,
        MatchPath = Services.ShortcutResolver.ResolveMatchPath(target),
    };

    public static DockItem Stack(string folder, string? label = null) => new()
    {
        Kind = DockItemKind.Stack,
        Target = folder,
        Label = label,
    };

    public static DockItem CreateWidget(WidgetKind kind) => new()
    {
        Kind = DockItemKind.Widget,
        Widget = kind,
    };
}
