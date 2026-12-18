using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Shell;
using Aura.Core;
using Aura.Visuals;

namespace Aura.UI;

public enum PageId { NowPlaying, Library, Visualizer, Glow, Sources }

/// <summary>
/// The main window: dark, title bar hidden with caption buttons over the content, a translucent collapsible sidebar,
/// and a background of the blurred, drifting album cover tinted by its palette, with star dust and a dim visualizer.
/// </summary>
public sealed class MainWindow : Window
{
    private readonly Grid _root = new();
    private readonly Image _bgArt = new() { Stretch = Stretch.UniformToFill, Opacity = 0.9 };
    private readonly VisualizerView _bgViz = new() { Intensity = 0.55f, Opacity = 0.5 };
    private readonly System.Windows.Shapes.Rectangle _tint = new() { IsHitTestVisible = false };
    private readonly StarDust _stars = new();
    private readonly Grid _content = new();
    private readonly Border _sidebar = new();
    private readonly ColumnDefinition _sideCol = new() { Width = new GridLength(250) };
    private readonly Dictionary<PageId, FrameworkElement> _pages = new();
    private readonly Dictionary<PageId, RadioButton> _nav = new();
    private readonly Hud _hud = new();
    private readonly PlaybackKeys _keys;
    private readonly Image _miniArt = new() { Width = 46, Height = 46, Stretch = Stretch.UniformToFill };
    private readonly TextBlock _miniTitle = Ui.Text("Nothing playing", 13, FontWeights.SemiBold);
    private readonly TextBlock _miniArtist = Ui.Text("", 12, null, "TextDimBrush");
    private PageId _page = PageId.NowPlaying;
    private bool _sidebarOpen = true;

    public MainWindow()
    {
        Title = "Aura";
        Width = 1180; Height = 760; MinWidth = 820; MinHeight = 560;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Background = new SolidColorBrush(Color.FromRgb(0x0E, 0x0D, 0x12));
        Foreground = Brushes.White;
        FontFamily = Ui.UiFont;
        try { Icon = BitmapFrame.Create(new Uri("pack://application:,,,/Assets/Aura.ico")); } catch { }
        WindowChrome.SetWindowChrome(this, new WindowChrome
        {
            CaptionHeight = 40, ResizeBorderThickness = new Thickness(6), GlassFrameThickness = new Thickness(0, 0, 0, 1),
            CornerRadius = new CornerRadius(0), UseAeroCaptionButtons = false,
        });
        UseLayoutRounding = true;
        TextOptions.SetTextFormattingMode(this, TextFormattingMode.Ideal);

        BuildBackdrop();
        BuildBody();
        BuildCaptionButtons();
        _root.Children.Add(_hud);
        Content = _root;

        _keys = new PlaybackKeys(_hud, () => _page is PageId.NowPlaying or PageId.Visualizer, false);
        Deactivated += (_, _) => _keys.Cancel();
        StateChanged += (_, _) => _root.Margin = WindowState == WindowState.Maximized ? new Thickness(7) : new Thickness(0);
        SourceInitialized += (_, _) => DarkFrame();

        var c = NowPlayingCenter.Shared;
        c.PropertyChanged += OnCenterChanged;
        AppSettings.Shared.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(AppSettings.BackgroundVisuals)) UpdateBgViz(); };
        RefreshNowPlaying();
        Show(PageId.NowPlaying);
    }

    // ---------- Construction ----------

    private void BuildBackdrop()
    {
        var back = new Grid { ClipToBounds = true, IsHitTestVisible = false };
        var drift = new TranslateTransform();
        var zoom = new ScaleTransform(1.35, 1.35);
        _bgArt.RenderTransformOrigin = new Point(0.5, 0.5);
        _bgArt.RenderTransform = new TransformGroup { Children = { zoom, drift } };
        _bgArt.Effect = new BlurEffect { Radius = 70, RenderingBias = RenderingBias.Performance, KernelType = KernelType.Gaussian };
        RenderOptions.SetBitmapScalingMode(_bgArt, BitmapScalingMode.LowQuality);
        // Slow drift: never stops, never jumps.
        drift.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(-40, 40, TimeSpan.FromSeconds(37)) { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever, EasingFunction = new SineEase() });
        drift.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(30, -30, TimeSpan.FromSeconds(29)) { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever, EasingFunction = new SineEase() });
        zoom.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(1.3, 1.45, TimeSpan.FromSeconds(41)) { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever, EasingFunction = new SineEase() });
        zoom.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(1.3, 1.45, TimeSpan.FromSeconds(41)) { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever, EasingFunction = new SineEase() });
        back.Children.Add(_bgArt);
        back.Children.Add(_bgViz);
        back.Children.Add(_tint);
        back.Children.Add(new System.Windows.Shapes.Rectangle
        {
            Fill = new RadialGradientBrush(Color.FromArgb(70, 0, 0, 0), Color.FromArgb(190, 6, 5, 10)) { RadiusX = 0.8, RadiusY = 0.8 },
        });
        back.Children.Add(_stars);
        _root.Children.Add(back);
    }

    private void BuildBody()
    {
        var body = new Grid();
        body.ColumnDefinitions.Add(_sideCol);
        body.ColumnDefinitions.Add(new ColumnDefinition());

        // Sidebar.
        _sidebar.Margin = new Thickness(10, 10, 0, 10);
        _sidebar.CornerRadius = new CornerRadius(16);
        _sidebar.Background = new SolidColorBrush(Color.FromArgb(150, 22, 21, 28));
        _sidebar.BorderBrush = new SolidColorBrush(Color.FromArgb(26, 255, 255, 255));
        _sidebar.BorderThickness = new Thickness(1);
        var side = new DockPanel();
        var top = new Grid { Height = 52 };
        var brand = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(18, 4, 0, 0) };
        brand.Children.Add(new Image { Source = new BitmapImage(new Uri("pack://application:,,,/Assets/Aura.png")), Width = 22, Height = 22 });
        var bt = Ui.Text("Aura", 15, FontWeights.Bold);
        bt.Margin = new Thickness(8, 0, 0, 0);
        brand.Children.Add(bt);
        top.Children.Add(brand);
        var collapse = Ui.IconButton("\uE700", ToggleSidebar, "Hide sidebar", 14);
        collapse.HorizontalAlignment = HorizontalAlignment.Right;
        collapse.Margin = new Thickness(0, 6, 8, 0);
        WindowChrome.SetIsHitTestVisibleInChrome(collapse, true);
        top.Children.Add(collapse);
        DockPanel.SetDock(top, Dock.Top);
        side.Children.Add(top);

        var mini = BuildMiniTile();
        DockPanel.SetDock(mini, Dock.Bottom);
        side.Children.Add(mini);

        var nav = new StackPanel { Margin = new Thickness(0, 14, 0, 0) };
        nav.Children.Add(NavItem(PageId.NowPlaying, "\uE768", "Now Playing"));
        nav.Children.Add(NavItem(PageId.Library, "\uE8F1", "Library"));
        nav.Children.Add(NavItem(PageId.Visualizer, "\uE9D9", "Visualizer"));
        nav.Children.Add(NavItem(PageId.Glow, "\uE706", "Glow & Colors"));
        nav.Children.Add(NavItem(PageId.Sources, "\uEC05", "Sources & Lyrics"));
        side.Children.Add(nav);
        _sidebar.Child = side;
        body.Children.Add(_sidebar);

        Grid.SetColumn(_content, 1);
        body.Children.Add(_content);
        _root.Children.Add(body);

        // Re-open button when the sidebar is collapsed.
        _reopen = Ui.IconButton("\uE700", ToggleSidebar, "Show sidebar", 14);
        _reopen.HorizontalAlignment = HorizontalAlignment.Left;
        _reopen.VerticalAlignment = VerticalAlignment.Top;
        _reopen.Margin = new Thickness(12, 8, 0, 0);
        _reopen.Visibility = Visibility.Collapsed;
        WindowChrome.SetIsHitTestVisibleInChrome(_reopen, true);
        _root.Children.Add(_reopen);
    }

    private Button _reopen = null!;

    private RadioButton NavItem(PageId id, string glyph, string label)
    {
        var sp = new StackPanel { Orientation = Orientation.Horizontal };
        var ic = new TextBlock { Text = glyph, FontFamily = Ui.IconFont, FontSize = 17, VerticalAlignment = VerticalAlignment.Center, Width = 30 };
        ic.SetBinding(TextBlock.ForegroundProperty, new System.Windows.Data.Binding("Foreground") { RelativeSource = new System.Windows.Data.RelativeSource(System.Windows.Data.RelativeSourceMode.FindAncestor, typeof(RadioButton), 1) });
        sp.Children.Add(ic);
        var t = new TextBlock { Text = label, FontSize = 15, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 0, 0) };
        t.SetBinding(TextBlock.ForegroundProperty, new System.Windows.Data.Binding("Foreground") { RelativeSource = new System.Windows.Data.RelativeSource(System.Windows.Data.RelativeSourceMode.FindAncestor, typeof(RadioButton), 1) });
        sp.Children.Add(t);
        var r = new RadioButton { Content = sp };
        r.SetResourceReference(StyleProperty, "NavItem");
        r.Checked += (_, _) => Show(id);
        _nav[id] = r;
        return r;
    }

    private FrameworkElement BuildMiniTile()
    {
        var g = new Grid { Margin = new Thickness(14), Cursor = Cursors.Hand, Background = Brushes.Transparent };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition());
        var art = new Border { CornerRadius = new CornerRadius(8), ClipToBounds = true, Child = _miniArt, Background = new SolidColorBrush(Color.FromArgb(40, 255, 255, 255)) };
        art.Effect = new DropShadowEffect { BlurRadius = 14, ShadowDepth = 3, Opacity = 0.5 };
        g.Children.Add(art);
        var txt = new StackPanel { Margin = new Thickness(12, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        txt.Children.Add(_miniTitle);
        txt.Children.Add(_miniArtist);
        Grid.SetColumn(txt, 1);
        g.Children.Add(txt);
        g.MouseLeftButtonUp += (_, _) => _nav[PageId.NowPlaying].IsChecked = true;
        return g;
    }

    private void BuildCaptionButtons()
    {
        var sp = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top };
        Button Cap(string glyph, Action a, string tip, bool close = false)
        {
            var b = new Button { Content = glyph, Width = 46, Height = 34, FontFamily = Ui.IconFont, FontSize = 10, Foreground = Brushes.White, Focusable = false, ToolTip = tip };
            var tpl = new ControlTemplate(typeof(Button));
            var bd = new FrameworkElementFactory(typeof(Border), "bd");
            bd.SetValue(Border.BackgroundProperty, Brushes.Transparent);
            var cp = new FrameworkElementFactory(typeof(ContentPresenter));
            cp.SetValue(HorizontalAlignmentProperty, HorizontalAlignment.Center);
            cp.SetValue(VerticalAlignmentProperty, VerticalAlignment.Center);
            bd.AppendChild(cp);
            tpl.VisualTree = bd;
            var tr = new Trigger { Property = IsMouseOverProperty, Value = true };
            tr.Setters.Add(new Setter(Border.BackgroundProperty, close ? new SolidColorBrush(Color.FromRgb(0xC4, 0x2B, 0x1C)) : new SolidColorBrush(Color.FromArgb(30, 255, 255, 255)), "bd"));
            tpl.Triggers.Add(tr);
            b.Template = tpl;
            b.Click += (_, _) => a();
            WindowChrome.SetIsHitTestVisibleInChrome(b, true);
            return b;
        }
        sp.Children.Add(Cap("\uE921", () => WindowState = WindowState.Minimized, "Minimize"));
        sp.Children.Add(Cap("\uE922", () => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized, "Maximize"));
        sp.Children.Add(Cap("\uE8BB", Close, "Close (Aura keeps running in the tray)", true));
        _root.Children.Add(sp);
    }

    // ---------- Pages ----------

    public void Show(PageId id)
    {
        _page = id;
        if (!_nav[id].IsChecked.GetValueOrDefault()) _nav[id].IsChecked = true;
        if (!_pages.TryGetValue(id, out var page))
        {
            page = id switch
            {
                PageId.NowPlaying => new NowPlayingPage(),
                PageId.Library => SettingsPages.Library(),
                PageId.Visualizer => new VisualizerPage(),
                PageId.Glow => SettingsPages.Glow(),
                _ => SettingsPages.Sources(),
            };
            _pages[id] = page;
            _content.Children.Add(page);
        }
        foreach (var (pid, p) in _pages)
        {
            bool on = pid == id;
            if (on)
            {
                p.Visibility = Visibility.Visible;
                p.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromSeconds(0.22)));
            }
            else p.Visibility = Visibility.Collapsed;
        }
        _stars.Origin = id == PageId.NowPlaying ? new Point(_sidebarOpen ? 0.36 : 0.3, 0.38) : new Point(0.5, 0.5);
        _stars.Visibility = id == PageId.Visualizer ? Visibility.Collapsed : Visibility.Visible;
        UpdateBgViz();
    }

    private void UpdateBgViz()
    {
        // The Visualizer page draws its own; never run two full-window visualizers at once.
        _bgViz.Visibility = AppSettings.Shared.BackgroundVisuals && _page != PageId.Visualizer ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ToggleSidebar()
    {
        _sidebarOpen = !_sidebarOpen;
        _sideCol.Width = new GridLength(_sidebarOpen ? 250 : 0);
        _sidebar.Visibility = _sidebarOpen ? Visibility.Visible : Visibility.Collapsed;
        _reopen.Visibility = _sidebarOpen ? Visibility.Collapsed : Visibility.Visible;
    }

    // ---------- Now playing state ----------

    private void OnCenterChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(NowPlayingCenter.Track) or nameof(NowPlayingCenter.Artwork) or nameof(NowPlayingCenter.Palette))
            RefreshNowPlaying();
    }

    private BitmapSource? _bgSource;

    private void RefreshNowPlaying()
    {
        var c = NowPlayingCenter.Shared;
        _miniTitle.Text = c.Track?.Title ?? "Nothing playing";
        _miniArtist.Text = c.Track?.Artist ?? "";
        _miniArt.Source = c.Artwork;
        if (!ReferenceEquals(_bgSource, c.Artwork))
        {
            _bgSource = c.Artwork;
            // A tiny copy is plenty for a heavy blur, and much cheaper.
            BitmapSource? small = null;
            if (c.Artwork != null)
            {
                var s = 96.0 / Math.Max(1, c.Artwork.PixelWidth);
                small = new TransformedBitmap(c.Artwork, new ScaleTransform(s, s));
                small.Freeze();
            }
            var fadeOut = new DoubleAnimation(0.25, TimeSpan.FromSeconds(0.3));
            fadeOut.Completed += (_, _) =>
            {
                _bgArt.Source = small;
                _bgArt.BeginAnimation(OpacityProperty, new DoubleAnimation(0.9, TimeSpan.FromSeconds(0.9)));
            };
            _bgArt.BeginAnimation(OpacityProperty, fadeOut);
        }
        var p = c.Palette;
        Color Dim(Color col, byte a) => Color.FromArgb(a, col.R, col.G, col.B);
        _tint.Fill = new LinearGradientBrush(new GradientStopCollection
        {
            new(Dim(p.PrimaryColor, 70), 0), new(Dim(p.SecondaryColor, 40), 0.55), new(Dim(p.AccentColor, 60), 1),
        }, 35);
    }

    // ---------- Keyboard ----------

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        bool ctrl = (Keyboard.Modifiers & ModifierKeys.Control) != 0;
        bool shift = (Keyboard.Modifiers & ModifierKeys.Shift) != 0;
        if (ctrl && !(Keyboard.FocusedElement is TextBox))
        {
            var c = NowPlayingCenter.Shared;
            bool handled = true;
            switch (key)
            {
                case Key.P: c.PlayPause(); break;
                case Key.Right: c.Next(); break;
                case Key.Left: c.Previous(); break;
                case Key.O: SettingsPages.OpenFiles(); break;
                case Key.F when shift: FullscreenWindow.Toggle(); break;
                case Key.G when shift:
                    AppSettings.Shared.RimEnabled = !AppSettings.Shared.RimEnabled;
                    _hud.Show("glow", "\uE706", AppSettings.Shared.RimEnabled ? "Screen glow on" : "Screen glow off");
                    break;
                case Key.L when shift:
                    AppSettings.Shared.FloatingLyrics = !AppSettings.Shared.FloatingLyrics;
                    _hud.Show("fl", "\uE8D2", AppSettings.Shared.FloatingLyrics ? "Floating lyrics on" : "Floating lyrics off");
                    break;
                default: handled = false; break;
            }
            if (handled) { e.Handled = true; return; }
        }
        // Lists keep their arrow keys in Library and Settings.
        if (_keys.KeyDown(e)) { e.Handled = true; return; }
        base.OnPreviewKeyDown(e);
    }

    protected override void OnPreviewKeyUp(KeyEventArgs e)
    {
        if (_keys.KeyUp(e)) { e.Handled = true; return; }
        base.OnPreviewKeyUp(e);
    }

    // ---------- Window behaviour ----------

    /// <summary>Closing hides to the tray: the glow and floating lyrics keep running.</summary>
    protected override void OnClosing(CancelEventArgs e)
    {
        if (!_reallyClosing)
        {
            e.Cancel = true;
            Hide();
            Tray.Shared.TellAboutTray();
            return;
        }
        base.OnClosing(e);
    }

    private bool _reallyClosing;
    public void CloseForReal() { _reallyClosing = true; Close(); }

    public void ShowFromTray()
    {
        Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
    }

    [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

    private void DarkFrame()
    {
        var h = new WindowInteropHelper(this).Handle;
        int dark = 1, round = 2;
        DwmSetWindowAttribute(h, 20, ref dark, 4);   // DWMWA_USE_IMMERSIVE_DARK_MODE
        DwmSetWindowAttribute(h, 33, ref round, 4);  // DWMWA_WINDOW_CORNER_PREFERENCE = round (Windows 11)
    }
}
