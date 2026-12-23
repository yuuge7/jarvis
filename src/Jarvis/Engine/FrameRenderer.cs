using System.Runtime.InteropServices;
using Vortice.D3DCompiler;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;
using Vortice.Mathematics;

namespace Jarvis.Engine;

/// <summary>A GPU texture in NV12, the format video encoders take.</summary>
public sealed class Nv12Texture : IDisposable
{
    public readonly ID3D11Texture2D Texture;
    internal readonly ID3D11RenderTargetView Luma, Chroma;
    internal int InFlight; // submissions the encoder has not finished with

    public Nv12Texture(ID3D11Device device, int width, int height)
    {
        Texture = device.CreateTexture2D(new Texture2DDescription(Format.NV12, (uint)width, (uint)height, 1, 1, BindFlags.RenderTarget));
        Luma = device.CreateRenderTargetView(Texture, new RenderTargetViewDescription(Texture, RenderTargetViewDimension.Texture2D, Format.R8_UNorm));
        Chroma = device.CreateRenderTargetView(Texture, new RenderTargetViewDescription(Texture, RenderTargetViewDimension.Texture2D, Format.R8G8_UNorm));
    }

    public void Dispose() { Luma.Dispose(); Chroma.Dispose(); Texture.Dispose(); }
}

/// <summary>A picture to draw into a corner of the video. <paramref name="Percent"/> is its height, relative to the video's short side.</summary>
public readonly record struct Overlay(LivePicture Picture, Corner Corner, int Percent)
{
    /// <summary>Where it goes. Everything is even, because colour has half the resolution.</summary>
    public static (int X, int Y, int Width, int Height) Place(int videoWidth, int videoHeight, int width, int height, Corner corner, int percent)
    {
        double side = Math.Min(videoWidth, videoHeight), h = side * percent / 100, w = h * width / height;
        if (w > videoWidth * 0.45) (w, h) = (videoWidth * 0.45, videoWidth * 0.45 * height / width);
        int fw = Even(w), fh = Even(h), gap = Even(side * 0.02);
        return (corner is Corner.TopLeft or Corner.BottomLeft ? gap : (videoWidth - fw - gap) & ~1,
                corner is Corner.TopLeft or Corner.TopRight ? gap : (videoHeight - fh - gap) & ~1, fw, fh);
        static int Even(double v) => Math.Max(2, (int)Math.Round(v / 2) * 2);
    }
}

/// <summary>Turns a desktop image plus pointer into an NV12 frame: rotate, draw pointer, scale to fit, convert to BT.709.</summary>
public sealed class FrameRenderer : IDisposable
{
    private const string Hlsl = """
        cbuffer Params : register(b0) { float2 Texel; float2 Tap; int2 CursorAt; int Rotation; int Inverting; };
        Texture2D<float4> Image : register(t0);
        Texture2D<float4> Pointer : register(t1);
        Texture2D<float4> Under : register(t2);
        SamplerState Linear : register(s0);

        struct V { float4 pos : SV_Position; float2 uv : TEXCOORD0; };

        V Triangle(uint id : SV_VertexID)
        {
            V v;
            v.uv = float2((id << 1) & 2, id & 2);
            v.pos = float4(v.uv * float2(2, -2) + float2(-1, 1), 0, 1);
            return v;
        }

        // Desktop Duplication hands over the panel's native orientation. Map upright coordinates back to it.
        float4 Rotate(V v) : SV_Target
        {
            float2 uv = v.uv;
            if (Rotation == 2) uv = float2(v.uv.y, 1 - v.uv.x);
            if (Rotation == 3) uv = 1 - v.uv;
            if (Rotation == 4) uv = float2(1 - v.uv.y, v.uv.x);
            return float4(Image.SampleLevel(Linear, uv, 0).rgb, 1);
        }

        // Draws straight onto the desktop image. Under holds a copy of what the pointer covers.
        float4 Cursor(V v) : SV_Target
        {
            int2 at = int2(v.pos.xy);
            float3 below = Under.Load(int3(at - max(CursorAt, 0), 0)).rgb;
            float4 p = Pointer.Load(int3(at - CursorAt, 0));
            if (!Inverting) return float4(lerp(below, p.rgb, p.a), 1);
            if (p.a < 0.5) return float4(p.rgb, 1);
            uint3 mixed = uint3(round(below * 255)) ^ uint3(round(p.rgb * 255));
            return float4(mixed / 255.0, 1);
        }

        // Four taps spread over the output pixel. At 1:1 one tap is an exact copy, and a quarter of the work.
        float3 Fetch(float2 uv, bool scaled)
        {
            if (!scaled) return Image.SampleLevel(Linear, uv, 0).rgb;
            return (Image.SampleLevel(Linear, uv + Tap * float2(-1, -1), 0).rgb + Image.SampleLevel(Linear, uv + Tap * float2(1, -1), 0).rgb
                  + Image.SampleLevel(Linear, uv + Tap * float2(-1, 1), 0).rgb + Image.SampleLevel(Linear, uv + Tap * float2(1, 1), 0).rgb) / 4;
        }

        float ToLuma(float2 uv, bool scaled)
        {
            return (16 + 219 * dot(Fetch(uv, scaled), float3(0.2126, 0.7152, 0.0722))) / 255;
        }

        // H.264 places chroma on the left luma column of each 2x2 block, hence the shift and the 1-2-1 filter.
        float2 ToChroma(float2 at, bool scaled)
        {
            float2 uv = at - float2(Texel.x * 0.5, 0);
            float3 c = (Fetch(uv - float2(Texel.x * 0.5, 0), scaled) + Fetch(uv + float2(Texel.x * 0.5, 0), scaled)) / 2;
            float y = dot(c, float3(0.2126, 0.7152, 0.0722));
            return (128 + 224 * float2((c.b - y) / 1.8556, (c.r - y) / 1.5748)) / 255;
        }

        float Luma(V v) : SV_Target { return ToLuma(v.uv, false); }
        float2 Chroma(V v) : SV_Target { return ToChroma(v.uv, false); }
        float LumaScaled(V v) : SV_Target { return ToLuma(v.uv, true); }
        float2 ChromaScaled(V v) : SV_Target { return ToChroma(v.uv, true); }
        """;

    [StructLayout(LayoutKind.Sequential)]
    private struct Params { public float TexelX, TexelY, TapX, TapY; public int CursorX, CursorY, Rotation, Inverting; }

    private readonly ID3D11Device _device;
    private readonly ID3D11DeviceContext _context;
    private readonly ID3D11VertexShader _triangle;
    private readonly Dictionary<string, ID3D11PixelShader> _shaders = [];
    private readonly ID3D11SamplerState _sampler;
    private readonly ID3D11Buffer _params;
    private readonly int _width, _height;

    private Surface? _upright; // the desktop turned the right way up, if the display is rotated
    private ID3D11Texture2D? _pointerTexture, _underTexture;
    private ID3D11ShaderResourceView? _pointerView, _underView, _frameView;
    private ID3D11RenderTargetView? _frameTarget;
    private ID3D11Texture2D? _frameViewOf;
    private CursorShape? _pointerShape;
    private ID3D11Texture2D? _overlayTexture;
    private ID3D11ShaderResourceView? _overlayView;
    private (LivePicture? Picture, int Version, int Width, int Height) _overlayShown;

    private sealed class Surface : IDisposable
    {
        public readonly ID3D11Texture2D Texture;
        public readonly ID3D11RenderTargetView Target;
        public readonly ID3D11ShaderResourceView View;
        public readonly int Width, Height;
        public Surface(ID3D11Device device, int width, int height)
        {
            (Width, Height) = (width, height);
            Texture = device.CreateTexture2D(new Texture2DDescription(Format.B8G8R8A8_UNorm, (uint)width, (uint)height, 1, 1, BindFlags.RenderTarget | BindFlags.ShaderResource));
            Target = device.CreateRenderTargetView(Texture);
            View = device.CreateShaderResourceView(Texture);
        }
        public void Dispose() { View.Dispose(); Target.Dispose(); Texture.Dispose(); }
    }

    public FrameRenderer(ID3D11Device device, int width, int height)
    {
        (_device, _context, _width, _height) = (device, device.ImmediateContext, width, height);
        _triangle = device.CreateVertexShader(Compile("Triangle", "vs_5_0"));
        // All of them now: making one takes long enough to lose a frame later on.
        foreach (string entry in (string[])["Rotate", "Cursor", "Luma", "Chroma", "LumaScaled", "ChromaScaled"]) _shaders[entry] = device.CreatePixelShader(Compile(entry, "ps_5_0"));
        _sampler = device.CreateSamplerState(new SamplerDescription(Filter.MinMagMipLinear, TextureAddressMode.Clamp, TextureAddressMode.Clamp, TextureAddressMode.Clamp));
        _params = device.CreateBuffer(new BufferDescription((uint)Marshal.SizeOf<Params>(), BindFlags.ConstantBuffer));
    }

    private static byte[] Compile(string entry, string profile) => Compiler.Compile(Hlsl, entry, "jarvis.hlsl", profile).ToArray();

    /// <param name="frame">Needs to be a render target if there is a pointer: that is drawn onto it, and wiped off again.</param>
    public void Render(ID3D11Texture2D frame, ModeRotation rotation, CursorShape? cursor, (int X, int Y) at, Nv12Texture output, Overlay? overlay = null)
    {
        var size = frame.Description;
        int w = (int)size.Width, h = (int)size.Height;
        bool sideways = rotation is ModeRotation.Rotate90 or ModeRotation.Rotate270;
        bool rotated = sideways || rotation == ModeRotation.Rotate180;
        if (sideways) (w, h) = (h, w);

        if (_frameViewOf != frame)
        {
            _frameView?.Dispose();
            _frameTarget?.Dispose();
            _frameTarget = null;
            _frameView = _device.CreateShaderResourceView(frame);
            _frameViewOf = frame;
        }

        _context.IASetPrimitiveTopology(PrimitiveTopology.TriangleList);
        _context.IASetInputLayout(null);
        _context.VSSetShader(_triangle);
        _context.PSSetSampler(0, _sampler);
        _context.PSSetConstantBuffer(0, _params);

        ID3D11Texture2D image = frame;
        ID3D11ShaderResourceView view = _frameView!;
        var p = new Params { Rotation = (int)rotation };

        if (rotated)
        {
            var s = Ensure(ref _upright, w, h);
            Draw("Rotate", view, s.Target, new Viewport(0, 0, w, h), p);
            (image, view) = (s.Texture, s.View);
        }

        // Only the few pixels under the pointer are copied, not the whole desktop.
        var (left, top) = (Math.Max(0, at.X), Math.Max(0, at.Y));
        var covered = cursor is null ? default : new Box(left, top, 0, Math.Min(w, at.X + cursor.Width), Math.Min(h, at.Y + cursor.Height), 1);
        bool pointer = covered.Right > left && covered.Bottom > top;
        if (pointer)
        {
            UploadPointer(cursor!);
            _context.CopySubresourceRegion(_underTexture!, 0, 0, 0, 0, image, 0, covered);
            (p.CursorX, p.CursorY, p.Inverting) = (at.X, at.Y, cursor!.Inverting ? 1 : 0);
            _context.PSSetShaderResource(1, _pointerView!);
            _context.PSSetShaderResource(2, _underView!);
            Draw("Cursor", null, rotated ? _upright!.Target : _frameTarget ??= _device.CreateRenderTargetView(frame), new Viewport(at.X, at.Y, cursor.Width, cursor.Height), p);
            _context.PSSetShaderResource(2, null!);
        }

        // Fit inside the video, keeping the shape. Bars appear only if a game switched to another aspect ratio.
        double scale = Math.Min(_width / (double)w, _height / (double)h);
        int fw = Math.Min(_width, (int)Math.Round(w * scale / 2) * 2), fh = Math.Min(_height, (int)Math.Round(h * scale / 2) * 2);
        int x = (_width - fw) / 4 * 2, y = (_height - fh) / 4 * 2;
        p.TexelX = 1f / fw;
        p.TexelY = 1f / fh;
        bool scaled = Math.Abs(w - fw) > 1 || Math.Abs(h - fh) > 1;
        p.TapX = scaled ? 0.25f / fw : 0;
        p.TapY = scaled ? 0.25f / fh : 0;

        if (fw != _width || fh != _height)
        {
            _context.ClearRenderTargetView(output.Luma, new Color4(16 / 255f, 0, 0, 1));
            _context.ClearRenderTargetView(output.Chroma, new Color4(128 / 255f, 128 / 255f, 0, 1));
        }
        Draw(scaled ? "LumaScaled" : "Luma", view, output.Luma, new Viewport(x, y, fw, fh), p);
        Draw(scaled ? "ChromaScaled" : "Chroma", view, output.Chroma, new Viewport(x / 2, y / 2, fw / 2, fh / 2), p);
        if (overlay is { } o) DrawOverlay(o, output);
        _context.OMSetRenderTargets((ID3D11RenderTargetView?)null!);
        // Screenshots and the next picture must not have this pointer in them. A rotated desktop is drawn anew each time.
        if (pointer && !rotated) _context.CopySubresourceRegion(image, 0, (uint)left, (uint)top, 0, _underTexture!, 0, new Box(0, 0, 0, covered.Right - left, covered.Bottom - top, 1));
    }

    private void DrawOverlay(Overlay o, Nv12Texture output)
    {
        lock (o.Picture.Gate)
        {
            var next = (o.Picture, o.Picture.Version, o.Picture.Width, o.Picture.Height);
            if (next.Version == 0) return;
            if (next != _overlayShown)
            {
                if ((next.Width, next.Height) != (_overlayShown.Width, _overlayShown.Height))
                {
                    _overlayView?.Dispose();
                    _overlayTexture?.Dispose();
                    _overlayTexture = _device.CreateTexture2D(new Texture2DDescription(Format.B8G8R8A8_UNorm, (uint)next.Width, (uint)next.Height, 1, 1, BindFlags.ShaderResource));
                    _overlayView = _device.CreateShaderResourceView(_overlayTexture);
                }
                _context.UpdateSubresource(o.Picture.Pixels, _overlayTexture!, 0, (uint)next.Width * 4, 0);
                _overlayShown = next;
            }
        }
        var (x, y, w, h) = Overlay.Place(_width, _height, _overlayShown.Width, _overlayShown.Height, o.Corner, o.Percent);
        var p = new Params { TexelX = 1f / w, TexelY = 1f / h, TapX = 0.25f / w, TapY = 0.25f / h };
        Draw("LumaScaled", _overlayView!, output.Luma, new Viewport(x, y, w, h), p);
        Draw("ChromaScaled", _overlayView!, output.Chroma, new Viewport(x / 2, y / 2, w / 2, h / 2), p);
    }

    private Surface Ensure(ref Surface? s, int w, int h)
    {
        if (s is null || s.Width != w || s.Height != h) { s?.Dispose(); s = new Surface(_device, w, h); }
        return s;
    }

    private void Draw(string shader, ID3D11ShaderResourceView? source, ID3D11RenderTargetView target, Viewport viewport, in Params p)
    {
        _context.UpdateSubresource(in p, _params);
        _context.PSSetShaderResource(0, null!); // never leave a texture bound as input while it becomes the output
        _context.OMSetRenderTargets(target);
        _context.PSSetShaderResource(0, source!);
        _context.RSSetViewport(viewport);
        _context.PSSetShader(_shaders[shader]);
        _context.Draw(3, 0);
        _context.PSSetShaderResource(0, null!);
    }

    private void UploadPointer(CursorShape shape)
    {
        if (ReferenceEquals(_pointerShape, shape)) return;
        _pointerView?.Dispose();
        _pointerTexture?.Dispose();
        var description = new Texture2DDescription(Format.B8G8R8A8_UNorm, (uint)shape.Width, (uint)shape.Height, 1, 1, BindFlags.ShaderResource);
        _pointerTexture = _device.CreateTexture2D(description);
        if (_pointerShape is null || (_pointerShape.Width, _pointerShape.Height) != (shape.Width, shape.Height))
        {
            _underView?.Dispose();
            _underTexture?.Dispose();
            _underTexture = _device.CreateTexture2D(description);
            _underView = _device.CreateShaderResourceView(_underTexture);
        }
        _context.UpdateSubresource(shape.Pixels, _pointerTexture, 0, (uint)shape.Width * 4, 0);
        _pointerView = _device.CreateShaderResourceView(_pointerTexture);
        _pointerShape = shape;
    }

    public void Dispose()
    {
        _upright?.Dispose(); _frameView?.Dispose(); _frameTarget?.Dispose();
        _pointerView?.Dispose(); _pointerTexture?.Dispose(); _underView?.Dispose(); _underTexture?.Dispose();
        _overlayView?.Dispose(); _overlayTexture?.Dispose();
        _triangle.Dispose();
        foreach (var shader in _shaders.Values) shader.Dispose();
        _sampler.Dispose(); _params.Dispose();
    }
}
