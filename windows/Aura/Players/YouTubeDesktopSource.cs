using System.Text.Json;
using Aura.Core;

namespace Aura.Players;

/// <summary>
/// The open-source YouTube Music desktop app (th-ch / "Pear") with its API Server plugin enabled.
/// Preferred over that app's SMTC session: it has exact position and a cover URL.
/// </summary>
public sealed class YouTubeDesktopSource : IMediaSource
{
    public const string Key = "ytdesktop";
    private DateTime _backoffUntil = DateTime.MinValue;

    public bool IsEnabled => AppSettings.Shared.SrcYouTubeDesktop;

    private static string Base => $"http://127.0.0.1:{AppSettings.Shared.YtDesktopPort}/api/v1/";

    private static Dictionary<string, string> Headers()
    {
        var token = AppSettings.Shared.YtDesktopToken.Trim();
        var h = new Dictionary<string, string>();
        if (token.Length > 0) h["Authorization"] = token.StartsWith("Bearer ") ? token : "Bearer " + token;
        return h;
    }

    public IReadOnlyList<PlaybackSnapshot> Poll()
    {
        // When the app isn't running, don't hammer the port every poll.
        if (DateTime.UtcNow < _backoffUntil) return Array.Empty<PlaybackSnapshot>();
        using var doc = Http.GetJson(Base + "song", 0.5, Headers());
        if (doc == null || doc.RootElement.ValueKind != JsonValueKind.Object)
        {
            _backoffUntil = DateTime.UtcNow.AddSeconds(4);
            return Array.Empty<PlaybackSnapshot>();
        }
        var o = doc.RootElement;
        string? S(string n) => o.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
        double D(string n) => o.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : 0;
        var title = S("title");
        if (string.IsNullOrEmpty(title)) return Array.Empty<PlaybackSnapshot>();
        var vid = S("videoId") ?? title;
        var artist = S("artist") ?? "";
        if (artist.EndsWith(" - Topic")) artist = artist[..^8];
        bool paused = o.TryGetProperty("isPaused", out var p) && p.ValueKind == JsonValueKind.True;
        return new[]
        {
            new PlaybackSnapshot
            {
                Source = SourceKind.YouTubeMusic,
                Track = new TrackInfo("yt:" + vid, title, artist, S("album") ?? "", D("songDuration"), S("imageSrc")),
                IsPlaying = !paused,
                Position = D("elapsedSeconds"),
                Detail = "Desktop app",
                Key = Key,
            },
        };
    }

    public byte[]? Artwork(TrackInfo track, string key) =>
        track.ArtworkUrl is string url ? Http.GetBytes(url, 5) : null;

    private static void Command(string path, object? json = null) => Http.Post(Base + path, json, 1, Headers());

    public void PlayPause(string key) => Command("toggle-play");
    public void Next(string key) => Command("next");
    public void Previous(string key) => Command("previous");
    public void Seek(string key, double seconds) => Command("seek-to", new { seconds = (int)seconds });
    public bool CanSeek(string key) => true;
}
