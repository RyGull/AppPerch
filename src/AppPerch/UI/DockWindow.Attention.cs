using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using AppPerch.Models;
using AppPerch.Native;
using AppPerch.Services;

namespace AppPerch.UI;

/// <summary>
/// Attention alerts: when an app flashes its taskbar button (FlashWindowEx, e.g. a chat message or an
/// incoming call), its dock icon bounces or pulses once and then stays highlighted until one of its
/// windows is activated or closed. The shell tells registered windows about flashes and activations
/// through the "SHELLHOOK" message (RegisterShellHookWindow).
/// </summary>
public sealed partial class DockWindow
{
    private uint _shellHookMessage;
    private bool _shellHookRegistered;

    /// <summary>Top-level windows that asked for attention and haven't been activated since.</summary>
    private readonly HashSet<IntPtr> _attention = new();

    private const double AttentionBounceDuration = 1.5; // three hops
    private const double AttentionPulseDuration = 3.0;
    private static readonly Color AttentionColor = Color.FromRgb(0xF7, 0x8E, 0x1E);

    private void RegisterShellHook()
    {
        if (_shellHookRegistered || _hwnd == IntPtr.Zero) return;
        _shellHookMessage = NativeMethods.RegisterWindowMessage("SHELLHOOK");
        _shellHookRegistered = _shellHookMessage != 0 && NativeMethods.RegisterShellHookWindow(_hwnd);
        if (!_shellHookRegistered)
            Log.Write($"Couldn't register for shell notifications (error {System.Runtime.InteropServices.Marshal.GetLastWin32Error()}); attention alerts are off.");
    }

    private void UnregisterShellHook()
    {
        if (_shellHookRegistered) NativeMethods.DeregisterShellHookWindow(_hwnd);
        _shellHookRegistered = false;
    }

    /// <summary>Handles a shell hook message. Returns false for any other message.</summary>
    private bool HandleShellHook(int msg, IntPtr wParam, IntPtr lParam)
    {
        if (!_shellHookRegistered || msg != (int)_shellHookMessage) return false;
        switch ((int)(wParam.ToInt64() & 0xFFFF_FFFF))
        {
            case NativeMethods.HSHELL_FLASH:
                OnWindowFlash(lParam);
                break;
            case NativeMethods.HSHELL_WINDOWACTIVATED:
            case NativeMethods.HSHELL_RUDEAPPACTIVATED:
            case NativeMethods.HSHELL_WINDOWDESTROYED:
                if (_attention.Count > 0 && RemoveAttention(lParam)) UpdateAttention();
                break;
        }
        return true;
    }

    private void OnWindowFlash(IntPtr hwnd)
    {
        if (_settings.AttentionAlert == AttentionAlert.Off || hwnd == IntPtr.Zero || IsOwnWindow(hwnd)) return;
        // A dialog that flashes stands for its main window, which is the one the dock shows.
        var root = NativeMethods.GetAncestor(hwnd, NativeMethods.GA_ROOTOWNER);
        var fg = NativeMethods.GetForegroundWindow();
        if (hwnd == fg || (root != IntPtr.Zero && root == NativeMethods.GetAncestor(fg, NativeMethods.GA_ROOTOWNER))) return;

        bool added = _attention.Add(hwnd);
        if (root != IntPtr.Zero && root != hwnd) added |= _attention.Add(root);
        if (added) UpdateAttention();
    }

    /// <summary>Forgets a window and anything it owns, or the window that owns it.</summary>
    private bool RemoveAttention(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return false;
        var root = NativeMethods.GetAncestor(hwnd, NativeMethods.GA_ROOTOWNER);
        int removed = _attention.RemoveWhere(h => h == hwnd || (root != IntPtr.Zero && (h == root || NativeMethods.GetAncestor(h, NativeMethods.GA_ROOTOWNER) == root)));
        return removed > 0;
    }

    /// <summary>
    /// Drops windows that are gone or in front, then marks the entries whose windows still want attention.
    /// Called on shell notifications and whenever the entries are rebuilt (the tracker saw a change).
    /// </summary>
    private void UpdateAttention()
    {
        if (_settings.AttentionAlert == AttentionAlert.Off) _attention.Clear();
        if (_attention.Count > 0)
        {
            var fg = NativeMethods.GetForegroundWindow();
            _attention.RemoveWhere(h => !NativeMethods.IsWindow(h) || h == fg);
        }

        bool changed = false;
        foreach (var e in _entries)
        {
            bool needs = _attention.Count > 0 && e.Windows.Any(w => _attention.Contains(w.Handle));
            if (needs && e.AttentionSince < 0)
            {
                e.AttentionSince = Now;
                changed = true;
            }
            else if (!needs && e.AttentionSince >= 0)
            {
                e.AttentionSince = -1;
                changed = true;
            }
        }
        if (changed) RequestFrame();
    }

    private bool NeedsAttention(DockEntry e) => e.AttentionSince >= 0 && _settings.AttentionAlert != AttentionAlert.Off;

    /// <summary>True while the entry's one-off bounce or pulse is still playing (keeps the frame loop running).</summary>
    private bool AttentionAnimating(DockEntry e)
    {
        if (!NeedsAttention(e)) return false;
        double t = Now - e.AttentionSince;
        return _settings.AttentionAlert switch
        {
            AttentionAlert.Bounce => t < AttentionBounceDuration,
            AttentionAlert.Pulse => t < AttentionPulseDuration,
            _ => false,
        };
    }

    private double AttentionBounceOffset(DockEntry e)
    {
        if (!NeedsAttention(e) || _settings.AttentionAlert != AttentionAlert.Bounce) return 0;
        double t = Now - e.AttentionSince;
        if (t >= AttentionBounceDuration) return 0;
        double decay = 1 - 0.5 * t / AttentionBounceDuration;
        return Math.Abs(Math.Sin(t * Math.PI * 3 / AttentionBounceDuration)) * IconSize * 0.4 * decay;
    }

    /// <summary>Opacity factor for the pulse style while it plays; 1 otherwise.</summary>
    private double AttentionPulseOpacity(DockEntry e)
    {
        if (!NeedsAttention(e) || _settings.AttentionAlert != AttentionAlert.Pulse) return 1;
        double t = Now - e.AttentionSince;
        if (t >= AttentionPulseDuration) return 1;
        return 0.55 + 0.45 * Math.Abs(Math.Cos(t * Math.PI * 2));
    }

    /// <summary>The lasting highlight: an orange tile behind the icon, like the taskbar's flashing button.</summary>
    private static void DrawAttentionHighlight(DrawingContext dc, Rect rect)
    {
        double grow = rect.Width * 0.08;
        var r = new Rect(rect.X - grow, rect.Y - grow, rect.Width + 2 * grow, rect.Height + 2 * grow);
        double radius = r.Width * 0.22;
        var fill = new SolidColorBrush(Color.FromArgb(0x70, AttentionColor.R, AttentionColor.G, AttentionColor.B));
        var pen = new Pen(new SolidColorBrush(Color.FromArgb(0xD0, AttentionColor.R, AttentionColor.G, AttentionColor.B)), Math.Max(1, rect.Width / 40));
        dc.DrawRoundedRectangle(fill, pen, r, radius, radius);
    }
}
