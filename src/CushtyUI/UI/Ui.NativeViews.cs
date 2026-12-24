using CushtyUI.Platform;

namespace CushtyUI;

// Windows of the system's own drawn in an element's place (a web page): which elements show one this pass.
public sealed partial class Ui<TMsg>
{
    /// <summary>What the tree does for the native views, made by the first; null in an app that shows none.</summary>
    internal NativeViewWork<TMsg>? NativeViewWork { get; private set; }

    /// <summary>
    /// The window's web views, made over it by the system's engine as the first is asked for; null where there are
    /// none (headless, the web host, a view described for a <see cref="SearchIndex"/>).
    /// </summary>
    public IWebViewHost? WebViews
    {
        get
        {
            if (Offscreen || CommandScope.Context is not { } window)
            {
                return null;
            }

            return window.WebViews ?? window.WindowControls?.WebViews;
        }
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
        element.Control(NativeViewWork.ControlOf(view, changed.HasValue), changed.GetValueOrDefault());
    }
}
