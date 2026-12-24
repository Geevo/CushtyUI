using System.Runtime.InteropServices;
using CushtyUI.Rendering;
using static CushtyUI.Platform.Linux.WaylandServer;

namespace CushtyUI.Platform.Linux;

/// <summary>
/// A page's window in the app's compositor, as the renderer sees it: the frame it drew last, shown in its element's
/// hole. A buffer goes back to the engine once a newer one is shown and the GPU has read it for the last time, and
/// the engine is told to draw its next frame once the window presented this one, so it draws at the app's pace.
/// </summary>
internal sealed unsafe class WebSurface(WebCompositor compositor, string token, Action arrived) : IHolePicture
{
    private readonly Lock _lock = new();
    private long _size; // width, height and scale, packed: set on the app thread, read on the compositor's

    /// <summary>The title the engine's window is given, by which the compositor knows it as this page's.</summary>
    public string Token { get; } = token;

    /// <summary>The page asked for another pointer; on the compositor's thread.</summary>
    public Action? CursorAsked { get; set; }

    /// <summary>A field in the page started or stopped taking text, or its caret moved; on the compositor's
    /// thread.</summary>
    public Action<bool, (int X, int Y, int Width, int Height)>? TextAsked { get; set; }

    /// <summary>The page copied: its text, and its HTML if it had some; off the app's and compositor's threads.
    /// </summary>
    public Action<string, string?>? ClipboardSet { get; set; }

    /// <summary>The page pastes: the window's clipboard text is to be given to the answer, once; on the compositor's
    /// thread.</summary>
    public Action<Action<string?>>? ClipboardAsked { get; set; }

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

    // What a surface shows, the page's window or a popup over it: its frame, and a copy of the last one drawn in
    // shared memory while it may come again.
    private sealed class Layer(WebCompositor.Surface? surface)
    {
        public readonly WebCompositor.Surface? Surface = surface;
        public HoleFrame? Current, Memory;
    }

    private readonly Layer _page = new(null);
    private readonly List<Layer> _over = []; // the popups shown over the page, the last on top

    // The layer a surface shows in: the page's, or its popup's, made as it first shows something. Under _lock.
    private Layer? LayerOf(WebCompositor.Surface from, bool make)
    {
        if (from.Role != WebCompositor.SurfaceRole.Popup)
        {
            return _page;
        }

        foreach (Layer layer in _over)
        {
            if (layer.Surface == from)
            {
                return layer;
            }
        }

        if (!make)
        {
            return null;
        }

        var made = new Layer(from);
        _over.Add(made);
        return made;
    }

    /// <summary>
    /// The frame <paramref name="from"/> shows now, the page's window or a popup over it, or null for none (a popup
    /// shown no more goes); on the compositor's thread.
    /// </summary>
    internal void Show(HoleFrame? frame, WebCompositor.Surface from)
    {
        lock (_lock)
        {
            if (LayerOf(from, frame != null) is not { } layer)
            {
                return;
            }

            HoleFrame? replaced = layer.Current;
            layer.Current = frame;
            if (frame != null)
            {
                frame.Gone = false;
            }

            if ((frame is { Planes: > 0 } || frame == null) && layer.Memory is { } memory)
            {
                layer.Memory = null; // drawn on the GPU now, or gone: the copy drawn in memory before goes
                LetGo(memory);
            }

            if (frame == null && layer != _page)
            {
                _over.Remove(layer);
            }

            if (replaced != null && replaced != frame)
            {
                LetGo(replaced);
            }
        }

        arrived();
    }

    /// <summary>Copies a frame <paramref name="from"/> drew in shared memory; on the compositor's thread.</summary>
    internal HoleFrame Copy(nint shm, WebCompositor.Surface from)
    {
        int width = wl_shm_buffer_get_width(shm);
        int height = wl_shm_buffer_get_height(shm);
        int stride = wl_shm_buffer_get_stride(shm);
        HoleFrame? memory;
        lock (_lock)
        {
            Layer layer = LayerOf(from, true)!;
            memory = layer.Memory;
            if (memory == null || memory.Width != width || memory.Height != height || memory.Stride != stride)
            {
                // A frame object for each size: the renderer's image for the old one goes with it.
                HoleFrame? old = memory;
                memory = new HoleFrame
                {
                    Width = width,
                    Height = height,
                    Stride = stride,
                    Pixels = (nint)NativeMemory.Alloc((nuint)(stride * height)),
                };
                layer.Memory = memory;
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

    // Whether a layer shows or keeps the frame. Under _lock.
    private bool Kept(HoleFrame frame)
    {
        if (frame == _page.Current || frame == _page.Memory)
        {
            return true;
        }

        foreach (Layer layer in _over)
        {
            if (frame == layer.Current || frame == layer.Memory)
            {
                return true;
            }
        }

        return false;
    }

    // A frame neither shown nor read any more goes: a dma-buf back to the engine, a copy's pixels freed (and the
    // renderer's image of it with them). One still read goes when the renderer's last read of it ends. Under _lock.
    private void LetGo(HoleFrame frame)
    {
        if (frame.Reads > 0 || Kept(frame))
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
                return Reading(_page.Current);
            }
        }
    }

    /// <summary>A popup's frame drawn over the page, counted as read as <see cref="Current"/> is.</summary>
    public HoleFrame? Over(int layer)
    {
        lock (_lock)
        {
            return layer < _over.Count ? Reading(_over[layer].Current) : null; // a layer shows a frame while it is
        }
    }

    // A frame to draw, counted as read: null for none, or one whose buffer went. Under _lock.
    private static HoleFrame? Reading(HoleFrame? frame)
    {
        if (frame is not { Gone: false })
        {
            return null;
        }

        frame.Reads++;
        return frame;
    }

    public void Shown(HoleFrame frame)
    {
        if (frame.PlaceWidth == 0) // the page's own: it may draw its next (a popup's are answered as it commits)
        {
            compositor.FrameShown(this);
        }
    }

    public void Read(HoleFrame frame)
    {
        lock (_lock)
        {
            frame.Reads--;
            LetGo(frame);
        }
    }

    // Lets go of a layer's copy, and of its frame where that's a copy. Under _lock.
    private void Forget(Layer layer)
    {
        HoleFrame? current = layer.Current, memory = layer.Memory;
        layer.Current = layer.Memory = null;
        if (current is { Planes: 0 })
        {
            LetGo(current);
        }

        if (memory != null && memory != current)
        {
            LetGo(memory);
        }
    }

    /// <summary>Lets go of the pixels copied; the compositor has let go of the window.</summary>
    public void Dispose()
    {
        lock (_lock)
        {
            Forget(_page);
            while (_over.Count > 0)
            {
                Layer layer = _over[^1];
                _over.RemoveAt(_over.Count - 1);
                Forget(layer);
            }
        }
    }
}
