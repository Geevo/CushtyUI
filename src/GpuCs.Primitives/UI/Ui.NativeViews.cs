using GpuCs.Platform;

namespace GpuCs.UI;

// Windows of the system's own drawn in an element's place (a web page): which elements show one this pass.
public sealed partial class Ui<TMsg>
{
    /// <summary>What the tree does for the native views, made by the first; null in an app that shows none.</summary>
    internal NativeViewWork<TMsg>? NativeViewWork { get; private set; }

    private IWebViewHost? _webViews;

    /// <summary>The window the page is in, whose web views <see cref="WebViews"/> are; set before each pass.</summary>
    internal IWindowControls? WindowControls { get; set; }

    /// <summary>
    /// The window's web views, made over it by the system's engine as the first is asked for; null where there are
    /// none (headless, the web host).
    /// </summary>
    public IWebViewHost? WebViews
    {
        get => _webViews ?? WindowControls?.WebViews;
        internal set => _webViews = value;
    }

    /// <summary>
    /// Shows <paramref name="view"/> in <paramref name="element"/>'s place, placed after layout and moved by its
    /// scrollers, cut where popups are drawn over it, and given the keyboard when the element has the focus. What
    /// happens in the view renders the page again and delivers <paramref name="changed"/> when given.
    /// </summary>
    public void NativeView(Element<TMsg> element, INativeView view, TMsg? changed = null)
    {
        ArgumentNullException.ThrowIfNull(view);
        NativeViewWork ??= ElementTree<TMsg>.MakeNativeViewWork();
        NativeViewWork.Describe(element.Index, view, changed.GetValueOrDefault(), changed.HasValue);
    }
}
