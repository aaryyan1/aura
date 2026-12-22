using System.Windows;

namespace Aura.Audio;

/// <summary>
/// Where the song is right now, readable from any thread (audio threads included).
/// NowPlayingCenter pushes to it whenever its own interpolated clock changes.
/// </summary>
public sealed class SongClock
{
    public static SongClock Shared { get; } = new();
    private readonly object _lock = new();
    private long _key;
    private double _base, _baseMedia;
    private bool _playing;

    public void Set(long key, double position, double at, bool playing)
    {
        lock (_lock) { _key = key; _base = position; _baseMedia = at; _playing = playing; }
    }

    /// <summary>Song key and position at clock time <paramref name="t"/>, or null while nothing is playing.</summary>
    public (long key, double position)? Read(double t)
    {
        lock (_lock) return _playing && _key != 0 ? (_key, _base + (t - _baseMedia)) : null;
    }
}

/// <summary>
/// Listens to the music for the singer (port of VocalTracker.swift): how much voice-like sound is in the centre of the
/// stereo mix (vocals are almost always mixed dead centre; most instruments are spread wide), and the moments a new sung
/// syllable begins. Lyrics use this to start words when they're actually sung, and to work out how far a lyrics file is
/// off from the recording that's playing (auto-sync).
/// </summary>
public sealed class VocalTracker
{
    public static VocalTracker Shared { get; } = new();

    /// <summary>Voiced: 0…1 how clearly the voice is on in this frame, judged against this song's own levels; -1 until known.</summary>
    public readonly record struct Frame(double T, long Key, float Vocal, float Level, float Voiced);

    /// <param name="Voiced">0…1, averaged over the last ~50 ms.</param>
    /// <param name="QuietBefore">The voice was off shortly before (a fresh entry rather than a held line).</param>
    /// <param name="LastOnset">Song time of the latest sung-syllable start, if any in the last 2 s.</param>
    /// <param name="HeardUpTo">Song time of the newest frame used.</param>
    public readonly record struct VoiceState(float Voiced, bool QuietBefore, double? LastOnset, double HeardUpTo);

    /// <summary>What the lyrics expect: when each line is sung, in lyric time. Reach: how far (±s) the offset (lyric time − song time) may be.</summary>
    public sealed record Model(long Key, (double from, double to)[] Spans, double Reach);

    private const int N = 1024;
    private readonly float[] _window = new float[N], _mid = new float[N], _side = new float[N];
    private int _pos, _sinceHop;
    private double _sampleRate = 48000, _lastLocalFeed = -10;
    private readonly object _feedLock = new();

    // Scratch (feed thread, under _feedLock).
    private readonly float[] _re = new float[N], _im = new float[N], _pm = new float[N / 2], _ps = new float[N / 2];
    private float[] _centre = Array.Empty<float>(), _prefix = Array.Empty<float>();
    private bool[] _peak0 = Array.Empty<bool>(), _peak1 = Array.Empty<bool>(), _peak2 = Array.Empty<bool>();

    private readonly object _lock = new();   // everything below
    private readonly List<Frame> _frames = new(9100);
    private Model? _model;
    private double _lastEstimate;
    private volatile bool _estimating;
    // This song's voice levels (dB), refreshed about once a second from the last ~25 s.
    private float _levelLow, _levelHigh, _voicedEma;
    private bool _levelsReady;
    private long _levelsKey;
    private int _sinceLevels = 1000;
    // Syllable starts heard as a dip-and-rise in the voice's energy (a consonant between two sung vowels, or the voice
    // coming in). Drums can't fake these and a held note has none.
    private float _sylPeak = -100, _sylTrough = -100, _sylPrev0 = -100, _sylPrev1 = -100;
    private float _sylPeakLevel = -100, _sylTroughLevel = -100, _levelEma = -100;
    private double _sylTroughT;
    private readonly List<(double t, long key)> _syllables = new();

    /// <summary>Receives auto-sync results (key, offset, confidence) on the UI thread.</summary>
    public Action<long, double, double>? OnEstimate;

    /// <summary>The app uses <see cref="Shared"/>; tests make their own.</summary>
    public VocalTracker()
    {
        for (int i = 0; i < N; i++) _window[i] = 0.5f * (1 - MathF.Cos(2 * MathF.PI * i / N));
    }

    /// <summary>Interleaved audio in. <paramref name="songTime"/> is only passed by tests; normally the song clock is read.</summary>
    public void Feed(ReadOnlySpan<float> samples, int channels, double sampleRate, AudioAnalyzer.Feed source, double? songTime = null, long key = 1)
    {
        if (channels < 1 || sampleRate <= 0) return;
        var now = Clock.Now;
        lock (_feedLock)
        {
            if (source == AudioAnalyzer.Feed.System && now - _lastLocalFeed < 0.3) return;
            if (source == AudioAnalyzer.Feed.Local) _lastLocalFeed = now;
            _sampleRate = sampleRate;
            int hop = Math.Max(64, (int)(sampleRate / 100)), count = samples.Length / channels;
            for (int j = 0; j < count; j++)
            {
                float l = samples[j * channels], r = channels > 1 ? samples[j * channels + 1] : l;
                _mid[_pos] = (l + r) * 0.5f;
                _side[_pos] = (l - r) * 0.5f;
                _pos = (_pos + 1) & (N - 1);
                if (++_sinceHop < hop) continue;
                _sinceHop = 0;
                double lag = (count - 1 - j) / sampleRate;
                if (songTime is double st) Analyze(st - lag, key);
                else if (SongClock.Shared.Read(now - lag) is { } c) Analyze(c.position, c.key);
            }
        }
    }

    // ---------- Features (feed thread) ----------

    private void Power(float[] ring, float[] power)
    {
        for (int i = 0; i < N; i++) { _re[i] = ring[(_pos + i) & (N - 1)] * _window[i]; _im[i] = 0; }
        Fft.Forward(_re, _im);
        // 4×: the scale of the Mac's packed real FFT, so every threshold below matches.
        for (int i = 0; i < N / 2; i++) power[i] = 4 * (_re[i] * _re[i] + _im[i] * _im[i]);
    }

    private void Analyze(double t, long key)
    {
        Power(_mid, _pm);
        Power(_side, _ps);
        double binHz = _sampleRate / N;
        int lo = Math.Max(1, (int)(200 / binHz)), hi = Math.Min(N / 2 - 1, (int)(4000 / binHz)), mc = hi - lo + 1;
        if (_centre.Length != mc)
        {
            _centre = new float[mc]; _prefix = new float[mc + 1];
            _peak0 = new bool[mc]; _peak1 = new bool[mc]; _peak2 = new bool[mc];
        }
        // Centre-only energy: what's in the mid channel and not explained by the side channel.
        float total = 0;
        for (int k = 0; k < mc; k++)
        {
            float c = Math.Max(0, _pm[k + lo] - 2 * _ps[k + lo]);
            _centre[k] = c;
            total += _pm[k + lo];
            _prefix[k + 1] = _prefix[k] + c;
        }
        // Harmonic energy: spectral peaks standing well above their neighbourhood. A voice is a stack of harmonics;
        // drums, hats and breath are smooth noise and contribute almost nothing here.
        float harmSum = 0;
        Array.Clear(_peak0);
        for (int k = 1; k < mc - 1; k++)
        {
            int a0 = Math.Max(0, k - 6), a1 = Math.Min(mc, k + 7);
            float avg = (_prefix[a1] - _prefix[a0]) / (a1 - a0), c = _centre[k];
            if (!(c > _centre[k - 1] && c >= _centre[k + 1] && c > 2.5f * avg)) continue;
            _peak0[k] = true;
            // Only a peak that has lasted (also there 10 and 20 ms ago) is a harmonic; noise peaks flicker.
            if ((_peak1[k] || _peak1[k - 1] || _peak1[k + 1]) && (_peak2[k] || _peak2[k - 1] || _peak2[k + 1]))
                harmSum += c - avg;
        }
        (_peak0, _peak1, _peak2) = (_peak2, _peak0, _peak1);
        float vocal = 10 * MathF.Log10(harmSum + 1e-10f);
        float level = 10 * MathF.Log10(total + 1e-10f);   // everything (drums too), for telling a consonant from a drum hit
        bool silent = total < 1e-7f;

        Model? model;
        lock (_lock)
        {
            Track(t, key, vocal, level, silent);
            model = _model;
            var now = Clock.Now;
            if (model == null || model.Key != key || _estimating || now - _lastEstimate <= 1.5) return;
            _lastEstimate = now;
            _estimating = true;
        }
        var snapshot = FramesFor(key, t - 75);
        Task.Run(() =>
        {
            try
            {
                if (EstimateOffset(snapshot, model) is { } r)
                    Application.Current?.Dispatcher.BeginInvoke(() => OnEstimate?.Invoke(key, r.offset, r.confidence));
            }
            finally { _estimating = false; }
        });
    }

    /// <summary>Judges the frame against this song's own levels and looks for syllable starts. Under _lock.</summary>
    private void Track(double t, long key, float vocal, float level, bool silent)
    {
        if (key != _levelsKey)
        {
            _levelsKey = key; _levelsReady = false; _sinceLevels = 1000; _voicedEma = 0;
            _sylPeak = _sylTrough = _sylPrev0 = _sylPrev1 = _levelEma = -100;
        }
        if (++_sinceLevels >= 100)
        {
            _sinceLevels = 0;
            var vals = new List<float>(2500);
            for (int j = _frames.Count - 1; j >= 0 && vals.Count < 2500; j--)
                if (_frames[j].Key == key && _frames[j].Vocal > -50) vals.Add(_frames[j].Vocal);
            if (vals.Count > 300)
            {
                vals.Sort();
                _levelLow = vals[vals.Count * 3 / 10]; _levelHigh = vals[vals.Count * 85 / 100];
                _levelsReady = _levelHigh - _levelLow > 4;
            }
        }
        float voiced = -1, d = _levelHigh - _levelLow;
        if (_levelsReady)
        {
            float on = _levelLow + d * 0.68f, off = _levelLow + d * 0.42f;
            float v = silent ? 0 : Math.Clamp((vocal - off) / (on - off), 0, 1);
            _voicedEma += (v - _voicedEma) * 0.5f;
            voiced = _voicedEma;
        }
        _frames.Add(new Frame(t, key, silent ? -100 : vocal, level, voiced));
        if (_frames.Count > 9000) _frames.RemoveRange(0, _frames.Count - 8000);
        if (!_levelsReady) return;

        float x = silent ? _levelLow - 6 : vocal;
        float sm = (x + _sylPrev0 + _sylPrev1) / 3;
        _sylPrev1 = _sylPrev0; _sylPrev0 = x;
        _levelEma = _levelEma < -99 ? level : _levelEma + (level - _levelEma) * 0.5f;
        if (sm < _sylTrough) { _sylTrough = sm; _sylTroughT = t; _sylTroughLevel = _levelEma; }
        // Rising out of a dip of at least ~a quarter of this song's voice range, into the voice range.
        float dip = Math.Max(2.5f, d * 0.22f);
        bool rose = sm > _sylTrough + dip && _sylPeak - _sylTrough > dip && sm > _levelLow + d * 0.45f;
        // A consonant makes everything quieter; a drum hit hides the voice while making everything louder.
        if (rose && _sylTroughLevel < _sylPeakLevel + 0.5f &&
            (_syllables.Count == 0 || _sylTroughT - _syllables[^1].t > 0.09 || _syllables[^1].key != key))
        {
            _syllables.Add((_sylTroughT + 0.02, key));
            if (_syllables.Count > 4000) _syllables.RemoveRange(0, 1000);
        }
        if (rose || sm > _sylPeak)
        {
            _sylPeak = _sylTrough = sm; _sylTroughT = t; _sylPeakLevel = _sylTroughLevel = _levelEma;
        }
    }

    // ---------- Queries (any thread) ----------

    public void SetModel(Model? m) { lock (_lock) { _model = m; _lastEstimate = 0; } }

    public Frame[] FramesFor(long key, double since)
    {
        lock (_lock) return _frames.Where(f => f.Key == key && f.T >= since).ToArray();
    }

    public double[] SyllableStarts(long key) { lock (_lock) return _syllables.Where(s => s.key == key).Select(s => s.t).ToArray(); }

    /// <summary>True while audio for this song is arriving (so waiting for the singer makes sense).</summary>
    public bool IsListening(long key)
    {
        lock (_lock)
        {
            if (_frames.Count == 0 || _frames[^1].Key != key) return false;
            return SongClock.Shared.Read(Clock.Now) is { } c && Math.Abs(c.position - _frames[^1].T) < 0.6;
        }
    }

    /// <summary>The voice at song time <paramref name="st"/>, from audio heard up to then. Null with no recent audio for this song, or before its voice levels are known.</summary>
    public VoiceState? VoiceAt(long key, double st)
    {
        lock (_lock)
        {
            int i = _frames.Count - 1, scanned = 0;
            while (i >= 0 && scanned < 4000 && (_frames[i].Key != key || _frames[i].T > st)) { i--; scanned++; }
            if (i < 0 || _frames[i].Key != key || _frames[i].T <= st - 0.3 || _frames[i].Voiced < 0) return null;
            double newest = _frames[i].T;
            float sum = 0, n = 0, before = 1;
            for (int j = i; j >= 0 && _frames[j].T > newest - 0.45; j--)
            {
                var f = _frames[j];
                if (f.Key != key || f.Voiced < 0) continue;
                if (f.T > newest - 0.05) { sum += f.Voiced; n++; }
                else if (f.T < newest - 0.12) before = Math.Min(before, f.Voiced);
            }
            double? last = null;
            for (int j = _syllables.Count - 1; j >= 0 && _syllables[j].t >= newest - 2; j--)
                if (_syllables[j].key == key && _syllables[j].t <= newest) { last = _syllables[j].t; break; }
            return new VoiceState(n > 0 ? sum / n : 0, before < 0.25f, last, newest);
        }
    }

    public void Reset() { lock (_lock) { _frames.Clear(); _syllables.Clear(); } }

    // ---------- Auto-sync ----------

    private static float[] Robust(float[] x)
    {
        var s = (float[])x.Clone();
        Array.Sort(s);
        float med = s[s.Length / 2];
        var dev = x.Select(v => MathF.Abs(v - med)).ToArray();
        Array.Sort(dev);
        float mad = Math.Max(1e-3f, dev[dev.Length / 2]);
        return x.Select(v => Math.Clamp((v - med) / (1.4826f * mad), -3, 3)).ToArray();
    }

    private static double[] ZScore(double[] x)
    {
        double m = x.Average(), sd = Math.Max(1e-6, Math.Sqrt(x.Sum(v => (v - m) * (v - m)) / x.Length));
        return x.Select(v => (v - m) / sd).ToArray();
    }

    /// <summary>
    /// Finds the offset (lyric time − song time) at which the lyrics' expected singing best matches the singing heard:
    /// the voice coming in where a line starts after a pause, present where lines are sung and absent in gaps.
    /// Null until there's enough evidence to be confident.
    /// </summary>
    public static (double offset, double confidence)? EstimateOffset(Frame[] raw, Model model)
    {
        var fr = raw.Where(f => f.Vocal > -50).OrderBy(f => f.T).ToArray();
        if (fr.Length <= 800 || fr[^1].T - fr[0].T <= 10) return null;
        double first = fr[0].T, last = fr[^1].T;
        var lv = fr.Select(f => f.Vocal).ToArray();
        var v = Robust(lv);
        var spans = model.Spans;
        bool Sung(double L)
        {
            int lo = 0, hi = spans.Length - 1;
            while (lo <= hi)
            {
                int mid = (lo + hi) / 2;
                if (spans[mid].to < L) lo = mid + 1; else if (spans[mid].from > L) hi = mid - 1; else return true;
            }
            return false;
        }
        int step = Math.Max(1, fr.Length / 3000);
        double Overlap(double o)
        {
            double sumM = 0, sumVM = 0, sumV = 0, cnt = 0;
            for (int i = 0; i < fr.Length; i += step)
            {
                if (Sung(fr[i].T + o)) { sumM++; sumVM += v[i]; }
                sumV += v[i]; cnt++;
            }
            return (sumVM - sumV * sumM / cnt) / cnt;
        }
        // Voice entrances: the voice coming in after at least a quarter second of quiet.
        var sorted = (float[])lv.Clone();
        Array.Sort(sorted);
        float low = sorted[sorted.Length * 3 / 10], high = sorted[sorted.Length * 85 / 100];
        float onLv = low + (high - low) * 0.5f, offLv = low + (high - low) * 0.3f;
        var entrances = new List<double>();
        int quiet = 0, run = 0;
        for (int k = 1; k < fr.Length - 1; k++)
        {
            float sm = (lv[k - 1] + lv[k] + lv[k + 1]) / 3;
            if (sm < offLv) { quiet++; run = 0; }
            else if (sm > onLv && ++run == 6 && quiet >= 25) { entrances.Add(fr[k - 5].T); quiet = 0; }
            if (run > 6) quiet = 0;
        }
        // Lines the lyrics say begin after a pause: those are where entrances must line up.
        var gapped = spans.Where((sp, k) => k == 0 || sp.from - spans[k - 1].to >= 0.45).Select(sp => sp.from).ToArray();
        (double score, int matched, List<double> diffs) Edges(double o)
        {
            double sc = 0;
            var diffs = new List<double>();
            foreach (var g in gapped)
            {
                double t = g - o;
                if (t <= first + 0.3 || t >= last - 0.3) continue;
                double bestD = 9;
                foreach (var e in entrances) if (Math.Abs(e - t) < Math.Abs(bestD)) bestD = e - t;
                sc += Math.Exp(-(bestD * bestD) / (0.09 * 0.09));
                if (Math.Abs(bestD) < 0.15) diffs.Add(g - (t + bestD));
            }
            return (sc, diffs.Count, diffs);
        }
        var offs = new double[(int)Math.Floor(2 * model.Reach / 0.02) + 1];
        for (int i = 0; i < offs.Length; i++) offs[i] = -model.Reach + i * 0.02;
        var edges = offs.Select(Edges).ToArray();
        var ze = ZScore(edges.Select(e => e.score).ToArray());
        var zo = ZScore(offs.Select(Overlap).ToArray());
        // Entrances decide; the overall voice/lyrics overlap breaks ties and rules out far-off matches.
        var combined = ze.Select((e, i) => e + zo[i] * 0.35).ToArray();
        int bi = Array.IndexOf(combined, combined.Max());
        var d = edges[bi].diffs;
        d.Sort();
        double best = d.Count == 0 ? offs[bi] : d[d.Count / 2], bestS = combined[bi];
        int lines = edges[bi].matched;
        // Is there really a voice that comes and goes with the lyrics? An instrumental has no such contrast.
        double inSum = 0, inN = 0, outSum = 0, outN = 0;
        for (int k = 0; k < fr.Length; k += 2)
        {
            if (Sung(fr[k].T + best)) { inSum += v[k]; inN++; } else { outSum += v[k]; outN++; }
        }
        double contrast = inN > 50 && outN > 50 ? inSum / inN - outSum / outN : 0;
        double rival = combined.Where((_, i) => Math.Abs(offs[i] - offs[bi]) > 0.45).DefaultIfEmpty(0).Max();
        double confidence = bestS - rival;
        // Lock early when one answer clearly wins; otherwise wait for more evidence.
        bool enough = lines >= 4 || (lines >= 3 && confidence > 1.5) || (lines >= 2 && confidence > 3);
        return enough && bestS > 2.6 && confidence > 0.9 && contrast > 0.6 ? (best, confidence) : null;
    }
}
