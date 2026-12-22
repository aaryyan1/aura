using System.Numerics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows.Media.Imaging;
using Aura.Core;
using Vortice.D3DCompiler;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;

namespace Aura.Visuals;

/// <summary>Must match `struct Uniforms` in Shaders.hlsl (144 bytes, 9 registers).</summary>
[StructLayout(LayoutKind.Sequential, Pack = 4)]
public struct ShaderUniforms
{
    public Vector2 Resolution;
    public float Time, Bass, Mid, Treble, Level, Beat;
    public Vector4 Color1, Color2, Color3;
    public float Thickness, Intensity, CornerRadius, NotchWidth, NotchHeight, Speed;
    public int Style, ColorMode;
    public float BeatAge, HasArt, Kick, Playing;
    /// <summary>Song change: 0 → 1 as the previous cover dissolves into the current one (1 when settled).</summary>
    public float ArtMix, PrevHasArt;
    public float Pad0, Pad1;

    public static ShaderUniforms Create() => new() { Thickness = 60, Intensity = 1, Speed = 1, BeatAge = 10, ArtMix = 1 };
}

/// <summary>The one D3D11 device, compiled shaders, and the album-art texture (with a full mip chain for cheap blur).</summary>
public sealed class Gpu
{
    private static Gpu? _shared;
    public static Gpu Shared => _shared ??= new Gpu();

    public ID3D11Device Device { get; }
    public ID3D11DeviceContext Context { get; }
    public IDXGIDevice DxgiDevice { get; }
    public IDXGIFactory2 Factory { get; }
    public ID3D11VertexShader Vertex { get; }
    public ID3D11PixelShader VizPixel { get; }
    public ID3D11PixelShader RimPixel { get; }
    public ID3D11SamplerState Sampler { get; }
    public ID3D11Buffer UniformBuffer { get; }
    public ID3D11Buffer BandBuffer { get; }
    public ID3D11BlendState Opaque { get; }
    public ID3D11RasterizerState NoCull { get; }

    private ID3D11Texture2D? _artTex, _prevTex;
    private ID3D11ShaderResourceView? _artSrv, _prevSrv;
    private double _artChangedAt = -100;
    private const double ArtFadeSeconds = 1.6;
    private readonly ID3D11ShaderResourceView _blankSrv;
    private int _artVersion = -1;
    private readonly object _lock = new();

    static Gpu()
    {
        if (Marshal.SizeOf<ShaderUniforms>() != 144) throw new InvalidOperationException("ShaderUniforms must be 144 bytes");
    }

    private Gpu()
    {
        var levels = new[] { FeatureLevel.Level_11_1, FeatureLevel.Level_11_0, FeatureLevel.Level_10_1, FeatureLevel.Level_10_0 };
        var flags = DeviceCreationFlags.BgraSupport;
        ID3D11Device? dev;
        ID3D11DeviceContext? ctx;
        var hr = D3D11.D3D11CreateDevice(IntPtr.Zero, DriverType.Hardware, flags, levels, out dev, out ctx);
        if (hr.Failure || dev == null)
            D3D11.D3D11CreateDevice(IntPtr.Zero, DriverType.Warp, flags, levels, out dev, out ctx).CheckError();
        Device = dev!;
        Context = ctx!;
        using (var mt = Device.QueryInterfaceOrNull<ID3D11Multithread>()) mt?.SetMultithreadProtected(true);
        DxgiDevice = Device.QueryInterface<IDXGIDevice>();
        using (var adapter = DxgiDevice.GetAdapter()) Factory = adapter.GetParent<IDXGIFactory2>();

        var src = ShaderSource();
        Vertex = Device.CreateVertexShader(Bytecode(src, "fullscreenVertex", "vs_5_0"));
        VizPixel = Device.CreatePixelShader(Bytecode(src, "vizFragment", "ps_5_0"));
        RimPixel = Device.CreatePixelShader(Bytecode(src, "rimFragment", "ps_5_0"));

        Sampler = Device.CreateSamplerState(new SamplerDescription
        {
            Filter = Filter.Anisotropic,
            AddressU = TextureAddressMode.Mirror,
            AddressV = TextureAddressMode.Mirror,
            AddressW = TextureAddressMode.Mirror,
            MaxAnisotropy = 8,
            ComparisonFunc = ComparisonFunction.Never,
            MinLOD = 0,
            MaxLOD = float.MaxValue,
        });
        UniformBuffer = Device.CreateBuffer(144, BindFlags.ConstantBuffer, ResourceUsage.Default, CpuAccessFlags.None, ResourceOptionFlags.None, 0);
        BandBuffer = Device.CreateBuffer(256, BindFlags.ConstantBuffer, ResourceUsage.Default, CpuAccessFlags.None, ResourceOptionFlags.None, 0);
        Opaque = Device.CreateBlendState(BlendDescription.Opaque);
        // The full-screen triangle winds counter-clockwise; D3D's default state would cull it.
        NoCull = Device.CreateRasterizerState(RasterizerDescription.CullNone);

        var blank = Device.CreateTexture2D(new uint[] { 0 }, Format.B8G8R8A8_UNorm, 1, 1, 1, 1, BindFlags.ShaderResource, ResourceOptionFlags.None, ResourceUsage.Default, CpuAccessFlags.None);
        _blankSrv = Device.CreateShaderResourceView(blank, null);
    }

    public static string SourceHash(string src) =>
        Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(src.Replace("\r\n", "\n"))))[..16];

    public static string ShaderSource()
    {
        using var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("Aura.Visuals.Shaders.hlsl")!;
        using var r = new StreamReader(s);
        return r.ReadToEnd();
    }

    /// <summary>
    /// Shader bytecode: precompiled copies shipped in the app (compiling the visualizer takes ~10 s), then a local cache,
    /// and only then the compiler. Precompiled copies are used only if they were built from this exact source.
    /// </summary>
    private static byte[] Bytecode(string src, string entry, string profile)
    {
        var hash = SourceHash(src);
        var asm = Assembly.GetExecutingAssembly();
        using (var hs = asm.GetManifestResourceStream("Aura.Visuals.Compiled.hash"))
        using (var cs = asm.GetManifestResourceStream($"Aura.Visuals.Compiled.{entry}.cso"))
        {
            if (hs != null && cs != null && new StreamReader(hs).ReadToEnd().Trim() == hash)
            {
                using var ms = new MemoryStream();
                cs.CopyTo(ms);
                return ms.ToArray();
            }
        }
        var cache = Path.Combine(App.LogDir, "shaders", $"{entry}-{hash}.cso");
        try { if (File.Exists(cache)) return File.ReadAllBytes(cache); } catch { }
        var bytes = Compile(src, entry, profile);
        try { Directory.CreateDirectory(Path.GetDirectoryName(cache)!); File.WriteAllBytes(cache, bytes); } catch { }
        return bytes;
    }

    /// <summary>Developer step: writes precompiled shaders into the project (`Aura.exe --compile-shaders Visuals/Compiled`).</summary>
    public static void WritePrecompiled(string dir)
    {
        var src = ShaderSource();
        Directory.CreateDirectory(dir);
        foreach (var (entry, profile) in new[] { ("fullscreenVertex", "vs_5_0"), ("vizFragment", "ps_5_0"), ("rimFragment", "ps_5_0") })
            File.WriteAllBytes(Path.Combine(dir, entry + ".cso"), Compile(src, entry, profile));
        File.WriteAllText(Path.Combine(dir, "hash"), SourceHash(src));
    }

    private static byte[] Compile(string src, string entry, string profile)
    {
        var hr = Compiler.Compile(src, null!, null!, entry, "Shaders.hlsl", profile, ShaderFlags.OptimizationLevel3, out var blob, out var err);
        if (hr.Failure || blob == null)
        {
            var msg = err != null ? System.Text.Encoding.ASCII.GetString(err.AsBytes()) : hr.ToString();
            throw new InvalidOperationException($"Shader compile failed ({entry}):\n{msg}");
        }
        var bytes = blob.AsBytes();
        blob.Dispose();
        err?.Dispose();
        return bytes;
    }

    /// <summary>The current cover (re-uploaded when it changes), or a 1×1 placeholder.</summary>
    public (ID3D11ShaderResourceView srv, bool hasArt) CurrentArt()
    {
        var center = NowPlayingCenter.Shared;
        if (center.ArtworkVersion != _artVersion)
        {
            bool first = _artVersion == -1;
            _artVersion = center.ArtworkVersion;
            // Keep the outgoing cover on the GPU for the length of the cross-fade.
            _prevSrv?.Dispose(); _prevTex?.Dispose();
            (_prevSrv, _prevTex) = (_artSrv, _artTex);
            _artSrv = null; _artTex = null;
            if (center.Artwork is BitmapSource img) Upload(img);
            if (!first) _artChangedAt = Audio.Clock.Now;
        }
        return _artSrv != null ? (_artSrv, true) : (_blankSrv, false);
    }

    /// <summary>Where the change of cover is: 0 → 1 (eased), and whether there was a cover before.</summary>
    public (float mix, bool prevHasArt) ArtTransition()
    {
        lock (_lock)
        {
        CurrentArt();
        double t = Math.Clamp((Audio.Clock.Now - _artChangedAt) / ArtFadeSeconds, 0, 1);
        if (t >= 1 && _prevSrv != null) { _prevSrv.Dispose(); _prevSrv = null; _prevTex?.Dispose(); _prevTex = null; }
        return ((float)(t * t * (3 - 2 * t)), _prevSrv != null);
        }
    }

    private void Upload(BitmapSource img)
    {
        try
        {
            int w = img.PixelWidth, h = img.PixelHeight;
            var px = new byte[w * h * 4];
            img.CopyPixels(px, w * 4, 0);
            var desc = new Texture2DDescription
            {
                Width = (uint)w, Height = (uint)h, MipLevels = 0, ArraySize = 1,
                Format = Format.B8G8R8A8_UNorm, SampleDescription = new SampleDescription(1, 0),
                Usage = ResourceUsage.Default, BindFlags = BindFlags.ShaderResource | BindFlags.RenderTarget,
                MiscFlags = ResourceOptionFlags.GenerateMips,
            };
            _artTex = Device.CreateTexture2D(desc);
            Context.UpdateSubresource(px, _artTex, 0, (uint)(w * 4), 0, null);
            _artSrv = Device.CreateShaderResourceView(_artTex, null);
            Context.GenerateMips(_artSrv);
        }
        catch { _artSrv = null; _artTex = null; }
    }

    /// <summary>Draws one full-screen triangle with the given pixel shader into <paramref name="rtv"/>.</summary>
    public void Draw(ID3D11RenderTargetView rtv, int w, int h, ID3D11PixelShader ps, ref ShaderUniforms u, float[] bands, bool clearTransparent = false)
    {
        lock (_lock)
        {
            var ctx = Context;
            var (art, _) = CurrentArt();
            ctx.UpdateSubresource(ref u, UniformBuffer, 0, 0, 0, null);
            ctx.UpdateSubresource(bands, BandBuffer, 0, 0, 0, null);
            ctx.OMSetRenderTargets(rtv);
            if (clearTransparent) ctx.ClearRenderTargetView(rtv, new Vortice.Mathematics.Color4(0, 0, 0, 0));
            ctx.OMSetBlendState(Opaque);
            ctx.RSSetState(NoCull);
            ctx.RSSetViewport(0, 0, w, h);
            ctx.IASetPrimitiveTopology(PrimitiveTopology.TriangleList);
            ctx.VSSetShader(Vertex);
            ctx.PSSetShader(ps);
            ctx.PSSetConstantBuffers(0, new[] { UniformBuffer, BandBuffer });
            ctx.PSSetShaderResources(0, 2, new[] { art, _prevSrv ?? art });
            ctx.PSSetSampler(0, Sampler);
            ctx.Draw(3, 0);
        }
    }

    public bool HasArt { get { lock (_lock) return CurrentArt().hasArt; } }

    /// <summary>Renders a mode into a small bitmap (for the mode gallery).</summary>
    public BitmapSource RenderStill(VisualizerMode mode, int w, int h, Palette p)
    {
        lock (_lock)
        {
            var desc = new Texture2DDescription
            {
                Width = (uint)w, Height = (uint)h, MipLevels = 1, ArraySize = 1, Format = Format.B8G8R8A8_UNorm,
                SampleDescription = new SampleDescription(1, 0), Usage = ResourceUsage.Default, BindFlags = BindFlags.RenderTarget,
            };
            using var tex = Device.CreateTexture2D(desc);
            using var rtv = Device.CreateRenderTargetView(tex, null);
            var u = ShaderUniforms.Create();
            u.Resolution = new Vector2(w, h);
            u.Time = 9.5f; u.Bass = 0.4f; u.Mid = 0.35f; u.Treble = 0.3f; u.Level = 0.45f; u.Beat = 0.3f; u.Kick = 0.1f;
            u.BeatAge = 0.6f; u.Playing = 1; u.Intensity = 1;
            u.Color1 = p.Primary; u.Color2 = p.Secondary; u.Color3 = p.Accent;
            u.HasArt = HasArt ? 1 : 0;
            u.Style = (int)mode;
            var bands = Enumerable.Repeat(0.4f, 64).ToArray();
            Draw(rtv, w, h, VizPixel, ref u, bands);
            desc.Usage = ResourceUsage.Staging; desc.BindFlags = BindFlags.None; desc.CPUAccessFlags = CpuAccessFlags.Read;
            using var staging = Device.CreateTexture2D(desc);
            Context.CopyResource(staging, tex);
            var map = Context.Map(staging, 0, MapMode.Read, Vortice.Direct3D11.MapFlags.None);
            var bmp = BitmapSource.Create(w, h, 96, 96, System.Windows.Media.PixelFormats.Bgr32, null, map.DataPointer, (int)map.RowPitch * h, (int)map.RowPitch);
            Context.Unmap(staging, 0);
            bmp.Freeze();
            return bmp;
        }
    }
}

/// <summary>
/// Draws either the screen-edge glow or the visualizer from smoothed motion and the palette (port of ShaderRenderer).
/// Time only moves forward smoothly; audio never jolts it. Mode switches dip through black.
/// </summary>
public sealed class ShaderRenderer
{
    public enum Kind { Rim, Visualizer }

    public Kind RenderKind;
    public VisualizerMode? FixedMode;
    public float VizIntensity = 1;
    private float _time;
    private double _lastFrame = Audio.Clock.Now;
    private Vector4 _c1, _c2, _c3;
    private float _fade, _playing;
    private VisualizerMode? _shownMode;
    private float _modeFade = 1;
    private bool _switching;

    public ShaderRenderer(Kind kind)
    {
        RenderKind = kind;
        var p = NowPlayingCenter.Shared.Palette;
        (_c1, _c2, _c3) = (p.Primary, p.Secondary, p.Accent);
    }

    /// <summary>Glow fade (0…1), so overlay windows can slow down when fully hidden.</summary>
    public float Fade => _fade;

    /// <summary>Highest useful pixel scale per mode. Soft, blurry modes gain nothing from high DPI.</summary>
    public static double MaxScale(VisualizerMode m) => m switch
    {
        VisualizerMode.Nebula or VisualizerMode.Galaxy or VisualizerMode.Liquid or VisualizerMode.Drift => 1.0,
        VisualizerMode.Tunnel or VisualizerMode.Warp or VisualizerMode.Hyperspace => 1.2,
        _ => 1.5,
    };

    public VisualizerMode CurrentMode => _shownMode ?? FixedMode ?? AppSettings.Shared.VisualizerMode;

    /// <summary>Resets the clock after a pause in drawing (hidden window) so time doesn't jump.</summary>
    public void Idle() => _lastFrame = Audio.Clock.Now;

    public ShaderUniforms Prepare(int pixelW, int pixelH, double rimPixelScale = 1)
    {
        var now = Audio.Clock.Now;
        double dtD = Math.Min(0.1, now - _lastFrame);
        float dt = (float)dtD;
        _lastFrame = now;
        var settings = AppSettings.Shared;
        var center = NowPlayingCenter.Shared;
        var m = Audio.Motion.Shared.Sample();

        Vector4 t1, t2, t3;
        if (settings.ColorMode == ColorMode.Custom)
        {
            t1 = Palette.FromColor(AppSettings.ParseHex(settings.CustomColor1));
            t2 = Palette.FromColor(AppSettings.ParseHex(settings.CustomColor2));
            t3 = Palette.FromColor(AppSettings.ParseHex(settings.CustomColor3));
        }
        else
        {
            var p = center.Palette;
            (t1, t2, t3) = (p.Primary, p.Secondary, p.Accent);
        }
        float k = (float)(1 - Math.Exp(-dtD / 0.7));
        _c1 += (t1 - _c1) * k;
        _c2 += (t2 - _c2) * k;
        _c3 += (t3 - _c3) * k;
        _playing = Audio.Smooth.Approach(_playing, center.IsPlaying ? 1 : 0, dtD, 0.9, 1.2);

        var u = ShaderUniforms.Create();
        u.Bass = m.Bass; u.Mid = m.Mid; u.Treble = m.Treble; u.Level = m.Level;
        u.Beat = m.Pulse; u.Kick = m.Kick; u.BeatAge = m.BeatAge; u.Playing = _playing;
        u.Color1 = _c1; u.Color2 = _c2; u.Color3 = _c3;
        u.ColorMode = (int)settings.ColorMode;
        float speed = RenderKind == Kind.Visualizer ? (float)settings.VizSpeed : (float)settings.RimSpeed;
        _time += dt * speed * (0.75f + m.Glide * 0.45f);
        u.Time = _time;
        u.Speed = speed;
        u.HasArt = Gpu.Shared.HasArt ? 1 : 0;
        var (mix, prevHas) = Gpu.Shared.ArtTransition();
        u.ArtMix = mix;
        u.PrevHasArt = prevHas ? 1 : 0;

        if (RenderKind == Kind.Rim)
        {
            bool wantVisible = !settings.RimOnlyWhenPlaying || center.IsPlaying;
            _fade = Audio.Smooth.Approach(_fade, wantVisible ? 1 : 0, dtD, 0.6, 0.9);
            u.Thickness = (float)(settings.RimThickness * rimPixelScale);
            u.Intensity = (float)settings.RimIntensity * _fade;
            u.CornerRadius = 0;
            u.NotchWidth = 0; u.NotchHeight = 0;   // Windows screens have no notch.
            u.Style = (int)settings.RimStyle;
        }
        else
        {
            var wanted = FixedMode ?? settings.VisualizerMode;
            _shownMode ??= wanted;
            if (wanted != _shownMode) _switching = true;
            if (_switching)
            {
                _modeFade = Math.Max(0, _modeFade - dt / 0.28f);
                if (_modeFade == 0) { _shownMode = wanted; _switching = false; }
            }
            else _modeFade = Math.Min(1, _modeFade + dt / 0.45f);
            float eased = _modeFade * _modeFade * (3 - 2 * _modeFade);
            u.Intensity = VizIntensity * eased;
            u.Style = (int)_shownMode.Value;
        }
        u.Resolution = new Vector2(pixelW, pixelH);
        return u;
    }

    public float[] Bands => Audio.Motion.Shared.Sample().Bands;
}
