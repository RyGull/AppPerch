using System;
using System.Windows;
using System.Windows.Media;

namespace AppPerch.UI;

/// <summary>A bare element that hands its DrawingContext to the dock renderer.</summary>
public sealed class DockSurface : FrameworkElement
{
    private readonly Action<DrawingContext> _render;

    public DockSurface(Action<DrawingContext> render) => _render = render;

    protected override void OnRender(DrawingContext dc) => _render(dc);
}
