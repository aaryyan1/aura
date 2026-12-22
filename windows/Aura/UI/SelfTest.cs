using System.IO;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using Aura.Core;
using Aura.Lyrics;

namespace Aura.UI;

/// <summary>Developer helpers: `--selftest` checks the pure logic, `--screenshot dir [--page Name]` captures the window.</summary>
public static class SelfTest
{
    public static void Run()
    {
        var log = new List<string>();
        void Check(string name, bool ok) => log.Add((ok ? "PASS " : "FAIL ") + name);

        var lines = LyricsService.ParseLrc("[ti:x]\n[00:01.50]Hello\n[00:03.00][00:10.00]Again\n[00:05.25] World ");
        Check("lrc count", lines.Count == 4);
        Check("lrc sorted", lines.Select(l => l.Time).SequenceEqual(new[] { 1.5, 3.0, 5.25, 10.0 }));
        Check("lrc trim", lines[2].Text == "World");
        var data = new LyricsData { Lines = lines, Source = "test" };
        Check("index before", data.IndexAt(0.5) == null);
        Check("index mid", data.IndexAt(4.0) == 1);
        Check("index end", data.IndexAt(99) == 3);
        Check("clean title", LyricsService.CleanTitle("Song Name (Official Video) [HD]") == "Song Name");
        Check("clean lyrics tag", LyricsService.CleanTitle("Song [Lyrics]") == "Song");
        Check("fmt time", Fmt.Time(125) == "2:05");
        Check("hex", AppSettings.ToHex(AppSettings.ParseHex("#8A5CFF")) == "#8A5CFF");

        // Word-timed lyrics (enhanced LRC).
        var tagged = LyricsService.ParseLrc("[00:10.00]<00:10.00>Hold <00:10.50>on <00:11.00>to this <00:12.00>\n[00:14.00]<00:14.00>Now <00:14.50>go\n[00:16.00]Plain  line");
        var tw = tagged[0].Words;
        Check("word tags text", tagged[0].Text == "Hold on to this" && tagged[2].Text == "Plain line");
        Check("word tags times", tw is { Count: 4 } && tw[1].Start == 10.5 && tw[2].End == 11.5 && tw[3].Start == 11.5 && tagged[0].End == 12);
        Check("word tags last word", tagged[1].Words is { Count: 2 } lw && Math.Abs(lw[1].End - 14.9) < 1e-6);
        Check("word tags none", tagged[2].Words == null && new LyricsData { Lines = tagged, Source = "" }.HasWordTiming && !data.HasWordTiming);

        foreach (var (title, channel, song, artist) in new[]
        {
            ("Drake - Solar Eclipse (Official Audio)", "DrakeVEVO", "Solar Eclipse", "Drake"),
            ("The Weeknd - Blinding Lights (Official Video)", "TheWeekndVEVO", "Blinding Lights", "The Weeknd"),
            ("Blinding Lights", "The Weeknd - Topic", "Blinding Lights", "The Weeknd"),
            ("PARTYNEXTDOOR - N Love [Lyrics]", "Lyrical Lemonade", "N Love", "PARTYNEXTDOOR"),
            ("Billie Eilish – BIRDS OF A FEATHER (Official Music Video)", "BillieEilishVEVO", "BIRDS OF A FEATHER", "Billie Eilish"),
            ("SZA - Snooze (Audio)", "SZAVEVO", "Snooze", "SZA"),
            ("Kendrick Lamar - Not Like Us | Official Video", "KendrickLamarVEVO", "Not Like Us", "Kendrick Lamar"),
            ("\"Hotline Bling\" Lyrics", "Drake", "Hotline Bling", "Drake"),
        })
        {
            var r = Players.VideoTitle.Song(title, channel);
            Check($"video title {title} -> {r.title} / {r.artist}", r == (song, artist));
        }

        // Colours: each cover is bands of flat colour (hex, share of the cover).
        (float h, float s, float b) Main(params (string hex, double share)[] bands)
        {
            const int n = 4096;
            var px = new byte[n * 4];
            int at = 0;
            foreach (var (hex, share) in bands)
            {
                var col = AppSettings.ParseHex(hex);
                for (int k = 0; k < (int)(share * n) && at < n; k++, at++) { px[at * 4] = col.B; px[at * 4 + 1] = col.G; px[at * 4 + 2] = col.R; px[at * 4 + 3] = 255; }
            }
            var p = Visuals.PaletteExtractor.Extract(px, at).Primary;
            return Visuals.PaletteExtractor.Hsb(new(p.X, p.Y, p.Z));
        }
        var sand = Main(("#D9C4A0", 0.45), ("#C2A47A", 0.3), ("#8C7352", 0.2), ("#E8701A", 0.05));
        Check($"sand cover stays sand (hue {sand.h * 360:0}, sat {sand.s:0.00})", sand.s < 0.45 && sand.h * 360 is > 25 and < 50);
        var vivid = Main(("#2B1BFF", 0.4), ("#FF2E88", 0.35), ("#00D1FF", 0.25));
        Check($"vivid cover stays vivid (sat {vivid.s:0.00})", vivid.s > 0.75);
        var grey = Main(("#202020", 0.5), ("#BDBDBD", 0.5));
        Check($"grey cover stays grey (sat {grey.s:0.00})", grey.s < 0.1);

        var path = Path.Combine(App.LogDir, "selftest.txt");
        Directory.CreateDirectory(App.LogDir);
        File.WriteAllLines(path, log);
        
        Application.Current.Dispatcher.BeginInvoke(() => App.Quit(), DispatcherPriority.ApplicationIdle);
    }

    /// <summary>`--transition dir`: plays one mock song, then another with a very different cover, and captures the change
    /// on the home page and in full screen.</summary>
    public static async void Transition(string dir)
    {
        Directory.CreateDirectory(dir);
        string Cover(string name, System.Windows.Media.Color a, System.Windows.Media.Color b)
        {
            var v = new System.Windows.Media.DrawingVisual();
            using (var dc = v.RenderOpen())
            {
                dc.DrawRectangle(new System.Windows.Media.LinearGradientBrush(a, b, 60), null, new Rect(0, 0, 600, 600));
                dc.DrawEllipse(System.Windows.Media.Brushes.White, null, name == "a" ? new Point(200, 220) : new Point(420, 400), 90, 90);
            }
            var bmp = new System.Windows.Media.Imaging.RenderTargetBitmap(600, 600, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
            bmp.Render(v);
            var enc = new System.Windows.Media.Imaging.PngBitmapEncoder();
            enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bmp));
            var file = Path.Combine(dir, "cover-" + name + ".png");
            using (var f = File.Create(file)) enc.Save(f);
            return file;
        }
        try
        {
            string a = Cover("a", AppSettings.ParseHex("#D9601A"), AppSettings.ParseHex("#7A1030")), b = Cover("b", AppSettings.ParseHex("#1040C0"), AppSettings.ParseHex("#10C0A0"));
            var c = NowPlayingCenter.Shared;
            foreach (var where in new[] { "home", "full" })
            {
                c.StartDemo(a, "First Song");
                if (where == "full") FullscreenWindow.Toggle();
                await Task.Delay(6000);
                Window Target() => where == "home" ? App.Shell! : Application.Current.Windows.OfType<FullscreenWindow>().First(x => x.IsVisible);
                Capture(Target(), Path.Combine(dir, where + "-before.png"));
                if (Application.Current.Windows.OfType<FloatingLyricsWindow>().FirstOrDefault() is { } floating) Capture(floating, Path.Combine(dir, "floating.png"));
                c.StartDemo(b, "Second Song");
                double t0 = Audio.Clock.Now;
                foreach (var at in new[] { 0.25, 0.6, 1.0, 3.0 })
                {
                    await Task.Delay(Math.Max(1, (int)((at - (Audio.Clock.Now - t0)) * 1000)));
                    Capture(Target(), Path.Combine(dir, $"{where}-{at:0.00}.png"));
                }
            }
        }
        catch (Exception e) { App.Log(e); }
        App.Quit();
    }

    /// <summary>Renders every visualizer mode off-screen to PNGs (checks the shaders without any window).</summary>
    public static void Stills(string dir)
    {
        Directory.CreateDirectory(dir);
        foreach (var m in Enums.Modes)
        {
            var bmp = Visuals.Gpu.Shared.RenderStill(m, 480, 300, NowPlayingCenter.Shared.Palette);
            var enc = new System.Windows.Media.Imaging.PngBitmapEncoder();
            enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bmp));
            using var f = File.Create(Path.Combine(dir, m + ".png"));
            enc.Save(f);
        }
    }

    public static void ScheduleScreenshots(string target, string? page)
    {
        if (string.Equals(page, "fullscreen", StringComparison.OrdinalIgnoreCase))
        {
            // Full-screen visualizer: open it, let the track card announce itself, capture that window.
            var t = new DispatcherTimer { Interval = TimeSpan.FromSeconds(4) };
            int step = 0;
            t.Tick += (_, _) =>
            {
                if (step++ == 0) { FullscreenWindow.Toggle(); t.Interval = TimeSpan.FromSeconds(2.5); return; }
                var fs = Application.Current.Windows.OfType<FullscreenWindow>().FirstOrDefault(w => w.IsVisible);
                if (fs != null) Capture(fs, target.EndsWith(".png", StringComparison.OrdinalIgnoreCase) ? target : Path.Combine(target, "fullscreen.png"));
                t.Stop();
                App.Quit();
            };
            t.Start();
            return;
        }
        var pages = page != null && Enum.TryParse<PageId>(page, true, out var one) ? new[] { one } : Enum.GetValues<PageId>();
        bool many = pages.Length > 1 || Directory.Exists(target) || !target.EndsWith(".png", StringComparison.OrdinalIgnoreCase);
        if (many) Directory.CreateDirectory(target);
        int i = 0;
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(4) };
        timer.Tick += (_, _) =>
        {
            var main = App.Shell!;
            if (i > 0)
            {
                var file = many ? Path.Combine(target, $"{pages[i - 1].ToString().ToLowerInvariant()}.png") : target;
                Capture(main, file);
            }
            if (i >= pages.Length) { timer.Stop(); App.Quit(); return; }
            main.Show(pages[i]);
            i++;
            timer.Interval = TimeSpan.FromSeconds(3);
        };
        timer.Start();
    }

    /// <summary>
    /// Captures only this window's own pixels (PrintWindow with PW_RENDERFULLCONTENT, which includes D3D content), so
    /// other apps, overlays or desktop lyrics in front of it never end up in a screenshot. Falls back to a screen copy.
    /// </summary>
    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)] private struct RECT { public int Left, Top, Right, Bottom; }
    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr h, out RECT r);
    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern bool PrintWindow(IntPtr h, IntPtr hdc, uint flags);

    public static void Capture(Window w, string file)
    {
        w.Activate();
        var h = new WindowInteropHelper(w).Handle;
        GetWindowRect(h, out var r);
        int width = r.Right - r.Left, height = r.Bottom - r.Top;
        using var bmp = new System.Drawing.Bitmap(width, height);
        bool ok;
        using (var g = System.Drawing.Graphics.FromImage(bmp))
        {
            var hdc = g.GetHdc();
            ok = PrintWindow(h, hdc, 2);
            g.ReleaseHdc(hdc);
            if (!ok) g.CopyFromScreen(r.Left, r.Top, 0, 0, new System.Drawing.Size(width, height));
        }
        bmp.Save(file, System.Drawing.Imaging.ImageFormat.Png);
    }
}
