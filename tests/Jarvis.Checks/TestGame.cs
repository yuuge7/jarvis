using Jarvis.Engine;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;
using Vortice.Mathematics;
using Forms = System.Windows.Forms;

static class TestGame
{
    const int StageSeconds = 4;

    public static void Run(uint adapterIndex)
    {
        using var factory = DXGI.CreateDXGIFactory1<IDXGIFactory2>();
        factory.EnumAdapters1(adapterIndex, out var adapter).CheckError();
        Console.WriteLine($"game renders on {adapter.Description1.Description}");
        D3D11.D3D11CreateDevice(adapter, DriverType.Unknown, DeviceCreationFlags.BgraSupport, [FeatureLevel.Level_11_0], out ID3D11Device? device).CheckError();
        using var form = new Forms.Form { Text = "Jarvis test game", ClientSize = new(960, 540), StartPosition = Forms.FormStartPosition.CenterScreen, TopMost = true };
        form.Show();
        using var chain = factory.CreateSwapChainForHwnd(device!, form.Handle, new SwapChainDescription1
        {
            Width = 960, Height = 540, Format = Format.R8G8B8A8_UNorm, BufferCount = 2, BufferUsage = Usage.RenderTargetOutput,
            SampleDescription = new(1, 0), SwapEffect = SwapEffect.FlipDiscard, Flags = SwapChainFlags.AllowModeSwitch,
        });
        Stage("window", 960, 540, new Color4(1, 0, 1, 1));
        Fullscreen(1920, 1080);
        Stage("fullscreen 1080p", 1920, 1080, new Color4(0, 1, 1, 1));
        Fullscreen(1280, 720);
        Stage("fullscreen 720p", 1280, 720, new Color4(1, 1, 0, 1));
        chain.SetFullscreenState(false, null);
        chain.ResizeBuffers(0, 0, 0, Format.Unknown, SwapChainFlags.AllowModeSwitch).CheckError();

        void Fullscreen(uint w, uint h)
        {
            var mode = new ModeDescription(w, h, new Rational(60, 1), Format.R8G8B8A8_UNorm);
            var r = chain.SetFullscreenState(true, null);
            chain.ResizeTarget(mode);
            Console.WriteLine($"exclusive {w}x{h}: {(r.Success ? "yes" : $"0x{r.Code:X8}")}");
            chain.ResizeBuffers(0, 0, 0, Format.Unknown, SwapChainFlags.AllowModeSwitch).CheckError();
        }

        void Stage(string name, int w, int h, Color4 colour)
        {
            using var back = chain.GetBuffer<ID3D11Texture2D>(0);
            using var target = device!.CreateRenderTargetView(back);
            long end = Clock.Now + StageSeconds * Clock.Second;
            int n = 0;
            Console.WriteLine($"  [{Clock.Now / 10000 % 100000}] {name} starts");
            for (; Clock.Now < end; n++)
            {
                Forms.Application.DoEvents();
                // Brightness steps every frame, so repeated frames in the clip are easy to count.
                float dim = 0.6f + 0.4f * (n % 8) / 7;
                device!.ImmediateContext.ClearRenderTargetView(target, new Color4(colour.R * dim, colour.G * dim, colour.B * dim, 1));
                chain.Present(1, 0);
            }
            chain.GetFullscreenState(out var full, out var o); o?.Dispose();
            Console.WriteLine($"{name}: {n / StageSeconds} fps, exclusive now: {full}, buffer {back.Description.Width}x{back.Description.Height}");
        }
    }
}
