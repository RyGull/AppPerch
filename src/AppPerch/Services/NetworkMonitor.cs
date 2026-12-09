using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Net.NetworkInformation;
using System.Threading;

namespace AppPerch.Services;

/// <summary>
/// Download / upload throughput summed over active physical-ish adapters. Virtual switches, VPN
/// filters and loopback are skipped so bridged traffic isn't counted twice. Sampled on a background
/// thread (enumerating adapters can take tens of ms on machines with many of them).
/// </summary>
public sealed class NetworkMonitor : IDisposable
{
    private readonly object _gate = new();
    private Timer? _timer;
    private long _lastRx = -1, _lastTx = -1;
    private readonly Stopwatch _sw = new();

    public double DownBytesPerSec { get; private set; }
    public double UpBytesPerSec { get; private set; }
    public string AdapterSummary { get; private set; } = string.Empty;

    private static readonly string[] SkipWords = { "virtual", "pseudo", "loopback", "filter", "npcap", "hyper-v", "vmware", "virtualbox", "tap-", "wan miniport", "teredo", "isatap", "bluetooth" };

    public void Start()
    {
        lock (_gate)
        {
            if (_timer != null) return;
            _lastRx = _lastTx = -1;
            _timer = new Timer(_ => Sample(), null, 0, 1000);
        }
    }

    public void Stop()
    {
        lock (_gate)
        {
            _timer?.Dispose();
            _timer = null;
            DownBytesPerSec = UpBytesPerSec = 0;
        }
    }

    private void Sample()
    {
        lock (_gate)
        {
            if (_timer == null) return;
            try
            {
                long rx = 0, tx = 0;
                var names = new List<string>();
                foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (nic.OperationalStatus != OperationalStatus.Up) continue;
                    if (nic.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel or NetworkInterfaceType.Unknown) continue;
                    var desc = (nic.Description + " " + nic.Name).ToLowerInvariant();
                    if (SkipWords.Any(desc.Contains)) continue;
                    var st = nic.GetIPStatistics();
                    rx += st.BytesReceived;
                    tx += st.BytesSent;
                    names.Add(nic.Name);
                }

                double secs = _sw.IsRunning ? _sw.Elapsed.TotalSeconds : 0;
                _sw.Restart();
                if (_lastRx >= 0 && secs > 0.2)
                {
                    DownBytesPerSec = Math.Max(0, (rx - _lastRx) / secs);
                    UpBytesPerSec = Math.Max(0, (tx - _lastTx) / secs);
                }
                _lastRx = rx;
                _lastTx = tx;
                AdapterSummary = string.Join(", ", names);
            }
            catch (Exception ex)
            {
                Log.Write("Network sample failed: " + ex.Message);
            }
        }
    }

    public static string Format(double bytesPerSec, bool bits)
    {
        double v = bits ? bytesPerSec * 8 : bytesPerSec;
        string[] units = bits ? new[] { "b/s", "Kb/s", "Mb/s", "Gb/s" } : new[] { "B/s", "KB/s", "MB/s", "GB/s" };
        int u = 0;
        while (v >= 1000 && u < units.Length - 1)
        {
            v /= bits ? 1000 : 1024;
            u++;
        }
        return v >= 100 || u == 0 ? $"{v:0} {units[u]}" : $"{v:0.0} {units[u]}";
    }

    public void Dispose() => Stop();
}
