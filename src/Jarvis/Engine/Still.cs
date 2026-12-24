using System.Windows.Media;
using System.Windows.Media.Imaging;
using Vortice.Direct3D11;
using Vortice.DXGI;

namespace Jarvis.Engine;

/// <summary>One picture of a display, as the panel shows it (<paramref name="Turn"/> is what makes it upright).</summary>
public sealed record Still(int Width, int Height, byte[] Bgra, int Turn)
{
    internal static unsafe Still Read(ID3D11Device device, ID3D11Texture2D frame, ModeRotation rotation)
    {
        var d = frame.Description;
        using var staging = device.CreateTexture2D(new Texture2DDescription(d.Format, d.Width, d.Height, 1, 1, BindFlags.None, ResourceUsage.Staging, CpuAccessFlags.Read));
        var context = device.ImmediateContext;
        context.CopyResource(staging, frame);
        var map = context.Map(staging, 0, MapMode.Read);
        try
        {
            int row = (int)d.Width * 4;
            var pixels = new byte[row * (int)d.Height];
            for (int y = 0; y < d.Height; y++) new ReadOnlySpan<byte>((byte*)map.DataPointer + y * (long)map.RowPitch, row).CopyTo(pixels.AsSpan(y * row));
            return new Still((int)d.Width, (int)d.Height, pixels, rotation switch { ModeRotation.Rotate90 => 90, ModeRotation.Rotate180 => 180, ModeRotation.Rotate270 => 270, _ => 0 });
        }
        finally { context.Unmap(staging, 0); }
    }

    /// <summary>For when no engine is running. Windows allows one capture per display and app, so never use both.</summary>
    public static Still Take(Display display)
    {
        using var device = ReplayEngine.CreateDevice(display.AdapterLuid);
        using var source = new DesktopSource(device, display.DeviceName);
        long until = Clock.Now + 2 * Clock.Second;
        while (Clock.Now < until)
        {
            source.Update(50, false, 25);
            lock (source.Gate) if (source is { Ready: true, Frame: { } frame }) return Read(device, frame, source.Rotation);
            Thread.Sleep(5);
        }
        throw new InvalidOperationException(source.Problem ?? "The display did not send a picture. Try again.");
    }

    /// <summary>Writes a JPEG or PNG file, depending on the name.</summary>
    public void Save(string path)
    {
        BitmapSource image = BitmapSource.Create(Width, Height, 96, 96, PixelFormats.Bgr32, null, Bgra, Width * 4);
        if (Turn != 0) image = new TransformedBitmap(image, new RotateTransform(Turn));
        BitmapEncoder encoder = path.EndsWith(".jpg", StringComparison.OrdinalIgnoreCase) ? new JpegBitmapEncoder { QualityLevel = 92 } : new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(image));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var file = new FileStream(path, FileMode.CreateNew);
        encoder.Save(file);
    }
}
