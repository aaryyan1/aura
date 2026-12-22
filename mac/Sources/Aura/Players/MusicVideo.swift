import AppKit
import SwiftUI
import WebKit
import simd

/// Plays the music video of the YouTube video you're watching inside Aura (muted, kept in step with your
/// browser tab), and turns what's on screen into live colours for the glow, borders and visualizers.
@MainActor
final class MusicVideo: NSObject, ObservableObject, WKNavigationDelegate {
    static let shared = MusicVideo()

    /// The video is playing in step and should be shown instead of the thumbnail.
    @Published private(set) var showing = false
    /// There's a video to play for the current track (the surface should be in place).
    @Published private(set) var hasVideo = false
    /// Width / height of the picture itself (without any black bars baked into the video).
    @Published private(set) var aspect: Double = 16.0 / 9.0

    private var webView: WKWebView?
    private var videoID: String?
    private var loadedID: String?
    private var trackID: String?
    private var failed: Set<String> = []
    private var loadedAt = Date.distantPast
    private var timer: Timer?
    /// Places that can show the video (the visualizer page, the full-screen window). The newest one on screen holds it.
    private var boxes: [WeakBox] = []
    private struct WeakBox { weak var box: VideoBox? }
    private var goodTicks = 0
    private var busy = false
    // Live colours.
    private var live: Palette?
    private var lastFrameAt = Date.distantPast
    // Letterbox crop (black bars baked into many music videos), changed only when it's stable.
    private var crop: Double = 1
    private var barHistory: [Double] = []
    private var lastVideoSize: CGSize?
    private var seekLead: Double = UserDefaults.standard.object(forKey: "musicVideoSeekLead") as? Double ?? 0.3

    private override init() { super.init() }
    static let debug = ProcessInfo.processInfo.environment["AURA_VIDEO_DEBUG"] != nil
    static let verbose = ProcessInfo.processInfo.environment["AURA_VIDEO_DEBUG"] == "2"
    private var statFrames = 0, statSlow = 0, statSeeks = 0, statDrop = 0, statTot = 0
    private var statTime = 0.0, statMaxGap = 0.0
    private var statD: [Double] = []
    private var statVis: [String: Int] = [:]
    private var statWhy = ""
    func debugReport() -> String {
        let d = statD.sorted()
        return String(format: "VIDEOSTATS shown %.0f s · %.1f fps · %d stalls (>60 ms between frames), worst %.0f ms · %d/%d frames dropped · %d seeks · sync error median %.3f s, p90 %.3f s",
                      statTime, Double(statFrames) / max(0.2, statTime), statSlow, statMaxGap, statDrop, statTot, statSeeks,
                      d.isEmpty ? 0 : d[d.count / 2], d.isEmpty ? 0 : d[d.count * 9 / 10]) + " · page visibility \(statVis) · \(statWhy)"
    }

    // MARK: Which video

    /// The YouTube video id of what's playing, if it's a youtube.com video.
    private static func videoID(of t: TrackInfo?) -> String? {
        guard let id = t?.id, id.hasPrefix("ytv:") else { return nil }
        let v = String(id.dropFirst(4))
        return v.count == 11 && v.allSatisfy({ $0.isLetter || $0.isNumber || $0 == "-" || $0 == "_" }) ? v : nil
    }

    /// Called when the track changes (and on every poll); cheap when nothing changed.
    func trackChanged() {
        let center = NowPlayingCenter.shared
        let tid = center.track?.id
        if tid != trackID {
            trackID = tid
            // A new song: drop the old video's colours until the new one shows something.
            live = nil
            center.setLivePalette(nil)
        }
        let want = AppSettings.shared.musicVideo ? Self.videoID(of: center.track) : nil
        let usable = want.flatMap { failed.contains($0) ? nil : $0 }
        guard usable != videoID else { return }
        videoID = usable
        if hasVideo != (usable != nil) { hasVideo = usable != nil }
        setShowing(false)
        goodTicks = 0
        crop = 1; barHistory = []
        if aspect != 16.0 / 9.0 { aspect = 16.0 / 9.0 }
        if usable == nil {
            loadedID = nil
            webView?.load(URLRequest(url: URL(string: "about:blank")!))
        }
        // Loads only if somewhere on screen can show it (the visualizer); otherwise waits until one appears.
        placePlayer()
    }

    private func load(_ id: String) {
        let wv = webView ?? makeWebView()
        let params = "autoplay=1&mute=1&controls=0&playsinline=1&rel=0&modestbranding=1&iv_load_policy=3&disablekb=1&fs=0&enablejsapi=1&origin=https://aura.local"
        var r = URLRequest(url: URL(string: "https://www.youtube.com/embed/\(id)?\(params)")!)
        // YouTube's embedded player needs to know which site embeds it.
        r.setValue("https://aura.local/", forHTTPHeaderField: "Referer")
        loadedAt = Date()
        loadedID = id
        wv.load(r)
    }

    private func makeWebView() -> WKWebView {
        let cfg = WKWebViewConfiguration()
        cfg.mediaTypesRequiringUserActionForPlayback = []
        cfg.suppressesIncrementalRendering = true
        cfg.userContentController.addUserScript(WKUserScript(source: Self.helperJS, injectionTime: .atDocumentEnd, forMainFrameOnly: true))

        if ProcessInfo.processInfo.environment["AURA_NO_SAMPLE"] != nil {
            cfg.userContentController.addUserScript(WKUserScript(source: "window.__noSample=true;", injectionTime: .atDocumentStart, forMainFrameOnly: true))
        }
        let wv = WKWebView(frame: NSRect(x: 0, y: 0, width: 640, height: 360), configuration: cfg)
        wv.navigationDelegate = self
        wv.setValue(false, forKey: "drawsBackground")
        wv.wantsLayer = true
        wv.layer?.backgroundColor = NSColor.black.cgColor
        webView = wv
        return wv
    }

    // MARK: On screen

    /// The view showing the video. Only one at a time holds the player: the newest one in a window.
    func surface() -> VideoBox {
        let box = VideoBox()
        // No clipping or corner mask here: masking the player's layer halves its frame rate. The page rounds
        // its own corners instead (see helperJS).
        box.wantsLayer = true
        box.onWindow = { [weak self] _ in self?.placePlayer() }
        boxes.append(WeakBox(box: box))
        return box
    }

    func boxVisibilityChanged() { placePlayer() }

    private func placePlayer() {
        boxes.removeAll { $0.box == nil }
        let inWindow = boxes.reversed().compactMap(\.box).filter { $0.window != nil }
        if let host = inWindow.first(where: { $0.visible }) ?? inWindow.first {
            let wv = webView ?? makeWebView()
            if wv.superview !== host {
                wv.removeFromSuperview()
                wv.frame = host.bounds
                wv.autoresizingMask = [.width, .height]
                host.addSubview(wv)
            }
            if let v = videoID, v != loadedID { load(v) }
        }
        updateTimer()
    }

    /// For tests: what the player shows right now, with the size it's laid out at.
    func debugSnapshot(_ done: @escaping (NSImage?, CGSize) -> Void) {
        guard let wv = webView else { done(nil, .zero); return }
        let size = wv.bounds.size
        wv.takeSnapshot(with: nil) { img, _ in done(img, size) }
    }

    private var active: Bool {
        videoID != nil && boxes.contains { b in b.box.map { $0.window != nil && $0.visible && !$0.subviews.isEmpty } ?? false }
    }

    private func updateTimer() {
        if active {
            guard timer == nil else { return }
            let t = Timer(timeInterval: Double(ProcessInfo.processInfo.environment["AURA_TICK"] ?? "") ?? 0.2, repeats: true) { [weak self] _ in MainActor.assumeIsolated { self?.tick() } }
            RunLoop.main.add(t, forMode: .common)
            timer = t
        } else {
            timer?.invalidate(); timer = nil
            setShowing(false)
            goodTicks = 0
            // Off screen: don't spend anything playing a video nobody sees.
            webView?.evaluateJavaScript("(function(){var v=document.querySelector('video');if(v)v.pause();})()")
        }
    }

    private func setShowing(_ s: Bool) {
        MusicVideoBudget.showing = s
        if showing != s { withAnimation(.smooth(duration: 0.7)) { showing = s } }
    }

    // MARK: Keeping in step

    private func tick() {
        guard active, let wv = webView, !busy else { return }
        let center = NowPlayingCenter.shared
        // A touch ahead: the command reaches the page a few milliseconds later.
        let target = center.position + 0.04
        let js = String(format: "window.__aura ? window.__aura(%.3f, %@, %.3f) : ''", target, center.isPlaying ? "true" : "false", seekLead)
        busy = true
        wv.evaluateJavaScript(js) { [weak self] result, _ in
            MainActor.assumeIsolated {
                guard let self else { return }
                self.busy = false
                self.handle(result as? String ?? "")
            }
        }
    }

    private func handle(_ json: String) {
        guard let data = json.data(using: .utf8),
              let o = try? JSONSerialization.jsonObject(with: data) as? [String: Any] else {
            if Date().timeIntervalSince(loadedAt) > 12, let v = videoID { giveUp(v) }
            return
        }
        if (o["err"] as? Bool) == true, let v = videoID { giveUp(v); return }
        if Self.debug, (o["w"] as? Double ?? 0) > 0, showing {
            statFrames += (o["fn"] as? Int) ?? 0
            statTime += Double(ProcessInfo.processInfo.environment["AURA_TICK"] ?? "") ?? 0.2
            statMaxGap = max(statMaxGap, (o["fmax"] as? Double) ?? 0)
            statSlow += (o["fslow"] as? Int) ?? 0
            statSeeks = (o["seeks"] as? Int) ?? statSeeks
            statDrop = (o["drop"] as? Int) ?? 0; statTot = (o["tot"] as? Int) ?? 0
            statD.append(abs((o["d"] as? Double) ?? 0))
            if let v = o["vis"] as? String { statVis[v, default: 0] += 1 }
            if let wv = webView, statWhy.isEmpty {
                var chain: [String] = []
                var n: NSView? = wv
                while let x = n { if x.isHidden || x.alphaValue < 0.01 || (x.layer?.opacity ?? 1) < 0.01 { chain.append("\(type(of: x)) hidden=\(x.isHidden) alpha=\(x.alphaValue) layerOpacity=\(x.layer?.opacity ?? -1)") }; n = x.superview }
                statWhy = "window visible=\(wv.window?.isVisible ?? false) occlusion=\(wv.window?.occlusionState.contains(.visible) ?? false) level=\(wv.window?.level.rawValue ?? -1) hiddenAncestor=\(wv.isHiddenOrHasHiddenAncestor) bounds=\(wv.bounds.size) invisible ancestors: \(chain)"
            }
        }
        if Self.verbose {
            let p = NowPlayingCenter.shared.palette.primary
            if let wv = webView { print("VIEW wv.frame=\(wv.frame) super=\(String(describing: wv.superview?.frame)) win=\(wv.window != nil) alpha=\(wv.superview?.alphaValue ?? -1) hidden=\(wv.superview?.isHiddenOrHasHiddenAncestor ?? true) layerOpacity=\(wv.superview?.layer?.opacity ?? -1)") }
            print(String(format: "VIDEO rate=%.3f t+%.1f d=%+.3f w=%.0f ad=%@ showing=%@ crop=%.2f primary=(%.2f %.2f %.2f)", (o["r"] as? Double) ?? .nan, Date().timeIntervalSince(loadedAt),
                         (o["d"] as? Double) ?? .nan, (o["w"] as? Double) ?? 0, "\((o["ad"] as? Bool) ?? false)", "\(showing)", crop, p.x, p.y, p.z))
            fflush(stdout)
        }
        let ad = (o["ad"] as? Bool) ?? false
        let w = (o["w"] as? Double) ?? 0
        // How far ahead to aim a seek, learned on this Mac; the next video starts from it.
        if let l = o["lead"] as? Double, l >= 0, abs(l - seekLead) > 0.005 {
            seekLead = l
            UserDefaults.standard.set(l, forKey: "musicVideoSeekLead")
        }
        if let vh = o["vh"] as? Double, w > 0, vh > 0 { lastVideoSize = CGSize(width: w, height: vh) }
        let diff = abs((o["d"] as? Double) ?? 99)
        if ad || w == 0 {
            goodTicks = 0
            setShowing(false)
        } else if diff < 0.5 {
            goodTicks += 1
            if goodTicks >= 2 { setShowing(true) }
        } else if diff > 3 {
            // Far off (a seek in the browser): hide until it's back in step.
            goodTicks = 0
            setShowing(false)
        }
        if !ad, let px = o["px"] as? [Int], let pw = o["pw"] as? Int, let ph = o["ph"] as? Int {
            frame(px, width: pw, height: ph, fromPlayer: true)
        } else if Date().timeIntervalSince(loadedAt) > 12, w == 0, !ad, let v = videoID {
            giveUp(v)
        }
    }

    private func giveUp(_ v: String) {
        // Embedding is turned off for this video (or it won't load): keep the thumbnail.
        failed.insert(v)
        videoID = nil
        loadedID = nil
        hasVideo = false
        setShowing(false)
        webView?.load(URLRequest(url: URL(string: "about:blank")!))
        updateTimer()
    }

    // MARK: Live colours

    /// A small RGB frame of the video, from the player here or from the browser tab.
    func frame(_ px: [Int], width w: Int, height h: Int, fromPlayer: Bool, trackID tid: String? = nil) {
        guard AppSettings.shared.videoColors, w > 0, h > 0, px.count >= w * h * 3 else { return }
        if let tid, tid != NowPlayingCenter.shared.track?.id { return }
        // The player here samples more often; while it does, ignore the slower tab samples.
        if !fromPlayer, active, Date().timeIntervalSince(lastFrameAt) < 1.5 { return }
        if fromPlayer { lastFrameAt = Date() }

        // Find letterbox bars: rows that are black all the way across, the same at top and bottom.
        func rowDark(_ y: Int) -> Bool {
            var mx = 0
            for x in 0..<w { let i = (y * w + x) * 3; mx = max(mx, px[i], px[i + 1], px[i + 2]) }
            return mx < 22
        }
        var top = 0; while top < h / 2, rowDark(top) { top += 1 }
        var bottom = 0; while bottom < h / 2, rowDark(h - 1 - bottom) { bottom += 1 }
        let bars = min(top, bottom)
        if fromPlayer {
            // Baked-in bars are the thinnest dark band seen over the last few seconds; a dark scene only adds more.
            barHistory.append(Double(bars) / Double(h))
            if barHistory.count > 25 { barHistory.removeFirst() }
            if barHistory.count >= 10 {
                let f = barHistory.min()!
                let want = (f >= 0.05 && f <= 0.22) ? 1 / (1 - 2 * f) : 1
                if abs(want - crop) > 0.03 { crop = want }
            }
            // The frame takes the picture's own shape: the video's, widened by any baked-in bars.
            if let sz = lastVideoSize, sz.width > 0, sz.height > 0 {
                let a = max(0.5, min(3, Double(sz.width / sz.height) * crop))
                if abs(a - aspect) > 0.02 { withAnimation(.smooth(duration: 0.8)) { aspect = a } }
            }
        }
        // Colours from the picture itself (without the bars). A nearly black frame (fade, cut) keeps the last ones.
        let y0 = bars < h / 2 - 1 ? bars : 0, y1 = bars < h / 2 - 1 ? h - bars : h
        var bytes = [UInt8](); bytes.reserveCapacity((y1 - y0) * w * 4)
        var bright = 0
        for y in y0..<y1 {
            for x in 0..<w {
                let i = (y * w + x) * 3
                let r = px[i], g = px[i + 1], b = px[i + 2]
                if max(r, g, b) > 40 { bright += 1 }
                bytes += [UInt8(clamping: r), UInt8(clamping: g), UInt8(clamping: b), 255]
            }
        }
        guard bright * 8 > (y1 - y0) * w else { return }
        guard let img = Self.image(bytes, width: w, height: y1 - y0) else { return }
        let fresh = PaletteExtractor.extract(from: img)
        let next = blend(live, toward: fresh, by: fromPlayer ? 0.45 : 0.7)
        live = next
        NowPlayingCenter.shared.setLivePalette(next)
    }

    /// Moves toward the new colours, keeping each colour in the slot it's closest to (so they don't swap places).
    private func blend(_ old: Palette?, toward new: Palette, by k: Float) -> Palette {
        guard let old else { return new }
        let n = [new.primary, new.secondary, new.accent]
        let perms = [[0, 1, 2], [0, 2, 1], [1, 0, 2], [1, 2, 0], [2, 0, 1], [2, 1, 0]]
        let o = [old.primary, old.secondary, old.accent]
        // Primary stays the frame's main colour; only the other two may trade places freely.
        let best = perms.min { a, b in
            func cost(_ p: [Int]) -> Float { (0..<3).reduce(0) { $0 + simd_length_squared(o[$1] - n[p[$1]]) } + (p[0] == 0 ? 0 : 0.15) }
            return cost(a) < cost(b)
        }!
        func mix(_ i: Int) -> SIMD4<Float> { o[i] + (n[best[i]] - o[i]) * k }
        return Palette(primary: mix(0), secondary: mix(1), accent: mix(2))
    }

    private static func image(_ bytes: [UInt8], width: Int, height: Int) -> NSImage? {
        guard let provider = CGDataProvider(data: Data(bytes) as CFData),
              let cg = CGImage(width: width, height: height, bitsPerComponent: 8, bitsPerPixel: 32, bytesPerRow: width * 4,
                               space: CGColorSpace(name: CGColorSpace.sRGB)!, bitmapInfo: CGBitmapInfo(rawValue: CGImageAlphaInfo.noneSkipLast.rawValue),
                               provider: provider, decode: nil, shouldInterpolate: true, intent: .defaultIntent) else { return nil }
        return NSImage(cgImage: cg, size: NSSize(width: width, height: height))
    }

    // MARK: Page script

    /// Runs inside the embedded player: hides YouTube's overlays, keeps the video muted and in step with
    /// `target` (small drifts by playback speed, big ones by seeking), and returns a tiny frame for colours.
    private static let helperJS = """
    (function(){
      var st=document.createElement('style');
      st.textContent='html,body{background:transparent!important;overflow:hidden}body *{visibility:hidden!important;pointer-events:none!important}video{visibility:visible!important}.ytp-chrome-top,.ytp-chrome-bottom,.ytp-gradient-top,.ytp-gradient-bottom,.ytp-pause-overlay,.ytp-watermark,.ytp-ce-element,.ytp-spinner,.ytp-cued-thumbnail-overlay,.ytp-paid-content-overlay,.iv-branding,.ytp-impression-link,.ytp-youtube-button,.ytp-title,.ytp-show-cards-title,.annotation,.ytp-contextmenu,.ytp-endscreen-content,.ytp-player-content,.ytp-overlay,.ytp-bezel,.ytp-tooltip{display:none!important;opacity:0!important}.html5-video-player>*:not(.html5-video-container){display:none!important}#player,.html5-video-player,.html5-video-container{position:fixed!important;inset:0!important;width:100vw!important;height:100vh!important;background:transparent!important}video.html5-main-video,video{position:fixed!important;left:0!important;top:0!important;width:100vw!important;height:100vh!important;object-fit:cover!important;border-radius:18px!important;background:#000}';
      (document.head||document.documentElement).appendChild(st);
      var cv=document.createElement('canvas');cv.width=24;cv.height=14;var cx=cv.getContext('2d',{willReadFrequently:true});
      window.__lead=-1;window.__seeks=0;
      window.__fs={n:0,last:0,max:0,slow:0};
      (function hook(){var v=document.querySelector('video');
        if(!v||!v.requestVideoFrameCallback){setTimeout(hook,500);return;}
        var cb=function(now){var f=window.__fs;if(f.last){var g=now-f.last;if(g>f.max)f.max=g;if(g>60)f.slow++;}f.last=now;f.n++;v.requestVideoFrameCallback(cb);};
        v.requestVideoFrameCallback(cb);})();
      window.__aura=function(target,playing,lead){
        if(window.__lead<0)window.__lead=lead;
        var v=document.querySelector('video'),p=document.querySelector('.html5-video-player');
        var e=document.querySelector('.ytp-error');
        var o={err:!!(e&&e.textContent&&e.textContent.trim().length>0),ad:!!(p&&p.classList.contains('ad-showing')),w:v?v.videoWidth:0};
        if(!v)return JSON.stringify(o);
        if(!v.muted)v.muted=true;
        if(!o.ad){
          var d=target-v.currentTime;o.d=d;o.r=v.playbackRate;
          if(playing){
            if(v.paused){v.play().catch(function(){});}
            var now=performance.now();
            // Smooth out jitter in where the browser says it is.
            window.__e=(window.__e===undefined?d:window.__e*0.75+d*0.25);var e=window.__e;
            // Learn only from small corrections: a long jump (a new video, a seek far away) has to buffer and lands late.
            if(window.__seekAt&&now-window.__seekAt>900&&now-window.__seekAt<1400&&!window.__judged){
              window.__judged=true;if(window.__learn)window.__lead=Math.max(0.03,Math.min(0.5,window.__lead+Math.max(-0.08,Math.min(0.08,d*0.6))));}
            var since=now-(window.__seekAt||0);
            // Changing the playback speed makes this player rebuffer, so steer by seeking, rarely: right away for a
            // big gap (a seek or stall in the browser), otherwise only when the smoothed gap stays visible.
            if(v.playbackRate!==1)v.playbackRate=1;
            if((Math.abs(d)>0.45&&since>1200)||(Math.abs(e)>0.09&&since>6000)){
              window.__learn=Math.abs(d)<1;v.currentTime=Math.max(0,target+window.__lead);window.__seekAt=now;window.__judged=false;window.__seeks++;window.__e=0;}
          }else{
            if(!v.paused)v.pause();
            if(Math.abs(d)>0.25)v.currentTime=Math.max(0,target);
          }
          o.vh=v.videoHeight;o.lead=window.__lead;o.vis=document.visibilityState;o.focus=document.hasFocus();var f=window.__fs;o.fn=f.n;o.fmax=f.max;o.fslow=f.slow;f.n=0;f.max=0;f.slow=0;o.seeks=window.__seeks;var q=v.getVideoPlaybackQuality?v.getVideoPlaybackQuality():null;if(q){o.drop=q.droppedVideoFrames;o.tot=q.totalVideoFrames;}
          if(!window.__noSample)try{cx.drawImage(v,0,0,24,14);var a=cx.getImageData(0,0,24,14).data,px=[];
            for(var i=0;i<a.length;i+=4){px.push(a[i],a[i+1],a[i+2]);}
            o.px=px;o.pw=24;o.ph=14;}catch(x){}
        }
        return JSON.stringify(o);
      };
    })();
    """

    // MARK: WKNavigationDelegate

    func webView(_ webView: WKWebView, decidePolicyFor action: WKNavigationAction, decisionHandler: @escaping @MainActor @Sendable (WKNavigationActionPolicy) -> Void) {
        // Stay on the player: clicks on "Watch on YouTube" and the like go nowhere.
        let host = action.request.url?.host ?? ""
        let ok = action.request.url?.absoluteString == "about:blank" || host.hasSuffix("youtube.com") || host.hasSuffix("google.com") || host.hasSuffix("youtube-nocookie.com")
        decisionHandler(ok && action.navigationType != .linkActivated ? .allow : .cancel)
    }
}

/// Read from the render loops (any thread): while a video shows, they draw at most `cap` times a second.
enum MusicVideoBudget {
    nonisolated(unsafe) static var showing = false
    static let cap = Int(ProcessInfo.processInfo.environment["AURA_CAP"] ?? "") ?? 60
}

/// Holds the player while it's on screen.
final class VideoBox: NSView {
    var onWindow: ((Bool) -> Void)?
    /// Its window is showing (not minimised or hidden behind full screen).
    var visible = true
    override func viewDidMoveToWindow() {
        super.viewDidMoveToWindow()
        onWindow?(window != nil)
    }
    override func hitTest(_ point: NSPoint) -> NSView? { nil }   // clicks go to Aura, not the player
}

/// The music video, filling its frame.
struct MusicVideoSurface: NSViewRepresentable {
    @Environment(\.windowVisible) private var visible
    var cornerRadius: CGFloat = 0
    func makeNSView(context: Context) -> VideoBox { MusicVideo.shared.surface() }
    func updateNSView(_ box: VideoBox, context: Context) {
        if box.visible != visible { box.visible = visible; MusicVideo.shared.boxVisibilityChanged() }
    }
}

/// The whole music video in the middle of the visualizer, which glows around it in the video's colours.
struct MusicVideoStage: View {
    @ObservedObject private var video = MusicVideo.shared
    @EnvironmentObject var center: NowPlayingCenter

    var body: some View {
        if ProcessInfo.processInfo.environment["AURA_BARE"] != nil {
            GeometryReader { geo in
                if video.hasVideo {
                    MusicVideoSurface().frame(width: 712, height: 343).position(x: geo.size.width / 2, y: geo.size.height / 2)
                }
            }
        } else { styled }
    }

    private var styled: some View {
        GeometryReader { geo in
            if video.hasVideo {
                let a = CGFloat(video.aspect)
                let w = min(geo.size.width * 0.74, geo.size.height * 0.66 * a)
                let h = w / a
                let r: CGFloat = 18
                ZStack {
                    // A glow behind the picture that breathes with the music.
                    if ProcessInfo.processInfo.environment["AURA_NO_GLOW"] == nil { LiveTimeline { _ in
                        let m = Motion.shared.sample()
                        RoundedRectangle(cornerRadius: r, style: .continuous)
                            .fill(.black)
                            .shadow(color: center.palette.primaryColor.opacity(0.55 + Double(m.bass) * 0.35), radius: 40 + CGFloat(m.bass) * 50)
                            .shadow(color: center.palette.secondaryColor.opacity(0.25 + Double(m.kick) * 0.4), radius: 90)
                            .scaleEffect(1 + CGFloat(m.kick) * 0.012)
                    } }
                    MusicVideoSurface(cornerRadius: r)
                    RoundedRectangle(cornerRadius: r, style: .continuous)
                        .strokeBorder(LinearGradient(colors: [.white.opacity(0.28), .white.opacity(0.04)], startPoint: .topLeading, endPoint: .bottomTrailing), lineWidth: 1)
                }
                .frame(width: w, height: h)
                .opacity(video.showing ? 1 : 0)
                .scaleEffect(video.showing ? 1 : 0.94)
                .position(x: geo.size.width / 2, y: geo.size.height * 0.46)
            }
        }
        .allowsHitTesting(false)
        .animation(.smooth(duration: 0.8), value: video.showing)
    }
}
