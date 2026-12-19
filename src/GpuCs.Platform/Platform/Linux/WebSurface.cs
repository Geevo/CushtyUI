using System.Runtime.InteropServices;
using GpuCs.Rendering;
using static GpuCs.Platform.Linux.WaylandServer;

namespace GpuCs.Platform.Linux;

/// <summary>
/// A page's window in the app's compositor, as the renderer sees it: the frame it drew last, shown in its element's
/// hole. A buffer goes back to the engine once a newer one is shown and the GPU has read it for the last time, and
/// the engine is told to draw its next frame once the window presented this one, so it draws at the app's pace.
/// </summary>
internal sealed unsafe class WebSurface(WebCompositor compositor, string token, Action arrived) : IHolePicture
{
    private readonly Lock _lock = new();
    private HoleFrame? _current;
    private HoleFrame? _memory; // the page's frames drawn in shared memory, copied
    private nint _pixels;
    private int _capacity;
    private long _size; // width, height and scale, packed: set on the app thread, read on the compositor's

    /// <summary>The title the engine's window is given, by which the compositor knows it as this page's.</summary>
    public string Token { get; } = token;

    /// <summary>The page's window in the compositor; on the compositor's thread.</summary>
    internal WebCompositor.Surface? Surface { get; set; }

    /// <summary>The window's size in logical px, and the scale it draws at.</summary>
    public (int Width, int Height, int Scale) Size
    {
        get
        {
            long size = Interlocked.Read(ref _size);
            return ((int)(size & 0xFFFFFF), (int)((size >> 24) & 0xFFFFFF), Math.Max(1, (int)(size >> 48)));
        }
        set
        {
            long size = (uint)(value.Width & 0xFFFFFF)
                | ((long)(value.Height & 0xFFFFFF) << 24)
                | ((long)value.Scale << 48);
            if (Interlocked.Exchange(ref _size, size) != size)
            {
                compositor.Resize(this);
            }
        }
    }

    /// <summary>The frame the page shows now, or null for none; on the compositor's thread.</summary>
    internal void Show(HoleFrame? frame, WebCompositor.Surface from)
    {
        HoleFrame? replaced;
        lock (_lock)
        {
            replaced = _current;
            _current = frame;
            if (frame != null)
            {
                frame.Gone = false;
            }
        }

        if (replaced != null && replaced != frame && replaced != _memory)
        {
            lock (_lock)
            {
                if (replaced.Reads == 0)
                {
                    compositor.Release(replaced);
                }
            }
        }

        arrived();
    }

    /// <summary>Copies a frame drawn in shared memory; on the compositor's thread.</summary>
    internal HoleFrame Copy(nint shm)
    {
        int width = wl_shm_buffer_get_width(shm);
        int height = wl_shm_buffer_get_height(shm);
        int stride = wl_shm_buffer_get_stride(shm);
        int bytes = stride * height;
        _memory ??= new HoleFrame();
        lock (_memory) // the renderer reads the pixels under it
        {
            if (_capacity < bytes)
            {
                NativeMemory.Free((void*)_pixels);
                _pixels = (nint)NativeMemory.Alloc((nuint)bytes);
                _capacity = bytes;
            }

            wl_shm_buffer_begin_access(shm);
            Buffer.MemoryCopy(wl_shm_buffer_get_data(shm), (void*)_pixels, bytes, bytes);
            wl_shm_buffer_end_access(shm);
            _memory.Width = width;
            _memory.Height = height;
            _memory.Stride = stride;
            _memory.Format = wl_shm_buffer_get_format(shm) == 0 ? 0x34325241u : 0x34325258u; // ARGB, XRGB
            _memory.Pixels = _pixels;
            _memory.Version++;
            return _memory;
        }
    }

    /// <summary>
    /// The frame to draw now, counted as read until <see cref="IHolePicture.Read"/>; on the render thread.
    /// </summary>
    public HoleFrame? Current
    {
        get
        {
            lock (_lock)
            {
                if (_current is { Gone: false } frame)
                {
                    frame.Reads++;
                    return frame;
                }

                return null;
            }
        }
    }

    public void Shown(HoleFrame frame) => compositor.FrameShown(this);

    public void Read(HoleFrame frame)
    {
        lock (_lock)
        {
            frame.Reads--;
            if (frame.Reads == 0 && frame != _current && frame != _memory)
            {
                compositor.Release(frame);
            }
        }
    }

    /// <summary>Lets go of the pixels copied; the compositor has let go of the window.</summary>
    public void Dispose()
    {
        lock (_lock)
        {
            _current = null;
        }

        if (_memory == null)
        {
            return;
        }

        lock (_memory)
        {
            NativeMemory.Free((void*)_pixels);
            _pixels = 0;
            _memory.Pixels = 0;
            _capacity = 0;
        }
    }
}
