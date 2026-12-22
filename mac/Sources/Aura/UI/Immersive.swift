import SwiftUI
import AppKit
import CoreAudio
import AudioToolbox

/// Tracks whether the user is "around": any mouse movement, click, scroll or key wakes the controls,
/// and they fade away after a short idle period. Open popovers and hovering the controls keep them up.
final class IdleTracker: ObservableObject {
    static let shared = IdleTracker()
    @Published private(set) var active = true
    /// Hide the cursor too when idle (only while the full-screen visualizer is in front).
    var hidesCursor = false
    var hovering = false { didSet { if hovering != oldValue { poke() } } }
    private(set) var holds = 0
    private(set) var lastPokeReason = ""
    private var timer: DispatchWorkItem?
    private var monitor: Any?
    private let delay: Double = 2.4
    /// Earliest moment the controls may hide; a longer grace (e.g. on open) is never cut short by a later poke.
    private var hideAt: Date = .distantPast

    private init() {
        monitor = NSEvent.addLocalMonitorForEvents(matching: [.mouseMoved, .leftMouseDown, .rightMouseDown, .scrollWheel, .leftMouseDragged]) { [weak self] e in
            self?.lastPokeReason = "event \(e.type.rawValue) at \(Date().timeIntervalSince1970)"
            self?.poke()
            return e
        }
    }

    /// Keeps the controls visible while `on` (e.g. a popover is open).
    func hold(_ on: Bool) {
        holds = max(0, holds + (on ? 1 : -1))
        poke()
    }

    func poke(for seconds: Double? = nil) {
        if !active { withAnimation(.smooth(duration: 0.35)) { active = true } }
        hideAt = max(hideAt, Date().addingTimeInterval(seconds ?? delay))
        timer?.cancel()
        guard holds == 0, !hovering else { return }
        let t = DispatchWorkItem { [weak self] in
            guard let self, self.holds == 0, !self.hovering else { return }
            withAnimation(.smooth(duration: 0.9)) { self.active = false }
            if self.hidesCursor { NSCursor.setHiddenUntilMouseMoves(true) }
        }
        timer = t
        DispatchQueue.main.asyncAfter(deadline: .now() + max(0.1, hideAt.timeIntervalSinceNow), execute: t)
    }
}

/// A small glass toast confirming a keyboard action ("Paused", "Galaxy", "Volume 60%", …).
final class HUDCenter: ObservableObject {
    static let shared = HUDCenter()
    struct Message: Equatable {
        /// Messages with the same group update in place (volume, seeking) instead of popping in again.
        let id: String
        let symbol: String
        let text: String
        /// 0…1 shows a level bar under the text.
        var level: Double? = nil
    }
    @Published private(set) var message: Message?
    private var clear: DispatchWorkItem?

    func show(_ symbol: String, _ text: String, level: Double? = nil, group: String? = nil, hold: Double = 1.3) {
        let m = Message(id: group ?? UUID().uuidString, symbol: symbol, text: text, level: level.map { min(1, max(0, $0)) })
        if let cur = message, cur.id == m.id {
            withAnimation(.smooth(duration: 0.12)) { message = m }
        } else {
            withAnimation(.spring(response: 0.32, dampingFraction: 0.78)) { message = m }
        }
        clear?.cancel()
        let c = DispatchWorkItem { [weak self] in withAnimation(.smooth(duration: 0.5)) { self?.message = nil } }
        clear = c
        DispatchQueue.main.asyncAfter(deadline: .now() + hold, execute: c)
    }
}

struct HUDView: View {
    @ObservedObject var hud = HUDCenter.shared

    var body: some View {
        ZStack {
            if let m = hud.message {
                VStack(spacing: 10) {
                    HStack(spacing: 12) {
                        Image(systemName: m.symbol).font(.system(size: 20, weight: .semibold))
                            .contentTransition(.symbolEffect(.replace))
                            .frame(width: 26)
                        Text(m.text).font(.system(size: 17, weight: .semibold, design: .rounded))
                            .monospacedDigit()
                            .contentTransition(.numericText())
                    }
                    if let level = m.level {
                        GeometryReader { g in
                            ZStack(alignment: .leading) {
                                Capsule().fill(.white.opacity(0.18))
                                Capsule().fill(.white).frame(width: max(6, g.size.width * level))
                            }
                        }
                        .frame(width: 200, height: 6)
                    }
                }
                .foregroundStyle(.white)
                .padding(.horizontal, 22).padding(.vertical, 14)
                .background(.ultraThinMaterial, in: RoundedRectangle(cornerRadius: 26, style: .continuous))
                .overlay(RoundedRectangle(cornerRadius: 26, style: .continuous).strokeBorder(.white.opacity(0.14)))
                .shadow(color: .black.opacity(0.35), radius: 20, y: 8)
                .id(m.id)
                .transition(.asymmetric(insertion: .scale(scale: 0.85).combined(with: .opacity),
                                        removal: .scale(scale: 1.05).combined(with: .opacity)))
            }
        }
        .environment(\.colorScheme, .dark)
        .allowsHitTesting(false)
    }
}

/// The Mac's output volume — the same one the keyboard's volume keys change, so it works for any player.
enum SystemVolume {
    private static func outputDevice() -> AudioDeviceID? {
        var id = AudioDeviceID(0)
        var size = UInt32(MemoryLayout<AudioDeviceID>.size)
        var addr = AudioObjectPropertyAddress(mSelector: kAudioHardwarePropertyDefaultOutputDevice,
                                              mScope: kAudioObjectPropertyScopeGlobal, mElement: kAudioObjectPropertyElementMain)
        let st = AudioObjectGetPropertyData(AudioObjectID(kAudioObjectSystemObject), &addr, 0, nil, &size, &id)
        return st == noErr && id != 0 ? id : nil
    }

    private static func address(_ sel: AudioObjectPropertySelector, _ element: UInt32 = kAudioObjectPropertyElementMain) -> AudioObjectPropertyAddress {
        AudioObjectPropertyAddress(mSelector: sel, mScope: kAudioDevicePropertyScopeOutput, mElement: element)
    }

    /// 0…1, or nil if the current output (e.g. some HDMI displays) has no adjustable volume.
    static var volume: Float? {
        guard let dev = outputDevice() else { return nil }
        var addr = address(kAudioHardwareServiceDeviceProperty_VirtualMainVolume)
        var v = Float32(0)
        var size = UInt32(MemoryLayout<Float32>.size)
        if AudioObjectHasProperty(dev, &addr), AudioObjectGetPropertyData(dev, &addr, 0, nil, &size, &v) == noErr { return v }
        // Fall back to the left channel.
        addr = address(kAudioDevicePropertyVolumeScalar, 1)
        if AudioObjectHasProperty(dev, &addr), AudioObjectGetPropertyData(dev, &addr, 0, nil, &size, &v) == noErr { return v }
        return nil
    }

    @discardableResult
    static func set(_ value: Float) -> Bool {
        guard let dev = outputDevice() else { return false }
        var v = Float32(min(1, max(0, value)))
        let size = UInt32(MemoryLayout<Float32>.size)
        var addr = address(kAudioHardwareServiceDeviceProperty_VirtualMainVolume)
        var ok = false
        if AudioObjectHasProperty(dev, &addr) {
            ok = AudioObjectSetPropertyData(dev, &addr, 0, nil, size, &v) == noErr
        }
        if !ok {
            for ch: UInt32 in [1, 2] {
                var a = address(kAudioDevicePropertyVolumeScalar, ch)
                if AudioObjectHasProperty(dev, &a), AudioObjectSetPropertyData(dev, &a, 0, nil, size, &v) == noErr { ok = true }
            }
        }
        if ok { setMuted(v <= 0.001) }
        return ok
    }

    private static func setMuted(_ muted: Bool) {
        guard let dev = outputDevice() else { return }
        var addr = address(kAudioDevicePropertyMute)
        var flag: UInt32 = muted ? 1 : 0
        if AudioObjectHasProperty(dev, &addr) {
            AudioObjectSetPropertyData(dev, &addr, 0, nil, UInt32(MemoryLayout<UInt32>.size), &flag)
        }
    }
}

/// Keyboard shortcuts for listening. Full screen and the Now Playing / Visualizer pages get the whole
/// listening set; elsewhere (Library, Settings) only Space, so arrows keep working in lists and fields.
enum PlaybackKeys {
    private static var monitor: Any?
    /// Set by the Now Playing and Visualizer pages while they are on screen.
    static var arrowsInMainWindow = false

    // ← / → : tap skips a track, hold seeks.
    private static var arrowKey: UInt16?
    private static var holdTimer: DispatchWorkItem?
    private static var seekTimer: Timer?
    private static var seeking = false
    private static var seekTarget: Double = 0
    private static var seekStarted = Date()
    private static var lastSeekSent = Date.distantPast
    private static let holdDelay = 0.32

    static func install() {
        guard monitor == nil else { return }
        monitor = NSEvent.addLocalMonitorForEvents(matching: [.keyDown, .keyUp]) { e in handle(e) ? nil : e }
        NotificationCenter.default.addObserver(forName: NSApplication.didResignActiveNotification, object: nil, queue: .main) { _ in
            endArrow(cancelled: true)
        }
    }

    private static func handle(_ e: NSEvent) -> Bool {
        guard let win = e.window else { return false }
        // Never steal keys from text entry.
        if let tv = win.firstResponder as? NSTextView, tv.isEditable { return false }
        let mods = e.modifierFlags.intersection([.command, .option, .control])
        guard mods.isEmpty else { return false }
        let full = win is VisualizerWindow
        let listening = full || (arrowsInMainWindow && win.isMainWindow)

        if e.type == .keyUp {
            if (e.keyCode == 123 || e.keyCode == 124), arrowKey == e.keyCode { endArrow(cancelled: false); return true }
            return false
        }

        let center = NowPlayingCenter.shared
        let s = AppSettings.shared
        let hud = HUDCenter.shared
        let shift = e.modifierFlags.contains(.shift)

        if e.keyCode == 49 { // space
            guard !e.isARepeat else { return true }
            let willPlay = !center.isPlaying
            center.playPause()
            hud.show(willPlay ? "play.fill" : "pause.fill", willPlay ? "Play" : "Paused")
            return true
        }
        guard listening else { return false }
        if full { IdleTracker.shared.poke() }

        switch e.keyCode {
        case 126, 125:                                                             // ↑ ↓ volume (repeats while held)
            stepVolume(up: e.keyCode == 126, fine: shift)
            return true
        case 123, 124:                                                             // ← →
            if e.isARepeat { return true }                                         // holding is timed by us, not key repeat
            if shift {
                // ⇧ + arrow: jump 10 seconds.
                let d: Double = e.keyCode == 124 ? 10 : -10
                center.seek(to: clampSeek(center.position + d))
                hud.show(d > 0 ? "goforward.10" : "gobackward.10", d > 0 ? "+10s" : "−10s")
                return true
            }
            beginArrow(e.keyCode)
            return true
        default: break
        }
        guard full else { return false }

        let modes = VisualizerMode.allCases
        let i = modes.firstIndex(of: s.visualizerMode) ?? 0
        switch e.keyCode {
        case 53: VisualizerWindowController.shared.close()                        // esc
        case 3 where !shift: VisualizerWindowController.shared.close()            // F
        case 9:                                                                    // V / ⇧V
            let m = modes[(i + (shift ? modes.count - 1 : 1)) % modes.count]
            s.visualizerMode = m
            hud.show(m.symbol, m.name)
        case 37:                                                                   // L
            let styles = StageLyricsStyle.allCases
            let k = styles.firstIndex(of: s.stageLyricsStyle) ?? 0
            let n = styles[(k + 1) % styles.count]
            s.stageLyricsStyle = n
            hud.show(n.symbol, "Lyrics: \(n.name)")
        case 27, 24:                                                               // - +
            let up = e.keyCode == 24
            s.vizSpeed = min(2.5, max(0.2, s.vizSpeed + (up ? 0.1 : -0.1)))
            hud.show(up ? "hare.fill" : "tortoise.fill", String(format: "Speed %.1f×", s.vizSpeed))
        case 13:                                                                   // W
            s.lyricsTiming = s.lyricsTiming == .word ? .line : .word
            hud.show(s.lyricsTiming == .word ? "textformat.abc" : "text.alignleft", "Lyrics: \(s.lyricsTiming.name)")
        case 33, 30:                                                               // [ ]
            LyricSync.shared.nudge(e.keyCode == 30 ? 0.1 : -0.1)
            hud.show("timer", String(format: "Lyrics sync %+.1f s (this song)", LyricSync.shared.target), group: "sync")
        case 4:                                                                    // H
            hud.show("keyboard", "Space play · ↑↓ volume · ←→ track (hold to seek) · V visual · L lyrics · W words/lines · [ ] sync · Esc exit", hold: 3.5)
        default: return false
        }
        return true
    }

    // MARK: Volume

    private static func stepVolume(up: Bool, fine: Bool) {
        let hud = HUDCenter.shared
        guard let v = SystemVolume.volume else {
            hud.show("speaker.slash.fill", "This output's volume can't be changed here", group: "volume")
            return
        }
        // Same 16 steps as the keyboard's volume keys (⇧ for quarter steps).
        let step: Float = fine ? 1.0 / 64 : 1.0 / 16
        let target = ((v + (up ? step : -step)) / step).rounded() * step
        SystemVolume.set(target)
        let now = SystemVolume.volume ?? target
        let symbol = now <= 0.001 ? "speaker.slash.fill" : now < 0.34 ? "speaker.wave.1.fill" : now < 0.67 ? "speaker.wave.2.fill" : "speaker.wave.3.fill"
        hud.show(symbol, "Volume \(Int((now * 100).rounded()))%", level: Double(now), group: "volume")
    }

    // MARK: Tap to skip, hold to seek

    private static func clampSeek(_ t: Double) -> Double {
        let d = NowPlayingCenter.shared.track?.duration ?? 0
        return max(0, d > 2 ? min(d - 1, t) : t)
    }

    private static func beginArrow(_ key: UInt16) {
        endArrow(cancelled: true)
        arrowKey = key
        let w = DispatchWorkItem { startSeeking() }
        holdTimer = w
        DispatchQueue.main.asyncAfter(deadline: .now() + holdDelay, execute: w)
    }

    private static func startSeeking() {
        guard let key = arrowKey else { return }
        let center = NowPlayingCenter.shared
        guard center.track != nil else { return }
        seeking = true
        seekTarget = center.position
        seekStarted = Date()
        lastSeekSent = .distantPast
        let dir: Double = key == 124 ? 1 : -1
        var last = Date()
        let t = Timer(timeInterval: 1.0 / 30, repeats: true) { _ in
            let now = Date()
            let dt = now.timeIntervalSince(last)
            last = now
            // Speeds up the longer you hold: 8×, then 20×, then 45× real time.
            let held = now.timeIntervalSince(seekStarted)
            let speed: Double = held < 1.5 ? 8 : held < 4 ? 20 : 45
            seekTarget = clampSeek(seekTarget + dir * speed * dt)
            if now.timeIntervalSince(lastSeekSent) > 0.2 {
                lastSeekSent = now
                NowPlayingCenter.shared.seek(to: seekTarget)
            }
            showSeek(dir)
        }
        RunLoop.main.add(t, forMode: .common)
        seekTimer = t
        showSeek(dir)
    }

    private static func showSeek(_ dir: Double) {
        let d = NowPlayingCenter.shared.track?.duration ?? 0
        let text = d > 0 ? "\(clock(seekTarget)) / \(clock(d))" : clock(seekTarget)
        HUDCenter.shared.show(dir > 0 ? "forward.fill" : "backward.fill", text, level: d > 0 ? seekTarget / d : nil, group: "seek")
    }

    private static func clock(_ t: Double) -> String {
        let s = Int(max(0, t))
        return String(format: "%d:%02d", s / 60, s % 60)
    }

    /// Key released (or focus lost). A quick tap skips; a hold finishes the seek where it got to.
    private static func endArrow(cancelled: Bool) {
        holdTimer?.cancel()
        holdTimer = nil
        seekTimer?.invalidate()
        seekTimer = nil
        guard let key = arrowKey else { return }
        arrowKey = nil
        let center = NowPlayingCenter.shared
        if seeking {
            seeking = false
            center.seek(to: seekTarget)
            showSeek(key == 124 ? 1 : -1)
        } else if !cancelled {
            if key == 124 { center.next(); HUDCenter.shared.show("forward.fill", "Next track") }
            else { center.previous(); HUDCenter.shared.show("backward.fill", "Previous track") }
        }
    }
}

// MARK: Window visibility: animations only run while someone can see them

private struct WindowVisibleKey: EnvironmentKey { static let defaultValue = true }
extension EnvironmentValues {
    /// False while the window is covered, minimised or on another Space.
    var windowVisible: Bool {
        get { self[WindowVisibleKey.self] }
        set { self[WindowVisibleKey.self] = newValue }
    }
}

private final class VisibilityProbeView: NSView {
    var onChange: ((Bool) -> Void)?
    private var token: NSObjectProtocol?

    override func viewDidMoveToWindow() {
        super.viewDidMoveToWindow()
        if let token { NotificationCenter.default.removeObserver(token) }
        token = nil
        guard let w = window else { return }
        token = NotificationCenter.default.addObserver(forName: NSWindow.didChangeOcclusionStateNotification, object: w, queue: .main) { [weak self] _ in
            self?.report()
        }
        report()
    }

    private func report() {
        guard let w = window else { return }
        let v = ShaderRenderer.ignoreOcclusion || (w.occlusionState.contains(.visible) && !w.isMiniaturized)
        DispatchQueue.main.async { self.onChange?(v) }
    }

    deinit { if let token { NotificationCenter.default.removeObserver(token) } }
}

private struct VisibilityProbe: NSViewRepresentable {
    let onChange: (Bool) -> Void
    func makeNSView(context: Context) -> VisibilityProbeView {
        let v = VisibilityProbeView()
        v.onChange = onChange
        return v
    }
    func updateNSView(_ v: VisibilityProbeView, context: Context) { v.onChange = onChange }
}

private struct TracksWindowVisibility: ViewModifier {
    @State private var visible = true
    func body(content: Content) -> some View {
        content
            .environment(\.windowVisible, visible)
            .background(VisibilityProbe { v in if v != visible { visible = v } }.frame(width: 0, height: 0))
    }
}

extension View {
    /// Put on a window's root view: every `LiveTimeline` inside pauses while the window can't be seen.
    func tracksWindowVisibility() -> some View { modifier(TracksWindowVisibility()) }
}

/// An animation timeline that stops ticking while its window is hidden.
struct LiveTimeline<Content: View>: View {
    @Environment(\.windowVisible) private var visible
    var minimumInterval: Double? = nil
    /// Stop redrawing every frame (the view keeps its identity, so nothing cross-fades).
    var paused = false
    @ViewBuilder let content: (TimelineViewDefaultContext) -> Content

    var body: some View {
        TimelineView(.animation(minimumInterval: minimumInterval, paused: !visible || paused)) { tl in content(tl) }
    }
}
