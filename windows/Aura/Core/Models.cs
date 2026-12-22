using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace Aura.Core;

public enum SourceKind { AppleMusic, Spotify, YouTubeMusic, Browser, Other, Local, YouTube }

public static class SourceKindInfo
{
    public static string Name(this SourceKind k) => k switch
    {
        SourceKind.AppleMusic => "Apple Music",
        SourceKind.Spotify => "Spotify",
        SourceKind.YouTubeMusic => "YouTube Music",
        SourceKind.YouTube => "YouTube",
        SourceKind.Browser => "Browser",
        SourceKind.Local => "Aura Player",
        _ => "Media",
    };

    /// Segoe Fluent Icons glyphs.
    public static string Glyph(this SourceKind k) => k switch
    {
        SourceKind.AppleMusic => "\uEC4F",
        SourceKind.Spotify => "\uE704",
        SourceKind.YouTubeMusic => "\uE714",
        SourceKind.YouTube => "\uE714",
        SourceKind.Browser => "\uE774",
        SourceKind.Local => "\uE958",
        _ => "\uE8D6",
    };
}

public sealed record TrackInfo(
    string Id,
    string Title,
    string Artist,
    string Album,
    double Duration,
    string? ArtworkUrl = null,
    string? FilePath = null)
{
    /// <summary>A music video, so its length and title may differ from the song's.</summary>
    public bool IsVideo { get; init; }
}

public sealed class PlaybackSnapshot
{
    public SourceKind Source;
    public TrackInfo? Track;
    public bool IsPlaying;
    /// <summary>false when the source can only guess the play state.</summary>
    public bool PlayStateKnown = true;
    public double Position;
    /// <summary>When true the position is unknown (the source never reports a timeline).</summary>
    public bool PositionUnknown;
    public string Detail = "";
    public string? Hint;
    /// <summary>When the position was read: the middle of the poll call.</summary>
    public DateTime CapturedAt = DateTime.UtcNow;
    /// <summary>Identifies the player instance (e.g. SMTC app id) so the chooser can keep it.</summary>
    public string Key = "";
}

/// <summary>A place music can come from. All methods are called on NowPlayingCenter's poll thread.</summary>
public interface IMediaSource
{
    bool IsEnabled { get; }
    /// <summary>Returns one snapshot per player this source sees (SMTC can see several apps).</summary>
    IReadOnlyList<PlaybackSnapshot> Poll();
    byte[]? Artwork(TrackInfo track, string key);
    void PlayPause(string key);
    void Next(string key);
    void Previous(string key);
    void Seek(string key, double seconds);
    bool CanSeek(string key);
}

/// <summary>Small synchronous HTTP helpers for background threads. No personal data is ever sent.</summary>
public static class Http
{
    private static readonly HttpClient Client = Create();

    private static HttpClient Create()
    {
        var c = new HttpClient(new SocketsHttpHandler { PooledConnectionLifetime = TimeSpan.FromMinutes(5) });
        c.DefaultRequestHeaders.UserAgent.ParseAdd("Aura/1.0 (personal music visualizer)");
        c.Timeout = Timeout.InfiniteTimeSpan;
        return c;
    }

    public static byte[]? GetBytes(string url, double timeoutSeconds, IDictionary<string, string>? headers = null)
    {
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(timeoutSeconds));
            using var req = new HttpRequestMessage(HttpMethod.Get, url);
            if (headers != null) foreach (var kv in headers) req.Headers.TryAddWithoutValidation(kv.Key, kv.Value);
            using var resp = Client.Send(req, HttpCompletionOption.ResponseContentRead, cts.Token);
            if (!resp.IsSuccessStatusCode) return null;
            using var s = resp.Content.ReadAsStream(cts.Token);
            using var ms = new MemoryStream();
            s.CopyTo(ms);
            return ms.ToArray();
        }
        catch { return null; }
    }

    public static JsonDocument? GetJson(string url, double timeoutSeconds, IDictionary<string, string>? headers = null)
    {
        var b = GetBytes(url, timeoutSeconds, headers);
        if (b == null) return null;
        try { return JsonDocument.Parse(b); } catch { return null; }
    }

    public static void Post(string url, object? json, double timeoutSeconds, IDictionary<string, string>? headers = null)
    {
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(timeoutSeconds));
            using var req = new HttpRequestMessage(HttpMethod.Post, url);
            if (headers != null) foreach (var kv in headers) req.Headers.TryAddWithoutValidation(kv.Key, kv.Value);
            if (json != null)
                req.Content = new StringContent(JsonSerializer.Serialize(json), Encoding.UTF8, "application/json");
            using var resp = Client.Send(req, cts.Token);
        }
        catch { }
    }
}

public static class Fmt
{
    public static string Time(double t)
    {
        if (double.IsNaN(t) || double.IsInfinity(t) || t < 0) return "0:00";
        int s = (int)t;
        return s >= 3600 ? $"{s / 3600}:{s / 60 % 60:00}:{s % 60:00}" : $"{s / 60}:{s % 60:00}";
    }
}

/// <summary>A serial work queue on one background thread, with delayed scheduling (like a GCD serial queue).</summary>
public sealed class SerialQueue
{
    private readonly System.Collections.Concurrent.BlockingCollection<Action> _work = new();

    public SerialQueue(string name)
    {
        var t = new Thread(() =>
        {
            foreach (var a in _work.GetConsumingEnumerable())
            {
                try { a(); }
                catch (Exception ex) { System.Diagnostics.Debug.WriteLine($"[{name}] {ex}"); }
            }
        }) { IsBackground = true, Name = name };
        t.SetApartmentState(ApartmentState.MTA);
        t.Start();
    }

    public void Async(Action a) => _work.Add(a);

    public void After(double seconds, Action a)
    {
        Timer? timer = null;
        timer = new Timer(_ => { _work.Add(a); timer?.Dispose(); }, null, TimeSpan.FromSeconds(seconds), Timeout.InfiniteTimeSpan);
    }
}
