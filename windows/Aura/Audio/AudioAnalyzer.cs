using System.Diagnostics;
using Aura.Core;

namespace Aura.Audio;

public sealed class AudioLevels
{
    public const int BandCount = 64;
    public float[] Bands = new float[BandCount];
    public float Bass, Mid, Treble, Level;
    /// <summary>1 on a detected beat, decaying to 0.</summary>
    public float Beat;
    /// <summary>Seconds since the last detected beat.</summary>
    public float BeatAge = 10;
    public int BeatCount;
    public bool IsLive;

    public AudioLevels Clone()
    {
        var c = (AudioLevels)MemberwiseClone();
        c.Bands = (float[])Bands.Clone();
        return c;
    }
}

public static class Clock
{
    private static readonly Stopwatch Sw = Stopwatch.StartNew();
    /// <summary>Monotonic seconds, like CACurrentMediaTime.</summary>
    public static double Now => Sw.Elapsed.TotalSeconds;
}

/// <summary>
/// Turns raw audio samples into smoothed spectrum bands and beat pulses at 60 Hz (port of AudioAnalyzer.swift).
/// Samples come from the local player (preferred) or WASAPI loopback.
/// </summary>
public sealed class AudioAnalyzer
{
    public static AudioAnalyzer Shared { get; } = new();

    public enum Feed { Local, System }

    private const int N = 2048;
    private readonly float[] _ring = new float[N];
    private int _ringPos;
    private double _sampleRate = 48000;
    private double _lastLocalFeed = -10, _lastAnyFeed = -10;
    private readonly object _lock = new();
    private readonly float[] _window = new float[N];
    private AudioLevels _levels = new();
    private float _peakDb = -40;
    private readonly float[] _bassHistory = new float[43];
    private int _bassHistoryPos;
    private double _lastBeat;
    private double _silentSince;
    private double _synthPhase;
    private Thread? _thread;

    /// <summary>Set by NowPlayingCenter so the analyzer can fake gentle motion when no audio is available.</summary>
    public volatile bool IsPlayingHint;

    private AudioAnalyzer()
    {
        for (int i = 0; i < N; i++) _window[i] = 0.5f * (1 - MathF.Cos(2 * MathF.PI * i / N));
    }

    public void Start()
    {
        if (_thread != null) return;
        _thread = new Thread(() =>
        {
            var next = Clock.Now;
            while (true)
            {
                next += 1.0 / 60.0;
                Process();
                var wait = next - Clock.Now;
                if (wait > 0) Thread.Sleep(TimeSpan.FromSeconds(wait));
                else next = Clock.Now;
            }
        }) { IsBackground = true, Name = "aura.analyzer", Priority = ThreadPriority.AboveNormal };
        _thread.Start();
    }

    /// <summary>Called from audio threads with interleaved float samples; reads the first channel.</summary>
    public void FeedSamples(ReadOnlySpan<float> samples, int channels, double sampleRate, Feed source)
    {
        var now = Clock.Now;
        lock (_lock)
        {
            if (source == Feed.System && now - _lastLocalFeed < 0.3) return;
            if (source == Feed.Local) _lastLocalFeed = now;
            _lastAnyFeed = now;
            _sampleRate = sampleRate;
            for (int i = 0; i < samples.Length; i += channels)
            {
                _ring[_ringPos] = samples[i];
                _ringPos = (_ringPos + 1) & (N - 1);
            }
        }
    }

    public AudioLevels Snapshot()
    {
        lock (_lock) return _levels.Clone();
    }

    private readonly float[] _samples = new float[N];
    private readonly float[] _re = new float[N];
    private readonly float[] _im = new float[N];
    private readonly float[] _power = new float[N / 2];

    private void Process()
    {
        var now = Clock.Now;
        double sr;
        bool fresh;
        lock (_lock)
        {
            int pos = _ringPos;
            for (int i = 0; i < N; i++) _samples[i] = _ring[(pos + i) & (N - 1)];
            sr = _sampleRate;
            fresh = now - _lastAnyFeed < 0.5;
        }
        float sensitivity = (float)AppSettings.Shared.Sensitivity;
        double sum = 0;
        for (int i = 0; i < N; i++) sum += _samples[i] * _samples[i];
        float rms = (float)Math.Sqrt(sum / N);

        if (rms > 1e-5) _silentSince = now;
        bool live = fresh && now - _silentSince < 1.5;

        AudioLevels outp;
        lock (_lock) outp = _levels.Clone();
        if (live) Analyze(sr, rms, sensitivity, now, outp);
        else Synthesize(now, outp);
        outp.IsLive = live;
        outp.BeatAge = (float)Math.Min(10, now - _lastBeat);
        lock (_lock) _levels = outp;
    }

    private void Analyze(double sr, float rms, float sensitivity, double now, AudioLevels outp)
    {
        int half = N / 2;
        for (int i = 0; i < N; i++) { _re[i] = _samples[i] * _window[i]; _im[i] = 0; }
        Fft.Forward(_re, _im);
        // Match vDSP's packed real FFT scaling (2× the complex FFT); only relative levels matter after auto-gain.
        for (int i = 0; i < half; i++) _power[i] = 4 * (_re[i] * _re[i] + _im[i] * _im[i]);

        float binHz = (float)sr / N;
        const int bandCount = AudioLevels.BandCount;
        const float fMin = 30, fMax = 16000;
        var rawDb = new float[bandCount];
        float frameMax = -120;
        for (int b = 0; b < bandCount; b++)
        {
            float lo = fMin * MathF.Pow(fMax / fMin, b / (float)bandCount);
            float hi = fMin * MathF.Pow(fMax / fMin, (b + 1) / (float)bandCount);
            int i0 = (int)(lo / binHz), i1 = (int)(hi / binHz);
            i0 = Math.Max(1, Math.Min(half - 1, i0)); i1 = Math.Max(i0 + 1, Math.Min(half, i1));
            float m = 0;
            for (int i = i0; i < i1; i++) m = MathF.Max(m, _power[i]);
            float db = 10 * MathF.Log10(m + 1e-12f);
            rawDb[b] = db;
            frameMax = MathF.Max(frameMax, db);
        }
        _peakDb = MathF.Max(frameMax, _peakDb - 0.15f);
        float range = 50 / MathF.Max(0.3f, sensitivity);
        for (int b = 0; b < bandCount; b++)
        {
            float v = (rawDb[b] - (_peakDb - range)) / range;
            v = Math.Clamp(v, 0, 1);
            v = v * v * (0.75f + 0.5f * b / bandCount);
            float prev = outp.Bands[b];
            outp.Bands[b] = v > prev ? prev + (v - prev) * 0.6f : prev + (v - prev) * 0.18f;
        }
        float Mean(int a, int e) { float s = 0; for (int i = a; i < e; i++) s += outp.Bands[i]; return s / (e - a); }
        outp.Bass = Mean(0, 10);
        outp.Mid = Mean(10, 40);
        outp.Treble = Mean(40, bandCount);
        float lvl = MathF.Min(1, rms * 4 * sensitivity);
        outp.Level += (lvl - outp.Level) * (lvl > outp.Level ? 0.5f : 0.1f);

        float bassEnergy = 0;
        int b0 = Math.Max(1, (int)(40 / binHz)), b1 = Math.Max(b0 + 1, (int)(150 / binHz));
        for (int i = b0; i < Math.Min(b1, half); i++) bassEnergy += _power[i];
        float avg = _bassHistory.Average();
        _bassHistory[_bassHistoryPos] = bassEnergy;
        _bassHistoryPos = (_bassHistoryPos + 1) % _bassHistory.Length;
        outp.Beat *= 0.88f;
        if (bassEnergy > avg * 1.45f && bassEnergy > 1e-3f && now - _lastBeat > 0.28)
        {
            outp.Beat = 1;
            outp.BeatCount++;
            _lastBeat = now;
        }
    }

    /// <summary>Gentle "breathing" when there's no audio.</summary>
    private void Synthesize(double now, AudioLevels outp)
    {
        bool playing = IsPlayingHint;
        _synthPhase += playing ? 1.0 / 60.0 : 1.0 / 240.0;
        double t = _synthPhase;
        float pulse = (float)Math.Pow(Math.Max(0, Math.Sin(t * Math.PI * 2.0)), 6);
        float target = playing ? 0.25f + 0.35f * pulse : 0.08f;
        outp.Bass += (target - outp.Bass) * 0.15f;
        outp.Mid += ((playing ? 0.25f : 0.05f) - outp.Mid) * 0.05f;
        outp.Treble += ((playing ? 0.18f : 0.03f) - outp.Treble) * 0.05f;
        outp.Level += ((playing ? 0.3f : 0.05f) - outp.Level) * 0.05f;
        outp.Beat *= 0.9f;
        if (playing && pulse > 0.95f && now - _lastBeat > 0.4) { outp.Beat = 0.7f; outp.BeatCount++; _lastBeat = now; }
        for (int b = 0; b < AudioLevels.BandCount; b++)
        {
            float x = b / (float)AudioLevels.BandCount;
            float wave = 0.5f + 0.5f * (float)(Math.Sin(x * 9 + t * 2.3) * Math.Sin(x * 3.1 - t * 1.7));
            float v = playing ? 0.15f + 0.35f * wave * (1 - x * 0.6f) + pulse * 0.25f * (1 - x) : 0.04f * wave;
            outp.Bands[b] += (v - outp.Bands[b]) * 0.12f;
        }
    }
}

/// <summary>In-place iterative radix-2 complex FFT.</summary>
public static class Fft
{
    public static void Forward(float[] re, float[] im)
    {
        int n = re.Length;
        for (int i = 1, j = 0; i < n; i++)
        {
            int bit = n >> 1;
            for (; (j & bit) != 0; bit >>= 1) j ^= bit;
            j ^= bit;
            if (i < j) { (re[i], re[j]) = (re[j], re[i]); (im[i], im[j]) = (im[j], im[i]); }
        }
        for (int len = 2; len <= n; len <<= 1)
        {
            double ang = -2 * Math.PI / len;
            float wr = (float)Math.Cos(ang), wi = (float)Math.Sin(ang);
            for (int i = 0; i < n; i += len)
            {
                float cr = 1, ci = 0;
                for (int k = 0; k < len / 2; k++)
                {
                    int a = i + k, b = i + k + len / 2;
                    float xr = re[b] * cr - im[b] * ci;
                    float xi = re[b] * ci + im[b] * cr;
                    re[b] = re[a] - xr; im[b] = im[a] - xi;
                    re[a] += xr; im[a] += xi;
                    float ncr = cr * wr - ci * wi;
                    ci = cr * wi + ci * wr;
                    cr = ncr;
                }
            }
        }
    }
}
