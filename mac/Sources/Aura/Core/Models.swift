import Foundation
import AppKit

enum SourceKind: String, CaseIterable {
    case appleMusic = "Apple Music"
    case spotify = "Spotify"
    case youtubeMusic = "YouTube Music"
    case youtube = "YouTube"
    case local = "Aura Player"

    var symbol: String {
        switch self {
        case .appleMusic: return "music.note"
        case .spotify: return "dot.radiowaves.left.and.right"
        case .youtubeMusic: return "play.rectangle.fill"
        case .youtube: return "play.tv.fill"
        case .local: return "opticaldisc.fill"
        }
    }
}

struct TrackInfo: Equatable {
    var id: String
    var title: String
    var artist: String
    var album: String
    var duration: Double
    var artworkURL: URL?
    /// File on disk, for local playback (used to find a sidecar .lrc file).
    var fileURL: URL?
}

struct PlaybackSnapshot {
    var source: SourceKind
    var track: TrackInfo?
    var isPlaying: Bool
    /// false when the source could only guess the play state (e.g. YouTube Music without JavaScript access).
    var playStateKnown: Bool = true
    var position: Double
    /// Extra detail shown in the UI, e.g. the browser hosting YouTube Music.
    var detail: String = ""
    var hint: String? = nil
    /// When the position was read: the middle of the poll call, set by NowPlayingCenter.
    var capturedAt: Date = Date()
}

/// A place music can come from. All methods are called on NowPlayingCenter's serial poll queue.
protocol MediaSource: AnyObject {
    var kind: SourceKind { get }
    var isEnabled: Bool { get }
    func poll() -> PlaybackSnapshot?
    func artwork(for track: TrackInfo) -> Data?
    func playPause()
    func next()
    func previous()
    func seek(to seconds: Double)
}

extension MediaSource {
    func artwork(for track: TrackInfo) -> Data? {
        guard let url = track.artworkURL else { return nil }
        return HTTP.getData(url, timeout: 5)
    }
}

/// Small synchronous HTTP helpers for use on background queues.
enum HTTP {
    static let session: URLSession = {
        let c = URLSessionConfiguration.ephemeral
        c.httpAdditionalHeaders = ["User-Agent": "Aura/1.0 (personal music visualizer)"]
        return URLSession(configuration: c)
    }()

    static func getData(_ url: URL, timeout: TimeInterval, headers: [String: String] = [:]) -> Data? {
        var req = URLRequest(url: url, timeoutInterval: timeout)
        headers.forEach { req.setValue($1, forHTTPHeaderField: $0) }
        return send(req)
    }

    static func post(_ url: URL, json: [String: Any]? = nil, timeout: TimeInterval, headers: [String: String] = [:]) -> Data? {
        var req = URLRequest(url: url, timeoutInterval: timeout)
        req.httpMethod = "POST"
        headers.forEach { req.setValue($1, forHTTPHeaderField: $0) }
        if let json {
            req.setValue("application/json", forHTTPHeaderField: "Content-Type")
            req.httpBody = try? JSONSerialization.data(withJSONObject: json)
        }
        return send(req) ?? Data()
    }

    private static func send(_ req: URLRequest) -> Data? {
        let sem = DispatchSemaphore(value: 0)
        var result: Data?
        session.dataTask(with: req) { data, resp, _ in
            if let http = resp as? HTTPURLResponse, (200..<300).contains(http.statusCode) {
                result = data
            }
            sem.signal()
        }.resume()
        _ = sem.wait(timeout: .now() + req.timeoutInterval + 1)
        return result
    }
}

func isAppRunning(_ bundleID: String) -> Bool {
    !NSRunningApplication.runningApplications(withBundleIdentifier: bundleID).isEmpty
}

/// Parses numbers coming back from AppleScript, which may use a locale decimal comma.
func parseNumber(_ s: String) -> Double {
    Double(s.trimmingCharacters(in: .whitespaces).replacingOccurrences(of: ",", with: ".")) ?? 0
}

func formatTime(_ t: Double) -> String {
    guard t.isFinite, t >= 0 else { return "0:00" }
    let s = Int(t)
    return s >= 3600 ? String(format: "%d:%02d:%02d", s / 3600, (s / 60) % 60, s % 60)
                     : String(format: "%d:%02d", s / 60, s % 60)
}
