using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;

namespace AppPerch.Services;

/// <summary>A dropped shell item: a real path, or a virtual item's parsing name (e.g. "::{CLSID}").</summary>
public sealed record ShellDropItem(string Target, string DisplayName, bool IsFileSystem);

/// <summary>
/// Reads Explorer drag data. Real files arrive as CF_HDROP (FileDrop); virtual items such as
/// This PC, Control Panel or Network have no file-system path and only arrive as a
/// "Shell IDList Array" (CIDA), which this decodes into shell parsing names.
/// </summary>
public static class ShellDrop
{
    public const string IdListFormat = "Shell IDList Array";

    private const uint SIGDN_NORMALDISPLAY = 0x00000000;
    private const uint SIGDN_DESKTOPABSOLUTEPARSING = 0x80028000;
    private const uint SIGDN_FILESYSPATH = 0x80058000;

    [DllImport("shell32.dll")]
    private static extern IntPtr ILCombine(IntPtr pidl1, IntPtr pidl2);

    [DllImport("shell32.dll")]
    private static extern void ILFree(IntPtr pidl);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHGetNameFromIDList(IntPtr pidl, uint sigdnName, out IntPtr ppszName);

    public static bool HasShellData(IDataObject data) =>
        data.GetDataPresent(DataFormats.FileDrop) || data.GetDataPresent(IdListFormat);

    public static List<ShellDropItem> Read(IDataObject data)
    {
        var result = new List<ShellDropItem>();
        if (data.GetData(DataFormats.FileDrop) is string[] files && files.Length > 0)
        {
            foreach (var f in files) result.Add(new ShellDropItem(f, Path.GetFileNameWithoutExtension(f.TrimEnd('\\')), true));
            return result;
        }

        if (data.GetData(IdListFormat) is not MemoryStream ms) return result;
        var buf = ms.ToArray();
        if (buf.Length < 8) return result;

        // CIDA: UINT cidl; UINT aoffset[cidl + 1]; aoffset[0] = parent folder, aoffset[1..] = children.
        int count = BitConverter.ToInt32(buf, 0);
        if (count <= 0 || 4 + (count + 1) * 4 > buf.Length) return result;

        var handle = GCHandle.Alloc(buf, GCHandleType.Pinned);
        try
        {
            IntPtr basePtr = handle.AddrOfPinnedObject();
            IntPtr parent = basePtr + BitConverter.ToInt32(buf, 4);
            for (int i = 1; i <= count; i++)
            {
                IntPtr child = basePtr + BitConverter.ToInt32(buf, 4 + i * 4);
                IntPtr abs = ILCombine(parent, child);
                if (abs == IntPtr.Zero) continue;
                try
                {
                    string? fsPath = GetName(abs, SIGDN_FILESYSPATH);
                    string? parsing = fsPath ?? GetName(abs, SIGDN_DESKTOPABSOLUTEPARSING);
                    if (string.IsNullOrEmpty(parsing)) continue;
                    string display = GetName(abs, SIGDN_NORMALDISPLAY) ?? parsing;
                    result.Add(new ShellDropItem(NormalizeParsingName(parsing), display, fsPath != null));
                }
                finally
                {
                    ILFree(abs);
                }
            }
        }
        catch (Exception ex)
        {
            Log.Write("Reading shell drop failed: " + ex.Message);
        }
        finally
        {
            handle.Free();
        }
        return result;
    }

    /// <summary>Store/Start-menu apps parse as "::{AppsFolder CLSID}\AUMID"; use the launchable shell:AppsFolder form.</summary>
    private static string NormalizeParsingName(string parsing)
    {
        const string appsFolder = "::{4234D49B-0245-4DF3-B780-3893943456E1}\\";
        return parsing.StartsWith(appsFolder, StringComparison.OrdinalIgnoreCase)
            ? @"shell:AppsFolder\" + parsing.Substring(appsFolder.Length)
            : parsing;
    }

    private static string? GetName(IntPtr pidl, uint sigdn)
    {
        if (SHGetNameFromIDList(pidl, sigdn, out IntPtr p) != 0 || p == IntPtr.Zero) return null;
        try
        {
            return Marshal.PtrToStringUni(p);
        }
        finally
        {
            Marshal.FreeCoTaskMem(p);
        }
    }

    /// <summary>Virtual shell locations offered in the "Add system location" menu.</summary>
    public static readonly (string Name, string Target)[] SystemLocations =
    {
        ("This PC", "::{20D04FE0-3AEA-1069-A2D8-08002B30309D}"),
        ("Home", "::{F874310E-B6B7-47DC-BC84-B9E6B38F5903}"),
        ("Network", "::{F02C1A0D-BE21-4350-88B0-7367FC96EF3C}"),
        ("Control Panel", "::{26EE0668-A00A-44D7-9371-BEB064C98683}"),
        ("Recycle Bin (folder)", "::{645FF040-5081-101B-9F08-00AA002F954E}"),
        ("Settings", "ms-settings:"),
    };

    public static bool IsVirtualTarget(string? target) =>
        target != null && (target.StartsWith("::", StringComparison.Ordinal) || target.StartsWith("shell:", StringComparison.OrdinalIgnoreCase));
}
