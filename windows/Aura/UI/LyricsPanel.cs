using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Shapes;
using Aura.Audio;
using Aura.Core;
using Aura.Lyrics;

namespace Aura.UI;

/// <summary>
/// Port of LyricsPanel (LyricsViews.swift): lyrics in a column that glides as one piece to the current line, so lines can
/// never slide over each other. The current line's words light as they're sung, with a palette glow; hovering unblurs
/// everything for browsing. Click a line to seek.
/// </summary>
public sealed class LyricsPanel : Grid
{
    private const double FontSize = 30, Spacing = 24;
    // spring(response: 0.7, dampingFraction: 0.9)
    private const double K = 80.57, C = 16.16;

    private readonly Canvas _canvas = new() { ClipToBounds = true, Background = Brushes.Transparent };
    private readonly Canvas _column = new();
    private readonly TranslateTransform _columnAt = new();
    private double _y, _vy;
    private bool _placed;
    // A new song's lyrics rise in from a soft blur.
    private readonly BlurEffect _arriveBlur = new() { RenderingBias = RenderingBias.Performance };
    private double _arrivedAt = -10;
    private readonly Grid _placeholder = new();
    private readonly ScrollViewer _plainScroll = new() { VerticalScrollBarVisibility = ScrollBarVisibility.Hidden, Visibility = Visibility.Collapsed, Focusable = false };
    private readonly TextBlock _plain = new() { TextWrapping = TextWrapping.Wrap, Foreground = new SolidColorBrush(Color.FromArgb(217, 255, 255, 255)), Margin = new Thickness(0, 24, 0, 24) };
    private readonly StackPanel _offsetBar = new() { Orientation = Orientation.Horizontal };
    private readonly Grid _footer = new() { Margin = new Thickness(0, 8, 0, 0) };
    private readonly TextBlock _status = new() { FontSize = 11, VerticalAlignment = VerticalAlignment.Center };
    private readonly Button _auto, _lineMode, _wordMode;
    private double _statusAt;
    private readonly TextBlock _source = new() { FontSize = 11, Foreground = new SolidColorBrush(Color.FromArgb(77, 255, 255, 255)), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0) };

    private LyricsData? _lyrics;
    private readonly List<LineView> _lines = new();
    private int _current = -1;
    private double _last;
    private bool _browsing;
    private double _browse;   // 0…1, smooth(0.4)

    private sealed class LineView
    {
        public readonly Grid Root = new() { HorizontalAlignment = HorizontalAlignment.Left, Cursor = Cursors.Hand, Background = Brushes.Transparent };
        public readonly LitText Text = new();
        public readonly DropShadowEffect Glow = new() { ShadowDepth = 0, BlurRadius = 28, Opacity = 0 };
        public readonly BlurEffect Blur = new() { Radius = 0, RenderingBias = RenderingBias.Performance };
        public readonly ScaleTransform Scale = new(0.93, 0.93);
        public double Top, Height;
        public double Opacity = 0, BlurR, ScaleV = 0.93, GlowV;
    }

    public LyricsPanel()
    {
        RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        // Edge fade: clear → black 0.14 … 0.78 → clear.
        var fade = new LinearGradientBrush { StartPoint = new Point(0.5, 0), EndPoint = new Point(0.5, 1) };
        fade.GradientStops.Add(new GradientStop(Color.FromArgb(0, 0, 0, 0), 0));
        fade.GradientStops.Add(new GradientStop(Colors.Black, 0.14));
        fade.GradientStops.Add(new GradientStop(Colors.Black, 0.78));
        fade.GradientStops.Add(new GradientStop(Color.FromArgb(0, 0, 0, 0), 1));
        fade.Freeze();
        // The column is far taller than the panel, so this copy is pinned to the panel's own height.
        var pinned = fade.Clone();
        pinned.MappingMode = BrushMappingMode.Absolute;
        _canvas.OpacityMask = pinned;
        _canvas.SizeChanged += (_, e) => { pinned.StartPoint = new Point(0, 0); pinned.EndPoint = new Point(0, e.NewSize.Height); };
        _plainScroll.OpacityMask = fade;
        _column.RenderTransform = _columnAt;
        _canvas.Children.Add(_column);
        Children.Add(_canvas);
        _plainScroll.Content = _plain;
        Children.Add(_plainScroll);
        Children.Add(_placeholder);

        // Sync bar: "Auto-synced +0.4 s  −  +  Auto            source  [Line | Words]"
        _status.FontFeatures();
        _offsetBar.Children.Add(_status);
        _offsetBar.Children.Add(Bare("\u2212", () => LyricSync.Shared.Nudge(-0.1), "Lyrics later"));
        _offsetBar.Children.Add(Bare("+", () => LyricSync.Shared.Nudge(0.1), "Lyrics earlier"));
        _auto = Bare("Auto", () => LyricSync.Shared.ResetToAuto(), "Let Aura sync this song from the vocals");
        _offsetBar.Children.Add(_auto);
        foreach (FrameworkElement el in _offsetBar.Children) el.Margin = new Thickness(0, 0, 10, 0);
        _footer.Children.Add(_offsetBar);
        const string timingTip = "Light up the whole line at once, or each word as it's sung";
        _lineMode = Bare("Line", () => AppSettings.Shared.LyricsTiming = LyricsTimingMode.Line, timingTip);
        _wordMode = Bare("Words", () => AppSettings.Shared.LyricsTiming = LyricsTimingMode.Word, timingTip);
        var modes = new StackPanel { Orientation = Orientation.Horizontal };
        modes.Children.Add(_lineMode);
        modes.Children.Add(_wordMode);
        var right = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
        right.Children.Add(_source);
        right.Children.Add(new Border { Child = modes, CornerRadius = new CornerRadius(6), Padding = new Thickness(2), Background = new SolidColorBrush(Color.FromArgb(24, 255, 255, 255)) });
        _footer.Children.Add(right);
        SetRow(_footer, 1);
        Children.Add(_footer);

        _canvas.MouseEnter += (_, _) => _browsing = true;
        _canvas.MouseLeave += (_, _) => _browsing = false;
        AppSettings.Shared.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(AppSettings.LyricsTiming)) UpdateFooter();
            if (e.PropertyName == nameof(AppSettings.LyricsFont)) Rebuild();
        };
        LyricSync.Shared.Changed += UpdateFooter;
        UpdateFooter();
        NowPlayingCenter.Shared.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(NowPlayingCenter.Lyrics) or nameof(NowPlayingCenter.LyricsState) or nameof(NowPlayingCenter.Track) or nameof(NowPlayingCenter.TimingKnown))
                Dispatcher.BeginInvoke(Rebuild);
        };
        SizeChanged += (s, e) => { if (Math.Abs(e.PreviousSize.Width - e.NewSize.Width) > 0.5) Rebuild(); };
        IsVisibleChanged += (_, _) => Hook();
        Loaded += (_, _) => { Rebuild(); Hook(); };
        Unloaded += (_, _) => Unhook();
    }

    private static Button Bare(string text, Action a, string? tip)
    {
        var b = new Button { Content = text, FontSize = 11, Background = Brushes.Transparent, Foreground = new SolidColorBrush(Color.FromArgb(191, 255, 255, 255)), Cursor = Cursors.Hand, Focusable = false, ToolTip = tip, VerticalAlignment = VerticalAlignment.Center };
        var t = new ControlTemplate(typeof(Button));
        var bd = new FrameworkElementFactory(typeof(Border));
        bd.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(BackgroundProperty));
        bd.SetValue(Border.PaddingProperty, new Thickness(6, 2, 6, 2));
        bd.SetValue(Border.CornerRadiusProperty, new CornerRadius(5));
        bd.AppendChild(new FrameworkElementFactory(typeof(ContentPresenter)));
        t.VisualTree = bd;
        b.Template = t;
        b.Click += (_, _) => a();
        return b;
    }

    private void UpdateFooter()
    {
        var sync = LyricSync.Shared;
        _status.Text = sync.StatusText;
        _status.Foreground = LitText.White(sync.Status == LyricSync.SyncStatus.Auto ? 0.7 : 0.45);
        _auto.Visibility = sync.Status == LyricSync.SyncStatus.Manual ? Visibility.Visible : Visibility.Collapsed;
        bool words = AppSettings.Shared.LyricsTiming == LyricsTimingMode.Word;
        _wordMode.Background = words ? LitText.White(0.16) : Brushes.Transparent;
        _lineMode.Background = words ? Brushes.Transparent : LitText.White(0.16);
    }

    private bool _hooked;
    private void Hook()
    {
        if (IsVisible && !_hooked) { CompositionTarget.Rendering += Tick; _hooked = true; _last = 0; }
        else if (!IsVisible) Unhook();
    }
    private void Unhook() { if (_hooked) { CompositionTarget.Rendering -= Tick; _hooked = false; } }

    private (FontFamily family, FontWeight weight) Face(FontWeight w)
    {
        var f = AppSettings.Shared.LyricsFont;
        var face = f.Face();
        return (face.family, f is LyricsFont.Optima or LyricsFont.Script ? FontWeights.Normal : w);
    }

    private void Rebuild()
    {
        var c = NowPlayingCenter.Shared;
        bool arriving = c.Lyrics != null && !ReferenceEquals(c.Lyrics, _lyrics);
        _lyrics = c.Lyrics;
        _column.Children.Clear();
        _lines.Clear();
        _current = -1;
        _placeholder.Children.Clear();
        _plainScroll.Visibility = Visibility.Collapsed;
        _canvas.Visibility = Visibility.Collapsed;
        _source.Text = ActualWidth > 420 ? _lyrics?.Source ?? "" : "";
        _footer.Visibility = _lyrics?.IsSynced == true && c.TimingKnown ? Visibility.Visible : Visibility.Collapsed;

        switch (c.LyricsState)
        {
            case LyricsState.Loading: Placeholder(new ShimmerBars()); return;
            case LyricsState.NotFound: Placeholder(null, "\uE8BD", "No lyrics for this one"); return;
            case LyricsState.Idle: Placeholder(null, "\uE720", "Lyrics appear here"); return;
        }
        if (_lyrics == null) { Placeholder(null, "\uE720", "Lyrics appear here"); return; }
        if (!_lyrics.IsSynced || !c.TimingKnown)
        {
            var (fam, wt) = Face(FontWeights.SemiBold);
            _plain.FontFamily = fam; _plain.FontWeight = wt; _plain.FontSize = 20;
            _plain.LineHeight = 20 * 1.3 + 10;
            _plain.Text = _lyrics.Plain ?? string.Join("\n", _lyrics.Lines.Select(l => l.Text));
            _plainScroll.Visibility = Visibility.Visible;
            return;
        }

        _canvas.Visibility = Visibility.Visible;
        if (arriving) _arrivedAt = Clock.Now + 0.05;
        double width = Math.Max(100, ActualWidth);
        var (family, weight) = Face(FontWeights.Bold);
        double size = FontSize * AppSettings.Shared.LyricsFont.Face().scale;
        double y = 0;
        for (int i = 0; i < _lyrics.Lines.Count; i++)
        {
            var l = _lyrics.Lines[i];
            var lv = new LineView();
            lv.Text.SetStyle(family, weight, size);
            lv.Text.SetWords(LyricTimeline.Shared.EstimatedWords(_lyrics, i).Select(w => w.Text));
            lv.Root.Children.Add(lv.Text);
            lv.Root.RenderTransform = lv.Scale;
            var time = l.Time;
            lv.Root.MouseLeftButtonUp += (_, _) => NowPlayingCenter.Shared.Seek(Math.Max(0, time - LyricSync.Shared.Offset()));
            lv.Root.MaxWidth = width;
            lv.Text.Measure(new Size(width, double.PositiveInfinity));
            lv.Height = lv.Text.DesiredSize.Height;
            lv.Top = y;
            y += lv.Height + Spacing;
            lv.Scale.CenterY = lv.Height / 2;
            Canvas.SetTop(lv.Root, y - lv.Height - Spacing);
            _column.Children.Add(lv.Root);
            _lines.Add(lv);
        }
        _current = _lyrics.IndexAt(c.LyricsTime) ?? -1;
        _placed = false;   // land on the right line without scrolling there
    }

    private void Placeholder(UIElement? custom, string glyph = "", string text = "")
    {
        _placeholder.Children.Clear();
        UIElement content;
        if (custom != null) content = custom;
        else
        {
            var sp = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Opacity = 0.4 };
            var ic = new TextBlock { Text = glyph, FontFamily = Ui.IconFont, FontSize = 22, Foreground = Brushes.White, HorizontalAlignment = HorizontalAlignment.Center };
            sp.Children.Add(ic);
            sp.Children.Add(new TextBlock { Text = text, FontSize = 15, FontWeight = FontWeights.Medium, Foreground = Brushes.White, FontFamily = Ui.UiFont, Margin = new Thickness(0, 12, 0, 0), HorizontalAlignment = HorizontalAlignment.Center });
            content = sp;
        }
        _placeholder.Children.Add(content);
    }

    private void Tick(object? sender, EventArgs e)
    {
        double now = Clock.Now;
        double dt = _last == 0 ? 1.0 / 60 : Math.Min(0.05, now - _last);
        _last = now;
        if (_lyrics == null || _lines.Count == 0 || !_canvas.IsVisible) return;
        var c = NowPlayingCenter.Shared;
        double t = c.LyricsTime;
        int idx = _lyrics.IndexAt(t) ?? -1;
        _current = idx;
        if (now - _statusAt > 0.25) { _statusAt = now; UpdateFooter(); }
        _browse += ((_browsing ? 1 : 0) - _browse) * (1 - Math.Exp(-dt / 0.13));

        double anchor = _canvas.ActualHeight * 0.30;
        double target = anchor - _lines[Math.Clamp(_current, 0, _lines.Count - 1)].Top;
        if (!_placed) { _y = target; _vy = 0; _placed = true; }
        else
        {
            int steps = Math.Max(1, (int)Math.Ceiling(dt * 240));
            double h = dt / steps;
            for (int s = 0; s < steps; s++) { _vy += (-K * (_y - target) - C * _vy) * h; _y += _vy * h; }
        }
        double x = Math.Clamp((now - _arrivedAt) / 0.85, 0, 1), away = 1 - x * x * (3 - 2 * x);
        _columnAt.Y = _y + 46 * away;
        _canvas.Opacity = 1 - away;
        _arriveBlur.Radius = away * 28;
        _canvas.Effect = away < 0.01 ? null : _arriveBlur;

        double fadeK = 1 - Math.Exp(-dt / 0.22);
        var pc = c.Palette.PrimaryColor;
        for (int i = 0; i < _lines.Count; i++)
        {
            var lv = _lines[i];
            int distance = _current < 0 ? i + 1 : i - _current;
            bool active = distance == 0;
            int d = Math.Abs(distance);
            double opTarget = active ? 1 : (d == 1 ? 0.42 : distance < 0 ? 0.2 : 0.26);
            opTarget += (active ? 0 : (0.6 - opTarget)) * _browse;
            double blurTarget = active ? 0 : Math.Min(3.5, d * 0.9) * (1 - _browse);
            double scaleTarget = active ? 1 : 0.93;
            lv.Opacity += (opTarget - lv.Opacity) * fadeK;
            lv.BlurR += (blurTarget - lv.BlurR) * fadeK;
            lv.ScaleV += (scaleTarget - lv.ScaleV) * fadeK;

            lv.GlowV += ((active ? 0.7 : 0) - lv.GlowV) * fadeK;

            double y = _y + lv.Top;
            bool visible = y + lv.Height > -80 && y < _canvas.ActualHeight + 80;
            lv.Root.Visibility = visible ? Visibility.Visible : Visibility.Hidden;
            if (!visible) continue;
            lv.Root.Opacity = lv.Opacity;
            double br = lv.BlurR * 2;
            if (Math.Abs(lv.Blur.Radius - br) > 0.05) lv.Blur.Radius = br;
            lv.Root.Effect = br < 0.1 ? null : lv.Blur;
            lv.Scale.ScaleX = lv.Scale.ScaleY = lv.ScaleV;

            // Words light as they're sung, glowing in the palette colour.
            if (active) lv.Text.Light(LitText.Live(_lyrics, i), t); else lv.Text.LightAll(1);
            bool glow = lv.GlowV > 0.02;
            if (glow) { lv.Glow.Opacity = lv.GlowV; if (lv.Glow.Color != pc) lv.Glow.Color = pc; }
            var effect = glow ? lv.Glow : null;
            if (!ReferenceEquals(lv.Text.Effect, effect)) lv.Text.Effect = effect;
        }
    }
}

/// <summary>Soft pulsing placeholder bars while lyrics load.</summary>
public sealed class ShimmerBars : StackPanel
{
    private static readonly double[] Widths = { 260, 200, 300, 160 };
    private readonly Border[] _bars = new Border[4];
    public ShimmerBars()
    {
        HorizontalAlignment = HorizontalAlignment.Center;
        VerticalAlignment = VerticalAlignment.Center;
        for (int i = 0; i < 4; i++)
        {
            _bars[i] = new Border { Width = Widths[i], Height = 18, CornerRadius = new CornerRadius(9), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, i == 0 ? 0 : 16, 0, 0), Background = new SolidColorBrush(Colors.White) };
            Children.Add(_bars[i]);
        }
        CompositionTarget.Rendering += (_, _) =>
        {
            if (!IsVisible) return;
            double t = Clock.Now;
            for (int i = 0; i < 4; i++) _bars[i].Opacity = 0.08 + 0.08 * (0.5 + 0.5 * Math.Sin(t * 2.2 - i * 0.6));
        };
    }
}
