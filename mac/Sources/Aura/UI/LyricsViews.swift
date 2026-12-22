import SwiftUI

// MARK: - Cascading lyrics

private struct LineHeightsKey: PreferenceKey {
    static var defaultValue: [Int: CGFloat] = [:]
    static func reduce(value: inout [Int: CGFloat], nextValue: () -> [Int: CGFloat]) {
        value.merge(nextValue()) { $1 }
    }
}

/// Lyrics in a column that glides as one piece to the current line, which fills in karaoke-style, and hovering unblurs everything for browsing. Click to seek.
/// A lyric line as one Text, each word lit as it's sung (or the whole line at once in line mode).
func litLyricText(_ words: [LyricWord], time: Double, dim: Double = 0.36) -> Text {
    func color(_ x: Double) -> Color { Color.white.opacity(dim + (1 - dim) * x) }
    return words.enumerated().reduce(Text("")) { acc, e in
        let lit = LyricTimeline.lit(e.element, at: time)
        let sep = Text(e.offset == 0 ? "" : " ").foregroundColor(color(lit > 0 ? 1 : 0))
        guard lit > 0.001 && lit < 0.999 else { return acc + sep + Text(e.element.text).foregroundColor(color(lit)) }
        // Mid-word: a soft-edged wipe across its letters.
        let chars = Array(e.element.text)
        let n = Double(chars.count), soft = 1.6
        let front = lit * (n + soft)
        var t = acc + sep
        for (j, ch) in chars.enumerated() {
            t = t + Text(String(ch)).foregroundColor(color(max(0, min(1, (front - Double(j)) / soft))))
        }
        return t
    }
}

/// The words of line i as they should be lit right now, for the song that's playing.
@MainActor func liveWords(_ l: Lyrics, _ i: Int) -> [LyricWord] {
    let c = NowPlayingCenter.shared
    let t = c.lyricsTime
    let w = LyricTimeline.shared.words(l, i, mode: AppSettings.shared.lyricsTiming, time: t,
                                       offset: LyricSync.shared.offset(), key: c.lyricsKeyHash)
    FrameProbe.mark(line: i, words: w, time: t)
    return w
}

/// Fades a block of lyrics in or out with a soft blur and drift, for song changes.
struct LyricsSwap: ViewModifier {
    let amount: Double
    let rise: CGFloat
    func body(content: Content) -> some View {
        content.opacity(1 - amount).blur(radius: amount * 14).offset(y: rise * amount)
    }
}

extension AnyTransition {
    static var lyricsSwap: AnyTransition {
        .asymmetric(insertion: .modifier(active: LyricsSwap(amount: 1, rise: 46), identity: LyricsSwap(amount: 0, rise: 46)),
                    removal: .modifier(active: LyricsSwap(amount: 1, rise: -30), identity: LyricsSwap(amount: 0, rise: -30)))
    }
}

struct LyricsPanel: View {
    @EnvironmentObject var center: NowPlayingCenter
    @EnvironmentObject var settings: AppSettings
    @ObservedObject private var sync = LyricSync.shared
    @State private var current = -1
    @State private var heights: [Int: CGFloat] = [:]
    @State private var browsing = false
    @State private var arrival: Double = 1
    private let tick = Timer.publish(every: 1.0 / 30.0, on: .main, in: .common).autoconnect()

    var body: some View {
        VStack(alignment: .leading, spacing: 0) {
            content
                .animation(.smooth(duration: 0.6), value: center.lyricsState)
            if center.lyrics?.isSynced == true { offsetBar }
        }
        .onReceive(tick) { _ in
            let idx = center.lyrics?.index(at: center.lyricsTime) ?? -1
            if idx != current { current = idx }
        }
        .onChange(of: center.track?.id) { _, _ in heights = [:]; current = -1 }
        .onChange(of: center.lyrics.map(LyricTimeline.identity)) { _, _ in
            // Land on the right line without scrolling there; the whole block rises in instead.
            var still = Transaction()
            still.disablesAnimations = true
            withTransaction(still) {
                heights = [:]
                current = center.lyrics?.index(at: center.lyricsTime) ?? -1
            }
            // New song's lyrics rise in from a soft blur.
            arrival = 0
            withAnimation(.smooth(duration: 0.85).delay(0.05)) { arrival = 1 }
        }
    }

    @ViewBuilder private var content: some View {
        switch center.lyricsState {
        case .loading:
            placeholder { ShimmerBars() }
        case .notFound:
            placeholder { Image(systemName: "text.quote").font(.title); Text("No lyrics for this one") }
        case .idle:
            placeholder { Image(systemName: "music.mic").font(.title); Text("Lyrics appear here") }
        case .loaded:
            if let l = center.lyrics, l.isSynced {
                synced(l)
                    .modifier(LyricsSwap(amount: 1 - arrival, rise: 46))
                    .transition(.opacity)
            } else if let plain = center.lyrics?.plain {
                ScrollView {
                    Text(plain)
                        .font(AppSettings.shared.lyricsFont.font(size: 20, weight: .semibold))
                        .foregroundStyle(.white.opacity(0.85))
                        .lineSpacing(10)
                        .frame(maxWidth: .infinity, alignment: .leading)
                        .padding(.vertical, 24)
                }
                .scrollIndicators(.hidden)
                .mask(edgeFade)
            }
        }
    }

    private func synced(_ l: Lyrics) -> some View {
        GeometryReader { geo in
            let spacing: CGFloat = 24
            let anchor = geo.size.height * 0.30
            let tops = cumulativeTops(count: l.lines.count, spacing: spacing)
            let focus = max(0, min(current, l.lines.count - 1))
            let base = anchor - tops[focus]
            let lo = max(0, focus - 8), hi = min(l.lines.count - 1, focus + 16)
            ZStack(alignment: .topLeading) {
                ForEach(l.lines[lo...hi]) { line in
                    let i = line.id
                    let dist = i - current
                    LyricLineView(lyrics: l, line: line, distance: current < 0 ? i + 1 : dist,
                                  browsing: browsing, width: geo.size.width)
                        .background(GeometryReader { g in Color.clear.preference(key: LineHeightsKey.self, value: [i: g.size.height]) })
                        .offset(y: tops[i])
                        // Brightness, blur and size ease as lines become current; positions never animate per line.
                        .animation(.smooth(duration: 0.55), value: current)
                        .animation(.smooth(duration: 0.4), value: browsing)
                        .onTapGesture { center.seek(to: max(0, line.time - LyricSync.shared.offset())) }
                }
            }
            // The whole column glides as one piece, so lines can never slide over each other.
            .offset(y: base)
            .animation(.spring(response: 0.7, dampingFraction: 0.9), value: current)
            .frame(width: geo.size.width, height: geo.size.height, alignment: .topLeading)
            // Until the visible lines are measured, positions are guesses: keep the block hidden for that frame
            // so wrapped lines never overlap while a new song's lyrics arrive.
            .opacity((lo...hi).allSatisfy { heights[$0] != nil } ? 1 : 0)
            .clipped()
            .mask(edgeFade)
            .contentShape(Rectangle())
            .onHover { browsing = $0 }
            .onPreferenceChange(LineHeightsKey.self) { new in
                var merged = heights
                merged.merge(new) { $1 }
                if merged != heights {
                    var still = Transaction()
                    still.disablesAnimations = true
                    withTransaction(still) { heights = merged }
                }
            }
        }
    }

    private func cumulativeTops(count: Int, spacing: CGFloat) -> [CGFloat] {
        var tops = [CGFloat](repeating: 0, count: max(count, 1))
        var y: CGFloat = 0
        for i in 0..<count {
            tops[i] = y
            y += (heights[i] ?? 40) + spacing
        }
        return tops
    }

    /// Lines below the current one start moving a beat later, so the column ripples instead of sliding as a slab.
    private var edgeFade: some View {
        LinearGradient(stops: [.init(color: .clear, location: 0), .init(color: .black, location: 0.14),
                               .init(color: .black, location: 0.78), .init(color: .clear, location: 1)],
                       startPoint: .top, endPoint: .bottom)
    }

    private var offsetBar: some View {
        HStack(spacing: 10) {
            LiveTimeline(minimumInterval: 0.25) { _ in
                HStack(spacing: 5) {
                    if sync.status == .listening { ProgressView().controlSize(.mini) }
                    if sync.status == .auto { Image(systemName: "waveform.badge.checkmark") }
                    Text(sync.statusText).monospacedDigit()
                }
                .foregroundStyle(.white.opacity(sync.status == .auto ? 0.7 : 0.45))
            }
            Button { sync.nudge(-0.1) } label: { Image(systemName: "minus") }.help("Lyrics later")
            Button { sync.nudge(0.1) } label: { Image(systemName: "plus") }.help("Lyrics earlier")
            if sync.status == .manual { Button("Auto") { sync.resetToAuto() }.help("Let Aura sync this song from the vocals") }
            Spacer()
            Picker("", selection: $settings.lyricsTiming) {
                Text("Line").tag(LyricsTimingMode.line)
                Text("Words").tag(LyricsTimingMode.word)
            }
            .pickerStyle(.segmented)
            .labelsHidden()
            .fixedSize()
            .help("Light up the whole line at once, or each word as it's sung")
        }
        .buttonStyle(.borderless)
        .font(.caption)
        .foregroundStyle(.white.opacity(0.75))
        .padding(.top, 8)
    }

    private func placeholder<C: View>(@ViewBuilder _ c: () -> C) -> some View {
        VStack(spacing: 12) { c() }
            .font(.title3.weight(.medium))
            .foregroundStyle(.white.opacity(0.4))
            .frame(maxWidth: .infinity, maxHeight: .infinity)
    }
}

struct LyricLineView: View {
    @EnvironmentObject var center: NowPlayingCenter
    @EnvironmentObject var settings: AppSettings
    let lyrics: Lyrics
    let line: LyricLine
    let distance: Int
    let browsing: Bool
    let width: CGFloat

    var body: some View {
        let active = distance == 0
        let d = abs(distance)
        let opacity: Double = active ? 1 : browsing ? 0.6 : (d == 1 ? 0.42 : distance < 0 ? 0.2 : 0.26)
        let blur: CGFloat = active || browsing ? 0 : min(3.5, CGFloat(d) * 0.9)
        // One view for every state (only the per-frame updates switch on for the current line), so a line
        // changing role never cross-fades between two copies of itself.
        LiveTimeline(paused: !active) { _ in
            litLyricText(active ? liveWords(lyrics, line.id) : line.text.split(separator: " ").map { LyricWord(text: String($0), start: 0, end: 0, fill: 1) },
                         time: center.lyricsTime)
                .font(settings.lyricsFont.font(size: 30, weight: .bold))
                .lineSpacing(2)
                .fixedSize(horizontal: false, vertical: true)
                .shadow(color: center.palette.primaryColor.opacity(active ? 0.7 : 0), radius: 14)
        }
        .frame(width: width, alignment: .leading)
        .scaleEffect(active ? 1 : 0.93, anchor: .leading)
        .opacity(opacity)
        .blur(radius: blur)
        .contentShape(Rectangle())
    }
}

/// Soft pulsing placeholder bars while lyrics load.
struct ShimmerBars: View {
    private let widths: [CGFloat] = [260, 200, 300, 160]

    private func bar(_ i: Int, t: Double) -> some View {
        let wave: Double = 0.5 + 0.5 * sin(t * 2.2 - Double(i) * 0.6)
        let alpha: Double = 0.08 + 0.08 * wave
        return Capsule().fill(Color.white.opacity(alpha)).frame(width: widths[i], height: 18)
    }

    var body: some View {
        LiveTimeline { tl in
            let t = tl.date.timeIntervalSinceReferenceDate
            VStack(alignment: .leading, spacing: 16) {
                ForEach(0..<4, id: \.self) { i in
                    bar(i, t: t)
                }
            }
        }
    }
}

// MARK: - Floating desktop lyrics

struct FloatingLyricsView: View {
    @EnvironmentObject var center: NowPlayingCenter
    @EnvironmentObject var settings: AppSettings

    var body: some View {
        LiveTimeline { _ in
            let l = center.lyrics
            let idx = l?.index(at: center.lyricsTime)
            let line = idx.flatMap { l?.lines[$0] }
            let nextLine = idx.flatMap { i in l.flatMap { i + 1 < $0.lines.count ? $0.lines[i + 1] : nil } }
            let size = settings.floatingLyricsSize
            let words = (l != nil && idx != nil) ? liveWords(l!, idx!) : []
            VStack(spacing: 8) {
                litLyricText(words, time: center.lyricsTime, dim: 0.45)
                    .font(settings.lyricsFont.font(size: size, weight: .heavy))
                    .shadow(color: center.palette.primaryColor.opacity(0.9), radius: 14)
                    .shadow(color: .black.opacity(0.55), radius: 3, y: 1)
                    .id(line?.id ?? -1)
                    .transition(.blurReplace)
                Text(nextLine?.text ?? "")
                    .font(settings.lyricsFont.font(size: size * 0.58, weight: .semibold))
                    .foregroundStyle(.white.opacity(0.5))
                    .shadow(color: .black.opacity(0.55), radius: 3, y: 1)
                    .id((nextLine?.id ?? -1) + 100_000)
                    .transition(.blurReplace)
            }
            .multilineTextAlignment(.center)
            .lineLimit(2)
            .minimumScaleFactor(0.4)
            .padding(.horizontal, 24)
            .frame(maxWidth: .infinity, maxHeight: .infinity)
            .opacity(center.isPlaying && l?.isSynced == true ? 1 : 0)
            .animation(.spring(response: 0.55, dampingFraction: 0.85), value: line?.id)
            .animation(.smooth(duration: 0.8), value: center.isPlaying)
            .animation(.smooth(duration: 0.8), value: l.map(LyricTimeline.identity))
        }
    }
}

// MARK: - Full-screen visualizer

struct FullscreenVisualizerView: View {
    @EnvironmentObject var center: NowPlayingCenter
    @EnvironmentObject var settings: AppSettings
    @ObservedObject private var idle = IdleTracker.shared
    var onClose: () -> Void
    /// The track card also shows briefly whenever a new song starts.
    @State private var announce = false
    @State private var announceTask: DispatchWorkItem?

    var body: some View {
        ZStack {
            VisualizerView(intensity: 1).ignoresSafeArea()
            MusicVideoStage()
            StageLyricsView()

            VStack {
                Spacer()
                HStack(alignment: .bottom, spacing: 18) {
                    trackCard
                        .opacity(idle.active || announce ? 1 : 0)
                        .offset(y: idle.active || announce ? 0 : 14)
                        .blur(radius: idle.active || announce ? 0 : 6)
                    Spacer(minLength: 24)
                    VisualizerControlBar(onClose: onClose)
                        .onHover { idle.hovering = $0 }
                        .opacity(idle.active ? 1 : 0)
                        .offset(y: idle.active ? 0 : 18)
                        .scaleEffect(idle.active ? 1 : 0.97, anchor: .bottomTrailing)
                        .allowsHitTesting(idle.active)
                }
                .padding(40)
            }
            .background(alignment: .bottom) {
                // Soft scrim so the controls read on bright visuals; fades with them.
                LinearGradient(colors: [.clear, .black.opacity(0.45)], startPoint: .top, endPoint: .bottom)
                    .frame(height: 260)
                    .opacity(idle.active ? 1 : 0)
                    .allowsHitTesting(false)
                    .ignoresSafeArea()
            }

            HUDView()
        }
        .foregroundStyle(.white)
        .background(.black)
        .onContinuousHover { _ in idle.poke() }
        .onAppear { idle.poke(for: 4); flashTrack() }
        .onChange(of: center.track?.id) { _, _ in flashTrack() }
        .environment(\.colorScheme, .dark)
        .ignoresSafeArea()
    }

    private var trackCard: some View {
        HStack(spacing: 18) {
            PulsingArtwork(size: 84, cornerRadius: 12)
            VStack(alignment: .leading, spacing: 4) {
                Text(center.track?.title ?? "Nothing playing").font(.title2.bold()).lineLimit(1)
                Text(center.track?.artist ?? "").font(.title3).foregroundStyle(.white.opacity(0.7)).lineLimit(1)
            }
            .frame(maxWidth: 420, alignment: .leading)
        }
        .id(center.track?.id ?? "")
        .transition(.blurReplace)
        .animation(.smooth(duration: 0.7), value: center.track?.id)
    }

    private func flashTrack() {
        withAnimation(.smooth(duration: 0.6)) { announce = true }
        announceTask?.cancel()
        let t = DispatchWorkItem { withAnimation(.smooth(duration: 1.2)) { announce = false } }
        announceTask = t
        DispatchQueue.main.asyncAfter(deadline: .now() + 4.5, execute: t)
    }
}
