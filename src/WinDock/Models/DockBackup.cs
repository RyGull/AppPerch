using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace WinDock.Models;

/// <summary>
/// A full backup: every dock's settings (main dock first) plus the custom themes they use. Files exported
/// by WinDock before 0.8 hold a single dock's <see cref="DockSettings"/>; <see cref="Read"/> takes both.
/// Custom icon images (%APPDATA%\WinDock\Icons) are referenced by path and not included.
/// </summary>
public sealed class DockBackup
{
    public const int CurrentFormat = 1;

    /// <summary>Marks the file as a full backup and gives its format version.</summary>
    public int WinDockBackup { get; set; } = CurrentFormat;
    public string? AppVersion { get; set; }
    public DateTime Exported { get; set; }
    public List<DockSettings> Docks { get; set; } = new();
    public List<DockTheme> Themes { get; set; } = new();

    public static DockBackup Create(IEnumerable<DockSettings> docks, string appVersion)
    {
        var list = docks.OrderByDescending(d => d.IsPrimary).Select(d => d.Clone()).ToList();
        var builtIn = DockTheme.BuiltIn.Select(t => t.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var used = list.Select(d => d.ThemeName).Where(n => !builtIn.Contains(n)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return new DockBackup
        {
            AppVersion = appVersion,
            Exported = DateTime.Now,
            Docks = list,
            Themes = DockTheme.LoadAll().Where(t => used.Contains(t.Name)).ToList(),
        };
    }

    public void Write(string path) => File.WriteAllText(path, JsonSerializer.Serialize(this, DockSettings.JsonOptions));

    /// <summary>Reads a full backup, or a single dock's settings exported by an older WinDock.</summary>
    public static (DockBackup? backup, DockSettings? single) Read(string path)
    {
        var json = File.ReadAllText(path);
        using (var doc = JsonDocument.Parse(json))
        {
            bool isBackup = doc.RootElement.ValueKind == JsonValueKind.Object
                && doc.RootElement.EnumerateObject().Any(p => p.Name.Equals(nameof(WinDockBackup), StringComparison.OrdinalIgnoreCase));
            if (!isBackup)
                return (null, JsonSerializer.Deserialize<DockSettings>(json, DockSettings.JsonOptions) ?? throw new InvalidDataException("Empty file"));
        }

        var b = JsonSerializer.Deserialize<DockBackup>(json, DockSettings.JsonOptions) ?? throw new InvalidDataException("Empty file");
        if (b.WinDockBackup > CurrentFormat)
            throw new InvalidDataException($"This backup is from a newer WinDock ({b.AppVersion}). Update WinDock to import it.");
        if (b.Docks.Count == 0) throw new InvalidDataException("The backup has no docks.");
        return (b, null);
    }
}
