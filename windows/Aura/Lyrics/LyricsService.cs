using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Aura.Core;

namespace Aura.Lyrics;

public sealed record LyricLine(int Id, double Time, string Text)
{
    /// <summary>Exact per-word times, when the lyrics file has them (enhanced LRC: <c>&lt;mm:ss.xx&gt;word</c>).</summary>
    public IReadOnlyList<LyricWord>? Words { get; init; }
    /// <summary>When singing of this line stops, if the file says (the closing word tag).</summary>
    public double? End { get; init; }
}

/// <param name="Start">When it lit (stable once lit) or is expected to.</param>
/// <param name="Fill">How lit the word is right now, 0…1. Null: work it out from the times.</param>
public readonly record struct LyricWord(string Text, double Start, double End, double? Fill = null);

public sealed class LyricsData
{
    public IReadOnlyList<LyricLine> Lines { get; init; } = Array.Empty<LyricLine>();
    public string? Plain { get; init; }
    public string Source { get; init; } = "";
    /// <summary>Length of the recording these lyrics were timed to (LRCLIB's duration), if known.</summary>
    public double? TimedDuration { get; init; }
    /// <summary>Found for a video whose length differs from the song's (intro, outro, skits).</summary>
    public bool FromVideo { get; init; }
    public bool IsSynced => Lines.Count > 0;
    private bool? _wordTiming;
    public bool HasWordTiming => _wordTiming ??= Lines.Any(l => l.Words != null);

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
        var found = LrclibSearch(title, artist, track.Duration, track.IsVideo);
        // Music videos sometimes credit only the main artist, or spell it differently: search for the words instead.
        if (found == null && track.IsVideo && artist.Length > 0) found = LrclibSearch(title + " " + artist, "", track.Duration, true);
        return found;
    }

    private static string Q(string s) => Uri.EscapeDataString(s);

    private static LyricsData? LrclibGet(string title, string artist, string album, double duration)
    {
        var url = $"https://lrclib.net/api/get?track_name={Q(title)}&artist_name={Q(artist)}&album_name={Q(album)}&duration={(int)Math.Round(duration)}";
        using var doc = Http.GetJson(url, 8);
        if (doc == null || doc.RootElement.ValueKind != JsonValueKind.Object) return null;
        return Make(doc.RootElement);
    }

    private static LyricsData? LrclibSearch(string title, string artist, double duration, bool video)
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
            bool off = false;
            if (duration > 0 && Num(o, "duration") is double d)
            {
                // A music video can be much longer than the song (intro, outro), never much shorter.
                if (video ? d > duration + 8 || d < duration - 150 : Math.Abs(d - duration) > 8) continue;
                off = video && Math.Abs(d - duration) > 3;
            }
            var l = Make(o, off);
            if (l != null) return l;
        }
        return null;
    }

    private static string? Str(JsonElement o, string name) =>
        o.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static double? Num(JsonElement o, string name) =>
        o.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : null;

    private static LyricsData? Make(JsonElement o, bool fromVideo = false)
    {
        if (o.TryGetProperty("instrumental", out var ins) && ins.ValueKind == JsonValueKind.True)
            return new LyricsData { Lines = new[] { new LyricLine(0, 0, "♪ Instrumental ♪") }, Source = "LRCLIB" };
        var synced = Str(o, "syncedLyrics") is string s ? ParseLrc(s) : new List<LyricLine>();
        var plain = Str(o, "plainLyrics");
        if (synced.Count == 0 && string.IsNullOrEmpty(plain)) return null;
        return new LyricsData { Lines = synced, Plain = plain, Source = "LRCLIB", TimedDuration = Num(o, "duration"), FromVideo = fromVideo };
    }

    private static readonly Regex Stamp = new(@"\[(\d+):(\d+(?:[.:]\d+)?)\]", RegexOptions.Compiled);
    private static readonly Regex WordStamp = new(@"<(\d+):(\d+(?:[.:]\d+)?)>", RegexOptions.Compiled);

    private static double Seconds(Match m) =>
        double.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture) * 60 +
        (double.TryParse(m.Groups[2].Value.Replace(':', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : 0);

    private static string[] WordsOf(string s) => s.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);

    public static List<LyricLine> ParseLrc(string text)
    {
        var outp = new List<LyricLine>();
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.TrimEnd('\r');
            var ms = Stamp.Matches(line);
            if (ms.Count == 0) continue;
            var last = ms[^1];
            var (lyric, words, end) = ParseWords(line[(last.Index + last.Length)..]);
            foreach (Match m in ms) outp.Add(new LyricLine(0, Seconds(m), lyric.Length == 0 ? "♪" : lyric) { Words = words, End = end });
        }
        return outp.OrderBy(x => x.Time).Select((x, i) => x with { Id = i }).ToList();
    }

    /// <summary>Splits a line with optional <c>&lt;mm:ss.xx&gt;</c> word tags into plain text plus timed words.</summary>
    private static (string text, List<LyricWord>? words, double? end) ParseWords(string body)
    {
        var tags = WordStamp.Matches(body);
        var plain = string.Join(" ", WordsOf(WordStamp.Replace(body, "")));
        if (tags.Count < 2) return (plain, null, null);
        var words = new List<LyricWord>();
        for (int k = 0; k < tags.Count; k++)
        {
            int from = tags[k].Index + tags[k].Length, to = k + 1 < tags.Count ? tags[k + 1].Index : body.Length;
            var parts = WordsOf(body[from..to]);
            double start = Seconds(tags[k]), end = k + 1 < tags.Count ? Seconds(tags[k + 1]) : start + 0.4;
            // A tagged chunk can hold several words; share its time between them.
            for (int j = 0; j < parts.Length; j++)
                words.Add(new LyricWord(parts[j], start + (end - start) * j / parts.Length, start + (end - start) * (j + 1) / parts.Length));
        }
        return (plain, words.Count == 0 ? null : words, Seconds(tags[^1]));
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
