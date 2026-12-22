import SwiftUI

// MARK: - Kinetic lyrics for the visualizer
//
// Every word's position, size, blur and opacity is a pure function of the song clock. Nothing is
// animated through SwiftUI state, so motion is perfectly smooth at any frame rate, scrubbing and
// seeking land exactly, and nothing ever pops or stutters.

enum StageLyricsStyle: Int, CaseIterable, Identifiable {
    case off, classic, scatter, pop, depth, float, wave
    var id: Int { rawValue }
    var name: String {
        switch self {
        case .off: return "Off"
        case .classic: return "Classic"
        case .scatter: return "Scatter"
        case .pop: return "Pop"
        case .depth: return "Depth 3D"
        case .float: return "Float"
        case .wave: return "Wave"
        }
    }
    var symbol: String {
        switch self {
        case .off: return "text.badge.xmark"
        case .classic: return "text.alignleft"
        case .scatter: return "square.on.square.dashed"
        case .pop: return "textformat.size.larger"
        case .depth: return "cube.transparent"
        case .float: return "wind"
        case .wave: return "water.waves"
        }
    }
    var blurb: String {
        switch self {
        case .off: return "No lyrics over the visuals"
        case .classic: return "One line with a karaoke fill"
        case .scatter: return "Each line lands somewhere new, tilted"
        case .pop: return "Words burst in big as they're sung"
        case .depth: return "Lines fly toward you from the distance"
        case .float: return "Words drift in and wander gently"
        case .wave: return "A calm stack with a rolling swell of light"
        }
    }
}

/// Typefaces chosen to look good huge, glowing, over moving art. All ship with macOS.
enum LyricsFont: Int, CaseIterable, Identifiable {
    case rounded, display, serif, avenir, futura, condensed, didot, optima, bodoni, mono, script
    var id: Int { rawValue }
    var name: String {
        switch self {
        case .rounded: return "SF Rounded"
        case .display: return "SF Pro"
        case .serif: return "New York"
        case .avenir: return "Avenir Next"
        case .futura: return "Futura"
        case .condensed: return "Condensed"
        case .didot: return "Didot"
        case .optima: return "Optima"
        case .bodoni: return "Bodoni"
        case .mono: return "SF Mono"
        case .script: return "Script"
        }
    }
    var mood: String {
        switch self {
        case .rounded: return "Friendly"
        case .display: return "Clean"
        case .serif: return "Literary"
        case .avenir: return "Modern"
        case .futura: return "Geometric"
        case .condensed: return "Poster"
        case .didot: return "Fashion"
        case .optima: return "Elegant"
        case .bodoni: return "Classic"
        case .mono: return "Techno"
        case .script: return "Romantic"
        }
    }

    /// `weight` applies to the system designs; the named faces already pick their boldest cut.
    func font(size: CGFloat, weight: Font.Weight = .heavy) -> Font {
        switch self {
        case .rounded: return .system(size: size, weight: weight, design: .rounded)
        case .display: return .system(size: size, weight: weight, design: .default)
        case .serif: return .system(size: size * 1.04, weight: weight == .black ? .heavy : weight, design: .serif)
        case .mono: return .system(size: size * 0.9, weight: weight == .black ? .heavy : weight, design: .monospaced)
        case .avenir: return .custom("AvenirNext-Heavy", size: size)
        case .futura: return .custom("Futura-Bold", size: size)
        case .condensed: return .custom("HelveticaNeue-CondensedBlack", size: size * 1.12)
        case .didot: return .custom("Didot-Bold", size: size * 1.05)
        case .optima: return .custom("Optima-ExtraBlack", size: size)
        case .bodoni: return .custom("BodoniSvtyTwoITCTT-Bold", size: size * 1.05)
        case .script: return .custom("SnellRoundhand-Black", size: size * 1.2)
        }
    }
}

// MARK: Timing helpers

private struct TimedWord {
    let text: String
    let start: Double
    let end: Double
    var fill: Double? = nil
}

private func smooth01(_ x: Double) -> Double {
    let t = max(0, min(1, x))
    return t * t * (3 - 2 * t)
}

private func easeOut(_ x: Double) -> Double {
    let t = max(0, min(1, x))
    return 1 - pow(1 - t, 3)
}

/// A damped spring from 0 to 1: overshoots once, then settles.
private func springIn(_ x: Double) -> Double {
    guard x > 0 else { return 0 }
    return 1 - exp(-7 * x) * cos(10 * x)
}

private func hash(_ n: Int, _ salt: Int = 0) -> Double {
    var h = UInt64(bitPattern: Int64(n &* 73856093 ^ salt &* 19349663))
    h ^= h >> 33
    h = h &* 0xff51afd7ed558ccd
    h ^= h >> 33
    h = h &* 0xc4ceb9fe1a85ec53
    h ^= h >> 33
    return Double(h % 10_000) / 10_000
}

/// Smooth pseudo-random wander in roughly -1...1.
private func wander(_ t: Double, _ seed: Double) -> Double {
    sin(t * (0.31 + seed * 0.2) + seed * 11) * 0.6 + sin(t * (0.53 + seed * 0.17) + seed * 5) * 0.4
}

/// Keeps the outgoing song's lyrics for a moment so the visualizer can cross-fade them into the next song's.
final class StageLyricsFade {
    static let shared = StageLyricsFade()
    private(set) var current: Lyrics?
    private(set) var previous: Lyrics?
    private(set) var previousTime: Double = 0
    private(set) var changedAt: Double = -100
    private var currentID: String?
    private var lastTime: Double = 0

    func update(_ l: Lyrics?, time: Double, now: Double) {
        let id = l.map(LyricTimeline.identity)
        if id != currentID {
            if let c = current { previous = c; previousTime = lastTime }
            current = l
            currentID = id
            changedAt = now
        }
        lastTime = time
    }

    func progress(now: Double) -> Double {
        let x = max(0, min(1, (now - changedAt) / 0.8))
        return x * x * (3 - 2 * x)
    }
}

// MARK: View

struct StageLyricsView: View {
    @EnvironmentObject var center: NowPlayingCenter
    @EnvironmentObject var settings: AppSettings

    var body: some View {
        let style = settings.stageLyricsStyle
        Group {
            if style == .off {
                Color.clear
            } else if style == .classic {
                GeometryReader { geo in
                    FloatingLyricsView()
                        .frame(height: min(170, geo.size.height * 0.3))
                        .frame(maxWidth: .infinity, maxHeight: .infinity, alignment: .bottom)
                        .padding(.bottom, min(150, geo.size.height * 0.2))
                }
            } else {
                KineticLyrics(style: style)
            }
        }
        .allowsHitTesting(false)
        .animation(.smooth(duration: 0.6), value: style)
    }
}

private struct KineticLyrics: View {
    @EnvironmentObject var center: NowPlayingCenter
    @EnvironmentObject var settings: AppSettings
    @ObservedObject private var video = MusicVideo.shared
    let style: StageLyricsStyle

    var body: some View {
        let font = settings.lyricsFont
        LiveTimeline(minimumInterval: 1.0 / Double(min(NSScreen.main?.maximumFramesPerSecond ?? 60, video.showing ? MusicVideoBudget.cap : 1000))) { tl in
            Canvas(rendersAsynchronously: false) { ctx, size in
                let wall = tl.date.timeIntervalSinceReferenceDate
                let fade = StageLyricsFade.shared
                fade.update(center.lyrics?.isSynced == true ? center.lyrics : nil, time: center.lyricsTime, now: wall)
                let p = fade.progress(now: wall)
                let kick = Double(Motion.shared.sample().kick)
                // The previous song's lyrics carry on drifting out while the new ones arrive.
                if p < 1, let old = fade.previous {
                    KineticPainter(style: style, font: font, lyrics: old, time: fade.previousTime + (wall - fade.changedAt),
                                   wall: wall, kick: kick, colors: center.palette.colors, sizeScale: settings.stageLyricsScale,
                                   timing: settings.lyricsTiming, fade: 1 - p)
                        .draw(&ctx, size)
                }
                if let lyr = fade.current {
                    KineticPainter(style: style, font: font, lyrics: lyr, time: center.lyricsTime,
                                   wall: wall, kick: kick, colors: center.palette.colors, sizeScale: settings.stageLyricsScale,
                                   timing: settings.lyricsTiming, offset: LyricSync.shared.offset(), key: center.lyricsKeyHash, fade: p)
                        .draw(&ctx, size)
                }
            }
            .drawingGroup()   // rasterise on the GPU in one pass
        }
    }
}

/// Shaped words, kept between frames: shaping text is the expensive part of drawing it.
private final class LyricTextCache {
    static let shared = LyricTextCache()
    struct Entry { let text: GraphicsContext.ResolvedText; let size: CGSize }
    private var map: [String: Entry] = [:]

    func entry(_ word: String, font: LyricsFont, size: CGFloat, weight: Font.Weight, ctx: GraphicsContext) -> Entry {
        let key = "\(font.rawValue)|\(Int(size * 4))|\(weight == .black ? 1 : (weight == .bold ? 2 : 0))|\(word)"
        if let e = map[key] { return e }
        if map.count > 1500 { map.removeAll(keepingCapacity: true) }
        let r = ctx.resolve(Text(word).font(font.font(size: size, weight: weight)).foregroundStyle(.white))
        let e = Entry(text: r, size: r.measure(in: CGSize(width: 99_999, height: 99_999)))
        map[key] = e
        return e
    }
}

/// Draws one frame of kinetic lyrics. Pure: the same inputs always give the same picture.
struct KineticPainter {
    let style: StageLyricsStyle
    let font: LyricsFont
    let lyrics: Lyrics
    let time: Double
    let wall: Double
    let kick: Double
    let colors: [Color]
    var sizeScale: Double = 1
    var timing: LyricsTimingMode = .word
    var offset: Double = 0
    var key: Int? = nil
    /// Overall opacity, for cross-fading between songs.
    var fade: Double = 1

    /// When each word of line i lights up (line mode: all together), from the shared timing engine.
    private func timedWords(_ lines: [LyricLine], _ i: Int) -> [TimedWord] {
        LyricTimeline.shared.words(lyrics, i, mode: timing, time: time, offset: offset, key: key)
            .map { TimedWord(text: $0.text, start: $0.start, end: $0.end, fill: $0.fill) }
    }

    private struct Placed {
        let text: GraphicsContext.ResolvedText
        let size: CGSize
        var x: CGFloat
        var y: CGFloat
        let word: TimedWord
    }

    private struct Block {
        var words: [Placed]
        var width: CGFloat
        var height: CGFloat
        var fontSize: CGFloat
    }

    /// Lays a line out in centred rows inside `maxWidth` × `maxHeight`, shrinking the type until it fits.
    private func layout(_ words: [TimedWord], size wanted: CGFloat, weight: Font.Weight = .heavy,
                        maxWidth: CGFloat, maxHeight: CGFloat, ctx: GraphicsContext) -> Block {
        var fs = wanted
        var block = Block(words: [], width: 0, height: 0, fontSize: fs)
        for _ in 0..<4 {
            block = layoutOnce(words, fs: fs, weight: weight, maxWidth: maxWidth, ctx: ctx)
            let fit = min(1, maxWidth / max(1, block.width), maxHeight / max(1, block.height))
            if fit >= 0.995 || fs < 9 { break }
            fs = max(8, fs * fit * 0.97)
        }
        return block
    }

    private func layoutOnce(_ words: [TimedWord], fs: CGFloat, weight: Font.Weight, maxWidth: CGFloat, ctx: GraphicsContext) -> Block {
        let cache = LyricTextCache.shared
        let probe = cache.entry("M", font: font, size: fs, weight: weight, ctx: ctx).size
        let space = probe.width * 0.32
        let lineH = probe.height * 1.08
        var placed: [Placed] = []
        var rows: [[Int]] = [[]]
        var rowW: [CGFloat] = [0]
        for w in words {
            let e = cache.entry(w.text, font: font, size: fs, weight: weight, ctx: ctx)
            if let last = rows.indices.last, rowW[last] > 0, rowW[last] + space + e.size.width > maxWidth {
                rows.append([]); rowW.append(0)
            }
            let r = rows.count - 1
            let x = rowW[r] == 0 ? 0 : rowW[r] + space
            rowW[r] = x + e.size.width
            rows[r].append(placed.count)
            placed.append(Placed(text: e.text, size: e.size, x: x, y: CGFloat(r) * lineH, word: w))
        }
        let totalH = CGFloat(rows.count) * lineH
        for (r, idxs) in rows.enumerated() {
            for i in idxs {
                placed[i].x += -rowW[r] / 2 + placed[i].size.width / 2
                placed[i].y += -totalH / 2 + lineH / 2
            }
        }
        return Block(words: placed, width: rowW.max() ?? 0, height: totalH, fontSize: fs)
    }

    private func litAmount(_ w: TimedWord) -> Double {
        LyricTimeline.lit(LyricWord(text: w.text, start: w.start, end: w.end, fill: w.fill), at: time)
    }

    func draw(_ ctx: inout GraphicsContext, _ size: CGSize) {
        guard lyrics.isSynced, size.width > 40, size.height > 40, fade > 0.003 else { return }
        let lines = lyrics.lines
        let cur = lyrics.index(at: time) ?? -1
        guard cur >= 0 else { return }
        let base = max(12, min(size.width, size.height * 1.6) * 0.05 * CGFloat(sizeScale))
        let glow = colors.first ?? .white
        let margin = max(16, size.width * 0.04)

        /// One glow pass per line (not per word): the whole line is drawn into a layer that gets a single shadow.
        func line(_ body: (inout GraphicsContext) -> Void) {
            ctx.drawLayer { layer in
                layer.addFilter(.shadow(color: glow.opacity(0.6), radius: max(8, base * 0.32)))
                body(&layer)
            }
        }

        func paint(_ c: inout GraphicsContext, _ p: Placed, at pt: CGPoint, scale: Double, angle: Double, opacity: Double, blur: Double, lit: Double) {
            let o = min(1, opacity) * (0.42 + 0.58 * lit) * fade
            guard o > 0.004, scale > 0.01 else { return }
            var w = c
            w.opacity = o
            w.translateBy(x: pt.x, y: pt.y)
            if angle != 0 { w.rotate(by: .radians(angle)) }
            if scale != 1 { w.scaleBy(x: scale, y: scale) }
            if blur > 0.4 { w.addFilter(.blur(radius: blur)) }
            w.draw(p.text, at: .zero, anchor: .center)
        }

        func endTime(_ li: Int, _ words: [TimedWord]) -> Double {
            li + 1 < lines.count ? lines[li + 1].time : (words.last?.end ?? lines[li].time) + 2
        }

        switch style {
        case .scatter:
            // Each line lands at its own spot with its own tilt and size; words appear as they are sung.
            for li in max(0, cur - 1)...cur {
                let words = timedWords(lines, li)
                guard !words.isEmpty else { continue }
                let fsz = base * (0.85 + 0.55 * hash(li, 3))
                let b = layout(words, size: fsz, maxWidth: size.width * 0.42, maxHeight: size.height * 0.3, ctx: ctx)
                // Keep the whole (tilted) block on screen.
                let hw = b.width / 2 + b.fontSize * 0.4, hh = b.height / 2 + b.fontSize * 0.6
                let rawX = size.width * ((li % 2 == 0 ? 0.3 : 0.7) + (hash(li, 1) - 0.5) * 0.12)
                let rawY = size.height * ((li / 2) % 2 == 0 ? 0.34 : 0.6) + (hash(li, 2) - 0.5) * size.height * 0.08
                let ax = min(max(rawX, margin + hw), size.width - margin - hw)
                let ay = min(max(rawY, margin + hh), size.height - margin - hh)
                let tilt = (hash(li, 4) - 0.5) * 0.28
                let exit = smooth01((time - endTime(li, words) + 0.2) / 0.6)
                let dir = CGPoint(x: cos(hash(li, 5) * 6.283), y: sin(hash(li, 5) * 6.283))
                line { layer in
                    for p in b.words {
                        let a = easeOut((time - p.word.start + 0.08) / 0.5)
                        let lit = litAmount(p.word)
                        let rx = p.x * cos(tilt) - p.y * sin(tilt)
                        let ry = p.x * sin(tilt) + p.y * cos(tilt)
                        let pt = CGPoint(x: ax + rx + dir.x * 60 * exit, y: ay + ry + (1 - a) * b.fontSize * 0.6 + dir.y * 60 * exit)
                        paint(&layer, p, at: pt, scale: (0.82 + 0.18 * a) * (1 + 0.16 * kick * lit * (1 - lit)), angle: tilt,
                              opacity: a * (1 - exit), blur: (1 - a) * 10 + exit * 12, lit: lit)
                    }
                }
            }

        case .pop:
            // Words burst in at their moment with a springy overshoot; the line then rises away.
            for li in max(0, cur - 1)...min(lines.count - 1, cur + 1) {
                let words = timedWords(lines, li)
                guard !words.isEmpty else { continue }
                let b = layout(words, size: base * 1.35, weight: .black, maxWidth: size.width * 0.8, maxHeight: size.height * 0.4, ctx: ctx)
                let exit = smooth01((time - endTime(li, words) + 0.15) / 0.5)
                let preview = li > cur ? 1.0 : 0.0
                let cy = size.height * 0.5 - exit * size.height * 0.32 + preview * size.height * 0.28
                let lineScale = 1 - 0.4 * exit - 0.55 * preview
                line { layer in
                    for p in b.words {
                        let since = time - p.word.start
                        let pop = preview > 0 ? 1 : springIn(since / 0.55)
                        let active = since >= 0 && time < p.word.end + 0.15 ? 1.0 : 0.0
                        let lit = preview > 0 ? 0 : litAmount(p.word)
                        let s = lineScale * pop * (1 + 0.08 * active * smooth01(since / 0.2) + 0.04 * kick * active)
                        let pt = CGPoint(x: size.width / 2 + p.x * lineScale, y: cy + p.y * lineScale)
                        paint(&layer, p, at: pt, scale: s, angle: 0,
                              opacity: (preview > 0 ? 0.5 : min(1, since / 0.12)) * (1 - exit),
                              blur: exit * 8 + preview * 2.5, lit: preview > 0 ? 0.3 : lit)
                    }
                }
            }

        case .depth:
            // Lines come toward you out of the distance and fly past the camera when they end.
            let curEnd = cur + 1 < lines.count ? lines[cur + 1].time : lines[cur].time + 4
            let prog = Double(cur) + smooth01((time - (curEnd - 0.35)) / 0.45)
            let focal = size.width * 0.5
            let sway = CGPoint(x: wander(wall * 0.25, 0.3) * 0.12, y: wander(wall * 0.2, 0.7) * 0.06)
            for li in max(0, cur - 1)...min(lines.count - 1, cur + 3) {
                let words = timedWords(lines, li)
                guard !words.isEmpty else { continue }
                let z = 1 + (Double(li) - prog) * 1.7
                guard z > 0.25 else { continue }
                let b = layout(words, size: base * 1.1, maxWidth: size.width * 0.72, maxHeight: size.height * 0.28, ctx: ctx)
                let fade = z < 1 ? smooth01((z - 0.45) / 0.55) : 1 - smooth01((z - 3) / 3)
                let laneY = size.height * 0.34
                let near = 1 - smooth01(abs(z - 1) / 1.5)
                line { layer in
                    for p in b.words {
                        let wx = p.x + CGFloat(sway.x) * CGFloat(z - 1) * focal
                        let wy = p.y + laneY + CGFloat(sway.y) * CGFloat(z - 1) * focal
                        let pt = CGPoint(x: size.width / 2 + wx / CGFloat(z), y: size.height * 0.3 + wy / CGFloat(z))
                        let lit = li < cur ? 1 : (li == cur ? litAmount(p.word) : 0)
                        paint(&layer, p, at: pt, scale: 1 / z, angle: 0, opacity: fade * (0.45 + 0.55 * near),
                              blur: abs(z - 1) * 2.2, lit: lit)
                    }
                }
            }

        case .float:
            // Words drift in from all around, wander gently while sung, then scatter outward.
            for li in max(0, cur - 1)...cur {
                let words = timedWords(lines, li)
                guard !words.isEmpty else { continue }
                let b = layout(words, size: base * 1.15, weight: .bold, maxWidth: size.width * 0.56, maxHeight: size.height * 0.34, ctx: ctx)
                let exit = smooth01((time - endTime(li, words) + 0.2) / 0.7)
                line { layer in
                    for (wi, p) in b.words.enumerated() {
                        let seed = hash(li * 31 + wi, 7)
                        let ang = seed * 6.283
                        let inA = easeOut((time - p.word.start + 0.25) / 1.0)
                        let from = CGFloat(1 - inA) * size.width * 0.25
                        let out = CGFloat(exit) * size.width * 0.3
                        let wob = CGPoint(x: wander(wall, seed) * b.fontSize * 0.45, y: wander(wall + 40, seed) * b.fontSize * 0.3)
                        let pt = CGPoint(x: size.width / 2 + p.x * 1.15 + CGFloat(cos(ang)) * (from + out) + wob.x,
                                         y: size.height / 2 + p.y * 1.25 + CGFloat(sin(ang)) * (from + out) + wob.y)
                        let lit = litAmount(p.word)
                        paint(&layer, p, at: pt, scale: 0.9 + 0.1 * inA + 0.05 * lit * (1 - exit), angle: wander(wall * 0.7, seed + 3) * 0.12,
                              opacity: inA * (1 - exit), blur: (1 - inA) * 9 + exit * 10, lit: lit)
                    }
                }
            }

        case .wave:
            // Lines scroll up in a calm stack; a swell of light rolls through the words exactly as they are sung.
            let curEnd = cur + 1 < lines.count ? lines[cur + 1].time : lines[cur].time + 4
            let prog = Double(cur) + smooth01((time - (curEnd - 0.3)) / 0.5)
            let spacing = min(base * 3.4, size.height * 0.26)
            for li in max(0, cur - 1)...min(lines.count - 1, cur + 2) {
                let words = timedWords(lines, li)
                guard !words.isEmpty else { continue }
                let b = layout(words, size: base * 1.15, maxWidth: size.width * 0.84, maxHeight: spacing * 0.78, ctx: ctx)
                let d = Double(li) - prog
                let ad = abs(d)
                let lineOpacity: Double = d < 0
                    ? 1 - smooth01(-d / 0.8)
                    : 1 - 0.6 * smooth01(ad) - 0.4 * smooth01(ad - 1)
                guard lineOpacity > 0.01 else { continue }
                let cy = size.height * 0.5 + CGFloat(d) * spacing
                let lineScale = 1 - 0.14 * min(1, ad)
                var crestX: CGFloat? = nil
                var crestY: CGFloat = 0
                if li == cur, let k = b.words.lastIndex(where: { time >= $0.word.start }) {
                    let p = b.words[k]
                    if time < p.word.end + 0.6 || k + 1 < b.words.count {
                        crestX = p.x - p.size.width / 2 + p.size.width * CGFloat(litAmount(p.word))
                        crestY = p.y
                    }
                }
                line { layer in
                    for p in b.words {
                        var swell = 0.0
                        if let cx = crestX, abs(crestY - p.y) < 1 {
                            let dx = Double(p.x - cx) / Double(b.fontSize * 2.1)
                            swell = exp(-dx * dx)
                        }
                        let lit: Double = li < cur ? 1 : (li == cur ? litAmount(p.word) : 0)
                        let ripple = sin(Double(p.x) * 0.02 - wall * 1.1) * Double(b.fontSize) * 0.045
                        let x = size.width / 2 + p.x * CGFloat(lineScale)
                        let y = cy + p.y * CGFloat(lineScale) - CGFloat(swell) * b.fontSize * 0.33 + CGFloat(ripple)
                        let s = lineScale * (1 + 0.035 * swell + 0.02 * kick * swell)
                        let o = lineOpacity * (li > cur ? 0.75 : 1)
                        paint(&layer, p, at: CGPoint(x: x, y: y), scale: s, angle: 0, opacity: o,
                              blur: min(1, ad) * 2.5, lit: max(lit, swell * 0.8))
                    }
                }
            }

        default:
            break
        }
    }
}

// MARK: Snapshot check (run the binary with --lyrics-snapshots <folder>)

enum LyricsSnapshots {
    @MainActor static func runIfRequested() {
        let args = CommandLine.arguments
        guard let i = args.firstIndex(of: "--lyrics-snapshots"), i + 1 < args.count else { return }
        let dir = URL(fileURLWithPath: args[i + 1])
        let texts = ["I can see the city lights from here", "Every colour bleeding into night",
                     "Hold on, hold on to this", "We were never meant to fade", "Running through the afterglow"]
        let lyr = Lyrics(lines: texts.enumerated().map { LyricLine(id: $0.offset, time: Double($0.offset) * 4, text: $0.element) },
                         plain: nil, source: "test")
        let colors = [Color(red: 0.55, green: 0.4, blue: 1), Color(red: 0.2, green: 0.8, blue: 1), Color(red: 1, green: 0.35, blue: 0.6)]
        func save(_ view: some View, _ name: String) {
            let r = ImageRenderer(content: view)
            r.scale = 1
            if let img = r.nsImage, let tiff = img.tiffRepresentation, let rep = NSBitmapImageRep(data: tiff),
               let png = rep.representation(using: .png, properties: [:]) {
                try? png.write(to: dir.appendingPathComponent(name))
            }
        }
        for style in StageLyricsStyle.allCases where style != .off && style != .classic {
            for (k, t) in [4.3, 5.4, 7.75].enumerated() {
                save(Canvas { ctx, size in
                    ctx.fill(Path(CGRect(origin: .zero, size: size)), with: .color(Color(white: 0.06)))
                    KineticPainter(style: style, font: .rounded, lyrics: lyr, time: t, wall: t, kick: 0.2, colors: colors).draw(&ctx, size)
                }.frame(width: 960, height: 600), "lyr_\(style.rawValue)_\(k).png")
            }
        }
        for f in LyricsFont.allCases {
            save(Canvas { ctx, size in
                ctx.fill(Path(CGRect(origin: .zero, size: size)), with: .color(Color(white: 0.06)))
                KineticPainter(style: .wave, font: f, lyrics: lyr, time: 5.4, wall: 5.4, kick: 0.2, colors: colors).draw(&ctx, size)
            }.frame(width: 960, height: 600), "font_\(f.rawValue).png")
        }
        ControlSnapshots.save(to: dir)
        // Stress check: long lines, biggest size, widest fonts, small and large frames. Nothing may leave the frame.
        let long = ["Supercalifragilisticexpialidocious and everything we never said out loud tonight",
                    "Everybody's screaming underneath the neon lights until the morning comes around again",
                    "Ooh", "Hold on, hold on to this", "Running through the afterglow"]
        let lyrLong = Lyrics(lines: long.enumerated().map { LyricLine(id: $0.offset, time: Double($0.offset) * 4, text: $0.element) },
                             plain: nil, source: "test")
        for style in StageLyricsStyle.allCases where style != .off && style != .classic {
            for (fk, f) in [LyricsFont.script, .condensed].enumerated() {
                for (sk, sz) in [CGSize(width: 420, height: 300), CGSize(width: 1280, height: 720)].enumerated() {
                    save(Canvas { ctx, size in
                        ctx.fill(Path(CGRect(origin: .zero, size: size)), with: .color(Color(white: 0.06)))
                        ctx.stroke(Path(CGRect(origin: .zero, size: size).insetBy(dx: 1, dy: 1)), with: .color(.red), lineWidth: 2)
                        KineticPainter(style: style, font: f, lyrics: lyrLong, time: 6.5, wall: 6.5, kick: 0.2, colors: colors,
                                       sizeScale: 1.5).draw(&ctx, size)
                    }.frame(width: sz.width, height: sz.height), "fit_\(style.rawValue)_\(fk)_\(sk).png")
                }
            }
        }
        exit(0)
    }
}
