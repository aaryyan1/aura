using Aura.Core;
using NAudio.CoreAudioApi;
using NAudio.CoreAudioApi.Interfaces;
using NAudio.Wave;

namespace Aura.Audio;

/// <summary>
/// WASAPI loopback capture of the default output device (the Windows equivalent of the Mac's Core Audio tap).
/// Restarts when the default device changes. No permission prompt is needed on Windows.
/// </summary>
public sealed class LoopbackCapture : IMMNotificationClient
{
    public static LoopbackCapture Shared { get; } = new();

    private WasapiLoopbackCapture? _capture;
    private readonly MMDeviceEnumerator _enumerator = new();
    private readonly object _lock = new();
    private bool _wanted;
    private Timer? _restartTimer;

    private LoopbackCapture()
    {
        try { _enumerator.RegisterEndpointNotificationCallback(this); } catch { }
        AppSettings.Shared.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(AppSettings.AudioReactive)) Apply();
        };
    }

    public void Apply()
    {
        _wanted = AppSettings.Shared.AudioReactive;
        if (_wanted) Restart(); else Stop();
    }

    public bool IsRunning { get { lock (_lock) return _capture != null; } }

    private void Restart()
    {
        lock (_lock)
        {
            StopLocked();
            if (!_wanted) return;
            try
            {
                var cap = new WasapiLoopbackCapture();
                var fmt = cap.WaveFormat;
                int ch = fmt.Channels;
                double sr = fmt.SampleRate;
                bool isFloat = fmt.Encoding == WaveFormatEncoding.IeeeFloat ||
                               (fmt is WaveFormatExtensible ext && ext.SubFormat == NAudio.Dmo.AudioMediaSubtypes.MEDIASUBTYPE_IEEE_FLOAT);
                float[] buf = Array.Empty<float>();
                cap.DataAvailable += (_, e) =>
                {
                    if (e.BytesRecorded == 0) return;
                    if (isFloat && fmt.BitsPerSample == 32)
                    {
                        var span = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, float>(e.Buffer.AsSpan(0, e.BytesRecorded));
                        AudioAnalyzer.Shared.FeedSamples(span, ch, sr, AudioAnalyzer.Feed.System);
                        VocalTracker.Shared.Feed(span, ch, sr, AudioAnalyzer.Feed.System);
                    }
                    else if (fmt.BitsPerSample == 16)
                    {
                        int n = e.BytesRecorded / 2;
                        if (buf.Length < n) buf = new float[n];
                        for (int i = 0; i < n; i++) buf[i] = BitConverter.ToInt16(e.Buffer, i * 2) / 32768f;
                        AudioAnalyzer.Shared.FeedSamples(buf.AsSpan(0, n), ch, sr, AudioAnalyzer.Feed.System);
                        VocalTracker.Shared.Feed(buf.AsSpan(0, n), ch, sr, AudioAnalyzer.Feed.System);
                    }
                };
                cap.RecordingStopped += (_, _) => { };
                cap.StartRecording();
                _capture = cap;
            }
            catch
            {
                _capture = null;
            }
        }
    }

    private void Stop() { lock (_lock) StopLocked(); }

    private void StopLocked()
    {
        var c = _capture;
        _capture = null;
        if (c == null) return;
        try { c.StopRecording(); } catch { }
        try { c.Dispose(); } catch { }
    }

    private void ScheduleRestart()
    {
        _restartTimer?.Dispose();
        _restartTimer = new Timer(_ => { if (_wanted) Restart(); }, null, 400, Timeout.Infinite);
    }

    public void OnDefaultDeviceChanged(DataFlow flow, Role role, string defaultDeviceId)
    {
        if (flow == DataFlow.Render && role == Role.Multimedia) ScheduleRestart();
    }
    public void OnDeviceStateChanged(string deviceId, DeviceState newState) { }
    public void OnDeviceAdded(string pwstrDeviceId) { }
    public void OnDeviceRemoved(string deviceId) { }
    public void OnPropertyValueChanged(string pwstrDeviceId, PropertyKey key) { }
}

/// <summary>The default output device's master volume (↑/↓ keys).</summary>
public static class SystemVolume
{
    private static readonly MMDeviceEnumerator Enumerator = new();

    private static AudioEndpointVolume? Endpoint()
    {
        try { return Enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia).AudioEndpointVolume; }
        catch { return null; }
    }

    /// <summary>0…1, or null if this output has no settable volume.</summary>
    public static float? Get()
    {
        try { return Endpoint()?.MasterVolumeLevelScalar; } catch { return null; }
    }

    public static bool Set(float v)
    {
        try
        {
            var ep = Endpoint();
            if (ep == null) return false;
            ep.MasterVolumeLevelScalar = Math.Clamp(v, 0, 1);
            if (v > 0 && ep.Mute) ep.Mute = false;
            return true;
        }
        catch { return false; }
    }
}
