using System.Text.RegularExpressions;
using Aura.Lyrics;

namespace Aura.Players;

/// <summary>Works out the song behind a video's title and channel, so its lyrics can be found.</summary>
public static class VideoTitle
{
    private static readonly string[] Separators = { " - ", " – ", " — ", " -- ", " ~ " };
    private static readonly string[] ChannelTails = { " - Topic", "VEVO", "Vevo", " Official", "Official", " Music" };
    private static readonly string[] TitleTails = { " Official Music Video", " Official Video", " Official Audio", " Lyric Video", " Lyrics", " Audio", " Visualizer" };
    private static readonly Regex Describes = new(@"\b(official|video|audio|lyrics?|visuali[sz]er|mv|live|4k|hd)\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly char[] Quotes = { ' ', '"', '\'', '“', '”', '‘', '’' };

    public static (string title, string artist) Song(string title, string channel)
    {
        int bar = title.IndexOf(" | ", StringComparison.Ordinal);
        if (bar > 0 && (Describes.IsMatch(title[(bar + 3)..]) || title[..bar].Contains(" - "))) title = title[..bar];
        var t = LyricsService.CleanTitle(title);
        string song = t, artist = "";
        foreach (var sep in Separators)
        {
            int i = t.IndexOf(sep, StringComparison.Ordinal);
            if (i <= 0 || i + sep.Length >= t.Length) continue;
            artist = t[..i].Trim(Quotes);
            song = t[(i + sep.Length)..];
            break;
        }
        if (artist.Length == 0)
        {
            artist = channel;
            foreach (var tail in ChannelTails)
                if (artist.Length > tail.Length && artist.EndsWith(tail, StringComparison.Ordinal)) artist = artist[..^tail.Length];
            artist = artist.Trim();
        }
        song = song.Trim();
        foreach (var tail in TitleTails)
            if (song.Length > tail.Length && song.EndsWith(tail, StringComparison.OrdinalIgnoreCase)) { song = song[..^tail.Length]; break; }
        song = song.Trim(Quotes);
        return (song.Length > 0 ? song : title, artist);
    }
}
