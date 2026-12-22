import AppKit
import MetalKit
import SwiftUI
import Combine

/// A borderless, click-through window floating over everything on one screen.
final class OverlayPanel: NSPanel {
    init(frame: NSRect, level: NSWindow.Level) {
        super.init(contentRect: frame, styleMask: [.borderless, .nonactivatingPanel], backing: .buffered, defer: false)
        isOpaque = false
        backgroundColor = .clear
        hasShadow = false
        ignoresMouseEvents = true
        self.level = level
        collectionBehavior = [.canJoinAllSpaces, .stationary, .fullScreenAuxiliary, .ignoresCycle]
        isReleasedWhenClosed = false
    }
    override var canBecomeKey: Bool { false }
    override var canBecomeMain: Bool { false }
    // Keep the exact screen frame (AppKit would otherwise shrink it to avoid the menu bar).
    override func constrainFrameRect(_ frameRect: NSRect, to screen: NSScreen?) -> NSRect { frameRect }
}

extension NSScreen {
    var displayID: CGDirectDisplayID {
        (deviceDescription[NSDeviceDescriptionKey("NSScreenNumber")] as? NSNumber)?.uint32Value ?? 0
    }
    var isBuiltIn: Bool { CGDisplayIsBuiltin(displayID) != 0 }
    var notchSize: CGSize {
        guard safeAreaInsets.top > 0, let l = auxiliaryTopLeftArea, let r = auxiliaryTopRightArea else { return .zero }
        return CGSize(width: frame.width - l.width - r.width, height: safeAreaInsets.top)
    }
}

/// Puts the glowing rim on every screen (or just the main one) and keeps it in sync with settings.
final class RimOverlayController {
    private var panels: [(OverlayPanel, ShaderRenderer)] = []
    private var cancellables = Set<AnyCancellable>()
    private var lastConfig = ""

    func start() {
        refresh()
        NotificationCenter.default.addObserver(forName: NSApplication.didChangeScreenParametersNotification, object: nil, queue: .main) { [weak self] _ in
            self?.lastConfig = ""
            self?.refresh()
        }
        AppSettings.shared.objectWillChange
            .receive(on: DispatchQueue.main)
            .sink { [weak self] _ in self?.refresh() }
            .store(in: &cancellables)
    }

    func refresh() {
        let s = AppSettings.shared
        let config = "\(s.rimEnabled)-\(s.rimAllScreens)-\(NSScreen.screens.count)"
        guard config != lastConfig else { return }
        lastConfig = config
        for (p, _) in panels { p.orderOut(nil); p.close() }
        panels = []
        guard s.rimEnabled, ProcessInfo.processInfo.environment["AURA_NO_RIM"] == nil else { return }
        let screens = s.rimAllScreens ? NSScreen.screens : [NSScreen.main].compactMap { $0 }
        for screen in screens {
            let notch = screen.notchSize
            let renderer = ShaderRenderer(kind: .rim(notchWidth: notch.width, notchHeight: notch.height,
                                                     cornerRadius: screen.isBuiltIn ? 12 : 0))
            let panel = OverlayPanel(frame: screen.frame, level: .screenSaver)
            let view = makeMetalView(renderer: renderer, transparent: true)
            view.frame = NSRect(origin: .zero, size: screen.frame.size)
            view.autoresizingMask = [.width, .height]
            panel.contentView = view
            view.layer?.isOpaque = false
            panel.setFrame(screen.frame, display: true)
            panel.orderFrontRegardless()
            panels.append((panel, renderer))
        }
    }
}

/// Karaoke-style lyrics floating over the desktop.
final class LyricsOverlayController {
    private var panel: OverlayPanel?
    private var cancellables = Set<AnyCancellable>()

    func start() {
        refresh()
        AppSettings.shared.objectWillChange
            .receive(on: DispatchQueue.main)
            .sink { [weak self] _ in DispatchQueue.main.async { self?.refresh() } }
            .store(in: &cancellables)
        NotificationCenter.default.addObserver(forName: NSApplication.didChangeScreenParametersNotification, object: nil, queue: .main) { [weak self] _ in
            self?.position()
        }
    }

    private func refresh() {
        let s = AppSettings.shared
        if s.floatingLyrics {
            if panel == nil {
                let p = OverlayPanel(frame: .zero, level: .statusBar)
                let host = NSHostingView(rootView: FloatingLyricsView()
                    .environmentObject(NowPlayingCenter.shared)
                    .environmentObject(AppSettings.shared)
                    .tracksWindowVisibility())
                host.sizingOptions = []   // fixed-size panel: don't re-measure the content every frame
                p.contentView = host
                panel = p
            }
            position()
            panel?.orderFrontRegardless()
        } else {
            panel?.orderOut(nil)
            panel = nil
        }
    }

    private func position() {
        guard let panel, let screen = NSScreen.main else { return }
        let s = AppSettings.shared
        let vf = screen.visibleFrame
        let h: CGFloat = s.floatingLyricsSize * 4.2
        let w = min(vf.width - 80, 1400)
        let y = s.floatingLyricsPosition == .bottom ? vf.minY + 40 : vf.maxY - h - 30
        panel.setFrame(NSRect(x: vf.midX - w / 2, y: y, width: w, height: h), display: true)
    }
}

/// Full-screen visualizer: a borderless window that covers the screen on the desktop you're on.
/// It doesn't create its own full-screen Space (macOS slides away from those whenever focus shifts), it can sit
/// on top of another app's full-screen Space, and it belongs to that one desktop only, so swiping between
/// desktops leaves it behind instead of dragging it along. Menu bar and Dock hide while it's in front.
final class VisualizerWindowController: NSObject, NSWindowDelegate {
    static let shared = VisualizerWindowController()
    private var window: VisualizerWindow?
    private var closing = false

    var isShown: Bool { window != nil && !closing }

    func toggle() { isShown ? close() : show() }

    func show() {
        if let w = window, !closing { w.makeKeyAndOrderFront(nil); return }
        if let old = window { teardown(old) }
        guard let screen = NSApp.keyWindow?.screen ?? NSScreen.main else { return }
        let w = VisualizerWindow(contentRect: screen.frame, styleMask: [.borderless], backing: .buffered, defer: false)
        w.level = .normal
        // Stays on the desktop where it opened; allowed over another app's full-screen Space.
        w.collectionBehavior = [.managed, .fullScreenAuxiliary, .fullScreenDisallowsTiling]
        w.isReleasedWhenClosed = false
        w.backgroundColor = .black
        w.isOpaque = true
        w.hasShadow = false
        w.acceptsMouseMovedEvents = true
        w.delegate = self
        let host = NSHostingView(rootView: FullscreenVisualizerView(onClose: { [weak self] in self?.close() })
            .environmentObject(NowPlayingCenter.shared)
            .environmentObject(AppSettings.shared)
            .tracksWindowVisibility())
        host.sizingOptions = []   // the window is the screen; never re-measure the content each frame
        w.contentView = host
        w.setFrame(screen.frame, display: false)
        w.alphaValue = 0
        closing = false
        window = w
        NSApp.activate(ignoringOtherApps: true)
        w.makeKeyAndOrderFront(nil)
        NSAnimationContext.runAnimationGroup { ctx in
            ctx.duration = 0.35
            w.animator().alphaValue = 1
        }
        IdleTracker.shared.hidesCursor = true
        IdleTracker.shared.poke(for: 4)   // a moment to see the controls when it opens
    }

    /// Fades out and closes. Safe to call at any moment, any number of times.
    func close() {
        guard let w = window, !closing else { return }
        closing = true
        restoreChrome()
        NSAnimationContext.runAnimationGroup({ ctx in
            ctx.duration = 0.25
            w.animator().alphaValue = 0
        }, completionHandler: { [weak self] in
            guard let self, self.window === w, self.closing else { return }
            self.teardown(w)
        })
    }

    private func teardown(_ w: VisualizerWindow) {
        if window === w { window = nil }
        closing = false
        IdleTracker.shared.hidesCursor = false
        NSCursor.unhide()
        restoreChrome()
        w.delegate = nil
        w.orderOut(nil)
        // Release the SwiftUI content on the next turn, never inside a click handler.
        DispatchQueue.main.async { w.contentView = nil }
    }

    // Hide menu bar and Dock only while the visualizer is the window in front.
    private func hideChrome() {
        guard NSApp.isActive else { return }
        NSApp.presentationOptions = [.hideDock, .hideMenuBar]
    }
    private func restoreChrome() {
        if !NSApp.presentationOptions.isEmpty { NSApp.presentationOptions = [] }
    }

    func windowDidBecomeKey(_ notification: Notification) {
        guard !closing else { return }
        hideChrome()
        IdleTracker.shared.hidesCursor = true
        IdleTracker.shared.poke()
    }
    func windowDidResignKey(_ notification: Notification) {
        restoreChrome()
        IdleTracker.shared.hidesCursor = false
    }
    func windowDidChangeScreen(_ notification: Notification) {
        if let w = window, let screen = w.screen { w.setFrame(screen.frame, display: true) }
    }
}

final class VisualizerWindow: NSWindow {
    override var canBecomeKey: Bool { true }
    override var canBecomeMain: Bool { true }
    override func constrainFrameRect(_ frameRect: NSRect, to screen: NSScreen?) -> NSRect { frameRect }
    override func cancelOperation(_ sender: Any?) { VisualizerWindowController.shared.close() }
}
