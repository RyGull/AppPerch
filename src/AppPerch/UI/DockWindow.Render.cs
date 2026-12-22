using System;
using System.Globalization;
using System.Windows;
using System.Windows.Media;
using AppPerch.Models;
using AppPerch.Widgets;

namespace AppPerch.UI;

public sealed partial class DockWindow
{
    private static readonly Brush HitBrush = Frozen(new SolidColorBrush(Color.FromArgb(1, 0, 0, 0)));

    private static T Frozen<T>(T f) where T : Freezable
    {
        f.Freeze();
        return f;
    }

    private void Render(DrawingContext dc)
    {
        if (_rendering == false) Step(0); // layout for out-of-band invalidations (widget ticks, resize)
        if (_hideProgress >= 0.999 && !_hovering) return;

        var theme = _theme;
        var shelf = ShelfRect();
        double radius = BackdropWindow.EffectiveRadius(theme);

        // Invisible hit area over the zoomed zone so clicks between enlarged icons land on the dock.
        if (_hovering || _dragEntry != null || _externalDragActive)
        {
            double zoneV = EdgeGap + Pad + IconSize * MaxScale + 10;
            dc.DrawRectangle(HitBrush, null, UVRect(Math.Min(_rowStartU, _shelfStartU) - 4, 0, Math.Max(_rowEndU, _shelfEndU) - Math.Min(_rowStartU, _shelfStartU) + 8, zoneV));
        }

        DrawShelf(dc, theme, shelf, radius);

        int hovered = HoveredIndex();
        for (int i = 0; i < _entries.Count; i++)
        {
            var e = _entries[i];
            if (e == _dragEntry) continue;
            if (e.IsSeparator) DrawSeparator(dc, theme, e);
            else DrawEntry(dc, theme, e, shelf, 1.0);
        }

        if (_externalDragActive && _dropIndex >= 0 && _dropTarget == null) DrawDropMarker(dc, theme);
        if (_dragEntry != null) DrawDragged(dc, theme);
        if (_poofs.Count > 0) DrawEffects(dc);

        if (_settings.ShowLabels && hovered >= 0 && _dragEntry == null && _menuOpenCount == 0 && !_preview.IsShowing)
        {
            var e = _entries[hovered];
            if (!e.IsSeparator)
                DrawLabel(dc, theme, e.Item.Kind == DockItemKind.Widget ? WidgetRenderer.HoverText(e.Item, _widgetState) : e.Label, e.IconRect);
        }
        else if (_externalDragActive && _dropTarget != null)
        {
            DrawLabel(dc, theme, $"Open with {_dropTarget.Item.DisplayName}", _dropTarget.IconRect);
        }
    }

    private int HoveredIndex()
    {
        if (!_hovering) return -1;
        double half = _settings.IconSpacing / 2;
        for (int i = 0; i < _entries.Count; i++)
        {
            var e = _entries[i];
            if (_mouseU >= e.CurStart - half && _mouseU < e.CurStart + e.CurLength + half) return i;
        }
        return -1;
    }

    private void DrawShelf(DrawingContext dc, DockTheme theme, Rect shelf, double radius)
    {
        Brush? fill = theme.Backdrop switch
        {
            BackdropStyle.Solid => new SolidColorBrush(theme.Bg),
            BackdropStyle.Gradient => ShelfGradient(theme),
            _ => HitBrush, // DWM draws the material underneath; keep the shelf clickable
        };
        Pen? border = theme.Backdrop != BackdropStyle.None && theme.BorderThickness > 0 && theme.Border.A > 0
            ? new Pen(new SolidColorBrush(theme.Border), theme.BorderThickness)
            : null;

        var r = border != null ? Inset(shelf, theme.BorderThickness / 2) : shelf;
        dc.DrawRoundedRectangle(fill, border, r, radius, radius);

        if (theme.TopHighlight && theme.Backdrop != BackdropStyle.None)
        {
            var hl = new Pen(new SolidColorBrush(Color.FromArgb(theme.IsDark ? (byte)0x26 : (byte)0x60, 255, 255, 255)), 1);
            double inset = Math.Max(radius, 4);
            double o = theme.BorderThickness + 0.5;
            (Point a, Point b) = _settings.Edge switch
            {
                DockEdge.Bottom => (new Point(shelf.Left + inset, shelf.Top + o), new Point(shelf.Right - inset, shelf.Top + o)),
                DockEdge.Top => (new Point(shelf.Left + inset, shelf.Bottom - o), new Point(shelf.Right - inset, shelf.Bottom - o)),
                DockEdge.Left => (new Point(shelf.Right - o, shelf.Top + inset), new Point(shelf.Right - o, shelf.Bottom - inset)),
                _ => (new Point(shelf.Left + o, shelf.Top + inset), new Point(shelf.Left + o, shelf.Bottom - inset)),
            };
            dc.DrawLine(hl, a, b);
        }
    }

    private Brush ShelfGradient(DockTheme theme)
    {
        // Colour 1 on the outer side (away from the screen edge), colour 2 against the edge.
        (Point s, Point e) = _settings.Edge switch
        {
            DockEdge.Bottom => (new Point(0, 0), new Point(0, 1)),
            DockEdge.Top => (new Point(0, 1), new Point(0, 0)),
            DockEdge.Left => (new Point(1, 0), new Point(0, 0)),
            _ => (new Point(0, 0), new Point(1, 0)),
        };
        return new LinearGradientBrush(theme.Bg, theme.Bg2, s, e);
    }

    private static Rect Inset(Rect r, double d) =>
        r.Width > 2 * d && r.Height > 2 * d ? new Rect(r.X + d, r.Y + d, r.Width - 2 * d, r.Height - 2 * d) : r;

    private void DrawSeparator(DrawingContext dc, DockTheme theme, DockEntry e)
    {
        double hideShift = _hideProgress * (EdgeGap + ShelfThickness + 6);
        double thick = 1.2;
        double u = e.CurStart + e.CurLength / 2 - thick / 2;
        var r = UVRect(u, EdgeGap + Pad * 0.6 - hideShift, thick, ShelfThickness - Pad * 1.2);
        dc.DrawRoundedRectangle(new SolidColorBrush(theme.Separator), null, r, 0.6, 0.6);
    }

    private void DrawEntry(DrawingContext dc, DockTheme theme, DockEntry e, Rect shelf, double opacity)
    {
        var rect = e.IconRect;
        if (rect.Width < 1) return;

        bool pulse = _settings.LaunchAnimation == LaunchAnimation.Pulse && e.BounceUntil > Now;
        if (pulse) opacity *= 0.55 + 0.45 * Math.Abs(Math.Cos((Now - e.BounceStart) * Math.PI * 2));
        opacity *= AttentionPulseOpacity(e);
        if (e.Appear < 1) opacity *= e.Appear;
        if (opacity < 1) dc.PushOpacity(opacity);

        if (NeedsAttention(e)) DrawAttentionHighlight(dc, rect);

        if (theme.Indicator == IndicatorStyle.Glow && e.IsRunning && _settings.ShowIndicators)
            DrawGlow(dc, theme, e, rect);

        if (e.Item.Kind == DockItemKind.Widget)
        {
            _widgetState.BinAnim = BinAnimProgress;
            _widgetState.Outward = OutwardVector(1);
            WidgetRenderer.Draw(dc, e, rect, theme, _widgetState, DipScale);
        }
        else
        {
            if (e.Item.Kind == DockItemKind.Stack && !e.Item.StackShowFolderIcon && e.StackPreview.Count > 0)
                DrawStackPreview(dc, theme, e, rect);
            else if (e.Icon != null)
                DrawIcon(dc, theme, e.Icon, rect, shelf);
        }

        if (_settings.ShowIndicators && e.IsRunning) DrawIndicator(dc, theme, e);
        if (_settings.ShowWindowCountBadge && e.Windows.Count > 1) DrawBadge(dc, theme, e.Windows.Count, rect);

        if (opacity < 1) dc.Pop();
    }

    private void DrawIcon(DrawingContext dc, DockTheme theme, ImageSource icon, Rect rect, Rect shelf)
    {
        if (theme.IconShadow)
        {
            // Offset silhouette: the icon used as an opacity mask over a dark fill.
            var shadowRect = rect;
            shadowRect.Offset(0, Math.Max(1, rect.Height * 0.035));
            dc.PushOpacityMask(new ImageBrush(icon));
            dc.PushOpacity(0.28);
            dc.DrawRectangle(Brushes.Black, null, shadowRect);
            dc.Pop();
            dc.Pop();
        }

        dc.DrawImage(icon, rect);

        if (theme.Reflection && _settings.Edge == DockEdge.Bottom)
        {
            dc.PushClip(new RectangleGeometry(shelf, BackdropWindow.EffectiveRadius(theme), BackdropWindow.EffectiveRadius(theme)));
            dc.PushTransform(new MatrixTransform(1, 0, 0, -1, 0, 2 * rect.Bottom + 1));
            var mask = new LinearGradientBrush
            {
                StartPoint = new Point(0, 1),
                EndPoint = new Point(0, 0.55),
                GradientStops = { new GradientStop(Color.FromArgb(255, 0, 0, 0), 0), new GradientStop(Color.FromArgb(0, 0, 0, 0), 1) },
            };
            dc.PushOpacityMask(mask);
            dc.PushOpacity(theme.ReflectionOpacity);
            dc.DrawImage(icon, rect);
            dc.Pop();
            dc.Pop();
            dc.Pop();
            dc.Pop();
        }
    }

    private void DrawStackPreview(DrawingContext dc, DockTheme theme, DockEntry e, Rect rect)
    {
        int n = Math.Min(3, e.StackPreview.Count);
        for (int i = n - 1; i >= 0; i--)
        {
            double shrink = 0.80 - i * 0.04;
            double w = rect.Width * shrink, h = rect.Height * shrink;
            double outward = i * rect.Height * 0.08;
            var c = new Point(rect.Left + rect.Width / 2, rect.Top + rect.Height / 2);
            var (dx, dy) = OutwardVector(outward);
            var r = new Rect(c.X - w / 2 + dx, c.Y - h / 2 + dy + rect.Height * 0.04, w, h);
            dc.PushTransform(new RotateTransform((i - 1) * 5, r.Left + w / 2, r.Top + h / 2));
            dc.DrawImage(e.StackPreview[i], r);
            dc.Pop();
        }
    }

    /// <summary>Screen-space vector pointing away from the docked edge.</summary>
    private (double dx, double dy) OutwardVector(double d) => _settings.Edge switch
    {
        DockEdge.Bottom => (0, -d),
        DockEdge.Top => (0, d),
        DockEdge.Left => (d, 0),
        _ => (-d, 0),
    };

    private void DrawIndicator(DrawingContext dc, DockTheme theme, DockEntry e)
    {
        bool active = e.ContainsWindow(_tracker.ForegroundWindow);
        var color = NeedsAttention(e) ? AttentionColor : active ? theme.ActiveInd : theme.Ind;
        var brush = new SolidColorBrush(color);
        double hideShift = _hideProgress * (EdgeGap + ShelfThickness + 6);
        double v = EdgeGap + Math.Max(3, Pad * 0.45) - hideShift;
        double cu = e.CurStart + e.CurLength / 2;

        switch (theme.Indicator)
        {
            case IndicatorStyle.Dot:
            case IndicatorStyle.Glow:
            {
                double rr = active ? 2.6 : 2.1;
                var r = UVRect(cu - rr, v - rr, rr * 2, rr * 2);
                dc.DrawEllipse(brush, null, new Point(r.Left + rr, r.Top + rr), rr, rr);
                break;
            }
            case IndicatorStyle.Bar:
            {
                double l = active ? IconSize * 0.45 : IconSize * 0.22;
                var r = UVRect(cu - l / 2, v - 1.5, l, 3);
                dc.DrawRoundedRectangle(brush, null, r, 1.5, 1.5);
                break;
            }
        }
    }

    private void DrawGlow(DrawingContext dc, DockTheme theme, DockEntry e, Rect rect)
    {
        bool active = e.ContainsWindow(_tracker.ForegroundWindow);
        var c = active ? theme.ActiveInd : theme.Ind;
        var glow = new RadialGradientBrush(Color.FromArgb((byte)(active ? 150 : 90), c.R, c.G, c.B), Color.FromArgb(0, c.R, c.G, c.B));
        double hideShift = _hideProgress * (EdgeGap + ShelfThickness + 6);
        double cu = e.CurStart + e.CurLength / 2;
        var r = UVRect(cu - rect.Width * 0.55, EdgeGap - hideShift - rect.Width * 0.1, rect.Width * 1.1, rect.Width * 0.5);
        dc.DrawEllipse(glow, null, new Point(r.Left + r.Width / 2, r.Top + r.Height / 2), r.Width / 2, r.Height / 2);
    }

    private void DrawBadge(DrawingContext dc, DockTheme theme, int count, Rect rect)
    {
        double size = Math.Max(14, rect.Width * 0.3);
        var center = new Point(rect.Right - size * 0.35, rect.Top + size * 0.35);
        dc.DrawEllipse(new SolidColorBrush(DockTheme.AccentColor), new Pen(Brushes.White, 1), center, size / 2, size / 2);
        var ft = Text(count > 9 ? "9+" : count.ToString(CultureInfo.CurrentCulture), size * 0.6, Brushes.White, FontWeights.SemiBold);
        dc.DrawText(ft, new Point(center.X - ft.Width / 2, center.Y - ft.Height / 2));
    }

    private void DrawLabel(DrawingContext dc, DockTheme theme, string text, Rect icon)
    {
        if (string.IsNullOrWhiteSpace(text)) return;
        var ft = Text(text, theme.LabelFontSize, new SolidColorBrush(theme.LabelFg), FontWeights.Normal, theme.LabelFont);
        ft.MaxTextWidth = 320;
        ft.Trimming = TextTrimming.CharacterEllipsis;
        int nl = text.IndexOf('\n');
        if (nl < 0) ft.MaxLineCount = 1;
        else
        {
            // Multi-line detail card (widgets): first line is the title.
            ft.SetFontWeight(FontWeights.SemiBold, 0, nl);
            ft.LineHeight = theme.LabelFontSize * 1.45;
        }
        double padX = 9, padY = 4;
        double w = ft.Width + padX * 2, h = ft.Height + padY * 2;
        double gap = 8;
        double cx = icon.Left + icon.Width / 2, cy = icon.Top + icon.Height / 2;

        Point p = _settings.Edge switch
        {
            DockEdge.Bottom => new Point(cx - w / 2, icon.Top - gap - h),
            DockEdge.Top => new Point(cx - w / 2, icon.Bottom + gap),
            DockEdge.Left => new Point(icon.Right + gap, cy - h / 2),
            _ => new Point(icon.Left - gap - w, cy - h / 2),
        };
        p.X = Math.Clamp(p.X, 2, Math.Max(2, WindowWidth - w - 2));
        p.Y = Math.Clamp(p.Y, 2, Math.Max(2, WindowHeight - h - 2));

        var box = new Rect(p.X, p.Y, w, h);
        dc.DrawRoundedRectangle(new SolidColorBrush(theme.LabelBg), new Pen(new SolidColorBrush(theme.Border), 0.8), box, 6, 6);
        dc.DrawText(ft, new Point(p.X + padX, p.Y + padY));
    }

    private void DrawDropMarker(DrawingContext dc, DockTheme theme)
    {
        double u;
        if (_dropIndex < _entries.Count) u = _entries[_dropIndex].CurStart - _settings.IconSpacing / 2;
        else if (_entries.Count > 0) u = _entries[^1].CurStart + _entries[^1].CurLength + _settings.IconSpacing / 2;
        else u = (_shelfStartU + _shelfEndU) / 2;
        double hideShift = _hideProgress * (EdgeGap + ShelfThickness + 6);
        var r = UVRect(u - 1.5, EdgeGap + Pad * 0.5 - hideShift, 3, ShelfThickness - Pad);
        dc.DrawRoundedRectangle(new SolidColorBrush(DockTheme.AccentColor), null, r, 1.5, 1.5);
    }

    private void DrawDragged(DrawingContext dc, DockTheme theme)
    {
        if (_dragEntry == null) return;
        double size = IconSize * 1.08;
        double v = Math.Max(EdgeGap + Pad, _mouseV - size / 2);
        var rect = UVRect(_mouseU - size / 2, v, size, size);
        _dragEntry.IconRect = rect;
        bool removing = IsRemoveDrag();
        if (_dragEntry.IsSeparator)
        {
            dc.DrawRoundedRectangle(new SolidColorBrush(theme.Separator), null, Inset(rect, size * 0.4), 2, 2);
        }
        else
        {
            DrawEntry(dc, theme, _dragEntry, ShelfRect(), removing ? 0.45 : 0.9);
        }
        if (removing)
        {
            DrawLabel(dc, theme, "Release to remove", rect);
        }
        else if (_crossTarget != null)
        {
            DrawLabel(dc, theme, $"Move to {_crossTarget.Settings.DisplayName}", rect);
        }
    }

    private FormattedText Text(string s, double size, Brush brush, FontWeight weight, string? family = null) =>
        new(s, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
            new Typeface(new FontFamily(family ?? "Segoe UI Variable Text, Segoe UI"), FontStyles.Normal, weight, FontStretches.Normal),
            size, brush, DipScale);
}
