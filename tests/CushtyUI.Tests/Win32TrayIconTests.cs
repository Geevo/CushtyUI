using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using CushtyUI.Platform;
using CushtyUI.Platform.Win32;

namespace CushtyUI.Tests;

// The taskbar's own icon: there while it is shown and gone after, what each message of the taskbar's does, and the menu
// Windows is given. The messages are sent to the icon's window here: nothing is clicked and no menu opens.
[NotInParallel("tray icon")]
[SupportedOSPlatform("windows")]
public sealed partial class Win32TrayIconTests
{
    private const uint FromIcon = 0x8001, Select = 0x400, KeySelect = 0x401, MenuOpens = 0x117;

    [LibraryImport("user32")]
    private static partial nint SendMessageW(nint window, uint message, nint wParam, nint lParam);

    [LibraryImport("user32", StringMarshalling = StringMarshalling.Utf16)]
    private static partial uint RegisterWindowMessageW(string name);

    [LibraryImport("user32", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int GetMenuStringW(nint menu, uint item, [Out] char[] text, int length, uint flags);

    [LibraryImport("user32")]
    private static partial uint GetMenuState(nint menu, uint item, uint flags);

    [LibraryImport("user32")]
    private static partial nint GetSubMenu(nint menu, int position);

    [LibraryImport("user32")]
    private static partial uint GetDoubleClickTime();

    private sealed class ListedMenu : ISystemMenu
    {
        public List<string> Asked { get; } = [];

        public IReadOnlyList<SystemMenuItem> Items(IReadOnlyList<int> path)
        {
            Asked.Add(string.Join("/", path));
            return path.Count > 0
                ?
                [
                    new("Small", default, true, true, false, SystemMenuKind.Radio),
                    new("Large", default, true, false, false),
                ]
                :
                [
                    new("Cut & paste", new KeyChord(Keys.X, KeyModifiers.Ctrl), true, false, false),
                    new("Sound", default, false, true, false, SystemMenuKind.Check),
                    new("Size", default, true, false, true, SystemMenuKind.Item, AfterSeparator: true),
                ];
        }

        public void Choose(IReadOnlyList<int> path, int item, string name) => Asked.Add(name);
    }

    private static Win32TrayIcon Shown(ListedMenu menu, Action click, bool clicks = true)
    {
        if (!OperatingSystem.IsWindows() || Win32TrayIcon.TaskbarWindow == 0)
        {
            Skip.Test("needs the taskbar of a Windows desktop");
        }

        var icon = new Win32TrayIcon(menu, click);
        icon.Show(Look("Tray test", clicks));
        return icon;
    }

    private static TrayLook Look(string name, bool clicks = true) => new(name, TrayApp.Square, null, clicks);

    // Asked of the taskbar itself.
    private static unsafe partial class TaskbarIcons
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct Identifier
        {
            public uint Size;
            public nint Window;
            public uint Id;
            public Guid Guid;
        }

        [LibraryImport("shell32")]
        private static partial int Shell_NotifyIconGetRect(Identifier* icon, int* rect);

        public static bool Has(nint window)
        {
            var icon = new Identifier { Size = (uint)sizeof(Identifier), Window = window, Id = 1 };
            int* rect = stackalloc int[4];
            return Shell_NotifyIconGetRect(&icon, rect) >= 0;
        }
    }

    [Test]
    public async Task AnIconIsInTheTaskbarUntilItIsDisposedOf()
    {
        Win32TrayIcon icon = Shown(new ListedMenu(), static () => { });
        nint window = icon.Window;
        await Assert.That(icon.IsShown).IsTrue();
        await Assert.That(TaskbarIcons.Has(window)).IsTrue();
        icon.Show(Look("Another name"));
        await Assert.That(TaskbarIcons.Has(window)).IsTrue();
        icon.Dispose();
        await Assert.That(TaskbarIcons.Has(window)).IsFalse();
    }

    [Test]
    public async Task ItIsPutBackWhenTheTaskbarStartsAgain()
    {
        using Win32TrayIcon icon = Shown(new ListedMenu(), static () => { });
        icon.TakeOut();
        await Assert.That(TaskbarIcons.Has(icon.Window)).IsFalse();
        SendMessageW(icon.Window, RegisterWindowMessageW("TaskbarCreated"), 0, 0);
        await Assert.That(TaskbarIcons.Has(icon.Window)).IsTrue();
    }

    [Test]
    public async Task AClickAndEnterRunTheCommandOnceEach()
    {
        int clicks = 0;
        using Win32TrayIcon icon = Shown(new ListedMenu(), () => clicks++);
        SendMessageW(icon.Window, FromIcon, 0, (nint)Select);
        await Assert.That(clicks).IsEqualTo(1);
        SendMessageW(icon.Window, FromIcon, 0, (nint)KeySelect);
        SendMessageW(icon.Window, FromIcon, 0, (nint)KeySelect); // Windows says Enter twice
        await Assert.That(clicks).IsEqualTo(2);
    }

    // A double click, a habit with icons there, showed the app's window and hid it again.
    [Test]
    public async Task ADoubleClickRunsTheCommandOnce()
    {
        int clicks = 0;
        using Win32TrayIcon icon = Shown(new ListedMenu(), () => clicks++);
        SendMessageW(icon.Window, FromIcon, 0, (nint)Select);
        SendMessageW(icon.Window, FromIcon, 0, (nint)Select);
        await Assert.That(clicks).IsEqualTo(1);

        Thread.Sleep((int)GetDoubleClickTime() + 100); // not awaited: the icon's window is this thread's
        SendMessageW(icon.Window, FromIcon, 0, (nint)Select);
        await Assert.That(clicks).IsEqualTo(2);
    }

    [Test]
    public async Task WindowsIsGivenTheMenuAndEachMenuInItAsItOpens()
    {
        var items = new ListedMenu();
        using Win32TrayIcon icon = Shown(items, static () => { });
        nint menu = icon.NewMenu([]);
        await Assert.That(Lines(menu)).IsEqualTo("Cut && paste\tCtrl+X; Sound grey on; -; Size >");
        await Assert.That(string.Join(",", items.Asked)).IsEqualTo("");

        nint sizes = GetSubMenu(menu, 3);
        await Assert.That(Lines(sizes)).IsEqualTo("");
        SendMessageW(icon.Window, MenuOpens, sizes, 0);
        await Assert.That(Lines(sizes)).IsEqualTo("Small on; Large");
        await Assert.That(items.Asked[^1]).IsEqualTo("2");
        icon.CloseMenus(menu);
    }

    private static string Lines(nint menu)
    {
        const uint ByPosition = 0x400, Greyed = 1, Checked = 8, Popup = 0x10, Separator = 0x800;
        List<string> lines = [];
        char[] text = new char[100];
        for (uint item = 0; item < Win32.GetMenuItemCount(menu); item++)
        {
            uint state = GetMenuState(menu, item, ByPosition);
            bool opens = (state & Popup) != 0; // the high byte is then how many items the menu it opens has
            if (!opens && (state & Separator) != 0)
            {
                lines.Add("-");
                continue;
            }

            string line = new(text, 0, GetMenuStringW(menu, item, text, 100, ByPosition));
            line += (state & Greyed) != 0 ? " grey" : "";
            line += (state & Checked) != 0 ? " on" : "";
            lines.Add(line + (opens ? " >" : ""));
        }

        return string.Join("; ", lines);
    }
}
