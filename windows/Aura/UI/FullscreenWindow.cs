using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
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
    private readonly Border _announce;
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

        _announce = MakeAnnounce();
        root.Children.Add(_announce);

        _bar = new VisualizerControlBar(true, () => FadeClose()) { Margin = new Thickness(0, 0, 0, 40) };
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
        _autoHide = new AutoHide(this, () => _bar.AnyPopupOpen || _bar.IsMouseOver, true, _bar, close, _announce);
        Loaded += (_, _) =>
        {
            BeginAnimation(OpacityProperty, new DoubleAnimation(1, TimeSpan.FromSeconds(0.35)));
            _autoHide.Poke(4);
            Activate();
            Focus();
        };
        Deactivated += (_, _) => _keys.Cancel();
        Closed += (_, _) => { _autoHide.Stop(); if (_current == this) _current = null; };
    }

    private Border MakeAnnounce()
    {
        var c = NowPlayingCenter.Shared;
        var sp = new StackPanel { Orientation = Orientation.Horizontal };
        var img = new Border
        {
            Width = 64, Height = 64, CornerRadius = new CornerRadius(10),
            Background = c.Artwork != null ? new ImageBrush(c.Artwork) { Stretch = Stretch.UniformToFill } : new SolidColorBrush(c.Palette.PrimaryColor),
        };
        sp.Children.Add(img);
        var txt = new StackPanel { Margin = new Thickness(14, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        txt.Children.Add(Ui.Text(c.Track?.Title ?? "Nothing playing", 18, FontWeights.Bold));
        txt.Children.Add(Ui.Text(c.Track?.Artist ?? "", 14, null, "TextDimBrush"));
        sp.Children.Add(txt);
        return new Border
        {
            Child = sp, Padding = new Thickness(12, 12, 24, 12), CornerRadius = new CornerRadius(18), MaxWidth = 520,
            Background = new SolidColorBrush(Color.FromArgb(170, 20, 18, 24)),
            HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(32, 32, 0, 0),
        };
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
        var a = new DoubleAnimation(0, TimeSpan.FromSeconds(0.25));
        a.Completed += (_, _) => { Hide(); Dispatcher.BeginInvoke(Close, DispatcherPriority.Background); };
        BeginAnimation(OpacityProperty, a);
        App.Shell?.Activate();
    }
}
