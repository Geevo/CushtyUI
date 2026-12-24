namespace CushtyUI.Rendering;

/// <summary>
/// A frame something else drew to be shown in a hole of the scene (a web page): a dma-buf's planes the GPU reads in
/// place, or pixels in memory it uploads. One for each buffer the drawer draws into, so what a renderer made of it
/// (<see cref="Imported"/>) is made once and kept while the buffer is.
/// </summary>
internal sealed class HoleFrame
{
    /// <summary>Its size, in pixels.</summary>
    public int Width, Height;

    /// <summary>Its pixels' layout, as a DRM fourcc (ARGB8888 or XRGB8888: B, G, R, A bytes).</summary>
    public uint Format;

    /// <summary>A dma-buf's tiling (DRM format modifier); 0 is linear.</summary>
    public ulong Modifier;

    /// <summary>The most planes a dma-buf has (a tiling's compression metadata among them).</summary>
    public const int MostPlanes = 4;

    /// <summary>A dma-buf's planes: 0 for pixels in memory.</summary>
    public int Planes;

    /// <summary>Each plane's descriptor, the drawer's: a renderer that keeps one copies it.</summary>
    public readonly int[] Fds = [-1, -1, -1, -1];

    /// <summary>Each plane's offset into its dma-buf, bytes.</summary>
    public readonly uint[] Offsets = new uint[MostPlanes];

    /// <summary>Each plane's row pitch, bytes.</summary>
    public readonly uint[] Strides = new uint[MostPlanes];

    /// <summary>Pixels in memory (no planes): where. Read under a lock on the frame.</summary>
    public nint Pixels;

    /// <summary>Each row's bytes, of <see cref="Pixels"/>.</summary>
    public int Stride;

    /// <summary>Changes as the drawer draws the frame anew: the renderer uploads it again, or waits for its writes.
    /// </summary>
    public long Version;

    /// <summary>The part of the frame shown in the hole, pixels: the window less what isn't the page.</summary>
    public int SourceX, SourceY, SourceWidth, SourceHeight;

    /// <summary>
    /// Where a frame drawn over the picture goes (a popup's, <see cref="IHolePicture.Over"/>): logical px from the
    /// hole's corner. A width of 0 fills the hole, as the picture's own frame does.
    /// </summary>
    public float PlaceX, PlaceY, PlaceWidth, PlaceHeight;

    /// <summary>The buffer went: the renderer lets go of what it made of it.</summary>
    public volatile bool Gone;

    /// <summary>The renderer's own: what it made of the frame (an image the dma-buf was imported as).</summary>
    public object? Imported;

    /// <summary>Frames the GPU hasn't finished that read this one, kept by the renderer.</summary>
    public int Reads;
}

/// <summary>What is shown in a hole: the frame drawn last, given to the renderer each time it draws.</summary>
internal interface IHolePicture
{
    /// <summary>The frame to draw now, or null before the first. On the render thread.</summary>
    HoleFrame? Current { get; }

    /// <summary>
    /// A frame drawn over <see cref="Current"/> where it says (<see cref="HoleFrame.PlaceX"/>), by layer from 0, the
    /// last on top: a popup's, as a list or a menu the page opened; null past the last. Counted as read until
    /// <see cref="Read"/>, as <see cref="Current"/> is. On the render thread.
    /// </summary>
    HoleFrame? Over(int layer);

    /// <summary>
    /// The renderer presented a frame that showed <paramref name="frame"/>: the drawer may draw its next. On the
    /// render thread.
    /// </summary>
    void Shown(HoleFrame frame);

    /// <summary>The GPU finished the last frame that read <paramref name="frame"/>. On the render thread.</summary>
    void Read(HoleFrame frame);
}

/// <summary>
/// The pictures shown in holes, by window and hole: a web view puts its own where its element is, and the window's
/// renderer draws it there. Made by the first, so an app that never shows one keeps none of it.
/// </summary>
internal static class HolePictures
{
    private static readonly Lock Lock = new();
    private static readonly Dictionary<(nint Window, int Hole), IHolePicture> Shown = [];

    /// <summary>
    /// Shows <paramref name="picture"/> in hole <paramref name="hole"/> of a window, or nothing for null.
    /// </summary>
    public static void Show(nint window, int hole, IHolePicture? picture)
    {
        lock (Lock)
        {
            if (picture == null)
            {
                Shown.Remove((window, hole));
            }
            else
            {
                Shown[(window, hole)] = picture;
            }
        }
    }

    /// <summary>What hole <paramref name="hole"/> of a window shows, or null.</summary>
    public static IHolePicture? At(nint window, int hole)
    {
        lock (Lock)
        {
            return Shown.GetValueOrDefault((window, hole));
        }
    }
}
