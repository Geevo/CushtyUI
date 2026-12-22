namespace GpuCs.UI;

/// <summary>
/// What a <see cref="UiApp{TMsg}"/> has done so far, for benches and tests: its render passes, their time and
/// allocations, and the hover and tooltip work the render thread caused. Read-only to the app.
/// </summary>
public sealed class UiAppStats
{
    /// <summary>Wall time of the last render + reconcile + layout pass, in milliseconds.</summary>
    public double LastUpdateMs { get; internal set; }

    /// <summary>Managed bytes allocated on the app thread by the last render + reconcile + layout pass.</summary>
    public long LastUpdateAllocatedBytes { get; internal set; }

    /// <summary>Managed bytes allocated on the app thread by all render passes so far.</summary>
    public long RenderAllocatedBytes { get; internal set; }

    /// <summary>
    /// Of <see cref="RenderAllocatedBytes"/>, what the app's own <c>Render</c> allocated (the rest is the tree:
    /// reconcile, layout, commands).
    /// </summary>
    public long AppRenderAllocatedBytes { get; internal set; }

    /// <summary>The time the app's own <c>Render</c> calls have taken so far, in seconds.</summary>
    public double AppRenderSeconds { get; internal set; }

    /// <summary>Number of render passes so far (scroll frames and springs never add to it).</summary>
    public int RenderCount { get; internal set; }

    /// <summary>
    /// How many times the window was laid out at another size without rendering, as nothing it showed went by its size.
    /// </summary>
    public int LayoutsAlone { get; internal set; }

    /// <summary>Hover re-hit-tests caused by render-thread scrolling (no re-render involved).</summary>
    public int HoverRefreshes { get; internal set; }

    /// <summary>Hover refreshes that moved the hover to a different element.</summary>
    public int HoverChangesFromScroll { get; internal set; }

    /// <summary>
    /// Re-renders caused by a virtualised list's realised window moving (scrolling a page, resizing).
    /// </summary>
    public int WindowShifts { get; internal set; }

    /// <summary>
    /// Passes described again because a container asked <c>Below</c> was laid out across a width it answered for.
    /// </summary>
    public int WidthRequeries { get; internal set; }

    /// <summary>Visual id of the element whose tooltip is shown, or -1.</summary>
    public int TooltipShownFor { get; internal set; } = -1;
}
