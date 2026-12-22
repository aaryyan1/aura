using Aura.Core;
using Windows.Media.Control;
using SessionManager = Windows.Media.Control.GlobalSystemMediaTransportControlsSessionManager;

namespace Aura.Players;

/// <summary>
/// Every app that publishes to the Windows media controls (SMTC): Spotify, Chrome/Edge/Brave/Firefox tabs
/// (YouTube Music), Apple Music for Windows, Tidal, the YouTube Music desktop app, and more.
/// Replaces the Mac's AppleScript sources.
/// </summary>
public sealed class SmtcSource : IMediaSource
{
    private SessionManager? _manager;
    private readonly Dictionary<string, GlobalSystemMediaTransportControlsSession> _sessions = new();
    private readonly HashSet<string> _hooked = new();
    private readonly Action _pollSoon;
    private DateTime _lastManagerTry = DateTime.MinValue;

    public SmtcSource(Action pollSoon) { _pollSoon = pollSoon; }

    public bool IsEnabled
    {
        get
        {
            var s = AppSettings.Shared;
            return s.SrcSpotify || s.SrcYouTubeBrowser || s.SrcYouTubeVideo || s.SrcAppleMusic || s.SrcOtherApps || s.SrcYouTubeDesktop;
        }
    }

    private SessionManager? Manager()
    {
        if (_manager != null) return _manager;
        if (DateTime.UtcNow - _lastManagerTry < TimeSpan.FromSeconds(5)) return null;
        _lastManagerTry = DateTime.UtcNow;
        try
        {
            _manager = SessionManager.RequestAsync().AsTask().GetAwaiter().GetResult();
            _manager.SessionsChanged += (_, _) => _pollSoon();
            _manager.CurrentSessionChanged += (_, _) => _pollSoon();
        }
        catch { _manager = null; }
        return _manager;
    }

    public static (SourceKind kind, string app, bool isBrowser) Classify(string appId)
    {
        var id = appId.ToLowerInvariant();
        if (id.Contains("spotify")) return (SourceKind.Spotify, "Spotify", false);
        if (id.Contains("applemusic") || id.Contains("appleinc.")) return (SourceKind.AppleMusic, "Apple Music", false);
        if (id.Contains("youtube-music") || id.Contains("youtubemusic") || id.Contains("th-ch")) return (SourceKind.YouTubeMusic, "Desktop app", false);
        string? browser =
            id.Contains("msedge") ? "Edge" :
            id.Contains("brave") ? "Brave" :
            id.Contains("vivaldi") ? "Vivaldi" :
            id.Contains("opera") ? "Opera" :
            id.Contains("firefox") ? "Firefox" :
            id.Contains("arc") && id.Contains("thebrowser") ? "Arc" :
            id.Contains("chrome") ? "Chrome" : null;
        if (browser != null) return (SourceKind.Browser, browser, true);
        var name = appId;
        var bang = name.IndexOf('!');
        if (bang > 0) name = name[(bang + 1)..];
        if (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) name = name[..^4];
        var us = name.IndexOf('_');
        if (us > 0) name = name[..us];
        var dot = name.LastIndexOf('.');
        if (dot >= 0 && dot < name.Length - 1) name = name[(dot + 1)..];
        return (SourceKind.Other, name.Length > 0 ? char.ToUpper(name[0]) + name[1..] : "Media app", false);
    }

    private static bool Allowed(SourceKind k)
    {
        var s = AppSettings.Shared;
        return k switch
        {
            SourceKind.Spotify => s.SrcSpotify,
            SourceKind.AppleMusic => s.SrcAppleMusic,
            SourceKind.YouTubeMusic => s.SrcYouTubeDesktop,
            SourceKind.Browser => s.SrcYouTubeBrowser || s.SrcYouTubeVideo,
            _ => s.SrcOtherApps,
        };
    }

    /// <summary>Identifies what's playing by exactly what the player published (shown titles may be tidied up).</summary>
    private static string TrackId(string appId, GlobalSystemMediaTransportControlsSessionMediaProperties p) => $"{appId}|{p.Title}|{p.Artist}|{p.AlbumTitle}";

    public IReadOnlyList<PlaybackSnapshot> Poll()
    {
        var list = new List<PlaybackSnapshot>();
        var mgr = Manager();
        if (mgr == null) return list;
        IReadOnlyList<GlobalSystemMediaTransportControlsSession> sessions;
        try { sessions = mgr.GetSessions(); } catch { return list; }
        _sessions.Clear();
        int ownPid = Environment.ProcessId;
        foreach (var session in sessions)
        {
            try
            {
                var appId = session.SourceAppUserModelId ?? "";
                if (appId.Contains("Aura", StringComparison.OrdinalIgnoreCase) && appId.Contains(ownPid.ToString())) continue;
                var (kind, app, isBrowser) = Classify(appId);
                if (!Allowed(kind)) continue;
                var props = session.TryGetMediaPropertiesAsync().AsTask().GetAwaiter().GetResult();
                if (props == null || string.IsNullOrWhiteSpace(props.Title)) continue;
                var info = session.GetPlaybackInfo();
                var tl = session.GetTimelineProperties();
                bool playing = info?.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;

                string title = props.Title ?? "";
                string artist = props.Artist ?? "";
                string album = props.AlbumTitle ?? "";
                // YouTube Music tabs publish "Artist - Topic" style artists sometimes; strip the YouTube suffix.
                string channel = artist;
                if (artist.EndsWith(" - Topic")) artist = artist[..^8];
                var id = TrackId(appId, props);

                double duration = tl != null ? (tl.EndTime - tl.StartTime).TotalSeconds : 0;
                bool unknownTimeline = tl == null || duration <= 0.5 || tl.LastUpdatedTime.Year < 2000;
                double position = 0;
                if (!unknownTimeline)
                {
                    position = (tl!.Position - tl.StartTime).TotalSeconds;
                    if (playing)
                    {
                        // Position is a snapshot taken at LastUpdatedTime; many apps only refresh it on seek.
                        var age = (DateTimeOffset.UtcNow - tl.LastUpdatedTime).TotalSeconds;
                        if (age > 0 && age < 6 * 3600) position += age;
                    }
                    position = Math.Clamp(position, 0, duration);
                }

                SourceKind shownKind = kind;
                string detail = app;
                bool isVideo = false;
                if (isBrowser)
                {
                    // Browsers don't say which site is playing; YouTube Music sends an album, plain YouTube doesn't.
                    bool ytm = album.Length > 0;
                    if (!(ytm ? AppSettings.Shared.SrcYouTubeBrowser : AppSettings.Shared.SrcYouTubeVideo)) continue;
                    isVideo = !ytm;
                    if (isVideo) (title, artist) = VideoTitle.Song(title, channel);
                    // Only YouTube has "… - Topic" and VEVO channels; anything else could be any site.
                    bool youTube = isVideo && (channel.EndsWith(" - Topic") || channel.EndsWith("VEVO", StringComparison.OrdinalIgnoreCase));
                    shownKind = ytm ? SourceKind.YouTubeMusic : youTube ? SourceKind.YouTube : SourceKind.Browser;
                    detail = (ytm ? "YouTube Music · " : youTube ? "YouTube · " : "") + app;
                }
                else if (kind == SourceKind.Other) detail = app;

                var key = appId;
                _sessions[key] = session;
                if (!_hooked.Contains(key))
                {
                    _hooked.Add(key);
                    session.MediaPropertiesChanged += (_, _) => _pollSoon();
                    session.PlaybackInfoChanged += (_, _) => _pollSoon();
                    session.TimelinePropertiesChanged += (_, _) => _pollSoon();
                }
                list.Add(new PlaybackSnapshot
                {
                    Source = shownKind,
                    Track = new TrackInfo(id, title, artist, album, unknownTimeline ? 0 : duration) { IsVideo = isVideo },
                    IsPlaying = playing,
                    Position = position,
                    PositionUnknown = unknownTimeline,
                    Detail = detail,
                    Key = key,
                });
            }
            catch { }
        }
        return list;
    }

    public byte[]? Artwork(TrackInfo track, string key)
    {
        if (!_sessions.TryGetValue(key, out var session)) return null;
        try
        {
            var props = session.TryGetMediaPropertiesAsync().AsTask().GetAwaiter().GetResult();
            // Only accept the thumbnail if the player still describes the same song.
            if (props == null || TrackId(key, props) != track.Id || props.Thumbnail == null) return null;
            using var ras = props.Thumbnail.OpenReadAsync().AsTask().GetAwaiter().GetResult();
            using var s = ras.AsStreamForRead();
            using var ms = new MemoryStream();
            s.CopyTo(ms);
            return ms.Length > 0 ? ms.ToArray() : null;
        }
        catch { return null; }
    }

    private void Do(string key, Func<GlobalSystemMediaTransportControlsSession, Windows.Foundation.IAsyncOperation<bool>> op)
    {
        if (!_sessions.TryGetValue(key, out var s)) return;
        try { op(s).AsTask().Wait(1500); } catch { }
    }

    public void PlayPause(string key) => Do(key, s => s.TryTogglePlayPauseAsync());
    public void Next(string key) => Do(key, s => s.TrySkipNextAsync());
    public void Previous(string key) => Do(key, s => s.TrySkipPreviousAsync());

    public bool CanSeek(string key)
    {
        if (!_sessions.TryGetValue(key, out var s)) return false;
        try { return s.GetPlaybackInfo()?.Controls?.IsPlaybackPositionEnabled ?? false; } catch { return false; }
    }

    public void Seek(string key, double seconds)
    {
        if (!_sessions.TryGetValue(key, out var s)) return;
        try
        {
            var start = s.GetTimelineProperties()?.StartTime ?? TimeSpan.Zero;
            s.TryChangePlaybackPositionAsync((start + TimeSpan.FromSeconds(Math.Max(0, seconds))).Ticks).AsTask().Wait(1500);
        }
        catch { }
    }
}
