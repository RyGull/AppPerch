using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;

namespace AppPerch.Services;

/// <summary>
/// GPU utilisation the way Task Manager reports it: per-process "GPU Engine" counters are summed per
/// physical engine, and the busiest engine is the GPU figure (Microsoft DirectX team: a sum across
/// engines under-reports a saturated 3D engine). Also reads dedicated VRAM in use.
/// Sampling runs on a background thread: the counter set can hold hundreds of per-process instances
/// and collecting it on the UI thread would stall the dock's animation. Needs Windows 10 1709+.
/// </summary>
public sealed class GpuMonitor : IDisposable
{
    private const uint PDH_FMT_DOUBLE = 0x00000200;
    private const uint PDH_FMT_LARGE = 0x00000400;
    private const int PDH_MORE_DATA = unchecked((int)0x800007D2);
    private const int RebuildEverySamples = 30; // re-expand wildcards so new processes' instances are seen

    [StructLayout(LayoutKind.Explicit)]
    private struct PDH_FMT_COUNTERVALUE_ITEM
    {
        [FieldOffset(0)] public IntPtr szName;
        [FieldOffset(8)] public uint CStatus;
        [FieldOffset(16)] public double doubleValue;
        [FieldOffset(16)] public long largeValue;
    }

    [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
    private static extern int PdhOpenQuery(string? dataSource, IntPtr userData, out IntPtr query);

    [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
    private static extern int PdhAddEnglishCounter(IntPtr query, string path, IntPtr userData, out IntPtr counter);

    [DllImport("pdh.dll")]
    private static extern int PdhCollectQueryData(IntPtr query);

    [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
    private static extern int PdhGetFormattedCounterArray(IntPtr counter, uint format, ref uint bufferSize, ref uint itemCount, IntPtr buffer);

    [DllImport("pdh.dll")]
    private static extern int PdhCloseQuery(IntPtr query);

    private readonly object _gate = new();
    private Timer? _timer;
    private IntPtr _query, _engineCounter, _memCounter;
    private int _samples;
    private bool _unavailable;

    /// <summary>Busiest engine utilisation, 0..1. NaN until the first valid sample or when unsupported.</summary>
    public double Utilization { get; private set; } = double.NaN;

    /// <summary>Dedicated GPU memory in use across adapters, bytes.</summary>
    public long DedicatedBytes { get; private set; }

    public bool IsSupported => !_unavailable;

    public void Start()
    {
        lock (_gate)
        {
            if (_timer != null || _unavailable) return;
            _timer = new Timer(_ => Sample(), null, 0, 1000);
        }
    }

    public void Stop()
    {
        lock (_gate)
        {
            _timer?.Dispose();
            _timer = null;
            CloseQuery();
            Utilization = double.NaN;
        }
    }

    private void Sample()
    {
        lock (_gate)
        {
            if (_timer == null) return;
            try
            {
                if (_query == IntPtr.Zero || ++_samples % RebuildEverySamples == 0)
                {
                    CloseQuery();
                    if (!OpenQuery()) return;
                    PdhCollectQueryData(_query); // rate counters need two samples
                    return;
                }
                if (PdhCollectQueryData(_query) != 0) return;

                var perEngine = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
                foreach (var (name, value) in ReadArray(_engineCounter, PDH_FMT_DOUBLE))
                {
                    // "pid_1234_luid_0x0_0xD1B2_phys_0_eng_0_engtype_3D" → engine key "luid_…_eng_0_engtype_3D"
                    int i = name.IndexOf("luid_", StringComparison.OrdinalIgnoreCase);
                    var key = i >= 0 ? name.Substring(i) : name;
                    perEngine[key] = perEngine.GetValueOrDefault(key) + value;
                }
                double busiest = 0;
                foreach (var v in perEngine.Values) busiest = Math.Max(busiest, v);
                Utilization = Math.Clamp(busiest / 100.0, 0, 1);

                long mem = 0;
                if (_memCounter != IntPtr.Zero)
                    foreach (var (_, value) in ReadArray(_memCounter, PDH_FMT_LARGE)) mem += (long)value;
                DedicatedBytes = mem;
            }
            catch (Exception ex)
            {
                Log.Write("GPU sample failed: " + ex.Message);
            }
        }
    }

    private bool OpenQuery()
    {
        if (PdhOpenQuery(null, IntPtr.Zero, out _query) != 0)
        {
            _query = IntPtr.Zero;
            return false;
        }
        if (PdhAddEnglishCounter(_query, @"\GPU Engine(*)\Utilization Percentage", IntPtr.Zero, out _engineCounter) != 0)
        {
            Log.Write("GPU Engine performance counters are not available (needs Windows 10 1709+ and a WDDM 2.x driver).");
            _unavailable = true;
            CloseQuery();
            return false;
        }
        if (PdhAddEnglishCounter(_query, @"\GPU Adapter Memory(*)\Dedicated Usage", IntPtr.Zero, out _memCounter) != 0)
            _memCounter = IntPtr.Zero;
        return true;
    }

    private void CloseQuery()
    {
        if (_query != IntPtr.Zero) PdhCloseQuery(_query);
        _query = _engineCounter = _memCounter = IntPtr.Zero;
    }

    private static List<(string name, double value)> ReadArray(IntPtr counter, uint format)
    {
        var result = new List<(string, double)>();
        uint size = 0, count = 0;
        int rc = PdhGetFormattedCounterArray(counter, format, ref size, ref count, IntPtr.Zero);
        if (rc != PDH_MORE_DATA || size == 0) return result;

        IntPtr buf = Marshal.AllocHGlobal((int)size);
        try
        {
            if (PdhGetFormattedCounterArray(counter, format, ref size, ref count, buf) != 0) return result;
            int stride = Marshal.SizeOf<PDH_FMT_COUNTERVALUE_ITEM>();
            for (int i = 0; i < count; i++)
            {
                var item = Marshal.PtrToStructure<PDH_FMT_COUNTERVALUE_ITEM>(buf + i * stride);
                if (item.CStatus != 0 && item.CStatus != 1) continue; // PDH_CSTATUS_VALID_DATA / NEW_DATA
                var name = Marshal.PtrToStringUni(item.szName) ?? string.Empty;
                double v = format == PDH_FMT_LARGE ? item.largeValue : item.doubleValue;
                result.Add((name, v));
            }
        }
        finally
        {
            Marshal.FreeHGlobal(buf);
        }
        return result;
    }

    public void Dispose() => Stop();
}
