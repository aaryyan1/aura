using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using Aura.Core;
using Vortice.Direct3D11;
using Vortice.DirectComposition;
using Vortice.DXGI;

namespace Aura.Visuals;

internal static class Native
{
    public const int WS_POPUP = unchecked((int)0x80000000);
    public const int WS_EX_TRANSPARENT = 0x20, WS_EX_TOOLWINDOW = 0x80, WS_EX_TOPMOST = 0x8, WS_EX_LAYERED = 0x80000,
        WS_EX_NOACTIVATE = 0x08000000, WS_EX_NOREDIRECTIONBITMAP = 0x00200000;
    public const int GWL_EXSTYLE = -20;
    public static readonly IntPtr HWND_TOPMOST = new(-1);
    public const uint SWP_NOMOVE = 2, SWP_NOSIZE = 1, SWP_NOACTIVATE = 0x10, SWP_SHOWWINDOW = 0x40;

    [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);
    [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr h, int cmd);
    [DllImport("user32.dll")] public static extern bool SetLayeredWindowAttributes(IntPtr h, uint key, byte alpha, uint flags);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] public static extern IntPtr GetWindowLongPtr(IntPtr h, int i);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")] public static extern IntPtr SetWindowLongPtr(IntPtr h, int i, IntPtr v);
    [DllImport("user32.dll")] public static extern IntPtr MonitorFromWindow(IntPtr h, uint flags);
    [DllImport("shcore.dll")] public static extern int GetDpiForMonitor(IntPtr mon, int type, out uint x, out uint y);
    [DllImport("user32.dll")] public static extern bool GetCursorPos(out POINT p);
    [StructLayout(LayoutKind.Sequential)] public struct POINT { public int X, Y; }

    public static void MakeClickThrough(IntPtr hwnd)
    {
        var ex = (long)GetWindowLongPtr(hwnd, GWL_EXSTYLE);
        ex |= WS_EX_TRANSPARENT | WS_EX_LAYERED | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE;
        SetWindowLongPtr(hwnd, GWL_EXSTYLE, new IntPtr(ex));
        SetWindowPos(hwnd, IntPtr.Zero, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE | 0x4 /* NOZORDER */ | 0x20 /* FRAMECHANGED */);
    }

    [DllImport("user32.dll")] public static extern IntPtr WindowFromPoint(POINT p);
    [DllImport("user32.dll")] public static extern IntPtr GetAncestor(IntPtr h, uint flags);

    /// <summary>True if a click at this screen point would land in one of our click-through overlays (a bug).</summary>
    public static bool OverlayCatchesClicksAt(int x, int y, IEnumerable<IntPtr> overlays)
    {
        var h = GetAncestor(WindowFromPoint(new POINT { X = x, Y = y }), 2 /* GA_ROOT */);
        return overlays.Contains(h);
    }
}

/// <summary>Bare Win32 popup windows with exactly the styles asked for.</summary>
internal static class NativeWindow
{
    private delegate IntPtr WndProc(IntPtr h, uint msg, IntPtr w, IntPtr l);
    private static readonly WndProc Proc = WindowProc;   // kept alive for the process lifetime
    private static bool _registered;
    private const string ClassName = "AuraOverlayWindow";

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WNDCLASSEX
    {
        public uint cbSize, style; public IntPtr lpfnWndProc; public int cbClsExtra, cbWndExtra;
        public IntPtr hInstance, hIcon, hCursor, hbrBackground; public string? lpszMenuName, lpszClassName; public IntPtr hIconSm;
    }
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern ushort RegisterClassEx(ref WNDCLASSEX c);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateWindowEx(int ex, string cls, string name, int style, int x, int y, int w, int h, IntPtr parent, IntPtr menu, IntPtr inst, IntPtr param);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "DefWindowProcW")] private static extern IntPtr DefWindowProc(IntPtr h, uint msg, IntPtr w, IntPtr l);
    [DllImport("user32.dll")] private static extern bool DestroyWindow(IntPtr h);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr GetModuleHandle(string? name);

    private static IntPtr WindowProc(IntPtr h, uint msg, IntPtr w, IntPtr l)
    {
        const uint WM_NCHITTEST = 0x84, WM_MOUSEACTIVATE = 0x21;
        if (msg == WM_NCHITTEST) return new IntPtr(-1);          // HTTRANSPARENT
        if (msg == WM_MOUSEACTIVATE) return new IntPtr(3);       // MA_NOACTIVATE
        return DefWindowProc(h, msg, w, l);
    }

    public static IntPtr Create(string title, System.Drawing.Rectangle b, int exStyle)
    {
        var inst = GetModuleHandle(null);
        if (!_registered)
        {
            var wc = new WNDCLASSEX
            {
                cbSize = (uint)Marshal.SizeOf<WNDCLASSEX>(), lpfnWndProc = Marshal.GetFunctionPointerForDelegate(Proc),
                hInstance = inst, lpszClassName = ClassName,
            };
            RegisterClassEx(ref wc);
            _registered = true;
        }
        var h = CreateWindowEx(exStyle, ClassName, title, Native.WS_POPUP, b.X, b.Y, b.Width, b.Height, IntPtr.Zero, IntPtr.Zero, inst, IntPtr.Zero);
        if (h == IntPtr.Zero) throw new InvalidOperationException("CreateWindowEx failed: " + Marshal.GetLastWin32Error());
        return h;
    }

    public static void Destroy(IntPtr h) { try { if (h != IntPtr.Zero) DestroyWindow(h); } catch { } }
}

/// <summary>
/// One click-through glowing border window for one monitor. A Win32 popup over the whole monitor (taskbar too),
/// rendered with D3D11 into a premultiplied-alpha DirectComposition swap chain, so it costs almost nothing.
/// </summary>
internal sealed class GlowWindow : IDisposable
{
    private readonly IntPtr _hwnd;
    private readonly IDCompositionDevice _dcomp;
    private readonly IDCompositionTarget _target;
    private readonly IDCompositionVisual _visual;
    private IDXGISwapChain1? _swap;
    private ID3D11RenderTargetView? _rtv;
    private int _w, _h;
    private readonly System.Drawing.Rectangle _bounds;
    private readonly double _dpiScale;
    public readonly ShaderRenderer Renderer = new(ShaderRenderer.Kind.Rim);
    private bool _crisp;

    public GlowWindow(System.Drawing.Rectangle bounds)
    {
        _bounds = bounds;
        // A plain Win32 window, not an HwndSource: WPF strips WS_EX_LAYERED from its own windows, and without
        // LAYERED + TRANSPARENT the overlay would swallow every click on the screen.
        var hwnd = _hwnd = NativeWindow.Create("Aura Glow", bounds,
            Native.WS_EX_NOREDIRECTIONBITMAP | Native.WS_EX_TRANSPARENT | Native.WS_EX_LAYERED |
            Native.WS_EX_TOPMOST | Native.WS_EX_TOOLWINDOW | Native.WS_EX_NOACTIVATE);
        Native.SetLayeredWindowAttributes(hwnd, 0, 255, 2 /* LWA_ALPHA */);
        var mon = Native.MonitorFromWindow(hwnd, 2);
        _dpiScale = Native.GetDpiForMonitor(mon, 0, out var dx, out _) == 0 ? dx / 96.0 : 1.0;

        _dcomp = DComp.DCompositionCreateDevice<IDCompositionDevice>(Gpu.Shared.DxgiDevice);
        _dcomp.CreateTargetForHwnd(hwnd, true, out _target).CheckError();
        _visual = _dcomp.CreateVisual();
        _target.SetRoot(_visual);
        Native.SetWindowPos(hwnd, Native.HWND_TOPMOST, bounds.X, bounds.Y, bounds.Width, bounds.Height, Native.SWP_NOACTIVATE | Native.SWP_SHOWWINDOW);
        Native.ShowWindow(hwnd, 4 /* SW_SHOWNOACTIVATE */);
    }

    public IntPtr Handle => _hwnd;

    private void EnsureSwapChain()
    {
        var style = AppSettings.Shared.RimStyle;
        _crisp = style is RimStyle.Neon or RimStyle.Spectrum or RimStyle.Comets or RimStyle.Starlight;
        // Crisp styles at full DPI; soft styles at 1× (logical pixels).
        double s = _crisp ? 1.0 : 1.0 / _dpiScale;
        int w = Math.Max(16, (int)Math.Round(_bounds.Width * s)), h = Math.Max(16, (int)Math.Round(_bounds.Height * s));
        if (w == _w && h == _h && _swap != null) return;
        _rtv?.Dispose(); _rtv = null;
        if (_swap == null)
        {
            _swap = Gpu.Shared.Factory.CreateSwapChainForComposition(Gpu.Shared.Device, new SwapChainDescription1
            {
                Width = (uint)w, Height = (uint)h, Format = Format.B8G8R8A8_UNorm, SampleDescription = new SampleDescription(1, 0),
                BufferUsage = Usage.RenderTargetOutput, BufferCount = 2, Scaling = Scaling.Stretch,
                SwapEffect = SwapEffect.FlipSequential, AlphaMode = AlphaMode.Premultiplied,
            });
            _visual.SetContent(_swap);
        }
        else _swap.ResizeBuffers(2, (uint)w, (uint)h, Format.B8G8R8A8_UNorm).CheckError();
        // Stretch the swap chain over the whole monitor.
        _visual.SetTransform(new System.Numerics.Matrix3x2((float)_bounds.Width / w, 0, 0, (float)_bounds.Height / h, 0, 0));
        _dcomp.Commit();
        using var buf = _swap.GetBuffer<ID3D11Texture2D>(0);
        _rtv = Gpu.Shared.Device.CreateRenderTargetView(buf, null);
        _w = w; _h = h;
    }

    private bool _clearedHidden;

    public void Render()
    {
        EnsureSwapChain();
        // Thickness is in logical pixels, like the Mac's points.
        double pixelScale = (double)_w / _bounds.Width * _dpiScale;
        var u = Renderer.Prepare(_w, _h, pixelScale);
        if (Renderer.Fade < 0.002)
        {
            if (_clearedHidden) return;   // fully faded: nothing to draw
            _clearedHidden = true;
        }
        else _clearedHidden = false;
        Gpu.Shared.Draw(_rtv!, _w, _h, Gpu.Shared.RimPixel, ref u, Renderer.Bands, clearTransparent: true);
        _swap!.Present(0, PresentFlags.None);
    }

    public void ReassertTopmost() =>
        Native.SetWindowPos(_hwnd, Native.HWND_TOPMOST, 0, 0, 0, 0, Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE);

    public void Dispose()
    {
        try { _rtv?.Dispose(); _swap?.Dispose(); _visual.Dispose(); _target.Dispose(); _dcomp.Dispose(); } catch { }
        NativeWindow.Destroy(_hwnd);
    }
}

/// <summary>Owns the glow windows (one per monitor), rebuilding on display changes, and drives them each frame.</summary>
public sealed class GlowController
{
    public static GlowController Shared { get; } = new();
    private readonly List<GlowWindow> _windows = new();
    private bool _hooked;
    private TimeSpan _last;
    private double _lastTopmost, _lastHiddenTick;
    private string _layout = "";

    private GlowController()
    {
        AppSettings.Shared.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(AppSettings.RimEnabled) or nameof(AppSettings.RimAllScreens)) Apply();
        };
        Microsoft.Win32.SystemEvents.DisplaySettingsChanged += (_, _) => Application.Current?.Dispatcher.BeginInvoke(() => { _layout = ""; Apply(); });
    }

    public void Apply()
    {
        var s = AppSettings.Shared;
        if (!s.RimEnabled)
        {
            Teardown();
            return;
        }
        var screens = System.Windows.Forms.Screen.AllScreens.Where(x => s.RimAllScreens || x.Primary).ToList();
        var layout = string.Join(";", screens.Select(x => x.Bounds.ToString()));
        if (layout != _layout)
        {
            Teardown();
            _layout = layout;
            try
            {
                foreach (var sc in screens) _windows.Add(new GlowWindow(sc.Bounds));
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine(ex);
                Teardown();
                return;
            }
        }
        if (!_hooked) { CompositionTarget.Rendering += OnRendering; _hooked = true; }
    }

    private void Teardown()
    {
        if (_hooked) { CompositionTarget.Rendering -= OnRendering; _hooked = false; }
        foreach (var w in _windows) w.Dispose();
        _windows.Clear();
        _layout = "";
    }

    private void OnRendering(object? sender, EventArgs e)
    {
        if (e is RenderingEventArgs re) { if (re.RenderingTime == _last) return; _last = re.RenderingTime; }
        var now = Audio.Clock.Now;
        // Fully faded: drop to ~10 fps.
        bool hidden = _windows.All(w => w.Renderer.Fade < 0.005);
        if (hidden && now - _lastHiddenTick < 0.1) return;
        _lastHiddenTick = now;
        foreach (var w in _windows)
        {
            try { w.Render(); } catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }
        }
        if (now - _lastTopmost > 2)
        {
            _lastTopmost = now;
            foreach (var w in _windows) w.ReassertTopmost();
        }
    }
}
