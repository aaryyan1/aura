import SwiftUI

// MARK: - Cascading lyrics

private struct LineHeightsKey: PreferenceKey {
    static var defaultValue: [Int: CGFloat] = [:]
    static func reduce(value: inout [Int: CGFloat], nextValue: () -> [Int: CGFloat]) {
        value.merge(nextValue()) { $1 }
    }
}

/// Lyrics that flow like a column of water: each line springs to its new place with a tiny per-line delay,
/// the current line fills in karaoke-style, and hovering unblurs everything for browsing. Click to seek.
struct LyricsPanel: View {
    @EnvironmentObject var center: NowPlayingCenter
    @EnvironmentObject var settings: AppSettings
    @State private var current = -1
    @State private var heights: [Int: CGFloat] = [:]
    @State private var browsing = false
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
                synced(l).transition(.opacity)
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
                    let next = i + 1 < l.lines.count ? l.lines[i + 1].time : line.time + 4
                    LyricLineView(line: line, nextTime: next, distance: current < 0 ? i + 1 : dist,
                                  browsing: browsing, width: geo.size.width)
                        .background(GeometryReader { g in Color.clear.preference(key: LineHeightsKey.self, value: [i: g.size.height]) })
                        .offset(y: base + tops[i])
                        .animation(.spring(response: 0.78, dampingFraction: 0.86).delay(cascadeDelay(dist)), value: current)
                        .animation(.smooth(duration: 0.4), value: browsing)
                        .onTapGesture { center.seek(to: max(0, line.time - settings.lyricsOffset)) }
                }
            }
            .frame(width: geo.size.width, height: geo.size.height, alignment: .topLeading)
            .clipped()
            .mask(edgeFade)
            .contentShape(Rectangle())
            .onHover { browsing = $0 }
            .onPreferenceChange(LineHeightsKey.self) { new in
                var merged = heights
                merged.merge(new) { $1 }
                if merged != heights { heights = merged }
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
    private func cascadeDelay(_ dist: Int) -> Double {
        dist < 0 ? 0 : min(0.32, Double(dist + 1) * 0.045)
    }

    private var edgeFade: some View {
        LinearGradient(stops: [.init(color: .clear, location: 0), .init(color: .black, location: 0.14),
                               .init(color: .black, location: 0.78), .init(color: .clear, location: 1)],
                       startPoint: .top, endPoint: .bottom)
    }

    private var offsetBar: some View {
        HStack(spacing: 10) {
            Text("Sync").foregroundStyle(.white.opacity(0.45))
            Button { settings.lyricsOffset = ((settings.lyricsOffset - 0.1) * 10).rounded() / 10 } label: { Image(systemName: "minus") }
            Text(String(format: "%+.1fs", settings.lyricsOffset)).monospacedDigit()
            Button { settings.lyricsOffset = ((settings.lyricsOffset + 0.1) * 10).rounded() / 10 } label: { Image(systemName: "plus") }
            if settings.lyricsOffset != 0 { Button("Reset") { settings.lyricsOffset = 0 } }
            Spacer()
            Text(center.lyrics?.source ?? "").foregroundStyle(.white.opacity(0.3))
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
    let line: LyricLine
    let nextTime: Double
    let distance: Int
    let browsing: Bool
    let width: CGFloat

    var body: some View {
        let active = distance == 0
        let d = abs(distance)
        let opacity: Double = active ? 1 : browsing ? 0.6 : (d == 1 ? 0.42 : distance < 0 ? 0.2 : 0.26)
        let blur: CGFloat = active || browsing ? 0 : min(3.5, CGFloat(d) * 0.9)
        ZStack(alignment: .leading) {
            text.foregroundStyle(.white.opacity(active ? 0.38 : 1))
            if active {
                LiveTimeline { _ in
                    let span = max(0.5, nextTime - line.time)
                    let p = max(0, min(1, (center.lyricsTime - line.time) / span))
                    text
                        .foregroundStyle(.white)
                        .mask(LinearGradient(stops: [.init(color: .white, location: max(0, p - 0.08)),
                                                     .init(color: .clear, location: min(1, p + 0.08))],
                                             startPoint: .leading, endPoint: .trailing))
                        .shadow(color: center.palette.primaryColor.opacity(0.85), radius: 16)
                }
            }
        }
        .frame(width: width, alignment: .leading)
        .scaleEffect(active ? 1 : 0.93, anchor: .leading)
        .opacity(opacity)
        .blur(radius: blur)
        .contentShape(Rectangle())
    }

    private var text: some View {
        Text(line.text)
            .font(AppSettings.shared.lyricsFont.font(size: 30, weight: .bold))
            .lineSpacing(2)
            .fixedSize(horizontal: false, vertical: true)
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
            let progress: Double = {
                guard let line else { return 0 }
                let span = max(0.5, (nextLine?.time ?? line.time + 4) - line.time)
                return max(0, min(1, (center.lyricsTime - line.time) / span))
            }()
            VStack(spacing: 8) {
                ZStack {
                    Text(line?.text ?? "")
                        .font(settings.lyricsFont.font(size: size, weight: .heavy))
                        .foregroundStyle(.white.opacity(0.45))
                    Text(line?.text ?? "")
                        .font(settings.lyricsFont.font(size: size, weight: .heavy))
                        .foregroundStyle(.white)
                        .mask(LinearGradient(stops: [.init(color: .white, location: max(0, progress - 0.06)),
                                                     .init(color: .clear, location: min(1, progress + 0.06))],
                                             startPoint: .leading, endPoint: .trailing))
                }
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
