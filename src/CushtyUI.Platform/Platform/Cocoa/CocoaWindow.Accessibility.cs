using System.Runtime.InteropServices;

namespace CushtyUI.Platform.Cocoa;

/// <summary>
/// What answers VoiceOver for a window: the app's elements, as NSAccessibility elements under the window's view.
/// Called on the main thread as AppKit asks; each object returned is one AppKit may keep (retained by the answerer).
/// </summary>
internal interface ICocoaAccessibility
{
    /// <summary>The window's top elements, an NSArray, or 0 for none.</summary>
    nint Children(CocoaWindow window);

    /// <summary>The element with the keyboard focus in the window, or 0 for none.</summary>
    nint Focused(CocoaWindow window);

    /// <summary>The deepest element at a point in the view (points from its top-left), or 0 for none.</summary>
    nint HitTest(CocoaWindow window, double x, double y);

    /// <summary>What the window's content is called: its title.</summary>
    string Label(CocoaWindow window);
}

// The view is the window's content for VoiceOver: a group named as the window, whose children are the app's elements.
internal sealed unsafe partial class CocoaWindow
{
    /// <summary>What answers VoiceOver for every window; null where nothing does (the view is then empty).</summary>
    internal static ICocoaAccessibility? Accessibility { get; set; }

    /// <summary>The window's content view, CushtyUI's own NSView.</summary>
    internal nint View => _view;

    /// <summary>The NSWindow.</summary>
    internal nint Handle => _window;

    /// <summary>
    /// A rectangle in the view (points from its top-left) on the screen, as AppKit counts it: from the bottom-left
    /// of the main screen, y up.
    /// </summary>
    internal NSRect ToScreen(double x, double y, double width, double height)
    {
        var inView = new NSRect(x, y, width, height);
        NSRect inWindow = Objc.SendRect(_view, Objc.Sel("convertRect:toView:"), inView, 0);
        return Objc.SendRect(_window, Objc.Sel("convertRectToScreen:"), inWindow);
    }

    /// <summary>A point on the screen, as AppKit counts it, in the view: points from its top-left.</summary>
    internal (double X, double Y) FromScreen(double x, double y)
    {
        var onScreen = new NSRect(x, y, 0, 0);
        NSRect inWindow = Objc.SendRect(_window, Objc.Sel("convertRectFromScreen:"), onScreen);
        NSPoint inView = Objc.SendPoint(
            _view, Sels.ConvertPointFromView, new NSPoint(inWindow.X, inWindow.Y), 0);
        return (inView.X, inView.Y);
    }

    private static void AddAccessibility(nint type)
    {
        Objc.AddMethod(type, "isAccessibilityElement", (delegate* unmanaged<nint, nint, byte>)&Yes, "c@:");
        Objc.AddMethod(type, "accessibilityRole", (delegate* unmanaged<nint, nint, nint>)&ViewRole, "@@:");
        Objc.AddMethod(type, "accessibilityLabel", (delegate* unmanaged<nint, nint, nint>)&ViewLabel, "@@:");
        Objc.AddMethod(type, "accessibilityChildren", (delegate* unmanaged<nint, nint, nint>)&ViewChildren, "@@:");
        Objc.AddMethod(
            type, "accessibilityFocusedUIElement", (delegate* unmanaged<nint, nint, nint>)&ViewFocused, "@@:");
        Objc.AddMethod(
            type, "accessibilityHitTest:", (delegate* unmanaged<nint, nint, NSPoint, nint>)&ViewHitTest,
            "@@:{CGPoint=dd}");
    }

    [UnmanagedCallersOnly]
    private static nint ViewRole(nint self, nint selector) => Objc.String("AXGroup");

    [UnmanagedCallersOnly]
    private static nint ViewLabel(nint self, nint selector)
    {
        if (ViewOf(self) is not { } window || Accessibility is not { } answerer)
        {
            return 0;
        }

        return Objc.String(answerer.Label(window));
    }

    [UnmanagedCallersOnly]
    private static nint ViewChildren(nint self, nint selector)
    {
        if (ViewOf(self) is not { } window || Accessibility is not { } answerer)
        {
            return 0;
        }

        return answerer.Children(window);
    }

    [UnmanagedCallersOnly]
    private static nint ViewFocused(nint self, nint selector)
    {
        if (ViewOf(self) is not { } window || Accessibility is not { } answerer)
        {
            return self;
        }

        nint focused = answerer.Focused(window);
        return focused != 0 ? focused : self;
    }

    [UnmanagedCallersOnly]
    private static nint ViewHitTest(nint self, nint selector, NSPoint point)
    {
        if (ViewOf(self) is not { } window || Accessibility is not { } answerer)
        {
            return self;
        }

        (double x, double y) = window.FromScreen(point.X, point.Y);
        nint hit = answerer.HitTest(window, x, y);
        return hit != 0 ? hit : self;
    }
}
