import Foundation

struct LyricLine: Identifiable, Equatable {
    let id: Int
    let time: Double
    let text: String
}

struct Lyrics: Equatable {
    var lines: [LyricLine]      // synced lines (empty if only plain lyrics are known)
    var plain: String?
    var source: String
    var isSynced: Bool { !lines.isEmpty }

    /// Index of the line being sung at `time`.
    func index(at time: Double) -> Int? {
        guard isSynced, let first = lines.first, time >= first.time - 0.05 else { return nil }
        var lo = 0, hi = lines.count - 1
        while lo < hi {
            let mid = (lo + hi + 1) / 2
            if lines[mid].time <= time { lo = mid } else { hi = mid - 1 }
        }
        return lo
    }
}

/// Synced lyrics from a sidecar .lrc file or the free LRCLIB service (lrclib.net).
enum LyricsService {
    /// Stands in for the network in tests.
    static var testProvider: ((TrackInfo) -> Lyrics?)?

    static func fetch(for track: TrackInfo) -> Lyrics? {
        if let testProvider { return testProvider(track) }
        if let url = track.fileURL {
            let lrc = url.deletingPathExtension().appendingPathExtension("lrc")
            if let text = try? String(contentsOf: lrc, encoding: .utf8) {
                let lines = parseLRC(text)
                if !lines.isEmpty { return Lyrics(lines: lines, plain: nil, source: "Local .lrc file") }
            }
        }
        let title = cleanTitle(track.title)
        let artist = track.artist
        guard !title.isEmpty else { return nil }

        if !artist.isEmpty, track.duration > 0, let got = lrclibGet(title: title, artist: artist, album: track.album, duration: track.duration) {
            return got
        }
        return lrclibSearch(title: title, artist: artist, duration: track.duration)
    }

    private static func lrclibGet(title: String, artist: String, album: String, duration: Double) -> Lyrics? {
        var c = URLComponents(string: "https://lrclib.net/api/get")!
        c.queryItems = [
            URLQueryItem(name: "track_name", value: title),
            URLQueryItem(name: "artist_name", value: artist),
            URLQueryItem(name: "album_name", value: album),
            URLQueryItem(name: "duration", value: String(Int(duration.rounded()))),
        ]
        guard let url = c.url, let data = HTTP.getData(url, timeout: 8),
              let o = try? JSONSerialization.jsonObject(with: data) as? [String: Any] else { return nil }
        return makeLyrics(o)
    }

    private static func lrclibSearch(title: String, artist: String, duration: Double) -> Lyrics? {
        var c = URLComponents(string: "https://lrclib.net/api/search")!
        c.queryItems = artist.isEmpty
            ? [URLQueryItem(name: "q", value: title)]
            : [URLQueryItem(name: "track_name", value: title), URLQueryItem(name: "artist_name", value: artist)]
        guard let url = c.url, let data = HTTP.getData(url, timeout: 8),
              let arr = try? JSONSerialization.jsonObject(with: data) as? [[String: Any]], !arr.isEmpty else { return nil }
        let ranked = arr.sorted { a, b in
            func score(_ o: [String: Any]) -> Double {
                var s = 0.0
                if (o["syncedLyrics"] as? String)?.isEmpty == false { s += 100 }
                if duration > 0, let d = o["duration"] as? Double { s -= abs(d - duration) }
                return s
            }
            return score(a) > score(b)
        }
        for o in ranked {
            if duration > 0, let d = o["duration"] as? Double, abs(d - duration) > 8 { continue }
            if let l = makeLyrics(o) { return l }
        }
        return nil
    }

    private static func makeLyrics(_ o: [String: Any]) -> Lyrics? {
        if (o["instrumental"] as? Bool) == true {
            return Lyrics(lines: [LyricLine(id: 0, time: 0, text: "♪ Instrumental ♪")], plain: nil, source: "LRCLIB")
        }
        let synced = (o["syncedLyrics"] as? String).map(parseLRC) ?? []
        let plain = o["plainLyrics"] as? String
        if synced.isEmpty && (plain?.isEmpty ?? true) { return nil }
        return Lyrics(lines: synced, plain: plain, source: "LRCLIB")
    }

    static func parseLRC(_ text: String) -> [LyricLine] {
        let regex = try! NSRegularExpression(pattern: "\\[(\\d+):(\\d+(?:[.:]\\d+)?)\\]")
        var out: [(Double, String)] = []
        for raw in text.components(separatedBy: .newlines) {
            let ns = raw as NSString
            let matches = regex.matches(in: raw, range: NSRange(location: 0, length: ns.length))
            guard let last = matches.last else { continue }
            let lyric = ns.substring(from: last.range.location + last.range.length).trimmingCharacters(in: .whitespaces)
            for m in matches {
                let min = Double(ns.substring(with: m.range(at: 1))) ?? 0
                let sec = Double(ns.substring(with: m.range(at: 2)).replacingOccurrences(of: ":", with: ".")) ?? 0
                out.append((min * 60 + sec, lyric))
            }
        }
        out.sort { $0.0 < $1.0 }
        return out.enumerated().map { LyricLine(id: $0.offset, time: $0.element.0, text: $0.element.1.isEmpty ? "♪" : $0.element.1) }
    }

    /// Strips YouTube-style decorations like "(Official Video)" or "[Lyrics]".
    static func cleanTitle(_ title: String) -> String {
        let junk = ["official", "video", "audio", "lyric", "visualizer", "visualiser", "mv", "hd", "4k", "remaster", "music video", "explicit"]
        var t = title
        let pattern = "\\s*[\\(\\[]([^\\)\\]]*)[\\)\\]]"
        if let regex = try? NSRegularExpression(pattern: pattern) {
            let ns = t as NSString
            var result = t
            for m in regex.matches(in: t, range: NSRange(location: 0, length: ns.length)).reversed() {
                let inner = ns.substring(with: m.range(at: 1)).lowercased()
                if junk.contains(where: { inner.contains($0) }) {
                    result = (result as NSString).replacingCharacters(in: m.range, with: "")
                }
            }
            t = result
        }
        return t.trimmingCharacters(in: .whitespaces)
    }
}
