using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using Aura.Audio;
using Aura.Core;
using Aura.UI;
using Aura.Visuals;

namespace Aura;

public partial class App : Application
{
    private static Mutex? _single;
    public static MainWindow? Shell { get; private set; }
    /// <summary>Settings, library, logs and shader cache. AURA_HOME overrides it (used by tests so they never touch real data).</summary>
    public static string LogDir => Environment.GetEnvironmentVariable("AURA_HOME") is { Length: > 0 } home ? home : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Aura");

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        Resources["DisplayFont"] = UI.Fonts.Rounded;
        _single = new Mutex(true, "Aura.Windows.SingleInstance", out bool first);
        bool test = e.Args.Any(a => a.StartsWith("--"));
        if (ArgValue(e.Args, "--compile-shaders") is string shaderDir)
        {
            try { Gpu.WritePrecompiled(shaderDir); } catch (Exception ex) { Log(ex); }
            Environment.Exit(0);
        }
        var files = e.Args.Where(a => !a.StartsWith("--") && (File.Exists(a) || Directory.Exists(a))).ToArray();
        if (!first && !test)
        {
            // Already running: ask that instance to show itself, then leave.
            NativeShow.SignalOtherInstance();
            Shutdown();
            return;
        }

        DispatcherUnhandledException += (_, ex) => { Log(ex.Exception); ex.Handled = true; };
        AppDomain.CurrentDomain.UnhandledException += (_, ex) => Log(ex.ExceptionObject as Exception);
        TaskScheduler.UnobservedTaskException += (_, ex) => { Log(ex.Exception); ex.SetObserved(); };

        var center = NowPlayingCenter.Shared;
        center.PropertyChanged += (_, ev) => { if (ev.PropertyName == nameof(NowPlayingCenter.Palette)) UpdateAccent(); };
        UpdateAccent();

        string? demo = ArgValue(e.Args, "--demo");
        AudioAnalyzer.Shared.Start();
        if (demo != null || e.Args.Contains("--demo") || e.Args.Contains("--transition")) center.StartDemo(demo);
        else
        {
            center.LocalPlayer.RestoreLibrary();
            center.Start();
            // "Open with Aura" / files dropped on the exe: add them and play the first.
            if (files.Length > 0)
            {
                var lp = center.LocalPlayer;
                int before = lp.Queue.Count;
                lp.AddFiles(files);
                var firstNew = lp.Queue.Skip(before).FirstOrDefault() ?? lp.Queue.FirstOrDefault(q => files.Contains(q.Path, StringComparer.OrdinalIgnoreCase));
                if (firstNew != null) lp.Play(lp.Queue.IndexOf(firstNew));
            }
        }
        LoopbackCapture.Shared.Apply();

        Shell = new MainWindow();
        Shell.Show();
        NativeShow.Listen(Shell);

        // Overlays come up after the window, so a GPU problem never blocks the app from opening.
        Dispatcher.BeginInvoke(() =>
        {
            try { GlowController.Shared.Apply(); } catch (Exception ex) { Log(ex); }
            FloatingLyricsController.Shared.Apply();
            Tray.Shared.Create();
        }, DispatcherPriority.Background);

        if (ArgValue(e.Args, "--screenshot") is string shot) SelfTest.ScheduleScreenshots(shot, ArgValue(e.Args, "--page"));
        if (e.Args.Contains("--selftest")) SelfTest.Run();
        if (ArgValue(e.Args, "--synth-song") is string sdir) { SyncTest.WriteSong(sdir); Quit(); return; }
        if (e.Args.Contains("--synctest")) SyncTest.Run(int.TryParse(ArgValue(e.Args, "--synctest"), out var seed) ? seed : 0);
        if (ArgValue(e.Args, "--transition") is string tdir) SelfTest.Transition(tdir);
        if (e.Args.Contains("--stress")) StressTest.Run();
        if (e.Args.Contains("--fullscreen")) Dispatcher.BeginInvoke(FullscreenWindow.Toggle, DispatcherPriority.ApplicationIdle);
        if (ArgValue(e.Args, "--stills") is string stills) { try { SelfTest.Stills(stills); } catch (Exception ex) { Log(ex); } Quit(); }
    }

    private static string? ArgValue(string[] args, string name)
    {
        var i = Array.IndexOf(args, name);
        return i >= 0 && i + 1 < args.Length && !args[i + 1].StartsWith("--") ? args[i + 1] : null;
    }

    /// <summary>Album colours drive the accent used by switches, sliders and selection.</summary>
    private void UpdateAccent()
    {
        var p = NowPlayingCenter.Shared.Palette;
        Resources["AccentBrush"] = new SolidColorBrush(p.PrimaryColor);
        Resources["Accent2Brush"] = new SolidColorBrush(p.SecondaryColor);
    }

    public static void Quit()
    {
        AppSettings.Shared.Save();
        Tray.Shared.Dispose();
        Current.Shutdown();
        // Audio and poll threads are background threads; make sure nothing lingers.
        Environment.Exit(0);
    }

    private static bool _gpuReported;
    public static void ReportGpuError(Exception ex)
    {
        Log(ex);
        if (_gpuReported) return;
        _gpuReported = true;
        MessageBox.Show("Aura couldn't start its graphics renderer, so the visualizer is off.\n\n" + ex.Message, "Aura", MessageBoxButton.OK, MessageBoxImage.Warning);
    }

    public static void Mark(string what)
    {
        try { Directory.CreateDirectory(LogDir); File.AppendAllText(Path.Combine(LogDir, "trace.log"), $"{DateTime.Now:HH:mm:ss.fff} [{Environment.CurrentManagedThreadId}] {what}\n"); } catch { }
    }

    public static void Log(Exception? ex)
    {
        if (ex == null) return;
        try
        {
            Directory.CreateDirectory(LogDir);
            File.AppendAllText(Path.Combine(LogDir, "aura.log"), $"[{DateTime.Now:u}] {ex}\n\n");
        }
        catch { }
    }
}
