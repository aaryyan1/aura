using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Shapes;
using Aura.Audio;
using Aura.Core;

namespace Aura.UI;

/// <summary>Drag-to-seek progress bar with elapsed and remaining time.</summary>
public sealed class SeekBar : Grid
{
    private readonly Border _track = new() { Height = 6, CornerRadius = new CornerRadius(3), Background = new SolidColorBrush(Color.FromArgb(50, 255, 255, 255)) };
    private readonly Border _fill = new() { Height = 6, CornerRadius = new CornerRadius(3), HorizontalAlignment = HorizontalAlignment.Left };
    private readonly Ellipse _knob = new() { Width = 14, Height = 14, Fill = Brushes.White, HorizontalAlignment = HorizontalAlignment.Left, Opacity = 0 };
    private readonly TextBlock _elapsed = Ui.Text("0:00", 12, null, "TextDimBrush");
    private readonly TextBlock _remain = Ui.Text("", 12, null, "TextDimBrush");
    private bool _dragging;
    private double _dragFraction;

    public SeekBar()
    {
        RowDefinitions.Add(new RowDefinition { Height = new GridLength(18) });
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var bar = new Grid { Background = Brushes.Transparent, Cursor = Cursors.Hand };
        _fill.SetResourceReference(Border.BackgroundProperty, "AccentBrush");
        _track.VerticalAlignment = _fill.VerticalAlignment = _knob.VerticalAlignment = VerticalAlignment.Center;
        bar.Children.Add(_track);
        bar.Children.Add(_fill);
        bar.Children.Add(_knob);
        Children.Add(bar);
        _elapsed.FontFeatures();
        var times = new Grid();
        times.Children.Add(_elapsed);
        _remain.HorizontalAlignment = HorizontalAlignment.Right;
        times.Children.Add(_remain);
        SetRow(times, 1);
        Children.Add(times);

        bar.MouseEnter += (_, _) => _knob.Opacity = 1;
        bar.MouseLeave += (_, _) => { if (!_dragging) _knob.Opacity = 0; };
        bar.MouseLeftButtonDown += (_, e) => { _dragging = true; bar.CaptureMouse(); Drag(e.GetPosition(bar).X, bar.ActualWidth); };
        bar.MouseMove += (_, e) => { if (_dragging) Drag(e.GetPosition(bar).X, bar.ActualWidth); };
        bar.MouseLeftButtonUp += (_, _) =>
        {
            if (!_dragging) return;
            _dragging = false;
            bar.ReleaseMouseCapture();
            var t = NowPlayingCenter.Shared.Track;
            if (t != null && t.Duration > 0) NowPlayingCenter.Shared.Seek(_dragFraction * t.Duration);
        };
        // Check the parent: once hidden (no track yet) this element itself is never "visible" again.
        CompositionTarget.Rendering += (_, _) => { if (VisualTreeHelper.GetParent(this) is UIElement p && p.IsVisible) Update(); };
    }

    private void Drag(double x, double w) => _dragFraction = Math.Clamp(x / Math.Max(1, w), 0, 1);

    private void Update()
    {
        var c = NowPlayingCenter.Shared;
        var t = c.Track;
        bool show = t != null && c.TimingKnown && t.Duration > 0;
        Visibility = show ? Visibility.Visible : Visibility.Hidden;
        if (!show) return;
        double pos = _dragging ? _dragFraction * t!.Duration : c.Position;
        double f = Math.Clamp(pos / t!.Duration, 0, 1);
        double w = Math.Max(0, ActualWidth);
        _fill.Width = Math.Max(6, f * w);
        _knob.Margin = new Thickness(f * w - 7, 0, 0, 0);
        _elapsed.Text = Fmt.Time(pos);
        _remain.Text = "-" + Fmt.Time(t.Duration - pos);
    }
}

internal static class TextExt
{
    /// <summary>Tabular figures for times and percentages.</summary>
    public static void FontFeatures(this TextBlock t) => System.Windows.Documents.Typography.SetNumeralAlignment(t, FontNumeralAlignment.Tabular);
}

/// <summary>The Now Playing page: cover card, title, source badge, progress, transport, and lyrics.</summary>
public sealed class NowPlayingPage : Grid
{
    private readonly AlbumCard _card = new();
    private readonly TextBlock _title = Ui.Text("Nothing playing", 26, FontWeights.Bold);
    private readonly TextBlock _subtitle = Ui.Text("", 16, null, "TextDimBrush");
    private readonly Border _badge = new() { CornerRadius = new CornerRadius(14), Padding = new Thickness(12, 5, 14, 5), BorderThickness = new Thickness(1), HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 14, 0, 0) };
    private readonly TextBlock _badgeIcon = Ui.Icon("\uE8D6", 12);
    private readonly TextBlock _badgeText = Ui.Text("", 12.5, FontWeights.SemiBold);
    private readonly TextBlock _hint = Ui.Text("", 12, null, "TextFaintBrush");
    private readonly Button _playButton;
    private readonly DropShadowEffect _playGlow = new() { BlurRadius = 30, ShadowDepth = 0, Opacity = 0.7 };
    private readonly LyricsPanel _lyrics = new();
    private readonly Grid _left = new();
    private readonly StackPanel _info = new() { HorizontalAlignment = HorizontalAlignment.Stretch };

    public NowPlayingPage()
    {
        _title.HorizontalAlignment = _subtitle.HorizontalAlignment = HorizontalAlignment.Center;
        _title.FontFamily = Ui.DisplayFont;
        _info.Children.Add(_title);
        _subtitle.Margin = new Thickness(0, 4, 0, 0);
        _info.Children.Add(_subtitle);
        var badgeRow = new StackPanel { Orientation = Orientation.Horizontal };
        badgeRow.Children.Add(_badgeIcon);
        _badgeText.Margin = new Thickness(8, 0, 0, 0);
        badgeRow.Children.Add(_badgeText);
        _badge.Child = badgeRow;
        _badge.Background = new SolidColorBrush(Color.FromArgb(28, 255, 255, 255));
        _badge.BorderBrush = new SolidColorBrush(Color.FromArgb(40, 255, 255, 255));
        _info.Children.Add(_badge);
        _hint.HorizontalAlignment = HorizontalAlignment.Center;
        _hint.Margin = new Thickness(0, 6, 0, 0);
        _info.Children.Add(_hint);
        var seek = new SeekBar { Margin = new Thickness(40, 18, 40, 0), MaxWidth = 520 };
        _info.Children.Add(seek);

        var transport = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 12, 0, 0) };
        var prev = Ui.IconButton("\uE892", () => NowPlayingCenter.Shared.Previous(), "Previous", 26);
        var next = Ui.IconButton("\uE893", () => NowPlayingCenter.Shared.Next(), "Next", 26);
        prev.Width = prev.Height = next.Width = next.Height = 60;
        _playButton = Ui.IconButton("\uE768", () => NowPlayingCenter.Shared.PlayPause(), "Play / Pause (Space)", 30);
        _playButton.Width = _playButton.Height = 78;
        _playButton.Margin = new Thickness(26, 0, 26, 0);
        _playButton.Effect = _playGlow;
        _playButton.Template = PlayTemplate();
        transport.Children.Add(prev);
        transport.Children.Add(_playButton);
        transport.Children.Add(next);
        _info.Children.Add(transport);

        _left.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        _left.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _left.Children.Add(_card);
        _info.Margin = new Thickness(0, 0, 0, 26);
        SetRow(_info, 1);
        _left.Children.Add(_info);

        Children.Add(_left);
        Children.Add(_lyrics);
        SizeChanged += (_, _) => Reflow();
        Reflow();

        var c = NowPlayingCenter.Shared;
        c.PropertyChanged += (_, _) => Refresh();
        Refresh();
        CompositionTarget.Rendering += (_, _) =>
        {
            if (!IsVisible) return;
            var m = Motion.Shared.Sample();
            _playGlow.BlurRadius = 24 + m.Pulse * 24;
            _playGlow.Opacity = 0.45 + m.Pulse * 0.4;
        };
    }

    private static ControlTemplate PlayTemplate()
    {
        var t = new ControlTemplate(typeof(Button));
        var bd = new FrameworkElementFactory(typeof(Border));
        bd.SetValue(Border.CornerRadiusProperty, new CornerRadius(39));
        bd.SetValue(Border.BorderThicknessProperty, new Thickness(1.5));
        bd.SetValue(Border.BorderBrushProperty, new SolidColorBrush(Color.FromArgb(70, 255, 255, 255)));
        bd.SetResourceReference(Border.BackgroundProperty, "PlayBrush");
        var cp = new FrameworkElementFactory(typeof(ContentPresenter));
        cp.SetValue(HorizontalAlignmentProperty, HorizontalAlignment.Center);
        cp.SetValue(VerticalAlignmentProperty, VerticalAlignment.Center);
        bd.AppendChild(cp);
        t.VisualTree = bd;
        return t;
    }

    private void Reflow()
    {
        bool narrow = ActualWidth > 0 && ActualWidth < 900;
        ColumnDefinitions.Clear();
        RowDefinitions.Clear();
        if (narrow)
        {
            RowDefinitions.Add(new RowDefinition { Height = new GridLength(1.25, GridUnitType.Star) });
            RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            SetColumn(_lyrics, 0); SetRow(_lyrics, 1);
            _lyrics.Margin = new Thickness(40, 10, 40, 20);
            _left.Margin = new Thickness(20, 40, 20, 0);
        }
        else
        {
            ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            SetColumn(_lyrics, 1); SetRow(_lyrics, 0);
            _lyrics.Margin = new Thickness(30, 70, 40, 30);
            _left.Margin = new Thickness(10, 50, 10, 0);
        }
    }

    private void Refresh()
    {
        var c = NowPlayingCenter.Shared;
        var t = c.Track;
        _title.Text = t?.Title ?? "Nothing playing";
        _subtitle.Text = t == null ? "Start music in any app" : string.Join(" — ", new[] { t.Artist, t.Album }.Where(s => !string.IsNullOrWhiteSpace(s)));
        _badge.Visibility = c.Source != null ? Visibility.Visible : Visibility.Collapsed;
        if (c.Source is SourceKind k)
        {
            _badgeIcon.Text = k.Glyph();
            var detail = c.SourceDetail;
            _badgeText.Text = k == SourceKind.YouTubeMusic && detail.StartsWith("YouTube Music") ? detail
                : detail.Length > 0 && detail != k.Name() ? $"{k.Name()} · {detail}" : k.Name();
            if (k is SourceKind.Other or SourceKind.Browser) _badgeText.Text = detail.Length > 0 ? detail : k.Name();
        }
        _hint.Text = c.Hint ?? "";
        _hint.Visibility = string.IsNullOrEmpty(c.Hint) ? Visibility.Collapsed : Visibility.Visible;
        ((Button)_playButton).Content = c.IsPlaying ? "\uE769" : "\uE768";
        var p = c.Palette;
        _playGlow.Color = p.PrimaryColor;
        Application.Current.Resources["PlayBrush"] = new RadialGradientBrush(
            Color.FromArgb(200, (byte)(p.PrimaryColor.R * 0.55), (byte)(p.PrimaryColor.G * 0.4), (byte)(p.PrimaryColor.B * 0.45)),
            Color.FromArgb(140, 30, 26, 34));
    }
}
