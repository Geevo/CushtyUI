using GpuCs.Desktop;
using GpuCs.Text.FreeType;
using GpuCs.UI;

namespace GpuCs.Tests;

public class SubmenuHoverTests
{
    private static readonly string[] Subs = ["Size", "Align", "Colour"];

    // An open menu of three submenus side by side and a plain item; one submenu open at a time, by index.
    private sealed class SubsApp : UiApp<SubMsg>
    {
        public int Sub = -1, Opens, Closes;
        public string Inside = "Inside";
        protected override void Render(Ui<SubMsg> ui)
        {
            ui.Root.Fill(ui.Theme.Background);
            using (ui.Box().Key(1).Absolute(20, 20).Size(80, 28).Begin())
            using (ui.Menu().Key(2).OnDismiss(new SubMsg(2)).Begin())
            {
                for (int i = 0; i < Subs.Length; i++)
                {
                    using (ui.SubMenu(Sub == i, new SubMsg(Sub == i ? 0 : 1, i), Subs[i]).Key(i + 1).Begin())
                    {
                        if (Sub == i)
                        {
                            using (ui.Menu(PopupPlacement.Right).OnDismiss(new SubMsg(0)).Begin())
                            {
                                ui.MenuItem(new SubMsg(2), Inside).Key(1);
                            }
                        }
                    }
                }

                ui.MenuItem(new SubMsg(2), "Plain").Key(9);
            }
        }
        protected override void Update(UiContext ui, SubMsg message)
        {
            if (message.Act == 1)
            {
                Sub = message.Arg;
                Opens++;
            }
            else if (message.Act == 0)
            {
                Sub = -1;
                Closes++;
            }
        }
    }

    private static void MoveOver(HeadlessHost host, string name, Role role)
    {
        SemanticNode node = host.Find(name, role);
        host.PointerMove(node.Bounds.X + node.Bounds.Width / 2, node.Bounds.Y + node.Bounds.Height / 2);
    }

    // A submenu with room for it on neither side of its menu is laid over the menu against the window's edge on the
    // side with more room, whole, rather than cut to the room on that side.
    [Test]
    public async Task ASubmenuThatFitsOnNeitherSideIsLaidOverItsMenu()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new SubsApp { Inside = "An item far too wide for the room beside its menu" };
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 400, Height = 320, Fonts = fonts });
        host.Settle();
        MoveOver(host, "Size", Role.MenuItem);
        host.Advance(0.4);
        host.Settle();
        RectF parent = host.Find("Size", Role.MenuItem).Bounds;
        RectF inside = host.Find(app.Inside, Role.MenuItem).Bounds;
        await Assert.That(inside.X).IsLessThan(parent.Right).Because("over its menu");
        await Assert.That(inside.Right).IsLessThanOrEqualTo(400f);
        await Assert.That(host.Check()).IsEmpty();
    }

    [Test]
    public async Task RestingOnTheNextSubmenuItemClosesTheOpenOneAndOpensIt()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new SubsApp();
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 480, Height = 320, Fonts = fonts });
        host.Settle();
        MoveOver(host, "Size", Role.MenuItem);
        host.Advance(0.4);
        host.Settle();
        await Assert.That(app.Sub).IsEqualTo(0);

        // Each submenu item rested on opens its own, closing the one before, in one rest.
        for (int i = 1; i < Subs.Length; i++)
        {
            MoveOver(host, Subs[i], Role.MenuItem);
            host.Advance(0.4);
            host.Settle();
            await Assert.That(app.Sub).IsEqualTo(i);
            await Assert.That(host.Find(Subs[i], Role.MenuItem).Is(SemanticState.Expanded)).IsTrue();
            await Assert.That(host.Find(Subs[i - 1], Role.MenuItem).Is(SemanticState.Expanded)).IsFalse();
        }

        MoveOver(host, "Size", Role.MenuItem);
        host.Advance(0.4);
        host.Settle();
        await Assert.That(app.Sub).IsEqualTo(0);
        await Assert.That(app.Opens).IsEqualTo(4);
        await Assert.That(app.Closes).IsEqualTo(3);

        // A plain item only closes it.
        MoveOver(host, "Plain", Role.MenuItem);
        host.Advance(0.4);
        host.Settle();
        await Assert.That(app.Sub).IsEqualTo(-1);
        await Assert.That(app.Opens).IsEqualTo(4);
    }
}
