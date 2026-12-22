using System.Linq;
using AppPerch.Models;
using AppPerch.Widgets;

namespace AppPerch.UI;

public sealed partial class DockWindow
{
    /// <summary>Seconds the cursor rests on a widget before its panel opens (moving between widgets is instant once open).</summary>
    private const double PanelDelay = 0.3;

    private DockEntry? _panelCandidate;
    private double _panelCandidateSince;
    /// <summary>Widget data or the theme changed: rebuild the open panel on the next poll.</summary>
    private bool _panelDirty;

    /// <summary>The widget under the cursor whose panel may show now, or null.</summary>
    private DockEntry? PanelEntry()
    {
        if (!_settings.ShowLabels || !_hovering || _dragEntry != null || _menuOpenCount > 0 || _openStack != null
            || _externalDragActive || _preview.IsShowing || _hideProgress > 0.01) return null;
        int i = HoveredIndex();
        if (i < 0) return null;
        var e = _entries[i];
        return !e.IsSeparator && WidgetRenderer.HasPanel(e.Item) ? e : null;
    }

    /// <summary>Seconds a panel with controls stays open after the cursor leaves the icon, to reach it across the gap.</summary>
    private const double PanelGrace = 0.35;

    private double _panelLeftAt = -1;
    /// <summary>The now playing state the open panel was built from; a new one rebuilds it.</summary>
    private Services.MediaInfo? _panelMedia;

    /// <summary>The cursor is on an open panel with controls (or dragging its slider): it stays open and still.</summary>
    private bool OnInteractivePanel =>
        _widgetPanel.IsShowing && _widgetPanel.IsInteractive && (_widgetPanel.IsDragging || _widgetPanel.ContainsCursor(12));

    /// <summary>Opens, refreshes or closes the hover panel. Runs from the 33 ms poll and after widget updates.</summary>
    private void UpdateWidgetPanel()
    {
        if (_widgetPanel.Owner_ is { Item.Widget: WidgetKind.Media } && !ReferenceEquals(Services.MediaService.Current, _panelMedia))
            _panelDirty = true;

        if (OnInteractivePanel && _menuOpenCount == 0)
        {
            _panelLeftAt = -1;
            if (_panelDirty && _widgetPanel.Owner_ is { } owner) RebuildPanel(owner);
            return;
        }

        var e = PanelEntry();
        if (e == null && _widgetPanel.IsShowing && _widgetPanel.IsInteractive && _menuOpenCount == 0 && _dragEntry == null)
        {
            // Crossing from the icon to the panel: keep it open briefly.
            if (_panelLeftAt < 0) _panelLeftAt = Now;
            if (Now - _panelLeftAt < PanelGrace) return;
        }
        _panelLeftAt = -1;
        if (e != _panelCandidate)
        {
            _panelCandidate = e;
            _panelCandidateSince = Now;
        }
        if (e == null)
        {
            _widgetPanel.HidePanel();
            return;
        }
        if (!_widgetPanel.IsShowing && Now - _panelCandidateSince < PanelDelay) return;

        if (_widgetPanel.Owner_ != e || _panelDirty)
        {
            if (!RebuildPanel(e)) return;
        }
        PlaceWidgetPanel();
    }

    private bool RebuildPanel(DockEntry e)
    {
        _panelDirty = false;
        _panelMedia = Services.MediaService.Current;
        var panel = WidgetRenderer.BuildPanel(e.Item, _widgetState, _theme, DipScale);
        if (panel == null)
        {
            _widgetPanel.HidePanel();
            return false;
        }
        _widgetPanel.SetContent(e, panel);
        return true;
    }

    /// <summary>A control on the now playing panel was used.</summary>
    private void OnPanelControl(string id, double value)
    {
        var m = Services.MediaService.Current;
        switch (id)
        {
            case WidgetRenderer.MediaPrevious: _ = AfterMedia(Services.MediaService.Previous()); break;
            case WidgetRenderer.MediaPlayPause: _ = AfterMedia(Services.MediaService.TogglePlayPause()); break;
            case WidgetRenderer.MediaNext: _ = AfterMedia(Services.MediaService.Next()); break;
            case WidgetRenderer.MediaMute: if (m != null) Services.AppAudio.ToggleMute(m); break;
            case WidgetRenderer.MediaVolume: if (m != null) Services.AppAudio.SetLevel(m, value); break;
        }
        _panelDirty = true;
        if (_widgetPanel.Owner_ is { } owner) RebuildPanel(owner);
    }

    /// <summary>Reads the new playback state as soon as the app has acted on the command.</summary>
    private static async System.Threading.Tasks.Task AfterMedia(System.Threading.Tasks.Task command)
    {
        await command;
        Services.MediaService.Get();
    }

    /// <summary>Keeps an open panel beside its icon while the zoom animates (but still while the cursor is on it).</summary>
    private void PlaceWidgetPanel()
    {
        if (_widgetPanel.Owner_ is not { } owner || !_entries.Contains(owner) || OnInteractivePanel) return;
        _widgetPanel.Place(ToScreen(owner.IconRect), _settings.Edge, _monitor);
    }

    /// <summary>Smoke test: screen centre (px) of the first widget with a panel, or null.</summary>
    public (int x, int y)? SmokePanelTarget()
    {
        var e = _entries.FirstOrDefault(x => !x.IsSeparator && WidgetRenderer.HasPanel(x.Item));
        if (e == null) return null;
        var r = ToScreen(e.IconRect);
        return ((r.Left + r.Right) / 2, (r.Top + r.Bottom) / 2);
    }

    public bool WidgetPanelShowing => _widgetPanel.IsShowing;

    /// <summary>Auto-hide waits while a panel with controls is open.</summary>
    private bool PanelKeepsDockOpen => _widgetPanel.IsShowing && _widgetPanel.IsInteractive;

    /// <summary>A widget's label is replaced by its panel.</summary>
    private static bool ShowsPanelInsteadOfLabel(DockEntry e) => WidgetRenderer.HasPanel(e.Item);
}
