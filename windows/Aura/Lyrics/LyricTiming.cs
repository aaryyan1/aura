using System.Globalization;
using System.Runtime.CompilerServices;
using Aura.Audio;
using Aura.Core;

namespace Aura.Lyrics;

/// <summary>
/// When each word of each line is sung (port of LyricTimeline in LyricTiming.swift).
/// Lyrics files with word tags (enhanced LRC) give exact times. Otherwise words are spread by syllables at this song's
/// own singing pace, and then, while the song plays, a follower listens to the singer: words start at the syllables heard
/// in the vocals, wait through breaths and held notes, and are always done before the next line.
/// </summary>
public sealed class LyricTimeline
{
    public static LyricTimeline Shared { get; } = new(VocalTracker.Shared);
    private readonly VocalTracker _tracker;
    public LyricTimeline(VocalTracker tracker) => _tracker = tracker;

    /// <summary>How far past the aligner's position to show while mid-syllable: hearing a change takes a moment.</summary>
    private const double LookAhead = 0.3;
    /// <summary>The highlight trails its target by about this long, which smooths it.</summary>
    private const double Trail = 0.14;
    /// <summary>How long a word takes to go from dim to fully lit once it starts.</summary>
    private const double Pop = 0.14;
    /// <summary>How far ahead of the highlight (seconds) a word starts lighting.</summary>
    private const double Lead = 0.06;

    private static readonly char[] Space = { ' ' };
    private static string[] Split(string s) => s.Split(Space, StringSplitOptions.RemoveEmptyEntries);
    private const string Vowels = "aeiouyàáâãäåèéêëìíîïòóôõöùúûüýÿæœ";

    // ---------- Estimates ----------

    private sealed record Prepared(LyricWord[][] Words, double[] Ends);
    private readonly ConditionalWeakTable<LyricsData, Prepared> _prepared = new();

    /// <summary>Rough syllable count; good enough to share a line's time between its words.</summary>
    public static double Syllables(string word)
    {
        var letters = string.Concat(word.ToLowerInvariant().Where(char.IsLetter));
        if (letters.Length == 0) return 0.4;
        // Scripts without spaces between syllables (Chinese, Japanese, Korean): one per character.
        if (letters.Any(c => c is >= '\u3040' and <= '\u9FFF' or >= '\uAC00' and <= '\uD7AF')) return letters.Length;
        int groups = 0;
        bool inVowel = false;
        foreach (var ch in letters)
        {
            bool v = Vowels.Contains(ch);
            if (v && !inVowel) groups++;
            inVowel = v;
        }
        if (letters.EndsWith('e') && !letters.EndsWith("le", StringComparison.Ordinal) && groups > 1) groups--;
        return Math.Max(1, groups);
    }

    /// <summary>A short pause after punctuation, in syllables.</summary>
    private static double PauseAfter(string word) => word.Length == 0 ? 0 : ",;:–—".Contains(word[^1]) ? 0.35 : ".!?…".Contains(word[^1]) ? 0.55 : 0;

    private Prepared Prepare(LyricsData l) => _prepared.GetValue(l, static l =>
    {
        var lines = l.Lines;
        // This song's pace: lines sung back-to-back show the true rate; take the brisker end of the spread.
        var rates = new List<double>();
        for (int i = 0; i + 1 < lines.Count; i++)
        {
            double syl = Split(lines[i].Text).Sum(Syllables), gap = lines[i + 1].Time - lines[i].Time;
            if (syl >= 3 && gap > 0.4 && gap < 12) rates.Add(gap / syl);
        }
        rates.Sort();
        double pace = rates.Count == 0 ? 0.28 : Math.Clamp(rates[rates.Count / 4] * 0.95, 0.13, 0.45);
        var est = new LyricWord[lines.Count][];
        var ends = new double[lines.Count];
        for (int i = 0; i < lines.Count; i++)
        {
            var line = lines[i];
            double gap = Math.Max(0.3, (i + 1 < lines.Count ? lines[i + 1].Time : line.Time + 6) - line.Time);
            if (line.Words is { Count: > 0 } exact)
            {
                est[i] = exact.ToArray();
                ends[i] = line.End ?? exact[^1].End;
                continue;
            }
            var parts = Split(line.Text);
            if (parts.Length == 0) { est[i] = Array.Empty<LyricWord>(); ends[i] = line.Time; continue; }
            var weights = parts.Select(Syllables).ToArray();
            var pauses = parts.Select(PauseAfter).ToArray();
            double units = weights.Sum() + pauses.Sum() - pauses[^1];
            double sung = Math.Min(gap * 0.94, Math.Max(0.5, units * pace * 1.05)), t = line.Time;
            est[i] = new LyricWord[parts.Length];
            for (int k = 0; k < parts.Length; k++)
            {
                double d = sung * weights[k] / Math.Max(units, 0.1);
                est[i][k] = new LyricWord(parts[k], t, t + d);
                t += d + (k + 1 < parts.Length ? sung * pauses[k] / Math.Max(units, 0.1) : 0);
            }
            ends[i] = line.Time + sung;
        }
        return new Prepared(est, ends);
    });

    public IReadOnlyList<LyricWord> EstimatedWords(LyricsData l, int i)
    {
        var p = Prepare(l);
        return i >= 0 && i < p.Words.Length ? p.Words[i] : Array.Empty<LyricWord>();
    }

    /// <summary>When singing of line i is expected to stop.</summary>
    public double LineEnd(LyricsData l, int i)
    {
        var p = Prepare(l);
        return i >= 0 && i < p.Ends.Length ? p.Ends[i] : 0;
    }

    /// <summary>The expected-singing model auto-sync compares the audio against.</summary>
    public VocalTracker.Model Model(LyricsData l, long key, double trackDuration)
    {
        var p = Prepare(l);
        var spans = l.Lines.Select((line, i) => (from: line.Time, to: p.Ends[i])).Where(s => s.to > s.from).ToArray();
        // A video version with a longer intro shifts everything; widen the search to cover the length difference.
        double reach = 5;
        if (l.TimedDuration is double d && trackDuration > 0) reach = Math.Max(reach, Math.Min(l.FromVideo ? 75 : 40, Math.Abs(trackDuration - d) + 3));
        return new VocalTracker.Model(key, spans, reach);
    }

    // ---------- Following the singer ----------

    /// <summary>One line being followed live. U is how far through the line the singer is, in syllables; it only moves
    /// forward, so a word that has lit never goes dark again.</summary>
    private sealed class Follow
    {
        public double LastT = double.NaN;      // lyric time of the last step
        public bool Started, Singing, Measured;
        public double U;
        public double ActiveTime, SingTime;    // time singing fresh syllables / singing at all (for pace)
        public double QuietRun;
        public double LastOnsetSeen = -1;
        public double[] Alpha = Array.Empty<double>();
        // What's shown: a highlight that chases the aligner smoothly (limited acceleration, never backwards).
        public double P, V, ShownT = double.NaN;
        public double[] LitAt = Array.Empty<double>(), DoneAt = Array.Empty<double>();   // NaN: not yet
    }

    private enum Kind { Pre, Syllable, Hold, Breath, Done }

    /// <summary>One place the singer can be. Pos: where it sits in the line (syllables). Sub: stage within the state.</summary>
    private readonly record struct State(Kind Kind, double Pos, int Sub = 0, bool Last = false, bool LineLast = false, double Likely = 0)
    {
        public bool IsEntry => Kind == Kind.Syllable && Sub == 0;
    }

    /// <summary>
    /// Per-line syllable layout: where each word starts, how long it is, the line's total, and the alignment states in sung
    /// order: before the line; three sub-states per syllable, then a "held on" state; a two-stage breath after each word
    /// (so a breath has a real length and a wobble isn't one); done.
    /// </summary>
    private sealed record Layout(double[] Starts, double[] Lengths, double Total, double Duration, State[] States);

    private sealed class Song
    {
        public readonly Dictionary<int, Follow> Follows = new();
        public readonly Dictionary<int, Layout> Layouts = new();
        /// <summary>This singer's pace in syllables per second of active singing, learned from lines heard.</summary>
        public readonly List<double> Rates = new();
        public double? Rate => Rates.Count >= 2 ? Rates.OrderBy(x => x).ElementAt(Rates.Count / 2) : null;
    }

    private readonly object _followLock = new();
    // Each song keeps its own state, so two views asking about different songs at once never reset each other.
    private readonly ConditionalWeakTable<LyricsData, Song> _songs = new();

    private Layout LayoutOf(Song s, LyricsData l, int i)
    {
        if (s.Layouts.TryGetValue(i, out var c)) return c;
        var parts = Split(l.Lines[i].Text);
        var starts = new double[parts.Length];
        var lengths = new double[parts.Length];
        double u = 0;
        for (int k = 0; k < parts.Length; k++)
        {
            starts[k] = u; lengths[k] = Syllables(parts[k]);
            u += lengths[k] + (k + 1 < parts.Length ? PauseAfter(parts[k]) : 0);
        }
        double total = Math.Max(u, 0.5);
        var st = new List<State> { new(Kind.Pre, 0) };
        for (int k = 0; k < parts.Length; k++)
        {
            int n = Math.Max(1, (int)Math.Round(lengths[k], MidpointRounding.AwayFromZero));
            double each = lengths[k] / n;
            for (int j = 0; j < n; j++)
            {
                bool last = j == n - 1, lineLast = last && k == parts.Length - 1;
                for (int m = 0; m < 3; m++) st.Add(new(Kind.Syllable, starts[k] + j * each + (m + 0.5) / 3 * each, m, last, lineLast));
                st.Add(new(Kind.Hold, starts[k] + (j + 1) * each - 0.01, 0, last, lineLast));
            }
            if (k + 1 < parts.Length)
                for (int m = 0; m < 2; m++) st.Add(new(Kind.Breath, starts[k] + lengths[k], m, Likely: PauseAfter(parts[k]) > 0 ? 0.6 : 0.22));
        }
        st.Add(new(Kind.Done, total));
        return s.Layouts[i] = new Layout(starts, lengths, total, Math.Max(0.4, LineEnd(l, i) - l.Lines[i].Time), st.ToArray());
    }

    /// <summary>
    /// One 20 ms step of the aligner: a probability for every place the singer could be. Voice on favours syllables, voice
    /// off favours breaths, and a heard syllable start favours moving into the next syllable. Returns the most likely
    /// position (in syllables): the point where half the probability is behind it.
    /// </summary>
    private static double Align(Follow f, Layout lay, double dt, double? voiced, bool heard, double pace)
    {
        var st = lay.States;
        int n = st.Length;
        double a = Math.Min(0.9, dt * pace * 3);      // leave a syllable sub-state
        double b = Math.Min(0.9, dt / 0.12);          // leave a breath (second stage) once the voice is back
        double enter = heard ? 4.0 : 0.3;             // entering a new syllable: with a heard start, or without
        double c = Math.Min(0.9, dt / 0.8);           // leave a held note
        var next = new double[n];
        void MoveOn(int s, double m)
        {
            if (st[s].LineLast) { next[n - 1] += m; return; }
            int e = s + 1;
            while (e < n && st[e].Kind == Kind.Hold) e++;
            if (st[s].Last && st[e].Kind == Kind.Breath)
            {
                next[e] += m * st[e].Likely;
                next[e + 2] += m * (1 - st[e].Likely) * enter;
            }
            else next[e] += m * enter;
        }
        for (int s = 0; s < n; s++)
        {
            double p = f.Alpha[s];
            if (p < 1e-12) continue;
            switch (st[s].Kind)
            {
                case Kind.Pre:
                {
                    // Waiting for the first syllable: a hum or the end of the last line doesn't count, a heard start does.
                    double a0 = Math.Min(0.9, dt / 0.05);
                    next[s] += p * (1 - a0);
                    next[s + 1] += p * a0 * enter;
                    break;
                }
                case Kind.Done:
                    next[s] += p;
                    break;
                case Kind.Syllable:
                {
                    // A clearly heard new syllable can cut the current one short, but never across a breath, so a stray
                    // sound in a pause can't start the next word.
                    double skip = 0;
                    if (heard && st[s].Sub < 2 && !st[s].Last)
                    {
                        int e = s + 1;
                        while (e < n && !st[e].IsEntry) e++;
                        if (e < n) { skip = 0.5; next[e] += p * skip; }
                    }
                    double stay = p * (1 - skip);
                    next[s] += stay * (1 - a);
                    if (st[s].Sub < 2) next[s + 1] += stay * a;
                    else
                    {
                        next[s + 1] += stay * a * 0.3;   // held on
                        MoveOn(s, stay * a * 0.7);
                    }
                    break;
                }
                case Kind.Hold:
                    next[s] += p * (1 - c);
                    MoveOn(s, p * c);
                    break;
                case Kind.Breath when st[s].Sub == 0:
                {
                    double b0 = Math.Min(0.9, dt / 0.08);
                    next[s] += p * (1 - b0);
                    next[s + 1] += p * b0;
                    break;
                }
                case Kind.Breath:
                    next[s] += p * (1 - b);
                    next[s + 1] += p * b * enter;
                    break;
            }
        }
        double total = 0;
        for (int s = 0; s < n; s++)
        {
            if (voiced is double v)
                next[s] *= st[s].Kind switch
                {
                    Kind.Syllable => 0.3 + 0.7 * v,
                    Kind.Hold => (0.3 + 0.7 * v) * (heard ? 0.3 : 1),
                    Kind.Breath => 0.1 + 0.9 * (1 - v),
                    _ => 0.5,
                };
            total += next[s];
        }
        if (total <= 0) return f.U;
        int median = 0;
        double cum = 0;
        for (int s = 0; s < n; s++) next[s] /= total;
        for (int s = 0; s < n; s++) { cum += next[s]; if (cum >= 0.5) { median = s; break; } }
        f.Alpha = next;
        // While they're mid-syllable, show where they are by now. Never during a breath: the next word waits for the voice.
        bool singing = st[median].Kind switch
        {
            Kind.Syllable => (voiced ?? 1) > 0.4,
            Kind.Breath => (voiced ?? 0) > 0.6,
            _ => false,
        };
        return singing ? Math.Min(lay.Total, st[median].Pos + LookAhead * pace) : st[median].Pos;
    }

    private static void Begin(Follow f, Layout lay)
    {
        f.Started = true;
        f.U = 0;
        f.Alpha = new double[lay.States.Length];
        f.Alpha[0] = 1;
    }

    /// <summary>Advances line i's follower from its last step to lyric time t, in steps of at most 20 ms.</summary>
    private Follow Step(Song song, LyricsData l, int i, double t, double offset, long key)
    {
        var line = l.Lines[i];
        var lay = LayoutOf(song, l, i);
        double next = i + 1 < l.Lines.Count ? l.Lines[i + 1].Time : line.Time + lay.Duration + 2;
        double deadline = Math.Max(line.Time + 0.25, next - 0.12);
        if (!song.Follows.TryGetValue(i, out var f) || double.IsNaN(f.LastT) || t - f.LastT > 0.6 || t < f.LastT - 2)
            song.Follows[i] = f = new Follow { LastT = Math.Min(t, line.Time - 0.45) };
        if (t <= f.LastT) return f;   // small step back (sync easing): hold, never un-light
        double pace = song.Rate ?? lay.Total / lay.Duration, now = f.LastT;
        while (now < t - 1e-9)
        {
            double dt = Math.Min(0.02, t - now);
            now += dt;
            var v = _tracker.VoiceAt(key, now - offset);
            if (!f.Started)
            {
                if (v is { } e)
                {
                    bool entering = now >= line.Time - 0.35 && e.Voiced > 0.55f && (e.QuietBefore || now >= line.Time - 0.05);
                    if (entering || now >= line.Time + 0.5)
                    {
                        Begin(f, lay);
                        f.LastOnsetSeen = e.LastOnset ?? -1;
                        f.Singing = e.Voiced > 0.45f;
                    }
                }
                else if (now >= line.Time) Begin(f, lay);
                continue;
            }
            // The singer's state, tracked whether or not the words have caught up.
            bool fresh = false;
            if (v is { } s)
            {
                // Hysteresis, and a short hang-over so the gap between two syllables isn't a "pause".
                if (s.Voiced > 0.5f) { f.Singing = true; f.QuietRun = 0; }
                else if (s.Voiced < 0.25f) { f.QuietRun += dt; if (f.QuietRun > 0.12) f.Singing = false; }
                if (s.LastOnset is double o && o > f.LastOnsetSeen + 0.03) { f.LastOnsetSeen = o; fresh = true; }
                if (f.Singing)
                {
                    f.SingTime += dt;
                    if (s.LastOnset is double lo && s.HeardUpTo - lo < 0.45) f.ActiveTime += dt;
                }
            }
            if (f.U >= lay.Total) continue;
            double remaining = lay.Total - f.U, left = deadline - now;
            if (left <= 0) { f.U = lay.Total; continue; }
            double u = Math.Max(f.U, Align(f, lay, dt, v?.Voiced, fresh, pace));
            // Out of time for what's left: catch up smoothly so the line is done before the next one.
            // (Assumes they can sing a good deal faster than usual before forcing anything.)
            if (left < remaining / (pace * 1.7) + 0.15) u = Math.Max(u, u + remaining / Math.Max(0.05, left - 0.1) * dt);
            f.U = Math.Min(lay.Total, u);
        }
        f.LastT = t;
        return f;
    }

    /// <summary>
    /// Words of line i as they should light up now, in lyric time. Line mode: the whole line at once. Word mode: exact times
    /// if the file has them; otherwise the follower. Without a song key, the estimates.
    /// </summary>
    public IReadOnlyList<LyricWord> Words(LyricsData l, int i, LyricsTimingMode mode, double time, double offset, long? key)
    {
        var est = EstimatedWords(l, i);
        if (est.Count == 0) return est;
        var line = l.Lines[i];
        var outp = new LyricWord[est.Count];
        if (mode == LyricsTimingMode.Line)
        {
            double end = Math.Max(line.Time + 0.3, LineEnd(l, i)), fill = Smooth01((time - line.Time) / 0.25);
            for (int k = 0; k < outp.Length; k++) outp[k] = new LyricWord(est[k].Text, line.Time, end, fill);
            return outp;
        }
        if (line.Words != null || key == null || time < line.Time - 0.5)
        {
            // Timed words (from the file, or estimated when not following): a steady wipe from start to end.
            for (int k = 0; k < outp.Length; k++)
                outp[k] = est[k] with { Fill = Math.Clamp((time - est[k].Start) / Math.Max(0.08, est[k].End - est[k].Start), 0, 1) };
            return outp;
        }
        lock (_followLock)
        {
            var song = _songs.GetOrCreateValue(l);
            var lay = LayoutOf(song, l, i);
            double next = i + 1 < l.Lines.Count ? l.Lines[i + 1].Time : double.PositiveInfinity;
            // Lines that are over (this one, or earlier ones the view has moved on from): learn the singer's pace from
            // each, as syllables per second of singing, measured from the audio, not from how words were shown.
            foreach (var (j, done) in song.Follows)
            {
                if (done.Measured || !(j < i || time >= next)) continue;
                done.Measured = true;
                // Between "time with fresh syllables" (too short when some go unheard) and "all time singing" (too long
                // with held notes).
                double tm = (done.ActiveTime + done.SingTime) / 2;
                if (tm <= 0.8) continue;
                song.Rates.Add(Math.Clamp(song.Layouts[j].Total / tm, 1.8, 5.0));
                if (song.Rates.Count > 8) song.Rates.RemoveAt(0);
            }
            Follow f;
            if (time >= next)
            {
                if (!song.Follows.TryGetValue(i, out f!)) song.Follows[i] = f = new Follow { LastT = time };
                f.Started = true;
                f.U = lay.Total;
            }
            else f = Step(song, l, i, time, offset, key.Value);
            double pace = song.Rate ?? lay.Total / lay.Duration;
            Glide(f, lay, time, pace);
            for (int k = 0; k < outp.Length; k++)
            {
                double c = lay.Starts[k], len = Math.Max(0.3, lay.Lengths[k]), lit = f.LitAt[k];
                // A word lights up in full as soon as it starts being sung: a quick wipe, not spread over the whole word.
                double fill = double.IsNaN(lit) ? 0 : Smooth01((time - lit) / Pop);
                double start = !double.IsNaN(lit) ? lit
                    : time + Math.Max(0.001, (f.Started ? c - f.P : lay.Total) / pace + (f.Started ? 0 : Math.Max(0, line.Time - time)));
                double end = !double.IsNaN(f.DoneAt[k]) ? f.DoneAt[k] : Math.Max(start + 0.05, time + Math.Max(0, c + len - f.P) / pace);
                outp[k] = new LyricWord(est[k].Text, start, end, fill);
            }
            return outp;
        }
    }

    /// <summary>
    /// Moves the shown highlight toward the aligner's position like something with a little mass: it speeds up and slows
    /// down smoothly, never jumps (except after a seek) and never goes back. Records when each word started and finished
    /// lighting, so animations keyed to those moments stay put.
    /// </summary>
    private static void Glide(Follow f, Layout lay, double time, double pace)
    {
        int n = lay.Starts.Length;
        if (f.LitAt.Length != n) { f.LitAt = Enumerable.Repeat(double.NaN, n).ToArray(); f.DoneAt = (double[])f.LitAt.Clone(); }
        double target = f.Started ? f.U : 0;
        if (double.IsNaN(f.ShownT) || time - f.ShownT > 0.5 || time < f.ShownT - 1)
        {
            // First look or a seek: show where the singer is, without sweeping there.
            f.P = Math.Max(f.P, target); f.V = 0;
        }
        else if (time > f.ShownT)
        {
            double dt = time - f.ShownT, gap = Math.Max(0, target - f.P), maxAcc = Math.Max(8, pace * 14);
            f.V += Math.Clamp(gap / Trail - f.V, -maxAcc * dt, maxAcc * dt);   // trail the target slightly (it already looks ahead)
            f.V = Math.Clamp(f.V, 0, gap / dt);
            f.P += f.V * dt;
        }
        f.ShownT = double.IsNaN(f.ShownT) ? time : Math.Max(f.ShownT, time);
        for (int k = 0; k < n; k++)
        {
            // Light a word a moment before the highlight reaches it, so it's bright as the singer hits it.
            double c = lay.Starts[k], at = c - Lead * pace;
            if (double.IsNaN(f.LitAt[k]) && f.Started && f.P > at) f.LitAt[k] = time - Math.Min(0.03, Math.Max(0, f.P - at) / Math.Max(0.1, f.V));
            if (double.IsNaN(f.DoneAt[k]) && f.P >= c + Math.Max(0.3, lay.Lengths[k])) f.DoneAt[k] = time;
        }
    }

    private static double Smooth01(double x) { x = Math.Clamp(x, 0, 1); return x * x * (3 - 2 * x); }

    /// <summary>How lit a word is at <paramref name="time"/> (0 → 1 over a quick ramp from its start).</summary>
    public static double Lit(LyricWord w, double time) => w.Fill ?? Smooth01((time - w.Start) / Math.Clamp(w.End - w.Start, 0.06, 0.16));
}

/// <summary>
/// How far the lyrics are shifted for the song that's playing (port of LyricSync). UI thread, except <see cref="Offset"/>.
/// Auto: measured from the vocals, remembered per song, refined while it plays. Manual: the user's − / + nudges, remembered
/// per song; a manual setting wins until reset.
/// </summary>
public sealed class LyricSync
{
    public static LyricSync Shared { get; } = new();
    public enum SyncStatus { Off, Listening, Auto, Manual, Exact }

    public SyncStatus Status { get; private set; } = SyncStatus.Off;
    /// <summary>The status or the offset changed.</summary>
    public event Action? Changed;

    private const string ManualKey = "lyricsManualOffsets", AutoKey = "lyricsAutoOffsets";
    private readonly Dictionary<string, double> _manual = AppSettings.Shared.GetMap(ManualKey), _auto = AppSettings.Shared.GetMap(AutoKey);
    private string? _key;
    private double _from, _target, _changedAt = -10;
    private LyricsData? _lyrics;
    private double _trackDuration;

    public static long Hash(string s)
    {
        long h = 5381;
        foreach (var b in System.Text.Encoding.UTF8.GetBytes(s)) h = unchecked(h * 33 + b);
        return h == 0 ? 1 : h;
    }

    private long KeyHash => _key == null ? 0 : Hash(_key);

    private LyricSync()
    {
        VocalTracker.Shared.OnEstimate = AutoEstimate;
        AppSettings.Shared.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(AppSettings.LyricsAutoSync)) Refresh(); };
    }

    /// <summary>The offset to use now: eases to a new value over 0.6 s so lyrics never jump.</summary>
    public double Offset()
    {
        double x = Math.Clamp((Clock.Now - _changedAt) / 0.6, 0, 1);
        return _from + (_target - _from) * x * x * (3 - 2 * x);
    }

    private double? ManualOffset => _key != null && _manual.TryGetValue(_key, out var v) ? v : null;
    private double? AutoOffset => _key != null && _auto.TryGetValue(_key, out var v) ? v : null;

    /// <summary>Auto-sync runs when it's turned on, and always for a video whose length doesn't match the song's
    /// (its intro shifts every line, by an amount nobody knows in advance).</summary>
    private bool AutoOn => AppSettings.Shared.LyricsAutoSync || _lyrics?.FromVideo == true;

    /// <summary>Called by NowPlayingCenter when the song or its lyrics change.</summary>
    public void Update(string? key, LyricsData? lyrics, double trackDuration)
    {
        bool songChanged = key != _key;
        _key = key;
        _lyrics = lyrics;
        _trackDuration = trackDuration;
        if (songChanged) VocalTracker.Shared.Reset();
        SetTarget(ManualOffset ?? AutoOffset ?? 0, songChanged);
        Refresh();
    }

    /// <summary>Works out the status and tells the tracker what to look for.</summary>
    private void Refresh()
    {
        bool synced = _lyrics?.IsSynced == true, exact = _lyrics?.HasWordTiming == true;
        Status = !synced ? SyncStatus.Off
            : ManualOffset != null ? SyncStatus.Manual
            : exact && AutoOffset == null ? SyncStatus.Exact
            : !AutoOn ? SyncStatus.Off
            : AutoOffset != null ? SyncStatus.Auto : SyncStatus.Listening;
        VocalTracker.Shared.SetModel(synced && _key != null && AutoOn && ManualOffset == null && !exact
            ? LyricTimeline.Shared.Model(_lyrics!, KeyHash, _trackDuration) : null);
        Changed?.Invoke();
    }

    private void SetTarget(double t, bool instantly)
    {
        _from = instantly ? t : Offset();
        _changedAt = instantly ? -10 : Clock.Now;
        _target = t;
    }

    /// <summary>− / + : shift this song's lyrics by d seconds (positive = lyrics earlier).</summary>
    public void Nudge(double d)
    {
        if (_key == null) return;
        // From where it's heading, so quick presses add up.
        double v = Math.Round((_target + d) * 10, MidpointRounding.AwayFromZero) / 10;
        _manual[_key] = v;
        AppSettings.Shared.SetMap(ManualKey, _manual);
        SetTarget(v, false);
        Refresh();
    }

    /// <summary>Back to automatic for this song.</summary>
    public void ResetToAuto()
    {
        if (_key == null) return;
        _manual.Remove(_key);
        AppSettings.Shared.SetMap(ManualKey, _manual);
        SetTarget(AutoOffset ?? 0, false);
        Refresh();
    }

    private void AutoEstimate(long hash, double o, double confidence)
    {
        if (_key == null || hash != KeyHash || ManualOffset != null || !AutoOn) return;
        double next = o;
        if (AutoOffset is double c)
        {
            // Small differences are noise once settled; larger, confident ones move the sync.
            if (Math.Abs(o - c) <= 0.07) return;
            next = c + (o - c) * Math.Min(0.7, 0.25 + confidence * 0.15);
        }
        next = Math.Round(next, 2);
        if (_auto.Count > 3000) _auto.Clear();
        _auto[_key] = next;
        AppSettings.Shared.SetMap(AutoKey, _auto);
        SetTarget(next, false);
        Refresh();
    }

    public static string Signed(double v, string format = "0.0") => (v < 0 ? "−" : "+") + Math.Abs(v).ToString(format, CultureInfo.InvariantCulture) + " s";

    /// <summary>Where the offset is heading (what the user should read while it eases there).</summary>
    public double Target => _target;

    public string StatusText
    {
        get
        {
            string amount = Math.Abs(_target) < 0.05 ? "" : " " + Signed(_target);
            return Status switch
            {
                SyncStatus.Listening => VocalTracker.Shared.IsListening(KeyHash) ? "Listening to sync…" : "Sync" + amount,
                SyncStatus.Auto => "Auto-synced" + amount,
                SyncStatus.Manual => "Your sync" + amount,
                SyncStatus.Exact => "Word-timed lyrics",
                _ => "Sync" + amount,
            };
        }
    }
}
