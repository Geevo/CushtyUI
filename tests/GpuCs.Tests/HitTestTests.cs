using GpuCs.Desktop;
using GpuCs.Text.FreeType;
using GpuCs.UI;

namespace GpuCs.Tests;

// HitTest(false): a shade, a badge or a glow drawn over a control lets the pointer through to it, and what's inside
// such an element does too. It is still drawn and read, and taking hits again blocks the control again.
public class HitTestTests
{
    private sealed class ShadeApp : UiApp<SubMsg>
    {
        public bool ShadeTakesHits;
        public bool ShadeHoldsABox;
        public bool ShadeIsClear;
        public int Clicks;

        protected override void Render(Ui<SubMsg> ui)
        {
            Theme theme = ui.Theme;
            ColorF? shade = ShadeIsClear ? null : theme.Scrim;
            ui.Root.AlignItems(Align.Start);
            using (ui.Column(key: 1, width: 200, height: 60))
            {
                ui.Box(
                    key: 1, role: Role.Button, label: "Save",
                    width: 200, height: 60,
                    fill: theme.AccentFill,
                    onClick: new SubMsg(1));
                using (ui.Column(
                    key: 2, role: Role.Status, label: "3 new",
                    absolute: (0, 0), width: 200, height: 60,
                    fill: shade,
                    hitTest: ShadeTakesHits))
                {
                    if (ShadeHoldsABox)
                    {
                        ui.Box(key: 1, width: 200, height: 60, fill: shade);
                    }
                }
            }
        }

        protected override void Update(UiContext ui, SubMsg message)
        {
            Clicks++;
        }
    }

    private static void Click(HeadlessHost host)
    {
        host.PointerMove(100, 30);
        host.PointerDown(100, 30);
        host.PointerUp(100, 30);
        host.Settle();
    }

    [Test]
    public async Task AClickGoesThroughAShadeThatTakesNoHits()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new ShadeApp();
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 400, Height = 200, Fonts = fonts });
        host.Settle();
        Click(host);
        await Assert.That(app.Clicks).IsEqualTo(1);
        await Assert.That(host.Snapshot.HitTest(100, 30)).IsEqualTo(host.Find("Save", Role.Button).VisualId);
        // Still drawn and still read, and the tree says the pointer goes through it.
        await Assert.That(host.Dump()).Contains("3 new");
        await Assert.That(host.ElementDump()).Contains("nohit");
    }

    [Test]
    public async Task WhatIsInAShadeThatTakesNoHitsTakesNoneEither()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new ShadeApp { ShadeHoldsABox = true };
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 400, Height = 200, Fonts = fonts });
        host.Settle();
        Click(host);
        await Assert.That(app.Clicks).IsEqualTo(1);
    }

    [Test]
    public async Task AShadeThatTakesHitsAgainBlocksTheButtonAgain()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new ShadeApp { ShadeHoldsABox = true, ShadeTakesHits = true };
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 400, Height = 200, Fonts = fonts });
        host.Settle();
        Click(host);
        await Assert.That(app.Clicks).IsEqualTo(0);

        app.ShadeTakesHits = false;
        app.Invalidate();
        host.Settle();
        Click(host);
        await Assert.That(app.Clicks).IsEqualTo(1);

        app.ShadeTakesHits = true;
        app.Invalidate();
        host.Settle();
        Click(host);
        await Assert.That(app.Clicks).IsEqualTo(1);
    }

    // check finds a box that draws nothing lying over a control, the one to give HitTest(false), and not one that
    // draws: what is drawn over a control is seen, and meant.
    [Test]
    [Arguments(true, false, true)]
    [Arguments(true, true, true)]
    [Arguments(false, false, false)]
    [Arguments(true, false, false)]
    public async Task CheckFindsAClearBoxThatTakesAControlsClicks(bool takesHits, bool holdsABox, bool clear)
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new ShadeApp { ShadeTakesHits = takesHits, ShadeHoldsABox = holdsABox, ShadeIsClear = clear };
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 400, Height = 200, Fonts = fonts });
        host.Settle();
        List<ElementProblem> covered = host.Check().FindAll(problem => problem.Code == "covered");
        if (takesHits && clear)
        {
            await Assert.That(covered.Count).IsEqualTo(1);
            await Assert.That(covered[0].Element).Contains("3 new");
            await Assert.That(covered[0].Message).Contains("Save");
            await Assert.That(covered[0].Fix).Contains("hitTest: false");
            await Assert.That(covered[0].SourceFile).EndsWith("HitTestTests.cs");
        }
        else
        {
            await Assert.That(covered).IsEmpty();
        }
    }
}
