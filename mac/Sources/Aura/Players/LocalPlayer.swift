import Foundation
import AVFoundation
import MediaPlayer
import AppKit
import UniformTypeIdentifiers

/// Plays local audio files with AVAudioEngine and feeds the analyzer directly (no capture permission needed).
final class LocalPlayer: ObservableObject {
    struct Item: Identifiable, Hashable {
        let id = UUID()
        let url: URL
        var title: String
        var artist: String = ""
        var album: String = ""
        var duration: Double = 0
    }

    enum RepeatMode: Int { case off, all, one }

    @Published private(set) var queue: [Item] = []
    @Published private(set) var currentIndex: Int?
    @Published private(set) var isPlaying = false
    @Published var shuffle = false
    @Published var repeatMode: RepeatMode = .all
    @Published var volume: Float = 0.85 { didSet { engine.mainMixerNode.outputVolume = volume } }
    @Published private(set) var artwork: Data?

    var current: Item? { currentIndex.flatMap { queue.indices.contains($0) ? queue[$0] : nil } }

    static let audioExtensions: Set<String> = ["mp3", "m4a", "aac", "wav", "aif", "aiff", "aifc", "flac", "caf", "alac", "mp4"]

    private let engine = AVAudioEngine()
    private let node = AVAudioPlayerNode()
    private var file: AVAudioFile?
    private var seekFrame: AVAudioFramePosition = 0
    private var scheduleToken = 0
    private var history: [Int] = []
    private let stateLock = NSLock()
    private var shared = (playing: false, track: TrackInfo?.none, position: 0.0)

    init() {
        engine.attach(node)
        engine.connect(node, to: engine.mainMixerNode, format: nil)
        engine.mainMixerNode.outputVolume = volume
        let mixer = engine.mainMixerNode
        let fmt = mixer.outputFormat(forBus: 0)
        mixer.installTap(onBus: 0, bufferSize: 1024, format: fmt) { buffer, _ in
            guard let ch = buffer.floatChannelData else { return }
            AudioAnalyzer.shared.feed(ch[0], frames: Int(buffer.frameLength), stride: buffer.stride,
                                      sampleRate: buffer.format.sampleRate, source: .local)
            VocalTracker.shared.feed(left: ch[0], right: buffer.format.channelCount > 1 ? UnsafePointer(ch[1]) : nil,
                                     frames: Int(buffer.frameLength), stride: buffer.stride,
                                     sampleRate: buffer.format.sampleRate, source: .local)
        }
        setupRemoteCommands()
        restoreLibrary()
        Timer.scheduledTimer(withTimeInterval: 0.5, repeats: true) { [weak self] _ in self?.updateShared() }
    }

    // MARK: Library

    func add(urls: [URL]) {
        var files: [URL] = []
        for url in urls {
            var isDir: ObjCBool = false
            if FileManager.default.fileExists(atPath: url.path, isDirectory: &isDir), isDir.boolValue {
                let e = FileManager.default.enumerator(at: url, includingPropertiesForKeys: nil, options: [.skipsHiddenFiles])
                while let f = e?.nextObject() as? URL {
                    if Self.audioExtensions.contains(f.pathExtension.lowercased()) { files.append(f) }
                }
            } else if Self.audioExtensions.contains(url.pathExtension.lowercased()) {
                files.append(url)
            }
        }
        let existing = Set(queue.map(\.url))
        let newItems = files.sorted { $0.path.localizedStandardCompare($1.path) == .orderedAscending }
            .filter { !existing.contains($0) }
            .map { Item(url: $0, title: $0.deletingPathExtension().lastPathComponent) }
        queue.append(contentsOf: newItems)
        saveLibrary()
        for item in newItems { loadMetadata(for: item) }
    }

    func remove(ids: Set<UUID>) {
        let currentID = current?.id
        queue.removeAll { ids.contains($0.id) }
        currentIndex = currentID.flatMap { id in queue.firstIndex { $0.id == id } }
        if currentIndex == nil && isPlaying { stop() }
        saveLibrary()
    }

    func clear() {
        stop()
        queue = []
        currentIndex = nil
        saveLibrary()
    }

    func openPanel(directories: Bool) {
        let panel = NSOpenPanel()
        panel.allowsMultipleSelection = true
        panel.canChooseDirectories = directories
        panel.canChooseFiles = !directories
        panel.allowedContentTypes = directories ? [] : [.audio]
        panel.prompt = "Add"
        if panel.runModal() == .OK { add(urls: panel.urls) }
    }

    private func saveLibrary() {
        AppSettings.shared.libraryPaths = queue.map(\.url.path)
    }

    private func restoreLibrary() {
        let urls = AppSettings.shared.libraryPaths.map { URL(fileURLWithPath: $0) }
            .filter { FileManager.default.fileExists(atPath: $0.path) }
        queue = urls.map { Item(url: $0, title: $0.deletingPathExtension().lastPathComponent) }
        for item in queue { loadMetadata(for: item) }
    }

    private func loadMetadata(for item: Item) {
        Task {
            let asset = AVURLAsset(url: item.url)
            var updated = item
            if let d = try? await asset.load(.duration) { updated.duration = d.seconds.isFinite ? d.seconds : 0 }
            if let md = try? await asset.load(.commonMetadata) {
                for m in md {
                    guard let key = m.commonKey else { continue }
                    switch key {
                    case .commonKeyTitle: if let s = try? await m.load(.stringValue), !s.isEmpty { updated.title = s }
                    case .commonKeyArtist: if let s = try? await m.load(.stringValue) { updated.artist = s }
                    case .commonKeyAlbumName: if let s = try? await m.load(.stringValue) { updated.album = s }
                    default: break
                    }
                }
            }
            let result = updated
            await MainActor.run {
                if let i = self.queue.firstIndex(where: { $0.id == item.id }) { self.queue[i] = result }
            }
        }
    }

    private func loadArtwork(for url: URL) {
        artwork = nil
        Task {
            let asset = AVURLAsset(url: url)
            var data: Data?
            if let md = try? await asset.load(.commonMetadata) {
                for m in md where m.commonKey == .commonKeyArtwork {
                    data = try? await m.load(.dataValue)
                    if data != nil { break }
                }
            }
            if data == nil {
                // cover.jpg / folder.jpg next to the file
                let dir = url.deletingLastPathComponent()
                for name in ["cover.jpg", "cover.png", "folder.jpg", "folder.png", "Cover.jpg", "Folder.jpg", "artwork.jpg"] {
                    if let d = try? Data(contentsOf: dir.appendingPathComponent(name)) { data = d; break }
                }
            }
            let found = data
            await MainActor.run { if self.current?.url == url { self.artwork = found } }
        }
    }

    // MARK: Playback

    func play(index: Int) {
        guard queue.indices.contains(index) else { return }
        let item = queue[index]
        guard let f = try? AVAudioFile(forReading: item.url) else {
            NSLog("Aura: cannot open \(item.url.path)")
            return
        }
        file = f
        if let ci = currentIndex, ci != index { history.append(ci) }
        currentIndex = index
        node.stop()
        engine.disconnectNodeOutput(node)
        engine.connect(node, to: engine.mainMixerNode, format: f.processingFormat)
        schedule(from: 0)
        startEngine()
        node.play()
        isPlaying = true
        loadArtwork(for: item.url)
        updateShared()
    }

    func togglePlay() {
        if isPlaying { pause() } else { resume() }
    }

    func pause() {
        node.pause()
        isPlaying = false
        updateShared()
    }

    func resume() {
        guard file != nil else {
            if !queue.isEmpty { play(index: shuffle ? Int.random(in: 0..<queue.count) : 0) }
            return
        }
        startEngine()
        node.play()
        isPlaying = true
        updateShared()
    }

    func stop() {
        scheduleToken += 1
        node.stop()
        isPlaying = false
        file = nil
        updateShared()
    }

    func next() {
        guard !queue.isEmpty else { return }
        if shuffle {
            var i = Int.random(in: 0..<queue.count)
            if queue.count > 1, i == currentIndex { i = (i + 1) % queue.count }
            play(index: i)
        } else {
            let i = (currentIndex ?? -1) + 1
            if i < queue.count { play(index: i) }
            else if repeatMode == .all { play(index: 0) }
            else { stop() }
        }
    }

    func previous() {
        if position > 3 { seek(to: 0); return }
        if shuffle, let last = history.popLast() {
            let before = history.count
            play(index: last)
            if history.count > before { history.removeLast() }
            return
        }
        play(index: max(0, (currentIndex ?? 0) - 1))
    }

    func seek(to seconds: Double) {
        guard let f = file else { return }
        let frame = AVAudioFramePosition(max(0, seconds) * f.processingFormat.sampleRate)
        let wasPlaying = isPlaying
        schedule(from: min(frame, f.length - 1))
        if wasPlaying { node.play() }
        updateShared()
    }

    var position: Double {
        guard let f = file else { return 0 }
        let sr = f.processingFormat.sampleRate
        if let rt = node.lastRenderTime, let pt = node.playerTime(forNodeTime: rt) {
            return Double(seekFrame + pt.sampleTime) / sr
        }
        return Double(seekFrame) / sr
    }

    private func schedule(from frame: AVAudioFramePosition) {
        guard let f = file else { return }
        scheduleToken += 1
        let token = scheduleToken
        node.stop()
        seekFrame = frame
        let remaining = AVAudioFrameCount(max(0, f.length - frame))
        guard remaining > 0 else { return }
        node.scheduleSegment(f, startingFrame: frame, frameCount: remaining, at: nil, completionCallbackType: .dataPlayedBack) { [weak self] _ in
            DispatchQueue.main.async {
                guard let self, token == self.scheduleToken else { return }
                self.trackFinished()
            }
        }
    }

    private func trackFinished() {
        if repeatMode == .one, let i = currentIndex { play(index: i) } else { next() }
    }

    private func startEngine() {
        if !engine.isRunning {
            do { try engine.start() } catch { NSLog("Aura: engine start failed: \(error)") }
        }
    }

    // MARK: Snapshot for NowPlayingCenter (read from the poll queue)

    private func updateShared() {
        let track = current.map {
            TrackInfo(id: "local:" + $0.url.path, title: $0.title, artist: $0.artist, album: $0.album,
                      duration: $0.duration, fileURL: $0.url)
        }
        let pos = position
        stateLock.lock()
        shared = (isPlaying, file == nil ? nil : track, pos)
        stateLock.unlock()
        updateNowPlayingInfo(track: track, position: pos)
    }

    func snapshot() -> PlaybackSnapshot? {
        stateLock.lock()
        defer { stateLock.unlock() }
        guard let t = shared.track else { return nil }
        return PlaybackSnapshot(source: .local, track: t, isPlaying: shared.playing, position: shared.position)
    }

    // MARK: Media keys & Control Center

    private func setupRemoteCommands() {
        let c = MPRemoteCommandCenter.shared()
        c.playCommand.addTarget { [weak self] _ in self?.resume(); return .success }
        c.pauseCommand.addTarget { [weak self] _ in self?.pause(); return .success }
        c.togglePlayPauseCommand.addTarget { [weak self] _ in self?.togglePlay(); return .success }
        c.nextTrackCommand.addTarget { [weak self] _ in self?.next(); return .success }
        c.previousTrackCommand.addTarget { [weak self] _ in self?.previous(); return .success }
        c.changePlaybackPositionCommand.addTarget { [weak self] e in
            if let e = e as? MPChangePlaybackPositionCommandEvent { self?.seek(to: e.positionTime) }
            return .success
        }
    }

    private func updateNowPlayingInfo(track: TrackInfo?, position: Double) {
        let center = MPNowPlayingInfoCenter.default()
        guard let track, file != nil else {
            center.nowPlayingInfo = nil
            center.playbackState = .stopped
            return
        }
        center.nowPlayingInfo = [
            MPMediaItemPropertyTitle: track.title,
            MPMediaItemPropertyArtist: track.artist,
            MPMediaItemPropertyAlbumTitle: track.album,
            MPMediaItemPropertyPlaybackDuration: track.duration,
            MPNowPlayingInfoPropertyElapsedPlaybackTime: position,
            MPNowPlayingInfoPropertyPlaybackRate: isPlaying ? 1.0 : 0.0,
        ]
        center.playbackState = isPlaying ? .playing : .paused
    }
}

/// Adapts LocalPlayer to the MediaSource protocol. Controls hop to the main thread.
final class LocalPlayerSource: MediaSource {
    let kind = SourceKind.local
    let player: LocalPlayer
    var isEnabled: Bool { true }
    init(player: LocalPlayer) { self.player = player }

    func poll() -> PlaybackSnapshot? { player.snapshot() }
    func artwork(for track: TrackInfo) -> Data? {
        // Artwork loads asynchronously; wait briefly for it.
        for _ in 0..<20 {
            var data: Data?
            DispatchQueue.main.sync { data = player.current?.url == track.fileURL ? player.artwork : nil }
            if let data { return data }
            Thread.sleep(forTimeInterval: 0.05)
        }
        return nil
    }
    func playPause() { DispatchQueue.main.async { self.player.togglePlay() } }
    func next() { DispatchQueue.main.async { self.player.next() } }
    func previous() { DispatchQueue.main.async { self.player.previous() } }
    func seek(to seconds: Double) { DispatchQueue.main.async { self.player.seek(to: seconds) } }
}
