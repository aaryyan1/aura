import SwiftUI

// MARK: - Visualizer control bar
//
// One floating glass bar: a mode gallery with live previews of your cover, a lyrics studio
// (style, font, size, timing) and a speed panel. Collapses to icons when space is tight.

struct VisualizerControlBar: View {
    var onFullscreen: (() -> Void)? = nil
    var onClose: (() -> Void)? = nil

    var body: some View {
        ViewThatFits(in: .horizontal) {
            bar(compact: false)
            bar(compact: true)
        }
        .environment(\.colorScheme, .dark)
    }

    private func bar(compact: Bool) -> some View {
        HStack(spacing: 6) {
            ModePickerButton(compact: compact)
            BarDivider()
            LyricsPickerButton(compact: compact)
            SpeedPickerButton(compact: compact)
            if onFullscreen != nil || onClose != nil { BarDivider() }
            if let onFullscreen {
                BarIconButton(symbol: "arrow.up.left.and.arrow.down.right", help: "Full screen (⇧⌘F)", action: onFullscreen)
            }
            if let onClose {
                BarIconButton(symbol: "keyboard", help: "Keyboard shortcuts (H)") {
                    HUDCenter.shared.show("keyboard", "Space play · ←→ track · ↑↓ visual · L lyrics · +− speed · Esc exit")
                }
                BarIconButton(symbol: "xmark", help: "Close (Esc)", action: onClose)
            }
        }
        .padding(6)
        .background {
            Capsule().fill(.ultraThinMaterial)
                .overlay(Capsule().fill(.black.opacity(0.25)))
                .overlay(Capsule().strokeBorder(LinearGradient(colors: [.white.opacity(0.28), .white.opacity(0.06)],
                                                               startPoint: .top, endPoint: .bottom)))
                .shadow(color: .black.opacity(0.45), radius: 24, y: 10)
        }
        .fixedSize()
    }
}

private struct BarDivider: View {
    var body: some View {
        Rectangle().fill(.white.opacity(0.12)).frame(width: 1, height: 26).padding(.horizontal, 2)
    }
}

private struct BarIconButton: View {
    let symbol: String
    let help: String
    let action: () -> Void
    @State private var hover = false
    var body: some View {
        Button(action: action) {
            Image(systemName: symbol)
                .font(.system(size: 13, weight: .semibold))
                .frame(width: 36, height: 36)
                .background(Circle().fill(.white.opacity(hover ? 0.16 : 0.07)))
        }
        .buttonStyle(.plain)
        .foregroundStyle(.white)
        .help(help)
        .onHover { h in withAnimation(.smooth(duration: 0.2)) { hover = h } }
    }
}

/// A rounded pill used for every bar button; it brightens on hover and while its panel is open.
private struct BarPill<Label: View>: View {
    let active: Bool
    let action: () -> Void
    @ViewBuilder var label: Label
    @State private var hover = false
    var body: some View {
        Button(action: action) {
            label
                .padding(.horizontal, 10)
                .frame(height: 36)
                .background(Capsule().fill(.white.opacity(active ? 0.18 : (hover ? 0.12 : 0.05))))
                .contentShape(Capsule())
        }
        .buttonStyle(.plain)
        .foregroundStyle(.white)
        .onHover { h in withAnimation(.smooth(duration: 0.2)) { hover = h } }
    }
}

// MARK: Mode gallery

private struct ModePickerButton: View {
    let compact: Bool
    @EnvironmentObject var settings: AppSettings
    @ObservedObject private var thumbs = ModeThumbnails.shared
    @State private var open = false

    var body: some View {
        HStack(spacing: 2) {
            BarIconButton(symbol: "chevron.left", help: "Previous mode (←)") { step(-1) }
            BarPill(active: open, action: { open.toggle() }) {
                HStack(spacing: 9) {
                    thumb(settings.visualizerMode)
                        .frame(width: 42, height: 26)
                        .clipShape(RoundedRectangle(cornerRadius: 6, style: .continuous))
                        .overlay(RoundedRectangle(cornerRadius: 6, style: .continuous).strokeBorder(.white.opacity(0.25)))
                    if !compact {
                        Text(settings.visualizerMode.name)
                            .font(.system(size: 13, weight: .semibold))
                            .contentTransition(.opacity)
                            .frame(minWidth: 96, alignment: .leading)
                    }
                    Image(systemName: "chevron.up.chevron.down").font(.system(size: 10, weight: .bold)).opacity(0.6)
                }
            }
            .popover(isPresented: $open, arrowEdge: .top) { ModeGallery { open = false } }
        .onChange(of: open) { _, o in IdleTracker.shared.hold(o) }
            BarIconButton(symbol: "chevron.right", help: "Next mode (→)") { step(1) }
        }
        .animation(.smooth(duration: 0.3), value: settings.visualizerMode)
        .onAppear { thumbs.refreshIfNeeded() }
    }

    @ViewBuilder private func thumb(_ m: VisualizerMode) -> some View {
        if let img = thumbs.images[m] {
            Image(nsImage: img).resizable().aspectRatio(contentMode: .fill)
        } else {
            Image(systemName: m.symbol).frame(maxWidth: .infinity, maxHeight: .infinity).background(.white.opacity(0.08))
        }
    }

    private func step(_ d: Int) {
        let all = VisualizerMode.allCases
        guard let i = all.firstIndex(of: settings.visualizerMode) else { return }
        settings.visualizerMode = all[(i + d + all.count) % all.count]
    }
}

private struct ModeGallery: View {
    var done: () -> Void
    var scrolls = true
    @EnvironmentObject var settings: AppSettings
    @EnvironmentObject var center: NowPlayingCenter
    @ObservedObject private var thumbs = ModeThumbnails.shared

    private var grid: some View {
        LazyVGrid(columns: [GridItem(.adaptive(minimum: 148), spacing: 12)], spacing: 12) {
            ForEach(VisualizerMode.allCases) { m in
                ModeCard(mode: m, image: thumbs.images[m], selected: settings.visualizerMode == m,
                         accent: center.palette.colors) {
                    settings.visualizerMode = m
                }
            }
        }
        .padding(2)
    }

    var body: some View {
        VStack(alignment: .leading, spacing: 12) {
            PanelHeader(title: "Visualizer", subtitle: "Every mode is built from the current cover")
            if scrolls {
                ScrollView { grid }.frame(maxHeight: 470)
            } else {
                grid
            }
        }
        .padding(16)
        .frame(width: 520)
        .onAppear { thumbs.refreshIfNeeded() }
        .onChange(of: center.artwork) { _, _ in thumbs.refreshIfNeeded() }
    }
}

private struct ModeCard: View {
    let mode: VisualizerMode
    let image: NSImage?
    let selected: Bool
    let accent: [Color]
    let action: () -> Void
    @State private var hover = false

    var body: some View {
        Button(action: action) {
            VStack(alignment: .leading, spacing: 7) {
                ZStack {
                    if let image {
                        Image(nsImage: image).resizable().aspectRatio(contentMode: .fill)
                    } else {
                        Rectangle().fill(.white.opacity(0.06))
                        Image(systemName: mode.symbol).font(.title2).opacity(0.6)
                    }
                }
                .frame(height: 88)
                .frame(maxWidth: .infinity)
                .clipShape(RoundedRectangle(cornerRadius: 10, style: .continuous))
                .overlay(RoundedRectangle(cornerRadius: 10, style: .continuous)
                    .strokeBorder(selected ? AnyShapeStyle(LinearGradient(colors: accent, startPoint: .topLeading, endPoint: .bottomTrailing))
                                           : AnyShapeStyle(.white.opacity(hover ? 0.3 : 0.1)), lineWidth: selected ? 2.5 : 1))
                .scaleEffect(hover ? 1.03 : 1)
                .shadow(color: .black.opacity(hover ? 0.4 : 0), radius: 10, y: 5)
                HStack(spacing: 6) {
                    Image(systemName: mode.symbol).font(.system(size: 11, weight: .semibold)).opacity(0.7)
                    Text(mode.name).font(.system(size: 12, weight: selected ? .bold : .medium))
                    Spacer(minLength: 0)
                    if selected { Image(systemName: "checkmark.circle.fill").font(.system(size: 12)) }
                }
            }
        }
        .buttonStyle(.plain)
        .onHover { h in withAnimation(.spring(response: 0.3, dampingFraction: 0.75)) { hover = h } }
    }
}

// MARK: Lyrics studio

private struct LyricsPickerButton: View {
    let compact: Bool
    @EnvironmentObject var settings: AppSettings
    @State private var open = false
    var body: some View {
        BarPill(active: open, action: { open.toggle() }) {
            HStack(spacing: 7) {
                Image(systemName: settings.stageLyricsStyle.symbol).font(.system(size: 13, weight: .semibold))
                    .frame(width: 18)
                if !compact {
                    VStack(alignment: .leading, spacing: 0) {
                        Text("Lyrics").font(.system(size: 9, weight: .semibold)).opacity(0.55)
                        Text(settings.stageLyricsStyle.name).font(.system(size: 12, weight: .semibold))
                    }
                }
            }
        }
        .help("Lyrics style, font and timing")
        .popover(isPresented: $open, arrowEdge: .top) { LyricsStudio() }
        .onChange(of: open) { _, o in IdleTracker.shared.hold(o) }
    }
}

private struct LyricsStudio: View {
    var body: some View {
        ScrollView { LyricsStudioContent() }
            .frame(width: 480)
            .frame(maxHeight: 640)
    }
}

/// This song's lyric sync: status, nudges, and back-to-auto.
private struct SyncRow: View {
    @ObservedObject private var sync = LyricSync.shared
    var body: some View {
        HStack(spacing: 8) {
            LiveTimeline(minimumInterval: 0.25) { _ in
                Text(sync.statusText).font(.system(size: 12, weight: .medium)).monospacedDigit()
            }
            .frame(minWidth: 150, alignment: .leading)
            Spacer()
            StepButton(symbol: "minus", help: "Lyrics later") { sync.nudge(-0.1) }
            StepButton(symbol: "plus", help: "Lyrics earlier") { sync.nudge(0.1) }
            if sync.status == .manual { Button("Auto") { sync.resetToAuto() }.buttonStyle(.borderless) }
        }
    }
}

private struct LyricsStudioContent: View {
    @EnvironmentObject var settings: AppSettings
    @EnvironmentObject var center: NowPlayingCenter

    var body: some View {
            VStack(alignment: .leading, spacing: 16) {
                PanelHeader(title: "Lyrics", subtitle: "How the words move over the visuals")
                LazyVGrid(columns: [GridItem(.adaptive(minimum: 140), spacing: 10)], spacing: 10) {
                    ForEach(StageLyricsStyle.allCases) { s in
                        StyleCard(style: s, selected: settings.stageLyricsStyle == s, accent: center.palette.colors) {
                            settings.stageLyricsStyle = s
                        }
                    }
                }

                SectionLabel("Font")
                LazyVGrid(columns: [GridItem(.adaptive(minimum: 98), spacing: 8)], spacing: 8) {
                    ForEach(LyricsFont.allCases) { f in
                        FontChip(font: f, selected: settings.lyricsFont == f, accent: center.palette.colors) {
                            settings.lyricsFont = f
                        }
                    }
                }

                SectionLabel("Size")
                HStack(spacing: 10) {
                    Image(systemName: "textformat.size.smaller").opacity(0.6)
                    Slider(value: $settings.stageLyricsScale, in: 0.7...1.5)
                    Image(systemName: "textformat.size.larger").opacity(0.6)
                }

                SectionLabel("Timing")
                Picker("", selection: $settings.lyricsTiming) {
                    ForEach(LyricsTimingMode.allCases) { Text($0.name).tag($0) }
                }
                .pickerStyle(.segmented)
                .labelsHidden()
                Toggle("Auto-sync to the singer's voice", isOn: $settings.lyricsAutoSync)
                    .font(.system(size: 12, weight: .medium))
                SyncRow()
                Text("Aura listens to the vocals to line the lyrics up, and remembers each song. If words still light up before you hear them, press minus; your setting is kept for this song.")
                    .font(.system(size: 11)).foregroundStyle(.secondary)
                    .fixedSize(horizontal: false, vertical: true)
            }
            .padding(16)
            .frame(width: 480)
    }
}

private struct StyleCard: View {
    let style: StageLyricsStyle
    let selected: Bool
    let accent: [Color]
    let action: () -> Void
    @State private var hover = false
    var body: some View {
        Button(action: action) {
            VStack(alignment: .leading, spacing: 8) {
                ZStack {
                    Circle().fill(selected ? AnyShapeStyle(LinearGradient(colors: accent, startPoint: .topLeading, endPoint: .bottomTrailing))
                                           : AnyShapeStyle(.white.opacity(0.08)))
                    Image(systemName: style.symbol).font(.system(size: 14, weight: .semibold))
                }
                .frame(width: 32, height: 32)
                Text(style.name).font(.system(size: 13, weight: .semibold))
                Text(style.blurb).font(.system(size: 11)).foregroundStyle(.secondary)
                    .lineLimit(2, reservesSpace: true)
                    .fixedSize(horizontal: false, vertical: true)
            }
            .padding(12)
            .frame(maxWidth: .infinity, alignment: .leading)
            .background(RoundedRectangle(cornerRadius: 12, style: .continuous).fill(.white.opacity(selected ? 0.12 : (hover ? 0.08 : 0.04))))
            .overlay(RoundedRectangle(cornerRadius: 12, style: .continuous).strokeBorder(.white.opacity(selected ? 0.45 : 0.08)))
            .scaleEffect(hover ? 1.02 : 1)
        }
        .buttonStyle(.plain)
        .onHover { h in withAnimation(.spring(response: 0.3, dampingFraction: 0.75)) { hover = h } }
    }
}

private struct FontChip: View {
    let font: LyricsFont
    let selected: Bool
    let accent: [Color]
    let action: () -> Void
    @State private var hover = false
    var body: some View {
        Button(action: action) {
            VStack(spacing: 3) {
                Text("Aa").font(font.font(size: 26))
                    .foregroundStyle(selected ? AnyShapeStyle(LinearGradient(colors: accent, startPoint: .leading, endPoint: .trailing))
                                              : AnyShapeStyle(.white))
                    .frame(height: 34)
                Text(font.name).font(.system(size: 11, weight: .semibold)).lineLimit(1)
                Text(font.mood).font(.system(size: 10)).foregroundStyle(.secondary)
            }
            .padding(.vertical, 9)
            .frame(maxWidth: .infinity)
            .background(RoundedRectangle(cornerRadius: 10, style: .continuous).fill(.white.opacity(selected ? 0.12 : (hover ? 0.08 : 0.04))))
            .overlay(RoundedRectangle(cornerRadius: 10, style: .continuous).strokeBorder(.white.opacity(selected ? 0.45 : 0.08)))
        }
        .buttonStyle(.plain)
        .onHover { h in withAnimation(.smooth(duration: 0.2)) { hover = h } }
    }
}

// MARK: Speed

private struct SpeedPickerButton: View {
    let compact: Bool
    @EnvironmentObject var settings: AppSettings
    @State private var open = false
    var body: some View {
        BarPill(active: open, action: { open.toggle() }) {
            HStack(spacing: 7) {
                Image(systemName: "gauge.with.dots.needle.50percent").font(.system(size: 13, weight: .semibold))
                if !compact {
                    Text(String(format: "%.2g×", settings.vizSpeed)).font(.system(size: 12, weight: .semibold)).monospacedDigit()
                }
            }
        }
        .help("Animation speed")
        .popover(isPresented: $open, arrowEdge: .top) { SpeedPanel() }
        .onChange(of: open) { _, o in IdleTracker.shared.hold(o) }
    }
}

private struct SpeedPanel: View {
    @EnvironmentObject var settings: AppSettings
    private let presets: [(String, Double)] = [("Dreamy", 0.4), ("Calm", 0.7), ("Normal", 1.0), ("Lively", 1.5), ("Hyper", 2.2)]

    var body: some View {
        VStack(alignment: .leading, spacing: 14) {
            PanelHeader(title: "Speed", subtitle: "How fast the visuals move")
            HStack(spacing: 6) {
                ForEach(presets, id: \.0) { p in
                    let on = abs(settings.vizSpeed - p.1) < 0.01
                    Button { withAnimation(.smooth) { settings.vizSpeed = p.1 } } label: {
                        Text(p.0).font(.system(size: 11, weight: .semibold))
                            .padding(.horizontal, 9).frame(height: 26)
                            .background(Capsule().fill(.white.opacity(on ? 0.2 : 0.06)))
                    }
                    .buttonStyle(.plain)
                }
            }
            SliderRow(title: "Visualizer", value: $settings.vizSpeed, range: 0.2...2.5)
            SliderRow(title: "Screen glow", value: $settings.rimSpeed, range: 0.2...2.5)
        }
        .padding(16)
        .frame(width: 340)
    }
}

private struct SliderRow: View {
    let title: String
    @Binding var value: Double
    let range: ClosedRange<Double>
    var body: some View {
        VStack(alignment: .leading, spacing: 4) {
            HStack {
                Text(title).font(.system(size: 12, weight: .medium))
                Spacer()
                Text(String(format: "%.2f×", value)).font(.system(size: 11)).monospacedDigit().foregroundStyle(.secondary)
            }
            Slider(value: $value, in: range)
        }
    }
}

// MARK: Shared bits

private struct PanelHeader: View {
    let title: String
    let subtitle: String
    var body: some View {
        VStack(alignment: .leading, spacing: 2) {
            Text(title).font(.system(size: 17, weight: .bold))
            Text(subtitle).font(.system(size: 12)).foregroundStyle(.secondary)
        }
    }
}

private struct SectionLabel: View {
    let text: String
    init(_ text: String) { self.text = text }
    var body: some View {
        Text(text.uppercased()).font(.system(size: 10, weight: .bold)).tracking(0.8).foregroundStyle(.secondary)
    }
}

private struct StepButton: View {
    let symbol: String
    let help: String
    let action: () -> Void
    var body: some View {
        Button(action: action) {
            Image(systemName: symbol).font(.system(size: 11, weight: .bold))
                .frame(width: 28, height: 24)
                .background(RoundedRectangle(cornerRadius: 7).fill(.white.opacity(0.08)))
        }
        .buttonStyle(.plain)
        .help(help)
    }
}

// MARK: Snapshot check

enum ControlSnapshots {
    @MainActor static func save(to dir: URL) {
        func out(_ v: some View, _ name: String, _ size: CGSize) {
            let view = v
                .environmentObject(AppSettings.shared)
                .environmentObject(NowPlayingCenter.shared)
                .environment(\.colorScheme, .dark)
                .frame(width: size.width, height: size.height)
                .background(Color(red: 0.1, green: 0.08, blue: 0.16))
            let r = ImageRenderer(content: view)
            r.scale = 2
            if let img = r.nsImage, let tiff = img.tiffRepresentation, let rep = NSBitmapImageRep(data: tiff),
               let png = rep.representation(using: .png, properties: [:]) {
                try? png.write(to: dir.appendingPathComponent(name))
            }
        }
        ModeThumbnails.shared.refreshIfNeeded()
        out(VisualizerControlBar(onFullscreen: {}), "ui_bar_wide.png", CGSize(width: 900, height: 80))
        out(VisualizerControlBar(onFullscreen: {}), "ui_bar_narrow.png", CGSize(width: 420, height: 80))
        out(LyricsStudioContent(), "ui_lyrics.png", CGSize(width: 480, height: 720))
        out(ModeGallery(done: {}, scrolls: false), "ui_modes.png", CGSize(width: 520, height: 660))
        out(SpeedPanel(), "ui_speed.png", CGSize(width: 340, height: 220))
    }
}
