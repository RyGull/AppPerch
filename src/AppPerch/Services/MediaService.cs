using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Windows.Media.Control;
using Windows.Storage.Streams;

namespace AppPerch.Services;

/// <summary>What's playing in the session Windows shows in its media flyout.</summary>
public sealed record MediaInfo(string Title, string Artist, string AppId, string AppName, bool Playing,
    bool CanPrevious, bool CanNext, ImageSource? Art, bool CanPlayPause = true);

/// <summary>
/// Now playing, from Windows' media controls (GlobalSystemMediaTransportControlsSessionManager, the
/// same source as the volume flyout): Spotify, browsers, Media Player and any app that publishes its
/// playback to Windows. Refreshed at most once a second while a media widget is shown. WinRT calls are
/// asynchronous and finish on the UI thread; album art is decoded on a worker thread.
/// </summary>
public static class MediaService
{
    private static GlobalSystemMediaTransportControlsSessionManager? _manager;
    private static bool _busy;
    private static bool _unavailable;
    private static DateTime _lastRefresh = DateTime.MinValue;
    private static string? _artKey;
    private static ImageSource? _art;
    private static readonly Dictionary<string, string> AppNames = new(StringComparer.OrdinalIgnoreCase);

    public static MediaInfo? Current { get; private set; }

    /// <summary>The latest state; starts a refresh when the last one is over a second old.</summary>
    public static MediaInfo? Get()
    {
        if (!_unavailable && !_busy && DateTime.UtcNow - _lastRefresh > TimeSpan.FromSeconds(1)) _ = RefreshAsync();
        return Current;
    }

    /// <summary>For the smoke test: asks Windows for the media session manager once and returns what failed, if anything.</summary>
    public static async Task<Exception?> ProbeAsync()
    {
        try
        {
            _manager ??= await GlobalSystemMediaTransportControlsSessionManager.RequestAsync().AsTask();
            _ = _manager.GetCurrentSession();
            return null;
        }
        catch (Exception ex)
        {
            return ex;
        }
    }

    public static Task TogglePlayPause() => Control(s => s.TryTogglePlayPauseAsync().AsTask());
    public static Task Next() => Control(s => s.TrySkipNextAsync().AsTask());
    public static Task Previous() => Control(s => s.TrySkipPreviousAsync().AsTask());

    private static async Task Control(Func<GlobalSystemMediaTransportControlsSession, Task<bool>> action)
    {
        try
        {
            if (_manager?.GetCurrentSession() is { } session) await action(session);
        }
        catch (Exception ex)
        {
            Log.Write("Media control failed: " + ex.Message);
        }
        _lastRefresh = DateTime.MinValue; // show the new state on the next tick
    }

    private static async Task RefreshAsync()
    {
        _busy = true;
        _lastRefresh = DateTime.UtcNow;
        try
        {
            _manager ??= await GlobalSystemMediaTransportControlsSessionManager.RequestAsync().AsTask();
            var session = _manager.GetCurrentSession();
            if (session == null)
            {
                Current = null;
                return;
            }

            var props = await session.TryGetMediaPropertiesAsync().AsTask();
            var playback = session.GetPlaybackInfo();
            string appId = session.SourceAppUserModelId ?? "";
            string title = props?.Title ?? "";
            string artist = string.IsNullOrWhiteSpace(props?.Artist) ? props?.AlbumArtist ?? "" : props!.Artist;

            string key = appId + "\n" + title + "\n" + artist;
            if (key != _artKey)
            {
                _artKey = key;
                _art = props?.Thumbnail != null ? await LoadArtAsync(props.Thumbnail) : null;
            }

            var controls = playback?.Controls;
            Current = new MediaInfo(title, artist, appId, AppName(appId),
                playback?.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing,
                controls?.IsPreviousEnabled ?? false, controls?.IsNextEnabled ?? false, _art,
                controls == null || controls.IsPlayPauseToggleEnabled || controls.IsPlayEnabled || controls.IsPauseEnabled);
        }
        catch (Exception ex)
        {
            // Media controls missing (Windows N without the Media Feature Pack) or the call failed.
            if (_manager == null)
            {
                _unavailable = true;
                Log.Write("Media controls unavailable: " + ex.Message);
            }
            else Log.Write("Media refresh failed: " + ex.Message);
            Current = null;
        }
        finally
        {
            _busy = false;
        }
    }

    private static async Task<ImageSource?> LoadArtAsync(IRandomAccessStreamReference thumbnail)
    {
        try
        {
            using var stream = await thumbnail.OpenReadAsync().AsTask();
            var bytes = new MemoryStream();
            await stream.AsStreamForRead().CopyToAsync(bytes);
            if (bytes.Length == 0 || bytes.Length > 8 * 1024 * 1024) return null;
            bytes.Position = 0;
            return await Task.Run(() =>
            {
                var bmp = new BitmapImage();
                bmp.BeginInit();
                bmp.CacheOption = BitmapCacheOption.OnLoad;
                bmp.DecodePixelWidth = 192;
                bmp.StreamSource = bytes;
                bmp.EndInit();
                bmp.Freeze();
                return (ImageSource)bmp;
            });
        }
        catch (Exception ex)
        {
            Log.Write("Album art failed: " + ex.Message);
            return null;
        }
    }

    /// <summary>
    /// A readable name for the session's app. The ID is an AppUserModelID: Store apps and desktop apps whose Start
    /// menu shortcut carries an explicit ID (Chromium browsers use one per profile, e.g. "Brave.UserData.SystemProfile")
    /// resolve through the Apps folder to their Start menu name; plain exe names drop ".exe"; anything else falls back
    /// to its first dotted part ("Brave").
    /// </summary>
    private static string AppName(string appId)
    {
        if (appId.Length == 0) return "";
        if (AppNames.TryGetValue(appId, out var name)) return name;
        if (!appId.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            name = IconService.GetShellDisplayName(@"shell:AppsFolder\" + appId);
        // An unresolved Apps folder item echoes the ID back as its name.
        if (string.IsNullOrWhiteSpace(name) || string.Equals(name, appId, StringComparison.OrdinalIgnoreCase)) name = FallbackName(appId);
        AppNames[appId] = name;
        return name;
    }

    private static string FallbackName(string appId)
    {
        if (appId.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) return Path.GetFileNameWithoutExtension(appId);
        int bang = appId.IndexOf('!');
        if (bang >= 0)
        {
            // Packaged: "Publisher.App_hash!App.Id" → the last part of the app ID.
            string app = appId[(bang + 1)..];
            return app.Contains('.') ? app[(app.LastIndexOf('.') + 1)..] : app;
        }
        int dot = appId.IndexOf('.');
        return dot > 0 ? appId[..dot] : appId;
    }
}
