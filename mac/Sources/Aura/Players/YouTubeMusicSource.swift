import Foundation

/// YouTube Music support, two ways:
/// 1. A music.youtube.com tab in Safari, Chrome, Arc, Brave, Edge, Vivaldi or Chromium (read via AppleScript + JavaScript).
/// 2. The open-source YouTube Music desktop app (th-ch / "Pear") with its API Server plugin enabled.
/// With `video: true` it follows regular YouTube instead: a youtube.com/watch tab, with artist and song
/// read from the video title.
final class YouTubeMusicSource: MediaSource {
    /// Regular YouTube (youtube.com) rather than YouTube Music.
    let video: Bool
    let kind: SourceKind
    var isEnabled: Bool {
        video ? AppSettings.shared.srcYouTubeVideo : (AppSettings.shared.srcYouTubeBrowser || AppSettings.shared.srcYouTubeDesktop)
    }
    init(video: Bool = false) {
        self.video = video
        kind = video ? .youtube : .youtubeMusic
    }
    private var siteName: String { video ? "YouTube" : "YouTube Music" }
    /// AppleScript condition matching this site's tabs (`t` is the tab's URL).
    private var urlTest: String {
        video ? "(t starts with \"https://www.youtube.com/watch\" or t starts with \"https://youtube.com/watch\" or t starts with \"https://m.youtube.com/watch\")"
              : "(t starts with \"https://music.youtube.com\")"
    }
    /// The last real track seen, kept while an ad plays.
    private var lastTrack: TrackInfo?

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
    private var pollJS: String { video ? videoPollJS : musicPollJS }
    private let videoPollJS = "(function(){try{var p=document.querySelector('.html5-video-player');if(p&&p.classList.contains('ad-showing'))return JSON.stringify({ad:1});var v=document.querySelector('.html5-main-video')||document.querySelector('video');var m=navigator.mediaSession.metadata;if(!v)return '';var tt=(m&&m.title)||document.title.replace(/^\\(\\d+\\)\\s*/,'').replace(/ - YouTube$/,'');var ch=document.querySelector('ytd-watch-metadata ytd-channel-name a');var a=(m&&m.artist)||(ch?ch.textContent:'');var art=(m&&m.artwork&&m.artwork.length)?m.artwork[m.artwork.length-1].src:'';var id=(new URLSearchParams(location.search)).get('v')||'';if(!art&&id)art='https://i.ytimg.com/vi/'+id+'/hqdefault.jpg';var px=null;try{var c=window.__auraCv||(window.__auraCv=document.createElement('canvas'));c.width=24;c.height=14;var x=c.getContext('2d');x.drawImage(v,0,0,24,14);var q=x.getImageData(0,0,24,14).data;px=[];for(var i=0;i<q.length;i+=4){px.push(q[i],q[i+1],q[i+2]);}}catch(e){}return JSON.stringify({t:tt,a:a.trim(),al:'',art:art,d:v.duration||0,p:v.currentTime||0,pl:!v.paused,id:id,px:px});}catch(e){return '';}})()"
    private let musicPollJS = "(function(){try{var m=navigator.mediaSession.metadata;var v=document.querySelector('video');if(!m||!v)return '';var a=(m.artwork&&m.artwork.length)?m.artwork[m.artwork.length-1].src:'';return JSON.stringify({t:m.title||'',a:m.artist||'',al:m.album||'',art:a,d:v.duration||0,p:v.currentTime||0,pl:!v.paused,id:(new URLSearchParams(location.search)).get('v')||''});}catch(e){return '';}})()"
    private var playPauseJS: String { video ? "(function(){var b=document.querySelector('.ytp-play-button');if(b){b.click();return 'ok';}var v=document.querySelector('video');if(v){if(v.paused){v.play();}else{v.pause();}}return 'ok';})()" : musicPlayPauseJS }
    private var nextJS: String { video ? "(function(){var b=document.querySelector('.ytp-next-button');if(b)b.click();return 'ok';})()" : musicNextJS }
    private var prevJS: String { video ? "(function(){var v=document.querySelector('video');if(v&&v.currentTime>3){v.currentTime=0;return 'ok';}var b=document.querySelector('.ytp-prev-button');if(b&&b.offsetParent&&getComputedStyle(b).display!='none'){b.click();}else{history.back();}return 'ok';})()" : musicPrevJS }
    private let musicPlayPauseJS = "(function(){var b=document.querySelector('ytmusic-player-bar #play-pause-button');if(b){b.click();return 'ok';}var v=document.querySelector('video');if(v){if(v.paused){v.play();}else{v.pause();}}return 'ok';})()"
    private let musicNextJS = "(function(){var b=document.querySelector('ytmusic-player-bar .next-button');if(b)b.click();return 'ok';})()"
    private let musicPrevJS = "(function(){var b=document.querySelector('ytmusic-player-bar .previous-button');if(b)b.click();return 'ok';})()"

    // MARK: Polling

    func poll() -> PlaybackSnapshot? {
        if !video, AppSettings.shared.srcYouTubeDesktop, let snap = pollDesktop() {
            lastBackend = .desktop
            return snap
        }
        if video ? AppSettings.shared.srcYouTubeVideo : AppSettings.shared.srcYouTubeBrowser {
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
        // Look at every matching tab and prefer one that's playing (people keep many YouTube tabs open).
        let run = b.isSafari ? "set r to (do JavaScript \(jsLit) in tb)" : "tell tb to set r to execute javascript \(jsLit)"
        let titleOf = b.isSafari ? "name of tb" : "title of tb"
        return """
        set firstHit to ""
        tell application "\(b.name)"
            repeat with w in windows
                repeat with tb in tabs of w
                    set t to (URL of tb)
                    if \(urlTest) then
                        try
                            \(run)
                            if r contains "\\"pl\\":true" then return "JS§§" & r
                            if firstHit is "" then set firstHit to "JS§§" & r
                        on error
                            if firstHit is "" then set firstHit to "TITLE§§" & (\(titleOf))
                        end try
                    end if
                end repeat
            end repeat
        end tell
        return firstHit
        """
    }

    /// For tests: the poll script for each browser, and the page JavaScript.
    func debugScripts() -> [(String, String)] { browsers.map { ($0.name, script(for: $0, js: pollJS)) } + [("page.js", pollJS)] }

    private func pollBrowser(_ b: Browser) -> PlaybackSnapshot? {
        guard let out = AppleScriptRunner.string(script(for: b, js: pollJS)), !out.isEmpty else { return nil }
        if out.hasPrefix("JS§§") {
            let json = String(out.dropFirst(4))
            let o = json.data(using: .utf8).flatMap { try? JSONSerialization.jsonObject(with: $0) as? [String: Any] }
            if o?["ad"] != nil {
                // An ad is playing: keep showing the song, paused, until it's back.
                return PlaybackSnapshot(source: kind, track: lastTrack, isPlaying: false, position: 0, detail: b.name + " · ad")
            }
            guard let o, var title = o["t"] as? String, !title.isEmpty else {
                return PlaybackSnapshot(source: kind, track: nil, isPlaying: false, position: 0, detail: b.name)
            }
            var artist = cleanArtist((o["a"] as? String) ?? "")
            if video { (title, artist) = Self.songFromVideo(title: title, channel: artist) }
            let vid = (o["id"] as? String) ?? ""
            let track = TrackInfo(id: (video ? "ytv:" : "yt:") + (vid.isEmpty ? title + artist : vid),
                                  title: title, artist: artist,
                                  album: (o["al"] as? String) ?? "",
                                  duration: (o["d"] as? Double) ?? 0,
                                  artworkURL: (o["art"] as? String).flatMap(URL.init(string:)))
            lastTrack = track
            if video, let px = o["px"] as? [Int] {
                let tid = track.id
                DispatchQueue.main.async { MusicVideo.shared.frame(px, width: 24, height: 14, fromPlayer: false, trackID: tid) }
            }
            return PlaybackSnapshot(source: kind, track: track, isPlaying: (o["pl"] as? Bool) ?? false,
                                    position: (o["p"] as? Double) ?? 0, detail: b.name)
        }
        // JavaScript from Apple Events is off: fall back to the tab title.
        var title = String(out.dropFirst(7))
        for suffix in [" - YouTube Music", " – YouTube Music", " - YouTube"] where title.hasSuffix(suffix) {
            title = String(title.dropLast(suffix.count))
        }
        if let r = title.range(of: #"^\(\d+\)\s*"#, options: .regularExpression) { title.removeSubrange(r) }
        let hint = b.isSafari
            ? "For full \(siteName) support, enable Safari › Settings › Advanced › Show features for web developers, then Develop › Allow JavaScript from Apple Events."
            : "For full \(siteName) support, enable View › Developer › Allow JavaScript from Apple Events in \(b.name)."
        guard !title.isEmpty, title != "YouTube Music", title != "YouTube" else {
            return PlaybackSnapshot(source: kind, track: nil, isPlaying: false, position: 0, detail: b.name, hint: hint)
        }
        var artist = ""
        if video {
            (title, artist) = Self.songFromVideo(title: title, channel: "")
        } else {
            let parts = title.components(separatedBy: " - ")
            if parts.count >= 2 { title = parts[0]; artist = parts[1...].joined(separator: " - ") }
        }
        let track = TrackInfo(id: (video ? "ytv:" : "yt:") + title + artist, title: title, artist: artist, album: "", duration: 0)
        return PlaybackSnapshot(source: kind, track: track, isPlaying: true, playStateKnown: false,
                                position: 0, detail: b.name, hint: hint)
    }

    private func cleanArtist(_ s: String) -> String {
        s.hasSuffix(" - Topic") ? String(s.dropLast(8)) : s
    }

    /// Works out artist and song from a YouTube video: "Drake - Solar Eclipse (Official Audio)" on DrakeVEVO
    /// → ("Solar Eclipse", "Drake"). Without a dash, the channel (minus "VEVO", "- Topic", "Official") is the artist.
    static func songFromVideo(title raw: String, channel: String) -> (title: String, artist: String) {
        var t = raw.trimmingCharacters(in: .whitespaces)
        // "Song | Official Video" style tails.
        if let bar = t.range(of: " | ") ?? t.range(of: " ｜ ") {
            let tail = t[bar.upperBound...].lowercased()
            if ["official", "video", "audio", "lyric", "visualizer", "mv", "live", "4k", "hd"].contains(where: { tail.contains($0) }) || t[..<bar.lowerBound].contains(" - ") {
                t = String(t[..<bar.lowerBound])
            }
        }
        t = LyricsService.cleanTitle(t)
        var artist = ""
        for sep in [" - ", " – ", " — ", " -- ", " ~ "] {
            if let r = t.range(of: sep) {
                artist = String(t[..<r.lowerBound]).trimmingCharacters(in: .whitespaces)
                t = String(t[r.upperBound...]).trimmingCharacters(in: .whitespaces)
                break
            }
        }
        if artist.isEmpty {
            var c = channel.trimmingCharacters(in: .whitespaces)
            for suffix in [" - Topic", "VEVO", "Vevo", " Official", "Official", " Music"] where c.hasSuffix(suffix) && c.count > suffix.count {
                c = String(c.dropLast(suffix.count)).trimmingCharacters(in: .whitespaces)
            }
            artist = c
        }
        // Strip wrapping quotes and trailing "Lyrics"/"Official Video" words left without brackets.
        t = t.trimmingCharacters(in: CharacterSet(charactersIn: "\"'“”‘’ "))
        for tail in [" Official Music Video", " Official Video", " Official Audio", " Lyric Video", " Lyrics", " Audio", " Visualizer"] where t.lowercased().hasSuffix(tail.lowercased()) {
            t = String(t.dropLast(tail.count)).trimmingCharacters(in: .whitespaces)
        }
        t = t.trimmingCharacters(in: CharacterSet(charactersIn: "\"'“”‘’ "))
        return (t.isEmpty ? raw : t, artist)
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
