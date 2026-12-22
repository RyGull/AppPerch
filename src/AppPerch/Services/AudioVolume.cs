using System;
using System.Runtime.InteropServices;
using AppPerch.Native;

namespace AppPerch.Services;

/// <summary>
/// Master volume and mute of the default playback device (Core Audio, IAudioEndpointVolume).
/// Used on the UI thread by the volume widget; each call is a quick in-process COM call. The default
/// device is looked up again every few seconds, so switching speakers/headset is picked up.
/// </summary>
public static class AudioVolume
{
    private static readonly TimeSpan DeviceRecheck = TimeSpan.FromSeconds(5);

    private static NativeMethods.IMMDeviceEnumerator? _enumerator;
    private static NativeMethods.IAudioEndpointVolume? _endpoint;
    private static string? _deviceId;
    private static DateTime _checkedAt = DateTime.MinValue;
    private static bool _loggedFailure;

    /// <summary>Friendly name of the current playback device, or null when there is none.</summary>
    public static string? DeviceName { get; private set; }

    /// <summary>Level 0..1 and mute state, or null when there is no playback device.</summary>
    public static (double level, bool muted)? Read()
    {
        var ep = Endpoint();
        if (ep == null) return null;
        if (ep.GetMasterVolumeLevelScalar(out float level) != 0 || ep.GetMute(out bool muted) != 0)
        {
            Reset(); // device removed or audio service restarted; look it up again next time
            return null;
        }
        return (level, muted);
    }

    /// <summary>Changes the level by <paramref name="delta"/> (0..1 scale) and unmutes when turning up.</summary>
    public static void Adjust(double delta)
    {
        var ep = Endpoint();
        if (ep == null || ep.GetMasterVolumeLevelScalar(out float level) != 0) return;
        var ctx = Guid.Empty;
        float next = (float)Math.Clamp(Math.Round((level + delta) * 100) / 100, 0, 1);
        ep.SetMasterVolumeLevelScalar(next, ref ctx);
        if (delta > 0 && ep.GetMute(out bool muted) == 0 && muted) ep.SetMute(false, ref ctx);
    }

    public static void ToggleMute()
    {
        var ep = Endpoint();
        if (ep == null || ep.GetMute(out bool muted) != 0) return;
        var ctx = Guid.Empty;
        ep.SetMute(!muted, ref ctx);
    }

    private static NativeMethods.IAudioEndpointVolume? Endpoint()
    {
        if (_endpoint != null && DateTime.UtcNow - _checkedAt < DeviceRecheck) return _endpoint;
        _checkedAt = DateTime.UtcNow;
        try
        {
            _enumerator ??= (NativeMethods.IMMDeviceEnumerator)Activator.CreateInstance(
                Type.GetTypeFromCLSID(NativeMethods.CLSID_MMDeviceEnumerator, throwOnError: true)!)!;

            if (_enumerator.GetDefaultAudioEndpoint(NativeMethods.eRender, NativeMethods.eMultimedia, out var device) != 0 || device == null)
            {
                Reset(); // no playback device (all disabled or unplugged)
                return null;
            }
            try
            {
                device.GetId(out string id);
                if (_endpoint != null && id == _deviceId) return _endpoint;

                var iid = NativeMethods.IID_IAudioEndpointVolume;
                Reset();
                if (device.Activate(ref iid, NativeMethods.CLSCTX_ALL, IntPtr.Zero, out object obj) != 0) return null;
                _endpoint = (NativeMethods.IAudioEndpointVolume)obj;
                _deviceId = id;
                _checkedAt = DateTime.UtcNow;
                DeviceName = FriendlyName(device);
                return _endpoint;
            }
            finally
            {
                Marshal.ReleaseComObject(device);
            }
        }
        catch (Exception ex)
        {
            if (!_loggedFailure) Log.Write("Volume control unavailable: " + ex.Message);
            _loggedFailure = true;
            Reset();
            return null;
        }
    }

    private static string? FriendlyName(NativeMethods.IMMDevice device)
    {
        if (device.OpenPropertyStore(NativeMethods.STGM_READ, out var store) != 0 || store == null) return null;
        try
        {
            var key = NativeMethods.PKEY_Device_FriendlyName;
            if (store.GetValue(ref key, out var pv) != 0) return null;
            try
            {
                return pv.vt == NativeMethods.VT_LPWSTR ? Marshal.PtrToStringUni(pv.pointerValue) : null;
            }
            finally
            {
                NativeMethods.PropVariantClear(ref pv);
            }
        }
        finally
        {
            Marshal.ReleaseComObject(store);
        }
    }

    private static void Reset()
    {
        if (_endpoint != null) Marshal.ReleaseComObject(_endpoint);
        _endpoint = null;
        _deviceId = null;
        DeviceName = null;
    }
}
