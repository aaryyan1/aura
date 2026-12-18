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
/// Port of LyricsPanel (LyricsViews.swift): lyrics that flow like a column of water. Each line springs to its new
/// place with a tiny per-line delay, the current line fills in karaoke-style with a palette glow, and hovering
/// unblurs everything for browsing. Click a line to seek.
/// </summary>
public sealed class LyricsPanel : Grid
{
    private const double FontSize = 30, Spacing = 24;
    // spring(response: 0.78, dampingFraction: 0.86)
    private const double K = 64.9, C = 13.86;

    private readonly Canvas _canvas = new() { ClipToBounds = true, Background = Brushes.Transparent };
    private readonly Grid _placeholder = new();
    private readonly ScrollViewer _plainScroll = new() { VerticalScrollBarVisibility = ScrollBarVisibility.Hidden, Visibility = Visibility.Collapsed, Focusable = false };
    private readonly TextBlock _plain = new() { TextWrapping = TextWrapping.Wrap, Foreground = new SolidColorBrush(Color.FromArgb(217, 255, 255, 255)), Margin = new Thickness(0, 24, 0, 24) };
    private readonly StackPanel _offsetBar = new() { Orientation = Orientation.Horizontal };
    private readonly Grid _footer = new() { Margin = new Thickness(0, 8, 0, 0) };
    private readonly TextBlock _offset = new() { FontSize = 11, VerticalAlignment = VerticalAlignment.Center };
    private readonly Button _reset;
    private readonly TextBlock _source = new() { FontSize = 11, Foreground = new SolidColorBrush(Color.FromArgb(77, 255, 255, 255)), HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };

    private LyricsData? _lyrics;
    private readonly List<LineView> _lines = new();
    private int _current = -1;
    private double _last;
    private bool _browsing;
    private double _browse;   // 0…1, smooth(0.4)

    private sealed class LineView
    {
        public readonly Grid Root = new() { HorizontalAlignment = HorizontalAlignment.Left, Cursor = Cursors.Hand, Background = Brushes.Transparent };
        public TextBlock Base = null!, Fill = null!;
        public readonly LinearGradientBrush Mask = new() { StartPoint = new Point(0, 0.5), EndPoint = new Point(1, 0.5) };
        public readonly DropShadowEffect Glow = new() { ShadowDepth = 0, BlurRadius = 28, Opacity = 0.85 };
        public readonly BlurEffect Blur = new() { Radius = 0, RenderingBias = RenderingBias.Performance };
        public readonly ScaleTransform Scale = new(0.93, 0.93);
        public double Top, Height;
        public double Y, Vy;
        public int Focus, PendingFocus = int.MinValue;
        public double SwitchAt;
        public double Opacity = 0, BlurR, ScaleV = 0.93;
        public bool Placed;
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
        _canvas.OpacityMask = fade;
        _plainScroll.OpacityMask = fade;
        Children.Add(_canvas);
        _plainScroll.Content = _plain;
        Children.Add(_plainScroll);
        Children.Add(_placeholder);

        // Offset bar: "Sync − +0.0s +  Reset            source"
        var dim = new SolidColorBrush(Color.FromArgb(191, 255, 255, 255));
        var sync = new TextBlock { Text = "Sync", FontSize = 11, Foreground = new SolidColorBrush(Color.FromArgb(115, 255, 255, 255)), VerticalAlignment = VerticalAlignment.Center };
        _offsetBar.Children.Add(sync);
        _offsetBar.Children.Add(Bare("\u2212", () => Nudge(-0.1), "Lyrics earlier"));
        _offset.Foreground = dim;
        _offset.FontFeatures();
        _offsetBar.Children.Add(_offset);
        _offsetBar.Children.Add(Bare("+", () => Nudge(0.1), "Lyrics later"));
        _reset = Bare("Reset", () => AppSettings.Shared.LyricsOffset = 0, null);
        _offsetBar.Children.Add(_reset);
        foreach (FrameworkElement el in _offsetBar.Children) el.Margin = new Thickness(0, 0, 10, 0);
        _footer.Children.Add(_offsetBar);
        _footer.Children.Add(_source);
        SetRow(_footer, 1);
        Children.Add(_footer);

        _canvas.MouseEnter += (_, _) => _browsing = true;
        _canvas.MouseLeave += (_, _) => _browsing = false;
        AppSettings.Shared.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(AppSettings.LyricsOffset)) UpdateOffset();
            if (e.PropertyName == nameof(AppSettings.LyricsFont)) Rebuild();
        };
        UpdateOffset();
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
        var b = new Button { Content = text, FontSize = 11, Foreground = new SolidColorBrush(Color.FromArgb(191, 255, 255, 255)), Cursor = Cursors.Hand, Focusable = false, ToolTip = tip, VerticalAlignment = VerticalAlignment.Center };
        var t = new ControlTemplate(typeof(Button));
        var bd = new FrameworkElementFactory(typeof(Border));
        bd.SetValue(Border.BackgroundProperty, Brushes.Transparent);
        bd.SetValue(Border.PaddingProperty, new Thickness(2, 0, 2, 0));
        bd.AppendChild(new FrameworkElementFactory(typeof(ContentPresenter)));
        t.VisualTree = bd;
        b.Template = t;
        b.Click += (_, _) => a();
        return b;
    }

    private static void Nudge(double d) => AppSettings.Shared.LyricsOffset = Math.Round((AppSettings.Shared.LyricsOffset + d) * 10) / 10;

    private void UpdateOffset()
    {
        var o = AppSettings.Shared.LyricsOffset;
        _offset.Text = (o >= 0 ? "+" : "\u2212") + Math.Abs(o).ToString("0.0") + "s";
        _reset.Visibility = Math.Abs(o) > 0.0001 ? Visibility.Visible : Visibility.Collapsed;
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
        _lyrics = c.Lyrics;
        _canvas.Children.Clear();
        _lines.Clear();
        _current = -1;
        _placeholder.Children.Clear();
        _plainScroll.Visibility = Visibility.Collapsed;
        _canvas.Visibility = Visibility.Collapsed;
        _source.Text = _lyrics?.Source ?? "";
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
        double width = Math.Max(100, ActualWidth);
        var (family, weight) = Face(FontWeights.Bold);
        double size = FontSize * AppSettings.Shared.LyricsFont.Face().scale;
        double y = 0;
        for (int i = 0; i < _lyrics.Lines.Count; i++)
        {
            var l = _lyrics.Lines[i];
            var lv = new LineView();
            TextBlock Make() => new()
            {
                Text = l.Text, FontSize = size, FontWeight = weight, FontFamily = family, TextWrapping = TextWrapping.Wrap,
                MaxWidth = width, LineHeight = size * 1.12 + 2, LineStackingStrategy = LineStackingStrategy.BlockLineHeight, Foreground = Brushes.White,
            };
            lv.Base = Make();
            lv.Fill = Make();
            lv.Fill.OpacityMask = lv.Mask;
            lv.Mask.GradientStops.Add(new GradientStop(Colors.White, 0));
            lv.Mask.GradientStops.Add(new GradientStop(Color.FromArgb(0, 255, 255, 255), 0));
            lv.Fill.Effect = lv.Glow;
            lv.Fill.Visibility = Visibility.Collapsed;
            lv.Root.Children.Add(lv.Base);
            lv.Root.Children.Add(lv.Fill);
            lv.Root.Effect = lv.Blur;
            lv.Root.RenderTransform = lv.Scale;
            var time = l.Time;
            lv.Root.MouseLeftButtonUp += (_, _) => NowPlayingCenter.Shared.Seek(Math.Max(0, time - AppSettings.Shared.LyricsOffset));
            lv.Base.Measure(new Size(width, double.PositiveInfinity));
            lv.Height = lv.Base.DesiredSize.Height;
            lv.Top = y;
            y += lv.Height + Spacing;
            lv.Scale.CenterY = lv.Height / 2;
            _canvas.Children.Add(lv.Root);
            _lines.Add(lv);
        }
        _current = _lyrics.IndexAt(c.LyricsTime) ?? -1;
        foreach (var lv in _lines) { lv.Focus = Math.Max(0, Math.Min(_current, _lines.Count - 1)); lv.Placed = false; }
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
        if (idx != _current)
        {
            // Lines below the current one start moving a beat later, so the column ripples.
            int focus = Math.Max(0, Math.Min(idx, _lines.Count - 1));
            for (int i = 0; i < _lines.Count; i++)
            {
                int dist = i - idx;
                double delay = dist < 0 ? 0 : Math.Min(0.32, (dist + 1) * 0.045);
                _lines[i].PendingFocus = focus;
                _lines[i].SwitchAt = now + delay;
            }
            _current = idx;
        }
        _browse += ((_browsing ? 1 : 0) - _browse) * (1 - Math.Exp(-dt / 0.13));

        double anchor = _canvas.ActualHeight * 0.30;
        double fadeK = 1 - Math.Exp(-dt / 0.22);
        var pc = c.Palette.PrimaryColor;
        for (int i = 0; i < _lines.Count; i++)
        {
            var lv = _lines[i];
            if (lv.PendingFocus != int.MinValue && now >= lv.SwitchAt) { lv.Focus = lv.PendingFocus; lv.PendingFocus = int.MinValue; }
            double target = anchor - _lines[lv.Focus].Top + lv.Top;
            if (!lv.Placed) { lv.Y = target; lv.Vy = 0; lv.Placed = true; }
            else
            {
                int steps = Math.Max(1, (int)Math.Ceiling(dt * 240));
                double h = dt / steps;
                for (int s = 0; s < steps; s++) { lv.Vy += (-K * (lv.Y - target) - C * lv.Vy) * h; lv.Y += lv.Vy * h; }
            }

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

            bool visible = lv.Y + lv.Height > -40 && lv.Y < _canvas.ActualHeight + 40;
            lv.Root.Visibility = visible ? Visibility.Visible : Visibility.Hidden;
            if (!visible) continue;
            Canvas.SetTop(lv.Root, lv.Y);
            lv.Root.Opacity = lv.Opacity;
            double br = lv.BlurR * 2;
            if (Math.Abs(lv.Blur.Radius - br) > 0.05) lv.Blur.Radius = br;
            lv.Root.Effect = br < 0.1 ? null : lv.Blur;
            lv.Scale.ScaleX = lv.Scale.ScaleY = lv.ScaleV;

            // Karaoke: dim base + a white copy revealed by a soft-edged mask, glowing in the palette colour.
            if (active)
            {
                double start = _lyrics.Lines[i].Time;
                double next = i + 1 < _lyrics.Lines.Count ? _lyrics.Lines[i + 1].Time : start + 4;
                double p = Math.Clamp((t - start) / Math.Max(0.5, next - start), 0, 1);
                lv.Mask.GradientStops[0].Offset = Math.Max(0, p - 0.08);
                lv.Mask.GradientStops[1].Offset = Math.Min(1, p + 0.08);
                lv.Glow.Color = pc;
                lv.Base.Opacity = 0.38;
                lv.Fill.Visibility = Visibility.Visible;
            }
            else if (lv.Fill.Visibility == Visibility.Visible)
            {
                lv.Fill.Visibility = Visibility.Collapsed;
                lv.Base.Opacity = 1;
            }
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
