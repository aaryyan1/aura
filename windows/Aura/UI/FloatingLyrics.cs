using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Effects;
using Aura.Core;
using Aura.Lyrics;
using Aura.Visuals;

namespace Aura.UI;

/// <summary>
/// Port of FloatingLyricsView: a click-through panel over the desktop with the current line (heavy, its words lit as
/// they're sung, glowing in the palette colour) and the next line smaller beneath it. Visible only while synced lyrics play.
/// </summary>
public sealed class FloatingLyricsWindow : Window
{
    private readonly Grid _stack = new() { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Stretch, Margin = new Thickness(24, 0, 24, 0) };
    private readonly Grid _current = new() { HorizontalAlignment = HorizontalAlignment.Center };
    private readonly LitText _line = new() { HorizontalAlignment = HorizontalAlignment.Center };
    private readonly TextBlock _next = Line();
    private LyricsData? _shown;
    private readonly DropShadowEffect _glow = new() { BlurRadius = 28, ShadowDepth = 0, Opacity = 0.9 };
    private readonly Grid _glowHost = new();
    private int _idx = -2;
    private double _swap = 1, _visible = 0, _last;

    private static TextBlock Line() => new()
    {
        TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap, MaxHeight = double.PositiveInfinity,
        HorizontalAlignment = HorizontalAlignment.Center, Foreground = Brushes.White,
    };

    public FloatingLyricsWindow()
    {
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        Topmost = true;
        ShowInTaskbar = false;
        ShowActivated = false;
        ResizeMode = ResizeMode.NoResize;
        Focusable = false;
        Title = "Aura Floating Lyrics";

        _current.Children.Add(_line);
        // .shadow(primary 0.9, r14) then .shadow(black 0.55, r3, y1)
        _glowHost.Children.Add(_current);
        _glowHost.Effect = _glow;
        var dark = new Grid { Effect = new DropShadowEffect { Color = Colors.Black, BlurRadius = 6, ShadowDepth = 1, Direction = 270, Opacity = 0.55 } };
        dark.Children.Add(_glowHost);
        _next.Opacity = 0.5;
        _next.Effect = new DropShadowEffect { Color = Colors.Black, BlurRadius = 6, ShadowDepth = 1, Direction = 270, Opacity = 0.55 };
        var col = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        col.Children.Add(dark);
        _next.Margin = new Thickness(0, 8, 0, 0);
        col.Children.Add(_next);
        _stack.Children.Add(col);
        _stack.Opacity = 0;
        Content = _stack;
        SourceInitialized += (_, _) => Native.MakeClickThrough(new WindowInteropHelper(this).Handle);
        Place();
        AppSettings.Shared.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(AppSettings.FloatingLyricsPosition) or nameof(AppSettings.FloatingLyricsSize) or nameof(AppSettings.LyricsFont)) Place();
        };
        CompositionTarget.Rendering += Tick;
        Closed += (_, _) => CompositionTarget.Rendering -= Tick;
    }

    private void Place()
    {
        var s = AppSettings.Shared;
        var wa = SystemParameters.WorkArea;
        double size = s.FloatingLyricsSize;
        Width = Math.Min(wa.Width - 80, 1400);
        Height = size * 4.2;
        Left = wa.Left + (wa.Width - Width) / 2;
        Top = s.FloatingLyricsPosition == LyricsPosition.Bottom ? wa.Bottom - Height - 40 : wa.Top + 30;
        var face = s.LyricsFont.Face();
        bool single = s.LyricsFont is LyricsFont.Optima or LyricsFont.Script;
        _line.SetStyle(face.family, single ? FontWeights.Normal : FontWeights.ExtraBold, size * face.scale, 1.2, centered: true, maxRows: 2, dim: 0.45);
        _line.MaxWidth = Width - 48;
        _next.FontFamily = face.family; _next.FontSize = size * 0.58 * face.scale; _next.FontWeight = single ? FontWeights.Normal : FontWeights.SemiBold;
        _next.MaxWidth = Width - 48;
    }

    private void Tick(object? sender, EventArgs e)
    {
        double now = Audio.Clock.Now;
        double dt = _last == 0 ? 1.0 / 60 : Math.Min(0.05, now - _last);
        _last = now;
        var c = NowPlayingCenter.Shared;
        var l = c.Lyrics;
        _glow.Color = c.Palette.PrimaryColor;
        bool on = c.IsPlaying && l != null && l.IsSynced && c.TimingKnown && c.Track != null;
        _visible += ((on ? 1 : 0) - _visible) * (1 - Math.Exp(-dt / 0.27));
        if (l == null || !l.IsSynced) { _idx = -2; _stack.Opacity = _visible; return; }

        double t = c.LyricsTime;
        int idx = l.IndexAt(t) ?? -1;
        if (idx != _idx || !ReferenceEquals(l, _shown))
        {
            _idx = idx;
            _shown = l;
            _line.SetWords(LyricTimeline.Shared.EstimatedWords(l, idx).Select(w => w.Text), 0);
            _next.Text = idx + 1 < l.Lines.Count ? l.Lines[idx + 1].Text : "";
            _swap = 0;
        }
        // blurReplace: blur and fade in over ~0.45 s.
        if (_swap < 1)
        {
            _swap = Math.Min(1, _swap + dt / 0.45);
            double k = 1 - Math.Pow(1 - _swap, 3);
            _current.Opacity = _next.Opacity = k;
            _next.Opacity = 0.5 * k;
            var blur = (1 - k) * 12;
            _current.Effect = blur > 0.2 ? new BlurEffect { Radius = blur } : null;
        }
        _stack.Opacity = _visible;
        if (idx < 0) return;
        _line.Light(LitText.Live(l, idx), t);
    }
}

public sealed class FloatingLyricsController
{
    public static FloatingLyricsController Shared { get; } = new();
    private FloatingLyricsWindow? _w;

    private FloatingLyricsController()
    {
        AppSettings.Shared.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(AppSettings.FloatingLyrics)) Apply(); };
    }

    public void Apply()
    {
        if (AppSettings.Shared.FloatingLyrics)
        {
            if (_w != null) return;
            _w = new FloatingLyricsWindow();
            _w.Show();
        }
        else
        {
            _w?.Close();
            _w = null;
        }
    }
}
