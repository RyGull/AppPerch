using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Windows.Media;

namespace AppPerch.Models;

public enum BackdropStyle
{
    /// <summary>No shelf at all: icons float.</summary>
    None,
    /// <summary>Flat colour drawn by the dock (works everywhere).</summary>
    Solid,
    /// <summary>Vertical gradient drawn by the dock, RocketDock-style glossy shelf.</summary>
    Gradient,
    /// <summary>Windows 11 acrylic (falls back to Win10 acrylic accent).</summary>
    Acrylic,
    /// <summary>Windows 11 Mica (falls back to Acrylic on Win10).</summary>
    Mica,
    /// <summary>Plain gaussian blur behind (Win10 accent blur).</summary>
    Blur,
}

public enum IndicatorStyle { Dot, Bar, Glow, None }

/// <summary>
/// Visual theme. Colours are strings ("#AARRGGBB" or "#RRGGBB") so theme files stay hand-editable.
/// </summary>
public sealed class DockTheme
{
    public string Name { get; set; } = "Custom";
    public bool IsDark { get; set; } = true;

    public BackdropStyle Backdrop { get; set; } = BackdropStyle.Acrylic;
    public string BackgroundColor { get; set; } = "#99202020";
    public string BackgroundColor2 { get; set; } = "#CC101010";
    public string BorderColor { get; set; } = "#33FFFFFF";
    public double BorderThickness { get; set; } = 1;
    public double CornerRadius { get; set; } = 16;
    public double Padding { get; set; } = 8;
    /// <summary>Draw a highlight line along the inner top of the shelf.</summary>
    public bool TopHighlight { get; set; } = true;

    public IndicatorStyle Indicator { get; set; } = IndicatorStyle.Dot;
    public string IndicatorColor { get; set; } = "#E6FFFFFF";
    public string ActiveIndicatorColor { get; set; } = "accent";

    public string LabelBackground { get; set; } = "#E6202020";
    public string LabelForeground { get; set; } = "#FFFFFFFF";
    public string LabelFont { get; set; } = "Segoe UI Variable Text, Segoe UI";
    public double LabelFontSize { get; set; } = 12;

    public string SeparatorColor { get; set; } = "#40FFFFFF";
    public string WidgetForeground { get; set; } = "#FFFFFFFF";
    public string WidgetAccent { get; set; } = "accent";

    public bool IconShadow { get; set; } = true;
    public bool Reflection { get; set; }
    public double ReflectionOpacity { get; set; } = 0.25;

    // ---------- colour helpers ----------
    public static Color AccentColor { get; set; } = Color.FromRgb(0x00, 0x78, 0xD4);

    public static Color ParseColor(string? value, Color fallback)
    {
        if (string.IsNullOrWhiteSpace(value)) return fallback;
        if (value.Equals("accent", StringComparison.OrdinalIgnoreCase)) return AccentColor;
        try
        {
            return (Color)ColorConverter.ConvertFromString(value);
        }
        catch
        {
            return fallback;
        }
    }

    public Color Bg => ParseColor(BackgroundColor, Colors.Transparent);
    public Color Bg2 => ParseColor(BackgroundColor2, Bg);
    public Color Border => ParseColor(BorderColor, Colors.Transparent);
    public Color Ind => ParseColor(IndicatorColor, Colors.White);
    public Color ActiveInd => ParseColor(ActiveIndicatorColor, AccentColor);
    public Color LabelBg => ParseColor(LabelBackground, Color.FromArgb(0xE6, 0x20, 0x20, 0x20));
    public Color LabelFg => ParseColor(LabelForeground, Colors.White);
    public Color Separator => ParseColor(SeparatorColor, Color.FromArgb(0x40, 0xFF, 0xFF, 0xFF));
    public Color WidgetFg => ParseColor(WidgetForeground, Colors.White);
    public Color WidgetAcc => ParseColor(WidgetAccent, AccentColor);

    public DockTheme Clone() =>
        JsonSerializer.Deserialize<DockTheme>(JsonSerializer.Serialize(this, DockSettings.JsonOptions), DockSettings.JsonOptions)!;

    // ---------- built-in + user themes ----------
    public static IReadOnlyList<DockTheme> BuiltIn { get; } = new List<DockTheme>
    {
        new()
        {
            Name = "Fluent Dark", IsDark = true, Backdrop = BackdropStyle.Acrylic,
            BackgroundColor = "#80202020", BorderColor = "#30FFFFFF", CornerRadius = 18,
        },
        new()
        {
            Name = "Fluent Light", IsDark = false, Backdrop = BackdropStyle.Acrylic,
            BackgroundColor = "#B0F3F3F3", BorderColor = "#40000000", CornerRadius = 18,
            IndicatorColor = "#CC1F1F1F", LabelBackground = "#F2F9F9F9", LabelForeground = "#FF1A1A1A",
            SeparatorColor = "#30000000", WidgetForeground = "#FF1A1A1A",
        },
        new()
        {
            Name = "Mica", IsDark = true, Backdrop = BackdropStyle.Mica,
            BackgroundColor = "#00000000", BorderColor = "#28FFFFFF", CornerRadius = 14,
        },
        new()
        {
            Name = "Glass", IsDark = true, Backdrop = BackdropStyle.Blur,
            BackgroundColor = "#30FFFFFF", BorderColor = "#60FFFFFF", CornerRadius = 22,
            Indicator = IndicatorStyle.Glow,
        },
        new()
        {
            Name = "Classic Shelf", IsDark = true, Backdrop = BackdropStyle.Gradient,
            BackgroundColor = "#B0505660", BackgroundColor2 = "#E0181A1E", BorderColor = "#80A0A8B0",
            CornerRadius = 6, Reflection = true, Indicator = IndicatorStyle.Glow,
            ActiveIndicatorColor = "#FF9AD0FF",
        },
        new()
        {
            Name = "Minimal", IsDark = true, Backdrop = BackdropStyle.None,
            BackgroundColor = "#00000000", BorderColor = "#00000000", TopHighlight = false,
            Indicator = IndicatorStyle.Bar,
        },
        new()
        {
            Name = "Solid Dark", IsDark = true, Backdrop = BackdropStyle.Solid,
            BackgroundColor = "#F01C1C1E", BorderColor = "#20FFFFFF", CornerRadius = 12,
        },
    };

    public static List<DockTheme> LoadAll()
    {
        var list = BuiltIn.Select(t => t.Clone()).ToList();
        try
        {
            Directory.CreateDirectory(DockSettings.ThemesDirectory);
            foreach (var file in Directory.EnumerateFiles(DockSettings.ThemesDirectory, "*.json"))
            {
                try
                {
                    var t = JsonSerializer.Deserialize<DockTheme>(File.ReadAllText(file), DockSettings.JsonOptions);
                    if (t == null) continue;
                    if (string.IsNullOrWhiteSpace(t.Name)) t.Name = Path.GetFileNameWithoutExtension(file);
                    list.RemoveAll(x => x.Name.Equals(t.Name, StringComparison.OrdinalIgnoreCase));
                    list.Add(t);
                }
                catch (Exception ex)
                {
                    Services.Log.Write($"Theme '{file}' failed to load: {ex.Message}");
                }
            }
        }
        catch (Exception ex)
        {
            Services.Log.Write("Theme directory error: " + ex.Message);
        }
        return list;
    }

    public void SaveToThemesFolder()
    {
        Directory.CreateDirectory(DockSettings.ThemesDirectory);
        var safe = string.Concat(Name.Split(Path.GetInvalidFileNameChars()));
        File.WriteAllText(Path.Combine(DockSettings.ThemesDirectory, safe + ".json"),
            JsonSerializer.Serialize(this, DockSettings.JsonOptions));
    }
}
