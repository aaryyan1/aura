import SwiftUI

/// Compact album art (menu bar, mini player) with a spring bump and soft glow.
struct PulsingArtwork: View {
    @EnvironmentObject var center: NowPlayingCenter
    var size: CGFloat
    var cornerRadius: CGFloat = 18

    var body: some View {
        LiveTimeline { _ in
            let m = Motion.shared.sample()
            let playing = center.isPlaying
            art
                .frame(width: size, height: size)
                .clipShape(RoundedRectangle(cornerRadius: cornerRadius, style: .continuous))
                .overlay(RoundedRectangle(cornerRadius: cornerRadius, style: .continuous).strokeBorder(.white.opacity(0.14)))
                .shadow(color: center.palette.primaryColor.opacity(playing ? 0.3 + Double(m.bass) * 0.45 : 0.2),
                        radius: size * (playing ? 0.25 + CGFloat(m.bass) * 0.35 : 0.2))
                .scaleEffect((playing ? 1 : 0.95) + CGFloat(m.kick) * 0.04)
                .animation(.smooth(duration: 0.8), value: playing)
        }
    }

    @ViewBuilder private var art: some View {
        ZStack {
            if let img = center.artwork {
                Image(nsImage: img).resizable().interpolation(.high).aspectRatio(contentMode: .fill)
                    .transition(.opacity)
                    .id(ObjectIdentifier(img))
            } else {
                LinearGradient(colors: center.palette.colors, startPoint: .topLeading, endPoint: .bottomTrailing)
                Image(systemName: "music.note").font(.system(size: size * 0.32, weight: .light)).foregroundStyle(.white.opacity(0.85))
            }
        }
        .animation(.smooth(duration: 0.7), value: center.artwork)
    }
}

/// Progress bar updated every frame (no stepping), thickening with a glowing knob on hover.
struct ProgressBar: View {
    @EnvironmentObject var center: NowPlayingCenter
    @State private var dragValue: Double?
    @State private var hovering = false

    var body: some View {
        let duration = center.track?.duration ?? 0
        LiveTimeline { _ in
            let pos = dragValue ?? center.position
            let frac = duration > 0 ? CGFloat(pos / duration) : 0
            let active = hovering || dragValue != nil
            VStack(spacing: 7) {
                GeometryReader { geo in
                    let w = geo.size.width
                    let x = max(0, min(1, frac)) * w
                    ZStack(alignment: .leading) {
                        Capsule().fill(.white.opacity(0.14))
                        Capsule()
                            .fill(LinearGradient(colors: [center.palette.secondaryColor, center.palette.primaryColor], startPoint: .leading, endPoint: .trailing))
                            .frame(width: x)
                            .shadow(color: center.palette.primaryColor.opacity(0.7), radius: active ? 10 : 5)
                        Circle()
                            .fill(.white)
                            .frame(width: 14, height: 14)
                            .shadow(color: center.palette.primaryColor, radius: 8)
                            .offset(x: x - 7)
                            .scaleEffect(active ? 1 : 0.001)
                            .opacity(active ? 1 : 0)
                    }
                    .frame(height: active ? 8 : 4)
                    .frame(maxHeight: .infinity)
                    .contentShape(Rectangle())
                    .gesture(DragGesture(minimumDistance: 0)
                        .onChanged { v in
                            guard duration > 0 else { return }
                            dragValue = max(0, min(1, v.location.x / w)) * duration
                        }
                        .onEnded { _ in
                            if let d = dragValue { center.seek(to: d) }
                            dragValue = nil
                        })
                }
                .frame(height: 16)
                HStack {
                    Text(formatTime(pos))
                    Spacer()
                    Text(duration > 0 ? "-" + formatTime(max(0, duration - pos)) : "--:--")
                }
                .font(.caption.monospacedDigit().weight(.medium))
                .foregroundStyle(.white.opacity(active ? 0.8 : 0.5))
            }
            .animation(.spring(response: 0.35, dampingFraction: 0.75), value: active)
        }
        .onHover { hovering = $0 }
    }
}

struct TransportControls: View {
    @EnvironmentObject var center: NowPlayingCenter
    var big = true

    var body: some View {
        HStack(spacing: big ? 26 : 14) {
            ControlButton(symbol: "backward.fill", size: big ? 22 : 14) { center.previous() }
            ControlButton(symbol: center.isPlaying ? "pause.fill" : "play.fill", size: big ? 30 : 18, prominent: big) { center.playPause() }
                .keyboardShortcut(big ? KeyboardShortcut(.space, modifiers: []) : nil)
            ControlButton(symbol: "forward.fill", size: big ? 22 : 14) { center.next() }
        }
    }
}

struct ControlButton: View {
    @EnvironmentObject var center: NowPlayingCenter
    let symbol: String
    let size: CGFloat
    var prominent = false
    let action: () -> Void
    @State private var hovering = false
    @State private var taps = 0

    var body: some View {
        Button {
            taps += 1
            action()
        } label: {
            Image(systemName: symbol)
                .font(.system(size: size, weight: .semibold))
                .contentTransition(.symbolEffect(.replace.downUp))
                .symbolEffect(.bounce, value: taps)
                .frame(width: size * (prominent ? 2.5 : 2.1), height: size * (prominent ? 2.5 : 2.1))
                .background {
                    if prominent {
                        Circle().fill(.ultraThinMaterial)
                            .overlay(Circle().fill(LinearGradient(colors: [center.palette.primaryColor.opacity(0.45), center.palette.secondaryColor.opacity(0.25)], startPoint: .topLeading, endPoint: .bottomTrailing)))
                            .overlay(Circle().strokeBorder(.white.opacity(0.25)))
                            .shadow(color: center.palette.primaryColor.opacity(hovering ? 0.7 : 0.35), radius: hovering ? 22 : 12)
                    } else {
                        Circle().fill(.white.opacity(hovering ? 0.12 : 0.0001))
                    }
                }
                .contentShape(Circle())
        }
        .buttonStyle(PressScaleStyle())
        .foregroundStyle(.white)
        .scaleEffect(hovering ? 1.07 : 1)
        .animation(.spring(response: 0.3, dampingFraction: 0.7), value: hovering)
        .onHover { hovering = $0 }
    }
}

struct PressScaleStyle: ButtonStyle {
    func makeBody(configuration: Configuration) -> some View {
        configuration.label
            .scaleEffect(configuration.isPressed ? 0.88 : 1)
            .animation(.spring(response: 0.25, dampingFraction: 0.6), value: configuration.isPressed)
    }
}

/// Kept for older call sites.
struct GlowButtonStyle: ButtonStyle {
    func makeBody(configuration: Configuration) -> some View { PressScaleStyle().makeBody(configuration: configuration) }
}

struct SourceBadge: View {
    @EnvironmentObject var center: NowPlayingCenter
    var body: some View {
        if let s = center.source {
            HStack(spacing: 6) {
                Image(systemName: s.symbol)
                Text(center.sourceDetail.isEmpty ? s.rawValue : "\(s.rawValue) · \(center.sourceDetail)")
            }
            .font(.caption.weight(.semibold))
            .padding(.horizontal, 11).padding(.vertical, 5)
            .background(.ultraThinMaterial, in: Capsule())
            .overlay(Capsule().strokeBorder(.white.opacity(0.12)))
            .foregroundStyle(.white.opacity(0.85))
        }
    }
}

// MARK: - Background

/// Layered, always-moving backdrop: a slowly turning blurred copy of the art, a drifting colour mesh from
/// the palette, a dim shader nebula, a vignette and fine film grain. Colour changes cross-fade over ~1.5 s.
struct AmbientBackground: View {
    @EnvironmentObject var center: NowPlayingCenter
    @EnvironmentObject var settings: AppSettings

    var body: some View {
        ZStack {
            Color.black
            LiveTimeline { tl in
                BackdropLayers(t: tl.date.timeIntervalSinceReferenceDate)
            }
            if settings.backgroundVisuals {
                VisualizerView(mode: .nebula, intensity: 0.45)
                    .blendMode(.screen)
                    .opacity(0.6)
            }
            RadialGradient(colors: [.clear, .black.opacity(0.75)], center: .center, startRadius: 200, endRadius: 1100)
            LinearGradient(colors: [.black.opacity(0.0), .black.opacity(0.5)], startPoint: .top, endPoint: .bottom)
            FilmGrain().opacity(0.06).blendMode(.overlay)
        }
        .ignoresSafeArea()
        .animation(.easeInOut(duration: 1.5), value: center.artwork)
        .animation(.easeInOut(duration: 1.5), value: center.palette)
    }
}

struct BackdropLayers: View {
    @EnvironmentObject var center: NowPlayingCenter
    let t: Double

    var body: some View {
        let fade = ArtFade.shared
        let _ = fade.update(center.artwork, now: t)
        let p = fade.progress(now: t, duration: 2.2)
        ZStack {
            if p < 1, let old = fade.previous { cover(old).opacity(1 - p) }
            if let img = fade.current { cover(img).opacity(p) }
            mesh
        }
    }

    private func cover(_ img: NSImage) -> some View {
        GeometryReader { geo in
            let side = max(geo.size.width, geo.size.height) * 1.5
            Image(nsImage: img).resizable().aspectRatio(contentMode: .fill)
                .frame(width: side, height: side)
                .rotationEffect(.degrees((t * 3).truncatingRemainder(dividingBy: 360)))
                .position(x: geo.size.width / 2 + sin(t * 0.05) * 60, y: geo.size.height / 2 + cos(t * 0.04) * 40)
                .blur(radius: 90)
                .opacity(0.55)
        }
    }

    @ViewBuilder private var mesh: some View {
        if #available(macOS 15.0, *) {
            PaletteMesh(t: t, colors: center.palette.colors)
                .opacity(0.55)
                .blendMode(.plusLighter)
        }
    }
}

@available(macOS 15.0, *)
struct PaletteMesh: View {
    let t: Double
    let colors: [Color]

    var body: some View {
        let c = colors
        let dark = Color.black
        func wob(_ x: Float, _ y: Float, _ k: Double) -> SIMD2<Float> {
            SIMD2(x + Float(sin(t * 0.21 + k) * 0.09), y + Float(cos(t * 0.17 + k * 1.3) * 0.09))
        }
        return MeshGradient(width: 3, height: 3, points: [
            SIMD2(0, 0), SIMD2(0.5, 0), SIMD2(1, 0),
            SIMD2(0, 0.5), wob(0.5, 0.5, 0), SIMD2(1, 0.5),
            SIMD2(0, 1), SIMD2(0.5, 1), SIMD2(1, 1),
        ], colors: [
            c[0].opacity(0.7), dark, c[1].opacity(0.6),
            dark, c[2].opacity(0.55), dark,
            c[1].opacity(0.5), dark, c[0].opacity(0.6),
        ], smoothsColors: true)
    }
}

/// Static film grain, generated once.
struct FilmGrain: View {
    private static let image: NSImage = {
        let n = 256
        var px = [UInt8](repeating: 0, count: n * n * 4)
        for i in 0..<(n * n) {
            let v = UInt8.random(in: 0...255)
            px[i * 4] = v; px[i * 4 + 1] = v; px[i * 4 + 2] = v; px[i * 4 + 3] = 255
        }
        let ctx = CGContext(data: &px, width: n, height: n, bitsPerComponent: 8, bytesPerRow: n * 4,
                            space: CGColorSpaceCreateDeviceRGB(), bitmapInfo: CGImageAlphaInfo.noneSkipLast.rawValue)!
        return NSImage(cgImage: ctx.makeImage()!, size: NSSize(width: n, height: n))
    }()

    var body: some View {
        Rectangle().fill(ImagePaint(image: Image(nsImage: Self.image), scale: 0.5)).allowsHitTesting(false)
    }
}
