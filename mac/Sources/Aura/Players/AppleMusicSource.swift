import Foundation

private let sep = "§§"

final class AppleMusicSource: MediaSource {
    let kind = SourceKind.appleMusic
    private let bundleID = "com.apple.Music"
    var isEnabled: Bool { AppSettings.shared.srcAppleMusic }

    private let pollScript = """
    tell application "Music"
        set ps to player state as string
        if ps is "stopped" then return "stopped"
        set t to current track
        set pos to player position
        return ps & "\(sep)" & (name of t) & "\(sep)" & (artist of t) & "\(sep)" & (album of t) & "\(sep)" & ((duration of t) as string) & "\(sep)" & (pos as string) & "\(sep)" & (persistent ID of t)
    end tell
    """

    func poll() -> PlaybackSnapshot? {
        guard isAppRunning(bundleID) else { return nil }
        guard let out = AppleScriptRunner.string(pollScript) else {
            if let err = AppleScriptRunner.lastError, err.contains("Not authorized") || err.contains("-1743") {
                return PlaybackSnapshot(source: kind, track: nil, isPlaying: false, position: 0,
                                        hint: "Allow Aura to control Music in System Settings › Privacy & Security › Automation.")
            }
            return nil
        }
        if out == "stopped" { return PlaybackSnapshot(source: kind, track: nil, isPlaying: false, position: 0) }
        let f = out.components(separatedBy: sep)
        guard f.count >= 7 else { return nil }
        let track = TrackInfo(id: "am:" + f[6], title: f[1], artist: f[2], album: f[3], duration: parseNumber(f[4]))
        return PlaybackSnapshot(source: kind, track: track, isPlaying: f[0] == "playing", position: parseNumber(f[5]))
    }

    /// The cover of exactly `track`. Music answers "current track", which may already be another song
    /// mid-skip, so the script checks the persistent ID first and returns nothing on a mismatch (retried later).
    func artwork(for track: TrackInfo) -> Data? {
        let pid = track.id.hasPrefix("am:") ? String(track.id.dropFirst(3)) : track.id
        let script = """
        tell application "Music"
            try
                set t to current track
                if (persistent ID of t) is not \(AppleScriptRunner.quote(pid)) then return "mismatch"
                if (count of artworks of t) is 0 then return "none"
                return raw data of artwork 1 of t
            end try
        end tell
        """
        guard let d = AppleScriptRunner.run(script, cacheScript: false), d.descriptorType != typeUnicodeText else { return nil }
        return d.data
    }

    func playPause() { AppleScriptRunner.run("tell application \"Music\" to playpause") }
    func next() { AppleScriptRunner.run("tell application \"Music\" to next track") }
    func previous() { AppleScriptRunner.run("tell application \"Music\" to previous track") }
    func seek(to seconds: Double) {
        AppleScriptRunner.run("tell application \"Music\" to set player position to \(String(format: "%.2f", seconds))", cacheScript: false)
    }
}

final class SpotifySource: MediaSource {
    let kind = SourceKind.spotify
    private let bundleID = "com.spotify.client"
    var isEnabled: Bool { AppSettings.shared.srcSpotify }

    private let pollScript = """
    tell application "Spotify"
        set ps to player state as string
        if ps is "stopped" then return "stopped"
        set t to current track
        return ps & "\(sep)" & (name of t) & "\(sep)" & (artist of t) & "\(sep)" & (album of t) & "\(sep)" & ((duration of t) as string) & "\(sep)" & ((player position) as string) & "\(sep)" & (id of t) & "\(sep)" & (artwork url of t)
    end tell
    """

    func poll() -> PlaybackSnapshot? {
        guard isAppRunning(bundleID) else { return nil }
        guard let out = AppleScriptRunner.string(pollScript) else {
            if let err = AppleScriptRunner.lastError, err.contains("Not authorized") || err.contains("-1743") {
                return PlaybackSnapshot(source: kind, track: nil, isPlaying: false, position: 0,
                                        hint: "Allow Aura to control Spotify in System Settings › Privacy & Security › Automation.")
            }
            return nil
        }
        if out == "stopped" { return PlaybackSnapshot(source: kind, track: nil, isPlaying: false, position: 0) }
        let f = out.components(separatedBy: sep)
        guard f.count >= 8 else { return nil }
        let track = TrackInfo(id: "sp:" + f[6], title: f[1], artist: f[2], album: f[3],
                              duration: parseNumber(f[4]) / 1000, artworkURL: URL(string: f[7]))
        return PlaybackSnapshot(source: kind, track: track, isPlaying: f[0] == "playing", position: parseNumber(f[5]))
    }

    func playPause() { AppleScriptRunner.run("tell application \"Spotify\" to playpause") }
    func next() { AppleScriptRunner.run("tell application \"Spotify\" to next track") }
    func previous() { AppleScriptRunner.run("tell application \"Spotify\" to previous track") }
    func seek(to seconds: Double) {
        AppleScriptRunner.run("tell application \"Spotify\" to set player position to \(String(format: "%.2f", seconds))", cacheScript: false)
    }
}
