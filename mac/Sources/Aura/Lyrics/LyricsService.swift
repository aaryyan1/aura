import Foundation

struct LyricLine: Identifiable, Equatable {
    let id: Int
    let time: Double
    let text: String
    /// Exact per-word times, when the lyrics file has them (enhanced LRC: `<mm:ss.xx>word`).
    var words: [LyricWord]? = nil
    /// When singing of this line stops, if the file says (the closing word tag).
    var end: Double? = nil
}

struct LyricWord: Equatable {
    let text: String
    /// When it lit (stable once lit) or is expected to.
    let start: Double
    let end: Double
    /// How much of the word is sung right now, 0…1, moving smoothly (a karaoke wipe). Nil: work it out from times.
    var fill: Double? = nil
}

struct Lyrics: Equatable {
    var lines: [LyricLine]      // synced lines (empty if only plain lyrics are known)
    var plain: String?
    var source: String
    /// Length of the recording these lyrics were timed to (LRCLIB's duration), if known.
    var timedDuration: Double? = nil
    /// Found for a YouTube video whose length differs from the song's (intro, outro, skits).
    var fromVideo = false
    var isSynced: Bool { !lines.isEmpty }
    var hasWordTiming: Bool { lines.contains { $0.words != nil } }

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
        let video = track.id.hasPrefix("ytv:")
        if let got = lrclibSearch(title: title, artist: artist, duration: track.duration, video: video) { return got }
        // Music videos sometimes credit only the main artist in a different spelling: try the title alone.
        if video, !artist.isEmpty { return lrclibSearch(title: title + " " + artist, artist: "", duration: track.duration, video: true) }
        return nil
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

    private static func lrclibSearch(title: String, artist: String, duration: Double, video: Bool = false) -> Lyrics? {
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
            let d = o["duration"] as? Double
            if duration > 0, let d {
                // A music video can be much longer than the song (intro, outro), never much shorter.
                let fits = video ? (d <= duration + 8 && d >= duration - 150) : abs(d - duration) <= 8
                if !fits { continue }
            }
            if var l = makeLyrics(o) {
                if video, let d, abs(d - duration) > 3 { l.fromVideo = true }
                return l
            }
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
        return Lyrics(lines: synced, plain: plain, source: "LRCLIB", timedDuration: o["duration"] as? Double)
    }

    private static let lineTag = try! NSRegularExpression(pattern: "\\[(\\d+):(\\d+(?:[.:]\\d+)?)\\]")
    private static let wordTag = try! NSRegularExpression(pattern: "<(\\d+):(\\d+(?:[.:]\\d+)?)>")

    private static func seconds(_ ns: NSString, _ m: NSTextCheckingResult) -> Double {
        let min = Double(ns.substring(with: m.range(at: 1))) ?? 0
        let sec = Double(ns.substring(with: m.range(at: 2)).replacingOccurrences(of: ":", with: ".")) ?? 0
        return min * 60 + sec
    }

    static func parseLRC(_ text: String) -> [LyricLine] {
        var out: [(Double, String, [LyricWord]?, Double?)] = []
        for raw in text.components(separatedBy: .newlines) {
            let ns = raw as NSString
            let matches = lineTag.matches(in: raw, range: NSRange(location: 0, length: ns.length))
            guard let last = matches.last else { continue }
            let body = ns.substring(from: last.range.location + last.range.length)
            let (lyric, words, end) = parseWords(body)
            for m in matches { out.append((seconds(ns, m), lyric, words, end)) }
        }
        out.sort { $0.0 < $1.0 }
        return out.enumerated().map {
            LyricLine(id: $0.offset, time: $0.element.0, text: $0.element.1.isEmpty ? "♪" : $0.element.1,
                      words: $0.element.2, end: $0.element.3)
        }
    }

    /// Splits a line body with optional `<mm:ss.xx>` word tags into plain text plus timed words.
    private static func parseWords(_ body: String) -> (String, [LyricWord]?, Double?) {
        let ns = body as NSString
        let tags = wordTag.matches(in: body, range: NSRange(location: 0, length: ns.length))
        let plain = wordTag.stringByReplacingMatches(in: body, range: NSRange(location: 0, length: ns.length), withTemplate: "")
            .split(separator: " ", omittingEmptySubsequences: true).joined(separator: " ")
        guard tags.count >= 2 else { return (plain, nil, nil) }
        var words: [LyricWord] = []
        for (k, tag) in tags.enumerated() {
            let from = tag.range.location + tag.range.length
            let to = k + 1 < tags.count ? tags[k + 1].range.location : ns.length
            let chunk = ns.substring(with: NSRange(location: from, length: to - from)).trimmingCharacters(in: .whitespaces)
            guard !chunk.isEmpty else { continue }
            let start = seconds(ns, tag)
            let end = k + 1 < tags.count ? seconds(ns, tags[k + 1]) : start + 0.4
            // A tagged chunk can hold several words; share its time between them.
            let parts = chunk.split(separator: " ").map(String.init)
            for (j, w) in parts.enumerated() {
                let a = start + (end - start) * Double(j) / Double(parts.count)
                let b = start + (end - start) * Double(j + 1) / Double(parts.count)
                words.append(LyricWord(text: w, start: a, end: b))
            }
        }
        let closing = tags.last.map { seconds(ns, $0) }
        return (plain, words.isEmpty ? nil : words, closing)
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
