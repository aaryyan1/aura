import SwiftUI

struct GlowSettingsView: View {
    @EnvironmentObject var settings: AppSettings
    @EnvironmentObject var center: NowPlayingCenter

    var body: some View {
        Form {
            Section {
                Toggle("Screen-edge glow", isOn: $settings.rimEnabled)
                Toggle("Only while music is playing", isOn: $settings.rimOnlyWhenPlaying)
                Toggle("Show on all displays", isOn: $settings.rimAllScreens)
            } header: { Text("Rim Glow") }

            Section("Style") {
                LazyVGrid(columns: [GridItem(.adaptive(minimum: 110), spacing: 10)], spacing: 10) {
                    ForEach(RimStyle.allCases) { style in
                        Button { settings.rimStyle = style } label: {
                            VStack(spacing: 6) {
                                Image(systemName: style.symbol).font(.title2)
                                Text(style.name).font(.callout.weight(.medium))
                            }
                            .frame(maxWidth: .infinity, minHeight: 64)
                            .background(RoundedRectangle(cornerRadius: 12)
                                .fill(settings.rimStyle == style ? AnyShapeStyle(LinearGradient(colors: center.palette.colors, startPoint: .topLeading, endPoint: .bottomTrailing).opacity(0.55)) : AnyShapeStyle(.white.opacity(0.06))))
                            .overlay(RoundedRectangle(cornerRadius: 12).strokeBorder(.white.opacity(settings.rimStyle == style ? 0.5 : 0.1)))
                        }
                        .buttonStyle(.plain)
                    }
                }
                .padding(.vertical, 4)
                LabeledSlider(title: "Thickness", value: $settings.rimThickness, range: 10...200, format: "%.0f pt")
                LabeledSlider(title: "Brightness", value: $settings.rimIntensity, range: 0.2...1.5, format: "%.0f%%", scale: 100)
                LabeledSlider(title: "Glow speed", value: $settings.rimSpeed, range: 0.1...3, format: "%.1f×")
            }

            Section("Colors") {
                Picker("Color source", selection: $settings.colorMode) {
                    ForEach(ColorMode.allCases) { Text($0.name).tag($0) }
                }
                .pickerStyle(.segmented)
                if settings.colorMode == .custom {
                    ColorPicker("Color 1", selection: $settings.customColor1, supportsOpacity: false)
                    ColorPicker("Color 2", selection: $settings.customColor2, supportsOpacity: false)
                    ColorPicker("Color 3", selection: $settings.customColor3, supportsOpacity: false)
                } else if settings.colorMode == .artwork {
                    HStack {
                        Text("From current artwork")
                        Spacer()
                        ForEach(0..<3) { i in
                            Circle().fill(center.palette.colors[i]).frame(width: 22, height: 22)
                                .shadow(color: center.palette.colors[i], radius: 6)
                        }
                    }
                }
            }

            Section {
                Toggle("React to system audio", isOn: $settings.audioReactive)
                LabeledSlider(title: "Sensitivity", value: $settings.sensitivity, range: 0.3...2.5, format: "%.1f×")
                AudioMeter()
            } header: { Text("Audio") } footer: {
                Text("Aura listens to what your Mac is playing (macOS will ask for System Audio Recording permission once). Music played in Aura's own Library is analyzed directly.")
            }

            Section("Artwork Effects") {
                Toggle("3D tilt that follows the mouse", isOn: $settings.artTilt)
                Toggle("Slow zoom and drift (Ken Burns)", isOn: $settings.artKenBurns)
                Toggle("Mirrored reflection", isOn: $settings.artReflection)
                Toggle("Vinyl record slides out while playing", isOn: $settings.artVinyl)
                Toggle("3D star dust with beat bursts", isOn: $settings.starDust)
            }

            Section("Visualizer") {
                Picker("Mode", selection: $settings.visualizerMode) {
                    ForEach(VisualizerMode.allCases) { Text($0.name).tag($0) }
                }
                LabeledSlider(title: "Visualizer speed", value: $settings.vizSpeed, range: 0.2...2.5, format: "%.1f×")
                Picker("Lyrics over visuals", selection: $settings.stageLyricsStyle) {
                    ForEach(StageLyricsStyle.allCases) { Label($0.name, systemImage: $0.symbol).tag($0) }
                }
                Picker("Lyrics font", selection: $settings.lyricsFont) {
                    ForEach(LyricsFont.allCases) { Text($0.name).font($0.font(size: 13, weight: .semibold)).tag($0) }
                }
                LabeledSlider(title: "Lyrics size", value: $settings.stageLyricsScale, range: 0.7...1.5, format: "%.1f×")
                Toggle("Animated background behind Now Playing", isOn: $settings.backgroundVisuals)
                Button("Launch Full-Screen Visualizer") { VisualizerWindowController.shared.show() }
            }
        }
        .formStyle(.grouped)
        .navigationTitle("Glow & Colors")
    }
}

struct LabeledSlider: View {
    let title: String
    @Binding var value: Double
    let range: ClosedRange<Double>
    let format: String
    var scale: Double = 1

    var body: some View {
        HStack {
            Text(title).frame(width: 90, alignment: .leading)
            Slider(value: $value, in: range)
            Text(String(format: format, value * scale)).monospacedDigit().frame(width: 60, alignment: .trailing).foregroundStyle(.secondary)
        }
    }
}

struct AudioMeter: View {
    @EnvironmentObject var center: NowPlayingCenter
    var body: some View {
        LiveTimeline { _ in
            let lv = AudioAnalyzer.shared.snapshot()
            VStack(alignment: .leading, spacing: 6) {
                HStack(alignment: .bottom, spacing: 2) {
                    ForEach(0..<AudioLevels.bandCount, id: \.self) { i in
                        RoundedRectangle(cornerRadius: 1.5)
                            .fill(LinearGradient(colors: [center.palette.primaryColor, center.palette.secondaryColor], startPoint: .bottom, endPoint: .top))
                            .frame(height: max(2, CGFloat(lv.bands[i]) * 50))
                    }
                }
                .frame(height: 50, alignment: .bottom)
                Text(lv.isLive ? "Live audio" : "No audio signal — using a gentle simulated pulse")
                    .font(.caption).foregroundStyle(.secondary)
            }
        }
    }
}

struct SourcesSettingsView: View {
    @EnvironmentObject var settings: AppSettings
    @EnvironmentObject var center: NowPlayingCenter

    var body: some View {
        Form {
            Section {
                HStack {
                    Text("Now playing from")
                    Spacer()
                    Text(center.source.map { s in center.sourceDetail.isEmpty ? s.rawValue : "\(s.rawValue) (\(center.sourceDetail))" } ?? "—")
                        .foregroundStyle(.secondary)
                }
                if let hint = center.hint {
                    Label(hint, systemImage: "exclamationmark.triangle").foregroundStyle(.orange)
                }
            } header: { Text("Status") }

            Section {
                Toggle("Apple Music", isOn: $settings.srcAppleMusic)
                Toggle("Spotify", isOn: $settings.srcSpotify)
            } header: { Text("Apps") } footer: {
                Text("The first time, macOS asks to let Aura control each app. You can change this in System Settings › Privacy & Security › Automation.")
            }

            Section {
                Toggle("YouTube Music in a browser", isOn: $settings.srcYouTubeBrowser)
                Toggle("YouTube videos in a browser", isOn: $settings.srcYouTubeVideo)
                Toggle("Play the music video in Aura", isOn: $settings.musicVideo)
                    .onChange(of: settings.musicVideo) { _, _ in MusicVideo.shared.trackChanged() }
                Toggle("Colours follow the video", isOn: $settings.videoColors)
                    .onChange(of: settings.videoColors) { _, on in if !on { NowPlayingCenter.shared.setLivePalette(nil) } }
                VStack(alignment: .leading, spacing: 4) {
                    Text("Works with Safari, Chrome, Arc, Brave, Edge and Vivaldi. For YouTube videos, artist and song are read from the video title (\"Artist - Song (Official Video)\"). For artwork, timing, lyrics sync and controls, turn on JavaScript from Apple Events:")
                    Text("• Chrome / Brave / Edge / Arc: View › Developer › Allow JavaScript from Apple Events")
                    Text("• Safari: Settings › Advanced › Show features for web developers, then Develop › Allow JavaScript from Apple Events")
                }
                .font(.callout).foregroundStyle(.secondary)

                Toggle("YouTube Music desktop app", isOn: $settings.srcYouTubeDesktop)
                HStack {
                    Text("API port")
                    TextField("", value: $settings.ytDesktopPort, format: .number.grouping(.never)).frame(width: 80)
                    Spacer()
                    Text("Token")
                    SecureField("optional", text: $settings.ytDesktopToken).frame(width: 220)
                }
                Text("For the open-source YouTube Music desktop app (th-ch): enable Plugins › API Server. Set its authorization to “No authorization”, or paste an access token here.")
                    .font(.callout).foregroundStyle(.secondary)
            } header: { Text("YouTube Music") }

            Section("Lyrics") {
                Toggle("Floating desktop lyrics", isOn: $settings.floatingLyrics)
                Picker("Position", selection: $settings.floatingLyricsPosition) {
                    ForEach(LyricsPosition.allCases) { Text($0.name).tag($0) }
                }
                .pickerStyle(.segmented)
                LabeledSlider(title: "Text size", value: $settings.floatingLyricsSize, range: 18...60, format: "%.0f pt")
                Picker("Timing", selection: $settings.lyricsTiming) {
                    ForEach(LyricsTimingMode.allCases) { Text($0.name).tag($0) }
                }
                .pickerStyle(.segmented)
                Toggle("Auto-sync lyrics to the singer's voice", isOn: $settings.lyricsAutoSync)
                Text("Aura listens to the vocals (on this Mac, nothing is recorded) to line each song's lyrics up, and remembers it. Fine-tune any song with − / + next to the lyrics; that's remembered too.")
                    .font(.callout).foregroundStyle(.secondary)
                Text("Synced lyrics come from LRCLIB (lrclib.net), or from an .lrc file next to a local song.")
                    .font(.callout).foregroundStyle(.secondary)
            }
        }
        .formStyle(.grouped)
        .navigationTitle("Sources & Lyrics")
    }
}

struct MenuBarView: View {
    @EnvironmentObject var center: NowPlayingCenter
    @EnvironmentObject var settings: AppSettings
    @Environment(\.openWindow) private var openWindow

    var body: some View {
        VStack(alignment: .leading, spacing: 14) {
            HStack(spacing: 12) {
                PulsingArtwork(size: 64, cornerRadius: 10)
                VStack(alignment: .leading, spacing: 3) {
                    Text(center.track?.title ?? "Nothing playing").font(.headline).lineLimit(1)
                    Text(center.track?.artist ?? "Aura").font(.subheadline).foregroundStyle(.secondary).lineLimit(1)
                    if let s = center.source { Text(s.rawValue).font(.caption2).foregroundStyle(.tertiary) }
                }
            }
            if center.track != nil {
                ProgressBar()
                TransportControls(big: false).frame(maxWidth: .infinity)
            }
            Divider()
            Toggle("Screen glow", isOn: $settings.rimEnabled)
            Picker("Style", selection: $settings.rimStyle) {
                ForEach(RimStyle.allCases) { Label($0.name, systemImage: $0.symbol).tag($0) }
            }
            Toggle("Floating lyrics", isOn: $settings.floatingLyrics)
            Divider()
            HStack {
                Button("Open Aura") {
                    openWindow(id: "main")
                    NSApp.activate(ignoringOtherApps: true)
                }
                Button("Visualizer") { VisualizerWindowController.shared.show() }
                Spacer()
                Button("Quit") { NSApp.terminate(nil) }
            }
        }
        .padding(16)
        .frame(width: 320)
    }
}
