import SwiftUI

// MARK: - Album art stage

/// Remembers the outgoing cover so every view can cross-fade between songs, driven by the frame clock
/// (frame-driven, so it can never be skipped the way a view transition can when the view rebuilds).
final class ArtFade {
    static let shared = ArtFade()
    private(set) var current: NSImage?
    private(set) var previous: NSImage?
    private(set) var changedAt: Double = -100
    private var seeded = false

    /// Call with the cover being shown now; cheap when nothing changed. Main thread.
    func update(_ img: NSImage?, now: Double) {
        guard img !== current || !seeded else { return }
        if !seeded { seeded = true; current = img; return }
        previous = current
        current = img
        changedAt = now
    }

    /// 0 → 1 (eased) over `duration` seconds after the last change.
    func progress(now: Double, duration: Double) -> Double {
        let t = max(0, min(1, (now - changedAt) / duration))
        return t * t * (3 - 2 * t)
    }
}

/// Per-view motion state stepped every frame with real dt (springs never jump, at any frame rate).
final class StageMotion: ObservableObject {
    var tiltX = Spring(0, stiffness: 55, damping: 12)
    var tiltY = Spring(0, stiffness: 55, damping: 12)
    var vinylOut = Spring(0, stiffness: 26, damping: 9.5)
    var vinylAngle: Double = 0
    var vinylSpeed: Double = 0
    /// The cover change this stage last reacted to.
    var seenCoverChange: Double = -100
    private var last: Double = 0

    func step(now: Double, hover: CGPoint?, playing: Bool, vinylEnabled: Bool, tiltEnabled: Bool) {
        let dt = last == 0 ? 1.0 / 120 : min(1.0 / 20, now - last)
        last = now
        // Idle: a slow figure-eight drift. Hover: lean toward the pointer.
        let idleX = sin(now * 0.41) * 0.12 + sin(now * 0.17) * 0.05
        let idleY = cos(now * 0.33) * 0.14
        let tx = tiltEnabled ? (hover.map { Double($0.y) } ?? idleX) : 0
        let ty = tiltEnabled ? (hover.map { Double($0.x) } ?? idleY) : 0
        tiltX.step(to: -tx * 11, dt: dt)
        tiltY.step(to: ty * 11, dt: dt)
        vinylOut.step(to: (playing && vinylEnabled) ? 1 : 0, dt: dt)
        // Turntable inertia: ~1.2 s to spin up to 33⅓ rpm, ~2 s to coast down.
        let targetSpeed = playing ? 200.0 : 0
        vinylSpeed += (targetSpeed - vinylSpeed) * (1 - exp(-dt / (playing ? 0.45 : 0.8)))
        vinylAngle = (vinylAngle + vinylSpeed * dt).truncatingRemainder(dividingBy: 360)
    }
}

/// Hero album art: idle float, mouse tilt with a moving light sheen, Ken Burns drift, beat bump on a spring,
/// a vinyl record that slides out and spins, a mirrored reflection, and a 3D card flip between tracks.
struct ArtworkStage: View {
    @EnvironmentObject var center: NowPlayingCenter
    @EnvironmentObject var settings: AppSettings
    var size: CGFloat
    var cornerRadius: CGFloat = 22

    @StateObject private var motion = StageMotion()
    @State private var hover: CGPoint?


    var body: some View {
        LiveTimeline { tl in
            let now = tl.date.timeIntervalSinceReferenceDate
            let m = Motion.shared.sample()
            let _ = noteCoverChange(now: now)
            let _ = motion.step(now: now, hover: hover, playing: center.isPlaying,
                                vinylEnabled: settings.artVinyl, tiltEnabled: settings.artTilt)
            let out = motion.vinylOut.value
            let bump = 1 + CGFloat(m.kick) * 0.05
            let bob = sin(now * 0.7) * 3.0

            VStack(spacing: 0) {
                ZStack {
                    if settings.artVinyl {
                        VinylRecord(size: size * 0.96, angle: motion.vinylAngle)
                            .offset(x: CGFloat(out) * size * 0.34)
                            .opacity(min(1, out * 4))
                    }
                    sleeve(now: now, m: m)
                }
                .offset(x: -CGFloat(out) * size * 0.15)
                if settings.artReflection {
                    reflection(now: now)
                }
            }
            .rotation3DEffect(.degrees(motion.tiltX.value), axis: (1, 0, 0), perspective: 0.55)
            .rotation3DEffect(.degrees(motion.tiltY.value), axis: (0, 1, 0), perspective: 0.55)
            .scaleEffect(bump * (center.isPlaying ? 1 : 0.965))
            .offset(y: bob)
            .animation(.smooth(duration: 0.9), value: center.isPlaying)
        }
        .frame(width: size)
        .onContinuousHover { phase in
            switch phase {
            case .active(let p):
                hover = CGPoint(x: max(-1, min(1, p.x / size * 2 - 1)), y: max(-1, min(1, p.y / size * 2 - 1)))
            case .ended:
                hover = nil
            }
        }
    }

    /// When the cover changes, give the card a little swing (a kick to its tilt springs) as the new art dissolves in.
    private func noteCoverChange(now: Double) {
        ArtFade.shared.update(center.artwork, now: now)
        if ArtFade.shared.changedAt != motion.seenCoverChange {
            motion.seenCoverChange = ArtFade.shared.changedAt
            guard now - ArtFade.shared.changedAt < 0.5 else { return }   // a page opened later doesn't swing
            motion.tiltY.kick(-70)
            motion.tiltX.kick(18)
        }
    }

    private func sleeve(now: Double, m: Motion.State) -> some View {
        ArtCard(size: size, cornerRadius: cornerRadius, kenBurns: settings.artKenBurns, now: now)
        .overlay(sheen)
        .clipShape(RoundedRectangle(cornerRadius: cornerRadius, style: .continuous))
        .overlay(RoundedRectangle(cornerRadius: cornerRadius, style: .continuous)
            .strokeBorder(LinearGradient(colors: [.white.opacity(0.35), .white.opacity(0.05)], startPoint: .topLeading, endPoint: .bottomTrailing), lineWidth: 1))
        .shadow(color: .black.opacity(0.45), radius: 24, y: 18)
        .shadow(color: center.palette.primaryColor.opacity(0.28 + Double(m.bass) * 0.45), radius: 36 + CGFloat(m.bass) * 50)
        .shadow(color: center.palette.secondaryColor.opacity(Double(m.pulse) * 0.45), radius: 80)
    }

    private func reflection(now: Double) -> some View {
        ArtCard(size: size, cornerRadius: cornerRadius, kenBurns: settings.artKenBurns, now: now)
            .clipShape(RoundedRectangle(cornerRadius: cornerRadius, style: .continuous))
            .scaleEffect(x: 1, y: -1)
            .frame(height: size * 0.3, alignment: .top)
            .clipped()
            .mask(LinearGradient(colors: [.white.opacity(0.26), .clear], startPoint: .top, endPoint: .bottom))
            .blur(radius: 3)
            .padding(.top, 10)
            .offset(x: -CGFloat(motion.vinylOut.value) * size * 0.15)
            .allowsHitTesting(false)
    }

    /// Soft specular reflection that slides opposite to the tilt, like light on glossy card stock.
    private var sheen: some View {
        let x = 0.5 - motion.tiltY.value / 30
        let y = 0.5 + motion.tiltX.value / 30
        return ZStack {
            RadialGradient(colors: [.white.opacity(hover == nil ? 0.10 : 0.24), .clear],
                           center: UnitPoint(x: x - 0.25, y: y - 0.3), startRadius: 0, endRadius: size * 0.75)
            LinearGradient(colors: [.clear, .white.opacity(0.07), .clear],
                           startPoint: UnitPoint(x: x - 0.6, y: 0), endPoint: UnitPoint(x: x + 0.2, y: 1))
        }
        .blendMode(.screen)
        .allowsHitTesting(false)
    }
}

struct ArtCard: View {
    @EnvironmentObject var center: NowPlayingCenter
    var size: CGFloat
    var cornerRadius: CGFloat
    var kenBurns: Bool
    var now: Double

    var body: some View {
        let zoom = kenBurns ? 1.09 + 0.06 * sin(now * 0.085) : 1
        let dx = kenBurns ? sin(now * 0.061) * size * 0.028 : 0
        let dy = kenBurns ? cos(now * 0.073) * size * 0.028 : 0
        let fade = ArtFade.shared
        let p = fade.progress(now: now, duration: 1.1)
        ZStack {
            if p < 1 {
                // Outgoing cover: drifts back, softens and dims as the new one arrives.
                face(fade.previous)
                    .scaleEffect(zoom * (1 + 0.06 * p))
                    .blur(radius: 14 * p)
                    .brightness(-0.25 * p)
            }
            face(fade.current)
                .scaleEffect(zoom * (1.12 - 0.12 * p))
                .blur(radius: 18 * (1 - p))
                .opacity(p)
        }
        .offset(x: dx, y: dy)
        .frame(width: size, height: size)
        .clipped()
    }

    @ViewBuilder private func face(_ img: NSImage?) -> some View {
        if let img {
            Image(nsImage: img).resizable().interpolation(.high).aspectRatio(contentMode: .fill)
                .frame(width: size, height: size)
        } else {
            ZStack {
                LinearGradient(colors: center.palette.colors, startPoint: .topLeading, endPoint: .bottomTrailing)
                Image(systemName: "music.note").font(.system(size: size * 0.3, weight: .ultraLight)).foregroundStyle(.white.opacity(0.85))
            }
            .frame(width: size, height: size)
        }
    }
}

struct FlipModifier: ViewModifier {
    let angle: Double
    let opacity: Double
    let scale: CGFloat
    func body(content: Content) -> some View {
        content
            .rotation3DEffect(.degrees(angle), axis: (0, 1, 0), perspective: 0.45)
            .scaleEffect(scale)
            .opacity(opacity)
    }
}

extension AnyTransition {
    static var cardFlip: AnyTransition {
        .asymmetric(
            insertion: .modifier(active: FlipModifier(angle: -100, opacity: 0, scale: 0.86), identity: FlipModifier(angle: 0, opacity: 1, scale: 1)),
            removal: .modifier(active: FlipModifier(angle: 100, opacity: 0, scale: 0.86), identity: FlipModifier(angle: 0, opacity: 1, scale: 1)))
    }
}

/// A vinyl record: grooves and label rotate; the light sheen stays put like a real lamp.
struct VinylRecord: View {
    @EnvironmentObject var center: NowPlayingCenter
    var size: CGFloat
    var angle: Double

    var body: some View {
        ZStack {
            disc
                .rotationEffect(.degrees(angle))
            // Fixed anisotropic highlights.
            Circle()
                .fill(AngularGradient(stops: [
                    .init(color: .clear, location: 0.0), .init(color: .white.opacity(0.16), location: 0.1),
                    .init(color: .clear, location: 0.2), .init(color: .clear, location: 0.5),
                    .init(color: .white.opacity(0.1), location: 0.6), .init(color: .clear, location: 0.7),
                    .init(color: .clear, location: 1.0)], center: .center))
                .mask(Circle().strokeBorder(.white, lineWidth: size * 0.31))
                .blendMode(.screen)
                .allowsHitTesting(false)
        }
        .frame(width: size, height: size)
        .shadow(color: .black.opacity(0.6), radius: 18, x: 6, y: 10)
    }

    private var disc: some View {
        ZStack {
            Circle().fill(RadialGradient(colors: [Color(white: 0.09), Color(white: 0.03)], center: .center, startRadius: size * 0.18, endRadius: size * 0.5))
            Canvas { ctx, sz in
                let c = CGPoint(x: sz.width / 2, y: sz.height / 2)
                let maxR = sz.width / 2
                var r = maxR * 0.38
                var i = 0
                while r < maxR * 0.985 {
                    let o = 0.025 + 0.03 * (0.5 + 0.5 * sin(Double(i) * 1.7))
                    ctx.stroke(Path(ellipseIn: CGRect(x: c.x - r, y: c.y - r, width: r * 2, height: r * 2)),
                               with: .color(.white.opacity(o)), lineWidth: 0.6)
                    r += maxR * (i % 9 == 8 ? 0.02 : 0.0085)
                    i += 1
                }
            }
            // Label is the album art.
            Group {
                if let img = center.artwork {
                    Image(nsImage: img).resizable().aspectRatio(contentMode: .fill)
                } else {
                    LinearGradient(colors: center.palette.colors, startPoint: .top, endPoint: .bottom)
                }
            }
            .frame(width: size * 0.34, height: size * 0.34)
            .clipShape(Circle())
            .overlay(Circle().strokeBorder(.black.opacity(0.35), lineWidth: 1))
            Circle().fill(Color(white: 0.02)).frame(width: size * 0.025, height: size * 0.025)
        }
        .drawingGroup()
    }
}

/// Lets the star dust find where the artwork is on screen.
struct ArtCenterKey: PreferenceKey {
    static var defaultValue: Anchor<CGPoint>?
    static func reduce(value: inout Anchor<CGPoint>?, nextValue: () -> Anchor<CGPoint>?) { value = value ?? nextValue() }
}

// MARK: - 3D star dust

/// Star dust in real perspective: an ambient field drifting toward you, plus beat bursts and shockwave rings
/// that fly out of the album art. Everything eases; nothing pops in or out.
struct StarDustLayer: View {
    @EnvironmentObject var center: NowPlayingCenter
    var origin: UnitPoint = UnitPoint(x: 0.3, y: 0.42)
    @StateObject private var sim = StarDustSim()

    var body: some View {
        LiveTimeline { tl in
            Canvas { ctx, size in
                let now = tl.date.timeIntervalSinceReferenceDate
                sim.step(now: now, size: size, origin: origin, playing: center.isPlaying)
                let colors = center.palette.colors
                ctx.blendMode = .plusLighter
                let focal = min(size.width, size.height) * 0.9
                let cx = size.width / 2, cy = size.height / 2

                for ring in sim.rings {
                    let a = ring.alpha
                    guard a > 0.005 else { continue }
                    let r = ring.radius
                    let rect = CGRect(x: ring.center.x - r, y: ring.center.y - r * 0.92, width: r * 2, height: r * 1.84)
                    let col = colors[ring.tint % colors.count]
                    ctx.stroke(Path(ellipseIn: rect), with: .color(col.opacity(a * 0.18)), lineWidth: 14 * a + 2)
                    ctx.stroke(Path(ellipseIn: rect), with: .color(col.opacity(a * 0.55)), lineWidth: 1.2)
                }

                for p in sim.particles {
                    let alpha = p.alpha
                    guard alpha > 0.004, p.z > 0.05 else { continue }
                    let sx = cx + p.x / p.z * focal
                    let sy = cy + p.y / p.z * focal
                    guard sx > -40, sx < size.width + 40, sy > -40, sy < size.height + 40 else { continue }
                    let r = max(0.35, p.size / p.z)
                    let base = p.tint < 0 ? Color.white : colors[p.tint % colors.count]
                    // Motion streak for fast burst particles.
                    if p.burst {
                        let px = cx + p.px / max(p.pz, 0.05) * focal
                        let py = cy + p.py / max(p.pz, 0.05) * focal
                        var path = Path()
                        path.move(to: CGPoint(x: px, y: py))
                        path.addLine(to: CGPoint(x: sx, y: sy))
                        ctx.stroke(path, with: .color(base.opacity(alpha * 0.5)), style: StrokeStyle(lineWidth: r * 1.2, lineCap: .round))
                    }
                    let glowR = r * 4.5
                    ctx.fill(Path(ellipseIn: CGRect(x: sx - glowR, y: sy - glowR, width: glowR * 2, height: glowR * 2)),
                             with: .radialGradient(Gradient(colors: [base.opacity(alpha * 0.35), base.opacity(0)]),
                                                   center: CGPoint(x: sx, y: sy), startRadius: 0, endRadius: glowR))
                    ctx.fill(Path(ellipseIn: CGRect(x: sx - r, y: sy - r, width: r * 2, height: r * 2)),
                             with: .color(Color.white.opacity(alpha * 0.9)))
                    if p.sparkle && r > 0.9 {
                        var cross = Path()
                        let l = r * 5
                        cross.move(to: CGPoint(x: sx - l, y: sy)); cross.addLine(to: CGPoint(x: sx + l, y: sy))
                        cross.move(to: CGPoint(x: sx, y: sy - l)); cross.addLine(to: CGPoint(x: sx, y: sy + l))
                        ctx.stroke(cross, with: .color(base.opacity(alpha * 0.55)), style: StrokeStyle(lineWidth: max(0.4, r * 0.35), lineCap: .round))
                    }
                }
            }
        }
        .allowsHitTesting(false)
    }
}

final class StarDustSim: ObservableObject {
    struct Particle {
        var x, y, z: Double
        var px, py, pz: Double
        var vx, vy, vz: Double
        var size: Double
        var age: Double = 0
        var life: Double
        var tint: Int
        var sparkle: Bool
        var burst: Bool
        var phase: Double
        var alpha: Double = 0
    }

    struct Ring {
        var center: CGPoint
        var age: Double = 0
        var life: Double
        var maxRadius: Double
        var tint: Int
        var radius: Double = 0
        var alpha: Double = 0
    }

    private(set) var particles: [Particle] = []
    private(set) var rings: [Ring] = []
    private var last: Double = 0
    private var lastBeat = 0
    private var beatsSeen = 0

    private func smooth(_ e0: Double, _ e1: Double, _ x: Double) -> Double {
        let t = max(0, min(1, (x - e0) / (e1 - e0)))
        return t * t * (3 - 2 * t)
    }

    func step(now: Double, size: CGSize, origin: UnitPoint, playing: Bool) {
        let dt = last == 0 ? 1.0 / 120 : min(1.0 / 20, now - last)
        last = now
        guard size.width > 0 else { return }
        let m = Motion.shared.sample()
        let focal = min(size.width, size.height) * 0.9
        let halfW = size.width / 2 / focal, halfH = size.height / 2 / focal

        // Ambient field.
        let wanted = playing ? 220 : 130
        let ambient = particles.reduce(0) { $0 + ($1.burst ? 0 : 1) }
        if ambient < wanted {
            for _ in 0..<min(8, wanted - ambient) {
                let z = Double.random(in: 1.2...4.5)
                let x = Double.random(in: -halfW...halfW) * z * 1.3
                let y = Double.random(in: -halfH...halfH) * z * 1.3
                particles.append(Particle(x: x, y: y, z: z, px: x, py: y, pz: z, vx: .random(in: -0.01...0.01), vy: .random(in: -0.03 ... -0.005), vz: 0,
                                          size: .random(in: 0.5...1.6), life: .random(in: 14...30),
                                          tint: Double.random(in: 0...1) < 0.55 ? -1 : Int.random(in: 0...2),
                                          sparkle: Double.random(in: 0...1) < 0.07, burst: false, phase: .random(in: 0...20)))
            }
        }

        // Beat: burst of sparks + a shockwave ring out of the cover.
        if playing && m.beatCount != lastBeat {
            lastBeat = m.beatCount
            beatsSeen += 1
            let ox = (origin.x * size.width - size.width / 2) / focal
            let oy = (origin.y * size.height - size.height / 2) / focal
            let z0 = 1.6
            let strength = 0.6 + Double(m.bass) * 0.8
            let n = 12 + Int(strength * 12)
            for i in 0..<n {
                let a = Double(i) / Double(n) * .pi * 2 + .random(in: -0.2...0.2)
                let elev = Double.random(in: -0.3...0.3)
                let sp = Double.random(in: 0.35...0.9) * strength
                particles.append(Particle(x: ox * z0, y: oy * z0, z: z0, px: ox * z0, py: oy * z0, pz: z0,
                                          vx: cos(a) * sp, vy: sin(a) * sp * 0.9 + elev * 0.2, vz: -Double.random(in: 0.2...0.7) * strength,
                                          size: .random(in: 0.7...1.8), life: .random(in: 1.4...2.4), tint: Int.random(in: 0...2),
                                          sparkle: Double.random(in: 0...1) < 0.25, burst: true, phase: .random(in: 0...20)))
            }
            if beatsSeen % 4 == 0 {
                rings.append(Ring(center: CGPoint(x: origin.x * size.width, y: origin.y * size.height), life: 1.8,
                                  maxRadius: min(size.width, size.height) * 0.6, tint: beatsSeen / 4 % 3))
            }
        } else if !playing {
            lastBeat = m.beatCount
        }

        let drift = 0.05 + 0.3 * Double(m.glide)
        for i in particles.indices {
            var p = particles[i]
            p.px = p.x; p.py = p.y; p.pz = p.z
            p.age += dt
            if p.burst {
                let damp = exp(-dt * 1.6)
                p.vx *= damp; p.vy *= damp; p.vz *= damp
                p.vy += 0.02 * dt   // a whisper of gravity
                p.x += p.vx * dt; p.y += p.vy * dt; p.z += p.vz * dt
                let f = p.age / p.life
                p.alpha = smooth(0, 0.05, p.age) * (1 - smooth(0.35, 1, f)) * (0.8 + 0.2 * sin(now * 2.5 + p.phase))
            } else {
                p.x += p.vx * dt; p.y += p.vy * dt
                p.z -= drift * dt
                let tw = 0.7 + 0.3 * sin(now * (0.8 + p.phase.truncatingRemainder(dividingBy: 1.2)) + p.phase)
                let depthFade = smooth(4.5, 3.6, p.z) * smooth(0.25, 0.7, p.z)
                let lifeFade = smooth(0, 1.5, p.age) * (1 - smooth(p.life - 2, p.life, p.age))
                p.alpha = tw * depthFade * lifeFade * (playing ? 0.9 : 0.55)
            }
            particles[i] = p
        }
        particles.removeAll { $0.age > $0.life || $0.z < 0.2 }
        if particles.count > 700 { particles.removeFirst(particles.count - 700) }

        for i in rings.indices {
            rings[i].age += dt
            let f = min(1, rings[i].age / rings[i].life)
            let eased = 1 - pow(1 - f, 3)
            rings[i].radius = 20 + eased * rings[i].maxRadius
            rings[i].alpha = (1 - f) * (1 - f) * smooth(0, 0.08, rings[i].age)
        }
        rings.removeAll { $0.age > $0.life }
    }
}
