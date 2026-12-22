using System.Globalization;
using System.Windows;
using System.Windows.Threading;
using Aura.Audio;
using Aura.Core;
using Aura.Lyrics;

namespace Aura.UI;

/// <summary>
/// `--synctest` (port of SyncTest in PerfProbe.swift): a synthetic song with a known "singer" (centre-panned harmonic
/// syllables with vowel formants, breaths, held notes and hums) over kick, snare, hats, bass and wide pads. The lyrics are
/// deliberately shifted; auto-sync must find the shift, and word mode must light words as they're sung. Writes synctest.txt.
/// Songs vary a lot (9–20% of words early), so several fixed ones are run and those two limits are judged over all of them.
/// </summary>
public static class SyncTest
{
    private sealed record SungWord(string Text, double Start, double End, List<(double at, double length)> Syllables);
    private const int Rate = 48000;

    private static readonly string[] Text =
    {
        "Under the paper moon we wander", "Counting the windows lighting one by one", "Hold the moment, never let it go",
        "Silver rivers running through the city", "Every heartbeat echoes in the dark", "We were dancing on the edge of morning",
        "Call my name and I will follow", "Golden echoes fading into blue", "Never wanted anything but this",
        "Painted skies are falling all around us", "Take my hand and run into the light", "Only you can make the silence sing",
        "Waiting for the summer to begin", "All the stars are listening tonight", "Breathe in slowly, let the music move you",
        "Somewhere in the distance there's a fire", "Stay a little longer by my side", "Morning comes and carries us away",
    };

    private sealed class Result
    {
        public readonly List<string> Log = new();
        public double? SyncError;
        public int Early, Words;
    }

    /// <param name="seed">One song only, or 0 for the standard six.</param>
    public static void Run(int seed)
    {
        Task.Run(() =>
        {
            var log = new List<string>();
            try
            {
                var cases = (seed > 0 ? new[] { seed } : new[] { 1, 2, 3, 4, 5, 6 }).SelectMany(sd => new[]
                {
                    ("lyrics 1.7 s late", 1.7, 0.0, true), ("lyrics 0.6 s early", -0.6, 0.0, true),
                    ("video with 12 s longer intro", -12.0, 12.0, true), ("no vocals (instrumental)", 0.9, 0.0, false),
                }.Select(c => (c, sd))).ToArray();
                var results = new Result[cases.Length];
                Parallel.For(0, cases.Length, new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount / 2) }, i =>
                {
                    var ((name, shift, intro, vocals), sd) = cases[i];
                    Case($"song {sd}, {name}", shift, intro, vocals, new Random(sd), results[i] = new Result());
                });
                foreach (var r in results) log.AddRange(r.Log);
                var errors = results.Where(r => r.SyncError != null).Select(r => r.SyncError!.Value).ToList();
                int early = results.Sum(r => r.Early), words = results.Sum(r => r.Words), good = errors.Count(e => e < 0.12);
                log.Add("all songs together:");
                log.Add((errors.OrderBy(e => e).ElementAt(errors.Count / 2) < 0.12 && errors.All(e => e < 0.25) ? "PASS " : "FAIL ") + $"auto-sync: median error under 0.12 s and none over 0.25 s (within 0.12 s on {good} of {errors.Count}, worst {errors.Max():0.00} s)");
                log.Add((early <= words * 0.17 ? "PASS " : "FAIL ") + $"words don't run ahead through pauses and held notes ({100.0 * early / words:0.0}% early, limit 17%)");
            }
            catch (Exception e) { log.Add("FAIL " + e); }
            Directory.CreateDirectory(App.LogDir);
            File.WriteAllLines(Path.Combine(App.LogDir, "synctest.txt"), log);
            Application.Current.Dispatcher.BeginInvoke(() => App.Quit(), DispatcherPriority.ApplicationIdle);
        });
    }

    /// <summary>`--synth-song dir`: writes that song as a near-silent WAV with an .lrc beside it whose lines are 1.7 s late,
    /// for trying auto-sync through the real player.</summary>
    public static void WriteSong(string dir)
    {
        Directory.CreateDirectory(dir);
        var (audio, _, _, lines) = Synth(1.7, 0, true, new Random(1));
        using (var w = new NAudio.Wave.WaveFileWriter(Path.Combine(dir, "synth.wav"), NAudio.Wave.WaveFormat.CreateIeeeFloatWaveFormat(Rate, 2)))
            w.WriteSamples(audio.Select(x => x * 0.005f).ToArray(), 0, audio.Length);
        File.WriteAllLines(Path.Combine(dir, "synth.lrc"), lines.Select(l => string.Format(CultureInfo.InvariantCulture, "[{0:00}:{1:00.00}]{2}", (int)l.Time / 60, l.Time % 60, l.Text)));
    }

    private static (float[] audio, List<(double start, List<SungWord> words)> truth, double length, List<LyricLine> lines) Synth(double shift, double intro, bool vocals, Random rng)
    {
        double Rnd(double a, double b) => a + rng.NextDouble() * (b - a);
        var truth = new List<(double start, List<SungWord> words)>();
        var hums = new List<(double at, double length)>();
        double t = 4 + intro;
        foreach (var line in Text)
        {
            double wt = t;
            var words = new List<SungWord>();
            var parts = line.Split(' ');
            int breathAfter = Rnd(0, 1) < 0.4 ? rng.Next(1, parts.Length - 1) : -1, holdWord = Rnd(0, 1) < 0.35 ? rng.Next(parts.Length) : -1;
            for (int k = 0; k < parts.Length; k++)
            {
                int n = Math.Max(1, (int)LyricTimeline.Syllables(parts[k]));
                var sy = new List<(double, double)>();
                double st = wt;
                for (int si = 0; si < n; si++)
                {
                    double d = Rnd(0.2, 0.34);
                    if (k == holdWord && si == n - 1) d += Rnd(0.6, 1.3);
                    sy.Add((st, d));
                    st += d;
                }
                words.Add(new SungWord(parts[k], wt, st, sy));
                wt = st + Rnd(0.02, 0.09) + (parts[k].EndsWith(',') ? 0.3 : 0) + (k == breathAfter ? Rnd(0.5, 1.0) : 0);
            }
            truth.Add((t, words));
            double gap = Rnd(0.7, 2.8);
            if (gap > 1.4 && Rnd(0, 1) < 0.5) hums.Add((wt + 0.15, Math.Min(gap - 0.5, Rnd(0.6, 1.3))));
            t = wt + gap;
        }
        double length = t + 3;
        int total = (int)(length * Rate);
        var a = new float[total * 2];
        void Add(int s, double l, double r) { if (s < total) { a[2 * s] += (float)l; a[2 * s + 1] += (float)r; } }
        for (int beat = 0; beat * 0.5 < length; beat++)
        {
            int s0 = (int)(beat * 0.5 * Rate);
            for (int k = 0; k < Rate / 4; k++)
            {
                double x = k / (double)Rate, v = Math.Sin(2 * Math.PI * (55 + 90 * Math.Exp(-x * 30)) * x) * Math.Exp(-x * 9) * 0.55;
                Add(s0 + k, v, v);
            }
            if (beat % 2 == 1)
                for (int k = 0; k < (int)(0.18 * Rate); k++) { double v = Rnd(-1, 1) * Math.Exp(-k / (double)Rate * 22) * 0.35; Add(s0 + k, v, v); }
            for (int h = 0; h < 2; h++)
                for (int k = 0; k < Rate / 20; k++) { double e = Math.Exp(-k / (double)Rate * 80) * 0.12; Add(s0 + h * Rate / 4 + k, Rnd(-1, 1) * e, Rnd(-1, 1) * e); }
        }
        double[][] chords = { new[] { 220.0, 277, 330 }, new[] { 196.0, 247, 294 }, new[] { 175.0, 220, 262 }, new[] { 165.0, 208, 247 } };
        Parallel.For(0, total, s =>
        {
            double x = s / (double)Rate, l = 0, r = 0;
            var c = chords[(int)(x / 2) % 4];
            for (int n = 0; n < 3; n++)
            {
                l += Math.Sin(2 * Math.PI * c[n] * x + n) * 0.06 + Math.Sin(2 * Math.PI * c[n] * 2.003 * x) * 0.02;
                r += Math.Sin(2 * Math.PI * c[n] * 1.004 * x + n * 2.1) * 0.06 + Math.Sin(2 * Math.PI * c[n] * 1.998 * x + 1) * 0.02;
            }
            double bass = Math.Sin(2 * Math.PI * c[0] / 4 * x) * 0.18;
            Add(s, l + bass, r + bass);
        });
        if (vocals)
        {
            (double, double)[] formants = { (700, 1200), (300, 2300), (500, 900), (400, 2000), (600, 1700) };
            int index = 0;
            var voice = truth.SelectMany(x => x.words).SelectMany(w => w.Syllables).Select(s => (s.at, s.length, hum: false)).Concat(hums.Select(h => (h.at, h.length, hum: true)));
            foreach (var (st, sd, hum) in voice)
            {
                double f0 = hum ? 220 : Rnd(190, 290);
                var (f1, f2) = hum ? (300.0, 900.0) : formants[index % formants.Length];
                index++;
                for (int k = 0; k < (int)(sd * Rate); k++)
                {
                    double x = k / (double)Rate, v = 0;
                    double env = Math.Min(1, x / (hum ? 0.15 : 0.025)) * Math.Min(1, (sd - x) / (hum ? 0.2 : 0.05)) * (hum ? 0.7 : 1);
                    for (int h = 1; h <= 12; h++)
                    {
                        double fh = f0 * h * (1 + 0.006 * Math.Sin(2 * Math.PI * 5.5 * x));
                        double g = Math.Exp(-Math.Pow((fh - f1) / 180, 2)) + 0.7 * Math.Exp(-Math.Pow((fh - f2) / 220, 2)) + 0.08;
                        v += Math.Sin(2 * Math.PI * fh * x) * g / Math.Sqrt(h);
                    }
                    Add((int)(st * Rate) + k, v * env * 0.16, v * env * 0.16);
                }
            }
        }
        // The lyrics file: line times = truth + shift, with ±60 ms of human timing error. Line-level only.
        var lines = truth.Select((x, k) => new LyricLine(k, Math.Max(0, x.start + shift + Rnd(-0.06, 0.06)), string.Join(" ", x.words.Select(w => w.Text)))).ToList();
        return (a, truth, length, lines);
    }

    private static void Case(string name, double shift, double intro, bool vocals, Random rng, Result result)
    {
        string F(double v, string f = "0.00") => v.ToString(f, CultureInfo.InvariantCulture);
        var log = result.Log;
        void Check(bool ok, string what) => log.Add((ok ? "PASS " : "FAIL ") + what);
        var (audio, truth, length, lines) = Synth(shift, intro, vocals, rng);
        var lyrics = new LyricsData { Lines = lines, Source = "synctest", TimedDuration = intro > 0 ? length - intro : null };
        long key = LyricSync.Hash("synctest|" + name);
        var tracker = new VocalTracker();
        var timeline = new LyricTimeline(tracker);
        var model = timeline.Model(lyrics, key, length);
        log.Add($"{name}: song {length:0} s, true offset {F(shift)}");
        double? firstLock = null, estimate = null;
        var litAt = truth.Select(x => new double?[x.words.Count]).ToList();
        var wasLit = truth.Select(x => new bool[x.words.Count]).ToList();
        var litStart = new Dictionary<(int, int), double>();
        int flickers = 0, pops = 0, startMoves = 0, calls = 0, lastLine = -1;
        double lastFront = 0, callTime = 0, nextCheck = 8 + intro;
        const int chunk = 512;
        int total = audio.Length / 2;
        for (int s = 0; s < total;)
        {
            int n = Math.Min(chunk, total - s);
            tracker.Feed(audio.AsSpan(s * 2, n * 2), 2, Rate, AudioAnalyzer.Feed.Local, (s + n) / (double)Rate, key);
            s += n;
            double now = s / (double)Rate, lt = now + 0.06 + shift;
            // Words replayed live from the audio heard so far, at the true offset (so this measures following, not auto-sync).
            if (vocals && lyrics.IndexAt(lt) is int li)
            {
                double c0 = Clock.Now;
                var live = timeline.Words(lyrics, li, LyricsTimingMode.Word, lt, shift, key);
                callTime += Clock.Now - c0; calls++;
                double front = live.Sum(w => LyricTimeline.Lit(w, lt));
                if (lastLine == li && front - lastFront > 0.25) pops++;
                (lastLine, lastFront) = (li, front);
                for (int k = 0; k < live.Count; k++)
                {
                    double x = LyricTimeline.Lit(live[k], lt);
                    if (x > 0)
                    {
                        if (litStart.TryGetValue((li, k), out var s0) && Math.Abs(s0 - live[k].Start) > 0.001) startMoves++;
                        litStart[(li, k)] = live[k].Start;
                    }
                    bool lit = x > 0.01;
                    if (lit) litAt[li][k] ??= lt;
                    if (wasLit[li][k] && !lit) flickers++;
                    wasLit[li][k] = lit;
                }
            }
            if (now < nextCheck) continue;
            nextCheck += 1.5;
            if (VocalTracker.EstimateOffset(tracker.FramesFor(key, now - 75), model) is not { } r) continue;
            if (firstLock == null) { firstLock = now; estimate = r.offset; }
            else if (Math.Abs(r.offset - estimate!.Value) > 0.07) estimate += (r.offset - estimate) * 0.5;
        }
        if (!vocals)
        {
            Check(estimate == null, "no false sync without a singer" + (estimate is double g ? $" (guessed {F(g)})" : ""));
            return;
        }
        result.SyncError = estimate is double found ? Math.Abs(found - shift) : 99;
        if (estimate is double e) log.Add($"     auto-sync found {F(e)} s (error {F(Math.Abs(e - shift))} s), locked {F(firstLock!.Value - truth[0].start, "0")} s after singing began");
        else Check(false, "auto-sync never became confident");
        var heard = new List<double>();
        var guessed = new List<double>();
        int early = 0;
        for (int li = 0; li < truth.Count; li++)
        {
            var est = timeline.EstimatedWords(lyrics, li);
            for (int k = 0; k < truth[li].words.Count; k++)
            {
                double at = truth[li].words[k].Start + shift;
                guessed.Add(Math.Abs(est[k].Start - at));
                if (litAt[li][k] is not double x) continue;
                heard.Add(Math.Abs(x - at));
                if (x < at - 0.35) early++;
            }
        }
        double Median(List<double> v) => v.OrderBy(x => x).ElementAtOrDefault(v.Count / 2);
        double m = Median(heard), mg = Median(guessed);
        log.Add($"     {F(callTime / Math.Max(1, calls) * 1000, "0.000")} ms per update, {guessed.Count - heard.Count} words never lit while on screen");
        Check(pops <= 3 && startMoves == 0, $"the highlight moves smoothly ({pops} pops, {startMoves} start changes)");
        Check(heard.Count > 0 && m <= mg * 0.75 && m <= 0.24, $"following the singer beats guessing from the text (median {F(m)} s vs {F(mg)} s)");
        Check(flickers == 0, $"no flicker ({flickers})");
        (result.Early, result.Words) = (early, guessed.Count);
        log.Add($"     {early}/{guessed.Count} words early");
    }
}
