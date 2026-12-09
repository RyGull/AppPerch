using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using AppPerch.Native;

namespace AppPerch.Services;

/// <summary>An entry from the Start menu's "All apps" list.</summary>
public sealed record InstalledApp(string Name, string Target, string? ExePath);

/// <summary>
/// Enumerates shell:AppsFolder, the same list as Start → All apps. It includes Store/MSIX apps, which
/// have no file or shortcut that could be dragged onto the dock. Each app's launch target is
/// shell:AppsFolder\&lt;AppID&gt;; for desktop apps the underlying exe is resolved too, for
/// running-window matching.
/// </summary>
public static class InstalledApps
{
    private static readonly Guid BHID_EnumItems = new("94F60519-2850-4924-AA5A-D15E84868039");
    private static readonly Guid IID_IEnumShellItems = new("70629033-E363-4A28-A567-0DB78006E6D7");
    private const uint SIGDN_NORMALDISPLAY = 0x00000000;
    private const uint SIGDN_PARENTRELATIVEPARSING = 0x80018001;

    [ComImport, Guid("70629033-E363-4A28-A567-0DB78006E6D7"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IEnumShellItems
    {
        [PreserveSig] int Next(uint celt, out NativeMethods.IShellItem rgelt, out uint pceltFetched);
        [PreserveSig] int Skip(uint celt);
        [PreserveSig] int Reset();
        [PreserveSig] int Clone(out IEnumShellItems ppenum);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PROPERTYKEY
    {
        public Guid fmtid;
        public uint pid;
    }

    [ComImport, Guid("7E9FB0D3-919F-4307-AB2E-9B1860310C93"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItem2
    {
        // IShellItem
        [PreserveSig] int BindToHandler(IntPtr pbc, ref Guid bhid, ref Guid riid, out IntPtr ppv);
        [PreserveSig] int GetParent(out IntPtr ppsi);
        [PreserveSig] int GetDisplayName(uint sigdnName, out IntPtr ppszName);
        [PreserveSig] int GetAttributes(uint sfgaoMask, out uint psfgaoAttribs);
        [PreserveSig] int Compare(IntPtr psi, uint hint, out int piOrder);
        // IShellItem2
        [PreserveSig] int GetPropertyStore(int flags, ref Guid riid, out IntPtr ppv);
        [PreserveSig] int GetPropertyStoreWithCreateObject(int flags, IntPtr punkCreateObject, ref Guid riid, out IntPtr ppv);
        [PreserveSig] int GetPropertyStoreForKeys(IntPtr rgKeys, uint cKeys, int flags, ref Guid riid, out IntPtr ppv);
        [PreserveSig] int GetPropertyDescriptionList(ref PROPERTYKEY keyType, ref Guid riid, out IntPtr ppv);
        [PreserveSig] int Update(IntPtr pbc);
        [PreserveSig] int GetProperty(ref PROPERTYKEY key, IntPtr ppropvar);
        [PreserveSig] int GetCLSID(ref PROPERTYKEY key, out Guid pclsid);
        [PreserveSig] int GetFileTime(ref PROPERTYKEY key, out long pft);
        [PreserveSig] int GetInt32(ref PROPERTYKEY key, out int pi);
        [PreserveSig] int GetString(ref PROPERTYKEY key, out IntPtr ppsz);
    }

    // PKEY_Link_TargetParsingPath: the exe behind a desktop app's Start-menu shortcut.
    private static PROPERTYKEY PKEY_Link_TargetParsingPath = new() { fmtid = new Guid("B9B4B3FC-2B51-4A42-B5D8-324146AFCF25"), pid = 2 };

    /// <summary>Lists installed apps on a dedicated STA thread (shell folders expect an STA), sorted by name.</summary>
    public static Task<List<InstalledApp>> ListAsync()
    {
        var tcs = new TaskCompletionSource<List<InstalledApp>>();
        var t = new Thread(() =>
        {
            try { tcs.SetResult(List()); }
            catch (Exception ex)
            {
                Log.Write("Listing installed apps failed: " + ex);
                tcs.SetResult(new List<InstalledApp>());
            }
        })
        { IsBackground = true, Name = "AppsFolder enumeration" };
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        return tcs.Task;
    }

    private static List<InstalledApp> List()
    {
        var result = new List<InstalledApp>();
        var iidItem = typeof(NativeMethods.IShellItem).GUID;
        if (NativeMethods.SHCreateItemFromParsingName("shell:AppsFolder", IntPtr.Zero, ref iidItem, out NativeMethods.IShellItem folder) != 0 || folder == null)
            return result;
        try
        {
            var bhid = BHID_EnumItems;
            var iidEnum = IID_IEnumShellItems;
            if (folder.BindToHandler(IntPtr.Zero, ref bhid, ref iidEnum, out IntPtr penum) != 0 || penum == IntPtr.Zero) return result;
            var en = (IEnumShellItems)Marshal.GetObjectForIUnknown(penum);
            Marshal.Release(penum);
            try
            {
                while (en.Next(1, out var child, out uint fetched) == 0 && fetched == 1)
                {
                    try
                    {
                        string? name = Name(child, SIGDN_NORMALDISPLAY);
                        string? id = Name(child, SIGDN_PARENTRELATIVEPARSING);
                        if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(id)) continue;
                        result.Add(new InstalledApp(name!, @"shell:AppsFolder\" + id, TargetExe(child)));
                    }
                    finally
                    {
                        Marshal.ReleaseComObject(child);
                    }
                }
            }
            finally
            {
                Marshal.ReleaseComObject(en);
            }
        }
        finally
        {
            Marshal.ReleaseComObject(folder);
        }
        return result
            .GroupBy(a => a.Target, StringComparer.OrdinalIgnoreCase).Select(g => g.First())
            .OrderBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }

    private static string? Name(NativeMethods.IShellItem item, uint sigdn)
    {
        if (item.GetDisplayName(sigdn, out IntPtr p) != 0 || p == IntPtr.Zero) return null;
        try { return Marshal.PtrToStringUni(p); }
        finally { Marshal.FreeCoTaskMem(p); }
    }

    private static string? TargetExe(NativeMethods.IShellItem item)
    {
        if (item is not IShellItem2 item2) return null;
        var key = PKEY_Link_TargetParsingPath;
        if (item2.GetString(ref key, out IntPtr p) != 0 || p == IntPtr.Zero) return null;
        try
        {
            var s = Marshal.PtrToStringUni(p);
            return s != null && s.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && System.IO.File.Exists(s) ? s : null;
        }
        finally
        {
            Marshal.FreeCoTaskMem(p);
        }
    }
}
