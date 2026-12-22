using System.Numerics;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Aura.Visuals;

public readonly record struct Palette(Vector4 Primary, Vector4 Secondary, Vector4 Accent)
{
    public static readonly Palette Default = new(new(0.54f, 0.36f, 1.0f, 1), new(0.13f, 0.83f, 0.99f, 1), new(1.0f, 0.31f, 0.64f, 1));

    public static Color ToColor(Vector4 v) => Color.FromRgb((byte)Math.Clamp(v.X * 255, 0, 255), (byte)Math.Clamp(v.Y * 255, 0, 255), (byte)Math.Clamp(v.Z * 255, 0, 255));
    public Color PrimaryColor => ToColor(Primary);
    public Color SecondaryColor => ToColor(Secondary);
    public Color AccentColor => ToColor(Accent);

    public static Vector4 FromColor(Color c) => new(c.R / 255f, c.G / 255f, c.B / 255f, 1);
}

/// <summary>Picks three colours that match the album art with a small k-means over a 32×32 downscale (port of Palette.swift).</summary>
public static class PaletteExtractor
{
    public static Palette Extract(BitmapSource image)
    {
        try
        {
            const int side = 32;
            var scaled = new TransformedBitmap(image, new ScaleTransform(side / (double)image.PixelWidth, side / (double)image.PixelHeight));
            var conv = new FormatConvertedBitmap(scaled, PixelFormats.Bgra32, null, 0);
            int w = conv.PixelWidth, h = conv.PixelHeight;
            var px = new byte[w * h * 4];
            conv.CopyPixels(px, w * 4, 0);
            return Extract(px, w * h);
        }
        catch { return Palette.Default; }
    }

    /// <summary>bgra: BGRA bytes for <paramref name="count"/> pixels.</summary>
    public static Palette Extract(byte[] bgra, int count)
    {
        var points = new Vector3[count];
        for (int i = 0; i < count; i++)
            points[i] = new Vector3(bgra[i * 4 + 2], bgra[i * 4 + 1], bgra[i * 4]) / 255f;
        if (count == 0) return Palette.Default;

        const int k = 6;
        var centers = Enumerable.Range(0, k).Select(c => points[(c * count) / k + count / (2 * k)]).ToArray();
        var assign = new int[count];
        for (int iter = 0; iter < 10; iter++)
        {
            for (int i = 0; i < count; i++)
            {
                int best = 0; float bd = float.MaxValue;
                for (int c = 0; c < k; c++)
                {
                    float d = Vector3.DistanceSquared(points[i], centers[c]);
                    if (d < bd) { bd = d; best = c; }
                }
                assign[i] = best;
            }
            var sums = new Vector3[k];
            var cnt = new float[k];
            for (int i = 0; i < count; i++) { sums[assign[i]] += points[i]; cnt[assign[i]]++; }
            for (int c = 0; c < k; c++) if (cnt[c] > 0) centers[c] = sums[c] / cnt[c];
        }
        var counts = new float[k];
        foreach (var a in assign) counts[a]++;

        var cands = new List<(Vector3 rgb, float h, float s, float b, float share, float score)>();
        for (int c = 0; c < k; c++)
        {
            if (counts[c] <= 0) continue;
            var (hh, ss, bb) = Hsb(centers[c]);
            float share = counts[c] / count;
            // Mostly "how much of the cover is this colour", with a mild preference for colour over grey/black.
            // (A strong preference for saturation let a tiny orange speck beat a cover that is all sand.)
            cands.Add((centers[c], hh, ss, bb, share, share * (0.55f + ss * 0.6f) * (0.25f + bb)));
        }
        cands.Sort((x, y) => y.score.CompareTo(x.score));
        if (cands.Count == 0) return Palette.Default;
        var first = cands[0];

        static float HueDist(float a, float b) { var d = MathF.Abs(a - b); return MathF.Min(d, 1 - d); }
        var picked = new List<(Vector3 rgb, float h, float s, float b, float share, float score)> { first };
        foreach (var c in cands.Skip(1))
        {
            if (picked.Count >= 3) break;
            if (c.share <= 0.09f) continue;
            if (picked.All(p => HueDist(p.h, c.h) > 0.06f || MathF.Abs(p.b - c.b) > 0.3f || MathF.Abs(p.s - c.s) > 0.25f)) picked.Add(c);
        }
        while (picked.Count < 3)
        {
            // Nearly one colour: use lighter and deeper shades of it rather than inventing new hues.
            var c = first;
            if (picked.Count == 1) { c.b = MathF.Min(1, c.b * 1.25f + 0.1f); c.s *= 0.8f; }
            else { c.h = (first.h + 0.03f) % 1; c.s = MathF.Min(1, c.s * 1.15f); }
            picked.Add(c);
        }
        // Faithful, but bright enough to glow: keep each colour's hue and roughly its saturation, only lifting
        // dark colours. Muted covers stay muted (sand stays sand, not orange); vivid covers stay vivid.
        var vivid = picked.Select(c =>
        {
            float s = c.s < 0.08f ? c.s : MathF.Min(1, c.s * 1.12f + 0.02f);
            float b = MathF.Max(c.b, 0.72f);
            var rgb = RgbFrom(c.h, s, b);
            return new Vector4(rgb, 1);
        }).ToArray();
        return new Palette(vivid[0], vivid[1], vivid[2]);
    }

    public static (float h, float s, float b) Hsb(Vector3 c)
    {
        float mx = MathF.Max(c.X, MathF.Max(c.Y, c.Z)), mn = MathF.Min(c.X, MathF.Min(c.Y, c.Z)), d = mx - mn;
        float h = 0;
        if (d > 0)
        {
            if (mx == c.X) h = ((c.Y - c.Z) / d) % 6;
            else if (mx == c.Y) h = (c.Z - c.X) / d + 2;
            else h = (c.X - c.Y) / d + 4;
            h /= 6;
            if (h < 0) h += 1;
        }
        return (h, mx == 0 ? 0 : d / mx, mx);
    }

    public static Vector3 RgbFrom(float h, float s, float v)
    {
        h = (h % 1 + 1) % 1 * 6;
        int i = (int)MathF.Floor(h);
        float f = h - i, p = v * (1 - s), q = v * (1 - s * f), t = v * (1 - s * (1 - f));
        return (i % 6) switch
        {
            0 => new(v, t, p),
            1 => new(q, v, p),
            2 => new(p, v, t),
            3 => new(p, q, v),
            4 => new(t, p, v),
            _ => new(v, p, q),
        };
    }
}
