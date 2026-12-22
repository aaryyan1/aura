import SwiftUI
import Combine

/// A UserDefaults-backed property that publishes changes through the enclosing ObservableObject.
@propertyWrapper
struct Pref<Value> {
    let key: String
    let defaultValue: Value

    init(wrappedValue: Value, _ key: String) {
        self.key = key
        self.defaultValue = wrappedValue
    }

    static subscript<T: ObservableObject>(
        _enclosingInstance object: T,
        wrapped wrappedKeyPath: ReferenceWritableKeyPath<T, Value>,
        storage storageKeyPath: ReferenceWritableKeyPath<T, Pref<Value>>
    ) -> Value where T.ObjectWillChangePublisher == ObservableObjectPublisher {
        get {
            let pref = object[keyPath: storageKeyPath]
            return UserDefaults.standard.object(forKey: pref.key) as? Value ?? pref.defaultValue
        }
        set {
            object.objectWillChange.send()
            UserDefaults.standard.set(newValue, forKey: object[keyPath: storageKeyPath].key)
        }
    }

    @available(*, unavailable, message: "Pref can only be used inside an ObservableObject class")
    var wrappedValue: Value {
        get { fatalError() }
        set { fatalError() }
    }
}

/// Raw values are the shader's style numbers and what is stored in UserDefaults, so removed styles leave gaps.
enum RimStyle: Int, CaseIterable, Identifiable {
    case plasma = 0, neon = 1, spectrum = 2, aurora = 3, ember = 5, pulse = 6, starlight = 7, velvet = 8
    case lava = 9, halo = 10, comets = 11, smoke = 12
    var id: Int { rawValue }
    var name: String {
        switch self {
        case .plasma: return "Plasma"
        case .neon: return "Neon"
        case .spectrum: return "Spectrum"
        case .aurora: return "Aurora"
        case .ember: return "Ember"
        case .pulse: return "Pulse"
        case .starlight: return "Starlight"
        case .velvet: return "Velvet"
        case .lava: return "Lava"
        case .halo: return "Halo"
        case .comets: return "Comets"
        case .smoke: return "Smoke"
        }
    }
    var symbol: String {
        switch self {
        case .plasma: return "drop.fill"
        case .neon: return "light.max"
        case .spectrum: return "chart.bar.fill"
        case .aurora: return "wind"
        case .ember: return "flame.fill"
        case .pulse: return "waveform.path.ecg"
        case .starlight: return "sparkles"
        case .velvet: return "scribble.variable"
        case .lava: return "drop.circle.fill"
        case .halo: return "circle.dotted.circle"
        case .comets: return "moon.stars.fill"
        case .smoke: return "smoke.fill"
        }
    }
}

/// Raw values are the shader's mode numbers and what is stored in UserDefaults.
enum VisualizerMode: Int, CaseIterable, Identifiable {
    case glassOrb = 13, ripples = 16, shards = 15, drift = 14
    case cover = 9, infiniteZoom = 7, kaleidoscope = 6, galaxy = 8, nebula = 0, tunnel = 2
    case liquid = 3, starfield = 4, hyperspace = 5
    var id: Int { rawValue }
    var name: String {
        switch self {
        case .nebula: return "Nebula"
        case .tunnel: return "Tunnel"
        case .liquid: return "Liquid"
        case .starfield: return "Warp"
        case .hyperspace: return "Hyperspace"
        case .kaleidoscope: return "Kaleidoscope"
        case .infiniteZoom: return "Infinite Zoom"
        case .galaxy: return "Galaxy"
        case .cover: return "Cover"
        case .glassOrb: return "Glass Orb 3D"
        case .drift: return "Drift"
        case .shards: return "Shards"
        case .ripples: return "Ripples"
        }
    }
    var symbol: String {
        switch self {
        case .nebula: return "cloud.fill"
        case .tunnel: return "circle.circle"
        case .liquid: return "drop.halffull"
        case .starfield: return "star.fill"
        case .hyperspace: return "airplane"
        case .kaleidoscope: return "seal.fill"
        case .infiniteZoom: return "square.on.square"
        case .galaxy: return "hurricane"
        case .cover: return "photo.fill"
        case .glassOrb: return "circle.lefthalf.filled"
        case .drift: return "rectangle.stack.fill"
        case .shards: return "square.split.diagonal.2x2.fill"
        case .ripples: return "water.waves"
        }
    }
}

enum ColorMode: Int, CaseIterable, Identifiable {
    case artwork, custom
    var id: Int { rawValue }
    var name: String { self == .artwork ? "Album Art" : "Custom" }
}

enum LyricsPosition: Int, CaseIterable, Identifiable {
    case bottom, top
    var id: Int { rawValue }
    var name: String { self == .bottom ? "Bottom" : "Top" }
}

final class AppSettings: ObservableObject {
    static let shared = AppSettings()

    // Rim glow
    @Pref("rimEnabled") var rimEnabled = true
    @Pref("rimStyle") var rimStyleRaw = RimStyle.plasma.rawValue
    @Pref("rimThickness") var rimThickness: Double = 60
    @Pref("rimIntensity") var rimIntensity: Double = 0.9
    @Pref("rimSpeed") var rimSpeed: Double = 1.0
    @Pref("rimOnlyWhenPlaying") var rimOnlyWhenPlaying = true
    @Pref("rimAllScreens") var rimAllScreens = true

    // Colors
    @Pref("colorMode") var colorModeRaw = ColorMode.artwork.rawValue
    @Pref("customColor1") var customColor1Hex = "#8A5CFF"
    @Pref("customColor2") var customColor2Hex = "#21D4FD"
    @Pref("customColor3") var customColor3Hex = "#FF4FA3"

    // Audio
    @Pref("audioReactive") var audioReactive = true
    @Pref("sensitivity") var sensitivity: Double = 1.0

    // Visualizer
    @Pref("vizSpeed") var vizSpeed: Double = 1.0
    @Pref("lyricsFont") var lyricsFontRaw = LyricsFont.rounded.rawValue
    @Pref("stageLyricsScale") var stageLyricsScale: Double = 1.0
    @Pref("stageLyricsStyle") var stageLyricsStyleRaw = StageLyricsStyle.depth.rawValue
    @Pref("visualizerMode") var visualizerModeRaw = VisualizerMode.glassOrb.rawValue
    @Pref("backgroundVisuals") var backgroundVisuals = true

    // Artwork effects
    @Pref("artTilt") var artTilt = true
    @Pref("artKenBurns") var artKenBurns = true
    @Pref("artReflection") var artReflection = true
    @Pref("starDust") var starDust = true
    @Pref("artVinyl") var artVinyl = true

    // Lyrics
    @Pref("floatingLyrics") var floatingLyrics = false
    @Pref("floatingLyricsPosition") var floatingLyricsPositionRaw = LyricsPosition.bottom.rawValue
    @Pref("floatingLyricsSize") var floatingLyricsSize: Double = 30
    @Pref("lyricsOffset") var lyricsOffset: Double = 0   // legacy global offset; sync is per song now (LyricSync)
    @Pref("lyricsTiming") var lyricsTimingRaw = LyricsTimingMode.word.rawValue
    @Pref("lyricsAutoSync") var lyricsAutoSync = true

    // Sources
    @Pref("srcAppleMusic") var srcAppleMusic = true
    @Pref("srcSpotify") var srcSpotify = true
    @Pref("srcYouTubeBrowser") var srcYouTubeBrowser = true
    @Pref("srcYouTubeVideo") var srcYouTubeVideo = true
    /// Play the music video in Aura (muted, in step with the browser) instead of its thumbnail.
    @Pref("musicVideo") var musicVideo = true
    /// Glow, borders and visualizer colours follow what's on screen in the video.
    @Pref("videoColors") var videoColors = true
    @Pref("srcYouTubeDesktop") var srcYouTubeDesktop = true
    @Pref("ytDesktopPort") var ytDesktopPort = 26538
    @Pref("ytDesktopToken") var ytDesktopToken = ""

    // Library
    @Pref("libraryPaths") var libraryPaths: [String] = []

    var rimStyle: RimStyle {
        get { RimStyle(rawValue: rimStyleRaw) ?? .plasma }
        set { rimStyleRaw = newValue.rawValue }
    }
    var colorMode: ColorMode {
        get { ColorMode(rawValue: colorModeRaw) ?? .artwork }
        set { colorModeRaw = newValue.rawValue }
    }
    var lyricsFont: LyricsFont {
        get { LyricsFont(rawValue: lyricsFontRaw) ?? .rounded }
        set { lyricsFontRaw = newValue.rawValue }
    }
    var stageLyricsStyle: StageLyricsStyle {
        get { StageLyricsStyle(rawValue: stageLyricsStyleRaw) ?? .depth }
        set { stageLyricsStyleRaw = newValue.rawValue }
    }
    var visualizerMode: VisualizerMode {
        get { VisualizerMode(rawValue: visualizerModeRaw) ?? .glassOrb }
        set { visualizerModeRaw = newValue.rawValue }
    }
    var lyricsTiming: LyricsTimingMode {
        get { LyricsTimingMode(rawValue: lyricsTimingRaw) ?? .word }
        set { lyricsTimingRaw = newValue.rawValue }
    }
    var floatingLyricsPosition: LyricsPosition {
        get { LyricsPosition(rawValue: floatingLyricsPositionRaw) ?? .bottom }
        set { floatingLyricsPositionRaw = newValue.rawValue }
    }

    var customColor1: Color {
        get { Color(hex: customColor1Hex) }
        set { customColor1Hex = newValue.hexString }
    }
    var customColor2: Color {
        get { Color(hex: customColor2Hex) }
        set { customColor2Hex = newValue.hexString }
    }
    var customColor3: Color {
        get { Color(hex: customColor3Hex) }
        set { customColor3Hex = newValue.hexString }
    }
}

extension Color {
    init(hex: String) {
        self.init(nsColor: NSColor(hex: hex))
    }
    var hexString: String {
        NSColor(self).hexString
    }
}

extension NSColor {
    convenience init(hex: String) {
        var s = hex.trimmingCharacters(in: .whitespaces)
        if s.hasPrefix("#") { s.removeFirst() }
        var v: UInt64 = 0
        Scanner(string: s).scanHexInt64(&v)
        let r = CGFloat((v >> 16) & 0xFF) / 255
        let g = CGFloat((v >> 8) & 0xFF) / 255
        let b = CGFloat(v & 0xFF) / 255
        self.init(srgbRed: r, green: g, blue: b, alpha: 1)
    }
    var hexString: String {
        let c = usingColorSpace(.sRGB) ?? self
        let r = Int(round(c.redComponent * 255)), g = Int(round(c.greenComponent * 255)), b = Int(round(c.blueComponent * 255))
        return String(format: "#%02X%02X%02X", max(0, min(255, r)), max(0, min(255, g)), max(0, min(255, b)))
    }
    var simd: SIMD4<Float> {
        let c = usingColorSpace(.sRGB) ?? self
        return SIMD4(Float(c.redComponent), Float(c.greenComponent), Float(c.blueComponent), 1)
    }
}
