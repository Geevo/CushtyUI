using System.Numerics;
using System.Runtime.InteropServices;

namespace CushtyUI.Platform.Linux;

// A right click in the page with WebAsks.ContextMenu: what's under it and the engine's commands for it go to the
// app's own menu, and the one it picks runs. WebKitGTK's own items can't be run once its menu isn't shown, so each
// command is the view's: a link opened, saved or copied, an editing command, the clipboard the window's.
internal sealed unsafe partial class LinuxWebView
{
    // What's selected, as the page has it: a field's selection, or the page's.
    private const string SelectionScript = """
        (() => {
          const field = document.activeElement;
          if (field && typeof field.selectionStart === 'number' && field.selectionStart !== field.selectionEnd)
            return field.value.substring(field.selectionStart, field.selectionEnd);
          return String(getSelection());
        })()
        """;

    // The app's thread: where the view is in the window, and where the right button last went down in it.
    private Vector2 _placedAt, _menuAt;

    // One of the engine's items: its stock action, what it's called and whether it can be used now.
    private readonly record struct MenuEntry(int Action, string Name, string Label, bool Enabled);

    // A right click being made into the app's menu, while the page says what's selected.
    private sealed record PendingMenu(
        LinuxWebView Page, WebMenuTarget Target, string? Link, string? Source, MenuEntry[] Entries);

    private void HearContextMenu()
    {
        if ((_settings.Asks & WebAsks.ContextMenu) != 0)
        {
            nint handler = WebKitGtk.GtkVersion == 4
                ? (nint)(delegate* unmanaged<nint, nint, nint, nint, int>)&ContextMenuOf6
                : (nint)(delegate* unmanaged<nint, nint, nint, nint, nint, int>)&ContextMenuOf4;
            Connect(_view, "context-menu", handler);
        }
        else if (!_settings.ContextMenu)
        {
            Connect(_view, "context-menu", (nint)(delegate* unmanaged<nint, nint, int>)&NoContextMenu);
        }
    }

    [UnmanagedCallersOnly]
    private static int NoContextMenu(nint view, nint menu) => 1; // handled: the engine shows none

    // 4.1 and 4.0 hand the event that opened it too, 6.0 doesn't.
    [UnmanagedCallersOnly]
    private static int ContextMenuOf4(nint view, nint menu, nint gdkEvent, nint hit, nint self) =>
        ContextMenu(menu, hit, self);

    [UnmanagedCallersOnly]
    private static int ContextMenuOf6(nint view, nint menu, nint hit, nint self) => ContextMenu(menu, hit, self);

    private static int ContextMenu(nint menu, nint hit, nint self)
    {
        if (Of(self) is not { } page)
        {
            return 0;
        }

        nint webkit = WebKitGtk.WebKit;
        bool Is(string what) => ((delegate* unmanaged<nint, int>)WebKitGtk.Export(
            webkit, "webkit_hit_test_result_context_is_" + what))(hit) != 0;
        string? Uri(string which) => Marshal.PtrToStringUTF8(((delegate* unmanaged<nint, nint>)WebKitGtk.Export(
            webkit, "webkit_hit_test_result_get_" + which + "_uri"))(hit));

        WebMenuTarget target = WebMenuTarget.Page;
        target |= Is("link") ? WebMenuTarget.Link : 0;
        target |= Is("image") ? WebMenuTarget.Image : 0;
        target |= Is("media") ? WebMenuTarget.Media : 0;
        target |= Is("editable") ? WebMenuTarget.Editable : 0;
        target |= Is("selection") ? WebMenuTarget.Selection : 0;
        string? link = (target & WebMenuTarget.Link) != 0 ? Uri("link") : null;
        string? source = null;
        if ((target & WebMenuTarget.Image) != 0)
        {
            source = Uri("image");
        }
        else if ((target & WebMenuTarget.Media) != 0)
        {
            source = Uri("media");
        }

        var pending = new PendingMenu(page, target, link, source, Entries(menu));
        if ((target & WebMenuTarget.Selection) == 0
            || !NativeLibrary.TryGetExport(webkit, "webkit_web_view_evaluate_javascript", out nint evaluate))
        {
            page.AskMenu(pending, null);
            return 1;
        }

        nint handle = (nint)GCHandle.Alloc(pending);
        fixed (byte* script = Utf8(SelectionScript))
        {
            ((delegate* unmanaged<nint, byte*, nint, nint, nint, nint, nint, nint, void>)evaluate)(
                page._view, script, -1, 0, 0, 0,
                (nint)(delegate* unmanaged<nint, nint, nint, void>)&SelectionRead, handle);
        }

        return 1; // the engine shows none
    }

    [UnmanagedCallersOnly]
    private static void SelectionRead(nint view, nint result, nint handle)
    {
        var held = GCHandle.FromIntPtr(handle);
        var pending = (PendingMenu)held.Target!;
        held.Free();
        nint error = 0;
        nint value = ((delegate* unmanaged<nint, nint, nint*, nint>)WebKitGtk.Export(
            WebKitGtk.WebKit, "webkit_web_view_evaluate_javascript_finish"))(view, result, &error);
        string? selection = null;
        if (value != 0)
        {
            nint utf8 = ((delegate* unmanaged<nint, nint>)WebKitGtk.Export(WebKitGtk.WebKit, "jsc_value_to_string"))(
                value);
            selection = Marshal.PtrToStringUTF8(utf8);
            ((delegate* unmanaged<nint, void>)WebKitGtk.Export(WebKitGtk.GObject, "g_free"))(utf8);
            LetGo(value);
        }

        if (error != 0)
        {
            ((delegate* unmanaged<nint, void>)WebKitGtk.Export(WebKitGtk.GObject, "g_error_free"))(error);
        }

        pending.Page.AskMenu(pending, string.IsNullOrEmpty(selection) ? null : selection);
    }

    // The engine's items the view can run, in its order, separators kept only between groups.
    private static MenuEntry[] Entries(nint menu)
    {
        nint webkit = WebKitGtk.WebKit;
        var entries = new List<MenuEntry>();
        nint list = ((delegate* unmanaged<nint, nint>)WebKitGtk.Export(webkit, "webkit_context_menu_get_items"))(menu);
        for (nint node = list; node != 0; node = *(nint*)(node + sizeof(nint))) // a GList: data, next, previous
        {
            nint item = *(nint*)node;
            if (((delegate* unmanaged<nint, int>)WebKitGtk.Export(webkit, "webkit_context_menu_item_is_separator"))(
                item) != 0)
            {
                if (entries.Count > 0 && entries[^1].Action != Separator)
                {
                    entries.Add(new MenuEntry(Separator, "", "", false));
                }

                continue;
            }

            int action = ((delegate* unmanaged<nint, int>)WebKitGtk.Export(
                webkit, "webkit_context_menu_item_get_stock_action"))(item);
            if (MenuWords(action) is not var (name, label))
            {
                continue; // one the view can't run: spelling, fonts, media controls, the inspector
            }

            nint gaction = ((delegate* unmanaged<nint, nint>)WebKitGtk.Export(
                webkit, "webkit_context_menu_item_get_gaction"))(item);
            var isEnabled = (delegate* unmanaged<nint, int>)WebKitGtk.Export(webkit, "g_action_get_enabled"); // GIO's
            bool enabled = gaction == 0 || isEnabled(gaction) != 0;
            entries.Add(new MenuEntry(action, name, OwnLabel(item) ?? label, enabled));
        }

        if (entries.Count > 0 && entries[^1].Action == Separator)
        {
            entries.RemoveAt(entries.Count - 1);
        }

        return [.. entries];
    }

    // GTK 3's item has its label in the person's language, with its mnemonic's underscore; 6.0's has none to read.
    private static string? OwnLabel(nint item)
    {
        if (WebKitGtk.GtkVersion == 4
            || !NativeLibrary.TryGetExport(WebKitGtk.WebKit, "webkit_context_menu_item_get_action", out nint get))
        {
            return null;
        }

        nint action = ((delegate* unmanaged<nint, nint>)get)(item);
        nint label = action == 0 ? 0 : ((delegate* unmanaged<nint, nint>)WebKitGtk.Export(
            WebKitGtk.Gtk, "gtk_action_get_label"))(action);
        string? text = Marshal.PtrToStringUTF8(label);
        return string.IsNullOrEmpty(text) ? null : WithoutMnemonic(text);
    }

    internal static string WithoutMnemonic(string label) =>
        label.Replace("__", "\u0001", StringComparison.Ordinal).Replace("_", "", StringComparison.Ordinal)
            .Replace('\u0001', '_');

    private const int Separator = -1;

    // WebKitContextMenuAction: the ones the view runs, named as on the other engines, with their English labels.
    internal static (string Name, string Label)? MenuWords(int action) => action switch
    {
        1 => ("openLink", "Open Link"),
        2 => ("openLinkInNewWindow", "Open Link in New Window"),
        3 => ("saveLinkAs", "Download Linked File"),
        4 => ("copyLinkLocation", "Copy Link Address"),
        5 => ("openImageInNewWindow", "Open Image in New Window"),
        6 => ("saveImageAs", "Save Image As"),
        8 => ("copyImageLocation", "Copy Image Address"),
        10 => ("back", "Back"),
        11 => ("forward", "Forward"),
        12 => ("stop", "Stop"),
        13 => ("reload", "Reload"),
        14 => ("copy", "Copy"),
        15 => ("cut", "Cut"),
        16 => ("paste", "Paste"),
        17 => ("delete", "Delete"),
        18 => ("selectAll", "Select All"),
        32 => ("openVideoInNewWindow", "Open Video in New Window"),
        33 => ("openAudioInNewWindow", "Open Audio in New Window"),
        34 => ("copyVideoLocation", "Copy Video Link Address"),
        35 => ("copyAudioLocation", "Copy Audio Link Address"),
        42 => ("saveVideoAs", "Download Video"),
        43 => ("saveAudioAs", "Download Audio"),
        45 => ("pasteAndMatchStyle", "Paste As Plain Text"),
        _ => null,
    };

    // ---- The app's thread ----------------------------------------------------

    private void AskMenu(PendingMenu pending, string? selection) => OnApp(view =>
    {
        MenuEntry[] entries = pending.Entries;
        var commands = new WebMenuCommand[entries.Length];
        for (int index = 0; index < entries.Length; index++)
        {
            MenuEntry entry = entries[index];
            commands[index] = new WebMenuCommand(
                index, entry.Name, entry.Label, entry.Enabled, false, entry.Action == Separator);
        }

        WebMenuTarget target = pending.Target | (selection != null ? WebMenuTarget.Selection : 0);
        view._events.ContextMenuRequested(new WebContextMenu(
            view._menuAt.X, view._menuAt.Y, target, pending.Link, pending.Source, selection, commands, command =>
            {
                if (command >= 0 && command < entries.Length && entries[command].Enabled && !view._disposed)
                {
                    view.RunMenuCommand(entries[command].Action, pending.Link, pending.Source, selection);
                }
            }));
    });

    private void RunMenuCommand(int action, string? link, string? source, string? selection)
    {
        string? address = action is 1 or 2 or 3 or 4 ? link : source;
        switch (action)
        {
            case 1 when address != null:
                Navigate(address);
                break;
            case 2 or 5 or 32 or 33 when address != null:
                NewWindow(address, byUser: true);
                break;
            case 3 or 6 or 42 or 43 when address != null:
                CallText("webkit_web_view_download_uri", address);
                break;
            case 4 or 8 or 34 or 35 when address != null:
                _window.SetClipboardText(address);
                break;
            case 10:
                GoBack();
                break;
            case 11:
                GoForward();
                break;
            case 12:
                Stop();
                break;
            case 13:
                Reload();
                break;
            case 14 or 15:
                if (selection != null)
                {
                    _window.SetClipboardText(selection);
                }

                if (action == 15)
                {
                    Edit("Delete", null);
                }

                break;
            case 16 or 45:
                char[] buffer = [];
                int length = _window.GetClipboardText(ref buffer);
                if (length > 0)
                {
                    Edit("InsertText", new string(buffer, 0, length));
                }

                break;
            case 17:
                Edit("Delete", null);
                break;
            case 18:
                Edit("SelectAll", null);
                break;
        }
    }

    // One of the engine's editing commands, with its argument (the text to insert).
    private void Edit(string command, string? argument) => OnView(view =>
    {
        nint webkit = WebKitGtk.WebKit;
        fixed (byte* name = Utf8(command))
        {
            if (argument == null)
            {
                ((delegate* unmanaged<nint, byte*, void>)WebKitGtk.Export(
                    webkit, "webkit_web_view_execute_editing_command"))(view, name);
                return;
            }

            fixed (byte* text = Utf8(argument))
            {
                ((delegate* unmanaged<nint, byte*, byte*, void>)WebKitGtk.Export(
                    webkit, "webkit_web_view_execute_editing_command_with_argument"))(view, name, text);
            }
        }
    });

    // The page copied, by a key or its own menu: the window's clipboard takes it, so other apps paste it.
    private void PageCopied(string text, string? html) => OnApp(page => page._window.SetClipboard(text, html));

    // The page pastes: the window's clipboard as it is now, read on the app's thread. Answered even once the view
    // is gone, so the compositor closes the page's pipe.
    private void PagePastes(Action<string?> answer)
    {
        if (_app == null)
        {
            answer(null);
            return;
        }

        _app.Post(static state =>
        {
            var (view, answer) = ((LinuxWebView, Action<string?>))state!;
            string? text = null;
            if (!view._disposed)
            {
                char[] buffer = [];
                int length = view._window.GetClipboardText(ref buffer);
                text = new string(buffer, 0, length);
            }

            answer(text);
        }, (this, answer));
    }
}
