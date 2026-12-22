using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Aura.Audio;
using Aura.Core;

namespace Aura.UI;

/// <summary>A centred toast that confirms keyboard actions. Messages in the same group update in place.</summary>
public sealed class Hud : Border
{
    private readonly TextBlock _icon = Ui.Icon("", 22);
    private readonly TextBlock _text = Ui.Text("", 15, FontWeights.SemiBold);
    private readonly Border _barTrack = new() { Width = 200, Height = 6, CornerRadius = new CornerRadius(3), Background = new SolidColorBrush(Color.FromArgb(60, 255, 255, 255)), Margin = new Thickness(0, 10, 0, 0) };
    private readonly Border _barFill = new() { Height = 6, CornerRadius = new CornerRadius(3), Background = Brushes.White, HorizontalAlignment = HorizontalAlignment.Left };
    private readonly DispatcherTimer _hide = new();
    private string _group = "";

    public Hud()
    {
        IsHitTestVisible = false;
        HorizontalAlignment = HorizontalAlignment.Center;
        VerticalAlignment = VerticalAlignment.Center;
        CornerRadius = new CornerRadius(18);
        Padding = new Thickness(26, 18, 26, 18);
        Background = new SolidColorBrush(Color.FromArgb(200, 22, 20, 28));
        BorderBrush = new SolidColorBrush(Color.FromArgb(40, 255, 255, 255));
        BorderThickness = new Thickness(1);
        Opacity = 0;
        var sp = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center };
        var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
        _icon.Margin = new Thickness(0, 0, 10, 0);
        row.Children.Add(_icon);
        _text.VerticalAlignment = VerticalAlignment.Center;
        _text.TextTrimming = TextTrimming.None;
        _text.FontFeatures();
        row.Children.Add(_text);
        sp.Children.Add(row);
        _barTrack.Child = _barFill;
        sp.Children.Add(_barTrack);
        Child = sp;
        _hide.Tick += (_, _) => { _hide.Stop(); Fade(0, 0.3); };
    }

    public void Show(string group, string glyph, string text, double? bar = null, double seconds = 1.3)
    {
        _group = group;
        _icon.Text = glyph;
        _icon.Visibility = glyph.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        _text.Text = text;
        _barTrack.Visibility = bar.HasValue ? Visibility.Visible : Visibility.Collapsed;
        if (bar.HasValue) _barFill.Width = Math.Clamp(bar.Value, 0, 1) * 200;
        Fade(1, 0.12);
        _hide.Stop();
        _hide.Interval = TimeSpan.FromSeconds(seconds);
        _hide.Start();
    }

    private void Fade(double to, double s) =>
        BeginAnimation(OpacityProperty, new System.Windows.Media.Animation.DoubleAnimation(to, TimeSpan.FromSeconds(s)));
}

/// <summary>
/// Keyboard handling (port of PlaybackKeys in Immersive.swift): Space play/pause, ↑/↓ system volume, ←/→ tap for
/// previous/next or hold to seek with acceleration, ⇧←/⇧→ jump 10 s, plus full-screen extras.
/// </summary>
public sealed class PlaybackKeys
{
    private readonly Hud _hud;
    private readonly Func<bool> _arrowsAllowed;
    private readonly bool _fullscreen;
    private Key? _held;
    private double _holdStart;
    private bool _seeking;
    private double _seekPos;
    private double _lastSeekSent;
    private readonly DispatcherTimer _timer = new(DispatcherPriority.Render) { Interval = TimeSpan.FromSeconds(1 / 30.0) };

    /// <summary>Test hooks: called instead of the real actions when set.</summary>
    public Action<string, double>? TestSink;

    public PlaybackKeys(Hud hud, Func<bool> arrowsAllowed, bool fullscreen)
    {
        _hud = hud;
        _arrowsAllowed = arrowsAllowed;
        _fullscreen = fullscreen;
        _timer.Tick += (_, _) => TickHold();
    }

    private void Act(string what, double v = 0)
    {
        if (TestSink != null) { TestSink(what, v); return; }
        var c = NowPlayingCenter.Shared;
        switch (what)
        {
            case "toggle": c.PlayPause(); break;
            case "next": c.Next(); break;
            case "previous": c.Previous(); break;
            case "seek": c.Seek(v); break;
        }
    }

    private static bool Typing => Keyboard.FocusedElement is TextBox;

    /// <summary>Returns true if the key was handled.</summary>
    public bool KeyDown(KeyEventArgs e)
    {
        if (Typing) return false;
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        bool shift = (Keyboard.Modifiers & ModifierKeys.Shift) != 0;
        bool ctrl = (Keyboard.Modifiers & ModifierKeys.Control) != 0;
        var c = NowPlayingCenter.Shared;
        if (ctrl) return false;

        switch (key)
        {
            case Key.Space:
                if (e.IsRepeat) return true;
                Act("toggle");
                _hud.Show("play", c.IsPlaying ? "\uE768" : "\uE769", c.IsPlaying ? "Play" : "Pause");
                return true;
            case Key.Up or Key.Down when _arrowsAllowed():
            {
                var v = SystemVolume.Get();
                if (v == null) { _hud.Show("vol", "\uE74F", "This output's volume can't be changed here"); return true; }
                float step = shift ? 1f / 64 : 1f / 16;
                float nv = (float)(Math.Round(v.Value / step) * step + (key == Key.Up ? step : -step));
                nv = Math.Clamp(nv, 0, 1);
                if (TestSink == null) SystemVolume.Set(nv); else TestSink("volume", nv);
                string glyph = nv <= 0.001 ? "\uE74F" : nv < 0.34 ? "\uE993" : nv < 0.67 ? "\uE994" : "\uE995";
                _hud.Show("vol", glyph, $"Volume {Math.Round(nv * 100)}%", nv);
                return true;
            }
            case Key.Left or Key.Right when _arrowsAllowed():
                if (shift)
                {
                    if (e.IsRepeat) return true;
                    if (!CanSeekNow()) return true;
                    var t = c.Track!;
                    double target = Math.Clamp(c.Position + (key == Key.Right ? 10 : -10), 0, t.Duration);
                    Act("seek", target);
                    _hud.Show("seek", key == Key.Right ? "\uE893" : "\uE892", $"{Fmt.Time(target)} / {Fmt.Time(t.Duration)}", target / t.Duration);
                    return true;
                }
                if (e.IsRepeat || _held == key) return true;   // the hold timer decides tap vs seek
                _held = key;
                _holdStart = Clock.Now;
                _seeking = false;
                _timer.Start();
                return true;
        }

        if (!_fullscreen) return false;
        switch (key)
        {
            case Key.V:
            {
                var modes = Enums.Modes;
                int i = Array.IndexOf(modes, AppSettings.Shared.VisualizerMode);
                var next = modes[(i + (shift ? -1 : 1) + modes.Length) % modes.Length];
                AppSettings.Shared.VisualizerMode = next;
                _hud.Show("mode", "\uE790", next.Name());
                return true;
            }
            case Key.L:
            {
                var s = (StageLyricsStyle)(((int)AppSettings.Shared.StageLyricsStyle + 1) % 7);
                AppSettings.Shared.StageLyricsStyle = s;
                _hud.Show("lyr", "\uE8D2", "Lyrics: " + s.Name());
                return true;
            }
            case Key.OemPlus or Key.Add or Key.OemMinus or Key.Subtract:
            {
                bool up = key is Key.OemPlus or Key.Add;
                var sp = Math.Round(Math.Clamp(AppSettings.Shared.VizSpeed + (up ? 0.1 : -0.1), 0.2, 2.5), 1);
                AppSettings.Shared.VizSpeed = sp;
                _hud.Show("speed", "\uEC4A", $"Speed {sp:0.0}×", (sp - 0.2) / 2.3);
                return true;
            }
            case Key.W:
            {
                var s = AppSettings.Shared;
                s.LyricsTiming = s.LyricsTiming == LyricsTimingMode.Word ? LyricsTimingMode.Line : LyricsTimingMode.Word;
                _hud.Show("timing", "\uE8D2", "Lyrics: " + s.LyricsTiming.Name());
                return true;
            }
            case Key.OemOpenBrackets or Key.OemCloseBrackets:
                Lyrics.LyricSync.Shared.Nudge(key == Key.OemCloseBrackets ? 0.1 : -0.1);
                _hud.Show("sync", "\uE916", $"Lyrics sync {Lyrics.LyricSync.Signed(Lyrics.LyricSync.Shared.Target)} (this song)");
                return true;
            case Key.H:
                _hud.Show("help", "", "Space  play/pause    ↑↓  volume    ←→  prev/next, hold to seek\n⇧←→  10 s    V  visualizer    L  lyric style    W  words/lines    [ ]  lyrics sync    + −  speed    Esc  exit", null, 3);
                return true;
        }
        return false;
    }

    private bool CanSeekNow()
    {
        var c = NowPlayingCenter.Shared;
        if (TestSink != null) return c.Track != null;
        if (c.Track == null || !c.TimingKnown || c.Track.Duration <= 0 || !c.CanSeek)
        {
            _hud.Show("seek", "\uE711", "This player can't seek");
            return false;
        }
        return true;
    }

    public bool KeyUp(KeyEventArgs e)
    {
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (_held != key) return false;
        _timer.Stop();
        _held = null;
        if (_seeking)
        {
            Act("seek", _seekPos);
            _seeking = false;
            return true;
        }
        Act(key == Key.Right ? "next" : "previous");
        if (TestSink == null) _hud.Show("skip", key == Key.Right ? "\uE893" : "\uE892", key == Key.Right ? "Next" : "Previous");
        return true;
    }

    /// <summary>The key-up may never arrive if focus moves away mid-hold: cancel.</summary>
    public void Cancel()
    {
        _timer.Stop();
        _held = null;
        _seeking = false;
    }

    private void TickHold()
    {
        if (_held is not Key key) { _timer.Stop(); return; }
        double held = Clock.Now - _holdStart;
        if (held < 0.32) return;
        var c = NowPlayingCenter.Shared;
        if (!_seeking)
        {
            if (!CanSeekNow()) { Cancel(); return; }
            _seeking = true;
            _seekPos = c.Position;
            _lastSeekSent = Clock.Now;
        }
        // 8× real time, 20× after 1.5 s, 45× after 4 s.
        double rate = held > 4 ? 45 : held > 1.5 ? 20 : 8;
        double dir = key == Key.Right ? 1 : -1;
        var t = c.Track!;
        _seekPos = Math.Clamp(_seekPos + dir * rate / 30.0, 0, Math.Max(0, t.Duration - 0.5));
        _hud.Show("seek", dir > 0 ? "\uEB9D" : "\uEB9E", $"{Fmt.Time(_seekPos)} / {Fmt.Time(t.Duration)}", _seekPos / t.Duration);
        if (Clock.Now - _lastSeekSent >= 0.2)
        {
            _lastSeekSent = Clock.Now;
            Act("seek", _seekPos);
        }
    }
}
