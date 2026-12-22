using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Aura.Core;
using Aura.Visuals;

namespace Aura.UI;

/// <summary>
/// The floating control bar for the visualizer: previous/next mode, the mode gallery with live thumbnails,
/// the lyrics studio (style, font, size), speed, and full screen.
/// </summary>
public sealed class VisualizerControlBar : Border
{
    private readonly TextBlock _modeName = Ui.Text("", 15, FontWeights.SemiBold);
    private readonly Image _modeThumb = new() { Width = 46, Height = 30, Stretch = Stretch.UniformToFill };
    private readonly TextBlock _lyricsName = Ui.Text("", 14, FontWeights.SemiBold);
    private readonly TextBlock _speedText = Ui.Text("", 14, FontWeights.SemiBold);
    private readonly Popup _gallery = new() { StaysOpen = false, AllowsTransparency = true, Placement = PlacementMode.Top, VerticalOffset = -10, PopupAnimation = PopupAnimation.Fade };
    private readonly Popup _studio = new() { StaysOpen = false, AllowsTransparency = true, Placement = PlacementMode.Top, VerticalOffset = -10, PopupAnimation = PopupAnimation.Fade };
    private readonly Popup _speed = new() { StaysOpen = false, AllowsTransparency = true, Placement = PlacementMode.Top, VerticalOffset = -10, PopupAnimation = PopupAnimation.Fade };
    private static readonly Dictionary<VisualizerMode, BitmapSource> Thumbs = new();
    private static string _thumbKey = "";

    public bool AnyPopupOpen => _gallery.IsOpen || _studio.IsOpen || _speed.IsOpen;

    public VisualizerControlBar(bool fullscreenButton = true, Action? toggleFullscreen = null)
    {
        CornerRadius = new CornerRadius(22);
        Padding = new Thickness(8);
        Background = new SolidColorBrush(Color.FromArgb(200, 24, 22, 28));
        BorderBrush = new SolidColorBrush(Color.FromArgb(45, 255, 255, 255));
        BorderThickness = new Thickness(1);
        HorizontalAlignment = HorizontalAlignment.Center;
        VerticalAlignment = VerticalAlignment.Bottom;
        Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 30, ShadowDepth = 6, Opacity = 0.5 };
        var row = new StackPanel { Orientation = Orientation.Horizontal };

        row.Children.Add(Ui.IconButton("\uE76B", () => Step(-1), "Previous visualizer (⇧V)"));
        var modeBtn = new Button { Margin = new Thickness(4, 0, 4, 0) };
        modeBtn.SetResourceReference(StyleProperty, "PillButton");
        modeBtn.Padding = new Thickness(6, 4, 12, 4);
        var mp = new StackPanel { Orientation = Orientation.Horizontal };
        var thumbBorder = new Border { CornerRadius = new CornerRadius(6), ClipToBounds = true, Child = _modeThumb, Margin = new Thickness(0, 0, 12, 0) };
        mp.Children.Add(thumbBorder);
        _modeName.VerticalAlignment = VerticalAlignment.Center;
        _modeName.MinWidth = 110;
        mp.Children.Add(_modeName);
        mp.Children.Add(Ui.Icon("\uE70D", 11, "TextDimBrush"));
        modeBtn.Content = mp;
        modeBtn.Click += (_, _) => OpenGallery(modeBtn);
        row.Children.Add(modeBtn);
        row.Children.Add(Ui.IconButton("\uE76C", () => Step(1), "Next visualizer (V)"));
        row.Children.Add(Divider());

        var lyrBtn = new Button();
        lyrBtn.SetResourceReference(StyleProperty, "PillButton");
        lyrBtn.Padding = new Thickness(12, 4, 14, 4);
        var lp = new StackPanel { Orientation = Orientation.Horizontal };
        lp.Children.Add(Ui.Icon("\uE8D2", 16));
        var lt = new StackPanel { Margin = new Thickness(10, 0, 0, 0) };
        lt.Children.Add(Ui.Text("Lyrics", 10.5, null, "TextDimBrush"));
        lt.Children.Add(_lyricsName);
        lp.Children.Add(lt);
        lyrBtn.Content = lp;
        lyrBtn.Click += (_, _) => OpenStudio(lyrBtn);
        row.Children.Add(lyrBtn);

        var spBtn = new Button { Margin = new Thickness(6, 0, 0, 0) };
        spBtn.SetResourceReference(StyleProperty, "PillButton");
        spBtn.Padding = new Thickness(12, 9, 14, 9);
        var sp = new StackPanel { Orientation = Orientation.Horizontal };
        sp.Children.Add(Ui.Icon("\uEC4A", 16));
        _speedText.Margin = new Thickness(10, 0, 0, 0);
        _speedText.FontFeatures();
        sp.Children.Add(_speedText);
        spBtn.Content = sp;
        spBtn.Click += (_, _) => OpenSpeed(spBtn);
        row.Children.Add(spBtn);

        if (fullscreenButton)
        {
            row.Children.Add(Divider());
            row.Children.Add(Ui.IconButton("\uE740", () => (toggleFullscreen ?? FullscreenWindow.Toggle)(), "Full screen (Ctrl+Shift+F)"));
        }
        Child = row;

        AppSettings.Shared.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(AppSettings.VisualizerMode) or nameof(AppSettings.StageLyricsStyle) or nameof(AppSettings.VizSpeed)) Refresh();
        };
        NowPlayingCenter.Shared.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(NowPlayingCenter.ArtworkVersion)) Dispatcher.BeginInvoke(Refresh, DispatcherPriority.Background); };
        Loaded += (_, _) => Refresh();
    }

    private static Border Divider() => new() { Width = 1, Margin = new Thickness(8, 6, 8, 6), Background = new SolidColorBrush(Color.FromArgb(40, 255, 255, 255)) };

    private static void Step(int d)
    {
        var modes = Enums.Modes;
        int i = Array.IndexOf(modes, AppSettings.Shared.VisualizerMode);
        AppSettings.Shared.VisualizerMode = modes[(i + d + modes.Length) % modes.Length];
    }

    private void Refresh()
    {
        var s = AppSettings.Shared;
        _modeName.Text = s.VisualizerMode.Name();
        _lyricsName.Text = s.StageLyricsStyle.Name();
        _speedText.Text = $"{s.VizSpeed:0.0}×";
        EnsureThumbs();
        _modeThumb.Source = Thumbs.GetValueOrDefault(s.VisualizerMode);
    }

    private static void EnsureThumbs()
    {
        var c = NowPlayingCenter.Shared;
        var key = $"{c.ArtworkVersion}|{c.Palette.Primary}";
        if (key == _thumbKey && Thumbs.Count > 0) return;
        _thumbKey = key;
        Thumbs.Clear();
        try { foreach (var m in Enums.Modes) Thumbs[m] = Gpu.Shared.RenderStill(m, 320, 200, c.Palette); }
        catch (Exception ex) { App.Log(ex); }
    }

    private static Border PopupCard(UIElement child, double width) => new()
    {
        Child = child, Width = width, CornerRadius = new CornerRadius(18), Padding = new Thickness(16),
        Background = new SolidColorBrush(Color.FromArgb(240, 26, 24, 31)),
        BorderBrush = new SolidColorBrush(Color.FromArgb(45, 255, 255, 255)), BorderThickness = new Thickness(1),
        Margin = new Thickness(20),
        Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 30, ShadowDepth = 8, Opacity = 0.6 },
    };

    private void OpenGallery(UIElement target)
    {
        EnsureThumbs();
        var wrap = new WrapPanel();
        foreach (var m in Enums.Modes)
        {
            var sp = new StackPanel { Width = 150 };
            sp.Children.Add(new Border { CornerRadius = new CornerRadius(8), ClipToBounds = true, Height = 92, Child = new Image { Source = Thumbs.GetValueOrDefault(m), Stretch = Stretch.UniformToFill } });
            var t = Ui.Text(m.Name(), 13, FontWeights.SemiBold);
            t.Margin = new Thickness(2, 6, 0, 0);
            sp.Children.Add(t);
            var mode = m;
            var tile = Ui.Tile(sp, AppSettings.Shared.VisualizerMode == m, () => { AppSettings.Shared.VisualizerMode = mode; _gallery.IsOpen = false; }, "gallery");
            tile.Margin = new Thickness(0, 0, 10, 10);
            wrap.Children.Add(tile);
        }
        var title = Ui.Text("Visualizers", 16, FontWeights.SemiBold);
        title.Margin = new Thickness(2, 0, 0, 12);
        var col = new StackPanel();
        col.Children.Add(title);
        col.Children.Add(new ScrollViewer { Content = wrap, MaxHeight = 480, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        _gallery.Child = PopupCard(col, 4 * 186 + 40);
        _gallery.PlacementTarget = target;
        _gallery.IsOpen = true;
    }

    private void OpenStudio(UIElement target)
    {
        var col = new StackPanel();
        col.Children.Add(Ui.Section("Lyrics over the visuals"));
        var styles = new WrapPanel();
        foreach (StageLyricsStyle s in Enum.GetValues<StageLyricsStyle>())
        {
            var sp = new StackPanel { Width = 150 };
            sp.Children.Add(Ui.Text(s.Name(), 14, FontWeights.SemiBold));
            var b = Ui.Text(s.Blurb(), 11.5, null, "TextFaintBrush");
            b.TextWrapping = TextWrapping.Wrap; b.TextTrimming = TextTrimming.None;
            sp.Children.Add(b);
            var style = s;
            styles.Children.Add(Ui.Tile(sp, AppSettings.Shared.StageLyricsStyle == s, () => AppSettings.Shared.StageLyricsStyle = style, "lstyle"));
        }
        col.Children.Add(styles);
        var ft = Ui.Section("Font");
        ft.Margin = new Thickness(0, 10, 0, 0);
        col.Children.Add(ft);
        var fonts = new WrapPanel();
        foreach (LyricsFont f in Enum.GetValues<LyricsFont>())
        {
            var (fam, weight, _) = f.Face();
            var sp = new StackPanel { Width = 86 };
            sp.Children.Add(new TextBlock { Text = "Aa", FontFamily = fam, FontWeight = weight, FontSize = 26, Foreground = Brushes.White });
            sp.Children.Add(Ui.Text(f.Name(), 11, null, "TextDimBrush"));
            var font = f;
            fonts.Children.Add(Ui.Tile(sp, AppSettings.Shared.LyricsFont == f, () => AppSettings.Shared.LyricsFont = font, "lfont"));
        }
        col.Children.Add(fonts);
        col.Children.Add(Ui.Slider("Size", nameof(AppSettings.StageLyricsScale), 0.6, 1.6, v => $"{v:0.0}×"));
        var tm = Ui.Section("Timing");
        tm.Margin = new Thickness(0, 10, 0, 0);
        col.Children.Add(tm);
        var timing = new WrapPanel();
        foreach (var m in Enum.GetValues<LyricsTimingMode>())
            timing.Children.Add(Ui.Tile(Ui.Text(m.Name(), 13), AppSettings.Shared.LyricsTiming == m, () => AppSettings.Shared.LyricsTiming = m, "ltiming"));
        col.Children.Add(timing);
        col.Children.Add(Ui.Switch("Auto-sync to the singer's voice", nameof(AppSettings.LyricsAutoSync), "Aura listens to the vocals to line the lyrics up, and remembers each song. If words still light up before you hear them, press minus; your setting is kept for this song."));
        col.Children.Add(SyncRow());
        _studio.Child = PopupCard(new ScrollViewer { Content = col, MaxHeight = 620, VerticalScrollBarVisibility = ScrollBarVisibility.Auto }, 560);
        _studio.PlacementTarget = target;
        _studio.IsOpen = true;
    }

    /// <summary>This song's lyric sync: status, nudges, and back to auto.</summary>
    private static FrameworkElement SyncRow()
    {
        var sync = Lyrics.LyricSync.Shared;
        var row = new DockPanel { LastChildFill = true, Margin = new Thickness(0, 6, 0, 0) };
        var status = Ui.Text("", 13);
        status.VerticalAlignment = VerticalAlignment.Center;
        var auto = Ui.Pill("Auto", sync.ResetToAuto);
        foreach (var b in new[] { auto, Ui.IconButton("\uE710", () => sync.Nudge(0.1), "Lyrics earlier", 13), Ui.IconButton("\uE738", () => sync.Nudge(-0.1), "Lyrics later", 13) })
        {
            DockPanel.SetDock(b, Dock.Right);
            row.Children.Add(b);
        }
        row.Children.Add(status);
        void Show() { status.Text = sync.StatusText; auto.Visibility = sync.Status == Lyrics.LyricSync.SyncStatus.Manual ? Visibility.Visible : Visibility.Collapsed; }
        var tick = new DispatcherTimer { Interval = TimeSpan.FromSeconds(0.25) };
        tick.Tick += (_, _) => Show();
        row.Loaded += (_, _) => { Show(); sync.Changed += Show; tick.Start(); };
        row.Unloaded += (_, _) => { sync.Changed -= Show; tick.Stop(); };
        return row;
    }

    private void OpenSpeed(UIElement target)
    {
        var col = new StackPanel();
        col.Children.Add(Ui.Section("Visualizer speed", "Separate from the glow's speed."));
        col.Children.Add(Ui.Slider("Speed", nameof(AppSettings.VizSpeed), 0.2, 2.5, v => $"{v:0.0}×", 0.1));
        _speed.Child = PopupCard(col, 380);
        _speed.PlacementTarget = target;
        _speed.IsOpen = true;
    }
}

/// <summary>Shows controls on mouse movement and hides them after a quiet moment. The deadline only moves later.</summary>
public sealed class AutoHide
{
    private readonly UIElement[] _targets;
    private readonly Func<bool> _keepUp;
    private readonly bool _hideCursor;
    private readonly FrameworkElement _host;
    private double _deadline;
    private bool _shown = true;
    /// <summary>True while the controls are up (IdleTracker.active on the Mac).</summary>
    public bool Active => _shown;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(0.2) };
    private Point _lastMouse;

    public AutoHide(FrameworkElement host, Func<bool> keepUp, bool hideCursor, params UIElement[] targets)
    {
        _host = host;
        _targets = targets;
        _keepUp = keepUp;
        _hideCursor = hideCursor;
        host.PreviewMouseMove += (_, e) =>
        {
            var p = e.GetPosition(host);
            if ((p - _lastMouse).Length < 2) return;
            _lastMouse = p;
            Poke(2.4);
        };
        host.PreviewMouseDown += (_, _) => Poke(2.4);
        _timer.Tick += (_, _) =>
        {
            if (_keepUp()) { Poke(2.4); return; }
            if (_shown && Audio.Clock.Now > _deadline) Set(false);
        };
        _timer.Start();
    }

    public void Poke(double seconds)
    {
        _deadline = Math.Max(_deadline, Audio.Clock.Now + seconds);
        if (!_shown) Set(true);
    }

    private void Set(bool show)
    {
        _shown = show;
        foreach (var t in _targets)
        {
            t.IsHitTestVisible = show;
            t.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(show ? 1 : 0, TimeSpan.FromSeconds(show ? 0.2 : 0.5)));
        }
        if (_hideCursor) _host.Cursor = show ? null : Cursors.None;
    }

    public void Stop() => _timer.Stop();
}

/// <summary>The Visualizer page: the visualizer fills the page with stage lyrics on top and an auto-hiding bar.</summary>
/// <summary>
/// Port of VisualizerPage: the visualizer edge to edge (it runs under the glass sidebar, like ignoresSafeArea),
/// stage lyrics over it, and the control bar 24 pt from the bottom, hidden while idle.
/// </summary>
public sealed class VisualizerPage : Grid, IInsetPage
{
    public VisualizerView View { get; } = new();
    private readonly VisualizerControlBar _bar = new();
    private readonly StageLyricsView _lyrics = new();
    private double _inset;
    public double Inset
    {
        get => _inset;
        set { _inset = value; _lyrics.Margin = new Thickness(value + 20, 20 + NowPlayingPage.TitleBar, 20, 20); _bar.Margin = new Thickness(value + 24, 24, 24, 24); }
    }

    public VisualizerPage()
    {
        Background = Brushes.Black;
        ClipToBounds = true;
        Children.Add(View);
        Children.Add(_lyrics);
        Children.Add(_bar);
        Inset = 0;
        var ah = new AutoHide(this, () => _bar.AnyPopupOpen || _bar.IsMouseOver, false, _bar);
        IsVisibleChanged += (_, _) => { if (IsVisible) ah.Poke(4); };
    }
}
