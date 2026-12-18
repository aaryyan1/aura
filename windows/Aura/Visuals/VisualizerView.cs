using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using Aura.Core;
using Vortice.Direct3D11;
using Vortice.Direct3D9;
using Vortice.DXGI;
using D3D9Format = Vortice.Direct3D9.Format;
using Usage = Vortice.Direct3D9.Usage;
using PresentParameters = Vortice.Direct3D9.PresentParameters;
using Rect = System.Windows.Rect;

namespace Aura.Visuals;

/// <summary>D3D9Ex device used only to hand D3D11 textures to WPF's D3DImage.</summary>
internal static class D3D9Bridge
{
    private static IDirect3D9Ex? _d3d;
    private static IDirect3DDevice9Ex? _device;

    [DllImport("user32.dll")] private static extern IntPtr GetDesktopWindow();

    public static IDirect3DDevice9Ex Device
    {
        get
        {
            if (_device != null) return _device;
            _d3d = D3D9.Direct3DCreate9Ex();
            var pp = new PresentParameters
            {
                Windowed = true,
                SwapEffect = Vortice.Direct3D9.SwapEffect.Discard,
                DeviceWindowHandle = GetDesktopWindow(),
                PresentationInterval = PresentInterval.Default,
                BackBufferFormat = D3D9Format.Unknown,
                BackBufferWidth = 1,
                BackBufferHeight = 1,
            };
            _device = _d3d.CreateDeviceEx(0, DeviceType.Hardware, IntPtr.Zero,
                CreateFlags.HardwareVertexProcessing | CreateFlags.Multithreaded | CreateFlags.FpuPreserve, pp);
            return _device;
        }
    }
}

/// <summary>
/// The visualizer shader as a WPF element. Renders with D3D11 into a shared texture shown through D3DImage, so
/// WPF content (lyrics, controls) composes freely on top. Paced by WPF's render loop; draws nothing while hidden.
/// </summary>
public sealed class VisualizerView : FrameworkElement
{
    private readonly D3DImage _image = new();
    private readonly ShaderRenderer _renderer = new(ShaderRenderer.Kind.Visualizer);
    private ID3D11Texture2D? _tex;
    private ID3D11RenderTargetView? _rtv;
    private IDirect3DTexture9? _tex9;
    private IDirect3DSurface9? _surface9;
    private int _w, _h;
    private bool _hooked;
    private bool _failed;
    private TimeSpan _lastRenderTime;

    /// <summary>Below 0.9 this is the dim background version, drawn at half resolution.</summary>
    public float Intensity { get => _renderer.VizIntensity; set => _renderer.VizIntensity = value; }
    public VisualizerMode? FixedMode { get => _renderer.FixedMode; set => _renderer.FixedMode = value; }

    public VisualizerView()
    {
        IsVisibleChanged += (_, _) => UpdateHook();
        Loaded += (_, _) => UpdateHook();
        Unloaded += (_, _) => { Unhook(); ReleaseTargets(); };
        _image.IsFrontBufferAvailableChanged += (_, _) =>
        {
            if (_image.IsFrontBufferAvailable) { ReleaseTargets(); UpdateHook(); }
            else ReleaseTargets();
        };
        RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.Linear);
    }

    private void UpdateHook()
    {
        if (IsVisible && IsLoaded && !_failed) { if (!_hooked) { CompositionTarget.Rendering += OnRendering; _hooked = true; } }
        else Unhook();
    }

    private void Unhook()
    {
        if (_hooked) { CompositionTarget.Rendering -= OnRendering; _hooked = false; }
        _renderer.Idle();
    }

    protected override void OnRender(DrawingContext dc)
    {
        dc.DrawRectangle(Brushes.Black, null, new Rect(RenderSize));
        if (_surface9 != null) dc.DrawImage(_image, new Rect(RenderSize));
    }

    private void OnRendering(object? sender, EventArgs e)
    {
        // WPF can raise Rendering more than once per frame; draw once per frame.
        if (e is RenderingEventArgs re) { if (re.RenderingTime == _lastRenderTime) return; _lastRenderTime = re.RenderingTime; }
        var win = Window.GetWindow(this);
        if (win == null || win.WindowState == WindowState.Minimized || !_image.IsFrontBufferAvailable || ActualWidth < 2 || ActualHeight < 2)
        {
            _renderer.Idle();
            return;
        }
        try { Render(); }
        catch (Exception ex)
        {
            _failed = true;
            Unhook();
            System.Diagnostics.Debug.WriteLine(ex);
            App.ReportGpuError(ex);
        }
    }

    private void Render()
    {
        var dpi = VisualTreeHelper.GetDpi(this);
        var mode = _renderer.CurrentMode;
        double scale = Math.Min(dpi.DpiScaleX, ShaderRenderer.MaxScale(mode)) * (Intensity < 0.9 ? 0.5 : 1);
        static int Q(double v) => Math.Max(16, (int)(Math.Round(v / 16) * 16));
        int w = Q(ActualWidth * scale), h = Q(ActualHeight * scale);
        if (w != _w || h != _h || _rtv == null) CreateTargets(w, h);

        var u = _renderer.Prepare(_w, _h);
        Gpu.Shared.Draw(_rtv!, _w, _h, Gpu.Shared.VizPixel, ref u, _renderer.Bands);
        Gpu.Shared.Context.Flush();

        _image.Lock();
        _image.AddDirtyRect(new Int32Rect(0, 0, _w, _h));
        _image.Unlock();
    }

    private void CreateTargets(int w, int h)
    {
        ReleaseTargets();
        var dev = Gpu.Shared.Device;
        _tex = dev.CreateTexture2D(new Texture2DDescription
        {
            Width = (uint)w, Height = (uint)h, MipLevels = 1, ArraySize = 1,
            Format = Vortice.DXGI.Format.B8G8R8A8_UNorm, SampleDescription = new SampleDescription(1, 0),
            Usage = ResourceUsage.Default, BindFlags = BindFlags.RenderTarget | BindFlags.ShaderResource,
            MiscFlags = ResourceOptionFlags.Shared,
        });
        _rtv = dev.CreateRenderTargetView(_tex, null);
        IntPtr handle;
        using (var res = _tex.QueryInterface<IDXGIResource>()) handle = res.SharedHandle;
        _tex9 = D3D9Bridge.Device.CreateTexture((uint)w, (uint)h, 1, Usage.RenderTarget, D3D9Format.A8R8G8B8, Pool.Default, ref handle);
        _surface9 = _tex9.GetSurfaceLevel(0);
        _w = w; _h = h;
        _image.Lock();
        _image.SetBackBuffer(D3DResourceType.IDirect3DSurface9, _surface9.NativePointer, true);
        _image.Unlock();
        InvalidateVisual();
    }

    private void ReleaseTargets()
    {
        if (_surface9 != null)
        {
            _image.Lock();
            _image.SetBackBuffer(D3DResourceType.IDirect3DSurface9, IntPtr.Zero, true);
            _image.Unlock();
        }
        _surface9?.Dispose(); _surface9 = null;
        _tex9?.Dispose(); _tex9 = null;
        _rtv?.Dispose(); _rtv = null;
        _tex?.Dispose(); _tex = null;
        _w = _h = 0;
    }
}
