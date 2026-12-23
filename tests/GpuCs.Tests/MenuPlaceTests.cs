using GpuCs.Hosting;
using GpuCs.Platform;
using GpuCs.Text.FreeType;
using GpuCs.UI;

namespace GpuCs.Tests;

/// <summary>A context menu a button opens, with an item that leaves it open.</summary>
public sealed partial class ButtonMenuApp : App
{
    private bool _open;
    private bool _pinned;

    protected override void Render()
    {
        using (Content("Menu").PadX(120).PadY(80))
        {
            Button("More", OpenCommand);
            if (_open)
            {
                using (ContextMenu().OnDismiss(CloseCommand))
                {
                    MenuItem("Copy", CloseCommand);
                    MenuCheck("Pinned", _pinned, PinCommand);
                }
            }
        }
    }

    [Command]
    private void Open() => _open = true;

    [Command]
    private void Close() => _open = false;

    [Command]
    private void Pin() => _pinned = !_pinned;
}

public class MenuPlaceTests
{
    private static RectF Menu(HeadlessHost host) => host.Semantics().First(node => node.Role == Role.Menu).Bounds;

    // A context menu opened by a click was put where the last right click was: the window's corner with none before.
    [Test]
    public async Task AMenuAClickOpensIsWhereTheClickWas()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        using HeadlessHost host = CommandTests.Open(new ButtonMenuApp(), fonts);
        host.Settle();
        RectF more = host.Find("More", Role.Button).Bounds;
        host.Click(more.Center.X, more.Center.Y);
        host.Settle();
        RectF menu = Menu(host);
        await Assert.That(menu.X).IsEqualTo(more.Center.X).Within(1f);
        await Assert.That(menu.Y).IsEqualTo(more.Center.Y).Within(1f);

        // An item that leaves it open leaves it where it is.
        RectF pinned = host.Find("Pinned").Bounds;
        host.Click(pinned.Center.X, pinned.Center.Y);
        host.Settle();
        await Assert.That(Menu(host)).IsEqualTo(menu);
    }

    [Test]
    public async Task AMenuEnterOpensIsUnderTheButton()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        using HeadlessHost host = CommandTests.Open(new ButtonMenuApp(), fonts);
        host.Settle();
        host.Key(Keys.Tab);
        host.Key(Keys.Enter);
        host.Settle();
        RectF more = host.Find("More", Role.Button).Bounds;
        RectF menu = Menu(host);
        await Assert.That(menu.X).IsEqualTo(more.X).Within(1f);
        await Assert.That(menu.Y).IsEqualTo(more.Bottom).Within(1f);
    }

    // Where it was opened is past the edge of a window made smaller since, and the menu went out there with it.
    [Test]
    public async Task AMenuStaysInAWindowMadeSmaller()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        using HeadlessHost host = CommandTests.Open(new ButtonMenuApp(), fonts);
        host.Settle();
        RectF more = host.Find("More", Role.Button).Bounds;
        host.Click(more.Center.X, more.Center.Y);
        host.Settle();
        float height = more.Center.Y - 6;
        host.Resize((int)Menu(host).Right + 40, (int)height);
        host.Settle();
        RectF menu = Menu(host);
        await Assert.That(menu.Y).IsGreaterThanOrEqualTo(0f);
        await Assert.That(menu.Bottom).IsLessThanOrEqualTo(height);
    }
}
