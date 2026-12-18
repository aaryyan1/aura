namespace Aura.Audio;

/// <summary>A spring stepped with real frame time so motion is identical at 60 or 144 Hz.</summary>
public struct Spring
{
    public double Value, Velocity, Stiffness, Damping;

    public Spring(double value = 0, double stiffness = 120, double damping = 20)
    {
        Value = value; Velocity = 0; Stiffness = stiffness; Damping = damping;
    }

    public void Step(double target, double dt)
    {
        int steps = Math.Max(1, (int)Math.Ceiling(dt / (1.0 / 240.0)));
        double h = dt / steps;
        for (int i = 0; i < steps; i++)
        {
            double force = -Stiffness * (Value - target) - Damping * Velocity;
            Velocity += force * h;
            Value += Velocity * h;
        }
    }

    public void Kick(double impulse) => Velocity += impulse;
}

public static class Smooth
{
    /// <summary>Frame-rate independent exponential smoothing with separate rise and fall times.</summary>
    public static float Approach(float current, float target, double dt, double rise, double fall)
    {
        double tau = target > current ? rise : fall;
        float k = (float)(1 - Math.Exp(-dt / Math.Max(tau, 1e-4)));
        return current + (target - current) * k;
    }
}

/// <summary>
/// The one place every animation reads audio from (port of Motion.swift): envelopes with musical attack and
/// release, a beat "kick" spring, and a slow "glide". UI thread only.
/// </summary>
public sealed class Motion
{
    public static Motion Shared { get; } = new();

    public sealed class State
    {
        public float Bass, Mid, Treble, Level, Pulse, Kick, Glide;
        public float BeatAge = 10;
        public int BeatCount;
        public float[] Bands = new float[AudioLevels.BandCount];
        public bool IsLive;
    }

    private readonly State _s = new();
    private double _last;
    private int _lastBeatCount;
    private Spring _kick = new(0, 170, 11);
    private float _pulseTarget;

    public State Sample()
    {
        double now = Clock.Now;
        double dtRaw = now - _last;
        if (dtRaw < 0.001) return _s;
        _last = now;
        double dt = Math.Min(dtRaw, 1.0 / 20.0);

        var raw = AudioAnalyzer.Shared.Snapshot();
        var s = _s;
        s.Bass = Smooth.Approach(s.Bass, raw.Bass, dt, 0.07, 0.32);
        s.Mid = Smooth.Approach(s.Mid, raw.Mid, dt, 0.08, 0.35);
        s.Treble = Smooth.Approach(s.Treble, raw.Treble, dt, 0.05, 0.25);
        s.Level = Smooth.Approach(s.Level, raw.Level, dt, 0.08, 0.4);
        s.Glide = Smooth.Approach(s.Glide, (raw.Bass + raw.Level) * 0.5f, dt, 0.9, 1.6);
        for (int i = 0; i < AudioLevels.BandCount; i++)
            s.Bands[i] = Smooth.Approach(s.Bands[i], raw.Bands[i], dt, 0.045, 0.22);

        if (raw.BeatCount != _lastBeatCount)
        {
            double strength = 0.55 + 0.45 * Math.Min(1, raw.Bass * 1.6);
            _lastBeatCount = raw.BeatCount;
            _kick.Kick(4.2 * strength);
            _pulseTarget = (float)strength;
            s.BeatCount++;
        }
        _pulseTarget = Smooth.Approach(_pulseTarget, 0, dt, 0.01, 0.18);
        s.Pulse = Smooth.Approach(s.Pulse, _pulseTarget, dt, 0.035, 0.38);
        _kick.Step(0, dt);
        s.Kick = (float)_kick.Value;
        s.BeatAge = raw.BeatAge;
        s.IsLive = raw.IsLive;
        return s;
    }
}
