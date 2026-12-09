using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Management;
using System.Threading.Tasks;

namespace AppPerch.Services;

/// <summary>A physical network adapter as Windows reports it (MSFT_NetAdapter).</summary>
public sealed record NetAdapter(string Name, string Description, bool IsWifi, bool Disabled, bool Connected);

/// <summary>
/// Network kill switch: disables physical Ethernet (optionally Wi-Fi) adapters and restores exactly the
/// ones it disabled. Adapters are read from WMI (root\StandardCimv2 MSFT_NetAdapter), which also lists
/// disabled adapters and doesn't need admin rights. Switching uses netsh, which does: one UAC prompt per toggle.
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

    // cmd.exe expands %VAR% (and !VAR!) even inside quotes, and an expansion can carry a quote that ends
    // the quoted name early. Adapter names with any of these characters are not switched.
    private static readonly char[] CmdUnsafe = { '"', '%', '!', '^', '&', '|', '<', '>', '\r', '\n' };

    /// <summary>
    /// Enables or disables adapters by name. Only names of physical adapters Windows lists right now are
    /// used: the stored list in the settings file is never passed to cmd.exe as-is. Returns false if the
    /// UAC prompt was declined or netsh failed. On success, the returned list holds the adapters
    /// that were switched.
    /// </summary>
    public static async Task<(bool ok, List<string> switched)> SetEnabledAsync(IReadOnlyCollection<string> names, bool enable)
    {
        if (names.Count == 0) return (true, new List<string>());
        var live = await Task.Run(ListPhysical);
        var valid = new List<string>();
        foreach (var n in names)
        {
            var match = live.FirstOrDefault(a => string.Equals(a.Name, n, StringComparison.OrdinalIgnoreCase));
            if (match == null) Log.Write($"Kill switch: adapter '{n}' no longer exists; skipped.");
            else if (match.Name.IndexOfAny(CmdUnsafe) >= 0) Log.Write($"Kill switch: adapter '{match.Name}' has characters cmd.exe can't take safely; skipped.");
            else valid.Add(match.Name);
        }
        if (valid.Count == 0) return (true, valid);

        string state = enable ? "enabled" : "disabled";
        // netsh keywords aren't localized; adapter names are quoted (they often contain spaces). Full paths,
        // so nothing in the current folder or PATH is picked up by the elevated cmd.exe; /d skips the
        // user's AutoRun command.
        string sys = Environment.SystemDirectory;
        string netsh = Path.Combine(sys, "netsh.exe");
        string commands = string.Join(" & ", valid.Select(n => $"\"{netsh}\" interface set interface name=\"{n}\" admin={state}"));
        try
        {
            var psi = new ProcessStartInfo(Path.Combine(sys, "cmd.exe"), "/d /s /c \"" + commands + "\"")
            {
                Verb = "runas", // one UAC prompt for the whole batch
                WorkingDirectory = sys,
                UseShellExecute = true,
                WindowStyle = ProcessWindowStyle.Hidden,
                CreateNoWindow = true,
            };
            using var p = Process.Start(psi);
            if (p == null) return (false, valid);
            await p.WaitForExitAsync();
            return (p.ExitCode == 0, valid);
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            return (false, valid); // UAC declined
        }
        catch (Exception ex)
        {
            Log.Write("Kill switch failed: " + ex.Message);
            return (false, valid);
        }
    }
}
