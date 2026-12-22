import Metal
import MetalKit
import SwiftUI
import QuartzCore

/// Must match `struct Uniforms` in Shaders.swift (128 bytes).
struct ShaderUniforms {
    var resolution: SIMD2<Float> = .zero
    var time: Float = 0
    var bass: Float = 0
    var mid: Float = 0
    var treble: Float = 0
    var level: Float = 0
    var beat: Float = 0
    var color1: SIMD4<Float> = .zero
    var color2: SIMD4<Float> = .zero
    var color3: SIMD4<Float> = .zero
    var thickness: Float = 60
    var intensity: Float = 1
    var cornerRadius: Float = 0
    var notchWidth: Float = 0
    var notchHeight: Float = 0
    var speed: Float = 1
    var style: Int32 = 0
    var colorMode: Int32 = 0
    var beatAge: Float = 10
    var hasArt: Float = 0
    var kick: Float = 0
    var playing: Float = 0
    /// 0 → 1 while the previous song's cover cross-fades into the new one (1 when settled).
    var artMix: Float = 1
    var prevHasArt: Float = 0
}

/// Uploads the current album art to the GPU once per track, with mipmaps for cheap blur.
/// Keeps the previous cover too, so visualizers can cross-fade between songs instead of cutting.
final class ArtworkTextureCache {
    static let shared = ArtworkTextureCache()
    static let fadeDuration: Double = 1.6
    private var image: NSImage?
    private(set) var texture: MTLTexture?
    private var previous: MTLTexture?
    private var changedAt: CFTimeInterval = -100
    private let loader = MTKTextureLoader(device: MetalContext.shared.device)
    private lazy var blank: MTLTexture = {
        let d = MTLTextureDescriptor.texture2DDescriptor(pixelFormat: .rgba8Unorm, width: 1, height: 1, mipmapped: false)
        return MetalContext.shared.device.makeTexture(descriptor: d)!
    }()

    /// Returns the art texture (or a 1×1 placeholder) and whether real art is loaded.
    func current() -> (MTLTexture, Bool) {
        let img = NowPlayingCenter.shared.artwork
        if img !== image {
            image = img
            previous = texture
            changedAt = CACurrentMediaTime()
            texture = nil
            if let img, let cg = img.cgImage(forProposedRect: nil, context: nil, hints: nil) {
                texture = try? loader.newTexture(cgImage: cg, options: [
                    .SRGB: false, .generateMipmaps: true, .textureStorageMode: MTLStorageMode.private.rawValue,
                ])
            }
        }
        if let texture { return (texture, true) }
        return (blank, false)
    }

    /// The outgoing cover and how far the cross-fade has got (eased 0 → 1).
    func transition() -> (MTLTexture, Bool, Float) {
        let raw = (CACurrentMediaTime() - changedAt) / Self.fadeDuration
        if raw >= 1 { previous = nil }
        let t = Float(max(0, min(1, raw)))
        return (previous ?? blank, previous != nil, t * t * (3 - 2 * t))
    }
}

final class MetalContext {
    static let shared = MetalContext()
    let device: MTLDevice
    let commandQueue: MTLCommandQueue
    let rimPipeline: MTLRenderPipelineState
    let vizPipeline: MTLRenderPipelineState
    let depthState: MTLDepthStencilState
    let noDepthState: MTLDepthStencilState

    private init() {
        guard let device = MTLCreateSystemDefaultDevice(), let q = device.makeCommandQueue() else {
            fatalError("Metal is not available on this Mac")
        }
        self.device = device
        self.commandQueue = q
        let library: MTLLibrary
        do {
            library = try device.makeLibrary(source: shaderSource, options: nil)
        } catch {
            fatalError("Shader compile failed: \(error)")
        }
        func pipeline(_ vertex: String, _ fragment: String, depth: Bool) -> MTLRenderPipelineState {
            let d = MTLRenderPipelineDescriptor()
            d.vertexFunction = library.makeFunction(name: vertex)
            d.fragmentFunction = library.makeFunction(name: fragment)
            d.colorAttachments[0].pixelFormat = .bgra8Unorm
            if depth { d.depthAttachmentPixelFormat = .depth32Float }
            return try! device.makeRenderPipelineState(descriptor: d)
        }
        rimPipeline = pipeline("fullscreenVertex", "rimFragment", depth: false)
        vizPipeline = pipeline("fullscreenVertex", "vizFragment", depth: false)
        let dd = MTLDepthStencilDescriptor()
        dd.depthCompareFunction = .less
        dd.isDepthWriteEnabled = true
        depthState = device.makeDepthStencilState(descriptor: dd)!
        let nd = MTLDepthStencilDescriptor()
        nd.depthCompareFunction = .always
        nd.isDepthWriteEnabled = false
        noDepthState = device.makeDepthStencilState(descriptor: nd)!
    }
}

/// Draws either the screen-edge glow or the full visualizer from smoothed motion + palette.
final class ShaderRenderer: NSObject, MTKViewDelegate {
    enum Kind {
        case rim(notchWidth: CGFloat, notchHeight: CGFloat, cornerRadius: CGFloat)
        case visualizer(mode: VisualizerMode?, intensity: Float)
    }

    var kind: Kind
    private var time: Float = 0
    private var lastFrame = CACurrentMediaTime()
    private var colors: (SIMD4<Float>, SIMD4<Float>, SIMD4<Float>)
    private var fade: Float = 0
    private var playing: Float = 0
    // Mode cross-fade (dip through black so cuts never pop).
    private var shownMode: VisualizerMode?
    private var modeFade: Float = 1
    private var switching = false
    // Dynamic resolution: keep the visualizer inside a GPU budget so it never starves the rest of the Mac.
    private var dynScale: CGFloat = 1
    private var gpuMsSmoothed: Double = 0
    private var lastScaleCheck = CACurrentMediaTime()
    private let gpuLock = NSLock()
    private var gpuAccum: (sum: Double, n: Int) = (0, 0)

    init(kind: Kind) {
        self.kind = kind
        let p = NowPlayingCenter.shared.palette
        colors = (p.primary, p.secondary, p.accent)
        super.init()
    }

    func mtkView(_ view: MTKView, drawableSizeWillChange size: CGSize) {}

    /// Highest useful resolution per mode (pixels per point). Soft, blurry modes gain nothing from Retina.
    private func maxScale(for mode: VisualizerMode, view: MTKView) -> CGFloat {
        let backing = view.window?.backingScaleFactor ?? 2
        switch mode {
        case .nebula, .galaxy, .liquid, .drift: return min(backing, 1.0)
        case .tunnel, .starfield, .hyperspace: return min(backing, 1.2)
        default: return min(backing, 1.5)
        }
    }

    /// Adjusts resolution about twice a second from measured GPU time. Changes are gentle and quantised,
    /// so the picture never visibly pumps.
    private func updateDynamicScale(budgetMs: Double, now: CFTimeInterval) {
        gpuLock.lock()
        let acc = gpuAccum
        gpuAccum = (0, 0)
        gpuLock.unlock()
        if acc.n > 0 { gpuMsSmoothed = gpuMsSmoothed == 0 ? acc.sum / Double(acc.n) : gpuMsSmoothed * 0.5 + acc.sum / Double(acc.n) * 0.5 }
        guard now - lastScaleCheck > 0.5, gpuMsSmoothed > 0 else { return }
        lastScaleCheck = now
        if gpuMsSmoothed > budgetMs * 1.15 {
            // Cost scales with pixel count, i.e. with scale squared.
            dynScale = max(0.65, dynScale * CGFloat(max(0.8, (budgetMs / gpuMsSmoothed).squareRoot())))
        } else if gpuMsSmoothed < budgetMs * 0.6 && dynScale < 1 {
            dynScale = min(1, dynScale * 1.08)
        }
    }

    static let ignoreOcclusion = ProcessInfo.processInfo.environment["AURA_NO_OCCLUSION"] != nil
    static let debugDraw = ProcessInfo.processInfo.environment["AURA_DEBUG"] != nil
    private var dbgLast: CFTimeInterval = 0
    private var dbgFrames = 0
    func draw(in view: MTKView) {
        dbgFrames += 1
        if Self.debugDraw, CACurrentMediaTime() - dbgLast > 1 {
            dbgLast = CACurrentMediaTime()
            let wn = view.window.map { String(describing: type(of: $0)) } ?? "nil"
            FileHandle.standardError.write("[draw] \(ObjectIdentifier(self).hashValue % 10000) frames/s=\(dbgFrames) fps=\(view.preferredFramesPerSecond) paused=\(view.isPaused) kind=\(kind) win=\(wn) occl=\(view.window?.occlusionState.rawValue ?? 99) hidden=\(view.isHiddenOrHasHiddenAncestor) bounds=\(view.bounds.size) drawable=\(view.drawableSize) \n".data(using: .utf8)!)
            dbgFrames = 0
        }
        // Covered, minimised or hidden: draw nothing and tick slowly until visible again.
        if let w = view.window, !Self.ignoreOcclusion, !w.occlusionState.contains(.visible) || view.isHiddenOrHasHiddenAncestor {
            view.preferredFramesPerSecond = 4
            lastFrame = CACurrentMediaTime()
            return
        }
        let now = CACurrentMediaTime()
        let dtD = min(0.1, now - lastFrame)
        let dt = Float(dtD)
        lastFrame = now

        let settings = AppSettings.shared
        let center = NowPlayingCenter.shared
        let m = Motion.shared.sample()

        let target: (SIMD4<Float>, SIMD4<Float>, SIMD4<Float>)
        switch settings.colorMode {
        case .custom:
            target = (NSColor(hex: settings.customColor1Hex).simd, NSColor(hex: settings.customColor2Hex).simd, NSColor(hex: settings.customColor3Hex).simd)
        default:
            let p = center.palette
            target = (p.primary, p.secondary, p.accent)
        }
        let k = Float(1 - exp(-dtD / 0.7))
        colors.0 += (target.0 - colors.0) * k
        colors.1 += (target.1 - colors.1) * k
        colors.2 += (target.2 - colors.2) * k
        playing = approach(playing, center.isPlaying ? 1 : 0, dt: dtD, rise: 0.9, fall: 1.2)

        var u = ShaderUniforms()
        u.bass = m.bass
        u.mid = m.mid
        u.treble = m.treble
        u.level = m.level
        u.beat = m.pulse
        u.kick = m.kick
        u.beatAge = m.beatAge
        u.playing = playing
        u.color1 = colors.0
        u.color2 = colors.1
        u.color3 = colors.2
        u.colorMode = Int32(settings.colorMode.rawValue)
        let speed: Float
        if case .visualizer = kind { speed = Float(settings.vizSpeed) } else { speed = Float(settings.rimSpeed) }
        // Glide (≈1 s smoothing) drives speed, so tempo changes feel like a hand on a throttle, not a jolt.
        // Glide is smoothed over ~1 s, so the pace eases with the music and never lurches.
        time += dt * speed * (0.75 + m.glide * 0.45)
        u.time = time
        u.speed = speed
        let (artTexture, hasArt) = ArtworkTextureCache.shared.current()
        let (prevTexture, prevHasArt, artMix) = ArtworkTextureCache.shared.transition()
        u.hasArt = hasArt ? 1 : 0
        u.prevHasArt = prevHasArt ? 1 : 0
        u.artMix = artMix

        var pipeline: MTLRenderPipelineState
        switch kind {
        case let .rim(nw, nh, cr):
            let scale = Float(view.window?.backingScaleFactor ?? 2)
            let wantVisible = !settings.rimOnlyWhenPlaying || center.isPlaying
            fade = approach(fade, wantVisible ? 1 : 0, dt: dtD, rise: 0.6, fall: 0.9)
            u.thickness = Float(settings.rimThickness) * scale
            u.intensity = Float(settings.rimIntensity) * fade
            u.cornerRadius = Float(cr) * scale
            u.notchWidth = Float(nw) * scale
            u.notchHeight = Float(nh) * scale
            u.style = Int32(settings.rimStyle.rawValue)
            let crisp: Set<RimStyle> = [.neon, .spectrum, .comets, .starlight]
            let rimScale: CGFloat = crisp.contains(settings.rimStyle) ? CGFloat(scale) : 1
            let want = CGSize(width: (view.bounds.width * rimScale).rounded(), height: (view.bounds.height * rimScale).rounded())
            if want.width > 0, view.drawableSize != want { view.drawableSize = want }
            let k = Float(rimScale) / scale
            u.thickness *= k
            u.cornerRadius *= k
            u.notchWidth *= k
            u.notchHeight *= k
            pipeline = MetalContext.shared.rimPipeline
            view.preferredFramesPerSecond = fade < 0.005 ? 10 : 120
        case let .visualizer(mode, intensity):
            let wanted = mode ?? settings.visualizerMode
            if shownMode == nil { shownMode = wanted }
            if wanted != shownMode { switching = true }
            if switching {
                modeFade = max(0, modeFade - dt / 0.28)
                if modeFade == 0 { shownMode = wanted; switching = false }
            } else {
                modeFade = min(1, modeFade + dt / 0.45)
            }
            let shown = shownMode ?? wanted
            let eased = modeFade * modeFade * (3 - 2 * modeFade)
            u.intensity = intensity * eased
            u.style = Int32(shown.rawValue)
            pipeline = MetalContext.shared.vizPipeline
            // Budget: ~14% of one frame for the full visualizer, ~5% for the dim background version.
            // While a music video plays on top, leave the main thread room to show its frames.
            let hz = max(30, min(view.window?.screen?.maximumFramesPerSecond ?? 60, MusicVideoBudget.showing ? MusicVideoBudget.cap : 1000))
            if view.preferredFramesPerSecond != hz { view.preferredFramesPerSecond = hz }
            let frameMs = 1000.0 / Double(hz)
            updateDynamicScale(budgetMs: frameMs * (intensity < 0.9 ? 0.06 : 0.18), now: now)
            let scale = maxScale(for: shown, view: view) * (intensity < 0.9 ? 0.5 : 1) * dynScale
            // Quantise so small budget changes don't reallocate the drawable every check.
            let q: (CGFloat) -> CGFloat = { max(16, ($0 / 16).rounded() * 16) }
            let want = CGSize(width: q(view.bounds.width * scale), height: q(view.bounds.height * scale))
            if want.width > 0, view.drawableSize != want { view.drawableSize = want }
        }
        u.resolution = SIMD2(Float(view.drawableSize.width), Float(view.drawableSize.height))

        guard let pass = view.currentRenderPassDescriptor, let drawable = view.currentDrawable,
              let cmd = MetalContext.shared.commandQueue.makeCommandBuffer(),
              let enc = cmd.makeRenderCommandEncoder(descriptor: pass) else { return }
        var bands = m.bands
        enc.setRenderPipelineState(pipeline)
        enc.setFragmentBytes(&u, length: MemoryLayout<ShaderUniforms>.stride, index: 0)
        enc.setFragmentBytes(&bands, length: MemoryLayout<Float>.stride * bands.count, index: 1)
        enc.setFragmentTexture(artTexture, index: 0)
        enc.setFragmentTexture(prevTexture, index: 1)
        enc.drawPrimitives(type: .triangle, vertexStart: 0, vertexCount: 3)
        enc.endEncoding()
        if case .visualizer = kind {
            cmd.addCompletedHandler { [weak self] cb in
                guard let self else { return }
                let ms = (cb.gpuEndTime - cb.gpuStartTime) * 1000
                self.gpuLock.lock(); self.gpuAccum.sum += ms; self.gpuAccum.n += 1; self.gpuLock.unlock()
            }
        }
        if case .visualizer = kind, PerfProbe.shared.active, view.window is VisualizerWindow {
            PerfProbe.shared.frame(dtD)
            cmd.addCompletedHandler { cb in PerfProbe.shared.gpuTime((cb.gpuEndTime - cb.gpuStartTime) * 1000) }
            drawable.addPresentedHandler { d in PerfProbe.shared.presented(d.presentedTime) }
        }
        cmd.present(drawable)
        cmd.commit()
    }
}

/// An MTKView driven by its own display link. MTKView's built-in timer can stall after its window moves
/// to another Space or screen (e.g. entering native full screen), leaving the view frozen or empty.
/// `NSView.displayLink` follows the view to whatever display it is on, and stops when it leaves its window.
final class DrivenMTKView: MTKView {
    private var link: CADisplayLink?

    override var preferredFramesPerSecond: Int {
        didSet { if oldValue != preferredFramesPerSecond { applyRate() } }
    }

    override func viewDidMoveToWindow() {
        super.viewDidMoveToWindow()
        link?.invalidate()
        link = nil
        guard window != nil else { return }
        isPaused = true
        enableSetNeedsDisplay = false
        let l = displayLink(target: self, selector: #selector(tick))
        l.add(to: .main, forMode: .common)
        link = l
        applyRate()
    }

    private func applyRate() {
        let f = Float(max(1, preferredFramesPerSecond))
        link?.preferredFrameRateRange = CAFrameRateRange(minimum: min(f, 30), maximum: f, preferred: f)
    }

    @objc private func tick() {
        guard window != nil else { return }
        draw()
    }

    deinit { link?.invalidate() }
}

func makeMetalView(renderer: ShaderRenderer, transparent: Bool) -> MTKView {
    let v = DrivenMTKView(frame: .zero, device: MetalContext.shared.device)
    v.colorPixelFormat = .bgra8Unorm
    v.framebufferOnly = true
    v.preferredFramesPerSecond = 120
    v.delegate = renderer
    if transparent {
        v.clearColor = MTLClearColor(red: 0, green: 0, blue: 0, alpha: 0)
        v.layer?.isOpaque = false
        v.autoResizeDrawable = false
        v.layer?.magnificationFilter = .linear
    } else {
        v.clearColor = MTLClearColor(red: 0, green: 0, blue: 0, alpha: 1)
        v.autoResizeDrawable = false
        v.layer?.magnificationFilter = .linear
    }
    return v
}

/// SwiftUI wrapper for the visualizer shader.
struct VisualizerView: NSViewRepresentable {
    var mode: VisualizerMode? = nil
    var intensity: Float = 1

    final class Coordinator { var renderer: ShaderRenderer? }
    func makeCoordinator() -> Coordinator { Coordinator() }

    func makeNSView(context: Context) -> MTKView {
        let r = ShaderRenderer(kind: .visualizer(mode: mode, intensity: intensity))
        context.coordinator.renderer = r
        return makeMetalView(renderer: r, transparent: false)
    }

    func updateNSView(_ nsView: MTKView, context: Context) {
        context.coordinator.renderer?.kind = .visualizer(mode: mode, intensity: intensity)
    }
}

/// Small stills of every visualizer mode, rendered with the current cover and colours, for the mode gallery.
final class ModeThumbnails: ObservableObject {
    static let shared = ModeThumbnails()
    @Published private(set) var images: [VisualizerMode: NSImage] = [:]
    private var key: (ObjectIdentifier?, SIMD4<Float>)?

    /// Re-renders only when the cover or palette changed. Main thread (reads the artwork cache).
    func refreshIfNeeded() {
        let center = NowPlayingCenter.shared
        let k = (center.artwork.map(ObjectIdentifier.init), center.palette.primary)
        if let key, key.0 == k.0, key.1 == k.1, !images.isEmpty { return }
        key = k
        let ctx = MetalContext.shared
        let (art, hasArt) = ArtworkTextureCache.shared.current()
        let w = 320, h = 200
        let p = center.palette
        var out: [VisualizerMode: NSImage] = [:]
        for mode in VisualizerMode.allCases {
            let td = MTLTextureDescriptor.texture2DDescriptor(pixelFormat: .bgra8Unorm, width: w, height: h, mipmapped: false)
            td.usage = [.renderTarget]
            td.storageMode = .managed
            guard let tex = ctx.device.makeTexture(descriptor: td), let cmd = ctx.commandQueue.makeCommandBuffer() else { continue }
            let rp = MTLRenderPassDescriptor()
            rp.colorAttachments[0].texture = tex
            rp.colorAttachments[0].loadAction = .clear
            rp.colorAttachments[0].storeAction = .store
            guard let enc = cmd.makeRenderCommandEncoder(descriptor: rp) else { continue }
            var u = ShaderUniforms()
            u.resolution = SIMD2(Float(w), Float(h))
            u.time = 9.5
            u.bass = 0.4; u.mid = 0.35; u.treble = 0.3; u.level = 0.45; u.beat = 0.3; u.kick = 0.1
            u.beatAge = 0.6; u.playing = 1; u.intensity = 1
            u.color1 = p.primary; u.color2 = p.secondary; u.color3 = p.accent
            u.hasArt = hasArt ? 1 : 0
            u.style = Int32(mode.rawValue)
            var bands = [Float](repeating: 0.4, count: 64)
            enc.setRenderPipelineState(ctx.vizPipeline)
            enc.setFragmentBytes(&u, length: MemoryLayout<ShaderUniforms>.stride, index: 0)
            enc.setFragmentBytes(&bands, length: MemoryLayout<Float>.stride * 64, index: 1)
            enc.setFragmentTexture(art, index: 0); enc.setFragmentTexture(art, index: 1)
            enc.drawPrimitives(type: .triangle, vertexStart: 0, vertexCount: 3)
            enc.endEncoding()
            if let blit = cmd.makeBlitCommandEncoder() { blit.synchronize(resource: tex); blit.endEncoding() }
            cmd.commit()
            cmd.waitUntilCompleted()
            var px = [UInt8](repeating: 0, count: w * h * 4)
            tex.getBytes(&px, bytesPerRow: w * 4, from: MTLRegionMake2D(0, 0, w, h), mipmapLevel: 0)
            let info = CGBitmapInfo(rawValue: CGImageAlphaInfo.noneSkipFirst.rawValue | CGBitmapInfo.byteOrder32Little.rawValue)
            if let cgctx = CGContext(data: &px, width: w, height: h, bitsPerComponent: 8, bytesPerRow: w * 4,
                                     space: CGColorSpaceCreateDeviceRGB(), bitmapInfo: info.rawValue),
               let cg = cgctx.makeImage() {
                out[mode] = NSImage(cgImage: cg, size: NSSize(width: w, height: h))
            }
        }
        images = out
    }
}
