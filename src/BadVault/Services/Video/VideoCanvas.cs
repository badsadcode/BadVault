using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;
using Windows.Graphics.DirectX.Direct3D11;
using D9 = Vortice.Direct3D9;

namespace BadVault.Services.Video;

/// <summary>
/// Brings video frames into WPF. The player draws each frame into our own Direct3D 11 texture on its thread
/// (<see cref="Receive"/>); the UI thread copies that to the picture WPF shows (<see cref="Show"/>).
///
/// WPF only understands Direct3D 9, so the picture is a Direct3D 9 texture that Direct3D 11 can write to as well.
/// Where that isn't possible (no graphics card, some remote desktops) the frames go through ordinary memory instead:
/// slower, but it works. Everything except Receive belongs to the UI thread.
/// </summary>
internal sealed class VideoCanvas : IDisposable
{
    private readonly object _gate = new(); // the textures: the player's thread and the UI thread both use them
    private readonly ID3D11Device _device = null!;
    private readonly ID3D11DeviceContext _context = null!;
    private readonly ID3D11Query _copied = null!;
    private readonly D9.IDirect3D9Ex? _d9;
    private readonly D9.IDirect3DDevice9Ex? _device9;
    private readonly D3DImage? _image;

    private ID3D11Texture2D? _frame;         // the newest frame
    private IDirect3DSurface? _frameSurface; // the same texture, as the player wants it
    private ID3D11Texture2D? _shared;        // what WPF shows...
    private D9.IDirect3DTexture9? _shared9;  // ...and its Direct3D 9 side
    private D9.IDirect3DSurface9? _backBuffer;
    private bool _needsBackBuffer;
    private ID3D11Texture2D? _staging;       // without a shared picture: a copy the processor can read
    private WriteableBitmap? _bitmap;
    private bool _disposed;

    public int Width { get; private set; }
    public int Height { get; private set; }

    /// <summary>True when frames go through ordinary memory.</summary>
    public bool IsSlow => _image is null;

    /// <summary>What to put on screen. Another object after a resize when <see cref="IsSlow"/>.</summary>
    public ImageSource? Picture => _image ?? (ImageSource?)_bitmap;

    /// <summary>The screen is back (after a lock, say): show a frame again, because when paused no new one comes.</summary>
    public event Action? Returned;

    private VideoCanvas(bool shared)
    {
        try
        {
            if (shared)
            {
                _d9 = D9.D3D9.Direct3DCreate9Ex();
                var desktop = GetDesktopWindow();
                var how = new D9.PresentParameters
                {
                    Windowed = true, SwapEffect = D9.SwapEffect.Discard, DeviceWindowHandle = desktop, BackBufferWidth = 1, BackBufferHeight = 1,
                };
                _device9 = _d9.CreateDeviceEx(0, D9.DeviceType.Hardware, desktop,
                    D9.CreateFlags.HardwareVertexProcessing | D9.CreateFlags.Multithreaded | D9.CreateFlags.FpuPreserve, how);
                _image = new D3DImage();
                _image.IsFrontBufferAvailableChanged += OnFrontBufferChanged;
            }
            var hardware = D3D11.D3D11CreateDevice(null, DriverType.Hardware, DeviceCreationFlags.BgraSupport | DeviceCreationFlags.VideoSupport, null!, out ID3D11Device? device);
            if (hardware.Failure)
            {
                if (shared) hardware.CheckError();
                D3D11.D3D11CreateDevice(null, DriverType.Warp, DeviceCreationFlags.BgraSupport, null!, out device).CheckError();
            }
            _device = device!;
            _context = _device.ImmediateContext;
            using (var threads = _device.QueryInterface<ID3D11Multithread>()) threads.SetMultithreadProtected(true);
            _copied = _device.CreateQuery(new QueryDescription(QueryType.Event));
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    /// <summary>A canvas of this size: the fast way if this PC can, else through memory.</summary>
    public static VideoCanvas Create(int width, int height, bool forceSlow)
    {
        if (!forceSlow)
        {
            VideoCanvas? fast = null;
            try
            {
                fast = new VideoCanvas(shared: true);
                fast.Resize(width, height);
                return fast;
            }
            catch (Exception ex)
            {
                App.Note("Video: no shared picture here, going through memory", ex);
                fast?.Dispose();
            }
        }
        var slow = new VideoCanvas(shared: false);
        try { slow.Resize(width, height); }
        catch { slow.Dispose(); throw; }
        return slow;
    }

    /// <summary>New textures. The last picture stays on screen until the next <see cref="Show"/>.</summary>
    public void Resize(int width, int height)
    {
        lock (_gate)
        {
            if (_disposed || (width == Width && height == Height)) return;
            FreeTextures();
            _frame = _device.CreateTexture2D(new Texture2DDescription(Format.B8G8R8A8_UNorm, (uint)width, (uint)height, 1, 1,
                BindFlags.RenderTarget | BindFlags.ShaderResource));
            _frameSurface = AsSurface(_frame);
            if (_image is not null)
            {
                IntPtr handle = IntPtr.Zero;
                _shared9 = _device9!.CreateTexture((uint)width, (uint)height, 1, D9.Usage.RenderTarget, D9.Format.A8R8G8B8, D9.Pool.Default, ref handle);
                _backBuffer = _shared9.GetSurfaceLevel(0);
                _shared = _device.OpenSharedResource<ID3D11Texture2D>(handle);
            }
            else
            {
                _staging = _device.CreateTexture2D(new Texture2DDescription(Format.B8G8R8A8_UNorm, (uint)width, (uint)height, 1, 1,
                    BindFlags.None, ResourceUsage.Staging, CpuAccessFlags.Read));
                _bitmap = new WriteableBitmap(width, height, 96, 96, PixelFormats.Bgr32, null);
            }
            Width = width;
            Height = height;
            _needsBackBuffer = true;
        }
    }

    /// <summary>Take the player's current frame. On any thread; throws when the graphics card went away.</summary>
    public void Receive(Windows.Media.Playback.MediaPlayer player)
    {
        lock (_gate)
        {
            if (_disposed || _frameSurface is null) return;
            player.CopyFrameToVideoSurface(_frameSurface);
        }
    }

    /// <summary>The player's current frame at any size, as a picture to keep (frozen).</summary>
    public BitmapSource Grab(Windows.Media.Playback.MediaPlayer player, int width, int height)
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            using var frame = _device.CreateTexture2D(new Texture2DDescription(Format.B8G8R8A8_UNorm, (uint)width, (uint)height, 1, 1,
                BindFlags.RenderTarget | BindFlags.ShaderResource));
            var surface = AsSurface(frame);
            try { player.CopyFrameToVideoSurface(surface); }
            finally { (surface as IDisposable)?.Dispose(); }
            using var readable = _device.CreateTexture2D(new Texture2DDescription(Format.B8G8R8A8_UNorm, (uint)width, (uint)height, 1, 1,
                BindFlags.None, ResourceUsage.Staging, CpuAccessFlags.Read));
            _context.CopyResource(readable, frame);
            var map = _context.Map(readable, 0, MapMode.Read);
            try
            {
                var picture = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgr32, null, map.DataPointer, (int)map.RowPitch * height, (int)map.RowPitch);
                picture.Freeze();
                return picture;
            }
            finally { _context.Unmap(readable, 0); }
        }
    }

    private static IDirect3DSurface AsSurface(ID3D11Texture2D texture)
    {
        using var dxgi = texture.QueryInterface<IDXGISurface>();
        Marshal.ThrowExceptionForHR(CreateDirect3D11SurfaceFromDXGISurface(dxgi.NativePointer, out var raw));
        try { return WinRT.MarshalInterface<IDirect3DSurface>.FromAbi(raw); }
        finally { Marshal.Release(raw); }
    }

    /// <summary>Put the newest frame on screen.</summary>
    public void Show()
    {
        if (_disposed || _frame is null) return;
        if (_image is null) { ShowThroughMemory(); return; }
        if (!_image.IsFrontBufferAvailable) return; // locked screen: OnFrontBufferChanged carries on
        _image.Lock(); // WPF keeps its hands off until Unlock, so it never shows half a frame
        try
        {
            lock (_gate)
            {
                _context.CopyResource(_shared!, _frame);
                _context.End(_copied);
                _context.Flush();
            }
            // The two Direct3Ds don't wait for each other. It takes well under a millisecond.
            long giveUp = Environment.TickCount64 + 20;
            while (!_context.IsDataAvailable(_copied) && Environment.TickCount64 < giveUp) Thread.Yield();
            _device.DeviceRemovedReason.CheckError();
            if (_needsBackBuffer)
            {
                _image.SetBackBuffer(D3DResourceType.IDirect3DSurface9, _backBuffer!.NativePointer, true);
                _needsBackBuffer = false;
            }
            _image.AddDirtyRect(new Int32Rect(0, 0, _image.PixelWidth, _image.PixelHeight));
        }
        finally { _image.Unlock(); }
    }

    private void ShowThroughMemory()
    {
        lock (_gate)
        {
            _context.CopyResource(_staging!, _frame!);
            var map = _context.Map(_staging!, 0, MapMode.Read);
            try { _bitmap!.WritePixels(new Int32Rect(0, 0, Width, Height), map.DataPointer, (int)map.RowPitch * Height, (int)map.RowPitch); }
            finally { _context.Unmap(_staging!, 0); }
        }
    }

    /// <summary>The screen was locked, or the graphics driver restarted: WPF forgets the picture, and wants it again later.</summary>
    private void OnFrontBufferChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (_disposed || !_image!.IsFrontBufferAvailable) return;
        _needsBackBuffer = true;
        Returned?.Invoke();
    }

    private void FreeTextures()
    {
        // WPF holds its own reference to the picture it is showing, and lets go when it gets the next one.
        (_frameSurface as IDisposable)?.Dispose();
        _frameSurface = null;
        _frame?.Dispose();
        _shared?.Dispose();
        _backBuffer?.Dispose();
        _shared9?.Dispose();
        _staging?.Dispose();
        _frame = _shared = _staging = null;
        _backBuffer = null;
        _shared9 = null;
        Width = Height = 0;
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            if (_image is not null)
            {
                _image.IsFrontBufferAvailableChanged -= OnFrontBufferChanged;
                _image.Lock();
                _image.SetBackBuffer(D3DResourceType.IDirect3DSurface9, IntPtr.Zero);
                _image.Unlock();
            }
            FreeTextures();
            _copied?.Dispose();
            _context?.Dispose();
            _device?.Dispose();
            _device9?.Dispose();
            _d9?.Dispose();
        }
    }

    [DllImport("d3d11.dll", ExactSpelling = true)]
    private static extern int CreateDirect3D11SurfaceFromDXGISurface(IntPtr dxgiSurface, out IntPtr surface);

    [DllImport("user32.dll")]
    private static extern IntPtr GetDesktopWindow();
}
