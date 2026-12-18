using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Threading;
using Aura.Core;
using Aura.Visuals;

namespace Aura.UI;

/// <summary>
/// The full-screen visualizer: a borderless window covering the current monitor on the current virtual desktop
/// (not exclusive full screen). Fades in and out; closing is safe at any moment, even mid-fade.
/// </summary>
public sealed class FullscreenWindow : Window
{
    private static FullscreenWindow? _current;
    private readonly VisualizerView _view = new();
    private readonly Hud _hud = new();
    private readonly PlaybackKeys _keys;
    private readonly VisualizerControlBar _bar;
    private readonly TrackCard _card = new();
    private readonly System.Windows.Shapes.Rectangle _scrim = new() { Height = 260, VerticalAlignment = VerticalAlignment.Bottom, IsHitTestVisible = false, Fill = new LinearGradientBrush(Color.FromArgb(0, 0, 0, 0), Color.FromArgb(115, 0, 0, 0), 90) };
    private readonly AutoHide _autoHide;
    private bool _closing;

    public static bool IsOpen => _current != null;

    public static void Toggle()
    {
        if (_current != null) { _current.FadeClose(); return; }
        var w = new FullscreenWindow();
        _current = w;
        w.Show();
    }

    private FullscreenWindow()
    {
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        AllowsTransparency = false;
        Background = Brushes.Black;
        ShowInTaskbar = true;
        Title = "Aura — Visualizer";
        Topmost = true;
        Opacity = 0;

        // Cover the monitor the main window (or mouse) is on.
        var hwnd = App.Shell != null ? new WindowInteropHelper(App.Shell).Handle : IntPtr.Zero;
        var screen = hwnd != IntPtr.Zero ? System.Windows.Forms.Screen.FromHandle(hwnd) : System.Windows.Forms.Screen.PrimaryScreen!;
        var b = screen.Bounds;
        var dpi = App.Shell != null ? VisualTreeHelper.GetDpi(App.Shell) : new DpiScale(1, 1);
        Left = b.Left / dpi.DpiScaleX; Top = b.Top / dpi.DpiScaleY;
        Width = b.Width / dpi.DpiScaleX; Height = b.Height / dpi.DpiScaleY;

        var root = new Grid { Background = Brushes.Black };
        root.Children.Add(_view);
        root.Children.Add(new StageLyricsView { Margin = new Thickness(60, 60, 60, 120) });
        root.Children.Add(_scrim);

        // Bottom row, padded 40: the track card on the left, the control bar on the right.
        _card.Margin = new Thickness(40, 0, 0, 40);
        root.Children.Add(_card);
        _bar = new VisualizerControlBar(true, () => FadeClose()) { Margin = new Thickness(0, 0, 40, 40), HorizontalAlignment = HorizontalAlignment.Right };
        root.Children.Add(_bar);
        var close = Ui.IconButton("\uE73F", () => FadeClose(), "Leave full screen (Esc)", 16);
        close.HorizontalAlignment = HorizontalAlignment.Right;
        close.VerticalAlignment = VerticalAlignment.Top;
        close.Margin = new Thickness(0, 24, 24, 0);
        close.Background = new SolidColorBrush(Color.FromArgb(120, 20, 20, 24));
        root.Children.Add(close);
        root.Children.Add(_hud);
        Content = root;

        _keys = new PlaybackKeys(_hud, () => true, true);
        _autoHide = new AutoHide(this, () => _bar.AnyPopupOpen || _bar.IsMouseOver, true, _bar, close, _scrim);
        _card.IsActive = () => _autoHide.Active;
        Loaded += (_, _) =>
        {
            if (_closing) return;   // closed again before it finished opening: don't let the fade-in replace the fade-out
            BeginAnimation(OpacityProperty, new DoubleAnimation(1, TimeSpan.FromSeconds(0.35)));
            _autoHide.Poke(4);
            Activate();
            Focus();
        };
        Deactivated += (_, _) => _keys.Cancel();
        Closed += (_, _) => { _autoHide.Stop(); if (_current == this) _current = null; };
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.Key is Key.Escape or Key.F) { FadeClose(); e.Handled = true; return; }
        if ((Keyboard.Modifiers & ModifierKeys.Control) != 0 && (Keyboard.Modifiers & ModifierKeys.Shift) != 0 && e.Key == Key.F) { FadeClose(); e.Handled = true; return; }
        if (_keys.KeyDown(e)) { e.Handled = true; _autoHide.Poke(0.1); return; }
        base.OnKeyDown(e);
    }

    protected override void OnKeyUp(KeyEventArgs e)
    {
        if (_keys.KeyUp(e)) { e.Handled = true; return; }
        base.OnKeyUp(e);
    }

    /// <summary>Fade out, then close. Safe to call repeatedly or during the fade-in.</summary>
    public void FadeClose()
    {
        if (_closing) return;
        _closing = true;
        _keys.Cancel();
        if (_current == this) _current = null;
        bool done = false;
        void Finish()
        {
            if (done) return;
            done = true;
            Hide();
            Close();
        }
        var a = new DoubleAnimation(0, TimeSpan.FromSeconds(0.25));
        a.Completed += (_, _) => Finish();
        BeginAnimation(OpacityProperty, a);
        // Safety net: if the animation is replaced or never ticks, close anyway.
        var t = new DispatcherTimer(DispatcherPriority.Normal) { Interval = TimeSpan.FromSeconds(0.6) };
        t.Tick += (_, _) => { t.Stop(); Finish(); };
        t.Start();
        App.Shell?.Activate();
    }
}

/// <summary>
/// The full-screen track card (FullscreenVisualizerView.trackCard): pulsing 84 pt art, title2 bold and title3 artist.
/// Shown with the controls, and for 4.5 s whenever a new song starts; it follows track changes live.
/// </summary>
public sealed class TrackCard : StackPanel
{
    private readonly Border _art = new() { Width = 84, Height = 84, CornerRadius = new CornerRadius(12), ClipToBounds = true };
    private readonly ScaleTransform _pulse = new(1, 1, 42, 42);
    private readonly DropShadowEffect _glow = new() { ShadowDepth = 0, BlurRadius = 24, Opacity = 0.5 };
    private readonly TextBlock _title = new() { FontSize = 17, FontWeight = FontWeights.Bold, Foreground = Brushes.White, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly TextBlock _artist = new() { FontSize = 15, Foreground = new SolidColorBrush(Color.FromArgb(179, 255, 255, 255)), TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 4, 0, 0) };
    private readonly TranslateTransform _lift = new();
    private readonly BlurEffect _blur = new() { Radius = 0 };
    private double _announceUntil, _shown, _last;
    private string? _trackKey;
    public Func<bool> IsActive { get; set; } = () => true;

    public TrackCard()
    {
        Orientation = Orientation.Horizontal;
        HorizontalAlignment = HorizontalAlignment.Left;
        VerticalAlignment = VerticalAlignment.Bottom;
        IsHitTestVisible = false;
        var holder = new Grid { RenderTransform = _pulse, Effect = _glow };
        holder.Children.Add(_art);
        Children.Add(holder);
        var txt = new StackPanel { Margin = new Thickness(18, 0, 0, 0), VerticalAlignment = VerticalAlignment.Bottom, MaxWidth = 420 };
        _title.FontFamily = _artist.FontFamily = Ui.UiFont;
        txt.Children.Add(_title);
        txt.Children.Add(_artist);
        Children.Add(txt);
        RenderTransform = _lift;
        Effect = _blur;
        Opacity = 0;
        NowPlayingCenter.Shared.PropertyChanged += (_, _) => Dispatcher.BeginInvoke(Sync);
        Loaded += (_, _) => { Sync(); _announceUntil = Audio.Clock.Now + 4.5; };
        CompositionTarget.Rendering += Tick;
        Unloaded += (_, _) => CompositionTarget.Rendering -= Tick;
    }

    private void Sync()
    {
        var c = NowPlayingCenter.Shared;
        _title.Text = c.Track?.Title ?? "Nothing playing";
        _artist.Text = c.Track?.Artist ?? "";
        var p = c.Palette;
        _art.Background = c.Artwork != null ? new ImageBrush(c.Artwork) { Stretch = Stretch.UniformToFill } : new LinearGradientBrush(p.PrimaryColor, p.SecondaryColor, 45);
        _glow.Color = p.PrimaryColor;
        var key = c.Track == null ? "" : c.Track.Title + "\u0001" + c.Track.Artist;
        if (key != _trackKey) { _trackKey = key; _announceUntil = Audio.Clock.Now + 4.5; }
    }

    private void Tick(object? s, EventArgs e)
    {
        double now = Audio.Clock.Now;
        double dt = _last == 0 ? 1.0 / 60 : Math.Min(0.05, now - _last);
        _last = now;
        bool show = IsActive() || now < _announceUntil;
        // smooth(0.6) in, smooth(1.2) out
        _shown += ((show ? 1 : 0) - _shown) * (1 - Math.Exp(-dt / (show ? 0.2 : 0.4)));
        Opacity = _shown;
        _lift.Y = (1 - _shown) * 14;
        _blur.Radius = (1 - _shown) * 12;
        var m = Audio.Motion.Shared.Sample();
        _pulse.ScaleX = _pulse.ScaleY = 1 + m.Kick * 0.06;
        _glow.Opacity = 0.35 + m.Pulse * 0.5;
    }
}
