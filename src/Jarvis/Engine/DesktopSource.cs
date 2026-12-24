using System.Runtime.InteropServices;
using SharpGen.Runtime;
using Vortice.Direct3D11;
using Vortice.DXGI;

namespace Jarvis.Engine;

/// <summary>
/// Keeps an up-to-date texture of one monitor using Desktop Duplication. That sees whatever the monitor
/// shows, so the desktop, windowed games and fullscreen games all go through the same path, and nothing
/// is injected into the game.
/// Runs on its own thread, because Windows can hold a capture call for over a second while a game switches
/// display mode. The video keeps its frame rate meanwhile by repeating the last picture.
/// </summary>
public sealed class DesktopSource : IDisposable
{
    private const int AccessDenied = unchecked((int)0x80070005);

    private readonly ID3D11Device _device;
    private readonly string _deviceName;
    private readonly ID3D11DeviceContext _context;
    private readonly Thread _thread;
    private readonly AutoResetEvent _go = new(false);
    private readonly ManualResetEventSlim _done = new(false, 0); // asleep at once: spinning first would burn processor time every frame
    private volatile bool _busy, _stop;
    private int _patience;
    private bool _changed, _pointerMoved, _presented;
    private long _firstFrameAt;
    private IDXGIOutputDuplication? _duplication;
    private long _retryAt;
    private byte[] _shape = [];

    /// <summary>Hold this while reading Frame, Rotation or the cursor properties.</summary>
    public Lock Gate { get; } = new();

    /// <summary>Raw desktop image, unrotated and without the mouse pointer. Null until the first frame.</summary>
    public ID3D11Texture2D? Frame { get; private set; }
    /// <summary>
    /// Whether Frame shows the desktop yet. Windows starts with a black placeholder and sends the real picture
    /// moments later. If nothing follows within a second, the screen really is that way.
    /// </summary>
    public bool Ready => Frame is not null && (_presented || Clock.Now - _firstFrameAt > Clock.Second);
    public ModeRotation Rotation { get; private set; }
    public CursorShape? Cursor { get; private set; }
    public (int X, int Y) CursorPosition { get; private set; }
    public bool CursorVisible { get; private set; }

    /// <summary>When capture stopped working, or null if it is fine. The lock screen and UAC prompts also land here.</summary>
    public long? LostSince { get; private set; }
    public string? Problem { get; private set; }

    public DesktopSource(ID3D11Device device, string deviceName)
    {
        (_device, _deviceName, _context) = (device, deviceName, device.ImmediateContext);
        _thread = new Thread(Run) { IsBackground = true, Name = "Desktop", Priority = ThreadPriority.Highest };
        _thread.Start();
    }

    /// <summary>
    /// Asks for the newest image and waits briefly for it. Returns true when the picture changed since the last call.
    /// </summary>
    /// <param name="pointer">Whether a change of the mouse pointer counts too.</param>
    /// <param name="patience">Milliseconds to hold out for an image that has not come yet. Keep it shorter than the wait.</param>
    public bool Update(int waitMilliseconds, bool pointer, int patience)
    {
        if (!_busy)
        {
            _done.Reset();
            _patience = patience;
            _busy = true;
            _go.Set();
        }
        _done.Wait(waitMilliseconds);
        lock (Gate)
        {
            bool changed = _changed || pointer && _pointerMoved;
            _changed = _pointerMoved = false;
            return changed;
        }
    }

    private void Run()
    {
        while (true)
        {
            _go.WaitOne();
            if (_stop) break;
            try { Step(); }
            catch (Exception e) { Disconnect(e is SharpGenException s ? s.ResultCode : Result.Fail); }
            _done.Set(); // before _busy, so Update can never reset a signal it has not seen
            _busy = false;
        }
        _duplication?.Dispose();
    }

    private void Step()
    {
        if (_duplication is null && !Connect()) return;

        // Without the wait, an image that comes a moment late is missed: one frame repeats and the next one jumps.
        var result = _duplication!.AcquireNextFrame((uint)_patience, out var info, out IDXGIResource? resource);
        if (result == Vortice.DXGI.ResultCode.WaitTimeout) return;
        if (result.Failure)
        {
            // Normal when a game enters or leaves fullscreen, the resolution changes or the PC locks.
            Disconnect(result);
            Connect();
            return;
        }
        try
        {
            lock (Gate) Read(info, resource!);
        }
        finally
        {
            resource?.Dispose();
            _duplication.ReleaseFrame();
        }
    }

    private void Read(in OutduplFrameInfo info, IDXGIResource resource)
    {
        if (info.LastMouseUpdateTime != 0)
        {
            _pointerMoved |= CursorVisible || info.PointerPosition.Visible; // games hide it, and then it may move for nothing
            CursorVisible = info.PointerPosition.Visible;
            CursorPosition = (info.PointerPosition.Position.X, info.PointerPosition.Position.Y);
        }
        if (info.PointerShapeBufferSize > 0) { ReadShape(info.PointerShapeBufferSize); _pointerMoved |= CursorVisible; }
        if (info.LastPresentTime != 0 || Frame is null)
        {
            using var source = resource.QueryInterface<ID3D11Texture2D>();
            if (Frame is null) _firstFrameAt = Clock.Now;
            _presented |= info.LastPresentTime != 0;
            Copy(source);
            _changed = true;
        }
    }

    private void Copy(ID3D11Texture2D source)
    {
        var d = source.Description;
        if (Frame is null || Frame.Description.Width != d.Width || Frame.Description.Height != d.Height || Frame.Description.Format != d.Format)
        {
            Frame?.Dispose();
            Frame = _device.CreateTexture2D(new Texture2DDescription(d.Format, d.Width, d.Height, 1, 1, BindFlags.ShaderResource | BindFlags.RenderTarget));
        }
        _context.CopyResource(Frame, source);
    }

    private bool Connect()
    {
        if (Clock.Now < _retryAt) return false;
        _retryAt = Clock.Now + Clock.Second / 10;
        try
        {
            using var dxgi = _device.QueryInterface<IDXGIDevice>();
            using var adapter = dxgi.GetAdapter();
            for (uint i = 0; adapter.EnumOutputs(i, out var output).Success; i++)
                using (output)
                {
                    if (output.Description.DeviceName != _deviceName) continue;
                    using var output1 = output.QueryInterface<IDXGIOutput1>();
                    _duplication = output1.DuplicateOutput(_device);
                    lock (Gate) Rotation = _duplication.Description.Rotation;
                    LostSince = null;
                    Problem = null;
                    return true;
                }
            Lost("The selected display is not connected.");
        }
        catch (SharpGenException e)
        {
            int code = e.ResultCode.Code;
            Lost(code == AccessDenied ? "Paused while Windows shows a secure screen."
                : e.ResultCode == Vortice.DXGI.ResultCode.Unsupported ? "Windows runs Jarvis on the wrong GPU. In Settings > System > Display > Graphics, set Jarvis to Power saving."
                : e.ResultCode == Vortice.DXGI.ResultCode.NotCurrentlyAvailable ? "Too many apps are capturing this display. Close another recorder."
                : $"Display capture failed (0x{code:X8}).");
        }
        return false;
    }

    private void Lost(string problem)
    {
        LostSince ??= Clock.Now;
        if (Problem != problem) Log.Write($"Capture: {problem}");
        Problem = problem;
    }

    private void Disconnect(Result reason)
    {
        if (reason != Vortice.DXGI.ResultCode.AccessLost) Log.Write($"Capture interrupted: 0x{reason.Code:X8}");
        _duplication?.Dispose();
        _duplication = null;
        _retryAt = 0;
        LostSince ??= Clock.Now;
    }

    private unsafe void ReadShape(uint size)
    {
        if (_shape.Length < size) _shape = new byte[size];
        fixed (byte* p = _shape)
        {
            if (_duplication!.GetFramePointerShape(size, (nint)p, out _, out var info).Failure) return;
            Cursor = CursorShape.Decode(_shape, info);
        }
    }

    public void Dispose()
    {
        _stop = true;
        _go.Set();
        if (_thread.Join(3000)) Frame?.Dispose();
    }
}

/// <summary>
/// A mouse pointer as RGBA pixels. Windows has three pointer formats; two of them can invert the pixels
/// underneath (the text caret over white, for example), so those are kept as "replace or XOR" pixels.
/// </summary>
public sealed record CursorShape(int Width, int Height, byte[] Pixels, bool Inverting)
{
    /// <remarks>
    /// Inverting shapes use alpha as a switch: 0 replaces the screen pixel with RGB, 255 XORs it with RGB.
    /// </remarks>
    public static CursorShape Decode(byte[] data, in OutduplPointerShapeInfo info)
    {
        const uint monochrome = 1, color = 2;
        int width = (int)info.Width, pitch = (int)info.Pitch;
        int height = (int)(info.Type == monochrome ? info.Height / 2 : info.Height); // AND mask stacked on XOR mask
        var pixels = new byte[width * height * 4];
        for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++)
            {
                int o = (y * width + x) * 4;
                if (info.Type == monochrome)
                {
                    int bit = 0x80 >> (x & 7);
                    bool and = (data[y * pitch + x / 8] & bit) != 0, xor = (data[(y + height) * pitch + x / 8] & bit) != 0;
                    pixels[o] = pixels[o + 1] = pixels[o + 2] = (byte)(xor ? 255 : 0);
                    pixels[o + 3] = (byte)(and ? 255 : 0);
                }
                else Array.Copy(data, y * pitch + x * 4, pixels, o, 4); // already BGRA
            }
        return new CursorShape(width, height, pixels, info.Type != color);
    }
}
