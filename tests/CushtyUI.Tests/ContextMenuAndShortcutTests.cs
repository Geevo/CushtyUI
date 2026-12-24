using CushtyUI.Hosting;
using CushtyUI.Platform;
using CushtyUI.Text;
using CushtyUI.Text.FreeType;

namespace CushtyUI.Tests;

public enum MAct : byte { None, Open, Menu, CloseMenu, Archive, Delete, New, Save, Find, SelectAll, Background }

public readonly record struct MMsg(MAct Act, int Arg = 0);

/// <summary>A message list: rows open on click and have a context menu; Save, Find and New have shortcuts.</summary>
internal sealed class MenuApp : App<MMsg>
{
    public const int Rows = 40;
    public static readonly string[] Names = [.. Enumerable.Range(0, Rows).Select(row => $"Message {row}")];
    public int MenuFor = -1;
    public int Opens, Menus, Archives, Deletes, News, Saves, Finds, SelectAlls, Backgrounds, LastArg = -1;
    public bool SaveOff;
    public readonly TextEditor Search = new("hello");


    public void SetSaveOff(bool off)
    {
        SaveOff = off;
        Invalidate();
    }

    protected override void Render()
    {
        Root.Pad(8).Gap(6);
        Shortcut(Keys.N, KeyModifiers.Ctrl, new MMsg(MAct.New));
        Shortcut(Keys.Up, KeyModifiers.Alt, new MMsg(MAct.New)); // a chord with Alt is no edit: past a field
        Shortcut(Keys.A, KeyModifiers.Ctrl, new MMsg(MAct.SelectAll)); // a text field's own Ctrl+A wins
        using (Row().Gap(8))
        {
            Text("Save")
                .Id(1)
                .PadX(8).PadY(4)
                .Fill(Scenes.Panel)
                .OnClick(new MMsg(MAct.Save))
                .Shortcut(Keys.S, KeyModifiers.Ctrl)
                .Disabled(SaveOff);
            TextField(Search).Id(2).Width(160).Label("Search");
            Text("Find").Id(3).PadX(8).PadY(4).Fill(Scenes.Panel).OnClick(new MMsg(MAct.Find)).Shortcut('/');
            Text("Find next")
                .Id(4)
                .PadX(8).PadY(4)
                .Fill(Scenes.Panel)
                .OnClick(new MMsg(MAct.Find, 1))
                .Shortcut(Keys.F3);
        }

        using (Column().Id(5).Grow().Scroll().Gap(2))
        {
            for (int i = 0; i < Rows; i++)
            {
                using (Row().Id(i).Height(28).PadX(8).PadY(4).Fill(Scenes.Panel)
                    .OnClick(new MMsg(MAct.Open, i)).OnContextMenu(new MMsg(MAct.Menu, i))
                    .OnMiddleClick(new MMsg(MAct.Background, i)).Disabled(i == 3))
                {
                    Text(Names[i]);
                    if (MenuFor == i)
                    {
                        using (ContextMenu().Id("menu").OnDismiss(new MMsg(MAct.CloseMenu)))
                        {
                            Text("Archive").Id(1).PadX(8).PadY(4).OnClick(new MMsg(MAct.Archive, i)).Shortcut(Keys.E);
                            Text("Delete")
                                .Id(2)
                                .PadX(8).PadY(4)
                                .OnClick(new MMsg(MAct.Delete, i))
                                .Shortcut(Keys.Delete);
                        }
                    }
                }
            }
        }
    }

    protected override void Update(UiContext ui, MMsg message)
    {
        LastArg = message.Arg;
        switch (message.Act)
        {
            case MAct.Open:
                Opens++;
                break;
            case MAct.Menu:
                Menus++;
                MenuFor = message.Arg;
                break;
            case MAct.CloseMenu:
                MenuFor = -1;
                break;
            case MAct.Archive:
                Archives++;
                MenuFor = -1;
                break;
            case MAct.Delete:
                Deletes++;
                MenuFor = -1;
                break;
            case MAct.New:
                News++;
                break;
            case MAct.Save:
                Saves++;
                break;
            case MAct.Find:
                Finds++;
                break;
            case MAct.SelectAll:
                SelectAlls++;
                break;
            case MAct.Background:
                Backgrounds++;
                break;
        }
    }
}

public class ContextMenuAndShortcutTests
{
    private static (HeadlessHost Host, MenuApp App) Make(FontLibrary fonts, int width = 400, int height = 400)
    {
        var app = new MenuApp();
        var host = new HeadlessHost(
            app,
            new HeadlessOptions { Width = width, Height = height, Fonts = fonts, Render = false });
        host.Settle();
        return (host, app);
    }

    private static SemanticNode Menu(HeadlessHost host) => host.Semantics().First(node => node.Role == Role.Menu);

    // A context menu floats over the page as a menu does, with the theme's shadow under it, not flat on it.
    [Test]
    public async Task AContextMenuHasTheThemesPopupShadow()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var (host, _) = Make(fonts);
        using (host)
        {
            SemanticNode row = host.Find("Message 5");
            host.ContextClick(row.Bounds.X + 40, row.Bounds.Y + 10);
            host.Settle();
            int menu = host.Elements.ElementOfVisual(Menu(host).VisualId);
            BoxShadow shadow = host.Elements.TryInspect(menu, out ElementInfo info) ? info.Extras.Shadow : default;
            bool themes = shadow == Theme.Dark.PopupShadow || shadow == Theme.Light.PopupShadow;
            await Assert.That(themes && !shadow.IsNone).IsTrue().Because($"{shadow}");
        }
    }

    [Test]
    public async Task RightClickOpensTheMenuAtThePointer()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var (host, app) = Make(fonts);
        using (host)
        {
            SemanticNode row = host.Find("Message 5");
            float x = row.Bounds.X + 40, y = row.Bounds.Y + 10;
            host.ContextClick(x, y);
            host.Settle();
            await Assert.That(app.MenuFor).IsEqualTo(5);
            await Assert.That(app.Opens).IsEqualTo(0); // a right click is not a click
            SemanticNode menu = Menu(host);
            await Assert.That(menu.Name).IsEqualTo("Message 5"); // named by its opener
            await Assert.That((menu.Bounds.X, menu.Bounds.Y)).IsEqualTo((x, y));
            await Assert.That(menu.Bounds.Width).IsGreaterThanOrEqualTo(160f);
            await Assert.That(host.Find("Archive").Role).IsEqualTo(Role.MenuItem);
            await Assert.That(host.Focused).IsNull(); // opened by the pointer: no keyboard focus moved into it

            // A click on an item does it and closes the menu.
            host.Click("Archive");
            host.Settle();
            await Assert.That((app.Archives, app.LastArg, app.MenuFor)).IsEqualTo((1, 5, -1));

            // Escape closes it.
            host.ContextClick(x, y);
            host.Key(Keys.Escape);
            host.Settle();
            await Assert.That(app.MenuFor).IsEqualTo(-1);

            // A press outside it closes it and goes on to what it's on, as a file manager's menu does: a right click
            // on another row opens that row's menu in one click, and a left click on another row opens that row.
            // Pressing outside only closed it, so each took two clicks.
            host.ContextClick(x, y);
            host.Settle();
            SemanticNode other = host.Find("Message 1");
            float otherX = other.Bounds.X + 5, otherY = other.Bounds.Y + 5;
            host.ContextClick(otherX, otherY);
            host.Settle();
            await Assert.That((app.MenuFor, app.Menus)).IsEqualTo((1, 4));
            await Assert.That((Menu(host).Bounds.X, Menu(host).Bounds.Y)).IsEqualTo((otherX, otherY));
            host.Click("Message 2");
            host.Settle();
            await Assert.That((app.MenuFor, app.Opens, app.LastArg)).IsEqualTo((-1, 1, 2));

            // Not on a disabled row.
            host.ContextClick("Message 3");
            await Assert.That(app.MenuFor).IsEqualTo(-1);
            await Assert.That(app.Menus).IsEqualTo(4);
        }
    }

    [Test]
    public async Task NearTheWindowEdgeTheMenuFlipsAndStaysInside()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var (host, app) = Make(fonts, 300, 300);
        using (host)
        {
            // Scrolled, so the row's layout position and its place on screen differ.
            host.Wheel(100, 200, 0, 300);
            host.Settle();
            int target = -1;
            SemanticNode row = null!;
            foreach (SemanticNode node in host.Semantics())
            {
                if (node.Role == Role.Button
                    && node.Name.StartsWith("Message ")
                    && node.Is(SemanticState.Visible)
                    && node.Bounds.Bottom > 270)
                {
                    row = node;
                    target = int.Parse(node.Name["Message ".Length..]);
                    break;
                }
            }

            await Assert.That(target).IsGreaterThan(5);
            float x = 290, y = MathF.Min(row.Bounds.Y + 10, 295);
            host.ContextClick(x, y);
            host.Settle();
            await Assert.That(app.MenuFor).IsEqualTo(target);
            RectF menuBounds = Menu(host).Bounds;
            await Assert.That(menuBounds.Bottom).IsLessThanOrEqualTo(y);              // flipped above the pointer
            // Shifted left into the window.
            await Assert.That(menuBounds.Right).IsLessThanOrEqualTo(300 - ElementTree<MMsg>.PopupGap);
            await Assert.That(menuBounds.Y).IsGreaterThanOrEqualTo(0f);
        }
    }

    [Test]
    public async Task TheKeyboardOpensWalksAndClosesTheMenu()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var (host, app) = Make(fonts);
        using (host)
        {
            host.Focus("Message 2");
            SemanticNode row = host.Find("Message 2");
            host.Key(Keys.F10, KeyModifiers.Shift);
            host.Settle();
            await Assert.That(app.MenuFor).IsEqualTo(2);
            await Assert.That(host.Focused?.Name).IsEqualTo("Archive");
            SemanticNode menu = Menu(host);
            await Assert.That(menu.Bounds.X).IsEqualTo(row.Bounds.X).Within(0.5f);
            await Assert.That(menu.Bounds.Y).IsEqualTo(row.Bounds.Bottom).Within(0.5f);

            host.Key(Keys.Down);
            await Assert.That(host.Focused?.Name).IsEqualTo("Delete");
            host.Key(Keys.Enter);
            host.Settle();
            await Assert.That((app.Deletes, app.LastArg, app.MenuFor)).IsEqualTo((1, 2, -1));
            await Assert.That(host.Focused?.Name).IsEqualTo("Message 2"); // back where it was opened

            // The Menu key, then Escape: focus returns too.
            host.Key(Keys.Application);
            host.Settle();
            await Assert.That(app.MenuFor).IsEqualTo(2);
            host.Key(Keys.Escape);
            host.Settle();
            await Assert.That(app.MenuFor).IsEqualTo(-1);
            await Assert.That(host.Focused?.Name).IsEqualTo("Message 2");
            await Assert.That(app.Opens).IsEqualTo(0);

            // Nothing focused: the keys do nothing.
            host.Click(395, 395);
            host.Key(Keys.Application);
            await Assert.That(app.Menus).IsEqualTo(2);
        }
    }

    // A middle click on a row (a chat app opens a session in the background so) runs its OnMiddleClick, not its
    // OnClick, and a disabled row's doesn't run.
    [Test]
    public async Task AMiddleClickRunsTheRowsOwnMessage()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var (host, app) = Make(fonts);
        using (host)
        {
            host.MiddleClick("Message 5");
            await Assert.That((app.Backgrounds, app.LastArg, app.Opens)).IsEqualTo((1, 5, 0));
            host.MiddleClick("Message 3");
            await Assert.That(app.Backgrounds).IsEqualTo(1);
        }
    }

    [Test]
    public async Task ShortcutsFireOncePerPressAndRespectFocusMenusAndDisabled()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var (host, app) = Make(fonts);
        using (host)
        {
            host.Key(Keys.S, KeyModifiers.Ctrl);
            host.Key(Keys.N, KeyModifiers.Ctrl);
            host.Key('/');
            host.Key(Keys.F3);
            host.Key(Keys.A, KeyModifiers.Ctrl);
            await Assert.That((app.Saves, app.News, app.Finds, app.SelectAlls)).IsEqualTo((1, 1, 2, 1));
            host.Key(Keys.S, KeyModifiers.Ctrl | KeyModifiers.Shift); // modifiers must match exactly
            await Assert.That(app.Saves).IsEqualTo(1);

            // Held down: the repeats don't fire again.
            host.Post(new PlatformEvent
            {
                Kind = PlatformEventKind.KeyDown,
                Key = Keys.S,
                Modifiers = KeyModifiers.Ctrl,
            });
            for (int i = 0; i < 5; i++)
            {
                host.Post(new PlatformEvent
                {
                    Kind = PlatformEventKind.KeyDown,
                    Key = Keys.S,
                    Modifiers = KeyModifiers.Ctrl,
                    Repeat = true,
                });
            }

            host.Post(new PlatformEvent
            {
                Kind = PlatformEventKind.KeyUp,
                Key = Keys.S,
                Modifiers = KeyModifiers.Ctrl,
            });
            host.Pump();
            await Assert.That(app.Saves).IsEqualTo(2);

            // A text field keeps its keys: '/' types, Ctrl+A selects all; Ctrl+S and F3 still work.
            host.Click("Search", Role.TextField);
            host.Key(Keys.End);
            host.Key('/');
            host.Type("/");
            host.Key(Keys.A, KeyModifiers.Ctrl);
            host.Key(Keys.S, KeyModifiers.Ctrl);
            host.Key(Keys.F3);
            await Assert.That(app.Search.Text.ToString()).IsEqualTo("hello/");
            await Assert.That((app.Finds, app.SelectAlls, app.Saves)).IsEqualTo((3, 1, 3));
            await Assert.That(app.Search.Anchor).IsEqualTo(0); // Ctrl+A went to the field
            int caret = app.Search.Caret;
            host.Key(Keys.Up, KeyModifiers.Alt); // the window's, not the caret's
            await Assert.That(app.News).IsEqualTo(2);
            await Assert.That((app.Search.Anchor, app.Search.Caret)).IsEqualTo((0, caret));
            host.Key(Keys.Escape);

            // Disabled: its shortcut is off.
            app.SetSaveOff(true);
            host.Settle();
            host.Click(395, 395);
            host.Key(Keys.S, KeyModifiers.Ctrl);
            await Assert.That(app.Saves).IsEqualTo(3);

            // While a menu is open only its own shortcuts work, and they do.
            host.ContextClick("Message 7");
            host.Key(Keys.N, KeyModifiers.Ctrl);
            host.Key('/');
            await Assert.That((app.News, app.Finds)).IsEqualTo((2, 3));
            host.Key(Keys.E);
            host.Settle();
            await Assert.That((app.Archives, app.LastArg, app.MenuFor)).IsEqualTo((1, 7, -1));
            host.Key(Keys.E); // closed: no longer bound
            await Assert.That(app.Archives).IsEqualTo(1);
        }
    }

    [Test]
    public async Task TheDumpAndScriptShowShortcutsAndMenus()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var (host, app) = Make(fonts);
        using (host)
        {
            string dump = host.Dump();
            await Assert.That(dump).Contains("button \"Save\" shortcut=Ctrl+S focusable id=1");
            await Assert.That(dump).Contains("button \"Find next\" shortcut=F3 focusable id=4");
            await Assert.That(dump).Contains("button \"Message 0\" menu focusable id=0");
            await Assert.That(dump).Contains("button \"Message 3\" disabled menu");

            var output = new StringWriter();
            int code = HeadlessScript.Execute(host, new StringReader("""
                menu "Message 1"
                expect "Archive" visible
                key delete
                key ctrl+s
                key shift+f10
                dump
                """), output, interactive: false);
            await Assert.That(code).IsEqualTo(0).Because(output.ToString());
            // Shift+F10 with nothing focused opens nothing.
            await Assert.That((app.Deletes, app.Saves, app.Menus)).IsEqualTo((1, 1, 1));
            await Assert.That(new KeyChord(Keys.S, KeyModifiers.Ctrl | KeyModifiers.Shift).ToString())
                .IsEqualTo("Ctrl+Shift+S");
            await Assert.That(new KeyChord(Keys.Delete).ToAccelerator()).IsEqualTo("Delete");
            await Assert.That(new KeyChord(Keys.S, KeyModifiers.Ctrl).ToAccelerator()).IsEqualTo("<Control>s");
        }
    }

    /// <summary>
    /// Under NativeAOT: shortcuts, and opening and closing a context menu, allocate nothing once warm.
    /// </summary>
    [Test]
    [NotInParallel] // allocation counters
    public async Task ShortcutsAndMenusAllocateNothing()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var (host, app) = Make(fonts);
        using (host)
        {
            SemanticNode row = host.Find("Message 4");
            float x = row.Bounds.X + 20, y = row.Bounds.Y + 10;
            void Round()
            {
                host.Key(Keys.S, KeyModifiers.Ctrl);
                host.Key(Keys.N, KeyModifiers.Ctrl);
                host.ContextClick(x, y);
                host.Settle();
                host.Key(Keys.Escape);
                host.Settle();
            }

            for (int i = 0; i < 5; i++)
            {
                Round();
            }

            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 20; i++)
            {
                Round();
            }

            long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
            await Assert.That((app.Saves, app.Menus)).IsEqualTo((25, 25));
            await Allocations.AssertNone(bytes);
        }
    }

    [Test, NotInParallel("atspi")]
    public async Task AScreenReaderHearsTheShortcut()
    {
        if (!OperatingSystem.IsLinux())
        {
            Skip.Test("AT-SPI is Linux only");
        }

        using FontLibrary fonts = Headless.BundledFonts();
        var app = new MenuApp();
        using var host = new HeadlessHost(app, new HeadlessOptions
        {
            Width = 400,
            Height = 400,
            Fonts = fonts,
            Render = false,
            Accessibility = true,
        });
        var (code, log) = AccessibilityTests.RunAtSpi(host, "shortcuts");
        await Assert.That(code).IsEqualTo(0).Because(log);
        await Assert.That(log).Contains("OK");
        await Assert.That(app.Saves).IsEqualTo(1);
    }

    // A context menu with room on neither side of the pointer moves up until it fits, as a desktop's menus do, rather
    // than being cut short at the window's bottom with room above it.
    [Test]
    public async Task AContextMenuTallerThanTheRoomBelowMovesUpToFit()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new TallMenuApp();
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 560, Height = 360, Fonts = fonts });
        host.Settle();
        host.ContextClick(120, 93);
        host.Settle();
        RectF menu = Menu(host).Bounds;
        RectF last = host.Find(TallMenuApp.Items[^1], Role.MenuItem).Bounds;
        await Assert.That(menu.Y).IsLessThan(93f).Because("moved up from the pointer");
        await Assert.That(menu.Bottom).IsLessThanOrEqualTo(360f);
        await Assert.That(last.Bottom).IsLessThanOrEqualTo(menu.Bottom);
        await Assert.That(host.Check()).IsEmpty();

        // Where it fits below, it opens at the pointer.
        host.Key(Keys.Escape);
        host.Settle();
        host.ContextClick(120, 20);
        host.Settle();
        await Assert.That(Menu(host).Bounds.Y).IsEqualTo(20f).Within(0.5f);
    }

    // A menu given a scroll takes its content's height while the window has room for it, and scrolls when it hasn't,
    // rather than shrinking to its padding.
    [Test]
    public async Task AScrollingMenuIsAsTallAsItsItemsUntilTheWindowStopsIt()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        foreach (int height in new[] { 600, 200 })
        {
            var app = new TallMenuApp { Scrolls = true };
            using var host = new HeadlessHost(app, new HeadlessOptions { Width = 560, Height = height, Fonts = fonts });
            host.Settle();
            host.ContextClick(120, 20);
            host.Settle();
            RectF menu = Menu(host).Bounds;
            RectF first = host.Find(TallMenuApp.Items[0], Role.MenuItem).Bounds;
            RectF last = host.Find(TallMenuApp.Items[^1], Role.MenuItem).Bounds;
            await Assert.That(first.Y).IsGreaterThanOrEqualTo(menu.Y);
            if (height == 600)
            {
                await Assert.That(menu.Y).IsEqualTo(20f).Within(0.5f);
                await Assert.That(last.Bottom).IsLessThanOrEqualTo(menu.Bottom).Because("as tall as its items");
                await Assert.That(menu.Bottom - last.Bottom).IsLessThan(8f);
            }
            else
            {
                await Assert.That(menu.Height).IsEqualTo(height - 8f).Within(0.5f)
                    .Because("as tall as the window lets it");
                await Assert.That(last.Bottom).IsGreaterThan(menu.Bottom).Because("the rest scrolls");
            }

            await Assert.That(host.Check()).IsEmpty();
        }
    }

    // A heading over a group of a menu's items lines up with their labels, with an icon among them or not.
    [Test]
    public async Task AMenuHeadingLinesUpWithTheItemsLabels()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        foreach (bool icons in new[] { false, true })
        {
            var app = new TallMenuApp { Icons = icons };
            using var host = new HeadlessHost(app, new HeadlessOptions { Width = 560, Height = 600, Fonts = fonts });
            host.Settle();
            host.ContextClick(120, 20);
            host.Settle();
            SemanticNode heading = host.Find("Sort by", Role.Heading);
            RectF name = host.Find("Name", Role.MenuItem).Bounds;
            await Assert.That(heading.Bounds.Y).IsGreaterThan(host.Find("Properties", Role.MenuItem).Bounds.Bottom);
            await Assert.That(heading.Bounds.Bottom).IsLessThanOrEqualTo(name.Y);
            float headingStart = TextStart(host.Elements, "Sort by");
            foreach (string item in new[] { "Open", "Extract", "Name" })
            {
                await Assert.That(headingStart).IsEqualTo(TextStart(host.Elements, item)).Within(0.5f)
                    .Because($"the heading's text starts where {item}'s does, icons {icons}");
            }

            await Assert.That(host.Check()).IsEmpty();
        }
    }

    // Where an element's text starts across the window: its box's left edge and its padding.
    private static float TextStart(IElementInspector elements, string text)
    {
        var pending = new Stack<int>();
        pending.Push(elements.InspectRoot);
        while (pending.Count > 0)
        {
            int id = pending.Pop();
            if (elements.TryInspect(id, out ElementInfo info) && info.Text == text)
            {
                return info.Bounds.X + info.Layout.Padding.Start;
            }

            for (int child = elements.InspectFirstChild(id); child >= 0; child = elements.InspectNextSibling(child))
            {
                pending.Push(child);
            }
        }

        throw new InvalidOperationException($"no element with the text {text}");
    }
}

// A row's context menu taller than the room below the pointer, with headings over its groups.
internal sealed class TallMenuApp : App<MMsg>
{
    public static readonly string[] Items =
        ["Open", "Extract", "Copy", "Move", "Delete", "Properties", "Name", "Size", "Date"];

    public bool Open, Icons, Scrolls;

    protected override void Render()
    {
        Root.Pad(8);
        using (Column().Id("files").Role(Role.Group).Label("Files").FillWidth().Grow()
            .OnContextMenu(new MMsg(MAct.Menu)))
        {
            if (Open)
            {
                Menu(CurrentUi);
            }
        }
    }

    private void Menu(Ui<MMsg> ui)
    {
        using (Container<MMsg> menu = ui.ContextMenu(id: "menu").OnDismiss(new MMsg(MAct.CloseMenu)))
        {
            if (Scrolls)
            {
                menu.Scroll(ScrollMode.Vertical);
            }

            for (int i = 0; i < Items.Length; i++)
            {
                if (i == 6)
                {
                    ui.MenuSeparator(id: "gap");
                    ui.MenuHeading("Sort by", id: "sort");
                }

                VectorPath? icon = Icons && i == 0 ? CushtyUI.Tests.Icons.Star : null;
                ui.MenuItem(Items[i], new MMsg(MAct.Archive, i), icon: icon, id: i);
            }
        }
    }

    protected override void Update(UiContext ui, MMsg message) => Open = message.Act == MAct.Menu;
}
