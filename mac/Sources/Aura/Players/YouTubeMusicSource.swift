import Foundation

/// YouTube Music support, two ways:
/// 1. A music.youtube.com tab in Safari, Chrome, Arc, Brave, Edge, Vivaldi or Chromium (read via AppleScript + JavaScript).
/// 2. The open-source YouTube Music desktop app (th-ch / "Pear") with its API Server plugin enabled.
final class YouTubeMusicSource: MediaSource {
    let kind = SourceKind.youtubeMusic
    var isEnabled: Bool { AppSettings.shared.srcYouTubeBrowser || AppSettings.shared.srcYouTubeDesktop }

    private struct Browser {
        let name: String
        let bundleID: String
        let isSafari: Bool
    }

    private let browsers: [Browser] = [
        Browser(name: "Safari", bundleID: "com.apple.Safari", isSafari: true),
        Browser(name: "Google Chrome", bundleID: "com.google.Chrome", isSafari: false),
        Browser(name: "Arc", bundleID: "company.thebrowser.Browser", isSafari: false),
        Browser(name: "Brave Browser", bundleID: "com.brave.Browser", isSafari: false),
        Browser(name: "Microsoft Edge", bundleID: "com.microsoft.edgemac", isSafari: false),
        Browser(name: "Vivaldi", bundleID: "com.vivaldi.Vivaldi", isSafari: false),
        Browser(name: "Chromium", bundleID: "org.chromium.Chromium", isSafari: false),
    ]

    private enum Backend { case browser(Browser), desktop }
    private var lastBackend: Backend?

    // JavaScript uses single quotes only so it can sit inside an AppleScript string literal.
    private let pollJS = "(function(){try{var m=navigator.mediaSession.metadata;var v=document.querySelector('video');if(!m||!v)return '';var a=(m.artwork&&m.artwork.length)?m.artwork[m.artwork.length-1].src:'';return JSON.stringify({t:m.title||'',a:m.artist||'',al:m.album||'',art:a,d:v.duration||0,p:v.currentTime||0,pl:!v.paused,id:(new URLSearchParams(location.search)).get('v')||''});}catch(e){return '';}})()"
    private let playPauseJS = "(function(){var b=document.querySelector('ytmusic-player-bar #play-pause-button');if(b){b.click();return 'ok';}var v=document.querySelector('video');if(v){if(v.paused){v.play();}else{v.pause();}}return 'ok';})()"
    private let nextJS = "(function(){var b=document.querySelector('ytmusic-player-bar .next-button');if(b)b.click();return 'ok';})()"
    private let prevJS = "(function(){var b=document.querySelector('ytmusic-player-bar .previous-button');if(b)b.click();return 'ok';})()"

    // MARK: Polling

    func poll() -> PlaybackSnapshot? {
        if AppSettings.shared.srcYouTubeDesktop, let snap = pollDesktop() {
            lastBackend = .desktop
            return snap
        }
        if AppSettings.shared.srcYouTubeBrowser {
            for b in browsers where isAppRunning(b.bundleID) {
                if let snap = pollBrowser(b) {
                    lastBackend = .browser(b)
                    return snap
                }
            }
        }
        return nil
    }

    private func script(for b: Browser, js: String) -> String {
        let jsLit = AppleScriptRunner.quote(js)
        if b.isSafari {
            return """
            tell application "Safari"
                repeat with w in windows
                    repeat with t in tabs of w
                        if (URL of t) starts with "https://music.youtube.com" then
                            try
                                return "JS§§" & (do JavaScript \(jsLit) in t)
                            on error
                                return "TITLE§§" & (name of t)
                            end try
                        end if
                    end repeat
                end repeat
            end tell
            return ""
            """
        }
        return """
        tell application "\(b.name)"
            repeat with w in windows
                repeat with t in tabs of w
                    if (URL of t) starts with "https://music.youtube.com" then
                        try
                            tell t to set r to execute javascript \(jsLit)
                            return "JS§§" & r
                        on error
                            return "TITLE§§" & (title of t)
                        end try
                    end if
                end repeat
            end repeat
        end tell
        return ""
        """
    }

    private func pollBrowser(_ b: Browser) -> PlaybackSnapshot? {
        guard let out = AppleScriptRunner.string(script(for: b, js: pollJS)), !out.isEmpty else { return nil }
        if out.hasPrefix("JS§§") {
            let json = String(out.dropFirst(4))
            guard let data = json.data(using: .utf8),
                  let o = try? JSONSerialization.jsonObject(with: data) as? [String: Any],
                  let title = o["t"] as? String, !title.isEmpty else {
                return PlaybackSnapshot(source: kind, track: nil, isPlaying: false, position: 0, detail: b.name)
            }
            let artist = (o["a"] as? String) ?? ""
            let vid = (o["id"] as? String) ?? ""
            let track = TrackInfo(id: "yt:" + (vid.isEmpty ? title + artist : vid),
                                  title: title, artist: cleanArtist(artist),
                                  album: (o["al"] as? String) ?? "",
                                  duration: (o["d"] as? Double) ?? 0,
                                  artworkURL: (o["art"] as? String).flatMap(URL.init(string:)))
            return PlaybackSnapshot(source: kind, track: track, isPlaying: (o["pl"] as? Bool) ?? false,
                                    position: (o["p"] as? Double) ?? 0, detail: b.name)
        }
        // JavaScript from Apple Events is off: fall back to the tab title.
        var title = String(out.dropFirst(7))
        for suffix in [" - YouTube Music", " – YouTube Music"] where title.hasSuffix(suffix) {
            title = String(title.dropLast(suffix.count))
        }
        let hint = b.isSafari
            ? "For full YouTube Music support, enable Safari › Settings › Advanced › Show features for web developers, then Develop › Allow JavaScript from Apple Events."
            : "For full YouTube Music support, enable View › Developer › Allow JavaScript from Apple Events in \(b.name)."
        guard !title.isEmpty, title != "YouTube Music" else {
            return PlaybackSnapshot(source: kind, track: nil, isPlaying: false, position: 0, detail: b.name, hint: hint)
        }
        var artist = ""
        let parts = title.components(separatedBy: " - ")
        if parts.count >= 2 { title = parts[0]; artist = parts[1...].joined(separator: " - ") }
        let track = TrackInfo(id: "yt:" + title + artist, title: title, artist: artist, album: "", duration: 0)
        return PlaybackSnapshot(source: kind, track: track, isPlaying: true, playStateKnown: false,
                                position: 0, detail: b.name, hint: hint)
    }

    private func cleanArtist(_ s: String) -> String {
        s.hasSuffix(" - Topic") ? String(s.dropLast(8)) : s
    }

    // MARK: Desktop app (API Server plugin)

    private var desktopBase: URL? { URL(string: "http://127.0.0.1:\(AppSettings.shared.ytDesktopPort)/api/v1/") }
    private var desktopHeaders: [String: String] {
        let token = AppSettings.shared.ytDesktopToken.trimmingCharacters(in: .whitespaces)
        return token.isEmpty ? [:] : ["Authorization": token.hasPrefix("Bearer ") ? token : "Bearer \(token)"]
    }

    private func pollDesktop() -> PlaybackSnapshot? {
        guard let base = desktopBase,
              let data = HTTP.getData(base.appendingPathComponent("song"), timeout: 0.5, headers: desktopHeaders),
              let o = try? JSONSerialization.jsonObject(with: data) as? [String: Any],
              let title = o["title"] as? String else { return nil }
        let vid = (o["videoId"] as? String) ?? title
        let track = TrackInfo(id: "yt:" + vid, title: title, artist: cleanArtist((o["artist"] as? String) ?? ""),
                              album: (o["album"] as? String) ?? "",
                              duration: (o["songDuration"] as? Double) ?? 0,
                              artworkURL: (o["imageSrc"] as? String).flatMap(URL.init(string:)))
        let paused = (o["isPaused"] as? Bool) ?? false
        return PlaybackSnapshot(source: kind, track: track, isPlaying: !paused,
                                position: (o["elapsedSeconds"] as? Double) ?? 0, detail: "Desktop app")
    }

    private func desktopCommand(_ path: String, json: [String: Any]? = nil) {
        guard let base = desktopBase else { return }
        _ = HTTP.post(base.appendingPathComponent(path), json: json, timeout: 1, headers: desktopHeaders)
    }

    // MARK: Controls

    private func runJS(_ js: String) {
        if case .browser(let b) = lastBackend {
            AppleScriptRunner.run(script(for: b, js: js), cacheScript: false)
        }
    }

    func playPause() {
        if case .desktop = lastBackend { desktopCommand("toggle-play") } else { runJS(playPauseJS) }
    }
    func next() {
        if case .desktop = lastBackend { desktopCommand("next") } else { runJS(nextJS) }
    }
    func previous() {
        if case .desktop = lastBackend { desktopCommand("previous") } else { runJS(prevJS) }
    }
    func seek(to seconds: Double) {
        if case .desktop = lastBackend {
            desktopCommand("seek-to", json: ["seconds": Int(seconds)])
        } else {
            runJS("(function(){var v=document.querySelector('video');if(v)v.currentTime=\(String(format: "%.2f", seconds));return 'ok';})()")
        }
    }
}
