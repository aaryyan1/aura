using System.Windows;
using Aura.Core;
using WF = System.Windows.Forms;

namespace Aura.UI;

/// <summary>The tray icon: a mini player and quick toggles (the Mac's menu bar extra).</summary>
public sealed class Tray : IDisposable
{
    public static Tray Shared { get; } = new();
    private WF.NotifyIcon? _icon;
    private WF.ToolStripMenuItem? _title, _play, _glow, _floating;
    private bool _toldAboutTray;

    public void Create()
    {
        if (_icon != null) return;
        var menu = new WF.ContextMenuStrip { ShowImageMargin = false, ShowCheckMargin = true };
        _title = new WF.ToolStripMenuItem("Nothing playing") { Enabled = false };
        _play = new WF.ToolStripMenuItem("Play / Pause", null, (_, _) => NowPlayingCenter.Shared.PlayPause());
        var next = new WF.ToolStripMenuItem("Next", null, (_, _) => NowPlayingCenter.Shared.Next());
        var prev = new WF.ToolStripMenuItem("Previous", null, (_, _) => NowPlayingCenter.Shared.Previous());
        _glow = new WF.ToolStripMenuItem("Screen glow", null, (_, _) => AppSettings.Shared.RimEnabled = !AppSettings.Shared.RimEnabled);
        _floating = new WF.ToolStripMenuItem("Floating lyrics", null, (_, _) => AppSettings.Shared.FloatingLyrics = !AppSettings.Shared.FloatingLyrics);
        var full = new WF.ToolStripMenuItem("Full-screen visualizer", null, (_, _) => FullscreenWindow.Toggle());
        var show = new WF.ToolStripMenuItem("Open Aura", null, (_, _) => App.Shell?.ShowFromTray());
        var quit = new WF.ToolStripMenuItem("Quit Aura", null, (_, _) => App.Quit());
        menu.Items.AddRange(new WF.ToolStripItem[] { _title, new WF.ToolStripSeparator(), prev, _play, next, new WF.ToolStripSeparator(), _glow, _floating, full, new WF.ToolStripSeparator(), show, quit });
        menu.Opening += (_, _) => Refresh();

        System.Drawing.Icon ico;
        try
        {
            var s = Application.GetResourceStream(new Uri("pack://application:,,,/Assets/Aura.ico"))!.Stream;
            ico = new System.Drawing.Icon(s, new System.Drawing.Size(32, 32));
        }
        catch { ico = System.Drawing.SystemIcons.Application; }
        _icon = new WF.NotifyIcon { Icon = ico, Text = "Aura", ContextMenuStrip = menu, Visible = true };
        _icon.MouseClick += (_, e) => { if (e.Button == WF.MouseButtons.Left) App.Shell?.ShowFromTray(); };
        NowPlayingCenter.Shared.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(NowPlayingCenter.Track)) Refresh();
        };
        Refresh();
    }

    private void Refresh()
    {
        if (_icon == null) return;
        var c = NowPlayingCenter.Shared;
        var t = c.Track;
        var text = t == null ? "Nothing playing" : $"{t.Title} — {t.Artist}";
        _title!.Text = text.Length > 60 ? text[..60] + "…" : text;
        _play!.Text = c.IsPlaying ? "Pause" : "Play";
        _glow!.Checked = AppSettings.Shared.RimEnabled;
        _floating!.Checked = AppSettings.Shared.FloatingLyrics;
        var tip = t == null ? "Aura" : $"Aura · {t.Title}";
        _icon.Text = tip.Length > 63 ? tip[..63] : tip;
    }

    /// <summary>Shown once, the first time the window is closed to the tray.</summary>
    public void TellAboutTray()
    {
        if (_icon == null || _toldAboutTray) return;
        _toldAboutTray = true;
        _icon.ShowBalloonTip(4000, "Aura is still running", "The screen glow keeps going. Click the tray icon to open Aura, or right-click it to quit.", WF.ToolTipIcon.None);
    }

    public void Dispose()
    {
        if (_icon == null) return;
        _icon.Visible = false;
        _icon.Dispose();
        _icon = null;
    }
}

/// <summary>Lets a second launch bring the running instance to the front.</summary>
public static class NativeShow
{
    private const string EventName = "Aura.Windows.Show";

    public static void SignalOtherInstance()
    {
        try { using var e = EventWaitHandle.OpenExisting(EventName); e.Set(); } catch { }
    }

    public static void Listen(MainWindow w)
    {
        var ev = new EventWaitHandle(false, EventResetMode.AutoReset, EventName);
        var t = new Thread(() =>
        {
            while (ev.WaitOne()) w.Dispatcher.BeginInvoke(w.ShowFromTray);
        }) { IsBackground = true };
        t.Start();
    }
}
