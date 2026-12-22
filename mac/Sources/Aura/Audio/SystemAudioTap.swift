import Foundation
import CoreAudio
import AudioToolbox

/// Captures what the Mac is playing (Spotify, Music, browsers…) with a Core Audio process tap
/// and feeds it to the analyzer. macOS asks once for "System Audio Recording" permission.
final class SystemAudioTap {
    static let shared = SystemAudioTap()

    private var tapID = AudioObjectID(kAudioObjectUnknown)
    private var aggregateID = AudioObjectID(kAudioObjectUnknown)
    private var procID: AudioDeviceIOProcID?
    private let ioQueue = DispatchQueue(label: "aura.tap.io", qos: .userInteractive)
    private var sampleRate: Double = 48000
    private var listening = false
    private(set) var isRunning = false
    private(set) var lastError: String?

    /// Setup runs off the main thread: the first call blocks until the user answers the permission prompt.
    private let controlQueue = DispatchQueue(label: "aura.tap.control")

    func setEnabled(_ on: Bool) {
        controlQueue.async { on ? self.start() : self.stop() }
    }

    func start() {
        guard !isRunning else { return }
        do {
            try startTap()
            isRunning = true
            lastError = nil
            listenForDeviceChanges()
        } catch {
            lastError = "\(error)"
            NSLog("Aura: system audio tap failed: \(error)")
            stop()
        }
    }

    func stop() {
        if aggregateID != kAudioObjectUnknown {
            if let procID {
                AudioDeviceStop(aggregateID, procID)
                AudioDeviceDestroyIOProcID(aggregateID, procID)
            }
            AudioHardwareDestroyAggregateDevice(aggregateID)
        }
        if tapID != kAudioObjectUnknown {
            AudioHardwareDestroyProcessTap(tapID)
        }
        procID = nil
        aggregateID = AudioObjectID(kAudioObjectUnknown)
        tapID = AudioObjectID(kAudioObjectUnknown)
        isRunning = false
    }

    private struct TapError: Error, CustomStringConvertible {
        let step: String; let status: OSStatus
        var description: String { "\(step) failed (\(status))" }
    }

    private func check(_ status: OSStatus, _ step: String) throws {
        if status != noErr { throw TapError(step: step, status: status) }
    }

    private func startTap() throws {
        // Exclude our own process so local playback isn't counted twice.
        var excluded: [AudioObjectID] = []
        if let me = processObject(for: getpid()) { excluded.append(me) }

        let desc = CATapDescription(stereoGlobalTapButExcludeProcesses: excluded)
        desc.uuid = UUID()
        desc.muteBehavior = .unmuted
        desc.isPrivate = true
        desc.name = "Aura Visualizer Tap"
        try check(AudioHardwareCreateProcessTap(desc, &tapID), "Create process tap")

        // Tap format
        var asbd = AudioStreamBasicDescription()
        var size = UInt32(MemoryLayout<AudioStreamBasicDescription>.size)
        var addr = AudioObjectPropertyAddress(mSelector: kAudioTapPropertyFormat, mScope: kAudioObjectPropertyScopeGlobal, mElement: kAudioObjectPropertyElementMain)
        try check(AudioObjectGetPropertyData(tapID, &addr, 0, nil, &size, &asbd), "Read tap format")
        sampleRate = asbd.mSampleRate > 0 ? asbd.mSampleRate : 48000
        let isFloat = asbd.mFormatID == kAudioFormatLinearPCM && (asbd.mFormatFlags & kAudioFormatFlagIsFloat) != 0
        guard isFloat else { throw TapError(step: "Unsupported tap format", status: -1) }
        let nonInterleaved = (asbd.mFormatFlags & kAudioFormatFlagIsNonInterleaved) != 0

        let outputUID = try defaultOutputDeviceUID()
        let aggDesc: [String: Any] = [
            kAudioAggregateDeviceNameKey: "Aura Tap",
            kAudioAggregateDeviceUIDKey: UUID().uuidString,
            kAudioAggregateDeviceMainSubDeviceKey: outputUID,
            kAudioAggregateDeviceIsPrivateKey: true,
            kAudioAggregateDeviceIsStackedKey: false,
            kAudioAggregateDeviceTapAutoStartKey: true,
            kAudioAggregateDeviceSubDeviceListKey: [[kAudioSubDeviceUIDKey: outputUID]],
            kAudioAggregateDeviceTapListKey: [[
                kAudioSubTapDriftCompensationKey: true,
                kAudioSubTapUIDKey: desc.uuid.uuidString,
            ]],
        ]
        try check(AudioHardwareCreateAggregateDevice(aggDesc as CFDictionary, &aggregateID), "Create aggregate device")

        let sr = sampleRate
        try check(AudioDeviceCreateIOProcIDWithBlock(&procID, aggregateID, ioQueue) { _, inInputData, _, _, _ in
            let abl = UnsafeMutableAudioBufferListPointer(UnsafeMutablePointer(mutating: inInputData))
            guard let buf = abl.first, let data = buf.mData else { return }
            let channels = nonInterleaved ? 1 : max(1, Int(buf.mNumberChannels))
            let frames = Int(buf.mDataByteSize) / (MemoryLayout<Float>.size * channels)
            guard frames > 0 else { return }
            let samples = data.assumingMemoryBound(to: Float.self)
            AudioAnalyzer.shared.feed(samples, frames: frames, stride: channels, sampleRate: sr, source: .system)
            // Vocals need both channels: interleaved stereo, or the second buffer when non-interleaved.
            let right: UnsafePointer<Float>? = channels >= 2 ? UnsafePointer(samples + 1)
                : (abl.count > 1 ? abl[1].mData.map { UnsafePointer($0.assumingMemoryBound(to: Float.self)) } : nil)
            VocalTracker.shared.feed(left: samples, right: right, frames: frames, stride: channels, sampleRate: sr, source: .system)
        }, "Create IO proc")
        try check(AudioDeviceStart(aggregateID, procID), "Start device")
    }

    private func processObject(for pid: pid_t) -> AudioObjectID? {
        var pid = pid
        var obj = AudioObjectID(kAudioObjectUnknown)
        var size = UInt32(MemoryLayout<AudioObjectID>.size)
        var addr = AudioObjectPropertyAddress(mSelector: kAudioHardwarePropertyTranslatePIDToProcessObject, mScope: kAudioObjectPropertyScopeGlobal, mElement: kAudioObjectPropertyElementMain)
        let status = AudioObjectGetPropertyData(AudioObjectID(kAudioObjectSystemObject), &addr, UInt32(MemoryLayout<pid_t>.size), &pid, &size, &obj)
        return status == noErr && obj != kAudioObjectUnknown ? obj : nil
    }

    private func defaultOutputDeviceUID() throws -> String {
        var device = AudioObjectID(kAudioObjectUnknown)
        var size = UInt32(MemoryLayout<AudioObjectID>.size)
        var addr = AudioObjectPropertyAddress(mSelector: kAudioHardwarePropertyDefaultSystemOutputDevice, mScope: kAudioObjectPropertyScopeGlobal, mElement: kAudioObjectPropertyElementMain)
        try check(AudioObjectGetPropertyData(AudioObjectID(kAudioObjectSystemObject), &addr, 0, nil, &size, &device), "Find output device")
        var uid: Unmanaged<CFString>?
        size = UInt32(MemoryLayout<Unmanaged<CFString>?>.size)
        addr.mSelector = kAudioDevicePropertyDeviceUID
        try check(AudioObjectGetPropertyData(device, &addr, 0, nil, &size, &uid), "Read device UID")
        guard let uid else { throw TapError(step: "Read device UID", status: -1) }
        return uid.takeRetainedValue() as String
    }

    /// Rebuild the tap when the output device changes (e.g. AirPods connect).
    private func listenForDeviceChanges() {
        guard !listening else { return }
        listening = true
        var addr = AudioObjectPropertyAddress(mSelector: kAudioHardwarePropertyDefaultSystemOutputDevice, mScope: kAudioObjectPropertyScopeGlobal, mElement: kAudioObjectPropertyElementMain)
        AudioObjectAddPropertyListenerBlock(AudioObjectID(kAudioObjectSystemObject), &addr, controlQueue) { [weak self] _, _ in
            guard let self, self.isRunning else { return }
            self.stop()
            self.controlQueue.asyncAfter(deadline: .now() + 0.5) { self.start() }
        }
    }
}
