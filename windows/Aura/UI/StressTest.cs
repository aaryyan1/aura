using System.Diagnostics;
using System.Text;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using Aura.Core;

namespace Aura.UI;

/// <summary>
/// <c>--stress</c>: drives the real app through a heavy scripted session (pages, sidebar, transport, every visualizer
/// mode, full screen 20×, every setting that rebuilds UI, window sizes, library edits) and writes
/// <c>stress.txt</c> next to the logs: per-phase frame timing, exceptions, windows left open, memory and handles.
/// Run it with AURA_HOME set so it never touches real settings or library.
/// </summary>
public static class StressTest
{
    private static readonly StringBuilder Report = new();
    private static readonly List<double> Frames = new();
    private static double _lastFrame;

    public static async void Run()
    {
        var app = Application.Current;
        var main = App.Shell!;
        var s = AppSettings.Shared;
        var c = NowPlayingCenter.Shared;
        var lp = c.LocalPlayer;
        var proc = Process.GetCurrentProcess();
        string logPath = Path.Combine(App.LogDir, "aura.log");
        long logBefore = File.Exists(logPath) ? new FileInfo(logPath).Length : 0;
        CompositionTarget.Rendering += (_, _) =>
        {
            double now = Audio.Clock.Now;
            if (_lastFrame > 0) Frames.Add(now - _lastFrame);
            _lastFrame = now;
        };

        var probe = new System.Windows.Threading.DispatcherTimer(System.Windows.Threading.DispatcherPriority.Send) { Interval = TimeSpan.FromMilliseconds(15) };
        double lastTick = 0;
        probe.Tick += (_, _) => { double n = Audio.Clock.Now; if (lastTick > 0 && n - lastTick > 0.25) Line($"  UI stall {(n - lastTick) * 1000:0} ms before: {_lastCall}"); lastTick = n; };
        probe.Start();
        await Task.Delay(3000);
        Line($"render tier {RenderCapability.Tier >> 16}, process mode {System.Windows.Media.RenderOptions.ProcessRenderMode}, main window mode {((HwndSource)PresentationSource.FromVisual(main)).CompositionTarget.RenderMode}");
        if (Environment.GetEnvironmentVariable("AURA_BISECT") is string off)
        {
            foreach (var name in off.Split(',', StringSplitOptions.RemoveEmptyEntries))
            {
                if (name.StartsWith("hide:")) { Hide(main, name[5..]); continue; }
                typeof(AppSettings).GetProperty(name)!.SetValue(s, false);
            }
            await Task.Delay(1500);
            await Phase("idle 3s [" + off + "]", () => Task.Delay(3000));
            await Phase("next ×3 [" + off + "]", async () => { for (int i = 0; i < 3; i++) { c.Next(); await Task.Delay(1500); } });
            var tally = new Dictionary<string, int>();
            var fld = typeof(System.Windows.Threading.DispatcherOperation).GetField("_method", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
            System.Windows.Threading.DispatcherHookEventHandler posted = (_, e) =>
            {
                var d = fld?.GetValue(e.Operation) as Delegate;
                var key = $"{e.Operation.Priority} {d?.Method.DeclaringType?.FullName}.{d?.Method.Name}";
                tally[key] = tally.TryGetValue(key, out var n) ? n + 1 : 1;
            };
            app.Dispatcher.Hooks.OperationPosted += posted;
            await Phase("idle after [" + off + "]", () => Task.Delay(3000));
            app.Dispatcher.Hooks.OperationPosted -= posted;
            foreach (var kv in tally.OrderByDescending(k => k.Value).Take(12)) Line($"  posted {kv.Value}× {kv.Key}");
            File.WriteAllText(Path.Combine(App.LogDir, "stress.txt"), Report.ToString());
            App.Quit();
            return;
        }
        proc.Refresh();
        long memStart = proc.PrivateMemorySize64; int handlesStart = proc.HandleCount;
        Line($"start: queue={lp.Queue.Count} track={c.Track?.Title ?? "-"} mem={memStart / 1048576} MB handles={handlesStart}");

        await Phase("pages ×3", async () =>
        {
            for (int r = 0; r < 3; r++)
                foreach (var p in Enum.GetValues<PageId>()) { T("show " + p, () => main.Show(p)); await Task.Delay(350); }
            main.Show(PageId.NowPlaying);
        });

        await Phase("sidebar ×6", async () => { for (int i = 0; i < 6; i++) { T("sidebar", main.ToggleSidebar); await Task.Delay(200); } });

        await Phase("transport", async () =>
        {
            for (int i = 0; i < 8; i++) { T("next", c.Next); await Task.Delay(i % 2 == 0 ? 60 : 400); }
            for (int i = 0; i < 6; i++) { T("prev", c.Previous); await Task.Delay(150); }
            for (int i = 0; i < 6; i++) { T("playpause", c.PlayPause); await Task.Delay(250); }
            var rnd = new Random(3);
            for (int i = 0; i < 12; i++) { T("seek", () => c.Seek(rnd.NextDouble() * Math.Max(1, c.Track?.Duration ?? 10))); await Task.Delay(120); }
            if (!c.IsPlaying) c.PlayPause();
            await Task.Delay(800);
            Line($"  after transport: playing={c.IsPlaying} track={c.Track?.Title ?? "-"} pos={c.Position:0.0}");
        });

        await Phase("visualizer modes ×2 (page)", async () =>
        {
            main.Show(PageId.Visualizer);
            for (int r = 0; r < 2; r++) foreach (var m in Enums.Modes) { T("mode " + m, () => s.VisualizerMode = m); await Task.Delay(120); }
            await Task.Delay(500);
        });

        await Phase("full screen ×20", async () =>
        {
            for (int i = 0; i < 20; i++) { T("fs", FullscreenWindow.Toggle); await Task.Delay(i % 3 == 0 ? 90 : 450); }
            if (FullscreenWindow.IsOpen) FullscreenWindow.Toggle();
            await Task.Delay(1200);
            Line($"  open windows: {string.Join(", ", app.Windows.Cast<Window>().Where(w => w.IsVisible).Select(w => w.GetType().Name))}");
        });

        await Phase("full screen + modes", async () =>
        {
            FullscreenWindow.Toggle();
            await Task.Delay(900);
            foreach (var m in Enums.Modes) { T("mode " + m, () => s.VisualizerMode = m); await Task.Delay(100); }
            T("next", c.Next); await Task.Delay(700);
            FullscreenWindow.Toggle();
            await Task.Delay(800);
        });

        await Phase("settings churn", async () =>
        {
            main.Show(PageId.Glow);
            for (int i = 0; i < 4; i++) { T("rim", () => s.RimEnabled = !s.RimEnabled); await Task.Delay(250); }
            s.RimEnabled = true;
            foreach (var st in Enums.RimStyles) { T("rimstyle " + st, () => s.RimStyle = st); await Task.Delay(120); }
            s.RimAllScreens = !s.RimAllScreens; await Task.Delay(400); s.RimAllScreens = !s.RimAllScreens;
            for (int i = 0; i < 4; i++) { T("floating", () => s.FloatingLyrics = !s.FloatingLyrics); await Task.Delay(200); }
            s.FloatingLyricsPosition = LyricsPosition.Top; await Task.Delay(200); s.FloatingLyricsPosition = LyricsPosition.Bottom;
            main.Show(PageId.NowPlaying);
            foreach (var f in Enum.GetValues<LyricsFont>()) { T("font " + f, () => s.LyricsFont = f); await Task.Delay(150); }
            s.LyricsFont = LyricsFont.Rounded;
            foreach (var st in Enum.GetValues<StageLyricsStyle>()) { s.StageLyricsStyle = st; await Task.Delay(100); }
            foreach (var name in new[] { nameof(AppSettings.ArtVinyl), nameof(AppSettings.ArtReflection), nameof(AppSettings.ArtTilt), nameof(AppSettings.ArtKenBurns), nameof(AppSettings.StarDust), nameof(AppSettings.BackgroundVisuals) })
            {
                var pi = typeof(AppSettings).GetProperty(name)!;
                T(name, () => pi.SetValue(s, !(bool)pi.GetValue(s)!)); await Task.Delay(250);
                pi.SetValue(s, !(bool)pi.GetValue(s)!); await Task.Delay(150);
            }
            s.ColorMode = ColorMode.Custom; await Task.Delay(400); s.ColorMode = ColorMode.Artwork;
            for (int i = 0; i < 5; i++) { Lyrics.LyricSync.Shared.Nudge(0.1); await Task.Delay(60); }
            Lyrics.LyricSync.Shared.ResetToAuto();
            for (int i = 0; i < 4; i++) { T("timing", () => s.LyricsTiming = s.LyricsTiming == LyricsTimingMode.Word ? LyricsTimingMode.Line : LyricsTimingMode.Word); await Task.Delay(150); }
            s.FloatingLyricsSize = 60; await Task.Delay(200); s.FloatingLyricsSize = 34;
        });

        await Phase("window sizes", async () =>
        {
            main.WindowState = WindowState.Normal;
            foreach (var (w, h) in new[] { (820.0, 560.0), (700.0, 520.0), (1600.0, 1000.0), (1180.0, 760.0) }) { T($"size {w}", () => { main.Width = w; main.Height = h; }); await Task.Delay(500); }
            main.WindowState = WindowState.Maximized; await Task.Delay(700);
            main.WindowState = WindowState.Normal; await Task.Delay(500);
            main.WindowState = WindowState.Minimized; await Task.Delay(500);
            main.WindowState = WindowState.Normal; await Task.Delay(500);
            main.Hide(); await Task.Delay(500); main.ShowFromTray(); await Task.Delay(500);
        });

        await Phase("library edits", async () =>
        {
            main.Show(PageId.Library);
            int n = lp.Queue.Count;
            var paths = lp.Queue.Select(q => q.Path).ToList();
            lp.AddFiles(paths);   // duplicates must be ignored
            await Task.Delay(300);
            Line($"  re-add same files: {n} → {lp.Queue.Count} (expect {n})");
            if (lp.Queue.Count > 1)
            {
                var victim = lp.Queue[^1];
                lp.Remove(new[] { victim });
                await Task.Delay(300);
                lp.AddFiles(new[] { victim.Path });
                await Task.Delay(300);
            }
            for (int i = 0; i < 5; i++) { lp.Volume = (float)(i / 4.0); await Task.Delay(60); }
            lp.Volume = 1;
            main.Show(PageId.NowPlaying);
            await Task.Delay(1500);
        });

        proc.Refresh();
        GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();
        await Task.Delay(1500);
        proc.Refresh();
        Line($"end: mem={proc.PrivateMemorySize64 / 1048576} MB (start {memStart / 1048576}) handles={proc.HandleCount} (start {handlesStart}) gdi={GetGuiResources(proc.Handle, 0)} user={GetGuiResources(proc.Handle, 1)}");
        Line($"windows: {string.Join(", ", app.Windows.Cast<Window>().Select(w => $"{w.GetType().Name}{(w.IsVisible ? "" : "(hidden)")}"))}");
        long logAfter = File.Exists(logPath) ? new FileInfo(logPath).Length : 0;
        Line(logAfter > logBefore ? $"EXCEPTIONS LOGGED: {logAfter - logBefore} bytes in aura.log" : "exceptions: none");
        File.WriteAllText(Path.Combine(App.LogDir, "stress.txt"), Report.ToString());
        App.Quit();
    }

    private static async Task Phase(string name, Func<Task> body)
    {
        Frames.Clear();
        var sw = Stopwatch.StartNew();
        var proc = Process.GetCurrentProcess();
        var cpu0 = proc.TotalProcessorTime;
        double busy = 0; var opSw = new Stopwatch();
        var d = Application.Current.Dispatcher;
        EventHandler startH = (_, _) => { };
        System.Windows.Threading.DispatcherHookEventHandler st = (_, _) => opSw.Restart();
        System.Windows.Threading.DispatcherHookEventHandler en = (_, _) => busy += opSw.Elapsed.TotalMilliseconds;
        d.Hooks.OperationStarted += st; d.Hooks.OperationCompleted += en;
        try { await body(); }
        finally { d.Hooks.OperationStarted -= st; d.Hooks.OperationCompleted -= en; }
        proc.Refresh();
        Line($"  [{name}] UI thread busy {busy / sw.ElapsedMilliseconds * 100:0}%, process CPU {(proc.TotalProcessorTime - cpu0).TotalMilliseconds / sw.ElapsedMilliseconds * 100:0}% of one core");
        try { }
        catch (Exception ex) { Line($"PHASE FAILED {name}: {ex}"); App.Log(ex); }
        var f = Frames.ToArray();
        if (f.Length == 0) { Line($"{name}: no frames rendered ({sw.ElapsedMilliseconds} ms)"); return; }
        Array.Sort(f);
        double avg = f.Average() * 1000, p95 = f[(int)(f.Length * 0.95)] * 1000, max = f[^1] * 1000;
        Line($"{name}: {sw.ElapsedMilliseconds} ms, frames={f.Length}, avg={avg:0.0} ms, p95={p95:0.0} ms, worst={max:0} ms, >100ms: {f.Count(x => x > 0.1)}");
    }

    private static string _lastCall = "";
    private static void Hide(DependencyObject root, string type)
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var ch = VisualTreeHelper.GetChild(root, i);
            if (ch.GetType().Name == type && ch is UIElement u) { u.Visibility = Visibility.Collapsed; Line($"  hid {type}"); }
            else Hide(ch, type);
        }
    }

    private static void T(string name, Action a)
    {
        var sw = Stopwatch.StartNew();
        a();
        _lastCall = name;
        if (sw.ElapsedMilliseconds > 100) Line($"  SLOW CALL {name}: {sw.ElapsedMilliseconds} ms");
    }

    private static void Line(string s) { Report.AppendLine(s); App.Mark("stress " + s); }

    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern int GetGuiResources(IntPtr hProcess, int uiFlags);
}
