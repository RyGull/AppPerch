using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;

namespace WinDock.Services;

/// <summary>
/// "Run WinDock as administrator" support: elevation checks, relaunching elevated, a logon task so an
/// elevated dock starts at sign-in without a UAC prompt, and launching apps *un*-elevated from an
/// elevated dock (so programs don't inherit admin rights).
/// </summary>
public static class Elevation
{
    public const string RelaunchArg = "--relaunch";
    public const string AdminTaskName = "WinDock (Administrator)";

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

    /// <summary>Starts WinDock elevated (UAC prompt). Returns false if the user cancelled.</summary>
    public static bool RelaunchElevated()
    {
        try
        {
            Process.Start(new ProcessStartInfo(Environment.ProcessPath!, RelaunchArg) { UseShellExecute = true, Verb = "runas" })?.Dispose();
            return true;
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            return false; // UAC cancelled
        }
        catch (Exception ex)
        {
            Log.Write("Elevated relaunch failed: " + ex.Message);
            return false;
        }
    }

    /// <summary>Starts WinDock with the user's normal (non-admin) rights from an elevated instance.</summary>
    public static bool RelaunchUnelevated() =>
        ShellExecuteUnelevated(Environment.ProcessPath!, RelaunchArg, Path.GetDirectoryName(Environment.ProcessPath!) ?? "");

    /// <summary>
    /// Objects created by an elevated process get a High integrity label, which stops normal-rights
    /// processes from writing to them (no-write-up). Relabel to Medium and let interactive users wait on
    /// and signal them (SYNCHRONIZE | MUTANT_QUERY_STATE | EVENT_MODIFY_STATE), nothing more: no
    /// WRITE_DAC, WRITE_OWNER or DELETE.
    /// </summary>
    public static void AllowMediumIntegrityAccess(SafeHandle handle)
    {
        const string sddl = "D:(A;;GA;;;SY)(A;;GA;;;BA)(A;;0x100003;;;IU)S:(ML;;NW;;;ME)";
        const uint DACL_SECURITY_INFORMATION = 0x4, LABEL_SECURITY_INFORMATION = 0x10;
        if (!ConvertStringSecurityDescriptorToSecurityDescriptor(sddl, 1, out IntPtr sd, out _)) return;
        try
        {
            if (!SetKernelObjectSecurity(handle, DACL_SECURITY_INFORMATION | LABEL_SECURITY_INFORMATION, sd))
                Log.Write("Couldn't relabel sync object: error " + Marshal.GetLastWin32Error());
        }
        finally
        {
            LocalFree(sd);
        }
    }

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool ConvertStringSecurityDescriptorToSecurityDescriptor(string sddl, uint revision, out IntPtr sd, out uint size);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool SetKernelObjectSecurity(SafeHandle handle, uint securityInformation, IntPtr sd);

    [DllImport("kernel32.dll")]
    private static extern IntPtr LocalFree(IntPtr mem);

    // ------------------------------------------------------------------ logon task

    public static bool AdminTaskExists() => RunSchtasks($"/Query /TN \"{AdminTaskName}\"") == 0;

    /// <summary>Starts the elevated logon task (no UAC prompt: the task's security descriptor lets this user run it).</summary>
    public static bool RunAdminTask() => RunSchtasks($"/Run /TN \"{AdminTaskName}\"") == 0;

    /// <summary>Registers the logon task that starts WinDock elevated. Must be called from an elevated process.</summary>
    public static bool CreateAdminTask()
    {
        if (!IsElevated) return false;
        using var id = WindowsIdentity.GetCurrent();
        string sid = id.User!.Value;
        string exe = Environment.ProcessPath!;
        string xml = $"""
            <?xml version="1.0" encoding="UTF-16"?>
            <Task version="1.3" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
              <RegistrationInfo>
                <Description>Starts WinDock with administrator rights at sign-in (enables hardware temperature sensors).</Description>
                <SecurityDescriptor>D:(A;;FA;;;BA)(A;;FA;;;SY)(A;;GRGX;;;{sid})</SecurityDescriptor>
              </RegistrationInfo>
              <Triggers>
                <LogonTrigger><Enabled>true</Enabled><UserId>{sid}</UserId><Delay>PT3S</Delay></LogonTrigger>
              </Triggers>
              <Principals>
                <Principal id="Author"><UserId>{sid}</UserId><LogonType>InteractiveToken</LogonType><RunLevel>HighestAvailable</RunLevel></Principal>
              </Principals>
              <Settings>
                <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>
                <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>
                <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>
                <ExecutionTimeLimit>PT0S</ExecutionTimeLimit>
                <Priority>5</Priority>
                <AllowHardTerminate>true</AllowHardTerminate>
                <StartWhenAvailable>false</StartWhenAvailable>
              </Settings>
              <Actions Context="Author">
                <Exec><Command>{System.Security.SecurityElement.Escape(exe)}</Command><Arguments>{RelaunchArg}</Arguments></Exec>
              </Actions>
            </Task>
            """;
        string tmp = Path.Combine(Path.GetTempPath(), "windock-admin-task.xml");
        try
        {
            File.WriteAllText(tmp, xml, Encoding.Unicode);
            return RunSchtasks($"/Create /XML \"{tmp}\" /TN \"{AdminTaskName}\" /F") == 0;
        }
        finally
        {
            try { File.Delete(tmp); } catch { }
        }
    }

    public static void DeleteAdminTask()
    {
        if (IsElevated && AdminTaskExists()) RunSchtasks($"/Delete /TN \"{AdminTaskName}\" /F");
    }

    private static int RunSchtasks(string args)
    {
        try
        {
            using var p = Process.Start(new ProcessStartInfo("schtasks.exe", args)
            {
                CreateNoWindow = true,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            });
            if (p == null) return -1;
            p.StandardOutput.ReadToEnd();
            p.StandardError.ReadToEnd();
            p.WaitForExit(15000);
            return p.HasExited ? p.ExitCode : -1;
        }
        catch (Exception ex)
        {
            Log.Write("schtasks failed: " + ex.Message);
            return -1;
        }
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
