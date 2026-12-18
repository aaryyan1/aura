import Foundation

/// Runs AppleScript. Call only from NowPlayingCenter's serial poll queue.
enum AppleScriptRunner {
    private static var cache: [String: NSAppleScript] = [:]
    private(set) static var lastError: String?

    @discardableResult
    static func run(_ source: String, cacheScript: Bool = true) -> NSAppleEventDescriptor? {
        let script: NSAppleScript
        if cacheScript, let cached = cache[source] {
            script = cached
        } else {
            guard let s = NSAppleScript(source: source) else { return nil }
            script = s
            if cacheScript { cache[source] = s }
        }
        var error: NSDictionary?
        let result = script.executeAndReturnError(&error)
        if let error {
            lastError = (error[NSAppleScript.errorMessage] as? String) ?? "\(error)"
            return nil
        }
        lastError = nil
        return result
    }

    static func string(_ source: String) -> String? {
        run(source)?.stringValue
    }

    /// Escapes text for use inside an AppleScript string literal.
    static func quote(_ s: String) -> String {
        "\"" + s.replacingOccurrences(of: "\\", with: "\\\\").replacingOccurrences(of: "\"", with: "\\\"") + "\""
    }
}
