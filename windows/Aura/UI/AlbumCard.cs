using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;
using System.Windows.Shapes;
using Aura.Audio;
using Aura.Core;

namespace Aura.UI;

/// <summary>
/// The album cover on a 3D card that tilts toward the mouse with a moving sheen, slowly zooms (Ken Burns), bumps on
/// the beat, flips on track changes, with a vinyl record sliding out and spinning behind it and a reflection below.
/// </summary>
public sealed class AlbumCard : Grid
{
    private readonly Viewport3D _viewport = new() { ClipToBounds = false, IsHitTestVisible = false };
    private readonly Viewport2DVisual3D _cardVisual = new();
    private readonly AxisAngleRotation3D _rotX = new(new Vector3D(1, 0, 0), 0);
    private readonly AxisAngleRotation3D _rotY = new(new Vector3D(0, 1, 0), 0);
    private readonly ScaleTransform3D _scale3D = new(1, 1, 1);
    private readonly Border _cover = new() { CornerRadius = new CornerRadius(22), ClipToBounds = true };
    private readonly Border _sheen = new() { CornerRadius = new CornerRadius(22), IsHitTestVisible = false };
    private readonly ImageBrush _art = new() { Stretch = Stretch.UniformToFill };
    private readonly ScaleTransform _kbScale = new(1, 1, 0.5, 0.5);
    private readonly TranslateTransform _kbMove = new();
    private readonly Grid _vinyl = new() { IsHitTestVisible = false };
    private readonly RotateTransform _vinylSpin = new();
    private readonly TranslateTransform _vinylSlide = new();
    private readonly Ellipse _vinylLabel = new();
    private readonly Rectangle _reflection = new() { IsHitTestVisible = false };
    private readonly Ellipse _ring = new() { IsHitTestVisible = false, StrokeThickness = 1.5 };
    private readonly Border _placeholder = new() { CornerRadius = new CornerRadius(22) };

    private Spring _tiltX = new(0, 120, 16), _tiltY = new(0, 120, 16), _slide = new(0, 60, 14), _flip = new(0, 90, 13);
    private double _spinSpeed, _spinAngle, _kbTime;
    private double _last = Clock.Now;
    private int _artVersion = -1;
    private Point _mouse = new(0.5, 0.5);
    private bool _hover;
    private double _side = 300;

    public AlbumCard()
    {
        ClipToBounds = false;
        // Vinyl record behind the sleeve.
        _vinyl.Children.Add(new Ellipse
        {
            Fill = new RadialGradientBrush(new GradientStopCollection
            {
                new(Color.FromRgb(0x26, 0x24, 0x28), 0), new(Color.FromRgb(0x0C, 0x0B, 0x0E), 0.36),
                new(Color.FromRgb(0x18, 0x17, 0x1B), 0.7), new(Color.FromRgb(0x08, 0x08, 0x0A), 1),
            }),
        });
        var grooves = new Grid();
        for (int i = 0; i < 14; i++)
        {
            double r = 0.40 + i * 0.042;
            grooves.Children.Add(new Ellipse
            {
                Stroke = new SolidColorBrush(Color.FromArgb((byte)(10 + i % 3 * 6), 255, 255, 255)),
                StrokeThickness = 0.8,
                Width = double.NaN, Height = double.NaN,
                RenderTransformOrigin = new Point(0.5, 0.5),
                RenderTransform = new ScaleTransform(r, r),
            });
        }
        _vinyl.Children.Add(grooves);
        // A light streak so the spin is visible.
        _vinyl.Children.Add(new Ellipse
        {
            Fill = new LinearGradientBrush(new GradientStopCollection
            {
                new(Color.FromArgb(0, 255, 255, 255), 0.3), new(Color.FromArgb(26, 255, 255, 255), 0.5), new(Color.FromArgb(0, 255, 255, 255), 0.7),
            }, 30),
        });
        _vinylLabel.RenderTransformOrigin = new Point(0.5, 0.5);
        _vinylLabel.RenderTransform = new ScaleTransform(0.36, 0.36);
        _vinylLabel.Fill = _art;
        _vinyl.Children.Add(_vinylLabel);
        _vinyl.Children.Add(new Ellipse { Fill = Brushes.Black, RenderTransformOrigin = new Point(0.5, 0.5), RenderTransform = new ScaleTransform(0.025, 0.025) });
        _vinyl.RenderTransformOrigin = new Point(0.5, 0.5);
        _vinyl.RenderTransform = new TransformGroup { Children = { _vinylSpin, _vinylSlide } };
        _vinyl.Effect = new DropShadowEffect { BlurRadius = 30, ShadowDepth = 6, Opacity = 0.5 };

        // Cover with Ken Burns motion and a sheen that follows the mouse.
        _art.RelativeTransform = new TransformGroup { Children = { _kbScale, _kbMove } };
        _cover.Background = _art;
        var coverGrid = new Grid();
        _placeholder.Background = new LinearGradientBrush(Color.FromRgb(0x3A, 0x2A, 0x6A), Color.FromRgb(0x14, 0x30, 0x4A), 45);
        var note = Ui.Icon("\uEC4F", 90, "TextFaintBrush");
        note.HorizontalAlignment = HorizontalAlignment.Center;
        _placeholder.Child = note;
        coverGrid.Children.Add(_placeholder);
        coverGrid.Children.Add(_cover);
        coverGrid.Children.Add(_sheen);
        coverGrid.Children.Add(new Border { CornerRadius = new CornerRadius(22), BorderThickness = new Thickness(1), BorderBrush = new SolidColorBrush(Color.FromArgb(40, 255, 255, 255)) });

        _cardVisual.Visual = coverGrid;
        _cardVisual.Material = new DiffuseMaterial(Brushes.White);
        Viewport2DVisual3D.SetIsVisualHostMaterial(_cardVisual.Material, true);
        _cardVisual.Geometry = new MeshGeometry3D
        {
            Positions = new Point3DCollection { new(-1, 1, 0), new(-1, -1, 0), new(1, -1, 0), new(1, 1, 0) },
            TextureCoordinates = new PointCollection { new(0, 0), new(0, 1), new(1, 1), new(1, 0) },
            TriangleIndices = new Int32Collection { 0, 1, 2, 0, 2, 3 },
        };
        _cardVisual.Transform = new Transform3DGroup
        {
            Children = { _scale3D, new RotateTransform3D(_rotX), new RotateTransform3D(_rotY) },
        };
        _viewport.Camera = new PerspectiveCamera(new Point3D(0, 0, 4.2), new Vector3D(0, 0, -1), new Vector3D(0, 1, 0), 30);
        _viewport.Children.Add(new ModelVisual3D { Content = new AmbientLight(Colors.White) });
        _viewport.Children.Add(_cardVisual);
        _viewport.Effect = new DropShadowEffect { BlurRadius = 40, ShadowDepth = 14, Opacity = 0.55, Direction = 270 };

        // Reflection: the flat cover mirrored, fading out.
        _reflection.Fill = new VisualBrush(coverGrid) { Stretch = Stretch.Fill, Transform = new ScaleTransform(1, -1, 0.5, 0.5) };
        _reflection.OpacityMask = new LinearGradientBrush(Color.FromArgb(90, 0, 0, 0), Color.FromArgb(0, 0, 0, 0), 90);
        _reflection.Effect = new BlurEffect { Radius = 6 };

        Children.Add(_ring);
        Children.Add(_vinyl);
        Children.Add(_reflection);
        Children.Add(_viewport);

        Background = Brushes.Transparent;
        MouseMove += (_, e) => { var p = e.GetPosition(this); _mouse = new Point(p.X / Math.Max(1, ActualWidth), p.Y / Math.Max(1, ActualHeight)); _hover = true; };
        MouseLeave += (_, _) => { _hover = false; };
        IsVisibleChanged += (_, _) => Hook();
        Loaded += (_, _) => Hook();
        Unloaded += (_, _) => Unhook();
        SizeChanged += (_, _) => Layout();
    }

    private bool _hooked;
    private void Hook()
    {
        if (IsVisible && !_hooked) { CompositionTarget.Rendering += Tick; _hooked = true; _last = Clock.Now; }
        else if (!IsVisible) Unhook();
    }
    private void Unhook() { if (_hooked) { CompositionTarget.Rendering -= Tick; _hooked = false; } }

    private void Layout()
    {
        // The card is square; the vinyl peeks out to the right.
        _side = Math.Max(80, Math.Min(ActualWidth / 1.45, ActualHeight * 0.8));
        double cx = ActualWidth / 2 - _side * 0.14, cy = ActualHeight * 0.44;
        foreach (FrameworkElement el in new FrameworkElement[] { _vinyl, _viewport, _ring })
        {
            el.HorizontalAlignment = HorizontalAlignment.Left;
            el.VerticalAlignment = VerticalAlignment.Top;
        }
        _viewport.Width = _side * 1.6; _viewport.Height = _side * 1.6;
        _viewport.Margin = new Thickness(cx - _side * 0.8, cy - _side * 0.8, 0, 0);
        double vs = _side * 0.94;
        _vinyl.Width = vs; _vinyl.Height = vs;
        _vinyl.Margin = new Thickness(cx - vs / 2, cy - vs / 2, 0, 0);
        _ring.Width = vs * 1.12; _ring.Height = vs * 1.12;
        _ring.Margin = new Thickness(cx + _side * 0.3 - vs * 0.56, cy - vs * 0.56, 0, 0);
        _reflection.HorizontalAlignment = HorizontalAlignment.Left;
        _reflection.VerticalAlignment = VerticalAlignment.Top;
        _reflection.Width = _side; _reflection.Height = _side * 0.32;
        _reflection.Margin = new Thickness(cx - _side / 2, cy + _side / 2 + 6, 0, 0);
        // Map the 2×2 quad to the card size at the camera distance: fov 30°, z 4.2 → visible height ≈ 2.25 units.
        double units = 2 * 4.2 * Math.Tan(15 * Math.PI / 180);
        double s = _side / (_side * 1.6) * units / 2;
        _scale3D.ScaleX = s; _scale3D.ScaleY = s;
    }

    private void Tick(object? sender, EventArgs e)
    {
        var now = Clock.Now;
        double dt = Math.Min(0.05, now - _last);
        _last = now;
        if (dt <= 0) return;
        var c = NowPlayingCenter.Shared;
        var st = AppSettings.Shared;
        var m = Motion.Shared.Sample();

        if (c.ArtworkVersion != _artVersion)
        {
            bool first = _artVersion < 0;
            _artVersion = c.ArtworkVersion;
            _art.ImageSource = c.Artwork;
            _cover.Visibility = c.Artwork != null ? Visibility.Visible : Visibility.Hidden;
            _vinylLabel.Fill = c.Artwork != null ? _art : new SolidColorBrush(c.Palette.PrimaryColor);
            if (!first) { _flip.Value = 80; _flip.Velocity = 0; }
            var acc = c.Palette.SecondaryColor;
            _ring.Stroke = new SolidColorBrush(Color.FromArgb(90, acc.R, acc.G, acc.B));
        }

        // Tilt toward the mouse.
        double tx = st.ArtTilt && _hover ? (_mouse.Y - 0.45) * -16 : 0;
        double ty = st.ArtTilt && _hover ? (_mouse.X - 0.4) * 20 : 0;
        if (st.ArtTilt && !_hover)
        {
            // Float gently when idle.
            tx = Math.Sin(now * 0.4) * 2.2;
            ty = Math.Sin(now * 0.31) * 3.0 - 6;
        }
        _tiltX.Step(tx, dt);
        _tiltY.Step(ty, dt);
        _flip.Step(0, dt);
        _rotX.Angle = _tiltX.Value;
        _rotY.Angle = _tiltY.Value + _flip.Value;
        _sheen.Background = new LinearGradientBrush(new GradientStopCollection
        {
            new(Color.FromArgb(0, 255, 255, 255), Math.Clamp(_mouse.X - 0.35, 0, 1)),
            new(Color.FromArgb((byte)(_hover && st.ArtTilt ? 38 : 14), 255, 255, 255), Math.Clamp(_mouse.X, 0, 1)),
            new(Color.FromArgb(0, 255, 255, 255), Math.Clamp(_mouse.X + 0.35, 0, 1)),
        }, new Point(0, 0), new Point(1, 1));

        // Beat bump: an underdamped spring that overshoots slightly and settles.
        double bump = 1 + m.Kick * 0.012;
        double baseS = _side / (_side * 1.6) * (2 * 4.2 * Math.Tan(15 * Math.PI / 180)) / 2;
        _scale3D.ScaleX = baseS * bump; _scale3D.ScaleY = baseS * bump;

        // Ken Burns.
        if (st.ArtKenBurns)
        {
            _kbTime += dt;
            double z = 1.06 + 0.05 * Math.Sin(_kbTime * 0.11);
            _kbScale.ScaleX = z; _kbScale.ScaleY = z;
            _kbMove.X = Math.Sin(_kbTime * 0.07) * 0.025;
            _kbMove.Y = Math.Cos(_kbTime * 0.05) * 0.025;
        }
        else { _kbScale.ScaleX = _kbScale.ScaleY = 1; _kbMove.X = _kbMove.Y = 0; }

        // Vinyl slides out while playing and spins up/down like a turntable.
        bool vinyl = st.ArtVinyl && c.Track != null;
        _vinyl.Visibility = st.ArtVinyl ? Visibility.Visible : Visibility.Collapsed;
        _ring.Visibility = st.ArtVinyl ? Visibility.Visible : Visibility.Collapsed;
        _slide.Step(vinyl ? (c.IsPlaying ? 1 : 0.35) : 0, dt);
        _vinylSlide.X = _slide.Value * _side * 0.3;
        _ring.Opacity = Math.Clamp(_slide.Value, 0, 1) * (0.5 + m.Pulse * 0.5);
        double targetSpeed = c.IsPlaying ? 200 : 0;   // degrees/s (33⅓ rpm)
        _spinSpeed += (targetSpeed - _spinSpeed) * (1 - Math.Exp(-dt / (c.IsPlaying ? 0.6 : 1.2)));
        _spinAngle = (_spinAngle + _spinSpeed * dt) % 360;
        _vinylSpin.Angle = _spinAngle;

        _reflection.Visibility = st.ArtReflection ? Visibility.Visible : Visibility.Collapsed;
    }
}
