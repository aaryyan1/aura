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

        var path = Path.Combine(App.LogDir, "selftest.txt");
        Directory.CreateDirectory(App.LogDir);
        File.WriteAllLines(path, log);
        
        Application.Current.Dispatcher.BeginInvoke(() => App.Quit(), DispatcherPriority.ApplicationIdle);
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
