import SwiftUI
import Combine

@main
struct AuraApp: App {
    @NSApplicationDelegateAdaptor(AppDelegate.self) var appDelegate
    @ObservedObject private var center = NowPlayingCenter.shared
    @ObservedObject private var settings = AppSettings.shared

    var body: some Scene {
        Window("Aura", id: "main") {
            MainView()
                .environmentObject(center)
                .environmentObject(settings)
                .frame(minWidth: 820, minHeight: 560)
                .tracksWindowVisibility()
        }
        .windowStyle(.hiddenTitleBar)
        .defaultSize(width: 1180, height: 760)
        .commands {
            CommandMenu("Playback") {
                Button("Play / Pause") { center.playPause() }.keyboardShortcut("p", modifiers: [.command])
                Button("Next Track") { center.next() }.keyboardShortcut(.rightArrow, modifiers: [.command])
                Button("Previous Track") { center.previous() }.keyboardShortcut(.leftArrow, modifiers: [.command])
                Divider()
                Button("Open Files…") { center.localPlayer.openPanel(directories: false) }.keyboardShortcut("o")
            }
            CommandMenu("Visuals") {
                Button("Full-Screen Visualizer") { VisualizerWindowController.shared.toggle() }.keyboardShortcut("f", modifiers: [.command, .shift])
                Toggle("Screen Glow", isOn: $settings.rimEnabled).keyboardShortcut("g", modifiers: [.command, .shift])
                Toggle("Floating Lyrics", isOn: $settings.floatingLyrics).keyboardShortcut("l", modifiers: [.command, .shift])
            }
        }

        MenuBarExtra {
            MenuBarView()
                .environmentObject(center)
                .environmentObject(settings)
        } label: {
            Image(systemName: center.isPlaying ? "sparkles" : "sparkle")
        }
        .menuBarExtraStyle(.window)
    }
}

final class AppDelegate: NSObject, NSApplicationDelegate {
    private let rim = RimOverlayController()
    private let lyrics = LyricsOverlayController()
    private var cancellables = Set<AnyCancellable>()

    func applicationDidFinishLaunching(_ notification: Notification) {
        LyricsSnapshots.runIfRequested()
        DispatchQueue.main.async { PerfProbe.runIfRequested() }
        PlaybackKeys.install()
        DispatchQueue.main.async { FullscreenSelfTest.runIfRequested(); MonkeyTest.runIfRequested(); ArtworkTest.runIfRequested(); LyricsSwitchTest.runIfRequested(); KeyTest.runIfRequested(); ReferenceRenders.runIfRequested(); UICaptures.runIfRequested(); PaletteTest.runIfRequested(); SyncTest.runIfRequested(); TransitionCapture.runIfRequested(); WordDemo.runIfRequested(); YouTubeTitleTest.runIfRequested(); VideoDemo.runIfRequested() }
        _ = MetalContext.shared
        AudioAnalyzer.shared.start()
        NowPlayingCenter.shared.start()
        rim.start()
        lyrics.start()

        var tapOn = AppSettings.shared.audioReactive
        SystemAudioTap.shared.setEnabled(tapOn)
        AppSettings.shared.objectWillChange
            .receive(on: DispatchQueue.main)
            .sink { _ in
                DispatchQueue.main.async {
                    let want = AppSettings.shared.audioReactive
                    if want != tapOn { tapOn = want; SystemAudioTap.shared.setEnabled(want) }
                    LyricSync.shared.settingsChanged()
                }
            }
            .store(in: &cancellables)
    }

    func applicationShouldTerminateAfterLastWindowClosed(_ sender: NSApplication) -> Bool { false }

    func applicationWillTerminate(_ notification: Notification) {
        SystemAudioTap.shared.setEnabled(false)
    }
}
