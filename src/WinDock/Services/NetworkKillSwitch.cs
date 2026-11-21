using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Linq;
using System.Management;
using System.Threading.Tasks;

namespace WinDock.Services;

/// <summary>A physical network adapter as Windows reports it (MSFT_NetAdapter).</summary>
public sealed record NetAdapter(string Name, string Description, bool IsWifi, bool Disabled, bool Connected);

/// <summary>
/// Network kill switch: disables physical Ethernet (optionally Wi-Fi) adapters and restores exactly the
/// ones it disabled. Adapters are read from WMI (root\StandardCimv2 MSFT_NetAdapter), which also lists
/// disabled adapters and doesn't need admin rights. Switching uses netsh, which does: run directly when
/// WinDock is elevated, otherwise through one UAC prompt per toggle.
/// </summary>
public static class NetworkKillSwitch
{
    // NdisPhysicalMedium values (ntddndis.h)
    private const uint Medium802_3 = 14;          // Ethernet
    private const uint MediumNative802_11 = 9;    // Wi-Fi
    private const uint MediumWirelessLan = 1;     // older Wi-Fi drivers
    // MSFT_NetAdapter.State / MediaConnectState
    private const uint StateDisabled = 3;
    private const uint MediaConnected = 1;

    /// <summary>Physical (non-virtual) Ethernet and Wi-Fi adapters, enabled or not. Slow-ish (WMI): call off the UI thread.</summary>
    public static List<NetAdapter> ListPhysical()
    {
        var list = new List<NetAdapter>();
        try
        {
            using var searcher = new ManagementObjectSearcher(@"root\StandardCimv2",
                "SELECT Name, InterfaceDescription, NdisPhysicalMedium, Virtual, HardwareInterface, State, MediaConnectState FROM MSFT_NetAdapter");
            foreach (ManagementObject mo in searcher.Get())
            {
                using (mo)
                {
                    bool isVirtual = mo["Virtual"] is bool v && v;
                    bool hardware = mo["HardwareInterface"] is not bool h || h;
                    if (isVirtual || !hardware) continue;
                    uint medium = Convert.ToUInt32(mo["NdisPhysicalMedium"] ?? 0u);
                    bool wifi = medium is MediumNative802_11 or MediumWirelessLan;
                    if (medium != Medium802_3 && !wifi) continue;
                    list.Add(new NetAdapter(
                        (string)(mo["Name"] ?? ""),
                        (string)(mo["InterfaceDescription"] ?? ""),
                        wifi,
                        Convert.ToUInt32(mo["State"] ?? 0u) == StateDisabled,
                        Convert.ToUInt32(mo["MediaConnectState"] ?? 0u) == MediaConnected));
                }
            }
        }
        catch (Exception ex)
        {
            Log.Write("Listing network adapters failed: " + ex.Message);
        }
        return list.Where(a => a.Name.Length > 0).OrderBy(a => a.IsWifi).ThenBy(a => a.Name).ToList();
    }

    /// <summary>
    /// Enables or disables adapters by name. Returns false if the UAC prompt was declined or netsh failed.
    /// </summary>
    public static async Task<bool> SetEnabledAsync(IReadOnlyCollection<string> names, bool enable)
    {
        if (names.Count == 0) return true;
        string state = enable ? "enabled" : "disabled";
        // netsh keywords aren't localized; adapter names are quoted (they often contain spaces).
        string commands = string.Join(" & ", names.Select(n => $"netsh interface set interface name=\"{n.Replace("\"", "")}\" admin={state}"));
        try
        {
            var psi = new ProcessStartInfo("cmd.exe", "/c " + commands)
            {
                UseShellExecute = true,
                WindowStyle = ProcessWindowStyle.Hidden,
                CreateNoWindow = true,
            };
            if (!Elevation.IsElevated) psi.Verb = "runas"; // one UAC prompt for the whole batch
            using var p = Process.Start(psi);
            if (p == null) return false;
            await p.WaitForExitAsync();
            return p.ExitCode == 0;
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            return false; // UAC declined
        }
        catch (Exception ex)
        {
            Log.Write("Kill switch failed: " + ex.Message);
            return false;
        }
    }
}
