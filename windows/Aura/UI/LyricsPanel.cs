using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using Aura.Audio;
using Aura.Core;
using Aura.Lyrics;

namespace Aura.UI;

/// <summary>
/// Synced lyrics that move in a spring cascade, line by line. The current line is bright with a karaoke fill;
/// following lines fade and blur. Hovering unblurs every line; clicking a line seeks to it.
/// </summary>
public sealed class LyricsPanel : Grid
{
    private readonly Canvas _canvas = new() { ClipToBounds = true };
    private readonly TextBlock _message = Ui.Text("", 22, FontWeights.SemiBold, "TextDimBrush");
    private readonly ScrollViewer _plainScroll = new() { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Visibility = Visibility.Collapsed };
    private readonly TextBlock _plain = Ui.Text("", 20, FontWeights.SemiBold, "TextDimBrush");
    private readonly TextBlock _offset = Ui.Text("+0.0s", 13, FontWeights.SemiBold);
    private readonly TextBlock _source = Ui.Text("", 12, null, "TextFaintBrush");
    private readonly Grid _footer = new();

    private LyricsData? _lyrics;
    private readonly List<LineView> _lines = new();
    private double _last = Clock.Now;
    private bool _hover;
    private double _fontSize = 34;

    private sealed class LineView
    {
        public TextBlock Text = null!;
        public Spring Y = new(0, 90, 17);
        public double Height;
        public BlurEffect Blur = new() { Radius = 0, RenderingBias = RenderingBias.Performance };
        public LinearGradientBrush Fill = null!;
        public double LastWidth;
    }

    public LyricsPanel()
    {
        RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _canvas.Background = Brushes.Transparent;
        Children.Add(_canvas);
        _message.HorizontalAlignment = HorizontalAlignment.Left;
        _message.VerticalAlignment = VerticalAlignment.Center;
        _message.TextWrapping = TextWrapping.Wrap;
        Children.Add(_message);
        _plain.TextWrapping = TextWrapping.Wrap;
        _plain.TextTrimming = TextTrimming.None;
        _plain.LineHeight = 34;
        _plainScroll.Content = _plain;
        Children.Add(_plainScroll);

        // Footer: "Sync − +0.0s +" and the lyrics source.
        var sync = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        var lbl = Ui.Text("Sync", 13, null, "TextDimBrush");
        lbl.VerticalAlignment = VerticalAlignment.Center;
        lbl.Margin = new Thickness(0, 0, 6, 0);
        sync.Children.Add(lbl);
        var minus = Ui.IconButton("\uE738", () => AppSettings.Shared.LyricsOffset -= 0.1, "Lyrics earlier", 11);
        var plus = Ui.IconButton("\uE710", () => AppSettings.Shared.LyricsOffset += 0.1, "Lyrics later", 11);
        minus.Width = minus.Height = plus.Width = plus.Height = 28;
        _offset.VerticalAlignment = VerticalAlignment.Center;
        _offset.MinWidth = 46;
        _offset.TextAlignment = TextAlignment.Center;
        sync.Children.Add(minus);
        sync.Children.Add(_offset);
        sync.Children.Add(plus);
        _footer.Children.Add(sync);
        _source.HorizontalAlignment = HorizontalAlignment.Right;
        _source.VerticalAlignment = VerticalAlignment.Center;
        _footer.Children.Add(_source);
        _footer.Margin = new Thickness(0, 8, 0, 0);
        SetRow(_footer, 1);
        Children.Add(_footer);

        _canvas.MouseEnter += (_, _) => _hover = true;
        _canvas.MouseLeave += (_, _) => _hover = false;
        AppSettings.Shared.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(AppSettings.LyricsOffset)) UpdateOffset(); };
        UpdateOffset();
        NowPlayingCenter.Shared.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(NowPlayingCenter.Lyrics) or nameof(NowPlayingCenter.LyricsState) or nameof(NowPlayingCenter.Track)) Rebuild();
        };
        SizeChanged += (_, _) => Rebuild();
        IsVisibleChanged += (_, _) => Hook();
        Loaded += (_, _) => { Rebuild(); Hook(); };
        Unloaded += (_, _) => Unhook();
    }

    private void UpdateOffset()
    {
        var o = AppSettings.Shared.LyricsOffset;
        _offset.Text = (o >= 0 ? "+" : "") + o.ToString("0.0") + "s";
    }

    private bool _hooked;
    private void Hook()
    {
        if (IsVisible && !_hooked) { CompositionTarget.Rendering += Tick; _hooked = true; _last = Clock.Now; }
        else if (!IsVisible) Unhook();
    }
    private void Unhook() { if (_hooked) { CompositionTarget.Rendering -= Tick; _hooked = false; } }

    private void Rebuild()
    {
        var c = NowPlayingCenter.Shared;
        _lyrics = c.Lyrics;
        _canvas.Children.Clear();
        _lines.Clear();
        _plainScroll.Visibility = Visibility.Collapsed;
        _message.Visibility = Visibility.Collapsed;
        _source.Text = _lyrics?.Source ?? "";
        _footer.Visibility = c.Track != null ? Visibility.Visible : Visibility.Collapsed;

        if (c.Track == null) { Message("Play something in Spotify, YouTube Music, Apple Music or your browser — Aura follows along."); return; }
        if (c.LyricsState == LyricsState.Loading) { Message("Looking for lyrics…"); return; }
        if (_lyrics == null) { Message(c.LyricsState == LyricsState.NotFound ? "No lyrics found for this song." : ""); return; }
        if (!_lyrics.IsSynced || !c.TimingKnown)
        {
            _plain.Text = _lyrics.Plain ?? string.Join("\n", _lyrics.Lines.Select(l => l.Text));
            _plainScroll.Visibility = Visibility.Visible;
            return;
        }
        double width = Math.Max(100, ActualWidth - 10);
        _fontSize = Math.Clamp(width / 16, 22, 40);
        foreach (var l in _lyrics.Lines)
        {
            var lv = new LineView();
            lv.Fill = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(1, 0) };
            lv.Fill.GradientStops.Add(new GradientStop(Colors.White, 0));
            lv.Fill.GradientStops.Add(new GradientStop(Colors.White, 0));
            lv.Fill.GradientStops.Add(new GradientStop(Color.FromArgb(150, 255, 255, 255), 0));
            lv.Fill.GradientStops.Add(new GradientStop(Color.FromArgb(150, 255, 255, 255), 1));
            var tb = new TextBlock
            {
                Text = l.Text, FontSize = _fontSize, FontWeight = FontWeights.Bold, FontFamily = Ui.DisplayFont,
                TextWrapping = TextWrapping.Wrap, Width = width, Foreground = Brushes.White, Cursor = Cursors.Hand,
                Effect = lv.Blur,
            };
            var time = l.Time;
            tb.MouseLeftButtonUp += (_, _) => NowPlayingCenter.Shared.Seek(Math.Max(0, time - AppSettings.Shared.LyricsOffset));
            tb.Measure(new Size(width, double.PositiveInfinity));
            lv.Height = tb.DesiredSize.Height + _fontSize * 0.55;
            lv.Text = tb;
            _canvas.Children.Add(tb);
            _lines.Add(lv);
        }
        // Start everything in place (no fly-in from the top).
        Layout(0, snap: true);
    }

    private void Message(string text)
    {
        _message.Text = text;
        _message.Visibility = Visibility.Visible;
        _message.MaxWidth = Math.Max(100, ActualWidth - 20);
    }

    private int _currentIdx = -1;

    private void Tick(object? sender, EventArgs e)
    {
        var now = Clock.Now;
        double dt = Math.Min(0.05, now - _last);
        _last = now;
        if (_lyrics == null || _lines.Count == 0 || dt <= 0) return;
        var c = NowPlayingCenter.Shared;
        double t = c.LyricsTime;
        int idx = _lyrics.IndexAt(t) ?? -1;
        if (idx != _currentIdx) _currentIdx = idx;
        Layout(dt, snap: false);

        // Karaoke fill on the current line.
        for (int i = 0; i < _lines.Count; i++)
        {
            var lv = _lines[i];
            double progress;
            if (i < idx) progress = 1;
            else if (i > idx) progress = 0;
            else
            {
                double start = _lyrics.Lines[i].Time;
                double end = i + 1 < _lyrics.Lines.Count ? _lyrics.Lines[i + 1].Time : start + 4;
                progress = Math.Clamp((t - start) / Math.Max(0.3, Math.Min(end - start, 8) * 0.92), 0, 1);
            }
            if (i == idx)
            {
                var stops = lv.Fill.GradientStops;
                double p = progress * 1.04;
                stops[1].Offset = Math.Clamp(p - 0.04, 0, 1);
                stops[2].Offset = Math.Clamp(p, 0, 1);
                if (lv.Text.Foreground != lv.Fill) lv.Text.Foreground = lv.Fill;
            }
            else if (lv.Text.Foreground != Brushes.White) lv.Text.Foreground = Brushes.White;
        }
    }

    private void Layout(double dt, bool snap)
    {
        int idx = Math.Max(0, _currentIdx);
        double anchor = ActualHeight * 0.3;
        // Cumulative positions relative to the current line.
        double y = anchor;
        for (int i = idx; i < _lines.Count; i++) { Place(i, y, dt, snap, i - idx); y += _lines[i].Height; }
        y = anchor;
        for (int i = idx - 1; i >= 0; i--) { y -= _lines[i].Height; Place(i, y, dt, snap, i - idx); }
    }

    private void Place(int i, double target, double dt, bool snap, int distance)
    {
        var lv = _lines[i];
        if (snap) { lv.Y.Value = target; lv.Y.Velocity = 0; }
        else
        {
            // Lines further away follow a touch later: a cascade, like water.
            var ad = Math.Abs(distance);
            lv.Y.Stiffness = Math.Max(40, 110 - ad * 9);
            lv.Y.Damping = 2 * Math.Sqrt(lv.Y.Stiffness) * 0.92;
            lv.Y.Step(target, dt);
        }
        bool visible = lv.Y.Value > -lv.Height * 2 && lv.Y.Value < ActualHeight + lv.Height;
        lv.Text.Visibility = visible ? Visibility.Visible : Visibility.Hidden;
        if (!visible) return;
        Canvas.SetTop(lv.Text, lv.Y.Value);
        int d = Math.Abs(distance);
        double opacity = distance == 0 ? 1 : distance < 0 ? Math.Max(0.12, 0.42 - (d - 1) * 0.1) : Math.Max(0.1, 0.5 - (d - 1) * 0.09);
        if (_hover) opacity = Math.Max(opacity, 0.6);
        lv.Text.Opacity = opacity;
        double blur = _hover || distance == 0 ? 0 : Math.Min(9, d * 1.7);
        if (Math.Abs(lv.Blur.Radius - blur) > 0.05) lv.Blur.Radius += (blur - lv.Blur.Radius) * (snap ? 1 : 0.2);
    }
}
