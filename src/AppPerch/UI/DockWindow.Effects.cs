using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Media;

namespace AppPerch.UI;

public sealed partial class DockWindow
{
    /// <summary>"Poof" played where an icon was dragged off the dock: the icon swells and fades while smoke puffs burst outward.</summary>
    private sealed class PoofEffect
    {
        public Point Center;
        public double Start;
        public double Size;
        public ImageSource? Icon;
        public (double angle, double dist, double radius, double delay)[] Puffs = Array.Empty<(double, double, double, double)>();
    }

    private const double PoofDuration = 0.55;
    private readonly List<PoofEffect> _poofs = new();
    private static readonly Random PoofRandom = new();

    private void StartPoof(Rect iconRect, ImageSource? icon)
    {
        // Keep the effect inside the window: the drop point can be far above the dock.
        double w = WindowWidth, h = WindowHeight;
        double size = Math.Max(iconRect.Width, IconSize);
        var c = new Point(
            Math.Clamp(iconRect.Left + iconRect.Width / 2, size, Math.Max(size, w - size)),
            Math.Clamp(iconRect.Top + iconRect.Height / 2, size * 0.75, Math.Max(size * 0.75, h - size * 0.75)));

        var puffs = new (double, double, double, double)[9];
        for (int i = 0; i < puffs.Length; i++)
        {
            double angle = i * 2 * Math.PI / puffs.Length + (PoofRandom.NextDouble() - 0.5) * 0.6;
            puffs[i] = (angle, size * (0.45 + PoofRandom.NextDouble() * 0.35), size * (0.16 + PoofRandom.NextDouble() * 0.12), PoofRandom.NextDouble() * 0.08);
        }
        _poofs.Add(new PoofEffect { Center = c, Start = Now, Size = size, Icon = icon, Puffs = puffs });
        RequestFrame();
    }

    // ---------------------------------------------------------------- recycle bin emptied

    private const double BinAnimDuration = 1.1;
    private double _binAnimStart = -1;
    private bool _forceBinRefresh;

    private void StartBinEmptyAnimation()
    {
        _binAnimStart = Now;
        RequestFrame();
    }

    /// <summary>Recycle-bin animation progress 0..1 for this frame, or -1 when idle.</summary>
    private double BinAnimProgress =>
        _binAnimStart < 0 || Now - _binAnimStart >= BinAnimDuration ? -1 : (Now - _binAnimStart) / BinAnimDuration;

    /// <summary>True while any effect is still animating (keeps the frame loop alive).</summary>
    private bool EffectsActive()
    {
        _poofs.RemoveAll(p => Now - p.Start > PoofDuration);
        return _poofs.Count > 0;
    }

    private void DrawEffects(DrawingContext dc)
    {
        foreach (var p in _poofs)
        {
            double t = Math.Clamp((Now - p.Start) / PoofDuration, 0, 1);

            // The icon pops slightly larger and fades out quickly.
            if (p.Icon != null && t < 0.45)
            {
                double k = t / 0.45;
                double s = p.Size * (1 + 0.35 * k);
                dc.PushOpacity(1 - k);
                dc.DrawImage(p.Icon, new Rect(p.Center.X - s / 2, p.Center.Y - s / 2, s, s));
                dc.Pop();
            }

            // Smoke puffs burst outward, grow, drift up a little, and fade.
            bool dark = _theme.IsDark;
            foreach (var (angle, dist, radius, delay) in p.Puffs)
            {
                double pt = Math.Clamp((t - delay) / (1 - delay), 0, 1);
                if (pt <= 0) continue;
                double ease = 1 - Math.Pow(1 - pt, 3);
                var pos = new Point(
                    p.Center.X + Math.Cos(angle) * dist * ease,
                    p.Center.Y + Math.Sin(angle) * dist * ease - p.Size * 0.15 * ease);
                double r = radius * (0.6 + 0.9 * ease);
                byte a = (byte)(200 * (1 - pt) * Math.Min(1, pt * 6));
                var core = dark ? Color.FromArgb(a, 0xEE, 0xEE, 0xF2) : Color.FromArgb(a, 0x9A, 0x9A, 0xA2);
                var edge = Color.FromArgb(0, core.R, core.G, core.B);
                dc.DrawEllipse(new RadialGradientBrush(core, edge), null, pos, r, r);
            }
        }
    }
}
