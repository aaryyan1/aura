using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;
using System.Windows.Shapes;
using Aura.Audio;
using Aura.Core;
using Aura.Visuals;

namespace Aura.UI;

/// <summary>
/// Port of ArtworkStage (Effects.swift): idle float and mouse tilt with a moving sheen, Ken Burns drift, beat bump,
/// a vinyl record that slides out and spins, a mirrored reflection, and a soft dissolve (with a little swing) between covers.
/// The sleeve and vinyl are textured meshes in one Viewport3D so the tilt has real perspective and stay on the GPU.
/// </summary>
public sealed class ArtworkStage : Canvas
{
    public const double Radius = 22;

    private double _size = 300;
    /// <summary>Side of the square artwork in DIPs (the Mac's <c>size</c>).</summary>
    public double Size
    {
        get => _size;
        set { if (Math.Abs(value - _size) < 0.5) return; _size = Math.Max(60, value); Relayout(); }
    }

    // 3D scene. Units: one unit = one DIP, camera far enough back for the Mac's perspective(0.55).
    private readonly Viewport3D _viewport = new() { IsHitTestVisible = false, ClipToBounds = false };
    private readonly PerspectiveCamera _camera = new() { LookDirection = new Vector3D(0, 0, -1), UpDirection = new Vector3D(0, 1, 0), FieldOfView = 30 };
    private readonly Model3DGroup _scene = new();
    private readonly AxisAngleRotation3D _tiltRotX = new(new Vector3D(1, 0, 0), 0), _tiltRotY = new(new Vector3D(0, 1, 0), 0);
    private readonly RotateTransform3D _tiltX, _tiltY;
    private readonly TranslateTransform3D _stackShift = new();

    // Vinyl: shadow (fixed), disc (spins), highlight (fixed, like a lamp).
    private readonly GeometryModel3D _vinylShadow = new(), _vinylDisc = new(), _vinylShine = new();
    private readonly TranslateTransform3D _vinylMove = new();
    private readonly AxisAngleRotation3D _vinylSpin = new(new Vector3D(0, 0, 1), 0);
    private readonly ImageBrush _discBrush = new() { Stretch = Stretch.Fill }, _shineBrush = new() { Stretch = Stretch.Fill }, _vShadowBrush = new() { Stretch = Stretch.Fill };

    // Sleeve: two art cards (incoming / outgoing for the dissolve) and a fixed sheen + border on top.
    // Each card is the cover with a pre-blurred copy over it; fading that copy reads as a blur changing strength.
    private sealed class Card
    {
        public readonly GeometryModel3D Model = new();
        public readonly ImageBrush Art = new() { Stretch = Stretch.UniformToFill }, Soft = new() { Stretch = Stretch.UniformToFill };
        public readonly DiffuseMaterial ArtMaterial, SoftMaterial;
        public readonly ScaleTransform Zoom = new(1, 1, 0.5, 0.5);
        public readonly TranslateTransform Drift = new();
        public Card()
        {
            Art.RelativeTransform = Soft.RelativeTransform = new TransformGroup { Children = { Zoom, Drift } };
            Model.Material = new MaterialGroup { Children = { (ArtMaterial = new DiffuseMaterial(Art)), (SoftMaterial = new DiffuseMaterial(Soft)) } };
        }
        /// <summary>Overall opacity, how blurred (0…1), and brightness (1 = as is).</summary>
        public void Set(double opacity, double blur, double light)
        {
            // Two layers that together cover exactly `opacity`, `blur` of it from the soft copy.
            double soft = opacity * blur;
            Soft.Opacity = soft;
            Art.Opacity = soft >= 1 ? 0 : (opacity - soft) / (1 - soft);
            byte l = (byte)Math.Clamp(light * 255, 0, 255);
            ArtMaterial.Color = SoftMaterial.Color = Color.FromRgb(l, l, l);
        }
    }
    private Card _front = new(), _back = new();
    private readonly GeometryModel3D _sheen = new(), _border = new();
    private readonly RadialGradientBrush _sheenRadial = new() { MappingMode = BrushMappingMode.RelativeToBoundingBox, RadiusX = 0.75, RadiusY = 0.75 };
    private readonly LinearGradientBrush _sheenStreak = new();

    // 2D layers: the three shadows behind the sleeve, and the reflection under it.
    // Shadow and glows are blurred once into bitmaps (per size and palette) and only scaled and faded per frame:
    // animating a BlurEffect radius re-blurs a large surface every frame and was the art's main render cost.
    private readonly Image _shadowBlack = new() { IsHitTestVisible = false, Stretch = Stretch.Fill };
    private readonly Image _glowPrimary = new() { IsHitTestVisible = false, Stretch = Stretch.Fill };
    private readonly Image _glowSecondary = new() { IsHitTestVisible = false, Stretch = Stretch.Fill };
    private readonly ScaleTransform _glowPrimaryScale = new();
    private const double BlurBlack = 48, BlurPrimary = 72, BlurSecondary = 160;
    private double _padBlack, _padPrimary, _padSecondary;
    private (double size, Color p, Color s) _bakedFor;
    private readonly Canvas _reflection = new() { ClipToBounds = true, IsHitTestVisible = false };
    private readonly Rectangle _reflectionArt = new() { RadiusX = Radius, RadiusY = Radius }, _reflectionOld = new() { RadiusX = Radius, RadiusY = Radius };
    private readonly ImageBrush _reflectionBrush = new() { Stretch = Stretch.UniformToFill }, _reflectionOldBrush = new() { Stretch = Stretch.UniformToFill };
    private readonly LinearGradientBrush _reflectionMask = new() { MappingMode = BrushMappingMode.Absolute, GradientStops = { new GradientStop(Color.FromArgb(66, 0, 0, 0), 0), new GradientStop(Color.FromArgb(0, 0, 0, 0), 1) } };
    private readonly ScaleTransform _reflZoom = new(1, 1, 0.5, 0.5);
    private readonly TranslateTransform _reflDrift = new();
    private readonly TranslateTransform _reflShift = new();

    private readonly ScaleTransform _bump = new(1, 1);
    private readonly TranslateTransform _bob = new();

    // Motion state (StageMotion).
    private Spring _tx = new(0, 55, 12), _ty = new(0, 55, 12), _vinylOut = new(0, 26, 9.5);
    private double _vinylAngle, _vinylSpeed, _playScale = 0.965;
    private double _last;
    private Point? _hover;
    private double _seenCoverChange = double.NaN;
    private bool _settled;
    private Palette _palette;
    private ImageSource? _artImage;
    private double _discFor = -1;
    private BitmapSource? _discArtFor;

    public ArtworkStage()
    {
        ClipToBounds = false;
        Background = Brushes.Transparent;
        _tiltX = new RotateTransform3D(_tiltRotX);
        _tiltY = new RotateTransform3D(_tiltRotY);

        _shadowBlack.Opacity = 0.45;
        _glowPrimary.RenderTransform = _glowPrimaryScale;
        _glowPrimary.RenderTransformOrigin = new Point(0.5, 0.5);
        foreach (var img in new[] { _shadowBlack, _glowPrimary, _glowSecondary }) RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.Linear);

        _reflectionArt.Fill = _reflectionBrush;
        _reflectionOld.Fill = _reflectionOldBrush;
        _reflectionOldBrush.RelativeTransform = _reflectionBrush.RelativeTransform = new TransformGroup { Children = { _reflZoom, _reflDrift, new ScaleTransform(1, -1, 0.5, 0.5) } };
        _reflection.Children.Add(_reflectionOld);
        _reflection.Children.Add(_reflectionArt);
        _reflection.OpacityMask = _reflectionMask;
        _reflection.Effect = new BlurEffect { Radius = 6, RenderingBias = RenderingBias.Performance };
        _reflection.RenderTransform = _reflShift;

        // Vinyl (drawn first, behind the sleeve).
        _vinylShadow.Material = new DiffuseMaterial(_vShadowBrush);
        _vinylDisc.Material = new DiffuseMaterial(_discBrush);
        _vinylShine.Material = new EmissiveMaterial(_shineBrush);
        _vinylDisc.Transform = new Transform3DGroup { Children = { new RotateTransform3D(_vinylSpin), _vinylMove } };
        _vinylShine.Transform = _vinylMove;
        _vinylShadow.Transform = _vinylMove;

        // Sheen: radial glint plus a soft diagonal streak, added like light (screen blend on the Mac).
        _sheenRadial.GradientStops.Add(new GradientStop(Color.FromArgb(26, 255, 255, 255), 0));
        _sheenRadial.GradientStops.Add(new GradientStop(Color.FromArgb(0, 255, 255, 255), 1));
        _sheenStreak.GradientStops.Add(new GradientStop(Color.FromArgb(0, 255, 255, 255), 0));
        _sheenStreak.GradientStops.Add(new GradientStop(Color.FromArgb(18, 255, 255, 255), 0.5));
        _sheenStreak.GradientStops.Add(new GradientStop(Color.FromArgb(0, 255, 255, 255), 1));
        _sheen.Material = new MaterialGroup { Children = { new EmissiveMaterial(_sheenRadial), new EmissiveMaterial(_sheenStreak) } };
        var borderBrush = new LinearGradientBrush(Color.FromArgb(89, 255, 255, 255), Color.FromArgb(13, 255, 255, 255), new Point(0, 0), new Point(1, 1));
        borderBrush.Freeze();
        _border.Material = new EmissiveMaterial(borderBrush);
        _border.BackMaterial = _border.Material;

        var stack = new Transform3DGroup { Children = { _stackShift, _tiltX, _tiltY } };
        foreach (var m in new Model3D[] { _vinylShadow, _vinylDisc, _vinylShine })
            _scene.Children.Add(m);
        var sleeve = new Model3DGroup { Children = { _back.Model, _front.Model, _sheen, _border } };
        _scene.Children.Add(sleeve);
        _scene.Transform = stack;
        _viewport.Camera = _camera;
        _viewport.Children.Add(new ModelVisual3D { Content = new Model3DGroup { Children = { new AmbientLight(Colors.White), _scene } } });

        Children.Add(_glowSecondary);
        Children.Add(_glowPrimary);
        Children.Add(_shadowBlack);
        Children.Add(_reflection);
        Children.Add(_viewport);

        RenderTransform = new TransformGroup { Children = { _bump, _bob } };

        MouseMove += (_, e) =>
        {
            var p = e.GetPosition(this);
            _hover = new Point(Math.Clamp(p.X / _size * 2 - 1, -1, 1), Math.Clamp(p.Y / _size * 2 - 1, -1, 1));
        };
        MouseLeave += (_, _) => _hover = null;
        IsVisibleChanged += (_, _) => Hook();
        Loaded += (_, _) => { Relayout(); Hook(); };
        Unloaded += (_, _) => Unhook();
        AppSettings.Shared.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(AppSettings.ArtReflection)) Relayout(); };
        Relayout();
    }

    private bool _hooked;
    private void Hook()
    {
        if (IsVisible && !_hooked) { CompositionTarget.Rendering += Tick; _hooked = true; _last = 0; }
        else if (!IsVisible) Unhook();
    }
    private void Unhook() { if (_hooked) { CompositionTarget.Rendering -= Tick; _hooked = false; } }

    private double ReflectionHeight => AppSettings.Shared.ArtReflection ? _size * 0.3 + 10 : 0;

    private void Relayout()
    {
        double s = _size;
        Width = s;
        Height = s + ReflectionHeight;
        RenderTransformOrigin = new Point(0.5, 0.5);

        BakeGlows(force: true);

        _reflection.Width = s; _reflection.Height = s * 0.3;
        SetLeft(_reflection, 0); SetTop(_reflection, s + 10);
        _reflectionArt.Width = _reflectionOld.Width = s; _reflectionArt.Height = _reflectionOld.Height = s;
        _reflectionMask.StartPoint = new Point(0, 0);
        _reflectionMask.EndPoint = new Point(0, s * 0.3);
        _reflection.Visibility = AppSettings.Shared.ArtReflection ? Visibility.Visible : Visibility.Collapsed;

        // The viewport covers the sleeve plus room for the vinyl sliding out and the tilt.
        double vw = s * 2.4, vh = s * 1.6;
        _viewport.Width = vw; _viewport.Height = vh;
        SetLeft(_viewport, s / 2 - vw / 2);
        SetTop(_viewport, s / 2 - vh / 2);
        // One unit = one DIP on the z=0 plane; the eye sits ~2.6 sizes back, close to SwiftUI's perspective(0.55).
        double eye = s * 2.6;
        _camera.Position = new Point3D(0, 0, eye);
        _camera.FieldOfView = 2 * Math.Atan(vw / 2 / eye) * 180 / Math.PI;

        var rounded = RoundedRect(s, s, Radius);
        _front.Model.Geometry = rounded;
        _back.Model.Geometry = rounded;
        _sheen.Geometry = rounded;
        _border.Geometry = RoundedFrame(s, s, Radius, 1);
        _sheen.Transform = new TranslateTransform3D(0, 0, 0.6);
        _border.Transform = new TranslateTransform3D(0, 0, 0.8);

        double vs = s * 0.96;
        _vinylDisc.Geometry = Quad(vs, vs, -1.2);
        _vinylShine.Geometry = Quad(vs, vs, -1.1);
        _vinylShadow.Geometry = Quad(vs + 72, vs + 72, -1.3, 6, -10);
        // Rotate around the stack's centre (sleeve + reflection), like rotation3DEffect on the VStack.
        _tiltRotX.Angle = _tiltRotY.Angle = 0;
        _tiltX.CenterY = _tiltY.CenterY = -ReflectionHeight / 2;
        _discFor = -1;
        RebuildDisc();
    }

    private void Tick(object? sender, EventArgs e)
    {
        double now = Clock.Now;
        double dt = _last == 0 ? 1.0 / 120 : Math.Min(1.0 / 20, now - _last);
        _last = now;
        if (dt <= 0) return;
        var c = NowPlayingCenter.Shared;
        var st = AppSettings.Shared;
        var m = Motion.Shared.Sample();
        bool playing = c.IsPlaying;

        var fade = ArtFade.Shared;
        fade.Update(c.Artwork, now);
        if (fade.ChangedAt != _seenCoverChange || (c.Artwork == null && c.Palette != _palette)) ArtChanged(c, now);

        // StageMotion.step
        double idleX = Math.Sin(now * 0.41) * 0.12 + Math.Sin(now * 0.17) * 0.05;
        double idleY = Math.Cos(now * 0.33) * 0.14;
        double tx = st.ArtTilt ? (_hover?.Y ?? idleX) : 0;
        double ty = st.ArtTilt ? (_hover?.X ?? idleY) : 0;
        _tx.Step(-tx * 11, dt);
        _ty.Step(ty * 11, dt);
        _vinylOut.Step(playing && st.ArtVinyl ? 1 : 0, dt);
        double target = playing ? 200.0 : 0;
        _vinylSpeed += (target - _vinylSpeed) * (1 - Math.Exp(-dt / (playing ? 0.45 : 0.8)));
        _vinylAngle = (_vinylAngle + _vinylSpeed * dt) % 360;

        double s = _size;
        double outV = _vinylOut.Value;
        // A pointer at the bottom pushes the bottom edge away (SwiftUI x-rotation is the mirror of WPF's).
        _tiltRotX.Angle = -_tx.Value;
        _tiltRotY.Angle = _ty.Value;
        _stackShift.OffsetX = -outV * s * 0.15;

        // Vinyl.
        bool vinyl = st.ArtVinyl;
        double vOpacity = vinyl ? Math.Min(1, outV * 4) : 0;
        _discBrush.Opacity = _shineBrush.Opacity = _vShadowBrush.Opacity = Math.Max(0, vOpacity);
        _vinylMove.OffsetX = outV * s * 0.34;
        _vinylSpin.Angle = -_vinylAngle;   // clockwise on screen

        // Sheen slides opposite to the tilt.
        double x = 0.5 - _ty.Value / 30, y = 0.5 + _tx.Value / 30;
        _sheenRadial.Center = _sheenRadial.GradientOrigin = new Point(x - 0.25, y - 0.3);
        _sheenRadial.GradientStops[0].Color = Color.FromArgb((byte)(_hover == null ? 26 : 61), 255, 255, 255);
        _sheenStreak.StartPoint = new Point(x - 0.6, 0);
        _sheenStreak.EndPoint = new Point(x + 0.2, 1);

        // Ken Burns.
        double zoom = st.ArtKenBurns ? 1.09 + 0.06 * Math.Sin(now * 0.085) : 1;
        double dx = st.ArtKenBurns ? Math.Sin(now * 0.061) * 0.028 : 0;
        double dy = st.ArtKenBurns ? Math.Cos(now * 0.073) * 0.028 : 0;
        // Cover change (1.1 s): the outgoing cover drifts back, softens and dims as the new one comes into focus.
        double p = fade.Progress(now, 1.1);
        _front.Zoom.ScaleX = _front.Zoom.ScaleY = zoom * (1.12 - 0.12 * p);
        _back.Zoom.ScaleX = _back.Zoom.ScaleY = zoom * (1 + 0.06 * p);
        _front.Drift.X = _back.Drift.X = dx; _front.Drift.Y = _back.Drift.Y = dy;
        if (p < 1 || !_settled)
        {
            _settled = p >= 1;
            _front.Set(p, 1 - p, 1);
            _back.Set(p < 1 && _back.Art.ImageSource != null ? 1 : 0, p, 1 - 0.25 * p);
            _reflectionBrush.Opacity = p;
            _reflectionOld.Visibility = p < 1 ? Visibility.Visible : Visibility.Collapsed;
            if (_settled) { _back.Art.ImageSource = _back.Soft.ImageSource = _reflectionOldBrush.ImageSource = null; _front.Soft.ImageSource = null; }
        }
        _reflZoom.ScaleX = _reflZoom.ScaleY = zoom;
        _reflDrift.X = dx; _reflDrift.Y = dy;
        _reflShift.X = -outV * s * 0.15;

        // Shadows.
        double bass = m.Bass, pulse = m.Pulse;
        BakeGlows(force: false);
        _glowPrimary.Opacity = Math.Clamp(0.28 + bass * 0.45, 0, 1);
        // The blur radius grows (36 + bass·50)·2 with the bass: grow the baked glow by the same amount instead.
        double grow = (bass * 50 * 2) * 2;
        _glowPrimaryScale.ScaleX = _glowPrimaryScale.ScaleY = (s + 2 * _padPrimary + grow) / (s + 2 * _padPrimary);
        _glowSecondary.Opacity = Math.Clamp(pulse * 0.45, 0, 1);
        double shift = -outV * s * 0.15;
        SetLeft(_shadowBlack, shift - _padBlack); SetLeft(_glowPrimary, shift - _padPrimary); SetLeft(_glowSecondary, shift - _padSecondary);

        // Bump, pause shrink, bob.
        _playScale += ((playing ? 1 : 0.965) - _playScale) * (1 - Math.Exp(-dt / 0.3));
        double bump = (1 + m.Kick * 0.05) * _playScale;
        _bump.ScaleX = _bump.ScaleY = bump;
        _bump.CenterX = s / 2; _bump.CenterY = (s + ReflectionHeight) / 2;
        _bob.Y = Math.Sin(now * 0.7) * 3.0;
    }

    private void BakeGlows(bool force)
    {
        var pal = NowPlayingCenter.Shared.Palette;
        var key = (_size, pal.PrimaryColor, pal.SecondaryColor);
        if (!force && key == _bakedFor) return;
        _bakedFor = key;
        double s = _size;
        _shadowBlack.Source = Bake(s, BlurBlack, Colors.Black, out _padBlack);
        _glowPrimary.Source = Bake(s, BlurPrimary, pal.PrimaryColor, out _padPrimary);
        _glowSecondary.Source = Bake(s, BlurSecondary, pal.SecondaryColor, out _padSecondary);
        foreach (var (img, pad) in new[] { (_shadowBlack, _padBlack), (_glowPrimary, _padPrimary), (_glowSecondary, _padSecondary) })
        {
            img.Width = img.Height = s + 2 * pad;
            SetLeft(img, -pad);
            SetTop(img, -pad);
        }
        SetTop(_shadowBlack, 18 - _padBlack);
    }

    /// <summary>A rounded square of side s blurred by radius blur, rendered at half resolution with room for the spread.</summary>
    private static BitmapSource Bake(double s, double blur, Color color, out double pad)
    {
        pad = blur;
        const double k = 0.5;
        double total = s + 2 * pad;
        int px = Math.Max(1, (int)Math.Ceiling(total * k));
        var b = new Border
        {
            Width = s * k, Height = s * k, CornerRadius = new CornerRadius(Radius * k), Background = new SolidColorBrush(color),
            Effect = new BlurEffect { Radius = blur * k, KernelType = KernelType.Gaussian },
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
        };
        var host = new Grid { Width = px, Height = px };
        host.Children.Add(b);
        host.Measure(new Size(px, px));
        host.Arrange(new Rect(0, 0, px, px));
        var rtb = new RenderTargetBitmap(px, px, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(host);
        rtb.Freeze();
        return rtb;
    }

    private void ArtChanged(NowPlayingCenter c, double now)
    {
        var fade = ArtFade.Shared;
        bool swap = fade.ChangedAt != _seenCoverChange;
        _seenCoverChange = fade.ChangedAt;
        _palette = c.Palette;
        ImageSource img = c.Artwork ?? Placeholder(c.Palette);
        bool fresh = swap && now - fade.ChangedAt < 1.1;
        if (fresh)
        {
            // What was on this card, or (page opened mid-change) the cover that was showing elsewhere.
            var old = _artImage ?? fade.Previous ?? Placeholder(c.Palette);
            _back.Art.ImageSource = _reflectionOldBrush.ImageSource = old;
            // The Mac blurs by 14–18 pt on a ~380 pt cover; the same share of a 192 px copy.
            _back.Soft.ImageSource = ArtFade.Blurred(old, 192, 15);
            _front.Soft.ImageSource = ArtFade.Blurred(img, 192, 18);
            // A little swing as the new art dissolves in; a page opened later doesn't swing.
            if (now - fade.ChangedAt < 0.5) { _ty.Kick(-70); _tx.Kick(18); }
        }
        _settled = false;
        _artImage = img;
        _front.Art.ImageSource = img;
        _reflectionBrush.ImageSource = img;
        RebuildDisc();
    }

    /// <summary>No artwork: the palette gradient with a music note (ArtCard's placeholder).</summary>
    private static ImageSource Placeholder(Palette p)
    {
        const int n = 512;
        var dv = new DrawingVisual();
        using (var g = dv.RenderOpen())
        {
            var lg = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(1, 1) };
            lg.GradientStops.Add(new GradientStop(p.PrimaryColor, 0));
            lg.GradientStops.Add(new GradientStop(p.SecondaryColor, 0.5));
            lg.GradientStops.Add(new GradientStop(p.AccentColor, 1));
            g.DrawRectangle(lg, null, new Rect(0, 0, n, n));
            var ft = new FormattedText("\uEC4F", System.Globalization.CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                new Typeface(Ui.IconFont, FontStyles.Normal, FontWeights.Light, FontStretches.Normal), n * 0.3,
                new SolidColorBrush(Color.FromArgb(217, 255, 255, 255)), 1);
            g.DrawText(ft, new Point((n - ft.Width) / 2, (n - ft.Height) / 2));
        }
        var bmp = new RenderTargetBitmap(n, n, 96, 96, PixelFormats.Pbgra32);
        bmp.Render(dv);
        bmp.Freeze();
        return bmp;
    }

    /// <summary>Renders the record (grooves + art label), its fixed highlight and its soft shadow as textures.</summary>
    private void RebuildDisc()
    {
        double vs = _size * 0.96;
        var art = NowPlayingCenter.Shared.Artwork;
        int px = (int)Math.Clamp(Math.Ceiling(vs * DpiScale() / 64) * 64, 128, 1536);
        if (Math.Abs(px - _discFor) < 1 && ReferenceEquals(art, _discArtFor) && _discBrush.ImageSource != null) return;
        _discFor = px;
        _discArtFor = art;
        double R = px / 2.0;
        var c = new Point(R, R);

        var dv = new DrawingVisual();
        using (var g = dv.RenderOpen())
        {
            var disc = new RadialGradientBrush { MappingMode = BrushMappingMode.Absolute, Center = c, GradientOrigin = c, RadiusX = R, RadiusY = R };
            disc.GradientStops.Add(new GradientStop(Color.FromRgb(23, 23, 23), 0.36));
            disc.GradientStops.Add(new GradientStop(Color.FromRgb(8, 8, 8), 1));
            g.DrawEllipse(disc, null, c, R, R);
            double r = R * 0.38; int i = 0;
            double line = Math.Max(0.6, 0.6 * px / Math.Max(1, vs));
            while (r < R * 0.985)
            {
                double o = 0.025 + 0.03 * (0.5 + 0.5 * Math.Sin(i * 1.7));
                g.DrawEllipse(null, new Pen(new SolidColorBrush(Color.FromArgb((byte)(o * 255), 255, 255, 255)), line), c, r, r);
                r += R * (i % 9 == 8 ? 0.02 : 0.0085);
                i++;
            }
            double lr = R * 0.34;
            Brush label;
            if (art != null) label = new ImageBrush(art) { Stretch = Stretch.UniformToFill };
            else
            {
                var p = NowPlayingCenter.Shared.Palette;
                var lg = new LinearGradientBrush { StartPoint = new Point(0.5, 0), EndPoint = new Point(0.5, 1) };
                lg.GradientStops.Add(new GradientStop(p.PrimaryColor, 0));
                lg.GradientStops.Add(new GradientStop(p.SecondaryColor, 0.5));
                lg.GradientStops.Add(new GradientStop(p.AccentColor, 1));
                label = lg;
            }
            g.DrawEllipse(label, new Pen(new SolidColorBrush(Color.FromArgb(89, 0, 0, 0)), 1), c, lr, lr);
            g.DrawEllipse(new SolidColorBrush(Color.FromRgb(5, 5, 5)), null, c, R * 0.025, R * 0.025);
        }
        var bmp = new RenderTargetBitmap(px, px, 96, 96, PixelFormats.Pbgra32);
        bmp.Render(dv);
        bmp.Freeze();
        _discBrush.ImageSource = bmp;

        // Fixed anisotropic highlight: an angular gradient on the outer ring (strokeBorder width size*0.31).
        int hp = Math.Min(px, 512);
        var shine = new WriteableBitmap(hp, hp, 96, 96, PixelFormats.Pbgra32, null);
        var pix = new int[hp * hp];
        double hr = hp / 2.0;
        for (int yy = 0; yy < hp; yy++)
            for (int xx = 0; xx < hp; xx++)
            {
                double ddx = xx + 0.5 - hr, ddy = yy + 0.5 - hr;
                double dist = Math.Sqrt(ddx * ddx + ddy * ddy) / hr;
                if (dist > 1 || dist < 1 - 0.62) continue;
                double loc = Math.Atan2(ddy, ddx) / (2 * Math.PI);
                if (loc < 0) loc += 1;
                double a = Tri(loc, 0.1, 0.16) + Tri(loc, 0.6, 0.1);
                double edge = Math.Clamp((1 - dist) * hr, 0, 1) * Math.Clamp((dist - 0.38) * hr, 0, 1);
                byte v = (byte)Math.Clamp(a * edge * 255, 0, 255);
                pix[yy * hp + xx] = (v << 24) | (v << 16) | (v << 8) | v;
            }
        shine.WritePixels(new Int32Rect(0, 0, hp, hp), pix, hp * 4, 0);
        shine.Freeze();
        _shineBrush.ImageSource = shine;

        // Shadow: black 0.6, radius 18 (the quad is 72 DIPs larger than the disc).
        if (_vShadowBrush.ImageSource == null)
        {
            const int sp = 256;
            var sh = new WriteableBitmap(sp, sp, 96, 96, PixelFormats.Pbgra32, null);
            var spx = new int[sp * sp];
            double sr = sp / 2.0, inner = sr * (1 - 72.0 / (_size * 0.96 + 72));
            for (int yy = 0; yy < sp; yy++)
                for (int xx = 0; xx < sp; xx++)
                {
                    double dist = Math.Sqrt(Math.Pow(xx + 0.5 - sr, 2) + Math.Pow(yy + 0.5 - sr, 2));
                    double t = Math.Clamp((sr - dist) / Math.Max(1, sr - inner), 0, 1);
                    t = t * t * (3 - 2 * t);
                    byte a = (byte)(0.6 * t * 255);
                    spx[yy * sp + xx] = a << 24;
                }
            sh.WritePixels(new Int32Rect(0, 0, sp, sp), spx, sp * 4, 0);
            sh.Freeze();
            _vShadowBrush.ImageSource = sh;
        }
    }

    private static double Tri(double x, double center, double peak) => Math.Max(0, 1 - Math.Abs(x - center) / 0.1) * peak;

    private double DpiScale()
    {
        var src = PresentationSource.FromVisual(this);
        return src?.CompositionTarget?.TransformToDevice.M11 ?? 1.0;
    }

    // ---- meshes (2D y-down layout → 3D y-up, centred on the sleeve) ----

    private static MeshGeometry3D Quad(double w, double h, double z, double ox = 0, double oy = 0)
    {
        double x0 = -w / 2 + ox, x1 = w / 2 + ox, y0 = -h / 2 + oy, y1 = h / 2 + oy;
        var m = new MeshGeometry3D
        {
            Positions = new Point3DCollection { new(x0, y1, z), new(x0, y0, z), new(x1, y0, z), new(x1, y1, z) },
            TextureCoordinates = new PointCollection { new(0, 0), new(0, 1), new(1, 1), new(1, 0) },
            TriangleIndices = new Int32Collection { 0, 1, 2, 0, 2, 3 },
        };
        m.Freeze();
        return m;
    }

    private static List<Point> Outline(double w, double h, double r, int seg = 10)
    {
        var pts = new List<Point>();
        var corners = new[] { (w / 2 - r, h / 2 - r, 0.0), (-w / 2 + r, h / 2 - r, 90.0), (-w / 2 + r, -h / 2 + r, 180.0), (w / 2 - r, -h / 2 + r, 270.0) };
        foreach (var (cx, cy, a0) in corners)
            for (int i = 0; i <= seg; i++)
            {
                double a = (a0 + 90.0 * i / seg) * Math.PI / 180;
                pts.Add(new Point(cx + Math.Cos(a) * r, cy + Math.Sin(a) * r));
            }
        return pts;
    }

    private static MeshGeometry3D RoundedRect(double w, double h, double r)
    {
        var pts = Outline(w, h, r);
        var m = new MeshGeometry3D();
        m.Positions.Add(new Point3D(0, 0, 0));
        m.TextureCoordinates.Add(new Point(0.5, 0.5));
        foreach (var p in pts)
        {
            m.Positions.Add(new Point3D(p.X, p.Y, 0));
            m.TextureCoordinates.Add(new Point(p.X / w + 0.5, 0.5 - p.Y / h));
        }
        for (int i = 1; i <= pts.Count; i++)
        {
            int j = i == pts.Count ? 1 : i + 1;
            m.TriangleIndices.Add(0); m.TriangleIndices.Add(i); m.TriangleIndices.Add(j);
        }
        m.Freeze();
        return m;
    }

    private static MeshGeometry3D RoundedFrame(double w, double h, double r, double t)
    {
        var o = Outline(w, h, r);
        var i = Outline(w - 2 * t, h - 2 * t, r - t);
        var m = new MeshGeometry3D();
        for (int k = 0; k < o.Count; k++)
        {
            m.Positions.Add(new Point3D(o[k].X, o[k].Y, 0));
            m.TextureCoordinates.Add(new Point(o[k].X / w + 0.5, 0.5 - o[k].Y / h));
            m.Positions.Add(new Point3D(i[k].X, i[k].Y, 0));
            m.TextureCoordinates.Add(new Point(i[k].X / w + 0.5, 0.5 - i[k].Y / h));
        }
        int n = o.Count;
        for (int k = 0; k < n; k++)
        {
            int a = 2 * k, b = 2 * k + 1, c = 2 * ((k + 1) % n), d = 2 * ((k + 1) % n) + 1;
            m.TriangleIndices.Add(a); m.TriangleIndices.Add(b); m.TriangleIndices.Add(c);
            m.TriangleIndices.Add(b); m.TriangleIndices.Add(d); m.TriangleIndices.Add(c);
        }
        m.Freeze();
        return m;
    }
}
