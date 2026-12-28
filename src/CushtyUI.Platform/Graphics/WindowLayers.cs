using CushtyUI.Scene;

namespace CushtyUI.Graphics;

/// <summary>
/// A window's drawing as layers the system composes, with its own visuals between them (a web page): what the scene
/// draws before the page under it, what it draws after over it, so a popup, its shadow or a dialog's scrim show over
/// the page as over anything else. Made by the first view that asks, on the app thread; a renderer that can draw into
/// layers (D3D11's) finds it by its window and moves its drawing into it, and back out once it closes. An app that
/// never shows such a view makes none, and keeps none of the code.
/// </summary>
internal abstract class WindowLayers(nint window)
{
    private static readonly Lock Opened = new();
    private static WindowLayers? s_first;
    private WindowLayers? _next;
    private volatile bool _open;

    /// <summary>The window drawn into.</summary>
    public nint Window { get; } = window;

    /// <summary>
    /// What is behind the window shows where the layer under the views is clear; set by the renderer as it attaches.
    /// </summary>
    public bool SeeThrough { get; set; }

    /// <summary>Whether a renderer still draws into it; false once its last view went.</summary>
    public bool IsOpen => _open;

    /// <summary>The window's layers, open, or null; from any thread.</summary>
    public static WindowLayers? Of(nint window)
    {
        if (Volatile.Read(ref s_first) == null)
        {
            return null;
        }

        lock (Opened)
        {
            for (WindowLayers? layers = s_first; layers != null; layers = layers._next)
            {
                if (layers.Window == window && layers._open)
                {
                    return layers;
                }
            }
        }

        return null;
    }

    /// <summary>Found by the window's renderer from now on.</summary>
    protected void Open()
    {
        lock (Opened)
        {
            _open = true;
            _next = s_first;
            Volatile.Write(ref s_first, this);
        }
    }

    /// <summary>No longer found: the renderer draws into the window by itself again, at its next frame.</summary>
    protected void Close()
    {
        lock (Opened)
        {
            _open = false;
            if (s_first == this)
            {
                Volatile.Write(ref s_first, _next);
                return;
            }

            for (WindowLayers? layers = s_first; layers != null; layers = layers._next)
            {
                if (layers._next == this)
                {
                    layers._next = _next;
                    return;
                }
            }
        }
    }

    /// <summary>
    /// The renderer's thread: two swapchains of <paramref name="width"/> by <paramref name="height"/> made on its
    /// device, <paramref name="under"/> opaque under the views and <paramref name="over"/> with premultiplied alpha
    /// over them, the window shown through the layers from the next commit. False if the system can't.
    /// </summary>
    public abstract bool Attach(
        nint factory, nint device, uint width, uint height, int format, uint flags, out nint under, out nint over);

    /// <summary>The renderer's thread: the window is drawn by the renderer alone again.</summary>
    public abstract void Detach();

    /// <summary>
    /// The renderer's thread, before it presents a frame: each view placed, clipped and faded as the frame's
    /// <paramref name="holes"/> say, and hidden where it has none.
    /// </summary>
    public abstract void Show(
        ReadOnlySpan<HolePrimitive> holes, ReadOnlySpan<TransformPrimitive> transforms, float scale, float origin);
}
