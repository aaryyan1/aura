import Foundation
import QuartzCore

/// A critically-damped-or-softer spring, stepped with real frame time so motion is identical at 60 or 120 Hz.
struct Spring {
    var value: Double
    var velocity: Double = 0
    var stiffness: Double
    var damping: Double

    init(_ value: Double = 0, stiffness: Double = 120, damping: Double = 20) {
        self.value = value
        self.stiffness = stiffness
        self.damping = damping
    }

    mutating func step(to target: Double, dt: Double) {
        // Sub-step for stability with stiff springs.
        let steps = max(1, Int(ceil(dt / (1.0 / 240.0))))
        let h = dt / Double(steps)
        for _ in 0..<steps {
            let force = -stiffness * (value - target) - damping * velocity
            velocity += force * h
            value += velocity * h
        }
    }

    mutating func kick(_ impulse: Double) { velocity += impulse }
}

/// Frame-rate independent exponential smoothing with separate rise and fall times.
@inline(__always)
func approach(_ current: Float, _ target: Float, dt: Double, rise: Double, fall: Double) -> Float {
    let tau = target > current ? rise : fall
    let k = Float(1 - exp(-dt / max(tau, 1e-4)))
    return current + (target - current) * k
}

/// The one place every animation reads audio from. Raw analyzer values arrive in 60 Hz steps with
/// instant beat spikes; this turns them into silky, display-rate motion:
/// - envelopes with musical attack/release times
/// - `kick`: an underdamped spring that each beat flicks, for bumps that settle elegantly
/// - `glide`: a slow, always-smooth energy value for camera moves and drift speed
final class Motion {
    static let shared = Motion()

    struct State {
        var bass: Float = 0
        var mid: Float = 0
        var treble: Float = 0
        var level: Float = 0
        /// 0…1 envelope: quick swell on a beat, long graceful tail.
        var pulse: Float = 0
        /// Spring displacement after a beat (can overshoot slightly, then settles).
        var kick: Float = 0
        /// Very slow energy (≈1 s), for speeds and camera.
        var glide: Float = 0
        var beatAge: Float = 10
        var beatCount = 0
        var bands = [Float](repeating: 0, count: AudioLevels.bandCount)
        var isLive = false
    }

    private var state = State()
    private var last: CFTimeInterval = 0
    private var lastBeatCount = 0
    private var kickSpring = Spring(0, stiffness: 170, damping: 11)
    private var pulseTarget: Float = 0

    /// Advances (at most once per distinct timestamp) and returns the smoothed state. Main thread only.
    func sample() -> State {
        let now = CACurrentMediaTime()
        let dtRaw = now - last
        if dtRaw < 0.001 { return state }
        last = now
        let dt = min(dtRaw, 1.0 / 20.0)

        let raw = AudioAnalyzer.shared.snapshot()
        var s = state
        s.bass = approach(s.bass, raw.bass, dt: dt, rise: 0.07, fall: 0.32)
        s.mid = approach(s.mid, raw.mid, dt: dt, rise: 0.08, fall: 0.35)
        s.treble = approach(s.treble, raw.treble, dt: dt, rise: 0.05, fall: 0.25)
        s.level = approach(s.level, raw.level, dt: dt, rise: 0.08, fall: 0.4)
        s.glide = approach(s.glide, (raw.bass + raw.level) * 0.5, dt: dt, rise: 0.9, fall: 1.6)
        for i in 0..<AudioLevels.bandCount {
            s.bands[i] = approach(s.bands[i], raw.bands[i], dt: dt, rise: 0.045, fall: 0.22)
        }

        if raw.beatCount != lastBeatCount {
            let strength = Double(0.55 + 0.45 * min(1, raw.bass * 1.6))
            lastBeatCount = raw.beatCount
            kickSpring.kick(4.2 * strength)
            pulseTarget = Float(strength)
            s.beatCount += 1
        }
        pulseTarget = approach(pulseTarget, 0, dt: dt, rise: 0.01, fall: 0.18)
        s.pulse = approach(s.pulse, pulseTarget, dt: dt, rise: 0.035, fall: 0.38)
        kickSpring.step(to: 0, dt: dt)
        s.kick = Float(kickSpring.value)
        s.beatAge = raw.beatAge
        s.isLive = raw.isLive
        state = s
        return s
    }
}
