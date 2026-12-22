using System.Globalization;
using System.Windows;
using System.Windows.Media;
using Aura.Core;
using Aura.Lyrics;

namespace Aura.UI;

/// <summary>A lyric line as wrapped text with each word lit as it's sung: dim, then a soft-edged wipe across its letters
/// (1.6 letters wide), then white. Redraws only when the light changes.</summary>
public sealed class LitText : FrameworkElement
{
    private const double Soft = 1.6;
    private static readonly Brush[] Whites = Enumerable.Range(0, 256).Select(a => { var b = new SolidColorBrush(Color.FromArgb((byte)a, 255, 255, 255)); b.Freeze(); return (Brush)b; }).ToArray();
    /// <summary>White at an opacity, without allocating.</summary>
    public static Brush White(double opacity) => Whites[(int)Math.Round(Math.Clamp(opacity, 0, 1) * 255)];

    private sealed class Word
    {
        public string Text = "";
        public FormattedText Shape = null!;
        public double X, Y, Lit = 1;
    }

    private readonly List<Word> _words = new();
    private double _dim = 0.36, _laidFor = -1;
    private Size _size;
    private FontFamily _family = Ui.UiFont;
    private FontWeight _weight = FontWeights.Bold;
    private double _fontSize = 30, _lineHeight = 1.12;
    private bool _centered;
    private int _maxRows = int.MaxValue;

    /// <param name="maxRows">Shrinks the type (to 40% at most) until the line fits in this many rows.</param>
    public void SetStyle(FontFamily family, FontWeight weight, double size, double lineHeight = 1.12, bool centered = false, int maxRows = int.MaxValue, double dim = 0.36)
    {
        (_family, _weight, _fontSize, _lineHeight, _centered, _maxRows, _dim) = (family, weight, size, lineHeight, centered, maxRows, dim);
        Relayout();
    }

    public void SetWords(IEnumerable<string> words, double lit = 1)
    {
        _words.Clear();
        foreach (var w in words) _words.Add(new Word { Text = w, Lit = lit });
        Relayout();
    }

    private void Relayout() { _laidFor = -1; InvalidateMeasure(); InvalidateVisual(); }

    /// <summary>Everything at one brightness (1 = plain white).</summary>
    public void LightAll(double lit)
    {
        bool changed = false;
        foreach (var w in _words) if (w.Lit != lit) { w.Lit = lit; changed = true; }
        if (changed) InvalidateVisual();
    }

    public void Light(IReadOnlyList<LyricWord> live, double time)
    {
        bool changed = false;
        for (int i = 0; i < _words.Count && i < live.Count; i++)
        {
            double lit = LyricTimeline.Lit(live[i], time);
            if (Math.Abs(lit - _words[i].Lit) > 0.002 || (lit is 0 or 1 && lit != _words[i].Lit)) { _words[i].Lit = lit; changed = true; }
        }
        if (changed) InvalidateVisual();
    }

    /// <summary>The words of line i as they should be lit right now, for the song that's playing.</summary>
    public static IReadOnlyList<LyricWord> Live(LyricsData l, int i)
    {
        var c = NowPlayingCenter.Shared;
        return LyricTimeline.Shared.Words(l, i, AppSettings.Shared.LyricsTiming, c.LyricsTime, LyricSync.Shared.Offset(), c.LyricsKeyHash);
    }

    protected override Size MeasureOverride(Size available)
    {
        double max = double.IsInfinity(available.Width) ? 10000 : available.Width;
        if (_laidFor == max) return _size;
        _laidFor = max;
        double size = _fontSize;
        for (int attempt = 0; attempt < 8; attempt++)
        {
            if (Lay(size, max) <= _maxRows || size <= _fontSize * 0.4) break;
            size *= 0.88;
        }
        return _size;
    }

    private int Lay(double size, double max)
    {
        double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        var tf = new Typeface(_family, FontStyles.Normal, _weight, FontStretches.Normal);
        FormattedText Shape(string s) => new(s, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, tf, size, Brushes.White, dpi);
        double space = Shape(" ").WidthIncludingTrailingWhitespace, lh = size * _lineHeight + 2, x = 0, y = 0, widest = 0;
        int rows = 1, rowStart = 0;
        void EndRow(int end)
        {
            widest = Math.Max(widest, x);
            if (_centered) for (int k = rowStart; k < end; k++) _words[k].X -= x / 2;
            rowStart = end;
        }
        for (int i = 0; i < _words.Count; i++)
        {
            var w = _words[i];
            w.Shape = Shape(w.Text);
            double ww = w.Shape.WidthIncludingTrailingWhitespace;
            if (x > 0 && x + space + ww > max) { EndRow(i); x = 0; y += lh; rows++; }
            w.X = x > 0 ? x + space : 0;
            w.Y = y + (lh - w.Shape.Height) / 2;
            x = w.X + ww;
        }
        EndRow(_words.Count);
        if (_centered) foreach (var w in _words) w.X += widest / 2;
        _size = new Size(Math.Min(widest, max), rows * lh);
        return rows;
    }

    protected override void OnRender(DrawingContext dc)
    {
        foreach (var w in _words)
        {
            if (w.Shape == null) continue;
            if (w.Lit is <= 0.001 or >= 0.999)
            {
                w.Shape.SetForegroundBrush(White(w.Lit >= 0.999 ? 1 : _dim));
                dc.DrawText(w.Shape, new Point(w.X, w.Y));
                continue;
            }
            double width = Math.Max(1, w.Shape.WidthIncludingTrailingWhitespace), n = w.Text.Length, front = w.Lit * (n + Soft);
            var wipe = new LinearGradientBrush
            {
                MappingMode = BrushMappingMode.Absolute,
                StartPoint = new Point((front - Soft) / n * width, 0), EndPoint = new Point(front / n * width, 0),
            };
            wipe.GradientStops.Add(new GradientStop(Colors.White, 0));
            wipe.GradientStops.Add(new GradientStop(Color.FromArgb((byte)(_dim * 255), 255, 255, 255), 1));
            wipe.Freeze();
            w.Shape.SetForegroundBrush(wipe);
            dc.PushTransform(new TranslateTransform(w.X, w.Y));   // the wipe is in the word's own coordinates
            dc.DrawText(w.Shape, new Point());
            dc.Pop();
        }
    }
}
