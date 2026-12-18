using System.Runtime.InteropServices;
using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Windows.Graphics.Capture;
using Windows.Graphics.DirectX;
using Windows.Graphics.DirectX.Direct3D11;
using Windows.Graphics.Imaging;
using BitmapEncoder = Windows.Graphics.Imaging.BitmapEncoder;
using BitmapFrame = System.Windows.Media.Imaging.BitmapFrame;
using Windows.Storage.Streams;
using WinRT;

namespace SnapStep.Studio;

// Window and monitor sources are explicit. A failed window capture never opens a monitor.
internal sealed class WindowImages : IDisposable
{
    [DllImport("user32.dll")]
    private static extern bool SetWindowDisplayAffinity(nint window, uint affinity);

    internal static bool TryExcludeFromCapture(nint window) => SetWindowDisplayAffinity(window, 0x11);

    internal static bool Unavailable(Exception error) => error is COMException or InvalidOperationException or
        UnauthorizedAccessException or ArgumentException or NotSupportedException or InvalidCastException or
        TypeLoadException or System.IO.IOException or OperationCanceledException;
    private readonly IDirect3DDevice device;
    private readonly GraphicsCaptureItem target;
    private readonly Direct3D11CaptureFramePool pool;
    private readonly GraphicsCaptureSession session;
    private readonly CaptureArea? area;
    private bool sessionStopped;
    private Direct3D11CaptureFrame? last;
    private Task<byte[]?>? encoded;
    private (int Width, int Height) encodedSize;
    private bool disposed;
    private volatile bool lost;
    public bool Lost => lost;

    [ComImport, Guid("3628E81B-3CAC-4C60-B7F4-23CE0E0C3356"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IGraphicsCaptureItemInterop
    {
        nint CreateForWindow(nint window, in Guid iid);
        nint CreateForMonitor(nint monitor, in Guid iid);
    }

    [DllImport("d3d11.dll")]
    private static extern int D3D11CreateDevice(nint adapter, uint driver, nint software, uint flags,
        nint levels, uint count, uint sdkVersion, out nint device, out uint level, out nint context);

    [DllImport("d3d11.dll")]
    private static extern int CreateDirect3D11DeviceFromDXGIDevice(nint dxgi, out nint result);

    private static IDirect3DDevice CreateDevice()
    {
        nint device = 0, context = 0, dxgi = 0, result = 0;
        try
        {
            Marshal.ThrowExceptionForHR(D3D11CreateDevice(0, 1, 0, 0x20, 0, 0, 7, out device, out _, out context));
            var iid = new Guid("54EC77FA-1377-44E6-8C32-88FD5F44C84C");
            Marshal.ThrowExceptionForHR(Marshal.QueryInterface(device, in iid, out dxgi));
            Marshal.ThrowExceptionForHR(CreateDirect3D11DeviceFromDXGIDevice(dxgi, out result));
            return MarshalInterface<IDirect3DDevice>.FromAbi(result);
        }
        finally
        {
            foreach (var p in new[] { result, dxgi, context, device }) if (p != 0) Marshal.Release(p);
        }
    }

    internal WindowImages(WindowTarget window)
    {
        if (!window.InFocus || !GraphicsCaptureSession.IsSupported())
            throw new InvalidOperationException("This window cannot be captured.");
        var interop = GraphicsCaptureItem.As<IGraphicsCaptureItemInterop>();
        var iid = new Guid("79C3F95B-31F7-4EC2-A464-632EF5D30760");
        area = window.Area;
        if (area != null && !area.Display.Current) throw new InvalidOperationException("Display configuration changed.");
        var pointer = area == null ? interop.CreateForWindow(window.Handle, in iid) :
            interop.CreateForMonitor(area.Display.Handle, in iid);
        try { target = GraphicsCaptureItem.FromAbi(pointer); }
        finally { if (pointer != 0) Marshal.Release(pointer); }
        try
        {
            if (target.Size.Width < 1 || target.Size.Height < 1 ||
                (long)target.Size.Width * target.Size.Height > 16_777_216) throw new InvalidOperationException();
            target.Closed += TargetClosed;
            device = CreateDevice();
            pool = Direct3D11CaptureFramePool.CreateFreeThreaded(device,
                DirectXPixelFormat.B8G8R8A8UIntNormalized, 3, target.Size);
            session = pool.CreateCaptureSession(target);
            session.IsCursorCaptureEnabled = false;
            if (!window.InFocus) throw new InvalidOperationException();
            session.StartCapture();
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    private void TargetClosed(GraphicsCaptureItem sender, object args) => lost = true;

    internal bool Update()
    {
        var frame = pool.TryGetNextFrame();
        if (frame == null) return false;
        DiscardFrame();
        last = frame;
        return true;
    }

    internal void DiscardFrame()
    {
        encoded = null;
        last?.Dispose();
        last = null;
    }

    // Only encode the frame already acquired in focus. Never request another after Stop.
    internal async Task<byte[]?> FinishAsync(int width, int height)
    {
        try
        {
            session.Dispose();
            sessionStopped = true;
            return await TakeAsync(width, height);
        }
        catch (Exception ex) when (Unavailable(ex)) { return null; }
        finally { Dispose(); }
    }

    // A static window need not produce another frame between two actions.
    // Share the encoded image only until Update receives new pixels or the scope changes.
    internal Task<byte[]?> TakeAsync(int width, int height)
    {
        if (disposed || Lost || area?.Display.Current == false) return Task.FromResult<byte[]?>(null);
        if (last == null && encodedSize == (width, height) && encoded != null) return encoded;
        encodedSize = (width, height);
        return encoded = EncodeAsync(width, height);
    }

    private async Task<byte[]?> EncodeAsync(int width, int height)
    {
        using var frame = last;
        last = null;
        int sourceWidth = area?.Display.Bounds.Width ?? width, sourceHeight = area?.Display.Bounds.Height ?? height;
        if (frame == null || frame.ContentSize.Width != sourceWidth || frame.ContentSize.Height != sourceHeight ||
            frame.Surface.Description.Width != sourceWidth || frame.Surface.Description.Height != sourceHeight ||
            area != null && (!area.Display.Current || area.Bounds.Width != width || area.Bounds.Height != height)) return null;
        using var image = await SoftwareBitmap.CreateCopyFromSurfaceAsync(frame.Surface);
        if (disposed || Lost) return null;
        if (area is { IsRegion: true })
        {
            var jpeg = await Task.Run(() => EncodeRegion(image, area));
            return disposed || Lost ? null : jpeg;
        }
        using var stream = new InMemoryRandomAccessStream();
        var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.JpegEncoderId, stream);
        encoder.SetSoftwareBitmap(image);
        var scale = Math.Min(1.0, Math.Min(1440d / width, 1000d / height));
        encoder.BitmapTransform.ScaledWidth = (uint)Math.Max(1, Math.Round(width * scale));
        encoder.BitmapTransform.ScaledHeight = (uint)Math.Max(1, Math.Round(height * scale));
        await encoder.FlushAsync();
        if (disposed || Lost || stream.Size is 0 or > 750_000) return null;
        stream.Seek(0);
        using var reader = new DataReader(stream);
        var size = (uint)stream.Size;
        if (await reader.LoadAsync(size) != size) return null;
        var bytes = new byte[size];
        reader.ReadBytes(bytes);
        return bytes;
    }

    private static byte[]? EncodeRegion(SoftwareBitmap image, CaptureArea region)
    {
        int length = checked(image.PixelWidth * image.PixelHeight * 4);
        var buffer = new Windows.Storage.Streams.Buffer((uint)length);
        image.CopyToBuffer(buffer);
        if (buffer.Length != length) return null;
        var pixels = new byte[length];
        try
        {
            using var reader = DataReader.FromBuffer(buffer);
            reader.ReadBytes(pixels);
            var source = BitmapSource.Create(image.PixelWidth, image.PixelHeight, 96, 96, PixelFormats.Bgra32,
                null, pixels, image.PixelWidth * 4);
            return CropJpeg(source, region);
        }
        finally { Array.Clear(pixels); }
    }

    internal static byte[]? CropJpeg(BitmapSource source, CaptureArea region)
    {
        if (source.PixelWidth != region.Display.Bounds.Width || source.PixelHeight != region.Display.Bounds.Height)
            return null;
        // Crop in physical monitor pixels first so interpolation cannot include neighboring content.
        BitmapSource cropped = new CroppedBitmap(source, region.Crop);
        double scale = Math.Min(1, Math.Min(1440d / cropped.PixelWidth, 1000d / cropped.PixelHeight));
        if (scale < 1) cropped = new TransformedBitmap(cropped, new ScaleTransform(scale, scale));
        var encoder = new JpegBitmapEncoder { QualityLevel = 87 };
        encoder.Frames.Add(BitmapFrame.Create(cropped));
        using var stream = new MemoryStream();
        encoder.Save(stream);
        return stream.Length is > 0 and <= 750_000 ? stream.ToArray() : null;
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        target.Closed -= TargetClosed;
        if (!sessionStopped) session?.Dispose();
        DiscardFrame();
        pool?.Dispose();
        device?.Dispose();
    }
}
