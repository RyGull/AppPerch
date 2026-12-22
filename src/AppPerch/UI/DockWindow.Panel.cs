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

    /// <summary>Opens, refreshes or closes the hover panel. Runs from the 33 ms poll and after widget updates.</summary>
    private void UpdateWidgetPanel()
    {
        var e = PanelEntry();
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
            _panelDirty = false;
            var panel = WidgetRenderer.BuildPanel(e.Item, _widgetState, _theme, DipScale);
            if (panel == null)
            {
                _widgetPanel.HidePanel();
                return;
            }
            _widgetPanel.SetContent(e, panel);
        }
        PlaceWidgetPanel();
    }

    /// <summary>Keeps an open panel beside its icon while the zoom animates.</summary>
    private void PlaceWidgetPanel()
    {
        if (_widgetPanel.Owner_ is not { } owner || !_entries.Contains(owner)) return;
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

    /// <summary>A widget's label is replaced by its panel.</summary>
    private static bool ShowsPanelInsteadOfLabel(DockEntry e) => WidgetRenderer.HasPanel(e.Item);
}
