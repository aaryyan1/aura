using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using Aura.Audio;
using Aura.Core;
using Aura.Players;
using Microsoft.Win32;

namespace Aura.UI;

/// <summary>AudioMeter: the analyzer's bands as rounded bars, 50 pt tall, palette gradient from the bottom.</summary>
public sealed class AudioMeter : FrameworkElement
{
    public AudioMeter()
    {
        Height = 50;
        CompositionTarget.Rendering += (_, _) => { if (IsVisible) InvalidateVisual(); };
    }

    protected override void OnRender(DrawingContext dc)
    {
        var m = Motion.Shared.Sample();
        var p = NowPlayingCenter.Shared.Palette;
        var brush = new LinearGradientBrush(p.PrimaryColor, p.SecondaryColor, new Point(0, 1), new Point(0, 0)) { MappingMode = BrushMappingMode.Absolute, StartPoint = new Point(0, ActualHeight), EndPoint = new Point(0, 0) };
        double w = ActualWidth, h = ActualHeight;
        int n = m.Bands.Length;
        double bw = (w - 2 * (n - 1)) / n;
        for (int i = 0; i < n; i++)
        {
            double bh = Math.Max(2, Math.Clamp(m.Bands[i], 0, 1) * h);
            dc.DrawRoundedRectangle(brush, null, new Rect(i * (bw + 2), h - bh, Math.Max(1, bw), bh), 1.5, 1.5);
        }
    }
}

public static class SettingsPages
{
    private static readonly Dictionary<RimStyle, string> RimGlyphs = new()
    {
        [RimStyle.Plasma] = "\uE706", [RimStyle.Neon] = "\uE781", [RimStyle.Spectrum] = "\uE9D2", [RimStyle.Aurora] = "\uE9CA",
        [RimStyle.Ember] = "\uE945", [RimStyle.Pulse] = "\uE95E", [RimStyle.Starlight] = "\uE734", [RimStyle.Velvet] = "\uE790",
        [RimStyle.Lava] = "\uEB42", [RimStyle.Halo] = "\uEA3A", [RimStyle.Comets] = "\uE708", [RimStyle.Smoke] = "\uE9CA",
    };

    public static FrameworkElement Glow()
    {
        var (root, col) = MacForm.Page("Glow & Colors");
        var s = AppSettings.Shared;
        var c = NowPlayingCenter.Shared;

        var rim = new MacForm.Section("Rim Glow");
        rim.Add(MacForm.Toggle("Screen-edge glow", nameof(AppSettings.RimEnabled)));
        rim.Add(MacForm.Toggle("Only while music is playing", nameof(AppSettings.RimOnlyWhenPlaying)));
        rim.Add(MacForm.Toggle("Show on all displays", nameof(AppSettings.RimAllScreens)));
        col.Children.Add(rim);

        var style = new MacForm.Section("Style");
        var grid = new UniformGrid { Margin = new Thickness(0, 4, 0, 4) };
        var tiles = new List<(Border b, RimStyle st)>();
        void SyncTiles()
        {
            var p = c.Palette;
            foreach (var (b, st) in tiles)
            {
                bool on = s.RimStyle == st;
                b.Background = on ? new LinearGradientBrush(new GradientStopCollection { new(Color.FromArgb(140, p.PrimaryColor.R, p.PrimaryColor.G, p.PrimaryColor.B), 0), new(Color.FromArgb(140, p.SecondaryColor.R, p.SecondaryColor.G, p.SecondaryColor.B), 0.5), new(Color.FromArgb(140, p.AccentColor.R, p.AccentColor.G, p.AccentColor.B), 1) }, new Point(0, 0), new Point(1, 1)) : new SolidColorBrush(Color.FromArgb(15, 255, 255, 255));
                b.BorderBrush = new SolidColorBrush(Color.FromArgb((byte)(on ? 128 : 26), 255, 255, 255));
            }
        }
        foreach (var st in Enums.RimStyles)
        {
            var sp = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            var ic = new TextBlock { Text = RimGlyphs[st], FontFamily = Ui.IconFont, FontSize = 20, Foreground = Brushes.White, HorizontalAlignment = HorizontalAlignment.Center };
            sp.Children.Add(ic);
            var t = MacForm.Text(st.ToString(), 12, MacForm.Label, FontWeights.Medium);
            t.HorizontalAlignment = HorizontalAlignment.Center;
            t.Margin = new Thickness(0, 6, 0, 0);
            sp.Children.Add(t);
            var b = new Border { MinHeight = 64, CornerRadius = new CornerRadius(12), BorderThickness = new Thickness(1), Margin = new Thickness(5), Child = sp, Cursor = Cursors.Hand };
            var stc = st;
            b.MouseLeftButtonUp += (_, _) => { s.RimStyle = stc; SyncTiles(); };
            tiles.Add((b, st));
            grid.Children.Add(b);
        }
        // LazyVGrid(.adaptive(minimum: 110)): as many columns as fit.
        grid.SizeChanged += (_, e) => grid.Columns = Math.Max(1, (int)((e.NewSize.Width + 10) / 120));
        SyncTiles();
        c.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(NowPlayingCenter.Palette)) SyncTiles(); };
        style.Add(grid);
        style.Add(MacForm.Slider("Thickness", nameof(AppSettings.RimThickness), 10, 200, v => $"{v:0} pt"));
        style.Add(MacForm.Slider("Brightness", nameof(AppSettings.RimIntensity), 0.2, 1.5, v => $"{v * 100:0}%"));
        style.Add(MacForm.Slider("Glow speed", nameof(AppSettings.RimSpeed), 0.1, 3, v => $"{v:0.0}×"));
        col.Children.Add(style);

        var colors = new MacForm.Section("Colors");
        colors.Add(MacForm.Segmented("Color source", Enum.GetValues<ColorMode>(), m => m == ColorMode.Artwork ? "Album Artwork" : "Custom", () => s.ColorMode, m => s.ColorMode = m));
        var c1 = colors.Add(MacForm.ColorWell("Color 1", nameof(AppSettings.CustomColor1)));
        var c2 = colors.Add(MacForm.ColorWell("Color 2", nameof(AppSettings.CustomColor2)));
        var c3 = colors.Add(MacForm.ColorWell("Color 3", nameof(AppSettings.CustomColor3)));
        var dots = new StackPanel { Orientation = Orientation.Horizontal };
        var dotEls = new Ellipse[3];
        for (int i = 0; i < 3; i++)
        {
            dotEls[i] = new Ellipse { Width = 22, Height = 22, Margin = new Thickness(8, 0, 0, 0) };
            dots.Children.Add(dotEls[i]);
        }
        var fromArt = colors.Add(MacForm.Row("From current artwork", dots));
        void SyncColors()
        {
            bool custom = s.ColorMode == ColorMode.Custom;
            foreach (var r in new[] { c1, c2, c3 }) MacForm.Section.SetRowVisible(r, custom);
            MacForm.Section.SetRowVisible(fromArt, !custom);
            var p = c.Palette;
            var cols = new[] { p.PrimaryColor, p.SecondaryColor, p.AccentColor };
            for (int i = 0; i < 3; i++) { dotEls[i].Fill = new SolidColorBrush(cols[i]); dotEls[i].Effect = new System.Windows.Media.Effects.DropShadowEffect { Color = cols[i], BlurRadius = 12, ShadowDepth = 0, Opacity = 0.9 }; }
        }
        s.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(AppSettings.ColorMode)) SyncColors(); };
        c.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(NowPlayingCenter.Palette)) SyncColors(); };
        col.Children.Add(colors);
        colors.Loaded += (_, _) => SyncColors();

        var audio = new MacForm.Section("Audio", "Aura listens to what your PC is playing (Windows audio loopback, no permission needed). Music played in Aura's own Library is analyzed directly.");
        audio.Add(MacForm.Toggle("React to system audio", nameof(AppSettings.AudioReactive)));
        audio.Add(MacForm.Slider("Sensitivity", nameof(AppSettings.Sensitivity), 0.3, 2.5, v => $"{v:0.0}×"));
        var meterBox = new StackPanel();
        meterBox.Children.Add(new AudioMeter());
        var live = MacForm.Text("", 11, MacForm.Secondary);
        live.Margin = new Thickness(0, 6, 0, 0);
        meterBox.Children.Add(live);
        CompositionTarget.Rendering += (_, _) => { if (live.IsVisible) live.Text = Motion.Shared.Sample().IsLive ? "Live audio" : "No audio signal — using a gentle simulated pulse"; };
        audio.Add(meterBox);
        col.Children.Add(audio);

        var art = new MacForm.Section("Artwork Effects");
        art.Add(MacForm.Toggle("3D tilt that follows the mouse", nameof(AppSettings.ArtTilt)));
        art.Add(MacForm.Toggle("Slow zoom and drift (Ken Burns)", nameof(AppSettings.ArtKenBurns)));
        art.Add(MacForm.Toggle("Mirrored reflection", nameof(AppSettings.ArtReflection)));
        art.Add(MacForm.Toggle("Vinyl record slides out while playing", nameof(AppSettings.ArtVinyl)));
        art.Add(MacForm.Toggle("3D star dust with beat bursts", nameof(AppSettings.StarDust)));
        col.Children.Add(art);

        var viz = new MacForm.Section("Visualizer");
        viz.Add(MacForm.Picker("Mode", Enums.Modes, m => m.Name(), () => s.VisualizerMode, m => s.VisualizerMode = m));
        viz.Add(MacForm.Slider("Visualizer speed", nameof(AppSettings.VizSpeed), 0.2, 2.5, v => $"{v:0.0}×"));
        viz.Add(MacForm.Picker("Lyrics over visuals", Enum.GetValues<StageLyricsStyle>(), st => st.Name(), () => s.StageLyricsStyle, st => s.StageLyricsStyle = st));
        viz.Add(MacForm.Picker("Lyrics font", Enum.GetValues<LyricsFont>(), f => f.Name(), () => s.LyricsFont, f => s.LyricsFont = f, f => f.Face().family));
        viz.Add(MacForm.Slider("Lyrics size", nameof(AppSettings.StageLyricsScale), 0.7, 1.5, v => $"{v:0.0}×"));
        viz.Add(MacForm.Toggle("Animated background behind Now Playing", nameof(AppSettings.BackgroundVisuals)));
        viz.Add(MacForm.Button("Launch Full-Screen Visualizer", () => FullscreenWindow.Toggle()));
        col.Children.Add(viz);
        return root;
    }

    public static FrameworkElement Sources()
    {
        var (root, col) = MacForm.Page("Sources & Lyrics");
        var s = AppSettings.Shared;
        var c = NowPlayingCenter.Shared;

        var status = new MacForm.Section("Status");
        var from = MacForm.Text("—", 13, MacForm.Secondary);
        status.Add(MacForm.Row("Now playing from", from));
        var detected = MacForm.Text("", 13, MacForm.Secondary);
        status.Add(MacForm.Row("Players found", detected));
        var hintRow = new StackPanel { Orientation = Orientation.Horizontal };
        var warn = new SolidColorBrush(Color.FromRgb(0xFF, 0x9F, 0x0A));
        hintRow.Children.Add(new TextBlock { Text = "\uE7BA", FontFamily = Ui.IconFont, FontSize = 13, Foreground = warn, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) });
        var hintText = MacForm.Text("", 13, warn);
        hintText.TextWrapping = TextWrapping.Wrap;
        hintRow.Children.Add(hintText);
        status.Add(hintRow);
        void Status()
        {
            from.Text = c.Source is SourceKind k ? (c.SourceDetail.Length == 0 || c.SourceDetail == k.Name() ? k.Name() : $"{k.Name()} ({c.SourceDetail})") : "—";
            detected.Text = c.Detected.Count > 0 ? string.Join(", ", c.Detected) : "None yet — start some music";
            hintText.Text = c.Hint ?? "";
            MacForm.Section.SetRowVisible(hintRow, !string.IsNullOrEmpty(c.Hint));
        }
        c.PropertyChanged += (_, e) => { if (e.PropertyName is nameof(NowPlayingCenter.Detected) or nameof(NowPlayingCenter.Source) or nameof(NowPlayingCenter.SourceDetail) or nameof(NowPlayingCenter.Hint)) Status(); };
        status.Loaded += (_, _) => Status();
        col.Children.Add(status);

        var apps = new MacForm.Section("Apps", "Aura follows whatever is playing through the Windows media controls (the same ones the volume flyout shows). No setup or permissions needed.");
        apps.Add(MacForm.Toggle("Spotify", nameof(AppSettings.SrcSpotify)));
        apps.Add(MacForm.Toggle("Apple Music", nameof(AppSettings.SrcAppleMusic)));
        apps.Add(MacForm.Toggle("Other media apps (Tidal, Deezer, VLC, Media Player…)", nameof(AppSettings.SrcOtherApps)));
        col.Children.Add(apps);

        var yt = new MacForm.Section("YouTube Music");
        yt.Add(MacForm.Toggle("YouTube Music in a browser", nameof(AppSettings.SrcYouTubeBrowser)));
        yt.Add(MacForm.Note("Works with Chrome, Edge, Brave, Opera, Vivaldi and Firefox through the Windows media controls: title, artist, artwork and play/pause. Timing comes from the browser when it reports it."));
        yt.Add(MacForm.Toggle("Music videos in a browser (YouTube)", nameof(AppSettings.SrcYouTubeVideo)));
        yt.Add(MacForm.Note("Aura reads the song and artist from the video's title and finds its lyrics. Windows doesn't say which site a tab is on, so videos from other sites show up here too."));
        yt.Add(MacForm.Toggle("YouTube Music desktop app", nameof(AppSettings.SrcYouTubeDesktop)));
        var conn = new Grid();
        conn.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        conn.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(80) });
        conn.ColumnDefinitions.Add(new ColumnDefinition());
        conn.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        conn.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(220) });
        var port = new TextBox { Text = s.YtDesktopPort.ToString(), Margin = new Thickness(8, 0, 0, 0), Height = 24, VerticalAlignment = VerticalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center, Padding = new Thickness(6, 0, 6, 0) };
        port.LostFocus += (_, _) => { if (int.TryParse(port.Text, out var pp) && pp is > 0 and < 65536) s.YtDesktopPort = pp; port.Text = s.YtDesktopPort.ToString(); };
        var tok = new PasswordBox { Password = s.YtDesktopToken, Margin = new Thickness(8, 0, 0, 0), Height = 24, VerticalAlignment = VerticalAlignment.Center, BorderThickness = new Thickness(1), Foreground = Brushes.White, Background = new SolidColorBrush(Color.FromArgb(34, 255, 255, 255)), BorderBrush = new SolidColorBrush(Color.FromArgb(30, 255, 255, 255)), CaretBrush = Brushes.White, Padding = new Thickness(6, 3, 6, 3), VerticalContentAlignment = VerticalAlignment.Center };
        tok.LostFocus += (_, _) => s.YtDesktopToken = tok.Password;
        var pl = MacForm.Text("API port"); var tl = MacForm.Text("Token");
        pl.VerticalAlignment = tl.VerticalAlignment = VerticalAlignment.Center;
        tl.Margin = new Thickness(16, 0, 0, 0);
        Grid.SetColumn(port, 1); Grid.SetColumn(tl, 3); Grid.SetColumn(tok, 4);
        conn.Children.Add(pl); conn.Children.Add(port); conn.Children.Add(tl); conn.Children.Add(tok);
        yt.Add(conn);
        yt.Add(MacForm.Note("For the open-source YouTube Music desktop app (th-ch): enable Plugins › API Server. Set its authorization to “No authorization”, or paste an access token here."));
        col.Children.Add(yt);

        var ly = new MacForm.Section("Lyrics");
        ly.Add(MacForm.Toggle("Floating desktop lyrics", nameof(AppSettings.FloatingLyrics)));
        ly.Add(MacForm.Segmented("Position", Enum.GetValues<LyricsPosition>(), p => p.ToString(), () => s.FloatingLyricsPosition, p => s.FloatingLyricsPosition = p));
        ly.Add(MacForm.Slider("Text size", nameof(AppSettings.FloatingLyricsSize), 18, 60, v => $"{v:0} pt"));
        ly.Add(MacForm.Segmented("Timing", Enum.GetValues<LyricsTimingMode>(), m => m.Name(), () => s.LyricsTiming, m => s.LyricsTiming = m));
        ly.Add(MacForm.Toggle("Auto-sync lyrics to the singer's voice", nameof(AppSettings.LyricsAutoSync)));
        ly.Add(MacForm.Note("Aura listens to the vocals (on this PC, nothing is recorded) to line each song's lyrics up, and remembers it. Fine-tune any song with − / + next to the lyrics; your setting is kept for that song."));
        ly.Add(MacForm.Note("Synced lyrics come from LRCLIB (lrclib.net), or from an .lrc file next to a local song."));
        col.Children.Add(ly);

        var keys = new MacForm.Section("Keyboard", "Space play/pause · ↑↓ volume · ←→ previous/next (hold to seek) · Shift+←→ 10 s · Ctrl+Shift+F full screen · Ctrl+Shift+G glow · Ctrl+Shift+L floating lyrics · Ctrl+O open files");
        keys.Add(MacForm.Row("Aura for Windows", MacForm.Text("Version " + (typeof(App).Assembly.GetName().Version is { } v ? $"{v.Major}.{v.Minor}.{v.Build}" : "1.0"), 13, MacForm.Secondary)));
        col.Children.Add(keys);
        return root;
    }

    /// <summary>LibraryView: a table (speaker, Title, Artist, Album, Time) with search and Add buttons in the toolbar.</summary>
    public static FrameworkElement Library()
    {
        var player = NowPlayingCenter.Shared.LocalPlayer;
        var root = new Grid { AllowDrop = true, Background = Brushes.Transparent };
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(NowPlayingPage.TitleBar + 12) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        // Toolbar: title left; Add Files, Add Folder and search on the right (clear of the caption buttons).
        var title = MacForm.Text("Library", 15, MacForm.Label, FontWeights.Bold);
        title.Margin = new Thickness(22, 4, 0, 0);
        root.Children.Add(title);
        var tools = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 4, 160, 0) };
        Button Tool(string glyph, string tip, Action a)
        {
            var b = Ui.IconButton(glyph, a, tip, 14);
            b.Width = 34; b.Height = 28;
            System.Windows.Shell.WindowChrome.SetIsHitTestVisibleInChrome(b, true);
            return b;
        }
        tools.Children.Add(Tool("\uE710", "Add Files", OpenFiles));
        tools.Children.Add(Tool("\uE8F4", "Add Folder", OpenFolder));
        var searchBox = new Grid { Width = 190, Margin = new Thickness(10, 0, 0, 0) };
        var search = new TextBox { Padding = new Thickness(26, 4, 8, 4) };
        System.Windows.Shell.WindowChrome.SetIsHitTestVisibleInChrome(search, true);
        var mag = new TextBlock { Text = "\uE721", FontFamily = Ui.IconFont, FontSize = 12, Foreground = MacForm.Secondary, IsHitTestVisible = false, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(9, 0, 0, 0) };
        var ph = MacForm.Text("Search", 13, MacForm.Secondary);
        ph.IsHitTestVisible = false; ph.Margin = new Thickness(27, 0, 0, 0);
        search.TextChanged += (_, _) => ph.Visibility = search.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        searchBox.Children.Add(search); searchBox.Children.Add(mag); searchBox.Children.Add(ph);
        tools.Children.Add(searchBox);
        root.Children.Add(tools);

        // Table header.
        var header = TableRow(new[] { "", "Title", "Artist", "Album", "Time" }, true);
        header.Margin = new Thickness(10, 0, 10, 0);
        Grid.SetRow(header, 1);
        root.Children.Add(header);

        var view = (System.ComponentModel.ICollectionView)System.Windows.Data.CollectionViewSource.GetDefaultView(player.Queue);
        var list = new ListBox
        {
            ItemsSource = player.Queue, Background = Brushes.Transparent, BorderThickness = new Thickness(0),
            SelectionMode = SelectionMode.Extended, HorizontalContentAlignment = HorizontalAlignment.Stretch, Margin = new Thickness(10, 0, 10, 10),
            AlternationCount = 2,
        };
        search.TextChanged += (_, _) =>
        {
            var q = search.Text.Trim();
            view.Filter = q.Length == 0 ? null : o => o is LibraryItem it && $"{it.Title} {it.Artist} {it.Album}".Contains(q, StringComparison.CurrentCultureIgnoreCase);
        };
        ScrollViewer.SetHorizontalScrollBarVisibility(list, ScrollBarVisibility.Disabled);
        list.ItemTemplate = RowTemplate();
        list.ItemContainerStyle = RowStyle();
        list.MouseDoubleClick += (_, _) => { if (list.SelectedItem is LibraryItem it) player.Play(player.Queue.IndexOf(it)); };
        list.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter && list.SelectedItem is LibraryItem it) { player.Play(player.Queue.IndexOf(it)); e.Handled = true; }
            if (e.Key == Key.Delete) { player.Remove(list.SelectedItems.Cast<LibraryItem>().ToList()); e.Handled = true; }
        };
        var cm = new ContextMenu();
        var playItem = new MenuItem { Header = "Play" };
        playItem.Click += (_, _) => { if (list.SelectedItem is LibraryItem it) player.Play(player.Queue.IndexOf(it)); };
        var removeItem = new MenuItem { Header = "Remove from Library" };
        removeItem.Click += (_, _) => player.Remove(list.SelectedItems.Cast<LibraryItem>().ToList());
        var showItem = new MenuItem { Header = "Show in File Explorer" };
        showItem.Click += (_, _) => { if (list.SelectedItem is LibraryItem it) System.Diagnostics.Process.Start("explorer.exe", $"/select,\"{it.Path}\""); };
        cm.Items.Add(playItem); cm.Items.Add(removeItem); cm.Items.Add(showItem);
        list.ContextMenu = cm;
        Grid.SetRow(list, 2);
        root.Children.Add(list);

        // Empty state.
        var empty = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        empty.Children.Add(new TextBlock { Text = "\uE896", FontFamily = Ui.IconFont, FontSize = 44, Foreground = MacForm.Label, HorizontalAlignment = HorizontalAlignment.Center });
        var et = MacForm.Text("Drop music files or folders here", 22, MacForm.Label, FontWeights.Bold);
        et.HorizontalAlignment = HorizontalAlignment.Center; et.Margin = new Thickness(0, 14, 0, 0);
        empty.Children.Add(et);
        var es = MacForm.Text("MP3, AAC/M4A, FLAC, WAV, AIFF, WMA and OGG. Lyrics are picked up from matching .lrc files.", 13, MacForm.Secondary);
        es.HorizontalAlignment = HorizontalAlignment.Center; es.Margin = new Thickness(0, 14, 0, 0);
        empty.Children.Add(es);
        var eb = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 14, 0, 0) };
        eb.Children.Add(MacForm.Button("Add Files…", OpenFiles));
        var ef = MacForm.Button("Add Folder…", OpenFolder); ef.Margin = new Thickness(8, 0, 0, 0);
        eb.Children.Add(ef);
        empty.Children.Add(eb);
        Grid.SetRow(empty, 1); Grid.SetRowSpan(empty, 2);
        root.Children.Add(empty);
        void Empty()
        {
            bool none = player.Queue.Count == 0;
            empty.Visibility = none ? Visibility.Visible : Visibility.Collapsed;
            list.Visibility = header.Visibility = searchBox.Visibility = none ? Visibility.Collapsed : Visibility.Visible;
        }
        player.Queue.CollectionChanged += (_, _) => root.Dispatcher.BeginInvoke(Empty);
        Empty();

        // Drop target highlight: a palette-coloured rounded outline.
        var drop = new Border { CornerRadius = new CornerRadius(12), BorderThickness = new Thickness(3), Margin = new Thickness(6), IsHitTestVisible = false, Visibility = Visibility.Collapsed };
        Grid.SetRowSpan(drop, 3);
        root.Children.Add(drop);
        root.DragEnter += (_, _) => { drop.BorderBrush = new SolidColorBrush(NowPlayingCenter.Shared.Palette.PrimaryColor); drop.Visibility = Visibility.Visible; };
        root.DragLeave += (_, _) => drop.Visibility = Visibility.Collapsed;
        root.Drop += (_, e) =>
        {
            drop.Visibility = Visibility.Collapsed;
            if (e.Data.GetData(DataFormats.FileDrop) is string[] files) player.AddFiles(files);
        };
        root.DragOver += (_, e) => { e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None; e.Handled = true; };
        return root;
    }

    private static readonly GridLength[] Cols = { new(22), new(2, GridUnitType.Star), new(1.4, GridUnitType.Star), new(1.4, GridUnitType.Star), new(60) };

    private static Grid TableRow(string[] cells, bool header)
    {
        var g = new Grid { Height = 28 };
        foreach (var w in Cols) g.ColumnDefinitions.Add(new ColumnDefinition { Width = w });
        for (int i = 0; i < cells.Length; i++)
        {
            var t = MacForm.Text(cells[i], 13, header ? MacForm.Secondary : MacForm.Label, header ? FontWeights.Medium : FontWeights.Normal);
            t.Margin = new Thickness(8, 0, 8, 0);
            if (i == 4) t.HorizontalAlignment = HorizontalAlignment.Left;
            Grid.SetColumn(t, i);
            g.Children.Add(t);
            if (header && i > 0) g.Children.Add(new Rectangle { Width = 1, Fill = MacForm.Divider, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 6, 0, 6), Tag = i });
        }
        foreach (var r in g.Children.OfType<Rectangle>().ToList()) Grid.SetColumn(r, (int)r.Tag);
        if (header) g.Children.Add(new Rectangle { Height = 1, Fill = MacForm.Divider, VerticalAlignment = VerticalAlignment.Bottom });
        Grid.SetColumnSpan(g.Children[^1], 5);
        return g;
    }

    public static void OpenFiles()
    {
        var dlg = new OpenFileDialog
        {
            Multiselect = true, Title = "Add songs to Aura",
            Filter = "Audio|" + string.Join(";", LocalPlayer.Extensions.Select(x => "*" + x)) + "|All files|*.*",
        };
        if (dlg.ShowDialog() == true)
        {
            var p = NowPlayingCenter.Shared.LocalPlayer;
            int before = p.Queue.Count;
            p.AddFiles(dlg.FileNames);
            if (p.Current == null && p.Queue.Count > before) p.Play(before);
        }
    }

    public static void OpenFolder()
    {
        var dlg = new OpenFolderDialog { Title = "Add a music folder to Aura", Multiselect = true };
        if (dlg.ShowDialog() == true) NowPlayingCenter.Shared.LocalPlayer.AddFiles(dlg.FolderNames);
    }

    private static DataTemplate RowTemplate()
    {
        var t = new DataTemplate(typeof(LibraryItem));
        var g = new FrameworkElementFactory(typeof(Grid));
        foreach (var w in Cols)
        {
            var cd = new FrameworkElementFactory(typeof(ColumnDefinition));
            cd.SetValue(ColumnDefinition.WidthProperty, w);
            g.AppendChild(cd);
        }
        var playing = new FrameworkElementFactory(typeof(TextBlock));
        playing.SetValue(TextBlock.TextProperty, "\uE995");
        playing.SetValue(TextBlock.FontFamilyProperty, Ui.IconFont);
        playing.SetValue(TextBlock.FontSizeProperty, 11.0);
        playing.SetValue(TextBlock.VerticalAlignmentProperty, VerticalAlignment.Center);
        playing.SetValue(TextBlock.HorizontalAlignmentProperty, HorizontalAlignment.Center);
        playing.SetResourceReference(TextBlock.ForegroundProperty, "AccentBrush");
        playing.SetBinding(UIElement.VisibilityProperty, new Binding(nameof(LibraryItem.IsCurrent)) { Converter = new BooleanToVisibilityConverter() });
        g.AppendChild(playing);

        FrameworkElementFactory Cell(string path, int col, Brush brush, bool mono = false)
        {
            var f = new FrameworkElementFactory(typeof(TextBlock));
            f.SetBinding(TextBlock.TextProperty, new Binding(path));
            f.SetValue(Grid.ColumnProperty, col);
            f.SetValue(TextBlock.FontSizeProperty, 13.0);
            f.SetValue(TextBlock.FontFamilyProperty, Ui.UiFont);
            f.SetValue(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis);
            f.SetValue(TextBlock.VerticalAlignmentProperty, VerticalAlignment.Center);
            f.SetValue(TextBlock.MarginProperty, new Thickness(8, 0, 8, 0));
            f.SetValue(TextBlock.ForegroundProperty, brush);
            if (mono) f.SetValue(System.Windows.Documents.Typography.NumeralAlignmentProperty, FontNumeralAlignment.Tabular);
            return f;
        }
        g.AppendChild(Cell(nameof(LibraryItem.Title), 1, MacForm.Label));
        g.AppendChild(Cell(nameof(LibraryItem.Artist), 2, MacForm.Label));
        g.AppendChild(Cell(nameof(LibraryItem.Album), 3, MacForm.Label));
        g.AppendChild(Cell(nameof(LibraryItem.DurationText), 4, MacForm.Secondary, true));
        t.VisualTree = g;
        return t;
    }

    private static Style RowStyle()
    {
        var st = new Style(typeof(ListBoxItem));
        var tpl = new ControlTemplate(typeof(ListBoxItem));
        var bd = new FrameworkElementFactory(typeof(Border), "bd");
        bd.SetValue(Border.HeightProperty, 24.0);
        bd.SetValue(Border.CornerRadiusProperty, new CornerRadius(5));
        bd.SetValue(Border.BackgroundProperty, Brushes.Transparent);
        bd.AppendChild(new FrameworkElementFactory(typeof(ContentPresenter)));
        tpl.VisualTree = bd;
        var alt = new Trigger { Property = ItemsControl.AlternationIndexProperty, Value = 1 };
        alt.Setters.Add(new Setter(Border.BackgroundProperty, new SolidColorBrush(Color.FromArgb(10, 255, 255, 255)), "bd"));
        var sel = new Trigger { Property = ListBoxItem.IsSelectedProperty, Value = true };
        sel.Setters.Add(new Setter(Border.BackgroundProperty, new SolidColorBrush(Color.FromRgb(0x0A, 0x5F, 0xCC)), "bd"));
        tpl.Triggers.Add(alt);
        tpl.Triggers.Add(sel);
        st.Setters.Add(new Setter(Control.TemplateProperty, tpl));
        st.Setters.Add(new Setter(Control.FocusVisualStyleProperty, null));
        return st;
    }
}
