using GpuCs.Platform;

namespace GpuCs.UI;

/// <summary>
/// What a window does for the native views its pages show (web pages): which elements show one, where each goes after
/// layout and scrolling, and the keyboard going in and out. Made by the first element to show one, so an app that
/// never does keeps none of it: every call to it is through these, on a type it never makes.
/// </summary>
internal abstract class NativeViewWork<TMsg>
    where TMsg : struct
{
    /// <summary>Whether any element shows a native view, as of the last update, or one is still placed.</summary>
    public abstract bool HasViews { get; }

    public abstract void UseTree(ElementTree<TMsg> tree);

    /// <summary>A render pass begins: the views of the one before are let go.</summary>
    public abstract void BeginPass();

    /// <summary>The render's <paramref name="item"/> shows <paramref name="view"/>.</summary>
    public abstract void Describe(int item, INativeView view, TMsg changed, bool hasChanged);

    /// <summary>An update of the tree begins.</summary>
    public abstract void BeginUpdate();

    /// <summary>The render's <paramref name="item"/> is the tree's node <paramref name="index"/>.</summary>
    public abstract void Note(int item, int index);

    /// <summary>
    /// Places each native view where its element is now, its scrollers as last presented, and hides those whose
    /// element went, all of them while <paramref name="window"/> is minimized; then the keyboard to the one the focus
    /// is on.
    /// </summary>
    public abstract void Place(UiContext window);

    /// <summary>The window changed: each native view placed hears it if it moved on the screen.</summary>
    public abstract void WindowChanged(WindowChanges changes);

    /// <summary>Hands the keyboard to the native view the focus is on, or takes it back from the one it left.</summary>
    public abstract void SyncFocus();

    /// <summary>
    /// Takes what each view has to say: the focus going into one or leaving it at an end, and the messages owed for
    /// what changed in them. True if the page should render again.
    /// </summary>
    public abstract bool TakeNews(double now);
}
