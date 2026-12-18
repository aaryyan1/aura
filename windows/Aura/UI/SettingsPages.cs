using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using Aura.Audio;
using Aura.Core;
using Aura.Players;
using Microsoft.Win32;

namespace Aura.UI;

/// <summary>Live audio meter: 64 bands from the analyzer, through Motion.</summary>
public sealed class AudioMeter : FrameworkElement
{
    public AudioMeter()
    {
        Height = 70;
        CompositionTarget.Rendering += (_, _) => { if (IsVisible) InvalidateVisual(); };
    }

    protected override void OnRender(DrawingContext dc)
    {
        var m = Motion.Shared.Sample();
        var p = NowPlayingCenter.Shared.Palette;
        double w = ActualWidth, h = ActualHeight;
        int n = m.Bands.Length;
        double bw = w / n;
        for (int i = 0; i < n; i++)
        {
            double v = Math.Clamp(m.Bands[i], 0, 1);
            double bh = Math.Max(2, v * h);
            var c = Color.FromArgb(230,
                (byte)(p.PrimaryColor.R + (p.SecondaryColor.R - p.PrimaryColor.R) * i / n),
                (byte)(p.PrimaryColor.G + (p.SecondaryColor.G - p.PrimaryColor.G) * i / n),
                (byte)(p.PrimaryColor.B + (p.SecondaryColor.B - p.PrimaryColor.B) * i / n));
            dc.DrawRoundedRectangle(new SolidColorBrush(c), null, new Rect(i * bw + 1, h - bh, Math.Max(1, bw - 2), bh), 1.5, 1.5);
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
        var (root, col) = Ui.Page("Glow & Colors");
        var s = AppSettings.Shared;

        var glow = Ui.Section("Screen glow", "A click-through glowing border around the edges of your screens, coloured from the album art and pulsing with the music.");
        glow.Children.Add(Ui.Switch("Show the screen glow", nameof(AppSettings.RimEnabled)));
        var grid = new WrapPanel { Margin = new Thickness(0, 10, 0, 6) };
        foreach (var style in Enums.RimStyles)
        {
            var sp = new StackPanel { Width = 92 };
            sp.Children.Add(Ui.Icon(RimGlyphs[style], 20));
            var t = Ui.Text(style.ToString(), 13, FontWeights.SemiBold);
            t.Margin = new Thickness(0, 6, 0, 0);
            sp.Children.Add(t);
            var st = style;
            grid.Children.Add(Ui.Tile(sp, s.RimStyle == style, () => s.RimStyle = st, "rim"));
        }
        glow.Children.Add(grid);
        glow.Children.Add(Ui.Slider("Thickness", nameof(AppSettings.RimThickness), 10, 160, v => $"{v:0} px"));
        glow.Children.Add(Ui.Slider("Intensity", nameof(AppSettings.RimIntensity), 0.1, 1.5, v => $"{v * 100:0}%"));
        glow.Children.Add(Ui.Slider("Speed", nameof(AppSettings.RimSpeed), 0.2, 2.5, v => $"{v:0.0}×"));
        glow.Children.Add(Ui.Switch("Only while music is playing", nameof(AppSettings.RimOnlyWhenPlaying)));
        glow.Children.Add(Ui.Switch("On all screens", nameof(AppSettings.RimAllScreens)));
        col.Children.Add(Ui.Card(glow));

        var colors = Ui.Section("Colours", "Everything takes its colours from the current album cover, or from your own three colours.");
        var modeRow = new StackPanel { Orientation = Orientation.Horizontal };
        var customRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 0) };
        foreach (ColorMode cm in Enum.GetValues<ColorMode>())
        {
            var m = cm;
            modeRow.Children.Add(Ui.Tile(Ui.Text(cm == ColorMode.Artwork ? "Album Art" : "Custom", 13, FontWeights.SemiBold), s.ColorMode == cm,
                () => { s.ColorMode = m; customRow.IsEnabled = m == ColorMode.Custom; customRow.Opacity = m == ColorMode.Custom ? 1 : 0.4; }, "cmode"));
        }
        colors.Children.Add(modeRow);
        foreach (var prop in new[] { nameof(AppSettings.CustomColor1), nameof(AppSettings.CustomColor2), nameof(AppSettings.CustomColor3) })
            customRow.Children.Add(ColorSwatch(prop));
        customRow.IsEnabled = s.ColorMode == ColorMode.Custom;
        customRow.Opacity = customRow.IsEnabled ? 1 : 0.4;
        colors.Children.Add(customRow);
        col.Children.Add(Ui.Card(colors));

        var audio = Ui.Section("Audio", "Aura listens to what your PC is playing (WASAPI loopback) so visuals follow the beat. With no signal it falls back to a gentle simulated pulse.");
        audio.Children.Add(Ui.Switch("React to system audio", nameof(AppSettings.AudioReactive)));
        audio.Children.Add(Ui.Slider("Sensitivity", nameof(AppSettings.Sensitivity), 0.3, 2.5, v => $"{v:0.0}×"));
        var meter = new AudioMeter { Margin = new Thickness(0, 10, 0, 0) };
        audio.Children.Add(meter);
        var live = Ui.Text("", 12, null, "TextFaintBrush");
        live.Margin = new Thickness(0, 6, 0, 0);
        audio.Children.Add(live);
        CompositionTarget.Rendering += (_, _) => { if (live.IsVisible) live.Text = Motion.Shared.Sample().IsLive ? "Live audio" : "No audio signal — simulated pulse"; };
        col.Children.Add(Ui.Card(audio));

        var art = Ui.Section("Now Playing effects");
        art.Children.Add(Ui.Switch("Tilt the cover toward the mouse", nameof(AppSettings.ArtTilt)));
        art.Children.Add(Ui.Switch("Slow zoom (Ken Burns)", nameof(AppSettings.ArtKenBurns)));
        art.Children.Add(Ui.Switch("Vinyl record", nameof(AppSettings.ArtVinyl)));
        art.Children.Add(Ui.Switch("Reflection", nameof(AppSettings.ArtReflection)));
        art.Children.Add(Ui.Switch("Star dust", nameof(AppSettings.StarDust)));
        art.Children.Add(Ui.Switch("Visualizer behind the window", nameof(AppSettings.BackgroundVisuals)));
        col.Children.Add(Ui.Card(art));
        return root;
    }

    private static FrameworkElement ColorSwatch(string prop)
    {
        var s = AppSettings.Shared;
        string Get() => (string)typeof(AppSettings).GetProperty(prop)!.GetValue(s)!;
        var sw = new Border { Width = 34, Height = 34, CornerRadius = new CornerRadius(17), BorderThickness = new Thickness(2), BorderBrush = new SolidColorBrush(Color.FromArgb(70, 255, 255, 255)), Margin = new Thickness(0, 0, 10, 0), Cursor = Cursors.Hand };
        var box = new TextBox { Width = 90, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 22, 0), Text = Get() };
        void Sync() { sw.Background = new SolidColorBrush(AppSettings.ParseHex(Get())); box.Text = Get(); }
        Sync();
        box.LostFocus += (_, _) => Apply(box.Text);
        box.KeyDown += (_, e) => { if (e.Key == Key.Enter) Apply(box.Text); };
        void Apply(string text)
        {
            var t = text.Trim();
            if (!t.StartsWith('#')) t = "#" + t;
            if (t.Length == 7 && uint.TryParse(t[1..], System.Globalization.NumberStyles.HexNumber, null, out _))
                typeof(AppSettings).GetProperty(prop)!.SetValue(s, t.ToUpperInvariant());
            Sync();
        }
        sw.MouseLeftButtonUp += (_, _) =>
        {
            using var dlg = new System.Windows.Forms.ColorDialog { FullOpen = true, Color = System.Drawing.ColorTranslator.FromHtml(Get()) };
            if (dlg.ShowDialog() == System.Windows.Forms.DialogResult.OK)
            {
                Apply($"#{dlg.Color.R:X2}{dlg.Color.G:X2}{dlg.Color.B:X2}");
            }
        };
        var sp = new StackPanel { Orientation = Orientation.Horizontal };
        sp.Children.Add(sw);
        sp.Children.Add(box);
        return sp;
    }

    public static FrameworkElement Sources()
    {
        var (root, col) = Ui.Page("Sources & Lyrics");
        var s = AppSettings.Shared;
        var c = NowPlayingCenter.Shared;

        var src = Ui.Section("Music sources", "Aura reads whatever is playing through the Windows media controls — no setup needed. Turn off anything you don't want it to follow.");
        var status = Ui.Text("", 13, null, "TextDimBrush");
        status.TextWrapping = TextWrapping.Wrap;
        status.TextTrimming = TextTrimming.None;
        status.Margin = new Thickness(0, 0, 0, 8);
        void Status()
        {
            var active = c.Source is SourceKind k ? $"Following: {(c.SourceDetail.Length > 0 ? c.SourceDetail : k.Name())}" : "Nothing playing right now.";
            var det = c.Detected.Count > 0 ? "Detected: " + string.Join(", ", c.Detected) : "No players detected yet — start some music.";
            status.Text = active + "\n" + det;
        }
        Status();
        c.PropertyChanged += (_, e) => { if (e.PropertyName is nameof(NowPlayingCenter.Detected) or nameof(NowPlayingCenter.Source) or nameof(NowPlayingCenter.SourceDetail)) Status(); };
        src.Children.Add(status);
        src.Children.Add(Ui.Switch("Spotify", nameof(AppSettings.SrcSpotify)));
        src.Children.Add(Ui.Switch("YouTube Music & other tabs in Chrome, Edge, Brave, Firefox…", nameof(AppSettings.SrcYouTubeBrowser)));
        src.Children.Add(Ui.Switch("Apple Music for Windows", nameof(AppSettings.SrcAppleMusic)));
        src.Children.Add(Ui.Switch("Other media apps (Tidal, Deezer, VLC, Groove…)", nameof(AppSettings.SrcOtherApps)));
        src.Children.Add(Ui.Switch("YouTube Music desktop app (th-ch)", nameof(AppSettings.SrcYouTubeDesktop), "Turn on its API Server plugin for exact timing and full-size covers."));
        var yt = new Grid { Margin = new Thickness(0, 6, 0, 0) };
        yt.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(70) });
        yt.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(110) });
        yt.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(70) });
        yt.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var portL = Ui.Text("Port", 13, null, "TextDimBrush"); portL.VerticalAlignment = VerticalAlignment.Center;
        var port = new TextBox { Text = s.YtDesktopPort.ToString() };
        port.LostFocus += (_, _) => { if (int.TryParse(port.Text, out var p) && p is > 0 and < 65536) s.YtDesktopPort = p; port.Text = s.YtDesktopPort.ToString(); };
        var tokL = Ui.Text("Token", 13, null, "TextDimBrush"); tokL.VerticalAlignment = VerticalAlignment.Center; tokL.Margin = new Thickness(16, 0, 0, 0);
        var tok = new TextBox();
        tok.SetBinding(TextBox.TextProperty, new Binding(nameof(AppSettings.YtDesktopToken)) { Source = s, Mode = BindingMode.TwoWay, UpdateSourceTrigger = UpdateSourceTrigger.LostFocus });
        Grid.SetColumn(port, 1); Grid.SetColumn(tokL, 2); Grid.SetColumn(tok, 3);
        yt.Children.Add(portL); yt.Children.Add(port); yt.Children.Add(tokL); yt.Children.Add(tok);
        src.Children.Add(yt);
        col.Children.Add(Ui.Card(src));

        var fl = Ui.Section("Floating lyrics", "A click-through karaoke line floating over the desktop (Ctrl+Shift+L).");
        fl.Children.Add(Ui.Switch("Show floating lyrics", nameof(AppSettings.FloatingLyrics)));
        var posRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 0) };
        foreach (LyricsPosition p in Enum.GetValues<LyricsPosition>())
        {
            var pp = p;
            posRow.Children.Add(Ui.Tile(Ui.Text(p == LyricsPosition.Bottom ? "Bottom of screen" : "Top of screen", 13, FontWeights.SemiBold), s.FloatingLyricsPosition == p, () => s.FloatingLyricsPosition = pp, "flpos"));
        }
        fl.Children.Add(posRow);
        fl.Children.Add(Ui.Slider("Size", nameof(AppSettings.FloatingLyricsSize), 18, 60, v => $"{v:0} pt"));
        col.Children.Add(Ui.Card(fl));

        var ly = Ui.Section("Lyrics", "Synced lyrics come from LRCLIB (lrclib.net), a free community service, or from an .lrc file next to a local song. Only the song's title, artist, album and length are sent.");
        ly.Children.Add(Ui.Slider("Timing offset", nameof(AppSettings.LyricsOffset), -3, 3, v => (v >= 0 ? "+" : "") + $"{v:0.0} s", 0.1));
        col.Children.Add(Ui.Card(ly));

        var about = Ui.Section("About Aura");
        var a = Ui.Text("Aura 1.0 for Windows · Keyboard: Space play/pause · ↑↓ volume · ←→ previous/next (hold to seek) · ⇧←→ 10 s · Ctrl+Shift+F full screen · Ctrl+Shift+G glow · Ctrl+Shift+L floating lyrics · Ctrl+O open files", 12.5, null, "TextDimBrush");
        a.TextWrapping = TextWrapping.Wrap; a.TextTrimming = TextTrimming.None;
        about.Children.Add(a);
        col.Children.Add(Ui.Card(about));
        return root;
    }

    public static FrameworkElement Library()
    {
        var player = NowPlayingCenter.Shared.LocalPlayer;
        var root = new Grid { Margin = new Thickness(36, 56, 36, 24), AllowDrop = true, Background = Brushes.Transparent };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        var title = new TextBlock { Text = "Library", FontSize = 30, FontWeight = FontWeights.Bold, FontFamily = Ui.DisplayFont, Foreground = Brushes.White, Margin = new Thickness(0, 0, 0, 14) };
        root.Children.Add(title);

        var bar = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 14) };
        bar.Children.Add(Ui.Pill("Add files", OpenFiles, "\uE8E5"));
        var folder = Ui.Pill("Add folder", OpenFolder, "\uE8B7");
        folder.Margin = new Thickness(8, 0, 0, 0);
        bar.Children.Add(folder);
        var shuffle = new CheckBox { Content = "Shuffle", Margin = new Thickness(24, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, Width = 120 };
        shuffle.SetResourceReference(FrameworkElement.StyleProperty, "Switch");
        shuffle.SetBinding(System.Windows.Controls.Primitives.ToggleButton.IsCheckedProperty, new Binding(nameof(LocalPlayer.Shuffle)) { Source = player, Mode = BindingMode.TwoWay });
        bar.Children.Add(shuffle);
        var repeatText = Ui.Text("", 13);
        void RepeatLabel() => repeatText.Text = player.Repeat switch { RepeatMode.Off => "Repeat: Off", RepeatMode.All => "Repeat: All", _ => "Repeat: One" };
        RepeatLabel();
        var repeat = new Button { Content = repeatText, Margin = new Thickness(16, 0, 0, 0) };
        repeat.SetResourceReference(FrameworkElement.StyleProperty, "PillButton");
        repeat.Click += (_, _) => { player.Repeat = (RepeatMode)(((int)player.Repeat + 1) % 3); RepeatLabel(); };
        bar.Children.Add(repeat);
        var clear = Ui.Pill("Clear", () => { if (MessageBox.Show("Remove every song from the library? (Files on disk are not touched.)", "Aura", MessageBoxButton.OKCancel) == MessageBoxResult.OK) player.Clear(); }, "\uE74D");
        clear.Margin = new Thickness(16, 0, 0, 0);
        bar.Children.Add(clear);
        Grid.SetRow(bar, 1);
        root.Children.Add(bar);

        var list = new ListBox
        {
            ItemsSource = player.Queue, Background = Brushes.Transparent, BorderThickness = new Thickness(0),
            SelectionMode = SelectionMode.Extended, HorizontalContentAlignment = HorizontalAlignment.Stretch,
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
        var empty = Ui.Text("Drop songs or folders here, or use Add files. Aura plays MP3, M4A/AAC, FLAC, WAV, AIFF, WMA and more, and reads .lrc lyrics next to each song.", 14, null, "TextFaintBrush");
        empty.TextWrapping = TextWrapping.Wrap; empty.TextTrimming = TextTrimming.None;
        empty.HorizontalAlignment = HorizontalAlignment.Center; empty.VerticalAlignment = VerticalAlignment.Center; empty.MaxWidth = 460; empty.TextAlignment = TextAlignment.Center;
        void Empty() => empty.Visibility = player.Queue.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        player.Queue.CollectionChanged += (_, _) => Empty();
        Empty();
        var cm = new ContextMenu();
        var playItem = new MenuItem { Header = "Play" };
        playItem.Click += (_, _) => { if (list.SelectedItem is LibraryItem it) player.Play(player.Queue.IndexOf(it)); };
        var removeItem = new MenuItem { Header = "Remove from library" };
        removeItem.Click += (_, _) => player.Remove(list.SelectedItems.Cast<LibraryItem>().ToList());
        var showItem = new MenuItem { Header = "Show in Explorer" };
        showItem.Click += (_, _) => { if (list.SelectedItem is LibraryItem it) System.Diagnostics.Process.Start("explorer.exe", $"/select,\"{it.Path}\""); };
        cm.Items.Add(playItem); cm.Items.Add(removeItem); cm.Items.Add(showItem);
        list.ContextMenu = cm;
        Grid.SetRow(list, 2);
        Grid.SetRow(empty, 2);
        root.Children.Add(list);
        root.Children.Add(empty);

        root.Drop += (_, e) =>
        {
            if (e.Data.GetData(DataFormats.FileDrop) is string[] files) player.AddFiles(files);
        };
        root.DragOver += (_, e) => { e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None; e.Handled = true; };
        return root;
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
        var c0 = new FrameworkElementFactory(typeof(ColumnDefinition)); c0.SetValue(ColumnDefinition.WidthProperty, new GridLength(28));
        var c1 = new FrameworkElementFactory(typeof(ColumnDefinition)); c1.SetValue(ColumnDefinition.WidthProperty, new GridLength(2, GridUnitType.Star));
        var c2 = new FrameworkElementFactory(typeof(ColumnDefinition)); c2.SetValue(ColumnDefinition.WidthProperty, new GridLength(1.4, GridUnitType.Star));
        var c3 = new FrameworkElementFactory(typeof(ColumnDefinition)); c3.SetValue(ColumnDefinition.WidthProperty, new GridLength(1.4, GridUnitType.Star));
        var c4 = new FrameworkElementFactory(typeof(ColumnDefinition)); c4.SetValue(ColumnDefinition.WidthProperty, new GridLength(60));
        g.AppendChild(c0); g.AppendChild(c1); g.AppendChild(c2); g.AppendChild(c3); g.AppendChild(c4);

        var playing = new FrameworkElementFactory(typeof(TextBlock));
        playing.SetValue(TextBlock.TextProperty, "\uE768");
        playing.SetValue(TextBlock.FontFamilyProperty, Ui.IconFont);
        playing.SetValue(TextBlock.FontSizeProperty, 11.0);
        playing.SetValue(TextBlock.VerticalAlignmentProperty, VerticalAlignment.Center);
        playing.SetResourceReference(TextBlock.ForegroundProperty, "AccentBrush");
        playing.SetBinding(UIElement.VisibilityProperty, new Binding(nameof(LibraryItem.IsCurrent)) { Converter = new BooleanToVisibilityConverter() });
        g.AppendChild(playing);

        FrameworkElementFactory Cell(string path, int col, string brush, double size = 13.5, bool bold = false, bool right = false)
        {
            var f = new FrameworkElementFactory(typeof(TextBlock));
            f.SetBinding(TextBlock.TextProperty, new Binding(path));
            f.SetValue(Grid.ColumnProperty, col);
            f.SetValue(TextBlock.FontSizeProperty, size);
            f.SetValue(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis);
            f.SetValue(TextBlock.VerticalAlignmentProperty, VerticalAlignment.Center);
            f.SetValue(TextBlock.MarginProperty, new Thickness(0, 0, 12, 0));
            if (bold) f.SetValue(TextBlock.FontWeightProperty, FontWeights.SemiBold);
            if (right) f.SetValue(TextBlock.TextAlignmentProperty, TextAlignment.Right);
            f.SetResourceReference(TextBlock.ForegroundProperty, brush);
            return f;
        }
        g.AppendChild(Cell(nameof(LibraryItem.Title), 1, "TextBrush", 14, true));
        g.AppendChild(Cell(nameof(LibraryItem.Artist), 2, "TextDimBrush"));
        g.AppendChild(Cell(nameof(LibraryItem.Album), 3, "TextDimBrush"));
        g.AppendChild(Cell(nameof(LibraryItem.DurationText), 4, "TextFaintBrush", 12.5, false, true));
        t.VisualTree = g;
        return t;
    }

    private static Style RowStyle()
    {
        var st = new Style(typeof(ListBoxItem));
        var tpl = new ControlTemplate(typeof(ListBoxItem));
        var bd = new FrameworkElementFactory(typeof(Border), "bd");
        bd.SetValue(Border.PaddingProperty, new Thickness(10, 9, 10, 9));
        bd.SetValue(Border.CornerRadiusProperty, new CornerRadius(8));
        bd.SetValue(Border.BackgroundProperty, Brushes.Transparent);
        bd.AppendChild(new FrameworkElementFactory(typeof(ContentPresenter)));
        tpl.VisualTree = bd;
        var hover = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
        hover.Setters.Add(new Setter(Border.BackgroundProperty, new SolidColorBrush(Color.FromArgb(18, 255, 255, 255)), "bd"));
        var sel = new Trigger { Property = ListBoxItem.IsSelectedProperty, Value = true };
        sel.Setters.Add(new Setter(Border.BackgroundProperty, new SolidColorBrush(Color.FromArgb(40, 255, 255, 255)), "bd"));
        tpl.Triggers.Add(hover);
        tpl.Triggers.Add(sel);
        st.Setters.Add(new Setter(Control.TemplateProperty, tpl));
        st.Setters.Add(new Setter(Control.FocusVisualStyleProperty, null));
        return st;
    }
}
