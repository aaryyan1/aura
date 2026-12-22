import Foundation
import AppKit
import Combine

enum LyricsState: Equatable { case idle, loading, notFound, loaded }

/// Polls every music source, picks the one that's playing, and publishes track, artwork, colors and lyrics.
final class NowPlayingCenter: ObservableObject {
    static let shared = NowPlayingCenter()

    @Published private(set) var track: TrackInfo?
    @Published private(set) var isPlaying = false
    @Published private(set) var source: SourceKind?
    @Published private(set) var sourceDetail = ""
    @Published private(set) var artwork: NSImage?
    @Published private(set) var palette: Palette = .default
    @Published private(set) var lyrics: Lyrics?
    @Published private(set) var lyricsState: LyricsState = .idle
    @Published private(set) var hint: String?
    /// Sources that currently report something, for the status UI.
    @Published private(set) var detected: [SourceKind] = []

    let localPlayer = LocalPlayer()
    private var sources: [MediaSource] = []
    private var active: MediaSource?
    private let queue = DispatchQueue(label: "aura.poll", qos: .userInitiated)
    private var timer: DispatchSourceTimer?
    private var basePosition: Double = 0
    private var baseTime = Date()
    private var lastTrackID: String?
    private var playStarted: [SourceKind: Date] = [:]
    private var lyricsCache: [String: Lyrics?] = [:]
    private var lyricsKeyStore: String?
    /// Benchmark mode: a fake song with fake lyrics; real players are ignored.
    private(set) var demo = false

    private init() {
        sources = [LocalPlayerSource(player: localPlayer), AppleMusicSource(), SpotifySource(), YouTubeMusicSource(),
                   YouTubeMusicSource(video: true)]
    }

    func start() {
        guard timer == nil else { return }
        let t = DispatchSource.makeTimerSource(queue: queue)
        t.schedule(deadline: .now(), repeating: 1.0)
        t.setEventHandler { [weak self] in self?.pollAll() }
        t.resume()
        timer = t
        // Apple Music and Spotify broadcast changes; poll right away instead of waiting for the next tick.
        let dnc = DistributedNotificationCenter.default()
        for name in ["com.apple.Music.playerInfo", "com.spotify.client.PlaybackStateChanged"] {
            dnc.addObserver(forName: Notification.Name(name), object: nil, queue: nil) { [weak self] _ in self?.pollSoon() }
        }
    }

    /// Current playback position, interpolated between polls.
    var position: Double {
        guard let track else { return 0 }
        let p = isPlaying ? basePosition + Date().timeIntervalSince(baseTime) : basePosition
        return track.duration > 0 ? min(max(0, p), track.duration) : max(0, p)
    }

    // MARK: Controls

    func playPause() { control { $0.playPause() }; flipPlayingOptimistically() }
    func next() { control { $0.next() } }
    func previous() { control { $0.previous() } }
    func seek(to seconds: Double) {
        basePosition = seconds
        baseTime = Date()
        pushClock()
        control { $0.seek(to: seconds) }
    }

    /// Publishes the interpolated song clock for audio threads (vocal tracking reads it).
    private func pushClock() {
        SongClock.shared.set(key: lyricsShownKey.map(LyricSync.hash) ?? 0, position: position,
                             at: CACurrentMediaTime(), playing: isPlaying && track != nil)
    }

    /// Hands the song's lyrics to the sync engine whenever the song or its lyrics change.
    private func publishLyrics() {
        LyricSync.shared.update(key: lyricsShownKey, lyrics: lyrics, trackDuration: track?.duration ?? 0)
        pushClock()
    }

    private func control(_ action: @escaping (MediaSource) -> Void) {
        queue.async { [weak self] in
            guard let self else { return }
            if let src = self.active ?? self.sources.first { action(src) }
            self.queue.asyncAfter(deadline: .now() + 0.3) { self.pollAll() }
        }
    }

    private func flipPlayingOptimistically() {
        if track != nil {
            basePosition = position
            baseTime = Date()
            isPlaying.toggle()
            AudioAnalyzer.shared.isPlayingHint = isPlaying
            pushClock()
        }
    }

    private func pollSoon() {
        queue.asyncAfter(deadline: .now() + 0.15) { [weak self] in self?.pollAll() }
    }

    // MARK: Polling (poll queue)

    private func pollAll() {
        if demo { return }
        var snaps: [(MediaSource, PlaybackSnapshot)] = []
        for s in sources where s.isEnabled {
            let before = Date()
            if var snap = s.poll() {
                // The player answered somewhere during the call; the midpoint is the best estimate.
                snap.capturedAt = before.addingTimeInterval(Date().timeIntervalSince(before) / 2)
                snaps.append((s, snap))
            }
        }
        let now = Date()
        for (_, snap) in snaps {
            if snap.isPlaying && snap.playStateKnown {
                if playStarted[snap.source] == nil { playStarted[snap.source] = now }
            } else {
                playStarted[snap.source] = nil
            }
        }

        // Choose: keep the active source while it plays; otherwise the most recently started confident player;
        // then a guessed player (YouTube Music without JS); then anything with a paused track.
        let confident = snaps.filter { $0.1.isPlaying && $0.1.playStateKnown && $0.1.track != nil }
        var chosen: (MediaSource, PlaybackSnapshot)?
        if let a = active, let keep = confident.first(where: { $0.0 === a }) {
            chosen = keep
        } else if let newest = confident.max(by: { (playStarted[$0.1.source] ?? .distantPast) < (playStarted[$1.1.source] ?? .distantPast) }) {
            chosen = newest
        } else if let guess = snaps.first(where: { $0.1.isPlaying && $0.1.track != nil }) {
            chosen = guess
        } else if let a = active, let paused = snaps.first(where: { $0.0 === a && $0.1.track != nil }) {
            chosen = paused
        } else {
            chosen = snaps.first(where: { $0.1.track != nil })
        }

        let hint = chosen?.1.hint ?? snaps.compactMap(\.1.hint).first
        let detected = snaps.filter { $0.1.track != nil }.map(\.1.source)
        active = chosen?.0
        let snap = chosen?.1
        let newTrack = snap?.track
        let trackChanged = newTrack?.id != lastTrackID
        lastTrackID = newTrack?.id

        DispatchQueue.main.async {
            self.apply(snap, hint: hint, detected: detected)
            MainActor.assumeIsolated { MusicVideo.shared.trackChanged() }
        }

        // Artwork is reconciled on every poll, not just once per track change: players often report the new
        // title a moment before the new cover, and a one-shot fetch would keep the previous song's art.
        updateArtwork(for: newTrack, source: chosen?.0)

        // Lyrics follow the song's actual title/artist/length on every poll, not a one-shot fetch at the switch.
        DispatchQueue.main.async { self.reconcileLyrics(for: newTrack) }
        if trackChanged, newTrack != nil {
            // The player is mid-switch: title, length and cover arrive over the next second or two.
            // Poll in a quick burst so everything settles fast instead of waiting for the 1 s tick.
            for d in [0.15, 0.4, 0.8, 1.3, 2.0] {
                queue.asyncAfter(deadline: .now() + d) { [weak self] in self?.pollAll() }
            }
        }
    }

    // MARK: Artwork (poll queue)

    private struct ArtEntry { let image: NSImage; let palette: Palette; let data: Data; let album: String }
    private var artCache: [String: ArtEntry] = [:]
    private var artOrder: [String] = []
    private var artFailures: [String: Int] = [:]
    private var artInFlight: Set<String> = []
    /// Covers from "current track" players are fetched again a little later, in case the first answer was stale.
    private var artRecheck: [String: [Date]] = [:]
    private var wantedArtKey: String?
    private var shownArtKey: String?
    private var shownArt: ArtEntry?
    private let artQueue = DispatchQueue(label: "aura.artwork", qos: .userInitiated)

    /// Which cover a track should show. A cover URL identifies it exactly; otherwise the track itself does.
    private func artKey(_ t: TrackInfo, _ src: MediaSource) -> String {
        "\(src.kind)|" + (t.artworkURL?.absoluteString ?? t.id)
    }

    private static let artDebug = ProcessInfo.processInfo.environment["AURA_ART_DEBUG"] != nil
    private func artTrace(_ m: @autoclosure () -> String) {
        if Self.artDebug { FileHandle.standardError.write(String(format: "[art %.2f] ", CACurrentMediaTime().truncatingRemainder(dividingBy: 100)).appending(m() + "\n").data(using: .utf8)!) }
    }

    private func updateArtwork(for track: TrackInfo?, source: MediaSource?) {
        artTrace("poll track=\(track?.id ?? "-") shown=\(shownArtKey ?? "-") inflight=\(artInFlight.count)")
        guard let t = track, let src = source else {
            wantedArtKey = nil
            if shownArtKey != nil { shownArtKey = nil; shownArt = nil; publishArt(nil, trackID: nil) }
            return
        }
        let key = artKey(t, src)
        wantedArtKey = key
        let recheckDue = artRecheck[key]?.first.map { $0 <= Date() } ?? false
        if key == shownArtKey && !recheckDue { return }
        if key != shownArtKey, let e = artCache[key], artRecheck[key] == nil {
            show(e, key: key, trackID: t.id)
            // Instant from cache; "current track" players get one confirmation shortly after, in case the
            // cached cover was captured while the player was still switching.
            if t.artworkURL == nil { scheduleRechecks(key, after: [0.8, 2]) }
            return
        }
        guard !artInFlight.contains(key) else { return }
        if key != shownArtKey, artFailures[key, default: 0] >= 4 {
            // This track really has no cover: show the placeholder rather than another song's art.
            shownArtKey = key; shownArt = nil
            publishArt(nil, trackID: t.id)
            return
        }
        if recheckDue { artRecheck[key]?.removeFirst(); if artRecheck[key]?.isEmpty == true { artRecheck[key] = nil } }
        artInFlight.insert(key)
        let previous = shownArt
        let finish: (Data?) -> Void = { [weak self] data in
            let image = data.flatMap(NSImage.init(data:))
            let entry = image.flatMap { img in data.map { ArtEntry(image: img, palette: PaletteExtractor.extract(from: img), data: $0, album: t.album) } }
            self?.queue.async {
                guard let self else { return }
                self.artInFlight.remove(key)
                guard var entry else { self.artFailures[key, default: 0] += 1; self.artTrace("fetch \(key): nil"); return }
                self.artTrace("fetch \(key): got \(entry.data.count) bytes, same as previous: \(previous?.data == entry.data)")
                // Another song's exact cover for a song from a different album: the player hasn't caught up yet.
                if let p = previous, key != self.shownArtKey, p.data == entry.data, p.album != t.album {
                    self.artFailures[key, default: 0] += 1
                    if self.artFailures[key, default: 0] < 4 { return }
                    entry = ArtEntry(image: entry.image, palette: entry.palette, data: entry.data, album: t.album)
                }
                self.artFailures[key] = nil
                let changed = self.artCache[key]?.data != entry.data
                self.artCache[key] = entry
                self.artOrder.removeAll { $0 == key }
                self.artOrder.append(key)
                if self.artOrder.count > 40 { self.artCache[self.artOrder.removeFirst()] = nil }
                // Fresh arrival on this song: confirm again from now (a timetable left from an earlier visit is stale).
                if t.artworkURL == nil && self.shownArtKey != key {
                    self.scheduleRechecks(key, after: [0.8, 2, 4])
                }
                if self.wantedArtKey == key && (changed || self.shownArtKey != key) { self.show(entry, key: key, trackID: t.id) }
            }
        }
        if t.artworkURL != nil {
            // Network covers download off the poll queue so a slow server never delays track updates.
            artQueue.async { finish(src.artwork(for: t)) }
        } else {
            // Local covers (Music app via AppleScript, files) must stay on the poll queue.
            finish(src.artwork(for: t))
        }
    }

    /// Fetches the cover again at these delays (seconds), polling exactly then rather than on the next tick.
    private func scheduleRechecks(_ key: String, after delays: [Double]) {
        let now = Date()
        artRecheck[key] = delays.map { now.addingTimeInterval($0) }
        for d in delays { queue.asyncAfter(deadline: .now() + d + 0.02) { [weak self] in self?.pollAll() } }
    }

    private func show(_ e: ArtEntry, key: String, trackID: String) {
        shownArtKey = key
        shownArt = e
        publishArt(e, trackID: trackID)
    }

    private func publishArt(_ e: ArtEntry?, trackID: String?) {
        DispatchQueue.main.async {
            // Never paint a cover onto a different song than the one it was fetched for.
            if let trackID, self.track?.id != trackID, self.track != nil { return }
            self.artwork = e?.image
            self.artPalette = e?.palette ?? .default
            self.palette = self.livePalette ?? self.artPalette
        }
    }

    /// Colours from the cover, and live ones from a playing video (which win while there are any).
    private var artPalette: Palette = .default
    private var livePalette: Palette?
    @MainActor func setLivePalette(_ p: Palette?) {
        livePalette = p
        let next = p ?? artPalette
        if palette != next { palette = next }
    }

    private var trackChangedSinceSync = true

    private func apply(_ snap: PlaybackSnapshot?, hint: String?, detected: [SourceKind]) {
        if self.hint != hint { self.hint = hint }
        if self.detected != detected { self.detected = detected }
        guard let snap, let t = snap.track else {
            if track != nil { track = nil }
            if isPlaying { isPlaying = false }
            source = nil
            AudioAnalyzer.shared.isPlayingHint = false
            pushClock()
            return
        }
        if track != t {
            if track?.id != t.id { trackChangedSinceSync = true }
            track = t
        }
        if source != snap.source { source = snap.source }
        if sourceDetail != snap.detail { sourceDetail = snap.detail }
        if isPlaying != snap.isPlaying { isPlaying = snap.isPlaying }
        AudioAnalyzer.shared.isPlayingHint = snap.isPlaying

        if snap.playStateKnown && t.duration > 0 {
            // Where the player is right now, accounting for the time since it answered.
            let now = Date()
            let measured = snap.position + (snap.isPlaying ? now.timeIntervalSince(snap.capturedAt) : 0)
            let predicted = position
            let err = measured - predicted
            // Some sources only report whole seconds; trust those only when clearly off.
            let coarse = snap.position == snap.position.rounded()
            if !snap.isPlaying || trackChangedSinceSync || abs(err) > (coarse ? 1.1 : 0.3) {
                basePosition = measured
                baseTime = now
            } else if !coarse && abs(err) > 0.03 {
                // Small drift: ease toward the truth so lyrics never visibly jump.
                basePosition = predicted + err * 0.35
                baseTime = now
            }
            trackChangedSinceSync = false
        } else {
            basePosition = 0
            baseTime = Date()
        }
        pushClock()
    }

    // MARK: Lyrics (main thread)

    /// What the lyrics belong to: the song as the player describes it right now. Players update title, artist,
    /// length and ID at slightly different moments mid-skip, so the ID alone can't be trusted.
    private func lyricsKey(_ t: TrackInfo) -> String {
        let title = LyricsService.cleanTitle(t.title).lowercased().trimmingCharacters(in: .whitespaces)
        let artist = t.artist.lowercased().trimmingCharacters(in: .whitespaces)
        let len = t.duration > 0 ? String(Int((t.duration / 4).rounded())) : "?"
        return t.fileURL.map { "file:" + $0.path } ?? "\(title)|\(artist)|\(len)"
    }

    /// The key the shown (or loading) lyrics are for.
    private var lyricsShownKey: String? {
        get { lyricsKeyStore }
        set { lyricsKeyStore = newValue }
    }

    func reconcileLyrics(for t: TrackInfo?) {
        guard let t else {
            if lyricsShownKey != nil {
                lyricsShownKey = nil
                lyrics = nil
                lyricsState = .idle
                publishLyrics()
            }
            return
        }
        let key = lyricsKey(t)
        guard key != lyricsShownKey else { return }
        artTrace("lyrics key -> \(key) (was \(lyricsShownKey ?? "-")) cached=\(lyricsCache[key] != nil)")
        lyricsShownKey = key
        if let cached = lyricsCache[key], let found = cached {
            lyrics = found
            lyricsState = .loaded
            publishLyrics()
            return
        }
        // Never leave the previous song's lyrics up while looking.
        lyrics = nil
        lyricsState = .loading
        publishLyrics()
        // Let the player finish switching, then make sure this is still the song before searching.
        DispatchQueue.main.asyncAfter(deadline: .now() + 0.25) { [weak self] in
            guard let self else { return }
            guard self.lyricsShownKey == key, let now = self.track, self.lyricsKey(now) == key else {
                self.artTrace("lyrics check abandoned \(key): shown=\(self.lyricsShownKey ?? "-") now=\(self.track.map(self.lyricsKey) ?? "-")")
                return
            }
            self.artTrace("lyrics fetch \(key)")
            DispatchQueue.global(qos: .userInitiated).async {
                let l = LyricsService.fetch(for: now)
                DispatchQueue.main.async {
                    self.lyricsCache[key] = l
                    self.artTrace("lyrics result \(key): \(l?.lines.first?.text ?? "nil") shown=\(self.lyricsShownKey ?? "-")")
                    // A late answer only counts if it is still for the song on screen.
                    guard self.lyricsShownKey == key else { return }
                    if let l {
                        self.lyrics = l
                        self.lyricsState = .loaded
                        self.publishLyrics()
                    } else {
                        // Nothing found may just mean the player was still updating the song's details;
                        // say "no lyrics" only if they stay the same a moment longer.
                        DispatchQueue.main.asyncAfter(deadline: .now() + 0.8) {
                            guard self.lyricsShownKey == key else { return }
                            self.lyrics = nil
                            self.lyricsState = .notFound
                        }
                    }
                }
            }
        }
    }

    /// Lyric-adjusted time used for highlighting the current line.
    /// Lines light up a hair early (like a singer's breath), which reads as "in time" to the eye.
    /// Uses this song's sync offset (automatic or the user's), eased so changes never make lyrics jump.
    var lyricsTime: Double { position + LyricSync.shared.offset() + 0.08 }

    /// The lyrics' song key as a number, for matching vocal-tracking data.
    var lyricsKeyHash: Int? { lyricsShownKey.map(LyricSync.hash) }
}

// MARK: Benchmark demo (run with --perf)

extension NowPlayingCenter {
    func startDemo(artwork path: String, reasserted: Bool = false) {
        demo = true
        let words = ["I can see the city lights from here", "Every colour bleeding into night",
                     "Hold on, hold on to this", "We were never meant to fade", "Running through the afterglow",
                     "Say my name like you mean it now", "Stars are falling on the boulevard", "Don't let go"]
        let lines = (0..<200).map { LyricLine(id: $0, time: Double($0) * 3.2 + 1, text: words[$0 % words.count]) }
        let img = NSImage(contentsOfFile: path)
        track = TrackInfo(id: "demo", title: "Demo Song", artist: "Aura", album: "Benchmark", duration: 640)
        artwork = img
        palette = img.map(PaletteExtractor.extract) ?? .default
        lyrics = Lyrics(lines: lines, plain: nil, source: "demo")
        lyricsState = .loaded
        lyricsShownKey = "demo"   // a lyrics search still running for the real song then won't overwrite these
        publishLyrics()
        isPlaying = true
        basePosition = 0
        baseTime = Date()
        AudioAnalyzer.shared.isPlayingHint = true
        // A poll that was already running when demo mode began could still land; put the demo back after it.
        if !reasserted {
            DispatchQueue.main.asyncAfter(deadline: .now() + 1.2) { self.startDemo(artwork: path, reasserted: true) }
        }
    }
}

// MARK: Test hook

extension NowPlayingCenter {
    /// Replaces the real players with `source` (used by the artwork test; never in normal runs).
    func useOnlySourceForTesting(_ source: MediaSource) {
        queue.async { self.sources = [source]; self.active = nil }
        start()
    }
}
