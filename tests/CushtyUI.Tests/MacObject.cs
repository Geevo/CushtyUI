using System.Globalization;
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

    /// <summary>
    /// Asks another process to quit as macOS does when the user logs out, by an Apple event that says why, and waits
    /// for its answer: the error number in it, 0 for none, -1 for no answer.
    /// </summary>
    public static int AskToLogOut(string processId)
    {
        const nint Core = 0x61657674, Quit = 0x71756974; // kCoreEventClass, kAEQuitApplication: 'aevt', 'quit'
        const nint Why = 0x7768793F, ReallyLogOut = 0x726C676F; // kAEQuitReason, kAEReallyLogOut: 'why?', 'rlgo'
        const nint ErrorNumber = 0x6572726E; // keyErrorNumber, 'errn'
        const nint WaitForReply = 3;
        Objc.Load();
        nint pool = Objc.PoolPush();
        nint descriptors = Objc.Class("NSAppleEventDescriptor");
        int process = int.Parse(processId, CultureInfo.InvariantCulture);
        nint target = Objc.Send(descriptors, Objc.Sel("descriptorWithProcessIdentifier:"), process);
        var make = (delegate* unmanaged<nint, nint, nint, nint, nint, short, int, nint>)Objc.SendAddress;
        nint ask = make(
            descriptors,
            Objc.Sel("appleEventWithEventClass:eventID:targetDescriptor:returnID:transactionID:"),
            Core, Quit, target, -1, 0);
        nint why = Objc.Send(descriptors, Objc.Sel("descriptorWithTypeCode:"), ReallyLogOut);
        Objc.Call(ask, Objc.Sel("setAttributeDescriptor:forKeyword:"), why, Why);
        var send = (delegate* unmanaged<nint, nint, nint, double, nint, nint>)Objc.SendAddress;
        nint reply = send(ask, Objc.Sel("sendEventWithOptions:timeout:error:"), WaitForReply, 10, 0);
        nint error = Objc.Send(reply, Objc.Sel("paramDescriptorForKeyword:"), ErrorNumber);
        int answer = reply == 0 ? -1 : (int)Objc.Send(error, Objc.Sel("int32Value"));
        Objc.PoolPop(pool);
        return answer;
    }

    /// <summary>Has the app asked to quit in so many seconds, from the run loop, as the Dock's menu asks.</summary>
    public static void AskToQuit(double after)
    {
        var perform = (delegate* unmanaged<nint, nint, nint, nint, double, void>)Objc.SendAddress;
        perform(CocoaApp.App, Objc.Sel("performSelector:withObject:afterDelay:"), Objc.Sel("terminate:"), 0, after);
    }

    /// <summary>Cancels the file dialog that is up in so many seconds, from the loop it runs.</summary>
    public static void CancelDialog(double after)
    {
        nint pool = Objc.PoolPush();
        nint modes = Objc.Send(
            Objc.Class("NSArray"), Sels.ArrayWithObject, Objc.String("NSModalPanelRunLoopMode"));
        var perform = (delegate* unmanaged<nint, nint, nint, nint, double, nint, void>)Objc.SendAddress;
        perform(CocoaApp.App, Objc.Sel("performSelector:withObject:afterDelay:inModes:"), Objc.Sel("abortModal"), 0,
            after, modes);
        Objc.PoolPop(pool);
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

    /// <summary>The titles in the menu bar, then the last item of the app's own menu.</summary>
    public static string Menus()
    {
        nint pool = Objc.PoolPush();
        nint title = Objc.Sel("title");
        nint bar = Objc.Send(Objc.Send(CocoaApp.App, Objc.Sel("mainMenu")), Objc.Sel("itemArray"));
        List<string> titles = [];
        for (nint i = 0; i < Objc.Send(bar, Sels.Count); i++)
        {
            titles.Add(Objc.Text(Objc.Send(Objc.Send(bar, Sels.ObjectAtIndex, i), title)));
        }

        nint first = Objc.Send(Objc.Send(bar, Sels.ObjectAtIndex, 0), Objc.Sel("submenu"));
        nint last = Objc.Send(Objc.Send(first, Objc.Sel("itemArray")), Objc.Sel("lastObject"));
        titles.Add(Objc.Text(Objc.Send(last, title)));
        Objc.PoolPop(pool);
        return string.Join(", ", titles);
    }

    /// <summary>
    /// Tells the app that the screen was locked or unlocked. On a build machine it's told as macOS tells it, by a
    /// notification every app on the Mac hears; on a person's Mac that would lock their password manager too, so there
    /// only the app's own delegate is told.
    /// </summary>
    public static void TellLocked(bool locked)
    {
        nint pool = Objc.PoolPush();
        if (Environment.GetEnvironmentVariable("CI") == "true")
        {
            nint center = Objc.Send(Objc.Class("NSDistributedNotificationCenter"), Objc.Sel("defaultCenter"));
            nint name = Objc.String(locked ? "com.apple.screenIsLocked" : "com.apple.screenIsUnlocked");
            var post = (delegate* unmanaged<nint, nint, nint, nint, nint, byte, void>)Objc.SendAddress;
            post(center, Objc.Sel("postNotificationName:object:userInfo:deliverImmediately:"), name, 0, 0, 1);
        }
        else
        {
            nint app = Objc.Send(CocoaApp.App, Objc.Sel("delegate"));
            Objc.Call(app, Objc.Sel(locked ? "screenLocked:" : "screenUnlocked:"), 0);
        }

        Objc.PoolPop(pool);
    }

    /// <summary>Hands the app a link, as AppKit does with one of a scheme the app's bundle names.</summary>
    public static void OpenLink(string address)
    {
        nint pool = Objc.PoolPush();
        nint url = Objc.Send(Objc.Class("NSURL"), Objc.Sel("URLWithString:"), Objc.String(address));
        nint urls = Objc.Send(Objc.Class("NSArray"), Sels.ArrayWithObject, url);
        nint app = Objc.Send(CocoaApp.App, Objc.Sel("delegate"));
        Objc.Call(app, Objc.Sel("application:openURLs:"), CocoaApp.App, urls);
        Objc.PoolPop(pool);
    }

    /// <summary>Tells the app its Dock icon was clicked, as AppKit does.</summary>
    public static void ClickDockIcon()
    {
        nint pool = Objc.PoolPush();
        nint app = Objc.Send(CocoaApp.App, Objc.Sel("delegate"));
        var reopen = (delegate* unmanaged<nint, nint, nint, byte, byte>)Objc.SendAddress;
        reopen(app, Objc.Sel("applicationShouldHandleReopen:hasVisibleWindows:"), CocoaApp.App, 0);
        Objc.PoolPop(pool);
    }

    /// <summary>Where AppKit has the window of a title: "off screen", "on screen", or "over" another.</summary>
    public static string Place(string title)
    {
        nint pool = Objc.PoolPush();
        nint windows = Objc.Send(CocoaApp.App, Objc.Sel("windows"));
        nint count = Objc.Send(windows, Sels.Count);
        string place = "none";
        for (nint i = 0; i < count; i++)
        {
            nint window = Objc.Send(windows, Sels.ObjectAtIndex, i);
            if (Objc.Text(Objc.Send(window, Objc.Sel("title"))) != title)
            {
                continue;
            }

            bool over = Objc.Send(window, Objc.Sel("parentWindow")) != 0;
            bool shown = Objc.SendBool(window, Objc.Sel("isVisible"));
            place = (shown, over) switch { (false, _) => "off screen", (_, true) => "over", _ => "on screen" };
        }

        Objc.PoolPop(pool);
        return place;
    }

    /// <summary>What the process has on the GPU: its textures, buffers and windows' drawables.</summary>
    public static long GpuBytes()
    {
        nint device = CreateDevice(); // one object for the whole process
        long bytes = Objc.Send(device, Objc.Sel("currentAllocatedSize"));
        Objc.Release(ref device);
        return bytes;
    }

    [LibraryImport("/System/Library/Frameworks/Metal.framework/Metal", EntryPoint = "MTLCreateSystemDefaultDevice")]
    private static partial nint CreateDevice();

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
