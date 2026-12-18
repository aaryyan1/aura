using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Effects;
using Aura.Audio;
using Aura.Core;
using Aura.Lyrics;

namespace Aura.UI;

/// <summary>
/// Lyrics drawn over the visualizer in 6 animated styles and 11 fonts. Every style measures, wraps and then scales
/// its text to fit inside the frame (port of KineticPainter in StageLyrics.swift), so nothing ever overflows.
/// </summary>
public sealed class StageLyricsView : FrameworkElement
{
    private readonly DropShadowEffect _glow = new() { BlurRadius = 22, ShadowDepth = 0, Opacity = 0.85 };
    private double _last = Clock.Now;
    private int _lineIdx = -2;
    private double _lineStartClock;
    private int _prevIdx = -1;
    private double _prevStartClock;
    private bool _hooked;
    private Typeface? _typeface;
    private LyricsFont _font = (LyricsFont)(-1);
    private double _fontScale = 1;

    /// <summary>Overrides the stored style (used by previews). Null follows settings.</summary>
    public StageLyricsStyle? StyleOverride { get; set; }
    /// <summary>Overrides the lyrics time (tests and previews).</summary>
    public Func<double>? TimeSource { get; set; }
    public LyricsData? LyricsOverride { get; set; }

    public StageLyricsView()
    {
        IsHitTestVisible = false;
        Effect = _glow;
        IsVisibleChanged += (_, _) => Hook();
        Loaded += (_, _) => Hook();
        Unloaded += (_, _) => { if (_hooked) { CompositionTarget.Rendering -= OnFrame; _hooked = false; } };
    }

    private void Hook()
    {
        if (IsVisible && !_hooked) { CompositionTarget.Rendering += OnFrame; _hooked = true; }
        else if (!IsVisible && _hooked) { CompositionTarget.Rendering -= OnFrame; _hooked = false; }
    }

    private void OnFrame(object? s, EventArgs e) => InvalidateVisual();

    private new StageLyricsStyle Style => StyleOverride ?? AppSettings.Shared.StageLyricsStyle;

    private Typeface Face()
    {
        var f = AppSettings.Shared.LyricsFont;
        if (f != _font || _typeface == null)
        {
            _font = f;
            var (fam, weight, scale) = f.Face();
            _typeface = new Typeface(fam, FontStyles.Normal, weight, FontStretches.Normal);
            _fontScale = scale;
        }
        return _typeface;
    }

    private readonly record struct Word(string Text, double Width, int Index);
    private sealed record Layout(List<List<Word>> Rows, double Size, double LineHeight, double Width, double Height, int WordCount);

    /// <summary>Greedy word wrap, then shrink until the block fits <paramref name="maxW"/>×<paramref name="maxH"/>.</summary>
    private Layout Fit(string text, double size, double maxW, double maxH, double dpi)
    {
        var tf = Face();
        var words = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (words.Length == 0) words = new[] { "♪" };
        for (int attempt = 0; attempt < 14; attempt++)
        {
            double space = size * 0.28;
            var measured = words.Select((w, i) => new Word(w, Measure(w, tf, size, dpi), i)).ToList();
            var rows = new List<List<Word>> { new() };
            double rowW = 0, maxRow = 0;
            foreach (var w in measured)
            {
                double add = rows[^1].Count == 0 ? w.Width : rowW + space + w.Width;
                if (rows[^1].Count > 0 && add > maxW) { maxRow = Math.Max(maxRow, rowW); rows.Add(new()); rowW = w.Width; }
                else rowW = add;
                rows[^1].Add(w);
            }
            maxRow = Math.Max(maxRow, rowW);
            double lh = size * 1.18;
            double h = rows.Count * lh;
            if ((maxRow <= maxW && h <= maxH) || size < 9) return new Layout(rows, size, lh, maxRow, h, words.Length);
            size *= Math.Max(0.6, Math.Min(0.92, Math.Sqrt(maxW * maxH / Math.Max(1, maxRow * h))));
        }
        return new Layout(new() { new() }, size, size, 0, 0, 0);
    }

    private static double Measure(string s, Typeface tf, double size, double dpi) =>
        new FormattedText(s, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, tf, size, Brushes.White, dpi).WidthIncludingTrailingWhitespace;

    private FormattedText Ft(string s, double size, Brush b, double dpi) =>
        new(s, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, Face(), size, b, dpi);

    private static double Ease(double x) { x = Math.Clamp(x, 0, 1); return 1 - Math.Pow(1 - x, 3); }
    private static double Hash(double n) { var s = Math.Sin(n * 127.1 + 311.7) * 43758.5453; return s - Math.Floor(s); }

    protected override void OnRender(DrawingContext dc)
    {
        var style = Style;
        if (style == StageLyricsStyle.Off) return;
        var c = NowPlayingCenter.Shared;
        var lyrics = LyricsOverride ?? c.Lyrics;
        double w = ActualWidth, h = ActualHeight;
        if (w < 40 || h < 40) return;
        var now = Clock.Now;
        _last = now;
        var m = Motion.Shared.Sample();
        _glow.Color = c.Palette.PrimaryColor;
        double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        double t = TimeSource?.Invoke() ?? c.LyricsTime;

        string? text = null;
        double progress = 0;
        int idx = -1;
        if (lyrics != null && lyrics.IsSynced && (c.TimingKnown || LyricsOverride != null))
        {
            idx = lyrics.IndexAt(t) ?? -1;
            if (idx >= 0)
            {
                text = lyrics.Lines[idx].Text;
                double start = lyrics.Lines[idx].Time;
                double end = idx + 1 < lyrics.Lines.Count ? lyrics.Lines[idx + 1].Time : start + 4;
                progress = Math.Clamp((t - start) / Math.Max(0.3, Math.Min(end - start, 8) * 0.9), 0, 1);
            }
        }
        if (idx != _lineIdx)
        {
            _prevIdx = _lineIdx;
            _prevStartClock = _lineStartClock;
            _lineIdx = idx;
            _lineStartClock = now;
        }
        if (text == null) return;
        double age = now - _lineStartClock;
        double baseSize = Math.Clamp(Math.Min(w, h * 1.6) / 11, 18, 120) * AppSettings.Shared.StageLyricsScale * _fontScale;
        double margin = Math.Max(16, Math.Min(w, h) * 0.06);
        double maxW = w - margin * 2, maxH = h - margin * 2;
        var dim = new SolidColorBrush(Color.FromArgb(120, 255, 255, 255));
        var lit = Brushes.White;

        switch (style)
        {
            case StageLyricsStyle.Classic:
            {
                var L = Fit(text, baseSize * 0.8, maxW, maxH * 0.4, dpi);
                double y0 = h - margin - L.Height - h * 0.06;
                double fade = Ease(age / 0.35);
                dc.PushOpacity(fade);
                DrawRows(dc, L, w / 2, y0, progress, lit, dim, dpi, null);
                dc.Pop();
                break;
            }
            case StageLyricsStyle.Scatter:
            {
                var L = Fit(text, baseSize * 0.95, maxW * 0.72, maxH * 0.55, dpi);
                double hx = Hash(idx * 1.37), hy = Hash(idx * 2.11 + 4);
                double cx = margin + L.Width / 2 + (maxW - L.Width) * hx;
                double cy = margin + (maxH - L.Height) * hy;
                double tilt = (Hash(idx * 3.3) - 0.5) * 14;
                double s = 0.85 + 0.15 * Ease(age / 0.5) + m.Kick * 0.01;
                dc.PushOpacity(Ease(age / 0.3));
                dc.PushTransform(new RotateTransform(tilt, cx, cy + L.Height / 2));
                dc.PushTransform(new ScaleTransform(s, s, cx, cy + L.Height / 2));
                DrawRows(dc, L, cx, cy, progress, lit, dim, dpi, null);
                dc.Pop(); dc.Pop(); dc.Pop();
                break;
            }
            case StageLyricsStyle.Pop:
            {
                var L = Fit(text, baseSize * 1.05, maxW, maxH * 0.7, dpi);
                double y0 = (h - L.Height) / 2;
                DrawRows(dc, L, w / 2, y0, progress, lit, dim, dpi, (word, x, y, sung) =>
                {
                    // Each word bursts in big as it's sung, then settles.
                    double wStart = word.Index / (double)L.WordCount;
                    double local = (progress - wStart) * L.WordCount;
                    if (local < -0.02) return (0.0, 1.0);
                    double pop = local < 0.25 ? 1 + 0.35 * Math.Sin(Math.Clamp(local / 0.25, 0, 1) * Math.PI) : 1;
                    return (Math.Clamp(local * 6 + 0.15, 0, 1), pop);
                });
                break;
            }
            case StageLyricsStyle.Depth:
            {
                // The previous line flies past the viewer while the new one arrives from the distance.
                if (_prevIdx >= 0 && lyrics != null && _prevIdx < lyrics.Lines.Count)
                {
                    double pa = now - _lineStartClock;
                    if (pa < 0.6)
                    {
                        var P = Fit(lyrics.Lines[_prevIdx].Text, baseSize, maxW, maxH * 0.6, dpi);
                        double ps = 1 + Ease(pa / 0.6) * 0.8;
                        dc.PushOpacity(1 - Ease(pa / 0.5));
                        dc.PushTransform(new ScaleTransform(ps, ps, w / 2, h / 2));
                        DrawRows(dc, P, w / 2, (h - P.Height) / 2, 1, lit, dim, dpi, null);
                        dc.Pop(); dc.Pop();
                    }
                }
                var L = Fit(text, baseSize, maxW, maxH * 0.6, dpi);
                double e = Ease(age / 0.7);
                double s = 0.45 + 0.55 * e + m.Kick * 0.012;
                dc.PushOpacity(Math.Clamp(e * 1.3, 0, 1));
                dc.PushTransform(new ScaleTransform(s, s, w / 2, h / 2));
                DrawRows(dc, L, w / 2, (h - L.Height) / 2, progress, lit, dim, dpi, null);
                dc.Pop(); dc.Pop();
                break;
            }
            case StageLyricsStyle.Float:
            {
                var L = Fit(text, baseSize * 0.9, maxW * 0.9, maxH * 0.6, dpi);
                double y0 = (h - L.Height) / 2;
                DrawRows(dc, L, w / 2, y0, progress, lit, dim, dpi, (word, x, y, sung) =>
                {
                    double arrive = Ease((age - word.Index * 0.06) / 0.6);
                    return (arrive, 1.0);
                }, (word) =>
                {
                    double ph = word.Index * 1.7 + idx;
                    double amp = Math.Min(w, h) * 0.012;
                    double arrive = Ease((age - word.Index * 0.06) / 0.6);
                    return new Vector(Math.Sin(now * 0.7 + ph) * amp, Math.Cos(now * 0.55 + ph * 1.3) * amp + (1 - arrive) * baseSize * 0.6);
                });
                break;
            }
            default: // Wave: a calm stack with a rolling swell of light through each word as it's sung.
            {
                var L = Fit(text, baseSize * 0.85, maxW, maxH * 0.45, dpi);
                double y0 = (h - L.Height) / 2;
                if (lyrics != null && idx > 0)
                {
                    var P = Fit(lyrics.Lines[idx - 1].Text, baseSize * 0.5, maxW, maxH * 0.2, dpi);
                    dc.PushOpacity(0.35);
                    DrawRows(dc, P, w / 2, y0 - P.Height - baseSize * 0.4, 1, dim, dim, dpi, null);
                    dc.Pop();
                }
                if (lyrics != null && idx + 1 < lyrics.Lines.Count)
                {
                    var N = Fit(lyrics.Lines[idx + 1].Text, baseSize * 0.5, maxW, maxH * 0.2, dpi);
                    dc.PushOpacity(0.35);
                    DrawRows(dc, N, w / 2, y0 + L.Height + baseSize * 0.4, 0, dim, dim, dpi, null);
                    dc.Pop();
                }
                dc.PushOpacity(Ease(age / 0.4));
                DrawRows(dc, L, w / 2, y0, progress, lit, dim, dpi, (word, x, y, sung) =>
                {
                    double wc = (word.Index + 0.5) / L.WordCount;
                    double d = (progress - wc) * L.WordCount;
                    double swell = Math.Exp(-d * d * 1.2);
                    return (1.0, 1 + swell * 0.12);
                }, (word) =>
                {
                    double wc = (word.Index + 0.5) / L.WordCount;
                    double d = (progress - wc) * L.WordCount;
                    return new Vector(0, -Math.Exp(-d * d * 1.2) * baseSize * 0.12);
                });
                dc.Pop();
                break;
            }
        }
    }

    /// <summary>Draws wrapped rows centred on <paramref name="cx"/>. Words already sung are lit.</summary>
    private void DrawRows(DrawingContext dc, Layout L, double cx, double top, double progress, Brush lit, Brush dim, double dpi,
        Func<Word, double, double, bool, (double opacity, double scale)>? perWord, Func<Word, Vector>? offset = null)
    {
        double space = L.Size * 0.28;
        double y = top;
        foreach (var row in L.Rows)
        {
            double rowW = row.Sum(r => r.Width) + space * Math.Max(0, row.Count - 1);
            double x = cx - rowW / 2;
            foreach (var word in row)
            {
                bool sung = L.WordCount == 0 || (word.Index + 0.5) / L.WordCount <= progress + 0.02;
                var ft = Ft(word.Text, L.Size, sung ? lit : dim, dpi);
                double op = 1, sc = 1;
                if (perWord != null) (op, sc) = perWord(word, x, y, sung);
                var off = offset?.Invoke(word) ?? new Vector();
                if (op <= 0.001) { x += word.Width + space; continue; }
                bool pushed = false;
                if (op < 1) { dc.PushOpacity(op); }
                if (Math.Abs(sc - 1) > 0.001) { dc.PushTransform(new ScaleTransform(sc, sc, x + word.Width / 2 + off.X, y + L.LineHeight / 2 + off.Y)); pushed = true; }
                dc.DrawText(ft, new Point(x + off.X, y + off.Y));
                if (pushed) dc.Pop();
                if (op < 1) dc.Pop();
                x += word.Width + space;
            }
            y += L.LineHeight;
        }
    }
}
