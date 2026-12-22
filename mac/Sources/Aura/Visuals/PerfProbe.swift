import AppKit
import SwiftUI
import QuartzCore

/// Frame-pacing benchmark. `Aura --perf <out.txt> <secondsPerMode> <lyricStyle|-1>` plays a demo song in the
/// full-screen visualizer, visits every mode, writes frame statistics per mode and quits.
final class PerfProbe {
    static let shared = PerfProbe()
    private(set) var active = false
    private let lock = NSLock()
    private var intervals: [Double] = []
    private var gpu: [Double] = []
    private var presents: [Double] = []
    private var dropped = 0
    private var report = ""

    func frame(_ dt: Double) {
        guard active else { return }
        intervals.append(dt)
    }

    /// Called when a frame actually reaches the screen (0 means it never did).
    func presented(_ t: CFTimeInterval) {
        guard active else { return }
        lock.lock()
        if t == 0 { dropped += 1 } else { presents.append(t) }
        lock.unlock()
    }

    func gpuTime(_ ms: Double) {
        guard active else { return }
        lock.lock(); gpu.append(ms); lock.unlock()
    }

    private func flush(_ label: String) {
        lock.lock(); let g = gpu; gpu = []; let pr = presents; presents = []; let drop = dropped; dropped = 0; lock.unlock()
        // Real on-screen pacing: gaps between consecutive presented frames.
        let gaps = zip(pr.dropFirst(), pr).map { $0 - $1 }.dropFirst(5)
        let refresh = 1.0 / Double(NSScreen.main?.maximumFramesPerSecond ?? 60)
        let late = gaps.filter { $0 > refresh * 1.5 }.count
        let worstGap = (gaps.max() ?? 0) * 1000
        let iv = intervals.dropFirst(10).sorted()
        intervals = []
        guard !iv.isEmpty else { return }
        let target = 1.0 / Double(NSScreen.main?.maximumFramesPerSecond ?? 60)
        let hitches = iv.filter { $0 > target * 1.5 }.count
        let p50 = iv[iv.count / 2] * 1000, p95 = iv[Int(Double(iv.count) * 0.95)] * 1000, worst = iv.last! * 1000
        let fps = Double(iv.count) / iv.reduce(0, +)
        let gs = g.sorted()
        let gAvg = g.isEmpty ? 0 : g.reduce(0, +) / Double(g.count)
        let gP95 = gs.isEmpty ? 0 : gs[Int(Double(gs.count) * 0.95)]
        report += String(format: "%-16@ fps %5.1f  p50 %5.2f ms  p95 %5.2f ms  worst %6.1f ms  hitches %4d/%-5d  gpu avg %5.2f p95 %5.2f ms | SCREEN skips %3d dropped %3d worst gap %5.1f ms\n",
                         label as NSString, fps, p50, p95, worst, hitches, iv.count, gAvg, gP95, late, drop, worstGap)
    }

    @MainActor static func runIfRequested() {
        let a = CommandLine.arguments
        if let d = a.firstIndex(of: "--demo") {
            let art = d + 1 < a.count && !a[d + 1].hasPrefix("--") ? a[d + 1] : "/System/Library/Desktop Pictures/.thumbnails/Big Sur Coastline.heic"
            NowPlayingCenter.shared.startDemo(artwork: art)
            if a.contains("--fullscreen") {
                DispatchQueue.main.asyncAfter(deadline: .now() + 1.5) { VisualizerWindowController.shared.show() }
            }
            return
        }
        guard let i = a.firstIndex(of: "--perf"), i + 3 < a.count else { return }
        let out = a[i + 1]
        let secs = Double(a[i + 2]) ?? 4
        let lyricStyle = Int(a[i + 3]) ?? -1
        let art = i + 4 < a.count ? a[i + 4] : "/System/Library/Desktop Pictures/.thumbnails/Big Sur Coastline.heic"
        let settings = AppSettings.shared
        if lyricStyle >= 0, let s = StageLyricsStyle(rawValue: lyricStyle) { settings.stageLyricsStyle = s } else { settings.stageLyricsStyle = .off }
        NowPlayingCenter.shared.startDemo(artwork: art)
        let p = PerfProbe.shared
        p.report = "screen \(Int(NSScreen.main?.frame.width ?? 0))x\(Int(NSScreen.main?.frame.height ?? 0)) @\(NSScreen.main?.maximumFramesPerSecond ?? 0)Hz, lyrics: \(settings.stageLyricsStyle.name)\n"
        let modes = VisualizerMode.allCases
        DispatchQueue.main.asyncAfter(deadline: .now() + 2) {
            VisualizerWindowController.shared.show()
            func run(_ k: Int) {
                guard k < modes.count else {
                    p.active = false
                    try? p.report.write(toFile: out, atomically: true, encoding: .utf8)
                    exit(0)
                }
                settings.visualizerMode = modes[k]
                // Let the mode cross-fade finish, then measure.
                DispatchQueue.main.asyncAfter(deadline: .now() + 1.0) {
                    p.intervals = []; p.lock.lock(); p.gpu = []; p.presents = []; p.dropped = 0; p.lock.unlock()
                    p.active = true
                    DispatchQueue.main.asyncAfter(deadline: .now() + secs) {
                        p.flush(modes[k].name)
                        p.active = false
                        run(k + 1)
                    }
                }
            }
            run(0)
        }
    }
}

// MARK: Self-test of the full-screen experience (run with --selftest <out.txt>)

enum FullscreenSelfTest {
    @MainActor static func runIfRequested() {
        let a = CommandLine.arguments
        guard let i = a.firstIndex(of: "--selftest"), i + 1 < a.count else { return }
        let out = a[i + 1]
        var log = ""
        func check(_ name: String, _ ok: Bool) { log += (ok ? "PASS " : "FAIL ") + name + "\n" }
        func key(_ code: UInt16, _ chars: String) {
            guard let w = NSApp.windows.first(where: { $0 is VisualizerWindow }),
                  let e = NSEvent.keyEvent(with: .keyDown, location: .zero, modifierFlags: [], timestamp: ProcessInfo.processInfo.systemUptime,
                                           windowNumber: w.windowNumber, context: nil, characters: chars,
                                           charactersIgnoringModifiers: chars, isARepeat: false, keyCode: code) else { return }
            NSApp.postEvent(e, atStart: false)
        }
        let s = AppSettings.shared
        NowPlayingCenter.shared.startDemo(artwork: "/System/Library/Desktop Pictures/.thumbnails/Big Sur Coastline.heic")
        s.visualizerMode = VisualizerMode.allCases[0]
        func after(_ t: Double, _ f: @escaping () -> Void) { DispatchQueue.main.asyncAfter(deadline: .now() + t, execute: f) }
        after(1.5) {
            VisualizerWindowController.shared.show()
            after(2.5) {
                let w = NSApp.windows.first { $0 is VisualizerWindow }
                check("full-screen window exists", w != nil)
                check("covers the whole screen", w.map { $0.frame == ($0.screen?.frame ?? .zero) } == true)
                check("stays on its own desktop (no Space switch)", w?.styleMask.contains(.fullScreen) == false)
                check("not pinned to all Spaces", w?.collectionBehavior.contains(.canJoinAllSpaces) == false)
                log += "app active: \(NSApp.isActive), key window: \(NSApp.keyWindow.map { String(describing: type(of: $0)) } ?? "none")\n"
                check("window is key (when the app is active)", !NSApp.isActive || w?.isKeyWindow == true)
                check("controls visible at start", IdleTracker.shared.active)
                let mode0 = s.visualizerMode
                key(9, "v")    // V
                after(0.4) {
                    check("V changes visualizer", s.visualizerMode != mode0)
                    check("HUD confirms mode", HUDCenter.shared.message?.text == s.visualizerMode.name)
                    let lyr0 = s.stageLyricsStyle
                    key(37, "l")
                    after(0.4) {
                        check("L changes lyric style", s.stageLyricsStyle != lyr0)
                        s.stageLyricsStyle = lyr0
                        let wasPlaying = NowPlayingCenter.shared.isPlaying
                        log += "isPlaying before space: \(wasPlaying)\n"
                        key(49, " ")
                        after(0.4) {
                            let m = HUDCenter.shared.message?.text ?? ""
                            check("Space toggles play/pause (HUD: \(m), now playing: \(NowPlayingCenter.shared.isPlaying))",
                                  NowPlayingCenter.shared.isPlaying != wasPlaying && m == (wasPlaying ? "Paused" : "Play"))
                            after(4.0) {
                                let it = IdleTracker.shared
                                log += "idle state: active=\(it.active) hovering=\(it.hovering) holds=\(it.holds) last=\(it.lastPokeReason) now=\(Date().timeIntervalSince1970)\n"
                                check("controls auto-hide when idle", !it.active)
                                IdleTracker.shared.poke()
                                check("controls return on mouse move", IdleTracker.shared.active)
                                key(53, "\u{1b}")
                                after(2.0) {
                                    check("Esc leaves full screen and closes", !VisualizerWindowController.shared.isShown
                                          && !NSApp.windows.contains { $0 is VisualizerWindow && $0.isVisible })
                                    VisualizerWindowController.shared.show()
                                    after(2.5) {
                                        check("can reopen", VisualizerWindowController.shared.isShown && NSApp.windows.contains { $0 is VisualizerWindow && $0.isVisible })
                                        VisualizerWindowController.shared.close()
                                        after(2.0) {
                                            check("closes again cleanly", !VisualizerWindowController.shared.isShown)
                                            try? log.write(toFile: out, atomically: true, encoding: .utf8)
                                            exit(0)
                                        }
                                    }
                                }
                            }
                        }
                    }
                }
            }
        }
    }
}

// MARK: Monkey test: real synthetic clicks on every full-screen control (run with --monkey <out.txt>)

enum MonkeyTest {
    private static var out = ""
    private static func log(_ s: String) {
        // Append immediately so a crash still leaves the last step on disk.
        if let h = FileHandle(forWritingAtPath: out) { h.seekToEndOfFile(); h.write((s + "\n").data(using: .utf8)!); try? h.close() }
    }

    private static var vizWindow: NSWindow? { NSApp.windows.first { $0 is VisualizerWindow } }
    private static var popover: NSWindow? { NSApp.windows.first { $0.className.contains("Popover") && $0.isVisible } }

    private static func state() -> String {
        let w = vizWindow
        return "shown=\(VisualizerWindowController.shared.isShown) visible=\(w?.isVisible == true) popover=\(popover != nil) " +
               "mode=\(AppSettings.shared.visualizerMode.name) lyrics=\(AppSettings.shared.stageLyricsStyle.name) speed=\(String(format: "%.2f", AppSettings.shared.vizSpeed)) rss=\(rssMB())MB"
    }

    static func rssMB() -> Int {
        var info = mach_task_basic_info()
        var count = mach_msg_type_number_t(MemoryLayout<mach_task_basic_info>.size) / 4
        _ = withUnsafeMutablePointer(to: &info) { $0.withMemoryRebound(to: integer_t.self, capacity: Int(count)) { task_info(mach_task_self_, task_flavor_t(MACH_TASK_BASIC_INFO), $0, &count) } }
        return Int(info.resident_size / 1_048_576)
    }

    /// Clicks at a point given in top-left-origin window coordinates.
    private static func click(_ w: NSWindow, _ p: CGPoint) {
        let h = w.contentView?.bounds.height ?? w.frame.height
        let loc = CGPoint(x: p.x, y: h - p.y)
        let t = ProcessInfo.processInfo.systemUptime
        for (type, dt) in [(NSEvent.EventType.mouseMoved, 0.0), (.leftMouseDown, 0.01), (.leftMouseUp, 0.06)] {
            if let e = NSEvent.mouseEvent(with: type, location: loc, modifierFlags: [], timestamp: t + dt, windowNumber: w.windowNumber,
                                          context: nil, eventNumber: 0, clickCount: 1, pressure: type == .leftMouseUp ? 0 : 1) {
                NSApp.postEvent(e, atStart: false)
            }
        }
    }

    static func runIfRequested() {
        let a = CommandLine.arguments
        if a.contains("--quickclose") {
            DispatchQueue.main.asyncAfter(deadline: .now() + 1.5) {
                VisualizerWindowController.shared.show()
                DispatchQueue.main.asyncAfter(deadline: .now() + 0.15) { VisualizerWindowController.shared.close() }
                DispatchQueue.main.asyncAfter(deadline: .now() + 6) {
                    FileHandle.standardError.write("[end] shown=\(VisualizerWindowController.shared.isShown)\n".data(using: .utf8)!); exit(0)
                }
            }
            return
        }
        guard let i = a.firstIndex(of: "--monkey"), i + 1 < a.count else { return }
        out = a[i + 1]
        FileManager.default.createFile(atPath: out, contents: nil)
        NowPlayingCenter.shared.startDemo(artwork: "/System/Library/Desktop Pictures/.thumbnails/Big Sur Coastline.heic")
        func after(_ t: Double, _ f: @escaping () -> Void) { DispatchQueue.main.asyncAfter(deadline: .now() + t, execute: f) }
        var rng = SystemRandomNumberGenerator()

        after(2) {
            log("open full screen")
            VisualizerWindowController.shared.show()
            after(3) {
                log("after open: " + state())
                guard let w = vizWindow, let root = w.contentView else { log("FAIL no window"); exit(1) }
                let W = root.bounds.width, H = root.bounds.height
                // Control bar sits bottom-right, 40 pt in from the edges; measured from a screenshot of a 1710 pt screen.
                let y = H - 62
                let xs: [(String, CGFloat)] = [("previous mode", 1145), ("mode picker", 1267), ("next mode", 1372),
                                               ("lyrics", 1458), ("speed", 1544), ("shortcuts", 1607)]
                    .map { ($0.0, $0.1 - 1710 + W) }
                func step(_ k: Int) {
                    guard k < xs.count * 2 else { finale(); return }
                    let (name, x) = xs[k % xs.count]
                    IdleTracker.shared.poke()
                    log("click [\(name)] round \(k / xs.count + 1)")
                    click(w, CGPoint(x: x, y: y))
                    after(1.0) {
                        log("  -> " + state())
                        guard let pop = popover, let pv = pop.contentView else { step(k + 1); return }
                        let pb = pv.bounds
                        log("  popover \(Int(pb.width))x\(Int(pb.height)): 25 random clicks inside")
                        func poke(_ j: Int) {
                            guard j < 25, let pop = popover else {
                                if let p = popover { p.orderOut(nil); p.close() }
                                after(0.8) { log("  popover dismissed -> " + state()); step(k + 1) }
                                return
                            }
                            let p = CGPoint(x: CGFloat.random(in: 8...(pb.width - 8), using: &rng), y: CGFloat.random(in: 8...(pb.height - 8), using: &rng))
                            log("    click popover at \(Int(p.x)),\(Int(p.y))")
                            click(pop, p)
                            after(0.35) { poke(j + 1) }
                        }
                        poke(0)
                    }
                }
                step(0)
            }
        }

        func finale() {
            log("keys: V x14, L x7, + x5, − x5, space x2")
            let codes: [UInt16] = Array(repeating: 9, count: 14) + Array(repeating: 37, count: 7) + Array(repeating: 24, count: 5) + Array(repeating: 27, count: 5) + [49, 49]
            for (n, c) in codes.enumerated() {
                after(Double(n) * 0.12) {
                    guard let w = vizWindow, let e = NSEvent.keyEvent(with: .keyDown, location: .zero, modifierFlags: [], timestamp: ProcessInfo.processInfo.systemUptime,
                                                                     windowNumber: w.windowNumber, context: nil, characters: c == 49 ? " " : "x",
                                                                     charactersIgnoringModifiers: c == 49 ? " " : "x", isARepeat: false, keyCode: c) else { return }
                    NSApp.postEvent(e, atStart: false)
                }
            }
            after(Double(codes.count) * 0.12 + 1.5) {
                log("  -> " + state())
                log("click [close X]")
                if let w = vizWindow, let root = w.contentView {
                    IdleTracker.shared.poke()
                    click(w, CGPoint(x: 1649 - 1710 + root.bounds.width, y: root.bounds.height - 62))
                }
                after(3) {
                    log("  -> after X: " + state() + " shown=\(VisualizerWindowController.shared.isShown)")
                    log("open then close during the opening animation")
                    VisualizerWindowController.shared.show()
                    after(0.15) { VisualizerWindowController.shared.close() }
                    after(3.5) {
                        log("  -> " + state() + " shown=\(VisualizerWindowController.shared.isShown)")
                        log(NSApp.windows.contains { $0 is VisualizerWindow && $0.isVisible } ? "FAIL orphan visualizer window" : "PASS no orphan window")
                        log("toggle x6 rapidly")
                        for n in 0..<6 { after(Double(n) * 0.3) { VisualizerWindowController.shared.toggle() } }
                        after(7) {
                            log("  -> " + state() + " shown=\(VisualizerWindowController.shared.isShown)")
                            VisualizerWindowController.shared.close()
                            after(3.5) {
                                log(NSApp.windows.contains { $0 is VisualizerWindow && $0.isVisible } ? "FAIL orphan after toggles" : "PASS clean after toggles")
                                log("DONE " + state()); exit(0)
                            }
                        }
                    }
                }
            }
        }
    }
}

// MARK: Artwork test: skipping with a laggy fake player (run with --arttest <url|current> <out.txt>)

/// A fake player whose covers lag behind its titles, the way real players do mid-skip.
final class LaggyMockSource: MediaSource {
    let kind = SourceKind.youtubeMusic
    var isEnabled: Bool { true }
    let urlMode: Bool
    private(set) var index = 0
    private var previousIndex = 0
    private var switchedAt = Date.distantPast
    static let lag: TimeInterval = 1.2
    static let colors: [(CGFloat, CGFloat, CGFloat)] = [(1, 0, 0), (0, 1, 0), (0, 0, 1), (1, 1, 0), (1, 0, 1), (0, 1, 1)]

    init(urlMode: Bool) { self.urlMode = urlMode }

    private static var pngCache: [Int: Data] = [:]
    private static let pngLock = NSLock()
    /// Same bytes every time for the same cover, like a real player.
    static func png(_ i: Int) -> Data {
        pngLock.lock(); defer { pngLock.unlock() }
        if let d = pngCache[i] { return d }
        let d = makePNG(i)
        pngCache[i] = d
        return d
    }

    private static func makePNG(_ i: Int) -> Data {
        let c = colors[i]
        let img = NSImage(size: NSSize(width: 64, height: 64))
        img.lockFocus(); NSColor(red: c.0, green: c.1, blue: c.2, alpha: 1).setFill(); NSRect(x: 0, y: 0, width: 64, height: 64).fill(); img.unlockFocus()
        return NSBitmapImageRep(data: img.tiffRepresentation!)!.representation(using: .png, properties: [:])!
    }

    private var lagging: Bool { Date().timeIntervalSince(switchedAt) < Self.lag }
    private func id(_ i: Int) -> String { "mock:\(i)" }

    func poll() -> PlaybackSnapshot? {
        // Title switches at once; the cover URL still points at the previous song for a while.
        let artIndex = urlMode && lagging ? previousIndex : index
        let t = TrackInfo(id: id(index), title: "Song \(index)", artist: "Mock", album: "Album \(index)", duration: 200,
                          artworkURL: urlMode ? URL(string: "https://mock.invalid/art/\(artIndex).png") : nil)
        return PlaybackSnapshot(source: kind, track: t, isPlaying: true, position: 1)
    }

    func artwork(for track: TrackInfo) -> Data? {
        Thread.sleep(forTimeInterval: 0.15)   // a real fetch takes a moment; the player may move on meanwhile
        if urlMode {
            guard let n = track.artworkURL?.deletingPathExtension().lastPathComponent, let i = Int(n) else { return nil }
            return Self.png(i)
        }
        // "Current track" players: answer for whatever plays now — the caller must verify.
        return lagging ? Self.png(previousIndex) : (track.id == id(index) ? Self.png(index) : nil)
    }

    func playPause() {}
    func next() { previousIndex = index; index = (index + 1) % Self.colors.count; switchedAt = Date() }
    func previous() { previousIndex = index; index = (index + Self.colors.count - 1) % Self.colors.count; switchedAt = Date() }
    func seek(to seconds: Double) {}
}

enum ArtworkTest {
    static func runIfRequested() {
        let a = CommandLine.arguments
        guard let i = a.firstIndex(of: "--arttest"), i + 2 < a.count else { return }
        let mock = LaggyMockSource(urlMode: a[i + 1] == "url")
        let out = a[i + 2]
        var log = "mode: \(a[i + 1])\n"
        let center = NowPlayingCenter.shared
        center.useOnlySourceForTesting(mock)

        func shownColor() -> String {
            guard let img = center.artwork, let cg = img.cgImage(forProposedRect: nil, context: nil, hints: nil) else { return "none" }
            var px = [UInt8](repeating: 0, count: 4)
            let ctx = CGContext(data: &px, width: 1, height: 1, bitsPerComponent: 8, bytesPerRow: 4, space: CGColorSpaceCreateDeviceRGB(),
                                bitmapInfo: CGImageAlphaInfo.premultipliedLast.rawValue)!
            ctx.draw(cg, in: CGRect(x: 0, y: 0, width: 1, height: 1))
            return "\(px[0] > 128 ? 1 : 0)\(px[1] > 128 ? 1 : 0)\(px[2] > 128 ? 1 : 0)"
        }
        func expected() -> String {
            guard let id = center.track?.id, let n = Int(id.dropFirst(5)) else { return "?" }
            let c = LaggyMockSource.colors[n]
            return "\(Int(c.0))\(Int(c.1))\(Int(c.2))"
        }
        // Moves: n = next, p = previous; "fast" moves are 0.3 s apart, others wait for things to settle.
        let script: [(String, Double)] = [("n", 2.5), ("n", 2.5), ("p", 2.5), ("p", 2.5), ("p", 0.3), ("p", 0.3), ("p", 2.5),
                                          ("n", 0.3), ("n", 0.3), ("n", 0.3), ("p", 2.5), ("p", 0.6), ("n", 0.6), ("p", 3.0)]
        var fails = 0, checks = 0
        func run(_ k: Int) {
            guard k < script.count else {
                log += fails == 0 ? "PASS all \(checks) settled checks\n" : "FAIL \(fails) of \(checks) settled checks\n"
                try? log.write(toFile: out, atomically: true, encoding: .utf8)
                exit(0)
            }
            let (m, wait) = script[k]
            m == "n" ? center.next() : center.previous()
            DispatchQueue.main.asyncAfter(deadline: .now() + wait) {
                if wait >= 2.5 {
                    checks += 1
                    let ok = shownColor() == expected()
                    if !ok { fails += 1 }
                    log += "\(ok ? "ok  " : "BAD ") after \(m == "n" ? "next" : "previous"): track \(center.track?.title ?? "-") expects \(expected()) shows \(shownColor())\n"
                }
                run(k + 1)
            }
        }
        DispatchQueue.main.asyncAfter(deadline: .now() + 2.5) {
            checks += 1
            let ok = shownColor() == expected(); if !ok { fails += 1 }
            log += "\(ok ? "ok  " : "BAD ") start: track \(center.track?.title ?? "-") expects \(expected()) shows \(shownColor())\n"
            run(0)
        }
    }
}

// MARK: Lyrics test: skipping while the player updates ID, title and length at different moments
// (run with --lyricstest <out.txt>)

/// Mimics YouTube Music mid-skip: the video ID changes first, the title 0.5 s later, the length 1 s later.
final class StaggeredMockSource: MediaSource {
    let kind = SourceKind.youtubeMusic
    var isEnabled: Bool { true }
    private(set) var index = 0
    private var previousIndex = 0
    private var switchedAt = Date.distantPast
    static let count = 6
    static func duration(_ i: Int) -> Double { 150 + Double(i) * 37 }

    func poll() -> PlaybackSnapshot? {
        let age = Date().timeIntervalSince(switchedAt)
        let titleIdx = age < 0.5 ? previousIndex : index
        let lenIdx = age < 1.0 ? previousIndex : index
        let t = TrackInfo(id: "yt:v\(index)", title: "Song \(titleIdx)", artist: "Artist \(titleIdx)", album: "",
                          duration: Self.duration(lenIdx))
        return PlaybackSnapshot(source: kind, track: t, isPlaying: true, position: 1)
    }
    func artwork(for track: TrackInfo) -> Data? { nil }
    func playPause() {}
    func next() { previousIndex = index; index = (index + 1) % Self.count; switchedAt = Date() }
    func previous() { previousIndex = index; index = (index + Self.count - 1) % Self.count; switchedAt = Date() }
    func seek(to seconds: Double) {}
}

enum LyricsSwitchTest {
    static func runIfRequested() {
        let a = CommandLine.arguments
        guard let i = a.firstIndex(of: "--lyricstest"), i + 1 < a.count else { return }
        let out = a[i + 1]
        let mock = StaggeredMockSource()
        var log = ""
        // A lyrics "server" that only knows each song by its real title AND length, and answers slowly at times.
        LyricsService.testProvider = { t in
            Thread.sleep(forTimeInterval: Double.random(in: 0.05...0.9))
            guard let n = Int(t.title.dropFirst(5)), abs(StaggeredMockSource.duration(n) - t.duration) < 3 else { return nil }
            return Lyrics(lines: [LyricLine(id: 0, time: 0, text: "Lyrics of Song \(n)")], plain: nil, source: "test")
        }
        let center = NowPlayingCenter.shared
        center.useOnlySourceForTesting(mock)
        let script: [(String, Double)] = [("n", 3), ("n", 3), ("p", 3), ("p", 3), ("p", 0.3), ("p", 0.3), ("p", 3),
                                          ("n", 0.25), ("n", 0.25), ("n", 0.25), ("p", 3), ("p", 0.7), ("n", 0.7), ("p", 3), ("n", 3)]
        var fails = 0, checks = 0
        func check(_ label: String) {
            checks += 1
            let want = "Lyrics of Song \(mock.index)"
            let got = center.lyrics?.lines.first?.text ?? "(\(center.lyricsState))"
            let titleOK = center.track?.title == "Song \(mock.index)"
            let ok = got == want && titleOK
            if !ok { fails += 1 }
            log += "\(ok ? "ok  " : "BAD ") \(label): playing Song \(mock.index), app shows title \(center.track?.title ?? "-") with \(got)\n"
        }
        func run(_ k: Int) {
            guard k < script.count else {
                log += fails == 0 ? "PASS all \(checks) settled checks\n" : "FAIL \(fails) of \(checks) settled checks\n"
                try? log.write(toFile: out, atomically: true, encoding: .utf8)
                exit(0)
            }
            let (m, wait) = script[k]
            m == "n" ? center.next() : center.previous()
            DispatchQueue.main.asyncAfter(deadline: .now() + wait) {
                if wait >= 3 { check("after \(m == "n" ? "next" : "previous")") }
                run(k + 1)
            }
        }
        DispatchQueue.main.asyncAfter(deadline: .now() + 3) { check("start"); run(0) }
    }
}

// MARK: Key test: tap to skip, hold to seek, volume API (run with --keytest <out.txt>)

final class RecordingMockSource: MediaSource {
    let kind = SourceKind.youtubeMusic
    var isEnabled: Bool { true }
    var calls: [String] = []
    var seeks: [Double] = []
    private var pos: Double = 60
    private var posAt = Date()
    func poll() -> PlaybackSnapshot? {
        let t = TrackInfo(id: "rec:1", title: "Recorder", artist: "Mock", album: "", duration: 300)
        return PlaybackSnapshot(source: kind, track: t, isPlaying: true, position: pos + Date().timeIntervalSince(posAt))
    }
    func artwork(for track: TrackInfo) -> Data? { nil }
    func playPause() { calls.append("playPause") }
    func next() { calls.append("next") }
    func previous() { calls.append("previous") }
    func seek(to seconds: Double) { seeks.append(seconds); pos = seconds; posAt = Date() }
}

enum KeyTest {
    static func runIfRequested() {
        let a = CommandLine.arguments
        guard let i = a.firstIndex(of: "--keytest"), i + 1 < a.count else { return }
        let out = a[i + 1]
        var log = ""
        func check(_ name: String, _ ok: Bool, _ detail: String = "") { log += (ok ? "PASS " : "FAIL ") + name + (detail.isEmpty ? "" : "  (\(detail))") + "\n" }
        let mock = RecordingMockSource()
        let center = NowPlayingCenter.shared
        center.useOnlySourceForTesting(mock)
        func after(_ t: Double, _ f: @escaping () -> Void) { DispatchQueue.main.asyncAfter(deadline: .now() + t, execute: f) }
        func post(_ type: NSEvent.EventType, _ code: UInt16, shift: Bool = false, repeatKey: Bool = false) {
            guard let w = NSApp.windows.first(where: { $0 is VisualizerWindow }),
                  let e = NSEvent.keyEvent(with: type, location: .zero, modifierFlags: shift ? [.shift] : [], timestamp: ProcessInfo.processInfo.systemUptime,
                                           windowNumber: w.windowNumber, context: nil, characters: "", charactersIgnoringModifiers: "",
                                           isARepeat: repeatKey, keyCode: code) else { return }
            NSApp.postEvent(e, atStart: false)
        }
        // Mock queue calls happen on the poll queue; read them after letting it drain.
        func snapshot(_ f: @escaping ([String], [Double]) -> Void) {
            after(0.6) { f(mock.calls, mock.seeks) }
        }

        // Volume API: read, then write back the same value (your volume doesn't change).
        if let v = SystemVolume.volume {
            let ok = SystemVolume.set(v)
            let back = SystemVolume.volume ?? -1
            check("system volume readable and writable", ok && abs(back - v) < 0.01, String(format: "volume %.0f%%", v * 100))
        } else {
            check("system volume readable (output has no adjustable volume)", true, "skipped")
        }

        after(2) {
            VisualizerWindowController.shared.show()
            after(1.5) {
                // 1. quick tap →
                post(.keyDown, 124); after(0.1) { post(.keyUp, 124) }
                snapshot { calls, seeks in
                    check("tap → skips to next track", calls == ["next"] && seeks.isEmpty, "calls \(calls), seeks \(seeks.count)")
                    mock.calls = []; mock.seeks = []
                    // 2. quick tap ←
                    post(.keyDown, 123); after(0.12) { post(.keyUp, 123) }
                    snapshot { calls, seeks in
                        check("tap ← goes to previous track", calls == ["previous"] && seeks.isEmpty, "calls \(calls)")
                        mock.calls = []; mock.seeks = []
                        // 3. hold → for 2 s, with key repeats like a real keyboard
                        let startPos = center.position
                        post(.keyDown, 124)
                        for k in 1...40 { after(0.35 + Double(k) * 0.04) { post(.keyDown, 124, repeatKey: true) } }
                        after(2.0) { post(.keyUp, 124) }
                        after(2.0) {
                            snapshot { calls, seeks in
                                let end = seeks.last ?? startPos
                                check("hold → seeks forward, no skip", calls.isEmpty && end > startPos + 8,
                                      String(format: "calls %@, %d seeks, %.1fs → %.1fs", "\(calls)", seeks.count, startPos, end))
                                check("seeking moves steadily forward", zip(seeks, seeks.dropFirst()).allSatisfy { $1 >= $0 })
                                mock.calls = []; mock.seeks = []
                                // 4. hold ← for 1.2 s
                                let p2 = center.position
                                post(.keyDown, 123)
                                after(1.2) { post(.keyUp, 123) }
                                after(1.2) {
                                    snapshot { calls, seeks in
                                        let end2 = seeks.last ?? p2
                                        check("hold ← seeks backward, no skip", calls.isEmpty && end2 < p2 - 3,
                                              String(format: "%.1fs → %.1fs", p2, end2))
                                        mock.calls = []; mock.seeks = []
                                        // 5. ⇧→ jumps 10 s
                                        let p3 = center.position
                                        post(.keyDown, 124, shift: true); after(0.05) { post(.keyUp, 124, shift: true) }
                                        snapshot { calls, seeks in
                                            check("⇧→ jumps 10 s", calls.isEmpty && seeks.count == 1 && abs((seeks.first ?? 0) - (p3 + 10)) < 1.5,
                                                  String(format: "%.1fs → %.1fs", p3, seeks.first ?? -1))
                                            // 6. V changes visualizer, arrows no longer do
                                            let m0 = AppSettings.shared.visualizerMode
                                            post(.keyDown, 9)
                                            after(0.4) {
                                                check("V changes visualizer", AppSettings.shared.visualizerMode != m0)
                                                VisualizerWindowController.shared.close()
                                                after(1) { try? log.write(toFile: out, atomically: true, encoding: .utf8); exit(0) }
                                            }
                                        }
                                    }
                                }
                            }
                        }
                    }
                }
            }
        }
    }
}

// MARK: Reference renders for the Windows port (run with --render-reference <dir>)

enum ReferenceRenders {
    static func runIfRequested() {
        let a = CommandLine.arguments
        guard let i = a.firstIndex(of: "--render-reference"), i + 1 < a.count else { return }
        let dir = URL(fileURLWithPath: a[i + 1])
        try? FileManager.default.createDirectory(at: dir, withIntermediateDirectories: true)
        let artPath = i + 2 < a.count ? a[i + 2] : "/System/Library/Desktop Pictures/.thumbnails/Big Sur Coastline.heic"
        NowPlayingCenter.shared.startDemo(artwork: artPath)
        DispatchQueue.main.asyncAfter(deadline: .now() + 0.5) {
            let p = NowPlayingCenter.shared.palette
            let (art, hasArt) = ArtworkTextureCache.shared.current()
            let ctx = MetalContext.shared
            func render(_ pipeline: MTLRenderPipelineState, w: Int, h: Int, setup: (inout ShaderUniforms) -> Void) -> CGImage? {
                let td = MTLTextureDescriptor.texture2DDescriptor(pixelFormat: .bgra8Unorm, width: w, height: h, mipmapped: false)
                td.usage = [.renderTarget]; td.storageMode = .managed
                guard let tex = ctx.device.makeTexture(descriptor: td), let cmd = ctx.commandQueue.makeCommandBuffer() else { return nil }
                let rp = MTLRenderPassDescriptor()
                rp.colorAttachments[0].texture = tex
                rp.colorAttachments[0].loadAction = .clear
                rp.colorAttachments[0].clearColor = MTLClearColor(red: 0, green: 0, blue: 0, alpha: 0)
                rp.colorAttachments[0].storeAction = .store
                guard let enc = cmd.makeRenderCommandEncoder(descriptor: rp) else { return nil }
                var u = ShaderUniforms()
                u.resolution = SIMD2(Float(w), Float(h))
                u.bass = 0.45; u.mid = 0.35; u.treble = 0.3; u.level = 0.5; u.beat = 0.35; u.kick = 0.15
                u.beatAge = 0.5; u.playing = 1; u.intensity = 1
                u.color1 = p.primary; u.color2 = p.secondary; u.color3 = p.accent
                u.hasArt = hasArt ? 1 : 0
                setup(&u)
                var bands = (0..<64).map { k in Float(0.25 + 0.5 * abs(sin(Double(k) * 0.37 + Double(u.time)))) }
                enc.setRenderPipelineState(pipeline)
                enc.setFragmentBytes(&u, length: MemoryLayout<ShaderUniforms>.stride, index: 0)
                enc.setFragmentBytes(&bands, length: MemoryLayout<Float>.stride * 64, index: 1)
                enc.setFragmentTexture(art, index: 0); enc.setFragmentTexture(art, index: 1)
                enc.drawPrimitives(type: .triangle, vertexStart: 0, vertexCount: 3)
                enc.endEncoding()
                if let blit = cmd.makeBlitCommandEncoder() { blit.synchronize(resource: tex); blit.endEncoding() }
                cmd.commit(); cmd.waitUntilCompleted()
                var px = [UInt8](repeating: 0, count: w * h * 4)
                tex.getBytes(&px, bytesPerRow: w * 4, from: MTLRegionMake2D(0, 0, w, h), mipmapLevel: 0)
                let info = CGBitmapInfo(rawValue: CGImageAlphaInfo.premultipliedFirst.rawValue | CGBitmapInfo.byteOrder32Little.rawValue)
                return CGContext(data: &px, width: w, height: h, bitsPerComponent: 8, bytesPerRow: w * 4,
                                 space: CGColorSpaceCreateDeviceRGB(), bitmapInfo: info.rawValue)?.makeImage()
            }
            func save(_ img: CGImage, _ name: String) {
                let rep = NSBitmapImageRep(cgImage: img)
                try? rep.representation(using: .jpeg, properties: [.compressionFactor: 0.85])?.write(to: dir.appendingPathComponent(name))
            }
            func sheet(_ frames: [CGImage], w: Int, h: Int, background: Bool) -> CGImage? {
                let gap = 12, W = frames.count * w + (frames.count - 1) * gap
                guard let c = CGContext(data: nil, width: W, height: h, bitsPerComponent: 8, bytesPerRow: 0,
                                        space: CGColorSpaceCreateDeviceRGB(), bitmapInfo: CGImageAlphaInfo.premultipliedLast.rawValue) else { return nil }
                c.setFillColor(CGColor(gray: 0.12, alpha: 1)); c.fill(CGRect(x: 0, y: 0, width: W, height: h))
                for (k, f) in frames.enumerated() {
                    let r = CGRect(x: k * (w + gap), y: 0, width: w, height: h)
                    if background {
                        // Half light desktop, half dark: shows how the glow's transparency reads on both.
                        c.setFillColor(CGColor(red: 0.86, green: 0.87, blue: 0.9, alpha: 1)); c.fill(CGRect(x: r.minX, y: r.minY, width: r.width / 2, height: r.height))
                        c.setFillColor(CGColor(red: 0.09, green: 0.1, blue: 0.13, alpha: 1)); c.fill(CGRect(x: r.midX, y: r.minY, width: r.width / 2, height: r.height))
                    }
                    c.draw(f, in: r)
                }
                return c.makeImage()
            }
            var index = "# Reference renders\n\nAlbum art used: a landscape photo (palette taken from it). Times are shader seconds.\n\n## Visualizer modes (1280×800; t = 4, 12, 25)\n\n"
            for mode in VisualizerMode.allCases {
                let frames = [4.0, 12.0, 25.0].compactMap { t in render(ctx.vizPipeline, w: 1280, h: 800) { $0.time = Float(t); $0.style = Int32(mode.rawValue) } }
                let slug = mode.name.lowercased().replacingOccurrences(of: " ", with: "-")
                if let s = sheet(frames, w: 1280, h: 800, background: false) { save(s, "mode-\(mode.rawValue)-\(slug).jpg") }
                index += "- `mode-\(mode.rawValue)-\(slug).jpg` — \(mode.name) (style id \(mode.rawValue))\n"
            }
            index += "\n## Screen glow styles (1280×800 screen, notch 190×34, corner 12, thickness 60; t = 3, 9)\n\n"
            for style in RimStyle.allCases {
                let frames = [3.0, 9.0].compactMap { t in render(ctx.rimPipeline, w: 1280, h: 800) {
                    $0.time = Float(t); $0.style = Int32(style.rawValue); $0.thickness = 60; $0.cornerRadius = 12
                    $0.notchWidth = 190; $0.notchHeight = 34; $0.intensity = 0.9 } }
                let slug = style.name.lowercased().replacingOccurrences(of: " ", with: "-")
                if let s = sheet(frames, w: 1280, h: 800, background: true) { save(s, "glow-\(style.rawValue)-\(slug).jpg") }
                index += "- `glow-\(style.rawValue)-\(slug).jpg` — \(style.name) (style id \(style.rawValue))\n"
            }
            try? index.write(to: dir.appendingPathComponent("INDEX.md"), atomically: true, encoding: .utf8)
            exit(0)
        }
    }
}

// MARK: UI captures for the Windows port (run with --capture-ui; prints window numbers for screencapture -l)
// Opens each page in a real window on the current desktop for a few seconds.

enum UICaptures {
    static func runIfRequested() {
        let a = CommandLine.arguments
        guard a.contains("--capture-ui") else { return }
        NowPlayingCenter.shared.startDemo(artwork: "/System/Library/Desktop Pictures/.thumbnails/Big Sur Coastline.heic")
        DispatchQueue.main.asyncAfter(deadline: .now() + 0.3) { NSApp.windows.filter { !($0 is NSPanel) }.forEach { $0.orderOut(nil) } }

        func show(_ view: some View, size: CGSize, name: String, wait: Double, then: @escaping () -> Void) {
            guard let screen = NSScreen.main else { return }
            let r = NSRect(x: screen.visibleFrame.midX - size.width / 2, y: screen.visibleFrame.midY - size.height / 2, width: size.width, height: size.height)
            let w = NSWindow(contentRect: r, styleMask: [.titled, .fullSizeContentView, .closable, .miniaturizable, .resizable],
                             backing: .buffered, defer: false)
            w.titlebarAppearsTransparent = true
            w.titleVisibility = .hidden
            w.isReleasedWhenClosed = false
            w.collectionBehavior = [.moveToActiveSpace]
            w.contentView = NSHostingView(rootView: view
                .environmentObject(NowPlayingCenter.shared)
                .environmentObject(AppSettings.shared)
                .tracksWindowVisibility())
            w.orderFrontRegardless()
            DispatchQueue.main.asyncAfter(deadline: .now() + wait) {
                print("CAPTURE \(w.windowNumber) \(name)")
                fflush(stdout)
                DispatchQueue.main.asyncAfter(deadline: .now() + 1.5) { w.orderOut(nil); then() }
            }
        }
        DispatchQueue.main.asyncAfter(deadline: .now() + 2.0) {
            show(MainView(), size: CGSize(width: 1180, height: 760), name: "main-now-playing.png", wait: 3) {
                show(MainView(), size: CGSize(width: 860, height: 600), name: "main-now-playing-small.png", wait: 3) {
                    exit(0)
                }
            }
        }
    }
}

// MARK: Palette check (run with --palette-test <out.txt> [image paths…])

enum PaletteTest {
    static func runIfRequested() {
        let a = CommandLine.arguments
        guard let i = a.firstIndex(of: "--palette-test"), i + 1 < a.count else { return }
        var log = ""
        func describe(_ c: SIMD4<Float>) -> String {
            let n = NSColor(srgbRed: CGFloat(c.x), green: CGFloat(c.y), blue: CGFloat(c.z), alpha: 1)
            return String(format: "%@ h%.0f° s%.2f b%.2f", n.hexString, n.hueComponent * 360, n.saturationComponent, n.brightnessComponent)
        }
        func synth(_ cols: [(NSColor, CGFloat)]) -> NSImage {
            let img = NSImage(size: NSSize(width: 200, height: 200))
            img.lockFocus()
            var y: CGFloat = 0
            for (c, frac) in cols { c.setFill(); NSRect(x: 0, y: y, width: 200, height: 200 * frac).fill(); y += 200 * frac }
            img.unlockFocus()
            return img
        }
        func hex(_ s: String) -> NSColor { NSColor(hex: s) }
        // A sand-coloured desert cover with a little orange sun: should come out sand, not orange.
        let sand = synth([(hex("#D9C4A0"), 0.45), (hex("#C2A47A"), 0.3), (hex("#8C7352"), 0.2), (hex("#E8701A"), 0.05)])
        let vivid = synth([(hex("#2B1BFF"), 0.4), (hex("#FF2E88"), 0.35), (hex("#00D1FF"), 0.25)])
        let gray = synth([(hex("#202020"), 0.5), (hex("#BDBDBD"), 0.5)])
        var cases: [(String, NSImage)] = [("sand cover", sand), ("vivid cover", vivid), ("black & white cover", gray)]
        for p in a.dropFirst(i + 2) { if let img = NSImage(contentsOfFile: p) { cases.append((URL(fileURLWithPath: p).lastPathComponent, img)) } }
        for (name, img) in cases {
            let p = PaletteExtractor.extract(from: img)
            log += "\(name): \(describe(p.primary)) | \(describe(p.secondary)) | \(describe(p.accent))\n"
            func sat(_ c: SIMD4<Float>) -> CGFloat { NSColor(srgbRed: CGFloat(c.x), green: CGFloat(c.y), blue: CGFloat(c.z), alpha: 1).saturationComponent }
            func hue(_ c: SIMD4<Float>) -> CGFloat { NSColor(srgbRed: CGFloat(c.x), green: CGFloat(c.y), blue: CGFloat(c.z), alpha: 1).hueComponent * 360 }
            if name == "sand cover" {
                let ok = sat(p.primary) < 0.45 && (25...50).contains(hue(p.primary))
                log += (ok ? "PASS" : "FAIL") + " sand stays sand (main colour muted tan, not orange)\n"
            }
            if name == "vivid cover" { log += (sat(p.primary) > 0.75 ? "PASS" : "FAIL") + " vivid stays vivid\n" }
            if name == "black & white cover" { log += (sat(p.primary) < 0.1 ? "PASS" : "FAIL") + " grey stays grey\n" }
        }
        try? log.write(toFile: a[i + 1], atomically: true, encoding: .utf8)
        exit(0)
    }
}

// MARK: Lyric sync test (run with --synctest <out.txt>)
// A synthetic song with a known "singer": centre-panned harmonic syllables with vowel formants, over a kick,
// snare, hi-hats, bass and wide stereo pads. The lyrics file is deliberately shifted; auto-sync must find the
// shift, and word mode must land words on the sung syllables.

enum SyncTest {
    struct SungWord { let text: String; let start: Double; let end: Double; var syllables: [(Double, Double)] = [] }

    static func runIfRequested() {
        let a = CommandLine.arguments
        guard let i = a.firstIndex(of: "--synctest"), i + 1 < a.count else { return }
        DispatchQueue.global(qos: .userInitiated).async {
            var log = ""
            for (name, shift, intro, vocals) in [("lyrics 1.7 s late", 1.7, 0.0, true), ("lyrics 0.6 s early", -0.6, 0.0, true),
                                                  ("video with 12 s longer intro", -12.0, 12.0, true), ("no vocals (instrumental)", 0.9, 0.0, false)] {
                log += run(name: name, shift: shift, intro: intro, vocals: vocals)
            }
            try? log.write(toFile: a[i + 1], atomically: true, encoding: .utf8)
            exit(0)
        }
    }

    static let text = ["Under the paper moon we wander", "Counting the windows lighting one by one", "Hold the moment, never let it go",
                       "Silver rivers running through the city", "Every heartbeat echoes in the dark", "We were dancing on the edge of morning",
                       "Call my name and I will follow", "Golden echoes fading into blue", "Never wanted anything but this",
                       "Painted skies are falling all around us", "Take my hand and run into the light", "Only you can make the silence sing",
                       "Waiting for the summer to begin", "All the stars are listening tonight", "Breathe in slowly, let the music move you",
                       "Somewhere in the distance there's a fire", "Stay a little longer by my side", "Morning comes and carries us away"]

    struct Synth { let L: [Float]; let R: [Float]; let truthLines: [(Double, [SungWord])]; let hums: [(Double, Double)]; let length: Double; let lines: [LyricLine] }

    /// A synthetic song: backing band plus a singer with breaths, held notes and hums, and its line-timed lyrics.
    static func synth(shift: Double, intro: Double, vocals: Bool) -> Synth {
        let sr = 48000.0
        var rng = SystemRandomNumberGenerator()
        func rnd(_ a: Double, _ b: Double) -> Double { Double.random(in: a...b, using: &rng) }
        // Ground truth: when each word is actually sung.
        // Like a real singer: breaths in the middle of lines, long held notes, and humming between lines.
        var truthLines: [(Double, [SungWord])] = []
        var hums: [(Double, Double)] = []
        var t = 4.0 + intro
        for line in text {
            var wt = t
            var words: [SungWord] = []
            let parts = line.split(separator: " ").map(String.init)
            let breathAfter = rnd(0, 1) < 0.4 ? Int.random(in: 1...max(1, parts.count - 2), using: &rng) : -1
            let holdWord = rnd(0, 1) < 0.35 ? Int.random(in: 0..<parts.count, using: &rng) : -1
            for (k, w) in parts.enumerated() {
                let n = Int(LyricTimeline.syllables(w))
                var sy: [(Double, Double)] = []
                var st = wt
                for si in 0..<max(1, n) {
                    var d = rnd(0.2, 0.34)
                    if k == holdWord && si == max(1, n) - 1 { d += rnd(0.6, 1.3) }
                    sy.append((st, d)); st += d
                }
                words.append(SungWord(text: w, start: wt, end: st, syllables: sy))
                wt = st + rnd(0.02, 0.09) + (w.hasSuffix(",") ? 0.3 : 0) + (k == breathAfter ? rnd(0.5, 1.0) : 0)
            }
            truthLines.append((t, words))
            let gap = rnd(0.7, 2.8)
            if gap > 1.4 && rnd(0, 1) < 0.5 { hums.append((wt + 0.15, min(gap - 0.5, rnd(0.6, 1.3)))) }
            t = wt + gap
        }
        let length = t + 3
        let total = Int(length * sr)
        var L = [Float](repeating: 0, count: total), R = [Float](repeating: 0, count: total)
        // Backing: 120 bpm.
        let parts = Set((ProcessInfo.processInfo.environment["AURA_SYNC_PARTS"] ?? "kick,snare,hats,pads,bass").split(separator: ",").map(String.init))
        let beat = 0.5
        var b = 0.0
        while b < length {
            let s0 = Int(b * sr)
            for k in 0..<Int(0.25 * sr) where s0 + k < total && parts.contains("kick") {   // kick
                let x = Double(k) / sr
                let v = Float(sin(2 * .pi * (55 + 90 * exp(-x * 30)) * x) * exp(-x * 9) * 0.55)
                L[s0 + k] += v; R[s0 + k] += v
            }
            if Int(b / beat) % 2 == 1 && parts.contains("snare") {
                for k in 0..<Int(0.18 * sr) where s0 + k < total {   // snare (centre noise)
                    let v = Float(Double.random(in: -1...1, using: &rng) * exp(-Double(k) / sr * 22) * 0.35)
                    L[s0 + k] += v; R[s0 + k] += v
                }
            }
            for h in 0..<2 where parts.contains("hats") {   // hats, slightly wide
                let hs = Int((b + Double(h) * 0.25) * sr)
                for k in 0..<Int(0.05 * sr) where hs + k < total {
                    let e = exp(-Double(k) / sr * 80) * 0.12
                    L[hs + k] += Float(Double.random(in: -1...1, using: &rng) * e)
                    R[hs + k] += Float(Double.random(in: -1...1, using: &rng) * e)
                }
            }
            b += beat
        }
        let chords: [[Double]] = [[220, 277, 330], [196, 247, 294], [175, 220, 262], [165, 208, 247]]
        for s in 0..<total {   // wide pads + centre bass
            let x = Double(s) / sr
            let c = chords[Int(x / 2) % 4]
            var l = 0.0, r = 0.0
            for (n, f) in c.enumerated() {
                l += sin(2 * .pi * f * x + Double(n)) * 0.06 + sin(2 * .pi * f * 2.003 * x) * 0.02
                r += sin(2 * .pi * f * 1.004 * x + Double(n) * 2.1) * 0.06 + sin(2 * .pi * f * 1.998 * x + 1) * 0.02
            }
            let bass = sin(2 * .pi * c[0] / 4 * x) * 0.18
            L[s] += Float((parts.contains("pads") ? l : 0) + (parts.contains("bass") ? bass : 0))
            R[s] += Float((parts.contains("pads") ? r : 0) + (parts.contains("bass") ? bass : 0))
        }
        if vocals {
            let formants: [(Double, Double)] = [(700, 1200), (300, 2300), (500, 900), (400, 2000), (600, 1700)]
            var syllableIndex = 0
            var voiceParts: [(Double, Double, Bool)] = []   // start, duration, hum
            for (_, words) in truthLines { for w in words { for (st, sd) in w.syllables { voiceParts.append((st, sd, false)) } } }
            for (st, d) in hums { voiceParts.append((st, d, true)) }
            do {
                for (st, sd, hum) in voiceParts {
                    do {
                        let f0 = hum ? 220.0 : rnd(190, 290)
                        let (f1, f2) = hum ? (300.0, 900.0) : formants[syllableIndex % formants.count]
                        syllableIndex += 1
                        let n = Int(sd * sr)
                        let s0 = Int(st * sr)
                        for k in 0..<n where s0 + k < total {
                            let x = Double(k) / sr
                            let env = min(1, x / (hum ? 0.15 : 0.025)) * min(1, (sd - x) / (hum ? 0.2 : 0.05)) * (hum ? 0.7 : 1)
                            var v = 0.0
                            for h in 1...12 {
                                let fh = f0 * Double(h) * (1 + 0.006 * sin(2 * .pi * 5.5 * x))
                                let g = exp(-pow((fh - f1) / 180, 2)) + 0.7 * exp(-pow((fh - f2) / 220, 2)) + 0.08
                                v += sin(2 * .pi * fh * x) * g / Double(h).squareRoot()
                            }
                            let out = Float(v * env * 0.16)
                            L[s0 + k] += out; R[s0 + k] += out
                        }
                    }
                }
            }
        }
        // The lyrics file: line times = truth + shift, with ±60 ms of human timing error. Line-level only.
        let lines = truthLines.enumerated().map { (k, tl) in
            LyricLine(id: k, time: max(0, tl.0 + shift + rnd(-0.06, 0.06)), text: tl.1.map(\.text).joined(separator: " "))
        }
        return Synth(L: L, R: R, truthLines: truthLines, hums: hums, length: length, lines: lines)
    }

    static func run(name: String, shift: Double, intro: Double, vocals: Bool) -> String {
        let sr = 48000.0
        if LyricTimeline.followDebug { FileHandle.standardError.write("[case] \(name)\n".data(using: .utf8)!) }
        let syn = synth(shift: shift, intro: intro, vocals: vocals)
        let truthLines = syn.truthLines, hums = syn.hums, length = syn.length, lines = syn.lines
        let L = syn.L, R = syn.R
        let total = L.count
        _ = hums
        let lyrics = Lyrics(lines: lines, plain: nil, source: "synctest-\(name)", timedDuration: intro > 0 ? length - intro : nil)
        let key = LyricSync.hash("synctest|\(name)")
        let tracker = VocalTracker.shared
        tracker.reset()
        let model = LyricTimeline.shared.model(for: lyrics, key: key, trackDuration: length)
        tracker.setModel(nil)
        // Stream the audio through the tracker, as the tap would.
        var out = "\(name): song \(Int(length)) s, true offset \(String(format: "%+.2f", shift))\n"
        var firstLock: Double? = nil
        var estimate: Double? = nil
        // Word display replayed live, ~94 times a second, from the audio heard so far (true offset, so this
        // measures word following, not auto-sync). The lyrics view asks only about the line that's on.
        let o = shift
        let lead = 0.06
        var litAt: [[Double?]] = truthLines.map { [Double?](repeating: nil, count: $0.1.count) }
        var wasLit: [[Bool]] = truthLines.map { [Bool](repeating: false, count: $0.1.count) }
        var flickers = 0
        var callTime = 0.0, calls = 0
        // Motion: the lit front (sum of word fills) per update.
        var lastFront: (Int, Double)? = nil
        var pops = 0, maxStep = 0.0, restarts = 0, stillTicks = 0, ticks = 0
        var litStart: [String: Double] = [:]
        var startMoves = 0
        let chunk = 512
        var s = 0
        var nextCheck = 8.0 + intro
        while s < total {
            let n = min(chunk, total - s)
            L.withUnsafeBufferPointer { lp in R.withUnsafeBufferPointer { rp in
                tracker.feed(left: lp.baseAddress! + s, right: rp.baseAddress! + s, frames: n, stride: 1, sampleRate: sr,
                             source: .local, songTime: Double(s + n) / sr, key: key)
            } }
            s += n
            let now = Double(s) / sr
            let lt = now + lead + o
            if vocals, let li = lyrics.index(at: lt) {
                SongClock.shared.set(key: key, position: now, at: CACurrentMediaTime(), playing: true)
                let c0 = CACurrentMediaTime()
                let live = LyricTimeline.shared.words(lyrics, li, mode: .word, time: lt, offset: o, key: key)
                callTime += CACurrentMediaTime() - c0; calls += 1
                let front = live.reduce(0.0) { $0 + LyricTimeline.lit($1, at: lt) }
                if let (pl, pf) = lastFront, pl == li {
                    let d = front - pf
                    ticks += 1
                    maxStep = max(maxStep, d)
                    if d > 0.25 { pops += 1 }
                    if d < 0.002 { stillTicks += 1 } else { if stillTicks >= 15 && d > 0.04 { restarts += 1 }; stillTicks = 0 }
                }
                lastFront = (li, front)
                for (k, w) in live.enumerated() where LyricTimeline.lit(w, at: lt) > 0 {
                    let id = "\(li).\(k)"
                    if let s0 = litStart[id], abs(s0 - w.start) > 0.001 { startMoves += 1 }
                    litStart[id] = w.start
                }
                for k in 0..<min(live.count, litAt[li].count) {
                    let lit = LyricTimeline.lit(live[k], at: lt) > 0.01
                    if lit && litAt[li][k] == nil { litAt[li][k] = lt }
                    if wasLit[li][k] && !lit {
                        flickers += 1
                        FileHandle.standardError.write(String(format: "[flicker] %@ line %d word %d at %.3f start %.3f end %.3f\n", name, li, k, lt, live[k].start, live[k].end).data(using: .utf8)!)
                    }
                    wasLit[li][k] = lit
                }
            }
            if now >= nextCheck {
                nextCheck += 1.5
                if let r = VocalTracker.estimateOffset(frames: tracker.framesFor(key: key, since: now - 75), model: model) {
                    if firstLock == nil { firstLock = now; estimate = r.offset }
                    else if let e = estimate, abs(r.offset - e) > 0.07 { estimate = e + (r.offset - e) * 0.5 }
                }
            }
        }
        let vocalStart = truthLines.first!.0
        // Diagnostics: does the onset detector hear syllables (not drums)?
        var sylStarts: [Double] = []
        for (_, words) in truthLines { for w in words { let n = max(1, Int(LyricTimeline.syllables(w.text))); for k in 0..<n { sylStarts.append(w.start + (w.end - w.start) * Double(k) / Double(n)) } } }
        let peaks = tracker.onsets(key: key, from: 0, to: length, limit: 100_000)
        let hit = sylStarts.filter { st in peaks.contains { abs($0 - st) < 0.05 } }.count
        let wordHit = truthLines.flatMap(\.1).filter { w in peaks.contains { abs($0 - w.start) < 0.05 } }.count
        let truePeaks = peaks.filter { p in sylStarts.contains { abs($0 - p) < 0.05 } }.count
        let det = tracker.peakDetails(key: key)
        let sylHeard = tracker.syllableStarts(key: key)
        for win in [0.04, 0.07] {
            let both = sylHeard.filter { d in peaks.contains { abs($0 - d) < win } }
            out += "     dip+onset within \(win): \(both.count) heard, \(sylStarts.filter { st in both.contains { abs($0 - st) < 0.06 } }.count)/\(sylStarts.count) syllables, \(both.filter { p in !sylStarts.contains { abs($0 - p) < 0.06 } }.count) false\n"
        }
        do {
            let allSyl = truthLines.flatMap { $0.1.flatMap(\.syllables) }
            let falseDips = sylHeard.filter { p in !sylStarts.contains { abs($0 - p) < 0.06 } }
            let inHeld = falseDips.filter { p in allSyl.contains { $0.1 > 0.5 && p > $0.0 && p < $0.0 + $0.1 } }.count
            let inSung = falseDips.filter { p in allSyl.contains { p > $0.0 - 0.1 && p < $0.0 + $0.1 + 0.1 } }.count
            let inHum = falseDips.filter { p in hums.contains { p > $0.0 - 0.1 && p < $0.0 + $0.1 + 0.1 } }.count
            out += "     false dips: \(inHeld) inside held notes, \(inSung - inHeld) around other syllables, \(inHum) in hums, \(falseDips.count - inSung - inHum) elsewhere\n"
        }
        out += "     voice dips: \(sylHeard.count) heard, \(sylStarts.filter { st in sylHeard.contains { abs($0 - st) < 0.06 } }.count)/\(sylStarts.count) syllables, \(sylHeard.filter { p in !sylStarts.contains { abs($0 - p) < 0.06 } }.count) false\n"
        func q(_ x: [Float]) -> String { let s = x.sorted(); return s.isEmpty ? "-" : String(format: "p10 %.3f med %.3f p90 %.3f", s[s.count / 10], s[s.count / 2], s[s.count * 9 / 10]) }
        out += "     raw onset of true peaks: \(q(det.filter { p in sylStarts.contains { abs($0 - p.t) < 0.05 } }.map(\.raw))) | false: \(q(det.filter { p in !sylStarts.contains { abs($0 - p.t) < 0.05 } }.map(\.raw)))\n"
        out += "     z of true peaks: \(q(det.filter { p in sylStarts.contains { abs($0 - p.t) < 0.05 } }.map(\.strength))) | false: \(q(det.filter { p in !sylStarts.contains { abs($0 - p.t) < 0.05 } }.map(\.strength)))\n"
        out += "     onset peaks \(peaks.count): \(hit)/\(sylStarts.count) syllables heard, \(wordHit)/\(truthLines.flatMap(\.1).count) word starts, \(peaks.count - truePeaks) false\n"
        if !vocals {
            out += (estimate == nil ? "PASS" : "FAIL") + " no false sync without a singer" + (estimate.map { String(format: " (guessed %+.2f)", $0) } ?? "") + "\n"
            return out + "\n"
        }
        if let e = estimate, let f = firstLock {
            let ok = abs(e - shift) < 0.12
            out += (ok ? "PASS" : "FAIL") + String(format: " auto-sync found %+.2f s (error %.2f s), locked %.0f s after singing began\n", e, abs(e - shift), f - vocalStart)
        } else {
            out += "FAIL auto-sync never became confident\n"
        }
        var snapErr: [Double] = [], estErr: [Double] = [], early = 0, missed = 0, signed: [Double] = []
        var afterBreath: [Double] = []
        for (li, tl) in truthLines.enumerated() {
            let est = LyricTimeline.shared.estimatedWords(lyrics, li)
            for (k, w) in tl.1.enumerated() where k < est.count {
                let truth = w.start + o
                if let x = litAt[li][k] {
                    snapErr.append(abs(x - truth)); signed.append(x - truth)
                    if x < truth - 0.35 { early += 1 }
                    if k > 0, w.start - tl.1[k - 1].end > 0.45 { afterBreath.append(x - truth) }
                } else { missed += 1 }
                estErr.append(abs(est[k].start - truth))
            }
        }
        SongClock.shared.set(key: 0, position: 0, at: CACurrentMediaTime(), playing: false)
        func within(_ e: [Double], _ x: Double) -> Double { Double(e.filter { $0 <= x }.count) / Double(max(1, e.count)) * 100 }
        func median(_ e: [Double]) -> Double { e.sorted()[e.count / 2] }
        let wordCount = estErr.count
        out += String(format: "     words within 0.15 s of the singer: %.0f%% listening (median error %.2f s) vs %.0f%% from the text alone (median %.2f s)\n",
                      within(snapErr, 0.15), median(snapErr), within(estErr, 0.15), median(estErr))
        out += String(format: "     lit >0.35 s before sung: %d/%d · never lit while on screen: %d · flicker (lit word went dark): %d · after a breath: median %+.2f s (%d words) · %.3f ms per update\n",
                      early, wordCount, missed, flickers, afterBreath.isEmpty ? 0 : afterBreath.sorted()[afterBreath.count / 2], afterBreath.count, callTime / Double(max(1, calls)) * 1000)
        out += String(format: "     motion: %d pops (>0.25 word in one update), biggest step %.2f words, %d abrupt restarts, %d lit-word start changes\n", pops, maxStep, restarts, startMoves)
        out += (pops <= 3 && startMoves == 0 ? "PASS" : "FAIL") + " the highlight moves smoothly\n"
        out += String(format: "     timing bias (median lit − sung): %+.2f s · within 0.25 s: %.0f%%\n", signed.isEmpty ? 0 : median(signed), within(snapErr, 0.25))
        let better = median(snapErr) <= median(estErr) * 0.75 && median(snapErr) <= 0.24
        out += (better ? "PASS" : "FAIL") + " following the singer clearly beats guessing from the text (median ≤ 0.24 s)\n"
        out += (flickers == 0 ? "PASS" : "FAIL") + " no flicker\n"
        if LyricTimeline.followDebug {
            for (li, tl) in truthLines.enumerated() {
                let sylCount = tl.1.reduce(0) { $0 + $1.syllables.count }
                let sungTime = tl.1.reduce(0.0) { $0 + $1.syllables.reduce(0.0) { $0 + $1.1 } }
                FileHandle.standardError.write(String(format: "[truthpace] line %d syl %d sung %.2f span %.2f\n", li, sylCount, sungTime, (tl.1.last?.end ?? 0) - (tl.1.first?.start ?? 0)).data(using: .utf8)!)
                FileHandle.standardError.write(("[truth] line \(li) lyric \(String(format: "%.2f", lines[li].time)): " + tl.1.enumerated().map { k, w in
                    String(format: "%@ %.2f-%.2f lit %@", w.text, w.start + o, w.end + o, litAt[li][k].map { String(format: "%.2f", $0) } ?? "-") }.joined(separator: " | ") + "\n").data(using: .utf8)!)
            }
        }
        out += (Double(early) <= Double(wordCount) * 0.17 ? "PASS" : "FAIL") + " words don't run ahead through pauses and held notes (≤ 17% early; was 18–31%)\n\n"
        return out
    }
}

// MARK: Transition capture (run with --transition-capture [--viz-page]; prints CAPTURE <window> <name> lines)

final class TwoSongMockSource: MediaSource {
    let kind = SourceKind.youtubeMusic
    var isEnabled: Bool { true }
    var song = 0
    private let started = Date()
    private let covers = ["/System/Library/Desktop Pictures/.thumbnails/Big Sur Coastline.heic",
                          "/System/Library/Desktop Pictures/.thumbnails/Dome Dark.heic"]
    func poll() -> PlaybackSnapshot? {
        let t = TrackInfo(id: "two:\(song)", title: song == 0 ? "Paper Moon" : "Silver Rivers", artist: "Mock Artist",
                          album: "Album \(song)", duration: 200)
        // Positions inside a sung line, so lyrics are mid-flow when the switch happens.
        return PlaybackSnapshot(source: kind, track: t, isPlaying: true, position: 12 + Date().timeIntervalSince(started).truncatingRemainder(dividingBy: 1))
    }
    func artwork(for track: TrackInfo) -> Data? {
        let i = track.id == "two:1" ? 1 : 0
        guard let img = NSImage(contentsOfFile: covers[i]), let tiff = img.tiffRepresentation else { return nil }
        return NSBitmapImageRep(data: tiff)?.representation(using: .png, properties: [:])
    }
    func playPause() {}
    func next() {}
    func previous() {}
    func seek(to seconds: Double) {}
}

enum TransitionCapture {
    static func runIfRequested() {
        guard CommandLine.arguments.contains("--transition-capture") else { return }
        let mock = TwoSongMockSource()
        LyricsService.testProvider = { t in
            let words = t.id == "two:0"
                ? ["Under the paper moon we wander", "Counting the windows one by one", "Hold the moment, never let it go", "Every heartbeat echoes in the dark"]
                : ["Silver rivers running through the city", "Golden echoes fading into blue", "Take my hand and run into the light", "Morning comes and carries us away"]
            return Lyrics(lines: (0..<40).map { LyricLine(id: $0, time: Double($0) * 3.0, text: words[$0 % 4]) }, plain: nil, source: "test")
        }
        NowPlayingCenter.shared.useOnlySourceForTesting(mock)
        DispatchQueue.main.asyncAfter(deadline: .now() + 0.3) { NSApp.windows.filter { !($0 is NSPanel) }.forEach { $0.orderOut(nil) } }
        DispatchQueue.main.asyncAfter(deadline: .now() + 1.0) {
            guard let screen = NSScreen.main else { return }
            let size = CGSize(width: 1180, height: 760)
            let w = NSWindow(contentRect: NSRect(x: screen.visibleFrame.midX - size.width / 2, y: screen.visibleFrame.midY - size.height / 2,
                                                 width: size.width, height: size.height),
                             styleMask: [.titled, .fullSizeContentView], backing: .buffered, defer: false)
            w.titlebarAppearsTransparent = true
            w.titleVisibility = .hidden
            w.isReleasedWhenClosed = false
            w.collectionBehavior = [.moveToActiveSpace]
            w.contentView = NSHostingView(rootView: MainView().environmentObject(NowPlayingCenter.shared)
                .environmentObject(AppSettings.shared).tracksWindowVisibility())
            w.orderFrontRegardless()
            func cap(_ name: String) { print("CAPTURE \(w.windowNumber) \(name)"); fflush(stdout) }
            DispatchQueue.main.asyncAfter(deadline: .now() + 5) {
                cap("a-before.png")
                mock.song = 1
                for (k, d) in [0.55, 0.85, 1.2, 1.7, 3.5].enumerated() {
                    DispatchQueue.main.asyncAfter(deadline: .now() + d) { cap("b-\(k)-\(Int(d * 1000))ms.png") }
                }
                DispatchQueue.main.asyncAfter(deadline: .now() + 5) { exit(0) }
            }
        }
    }
}

// MARK: Live word demo (--word-demo [--viz-page]): plays the synthetic singer into the real app and measures the view.

final class SynthSongSource: MediaSource {
    let kind = SourceKind.youtubeMusic
    var isEnabled: Bool { true }
    let started = Date()
    let length: Double
    init(length: Double) { self.length = length }
    func poll() -> PlaybackSnapshot? {
        let t = TrackInfo(id: "worddemo", title: "Paper Moon (demo)", artist: "Aura Test Singer", album: "Demo", duration: length)
        return PlaybackSnapshot(source: kind, track: t, isPlaying: true, position: Date().timeIntervalSince(started))
    }
    func artwork(for track: TrackInfo) -> Data? { nil }
    func playPause() {}
    func next() {}
    func previous() {}
    func seek(to seconds: Double) {}
}

/// Records what the active lyric line looked like on each rendered frame.
enum FrameProbe {
    static var active = false
    static var frames: [(wall: CFTimeInterval, line: Int, front: Double)] = []
    static func mark(line: Int, words: [LyricWord], time: Double) {
        guard active else { return }
        frames.append((CACurrentMediaTime(), line, words.reduce(0.0) { $0 + LyricTimeline.lit($1, at: time) }))
    }
}

enum WordDemo {
    static func runIfRequested() {
        guard CommandLine.arguments.contains("--word-demo") else { return }
        let syn = SyncTest.synth(shift: 0, intro: 0, vocals: true)
        let source = SynthSongSource(length: syn.length)
        LyricsService.testProvider = { _ in Lyrics(lines: syn.lines, plain: nil, source: "worddemo") }
        NowPlayingCenter.shared.useOnlySourceForTesting(source)
        // Feed the singer to the vocal tracker in real time, as the system audio tap would.
        let feedQ = DispatchQueue(label: "worddemo.feed", qos: .userInteractive)
        var fed = 0
        let timer = DispatchSource.makeTimerSource(queue: feedQ)
        timer.schedule(deadline: .now(), repeating: .milliseconds(10))
        timer.setEventHandler {
            let upTo = min(syn.L.count, Int(Date().timeIntervalSince(source.started) * 48000))
            guard upTo > fed else { return }
            syn.L.withUnsafeBufferPointer { lp in syn.R.withUnsafeBufferPointer { rp in
                VocalTracker.shared.feed(left: lp.baseAddress! + fed, right: rp.baseAddress! + fed, frames: upTo - fed, stride: 1,
                                         sampleRate: 48000, source: .local)
            } }
            fed = upTo
        }
        timer.resume()
        DispatchQueue.main.asyncAfter(deadline: .now() + 0.3) { NSApp.windows.filter { !($0 is NSPanel) }.forEach { $0.orderOut(nil) } }
        DispatchQueue.main.asyncAfter(deadline: .now() + 0.8) {
            guard let screen = NSScreen.main else { return }
            let size = CGSize(width: 1180, height: 760)
            let w = NSWindow(contentRect: NSRect(x: screen.visibleFrame.midX - size.width / 2, y: screen.visibleFrame.midY - size.height / 2,
                                                 width: size.width, height: size.height),
                             styleMask: [.titled, .fullSizeContentView], backing: .buffered, defer: false)
            w.titlebarAppearsTransparent = true
            w.titleVisibility = .hidden
            w.isReleasedWhenClosed = false
            w.collectionBehavior = [.moveToActiveSpace]
            w.contentView = NSHostingView(rootView: MainView().environmentObject(NowPlayingCenter.shared)
                .environmentObject(AppSettings.shared).tracksWindowVisibility())
            w.orderFrontRegardless()
            FrameProbe.active = true
            let tl = syn.truthLines
            // Burst of window captures over a few lines, while singing.
            let capStart = (tl[2].0) - 0.3
            for k in 0..<(ProcessInfo.processInfo.environment["AURA_NO_CAPTURE"] != nil ? 0 : 40) {
                let at = capStart + Double(k) * 0.12
                DispatchQueue.main.asyncAfter(deadline: .now() + max(0, at - Date().timeIntervalSince(source.started))) {
                    print(String(format: "CAPTURE %d f%02d-%05.2f.png", w.windowNumber, k, Date().timeIntervalSince(source.started))); fflush(stdout)
                }
            }
            let stopAt = tl[min(tl.count - 1, 9)].0
            DispatchQueue.main.asyncAfter(deadline: .now() + max(5, stopAt - Date().timeIntervalSince(source.started))) {
                FrameProbe.active = false
                report(syn: syn)
                exit(0)
            }
        }
    }

    static func report(syn: SyncTest.Synth) {
        let f = FrameProbe.frames
        guard f.count > 10 else { print("REPORT no frames"); return }
        var gaps: [Double] = []
        for k in 1..<f.count { gaps.append((f[k].wall - f[k - 1].wall) * 1000) }
        let sorted = gaps.sorted()
        let hitches = gaps.filter { $0 > 25 }.count
        var pops = 0, maxStep = 0.0, back = 0, popsOnHitch = 0
        for k in 1..<f.count where f[k].line == f[k - 1].line {
            let d = f[k].front - f[k - 1].front
            maxStep = max(maxStep, d)
            if d > 0.2 { pops += 1; if gaps[k - 1] > 25 { popsOnHitch += 1 } else { print(String(format: "POP at %.2f line %d step %.2f gap %.1f", f[k].wall - f[0].wall, f[k].line, d, gaps[k - 1])) } }
            if d < -0.001 { back += 1 }
        }
        print(String(format: "REPORT frames %d · frame interval median %.1f ms, p95 %.1f ms, max %.1f ms · hitches (>25 ms) %d (%.1f%%)",
                     f.count, sorted[sorted.count / 2], sorted[sorted.count * 95 / 100], sorted.last!, hitches, Double(hitches) / Double(gaps.count) * 100))
        print(String(format: "REPORT highlight: %d pops (>0.2 word in one frame; %d on a slow frame), biggest step %.2f words, %d steps backwards", pops, popsOnHitch, maxStep, back))
        fflush(stdout)
    }
}


// MARK: --yt-title-test <out>: how YouTube video titles become artist + song.
enum YouTubeTitleTest {
    static func runIfRequested() {
        let a = CommandLine.arguments
        guard let i = a.firstIndex(of: "--yt-title-test"), i + 1 < a.count else { return }
        let cases: [(String, String, String, String)] = [
            ("Drake - Solar Eclipse (Official Audio)", "DrakeVEVO", "Solar Eclipse", "Drake"),
            ("The Weeknd - Blinding Lights (Official Video)", "TheWeekndVEVO", "Blinding Lights", "The Weeknd"),
            ("Blinding Lights", "The Weeknd - Topic", "Blinding Lights", "The Weeknd"),
            ("PARTYNEXTDOOR - N Love [Lyrics]", "Lyrical Lemonade", "N Love", "PARTYNEXTDOOR"),
            ("Billie Eilish – BIRDS OF A FEATHER (Official Music Video)", "BillieEilishVEVO", "BIRDS OF A FEATHER", "Billie Eilish"),
            ("SZA - Snooze (Audio)", "SZAVEVO", "Snooze", "SZA"),
            ("Kendrick Lamar - Not Like Us | Official Video", "KendrickLamarVEVO", "Not Like Us", "Kendrick Lamar"),
            ("\"Hotline Bling\" Lyrics", "Drake", "Hotline Bling", "Drake"),
        ]
        var out = "", pass = 0
        for c in cases {
            let r = YouTubeMusicSource.songFromVideo(title: c.0, channel: c.1)
            let ok = r.title == c.2 && r.artist == c.3
            if ok { pass += 1 }
            out += (ok ? "ok   " : "FAIL ") + "\(c.0) [\(c.1)] → \(r.title) / \(r.artist)\n"
        }
        out += (pass == cases.count ? "PASS" : "FAIL") + " \(pass)/\(cases.count) titles\n"
        try? out.write(toFile: a[i + 1], atomically: true, encoding: .utf8)
        if ProcessInfo.processInfo.environment["AURA_YT_FETCH"] != nil {
            for (t, ch, d) in [("The Weeknd - Blinding Lights (Official Video)", "TheWeekndVEVO", 262.5),
                               ("Drake - Hotline Bling", "DrakeVEVO", 296.0),
                               ("SZA - Snooze (Audio)", "SZAVEVO", 201.0)] {
                let (title, artist) = YouTubeMusicSource.songFromVideo(title: t, channel: ch)
                let l = LyricsService.fetch(for: TrackInfo(id: "ytv:test", title: title, artist: artist, album: "", duration: d))
                out += "fetch \(title) / \(artist) (\(Int(d)) s): " + (l.map { "\($0.lines.count) synced lines, lyrics length \($0.timedDuration.map { String(Int($0)) } ?? "?") s, video-length mismatch → auto-sync: \($0.fromVideo)" } ?? "none") + "\n"
            }
            try? out.write(toFile: a[i + 1], atomically: true, encoding: .utf8)
        }
        if let dir = ProcessInfo.processInfo.environment["AURA_DUMP_YT"] {
            for video in [false, true] {
                for (name, text) in YouTubeMusicSource(video: video).debugScripts() {
                    try? text.write(toFile: dir + "/\(video ? "video" : "music")-\(name).txt", atomically: true, encoding: .utf8)
                }
            }
        }
        exit(0)
    }
}


// MARK: --video-demo: a YouTube music video playing as the current track, shown in the real Now Playing page.
final class VideoMockSource: MediaSource {
    let kind = SourceKind.youtube
    var isEnabled: Bool { true }
    var started = Date().addingTimeInterval(-40)
    var paused: Double? = nil
    func poll() -> PlaybackSnapshot? {
        let t = TrackInfo(id: "ytv:4NRXx6U8ABQ", title: "Blinding Lights", artist: "The Weeknd", album: "", duration: 262.5,
                          artworkURL: URL(string: "https://i.ytimg.com/vi/4NRXx6U8ABQ/hqdefault.jpg"))
        let pos = paused ?? Date().timeIntervalSince(started)
        if ProcessInfo.processInfo.environment["AURA_TAB_JITTER"] != nil { Thread.sleep(forTimeInterval: Double.random(in: 0.02...0.3)) }
        return PlaybackSnapshot(source: kind, track: t, isPlaying: paused == nil, position: pos, detail: "Test")
    }
    func artwork(for track: TrackInfo) -> Data? { nil }
    func playPause() {}
    func next() {}
    func previous() {}
    func seek(to seconds: Double) { started = Date().addingTimeInterval(-seconds) }
}

enum VideoDemo {
    static func runIfRequested() {
        guard CommandLine.arguments.contains("--video-demo") else { return }
        let source = VideoMockSource()
        NowPlayingCenter.shared.useOnlySourceForTesting(source)
        DispatchQueue.main.asyncAfter(deadline: .now() + 0.3) { NSApp.windows.filter { !($0 is NSPanel) }.forEach { $0.orderOut(nil) } }
        DispatchQueue.main.asyncAfter(deadline: .now() + 0.8) {
            guard let screen = NSScreen.main else { return }
            let size = CGSize(width: 1180, height: 760)
            // A panel that shows over whatever is on screen, even another app in full screen.
            let w = OverlayPanel(frame: NSRect(x: screen.visibleFrame.midX - size.width / 2, y: screen.visibleFrame.midY - size.height / 2,
                                               width: size.width, height: size.height), level: .floating)
            w.isOpaque = true
            w.backgroundColor = .black
            w.titlebarAppearsTransparent = true
            w.titleVisibility = .hidden
            w.isReleasedWhenClosed = false
            w.contentView = NSHostingView(rootView: MainView().environmentObject(NowPlayingCenter.shared)
                .environmentObject(AppSettings.shared).tracksWindowVisibility())
            w.level = .floating   // stay visible even while other apps are in front, so WebKit doesn't throttle it
            w.collectionBehavior = [.canJoinAllSpaces, .fullScreenAuxiliary]   // on whichever Space is showing
            w.orderFrontRegardless()
            for k in 0..<12 {
                DispatchQueue.main.asyncAfter(deadline: .now() + 3 + Double(k) * 1.5) {
                    print(String(format: "CAPTURE %d v%02d.png", w.windowNumber, k)); fflush(stdout)
                }
            }
            for k in [6.0, 9.0, 14.0] {
                DispatchQueue.main.asyncAfter(deadline: .now() + k) {
                    MusicVideo.shared.debugSnapshot { img, size in
                        guard let img, let t = img.tiffRepresentation else { return }
                        let path = NSTemporaryDirectory() + "aura-video-\(Int(k)).png"
                        try? NSBitmapImageRep(data: t)?.representation(using: .png, properties: [:])?.write(to: URL(fileURLWithPath: path))
                        print("SNAP \(path) view \(Int(size.width))x\(Int(size.height))"); fflush(stdout)
                    }
                }
            }
            // A seek in the "browser" at 12 s, a pause at 16 s, resume at 18 s.
            DispatchQueue.main.asyncAfter(deadline: .now() + 6) {
                let above = (CGWindowListCopyWindowInfo([.optionOnScreenAboveWindow], CGWindowID(w.windowNumber)) as? [[String: Any]]) ?? []
                for info in above {
                    let b = info[kCGWindowBounds as String] as? [String: Any] ?? [:]
                    print("ABOVE owner=\(info[kCGWindowOwnerName as String] ?? "?") layer=\(info[kCGWindowLayer as String] ?? "?") alpha=\(info[kCGWindowAlpha as String] ?? "?") bounds=\(b["Width"] ?? 0)x\(b["Height"] ?? 0) name=\(info[kCGWindowName as String] ?? "")")
                }
                print("SELF onscreen=\(w.isOnActiveSpace) occlusionVisible=\(w.occlusionState.contains(.visible)) screen=\(String(describing: w.screen?.localizedName))")
                fflush(stdout)
            }
            let events = ProcessInfo.processInfo.environment["AURA_DEMO_STEADY"] == nil
            if events { DispatchQueue.main.asyncAfter(deadline: .now() + 12) { source.seek(to: 120); print("EVENT seek to 120"); fflush(stdout) } }
            if events { DispatchQueue.main.asyncAfter(deadline: .now() + 16) { source.paused = Date().timeIntervalSince(source.started); print("EVENT pause"); fflush(stdout) } }
            if events { DispatchQueue.main.asyncAfter(deadline: .now() + 18) {
                if let p = source.paused { source.started = Date().addingTimeInterval(-p) }
                source.paused = nil; print("EVENT resume"); fflush(stdout)
            } }
            let len = Double(ProcessInfo.processInfo.environment["AURA_DEMO_SECONDS"] ?? "") ?? 22
            DispatchQueue.main.asyncAfter(deadline: .now() + len) { print(MusicVideo.shared.debugReport()); fflush(stdout); exit(0) }
        }
    }
}
