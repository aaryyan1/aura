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
                enc.setFragmentTexture(art, index: 0)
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
