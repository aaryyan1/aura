using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using Aura.Audio;
using Aura.Core;
using Aura.Visuals;

namespace Aura.UI;

/// <summary>
/// Additive ("plusLighter") drawing for WPF: a premultiplied pixel with zero alpha blends as src + dst,
/// because WPF composites premultiplied src-over (src + dst·(1 − αsrc)).
/// </summary>
internal static class Additive
{
    public static int Pixel(double r, double g, double b)
    {
        int R = (int)Math.Clamp(r * 255, 0, 255), G = (int)Math.Clamp(g * 255, 0, 255), B = (int)Math.Clamp(b * 255, 0, 255);
        return (R << 16) | (G << 8) | B;   // alpha 0
    }

    /// <summary>A soft round glow of the given colour for additive sprites.</summary>
    public static BitmapSource Glow(Color c, int n = 64)
    {
        var wb = new WriteableBitmap(n, n, 96, 96, PixelFormats.Pbgra32, null);
        var px = new int[n * n];
        double h = n / 2.0;
        for (int y = 0; y < n; y++)
            for (int x = 0; x < n; x++)
            {
                double d = Math.Sqrt(Math.Pow(x + 0.5 - h, 2) + Math.Pow(y + 0.5 - h, 2)) / h;
                double a = Math.Max(0, 1 - d);
                a *= a;
                px[y * n + x] = Pixel(c.R / 255.0 * a, c.G / 255.0 * a, c.B / 255.0 * a);
            }
        wb.WritePixels(new Int32Rect(0, 0, n, n), px, n * 4, 0);
        wb.Freeze();
        return wb;
    }
}

/// <summary>
/// Port of AmbientBackground (Components.swift): black, a slowly turning heavily blurred copy of the art, a drifting
/// palette mesh added like light, the Nebula visualizer dimmed, a vignette, a top-to-bottom shade and film grain.
/// Art and colour changes cross-fade over 1.5 s.
/// </summary>
public sealed class AmbientBackground : Grid
{
    private readonly Image _artA = new(), _artB = new();
    private bool _aFront = true;
    private readonly RotateTransform _rotA = new(), _rotB = new();
    private readonly TranslateTransform _posA = new(), _posB = new();
    private readonly Image _mesh = new() { Stretch = Stretch.Fill, Opacity = 0.55 };
    private readonly WriteableBitmap _meshBmp = new(48, 32, 96, 96, PixelFormats.Pbgra32, null);
    private readonly int[] _meshPx = new int[48 * 32];
    private readonly VisualizerView _viz = new() { Intensity = 0.45f, FixedMode = VisualizerMode.Nebula, Opacity = 0.6, IsHitTestVisible = false };
    private readonly Rectangle _vignette = new() { IsHitTestVisible = false };
    private readonly RadialGradientBrush _vignetteBrush = new() { MappingMode = BrushMappingMode.Absolute };
    private int _artVersion = int.MinValue;
    private double _fadeStart = -10;
    private double[] _from = new double[9], _to = new double[9];   // palette crossfade
    private Palette _palette = Palette.Default;
    private Palette _prevPalette = Palette.Default;
    private double _paletteAt = -10;

    public AmbientBackground()
    {
        IsHitTestVisible = false;
        ClipToBounds = true;
        Background = Brushes.Black;
        foreach (var (img, rot, pos) in new[] { (_artA, _rotA, _posA), (_artB, _rotB, _posB) })
        {
            img.Stretch = Stretch.UniformToFill;
            img.HorizontalAlignment = HorizontalAlignment.Center;
            img.VerticalAlignment = VerticalAlignment.Center;
            img.RenderTransformOrigin = new Point(0.5, 0.5);
            img.RenderTransform = new TransformGroup { Children = { rot, pos } };
            RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.Linear);
            img.Opacity = 0;
            Children.Add(img);
        }
        RenderOptions.SetBitmapScalingMode(_mesh, BitmapScalingMode.Linear);
        _mesh.Source = _meshBmp;
        Children.Add(_mesh);
        Children.Add(_viz);
        _vignetteBrush.GradientStops.Add(new GradientStop(Color.FromArgb(0, 0, 0, 0), 0.18));
        _vignetteBrush.GradientStops.Add(new GradientStop(Color.FromArgb(191, 0, 0, 0), 1));
        _vignette.Fill = _vignetteBrush;
        Children.Add(_vignette);
        Children.Add(new Rectangle { Fill = new LinearGradientBrush(Color.FromArgb(0, 0, 0, 0), Color.FromArgb(128, 0, 0, 0), 90), IsHitTestVisible = false });
        Children.Add(new Rectangle { Fill = Grain(), Opacity = 0.06, IsHitTestVisible = false });

        SizeChanged += (_, _) => Layout();
        AppSettings.Shared.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(AppSettings.BackgroundVisuals)) SyncViz(); };
        SyncViz();
        CompositionTarget.Rendering += (_, _) => { if (IsVisible) Tick(); };
    }

    private void SyncViz() => _viz.Visibility = AppSettings.Shared.BackgroundVisuals ? Visibility.Visible : Visibility.Collapsed;

    private void Layout()
    {
        double side = Math.Max(ActualWidth, ActualHeight) * 1.5;
        foreach (var img in new[] { _artA, _artB }) { img.Width = side; img.Height = side; img.Margin = new Thickness(-side); }
        _vignetteBrush.Center = _vignetteBrush.GradientOrigin = new Point(ActualWidth / 2, ActualHeight / 2);
        _vignetteBrush.RadiusX = _vignetteBrush.RadiusY = 1100;
    }

    /// <summary>The art blurred once (radius 90 at full size ≈ 10 px at 256) so the per-frame work is a cheap rotation.</summary>
    private static BitmapSource Blurred(BitmapSource art)
    {
        const int n = 256;
        var img = new Image { Source = art, Width = n, Height = n, Stretch = Stretch.UniformToFill, Effect = new BlurEffect { Radius = 14, KernelType = KernelType.Gaussian } };
        var host = new Grid { Width = n, Height = n, ClipToBounds = true, Background = Brushes.Black };
        host.Children.Add(img);
        // Bleed: draw the image larger so the blur has no dark rim.
        img.Margin = new Thickness(-24);
        img.Width = img.Height = n + 48;
        host.Measure(new Size(n, n));
        host.Arrange(new Rect(0, 0, n, n));
        var rtb = new RenderTargetBitmap(n, n, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(host);
        rtb.Freeze();
        return rtb;
    }

    private static Brush Grain()
    {
        const int n = 256;
        var r = new Random(11);
        var px = new int[n * n];
        for (int i = 0; i < px.Length; i++) { int v = r.Next(256); px[i] = unchecked((int)0xFF000000) | (v << 16) | (v << 8) | v; }
        var wb = new WriteableBitmap(n, n, 96, 96, PixelFormats.Pbgra32, null);
        wb.WritePixels(new Int32Rect(0, 0, n, n), px, n * 4, 0);
        wb.Freeze();
        var b = new ImageBrush(wb) { TileMode = TileMode.Tile, Viewport = new Rect(0, 0, n / 2.0, n / 2.0), ViewportUnits = BrushMappingMode.Absolute, Stretch = Stretch.Fill };
        b.Freeze();
        return b;
    }

    private void Tick()
    {
        var c = NowPlayingCenter.Shared;
        double t = Clock.Now;
        if (c.ArtworkVersion != _artVersion)
        {
            _artVersion = c.ArtworkVersion;
            _aFront = !_aFront;
            var front = _aFront ? _artA : _artB;
            front.Source = c.Artwork != null ? Blurred(c.Artwork) : null;
            _fadeStart = t;
        }
        if (c.Palette != _palette) { _prevPalette = Mix(_prevPalette, _palette, PaletteMix(t)); _palette = c.Palette; _paletteAt = t; }

        // easeInOut(1.5 s) cross-fade between the two art layers.
        double f = Math.Clamp((t - _fadeStart) / 1.5, 0, 1);
        f = f < 0.5 ? 2 * f * f : 1 - Math.Pow(-2 * f + 2, 2) / 2;
        var (fr, bk) = _aFront ? (_artA, _artB) : (_artB, _artA);
        fr.Opacity = fr.Source != null ? 0.55 * f : 0;
        bk.Opacity = bk.Source != null ? 0.55 * (1 - f) : 0;
        if (f >= 1) bk.Source = null;
        double angle = t * 3 % 360;
        foreach (var (rot, pos) in new[] { (_rotA, _posA), (_rotB, _posB) })
        {
            rot.Angle = angle;
            pos.X = Math.Sin(t * 0.05) * 60;
            pos.Y = Math.Cos(t * 0.04) * 40;
        }
        DrawMesh(t, Mix(_prevPalette, _palette, PaletteMix(t)));
    }

    private double PaletteMix(double t)
    {
        double f = Math.Clamp((t - _paletteAt) / 1.5, 0, 1);
        return f < 0.5 ? 2 * f * f : 1 - Math.Pow(-2 * f + 2, 2) / 2;
    }

    private static Palette Mix(Palette a, Palette b, double f) => new(
        System.Numerics.Vector4.Lerp(a.Primary, b.Primary, (float)f),
        System.Numerics.Vector4.Lerp(a.Secondary, b.Secondary, (float)f),
        System.Numerics.Vector4.Lerp(a.Accent, b.Accent, (float)f));

    /// <summary>PaletteMesh: a 3×3 mesh gradient whose centre point wobbles; colours added like light.</summary>
    private void DrawMesh(double t, Palette p)
    {
        var c0 = p.Primary; var c1 = p.Secondary; var c2 = p.Accent;
        var z = System.Numerics.Vector4.Zero;
        var nodes = new[] { c0 * 0.7f, z, c1 * 0.6f, z, c2 * 0.55f, z, c1 * 0.5f, z, c0 * 0.6f };
        double cx = 0.5 + Math.Sin(t * 0.21) * 0.09, cy = 0.5 + Math.Cos(t * 0.17) * 0.09;
        const int W = 48, H = 32;
        for (int y = 0; y < H; y++)
        {
            double v = (y + 0.5) / H;
            double gv = v < cy ? v / cy * 0.5 : 0.5 + (v - cy) / (1 - cy) * 0.5;
            for (int x = 0; x < W; x++)
            {
                double u = (x + 0.5) / W;
                double gu = u < cx ? u / cx * 0.5 : 0.5 + (u - cx) / (1 - cx) * 0.5;
                double fx = gu * 2, fy = gv * 2;
                int ix = Math.Min(1, (int)fx), iy = Math.Min(1, (int)fy);
                double sx = S(fx - ix), sy = S(fy - iy);
                var a = System.Numerics.Vector4.Lerp(nodes[iy * 3 + ix], nodes[iy * 3 + ix + 1], (float)sx);
                var b = System.Numerics.Vector4.Lerp(nodes[(iy + 1) * 3 + ix], nodes[(iy + 1) * 3 + ix + 1], (float)sx);
                var col = System.Numerics.Vector4.Lerp(a, b, (float)sy);
                _meshPx[y * W + x] = Additive.Pixel(col.X, col.Y, col.Z);
            }
        }
        _meshBmp.WritePixels(new Int32Rect(0, 0, W, H), _meshPx, W * 4, 0);
    }

    private static double S(double x) => x * x * (3 - 2 * x);
}

/// <summary>
/// Port of StarDustLayer + StarDustSim (Effects.swift): an ambient field drifting toward you in perspective, plus beat
/// bursts with motion streaks and a shockwave ring every fourth beat, all flying out of the album art.
/// </summary>
public sealed class StarDust : FrameworkElement
{
    private struct Particle
    {
        public double X, Y, Z, Px, Py, Pz, Vx, Vy, Vz, Size, Age, Life, Phase, Alpha;
        public int Tint;
        public bool Sparkle, Burst;
    }
    private struct Ring { public Point Center; public double Age, Life, MaxRadius, Radius, Alpha; public int Tint; }

    private readonly List<Particle> _particles = new();
    private readonly List<Ring> _rings = new();
    private readonly Random _r = new();
    private double _last;
    private int _lastBeat, _beatsSeen;
    private Palette _glowFor;
    public Point Origin { get; set; } = new(0.3, 0.42);

    public StarDust()
    {
        IsHitTestVisible = false;
        CompositionTarget.Rendering += (_, _) => { if (IsVisible && AppSettings.Shared.StarDust) InvalidateVisual(); };
        AppSettings.Shared.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(AppSettings.StarDust)) InvalidateVisual(); };
    }

    private double R(double a, double b) => a + _r.NextDouble() * (b - a);
    private static double Smooth(double e0, double e1, double x) { double t = Math.Clamp((x - e0) / (e1 - e0), 0, 1); return t * t * (3 - 2 * t); }

    private void Step(double now, Size size, bool playing)
    {
        double dt = _last == 0 ? 1.0 / 120 : Math.Min(1.0 / 20, now - _last);
        _last = now;
        var m = Motion.Shared.Sample();
        double focal = Math.Min(size.Width, size.Height) * 0.9;
        double halfW = size.Width / 2 / focal, halfH = size.Height / 2 / focal;

        int wanted = playing ? 220 : 130;
        int ambient = _particles.Count(p => !p.Burst);
        for (int k = 0; k < Math.Min(8, wanted - ambient); k++)
        {
            double z = R(1.2, 4.5), x = R(-halfW, halfW) * z * 1.3, y = R(-halfH, halfH) * z * 1.3;
            _particles.Add(new Particle
            {
                X = x, Y = y, Z = z, Px = x, Py = y, Pz = z, Vx = R(-0.01, 0.01), Vy = R(-0.03, -0.005), Size = R(0.5, 1.6), Life = R(14, 30),
                Tint = _r.NextDouble() < 0.55 ? -1 : _r.Next(3), Sparkle = _r.NextDouble() < 0.07, Phase = R(0, 20),
            });
        }

        if (playing && m.BeatCount != _lastBeat)
        {
            _lastBeat = m.BeatCount;
            _beatsSeen++;
            double ox = (Origin.X * size.Width - size.Width / 2) / focal, oy = (Origin.Y * size.Height - size.Height / 2) / focal;
            const double z0 = 1.6;
            double strength = 0.6 + m.Bass * 0.8;
            int n = 12 + (int)(strength * 12);
            for (int i = 0; i < n; i++)
            {
                double a = (double)i / n * Math.PI * 2 + R(-0.2, 0.2), elev = R(-0.3, 0.3), sp = R(0.35, 0.9) * strength;
                _particles.Add(new Particle
                {
                    X = ox * z0, Y = oy * z0, Z = z0, Px = ox * z0, Py = oy * z0, Pz = z0,
                    Vx = Math.Cos(a) * sp, Vy = Math.Sin(a) * sp * 0.9 + elev * 0.2, Vz = -R(0.2, 0.7) * strength,
                    Size = R(0.7, 1.8), Life = R(1.4, 2.4), Tint = _r.Next(3), Sparkle = _r.NextDouble() < 0.25, Burst = true, Phase = R(0, 20),
                });
            }
            if (_beatsSeen % 4 == 0)
                _rings.Add(new Ring { Center = new Point(Origin.X * size.Width, Origin.Y * size.Height), Life = 1.8, MaxRadius = Math.Min(size.Width, size.Height) * 0.6, Tint = _beatsSeen / 4 % 3 });
        }
        else if (!playing) _lastBeat = m.BeatCount;

        double drift = 0.05 + 0.3 * m.Glide;
        for (int i = 0; i < _particles.Count; i++)
        {
            var p = _particles[i];
            p.Px = p.X; p.Py = p.Y; p.Pz = p.Z;
            p.Age += dt;
            if (p.Burst)
            {
                double damp = Math.Exp(-dt * 1.6);
                p.Vx *= damp; p.Vy *= damp; p.Vz *= damp;
                p.Vy += 0.02 * dt;
                p.X += p.Vx * dt; p.Y += p.Vy * dt; p.Z += p.Vz * dt;
                double f = p.Age / p.Life;
                p.Alpha = Smooth(0, 0.05, p.Age) * (1 - Smooth(0.35, 1, f)) * (0.8 + 0.2 * Math.Sin(now * 2.5 + p.Phase));
            }
            else
            {
                p.X += p.Vx * dt; p.Y += p.Vy * dt;
                p.Z -= drift * dt;
                double tw = 0.7 + 0.3 * Math.Sin(now * (0.8 + p.Phase % 1.2) + p.Phase);
                double depth = Smooth(4.5, 3.6, p.Z) * Smooth(0.25, 0.7, p.Z);
                double life = Smooth(0, 1.5, p.Age) * (1 - Smooth(p.Life - 2, p.Life, p.Age));
                p.Alpha = tw * depth * life * (playing ? 0.9 : 0.55);
            }
            _particles[i] = p;
        }
        _particles.RemoveAll(p => p.Age > p.Life || p.Z < 0.2);
        if (_particles.Count > 700) _particles.RemoveRange(0, _particles.Count - 700);

        for (int i = 0; i < _rings.Count; i++)
        {
            var g = _rings[i];
            g.Age += dt;
            double f = Math.Min(1, g.Age / g.Life), eased = 1 - Math.Pow(1 - f, 3);
            g.Radius = 20 + eased * g.MaxRadius;
            g.Alpha = (1 - f) * (1 - f) * Smooth(0, 0.08, g.Age);
            _rings[i] = g;
        }
        _rings.RemoveAll(g => g.Age > g.Life);
    }

    // Frozen brushes in 32 alpha steps per tint (0 = white, 1..3 = palette), so a frame allocates almost nothing and
    // never pushes an opacity layer (one layer per particle was the main cost of this view).
    private const int Steps = 32;
    private readonly ImageBrush[,] _glowBrush = new ImageBrush[4, Steps + 1];
    private readonly SolidColorBrush[,] _solid = new SolidColorBrush[4, Steps + 1];
    private readonly SolidColorBrush[] _dotBrush = new SolidColorBrush[Steps + 1];

    private static int Q(double a) => (int)Math.Round(Math.Clamp(a, 0, 1) * Steps);

    private void BuildBrushes(Color[] cols)
    {
        var tints = new[] { Colors.White, cols[0], cols[1], cols[2] };
        for (int t = 0; t < 4; t++)
        {
            var src = Additive.Glow(tints[t]);
            for (int k = 0; k <= Steps; k++)
            {
                var gb = new ImageBrush(src) { Opacity = (double)k / Steps };
                gb.Freeze();
                _glowBrush[t, k] = gb;
                var sb = new SolidColorBrush(Color.FromArgb((byte)(255 * k / Steps), tints[t].R, tints[t].G, tints[t].B));
                sb.Freeze();
                _solid[t, k] = sb;
            }
        }
        for (int k = 0; k <= Steps; k++)
        {
            var d = new SolidColorBrush(Color.FromArgb((byte)(255 * k / Steps), 255, 255, 255));
            d.Freeze();
            _dotBrush[k] = d;
        }
    }

    private static Pen RoundPen(Brush b, double thickness)
    {
        var p = new Pen(b, thickness) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
        p.Freeze();
        return p;
    }

    protected override void OnRender(DrawingContext dc)
    {
        if (!AppSettings.Shared.StarDust) return;
        double w = ActualWidth, h = ActualHeight;
        if (w < 10 || h < 10) return;
        var c = NowPlayingCenter.Shared;
        double now = Clock.Now;
        Step(now, new Size(w, h), c.IsPlaying);

        var pal = c.Palette;
        var cols = new[] { pal.PrimaryColor, pal.SecondaryColor, pal.AccentColor };
        if (_glowBrush[0, 0] == null || pal != _glowFor)
        {
            _glowFor = pal;
            BuildBrushes(cols);
        }

        double focal = Math.Min(w, h) * 0.9, cx = w / 2, cy = h / 2;
        foreach (var g in _rings)
        {
            if (g.Alpha <= 0.005) continue;
            int t = g.Tint % 3 + 1;
            var center = new Point(g.Center.X, g.Center.Y);
            double rx = g.Radius, ry = g.Radius * 0.92;
            dc.DrawEllipse(null, new Pen(_solid[t, Q(g.Alpha * 0.18)], 14 * g.Alpha + 2), center, rx, ry);
            dc.DrawEllipse(null, new Pen(_solid[t, Q(g.Alpha * 0.55)], 1.2), center, rx, ry);
        }

        foreach (var p in _particles)
        {
            double a = p.Alpha;
            if (a <= 0.004 || p.Z <= 0.05) continue;
            double sx = cx + p.X / p.Z * focal, sy = cy + p.Y / p.Z * focal;
            if (sx < -40 || sx > w + 40 || sy < -40 || sy > h + 40) continue;
            double r = Math.Max(0.35, p.Size / p.Z);
            int t = p.Tint < 0 ? 0 : p.Tint % 3 + 1;
            if (p.Burst)
            {
                double px = cx + p.Px / Math.Max(p.Pz, 0.05) * focal, py = cy + p.Py / Math.Max(p.Pz, 0.05) * focal;
                int qa = Q(a * 0.5);
                if (qa > 0) dc.DrawLine(RoundPen(_solid[t, qa], r * 1.2), new Point(px, py), new Point(sx, sy));
            }
            double gr = r * 4.5;
            int qg = Q(a * 0.35 * 2.2);
            if (qg > 0) dc.DrawRectangle(_glowBrush[t, qg], null, new Rect(sx - gr, sy - gr, gr * 2, gr * 2));
            int qd = Q(a * 0.9);
            if (qd > 0) dc.DrawEllipse(_dotBrush[qd], null, new Point(sx, sy), r, r);
            if (p.Sparkle && r > 0.9)
            {
                double l = r * 5;
                int qs = Q(a * 0.55);
                if (qs == 0) continue;
                var pen = RoundPen(_solid[t, qs], Math.Max(0.4, r * 0.35));
                dc.DrawLine(pen, new Point(sx - l, sy), new Point(sx + l, sy));
                dc.DrawLine(pen, new Point(sx, sy - l), new Point(sx, sy + l));
            }
        }
    }
}
