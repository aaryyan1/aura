using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;

namespace Aura.UI;

/// <summary>
/// Remembers the outgoing cover so every view can cross-fade between songs on the same clock (port of ArtFade in
/// Effects.swift). Driven by the frame clock, so it can't be skipped when a page opens or a track changes mid-fade.
/// </summary>
public sealed class ArtFade
{
    public static ArtFade Shared { get; } = new();
    public BitmapSource? Current { get; private set; }
    public BitmapSource? Previous { get; private set; }
    public double ChangedAt { get; private set; } = -100;
    private bool _seeded;

    /// <summary>Call with the cover being shown now; cheap when nothing changed. UI thread.</summary>
    public void Update(BitmapSource? img, double now)
    {
        if (ReferenceEquals(img, Current) && _seeded) return;
        if (!_seeded) { _seeded = true; Current = img; return; }
        Previous = Current;
        Current = img;
        ChangedAt = now;
    }

    /// <summary>0 → 1 (eased) over <paramref name="duration"/> seconds after the last change.</summary>
    public double Progress(double now, double duration)
    {
        double t = Math.Clamp((now - ChangedAt) / duration, 0, 1);
        return t * t * (3 - 2 * t);
    }

    /// <summary>
    /// A small blurred copy of <paramref name="art"/> (radius in pixels of the n×n result, drawn with some bleed so the
    /// rim stays bright). Fading to it is far cheaper than animating a live blur.
    /// </summary>
    public static BitmapSource Blurred(ImageSource art, int n, double radius)
    {
        int bleed = (int)Math.Ceiling(radius * 1.7);
        var img = new Image
        {
            Source = art, Width = n + 2 * bleed, Height = n + 2 * bleed, Margin = new Thickness(-bleed), Stretch = Stretch.UniformToFill,
            Effect = new BlurEffect { Radius = radius, KernelType = KernelType.Gaussian },
        };
        var host = new Grid { Width = n, Height = n, ClipToBounds = true, Background = Brushes.Black };
        host.Children.Add(img);
        host.Measure(new Size(n, n));
        host.Arrange(new Rect(0, 0, n, n));
        var rtb = new RenderTargetBitmap(n, n, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(host);
        rtb.Freeze();
        return rtb;
    }
}
