import Foundation
import QuartzCore
import Combine

enum LyricsTimingMode: Int, CaseIterable, Identifiable {
    case line, word
    var id: Int { rawValue }
    var name: String { self == .line ? "Whole line" : "Word by word" }
}

// MARK: - Word timing

/// When each word of each line is sung.
/// - Lyrics files with word tags (enhanced LRC) give exact times.
/// - Otherwise words are spread by syllables at this song's own singing pace (learned from how tightly its
///   lines follow each other), and then — while the song plays — each word waits for the singer: it starts
///   at the syllable onset heard in the vocals near its expected moment.
final class LyricTimeline {
    static let shared = LyricTimeline()

    private var cacheID = ""
    private var estimates: [[LyricWord]] = []
    private var ends: [Double] = []
    private(set) var secondsPerSyllable = 0.28
    private let lock = NSLock()

    static func identity(_ l: Lyrics) -> String {
        "\(l.lines.count)|\(l.lines.first?.text ?? "")|\(l.lines.last?.time ?? 0)|\(l.source)"
    }

    /// Rough syllable count; good enough to share a line's time between its words.
    static func syllables(_ word: String) -> Double {
        let w = word.lowercased()
        let letters = w.filter { $0.isLetter }
        if letters.isEmpty { return 0.4 }
        // Scripts without spaces between syllables (Chinese, Japanese, Korean): one per character.
        if letters.unicodeScalars.contains(where: { (0x3040...0x9FFF).contains($0.value) || (0xAC00...0xD7AF).contains($0.value) }) {
            return Double(letters.count)
        }
        let vowels = Set("aeiouyàáâãäåèéêëìíîïòóôõöùúûüýÿæœ")
        var groups = 0
        var inVowel = false
        for ch in letters {
            let v = vowels.contains(ch)
            if v && !inVowel { groups += 1 }
            inVowel = v
        }
        if letters.hasSuffix("e") && !letters.hasSuffix("le") && groups > 1 { groups -= 1 }
        return Double(max(1, groups))
    }

    /// A short pause after punctuation, in syllables.
    private static func pause(after word: String) -> Double {
        guard let c = word.last else { return 0 }
        if ",;:–—".contains(c) { return 0.35 }
        if ".!?…".contains(c) { return 0.55 }
        return 0
    }

    private func prepare(_ l: Lyrics) {
        let id = Self.identity(l)
        guard id != cacheID else { return }
        let lines = l.lines
        // This song's pace: lines sung back-to-back show the true rate; take the brisker end of the spread.
        var rates: [Double] = []
        for i in 0..<max(0, lines.count - 1) {
            let syl = lines[i].text.split(separator: " ").reduce(0.0) { $0 + Self.syllables(String($1)) }
            let gap = lines[i + 1].time - lines[i].time
            if syl >= 3, gap > 0.4, gap < 12 { rates.append(gap / syl) }
        }
        rates.sort()
        let pace = rates.isEmpty ? 0.28 : max(0.13, min(0.45, rates[rates.count / 4] * 0.95))
        var est: [[LyricWord]] = []
        var lineEnds: [Double] = []
        for i in 0..<lines.count {
            let line = lines[i]
            let next = i + 1 < lines.count ? lines[i + 1].time : line.time + 6
            let gap = max(0.3, next - line.time)
            if let exact = line.words, !exact.isEmpty {
                est.append(exact)
                lineEnds.append(line.end ?? exact.last!.end)
                continue
            }
            let parts = line.text.split(separator: " ").map(String.init)
            guard !parts.isEmpty else { est.append([]); lineEnds.append(line.time); continue }
            let weights = parts.map { Self.syllables($0) }
            let pauses = parts.map { Self.pause(after: $0) }
            let units = zip(weights, pauses).reduce(0.0) { $0 + $1.0 + $1.1 } - (pauses.last ?? 0)
            let sung = min(gap * 0.94, max(0.5, units * pace * 1.05))
            var t = line.time
            var words: [LyricWord] = []
            for (k, w) in parts.enumerated() {
                let d = sung * weights[k] / max(units, 0.1)
                words.append(LyricWord(text: w, start: t, end: t + d))
                t += d + (k + 1 < parts.count ? sung * pauses[k] / max(units, 0.1) : 0)
            }
            est.append(words)
            lineEnds.append(line.time + sung)
        }
        lock.lock()
        cacheID = id; estimates = est; ends = lineEnds; secondsPerSyllable = pace
        lock.unlock()
    }

    func estimatedWords(_ l: Lyrics, _ i: Int) -> [LyricWord] {
        prepare(l)
        lock.lock(); defer { lock.unlock() }
        return estimates.indices.contains(i) ? estimates[i] : []
    }

    /// When singing of line i is expected to stop.
    func lineEnd(_ l: Lyrics, _ i: Int) -> Double {
        prepare(l)
        lock.lock(); defer { lock.unlock() }
        return ends.indices.contains(i) ? ends[i] : (l.lines.indices.contains(i) ? l.lines[i].time + 3 : 0)
    }

    /// The expected-singing model auto-sync compares the audio against.
    func model(for l: Lyrics, key: Int, trackDuration: Double) -> VocalTracker.Model {
        prepare(l)
        lock.lock(); defer { lock.unlock() }
        let spans = l.lines.indices.map { (l.lines[$0].time, ends.indices.contains($0) ? ends[$0] : l.lines[$0].time + 2) }
            .filter { $0.1 > $0.0 }
        // A video version with a longer intro shifts everything; widen the search to cover the length difference.
        var reach = 5.0
        if let d = l.timedDuration, trackDuration > 0 { reach = max(reach, min(l.fromVideo ? 75 : 40, abs(trackDuration - d) + 3)) }
        return VocalTracker.Model(key: key, lineStarts: l.lines.filter { $0.text != "♪" }.map(\.time), spans: spans,
                                  wordStarts: estimates.flatMap { $0.dropFirst().map(\.start) }, range: -reach...reach)
    }

    // MARK: Following the singer

    /// One line being followed live. `u` is how far through the line the singer is, in syllables; it only
    /// moves forward, so a word that has lit never goes dark again.
    private struct Follow {
        var lastT: Double = .nan       // lyric time of the last step
        var started = false
        var startT: Double = 0
        var u: Double = 0
        var activeTime: Double = 0     // time spent singing fresh syllables in this line (for pace)
        var quietRun: Double = 0
        var singing = false
        var lastSnap: Double = -10
        var alpha: [Double] = []
        // What's shown: a highlight that chases the aligner smoothly (limited acceleration, never backwards).
        var p: Double = 0
        var v: Double = 0
        var shownT: Double = .nan
        var litAt: [Int: Double] = [:]
        var doneAt: [Int: Double] = [:]
        var debugState = ""
        var singTime: Double = 0
        var firstSing: Double = -1
        var lastSing: Double = -1
        var measured = false
        var lastOnsetSeen: Double = -1
    }

    /// Per-line syllable layout: where each word starts, how long it is, and the line's total.
    private struct Layout {
        let starts: [Double]; let lengths: [Double]; let total: Double; let duration: Double
        /// Alignment states in sung order: before the line, 3 sub-states per syllable, a breath after each word,
        /// and done. `pos` is where each state sits in the line (syllables), `entry` marks a syllable's first state.
        var kinds: [Kind] = []
        var pos: [Double] = []
        enum Kind {
            case pre, done
            case syl(word: Int, last: Bool, lineLast: Bool, sub: Int)
            /// A syllable held on (a long note or hum): same place, ends only when a new syllable is heard.
            case hold(word: Int, last: Bool, lineLast: Bool)
            /// A breath between words, in two stages so a breath has a real length (a wobble isn't a breath).
            case breath(word: Int, likely: Double, sub: Int)
            var isEntry: Bool { if case .syl(_, _, _, 0) = self { return true }; return false }
        }
    }

    private let followLock = NSLock()
    static var lookAhead = Double(ProcessInfo.processInfo.environment["AURA_LOOKAHEAD"] ?? "") ?? 0.3
    static var trail = Double(ProcessInfo.processInfo.environment["AURA_TRAIL"] ?? "") ?? 0.14
    /// How long a word takes to go from dim to fully lit once it starts.
    static var pop = Double(ProcessInfo.processInfo.environment["AURA_POP"] ?? "") ?? 0.14
    /// How far ahead of the highlight (seconds) a word starts lighting.
    static var lead = Double(ProcessInfo.processInfo.environment["AURA_LEAD"] ?? "") ?? 0.06
    static let followDebug = ProcessInfo.processInfo.environment["AURA_FOLLOW_DEBUG"] != nil
    private struct SongState { let id: String; let follows: [Int: Follow]; let layouts: [Int: Layout]; let sylRates: [Double] }
    private var saved: [Int: SongState] = [:]
    private var followKey = 0
    private var followID = ""
    private var follows: [Int: Follow] = [:]
    private var layouts: [Int: Layout] = [:]
    /// This singer's pace in syllables per second of active singing, learned from lines heard.
    private var sylRates: [Double] = []
    private var sylRate: Double? {
        guard sylRates.count >= 2 else { return nil }
        return sylRates.sorted()[sylRates.count / 2]
    }

    private func layout(_ l: Lyrics, _ i: Int) -> Layout {
        if let c = layouts[i] { return c }
        let parts = l.lines[i].text.split(separator: " ").map(String.init)
        var starts: [Double] = [], lengths: [Double] = [], u = 0.0
        for (k, w) in parts.enumerated() {
            let syl = Self.syllables(w)
            starts.append(u); lengths.append(syl)
            u += syl + (k + 1 < parts.count ? Self.pause(after: w) : 0)
        }
        var c = Layout(starts: starts, lengths: lengths, total: max(u, 0.5), duration: max(0.4, lineEnd(l, i) - l.lines[i].time))
        c.kinds.append(.pre); c.pos.append(0)
        for (k, w) in parts.enumerated() {
            let n = max(1, Int(lengths[k].rounded()))
            let each = lengths[k] / Double(n)
            for j in 0..<n {
                let last = j == n - 1, lineLast = k == parts.count - 1 && j == n - 1
                for m in 0..<3 {
                    c.kinds.append(.syl(word: k, last: last, lineLast: lineLast, sub: m))
                    c.pos.append(starts[k] + Double(j) * each + (Double(m) + 0.5) / 3 * each)
                }
                c.kinds.append(.hold(word: k, last: last, lineLast: lineLast))
                c.pos.append(starts[k] + Double(j + 1) * each - 0.01)
            }
            if k + 1 < parts.count {
                for m in 0..<2 {
                    c.kinds.append(.breath(word: k, likely: Self.pause(after: w) > 0 ? 0.6 : 0.22, sub: m))
                    c.pos.append(starts[k] + lengths[k])
                }
            }
        }
        c.kinds.append(.done); c.pos.append(c.total)
        layouts[i] = c
        return c
    }

    /// One 20 ms step of the aligner: a probability for every place the singer could be (each syllable split in
    /// three so syllables have a typical length, a breath after each word, done). Voice on favours syllables,
    /// voice off favours breaths, and a heard syllable start favours moving into the next syllable. Returns the
    /// most likely position (in syllables) — the point where half the probability is behind it.
    private func align(_ f: inout Follow, _ lay: Layout, dt: Double, voiced: Double?, event: Bool, base: Double) -> Double {
        let n = lay.kinds.count
        if f.alpha.count != n { f.alpha = [Double](repeating: 0, count: n); f.alpha[0] = 1 }
        let a = min(0.9, dt / (1 / base / 3))          // leave a syllable sub-state
        let b = min(0.9, dt / 0.12)                    // leave a breath (second stage) once the voice is back
        let enter = event ? 4.0 : 0.3                  // entering a new syllable: with a heard start, or without
        let c = min(0.9, dt / 0.8)                     // leave a held note
        var next = [Double](repeating: 0, count: n)
        /// Mass leaving the syllable whose last state is `s` (its hold state is s+1 when `s` is sub-state 2).
        func moveOn(after s: Int, _ m: Double, last: Bool, lineLast: Bool) {
            if lineLast { next[n - 1] += m; return }
            var e = s + 1
            while e < n, case .hold = lay.kinds[e] { e += 1 }
            if last, case .breath(_, let likely, _) = lay.kinds[e] {
                next[e] += m * likely
                next[e + 2] += m * (1 - likely) * enter
            } else { next[e] += m * enter }
        }
        for s in 0..<n {
            let p = f.alpha[s]
            if p < 1e-12 { continue }
            switch lay.kinds[s] {
            case .pre:
                // Waiting for the first syllable: a hum or the end of the last line doesn't count, a heard start does.
                let a0 = min(0.9, dt / 0.05)
                next[s] += p * (1 - a0)
                next[s + 1] += p * a0 * enter
            case .done:
                next[s] += p
            case .syl(_, let last, let lineLast, let sub):
                // A clearly heard new syllable can cut the current one short — never across a breath, so a
                // stray sound in a pause can't start the next word.
                var skip = 0.0
                if event && sub < 2 && !last {
                    var e = s + 1
                    while e < n, !(lay.kinds[e].isEntry) { e += 1 }
                    if e < n { skip = 0.5; next[e] += p * skip }
                }
                let stay = p * (1 - skip)
                next[s] += stay * (1 - a)
                if sub < 2 { next[s + 1] += stay * a }
                else {
                    next[s + 1] += stay * a * 0.3                                // held on
                    moveOn(after: s, stay * a * 0.7, last: last, lineLast: lineLast)
                }
            case .hold(_, let last, let lineLast):
                next[s] += p * (1 - c)
                moveOn(after: s, p * c, last: last, lineLast: lineLast)
            case .breath(_, _, let sub):
                if sub == 0 {
                    let b0 = min(0.9, dt / 0.08)
                    next[s] += p * (1 - b0)
                    next[s + 1] += p * b0
                } else {
                    next[s] += p * (1 - b)
                    next[s + 1] += p * b * enter
                }
            }
        }
        var total = 0.0
        for s in 0..<n {
            var e = 1.0
            if let v = voiced {
                switch lay.kinds[s] {
                case .syl: e = 0.3 + 0.7 * v
                case .hold: e = (0.3 + 0.7 * v) * (event ? 0.3 : 1)
                case .breath: e = 0.1 + 0.9 * (1 - v)
                default: e = 0.5
                }
            }
            next[s] *= e
            total += next[s]
        }
        guard total > 0 else { return f.u }
        var cum = 0.0, median = 0
        for s in 0..<n { next[s] /= total }
        for s in 0..<n { cum += next[s]; if cum >= 0.5 { median = s; break } }
        f.alpha = next
        if Self.followDebug { f.debugState = "\(lay.kinds[median])".replacingOccurrences(of: "word: ", with: "w").replacingOccurrences(of: "lineLast: ", with: "LL:") + (event ? " EVENT" : "") }
        // Hearing a change takes a moment (~0.15 s): while they're mid-syllable, show where they are by now.
        // Never during a breath — the next word waits for the voice.
        let singing: Bool
        switch lay.kinds[median] {
        case .syl: singing = (voiced ?? 1) > 0.4
        case .breath: singing = (voiced ?? 0) > 0.6
        default: singing = false
        }
        if singing {
            return min(lay.total, lay.pos[median] + Self.lookAhead * base)
        }
        return lay.pos[median]
    }

    /// Advances line i's follower from its last step to lyric time t, in steps of at most 20 ms.
    /// The singer's states drive it: singing fresh syllables moves through the words at their pace; a held note
    /// or hum finishes the current word but doesn't start the next; a breath waits; the voice coming back (or a
    /// new sung syllable right at a word boundary) starts the next word then and there.
    private func step(_ l: Lyrics, _ i: Int, to t: Double, offset: Double, key: Int) -> Follow {
        let line = l.lines[i]
        let lay = layout(l, i)
        let next = i + 1 < l.lines.count ? l.lines[i + 1].time : line.time + lay.duration + 2
        let deadline = max(line.time + 0.25, next - 0.12)
        var f = follows[i] ?? Follow()
        if f.lastT.isNaN || t - f.lastT > 0.6 || t < f.lastT - 2 {
            if Self.followDebug, !f.lastT.isNaN { FileHandle.standardError.write(String(format: "[reset] line %d t %.3f last %.3f u %.2f\n", i, t, f.lastT, f.u).data(using: .utf8)!) }
            f = Follow()
            f.lastT = min(t, line.time - 0.45)
        }
        if t <= f.lastT { follows[i] = f; return f }   // small step back (sync easing): hold, never un-light
        let base = sylRate ?? lay.total / lay.duration
        var now = f.lastT
        while now < t - 1e-9 {
            let dt = min(0.02, t - now)
            now += dt
            let v = VocalTracker.shared.voiceState(key: key, at: now - offset)
            if !f.started {
                if let v {
                    let entering = now >= line.time - 0.35 && v.voiced > 0.55 && (v.quietBefore || now >= line.time - 0.05)
                    if entering || now >= line.time + 0.5 {
                        f.started = true
                        f.startT = now
                        f.u = 0
                        f.alpha = [Double](repeating: 0, count: lay.kinds.count)
                        f.alpha[0] = 1
                        f.lastOnsetSeen = v.lastOnset ?? -1
                        f.singing = v.voiced > 0.45
                    }
                } else if now >= line.time {
                    f.started = true; f.startT = line.time; f.u = 0
                    f.alpha = [Double](repeating: 0, count: lay.kinds.count)
                    f.alpha[0] = 1
                }
                continue
            }
            // The singer's state, tracked whether or not the words have caught up.
            let wasSinging = f.singing
            let pausedFor = f.quietRun
            var fresh = false, recent = false
            if let v {
                // Hysteresis, and a short hang-over so the gap between two syllables isn't a "pause".
                if v.voiced > 0.5 { f.singing = true; f.quietRun = 0 }
                else if v.voiced < 0.25 { f.quietRun += dt; if f.quietRun > 0.12 { f.singing = false } }
                if let o = v.lastOnset, o > f.lastOnsetSeen + 0.03 { f.lastOnsetSeen = o; fresh = true }
                recent = v.lastOnset.map { v.heardUpTo - $0 < 0.45 } ?? false
                if f.singing {
                    f.singTime += dt
                    if recent { f.activeTime += dt }
                    if f.firstSing < 0 { f.firstSing = now }
                    f.lastSing = now
                }
            }
            if f.u >= lay.total { continue }
            let remaining = lay.total - f.u
            let left = deadline - now
            if left <= 0 { f.u = lay.total; continue }
            f.u = max(f.u, align(&f, lay, dt: dt, voiced: v.map { Double($0.voiced) }, event: v != nil && fresh, base: base))
            var u = f.u
            // Out of time for what's left: catch up smoothly so the line is done before the next one.
            // (Assumes they can sing a good deal faster than usual before forcing anything.)
            if left < remaining / (base * 1.7) + 0.15 { u = max(u, f.u + remaining / max(0.05, left - 0.1) * dt) }
            f.u = min(lay.total, max(f.u, u))
            if Self.followDebug {
                FileHandle.standardError.write(String(format: "[follow] line %d t %.2f voiced %@ u %.2f/%.2f base %.2f left %.2f %@\n", i, now,
                    v.map { String(format: "%.2f", $0.voiced) } ?? "nil", f.u, lay.total, base, left, f.debugState).data(using: .utf8)!)
            }
        }
        f.lastT = t
        follows[i] = f
        return f
    }

    /// Words of line i as they should light up now, in lyric time.
    /// Line mode: the whole line at once. Word mode: exact times if the file has them; otherwise a follower
    /// moves through the line's syllables while the singer is singing, waits through pauses, and is always
    /// done before the next line.
    func words(_ l: Lyrics, _ i: Int, mode: LyricsTimingMode, time: Double, offset: Double, key: Int?) -> [LyricWord] {
        let est = estimatedWords(l, i)
        guard !est.isEmpty, l.lines.indices.contains(i) else { return est }
        let line = l.lines[i]
        if mode == .line {
            let end = lineEnd(l, i)
            let x = max(0, min(1, (time - line.time) / 0.25))
            return est.map { LyricWord(text: $0.text, start: line.time, end: max(line.time + 0.3, end), fill: x * x * (3 - 2 * x)) }
        }
        // Timed words (from the file, or estimated when not following): a steady wipe from start to end.
        func wiped(_ ws: [LyricWord]) -> [LyricWord] {
            ws.map { LyricWord(text: $0.text, start: $0.start, end: $0.end, fill: max(0, min(1, (time - $0.start) / max(0.08, $0.end - $0.start)))) }
        }
        if line.words != nil { return wiped(est) }
        guard let key else { return wiped(est) }
        _ = lineEnd(l, i)
        followLock.lock(); defer { followLock.unlock() }
        let id = Self.identity(l)
        if key != followKey || id != followID {
            // Park the current song's state and bring back (or start) this one's, so two views asking about
            // different songs at once (e.g. during a song change) never reset each other.
            saved[followKey] = SongState(id: followID, follows: follows, layouts: layouts, sylRates: sylRates)
            if let s = saved[key], s.id == id {
                follows = s.follows; layouts = s.layouts; sylRates = s.sylRates
            } else {
                follows = [:]; layouts = [:]; sylRates = []
            }
            saved[key] = nil
            if saved.count > 3 { saved.removeAll() }
            followKey = key; followID = id
        }
        let lay = layout(l, i)
        let next = i + 1 < l.lines.count ? l.lines[i + 1].time : .infinity
        // Well before or after the line: nothing to follow.
        if time < line.time - 0.5 { return est.map { LyricWord(text: $0.text, start: $0.start, end: $0.end, fill: 0) } }
        // Lines that are over (this one, or earlier ones the view has moved on from): learn the singer's pace
        // from each — syllables per second of singing, measured from the audio, not from how words were shown.
        for (j, done) in follows where !done.measured && (j < i || time >= next) {
            var d = done
            d.measured = true
            follows[j] = d
            let units = layout(l, j).total
            if Self.followDebug {
                FileHandle.standardError.write(String(format: "[pace] line %d units %.1f active %.2f sing %.2f span %.2f est %.2f\n", j, units, d.activeTime, d.singTime, d.lastSing - d.firstSing, layout(l, j).duration).data(using: .utf8)!)
            }
            // Time actually moving through syllables (fresh syllables heard) — held notes and hums don't count.
            // Between "time with fresh syllables" (too short when some go unheard) and "all time singing" (too long
            // with held notes).
            let tm = (d.activeTime + d.singTime) / 2
            if tm > 0.8 {
                sylRates.append(max(1.8, min(5.0, units / tm)))
                if sylRates.count > 8 { sylRates.removeFirst() }
            }
        }
        var f: Follow
        if time >= next {
            f = follows[i] ?? Follow(lastT: time, started: true, startT: line.time, u: lay.total)
            f.started = true
            f.u = lay.total
        } else {
            f = step(l, i, to: time, offset: offset, key: key)
        }
        let base = sylRate ?? lay.total / lay.duration
        glide(&f, lay, time: time, base: base)
        follows[i] = f
        return est.indices.map { k in
            let c = lay.starts[k], len = max(0.3, lay.lengths[k])
            let w = est[k].text
            // A word lights up in full as soon as it starts being sung: a quick wipe, not spread over the whole word.
            let fill: Double = f.litAt[k].map { at in
                let x = max(0, min(1, (time - at) / Self.pop))
                return x * x * (3 - 2 * x)
            } ?? 0
            let start = f.litAt[k] ?? (time + max(0.001, (f.started ? c - f.p : lay.total) / base + (f.started ? 0 : max(0, line.time - time))))
            let end = f.doneAt[k] ?? max(start + 0.05, time + max(0, c + len - f.p) / base)
            return LyricWord(text: w, start: start, end: end, fill: fill)
        }
    }

    /// Moves the shown highlight toward the aligner's position like something with a little mass: it speeds up
    /// and slows down smoothly, never jumps (except after a seek) and never goes back. Records when each word
    /// started and finished lighting, so animations keyed to those moments stay put.
    private func glide(_ f: inout Follow, _ lay: Layout, time: Double, base: Double) {
        let target = f.started ? f.u : 0
        if f.shownT.isNaN || time - f.shownT > 0.5 || time < f.shownT - 1 {
            // First look or a seek: show where the singer is, without sweeping there.
            f.p = max(f.p, target); f.v = 0
        } else if time > f.shownT {
            let dt = time - f.shownT
            let gap = max(0, target - f.p)
            let desired = gap / Self.trail                // trail the target slightly (the target already looks ahead)
            let maxAcc = max(8, base * 14)
            f.v += max(-maxAcc * dt, min(maxAcc * dt, desired - f.v))
            f.v = max(0, min(f.v, gap / dt))
            f.p += f.v * dt
        }
        f.shownT = max(f.shownT.isNaN ? time : f.shownT, time)
        for k in lay.starts.indices {
            let c = lay.starts[k], len = max(0.3, lay.lengths[k])
            // Light a word a moment before the highlight reaches it, so it's bright as the singer hits it.
            let lead = Self.lead * base
            if f.litAt[k] == nil, f.started, f.p > c - lead {
                f.litAt[k] = time - min(0.03, max(0, f.p - (c - lead)) / max(0.1, f.v))
            }
            if f.doneAt[k] == nil, f.p >= c + len { f.doneAt[k] = time }
        }
    }

    /// How lit a word is at `time` (0 → 1 over a quick ramp from its start).
    static func lit(_ w: LyricWord, at time: Double) -> Double {
        if let f = w.fill { return f }
        let x = max(0, min(1, (time - w.start) / max(0.06, min(0.16, w.end - w.start))))
        return x * x * (3 - 2 * x)
    }
}

// MARK: - Sync offsets

/// How far the lyrics are shifted for the song that's playing.
/// - Auto: measured from the vocals (VocalTracker), remembered per song, refined while it plays.
/// - Manual: the user's − / + nudges, remembered per song; a manual setting wins until reset.
final class LyricSync: ObservableObject {
    static let shared = LyricSync()

    enum Status: Equatable { case off, listening, auto, manual, exact }

    @Published private(set) var key: String?
    @Published private(set) var status: Status = .off
    @Published private(set) var target: Double = 0

    private var manualStore: [String: Double] = UserDefaults.standard.dictionary(forKey: "lyricsManualOffsets") as? [String: Double] ?? [:]
    private var autoStore: [String: Double] = UserDefaults.standard.dictionary(forKey: "lyricsAutoOffsets") as? [String: Double] ?? [:]
    private var from: Double = 0
    private var changedAt: CFTimeInterval = 0
    private var lyrics: Lyrics?
    private var trackDuration: Double = 0
    private var estimatesSeen = 0

    var keyHash: Int { key.map { Self.hash($0) } ?? 0 }
    static func hash(_ s: String) -> Int { var h = 5381; for b in s.utf8 { h = (h &* 33) &+ Int(b) }; return h == 0 ? 1 : h }

    private init() {
        VocalTracker.shared.onEstimate = { [weak self] key, offset, conf in self?.autoEstimate(key: key, offset: offset, confidence: conf) }
    }

    /// The offset to use now: eases to a new value over 0.6 s so lyrics never jump.
    func offset(now: CFTimeInterval = CACurrentMediaTime()) -> Double {
        let x = max(0, min(1, (now - changedAt) / 0.6))
        return from + (target - from) * x * x * (3 - 2 * x)
    }

    var manualOffset: Double? { key.flatMap { manualStore[$0] } }
    var autoOffset: Double? { key.flatMap { autoStore[$0] } }

    /// Called by NowPlayingCenter when the song or its lyrics change.
    func update(key newKey: String?, lyrics l: Lyrics?, trackDuration d: Double) {
        let songChanged = newKey != key
        key = newKey
        lyrics = l
        trackDuration = d
        if songChanged { estimatesSeen = 0; VocalTracker.shared.reset() }
        let t = manualOffset ?? autoOffset ?? 0
        set(target: t, instantly: songChanged)
        refreshStatus()
        pushModel()
    }

    private func pushModel() {
        guard let l = lyrics, l.isSynced, key != nil, autoSyncOn, manualOffset == nil, !l.hasWordTiming else {
            VocalTracker.shared.setModel(nil)
            return
        }
        VocalTracker.shared.setModel(LyricTimeline.shared.model(for: l, key: keyHash, trackDuration: trackDuration))
    }

    /// Auto-sync runs when it's turned on, and always for a YouTube video whose length doesn't match the
    /// song's (its intro shifts every line, and no single manual offset is known in advance).
    private var autoSyncOn: Bool { AppSettings.shared.lyricsAutoSync || lyrics?.fromVideo == true }

    private func refreshStatus() {
        let s: Status
        if lyrics?.isSynced != true { s = .off }
        else if manualOffset != nil { s = .manual }
        else if lyrics?.hasWordTiming == true && autoOffset == nil { s = .exact }
        else if !autoSyncOn { s = .off }
        else if autoOffset != nil { s = .auto }
        else { s = .listening }
        if s != status { status = s }
    }

    func settingsChanged() { refreshStatus(); pushModel() }

    private func set(target t: Double, instantly: Bool) {
        let now = CACurrentMediaTime()
        from = instantly ? t : offset(now: now)
        changedAt = instantly ? 0 : now
        if target != t || instantly { target = t }
    }

    /// − / + : shift this song's lyrics by d seconds (positive = lyrics earlier).
    func nudge(_ d: Double) {
        guard let key else { return }
        let v = ((offset() + d) * 10).rounded() / 10
        manualStore[key] = v
        UserDefaults.standard.set(manualStore, forKey: "lyricsManualOffsets")
        set(target: v, instantly: false)
        refreshStatus()
        pushModel()
    }

    /// Back to automatic for this song.
    func resetToAuto() {
        guard let key else { return }
        manualStore[key] = nil
        UserDefaults.standard.set(manualStore, forKey: "lyricsManualOffsets")
        set(target: autoOffset ?? 0, instantly: false)
        refreshStatus()
        pushModel()
    }

    private func autoEstimate(key k: Int, offset o: Double, confidence: Double) {
        guard k == keyHash, let key, manualOffset == nil, autoSyncOn else { return }
        estimatesSeen += 1
        let current = autoStore[key]
        let next: Double
        if let c = current {
            // Small differences are noise once settled; larger, confident ones move the sync.
            guard abs(o - c) > 0.07 else { return }
            next = c + (o - c) * min(0.7, 0.25 + confidence * 0.15)
        } else {
            next = o
        }
        let rounded = (next * 100).rounded() / 100
        autoStore[key] = rounded
        if autoStore.count > 3000 { autoStore.removeAll() }
        UserDefaults.standard.set(autoStore, forKey: "lyricsAutoOffsets")
        set(target: rounded, instantly: false)
        refreshStatus()
        if VocalTracker.debug {
            FileHandle.standardError.write(String(format: "[sync] applied %+.2fs (estimate %+.2fs, conf %.2f)\n", rounded, o, confidence).data(using: .utf8)!)
        }
    }

    var statusText: String {
        let o = offset()
        let amount = abs(o) < 0.05 ? "" : String(format: " %+.1fs", o)
        switch status {
        case .off: return abs(o) < 0.05 ? "Sync" : "Sync" + amount
        case .listening: return VocalTracker.shared.isListening(key: keyHash) ? "Listening to sync…" : "Sync" + amount
        case .auto: return "Auto-synced" + amount
        case .manual: return "Your sync" + amount
        case .exact: return "Word-timed lyrics"
        }
    }
}
