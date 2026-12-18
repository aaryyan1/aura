using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Effects;
using Aura.Core;
using Aura.Visuals;

namespace Aura.UI;

/// <summary>A click-through karaoke line floating over the desktop, at the top or bottom of the primary screen.</summary>
public sealed class FloatingLyricsWindow : Window
{
    private readonly TextBlock _text = new()
    {
        FontWeight = FontWeights.Bold, TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.NoWrap,
        TextTrimming = TextTrimming.CharacterEllipsis, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
    };
    private readonly LinearGradientBrush _fill = new() { StartPoint = new Point(0, 0), EndPoint = new Point(1, 0) };
    private readonly DropShadowEffect _shadow = new() { BlurRadius = 18, ShadowDepth = 0, Opacity = 0.95 };
    private int _idx = -2;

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
        _fill.GradientStops.Add(new GradientStop(Colors.White, 0));
        _fill.GradientStops.Add(new GradientStop(Colors.White, 0));
        _fill.GradientStops.Add(new GradientStop(Color.FromArgb(170, 255, 255, 255), 0));
        _fill.GradientStops.Add(new GradientStop(Color.FromArgb(170, 255, 255, 255), 1));
        _text.Foreground = _fill;
        _text.Effect = _shadow;
        _text.FontFamily = Ui.DisplayFont;
        Content = new Grid { Children = { _text } };
        SourceInitialized += (_, _) => Native.MakeClickThrough(new WindowInteropHelper(this).Handle);
        Place();
        AppSettings.Shared.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(AppSettings.FloatingLyricsPosition) or nameof(AppSettings.FloatingLyricsSize)) Place();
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
        _text.FontSize = size;
        _text.MaxWidth = Width - 40;
    }

    private void Tick(object? sender, EventArgs e)
    {
        var c = NowPlayingCenter.Shared;
        var l = c.Lyrics;
        _shadow.Color = c.Palette.PrimaryColor;
        if (l == null || !l.IsSynced || !c.TimingKnown || c.Track == null)
        {
            if (_text.Text.Length > 0) _text.Text = "";
            _idx = -2;
            return;
        }
        double t = c.LyricsTime;
        int idx = l.IndexAt(t) ?? -1;
        if (idx != _idx)
        {
            _idx = idx;
            _text.Text = idx >= 0 ? l.Lines[idx].Text : "";
            _text.BeginAnimation(OpacityProperty, new System.Windows.Media.Animation.DoubleAnimation(0.2, 1, TimeSpan.FromSeconds(0.25)));
        }
        if (idx < 0) return;
        double start = l.Lines[idx].Time;
        double end = idx + 1 < l.Lines.Count ? l.Lines[idx + 1].Time : start + 4;
        double p = Math.Clamp((t - start) / Math.Max(0.3, Math.Min(end - start, 8) * 0.92), 0, 1);
        _fill.GradientStops[1].Offset = Math.Clamp(p - 0.03, 0, 1);
        _fill.GradientStops[2].Offset = p;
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

/// <summary>
/// 3D star dust drifting toward the viewer; every beat bursts sparks from the centre, and every fourth beat sends
/// out a shockwave ring.
/// </summary>
public sealed class StarDust : FrameworkElement
{
    private struct Star { public double X, Y, Z, Hue; }
    private struct Spark { public double X, Y, Vx, Vy, Life; }
    private readonly Star[] _stars = new Star[140];
    private readonly List<Spark> _sparks = new();
    private readonly List<double> _rings = new();
    private double _last = Audio.Clock.Now;
    private int _beat;
    private readonly Random _r = new(7);
    public Point Origin { get; set; } = new(0.3, 0.42);

    public StarDust()
    {
        IsHitTestVisible = false;
        for (int i = 0; i < _stars.Length; i++) _stars[i] = NewStar(true);
        CompositionTarget.Rendering += (_, _) => { if (IsVisible && AppSettings.Shared.StarDust) InvalidateVisual(); };
        AppSettings.Shared.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(AppSettings.StarDust)) InvalidateVisual(); };
    }

    private Star NewStar(bool anyDepth) => new()
    {
        X = _r.NextDouble() * 2 - 1, Y = _r.NextDouble() * 2 - 1, Z = anyDepth ? _r.NextDouble() * 0.95 + 0.05 : 1, Hue = _r.NextDouble(),
    };

    protected override void OnRender(DrawingContext dc)
    {
        if (!AppSettings.Shared.StarDust) return;
        var now = Audio.Clock.Now;
        double dt = Math.Min(0.05, now - _last);
        _last = now;
        var m = Audio.Motion.Shared.Sample();
        var p = NowPlayingCenter.Shared.Palette;
        double w = ActualWidth, h = ActualHeight;
        if (w < 10) return;
        double speed = 0.03 + m.Glide * 0.06 + m.Pulse * 0.05;
        double cx = w * 0.5, cy = h * 0.5;
        for (int i = 0; i < _stars.Length; i++)
        {
            ref var s = ref _stars[i];
            s.Z -= speed * dt;
            if (s.Z <= 0.04) { s = NewStar(false); continue; }
            double sx = cx + s.X / s.Z * w * 0.35, sy = cy + s.Y / s.Z * h * 0.35;
            if (sx < -10 || sx > w + 10 || sy < -10 || sy > h + 10) { s = NewStar(false); continue; }
            double size = Math.Clamp(0.4 / s.Z, 0.5, 2.6);
            double a = Math.Clamp((1 - s.Z) * 1.4, 0, 0.9);
            var col = s.Hue < 0.5 ? Colors.White : s.Hue < 0.75 ? p.SecondaryColor : p.AccentColor;
            dc.DrawEllipse(new SolidColorBrush(Color.FromArgb((byte)(a * 200), col.R, col.G, col.B)), null, new Point(sx, sy), size, size);
        }

        double ox = Origin.X * w, oy = Origin.Y * h;
        if (m.BeatCount != _beat)
        {
            _beat = m.BeatCount;
            int n = 10 + (int)(m.Bass * 14);
            for (int i = 0; i < n; i++)
            {
                double ang = _r.NextDouble() * Math.PI * 2, v = 120 + _r.NextDouble() * 260;
                _sparks.Add(new Spark { X = ox, Y = oy, Vx = Math.Cos(ang) * v, Vy = Math.Sin(ang) * v, Life = 1 });
            }
            if (_beat % 4 == 0) _rings.Add(0);
        }
        var spark = p.PrimaryColor;
        for (int i = _sparks.Count - 1; i >= 0; i--)
        {
            var s = _sparks[i];
            s.Life -= dt * 1.1;
            if (s.Life <= 0) { _sparks.RemoveAt(i); continue; }
            double px = s.X, py = s.Y;
            s.X += s.Vx * dt; s.Y += s.Vy * dt;
            s.Vx *= 0.985; s.Vy *= 0.985;
            _sparks[i] = s;
            var pen = new Pen(new SolidColorBrush(Color.FromArgb((byte)(s.Life * 200), spark.R, spark.G, spark.B)), 1.6);
            dc.DrawLine(pen, new Point(px - s.Vx * 0.03, py - s.Vy * 0.03), new Point(s.X, s.Y));
        }
        var ringC = p.SecondaryColor;
        for (int i = _rings.Count - 1; i >= 0; i--)
        {
            _rings[i] += dt;
            double age = _rings[i];
            if (age > 1.4) { _rings.RemoveAt(i); continue; }
            double r = 60 + age * Math.Max(w, h) * 0.45;
            dc.DrawEllipse(null, new Pen(new SolidColorBrush(Color.FromArgb((byte)((1 - age / 1.4) * 90), ringC.R, ringC.G, ringC.B)), 2), new Point(ox, oy), r, r);
        }
    }
}
