using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using AppPerch.Models;
using AppPerch.Services;

namespace AppPerch.UI;

/// <summary>
/// One thing drawn on the dock: a pinned item, an auto separator, or a running unpinned app.
/// Holds per-frame animation state, which survives rebuilds because entries are keyed.
/// </summary>
public sealed class DockEntry
{
    public DockEntry(DockItem item, bool pinned, string key)
    {
        Item = item;
        IsPinned = pinned;
        Key = key;
    }

    public string Key { get; }
    public DockItem Item { get; }
    public bool IsPinned { get; }
    public bool IsAutoSeparator { get; init; }

    public List<AppWindow> Windows { get; set; } = new();
    public ImageSource? Icon { get; set; }

    /// <summary>Stack preview: newest items in the folder (front first).</summary>
    public List<ImageSource> StackPreview { get; set; } = new();
    public DateTime StackStamp { get; set; }

    // animation state
    public double Scale { get; set; } = 1;
    public double TargetScale { get; set; } = 1;
    public double BounceStart { get; set; } = -1;
    public double BounceUntil { get; set; } = -1;
    public double Appear { get; set; } // 0 → 1 fade/scale-in for new entries
    /// <summary>When one of the app's windows started asking for attention (dock clock, s); -1 = not asking.</summary>
    public double AttentionSince { get; set; } = -1;

    // layout (DIPs, window coordinates)
    public double RestStart { get; set; }
    public double RestLength { get; set; }
    public double CurStart { get; set; }
    public double CurLength { get; set; }
    public Rect IconRect { get; set; }

    public bool IsSeparator => Item.Kind == DockItemKind.Separator || IsAutoSeparator;
    public bool IsRunning => Windows.Count > 0;

    public string Label
    {
        get
        {
            if (!IsPinned && Windows.Count == 1 && !string.IsNullOrWhiteSpace(Windows[0].Title))
                return Windows[0].Title.Length > 60 ? Windows[0].Title[..57] + "…" : Windows[0].Title;
            return Item.DisplayName;
        }
    }

    public bool ContainsWindow(IntPtr hwnd) => Windows.Any(w => w.Handle == hwnd);

    public void LoadIcon()
    {
        switch (Item.Kind)
        {
            case DockItemKind.App:
                Icon = IconService.Get(Item.Target, Item.IconPath, Item.IconIndex)
                    ?? (Item.MatchPath != null ? IconService.Get(Item.MatchPath) : null)
                    ?? IconService.LoadStock(2); // SIID_APPLICATION
                break;
            case DockItemKind.Stack:
                Icon = IconService.Get(Item.Target, Item.IconPath, Item.IconIndex) ?? IconService.LoadStock(3); // SIID_FOLDER
                break;
            default:
                Icon = string.IsNullOrEmpty(Item.IconPath) ? null : IconService.Get(null, Item.IconPath, Item.IconIndex);
                break;
        }
    }
}
