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
    private HoleFrame? _memory; // the page's last frame drawn in shared memory, copied, while it may come again
    private long _size; // width, height and scale, packed: set on the app thread, read on the compositor's

    /// <summary>The title the engine's window is given, by which the compositor knows it as this page's.</summary>
    public string Token { get; } = token;

    /// <summary>The page asked for another pointer; on the compositor's thread.</summary>
    public Action? CursorAsked { get; set; }

    /// <summary>A field in the page started or stopped taking text, or its caret moved; on the compositor's
    /// thread.</summary>
    public Action<bool, (int X, int Y, int Width, int Height)>? TextAsked { get; set; }

    internal void CursorChanged() => CursorAsked?.Invoke();

    internal void TextChanged(bool takes, (int X, int Y, int Width, int Height) caret) =>
        TextAsked?.Invoke(takes, caret);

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
        lock (_lock)
        {
            HoleFrame? replaced = _current;
            _current = frame;
            if (frame != null)
            {
                frame.Gone = false;
            }

            if (frame is { Planes: > 0 } && _memory is { } memory)
            {
                _memory = null; // the engine draws on the GPU now: the copy it drew in memory before goes
                LetGo(memory);
            }

            if (replaced != null && replaced != frame)
            {
                LetGo(replaced);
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
        HoleFrame? memory = _memory;
        if (memory == null || memory.Width != width || memory.Height != height || memory.Stride != stride)
        {
            // A frame object for each size: the renderer's image for the old one goes with it.
            memory = new HoleFrame
            {
                Width = width,
                Height = height,
                Stride = stride,
                Pixels = (nint)NativeMemory.Alloc((nuint)(stride * height)),
            };
            lock (_lock)
            {
                HoleFrame? old = _memory;
                _memory = memory;
                if (old != null)
                {
                    LetGo(old);
                }
            }
        }

        lock (memory) // the renderer reads the pixels under it
        {
            int bytes = stride * height;
            wl_shm_buffer_begin_access(shm);
            Buffer.MemoryCopy(wl_shm_buffer_get_data(shm), (void*)memory.Pixels, bytes, bytes);
            wl_shm_buffer_end_access(shm);
            memory.Format = wl_shm_buffer_get_format(shm) == 0 ? 0x34325241u : 0x34325258u; // ARGB, XRGB
            memory.Version++;
            return memory;
        }
    }

    // A frame neither shown nor read any more goes: a dma-buf back to the engine, a copy's pixels freed (and the
    // renderer's image of it with them). One still read goes when the renderer's last read of it ends. Under _lock.
    private void LetGo(HoleFrame frame)
    {
        if (frame == _current || frame == _memory || frame.Reads > 0)
        {
            return;
        }

        if (frame.Planes > 0)
        {
            compositor.Release(frame);
            return;
        }

        lock (frame)
        {
            NativeMemory.Free((void*)frame.Pixels);
            frame.Pixels = 0;
            frame.Gone = true;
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
            LetGo(frame);
        }
    }

    /// <summary>Lets go of the pixels copied; the compositor has let go of the window.</summary>
    public void Dispose()
    {
        lock (_lock)
        {
            HoleFrame? current = _current, memory = _memory;
            _current = _memory = null;
            if (current is { Planes: 0 })
            {
                LetGo(current);
            }

            if (memory != null && memory != current)
            {
                LetGo(memory);
            }
        }
    }
}
