using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using AppPerch.Native;

namespace AppPerch.Services;

/// <summary>
/// The volume of the app that's playing media, as in Windows' volume mixer (Core Audio sessions on the default
/// playback device). Windows doesn't link a media session to its audio sessions, so they are matched by app:
/// packaged apps by their AUMID, desktop apps by exe name against the media session's app ID and display name
/// ("Brave.UserData.SystemProfile" → brave.exe, "Spotify.exe" → Spotify.exe). Every matching session is set
/// together, so a browser's volume covers all its tabs. Used on the UI thread; each call is a quick in-process
/// COM call, and the matches are cached for a couple of seconds.
/// </summary>
public static class AppAudio
{
    private static readonly TimeSpan Recheck = TimeSpan.FromSeconds(2);

    private static NativeMethods.IMMDeviceEnumerator? _enumerator;
    private static string? _cachedApp;
    private static DateTime _cachedAt = DateTime.MinValue;
    private static List<NativeMethods.ISimpleAudioVolume> _volumes = new();
    private static bool _loggedFailure;

    /// <summary>The app's level 0..1 and mute state, or null when no audio session of it was found.</summary>
    public static (double level, bool muted)? Read(MediaInfo media)
    {
        var vols = Sessions(media);
        if (vols.Count == 0) return null;
        double level = 0;
        bool allMuted = true;
        foreach (var v in vols)
        {
            if (v.GetMasterVolume(out float l) != 0 || v.GetMute(out bool m) != 0)
            {
                Invalidate();
                return null;
            }
            level = Math.Max(level, l);
            allMuted &= m;
        }
        return (level, allMuted);
    }

    /// <summary>Sets the app's level; raising it from zero or while muted unmutes it, like the mixer's slider.</summary>
    public static void SetLevel(MediaInfo media, double level)
    {
        var ctx = Guid.Empty;
        float l = (float)Math.Clamp(Math.Round(level * 100) / 100, 0, 1);
        foreach (var v in Sessions(media))
        {
            v.SetMasterVolume(l, ref ctx);
            if (l > 0 && v.GetMute(out bool m) == 0 && m) v.SetMute(false, ref ctx);
        }
    }

    public static void ToggleMute(MediaInfo media)
    {
        if (Read(media) is not { } state) return;
        var ctx = Guid.Empty;
        foreach (var v in Sessions(media)) v.SetMute(!state.muted, ref ctx);
    }

    private static void Invalidate()
    {
        foreach (var v in _volumes) Marshal.ReleaseComObject(v);
        _volumes = new List<NativeMethods.ISimpleAudioVolume>();
        _cachedApp = null;
    }

    private static List<NativeMethods.ISimpleAudioVolume> Sessions(MediaInfo media)
    {
        if (media.AppId == _cachedApp && DateTime.UtcNow - _cachedAt < Recheck) return _volumes;
        Invalidate();
        _cachedApp = media.AppId;
        _cachedAt = DateTime.UtcNow;
        try
        {
            _volumes = Find(media);
        }
        catch (Exception ex)
        {
            if (!_loggedFailure) Log.Write("App volume unavailable: " + ex.Message);
            _loggedFailure = true;
        }
        return _volumes;
    }

    private static List<NativeMethods.ISimpleAudioVolume> Find(MediaInfo media)
    {
        var found = new List<NativeMethods.ISimpleAudioVolume>();
        bool packaged = media.AppId.Contains('!');
        var names = packaged ? new HashSet<string>() : CandidateNames(media);
        if (!packaged && names.Count == 0) return found;

        _enumerator ??= (NativeMethods.IMMDeviceEnumerator)Activator.CreateInstance(
            Type.GetTypeFromCLSID(NativeMethods.CLSID_MMDeviceEnumerator, throwOnError: true)!)!;
        if (_enumerator.GetDefaultAudioEndpoint(NativeMethods.eRender, NativeMethods.eMultimedia, out var device) != 0 || device == null)
            return found;
        NativeMethods.IAudioSessionManager2? manager = null;
        NativeMethods.IAudioSessionEnumerator? sessions = null;
        try
        {
            var iid = NativeMethods.IID_IAudioSessionManager2;
            if (device.Activate(ref iid, NativeMethods.CLSCTX_ALL, IntPtr.Zero, out object obj) != 0) return found;
            manager = (NativeMethods.IAudioSessionManager2)obj;
            if (manager.GetSessionEnumerator(out sessions) != 0 || sessions == null || sessions.GetCount(out int count) != 0) return found;

            var exeNames = new Dictionary<uint, string?>();
            for (int i = 0; i < count; i++)
            {
                if (sessions.GetSession(i, out object o) != 0 || o is not NativeMethods.IAudioSessionControl2 control) continue;
                bool keep = false;
                try
                {
                    if (control.GetState(out int state) != 0 || state == NativeMethods.AudioSessionStateExpired) continue;
                    if (control.IsSystemSoundsSession() == 0 || control.GetProcessId(out uint pid) != 0 || pid == 0) continue;
                    if (packaged)
                    {
                        keep = string.Equals(NativeMethods.GetProcessAumid(pid), media.AppId, StringComparison.OrdinalIgnoreCase);
                    }
                    else
                    {
                        if (!exeNames.TryGetValue(pid, out var exe))
                            exeNames[pid] = exe = NativeMethods.GetProcessPath(pid) is { } path ? Normalize(Path.GetFileNameWithoutExtension(path)) : null;
                        keep = exe != null && names.Contains(exe);
                    }
                    if (keep && o is NativeMethods.ISimpleAudioVolume vol) found.Add(vol);
                    else keep = false;
                }
                finally
                {
                    if (!keep) Marshal.ReleaseComObject(o);
                }
            }
        }
        finally
        {
            if (sessions != null) Marshal.ReleaseComObject(sessions);
            if (manager != null) Marshal.ReleaseComObject(manager);
            Marshal.ReleaseComObject(device);
        }
        return found;
    }

    /// <summary>Exe names (normalised) the media session's app could be running as.</summary>
    private static HashSet<string> CandidateNames(MediaInfo media)
    {
        var names = new HashSet<string>();
        void Add(string? s)
        {
            var n = Normalize(s);
            if (n.Length >= 3) names.Add(n);
        }
        string id = media.AppId;
        if (id.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) Add(Path.GetFileNameWithoutExtension(id));
        else
        {
            Add(id);
            int dot = id.IndexOf('.');
            if (dot > 0) Add(id[..dot]); // Chromium browsers: "Brave.UserData.SystemProfile", "Chrome.<hash>"
        }
        Add(media.AppName);
        return names;
    }

    private static string Normalize(string? s) =>
        s == null ? "" : new string(s.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray());
}
