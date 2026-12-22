using System.ComponentModel;
using System.Windows;
using System.Windows.Media.Imaging;
using Aura.Audio;
using Aura.Lyrics;
using Aura.Players;
using Aura.Visuals;

namespace Aura.Core;

public enum LyricsState { Idle, Loading, NotFound, Loaded }

/// <summary>
/// Polls every music source, picks the one that's playing, and publishes track, artwork, colours and lyrics.
/// Port of NowPlayingCenter.swift, including its artwork/lyrics reconciliation and timing fixes (§8).
/// Published properties change on the UI thread only.
/// </summary>
public sealed class NowPlayingCenter : INotifyPropertyChanged
{
    public static NowPlayingCenter Shared { get; } = new();
    public event PropertyChangedEventHandler? PropertyChanged;

    public TrackInfo? Track { get; private set; }
    public bool IsPlaying { get; private set; }
    public SourceKind? Source { get; private set; }
    public string SourceDetail { get; private set; } = "";
    public BitmapSource? Artwork { get; private set; }
    /// <summary>Changes whenever a different cover is shown (cheap identity for renderers).</summary>
    public int ArtworkVersion { get; private set; }
    public Palette Palette { get; private set; } = Palette.Default;
    public LyricsData? Lyrics { get; private set; }
    public LyricsState LyricsState { get; private set; } = LyricsState.Idle;
    public string? Hint { get; private set; }
    public IReadOnlyList<string> Detected { get; private set; } = Array.Empty<string>();
    /// <summary>False when the active player never reports a timeline (progress bar hidden, lyrics unsynced).</summary>
    public bool TimingKnown { get; private set; } = true;
    public bool CanSeek { get; private set; }

    public LocalPlayer LocalPlayer { get; } = new();

    private List<(IMediaSource src, string name)> _sources = new();
    private (IMediaSource src, string key)? _active;
    private readonly SerialQueue _queue = new("aura.poll");
    private readonly SerialQueue _artQueue = new("aura.artwork");
    private Timer? _timer;
    private double _basePosition;
    private double _baseTime = Clock.Now;
    private string? _lastTrackId;
    private readonly Dictionary<string, DateTime> _playStarted = new();
    private readonly Dictionary<string, LyricsData?> _lyricsCache = new();
    private string? _lyricsShownKey;
    private bool _trackChangedSinceSync = true;
    public bool Demo { get; private set; }

    private NowPlayingCenter()
    {
        _sources = new()
        {
            (new LocalPlayerSource(LocalPlayer), "local"),
            (new YouTubeDesktopSource(), "ytdesktop"),
            (new SmtcSource(PollSoon), "smtc"),
        };
    }

    private void Raise(params string[] names)
    {
        foreach (var n in names) PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(n));
    }

    private static void Ui(Action a) => Application.Current?.Dispatcher.BeginInvoke(a);

    public void Start()
    {
        if (_timer != null) return;
        _timer = new Timer(_ => _queue.Async(PollAll), null, 0, 1000);
    }

    /// <summary>Current playback position, interpolated between polls.</summary>
    public double Position
    {
        get
        {
            if (Track == null) return 0;
            var p = IsPlaying ? _basePosition + (Clock.Now - _baseTime) : _basePosition;
            return Track.Duration > 0 ? Math.Clamp(p, 0, Track.Duration) : Math.Max(0, p);
        }
    }

    /// <summary>Lines light up a hair early (like a singer's breath), which reads as "in time" to the eye.</summary>
    /// <remarks>Uses this song's sync offset (automatic or the user's), eased so changes never make lyrics jump.</remarks>
    public double LyricsTime => Position + LyricSync.Shared.Offset() + 0.08;

    /// <summary>The lyrics' song key as a number, for matching vocal-tracking data.</summary>
    public long? LyricsKeyHash { get; private set; }

    /// <summary>Publishes the interpolated song clock for audio threads (vocal tracking reads it).</summary>
    private void PushClock() => SongClock.Shared.Set(LyricsKeyHash ?? 0, Position, Clock.Now, IsPlaying && Track != null);

    // ---------- Controls ----------

    public void PlayPause() { Control((s, k) => s.PlayPause(k)); FlipPlayingOptimistically(); }
    public void Next() => Control((s, k) => s.Next(k));
    public void Previous() => Control((s, k) => s.Previous(k));

    public void Seek(double seconds)
    {
        _basePosition = seconds;
        _baseTime = Clock.Now;
        PushClock();
        Control((s, k) => s.Seek(k, seconds));
    }

    private void Control(Action<IMediaSource, string> action)
    {
        _queue.Async(() =>
        {
            if (_active is { } a) action(a.src, a.key);
            else if (LocalPlayer.Queue.Count > 0) action(_sources[0].src, "local");
            _queue.After(0.3, PollAll);
        });
    }

    private void FlipPlayingOptimistically()
    {
        if (Track == null) return;
        _basePosition = Position;
        _baseTime = Clock.Now;
        IsPlaying = !IsPlaying;
        AudioAnalyzer.Shared.IsPlayingHint = IsPlaying;
        PushClock();
        Raise(nameof(IsPlaying));
    }

    private void PollSoon() => _queue.After(0.15, PollAll);

    // ---------- Polling (poll thread) ----------

    private void PollAll()
    {
        if (Demo) return;
        var snaps = new List<(IMediaSource src, PlaybackSnapshot snap)>();
        foreach (var (s, _) in _sources)
        {
            if (!s.IsEnabled) continue;
            var before = DateTime.UtcNow;
            IReadOnlyList<PlaybackSnapshot> got;
            try { got = s.Poll(); } catch { continue; }
            var mid = before + (DateTime.UtcNow - before) / 2;
            foreach (var snap in got) { snap.CapturedAt = mid; snaps.Add((s, snap)); }
        }
        // The YouTube Music desktop API beats that app's own SMTC session (exact position, cover URL).
        if (snaps.Any(x => x.snap.Key == YouTubeDesktopSource.Key))
        {
            var yt = snaps.First(x => x.snap.Key == YouTubeDesktopSource.Key).snap.Track?.Title;
            snaps.RemoveAll(x => x.snap.Key != YouTubeDesktopSource.Key && x.snap.Source == SourceKind.YouTubeMusic && x.snap.Track?.Title == yt);
        }

        var now = DateTime.UtcNow;
        foreach (var (_, snap) in snaps)
        {
            if (snap.IsPlaying && snap.PlayStateKnown) { if (!_playStarted.ContainsKey(snap.Key)) _playStarted[snap.Key] = now; }
            else _playStarted.Remove(snap.Key);
        }

        // Keep the active player while it plays; otherwise the most recently started; then any with a track.
        var confident = snaps.Where(x => x.snap.IsPlaying && x.snap.PlayStateKnown && x.snap.Track != null).ToList();
        (IMediaSource src, PlaybackSnapshot snap)? chosen = null;
        if (_active is { } a && confident.FirstOrDefault(x => x.snap.Key == a.key) is { src: not null } keep) chosen = keep;
        else if (confident.Count > 0) chosen = confident.MaxBy(x => _playStarted.TryGetValue(x.snap.Key, out var d) ? d : DateTime.MinValue);
        else if (snaps.FirstOrDefault(x => x.snap.IsPlaying && x.snap.Track != null) is { src: not null } guess) chosen = guess;
        else if (_active is { } a2 && snaps.FirstOrDefault(x => x.snap.Key == a2.key && x.snap.Track != null) is { src: not null } paused) chosen = paused;
        else if (snaps.FirstOrDefault(x => x.snap.Track != null) is { src: not null } any) chosen = any;

        var hint = chosen?.snap.Hint ?? snaps.Select(x => x.snap.Hint).FirstOrDefault(h => h != null);
        var detected = snaps.Where(x => x.snap.Track != null).Select(x => x.snap.Detail.Length > 0 ? $"{x.snap.Source.Name()} · {x.snap.Detail}".Replace("YouTube Music · YouTube Music · ", "YouTube Music · ") : x.snap.Source.Name()).Distinct().ToList();
        _active = chosen is { } c ? (c.src, c.snap.Key) : null;
        var snapC = chosen?.snap;
        var newTrack = snapC?.Track;
        bool trackChanged = newTrack?.Id != _lastTrackId;
        _lastTrackId = newTrack?.Id;
        bool canSeek = chosen is { } cc && cc.src.CanSeek(cc.snap.Key);

        Ui(() => Apply(snapC, hint, detected, canSeek));

        UpdateArtwork(newTrack, chosen);

        Ui(() => ReconcileLyrics(newTrack));
        if (trackChanged && newTrack != null)
        {
            foreach (var d in new[] { 0.15, 0.4, 0.8, 1.3, 2.0 }) _queue.After(d, PollAll);
        }
    }

    // ---------- Artwork (poll thread) ----------

    private sealed record ArtEntry(BitmapSource Image, Palette Palette, byte[] Data, string Album);
    private readonly Dictionary<string, ArtEntry> _artCache = new();
    private readonly List<string> _artOrder = new();
    private readonly Dictionary<string, int> _artFailures = new();
    private readonly HashSet<string> _artInFlight = new();
    private readonly Dictionary<string, List<DateTime>> _artRecheck = new();
    private string? _wantedArtKey, _shownArtKey;
    private ArtEntry? _shownArt;

    private static string ArtKey(TrackInfo t, string srcKey) => $"{srcKey}|" + (t.ArtworkUrl ?? t.Id);

    private void UpdateArtwork(TrackInfo? track, (IMediaSource src, PlaybackSnapshot snap)? source)
    {
        if (track == null || source == null)
        {
            _wantedArtKey = null;
            if (_shownArtKey != null) { _shownArtKey = null; _shownArt = null; PublishArt(null, null); }
            return;
        }
        var t = track;
        var (src, snap) = source.Value;
        var key = ArtKey(t, snap.Key);
        _wantedArtKey = key;
        bool recheckDue = _artRecheck.TryGetValue(key, out var rl) && rl.Count > 0 && rl[0] <= DateTime.UtcNow;
        if (key == _shownArtKey && !recheckDue) return;
        if (key != _shownArtKey && _artCache.TryGetValue(key, out var cached) && !_artRecheck.ContainsKey(key))
        {
            Show(cached, key, t.Id);
            if (t.ArtworkUrl == null) ScheduleRechecks(key, 0.8, 2);
            return;
        }
        if (_artInFlight.Contains(key)) return;
        if (key != _shownArtKey && _artFailures.GetValueOrDefault(key) >= 4)
        {
            // This track really has no cover: show the placeholder rather than another song's art.
            _shownArtKey = key; _shownArt = null;
            PublishArt(null, t.Id);
            return;
        }
        if (recheckDue) { rl!.RemoveAt(0); if (rl.Count == 0) _artRecheck.Remove(key); }
        _artInFlight.Add(key);
        var previous = _shownArt;

        void Finish(byte[]? data)
        {
            ArtEntry? entry = null;
            if (data != null)
            {
                var img = Decode(data);
                if (img != null) entry = new ArtEntry(img, PaletteExtractor.Extract(img), data, t.Album);
            }
            _queue.Async(() =>
            {
                _artInFlight.Remove(key);
                if (entry == null) { _artFailures[key] = _artFailures.GetValueOrDefault(key) + 1; return; }
                // Another song's exact cover for a song from a different album: the player hasn't caught up yet.
                if (previous != null && key != _shownArtKey && previous.Data.AsSpan().SequenceEqual(entry.Data) && previous.Album != t.Album)
                {
                    _artFailures[key] = _artFailures.GetValueOrDefault(key) + 1;
                    if (_artFailures[key] < 4) return;
                }
                _artFailures.Remove(key);
                bool changed = !_artCache.TryGetValue(key, out var old) || !old.Data.AsSpan().SequenceEqual(entry.Data);
                _artCache[key] = entry;
                _artOrder.Remove(key);
                _artOrder.Add(key);
                if (_artOrder.Count > 40) { _artCache.Remove(_artOrder[0]); _artOrder.RemoveAt(0); }
                // Fresh arrival on this song: confirm again from now (a timetable left from an earlier visit is stale).
                if (t.ArtworkUrl == null && _shownArtKey != key) ScheduleRechecks(key, 0.8, 2, 4);
                if (_wantedArtKey == key && (changed || _shownArtKey != key)) Show(entry, key, t.Id);
            });
        }

        if (t.ArtworkUrl != null) _artQueue.Async(() => Finish(SafeArt(src, t, snap.Key)));
        else Finish(SafeArt(src, t, snap.Key));
    }

    private static byte[]? SafeArt(IMediaSource s, TrackInfo t, string key)
    {
        try { return s.Artwork(t, key); } catch { return null; }
    }

    public static BitmapSource? Decode(byte[] data)
    {
        try
        {
            var bi = new BitmapImage();
            bi.BeginInit();
            bi.CacheOption = BitmapCacheOption.OnLoad;
            bi.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
            bi.StreamSource = new MemoryStream(data);
            bi.DecodePixelWidth = 0;
            bi.EndInit();
            BitmapSource src = bi;
            // Huge covers waste GPU memory; 1024 px is plenty with mipmaps.
            if (src.PixelWidth > 1024)
            {
                var s = 1024.0 / src.PixelWidth;
                src = new TransformedBitmap(src, new System.Windows.Media.ScaleTransform(s, s));
            }
            var conv = new FormatConvertedBitmap(src, System.Windows.Media.PixelFormats.Bgra32, null, 0);
            var wb = new WriteableBitmap(conv);
            wb.Freeze();
            return wb;
        }
        catch { return null; }
    }

    private void ScheduleRechecks(string key, params double[] delays)
    {
        var now = DateTime.UtcNow;
        _artRecheck[key] = delays.Select(d => now.AddSeconds(d)).ToList();
        foreach (var d in delays) _queue.After(d + 0.02, PollAll);
    }

    private void Show(ArtEntry e, string key, string trackId)
    {
        _shownArtKey = key;
        _shownArt = e;
        PublishArt(e, trackId);
    }

    private void PublishArt(ArtEntry? e, string? trackId)
    {
        Ui(() =>
        {
            // Never paint a cover onto a different song than the one it was fetched for.
            if (trackId != null && Track != null && Track.Id != trackId) return;
            Artwork = e?.Image;
            ArtworkVersion++;
            Palette = e?.Palette ?? Palette.Default;
            Raise(nameof(Artwork), nameof(ArtworkVersion), nameof(Palette));
        });
    }

    // ---------- Apply (UI thread) ----------

    private void Apply(PlaybackSnapshot? snap, string? hint, List<string> detected, bool canSeek)
    {
        if (Hint != hint) { Hint = hint; Raise(nameof(Hint)); }
        if (!Detected.SequenceEqual(detected)) { Detected = detected; Raise(nameof(Detected)); }
        if (CanSeek != canSeek) { CanSeek = canSeek; Raise(nameof(CanSeek)); }
        if (snap?.Track is not TrackInfo t)
        {
            if (Track != null) { Track = null; Raise(nameof(Track)); }
            if (IsPlaying) { IsPlaying = false; Raise(nameof(IsPlaying)); }
            if (Source != null) { Source = null; Raise(nameof(Source)); }
            AudioAnalyzer.Shared.IsPlayingHint = false;
            PushClock();
            return;
        }
        if (Track != t)
        {
            if (Track?.Id != t.Id) _trackChangedSinceSync = true;
            Track = t;
            Raise(nameof(Track));
        }
        if (Source != snap.Source) { Source = snap.Source; Raise(nameof(Source)); }
        if (SourceDetail != snap.Detail) { SourceDetail = snap.Detail; Raise(nameof(SourceDetail)); }
        if (IsPlaying != snap.IsPlaying) { IsPlaying = snap.IsPlaying; Raise(nameof(IsPlaying)); }
        AudioAnalyzer.Shared.IsPlayingHint = snap.IsPlaying;
        bool timing = !snap.PositionUnknown && t.Duration > 0;
        if (TimingKnown != timing) { TimingKnown = timing; Raise(nameof(TimingKnown)); }

        if (snap.PlayStateKnown && timing)
        {
            var nowT = Clock.Now;
            double measured = snap.Position + (snap.IsPlaying ? (DateTime.UtcNow - snap.CapturedAt).TotalSeconds : 0);
            double predicted = Position;
            double err = measured - predicted;
            bool coarse = snap.Position == Math.Round(snap.Position);
            if (!snap.IsPlaying || _trackChangedSinceSync || Math.Abs(err) > (coarse ? 1.1 : 0.3))
            {
                _basePosition = measured;
                _baseTime = nowT;
            }
            else if (!coarse && Math.Abs(err) > 0.03)
            {
                // Small drift: ease toward the truth so lyrics never visibly jump.
                _basePosition = predicted + err * 0.35;
                _baseTime = nowT;
            }
            _trackChangedSinceSync = false;
        }
        else
        {
            _basePosition = 0;
            _baseTime = Clock.Now;
        }
        PushClock();
    }

    // ---------- Lyrics (UI thread) ----------

    public static string LyricsKey(TrackInfo t)
    {
        if (t.FilePath != null) return "file:" + t.FilePath;
        var title = LyricsService.CleanTitle(t.Title).ToLowerInvariant().Trim();
        var artist = t.Artist.ToLowerInvariant().Trim();
        var len = t.Duration > 0 ? ((int)Math.Round(t.Duration / 4)).ToString() : "?";
        return $"{title}|{artist}|{len}";
    }

    /// <summary>Hands the song's lyrics to the sync engine whenever the song or its lyrics change.</summary>
    private void PublishLyrics()
    {
        LyricsKeyHash = _lyricsShownKey is string k ? LyricSync.Hash(k) : null;
        LyricSync.Shared.Update(_lyricsShownKey, Lyrics, Track?.Duration ?? 0);
        PushClock();
    }

    private void SetLyrics(LyricsData? l, LyricsState s)
    {
        Lyrics = l;
        LyricsState = s;
        PublishLyrics();
        Raise(nameof(Lyrics), nameof(LyricsState));
    }

    public void ReconcileLyrics(TrackInfo? t)
    {
        if (t == null)
        {
            if (_lyricsShownKey != null) { _lyricsShownKey = null; SetLyrics(null, LyricsState.Idle); }
            return;
        }
        var key = LyricsKey(t);
        if (key == _lyricsShownKey) return;
        _lyricsShownKey = key;
        if (_lyricsCache.TryGetValue(key, out var cached) && cached != null) { SetLyrics(cached, LyricsState.Loaded); return; }
        // Never leave the previous song's lyrics up while looking.
        SetLyrics(null, LyricsState.Loading);
        var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(0.25) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            if (_lyricsShownKey != key || Track is not TrackInfo now || LyricsKey(now) != key) return;
            Task.Run(() =>
            {
                LyricsData? l = null;
                try { l = LyricsService.Fetch(now); } catch { }
                Ui(() =>
                {
                    _lyricsCache[key] = l;
                    if (_lyricsShownKey != key) return;
                    if (l != null) SetLyrics(l, LyricsState.Loaded);
                    else
                    {
                        var t2 = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(0.8) };
                        t2.Tick += (_, _) => { t2.Stop(); if (_lyricsShownKey == key) SetLyrics(null, LyricsState.NotFound); };
                        t2.Start();
                    }
                });
            });
        };
        timer.Start();
    }

    // ---------- Demo / test hooks ----------

    /// <summary>A fake song with fake lyrics (run with --demo &lt;image&gt;), for screenshots and benchmarks.</summary>
    public void StartDemo(string? artworkPath, string title = "Demo Song")
    {
        Demo = true;
        var words = new[] { "I can see the city lights from here", "Every colour bleeding into night", "Hold on, hold on to this", "We were never meant to fade", "Running through the afterglow", "Say my name like you mean it now", "Stars are falling on the boulevard", "Don't let go" };
        var lines = Enumerable.Range(0, 200).Select(i => new LyricLine(i, i * 3.2 + 1, words[i % words.Length])).ToList();
        Track = new TrackInfo("demo", title, "Aura", "Benchmark", 640);
        BitmapSource? img = null;
        if (artworkPath != null && File.Exists(artworkPath)) img = Decode(File.ReadAllBytes(artworkPath));
        Artwork = img;
        ArtworkVersion++;
        Palette = img != null ? PaletteExtractor.Extract(img) : Palette.Default;
        _lyricsShownKey = "demo";
        Lyrics = new LyricsData { Lines = lines, Source = "demo" };
        LyricsState = LyricsState.Loaded;
        IsPlaying = true;
        Source = SourceKind.YouTubeMusic;
        SourceDetail = "Demo";
        TimingKnown = true;
        _basePosition = 0;
        _baseTime = Clock.Now;
        PublishLyrics();
        AudioAnalyzer.Shared.IsPlayingHint = true;
        Raise(nameof(Track), nameof(Artwork), nameof(ArtworkVersion), nameof(Palette), nameof(Lyrics), nameof(LyricsState), nameof(IsPlaying), nameof(Source), nameof(SourceDetail), nameof(TimingKnown));
    }

    /// <summary>Replaces the real players with <paramref name="source"/> (tests only).</summary>
    public void UseOnlySourceForTesting(IMediaSource source)
    {
        _queue.Async(() => { _sources = new() { (source, "test") }; _active = null; });
        Start();
    }
}
