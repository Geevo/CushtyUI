namespace CushtyUI.Rendering;

/// <summary>
/// The size to make the textures that follow a window's size: what glass blurs, and the layers faded groups are drawn
/// into.
/// </summary>
/// <remarks>
/// The graphics driver holds on to a texture for seconds after it's let go of. Dragging a window's edge used to make a
/// new set every 128 px, each as big as the window, so the old ones piled up and memory rose by hundreds of MB. So
/// while the size is changing few are made: each is half as large again as the last, and none is made smaller. Once
/// the size has settled they're made to fit, by the frame the compositor asks for then.
/// </remarks>
internal sealed class WindowRoom
{
    private const uint Step = 128;
    private const uint Kept = 256;

    /// <summary>How long a window keeps one size, in milliseconds, before it's no longer being resized.</summary>
    public const long SettledAfter = 500;

    private uint _width, _height;
    private long _changedAt = -SettledAfter;
    private bool _changing;

    /// <summary>
    /// Takes the window's size at each frame drawn. Two changes close together are a resize under way; one alone, as
    /// when it's maximized, isn't.
    /// </summary>
    public void Follow(uint width, uint height, long milliseconds)
    {
        bool lately = milliseconds - _changedAt < SettledAfter;
        if (width == _width && height == _height)
        {
            _changing &= lately;
            return;
        }

        _changing = lately;
        _changedAt = milliseconds;
        _width = width;
        _height = height;
    }

    /// <summary>
    /// The length of a side for a window that needs <paramref name="needed"/>: the one it has,
    /// <paramref name="allocated"/>, while that holds the window with less than 256 to spare or the window is being
    /// resized, else the window's in steps of 128.
    /// </summary>
    public uint For(uint allocated, uint needed, uint limit)
    {
        if (needed <= allocated && (_changing || allocated - needed < Kept))
        {
            return allocated;
        }

        uint wanted = _changing && allocated > 0 ? Math.Max(needed, allocated + (allocated / 2)) : needed;
        uint roomy = (wanted + Step - 1) / Step * Step;
        return Math.Max(needed, Math.Min(roomy, limit));
    }
}
