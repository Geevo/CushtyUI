using GpuCs.Platform;

namespace GpuCs.UI;

// Windows of the system's own drawn in an element's place (a web page): which elements show one this pass.
public sealed partial class Ui<TMsg>
{
    private (int Item, INativeView View, TMsg Changed, bool HasChanged)[] _nativeViews = [];

    /// <summary>The elements described this pass that show a native view, in <see cref="NativeViewAt"/>.</summary>
    internal int NativeViewCount { get; private set; }

    /// <summary>
    /// The window's web views, made over it by the system's engine; null where there are none (headless, the web
    /// host). Set by the host before each pass.
    /// </summary>
    public IWebViewHost? WebViews { get; internal set; }

    /// <summary>
    /// Shows <paramref name="view"/> in <paramref name="element"/>'s place, placed after layout and moved by its
    /// scrollers, cut where popups are drawn over it, and given the keyboard when the element has the focus. What
    /// happens in the view renders the page again and delivers <paramref name="changed"/> when given.
    /// </summary>
    public void NativeView(Element<TMsg> element, INativeView view, TMsg? changed = null)
    {
        ArgumentNullException.ThrowIfNull(view);
        if (NativeViewCount == _nativeViews.Length)
        {
            Array.Resize(ref _nativeViews, Math.Max(2, NativeViewCount * 2));
        }

        _nativeViews[NativeViewCount++] = (element.Index, view, changed.GetValueOrDefault(), changed.HasValue);
    }

    /// <summary>The <paramref name="slot"/>th native view described this pass.</summary>
    internal (int Item, INativeView View, TMsg Changed, bool HasChanged) NativeViewAt(int slot) =>
        _nativeViews[slot];

    // A pass begins with none, the views of the one before let go.
    private void ResetNativeViews()
    {
        if (NativeViewCount > 0)
        {
            Array.Clear(_nativeViews, 0, NativeViewCount);
            NativeViewCount = 0;
        }
    }
}
