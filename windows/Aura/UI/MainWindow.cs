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

/// <summary>A page that draws under the floating sidebar and insets only its content.</summary>
public interface IInsetPage { double Inset { get; set; } }

/// <summary>The sidebar's SF Symbols, drawn as vectors.</summary>
internal static class SidebarIcons
{
    private static Geometry G(string d) { var g = Geometry.Parse(d); g.Freeze(); return g; }
    // play.circle.fill: a disc with the triangle knocked out.
    public static readonly Geometry NowPlaying = G("F0 M 9,0 A 9,9 0 1 1 8.99,0 Z M 7,5.2 L 7,12.8 L 13,9 Z");
    // music.note.list
    public static readonly Geometry Library = G("M 0,3 L 9,3 L 9,4.6 L 0,4.6 Z M 0,7.4 L 9,7.4 L 9,9 L 0,9 Z M 0,11.8 L 6,11.8 L 6,13.4 L 0,13.4 Z M 12,1 L 18,0 L 18,2.2 L 13.6,3 L 13.6,14 A 2.6,2.3 0 1 1 12,12 Z");
    // waveform
    public static readonly Geometry Waveform = G("M 0,7.5 L 1.4,7.5 L 1.4,10.5 L 0,10.5 Z M 3.2,5 L 4.6,5 L 4.6,13 L 3.2,13 Z M 6.4,1.5 L 7.8,1.5 L 7.8,16.5 L 6.4,16.5 Z M 9.6,4 L 11,4 L 11,14 L 9.6,14 Z M 12.8,0 L 14.2,0 L 14.2,18 L 12.8,18 Z M 16,6 L 17.4,6 L 17.4,12 L 16,12 Z");
    // rays
    public static readonly Geometry Rays = G("M 8.3,0 L 9.7,0 L 9.7,4 L 8.3,4 Z M 8.3,14 L 9.7,14 L 9.7,18 L 8.3,18 Z M 0,8.3 L 4,8.3 L 4,9.7 L 0,9.7 Z M 14,8.3 L 18,8.3 L 18,9.7 L 14,9.7 Z M 2.6,3.6 L 3.6,2.6 L 6.4,5.4 L 5.4,6.4 Z M 11.6,12.6 L 12.6,11.6 L 15.4,14.4 L 14.4,15.4 Z M 2.6,14.4 L 5.4,11.6 L 6.4,12.6 L 3.6,15.4 Z M 11.6,5.4 L 14.4,2.6 L 15.4,3.6 L 12.6,6.4 Z");
    // antenna.radiowaves.left.and.right
    public static readonly Geometry Antenna = G("M 8.2,8 L 9.8,8 L 10.6,18 L 7.4,18 Z M 9,4.6 A 2.2,2.2 0 1 1 8.99,4.6 Z M 4.6,2.2 L 5.7,3.2 A 6.4,6.4 0 0 0 5.7,12.4 L 4.6,13.4 A 7.9,7.9 0 0 1 4.6,2.2 Z M 13.4,2.2 A 7.9,7.9 0 0 1 13.4,13.4 L 12.3,12.4 A 6.4,6.4 0 0 0 12.3,3.2 Z M 1.8,0 L 2.9,1 A 10.4,10.4 0 0 0 2.9,14.6 L 1.8,15.6 A 11.9,11.9 0 0 1 1.8,0 Z M 16.2,0 A 11.9,11.9 0 0 1 16.2,15.6 L 15.1,14.6 A 10.4,10.4 0 0 0 15.1,1 Z");
    // sidebar.left (stroked)
    public static readonly Geometry Sidebar = G("M 2.5,0.5 L 15.5,0.5 A 2,2 0 0 1 17.5,2.5 L 17.5,11.5 A 2,2 0 0 1 15.5,13.5 L 2.5,13.5 A 2,2 0 0 1 0.5,11.5 L 0.5,2.5 A 2,2 0 0 1 2.5,0.5 Z M 6.5,0.5 L 6.5,13.5 M 2.5,3.5 L 4.5,3.5 M 2.5,5.5 L 4.5,5.5 M 2.5,7.5 L 4.5,7.5");
}

/// <summary>
/// The main window: dark, title bar hidden with caption buttons over the content, a translucent collapsible sidebar,
/// and a background of the blurred, drifting album cover tinted by its palette, with star dust and a dim visualizer.
/// </summary>
public sealed class MainWindow : Window
{
    public const double SidebarWidth = 218;   // 210 pt panel + 8 pt inset, as on the Mac
    private readonly Grid _root = new();
    private readonly Grid _content = new();
    private readonly Border _sidebar = new();
    private readonly Dictionary<PageId, FrameworkElement> _pages = new();
    private readonly Dictionary<PageId, RadioButton> _nav = new();
    private readonly Hud _hud = new();
    private readonly PlaybackKeys _keys;
    private readonly Image _miniArt = new() { Width = 36, Height = 36, Stretch = Stretch.UniformToFill };
    private readonly Border _miniArtFrame = new() { Width = 36, Height = 36, CornerRadius = new CornerRadius(6), ClipToBounds = true };
    private readonly ScaleTransform _miniPulse = new(1, 1, 18, 18);
    private readonly DropShadowEffect _miniGlow = new() { ShadowDepth = 0, BlurRadius = 12, Opacity = 0.5 };
    private readonly FrameworkElement _mini;
    private readonly TextBlock _miniTitle = Ui.Text("", 11, FontWeights.Bold);
    private readonly TextBlock _miniArtist = Ui.Text("", 10, null, "TextDimBrush");
    private PageId _page = PageId.NowPlaying;
    private bool _sidebarOpen = true;

    public MainWindow()
    {
        Title = "Aura";
        Width = 1180; Height = 760; MinWidth = 820; MinHeight = 560;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Background = new SolidColorBrush(Color.FromRgb(0x1E, 0x1E, 0x1E));   // macOS dark window background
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

        _mini = BuildMiniTile();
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
        CompositionTarget.Rendering += (_, _) =>
        {
            if (!IsVisible || _mini.Visibility != Visibility.Visible) return;
            var m = Audio.Motion.Shared.Sample();
            _miniPulse.ScaleX = _miniPulse.ScaleY = 1 + m.Kick * 0.06;
            _miniGlow.Opacity = 0.35 + m.Pulse * 0.5;
        };
        RefreshNowPlaying();
        Show(PageId.NowPlaying);
    }

    // ---------- Construction ----------

    private void BuildBody()
    {
        // Pages fill the whole window (the Now Playing background runs under the glass sidebar, as on the Mac);
        // each page keeps its content clear of the sidebar with an inset.
        _root.Children.Add(_content);

        // Floating sidebar panel (NavigationSplitView source list on macOS 26).
        _sidebar.Width = SidebarWidth - 8;
        _sidebar.HorizontalAlignment = HorizontalAlignment.Left;
        _sidebar.Margin = new Thickness(8);
        _sidebar.CornerRadius = new CornerRadius(18);
        _sidebar.Background = new SolidColorBrush(Color.FromArgb(178, 40, 40, 46));
        _sidebar.BorderBrush = new SolidColorBrush(Color.FromArgb(20, 255, 255, 255));
        _sidebar.BorderThickness = new Thickness(1);
        _sidebar.Effect = new DropShadowEffect { BlurRadius = 24, ShadowDepth = 4, Direction = 270, Opacity = 0.35 };
        var side = new DockPanel();
        var top = new Grid { Height = 44 };
        var collapse = SidebarToggle("Hide sidebar");
        collapse.HorizontalAlignment = HorizontalAlignment.Right;
        collapse.Margin = new Thickness(0, 8, 10, 0);
        top.Children.Add(collapse);
        DockPanel.SetDock(top, Dock.Top);
        side.Children.Add(top);

        DockPanel.SetDock(_mini, Dock.Bottom);
        side.Children.Add(_mini);

        var nav = new StackPanel { Margin = new Thickness(0, 0, 0, 0) };
        nav.Children.Add(NavItem(PageId.NowPlaying, SidebarIcons.NowPlaying, "Now Playing"));
        nav.Children.Add(NavItem(PageId.Library, SidebarIcons.Library, "Library"));
        nav.Children.Add(NavItem(PageId.Visualizer, SidebarIcons.Waveform, "Visualizer"));
        nav.Children.Add(NavItem(PageId.Glow, SidebarIcons.Rays, "Glow & Colors"));
        nav.Children.Add(NavItem(PageId.Sources, SidebarIcons.Antenna, "Sources & Lyrics"));
        side.Children.Add(nav);
        _sidebar.Child = side;
        _root.Children.Add(_sidebar);

        // Re-open button when the sidebar is collapsed.
        _reopen = SidebarToggle("Show sidebar");
        _reopen.HorizontalAlignment = HorizontalAlignment.Left;
        _reopen.VerticalAlignment = VerticalAlignment.Top;
        _reopen.Margin = new Thickness(14, 12, 0, 0);
        _reopen.Visibility = Visibility.Collapsed;
        _root.Children.Add(_reopen);
    }

    private Button SidebarToggle(string tip)
    {
        var b = Ui.IconButton("", ToggleSidebar, tip, 14);
        b.Width = 32; b.Height = 28;
        b.Content = new System.Windows.Shapes.Path { Data = SidebarIcons.Sidebar, Stroke = new SolidColorBrush(Color.FromArgb(170, 255, 255, 255)), StrokeThickness = 1.3, Width = 18, Height = 14, Stretch = Stretch.Fill };
        WindowChrome.SetIsHitTestVisibleInChrome(b, true);
        return b;
    }

    private Button _reopen = null!;

    private RadioButton NavItem(PageId id, Geometry icon, string label)
    {
        var sp = new StackPanel { Orientation = Orientation.Horizontal };
        var ic = new System.Windows.Shapes.Path { Data = icon, Width = 18, Height = 18, Stretch = Stretch.Uniform, VerticalAlignment = VerticalAlignment.Center };
        ic.SetBinding(System.Windows.Shapes.Shape.FillProperty, new System.Windows.Data.Binding("Tag") { RelativeSource = new System.Windows.Data.RelativeSource(System.Windows.Data.RelativeSourceMode.FindAncestor, typeof(RadioButton), 1) });
        sp.Children.Add(ic);
        var t = new TextBlock { Text = label, FontSize = 15, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(11, 0, 0, 0) };
        t.SetBinding(TextBlock.ForegroundProperty, new System.Windows.Data.Binding("Foreground") { RelativeSource = new System.Windows.Data.RelativeSource(System.Windows.Data.RelativeSourceMode.FindAncestor, typeof(RadioButton), 1) });
        sp.Children.Add(t);
        var r = new RadioButton { Content = sp };
        r.SetResourceReference(StyleProperty, "NavItem");
        r.Checked += (_, _) => Show(id);
        _nav[id] = r;
        return r;
    }

    /// <summary>MiniNowPlaying: pulsing 36 pt art, bold caption title and caption2 artist, padded 10.</summary>
    private FrameworkElement BuildMiniTile()
    {
        var g = new Grid { Margin = new Thickness(10, 10, 10, 12), Cursor = Cursors.Hand, Background = Brushes.Transparent };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition());
        _miniArtFrame.Child = _miniArt;
        _miniArtFrame.Background = new SolidColorBrush(Color.FromArgb(40, 255, 255, 255));
        var holder = new Grid { Width = 36, Height = 36, RenderTransform = _miniPulse, Effect = _miniGlow };
        holder.Children.Add(_miniArtFrame);
        g.Children.Add(holder);
        var txt = new StackPanel { Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        txt.Children.Add(_miniTitle);
        _miniArtist.Margin = new Thickness(0, 1, 0, 0);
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
        ApplyInset();
    }

    /// <summary>Left inset that keeps page content clear of the floating sidebar.</summary>
    public double Inset => _sidebarOpen ? SidebarWidth : 0;

    private void ApplyInset()
    {
        foreach (var (pid, p) in _pages)
        {
            if (p is IInsetPage ip) { ip.Inset = Inset; p.Margin = new Thickness(0); }
            else p.Margin = new Thickness(Inset, 0, 0, 0);
        }
    }

    public void ToggleSidebar()
    {
        _sidebarOpen = !_sidebarOpen;
        ApplyInset();
        _sidebar.Visibility = _sidebarOpen ? Visibility.Visible : Visibility.Collapsed;
        _reopen.Visibility = _sidebarOpen ? Visibility.Collapsed : Visibility.Visible;
    }

    // ---------- Now playing state ----------

    private void OnCenterChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(NowPlayingCenter.Track) or nameof(NowPlayingCenter.Artwork) or nameof(NowPlayingCenter.Palette))
            RefreshNowPlaying();
    }

    private void RefreshNowPlaying()
    {
        var c = NowPlayingCenter.Shared;
        _mini.Visibility = c.Track != null ? Visibility.Visible : Visibility.Hidden;
        _miniTitle.Text = c.Track?.Title ?? "";
        _miniArtist.Text = c.Track?.Artist ?? "";
        _miniArt.Source = c.Artwork;
        _miniGlow.Color = c.Palette.PrimaryColor;
        if (c.Artwork == null)
        {
            var p = c.Palette;
            _miniArtFrame.Background = new LinearGradientBrush(p.PrimaryColor, p.SecondaryColor, 45);
        }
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
