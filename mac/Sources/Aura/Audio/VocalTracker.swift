import Foundation
import Accelerate
import QuartzCore

/// Where the song is right now, readable from any thread (audio threads included).
/// NowPlayingCenter pushes to it whenever its own interpolated clock changes.
final class SongClock {
    static let shared = SongClock()
    private let lock = NSLock()
    private var key = 0
    private var base: Double = 0
    private var baseMedia: CFTimeInterval = 0
    private var playing = false

    func set(key: Int, position: Double, at media: CFTimeInterval, playing: Bool) {
        lock.lock(); defer { lock.unlock() }
        self.key = key; base = position; baseMedia = media; self.playing = playing
    }

    /// Song key and position at media time `t`, or nil while nothing is playing.
    func read(at t: CFTimeInterval) -> (key: Int, position: Double)? {
        lock.lock(); defer { lock.unlock() }
        guard playing, key != 0 else { return nil }
        return (key, base + (t - baseMedia))
    }
}

/// Listens to the music for the singer: how much voice-like sound is in the centre of the stereo mix
/// (vocals are almost always mixed dead centre; most instruments are spread wide), and the moments a new
/// sung syllable begins (onsets). Lyrics use this to start words when they're actually sung, and to work
/// out how far a lyrics file is off from the recording that's playing (auto-sync).
final class VocalTracker {
    static let shared = VocalTracker()

    /// `voiced`: 0…1 how clearly the voice is on in this frame, judged against this song's own levels; -1 until known.
    struct Frame { let t: Double; let key: Int; let vocal: Float; let onset: Float; let level: Float; var voiced: Float = -1 }

    /// The singer right now (cheap; for following words live).
    struct VoiceState {
        /// 0…1, averaged over the last ~50 ms.
        let voiced: Float
        /// The voice was off shortly before (a fresh entry rather than a held line).
        let quietBefore: Bool
        /// Song time of the latest sung-syllable start (dip-and-rise in the voice), if any in the last 2 s.
        let lastOnset: Double?
        /// Song time of the newest frame used.
        let heardUpTo: Double
    }
    struct Peak { let t: Double; let key: Int; let strength: Float; let raw: Float }

    /// What the lyrics expect, in lyric time: when lines start, when each line's singing ends, and word starts.
    struct Model {
        let key: Int
        let lineStarts: [Double]
        let spans: [(Double, Double)]
        let wordStarts: [Double]
        /// Search range for the offset (lyric time − song time), in seconds.
        let range: ClosedRange<Double>
    }

    private let n = 1024
    private let fft: vDSP.FFT<DSPSplitComplex>
    private let window: [Float]
    private var mid: [Float]
    private var side: [Float]
    private var pos = 0
    private var sinceHop = 0
    private var sampleRate: Double = 48000
    private var lastLocalFeed: CFTimeInterval = 0
    private let feedLock = NSLock()

    private let lock = NSLock()           // frames, peaks, model
    private var frames: [Frame] = []
    private var peaks: [Peak] = []
    private var model: Model?
    private var prevBands = [Float](repeating: -10, count: 24)
    private var peakPrev1: [Bool] = []
    private var harmMean: Float = 0
    private var harmFloor: Float = 1e-9
    private var peakPrev2: [Bool] = []
    private var onsetMean: Float = 0.05
    private var onsetDev: Float = 0.05
    private var hist: (Float, Float, Double) = (0, 0, 0)   // onset two frames ago, one frame ago, its time
    private var lastEstimate: CFTimeInterval = 0
    // This song's voice levels (dB), refreshed about once a second from the last ~25 s.
    private var levelLow: Float = 0, levelHigh: Float = 0, levelsReady = false, levelsKey = 0, sinceLevels = 1000
    private var voicedEMA: Float = 0
    // Syllable starts heard as a dip-and-rise in the voice's energy (a consonant between two sung vowels, or the
    // voice coming in). Drums can't fake these and a held note has none.
    private var sylPeak: Float = -100, sylTrough: Float = -100, sylTroughT: Double = 0, sylPrev: [Float] = [-100, -100]
    private var sylPeakLevel: Float = -100, sylTroughLevel: Float = -100, levelEMA: Float = -100
    private var syllableTimes: [(t: Double, key: Int)] = []
    private let estimateQueue = DispatchQueue(label: "aura.vocal.estimate", qos: .utility)
    private var estimating = false

    /// Receives auto-sync results (key, offset, confidence) on the main thread.
    var onEstimate: ((Int, Double, Double) -> Void)?
    static let debug = ProcessInfo.processInfo.environment["AURA_SYNC_DEBUG"] != nil
    static var minContrast = Double(ProcessInfo.processInfo.environment["AURA_SYNC_CONTRAST"] ?? "") ?? 0.6

    private init() {
        mid = [Float](repeating: 0, count: n)
        side = [Float](repeating: 0, count: n)
        fft = vDSP.FFT(log2n: 10, radix: .radix2, ofType: DSPSplitComplex.self)!
        window = vDSP.window(ofType: Float.self, usingSequence: .hanningDenormalized, count: n, isHalfWindow: false)
    }

    enum Feed { case local, system }

    /// Audio in. `left`/`right` may be the same interleaved pointer (then `stride` is the channel count and
    /// `right` is `left + 1`). `songTime` is only passed by tests; normally the song clock is read.
    func feed(left: UnsafePointer<Float>, right: UnsafePointer<Float>?, frames count: Int, stride: Int,
              sampleRate sr: Double, source: Feed, songTime: Double? = nil, key: Int? = nil) {
        let now = CACurrentMediaTime()
        feedLock.lock(); defer { feedLock.unlock() }
        if source == .system && now - lastLocalFeed < 0.3 { return }
        if source == .local { lastLocalFeed = now }
        sampleRate = sr
        let hop = max(64, Int(sr / 100))
        for j in 0..<count {
            let l = left[j * stride]
            let r = right?[j * stride] ?? l
            mid[pos] = (l + r) * 0.5
            side[pos] = (l - r) * 0.5
            pos = (pos + 1) & (n - 1)
            sinceHop += 1
            if sinceHop >= hop {
                sinceHop = 0
                let lag = Double(count - 1 - j) / sr
                if let songTime {
                    analyze(t: songTime - lag, key: key ?? 1)
                } else if let c = SongClock.shared.read(at: now - lag) {
                    analyze(t: c.position, key: c.key)
                }
            }
        }
    }

    // MARK: Features (feed thread)

    private func analyze(t: Double, key: Int) {
        let half = n / 2
        var m = [Float](repeating: 0, count: n), s = [Float](repeating: 0, count: n)
        for i in 0..<n { m[i] = mid[(pos + i) & (n - 1)] * window[i]; s[i] = side[(pos + i) & (n - 1)] * window[i] }
        let pm = power(m), ps = power(s)
        let binHz = sampleRate / Double(n)
        let lo = max(1, Int(200 / binHz)), hi = min(half - 1, Int(4000 / binHz))
        // Centre-only energy: what's in the mid channel and not explained by the side channel.
        var centre = [Float](repeating: 0, count: hi - lo + 1)
        var sum: Float = 0, total: Float = 0
        for k in lo...hi {
            let c = max(0, pm[k] - 2 * ps[k])
            centre[k - lo] = c
            sum += c
            total += pm[k]
        }
        // Harmonic energy: spectral peaks standing well above their neighbourhood. A voice is a stack of
        // harmonics; drums, hats and breath are smooth noise and contribute almost nothing here.
        let mc = centre.count
        var prefix = [Float](repeating: 0, count: mc + 1)
        for k in 0..<mc { prefix[k + 1] = prefix[k] + centre[k] }
        var harm = [Float](repeating: 0, count: mc)
        var peakNow = [Bool](repeating: false, count: mc)
        var harmSum: Float = 0
        for k in 1..<(mc - 1) {
            let a0 = max(0, k - 6), a1 = min(mc, k + 7)
            let avg = (prefix[a1] - prefix[a0]) / Float(a1 - a0)
            let c = centre[k]
            if c > centre[k - 1], c >= centre[k + 1], c > 2.5 * avg {
                peakNow[k] = true
                // Only a peak that has lasted (also there 10 and 20 ms ago) is a harmonic; noise peaks flicker.
                func was(_ mask: [Bool]) -> Bool { mask.count == mc && (mask[k] || mask[k - 1] || mask[k + 1]) }
                if was(peakPrev1) && was(peakPrev2) {
                    harm[k] = c - avg
                    harmSum += c - avg
                }
            }
        }
        peakPrev2 = peakPrev1
        peakPrev1 = peakNow
        let tonal = min(1, harmSum / (sum + 1e-12) * 1.6)
        let vocal = 10 * log10f(harmSum + 1e-10)
        let level = 10 * log10f(total + 1e-10)   // everything (drums too), for telling a consonant from a drum hit
        // Onsets: rising harmonic energy in 24 log-spaced bands of the centre channel.
        var bands = [Float](repeating: 0, count: 24)
        for b in 0..<24 {
            let f0 = 200 * pow(20.0, Double(b) / 24), f1 = 200 * pow(20.0, Double(b + 1) / 24)
            let k0 = max(lo, Int(f0 / binHz)), k1 = min(hi, max(k0, Int(f1 / binHz)))
            var e: Float = 0
            for k in k0...k1 { e += harm[k - lo] }
            // Floor tied to this song's usual harmonic level, so a whisper rising from near-silence
            // (or noise flickering) doesn't look like a big jump on a log scale.
            bands[b] = log10f(e + harmFloor)
        }
        harmMean += (harmSum - harmMean) * 0.005
        harmFloor = max(1e-9, harmMean * 0.03 / 24)
        var flux: Float = 0
        for b in 0..<24 { flux += max(0, min(3, bands[b] - prevBands[b])) }
        prevBands = bands
        let silent = total < 1e-7
        let onset = silent ? 0 : flux / 24 * (0.5 + tonal)

        lock.lock()
        if key != levelsKey {
            levelsKey = key; levelsReady = false; sinceLevels = 1000; voicedEMA = 0
            sylPeak = -100; sylTrough = -100; sylPrev = [-100, -100]; levelEMA = -100
        }
        sinceLevels += 1
        if sinceLevels >= 100 {
            sinceLevels = 0
            var vals: [Float] = []
            vals.reserveCapacity(2500)
            var j = frames.count - 1
            while j >= 0 && vals.count < 2500 {
                if frames[j].key == key && frames[j].vocal > -50 { vals.append(frames[j].vocal) }
                j -= 1
            }
            if vals.count > 300 {
                vals.sort()
                levelLow = vals[vals.count * 3 / 10]; levelHigh = vals[vals.count * 85 / 100]
                levelsReady = levelHigh - levelLow > 4
            }
        }
        var voiced: Float = -1
        if levelsReady {
            let d = levelHigh - levelLow
            let on = levelLow + d * 0.68, off = levelLow + d * 0.42
            let v: Float = silent ? 0 : max(0, min(1, (vocal - off) / (on - off)))
            voicedEMA += (v - voicedEMA) * 0.5
            voiced = voicedEMA
        }
        frames.append(Frame(t: t, key: key, vocal: silent ? -100 : vocal, onset: onset, level: level, voiced: voiced))
        if levelsReady {
            let x = silent ? levelLow - 6 : vocal
            let sm = (x + sylPrev[0] + sylPrev[1]) / 3
            sylPrev = [x, sylPrev[0]]
            let d = levelHigh - levelLow
            levelEMA = levelEMA < -99 ? level : levelEMA + (level - levelEMA) * 0.5
            if sm < sylTrough { sylTrough = sm; sylTroughT = t; sylTroughLevel = levelEMA }
            // Rising out of a dip of at least ~a quarter of this song's voice range, into the voice range.
            if sm > sylTrough + max(2.5, d * 0.22) && sylPeak - sylTrough > max(2.5, d * 0.22) && sm > levelLow + d * 0.45 {
                // A consonant makes everything quieter; a drum hit hides the voice while making everything louder.
                if sylTroughLevel < sylPeakLevel + 0.5, syllableTimes.last.map({ sylTroughT - $0.t > 0.09 || $0.key != key }) ?? true {
                    syllableTimes.append((sylTroughT + 0.02, key))
                    if syllableTimes.count > 4000 { syllableTimes.removeFirst(1000) }
                }
                sylPeak = sm; sylTrough = sm; sylTroughT = t; sylPeakLevel = levelEMA; sylTroughLevel = levelEMA
            } else if sm > sylPeak {
                sylPeak = sm; sylTrough = sm; sylTroughT = t; sylPeakLevel = levelEMA; sylTroughLevel = levelEMA
            }
        }
        if frames.count > 9000 { frames.removeFirst(frames.count - 8000) }
        // Peak picking with one frame of delay: the previous frame is a peak if it beat both neighbours
        // and stood clearly above this song's usual onset level.
        let (o2, o1, t1) = hist
        if o1 > o2, o1 >= onset, o1 > onsetMean + 2.4 * onsetDev, o1 > 0.03 {
            if peaks.last.map({ t1 - $0.t > 0.07 || $0.key != key }) ?? true {
                peaks.append(Peak(t: t1, key: key, strength: (o1 - onsetMean) / max(onsetDev, 1e-4), raw: o1))
                if peaks.count > 3000 { peaks.removeFirst(1000) }
            }
        }
        hist = (o1, onset, t)
        onsetMean += (onset - onsetMean) * 0.01
        onsetDev += (abs(onset - onsetMean) - onsetDev) * 0.01
        let model = self.model
        lock.unlock()

        let now = CACurrentMediaTime()
        if let model, model.key == key, !estimating, now - lastEstimate > 1.5 {
            lastEstimate = now
            estimating = true
            let snapshot = framesFor(key: key, since: t - 75)
            estimateQueue.async { [weak self] in
                let r = VocalTracker.estimateOffset(frames: snapshot, model: model)
                self?.estimating = false
                if let r { DispatchQueue.main.async { self?.onEstimate?(key, r.offset, r.confidence) } }
            }
        }
    }

    private func power(_ x: [Float]) -> [Float] {
        let half = n / 2
        var real = [Float](repeating: 0, count: half), imag = [Float](repeating: 0, count: half), out = [Float](repeating: 0, count: half)
        real.withUnsafeMutableBufferPointer { rp in
            imag.withUnsafeMutableBufferPointer { ip in
                var split = DSPSplitComplex(realp: rp.baseAddress!, imagp: ip.baseAddress!)
                x.withUnsafeBufferPointer { xp in
                    xp.baseAddress!.withMemoryRebound(to: DSPComplex.self, capacity: half) { vDSP_ctoz($0, 2, &split, 1, vDSP_Length(half)) }
                }
                fft.forward(input: split, output: &split)
                vDSP_zvmags(&split, 1, &out, 1, vDSP_Length(half))
            }
        }
        return out
    }

    // MARK: Queries (any thread)

    func setModel(_ m: Model?) {
        lock.lock(); model = m; lock.unlock()
        lastEstimate = 0
    }

    func framesFor(key: Int, since t0: Double) -> [Frame] {
        lock.lock(); defer { lock.unlock() }
        return frames.filter { $0.key == key && $0.t >= t0 }
    }

    /// Detected sung-syllable onsets for this song between song times a and b.
    func onsets(key: Int, from a: Double, to b: Double, limit: Int = 64) -> [Double] {
        lock.lock(); defer { lock.unlock() }
        var out: [Double] = []
        for p in peaks.reversed() {
            if p.key == key && p.t >= a && p.t <= b { out.append(p.t) }
            if out.count >= limit || p.t < a - 30 { break }
        }
        return out.reversed()
    }

    /// True while audio for this song is arriving (so waiting for the singer makes sense).
    func isListening(key: Int) -> Bool {
        lock.lock(); defer { lock.unlock() }
        guard let f = frames.last, f.key == key else { return false }
        return SongClock.shared.read(at: CACurrentMediaTime()).map { abs($0.position - f.t) < 0.6 } ?? false
    }

    /// Where the voice comes in and (if it already has) stops, between song times a and b.
    /// Voice = harmonic centre energy above this song's typical level, held for at least 80 ms.
    func voiceSpan(key: Int, from a: Double, to b: Double) -> (start: Double?, end: Double?) {
        lock.lock()
        let recent = frames.filter { $0.key == key && $0.t > a - 25 && $0.t < b + 25 && $0.vocal > -50 }
        lock.unlock()
        guard recent.count > 300 else { return (nil, nil) }
        let sorted = recent.map(\.vocal).sorted()
        let lowLevel = sorted[sorted.count * 3 / 10], highLevel = sorted[sorted.count * 85 / 100]
        guard highLevel - lowLevel > 4 else { return (nil, nil) }   // no clear voice/no-voice contrast
        let on = lowLevel + (highLevel - lowLevel) * 0.5, off = lowLevel + (highLevel - lowLevel) * 0.3
        let w = recent.filter { $0.t >= a && $0.t <= b }.sorted { $0.t < $1.t }
        guard w.count > 10 else { return (nil, nil) }
        var sm = w.map(\.vocal)
        for i in 1..<(sm.count - 1) { sm[i] = (w[i - 1].vocal + w[i].vocal + w[i + 1].vocal) / 3 }
        var start: Double? = nil, end: Double? = nil
        var run = 0, quiet = 0
        for i in 0..<w.count {
            if start == nil {
                run = sm[i] > on ? run + 1 : 0
                if run == 8 { start = w[i - 7].t }
            } else {
                quiet = sm[i] < off ? quiet + 1 : 0
                if quiet == 15 { end = w[i - 14].t; break }
            }
        }
        return (start, end)
    }

    /// The voice at song time `st`, from audio heard up to then. Nil when there's no recent audio for this song
    /// or its voice levels aren't known yet.
    func voiceState(key: Int, at st: Double) -> VoiceState? {
        lock.lock(); defer { lock.unlock() }
        var i = frames.count - 1, scanned = 0
        while i >= 0 && scanned < 4000 && (frames[i].key != key || frames[i].t > st) { i -= 1; scanned += 1 }
        guard i >= 0, frames[i].key == key, frames[i].t > st - 0.3, frames[i].voiced >= 0 else { return nil }
        let newest = frames[i].t
        var sum: Float = 0, n: Float = 0, before: Float = 1
        var j = i
        while j >= 0 && frames[j].t > newest - 0.45 {
            let f = frames[j]
            if f.key == key && f.voiced >= 0 {
                if f.t > newest - 0.05 { sum += f.voiced; n += 1 }
                else if f.t < newest - 0.12 { before = min(before, f.voiced) }
            }
            j -= 1
        }
        var last: Double? = nil
        for p in syllableTimes.reversed() {
            if p.t < newest - 2 { break }
            if p.key == key && p.t <= newest { last = p.t; break }
        }
        return VoiceState(voiced: n > 0 ? sum / n : 0, quietBefore: before < 0.25, lastOnset: last, heardUpTo: newest)
    }

    func syllableStarts(key: Int) -> [Double] { lock.lock(); defer { lock.unlock() }; return syllableTimes.filter { $0.key == key }.map(\.t) }

    func peakDetails(key: Int) -> [Peak] { lock.lock(); defer { lock.unlock() }; return peaks.filter { $0.key == key } }

    func reset() {
        lock.lock(); frames.removeAll(); peaks.removeAll(); syllableTimes.removeAll(); lock.unlock()
    }

    // MARK: Auto-sync

    /// Finds the offset (lyric time − song time) at which the lyrics' expected singing best matches the
    /// singing heard: voice present where lines are sung, absent in gaps, and syllable onsets where lines
    /// and words begin. Returns nil until there's enough evidence to be confident.
    static func estimateOffset(frames raw: [Frame], model: Model) -> (offset: Double, confidence: Double)? {
        let fr = raw.filter { $0.vocal > -50 }.sorted { $0.t < $1.t }
        guard fr.count > 800, let first = fr.first, let last = fr.last, last.t - first.t > 10 else { return nil }
        // Robust normalisation.
        func robust(_ x: [Float]) -> [Float] {
            let s = x.sorted()
            let med = s[s.count / 2]
            let mad = max(1e-3, x.map { abs($0 - med) }.sorted()[x.count / 2])
            return x.map { max(-3, min(3, ($0 - med) / (1.4826 * mad))) }
        }
        let v = robust(fr.map(\.vocal))
        let on = robust(fr.map(\.onset))
        let ts = fr.map(\.t)
        let spans = model.spans
        func sung(_ L: Double) -> Bool {
            var lo = 0, hi = spans.count - 1
            while lo <= hi {
                let mid = (lo + hi) / 2
                if spans[mid].1 < L { lo = mid + 1 } else if spans[mid].0 > L { hi = mid - 1 } else { return true }
            }
            return false
        }
        func nearestOnset(_ t: Double) -> Float? {
            var lo = 0, hi = ts.count - 1
            while lo < hi { let m = (lo + hi) / 2; if ts[m] < t - 0.06 { lo = m + 1 } else { hi = m } }
            var best: Float? = nil
            var i = lo
            while i < ts.count && ts[i] <= t + 0.06 { best = max(best ?? -9, on[i]); i += 1 }
            return best
        }
        func score(_ o: Double) -> (Double, Double, Int) {
            var sumM = 0.0, sumVM = 0.0, sumV = 0.0
            let step = max(1, fr.count / 3000)
            var cnt = 0.0
            var i = 0
            while i < fr.count {
                let m = sung(ts[i] + o) ? 1.0 : 0.0
                sumM += m; sumVM += Double(v[i]) * m; sumV += Double(v[i]); cnt += 1
                i += step
            }
            let corr = (sumVM - sumV * sumM / cnt) / cnt
            var os = 0.0, nLines = 0
            for L in model.lineStarts {
                let t = L - o
                guard t > first.t + 0.1, t < last.t - 0.1, let x = nearestOnset(t) else { continue }
                os += Double(x); nLines += 1
            }
            var ws = 0.0, nWords = 0
            for L in model.wordStarts {
                let t = L - o
                guard t > first.t + 0.1, t < last.t - 0.1, let x = nearestOnset(t) else { continue }
                ws += Double(x); nWords += 1
            }
            let onScore = (nLines > 0 ? os / Double(nLines) : 0) * 0.6 + (nWords > 0 ? ws / Double(nWords) : 0) * 0.4
            return (corr, onScore, nLines)
        }
        // Voice entrances: the voice coming in after at least a quarter second of quiet.
        let lv = fr.map(\.vocal)
        let sortedLv = lv.sorted()
        let low = sortedLv[sortedLv.count * 3 / 10], high = sortedLv[sortedLv.count * 85 / 100]
        let onLv = low + (high - low) * 0.5, offLv = low + (high - low) * 0.3
        var entrances: [Double] = []
        var quiet = 0, run = 0
        for k in 1..<(fr.count - 1) {
            let sm = (lv[k - 1] + lv[k] + lv[k + 1]) / 3
            if sm < offLv { quiet += 1; run = 0 } else if sm > onLv {
                run += 1
                if run == 6 && quiet >= 25 { entrances.append(ts[k - 5]); quiet = 0 }
            }
            if run > 6 { quiet = 0 }
        }
        // Lines the lyrics say begin after a pause: those are where entrances must line up.
        var gapped: [Double] = []
        for (k, sp) in spans.enumerated() where k == 0 || sp.0 - spans[k - 1].1 >= 0.45 { gapped.append(sp.0) }
        func edgeScore(_ o: Double) -> (Double, Int, [Double]) {
            var sc = 0.0, matched = 0, diffs: [Double] = []
            for g in gapped {
                let t = g - o
                guard t > first.t + 0.3, t < last.t - 0.3 else { continue }
                var bestD = 9.0
                for e in entrances where abs(e - t) < abs(bestD) { bestD = e - t }
                sc += exp(-(bestD * bestD) / (0.09 * 0.09))
                if abs(bestD) < 0.15 { matched += 1; diffs.append(g - (t + bestD)) }
            }
            return (sc, matched, diffs)
        }
        var offs: [Double] = []
        var o = model.range.lowerBound
        while o <= model.range.upperBound { offs.append(o); o += 0.02 }
        let raws = offs.map(score)
        let edges = offs.map(edgeScore)
        func z(_ x: [Double]) -> [Double] {
            let m = x.reduce(0, +) / Double(x.count)
            let sd = max(1e-6, (x.map { ($0 - m) * ($0 - m) }.reduce(0, +) / Double(x.count)).squareRoot())
            return x.map { ($0 - m) / sd }
        }
        // Entrances decide; the overall voice/lyrics overlap breaks ties and rules out far-off matches.
        let combined = zip(z(edges.map(\.0)), z(raws.map(\.0))).map { $0 * 1.0 + $1 * 0.35 }
        guard let bi = combined.indices.max(by: { combined[$0] < combined[$1] }) else { return nil }
        let diffs = edges[bi].2.sorted()
        let best = diffs.isEmpty ? offs[bi] : diffs[diffs.count / 2]
        let bestS = combined[bi]
        let matchedLines = edges[bi].1
        let lines = matchedLines
        // Is there really a voice that comes and goes with the lyrics? Compare the raw vocal level where the
        // lyrics say someone is singing with where they say no one is. An instrumental has no such contrast.
        var inSum = 0.0, inN = 0.0, outSum = 0.0, outN = 0.0
        for (k, f) in fr.enumerated() where k % 2 == 0 {
            if sung(f.t + best) { inSum += Double(v[k]); inN += 1 } else { outSum += Double(v[k]); outN += 1 }
        }
        let contrast = inN > 50 && outN > 50 ? inSum / inN - outSum / outN : 0
        let rival = offs.indices.filter { abs(offs[$0] - offs[bi]) > 0.45 }.map { combined[$0] }.max() ?? 0
        let confidence = bestS - rival
        if debug {
            FileHandle.standardError.write(String(format: "[sync] best %+.2fs score %.2f rival %.2f contrast %.2f lines %d frames %d\n",
                                                  best, bestS, rival, contrast, lines, fr.count).data(using: .utf8)!)
        }
        // Lock early when one answer clearly wins; otherwise wait for more evidence.
        let enough = lines >= 4 || (lines >= 3 && confidence > 1.5) || (lines >= 2 && confidence > 3)
        guard enough, bestS > 2.6, confidence > 0.9, contrast > minContrast else { return nil }
        return (best, confidence)
    }
}
