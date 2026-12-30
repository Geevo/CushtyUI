using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using CushtyUI.Platform.Cocoa;

namespace CushtyUI.Tests;

/// <summary>One of AppKit's objects, watched without keeping it.</summary>
[SupportedOSPlatform("macos")]
internal sealed unsafe partial class MacObject
{
    private readonly nint _slot; // zeroed by the system as the object goes

    private MacObject(nint watched)
    {
        _slot = (nint)NativeMemory.AllocZeroed((nuint)sizeof(nint));
        InitWeak(_slot, watched);
    }

    /// <summary>Whether something still has it: "kept" or "gone".</summary>
    public string State
    {
        get
        {
            nint found = LoadWeakRetained(_slot);
            bool alive = found != 0;
            Objc.Release(ref found);
            return alive ? "kept" : "gone";
        }
    }

    /// <summary>The object at an address the app has.</summary>
    public static MacObject At(nint address) => new(address);

    /// <summary>
    /// The first view of the class in the app's first window, or what it has under <paramref name="property"/>.
    /// </summary>
    public static MacObject Of(string type, string? property = null)
    {
        nint pool = Objc.PoolPush();
        nint main = Objc.Send(Objc.Send(CocoaApp.App, Objc.Sel("windows")), Objc.Sel("firstObject"));
        nint content = Objc.Send(main, Objc.Sel("contentView"));
        nint view = Find(content, Objc.Class(type));
        nint found = view == 0 || property == null ? view : Objc.Send(view, Objc.Sel(property));
        if (found == 0)
        {
            throw new InvalidOperationException($"no {type} in the window");
        }

        var watched = new MacObject(found);
        Objc.PoolPop(pool);
        return watched;
    }

    /// <summary>Has the app asked to quit in so many seconds, from the run loop, as the Dock's menu asks.</summary>
    public static void AskToQuit(double after)
    {
        var perform = (delegate* unmanaged<nint, nint, nint, nint, double, void>)Objc.SendAddress;
        perform(CocoaApp.App, Objc.Sel("performSelector:withObject:afterDelay:"), Objc.Sel("terminate:"), 0, after);
    }

    /// <summary>Tells the app's first window that it's on another screen, in AppKit's own notification.</summary>
    public static void TellScreenChanged()
    {
        nint pool = Objc.PoolPush();
        nint main = Objc.Send(Objc.Send(CocoaApp.App, Objc.Sel("windows")), Objc.Sel("firstObject"));
        nint center = Objc.Send(Objc.Class("NSNotificationCenter"), Objc.Sel("defaultCenter"));
        nint name = Objc.String("NSWindowDidChangeScreenNotification");
        Objc.Call(center, Objc.Sel("postNotificationName:object:"), name, main);
        Objc.PoolPop(pool);
    }

    private static nint Find(nint view, nint type)
    {
        if (Objc.Send(view, Objc.Sel("class")) == type)
        {
            return view;
        }

        nint children = Objc.Send(view, Objc.Sel("subviews"));
        nint count = Objc.Send(children, Sels.Count);
        for (nint i = 0; i < count; i++)
        {
            nint found = Find(Objc.Send(children, Sels.ObjectAtIndex, i), type);
            if (found != 0)
            {
                return found;
            }
        }

        return 0;
    }

    [LibraryImport("/usr/lib/libobjc.A.dylib", EntryPoint = "objc_initWeak")]
    private static partial nint InitWeak(nint slot, nint target);

    [LibraryImport("/usr/lib/libobjc.A.dylib", EntryPoint = "objc_loadWeakRetained")]
    private static partial nint LoadWeakRetained(nint slot);
}
