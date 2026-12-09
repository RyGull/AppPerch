using System;
using System.Collections.Concurrent;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using AppPerch.Native;

namespace AppPerch.Services;

/// <summary>
/// Loads high-resolution (up to 256px) shell icons with correct alpha and caches them.
/// </summary>
public static class IconService
{
    private static readonly ConcurrentDictionary<string, ImageSource?> Cache = new(StringComparer.OrdinalIgnoreCase);

    public const int RequestSize = 256;

    public static void ClearCache() => Cache.Clear();

    public static ImageSource? Get(string? path, string? customIcon = null, int customIndex = 0)
    {
        string key = $"{customIcon}|{customIndex}|{path}";
        return Cache.GetOrAdd(key, _ => Load(path, customIcon, customIndex));
    }

    public static void Invalidate(string? path, string? customIcon = null, int customIndex = 0)
    {
        Cache.TryRemove($"{customIcon}|{customIndex}|{path}", out _);
    }

    private static ImageSource? Load(string? path, string? customIcon, int customIndex)
    {
        try
        {
            if (!string.IsNullOrWhiteSpace(customIcon))
            {
                var ci = Environment.ExpandEnvironmentVariables(customIcon);
                var ext = Path.GetExtension(ci).ToLowerInvariant();
                if (ext is ".png" or ".jpg" or ".jpeg" or ".bmp" or ".ico" or ".gif" or ".tif" or ".tiff")
                {
                    var img = LoadImageFile(ci);
                    if (img != null) return img;
                }
                else if (ext is ".exe" or ".dll" or ".icl")
                {
                    var img = LoadIconResource(ci, customIndex);
                    if (img != null) return img;
                }
            }

            if (string.IsNullOrWhiteSpace(path)) return null;
            var p = CleanPath(path);

            // URIs (ms-settings:, https://) have no file icon: use the handler's icon via shell.
            if (IsUri(p))
            {
                if (p.StartsWith("http", StringComparison.OrdinalIgnoreCase))
                    return LoadStock(13); // SIID_WORLD
                if (p.StartsWith("ms-settings", StringComparison.OrdinalIgnoreCase))
                    return GetShellItemImage(@"shell:::{26EE0668-A00A-44D7-9371-BEB064C98683}") ?? LoadStock(106);
            }

            var shellImg = GetShellItemImage(p);
            if (shellImg == null) Log.Write($"No icon from the shell for '{p}'.");
            return shellImg;
        }
        catch (Exception ex)
        {
            Log.Write($"Icon load failed '{path}': {ex.Message}");
            return null;
        }
    }

    public static bool IsUri(string p) =>
        p.Contains("://") || (p.Length > 2 && p.IndexOf(':') > 1 && !p.StartsWith("shell:", StringComparison.OrdinalIgnoreCase));

    /// <summary>Strips surrounding quotes/whitespace and expands %VARS% (targets pasted from shortcuts often carry quotes).</summary>
    public static string CleanPath(string path) => Environment.ExpandEnvironmentVariables(path.Trim().Trim('"').Trim());

    public static ImageSource? GetShellItemImage(string parsingName, int size = RequestSize, bool thumbnail = false)
    {
        var iid = typeof(NativeMethods.IShellItemImageFactory).GUID;
        int hr = NativeMethods.SHCreateItemFromParsingName(parsingName, IntPtr.Zero, ref iid, out NativeMethods.IShellItemImageFactory factory);
        if (hr != 0 || factory == null) return null;
        try
        {
            // Try the requested mode first, then progressively more lenient ones: some packaged apps and
            // icon handlers fail ICONONLY at 256px but succeed at a smaller size or without ICONONLY.
            var attempts = thumbnail
                ? new[] { (size, NativeMethods.SIIGBF.RESIZETOFIT), (size, NativeMethods.SIIGBF.ICONONLY | NativeMethods.SIIGBF.BIGGERSIZEOK) }
                : new[]
                {
                    (size, NativeMethods.SIIGBF.ICONONLY | NativeMethods.SIIGBF.BIGGERSIZEOK),
                    (size, NativeMethods.SIIGBF.RESIZETOFIT),
                    (96, NativeMethods.SIIGBF.ICONONLY | NativeMethods.SIIGBF.BIGGERSIZEOK),
                    (48, NativeMethods.SIIGBF.ICONONLY),
                };
            foreach (var (sz, flags) in attempts)
            {
                if (factory.GetImage(new NativeMethods.SIZE(sz, sz), flags, out IntPtr hbmp) != 0 || hbmp == IntPtr.Zero) continue;
                try
                {
                    var img = HBitmapToBitmapSource(hbmp);
                    if (img != null) return img;
                }
                finally
                {
                    NativeMethods.DeleteObject(hbmp);
                }
            }
            return null;
        }
        finally
        {
            Marshal.ReleaseComObject(factory);
        }
    }

    /// <summary>Friendly shell name for a parsing name (e.g. "Calculator" for shell:AppsFolder\Microsoft.WindowsCalculator_…!App).</summary>
    public static string? GetShellDisplayName(string parsingName)
    {
        var iid = typeof(NativeMethods.IShellItem).GUID;
        if (NativeMethods.SHCreateItemFromParsingName(parsingName, IntPtr.Zero, ref iid, out NativeMethods.IShellItem item) != 0 || item == null)
            return null;
        try
        {
            if (item.GetDisplayName(0 /* SIGDN_NORMALDISPLAY */, out IntPtr p) != 0 || p == IntPtr.Zero) return null;
            try { return Marshal.PtrToStringUni(p); }
            finally { Marshal.FreeCoTaskMem(p); }
        }
        finally
        {
            Marshal.ReleaseComObject(item);
        }
    }

    /// <summary>
    /// Converts a 32bpp shell HBITMAP to a premultiplied BGRA BitmapSource.
    /// Imaging.CreateBitmapSourceFromHBitmap drops the alpha channel for these, so read the bits directly.
    /// </summary>
    private static BitmapSource? HBitmapToBitmapSource(IntPtr hbmp)
    {
        if (NativeMethods.GetObject(hbmp, Marshal.SizeOf<NativeMethods.BITMAP>(), out var bm) == 0) return null;
        int w = bm.bmWidth, h = Math.Abs(bm.bmHeight);
        if (w <= 0 || h <= 0) return null;

        var bmi = new NativeMethods.BITMAPINFO
        {
            bmiHeader = new NativeMethods.BITMAPINFOHEADER
            {
                biSize = (uint)Marshal.SizeOf<NativeMethods.BITMAPINFOHEADER>(),
                biWidth = w,
                biHeight = -h, // top-down
                biPlanes = 1,
                biBitCount = 32,
                biCompression = 0,
            },
            bmiColors = new uint[4],
        };
        var bits = new byte[w * h * 4];
        IntPtr hdc = NativeMethods.GetDC(IntPtr.Zero);
        try
        {
            if (NativeMethods.GetDIBits(hdc, hbmp, 0, (uint)h, bits, ref bmi, 0) == 0) return null;
        }
        finally
        {
            NativeMethods.ReleaseDC(IntPtr.Zero, hdc);
        }

        // All-zero bitmap: the handler produced nothing. Report failure so the caller falls back,
        // instead of drawing an empty (or, after the alpha fix below, black) square.
        bool anyAlpha = false, anyColor = false;
        for (int i = 0; i < bits.Length; i += 4)
        {
            if (bits[i + 3] != 0) { anyAlpha = true; break; }
            if (bits[i] != 0 || bits[i + 1] != 0 || bits[i + 2] != 0) anyColor = true;
        }
        if (!anyAlpha && !anyColor) return null;
        // Colour but no alpha at all: legacy 24-bit art, treat as opaque.
        if (!anyAlpha)
            for (int i = 3; i < bits.Length; i += 4) bits[i] = 255;

        var src = BitmapSource.Create(w, h, 96, 96, PixelFormats.Pbgra32, null, bits, w * 4);
        src.Freeze();
        return src;
    }

    public static ImageSource? LoadImageFile(string file)
    {
        if (!File.Exists(file)) return null;
        var bi = new BitmapImage();
        bi.BeginInit();
        bi.CacheOption = BitmapCacheOption.OnLoad;
        bi.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
        bi.UriSource = new Uri(file, UriKind.Absolute);
        bi.EndInit();
        bi.Freeze();

        // For .ico pick the largest frame.
        if (file.EndsWith(".ico", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                var dec = new IconBitmapDecoder(new Uri(file), BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
                BitmapFrame? best = null;
                foreach (var f in dec.Frames)
                    if (best == null || f.PixelWidth > best.PixelWidth) best = f;
                if (best != null)
                {
                    best.Freeze();
                    return best;
                }
            }
            catch
            {
                // fall through to BitmapImage
            }
        }
        return bi;
    }

    public static ImageSource? LoadIconResource(string file, int index)
    {
        // SHDefExtractIcon honours the requested size (ExtractIcon is capped at 32px).
        if (NativeMethods.SHDefExtractIcon(file, index, 0, out IntPtr hIcon, IntPtr.Zero, RequestSize) != 0 || hIcon == IntPtr.Zero)
        {
            hIcon = NativeMethods.ExtractIcon(IntPtr.Zero, file, index);
            if (hIcon == IntPtr.Zero || hIcon == new IntPtr(1)) return null;
        }
        try
        {
            var src = Imaging.CreateBitmapSourceFromHIcon(hIcon, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            src.Freeze();
            return src;
        }
        finally
        {
            NativeMethods.DestroyIcon(hIcon);
        }
    }

    /// <summary>Loads a shell stock icon (SHSTOCKICONID).</summary>
    public static ImageSource? LoadStock(uint siid)
    {
        const uint SHGSI_ICONLOCATION = 0;
        var info = new NativeMethods.SHSTOCKICONINFO { cbSize = (uint)Marshal.SizeOf<NativeMethods.SHSTOCKICONINFO>() };
        if (NativeMethods.SHGetStockIconInfo(siid, SHGSI_ICONLOCATION, ref info) != 0) return null;
        return LoadIconResource(info.szPath, info.iIcon);
    }

    /// <summary>Icon of a running window's process when no dock item supplies one.</summary>
    public static ImageSource? GetForProcessPath(string exePath) => Get(exePath);
}
