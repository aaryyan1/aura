using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows.Media;

namespace Aura.Core;

/// <summary>Raw values are the shader's style numbers, so removed styles leave gaps.</summary>
public enum RimStyle { Plasma = 0, Neon = 1, Spectrum = 2, Aurora = 3, Ember = 5, Pulse = 6, Starlight = 7, Velvet = 8, Lava = 9, Halo = 10, Comets = 11, Smoke = 12 }

/// <summary>Raw values are the shader's mode numbers.</summary>
public enum VisualizerMode { GlassOrb = 13, Ripples = 16, Shards = 15, Drift = 14, Cover = 9, InfiniteZoom = 7, Kaleidoscope = 6, Galaxy = 8, Nebula = 0, Tunnel = 2, Liquid = 3, Warp = 4, Hyperspace = 5 }

public enum ColorMode { Artwork = 0, Custom = 1 }
public enum LyricsPosition { Bottom = 0, Top = 1 }
public enum StageLyricsStyle { Off = 0, Classic = 1, Scatter = 2, Pop = 3, Depth = 4, Float = 5, Wave = 6 }
/// <summary>How lyrics light up: a whole line at once, or each word as it is sung.</summary>
public enum LyricsTimingMode { Line = 0, Word = 1 }
public enum LyricsFont { Rounded, Display, Serif, Avenir, Futura, Condensed, Didot, Optima, Bodoni, Mono, Script }

public static class Enums
{
    public static readonly RimStyle[] RimStyles =
        { RimStyle.Plasma, RimStyle.Neon, RimStyle.Spectrum, RimStyle.Aurora, RimStyle.Ember, RimStyle.Pulse, RimStyle.Starlight, RimStyle.Velvet, RimStyle.Lava, RimStyle.Halo, RimStyle.Comets, RimStyle.Smoke };

    /// <summary>Menu order.</summary>
    public static readonly VisualizerMode[] Modes =
    {
        VisualizerMode.GlassOrb, VisualizerMode.Ripples, VisualizerMode.Shards, VisualizerMode.Drift, VisualizerMode.Cover,
        VisualizerMode.InfiniteZoom, VisualizerMode.Kaleidoscope, VisualizerMode.Galaxy, VisualizerMode.Nebula,
        VisualizerMode.Tunnel, VisualizerMode.Liquid, VisualizerMode.Warp, VisualizerMode.Hyperspace,
    };

    public static string Name(this VisualizerMode m) => m switch
    {
        VisualizerMode.GlassOrb => "Glass Orb 3D",
        VisualizerMode.InfiniteZoom => "Infinite Zoom",
        _ => m.ToString(),
    };

    public static string Name(this LyricsTimingMode m) => m == LyricsTimingMode.Line ? "Whole line" : "Word by word";

    public static string Name(this StageLyricsStyle s) => s == StageLyricsStyle.Depth ? "Depth 3D" : s.ToString();

    public static string Blurb(this StageLyricsStyle s) => s switch
    {
        StageLyricsStyle.Off => "No lyrics over the visuals",
        StageLyricsStyle.Classic => "One line with a karaoke fill",
        StageLyricsStyle.Scatter => "Each line lands somewhere new, tilted",
        StageLyricsStyle.Pop => "Words burst in big as they're sung",
        StageLyricsStyle.Depth => "Lines fly toward you from the distance",
        StageLyricsStyle.Float => "Words drift in and wander gently",
        _ => "A calm stack with a rolling swell of light",
    };

    public static string Name(this LyricsFont f) => f switch
    {
        LyricsFont.Rounded => "Rounded",
        LyricsFont.Display => "Display",
        LyricsFont.Serif => "Serif",
        LyricsFont.Avenir => "Modern",
        LyricsFont.Futura => "Geometric",
        LyricsFont.Condensed => "Condensed",
        LyricsFont.Didot => "Fashion",
        LyricsFont.Optima => "Elegant",
        LyricsFont.Bodoni => "Classic",
        LyricsFont.Mono => "Mono",
        _ => "Script",
    };

    /// <summary>Windows fonts with the closest character to each Mac typeface (all ship with Windows 10/11).</summary>
    /// <summary>The bundled OFL fonts that stand in for the Mac's system fonts (see Assets/Fonts).</summary>
    public static (FontFamily family, System.Windows.FontWeight weight, double scale) Face(this LyricsFont f) => f switch
    {
        LyricsFont.Rounded => (UI.Fonts.Get("Nunito"), System.Windows.FontWeights.Black, 1.0),
        LyricsFont.Display => (UI.Fonts.Get("Inter"), System.Windows.FontWeights.Black, 1.0),
        LyricsFont.Serif => (UI.Fonts.Get("Source Serif 4 14pt"), System.Windows.FontWeights.Black, 1.0),
        LyricsFont.Avenir => (UI.Fonts.Get("Nunito Sans Normal"), System.Windows.FontWeights.Black, 1.0),
        LyricsFont.Futura => (UI.Fonts.Get("Jost"), System.Windows.FontWeights.Black, 1.0),
        LyricsFont.Condensed => (UI.Fonts.Get("Oswald"), System.Windows.FontWeights.Bold, 1.12),
        LyricsFont.Didot => (UI.Fonts.Get("Playfair Display"), System.Windows.FontWeights.Black, 1.0),
        LyricsFont.Optima => (UI.Fonts.Get("Marcellus"), System.Windows.FontWeights.Normal, 1.0),
        LyricsFont.Bodoni => (UI.Fonts.Get("Bodoni Moda 11pt"), System.Windows.FontWeights.Black, 1.0),
        LyricsFont.Mono => (UI.Fonts.Get("JetBrains Mono"), System.Windows.FontWeights.ExtraBold, 1.0),
        _ => (UI.Fonts.Get("Great Vibes"), System.Windows.FontWeights.Normal, 1.2),
    };
}

/// <summary>Settings persisted to %LOCALAPPDATA%\Aura\settings.json. Keys and defaults match the Mac app.</summary>
public sealed class AppSettings : INotifyPropertyChanged
{
    public static AppSettings Shared { get; } = Load();

    public event PropertyChangedEventHandler? PropertyChanged;

    private static string Dir => App.LogDir;
    private static string FilePath => Path.Combine(Dir, "settings.json");

    private JsonObject _data = new();
    private Timer? _saveTimer;

    private static AppSettings Load()
    {
        var s = new AppSettings();
        try
        {
            if (File.Exists(FilePath) && JsonNode.Parse(File.ReadAllText(FilePath)) is JsonObject obj) s._data = obj;
        }
        catch { }
        return s;
    }

    private T Get<T>(T def, [CallerMemberName] string key = "")
    {
        key = KeyFor(key);
        lock (_data) { try { if (_data.TryGetPropertyValue(key, out var n) && n != null) return n.GetValue<T>(); } catch { } }
        return def;
    }

    /// <summary>A stored table of numbers, such as each song's lyric offset.</summary>
    public Dictionary<string, double> GetMap(string key)
    {
        var map = new Dictionary<string, double>();
        lock (_data)
        {
            if (_data[key] is JsonObject o)
                foreach (var (k, v) in o) { try { if (v != null) map[k] = v.GetValue<double>(); } catch { } }
        }
        return map;
    }

    public void SetMap(string key, IReadOnlyDictionary<string, double> map)
    {
        lock (_data) _data[key] = new JsonObject(map.Select(kv => KeyValuePair.Create(kv.Key, (JsonNode?)JsonValue.Create(kv.Value))));
        SaveSoon();
    }

    private void Set<T>(T value, [CallerMemberName] string key = "")
    {
        var k = KeyFor(key);
        lock (_data) _data[k] = JsonValue.Create(value);
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(key));
        SaveSoon();
    }

    private void SaveSoon()
    {
        _saveTimer?.Dispose();
        _saveTimer = new Timer(_ => Save(), null, 400, Timeout.Infinite);
    }

    /// <summary>Property names are the Mac UserDefaults keys with the first letter upper-cased.</summary>
    private static string KeyFor(string prop) => prop switch
    {
        nameof(CustomColor1) => "customColor1",
        nameof(CustomColor2) => "customColor2",
        nameof(CustomColor3) => "customColor3",
        _ => char.ToLowerInvariant(prop[0]) + prop[1..],
    };

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Dir);
            string json;
            lock (_data) json = _data.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
            File.WriteAllText(FilePath, json);
        }
        catch { }
    }

    // Rim glow
    public bool RimEnabled { get => Get(true); set => Set(value); }
    public int RimStyleRaw { get => Get((int)Core.RimStyle.Plasma, "RimStyle"); set => Set(value, "RimStyle"); }
    public RimStyle RimStyle { get => Enum.IsDefined((RimStyle)RimStyleRaw) ? (RimStyle)RimStyleRaw : RimStyle.Plasma; set => RimStyleRaw = (int)value; }
    public double RimThickness { get => Get(60.0); set => Set(value); }
    public double RimIntensity { get => Get(0.9); set => Set(value); }
    public double RimSpeed { get => Get(1.0); set => Set(value); }
    public bool RimOnlyWhenPlaying { get => Get(true); set => Set(value); }
    public bool RimAllScreens { get => Get(true); set => Set(value); }

    // Colours
    public ColorMode ColorMode { get => (ColorMode)Get(0); set => Set((int)value); }
    public string CustomColor1 { get => Get("#8A5CFF"); set => Set(value); }
    public string CustomColor2 { get => Get("#21D4FD"); set => Set(value); }
    public string CustomColor3 { get => Get("#FF4FA3"); set => Set(value); }

    // Audio
    public bool AudioReactive { get => Get(true); set => Set(value); }
    public double Sensitivity { get => Get(1.0); set => Set(value); }

    // Visualizer
    public double VizSpeed { get => Get(1.0); set => Set(value); }
    public LyricsFont LyricsFont { get => (LyricsFont)Math.Clamp(Get(0), 0, 10); set => Set((int)value); }
    public double StageLyricsScale { get => Get(1.0); set => Set(value); }
    public StageLyricsStyle StageLyricsStyle { get => (StageLyricsStyle)Math.Clamp(Get((int)Core.StageLyricsStyle.Depth), 0, 6); set => Set((int)value); }
    public VisualizerMode VisualizerMode
    {
        get { var v = (VisualizerMode)Get((int)Core.VisualizerMode.GlassOrb); return Enum.IsDefined(v) ? v : Core.VisualizerMode.GlassOrb; }
        set => Set((int)value);
    }
    public bool BackgroundVisuals { get => Get(true); set => Set(value); }

    // Artwork effects
    public bool ArtTilt { get => Get(true); set => Set(value); }
    public bool ArtKenBurns { get => Get(true); set => Set(value); }
    public bool ArtReflection { get => Get(true); set => Set(value); }
    public bool StarDust { get => Get(true); set => Set(value); }
    public bool ArtVinyl { get => Get(true); set => Set(value); }

    // Lyrics
    public bool FloatingLyrics { get => Get(false); set => Set(value); }
    public LyricsPosition FloatingLyricsPosition { get => (LyricsPosition)Get(0); set => Set((int)value); }
    public double FloatingLyricsSize { get => Get(30.0); set => Set(value); }
    public LyricsTimingMode LyricsTiming { get => (LyricsTimingMode)Math.Clamp(Get((int)LyricsTimingMode.Word), 0, 1); set => Set((int)value); }
    /// <summary>Listen for the singer and shift lyrics that are early or late (LyricSync).</summary>
    public bool LyricsAutoSync { get => Get(true); set => Set(value); }

    // Sources
    public bool SrcAppleMusic { get => Get(true); set => Set(value); }
    public bool SrcSpotify { get => Get(true); set => Set(value); }
    public bool SrcYouTubeBrowser { get => Get(true); set => Set(value); }
    /// <summary>Music videos on youtube.com (not YouTube Music).</summary>
    public bool SrcYouTubeVideo { get => Get(true); set => Set(value); }
    public bool SrcYouTubeDesktop { get => Get(true); set => Set(value); }
    /// <summary>Windows only: any other app that publishes to the system media controls.</summary>
    public bool SrcOtherApps { get => Get(true); set => Set(value); }
    public int YtDesktopPort { get => Get(26538); set => Set(value); }
    public string YtDesktopToken { get => Get(""); set => Set(value); }

    // Library
    public string[] LibraryPaths
    {
        get
        {
            try { if (_data["libraryPaths"] is JsonArray a) return a.Select(n => n?.GetValue<string>() ?? "").Where(s => s.Length > 0).ToArray(); } catch { }
            return Array.Empty<string>();
        }
        set
        {
            _data["libraryPaths"] = new JsonArray(value.Select(v => (JsonNode)JsonValue.Create(v)!).ToArray());
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(LibraryPaths)));
            Save();
        }
    }

    public static Color ParseHex(string hex)
    {
        var s = hex.Trim().TrimStart('#');
        if (s.Length != 6 || !uint.TryParse(s, System.Globalization.NumberStyles.HexNumber, null, out var v)) return Colors.White;
        return Color.FromRgb((byte)(v >> 16), (byte)(v >> 8), (byte)v);
    }

    public static string ToHex(Color c) => $"#{c.R:X2}{c.G:X2}{c.B:X2}";
}
