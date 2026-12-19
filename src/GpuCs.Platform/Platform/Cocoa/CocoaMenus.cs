namespace GpuCs.Platform.Cocoa;

/// <summary>
/// The menu bar every Mac app has: the app's menu (About, Services, Hide, Quit ⌘Q), an Edit menu, whose items the
/// focused view takes and where the system adds its own (dictation, emoji), and a Window menu.
/// </summary>
[System.Runtime.Versioning.SupportedOSPlatform("macos")]
internal static class CocoaMenus
{
    private const nint Command = 1 << 20, Option = 1 << 19, Shift = 1 << 17; // NSEventModifierFlags

    public static nint MakeMainMenu(string appName)
    {
        nint bar = NewMenu("");
        nint app = Submenu(bar, appName);
        Item(app, $"About {appName}", "orderFrontStandardAboutPanel:", "");
        Separator(app);
        nint services = Submenu(app, "Services");
        Objc.Call(CocoaApp.App, Objc.Sel("setServicesMenu:"), services);
        Separator(app);
        Item(app, $"Hide {appName}", "hide:", "h");
        Item(app, "Hide Others", "hideOtherApplications:", "h", Command | Option);
        Item(app, "Show All", "unhideAllApplications:", "");
        Separator(app);
        Item(app, $"Quit {appName}", "terminate:", "q");

        nint edit = Submenu(bar, "Edit");
        Item(edit, "Undo", "undo:", "z");
        Item(edit, "Redo", "redo:", "z", Command | Shift);
        Separator(edit);
        Item(edit, "Cut", "cut:", "x");
        Item(edit, "Copy", "copy:", "c");
        Item(edit, "Paste", "paste:", "v");
        Item(edit, "Select All", "selectAll:", "a");

        nint window = Submenu(bar, "Window");
        Item(window, "Minimize", "performMiniaturize:", "m");
        Item(window, "Zoom", "performZoom:", "");
        Separator(window);
        Item(window, "Bring All to Front", "arrangeInFront:", "");
        Objc.Call(CocoaApp.App, Objc.Sel("setWindowsMenu:"), window);
        return bar;
    }

    private static nint NewMenu(string title)
    {
        nint menu = Objc.Send(Objc.Class("NSMenu"), Sels.Alloc);
        return Objc.Send(menu, Objc.Sel("initWithTitle:"), Objc.String(title));
    }

    private static nint Submenu(nint parent, string title)
    {
        nint menu = NewMenu(title);
        nint item = Item(parent, title, null, "");
        Objc.Call(item, Objc.Sel("setSubmenu:"), menu);
        return menu;
    }

    private static nint Item(nint menu, string title, string? action, string key, nint modifiers = Command)
    {
        nint item = Objc.Send(Objc.Class("NSMenuItem"), Sels.Alloc);
        item = Objc.Send(
            item, Objc.Sel("initWithTitle:action:keyEquivalent:"), Objc.String(title),
            action == null ? 0 : Objc.Sel(action), Objc.String(key));
        if (key.Length > 0)
        {
            Objc.Call(item, Objc.Sel("setKeyEquivalentModifierMask:"), modifiers);
        }

        Objc.Call(menu, Objc.Sel("addItem:"), item);
        return item;
    }

    private static void Separator(nint menu) =>
        Objc.Call(menu, Objc.Sel("addItem:"), Objc.Send(Objc.Class("NSMenuItem"), Objc.Sel("separatorItem")));
}
