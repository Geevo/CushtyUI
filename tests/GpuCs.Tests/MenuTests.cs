using System.Numerics;
using GpuCs.Compositing;
using GpuCs.Desktop;
using GpuCs.Imaging;
using GpuCs.Motion;
using GpuCs.Platform;
using GpuCs.Scene;
using GpuCs.Text.FreeType;
using GpuCs.UI;
using SceneT = GpuCs.Scene.Scene;

namespace GpuCs.Tests;

public class MenuTests
{
    private static readonly VectorPath Plus = VectorPath.Parse("M12 5v14M5 12h14").WithStroke(2, LineCap.Round, LineJoin.Round);

    // An open menu: an item with an icon and a shortcut, an item with neither icon, a check item, and a submenu with an icon.
    private sealed class IconMenuApp(bool icons) : UiApp<Msg>
    {
        public ElementTree<Msg> T => Tree;
        protected override void Render(Ui<Msg> ui)
        {
            ui.Root.Fill(ui.Theme.Background);
            using (ui.Box().Key(1).Absolute(20, 20).Size(80, 28).Begin())
            using (ui.Menu().Key(2).OnDismiss(Msg.None).Begin())
            {
                ui.MenuItem(Msg.Toggle, "New", new KeyChord(Keys.N, KeyModifiers.Ctrl), icons ? Plus : null).Key(1);
                ui.MenuItem(Msg.Remove, "Quit", new KeyChord(Keys.Q, KeyModifiers.Ctrl)).Key(2);
                ui.MenuCheck(true, Msg.Inner, "Wrap lines", new KeyChord(Keys.W, KeyModifiers.Ctrl | KeyModifiers.Shift)).Key(3);
                using (ui.SubMenu(false, Msg.Toggle, "Theme", icons ? Plus : null).Key(4))
                {
                }
            }
        }
        protected override void Update(UiContext ui, Msg message) { }
    }

    private static RectF At(HeadlessHost host, IconMenuApp app, int visual)
    {
        host.Compositor.TryGetBounds(visual, host.Now, out RectF r);
        return r;
    }

    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task AMenuLinesUpItsLabelsAndShortcutsWithAndWithoutIcons(bool icons)
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new IconMenuApp(icons);
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 480, Height = 320, Fonts = fonts });
        host.Settle();
        ElementTree<Msg> t = app.T;
        int menu = t.FindChild(t.FindChild(ElementTree<Msg>.RootVisualId, 1), 2);
        int newItem = t.FindChild(menu, 1), quit = t.FindChild(menu, 2), wrap = t.FindChild(menu, 3), theme = t.FindChild(menu, 4);

        // An item with an icon holds a row of the icon and the label; one without holds the label.
        int newLabel = icons ? t.ChildAt(t.ChildAt(newItem, 0), 1) : t.ChildAt(newItem, 0);
        int themeLabel = icons ? t.ChildAt(t.ChildAt(theme, 0), 1) : t.ChildAt(theme, 0);
        float x = At(host, app, newLabel).X;
        await Assert.That(At(host, app, t.ChildAt(quit, 0)).X).IsEqualTo(x).Within(0.01f);
        await Assert.That(At(host, app, t.ChildAt(wrap, 0)).X).IsEqualTo(x).Within(0.01f);
        await Assert.That(At(host, app, themeLabel).X).IsEqualTo(x).Within(0.01f);
        if (icons)
            await Assert.That(x - At(host, app, newItem).X).IsGreaterThan(30f); // past the icon
        else
            await Assert.That(x - At(host, app, newItem).X).IsLessThan(14f);

        // Every shortcut ends at one edge, the check item's too, whose check mark sits past it.
        float right = At(host, app, t.ChildAt(wrap, 1)).Right;
        await Assert.That(At(host, app, t.ChildAt(newItem, 1)).Right).IsEqualTo(right).Within(0.01f);
        await Assert.That(At(host, app, t.ChildAt(quit, 1)).Right).IsEqualTo(right).Within(0.01f);

        // The icon is decoration: the item reads as its label.
        await Assert.That(host.Find("New", Role.MenuItem).Name).IsEqualTo("New");
        await Assert.That(host.Find("Theme", Role.MenuItem).Name).IsEqualTo("Theme");
    }

    [Test]
    public async Task AMenuOpenedFromTheKeyboardIsNavigatedWithArrowsAndTabAndGivesFocusBack()
    {
        var host = new ControlFixtures.Host();
        var app = new ControlFixtures.KeyMenuApp();
        app.OnStart(host.Ui);
        host.Frame();
        void Key(int key, KeyModifiers mods = KeyModifiers.None)
        {
            app.OnEvent(host.Ui, new PlatformEvent { Kind = PlatformEventKind.KeyDown, Key = key, Modifiers = mods });
            app.OnEventsHandled(host.Ui);
            host.Frame();
        }
        int opener = ControlFixtures.Child(app.T, 2);
        int Item(int i) => ControlFixtures.Child(app.T, 2, 3, i);

        Key(Keys.Tab);
        await Assert.That(app.T.FocusedVisualId).IsEqualTo(opener);
        Key(Keys.Enter);
        await Assert.That(app.Open).IsTrue();
        await Assert.That(app.T.FocusedVisualId).IsEqualTo(Item(0)); // opened by keyboard: first item focused

        Key(Keys.Down);
        await Assert.That(app.T.FocusedVisualId).IsEqualTo(Item(1));
        Key(Keys.Up);
        Key(Keys.Up); // wraps
        await Assert.That(app.T.FocusedVisualId).IsEqualTo(Item(4));
        Key(Keys.Home);
        await Assert.That(app.T.FocusedVisualId).IsEqualTo(Item(0));
        Key(Keys.End);
        await Assert.That(app.T.FocusedVisualId).IsEqualTo(Item(4));
        Key(Keys.Tab); // Tab stays inside the menu
        await Assert.That(app.T.FocusedVisualId).IsEqualTo(Item(0));
        Key(Keys.Tab, KeyModifiers.Shift);
        await Assert.That(app.T.FocusedVisualId).IsEqualTo(Item(4));
        Key(Keys.Up);
        Key(Keys.Enter); // picks item 3, which closes the menu
        await Assert.That(app.Picked).IsEqualTo(1);
        await Assert.That(app.Open).IsFalse();
        await Assert.That(app.T.FocusedVisualId).IsEqualTo(opener); // focus goes back to the opener

        Key(Keys.Enter);
        Key(Keys.Escape);
        await Assert.That(app.Open).IsFalse();
        await Assert.That(app.T.FocusedVisualId).IsEqualTo(opener);
    }

    [Test]
    public async Task AMenuOpenedWithThePointerTakesFocusOnTheFirstArrowKey()
    {
        var host = new ControlFixtures.Host();
        var app = new ControlFixtures.KeyMenuApp();
        app.OnStart(host.Ui);
        host.Frame();
        RectF opener = app.T.LayoutRect(ControlFixtures.Child(app.T, 2));
        host.Send(app, PlatformEventKind.PointerDown, opener.X + 10, opener.Y + 10);
        host.Send(app, PlatformEventKind.PointerUp, opener.X + 10, opener.Y + 10);
        host.Frame();
        await Assert.That(app.Open).IsTrue();
        int openerId = ControlFixtures.Child(app.T, 2);
        await Assert.That(app.T.FocusedVisualId).IsEqualTo(openerId); // the press focused the opener, quietly: no ring

        host.Send(app, PlatformEventKind.KeyDown, 0, 0, Keys.Down);
        host.Frame();
        await Assert.That(app.T.FocusedVisualId).IsEqualTo(ControlFixtures.Child(app.T, 2, 3, 0));
        host.Send(app, PlatformEventKind.KeyDown, 0, 0, Keys.Up);
        host.Frame();
        await Assert.That(app.T.FocusedVisualId).IsEqualTo(ControlFixtures.Child(app.T, 2, 3, 4));

        host.Send(app, PlatformEventKind.KeyDown, 0, 0, Keys.Escape);
        host.Frame();
        await Assert.That(app.Open).IsFalse();
        await Assert.That(app.T.FocusedVisualId).IsEqualTo(openerId); // back on the opener the press focused
    }

    // A pick with the pointer put the focus back on the menu's opener with the ring round it, which a
    // browser shows only when the menu was used from the keyboard.
    [Test]
    public async Task AMenuPickedFromWithThePointerGivesTheFocusBackWithoutTheRing()
    {
        var host = new ControlFixtures.Host();
        var app = new ControlFixtures.KeyMenuApp();
        app.OnStart(host.Ui);
        host.Frame();
        RectF opener = app.T.LayoutRect(ControlFixtures.Child(app.T, 2));
        host.Send(app, PlatformEventKind.PointerDown, opener.X + 10, opener.Y + 10);
        host.Send(app, PlatformEventKind.PointerUp, opener.X + 10, opener.Y + 10);
        host.Frame();
        await Assert.That(app.Open).IsTrue();
        RectF item = app.T.LayoutRect(ControlFixtures.Child(app.T, 2, 3, 1));
        host.Send(app, PlatformEventKind.PointerDown, item.X + 4, item.Y + 4);
        host.Send(app, PlatformEventKind.PointerUp, item.X + 4, item.Y + 4);
        host.Frame();
        await Assert.That(app.Picked).IsEqualTo(1);
        await Assert.That(app.Open).IsFalse();
        await Assert.That(app.T.FocusedVisualId).IsEqualTo(ControlFixtures.Child(app.T, 2)); // back on the opener
        await Assert.That(app.T.FocusRingShown).IsFalse();
    }
}
