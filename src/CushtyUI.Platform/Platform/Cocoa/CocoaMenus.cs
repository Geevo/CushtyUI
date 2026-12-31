using System.Runtime.InteropServices;

namespace CushtyUI.Platform.Cocoa;

/// <summary>
/// The menu bar every Mac app has: the app's menu (About, Services, Hide, Quit ⌘Q), the app's own menus where it has
/// a menu bar, an Edit menu, whose items the focused view takes and where the system adds its own (dictation, emoji),
/// unless the app has its own, and a Window menu.
/// </summary>
[System.Runtime.Versioning.SupportedOSPlatform("macos")]
internal static unsafe class CocoaMenus
{
    private const nint Command = 1 << 20, Option = 1 << 19, Shift = 1 << 17, Control = 1 << 18; // NSEventModifierFlags

    private static nint s_delegate, s_target;
    // Each menu that is filled as it opens: what fills it, and its path there.
    private static readonly Dictionary<nint, (ISystemMenu Host, int[] Path)> Filled = [];
    private static ISystemMenu? s_bar;
    private static string[] s_titles = [];

    public static nint MakeMainMenu(string appName) => MakeMainMenu(appName, []);

    private static nint MakeMainMenu(string appName, string[] titles)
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

        for (int title = 0; title < titles.Length; title++)
        {
            FillAsOpened(Submenu(bar, titles[title]), s_bar!, [title]);
        }

        if (Array.IndexOf(titles, "Edit") < 0)
        {
            nint edit = Submenu(bar, "Edit");
            Item(edit, "Undo", "undo:", "z");
            Item(edit, "Redo", "redo:", "z", Command | Shift);
            Separator(edit);
            Item(edit, "Cut", "cut:", "x");
            Item(edit, "Copy", "copy:", "c");
            Item(edit, "Paste", "paste:", "v");
            Item(edit, "Select All", "selectAll:", "a");
        }

        nint window = Submenu(bar, "Window");
        Item(window, "Minimize", "performMiniaturize:", "m");
        Item(window, "Zoom", "performZoom:", "");
        Separator(window);
        Item(window, "Bring All to Front", "arrangeInFront:", "");
        Objc.Call(CocoaApp.App, Objc.Sel("setWindowsMenu:"), window);
        return bar;
    }

    /// <summary>
    /// The app's own menus, by title, put in the menu bar between the app's menu and the Window menu, filled by
    /// <paramref name="host"/> as each opens; none takes them out. Nothing happens while the titles are the same.
    /// </summary>
    public static void SetAppMenus(IReadOnlyList<string> titles, ISystemMenu host)
    {
        s_bar = host;
        if (titles.SequenceEqual(s_titles) || !CocoaApp.Start())
        {
            return;
        }

        s_titles = [.. titles];
        Forget(host);
        nint pool = Objc.PoolPush();
        Objc.Call(CocoaApp.App, Objc.Sel("setMainMenu:"), MakeMainMenu(CocoaApp.AppName, s_titles));
        Objc.PoolPop(pool);
    }

    /// <summary>Makes a menu of the app's that <paramref name="host"/> fills each time it opens.</summary>
    internal static nint NewMenu(ISystemMenu host)
    {
        nint menu = NewMenu("");
        FillAsOpened(menu, host, []);
        return menu;
    }

    /// <summary>
    /// The menus <paramref name="host"/> filled are gone; with <paramref name="under"/>, those under that menu.
    /// </summary>
    internal static void Forget(ISystemMenu host, int[]? under = null)
    {
        foreach ((nint menu, (ISystemMenu filler, int[] path)) in Filled)
        {
            bool within = under == null || (path.Length > under.Length && path.AsSpan().StartsWith(under));
            if (filler == host && within)
            {
                Filled.Remove(menu); // allowed in the loop: removing leaves the walk valid
            }
        }
    }

    // One of the app's menus: empty until it opens, when the host fills it.
    private static void FillAsOpened(nint menu, ISystemMenu host, int[] path)
    {
        Objc.Call(menu, Objc.Sel("setAutoenablesItems:"), 0);
        Objc.Call(menu, Objc.Sel("setDelegate:"), Delegate());
        Filled[menu] = (host, path);
    }

    private static nint Delegate()
    {
        if (s_delegate != 0)
        {
            return s_delegate;
        }

        nint type = Objc.NewClass("NSObject", "CushtyMenuDelegate");
        Objc.AddMethod(type, "menuNeedsUpdate:", (delegate* unmanaged<nint, nint, nint, void>)&NeedsUpdate, "v@:@");
        // A key goes to the window, whose app binds its own: a menu only shows them.
        Objc.AddMethod(
            type, "menuHasKeyEquivalent:forEvent:target:action:",
            (delegate* unmanaged<nint, nint, nint, nint, nint*, nint*, byte>)&HasKey, "c@:@@^@^:");
        Objc.Register(type);
        s_delegate = Objc.Send(Objc.Send(type, Sels.Alloc), Sels.Init);

        nint target = Objc.NewClass("NSObject", "CushtyMenuTarget");
        Objc.AddMethod(target, "choose:", (delegate* unmanaged<nint, nint, nint, void>)&Choose, "v@:@");
        Objc.Register(target);
        s_target = Objc.Send(Objc.Send(target, Sels.Alloc), Sels.Init);
        return s_delegate;
    }

    [UnmanagedCallersOnly]
    private static byte HasKey(nint self, nint selector, nint menu, nint keyEvent, nint* target, nint* action) => 0;

    [UnmanagedCallersOnly]
    private static void NeedsUpdate(nint self, nint selector, nint menu)
    {
        if (Filled.TryGetValue(menu, out (ISystemMenu Host, int[] Path) filled))
        {
            Fill(menu, filled.Host, filled.Path);
        }
    }

    /// <summary>
    /// Puts the entries of the menu at <paramref name="path"/> in <paramref name="menu"/>, in place of what it held.
    /// </summary>
    internal static void Fill(nint menu, ISystemMenu host, int[] path)
    {
        IReadOnlyList<SystemMenuItem> items = host.Items(path);
        Objc.Call(menu, Objc.Sel("removeAllItems"));
        Forget(host, under: path);
        Delegate();
        for (int index = 0; index < items.Count; index++)
        {
            SystemMenuItem item = items[index];
            if (item.AfterSeparator)
            {
                Separator(menu);
            }

            (string key, nint modifiers) = KeyEquivalent(item.Shortcut);
            nint made = Item(menu, item.Name, item.HasMenu ? null : "choose:", key, modifiers);
            Objc.Call(made, Objc.Sel("setTag:"), index);
            Objc.Call(made, Objc.Sel("setEnabled:"), item.Enabled ? 1 : 0);
            Objc.Call(made, Objc.Sel("setState:"), item.Checked ? 1 : 0);
            if (item.HasMenu)
            {
                nint submenu = NewMenu(item.Name);
                FillAsOpened(submenu, host, [.. path, index]);
                Objc.Call(made, Objc.Sel("setSubmenu:"), submenu);
            }
            else
            {
                Objc.Call(made, Objc.Sel("setTarget:"), s_target);
            }
        }
    }

    [UnmanagedCallersOnly]
    private static void Choose(nint self, nint selector, nint item)
    {
        nint menu = Objc.Send(item, Objc.Sel("menu"));
        if (!Filled.TryGetValue(menu, out (ISystemMenu Host, int[] Path) filled))
        {
            return;
        }

        int index = (int)Objc.Send(item, Objc.Sel("tag"));
        filled.Host.Choose(filled.Path, index, Objc.Text(Objc.Send(item, Objc.Sel("title"))));
    }

    /// <summary>
    /// A shortcut as a menu item's key equivalent: the character AppKit shows for its key and the modifiers, ⌘ for
    /// Ctrl (as the Mac's window reports ⌘) and ⌃ for Meta; "" for none or a key a menu can't show.
    /// </summary>
    internal static (string Key, nint Modifiers) KeyEquivalent(KeyChord chord)
    {
        string key = chord.Key switch
        {
            0 => "",
            >= Keys.A and <= Keys.Z => ((char)chord.Key).ToString(),
            > 0x20 and < 0x7F and not Keys.Delete => ((char)chord.Key).ToString(),
            Keys.Enter or Keys.KeypadEnter => "\r",
            Keys.Tab => "\t",
            Keys.Space => " ",
            Keys.Escape => "\u001B",
            Keys.Backspace => "\b",
            Keys.Delete => "\uF728", // NSDeleteFunctionKey: ⌦
            Keys.Up => "\uF700",
            Keys.Down => "\uF701",
            Keys.Left => "\uF702",
            Keys.Right => "\uF703",
            >= Keys.F1 and <= Keys.F12 => ((char)(0xF704 + (chord.Key - Keys.F1))).ToString(),
            Keys.Home => "\uF729",
            Keys.End => "\uF72B",
            Keys.PageUp => "\uF72C",
            Keys.PageDown => "\uF72D",
            _ => "",
        };
        nint modifiers = 0;
        if ((chord.Modifiers & KeyModifiers.Ctrl) != 0)
        {
            modifiers |= Command;
        }

        if ((chord.Modifiers & KeyModifiers.Alt) != 0)
        {
            modifiers |= Option;
        }

        if ((chord.Modifiers & KeyModifiers.Shift) != 0)
        {
            modifiers |= Shift;
        }

        if ((chord.Modifiers & KeyModifiers.Meta) != 0)
        {
            modifiers |= Control;
        }

        return (key, modifiers);
    }

    private static nint NewMenu(string title)
    {
        nint menu = Objc.Send(Objc.Class("NSMenu"), Sels.Alloc);
        return Objc.Send(Objc.Send(menu, Objc.Sel("initWithTitle:"), Objc.String(title)), Sels.Autorelease);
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
        Objc.Call(item, Sels.Release); // the menu keeps it
        return item;
    }

    private static void Separator(nint menu) =>
        Objc.Call(menu, Objc.Sel("addItem:"), Objc.Send(Objc.Class("NSMenuItem"), Objc.Sel("separatorItem")));
}
