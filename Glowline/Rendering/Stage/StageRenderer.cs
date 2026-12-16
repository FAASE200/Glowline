using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Threading;
using Glowline.Models;
using Glowline.Services;
using Vortice.D3DCompiler;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;
using Vortice.Mathematics;
using static Vortice.Direct3D11.D3D11;

namespace Glowline.Rendering.Stage;

/// <summary>One object ready to draw: its body, its place and how visible it is now.</summary>
public readonly record struct StageItem(StageObject Object, string MeshKey, Func<StageMesh> Build, Matrix4x4 World, float Glow, float Opacity, StageSung Lit = default);

/// <summary>The part of a word that is already sung: another color up to a point along the word.</summary>
public readonly record struct StageSung(Vector3 Color, float Amount, float Edge, float Slope, float Glow);

/// <summary>What the editor adds to the picture: the floor with its axes and a line around what is selected.</summary>
public readonly record struct StageGuides(bool Grid, string? Selected, Vector3 Center, float Reach, StageFloor Floor = StageFloor.Ground, double PixelScale = 1);

/// <summary>The plane the grid lies on: the ground, or the one a straight view looks at.</summary>
public enum StageFloor { Ground, Front, Side }

/// <summary>
/// Draws the 3D stage into a BGRA picture with premultiplied alpha, so it can sit between flat layers.
/// All the graphics card work of the stage lives here; nothing is created until there is something to draw.
/// </summary>
public sealed class StageRenderer : IDisposable
{
    [StructLayout(LayoutKind.Sequential)]
    struct Data
    {
        public Matrix4x4 World, ViewProjection, LightViewProjection;
        public Vector4 Cam, Light, LightColor, BaseMetal, Surface, Wear, Sky, Ground, Key, Side, Rim, KeyDir, SideDir, RimDir, Sung, Skin, Shine;
    }

    sealed class Body : IDisposable
    {
        public readonly ID3D11Buffer? Corners, Triangles;
        public readonly uint Count;
        public readonly Vector3 Min, Max;
        public readonly IReadOnlyList<StageMesh.Part> Parts;
        public bool Used;

        public Body(ID3D11Device device, StageMesh mesh)
        {
            Parts = mesh.Parts;
            if (mesh.IsEmpty) return;
            Corners = device.CreateBuffer(mesh.Corners, BindFlags.VertexBuffer, ResourceUsage.Immutable);
            Triangles = device.CreateBuffer(mesh.Triangles, BindFlags.IndexBuffer, ResourceUsage.Immutable);
            Count = (uint)mesh.TriangleCount * 3;
            (Min, Max) = (mesh.Min, mesh.Max);
        }

        public void Dispose() { Corners?.Dispose(); Triangles?.Dispose(); }
    }

    /// <summary>A picture of the user in the graphics card. A GIF writes its frames over the same one.</summary>
    sealed class Skin : IDisposable
    {
        public required StagePicture Source { get; init; }
        public required ID3D11Texture2D Texture { get; init; }
        public required ID3D11ShaderResourceView View { get; init; }
        public int Frame;
        public bool Used;
        public void Dispose() { View.Dispose(); Texture.Dispose(); }
    }

    /// <summary>One thing to draw: a whole body, or a part of a model (-1 for the whole).</summary>
    readonly record struct Piece(StageItem Item, Body Body, int Part, float Distance);

    static readonly ID3D11ShaderResourceView[] NoPictures = { null!, null! };
    static readonly ID3D11RenderTargetView[] NoTargets = Array.Empty<ID3D11RenderTargetView>();

    readonly ID3D11Device _device;
    readonly ID3D11DeviceContext _c;
    readonly List<IDisposable> _own = new(), _sized = new();
    readonly Dictionary<string, Body> _bodies = new(StringComparer.Ordinal);
    readonly Dictionary<string, Skin> _skins = new(StringComparer.Ordinal);
    readonly List<Piece> _solid = new(), _clear = new();
    readonly ID3D11VertexShader _vs, _shadowVs, _shadowCutVs, _postVs;
    readonly ID3D11PixelShader _ps, _shadowCutPs, _bright, _blur, _final;
    // The editor's own drawing, made the first time it is asked for.
    (ID3D11VertexShader GridVs, ID3D11PixelShader GridPs, ID3D11PixelShader Mask, ID3D11PixelShader Outline, ID3D11DepthStencilState Behind)? _guides;
    ID3D11RenderTargetView? _maskRtv;
    ID3D11ShaderResourceView? _maskSrv;
    readonly ID3D11InputLayout _layout;
    readonly ID3D11Buffer _data, _post;
    readonly ID3D11SamplerState _compare, _linear, _wrap;
    readonly ID3D11RasterizerState _twoSided, _frontOnly, _shadowRaster;
    readonly ID3D11BlendState _blend;
    readonly ID3D11DepthStencilState _depth;
    readonly ID3D11Query _done;
    readonly (ID3D11Query Disjoint, ID3D11Query From, ID3D11Query To)[] _timers = new (ID3D11Query, ID3D11Query, ID3D11Query)[6];
    readonly bool[] _timing = new bool[6];
    int _timer;

    ID3D11Texture2D? _shadow, _color, _resolved, _coverTexture, _output;
    ID3D11DepthStencilView? _shadowDsv, _depthView;
    ID3D11ShaderResourceView? _shadowSrv, _resolvedSrv, _coverSrv;
    ID3D11RenderTargetView? _colorRtv, _outRtv;
    readonly ID3D11RenderTargetView?[] _glowRtv = new ID3D11RenderTargetView?[2];
    readonly ID3D11ShaderResourceView?[] _glowSrv = new ID3D11ShaderResourceView?[2];
    uint _glowWidth, _glowHeight;
    int _samples = 1, _shadowSize;
    StageSettings _settings = new();

    public string Adapter { get; }
    public int Width { get; private set; }
    public int Height { get; private set; }
    public int Samples => _samples;
    /// <summary>The moment animated pictures are drawn at.</summary>
    public double Time { get; set; }

    /// <summary>Time the graphics card needed for a recent picture.</summary>
    public double GpuMilliseconds { get; private set; }

    sealed record Programs(byte[] Vs, byte[] ShadowVs, byte[] ShadowCutVs, byte[] ShadowCutPs, byte[] Ps, byte[] PostVs, byte[] Bright, byte[] Blur, byte[] Final);

    static readonly Lazy<Programs> Code = new(() => new Programs(
        Compile(StageShaders.Scene, "VS", "vs_5_0"), Compile(StageShaders.Scene, "ShadowVS", "vs_5_0"),
        Compile(StageShaders.Scene, "ShadowCutVS", "vs_5_0"), Compile(StageShaders.Scene, "ShadowCutPS", "ps_5_0"), Compile(StageShaders.Scene, "PS", "ps_5_0"),
        Compile(StageShaders.Post, "VS", "vs_5_0"), Compile(StageShaders.Post, "Bright", "ps_5_0"), Compile(StageShaders.Post, "Blur", "ps_5_0"),
        Compile(StageShaders.Post, "Final", "ps_5_0")));

    static readonly Lazy<(byte[] GridVs, byte[] GridPs, byte[] Mask, byte[] Outline)> GuideCode = new(() => (
        Compile(StageShaders.Scene, "GridVS", "vs_5_0"), Compile(StageShaders.Scene, "GridPS", "ps_5_0"),
        Compile(StageShaders.Scene, "MaskPS", "ps_5_0"), Compile(StageShaders.Post, "Outline", "ps_5_0")));

    static byte[] Compile(string code, string entry, string profile) =>
        Compiler.Compile(code, entry, entry, profile, ShaderFlags.OptimizationLevel3, EffectFlags.None).ToArray();

    T Own<T>(T x) where T : IDisposable { _own.Add(x); return x; }
    T Sized<T>(T x) where T : IDisposable { _sized.Add(x); return x; }

    /// <param name="software">Draw with the processor (only for still pictures).</param>
    /// <param name="luid">The adapter WPF uses, so both can share the picture; 0 for the default one.</param>
#pragma warning disable CS8618 // The catch rethrows, so every field is set when the constructor returns.
    public StageRenderer(bool software, long luid = 0)
    {
        using var adapter = software || luid == 0 ? null : FindAdapter(luid);
        D3D11CreateDevice(adapter?.NativePointer ?? IntPtr.Zero,
            adapter is not null ? DriverType.Unknown : software ? DriverType.Warp : DriverType.Hardware,
            DeviceCreationFlags.BgraSupport, new[] { FeatureLevel.Level_11_0 }, out _device!, out _c!).CheckError();
        try
        {
            using (var dxgi = _device.QueryInterface<IDXGIDevice>())
            using (var used = dxgi.GetAdapter())
                Adapter = used.Description.Description.TrimEnd('\0', ' ');
            var code = Code.Value;
            _vs = Own(_device.CreateVertexShader(code.Vs));
            _shadowVs = Own(_device.CreateVertexShader(code.ShadowVs));
            _shadowCutVs = Own(_device.CreateVertexShader(code.ShadowCutVs));
            _shadowCutPs = Own(_device.CreatePixelShader(code.ShadowCutPs));
            _ps = Own(_device.CreatePixelShader(code.Ps));
            _postVs = Own(_device.CreateVertexShader(code.PostVs));
            _bright = Own(_device.CreatePixelShader(code.Bright));
            _blur = Own(_device.CreatePixelShader(code.Blur));
            _final = Own(_device.CreatePixelShader(code.Final));
            _layout = Own(_device.CreateInputLayout(new[]
            {
                new InputElementDescription("POSITION", 0, Format.R32G32B32_Float, 0, 0),
                new InputElementDescription("NORMAL", 0, Format.R32G32B32_Float, 12, 0),
                new InputElementDescription("TEXCOORD", 0, Format.R32G32B32_Float, 24, 0),
                new InputElementDescription("COLOR", 0, Format.R8G8B8A8_UNorm, 36, 0),
            }, code.Vs));
            _data = Own(_device.CreateBuffer(new BufferDescription((uint)Marshal.SizeOf<Data>(), BindFlags.ConstantBuffer)));
            _post = Own(_device.CreateBuffer(new BufferDescription(16, BindFlags.ConstantBuffer)));
            const TextureAddressMode clamp = TextureAddressMode.Clamp, wrap = TextureAddressMode.Wrap;
            _linear = Own(_device.CreateSamplerState(new SamplerDescription(Filter.MinMagMipLinear, clamp, clamp, clamp)));
            _wrap = Own(_device.CreateSamplerState(new SamplerDescription(Filter.Anisotropic, wrap, wrap, wrap, 0, 8, ComparisonFunction.Never, 0, float.MaxValue)));
            _compare = Own(_device.CreateSamplerState(new SamplerDescription(Filter.ComparisonMinMagLinearMipPoint, clamp, clamp, clamp, 0, 1, ComparisonFunction.LessEqual, 0, float.MaxValue)));
            _twoSided = Own(_device.CreateRasterizerState(new RasterizerDescription(CullMode.None, FillMode.Solid) { MultisampleEnable = true, DepthClipEnable = true }));
            _frontOnly = Own(_device.CreateRasterizerState(new RasterizerDescription(CullMode.Back, FillMode.Solid) { MultisampleEnable = true, DepthClipEnable = true, FrontCounterClockwise = true }));
            _shadowRaster = Own(_device.CreateRasterizerState(new RasterizerDescription(CullMode.None, FillMode.Solid) { DepthClipEnable = true, SlopeScaledDepthBias = 2 }));
            _blend = Own(_device.CreateBlendState(new BlendDescription(Blend.One, Blend.InverseSourceAlpha)));
            _depth = Own(_device.CreateDepthStencilState(DepthStencilDescription.Default));
            _done = Own(_device.CreateQuery(new QueryDescription(QueryType.Event, QueryFlags.None)));
            for (var i = 0; i < _timers.Length; i++)
                _timers[i] = (Own(_device.CreateQuery(new QueryDescription(QueryType.TimestampDisjoint, QueryFlags.None))),
                    Own(_device.CreateQuery(new QueryDescription(QueryType.Timestamp, QueryFlags.None))),
                    Own(_device.CreateQuery(new QueryDescription(QueryType.Timestamp, QueryFlags.None))));
        }
        catch
        {
            Dispose();
            throw;
        }
    }
#pragma warning restore CS8618

    static IDXGIAdapter1? FindAdapter(long luid)
    {
        if (DXGI.CreateDXGIFactory1<IDXGIFactory1>(out var factory).Failure || factory is null) return null;
        using (factory)
            for (uint i = 0; factory.EnumAdapters1(i, out var adapter).Success; i++)
            {
                var id = adapter.Description1.Luid;
                if ((((long)id.HighPart << 32) | id.LowPart) == luid) return adapter;
                adapter.Dispose();
            }
        return null;
    }

    /// <summary>Prepares the pictures the stage is drawn on. Cheap when nothing changed.</summary>
    /// <returns>True when the output picture is a new one.</returns>
    public bool Resize(int width, int height, StageSettings settings, bool shared)
    {
        if (_output is not null && width == Width && height == Height && settings.SameAs(_settings)) return false;
        foreach (var d in _sized) d.Dispose();
        _sized.Clear();
        (_maskRtv, _maskSrv) = (null, null);
        _c.ClearState();
        _settings = settings.Clone();
        (Width, Height) = (width, height);
        var (w, h) = ((uint)width, (uint)height);
        const Format hdr = Format.R16G16B16A16_Float;

        _samples = 1;
        for (var want = settings.Antialiasing; want > 1; want /= 2)
        {
            if (_device.CheckMultisampleQualityLevels(hdr, (uint)want) == 0) continue;
            if (_device.CheckMultisampleQualityLevels(Format.D32_Float, (uint)want) == 0) continue;
            _samples = want;
            break;
        }
        var samples = new SampleDescription((uint)_samples, 0);
        _color = Sized(_device.CreateTexture2D(new Texture2DDescription(hdr, w, h, 1, 1,
            _samples > 1 ? BindFlags.RenderTarget : BindFlags.RenderTarget | BindFlags.ShaderResource) { SampleDescription = samples }));
        _colorRtv = Sized(_device.CreateRenderTargetView(_color));
        var depth = Sized(_device.CreateTexture2D(new Texture2DDescription(Format.D32_Float, w, h, 1, 1, BindFlags.DepthStencil) { SampleDescription = samples }));
        _depthView = Sized(_device.CreateDepthStencilView(depth));
        _resolved = _samples > 1 ? Sized(_device.CreateTexture2D(new Texture2DDescription(hdr, w, h, 1, 1, BindFlags.ShaderResource))) : _color;
        _resolvedSrv = Sized(_device.CreateShaderResourceView(_resolved));

        (_glowWidth, _glowHeight) = (Math.Max(1, w / 4), Math.Max(1, h / 4));
        for (var i = 0; i < 2; i++)
        {
            (_glowRtv[i], _glowSrv[i]) = (null, null);
            if (!settings.Glow) continue;
            var glow = Sized(_device.CreateTexture2D(new Texture2DDescription(hdr, _glowWidth, _glowHeight, 1, 1, BindFlags.RenderTarget | BindFlags.ShaderResource)));
            _glowRtv[i] = Sized(_device.CreateRenderTargetView(glow));
            _glowSrv[i] = Sized(_device.CreateShaderResourceView(glow));
        }

        _output = Sized(_device.CreateTexture2D(new Texture2DDescription(Format.B8G8R8A8_UNorm, w, h, 1, 1, BindFlags.RenderTarget | BindFlags.ShaderResource)
        { MiscFlags = shared ? ResourceOptionFlags.Shared : ResourceOptionFlags.None }));
        _outRtv = Sized(_device.CreateRenderTargetView(_output));

        if (_shadowSize != settings.Shadows) ResizeShadow(settings.Shadows);
        return true;
    }

    void ResizeShadow(int size)
    {
        _shadowSrv?.Dispose();
        _shadowDsv?.Dispose();
        _shadow?.Dispose();
        (_shadowSrv, _shadowDsv, _shadow) = (null, null, null);
        _shadowSize = size;
        if (size <= 0) return;
        _shadow = _device.CreateTexture2D(new Texture2DDescription(Format.R32_Typeless, (uint)size, (uint)size, 1, 1, BindFlags.DepthStencil | BindFlags.ShaderResource));
        _shadowDsv = _device.CreateDepthStencilView(_shadow, new DepthStencilViewDescription(DepthStencilViewDimension.Texture2D, Format.D32_Float));
        _shadowSrv = _device.CreateShaderResourceView(_shadow, new ShaderResourceViewDescription(ShaderResourceViewDimension.Texture2D, Format.R32_Float, 0, 1));
    }

    public IntPtr SharedHandle
    {
        get
        {
            using var resource = _output!.QueryInterface<IDXGIResource>();
            return resource.SharedHandle;
        }
    }

    /// <summary>The song's cover as BGRA pixels, or null when there is none.</summary>
    public void SetCover(byte[]? pixels, int width, int height)
    {
        _coverSrv?.Dispose();
        _coverTexture?.Dispose();
        (_coverSrv, _coverTexture) = (null, null);
        if (pixels is null || width < 1 || height < 1 || pixels.Length < width * height * 4) return;
        (_coverTexture, _coverSrv) = Upload(pixels, width, height);
    }

    (ID3D11Texture2D, ID3D11ShaderResourceView) Upload(byte[] pixels, int width, int height)
    {
        var texture = _device.CreateTexture2D(new Texture2DDescription(Format.B8G8R8A8_UNorm_SRgb, (uint)width, (uint)height, 1, 0,
            BindFlags.ShaderResource | BindFlags.RenderTarget) { MiscFlags = ResourceOptionFlags.GenerateMips });
        _c.UpdateSubresource(pixels, texture, 0, (uint)width * 4);
        var view = _device.CreateShaderResourceView(texture);
        _c.GenerateMips(view);
        return (texture, view);
    }

    /// <summary>A picture of the user, sent to the card the first time it is worn.</summary>
    ID3D11ShaderResourceView? SkinFor(string key)
    {
        if (StageAssets.Skin(key) is not { } source) return null;
        if (_skins.TryGetValue(key, out var skin) && !ReferenceEquals(skin.Source, source))
        {
            skin.Dispose();
            _skins.Remove(key);
            skin = null;
        }
        var frame = source.FrameAt(Time);
        if (skin is null)
        {
            var (texture, view) = Upload(source.Frames[frame], source.Width, source.Height);
            _skins[key] = skin = new Skin { Source = source, Texture = texture, View = view, Frame = frame };
        }
        else if (skin.Frame != frame)
        {
            _c.UpdateSubresource(source.Frames[frame], skin.Texture, 0, (uint)source.Width * 4);
            _c.GenerateMips(skin.View);
            skin.Frame = frame;
        }
        skin.Used = true;
        return skin.View;
    }

    /// <summary>What a piece wears: the cover, a picture of the user or one of its model.</summary>
    ID3D11ShaderResourceView? WornBy(in Piece p)
    {
        var o = p.Item.Object;
        if (p.Part >= 0) return p.Body.Parts[p.Part].Look.Picture is var n and >= 0 ? SkinFor($"{o.Asset}#{n}") : null;
        if (!o.Wears) return null;
        return o.Asset.Length > 0 && SkinFor(o.Asset) is { } own ? own : o.Cover || o.Kind == StageKind.Picture ? _coverSrv : null;
    }

    /// <summary>The box around an object's body, for picking it in the editor; null until it has been drawn.</summary>
    public (Vector3 Min, Vector3 Max)? Bounds(string meshKey) =>
        _bodies.TryGetValue(meshKey, out var body) && body.Count > 0 ? (body.Min, body.Max) : null;

    Body BodyFor(in StageItem item)
    {
        if (!_bodies.TryGetValue(item.MeshKey, out var body)) _bodies[item.MeshKey] = body = new Body(_device, item.Build());
        body.Used = true;
        return body;
    }

    /// <summary>A "#RRGGBB" color as the linear light the shaders work with.</summary>
    static Vector4 Linear(string hex, float w = 0)
    {
        static float Channel(string h, int at)
        {
            var c = Convert.ToInt32(h.Substring(at, 2), 16) / 255f;
            return c <= 0.04045f ? c / 12.92f : MathF.Pow((c + 0.055f) / 1.055f, 2.4f);
        }
        return hex.Length == 7 ? new Vector4(Channel(hex, 1), Channel(hex, 3), Channel(hex, 5), w) : new Vector4(1, 1, 1, w);
    }

    public static Vector3 Light(string hex)
    {
        var c = Linear(hex);
        return new Vector3(c.X, c.Y, c.Z);
    }

    static (float Roughness, float Metal, float Glow) FinishOf(StageObject o)
    {
        var r = (float)o.Roughness;
        return o.Finish switch
        {
            StageFinish.Matte => (0.62f + 0.38f * r, 0, 0),
            StageFinish.Metal => (0.16f + 0.5f * r, 1, 0),
            StageFinish.Chrome => (0.03f + 0.22f * r, 1, 0),
            StageFinish.Neon => (0.3f + 0.4f * r, 0, 2.4f),
            StageFinish.Glass => (0.03f + 0.4f * r, 0, 0),
            _ => (0.1f + 0.6f * r, 0, 0),
        };
    }

    static void Lights(Stage3D s, ref Data d)
    {
        var (sky, ground, key, side, rim, sun) = s.Light switch
        {
            StageLight.Sunset => (new Vector3(0.30f, 0.16f, 0.26f), new Vector3(0.05f, 0.02f, 0.05f), new Vector3(1.5f, 0.72f, 0.28f),
                new Vector3(0.75f, 0.14f, 0.32f), new Vector3(0.2f, 0.16f, 0.6f), new Vector3(1.9f, 0.95f, 0.45f)),
            StageLight.Neon => (new Vector3(0.05f, 0.04f, 0.14f), new Vector3(0.03f, 0.01f, 0.05f), new Vector3(1.5f, 0.08f, 0.85f),
                new Vector3(0.05f, 0.75f, 1.5f), new Vector3(0.55f, 0.1f, 1.2f), new Vector3(1.2f, 0.5f, 1.2f)),
            StageLight.Ice => (new Vector3(0.26f, 0.36f, 0.48f), new Vector3(0.04f, 0.07f, 0.12f), new Vector3(0.9f, 1.15f, 1.35f),
                new Vector3(0.25f, 0.5f, 0.95f), new Vector3(0.2f, 0.55f, 0.7f), new Vector3(1.2f, 1.4f, 1.6f)),
            StageLight.Soft => (new Vector3(0.62f, 0.62f, 0.65f), new Vector3(0.3f, 0.29f, 0.3f), new Vector3(0.7f, 0.69f, 0.66f),
                new Vector3(0.35f, 0.36f, 0.4f), new Vector3(0.2f, 0.19f, 0.2f), new Vector3(0.9f, 0.9f, 0.88f)),
            _ => (new Vector3(0.22f, 0.24f, 0.32f), new Vector3(0.03f, 0.03f, 0.05f), new Vector3(1.15f, 1.1f, 1.0f),
                new Vector3(0.2f, 0.42f, 0.9f), new Vector3(0.55f, 0.14f, 0.4f), new Vector3(1.5f, 1.48f, 1.42f)),
        };
        if (s.LightColor.Length > 0)
        {
            var c = Linear(s.LightColor);
            var tint = new Vector3(c.X, c.Y, c.Z);
            (key, sun) = (tint * 1.3f, tint * 1.7f);
        }
        var power = (float)s.LightPower;
        var (sin, cos) = MathF.SinCos((float)(s.LightAngle - StageLimits.LightAngle.Default) * MathF.PI / 180);
        Vector4 Turned(float x, float y, float z) => new(Vector3.Normalize(new Vector3(x * cos + z * sin, y, z * cos - x * sin)), 0);
        d.Sky = new(sky * power, 0);
        d.Ground = new(ground * power, 0);
        d.Key = new(key * power, 0);
        d.Side = new(side * power, 0);
        d.Rim = new(rim * power, 0);
        d.KeyDir = Turned(0.5f, 0.75f, 0.45f);
        d.SideDir = Turned(-0.85f, 0.15f, 0.5f);
        d.RimDir = Turned(0.6f, -0.5f, 0.6f);
        var from = Turned(0.5f, 0.75f, 0.65f);
        d.Light = new(-from.X, -from.Y, -from.Z, power);
        d.LightColor = new(sun, 0);
    }

    void Pass(ID3D11PixelShader shader, ID3D11RenderTargetView target, uint w, uint h, Vector4 step, ID3D11ShaderResourceView a, ID3D11ShaderResourceView? b = null)
    {
        _c.PSSetShaderResources(0, NoPictures);
        _c.OMSetRenderTargets(target);
        _c.RSSetViewport(0, 0, w, h);
        _c.UpdateSubresource(step, _post);
        _c.PSSetConstantBuffer(0, _post);
        _c.PSSetShader(shader);
        _c.PSSetShaderResource(0, a);
        if (b is not null) _c.PSSetShaderResource(1, b);
        _c.Draw(3, 0);
    }

    void DrawItem(ref Data data, in Piece piece, bool shadow = false)
    {
        var (item, body) = (piece.Item, piece.Body);
        var o = item.Object;
        var part = piece.Part >= 0 ? body.Parts[piece.Part] : new StageMesh.Part(0, body.Count, default);
        // A model keeps its materials; anything else (and a model that is told to) has one finish.
        var own = piece.Part >= 0 && o.OwnLook;
        var cut = piece.Part >= 0 && part.Look.Alpha == SolidAlpha.Cut;
        var (roughness, metal, glow) = own ? (part.Look.Roughness, part.Look.Metal, 0) : FinishOf(o);
        var picture = shadow && !cut ? null : WornBy(piece);
        data.World = item.World;
        data.BaseMetal = Linear(o.Color, metal);
        data.Surface = new(roughness, glow + item.Glow, item.Opacity, !own && o.Finish == StageFinish.Glass ? 1 : 0);
        data.Wear = new(picture is not null && piece.Part < 0 ? 1 : 0, item.Lit.Amount, item.Lit.Edge, item.Lit.Slope);
        data.Sung = new(item.Lit.Color, item.Lit.Glow);
        data.Skin = new(picture is null || piece.Part < 0 ? 0 : own ? 1 : 2, cut ? 1 : SeeThrough(piece) ? 2 : 0, part.Look.Cutoff, own ? part.Look.Self : 0);
        data.Shine = own ? new(part.Look.Glow, 1) : default;
        _c.UpdateSubresource(data, _data);
        if (shadow)
        {
            _c.VSSetShader(cut ? _shadowCutVs : _shadowVs);
            _c.PSSetShader(cut ? _shadowCutPs : null);
        }
        if (picture is not null) _c.PSSetShaderResource(1, picture);
        _c.IASetVertexBuffer(0, body.Corners!, StageMesh.Stride * 4);
        _c.IASetIndexBuffer(body.Triangles!, Format.R32_UInt, 0);
        _c.DrawIndexed(part.Count, part.First, 0);
    }

    /// <summary>Its picture or material lets what is behind be seen.</summary>
    static bool SeeThrough(in Piece p) => p.Part >= 0 ? p.Item.Object.OwnLook && p.Body.Parts[p.Part].Look.Alpha == SolidAlpha.Blend
        : p.Item.Object is { Kind: StageKind.Picture, PictureStyle: StagePictureStyle.Clear };

    /// <summary>Draws one picture and waits until it is complete, so WPF never copies a half-drawn one.</summary>
    /// <param name="guides">What only the editor shows; none when the design plays.</param>
    public void Render(Stage3D stage, in StageView view, IReadOnlyList<StageItem> items, StageGuides? guides = null)
    {
        if (_output is null) throw new InvalidOperationException("Resize first.");
        ReadTimer(_timer);
        var timer = _timers[_timer];
        _c.Begin(timer.Disjoint);
        _c.End(timer.From);

        var radius = Sort(items, view);
        var data = new Data { ViewProjection = view.ViewProjection };
        Lights(stage, ref data);
        var direction = new Vector3(data.Light.X, data.Light.Y, data.Light.Z);
        var up = MathF.Abs(direction.Y) > 0.95f ? Vector3.UnitZ : Vector3.UnitY;
        data.LightViewProjection = Matrix4x4.CreateLookAt(-direction * (radius + 1), Vector3.Zero, up)
            * Matrix4x4.CreateOrthographic(radius * 2, radius * 2, 0.5f, radius * 2 + 1.5f);
        var shadows = _shadowDsv is not null && _solid.Count > 0;
        data.Cam = new(view.Eye, shadows ? 1f / _shadowSize : 0);

        _c.IASetPrimitiveTopology(PrimitiveTopology.TriangleList);
        _c.IASetInputLayout(_layout);
        _c.VSSetConstantBuffer(0, _data);
        _c.PSSetConstantBuffer(0, _data);
        _c.OMSetBlendState(null);
        _c.OMSetDepthStencilState(_depth);
        _c.PSSetShaderResources(0, NoPictures);
        if (shadows)
        {
            _c.OMSetRenderTargets(NoTargets, _shadowDsv);
            _c.ClearDepthStencilView(_shadowDsv!, DepthStencilClearFlags.Depth, 1, 0);
            _c.RSSetViewport(0, 0, _shadowSize, _shadowSize);
            _c.RSSetState(_shadowRaster);
            _c.PSSetSampler(1, _wrap);
            foreach (var piece in _solid) DrawItem(ref data, piece, shadow: true);
            _c.PSSetShaderResources(0, NoPictures);
        }

        _c.OMSetRenderTargets(_colorRtv!, _depthView);
        _c.ClearRenderTargetView(_colorRtv!, new Color4(0, 0, 0, 0));
        _c.ClearDepthStencilView(_depthView!, DepthStencilClearFlags.Depth, 1, 0);
        _c.RSSetViewport(0, 0, Width, Height);
        _c.RSSetState(_twoSided);
        _c.VSSetShader(_vs);
        _c.PSSetShader(_ps);
        if (shadows) _c.PSSetShaderResource(0, _shadowSrv!);
        _c.PSSetSampler(0, _compare);
        _c.PSSetSampler(1, _wrap);
        foreach (var piece in _solid) DrawItem(ref data, piece);
        if (guides is { Grid: true } floor) DrawGrid(ref data, floor);
        if (_clear.Count > 0)
        {
            _c.OMSetBlendState(_blend);
            _c.RSSetState(_frontOnly);
            foreach (var piece in _clear) DrawItem(ref data, piece);
            _c.OMSetBlendState(null);
        }
        if (_samples > 1) _c.ResolveSubresource(_resolved!, 0, _color!, 0, Format.R16G16B16A16_Float);
        Finish((float)stage.Bloom);
        if (guides is { Selected: { } selected } marks) DrawOutline(ref data, selected, marks.PixelScale);
        TidySkins();

        _c.End(timer.To);
        _c.End(timer.Disjoint);
        _timing[_timer] = true;
        _timer = (_timer + 1) % _timers.Length;
        _c.End(_done);
        _c.Flush();
        Wait();
    }

    (ID3D11VertexShader GridVs, ID3D11PixelShader GridPs, ID3D11PixelShader Mask, ID3D11PixelShader Outline, ID3D11DepthStencilState Behind) Guides() =>
        _guides ??= (Own(_device.CreateVertexShader(GuideCode.Value.GridVs)), Own(_device.CreatePixelShader(GuideCode.Value.GridPs)),
            Own(_device.CreatePixelShader(GuideCode.Value.Mask)), Own(_device.CreatePixelShader(GuideCode.Value.Outline)),
            Own(_device.CreateDepthStencilState(DepthStencilDescription.DepthRead)));

    void DrawGrid(ref Data data, in StageGuides g)
    {
        var made = Guides();
        Vector4 red = new(0.62f, 0.035f, 0.06f, 0), green = new(0.16f, 0.46f, 0.02f, 0), blue = new(0.03f, 0.16f, 0.72f, 0);
        // The grid is made lying down; its own X and Z become the two axes of the plane it is asked for.
        var (world, center, first, second) = g.Floor switch
        {
            StageFloor.Front => (new Matrix4x4(1, 0, 0, 0, 0, 0, 1, 0, 0, 1, 0, 0, 0, 0, 0, 1), new Vector2(g.Center.X, g.Center.Y), red, green),
            StageFloor.Side => (new Matrix4x4(0, 0, 1, 0, 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 0, 1), new Vector2(g.Center.Z, g.Center.Y), blue, green),
            _ => (Matrix4x4.Identity, new Vector2(g.Center.X, g.Center.Z), red, blue),
        };
        data.World = world;
        data.Wear = new(center, g.Reach, g.Reach);
        (data.Sung, data.Shine) = (first, second);
        _c.UpdateSubresource(data, _data);
        _c.IASetInputLayout(null);
        _c.VSSetShader(made.GridVs);
        _c.PSSetShader(made.GridPs);
        _c.OMSetBlendState(_blend);
        _c.OMSetDepthStencilState(made.Behind);
        _c.Draw(6, 0);
        _c.OMSetDepthStencilState(_depth);
        _c.OMSetBlendState(null);
        _c.IASetInputLayout(_layout);
        _c.VSSetShader(_vs);
        _c.PSSetShader(_ps);
    }

    void DrawOutline(ref Data data, string id, double pixelScale)
    {
        if (!_solid.Any(p => p.Item.Object.Id == id) && !_clear.Any(p => p.Item.Object.Id == id)) return;
        var made = Guides();
        if (_maskRtv is null)
        {
            var mask = Sized(_device.CreateTexture2D(new Texture2DDescription(Format.R8_UNorm, (uint)Width, (uint)Height, 1, 1, BindFlags.RenderTarget | BindFlags.ShaderResource)));
            _maskRtv = Sized(_device.CreateRenderTargetView(mask));
            _maskSrv = Sized(_device.CreateShaderResourceView(mask));
        }
        _c.OMSetRenderTargets(_maskRtv);
        _c.ClearRenderTargetView(_maskRtv, new Color4(0, 0, 0, 0));
        _c.RSSetViewport(0, 0, Width, Height);
        _c.RSSetState(_twoSided);
        _c.IASetInputLayout(_layout);
        _c.VSSetShader(_vs);
        _c.VSSetConstantBuffer(0, _data);
        _c.PSSetShader(made.Mask);
        _c.PSSetConstantBuffer(0, _data);
        _c.PSSetSampler(1, _wrap);
        foreach (var piece in _solid) if (piece.Item.Object.Id == id) DrawItem(ref data, piece);
        foreach (var piece in _clear) if (piece.Item.Object.Id == id) DrawItem(ref data, piece);
        _c.RSSetState(null);
        _c.IASetInputLayout(null);
        _c.VSSetShader(_postVs);
        _c.PSSetSampler(0, _linear);
        _c.OMSetBlendState(_blend);
        var line = (float)(2.2 * pixelScale);
        Pass(made.Outline, _outRtv!, (uint)Width, (uint)Height, new(line / Width, line / Height, 0, 0), _maskSrv!);
        _c.OMSetBlendState(null);
        _c.PSSetShaderResources(0, NoPictures);
        _c.OMSetRenderTargets(NoTargets);
    }

    /// <summary>Splits what is drawn into solid and see-through, and returns how far the scene reaches.</summary>
    float Sort(IReadOnlyList<StageItem> items, in StageView view)
    {
        _solid.Clear();
        _clear.Clear();
        foreach (var b in _bodies.Values) b.Used = false;
        foreach (var s in _skins.Values) s.Used = false;
        var radius = 0.5f;
        foreach (var item in items)
        {
            if (item.Opacity <= 0.002f) continue;
            var body = BodyFor(item);
            if (body.Count == 0) continue;
            var center = Vector3.Transform((body.Min + body.Max) / 2, item.World);
            var reach = ((body.Max - body.Min) / 2).Length() * Widest(item.World);
            radius = MathF.Max(radius, center.Length() + reach);
            var distance = Vector3.Distance(center, view.Eye);
            for (var part = body.Parts.Count > 0 ? 0 : -1; part < body.Parts.Count; part++)
            {
                var piece = new Piece(item, body, part, distance);
                var glass = item.Object.Finish == StageFinish.Glass && !(part >= 0 && item.Object.OwnLook);
                if (glass || item.Opacity < 0.998f || SeeThrough(piece)) _clear.Add(piece);
                else _solid.Add(piece);
                if (part < 0) break;
            }
        }
        _clear.Sort((a, b) => b.Distance.CompareTo(a.Distance));
        // A few spare bodies make blinking objects and undo instant.
        if (_bodies.Count > items.Count + 40)
            foreach (var key in _bodies.Where(p => !p.Value.Used).Select(p => p.Key).ToList())
            {
                _bodies[key].Dispose();
                _bodies.Remove(key);
            }
        return MathF.Min(radius, 18);
    }

    static float Widest(in Matrix4x4 m) => MathF.Max(new Vector3(m.M11, m.M12, m.M13).Length(),
        MathF.Max(new Vector3(m.M21, m.M22, m.M23).Length(), new Vector3(m.M31, m.M32, m.M33).Length()));

    /// <summary>Pictures nothing wears any more leave the card.</summary>
    void TidySkins()
    {
        if (_skins.Count == 0 || _skins.Values.All(s => s.Used)) return;
        foreach (var key in _skins.Where(p => !p.Value.Used && !StageAssets.Holds(p.Key)).Select(p => p.Key).ToList())
        {
            _skins[key].Dispose();
            _skins.Remove(key);
        }
    }

    /// <summary>Glow and final colors.</summary>
    void Finish(float bloom)
    {
        _c.IASetInputLayout(null);
        _c.RSSetState(null);
        _c.VSSetShader(_postVs);
        _c.PSSetSampler(0, _linear);
        if (_settings.Glow && bloom > 0.01f && _glowRtv[0] is { } g0 && _glowRtv[1] is { } g1)
        {
            // The glow reaches equally far at every picture size.
            var reach = Math.Clamp(Height / 1080f, 0.35f, 2.2f);
            var (x, y) = (reach / _glowWidth, reach / _glowHeight);
            Pass(_bright, g0, _glowWidth, _glowHeight, default, _resolvedSrv!);
            Pass(_blur, g1, _glowWidth, _glowHeight, new(x, 0, 0, 0), _glowSrv[0]!);
            Pass(_blur, g0, _glowWidth, _glowHeight, new(0, y, 0, 0), _glowSrv[1]!);
            Pass(_blur, g1, _glowWidth, _glowHeight, new(2 * x, 0, 0, 0), _glowSrv[0]!);
            Pass(_blur, g0, _glowWidth, _glowHeight, new(0, 2 * y, 0, 0), _glowSrv[1]!);
            Pass(_final, _outRtv!, (uint)Width, (uint)Height, new(bloom * 0.8f, 0, 0, 0), _resolvedSrv!, _glowSrv[0]);
        }
        else Pass(_final, _outRtv!, (uint)Width, (uint)Height, default, _resolvedSrv!);
        _c.PSSetShaderResources(0, NoPictures);
        _c.OMSetRenderTargets(NoTargets);
    }

    void Wait()
    {
        var from = Stopwatch.GetTimestamp();
        for (var spins = 1; !_c.IsDataAvailable(_done); spins++)
        {
            // Short waits stay exact; a slow card does not keep a whole processor core busy.
            if (spins < 200) Thread.SpinWait(60);
            else Thread.Sleep(0);
            if (spins % 256 != 0) continue;
            _device.DeviceRemovedReason.CheckError();
            if (Stopwatch.GetElapsedTime(from).TotalSeconds > 4) throw new TimeoutException("The graphics card did not finish the 3D picture.");
        }
        _device.DeviceRemovedReason.CheckError();
    }

    void ReadTimer(int i)
    {
        if (!_timing[i]) return;
        _timing[i] = false;
        var t = _timers[i];
        if (_c.GetData(t.Disjoint, out QueryDataTimestampDisjoint d) && !d.Disjoint && d.Frequency > 0
            && _c.GetData(t.From, out ulong a) && _c.GetData(t.To, out ulong b) && b >= a)
            GpuMilliseconds = (b - a) * 1000.0 / d.Frequency;
    }

    /// <summary>The picture as BGRA pixels with premultiplied alpha.</summary>
    public byte[] Read()
    {
        using var staging = _device.CreateTexture2D(new Texture2DDescription(Format.B8G8R8A8_UNorm, (uint)Width, (uint)Height, 1, 1,
            BindFlags.None, ResourceUsage.Staging, CpuAccessFlags.Read));
        _c.CopyResource(staging, _output!);
        var map = _c.Map(staging, 0, MapMode.Read);
        var bytes = new byte[Width * Height * 4];
        for (var y = 0; y < Height; y++) Marshal.Copy(map.DataPointer + y * (int)map.RowPitch, bytes, y * Width * 4, Width * 4);
        _c.Unmap(staging, 0);
        return bytes;
    }

    public void Dispose()
    {
        _c.ClearState();
        foreach (var b in _bodies.Values) b.Dispose();
        _bodies.Clear();
        foreach (var s in _skins.Values) s.Dispose();
        _skins.Clear();
        SetCover(null, 0, 0);
        ResizeShadow(0);
        foreach (var d in _sized) d.Dispose();
        foreach (var d in _own) d.Dispose();
        _sized.Clear();
        _own.Clear();
        _output = null;
        _c.Flush();
        _c.Dispose();
        _device.Dispose();
    }
}
