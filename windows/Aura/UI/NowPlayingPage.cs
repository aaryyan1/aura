using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Shapes;
using Path = System.Windows.Shapes.Path;
using Aura.Audio;
using Aura.Core;
using Aura.Players;

namespace Aura.UI;

internal static class TextExt
{
    /// <summary>Tabular figures for times and percentages (monospacedDigit on the Mac).</summary>
    public static void FontFeatures(this TextBlock t) => System.Windows.Documents.Typography.SetNumeralAlignment(t, FontNumeralAlignment.Tabular);
}

/// <summary>SF Symbols used by the transport, drawn as vector paths so they scale crisply.</summary>
internal static class Symbols
{
    public static readonly Geometry Play = Geometry.Parse("M 3,1.2 C 3,0.3 3.9,-0.2 4.7,0.3 L 17.6,8.2 C 18.4,8.6 18.4,9.6 17.6,10.1 L 4.7,18 C 3.9,18.5 3,18 3,17.1 Z");
    public static readonly Geometry Pause = Geometry.Parse("M 3,1.5 C 3,0.7 3.7,0 4.5,0 L 6.5,0 C 7.3,0 8,0.7 8,1.5 L 8,16.8 C 8,17.6 7.3,18.3 6.5,18.3 L 4.5,18.3 C 3.7,18.3 3,17.6 3,16.8 Z M 12,1.5 C 12,0.7 12.7,0 13.5,0 L 15.5,0 C 16.3,0 17,0.7 17,1.5 L 17,16.8 C 17,17.6 16.3,18.3 15.5,18.3 L 13.5,18.3 C 12.7,18.3 12,17.6 12,16.8 Z");
    public static readonly Geometry Forward = Geometry.Parse("M 0,1.4 C 0,0.5 0.9,0 1.7,0.5 L 10,5.6 L 10,1.4 C 10,0.5 10.9,0 11.7,0.5 L 20.6,6 C 21.3,6.4 21.3,7.4 20.6,7.8 L 11.7,13.3 C 10.9,13.8 10,13.3 10,12.4 L 10,8.2 L 1.7,13.3 C 0.9,13.8 0,13.3 0,12.4 Z");
    public static readonly Geometry Backward = Forward.CloneCurrentValue();
    public static readonly Geometry Sparkles = Geometry.Parse(
        "M 20,4 C 21.2,13 23,15 32,16.5 C 23,18 21.2,20 20,29 C 18.8,20 17,18 8,16.5 C 17,15 18.8,13 20,4 Z " +
        "M 34,0 C 34.5,3.8 35.3,4.6 39,5.2 C 35.3,5.8 34.5,6.6 34,10.4 C 33.5,6.6 32.7,5.8 29,5.2 C 32.7,4.6 33.5,3.8 34,0 Z " +
        "M 33,23 C 33.4,26 34,26.6 37,27 C 34,27.4 33.4,28 33,31 C 32.6,28 32,27.4 29,27 C 32,26.6 32.6,26 33,23 Z");

    static Symbols()
    {
        Backward.Transform = new ScaleTransform(-1, 1, 10.5, 0);
        foreach (var g in new[] { Play, Pause, Forward, Backward, Sparkles }) g.Freeze();
    }

    public static Path Make(Geometry g, double height, Brush fill)
    {
        var p = new Path { Data = g, Fill = fill, Stretch = Stretch.Uniform, Height = height, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        p.SnapsToDevicePixels = false;
        return p;
    }
}

/// <summary>Port of ProgressBar (Components.swift): a capsule that thickens and shows a knob on hover; drag to seek.</summary>
public sealed class ProgressBar : StackPanel
{
    private readonly Grid _bar = new() { Height = 16, Background = Brushes.Transparent, Cursor = Cursors.Hand };
    private readonly Border _track = new() { Background = new SolidColorBrush(Color.FromArgb(36, 255, 255, 255)), VerticalAlignment = VerticalAlignment.Center };
    private readonly Border _fill = new() { HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center };
    private readonly LinearGradientBrush _fillBrush = new() { StartPoint = new Point(0, 0.5), EndPoint = new Point(1, 0.5) };
    private readonly DropShadowEffect _fillGlow = new() { ShadowDepth = 0, BlurRadius = 10, Opacity = 0.7 };
    private readonly Ellipse _knob = new() { Width = 14, Height = 14, Fill = Brushes.White, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center, RenderTransformOrigin = new Point(0.5, 0.5) };
    private readonly DropShadowEffect _knobGlow = new() { ShadowDepth = 0, BlurRadius = 16, Opacity = 1 };
    private readonly ScaleTransform _knobScale = new(0.001, 0.001);
    private readonly TextBlock _elapsed = Ui.Text("0:00", 11, FontWeights.Medium);
    private readonly TextBlock _remain = Ui.Text("--:--", 11, FontWeights.Medium);
    private readonly Grid _times = new();
    private double? _drag;
    private bool _hover;
    private Spring _active = new(0, 322, 27);   // spring(response 0.35, damping 0.75)
    private double _last;

    public ProgressBar()
    {
        _fillBrush.GradientStops.Add(new GradientStop(Colors.White, 0));
        _fillBrush.GradientStops.Add(new GradientStop(Colors.White, 1));
        _fill.Background = _fillBrush;
        _fill.Effect = _fillGlow;
        _knob.Effect = _knobGlow;
        _knob.RenderTransform = _knobScale;
        _bar.Children.Add(_track);
        _bar.Children.Add(_fill);
        _bar.Children.Add(_knob);
        Children.Add(_bar);
        _elapsed.FontFeatures(); _remain.FontFeatures();
        _remain.HorizontalAlignment = HorizontalAlignment.Right;
        _times.Children.Add(_elapsed);
        _times.Children.Add(_remain);
        _times.Margin = new Thickness(0, 7, 0, 0);
        Children.Add(_times);

        MouseEnter += (_, _) => _hover = true;
        MouseLeave += (_, _) => _hover = false;
        _bar.MouseLeftButtonDown += (_, e) => { _bar.CaptureMouse(); Drag(e.GetPosition(_bar).X); e.Handled = true; };
        _bar.MouseMove += (_, e) => { if (_bar.IsMouseCaptured) Drag(e.GetPosition(_bar).X); };
        _bar.MouseLeftButtonUp += (_, _) => { if (_drag is double d) NowPlayingCenter.Shared.Seek(d); _drag = null; _bar.ReleaseMouseCapture(); };
        _bar.LostMouseCapture += (_, _) => _drag = null;
        IsVisibleChanged += (_, _) => Hook();
        Loaded += (_, _) => Hook();
        Unloaded += (_, _) => Unhook();
    }

    private bool _hooked;
    private void Hook()
    {
        if (IsVisible && !_hooked) { CompositionTarget.Rendering += Tick; _hooked = true; _last = 0; }
        else if (!IsVisible) Unhook();
    }
    private void Unhook() { if (_hooked) { CompositionTarget.Rendering -= Tick; _hooked = false; } }

    private void Drag(double x)
    {
        var dur = NowPlayingCenter.Shared.Track?.Duration ?? 0;
        if (dur <= 0 || !NowPlayingCenter.Shared.CanSeek) return;
        _drag = Math.Clamp(x / Math.Max(1, _bar.ActualWidth), 0, 1) * dur;
    }

    private void Tick(object? s, EventArgs e)
    {
        double now = Clock.Now;
        double dt = _last == 0 ? 1.0 / 60 : Math.Min(0.05, now - _last);
        _last = now;
        var c = NowPlayingCenter.Shared;
        double dur = c.TimingKnown ? c.Track?.Duration ?? 0 : 0;
        double pos = _drag ?? c.Position;
        double frac = dur > 0 ? Math.Clamp(pos / dur, 0, 1) : 0;
        bool active = _hover || _drag != null;
        _active.Step(active ? 1 : 0, dt);
        double a = _active.Value;
        double w = _bar.ActualWidth, x = frac * w;
        double h = 4 + 4 * Math.Clamp(a, 0, 1.2);
        _track.Height = _fill.Height = h;
        _track.CornerRadius = _fill.CornerRadius = new CornerRadius(h / 2);
        _fill.Width = x;
        _fill.Visibility = x > 0.5 ? Visibility.Visible : Visibility.Hidden;
        _fillGlow.BlurRadius = (5 + 5 * Math.Clamp(a, 0, 1)) * 2;
        _knob.Margin = new Thickness(x - 7, 0, 0, 0);
        double k = Math.Max(0.001, a);
        _knobScale.ScaleX = _knobScale.ScaleY = k;
        _knob.Opacity = Math.Clamp(a, 0, 1);
        var p = c.Palette;
        _fillBrush.GradientStops[0].Color = p.SecondaryColor;
        _fillBrush.GradientStops[1].Color = p.PrimaryColor;
        _fillGlow.Color = p.PrimaryColor;
        _knobGlow.Color = p.PrimaryColor;
        _elapsed.Text = Fmt.Time(pos);
        _remain.Text = dur > 0 ? "-" + Fmt.Time(Math.Max(0, dur - pos)) : "--:--";
        var op = active ? 0.8 : 0.5;
        _elapsed.Opacity = _remain.Opacity = op / 0.95;
    }
}

/// <summary>Port of ControlButton: hover circle (or the prominent glass play button), press scale, bounce on tap.</summary>
public sealed class ControlButton : Button
{
    private readonly Grid _root = new();
    private readonly Ellipse _bg = new();
    private readonly Ellipse _tintFill = new(), _rim = new();
    private readonly DropShadowEffect _glow = new() { ShadowDepth = 0 };
    private readonly ContentControl _icon = new() { IsHitTestVisible = false };
    private readonly ScaleTransform _scale = new(1, 1);
    private readonly ScaleTransform _iconScale = new(1, 1);
    private readonly bool _prominent;
    private readonly double _size;
    private Spring _press = new(1, 500, 26), _bounce = new(1, 300, 12);
    private double _last;
    private bool _hooked;

    public ControlButton(double size, bool prominent, Action action, string tip)
    {
        _size = size;
        _prominent = prominent;
        double box = size * (prominent ? 2.5 : 2.1);
        Width = Height = box;
        Focusable = false;
        Cursor = Cursors.Hand;
        ToolTip = tip;
        Template = Bare();
        if (prominent)
        {
            // ultraThinMaterial + palette gradient + white rim + palette glow.
            _bg.Fill = new SolidColorBrush(Color.FromArgb(60, 120, 120, 130));
            _rim.Stroke = new SolidColorBrush(Color.FromArgb(64, 255, 255, 255));
            _rim.StrokeThickness = 1;
            _root.Children.Add(_bg);
            _root.Children.Add(_tintFill);
            _root.Children.Add(_rim);
            _bg.Effect = _glow;
        }
        else
        {
            _bg.Fill = new SolidColorBrush(Color.FromArgb(0, 255, 255, 255));
            _root.Children.Add(_bg);
        }
        _icon.RenderTransformOrigin = new Point(0.5, 0.5);
        _icon.RenderTransform = _iconScale;
        _root.Children.Add(_icon);
        Content = _root;
        RenderTransformOrigin = new Point(0.5, 0.5);
        RenderTransform = _scale;
        Click += (_, _) => { _bounce.Velocity = -4.5; action(); };
        IsVisibleChanged += (_, _) => Hook();
        Loaded += (_, _) => Hook();
        Unloaded += (_, _) => { if (_hooked) { CompositionTarget.Rendering -= Tick; _hooked = false; } };
    }

    public void SetSymbol(Geometry g, double height)
    {
        if (_icon.Content is Path p && p.Data == g) return;
        _icon.Content = Symbols.Make(g, height, Brushes.White);
    }

    private static ControlTemplate Bare()
    {
        var t = new ControlTemplate(typeof(Button));
        var cp = new FrameworkElementFactory(typeof(ContentPresenter));
        t.VisualTree = cp;
        return t;
    }

    private void Hook()
    {
        if (IsVisible && !_hooked) { CompositionTarget.Rendering += Tick; _hooked = true; _last = 0; }
        else if (!IsVisible && _hooked) { CompositionTarget.Rendering -= Tick; _hooked = false; }
    }

    private void Tick(object? s, EventArgs e)
    {
        double now = Clock.Now;
        double dt = _last == 0 ? 1.0 / 60 : Math.Min(0.05, now - _last);
        _last = now;
        bool hover = IsMouseOver;
        _press.Step(IsPressed ? 0.88 : hover ? 1.07 : 1, dt);
        _bounce.Step(1, dt);
        _scale.ScaleX = _scale.ScaleY = _press.Value;
        _iconScale.ScaleX = _iconScale.ScaleY = _bounce.Value;
        var p = NowPlayingCenter.Shared.Palette;
        if (_prominent)
        {
            var g = new LinearGradientBrush(Color.FromArgb(115, p.PrimaryColor.R, p.PrimaryColor.G, p.PrimaryColor.B),
                Color.FromArgb(64, p.SecondaryColor.R, p.SecondaryColor.G, p.SecondaryColor.B), new Point(0, 0), new Point(1, 1));
            _tintFill.Fill = g;
            _glow.Color = p.PrimaryColor;
            _glow.Opacity = hover ? 0.7 : 0.35;
            _glow.BlurRadius = hover ? 44 : 24;
        }
        else ((SolidColorBrush)_bg.Fill).Color = Color.FromArgb((byte)(hover ? 31 : 0), 255, 255, 255);
    }
}

/// <summary>Port of TransportControls(big: true).</summary>
public sealed class TransportControls : StackPanel
{
    private readonly ControlButton _play;
    public TransportControls()
    {
        Orientation = Orientation.Horizontal;
        HorizontalAlignment = HorizontalAlignment.Center;
        var prev = new ControlButton(22, false, () => NowPlayingCenter.Shared.Previous(), "Previous");
        var next = new ControlButton(22, false, () => NowPlayingCenter.Shared.Next(), "Next");
        _play = new ControlButton(30, true, () => NowPlayingCenter.Shared.PlayPause(), "Play / Pause (Space)");
        prev.SetSymbol(Symbols.Backward, 19);
        next.SetSymbol(Symbols.Forward, 19);
        _play.Margin = new Thickness(26, 0, 26, 0);
        Children.Add(prev);
        Children.Add(_play);
        Children.Add(next);
        NowPlayingCenter.Shared.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(NowPlayingCenter.IsPlaying)) Sync(); };
        Sync();
    }
    private void Sync() => _play.SetSymbol(NowPlayingCenter.Shared.IsPlaying ? Symbols.Pause : Symbols.Play, 25);
}

/// <summary>Port of SourceBadge: "Spotify · Chrome" in a hairline capsule.</summary>
public sealed class SourceBadge : Border
{
    private readonly TextBlock _icon = Ui.Icon("", 10);
    private readonly TextBlock _text = Ui.Text("", 11, FontWeights.SemiBold);
    public SourceBadge()
    {
        CornerRadius = new CornerRadius(100);
        Padding = new Thickness(11, 5, 11, 5);
        BorderThickness = new Thickness(1);
        BorderBrush = new SolidColorBrush(Color.FromArgb(31, 255, 255, 255));
        Background = new SolidColorBrush(Color.FromArgb(34, 160, 160, 170));
        HorizontalAlignment = HorizontalAlignment.Center;
        var sp = new StackPanel { Orientation = Orientation.Horizontal, Opacity = 0.85 / 0.95 };
        sp.Children.Add(_icon);
        _text.Margin = new Thickness(6, 0, 0, 0);
        _text.VerticalAlignment = VerticalAlignment.Center;
        sp.Children.Add(_text);
        Child = sp;
        NowPlayingCenter.Shared.PropertyChanged += (_, e) => { if (e.PropertyName is nameof(NowPlayingCenter.Source) or nameof(NowPlayingCenter.SourceDetail)) Sync(); };
        Sync();
    }
    private void Sync()
    {
        var c = NowPlayingCenter.Shared;
        Visibility = c.Source == null ? Visibility.Collapsed : Visibility.Visible;
        if (c.Source is not SourceKind k) return;
        _icon.Text = k.Glyph();
        var d = c.SourceDetail;
        _text.Text = d.Length == 0 || d == k.Name() ? k.Name() : d.StartsWith(k.Name()) ? d : $"{k.Name()} · {d}";
    }
}

/// <summary>Port of LocalExtras: shuffle, repeat and a volume slider, for Aura's own player.</summary>
public sealed class LocalExtras : Grid
{
    private readonly Button _shuffle, _repeat;
    private readonly Slider _volume = new() { Minimum = 0, Maximum = 1, VerticalAlignment = VerticalAlignment.Center };
    public LocalExtras()
    {
        var lp = NowPlayingCenter.Shared.LocalPlayer;
        foreach (var w in new[] { GridLength.Auto, GridLength.Auto, GridLength.Auto, new GridLength(1, GridUnitType.Star), GridLength.Auto })
            ColumnDefinitions.Add(new ColumnDefinition { Width = w });
        _shuffle = Small("\uE8B1", () => lp.Shuffle = !lp.Shuffle, "Shuffle");
        _repeat = Small("\uE8EE", () => lp.Repeat = (RepeatMode)(((int)lp.Repeat + 1) % 3), "Repeat");
        var lo = Ui.Icon("\uE993", 12); lo.Opacity = 0.5 / 0.95;
        var hi = Ui.Icon("\uE995", 12); hi.Opacity = 0.5 / 0.95;
        _volume.Value = lp.Volume;
        _volume.ValueChanged += (_, e) => lp.Volume = (float)e.NewValue;
        _volume.Margin = new Thickness(10, 0, 10, 0);
        Place(_shuffle, 0); Place(_repeat, 1); Place(lo, 2); Place(_volume, 3); Place(hi, 4);
        _repeat.Margin = new Thickness(14, 0, 14, 0);
        lp.PropertyChanged += (_, _) => Dispatcher.BeginInvoke(Sync);
        NowPlayingCenter.Shared.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(NowPlayingCenter.Palette)) Sync(); };
        Sync();
    }
    private void Place(UIElement e, int col) { SetColumn(e, col); Children.Add(e); }
    private static Button Small(string glyph, Action a, string tip)
    {
        var b = Ui.IconButton(glyph, a, tip, 14);
        b.Width = b.Height = 26;
        return b;
    }
    private void Sync()
    {
        var lp = NowPlayingCenter.Shared.LocalPlayer;
        var pc = new SolidColorBrush(NowPlayingCenter.Shared.Palette.PrimaryColor);
        var dim = new SolidColorBrush(Color.FromArgb(128, 255, 255, 255));
        _shuffle.Foreground = lp.Shuffle ? pc : dim;
        _repeat.Content = lp.Repeat == RepeatMode.One ? "\uE8ED" : "\uE8EE";
        _repeat.Foreground = lp.Repeat == RepeatMode.Off ? dim : pc;
        _volume.Resources["AccentBrush"] = pc;
        if (Math.Abs(_volume.Value - lp.Volume) > 0.001) _volume.Value = lp.Volume;
    }
}

/// <summary>Port of EmptyStateView: three breathing rings around sparkles, "Nothing playing", Open Files….</summary>
public sealed class EmptyStateView : StackPanel
{
    private readonly Ellipse[] _rings = new Ellipse[3];
    private readonly ScaleTransform[] _ringScale = new ScaleTransform[3];
    private readonly Path _sparkles;
    private readonly RotateTransform _spin = new();
    private readonly LinearGradientBrush _sparkleFill = new() { StartPoint = new Point(0, 0), EndPoint = new Point(1, 1) };

    public EmptyStateView()
    {
        HorizontalAlignment = HorizontalAlignment.Center;
        VerticalAlignment = VerticalAlignment.Center;
        var stage = new Grid { Height = 170, Width = 220 };
        for (int i = 0; i < 3; i++)
        {
            double d = 90 + i * 34;
            _ringScale[i] = new ScaleTransform(1, 1);
            _rings[i] = new Ellipse { Width = d, Height = d, StrokeThickness = 1.5, RenderTransformOrigin = new Point(0.5, 0.5), RenderTransform = _ringScale[i] };
            if (i > 0) _rings[i].Effect = new BlurEffect { Radius = i * 1.2 };
            stage.Children.Add(_rings[i]);
        }
        _sparkleFill.GradientStops.Add(new GradientStop());
        _sparkleFill.GradientStops.Add(new GradientStop { Offset = 0.5 });
        _sparkleFill.GradientStops.Add(new GradientStop { Offset = 1 });
        _sparkles = Symbols.Make(Symbols.Sparkles, 46, _sparkleFill);
        _sparkles.RenderTransformOrigin = new Point(0.5, 0.5);
        _sparkles.RenderTransform = _spin;
        stage.Children.Add(_sparkles);
        Children.Add(stage);

        var title = new TextBlock { Text = "Nothing playing", FontSize = 26, FontWeight = FontWeights.Bold, Foreground = Brushes.White, FontFamily = Ui.UiFont, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 18, 0, 0) };
        Children.Add(title);
        var sub = new TextBlock
        {
            Text = "Play something in Spotify, YouTube Music or your browser,\nor add your own files in Library.",
            FontSize = 13, FontFamily = Ui.UiFont, Foreground = new SolidColorBrush(Color.FromArgb(153, 255, 255, 255)),
            TextAlignment = TextAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 18, 0, 0),
        };
        Children.Add(sub);
        var open = new Button { Content = "Open Files…", HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 18, 0, 0) };
        open.SetResourceReference(StyleProperty, "ProminentButton");
        open.Click += (_, _) => SettingsPages.OpenFiles();
        Children.Add(open);

        CompositionTarget.Rendering += (_, _) => { if (IsVisible) Tick(); };
    }

    private void Tick()
    {
        double t = Clock.Now;
        var p = NowPlayingCenter.Shared.Palette;
        var cols = new[] { p.PrimaryColor, p.SecondaryColor, p.AccentColor };
        for (int i = 0; i < 3; i++)
        {
            double s = 1 + 0.06 * Math.Sin(t * 1.1 - i * 0.7);
            _ringScale[i].ScaleX = _ringScale[i].ScaleY = s;
            var c = cols[i];
            if (_rings[i].Stroke is not SolidColorBrush b || b.Color != Color.FromArgb(128, c.R, c.G, c.B))
                _rings[i].Stroke = new SolidColorBrush(Color.FromArgb(128, c.R, c.G, c.B));
        }
        for (int i = 0; i < 3; i++) _sparkleFill.GradientStops[i].Color = cols[i];
        _spin.Angle = Math.Sin(t * 0.5) * 6;
    }
}

/// <summary>A StackPanel that, like a SwiftUI stack, never clips children that overflow it (vinyl, glow, reflection).</summary>
public sealed class UnclippedStack : StackPanel
{
    protected override Geometry? GetLayoutClip(Size layoutSlotSize) => null;
}

/// <summary>
/// The Now Playing page (NowPlayingView in MainView.swift): ambient background, the artwork stage with title,
/// source badge, progress, transport and local extras, and the lyrics panel beside it on wide windows.
/// </summary>
public sealed class NowPlayingPage : Grid, IInsetPage
{
    /// <summary>The safe area under the window caption, like the Mac title bar.</summary>
    public const double TitleBar = 40;
    private double _inset;
    public double Inset { get => _inset; set { _inset = value; Reflow(); } }

    private readonly AmbientBackground _background = new();
    private readonly StarDust _stars = new();
    private readonly Grid _content = new();
    private readonly UnclippedStack _left = new();
    private readonly ArtworkStage _art = new();
    private readonly StackPanel _titleBlock = new();
    private readonly TextBlock _title = new() { FontWeight = FontWeights.Bold, Foreground = Brushes.White, TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap, TextTrimming = TextTrimming.CharacterEllipsis, MaxHeight = 90 };
    private readonly DropShadowEffect _titleGlow = new() { ShadowDepth = 0, BlurRadius = 24, Opacity = 0.35 };
    private readonly TextBlock _subtitle = new() { FontSize = 15, FontWeight = FontWeights.Medium, Foreground = new SolidColorBrush(Color.FromArgb(158, 255, 255, 255)), TextAlignment = TextAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly SourceBadge _badge = new();
    private readonly ProgressBar _progress = new();
    private readonly TransportControls _transport = new();
    private readonly LocalExtras _extras = new();
    private readonly LyricsPanel _lyrics = new();
    private readonly EmptyStateView _empty = new();
    private readonly Border _hint = new() { CornerRadius = new CornerRadius(12), Padding = new Thickness(12), Margin = new Thickness(20), VerticalAlignment = VerticalAlignment.Bottom, HorizontalAlignment = HorizontalAlignment.Center, Background = new SolidColorBrush(Color.FromArgb(170, 40, 40, 46)), BorderBrush = new SolidColorBrush(Color.FromArgb(30, 255, 255, 255)), BorderThickness = new Thickness(1) };
    private readonly TextBlock _hintText = Ui.Text("", 12);
    private string? _trackId;
    private double _fade = 1;

    public NowPlayingPage()
    {
        ClipToBounds = true;
        Children.Add(_background);
        Children.Add(_stars);

        _title.FontFamily = Fonts.Rounded;
        _title.Effect = _titleGlow;
        _titleBlock.Children.Add(_title);
        _subtitle.Margin = new Thickness(0, 6, 0, 0);
        _titleBlock.Children.Add(_subtitle);
        _left.HorizontalAlignment = HorizontalAlignment.Center;
        _left.VerticalAlignment = VerticalAlignment.Center;
        foreach (var el in new FrameworkElement[] { _art, _titleBlock, _badge, _progress, _transport, _extras })
        {
            el.HorizontalAlignment = HorizontalAlignment.Center;
            _left.Children.Add(el);
        }
        _content.Children.Add(_left);
        _content.Children.Add(_lyrics);
        Children.Add(_content);
        Children.Add(_empty);

        var hintRow = new StackPanel { Orientation = Orientation.Horizontal };
        var info = Ui.Icon("\uE946", 13);
        info.Margin = new Thickness(0, 0, 8, 0);
        hintRow.Children.Add(info);
        hintRow.Children.Add(_hintText);
        _hint.Child = hintRow;
        Children.Add(_hint);

        SizeChanged += (_, _) => Reflow();
        NowPlayingCenter.Shared.PropertyChanged += (_, _) => Dispatcher.BeginInvoke(Refresh);
        CompositionTarget.Rendering += (_, _) => { if (IsVisible) Frame(); };
        Loaded += (_, _) => { Reflow(); Refresh(); };
        Refresh();
    }

    private void Reflow()
    {
        double w = ActualWidth - _inset, h = ActualHeight - TitleBar;
        if (w < 1 || h < 1) return;
        foreach (var el in new FrameworkElement[] { _empty, _hint }) el.Margin = new Thickness(_inset + (el == _hint ? 20 : 0), el == _hint ? 20 : 0, el == _hint ? 20 : 0, el == _hint ? 20 : 0);
        bool wide = w > 760;
        double art = Math.Max(180, Math.Min(Math.Min(wide ? w * 0.32 : w * 0.55, h * 0.44), h > 1000 ? 560 : 420));
        double gap = wide ? Math.Max(40, art * 0.24) : 0;
        double titleSize = Math.Max(20, Math.Min(30, art * 0.075));
        double col = Math.Max(art, 320);

        _art.Size = art;
        _title.FontSize = titleSize;
        _titleBlock.Width = col;
        _progress.Width = art;
        _extras.Width = art;
        _left.Width = col;
        // VStack(spacing: 20). The reflection is part of the stage's height, as on the Mac.
        for (int i = 1; i < _left.Children.Count; i++) ((FrameworkElement)_left.Children[i]).Margin = new Thickness(0, 20, 0, 0);

        _lyrics.Visibility = wide ? Visibility.Visible : Visibility.Collapsed;
        _content.ColumnDefinitions.Clear();
        double padH = wide ? 32 : 20;
        _content.Margin = new Thickness(_inset + padH, 24 + TitleBar, padH, 24);
        if (wide)
        {
            double maxW = Math.Min(620, Math.Max(260, w - col - gap - 64));
            double inner = w - 2 * padH;
            double lyricsW = Math.Max(260, Math.Min(maxW, inner - col - gap));
            // HStack centred in the frame: [left][gap][lyrics].
            double total = col + gap + lyricsW;
            double x0 = Math.Max(0, (inner - total) / 2);
            _content.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(x0) });
            _content.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(col) });
            _content.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(gap) });
            _content.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(lyricsW) });
            _content.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            SetColumn(_left, 1);
            SetColumn(_lyrics, 3);
            _lyrics.Height = Math.Min(h * 0.8, h - 48);
            _lyrics.VerticalAlignment = VerticalAlignment.Center;
        }
        else SetColumn(_left, 0);
    }

    private void Refresh()
    {
        var c = NowPlayingCenter.Shared;
        var t = c.Track;
        _content.Visibility = t != null ? Visibility.Visible : Visibility.Collapsed;
        _stars.Visibility = t != null ? Visibility.Visible : Visibility.Collapsed;
        _empty.Visibility = t == null ? Visibility.Visible : Visibility.Collapsed;
        if (t != null)
        {
            var id = $"{t.Title}\u0001{t.Artist}";
            if (id != _trackId) { _trackId = id; _fade = 0; }
            _title.Text = t.Title;
            _subtitle.Text = string.Join(" — ", new[] { t.Artist, t.Album }.Where(s => !string.IsNullOrWhiteSpace(s)));
            _extras.Visibility = c.Source == SourceKind.Local ? Visibility.Visible : Visibility.Collapsed;
        }
        _titleGlow.Color = c.Palette.PrimaryColor;
        _hintText.Text = c.Hint ?? "";
        _hint.Visibility = string.IsNullOrEmpty(c.Hint) ? Visibility.Collapsed : Visibility.Visible;
    }

    private void Frame()
    {
        // blurReplace for the title block on track change.
        if (_fade < 1)
        {
            _fade = Math.Min(1, _fade + 1.0 / 30);
            double e = 1 - Math.Pow(1 - _fade, 3);
            _titleBlock.Opacity = e;
            _titleBlock.Effect = e < 0.98 ? new BlurEffect { Radius = (1 - e) * 16 } : null;
        }
        // Star dust flies out of the cover.
        if (_art.IsVisible && ActualWidth > 0)
        {
            var pt = _art.TranslatePoint(new Point(_art.Size / 2, _art.Size / 2), this);
            _stars.Origin = new Point(pt.X / ActualWidth, pt.Y / ActualHeight);
        }
    }
}
