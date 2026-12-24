namespace CushtyUI.Platform.Sdl3;

/// <summary>
/// The bounds a window restores to, kept from its moves and resizes while it is neither maximized, minimized nor full
/// screen. A maximize doesn't always say so first: on X11 the move and resize to the maximized bounds can come before
/// the window's state does, while it still reads as restored. So the last bounds stay pending a moment, and the window
/// leaving its restored state that soon after them drops them, as no one moves or resizes a window by hand and
/// maximizes it within a quarter of a second.
/// </summary>
internal sealed class RestoredBoundsTracker(WindowBounds opened)
{
    /// <summary>How long bounds stay pending, in nanoseconds of SDL's event clock.</summary>
    private const ulong PendingNs = 250_000_000;

    private WindowBounds _settled = opened;
    private WindowBounds _pending;
    private ulong _pendingAt;
    private bool _hasPending;

    /// <summary>
    /// The window's bounds after a move or a resize at <paramref name="timeNs"/>, while it reads as restored.
    /// </summary>
    public void Record(WindowBounds bounds, ulong timeNs)
    {
        if (_hasPending && timeNs - _pendingAt >= PendingNs)
        {
            _settled = _pending;
        }

        _pending = bounds;
        _pendingAt = timeNs;
        _hasPending = true;
    }

    /// <summary>The window was maximized, minimized or made full screen at <paramref name="timeNs"/>.</summary>
    public void LeftRestored(ulong timeNs)
    {
        if (_hasPending && timeNs - _pendingAt >= PendingNs)
        {
            _settled = _pending;
        }

        _hasPending = false;
    }

    /// <summary>The bounds it goes back to when it is restored.</summary>
    public WindowBounds Restored => _settled;
}
