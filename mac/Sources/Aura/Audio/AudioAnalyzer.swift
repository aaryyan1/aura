import Foundation
import Accelerate
import QuartzCore

struct AudioLevels {
    static let bandCount = 64
    var bands = [Float](repeating: 0, count: AudioLevels.bandCount)
    var bass: Float = 0
    var mid: Float = 0
    var treble: Float = 0
    var level: Float = 0
    /// 1 on a detected beat, decaying to 0.
    var beat: Float = 0
    /// Seconds since the last detected beat (drives bloom waves and particle bursts).
    var beatAge: Float = 10
    /// Increments on every beat, so views can detect new beats.
    var beatCount = 0
    var isLive = false
}

/// Turns raw audio samples into smoothed spectrum bands and beat pulses at 60 Hz.
/// Samples come from the local player (preferred) or the system audio tap.
final class AudioAnalyzer {
    static let shared = AudioAnalyzer()

    enum Feed { case local, system }

    private let n = 2048
    private let log2n: vDSP_Length = 11
    private var ring: [Float]
    private var ringPos = 0
    private var sampleRate: Double = 48000
    private var lastLocalFeed: CFTimeInterval = 0
    private var lastAnyFeed: CFTimeInterval = 0
    private let lock = NSLock()

    private let fft: vDSP.FFT<DSPSplitComplex>
    private let window: [Float]
    private var levels = AudioLevels()
    private var peakDb: Float = -40
    private var bassHistory = [Float](repeating: 0, count: 43)
    private var bassHistoryPos = 0
    private var lastBeat: CFTimeInterval = 0
    private var silentSince: CFTimeInterval = 0
    private var timer: DispatchSourceTimer?
    private let queue = DispatchQueue(label: "aura.analyzer", qos: .userInteractive)
    private var synthPhase: Double = 0

    /// Set by NowPlayingCenter so the analyzer can fake gentle motion when no audio is available.
    var isPlayingHint = false

    private init() {
        ring = [Float](repeating: 0, count: n)
        fft = vDSP.FFT(log2n: log2n, radix: .radix2, ofType: DSPSplitComplex.self)!
        window = vDSP.window(ofType: Float.self, usingSequence: .hanningDenormalized, count: n, isHalfWindow: false)
    }

    func start() {
        guard timer == nil else { return }
        let t = DispatchSource.makeTimerSource(queue: queue)
        t.schedule(deadline: .now(), repeating: 1.0 / 60.0)
        t.setEventHandler { [weak self] in self?.process() }
        t.resume()
        timer = t
    }

    /// Called from audio threads. `stride` is the channel count for interleaved buffers (we read the first channel).
    func feed(_ samples: UnsafePointer<Float>, frames: Int, stride: Int, sampleRate: Double, source: Feed) {
        let now = CACurrentMediaTime()
        lock.lock()
        defer { lock.unlock() }
        if source == .system && now - lastLocalFeed < 0.3 { return }
        if source == .local { lastLocalFeed = now }
        lastAnyFeed = now
        self.sampleRate = sampleRate
        var i = 0
        while i < frames {
            ring[ringPos] = samples[i * stride]
            ringPos = (ringPos + 1) & (n - 1)
            i += 1
        }
    }

    func snapshot() -> AudioLevels {
        lock.lock()
        defer { lock.unlock() }
        return levels
    }

    private func process() {
        let now = CACurrentMediaTime()
        lock.lock()
        var samples = [Float](repeating: 0, count: n)
        let pos = ringPos
        for i in 0..<n { samples[i] = ring[(pos + i) & (n - 1)] }
        let sr = sampleRate
        let fresh = now - lastAnyFeed < 0.5
        lock.unlock()

        let sensitivity = Float(AppSettings.shared.sensitivity)
        var rms: Float = 0
        vDSP_rmsqv(samples, 1, &rms, vDSP_Length(n))

        if rms > 1e-5 { silentSince = now }
        let live = fresh && now - silentSince < 1.5

        var out = levels
        if live {
            analyze(samples: samples, sampleRate: sr, rms: rms, sensitivity: sensitivity, now: now, into: &out)
        } else {
            synthesize(now: now, into: &out)
        }
        out.isLive = live
        out.beatAge = Float(min(10, now - lastBeat))

        lock.lock()
        levels = out
        lock.unlock()
    }

    private func analyze(samples: [Float], sampleRate sr: Double, rms: Float, sensitivity: Float, now: CFTimeInterval, into out: inout AudioLevels) {
        let half = n / 2
        let windowed = vDSP.multiply(samples, window)
        var real = [Float](repeating: 0, count: half)
        var imag = [Float](repeating: 0, count: half)
        var power = [Float](repeating: 0, count: half)
        real.withUnsafeMutableBufferPointer { rp in
            imag.withUnsafeMutableBufferPointer { ip in
                var split = DSPSplitComplex(realp: rp.baseAddress!, imagp: ip.baseAddress!)
                windowed.withUnsafeBufferPointer { wp in
                    wp.baseAddress!.withMemoryRebound(to: DSPComplex.self, capacity: half) { cp in
                        vDSP_ctoz(cp, 2, &split, 1, vDSP_Length(half))
                    }
                }
                fft.forward(input: split, output: &split)
                vDSP_zvmags(&split, 1, &power, 1, vDSP_Length(half))
            }
        }

        let binHz = Float(sr) / Float(n)
        let bandCount = AudioLevels.bandCount
        let fMin: Float = 30, fMax: Float = 16000
        var rawDb = [Float](repeating: -120, count: bandCount)
        var frameMax: Float = -120
        for b in 0..<bandCount {
            let lo = fMin * powf(fMax / fMin, Float(b) / Float(bandCount))
            let hi = fMin * powf(fMax / fMin, Float(b + 1) / Float(bandCount))
            var i0 = Int(lo / binHz), i1 = Int(hi / binHz)
            i0 = max(1, min(half - 1, i0)); i1 = max(i0 + 1, min(half, i1))
            var sum: Float = 0
            for i in i0..<i1 { sum = max(sum, power[i]) }
            let db = 10 * log10f(sum + 1e-12)
            rawDb[b] = db
            frameMax = max(frameMax, db)
        }
        // Automatic gain: show ~50 dB of range below a slowly decaying peak.
        peakDb = max(frameMax, peakDb - 0.15)
        let range: Float = 50 / max(0.3, sensitivity)
        for b in 0..<bandCount {
            var v = (rawDb[b] - (peakDb - range)) / range
            v = max(0, min(1, v))
            v = v * v * (0.75 + 0.5 * Float(b) / Float(bandCount)) // tilt to lift highs a bit
            let prev = out.bands[b]
            out.bands[b] = v > prev ? prev + (v - prev) * 0.6 : prev + (v - prev) * 0.18
        }

        func mean(_ r: Range<Int>) -> Float { r.reduce(0) { $0 + out.bands[$1] } / Float(r.count) }
        out.bass = mean(0..<10)
        out.mid = mean(10..<40)
        out.treble = mean(40..<bandCount)
        let lvl = min(1, rms * 4 * sensitivity)
        out.level += (lvl - out.level) * (lvl > out.level ? 0.5 : 0.1)

        // Beat detection on low-frequency energy vs. its recent average.
        var bassEnergy: Float = 0
        let b0 = max(1, Int(40 / binHz)), b1 = max(b0 + 1, Int(150 / binHz))
        for i in b0..<min(b1, half) { bassEnergy += power[i] }
        let avg = bassHistory.reduce(0, +) / Float(bassHistory.count)
        bassHistory[bassHistoryPos] = bassEnergy
        bassHistoryPos = (bassHistoryPos + 1) % bassHistory.count
        out.beat *= 0.88
        if bassEnergy > avg * 1.45, bassEnergy > 1e-3, now - lastBeat > 0.28 {
            out.beat = 1
            out.beatCount += 1
            lastBeat = now
        }
    }

    /// Gentle "breathing" when there's no audio (paused, or system audio capture not allowed).
    private func synthesize(now: CFTimeInterval, into out: inout AudioLevels) {
        let playing = isPlayingHint
        synthPhase += playing ? 1.0 / 60.0 : 1.0 / 240.0
        let t = synthPhase
        let pulse = Float(pow(max(0, sin(t * .pi * 2.0)), 6))   // 120 bpm-ish when playing
        let target: Float = playing ? 0.25 + 0.35 * pulse : 0.08
        out.bass += (target - out.bass) * 0.15
        out.mid += ((playing ? 0.25 : 0.05) - out.mid) * 0.05
        out.treble += ((playing ? 0.18 : 0.03) - out.treble) * 0.05
        out.level += ((playing ? 0.3 : 0.05) - out.level) * 0.05
        out.beat *= 0.9
        if playing && pulse > 0.95 && now - lastBeat > 0.4 { out.beat = 0.7; out.beatCount += 1; lastBeat = now }
        for b in 0..<AudioLevels.bandCount {
            let x = Float(b) / Float(AudioLevels.bandCount)
            let wave = 0.5 + 0.5 * Float(sin(Double(x) * 9 + t * 2.3) * sin(Double(x) * 3.1 - t * 1.7))
            let v = (playing ? 0.15 + 0.35 * wave * (1 - x * 0.6) + pulse * 0.25 * (1 - x) : 0.04 * wave)
            out.bands[b] += (v - out.bands[b]) * 0.12
        }
    }
}
