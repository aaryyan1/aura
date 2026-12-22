using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Effects;
using Aura.Audio;
using Aura.Core;
using Aura.Lyrics;

namespace Aura.UI;

/// <summary>Keeps the outgoing song's lyrics for a moment so the visualizer can fade them out as the next song's arrive.</summary>
public sealed class StageLyricsFade
{
    public static StageLyricsFade Shared { get; } = new();
    public LyricsData? Current { get; private set; }
    public LyricsData? Previous { get; private set; }
    /// <summary>Song time of <see cref="Previous"/> when it left, and the clock time that happened.</summary>
    public double PreviousTime { get; private set; }
    public double LeftAt { get; private set; } = -100;
    private double _arrivedAt = -100, _lastTime;

    public void Update(LyricsData? l, double time, double now)
    {
        if (!ReferenceEquals(l, Current))
        {
            // The gap while the next song's lyrics load must not bring the old ones back, so leaving and arriving are timed apart.
            if (Current != null) { Previous = Current; PreviousTime = _lastTime; LeftAt = now; }
            if (l != null) _arrivedAt = now;
            Current = l;
        }
        _lastTime = time;
    }

    private static double Smooth(double x) { x = Math.Clamp(x / 0.8, 0, 1); return x * x * (3 - 2 * x); }
    public double In(double now) => Smooth(now - _arrivedAt);
    public double Out(double now) => 1 - Smooth(now - LeftAt);
}

/// <summary>
/// Lyrics drawn over the visualizer in 6 animated styles and 11 fonts, with words lighting as they're sung (port of
/// KineticPainter in StageLyrics.swift). Every style wraps and then shrinks its text to fit, so nothing overflows.
/// </summary>
public sealed class StageLyricsView : FrameworkElement
{
    private readonly DropShadowEffect _glow = new() { BlurRadius = 22, ShadowDepth = 0, Opacity = 0.6 };
    private bool _hooked;
    private Typeface? _typeface;
    private LyricsFont _font = (LyricsFont)(-1);
    private double _fontScale = 1, _dpi = 1;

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

    private bool _blank;
    private void OnFrame(object? s, EventArgs e)
    {
        bool nothing = AppSettings.Shared.StageLyricsStyle == StageLyricsStyle.Off;
        if (nothing && _blank) return;
        _blank = nothing;
        InvalidateVisual();
    }

    // ---------- Shaped words, kept between frames: shaping text is the expensive part ----------

    private readonly Dictionary<(string, int), FormattedText> _shapes = new();

    private void PickFont()
    {
        var f = AppSettings.Shared.LyricsFont;
        double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        if (f == _font && _typeface != null && dpi == _dpi) return;
        _font = f; _dpi = dpi;
        var (fam, weight, scale) = f.Face();
        _typeface = new Typeface(fam, FontStyles.Normal, weight, FontStretches.Normal);
        _fontScale = scale;
        _shapes.Clear();
    }

    private FormattedText Shape(string s, double size)
    {
        var key = (s, (int)(size * 4));
        if (_shapes.TryGetValue(key, out var ft)) return ft;
        if (_shapes.Count > 1500) _shapes.Clear();
        return _shapes[key] = new FormattedText(s, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, _typeface!, Math.Max(1, key.Item2 / 4.0 * _fontScale), Brushes.White, _dpi);
    }

    // ---------- Layout ----------

    /// <summary>A word and where its centre sits relative to the block's centre.</summary>
    private readonly record struct Placed(FormattedText Text, double W, double X, double Y, LyricWord Word);
    private readonly record struct Block(List<Placed> Words, double Width, double Height, double FontSize);

    /// <summary>Lays a line out in centred rows inside maxW × maxH, shrinking the type until it fits.</summary>
    private Block Fit(IReadOnlyList<LyricWord> words, double size, double maxW, double maxH)
    {
        Block b = default;
        for (int i = 0; i < 4; i++)
        {
            b = LayOnce(words, size, maxW);
            double fit = Math.Min(1, Math.Min(maxW / Math.Max(1, b.Width), maxH / Math.Max(1, b.Height)));
            if (fit >= 0.995 || size < 9) break;
            size = Math.Max(8, size * fit * 0.97);
        }
        return b;
    }

    private Block LayOnce(IReadOnlyList<LyricWord> words, double size, double maxW)
    {
        var probe = Shape("M", size);
        double space = probe.Width * 0.32, lh = probe.Height * 1.08;
        var placed = new List<Placed>(words.Count);
        var rowOf = new List<int>(words.Count);
        var rowW = new List<double> { 0 };
        foreach (var w in words)
        {
            var t = Shape(w.Text, size);
            double ww = t.WidthIncludingTrailingWhitespace;
            if (rowW[^1] > 0 && rowW[^1] + space + ww > maxW) rowW.Add(0);
            double x = rowW[^1] == 0 ? 0 : rowW[^1] + space;
            rowW[^1] = x + ww;
            rowOf.Add(rowW.Count - 1);
            placed.Add(new Placed(t, ww, x, 0, w));
        }
        double h = rowW.Count * lh;
        for (int i = 0; i < placed.Count; i++)
            placed[i] = placed[i] with { X = placed[i].X - rowW[rowOf[i]] / 2 + placed[i].W / 2, Y = rowOf[i] * lh - h / 2 + lh / 2 };
        return new Block(placed, rowW.Max(), h, size);
    }

    // ---------- Motion helpers ----------

    private static double Smooth(double x) { x = Math.Clamp(x, 0, 1); return x * x * (3 - 2 * x); }
    private static double EaseOut(double x) { x = Math.Clamp(x, 0, 1); return 1 - Math.Pow(1 - x, 3); }
    /// <summary>A damped spring from 0 to 1: overshoots once, then settles.</summary>
    private static double SpringIn(double x) => x <= 0 ? 0 : 1 - Math.Exp(-7 * x) * Math.Cos(10 * x);
    /// <summary>Smooth pseudo-random wander in roughly -1…1.</summary>
    private static double Wander(double t, double seed) => Math.Sin(t * (0.31 + seed * 0.2) + seed * 11) * 0.6 + Math.Sin(t * (0.53 + seed * 0.17) + seed * 5) * 0.4;
    private static double Hash(int n, int salt)
    {
        unchecked
        {
            ulong h = (ulong)(n * 73856093L ^ salt * 19349663L);
            h ^= h >> 33; h *= 0xff51afd7ed558ccd; h ^= h >> 33; h *= 0xc4ceb9fe1a85ec53; h ^= h >> 33;
            return h % 10_000 / 10_000.0;
        }
    }

    // ---------- Drawing ----------

    private double _fade;   // overall opacity, for song changes

    private void Paint(DrawingContext dc, in Placed p, double x, double y, double scale, double angle, double opacity, double lit)
    {
        double o = Math.Min(1, opacity) * (0.42 + 0.58 * lit) * _fade;
        if (o <= 0.004 || scale <= 0.01) return;
        p.Text.SetForegroundBrush(LitText.White(o));
        var m = Matrix.Identity;
        m.Translate(-p.W / 2, -p.Text.Height / 2);
        if (scale != 1) m.Scale(scale, scale);
        if (angle != 0) m.Rotate(angle * 180 / Math.PI);
        m.Translate(x, y);
        dc.PushTransform(new MatrixTransform(m));
        dc.DrawText(p.Text, new Point());
        dc.Pop();
    }

    protected override void OnRender(DrawingContext dc)
    {
        var style = AppSettings.Shared.StageLyricsStyle;
        var c = NowPlayingCenter.Shared;
        double w = ActualWidth, h = ActualHeight, now = Clock.Now, time = c.LyricsTime;
        var fade = StageLyricsFade.Shared;
        fade.Update(c.Lyrics?.IsSynced == true && c.TimingKnown ? c.Lyrics : null, time, now);
        if (style == StageLyricsStyle.Off || w < 40 || h < 40) return;
        PickFont();
        double size = Math.Max(12, Math.Min(w, h * 1.6) * 0.05 * AppSettings.Shared.StageLyricsScale);
        if (_glow.Color != c.Palette.PrimaryColor) _glow.Color = c.Palette.PrimaryColor;
        double blur = Math.Round(Math.Max(16, size * 0.64));
        if (_glow.BlurRadius != blur) _glow.BlurRadius = blur;
        double kick = Motion.Shared.Sample().Kick;
        // The previous song's lyrics carry on drifting out while the new ones arrive.
        _fade = fade.Out(now);
        if (_fade > 0.003 && fade.Previous is { } old) Draw(dc, style, old, fade.PreviousTime + (now - fade.LeftAt), now, kick, size, w, h, 0, null);
        _fade = fade.In(now);
        if (_fade > 0.003 && fade.Current is { } cur) Draw(dc, style, cur, time, now, kick, size, w, h, LyricSync.Shared.Offset(), c.LyricsKeyHash);
    }

    private void Draw(DrawingContext dc, StageLyricsStyle style, LyricsData lyrics, double time, double wall, double kick, double size, double w, double h, double offset, long? key)
    {
        var lines = lyrics.Lines;
        if (lyrics.IndexAt(time) is not int cur) return;
        double margin = Math.Max(16, w * 0.04);
        var timing = AppSettings.Shared.LyricsTiming;
        IReadOnlyList<LyricWord> Words(int li) => LyricTimeline.Shared.Words(lyrics, li, timing, time, offset, key);
        double Lit(in Placed p) => LyricTimeline.Lit(p.Word, time);
        double EndTime(int li, IReadOnlyList<LyricWord> ws) => li + 1 < lines.Count ? lines[li + 1].Time : (ws.Count > 0 ? ws[^1].End : lines[li].Time) + 2;
        double curEnd = cur + 1 < lines.Count ? lines[cur + 1].Time : lines[cur].Time + 4;
        int from = Math.Max(0, cur - 1);

        switch (style)
        {
            case StageLyricsStyle.Classic:
            {
                // The current line low on the screen, with the next one smaller beneath it.
                double fs = AppSettings.Shared.FloatingLyricsSize, box = Math.Min(170, h * 0.3);
                double cy = h - Math.Min(150, h * 0.2) - box / 2, arrive = Smooth((time - lines[cur].Time) / 0.4);
                var b = Fit(Words(cur), fs, w - margin * 2, box * 0.62);
                var next = cur + 1 < lines.Count ? Fit(LyricTimeline.Shared.EstimatedWords(lyrics, cur + 1), fs * 0.58, w - margin * 2, box * 0.34) : default;
                double top = cy - (b.Height + 8 + next.Height) / 2;
                foreach (var p in b.Words) Paint(dc, p, w / 2 + p.X, top + b.Height / 2 + p.Y, 1, 0, arrive, Lit(p));
                if (next.Words != null)
                    foreach (var p in next.Words) Paint(dc, p, w / 2 + p.X, top + b.Height + 8 + next.Height / 2 + p.Y, 1, 0, arrive, 0.14);
                break;
            }
            case StageLyricsStyle.Scatter:
                // Each line lands at its own spot with its own tilt and size; words appear as they are sung.
                for (int li = from; li <= cur; li++)
                {
                    var ws = Words(li);
                    if (ws.Count == 0) continue;
                    var b = Fit(ws, size * (0.85 + 0.55 * Hash(li, 3)), w * 0.42, h * 0.3);
                    // Keep the whole (tilted) block on screen.
                    double hw = b.Width / 2 + b.FontSize * 0.4, hh = b.Height / 2 + b.FontSize * 0.6;
                    double ax = Math.Min(Math.Max(w * ((li % 2 == 0 ? 0.3 : 0.7) + (Hash(li, 1) - 0.5) * 0.12), margin + hw), w - margin - hw);
                    double ay = Math.Min(Math.Max(h * (li / 2 % 2 == 0 ? 0.34 : 0.6) + (Hash(li, 2) - 0.5) * h * 0.08, margin + hh), h - margin - hh);
                    double tilt = (Hash(li, 4) - 0.5) * 0.28, exit = Smooth((time - EndTime(li, ws) + 0.2) / 0.6), dir = Hash(li, 5) * 6.283;
                    foreach (var p in b.Words)
                    {
                        double a = EaseOut((time - p.Word.Start + 0.08) / 0.5), lit = Lit(p);
                        double rx = p.X * Math.Cos(tilt) - p.Y * Math.Sin(tilt), ry = p.X * Math.Sin(tilt) + p.Y * Math.Cos(tilt);
                        Paint(dc, p, ax + rx + Math.Cos(dir) * 60 * exit, ay + ry + (1 - a) * b.FontSize * 0.6 + Math.Sin(dir) * 60 * exit,
                            (0.82 + 0.18 * a) * (1 + 0.16 * kick * lit * (1 - lit)), tilt, a * (1 - exit), lit);
                    }
                }
                break;
            case StageLyricsStyle.Pop:
                // Words burst in at their moment with a springy overshoot; the line then rises away.
                for (int li = from; li <= Math.Min(lines.Count - 1, cur + 1); li++)
                {
                    var ws = Words(li);
                    if (ws.Count == 0) continue;
                    var b = Fit(ws, size * 1.35, w * 0.8, h * 0.4);
                    bool preview = li > cur;
                    double exit = Smooth((time - EndTime(li, ws) + 0.15) / 0.5), pv = preview ? 1 : 0;
                    double cy = h * 0.5 - exit * h * 0.32 + pv * h * 0.28, ls = 1 - 0.4 * exit - 0.55 * pv;
                    foreach (var p in b.Words)
                    {
                        double since = time - p.Word.Start, active = since >= 0 && time < p.Word.End + 0.15 ? 1 : 0;
                        double s = ls * (preview ? 1 : SpringIn(since / 0.55)) * (1 + 0.08 * active * Smooth(since / 0.2) + 0.04 * kick * active);
                        Paint(dc, p, w / 2 + p.X * ls, cy + p.Y * ls, s, 0, (preview ? 0.5 : Math.Min(1, since / 0.12)) * (1 - exit), preview ? 0.3 : Lit(p));
                    }
                }
                break;
            case StageLyricsStyle.Depth:
            {
                // Lines come toward you out of the distance and fly past the camera when they end.
                double prog = cur + Smooth((time - (curEnd - 0.35)) / 0.45), focal = w * 0.5;
                double swayX = Wander(wall * 0.25, 0.3) * 0.12, swayY = Wander(wall * 0.2, 0.7) * 0.06;
                for (int li = Math.Min(lines.Count - 1, cur + 3); li >= from; li--)
                {
                    double z = 1 + (li - prog) * 1.7;
                    if (z <= 0.25) continue;
                    var ws = Words(li);
                    if (ws.Count == 0) continue;
                    var b = Fit(ws, size * 1.1, w * 0.72, h * 0.28);
                    double depth = z < 1 ? Smooth((z - 0.45) / 0.55) : 1 - Smooth((z - 3) / 3), near = 1 - Smooth(Math.Abs(z - 1) / 1.5);
                    foreach (var p in b.Words)
                    {
                        double wx = p.X + swayX * (z - 1) * focal, wy = p.Y + h * 0.34 + swayY * (z - 1) * focal;
                        Paint(dc, p, w / 2 + wx / z, h * 0.3 + wy / z, 1 / z, 0, depth * (0.45 + 0.55 * near), li < cur ? 1 : li == cur ? Lit(p) : 0);
                    }
                }
                break;
            }
            case StageLyricsStyle.Float:
                // Words drift in from all around, wander gently while sung, then scatter outward.
                for (int li = from; li <= cur; li++)
                {
                    var ws = Words(li);
                    if (ws.Count == 0) continue;
                    var b = Fit(ws, size * 1.15, w * 0.56, h * 0.34);
                    double exit = Smooth((time - EndTime(li, ws) + 0.2) / 0.7);
                    for (int wi = 0; wi < b.Words.Count; wi++)
                    {
                        var p = b.Words[wi];
                        double seed = Hash(li * 31 + wi, 7), ang = seed * 6.283, inA = EaseOut((time - p.Word.Start + 0.25) / 1.0), lit = Lit(p);
                        double away = (1 - inA) * w * 0.25 + exit * w * 0.3;
                        Paint(dc, p, w / 2 + p.X * 1.15 + Math.Cos(ang) * away + Wander(wall, seed) * b.FontSize * 0.45,
                            h / 2 + p.Y * 1.25 + Math.Sin(ang) * away + Wander(wall + 40, seed) * b.FontSize * 0.3,
                            0.9 + 0.1 * inA + 0.05 * lit * (1 - exit), Wander(wall * 0.7, seed + 3) * 0.12, inA * (1 - exit), lit);
                    }
                }
                break;
            default:
            {
                // Wave: lines scroll up in a calm stack; a swell of light rolls through the words exactly as they are sung.
                double prog = cur + Smooth((time - (curEnd - 0.3)) / 0.5), spacing = Math.Min(size * 3.4, h * 0.26);
                for (int li = from; li <= Math.Min(lines.Count - 1, cur + 2); li++)
                {
                    double d = li - prog, ad = Math.Abs(d);
                    double lineOpacity = d < 0 ? 1 - Smooth(-d / 0.8) : 1 - 0.6 * Smooth(ad) - 0.4 * Smooth(ad - 1);
                    if (lineOpacity <= 0.01) continue;
                    var ws = Words(li);
                    if (ws.Count == 0) continue;
                    var b = Fit(ws, size * 1.15, w * 0.84, spacing * 0.78);
                    double cy = h * 0.5 + d * spacing, ls = 1 - 0.14 * Math.Min(1, ad), crestX = double.NaN, crestY = 0;
                    int k = li == cur ? b.Words.FindLastIndex(p => time >= p.Word.Start) : -1;
                    if (k >= 0 && (time < b.Words[k].Word.End + 0.6 || k + 1 < b.Words.Count))
                    {
                        var p = b.Words[k];
                        crestX = p.X - p.W / 2 + p.W * Lit(p);
                        crestY = p.Y;
                    }
                    foreach (var p in b.Words)
                    {
                        double swell = 0;
                        if (!double.IsNaN(crestX) && Math.Abs(crestY - p.Y) < 1) { double dx = (p.X - crestX) / (b.FontSize * 2.1); swell = Math.Exp(-dx * dx); }
                        double lit = li < cur ? 1 : li == cur ? Lit(p) : 0, ripple = Math.Sin(p.X * 0.02 - wall * 1.1) * b.FontSize * 0.045;
                        Paint(dc, p, w / 2 + p.X * ls, cy + p.Y * ls - swell * b.FontSize * 0.33 + ripple, ls * (1 + 0.035 * swell + 0.02 * kick * swell), 0,
                            lineOpacity * (li > cur ? 0.75 : 1), Math.Max(lit, swell * 0.8));
                    }
                }
                break;
            }
        }
    }
}
