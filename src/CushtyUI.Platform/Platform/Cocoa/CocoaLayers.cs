using CushtyUI.Graphics;
using CushtyUI.Scene;

namespace CushtyUI.Platform.Cocoa;

/// <summary>
/// A window's layers in Core Animation: the window's own CAMetalLayer under the views (web pages), the views, and a
/// second CAMetalLayer over them in a view of its own that takes no clicks, where the renderer draws what comes after
/// the first view. Made on the main thread by the first view; the views are placed there too, and the renderer's
/// thread only draws into the layer over them.
/// </summary>
[System.Runtime.Versioning.SupportedOSPlatform("macos")]
internal sealed unsafe class CocoaLayers : WindowLayers
{
    private static nint s_overClass;

    private readonly CocoaWindow _window;
    private readonly nint _overLayer;
    private readonly Lock _letGo = new(); // the last page goes on the main thread, the renderer attaches on its own
    private nint _over; // the view over the pages, backed by the layer drawn into; 0 once the last page went
    private int _views;

    private CocoaLayers(CocoaWindow window) : base(window.Layer)
    {
        _window = window;
        nint view = window.View;
        NSRect bounds = Objc.SendRect(view, Sels.Bounds);
        _over = Objc.Send(Objc.Send(OverClass(), Sels.Alloc), Objc.Sel("initWithFrame:"), bounds);
        Objc.Call(_over, Objc.Sel("setWantsLayer:"), 1);
        const nint WidthAndHeight = 2 | 16; // NSViewWidthSizable | NSViewHeightSizable
        Objc.Call(_over, Objc.Sel("setAutoresizingMask:"), WidthAndHeight);
        _overLayer = Objc.Send(_over, Objc.Sel("layer"));
        nint topLeft = Objc.Constant(Objc.QuartzCore, "kCAGravityTopLeft");
        if (topLeft != 0)
        {
            Objc.Call(_overLayer, Objc.Sel("setContentsGravity:"), topLeft);
        }

        Objc.Call(_overLayer, Objc.Sel("setOpaque:"), 0);
        Scaled(window.Scale);
        const nint Above = 1; // NSWindowAbove
        Objc.Call(view, Objc.Sel("addSubview:positioned:relativeTo:"), _over, Above, 0);
        Graphics.Metal.MetalRenderer.DrawIntoLayers();
    }

    /// <summary>The window's layers, made the first time.</summary>
    public static CocoaLayers For(CocoaWindow window) => window.Layers ??= new CocoaLayers(window);

    /// <summary>The layer over the pages, which the renderer draws into while there is one.</summary>
    public nint OverLayer => _overLayer;

    /// <summary>The view the pages go under: each page's view is added below it.</summary>
    public nint Over => _over;

    /// <summary>
    /// A page is shown in the window: the renderer draws into the layers from its next frame with one.
    /// </summary>
    public void AddView()
    {
        if (_views++ == 0)
        {
            Open();
        }
    }

    /// <summary>
    /// A page went: with the last, the window is drawn into its own layer alone again, and these go. Hidden, the layer
    /// over the pages would keep its drawables, each of the window's size; the next page makes new ones.
    /// </summary>
    public void RemoveView()
    {
        if (--_views > 0)
        {
            return;
        }

        Close();
        _window.Layers = null;
        Objc.Call(_over, Objc.Sel("removeFromSuperview"));
        lock (_letGo)
        {
            Objc.Release(ref _over);
        }
    }

    /// <summary>The window moved to a screen of another scale.</summary>
    public void Scaled(float scale) => Objc.Call(_overLayer, Objc.Sel("setContentsScale:"), (double)scale);

    /// <summary>
    /// The layer over the views, for the renderer to set up and draw into, its own until it detaches; the window's
    /// stays under.
    /// </summary>
    public override bool Attach(
        nint factory, nint device, uint width, uint height, int format, uint flags, out nint under, out nint over)
    {
        under = 0;
        lock (_letGo)
        {
            over = _over == 0 ? 0 : Objc.Retain(_overLayer);
        }

        return over != 0;
    }

    public override void Detach()
    {
        nint layer = _overLayer;
        Objc.Release(ref layer);
    }

    // The pages are placed on the main thread as their elements are laid out.
    public override void Show(
        ReadOnlySpan<HolePrimitive> holes, ReadOnlySpan<TransformPrimitive> transforms, float scale, float origin)
    {
    }

    // A view of the layer over the pages: flipped as the window's view is, and never hit, so clicks reach the page
    // under it or the window's view.
    private static nint OverClass()
    {
        if (s_overClass != 0)
        {
            return s_overClass;
        }

        nint type = Objc.NewClass("NSView", "CushtyOverPages");
        Objc.AddMethod(type, "makeBackingLayer", (delegate* unmanaged<nint, nint, nint>)&MakeBackingLayer, "@@:");
        Objc.AddMethod(type, "isFlipped", (delegate* unmanaged<nint, nint, byte>)&Yes, "c@:");
        Objc.AddMethod(type, "hitTest:", (delegate* unmanaged<nint, nint, NSPoint, nint>)&NoHit, "@@:{CGPoint=dd}");
        Objc.Register(type);
        return s_overClass = type;
    }

    [System.Runtime.InteropServices.UnmanagedCallersOnly]
    private static nint MakeBackingLayer(nint self, nint selector) =>
        Objc.Send(Objc.Class("CAMetalLayer"), Objc.Sel("layer")); // the view retains it

    [System.Runtime.InteropServices.UnmanagedCallersOnly]
    private static byte Yes(nint self, nint selector) => 1;

    [System.Runtime.InteropServices.UnmanagedCallersOnly]
    private static nint NoHit(nint self, nint selector, NSPoint point) => 0;
}
