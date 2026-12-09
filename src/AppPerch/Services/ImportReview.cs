using System;
using System.Collections.Generic;
using System.Linq;
using AppPerch.Models;

namespace AppPerch.Services;

/// <summary>
/// Checks imported settings before they're applied. Two things in a settings file from someone else
/// act on their own or with more rights than it looks:
/// <list type="bullet">
/// <item>Network paths (\\server\share, file://server/…). The dock opens item targets and icons to draw
/// them and lists stack folders, and connecting to a server can send it the user's Windows sign-in
/// (NTLM) hash, before anything is clicked.</item>
/// <item>Items set to always run as administrator.</item>
/// </list>
/// </summary>
public static class ImportReview
{
    public sealed record Finding(string Dock, string Item, string Detail);

    public sealed record Result(List<Finding> Network, List<Finding> Admin)
    {
        public bool IsClean => Network.Count == 0 && Admin.Count == 0;
    }

    public static Result Scan(IEnumerable<DockSettings> docks)
    {
        var net = new List<Finding>();
        var admin = new List<Finding>();
        foreach (var d in docks)
        {
            foreach (var item in d.Items)
            {
                foreach (var (field, value) in Paths(item))
                    if (IsNetworkPath(value)) net.Add(new Finding(d.DisplayName, item.DisplayName, $"{field}: {value}"));
                if (item.RunAsAdmin) admin.Add(new Finding(d.DisplayName, item.DisplayName, "always runs as administrator"));
            }
        }
        return new Result(net, admin);
    }

    /// <summary>
    /// Makes imported settings safe: removes items whose target is a network path, clears network icon
    /// paths and working folders, and turns off "always run as administrator".
    /// </summary>
    public static void Strip(IEnumerable<DockSettings> docks)
    {
        foreach (var d in docks)
        {
            d.Items.RemoveAll(i => IsNetworkPath(i.Target));
            foreach (var i in d.Items)
            {
                if (IsNetworkPath(i.IconPath)) i.IconPath = null;
                if (IsNetworkPath(i.WorkingDirectory)) i.WorkingDirectory = null;
                i.RunAsAdmin = false;
            }
        }
    }

    private static IEnumerable<(string field, string? value)> Paths(DockItem i)
    {
        yield return ("target", i.Target);
        yield return ("icon", i.IconPath);
        yield return ("working folder", i.WorkingDirectory);
    }

    /// <summary>
    /// UNC (\\server\share, //server/share, \\?\UNC\…) or a file: URI with a host. Environment variables
    /// are expanded first, the same way the dock expands them before use.
    /// </summary>
    public static bool IsNetworkPath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;
        string p = Environment.ExpandEnvironmentVariables(path.Trim().Trim('"').Trim()).Replace('/', '\\');

        if (p.StartsWith(@"\\?\", StringComparison.Ordinal) || p.StartsWith(@"\\.\", StringComparison.Ordinal))
            return p.Length > 4 && p[4..].StartsWith(@"UNC\", StringComparison.OrdinalIgnoreCase);
        if (p.StartsWith(@"\\", StringComparison.Ordinal)) return true;

        if (p.StartsWith("file:", StringComparison.OrdinalIgnoreCase))
        {
            // file:\\host\… (slashes already turned around) has a host; file:\\\C:\… and file:\C:\… don't.
            string rest = p[5..];
            if (!rest.StartsWith(@"\\", StringComparison.Ordinal)) return false;
            rest = rest[2..];
            if (rest.Length == 0 || rest[0] == '\\') return false;
            string host = rest.Split('\\')[0];
            return !host.Equals("localhost", StringComparison.OrdinalIgnoreCase) && !(host.Length == 2 && host[1] == ':');
        }
        return false;
    }

    /// <summary>The question shown before importing, or null when there's nothing to ask about.</summary>
    public static string? Describe(Result r)
    {
        if (r.IsClean) return null;
        var lines = new List<string>();
        if (r.Network.Count > 0)
        {
            lines.Add($"{r.Network.Count} item setting{(r.Network.Count == 1 ? "" : "s")} point to network locations. " +
                      "AppPerch connects to them to show icons and folder contents, which can send your Windows sign-in " +
                      "to that computer, even if you never click the item:");
            lines.AddRange(r.Network.Take(6).Select(f => $"  • {f.Item} ({f.Dock}) – {f.Detail}"));
            if (r.Network.Count > 6) lines.Add($"  • and {r.Network.Count - 6} more");
            lines.Add("");
        }
        if (r.Admin.Count > 0)
        {
            lines.Add($"{r.Admin.Count} item{(r.Admin.Count == 1 ? " is" : "s are")} set to always run as administrator:");
            lines.AddRange(r.Admin.Take(6).Select(f => $"  • {f.Item} ({f.Dock})"));
            if (r.Admin.Count > 6) lines.Add($"  • and {r.Admin.Count - 6} more");
            lines.Add("");
        }
        lines.Add("Yes: import everything as it is (only if you trust where this file came from).");
        lines.Add("No: import without them: network items are left out, network icon and folder paths are cleared, " +
                  "and \"always run as administrator\" is turned off.");
        lines.Add("Cancel: don't import.");
        return string.Join("\n", lines);
    }
}
