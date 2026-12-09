using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Principal;
using WinDock.Sensors;

namespace WinDock.Services;

/// <summary>
/// WinDock always runs with normal rights; temperatures come from the separate sensor service. This class
/// handles the cases where WinDock is started elevated anyway (the logon task of the old administrator
/// mode, or "Run as administrator" by hand): it removes that task and restarts WinDock with normal rights.
/// </summary>
public static class Elevation
{
    /// <summary>The logon task of the administrator mode in WinDock 0.2 to 0.6.</summary>
    public const string LegacyAdminTaskName = "WinDock (Administrator)";

    private static bool? _elevated;

    public static bool IsElevated
    {
        get
        {
            if (_elevated.HasValue) return _elevated.Value;
            using var id = WindowsIdentity.GetCurrent();
            _elevated = new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);
            return _elevated.Value;
        }
    }

    /// <summary>
    /// Elevated with UAC's split token, so a normal-rights version of this user exists to restart as.
    /// False when UAC is off or for the built-in Administrator account: there is no lower token, and
    /// restarting through Explorer would only come back elevated.
    /// </summary>
    public static bool CanDropElevation
    {
        get
        {
            using var id = WindowsIdentity.GetCurrent();
            const int TokenElevationType = 18, TokenElevationTypeFull = 2;
            return GetTokenInformation(id.Token, TokenElevationType, out int type, sizeof(int), out _) && type == TokenElevationTypeFull;
        }
    }

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool GetTokenInformation(IntPtr token, int infoClass, out int info, int length, out int returnLength);

    /// <summary>
    /// Load DLLs only from System32 from here on. Called first thing in an elevated WinDock, whose own
    /// folder is writable by the user.
    /// </summary>
    public static void RestrictDllSearch()
    {
        const uint LOAD_LIBRARY_SEARCH_SYSTEM32 = 0x800;
        SetDefaultDllDirectories(LOAD_LIBRARY_SEARCH_SYSTEM32);
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetDefaultDllDirectories(uint flags);

    /// <summary>
    /// Deletes the old administrator-mode logon task. It started this user-writable exe elevated without
    /// a prompt, which any program running as the user could abuse. Needs administrator rights.
    /// Returns true if a task was there.
    /// </summary>
    public static bool DeleteLegacyAdminTask()
    {
        if (!TaskSchedulerCom.Exists(LegacyAdminTaskName)) return false;
        if (TaskSchedulerCom.Delete(LegacyAdminTaskName)) Log.Write("Removed the old administrator-mode logon task.");
        else Log.Write("Couldn't remove the old administrator-mode logon task.");
        return true;
    }

    /// <summary>
    /// WinDock was started elevated: remove the old admin task (keeping start-at-sign-in through the Run
    /// key instead), then start WinDock again with normal rights through Explorer. Explorer may still be
    /// starting when the logon task fires, so keep trying for a while. Never carries on elevated.
    /// </summary>
    public static int LeaveElevation(Func<bool> anotherInstanceRunning)
    {
        RestrictDllSearch();
        if (DeleteLegacyAdminTask()) StartupService.SetRunKey(true);
        if (anotherInstanceRunning()) return 0;

        string exe = Environment.ProcessPath!;
        for (int i = 0; i < 30; i++)
        {
            if (ShellExecuteUnelevated(exe, null, Path.GetDirectoryName(exe))) return 0;
            System.Threading.Thread.Sleep(1000);
        }
        System.Windows.Forms.MessageBox.Show(
            "WinDock doesn't run as administrator. Start it normally (not with \"Run as administrator\").\n\n" +
            "For temperatures, install the sensor service from Settings → Widgets.",
            "WinDock", System.Windows.Forms.MessageBoxButtons.OK, System.Windows.Forms.MessageBoxIcon.Information);
        return 1;
    }

    // ------------------------------------------------------------------ un-elevated launching

    /// <summary>
    /// ShellExecute through the desktop's Explorer (which runs un-elevated), so programs started from an
    /// elevated dock get normal rights. This is the documented "IShellDispatch2::ShellExecute via the
    /// desktop folder view" technique. Returns false if Explorer isn't available.
    /// </summary>
    public static bool ShellExecuteUnelevated(string file, string? args, string? dir, string verb = "")
    {
        object? windows = null;
        try
        {
            var type = Type.GetTypeFromCLSID(new Guid("9BA05972-F6A8-11CF-A442-00A0C90A8F39"));
            if (type == null) return false;
            windows = Activator.CreateInstance(type);
            if (windows is not IShellWindows sw) return false;

            object loc = 0;               // CSIDL_DESKTOP (VT_I4)
            object root = Type.Missing;   // optional root location
            const int SWC_DESKTOP = 8, SWFO_NEEDDISPATCH = 1;
            object desktop = sw.FindWindowSW(ref loc, ref root, SWC_DESKTOP, out _, SWFO_NEEDDISPATCH);

            var sp = (IServiceProvider)desktop;
            var sidTopBrowser = new Guid("4C96BE40-915C-11CF-99D3-00AA004AE837");
            var iidShellBrowser = typeof(IShellBrowser).GUID;
            if (sp.QueryService(ref sidTopBrowser, ref iidShellBrowser, out object browserObj) != 0) return false;
            var browser = (IShellBrowser)browserObj;
            browser.QueryActiveShellView(out IShellView view);
            var iidDispatch = new Guid("00020400-0000-0000-C000-000000000046");
            view.GetItemObject(0 /* SVGIO_BACKGROUND */, ref iidDispatch, out object folderView);

            dynamic fv = folderView;
            dynamic app = fv.Application;
            app.ShellExecute(file, args ?? string.Empty, dir ?? string.Empty, verb, 1 /* SW_SHOWNORMAL */);
            return true;
        }
        catch (Exception ex)
        {
            Log.Write($"Un-elevated launch failed for '{file}': {ex.Message}");
            return false;
        }
        finally
        {
            if (windows != null && Marshal.IsComObject(windows)) Marshal.FinalReleaseComObject(windows);
        }
    }

    [ComImport, Guid("85CB6900-4D95-11CF-960C-0080C7F4EE85"), InterfaceType(ComInterfaceType.InterfaceIsDual)]
    private interface IShellWindows
    {
        int Count { get; }
        [return: MarshalAs(UnmanagedType.IDispatch)] object Item([MarshalAs(UnmanagedType.Struct)] object index);
        [return: MarshalAs(UnmanagedType.IUnknown)] object _NewEnum();
        void Register([MarshalAs(UnmanagedType.IDispatch)] object pid, int hwnd, int swClass, out int plCookie);
        void RegisterPending(int lThreadId, [MarshalAs(UnmanagedType.Struct)] ref object pvarloc, [MarshalAs(UnmanagedType.Struct)] ref object pvarlocRoot, int swClass, out int plCookie);
        void Revoke(int lCookie);
        void OnNavigate(int lCookie, [MarshalAs(UnmanagedType.Struct)] ref object pvarLoc);
        void OnActivated(int lCookie, [MarshalAs(UnmanagedType.VariantBool)] bool fActive);
        [return: MarshalAs(UnmanagedType.IDispatch)]
        object FindWindowSW([MarshalAs(UnmanagedType.Struct)] ref object pvarLoc, [MarshalAs(UnmanagedType.Struct)] ref object pvarLocRoot, int swClass, out int phwnd, int swfwOptions);
    }

    [ComImport, Guid("6D5140C1-7436-11CE-8034-00AA006009FA"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IServiceProvider
    {
        [PreserveSig]
        int QueryService(ref Guid guidService, ref Guid riid, [MarshalAs(UnmanagedType.Interface)] out object ppvObject);
    }

    [ComImport, Guid("000214E2-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellBrowser
    {
        void GetWindow(out IntPtr phwnd);
        void ContextSensitiveHelp(bool fEnterMode);
        void InsertMenusSB(IntPtr hmenuShared, IntPtr lpMenuWidths);
        void SetMenuSB(IntPtr hmenuShared, IntPtr holemenuRes, IntPtr hwndActiveObject);
        void RemoveMenusSB(IntPtr hmenuShared);
        void SetStatusTextSB(IntPtr pszStatusText);
        void EnableModelessSB(bool fEnable);
        void TranslateAcceleratorSB(IntPtr pmsg, ushort wID);
        void BrowseObject(IntPtr pidl, uint wFlags);
        void GetViewStateStream(uint grfMode, out IntPtr ppStrm);
        void GetControlWindow(uint id, out IntPtr phwnd);
        void SendControlMsg(uint id, uint uMsg, IntPtr wParam, IntPtr lParam, out IntPtr pret);
        void QueryActiveShellView(out IShellView ppshv);
    }

    [ComImport, Guid("000214E3-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellView
    {
        void GetWindow(out IntPtr phwnd);
        void ContextSensitiveHelp(bool fEnterMode);
        void TranslateAccelerator(IntPtr pmsg);
        void EnableModeless(bool fEnable);
        void UIActivate(uint uState);
        void Refresh();
        void CreateViewWindow(IntPtr psvPrevious, IntPtr pfs, IntPtr psb, IntPtr prcView, out IntPtr phWnd);
        void DestroyViewWindow();
        void GetCurrentInfo(IntPtr pfs);
        void AddPropertySheetPages(uint dwReserved, IntPtr pfn, IntPtr lparam);
        void SaveViewState();
        void SelectItem(IntPtr pidlItem, uint uFlags);
        void GetItemObject(uint uItem, ref Guid riid, [MarshalAs(UnmanagedType.Interface)] out object ppv);
    }
}
