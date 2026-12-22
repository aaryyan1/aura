using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows;
using Aura.Audio;
using Aura.Core;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;

namespace Aura.Players;

public enum RepeatMode { Off, All, One }

public sealed class LibraryItem : INotifyPropertyChanged
{
    public Guid Id { get; } = Guid.NewGuid();
    public string Path { get; init; } = "";
    public string Title { get; set; } = "";
    public string Artist { get; set; } = "";
    public string Album { get; set; } = "";
    public double Duration { get; set; }
    public string DurationText => Duration > 0 ? Fmt.Time(Duration) : "";
    private bool _isCurrent;
    public bool IsCurrent { get => _isCurrent; set { _isCurrent = value; PropertyChanged?.Invoke(this, new(nameof(IsCurrent))); } }
    public event PropertyChangedEventHandler? PropertyChanged;
}

/// <summary>Aura's own player for local files (port of LocalPlayer.swift), built on NAudio. UI thread.</summary>
public sealed class LocalPlayer : INotifyPropertyChanged
{
    public static readonly string[] Extensions = { ".mp3", ".m4a", ".aac", ".wav", ".flac", ".aiff", ".aif", ".wma", ".ogg", ".opus", ".alac" };

    public ObservableCollection<LibraryItem> Queue { get; } = new();
    public event PropertyChangedEventHandler? PropertyChanged;

    private bool _shuffle;
    public bool Shuffle { get => _shuffle; set { _shuffle = value; Raise(nameof(Shuffle)); } }
    private RepeatMode _repeat = RepeatMode.All;
    public RepeatMode Repeat { get => _repeat; set { _repeat = value; Raise(nameof(Repeat)); } }

    private float _volume = 1f;
    /// <summary>Player volume 0…1 (Aura's own, separate from the Windows volume).</summary>
    public float Volume
    {
        get => _volume;
        set { _volume = Math.Clamp(value, 0f, 1f); lock (_lock) { if (_reader != null) _reader.Volume = _volume; } Raise(nameof(Volume)); }
    }

    private int _current = -1;
    public LibraryItem? Current => _current >= 0 && _current < Queue.Count ? Queue[_current] : null;
    public bool IsPlaying { get; private set; }

    private WaveOutEvent? _out;
    private AudioFileReader? _reader;
    private readonly List<int> _history = new();
    private bool _stoppingOnPurpose;
    private readonly object _lock = new();

    private void Raise(string n) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(n));

    public void RestoreLibrary()
    {
        var paths = AppSettings.Shared.LibraryPaths.Where(File.Exists).ToArray();
        AddFiles(paths, save: false);
    }

    private void SaveLibrary() => AppSettings.Shared.LibraryPaths = Queue.Select(q => q.Path).ToArray();

    public static IEnumerable<string> Expand(IEnumerable<string> paths)
    {
        foreach (var raw in paths)
        {
            string p;
            try { p = System.IO.Path.GetFullPath(raw); } catch { continue; }
            if (Directory.Exists(p))
            {
                IEnumerable<string> files;
                try { files = Directory.EnumerateFiles(p, "*.*", SearchOption.AllDirectories).OrderBy(f => f, StringComparer.OrdinalIgnoreCase).ToList(); }
                catch { continue; }
                foreach (var f in files) if (Extensions.Contains(System.IO.Path.GetExtension(f).ToLowerInvariant())) yield return f;
            }
            else if (File.Exists(p) && Extensions.Contains(System.IO.Path.GetExtension(p).ToLowerInvariant())) yield return p;
        }
    }

    public void AddFiles(IEnumerable<string> paths, bool save = true)
    {
        var existing = new HashSet<string>(Queue.Select(q => q.Path), StringComparer.OrdinalIgnoreCase);
        foreach (var f in Expand(paths))
        {
            if (!existing.Add(f)) continue;
            var item = new LibraryItem { Path = f, Title = System.IO.Path.GetFileNameWithoutExtension(f) };
            LoadMetadata(item);
            Queue.Add(item);
        }
        if (save) SaveLibrary();
    }

    private static void LoadMetadata(LibraryItem item)
    {
        try
        {
            using var tf = TagLib.File.Create(item.Path);
            if (!string.IsNullOrWhiteSpace(tf.Tag.Title)) item.Title = tf.Tag.Title;
            item.Artist = tf.Tag.FirstPerformer ?? tf.Tag.FirstAlbumArtist ?? "";
            item.Album = tf.Tag.Album ?? "";
            item.Duration = tf.Properties?.Duration.TotalSeconds ?? 0;
        }
        catch { }
    }

    /// <summary>Embedded cover, or cover/folder image next to the file.</summary>
    public static byte[]? LoadArtwork(string path)
    {
        try
        {
            using var tf = TagLib.File.Create(path);
            var pic = tf.Tag.Pictures?.FirstOrDefault();
            if (pic != null && pic.Data.Count > 0) return pic.Data.Data;
        }
        catch { }
        try
        {
            var dir = System.IO.Path.GetDirectoryName(path)!;
            foreach (var name in new[] { "cover", "folder", "front", "album", "artwork" })
                foreach (var ext in new[] { ".jpg", ".jpeg", ".png" })
                {
                    var f = System.IO.Path.Combine(dir, name + ext);
                    if (File.Exists(f)) return File.ReadAllBytes(f);
                }
        }
        catch { }
        return null;
    }

    public void Remove(IEnumerable<LibraryItem> items)
    {
        var cur = Current;
        foreach (var it in items.ToList())
        {
            if (it == cur) Stop();
            Queue.Remove(it);
        }
        _current = cur != null ? Queue.IndexOf(cur) : -1;
        _history.Clear();
        SaveLibrary();
    }

    public void Clear()
    {
        Stop();
        Queue.Clear();
        _current = -1;
        _history.Clear();
        SaveLibrary();
    }

    public void Play(int index)
    {
        if (index < 0 || index >= Queue.Count) return;
        if (_current >= 0 && _current != index) _history.Add(_current);
        StopOutput();
        _current = index;
        foreach (var q in Queue) q.IsCurrent = false;
        Queue[index].IsCurrent = true;
        try
        {
            lock (_lock)
            {
                _reader = new AudioFileReader(Queue[index].Path);
                if (Queue[index].Duration <= 0) Queue[index].Duration = _reader.TotalTime.TotalSeconds;
                var tap = new TapProvider(_reader);
                _reader.Volume = _volume;
                _out = new WaveOutEvent { DesiredLatency = 120 };
                _out.Init(tap);
                _out.PlaybackStopped += OnStopped;
                _out.Play();
            }
            IsPlaying = true;
        }
        catch (Exception ex)
        {
            App.Log(ex);
            IsPlaying = false;
            StopOutput();
            Raise(nameof(Current));
            Raise(nameof(IsPlaying));
            // A missing or unreadable file: move on, unless every song in the queue has failed in a row.
            if (++_failures < Queue.Count) Application.Current?.Dispatcher.BeginInvoke(() => Next(auto: true));
            return;
        }
        _failures = 0;
        Raise(nameof(Current));
        Raise(nameof(IsPlaying));
    }

    private int _failures;

    private void OnStopped(object? sender, StoppedEventArgs e)
    {
        // NAudio posts this through the UI SynchronizationContext, so it can arrive after a newer output has started:
        // only the output that is still current may advance the queue (otherwise Next/Previous cascade forever).
        if (_stoppingOnPurpose || !ReferenceEquals(sender, _out)) return;
        if (e.Exception != null) App.Log(e.Exception);
        Application.Current?.Dispatcher.BeginInvoke(() => { if (ReferenceEquals(sender, _out)) TrackFinished(); });
    }

    private void TrackFinished()
    {
        if (Repeat == RepeatMode.One && _current >= 0) { var c = _current; _current = -1; Play(c); return; }
        Next(auto: true);
    }

    public void TogglePlay()
    {
        if (_out == null) { if (Queue.Count > 0) Play(_current >= 0 ? _current : 0); return; }
        if (IsPlaying) Pause(); else Resume();
    }

    public void Pause()
    {
        lock (_lock) _out?.Pause();
        IsPlaying = false;
        Raise(nameof(IsPlaying));
    }

    public void Resume()
    {
        lock (_lock) _out?.Play();
        IsPlaying = _out != null;
        Raise(nameof(IsPlaying));
    }

    public void Stop()
    {
        StopOutput();
        IsPlaying = false;
        foreach (var q in Queue) q.IsCurrent = false;
        _current = -1;
        Raise(nameof(Current));
        Raise(nameof(IsPlaying));
    }

    private void StopOutput()
    {
        lock (_lock)
        {
            _stoppingOnPurpose = true;
            if (_out != null) _out.PlaybackStopped -= OnStopped;
            try { _out?.Stop(); } catch { }
            try { _out?.Dispose(); } catch { }
            try { _reader?.Dispose(); } catch { }
            _out = null;
            _reader = null;
            _stoppingOnPurpose = false;
        }
    }

    public void Next() => Next(auto: false);

    private void Next(bool auto)
    {
        if (Queue.Count == 0) return;
        int n;
        if (Shuffle && Queue.Count > 1)
        {
            do n = Random.Shared.Next(Queue.Count); while (n == _current);
        }
        else
        {
            n = _current + 1;
            if (n >= Queue.Count)
            {
                if (Repeat == RepeatMode.Off && auto) { Stop(); return; }
                n = 0;
            }
        }
        Play(n);
    }

    public void Previous()
    {
        // More than 3 s in: back to the start of this song.
        if (Position > 3 && _current >= 0) { Seek(0); return; }
        if (_history.Count > 0)
        {
            var p = _history[^1];
            _history.RemoveAt(_history.Count - 1);
            if (p < Queue.Count) { var c = _current; Play(p); if (_history.Count > 0 && _history[^1] == c) _history.RemoveAt(_history.Count - 1); return; }
        }
        if (_current > 0) Play(_current - 1);
        else Seek(0);
    }

    public double Position
    {
        get { lock (_lock) return _reader?.CurrentTime.TotalSeconds ?? 0; }
    }

    public void Seek(double seconds)
    {
        lock (_lock)
        {
            if (_reader == null) return;
            var t = TimeSpan.FromSeconds(Math.Clamp(seconds, 0, Math.Max(0, _reader.TotalTime.TotalSeconds - 0.2)));
            _reader.CurrentTime = t;
        }
    }

    public PlaybackSnapshot? Snapshot()
    {
        var c = Current;
        if (c == null) return null;
        return new PlaybackSnapshot
        {
            Source = SourceKind.Local,
            Track = new TrackInfo("local:" + c.Path, c.Title, c.Artist, c.Album, c.Duration, null, c.Path),
            IsPlaying = IsPlaying,
            Position = Position,
            Detail = "Local file",
            Key = "local",
        };
    }

    /// <summary>Passes samples through to the output and hands a copy to the analyzer.</summary>
    private sealed class TapProvider : ISampleProvider
    {
        private readonly ISampleProvider _src;
        public TapProvider(ISampleProvider src) { _src = src; }
        public WaveFormat WaveFormat => _src.WaveFormat;
        public int Read(float[] buffer, int offset, int count)
        {
            int n = _src.Read(buffer, offset, count);
            if (n > 0)
            {
                var span = buffer.AsSpan(offset, n);
                AudioAnalyzer.Shared.FeedSamples(span, WaveFormat.Channels, WaveFormat.SampleRate, AudioAnalyzer.Feed.Local);
                VocalTracker.Shared.Feed(span, WaveFormat.Channels, WaveFormat.SampleRate, AudioAnalyzer.Feed.Local);
            }
            return n;
        }
    }
}

/// <summary>Adapts LocalPlayer to the poll thread. Controls hop to the UI thread.</summary>
public sealed class LocalPlayerSource : IMediaSource
{
    private readonly LocalPlayer _p;
    private PlaybackSnapshot? _last;
    public LocalPlayerSource(LocalPlayer p) { _p = p; }
    public bool IsEnabled => true;

    public IReadOnlyList<PlaybackSnapshot> Poll()
    {
        PlaybackSnapshot? s = null;
        try { s = Application.Current?.Dispatcher.Invoke(() => _p.Snapshot(), System.Windows.Threading.DispatcherPriority.Send, CancellationToken.None, TimeSpan.FromMilliseconds(300)); }
        catch { s = _last; }
        _last = s;
        return s == null ? Array.Empty<PlaybackSnapshot>() : new[] { s };
    }

    public byte[]? Artwork(TrackInfo track, string key) => track.FilePath is string p ? LocalPlayer.LoadArtwork(p) : null;
    private static void Ui(Action a) => Application.Current?.Dispatcher.BeginInvoke(a);
    public void PlayPause(string key) => Ui(_p.TogglePlay);
    public void Next(string key) => Ui(_p.Next);
    public void Previous(string key) => Ui(_p.Previous);
    public void Seek(string key, double seconds) => Ui(() => _p.Seek(seconds));
    public bool CanSeek(string key) => true;
}
