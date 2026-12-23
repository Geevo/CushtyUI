using GpuCs.Hosting;
using GpuCs.Platform;
using GpuCs.Text;
using GpuCs.Text.FreeType;
using GpuCs.UI;

namespace GpuCs.Tests;

// A page that talks while F8 is held, moves while Left is, and has a field to type in.
internal sealed partial class HeldKeyApp : App
{
    public readonly TextEditor Note = new();
    public int Talks, Stops, SpacesLetGo;
    public bool ShowsTalk = true;
    public bool StopsFocus;

    protected override void Render()
    {
        using (Column().Pad(16).Gap(8).OnKeyUp(Keys.Space, SpaceUpCommand))
        {
            if (ShowsTalk)
            {
                Button("Talk", NothingCommand)
                    .OnKey(Keys.F8, TalkCommand)
                    .OnKeyUp(Keys.F8, StopCommand);
            }

            Button("Other", NothingCommand, id: "other");
            TextField(Note, "Note");
            Text(KeyHeld(Keys.Left) ? "moving" : "still");
        }
    }

    [Command]
    private void Nothing()
    {
    }

    [Command]
    private void Talk()
    {
        Talks++;
        if (StopsFocus)
        {
            Focus("other");
        }
    }

    [Command]
    private void Stop() => Stops++;

    [Command]
    private void SpaceUp() => SpacesLetGo++;
}

public class HeldKeyTests
{
    private static HeadlessHost Open(HeldKeyApp app, FontLibrary fonts)
    {
        var host = new HeadlessHost(app, new HeadlessOptions { Width = 300, Height = 240, Fonts = fonts });
        host.Settle();
        host.Key(Keys.Tab);
        host.Settle();
        return host;
    }

    // Letting go was told to no one: every platform sent it and the page had no way to hear it.
    [Test]
    public async Task AKeyLetGoRunsItsCommandOnceAPress()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new HeldKeyApp();
        using HeadlessHost host = Open(app, fonts);
        host.KeyDown(Keys.F8);
        host.KeyDown(Keys.F8);
        host.KeyDown(Keys.F8);
        await Assert.That(app.Talks).IsEqualTo(3).Because("a held key repeats");
        await Assert.That(app.Stops).IsEqualTo(0);
        host.KeyUp(Keys.F8, KeyModifiers.Shift);
        await Assert.That(app.Stops).IsEqualTo(1).Because("with whatever modifiers");
        host.KeyUp(Keys.F8);
        await Assert.That(app.Stops).IsEqualTo(1);
        host.Key(Keys.F8);
        await Assert.That(app.Stops).IsEqualTo(2);
    }

    [Test]
    public async Task AKeyIsLetGoWhereItWasPressed()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new HeldKeyApp { StopsFocus = true };
        using HeadlessHost host = Open(app, fonts);
        host.KeyDown(Keys.F8);
        host.Settle();
        await Assert.That(host.Find("Other", Role.Button).Is(SemanticState.Focused)).IsTrue();
        host.KeyUp(Keys.F8);
        await Assert.That(app.Stops).IsEqualTo(1).Because("the focus going elsewhere leaves nothing stuck on");

        // And pressed elsewhere, it isn't this button's to let go.
        host.Key(Keys.F8);
        await Assert.That(app.Stops).IsEqualTo(1);
    }

    [Test]
    public async Task TheWindowLosingTheKeyboardLetsGoOfEveryKey()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new HeldKeyApp();
        using HeadlessHost host = Open(app, fonts);
        host.KeyDown(Keys.F8);
        host.KeyDown(Keys.Left);
        await Assert.That(app.KeyHeld(Keys.Left)).IsTrue();
        host.SetWindowActive(false);
        host.Settle();
        await Assert.That(app.Stops).IsEqualTo(1);
        await Assert.That(app.KeyHeld(Keys.Left)).IsFalse();
        host.KeyUp(Keys.F8);
        await Assert.That(app.Stops).IsEqualTo(1);
    }

    [Test]
    public async Task APageReadingAHeldKeyRendersAsItGoesDownAndUp()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new HeldKeyApp();
        using HeadlessHost host = Open(app, fonts);
        _ = host.Find("still");
        host.KeyDown(Keys.Left);
        host.Settle();
        _ = host.Find("moving");
        host.KeyUp(Keys.Left);
        host.Settle();
        _ = host.Find("still");
        await Assert.That(app.KeyHeld(Keys.Left)).IsFalse();
    }

    // Space typed into the field is the field's, and one pressed on a button is let go by the column round it.
    [Test]
    public async Task AKeyAFieldTypedIsNotLetGoByThePage()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new HeldKeyApp();
        using HeadlessHost host = Open(app, fonts);
        host.Key(Keys.Space);
        await Assert.That(app.SpacesLetGo).IsEqualTo(1);
        host.Click("Note", Role.TextField);
        host.Settle();
        host.Key(Keys.Space);
        await Assert.That(app.SpacesLetGo).IsEqualTo(1);
    }

    [Test]
    public async Task AnElementGoneByThenHearsNothing()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new HeldKeyApp();
        using HeadlessHost host = Open(app, fonts);
        host.KeyDown(Keys.F8);
        app.ShowsTalk = false;
        app.Invalidate();
        host.Settle();
        host.KeyUp(Keys.F8);
        await Assert.That(app.Stops).IsEqualTo(0);
    }

    [Test]
    public async Task AScriptHoldsAndReleasesAKeyAndActionsNamesTheRelease()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new HeldKeyApp();
        using HeadlessHost host = Open(app, fonts);
        string said = HeadlessScriptTests.Run(host, "key left hold\nexpect \"moving\" visible\nkey left release\n"
            + "expect \"still\" visible\nactions \"Talk\"");
        await Assert.That(said).DoesNotContain("error");
        await Assert.That(said).Contains("F8 let go");
        await Assert.That(HeadlessScriptTests.Run(host, "key left up")).Contains("takes hold, release or nosettle");
    }

    [Test, NotInParallel] // allocation counters, in a no-GC region
    public async Task HoldingAndLettingGoAllocatesNothing()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new HeldKeyApp();
        using HeadlessHost host = Open(app, fonts);
        void Round()
        {
            host.KeyDown(Keys.F8);
            host.KeyDown(Keys.Left);
            host.KeyUp(Keys.F8);
            host.KeyUp(Keys.Left);
            host.Settle();
        }

        for (int i = 0; i < 10; i++)
        {
            Round();
        }

        long bytes;
        using (NoGc.Region())
        {
            long before = GC.GetAllocatedBytesForCurrentThread();
            Round();
            Round();
            bytes = GC.GetAllocatedBytesForCurrentThread() - before;
        }

        await Allocations.AssertNone(bytes);
    }
}
