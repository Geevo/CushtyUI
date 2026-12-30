using System.Runtime.InteropServices;
using System.Text;

namespace CushtyUI.Platform.Cocoa;

/// <summary>A point in AppKit's coordinates (CGPoint): points, y up unless the view is flipped.</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct NSPoint(double x, double y)
{
    public double X = x, Y = y;
}

/// <summary>A size in points (CGSize).</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct NSSize(double width, double height)
{
    public double Width = width, Height = height;
}

/// <summary>A rectangle in points (CGRect): its origin and size.</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct NSRect(double x, double y, double width, double height)
{
    public double X = x, Y = y, Width = width, Height = height;
}

/// <summary>A run of characters (NSRange): where it starts and how many, UTF-16.</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct NSRange(nuint location, nuint length)
{
    public nuint Location = location, Length = length;

    /// <summary>NSNotFound, for a range that isn't there.</summary>
    public static readonly nuint NotFound = (nuint)nint.MaxValue;
}

/// <summary>
/// AppKit through the Objective-C runtime: each call a message sent with objc_msgSend, cast to the method's own
/// signature, and the classes CushtyUI needs (its view, window, delegates) registered at run time with methods of C#.
/// Only the system's own libraries: libobjc, Foundation, AppKit, QuartzCore and CoreFoundation.
/// </summary>
internal static unsafe class Objc
{
    private static nint s_send, s_sendLarge, s_sendSuper;
    private static delegate* unmanaged<byte*, nint> s_selector;
    private static delegate* unmanaged<byte*, nint> s_class;
    private static delegate* unmanaged<byte*, nint> s_protocol;
    private static delegate* unmanaged<nint, byte*, nint, nint> s_allocateClass;
    private static delegate* unmanaged<nint, void> s_registerClass;
    private static delegate* unmanaged<nint, nint, nint, byte*, byte> s_addMethod;
    private static delegate* unmanaged<nint, nint, byte> s_addProtocol;
    private static delegate* unmanaged<nint> s_poolPush;
    private static delegate* unmanaged<nint, void> s_poolPop;
    private static bool s_loaded;

    /// <summary>AppKit's library, where its constants (NSPasteboardType...) are found.</summary>
    public static nint AppKit { get; private set; }

    /// <summary>QuartzCore's, for CAMetalLayer and its constants.</summary>
    public static nint QuartzCore { get; private set; }

    /// <summary>Opens the runtime and AppKit, once; false where this isn't a Mac.</summary>
    public static bool Load()
    {
        if (s_loaded)
        {
            return true;
        }

        if (!NativeLibrary.TryLoad("/usr/lib/libobjc.A.dylib", out nint objc))
        {
            return false;
        }

        _ = NativeLibrary.Load("/System/Library/Frameworks/Foundation.framework/Foundation");
        AppKit = NativeLibrary.Load("/System/Library/Frameworks/AppKit.framework/AppKit");
        QuartzCore = NativeLibrary.Load("/System/Library/Frameworks/QuartzCore.framework/QuartzCore");
        s_send = NativeLibrary.GetExport(objc, "objc_msgSend");
        s_sendSuper = NativeLibrary.GetExport(objc, "objc_msgSendSuper");
        // On x86-64 a struct of more than 16 bytes comes back through objc_msgSend_stret; arm64 has one entry.
        s_sendLarge = RuntimeInformation.ProcessArchitecture == Architecture.X64
            ? NativeLibrary.GetExport(objc, "objc_msgSend_stret")
            : s_send;
        s_selector = (delegate* unmanaged<byte*, nint>)NativeLibrary.GetExport(objc, "sel_registerName");
        s_class = (delegate* unmanaged<byte*, nint>)NativeLibrary.GetExport(objc, "objc_getClass");
        s_protocol = (delegate* unmanaged<byte*, nint>)NativeLibrary.GetExport(objc, "objc_getProtocol");
        s_allocateClass = (delegate* unmanaged<nint, byte*, nint, nint>)NativeLibrary.GetExport(
            objc, "objc_allocateClassPair");
        s_registerClass = (delegate* unmanaged<nint, void>)NativeLibrary.GetExport(objc, "objc_registerClassPair");
        s_addMethod = (delegate* unmanaged<nint, nint, nint, byte*, byte>)NativeLibrary.GetExport(
            objc, "class_addMethod");
        s_addProtocol = (delegate* unmanaged<nint, nint, byte>)NativeLibrary.GetExport(objc, "class_addProtocol");
        s_poolPush = (delegate* unmanaged<nint>)NativeLibrary.GetExport(objc, "objc_autoreleasePoolPush");
        s_poolPop = (delegate* unmanaged<nint, void>)NativeLibrary.GetExport(objc, "objc_autoreleasePoolPop");
        s_loaded = true;
        return true;
    }

    public static nint Sel(string name)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(name + "\0");
        fixed (byte* text = bytes)
        {
            return s_selector(text);
        }
    }

    public static nint Class(string name)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(name + "\0");
        fixed (byte* text = bytes)
        {
            return s_class(text);
        }
    }

    /// <summary>A constant AppKit or QuartzCore exports, an object such as an NSString, or 0.</summary>
    public static nint Constant(nint library, string name) =>
        NativeLibrary.TryGetExport(library, name, out nint address) ? *(nint*)address : 0;

    /// <summary>Starts a class of CushtyUI's own under <paramref name="superclass"/>; add its methods, then register.
    /// </summary>
    public static nint NewClass(string superclass, string name)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(name + "\0");
        fixed (byte* text = bytes)
        {
            return s_allocateClass(Class(superclass), text, 0);
        }
    }

    public static void AddMethod(nint type, string selector, void* method, string types)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(types + "\0");
        fixed (byte* text = bytes)
        {
            s_addMethod(type, Sel(selector), (nint)method, text);
        }
    }

    public static void AddProtocol(nint type, string protocol)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(protocol + "\0");
        fixed (byte* text = bytes)
        {
            nint found = s_protocol(text);
            if (found != 0)
            {
                s_addProtocol(type, found);
            }
        }
    }

    public static void Register(nint type) => s_registerClass(type);

    public static nint PoolPush() => s_poolPush();

    /// <summary>objc_msgSend, for a signature no overload here has: cast it to the method's own.</summary>
    public static nint SendAddress => s_send;

    public static void PoolPop(nint pool) => s_poolPop(pool);

    // objc_msgSendSuper: the message to a class of CushtyUI's own, answered by its superclass's method (objc_super is
    // the receiver and the class to start looking in).
    public static nint SendSuper(nint target, nint superclass, nint selector)
    {
        nint* receiver = stackalloc nint[] { target, superclass };
        return ((delegate* unmanaged<nint*, nint, nint>)s_sendSuper)(receiver, selector);
    }

    public static void CallSuper(nint target, nint superclass, nint selector, nint first, nint second)
    {
        nint* receiver = stackalloc nint[] { target, superclass };
        ((delegate* unmanaged<nint*, nint, nint, nint, void>)s_sendSuper)(receiver, selector, first, second);
    }

    public static nint SendSuper(nint target, nint superclass, nint selector, NSPoint point)
    {
        nint* receiver = stackalloc nint[] { target, superclass };
        return ((delegate* unmanaged<nint*, nint, NSPoint, nint>)s_sendSuper)(receiver, selector, point);
    }

    // ---- Messages, by signature: Send for those that answer, Call for those that don't

    public static nint Send(nint target, nint selector) =>
        ((delegate* unmanaged<nint, nint, nint>)s_send)(target, selector);

    public static nint Send(nint target, nint selector, nint first) =>
        ((delegate* unmanaged<nint, nint, nint, nint>)s_send)(target, selector, first);

    public static nint Send(nint target, nint selector, nint first, nint second) =>
        ((delegate* unmanaged<nint, nint, nint, nint, nint>)s_send)(target, selector, first, second);

    public static nint Send(nint target, nint selector, nint first, nint second, nint third) =>
        ((delegate* unmanaged<nint, nint, nint, nint, nint, nint>)s_send)(target, selector, first, second, third);

    public static nint Send(nint target, nint selector, nint first, nint second, nint third, nint fourth) =>
        ((delegate* unmanaged<nint, nint, nint, nint, nint, nint, nint>)s_send)(
            target, selector, first, second, third, fourth);

    public static void Call(nint target, nint selector) =>
        ((delegate* unmanaged<nint, nint, void>)s_send)(target, selector);

    public static void Call(nint target, nint selector, nint first) =>
        ((delegate* unmanaged<nint, nint, nint, void>)s_send)(target, selector, first);

    public static void Call(nint target, nint selector, nint first, nint second) =>
        ((delegate* unmanaged<nint, nint, nint, nint, void>)s_send)(target, selector, first, second);

    public static void Call(nint target, nint selector, nint first, nint second, nint third) =>
        ((delegate* unmanaged<nint, nint, nint, nint, nint, void>)s_send)(target, selector, first, second, third);

    public static void Call(nint target, nint selector, NSSize size) =>
        ((delegate* unmanaged<nint, nint, NSSize, void>)s_send)(target, selector, size);

    public static void Call(nint target, nint selector, NSPoint point) =>
        ((delegate* unmanaged<nint, nint, NSPoint, void>)s_send)(target, selector, point);

    public static void Call(nint target, nint selector, double value) =>
        ((delegate* unmanaged<nint, nint, double, void>)s_send)(target, selector, value);

    public static void Call(nint target, nint selector, NSRect rect, nint second) =>
        ((delegate* unmanaged<nint, nint, NSRect, nint, void>)s_send)(target, selector, rect, second);

    public static nint Send(nint target, nint selector, NSRect rect, nint first, nint second, nint third) =>
        ((delegate* unmanaged<nint, nint, NSRect, nint, nint, nint, nint>)s_send)(
            target, selector, rect, first, second, third);

    public static nint Send(nint target, nint selector, NSRect rect, nint first, nint second) =>
        ((delegate* unmanaged<nint, nint, NSRect, nint, nint, nint>)s_send)(target, selector, rect, first, second);

    public static nint Send(nint target, nint selector, NSRect rect) =>
        ((delegate* unmanaged<nint, nint, NSRect, nint>)s_send)(target, selector, rect);

    public static nint Send(nint target, nint selector, NSSize size) =>
        ((delegate* unmanaged<nint, nint, NSSize, nint>)s_send)(target, selector, size);

    public static nint Send(nint target, nint selector, double value) =>
        ((delegate* unmanaged<nint, nint, double, nint>)s_send)(target, selector, value);

    public static double SendDouble(nint target, nint selector) =>
        ((delegate* unmanaged<nint, nint, double>)s_send)(target, selector);

    public static bool SendBool(nint target, nint selector) =>
        ((delegate* unmanaged<nint, nint, byte>)s_send)(target, selector) != 0;

    public static bool SendBool(nint target, nint selector, nint first) =>
        ((delegate* unmanaged<nint, nint, nint, byte>)s_send)(target, selector, first) != 0;

    public static bool SendBool(nint target, nint selector, nint first, nint second) =>
        ((delegate* unmanaged<nint, nint, nint, nint, byte>)s_send)(target, selector, first, second) != 0;

    public static NSPoint SendPoint(nint target, nint selector) =>
        ((delegate* unmanaged<nint, nint, NSPoint>)s_send)(target, selector);

    public static NSSize SendSize(nint target, nint selector) =>
        ((delegate* unmanaged<nint, nint, NSSize>)s_send)(target, selector);

    public static NSPoint SendPoint(nint target, nint selector, NSPoint point) =>
        ((delegate* unmanaged<nint, nint, NSPoint, NSPoint>)s_send)(target, selector, point);

    public static NSPoint SendPoint(nint target, nint selector, NSPoint point, nint view) =>
        ((delegate* unmanaged<nint, nint, NSPoint, nint, NSPoint>)s_send)(target, selector, point, view);

    public static NSRect SendRect(nint target, nint selector) =>
        ((delegate* unmanaged<nint, nint, NSRect>)s_sendLarge)(target, selector);

    public static NSRect SendRect(nint target, nint selector, NSRect rect) =>
        ((delegate* unmanaged<nint, nint, NSRect, NSRect>)s_sendLarge)(target, selector, rect);

    public static NSRect SendRect(nint target, nint selector, NSRect rect, nint view) =>
        ((delegate* unmanaged<nint, nint, NSRect, nint, NSRect>)s_sendLarge)(target, selector, rect, view);

    public static NSRect SendRect(nint target, nint selector, NSRect rect, nuint style) =>
        ((delegate* unmanaged<nint, nint, NSRect, nuint, NSRect>)s_sendLarge)(target, selector, rect, style);

    // ---- Objects -----------------------------------

    public static void Release(ref nint target)
    {
        if (target != 0)
        {
            Call(target, Sels.Release);
            target = 0;
        }
    }

    public static nint Retain(nint target) => target == 0 ? 0 : Send(target, Sels.Retain);

    /// <summary>A new NSString of <paramref name="text"/>, autoreleased: inside a pool, or retained to keep.</summary>
    public static nint String(ReadOnlySpan<char> text)
    {
        nint made = Send(Class("NSString"), Sels.Alloc);
        fixed (char* characters = text)
        {
            made = Send(made, Sels.InitWithCharacters, (nint)characters, text.Length);
        }

        return Send(made, Sels.Autorelease);
    }

    /// <summary>What an NSString (or an NSAttributedString's string) says; "" for nil.</summary>
    public static string Text(nint text)
    {
        if (text == 0)
        {
            return "";
        }

        if (SendBool(text, Sels.RespondsTo, Sels.String))
        {
            text = Send(text, Sels.String);
        }

        int length = (int)Send(text, Sels.Length);
        if (length == 0)
        {
            return "";
        }

        return string.Create(length, text, static (characters, from) =>
        {
            fixed (char* into = characters)
            {
                Call(from, Sels.GetCharacters, (nint)into, new NSRange(0, (nuint)characters.Length));
            }
        });
    }

    public static void Call(nint target, nint selector, nint first, NSRange range) =>
        ((delegate* unmanaged<nint, nint, nint, NSRange, void>)s_send)(target, selector, first, range);
}

/// <summary>The selectors sent often, looked up once as AppKit is opened.</summary>
internal static class Sels
{
    public static readonly nint Alloc = Objc.Sel("alloc");
    public static readonly nint Init = Objc.Sel("init");
    public static readonly nint New = Objc.Sel("new");
    public static readonly nint Release = Objc.Sel("release");
    public static readonly nint Retain = Objc.Sel("retain");
    public static readonly nint Autorelease = Objc.Sel("autorelease");
    public static readonly nint InitWithCharacters = Objc.Sel("initWithCharacters:length:");
    public static readonly nint Length = Objc.Sel("length");
    public static readonly nint GetCharacters = Objc.Sel("getCharacters:range:");
    public static readonly nint String = Objc.Sel("string");
    public static readonly nint RespondsTo = Objc.Sel("respondsToSelector:");
    public static readonly nint Count = Objc.Sel("count");
    public static readonly nint ObjectAtIndex = Objc.Sel("objectAtIndex:");
    public static readonly nint ArrayWithObject = Objc.Sel("arrayWithObject:");
    public static readonly nint ArrayWithObjects = Objc.Sel("arrayWithObjects:count:");

    // NSEvent
    public static readonly nint Type = Objc.Sel("type");
    public static readonly nint Subtype = Objc.Sel("subtype");
    public static readonly nint ModifierFlags = Objc.Sel("modifierFlags");
    public static readonly nint LocationInWindow = Objc.Sel("locationInWindow");
    public static readonly nint ButtonNumber = Objc.Sel("buttonNumber");
    public static readonly nint ClickCount = Objc.Sel("clickCount");
    public static readonly nint KeyCode = Objc.Sel("keyCode");
    public static readonly nint Characters = Objc.Sel("characters");
    public static readonly nint CharactersByApplyingModifiers = Objc.Sel("charactersByApplyingModifiers:");
    public static readonly nint IsARepeat = Objc.Sel("isARepeat");
    public static readonly nint ScrollingDeltaX = Objc.Sel("scrollingDeltaX");
    public static readonly nint ScrollingDeltaY = Objc.Sel("scrollingDeltaY");
    public static readonly nint HasPreciseScrollingDeltas = Objc.Sel("hasPreciseScrollingDeltas");
    public static readonly nint Window = Objc.Sel("window");

    // NSApplication, NSWindow and NSView
    public static readonly nint NextEvent = Objc.Sel("nextEventMatchingMask:untilDate:inMode:dequeue:");
    public static readonly nint SendEvent = Objc.Sel("sendEvent:");
    public static readonly nint PostEvent = Objc.Sel("postEvent:atStart:");
    public static readonly nint ConvertPointFromView = Objc.Sel("convertPoint:fromView:");
    public static readonly nint Bounds = Objc.Sel("bounds");
    public static readonly nint Frame = Objc.Sel("frame");
    public static readonly nint BackingScaleFactor = Objc.Sel("backingScaleFactor");
    public static readonly nint InterpretKeyEvents = Objc.Sel("interpretKeyEvents:");
    public static readonly nint Set = Objc.Sel("set");
}
