using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Aura.Core;

namespace Aura.Lyrics;

public sealed record LyricLine(int Id, double Time, string Text);

public sealed class LyricsData
{
    public IReadOnlyList<LyricLine> Lines { get; init; } = Array.Empty<LyricLine>();
    public string? Plain { get; init; }
    public string Source { get; init; } = "";
    public bool IsSynced => Lines.Count > 0;

    /// <summary>Index of the line being sung at <paramref name="time"/>.</summary>
    public int? IndexAt(double time)
    {
        if (!IsSynced || time < Lines[0].Time - 0.05) return null;
        int lo = 0, hi = Lines.Count - 1;
        while (lo < hi)
        {
            int mid = (lo + hi + 1) / 2;
            if (Lines[mid].Time <= time) lo = mid; else hi = mid - 1;
        }
        return lo;
    }
}

/// <summary>Synced lyrics from a sidecar .lrc file or the free LRCLIB service (lrclib.net).</summary>
public static class LyricsService
{
    /// <summary>Stands in for the network in tests.</summary>
    public static Func<TrackInfo, LyricsData?>? TestProvider;

    public static LyricsData? Fetch(TrackInfo track)
    {
        if (TestProvider != null) return TestProvider(track);
        if (track.FilePath != null)
        {
            try
            {
                var lrc = Path.ChangeExtension(track.FilePath, ".lrc");
                if (File.Exists(lrc))
                {
                    var lines = ParseLrc(File.ReadAllText(lrc, Encoding.UTF8));
                    if (lines.Count > 0) return new LyricsData { Lines = lines, Source = "Local .lrc file" };
                }
            }
            catch { }
        }
        var title = CleanTitle(track.Title);
        var artist = track.Artist;
        if (title.Length == 0) return null;
        if (artist.Length > 0 && track.Duration > 0)
        {
            var got = LrclibGet(title, artist, track.Album, track.Duration);
            if (got != null) return got;
        }
        return LrclibSearch(title, artist, track.Duration);
    }

    private static string Q(string s) => Uri.EscapeDataString(s);

    private static LyricsData? LrclibGet(string title, string artist, string album, double duration)
    {
        var url = $"https://lrclib.net/api/get?track_name={Q(title)}&artist_name={Q(artist)}&album_name={Q(album)}&duration={(int)Math.Round(duration)}";
        using var doc = Http.GetJson(url, 8);
        if (doc == null || doc.RootElement.ValueKind != JsonValueKind.Object) return null;
        return Make(doc.RootElement);
    }

    private static LyricsData? LrclibSearch(string title, string artist, double duration)
    {
        var url = artist.Length == 0
            ? $"https://lrclib.net/api/search?q={Q(title)}"
            : $"https://lrclib.net/api/search?track_name={Q(title)}&artist_name={Q(artist)}";
        using var doc = Http.GetJson(url, 8);
        if (doc == null || doc.RootElement.ValueKind != JsonValueKind.Array) return null;
        var arr = doc.RootElement.EnumerateArray().ToList();
        double Score(JsonElement o)
        {
            double s = 0;
            if (Str(o, "syncedLyrics") is { Length: > 0 }) s += 100;
            if (duration > 0 && Num(o, "duration") is double d) s -= Math.Abs(d - duration);
            return s;
        }
        foreach (var o in arr.OrderByDescending(Score))
        {
            if (duration > 0 && Num(o, "duration") is double d && Math.Abs(d - duration) > 8) continue;
            var l = Make(o);
            if (l != null) return l;
        }
        return null;
    }

    private static string? Str(JsonElement o, string name) =>
        o.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static double? Num(JsonElement o, string name) =>
        o.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : null;

    private static LyricsData? Make(JsonElement o)
    {
        if (o.TryGetProperty("instrumental", out var ins) && ins.ValueKind == JsonValueKind.True)
            return new LyricsData { Lines = new[] { new LyricLine(0, 0, "♪ Instrumental ♪") }, Source = "LRCLIB" };
        var synced = Str(o, "syncedLyrics") is string s ? ParseLrc(s) : new List<LyricLine>();
        var plain = Str(o, "plainLyrics");
        if (synced.Count == 0 && string.IsNullOrEmpty(plain)) return null;
        return new LyricsData { Lines = synced, Plain = plain, Source = "LRCLIB" };
    }

    private static readonly Regex Stamp = new(@"\[(\d+):(\d+(?:[.:]\d+)?)\]", RegexOptions.Compiled);

    public static List<LyricLine> ParseLrc(string text)
    {
        var outp = new List<(double t, string s)>();
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.TrimEnd('\r');
            var ms = Stamp.Matches(line);
            if (ms.Count == 0) continue;
            var last = ms[^1];
            var lyric = line[(last.Index + last.Length)..].Trim();
            foreach (Match m in ms)
            {
                double min = double.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
                double sec = double.TryParse(m.Groups[2].Value.Replace(':', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : 0;
                outp.Add((min * 60 + sec, lyric));
            }
        }
        return outp.OrderBy(x => x.t).Select((x, i) => new LyricLine(i, x.t, x.s.Length == 0 ? "♪" : x.s)).ToList();
    }

    private static readonly string[] Junk = { "official", "video", "audio", "lyric", "visualizer", "visualiser", "mv", "hd", "4k", "remaster", "music video", "explicit" };
    private static readonly Regex Group = new(@"\s*[\(\[]([^\)\]]*)[\)\]]", RegexOptions.Compiled);

    /// <summary>Strips YouTube-style decorations like "(Official Video)" or "[Lyrics]".</summary>
    public static string CleanTitle(string title)
    {
        var result = Group.Replace(title, m =>
        {
            var inner = m.Groups[1].Value.ToLowerInvariant();
            return Junk.Any(inner.Contains) ? "" : m.Value;
        });
        return result.Trim();
    }
}
