import SwiftUI
import UniformTypeIdentifiers

enum Page: String, CaseIterable, Identifiable {
    case nowPlaying = "Now Playing"
    case library = "Library"
    case visualizer = "Visualizer"
    case glow = "Glow & Colors"
    case sources = "Sources & Lyrics"
    var id: String { rawValue }
    var symbol: String {
        switch self {
        case .nowPlaying: return "play.circle.fill"
        case .library: return "music.note.list"
        case .visualizer: return "waveform"
        case .glow: return "rays"
        case .sources: return "antenna.radiowaves.left.and.right"
        }
    }
}

struct MainView: View {
    @EnvironmentObject var center: NowPlayingCenter
    @State private var page: Page = CommandLine.arguments.contains("--viz-page") ? .visualizer : .nowPlaying

    var body: some View {
        NavigationSplitView {
            List(Page.allCases, selection: $page) { p in
                Label(p.rawValue, systemImage: p.symbol).tag(p)
            }
            .navigationSplitViewColumnWidth(min: 190, ideal: 210)
            .safeAreaInset(edge: .bottom) { MiniNowPlaying().padding(10) }
        } detail: {
            ZStack {
                switch page {
                case .nowPlaying: NowPlayingView()
                case .library: LibraryView()
                case .visualizer: VisualizerPage()
                case .glow: GlowSettingsView()
                case .sources: SourcesSettingsView()
                }
                // Volume / seek / play confirmations for the listening keys.
                HUDView().frame(maxWidth: .infinity, maxHeight: .infinity)
            }
            .frame(minWidth: 600, minHeight: 520)
        }
        .environment(\.colorScheme, .dark)
        // Arrow keys are for listening on the Now Playing and Visualizer pages; elsewhere they navigate lists.
        .onAppear { PlaybackKeys.arrowsInMainWindow = page == .nowPlaying || page == .visualizer }
        .onChange(of: page) { _, p in PlaybackKeys.arrowsInMainWindow = p == .nowPlaying || p == .visualizer }
    }
}

struct MiniNowPlaying: View {
    @EnvironmentObject var center: NowPlayingCenter
    var body: some View {
        if let t = center.track {
            HStack(spacing: 8) {
                PulsingArtwork(size: 36, cornerRadius: 6)
                VStack(alignment: .leading, spacing: 1) {
                    Text(t.title).font(.caption.bold()).lineLimit(1)
                    Text(t.artist).font(.caption2).foregroundStyle(.secondary).lineLimit(1)
                }
                Spacer(minLength: 0)
            }
        }
    }
}

struct NowPlayingView: View {
    @EnvironmentObject var center: NowPlayingCenter
    @EnvironmentObject var settings: AppSettings

    var body: some View {
        ZStack {
            AmbientBackground()
            if let t = center.track {
                GeometryReader { geo in
                    // Side-by-side whenever lyrics get at least ~300 pt; the cover grows on big displays.
                    let w = geo.size.width, h = geo.size.height
                    let wide = w > 760
                    let art = max(180, min(wide ? w * 0.32 : w * 0.55, h * 0.44, h > 1000 ? 560 : 420))
                    // The vinyl slides about a fifth of the cover past its right edge; leave room for it.
                    let gap = wide ? max(40, art * 0.24) : 0
                    let titleSize = max(20, min(30, art * 0.075))
                    HStack(alignment: .center, spacing: gap) {
                        VStack(spacing: 20) {
                            ArtworkStage(size: art, cornerRadius: 22)
                                .anchorPreference(key: ArtCenterKey.self, value: .center) { $0 }
                            VStack(spacing: 6) {
                                Text(t.title)
                                    .font(.system(size: titleSize, weight: .bold, design: .rounded))
                                    .lineLimit(2)
                                    .shadow(color: center.palette.primaryColor.opacity(0.35), radius: 12)
                                Text([t.artist, t.album].filter { !$0.isEmpty }.joined(separator: " — "))
                                    .font(.title3.weight(.medium)).foregroundStyle(.white.opacity(0.62)).lineLimit(1)
                            }
                            .multilineTextAlignment(.center)
                            .id(t.id)
                            .transition(.blurReplace)
                            SourceBadge()
                            ProgressBar().frame(width: art)
                            TransportControls()
                            if center.source == .local { LocalExtras().frame(width: art) }
                        }
                        .frame(width: max(art, 320))
                        if wide {
                            LyricsPanel()
                                .frame(minWidth: 260, maxWidth: min(620, max(260, w - max(art, 320) - gap - 64)), maxHeight: h * 0.8)
                        }
                    }
                    .frame(maxWidth: .infinity, maxHeight: .infinity)
                    .padding(.horizontal, wide ? 32 : 20)
                    .padding(.vertical, 24)
                    .animation(.spring(response: 0.7, dampingFraction: 0.85), value: t.id)
                }
                .transition(.opacity.combined(with: .scale(scale: 0.97)))
                .backgroundPreferenceValue(ArtCenterKey.self) { anchor in
                    if settings.starDust {
                        GeometryReader { geo in
                            let c = anchor.map { geo[$0] } ?? CGPoint(x: geo.size.width / 2, y: geo.size.height / 2)
                            StarDustLayer(origin: UnitPoint(x: c.x / max(1, geo.size.width), y: c.y / max(1, geo.size.height)))
                        }
                    }
                }
                .foregroundStyle(.white)
            } else {
                EmptyStateView()
                    .transition(.opacity.combined(with: .scale(scale: 1.03)))
            }
            if let hint = center.hint {
                VStack {
                    Spacer()
                    Label(hint, systemImage: "info.circle")
                        .font(.callout)
                        .padding(12)
                        .background(.ultraThinMaterial, in: RoundedRectangle(cornerRadius: 12))
                        .padding(20)
                }
                .transition(.move(edge: .bottom).combined(with: .opacity))
            }
        }
        .animation(.smooth(duration: 0.8), value: center.track == nil)
        .animation(.smooth(duration: 0.5), value: center.hint)
    }
}

struct LocalExtras: View {
    @EnvironmentObject var center: NowPlayingCenter
    @ObservedObject var player = NowPlayingCenter.shared.localPlayer

    var body: some View {
        HStack(spacing: 14) {
            Button { player.shuffle.toggle() } label: {
                Image(systemName: "shuffle").foregroundStyle(player.shuffle ? center.palette.primaryColor : .white.opacity(0.5))
            }
            Button {
                player.repeatMode = LocalPlayer.RepeatMode(rawValue: (player.repeatMode.rawValue + 1) % 3) ?? .off
            } label: {
                Image(systemName: player.repeatMode == .one ? "repeat.1" : "repeat")
                    .foregroundStyle(player.repeatMode == .off ? .white.opacity(0.5) : center.palette.primaryColor)
            }
            Image(systemName: "speaker.fill").foregroundStyle(.white.opacity(0.5))
            Slider(value: Binding(get: { Double(player.volume) }, set: { player.volume = Float($0) }), in: 0...1)
                .tint(center.palette.primaryColor)
            Image(systemName: "speaker.wave.3.fill").foregroundStyle(.white.opacity(0.5))
        }
        .buttonStyle(.borderless)
    }
}

struct EmptyStateView: View {
    @EnvironmentObject var center: NowPlayingCenter
    var body: some View {
        VStack(spacing: 18) {
            LiveTimeline { tl in
                let t = tl.date.timeIntervalSinceReferenceDate
                ZStack {
                    ForEach(0..<3, id: \.self) { i in
                        Circle()
                            .stroke(center.palette.colors[i].opacity(0.5), lineWidth: 1.5)
                            .frame(width: 90 + CGFloat(i) * 34, height: 90 + CGFloat(i) * 34)
                            .scaleEffect(1 + 0.06 * sin(t * 1.1 - Double(i) * 0.7))
                            .blur(radius: CGFloat(i) * 0.6)
                    }
                    Image(systemName: "sparkles").font(.system(size: 46, weight: .light))
                        .foregroundStyle(LinearGradient(colors: center.palette.colors, startPoint: .topLeading, endPoint: .bottomTrailing))
                        .rotationEffect(.degrees(sin(t * 0.5) * 6))
                }
                .frame(height: 170)
            }
            Text("Nothing playing").font(.largeTitle.bold())
            Text("Play something in Apple Music, Spotify or YouTube Music,\nor add your own files in Library.")
                .multilineTextAlignment(.center)
                .foregroundStyle(.white.opacity(0.6))
            Button("Open Files…") { center.localPlayer.openPanel(directories: false) }
                .buttonStyle(.borderedProminent)
        }
        .foregroundStyle(.white)
    }
}

struct VisualizerPage: View {
    @ObservedObject private var idle = IdleTracker.shared
    @EnvironmentObject var settings: AppSettings
    @EnvironmentObject var center: NowPlayingCenter

    var body: some View {
        ZStack(alignment: .bottom) {
            VisualizerView(intensity: 1).ignoresSafeArea()
            MusicVideoStage()
            StageLyricsView()
            VisualizerControlBar(onFullscreen: { VisualizerWindowController.shared.show() })
                .onHover { idle.hovering = $0 }
                .padding(24)
                .opacity(idle.active ? 1 : 0)
                .offset(y: idle.active ? 0 : 16)
                .allowsHitTesting(idle.active)
        }
        .onContinuousHover { _ in idle.poke() }
        .onAppear { idle.poke() }
    }
}

struct LibraryView: View {
    @ObservedObject var player = NowPlayingCenter.shared.localPlayer
    @EnvironmentObject var center: NowPlayingCenter
    @State private var search = ""
    @State private var selection = Set<UUID>()
    @State private var dropTargeted = false

    var filtered: [LocalPlayer.Item] {
        guard !search.isEmpty else { return player.queue }
        return player.queue.filter { "\($0.title) \($0.artist) \($0.album)".localizedCaseInsensitiveContains(search) }
    }

    var body: some View {
        VStack(spacing: 0) {
            if player.queue.isEmpty {
                VStack(spacing: 14) {
                    Image(systemName: "square.and.arrow.down.on.square").font(.system(size: 44, weight: .light))
                    Text("Drop music files or folders here").font(.title2.bold())
                    Text("MP3, AAC/M4A, ALAC, FLAC, WAV and AIFF. Lyrics are picked up from matching .lrc files.")
                        .foregroundStyle(.secondary)
                    HStack {
                        Button("Add Files…") { player.openPanel(directories: false) }
                        Button("Add Folder…") { player.openPanel(directories: true) }
                    }
                }
                .frame(maxWidth: .infinity, maxHeight: .infinity)
            } else {
                Table(filtered, selection: $selection) {
                    TableColumn("") { item in
                        if item.id == player.current?.id {
                            Image(systemName: player.isPlaying ? "speaker.wave.2.fill" : "speaker.fill")
                                .foregroundStyle(center.palette.primaryColor)
                        }
                    }.width(22)
                    TableColumn("Title", value: \.title)
                    TableColumn("Artist", value: \.artist)
                    TableColumn("Album", value: \.album)
                    TableColumn("Time") { Text(formatTime($0.duration)).monospacedDigit().foregroundStyle(.secondary) }.width(60)
                }
                .contextMenu(forSelectionType: UUID.self) { ids in
                    Button("Play") { play(ids.first) }
                    Button("Remove from Library") { player.remove(ids: ids) }
                } primaryAction: { ids in
                    play(ids.first)
                }
            }
        }
        .overlay(dropTargeted ? RoundedRectangle(cornerRadius: 12).stroke(center.palette.primaryColor, lineWidth: 3).padding(6) : nil)
        .onDrop(of: [.fileURL], isTargeted: $dropTargeted) { providers in
            for p in providers {
                _ = p.loadObject(ofClass: URL.self) { url, _ in
                    if let url { DispatchQueue.main.async { player.add(urls: [url]) } }
                }
            }
            return true
        }
        .searchable(text: $search, placement: .toolbar)
        .toolbar {
            ToolbarItemGroup {
                Button { player.openPanel(directories: false) } label: { Label("Add Files", systemImage: "plus") }
                Button { player.openPanel(directories: true) } label: { Label("Add Folder", systemImage: "folder.badge.plus") }
                Button { player.remove(ids: selection) } label: { Label("Remove", systemImage: "minus") }.disabled(selection.isEmpty)
            }
        }
        .navigationTitle("Library")
    }

    private func play(_ id: UUID?) {
        guard let id, let i = player.queue.firstIndex(where: { $0.id == id }) else { return }
        player.play(index: i)
    }
}

/// Horizontally scrolling chips for picking a visualizer mode.
