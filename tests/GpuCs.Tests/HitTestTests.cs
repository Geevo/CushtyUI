using GpuCs.Hosting;
using GpuCs.Text.FreeType;
using GpuCs.UI;

namespace GpuCs.Tests;

// HitTest(false): a shade, a badge or a glow drawn over a control lets the pointer through to it, and what's inside
// such an element does too. It is still drawn and read, and taking hits again blocks the control again.
public class HitTestTests
{
    private sealed class ShadeApp : App<SubMsg>
    {
        public bool ShadeTakesHits;
        public bool ShadeHoldsABox;
        public bool ShadeIsClear;
        public int Clicks;

        protected override void Render()
        {
            Theme theme = Colors;
            ColorF? shade = ShadeIsClear ? null : theme.Scrim;
            Root.AlignItems(Align.Start);
            using (Column(id: 1).Width(200).Height(60))
            {
                Box(id: 1, role: Role.Button, label: "Save")
                    .Width(200).Height(60)
                    .Fill(theme.AccentFill)
                    .OnClick(new SubMsg(1));
                using (Column(id: 2, role: Role.Status, label: "3 new")
                    .Width(200).Height(60).Absolute(0, 0)
                    .Fill(shade)
                    .HitTest(ShadeTakesHits))
                {
                    if (ShadeHoldsABox)
                    {
                        Box(id: 1).Width(200).Height(60).Fill(shade);
                    }
                }
            }
        }

        protected override void Update(UiContext ui, SubMsg message)
        {
            Clicks++;
        }
    }

    // A styled paragraph lying over a button, its spans kept from render to render once given.
    private sealed class StyledShadeApp : App<SubMsg>
    {
        private static readonly StyledText Note = new("three new mails here", [new(0, 5, 0), new(10, 5, 1)]);

        public bool NoteTakesHits = true;
        public int Clicks;

        protected override void Render()
        {
            Theme theme = Colors;
            ReadOnlySpan<SpanLook> looks = [new(theme.Accent), new(Bold: true)];
            Root.AlignItems(Align.Start);
            using (Column(id: 1).Width(200).Height(60))
            {
                Box(id: 1, role: Role.Button, label: "Save")
                    .Width(200).Height(60)
                    .Fill(theme.AccentFill)
                    .OnClick(new SubMsg(1));
                Paragraph(Note, looks, id: 2)
                    .Width(200).Height(60).Absolute(0, 0)
                    .HitTest(NoteTakesHits);
            }
        }

        protected override void Update(UiContext ui, SubMsg message)
        {
            Clicks++;
        }
    }

    private static void Click(HeadlessHost host, float x = 100, float y = 30)
    {
        host.PointerMove(x, y);
        host.PointerDown(x, y);
        host.PointerUp(x, y);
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
        await Assert.That(host.Dump(0)).DoesNotContain("3 new"); // no length at all: only how long it is
        SemanticNode note = host.Semantics().First(node => node.Name.Contains("3 new"));
        await Assert.That(note.State.HasFlag(SemanticState.Visible)).IsTrue();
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

    // A styled paragraph keeps its spans while its text and looks are the same, and they had kept taking hits
    // after the paragraph stopped: a click over its text, through it to the button, still didn't reach it.
    [Test]
    public async Task AStyledParagraphThatStopsTakingHitsLetsAClickThroughOverItsSpans()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new StyledShadeApp();
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 400, Height = 200, Fonts = fonts });
        host.Settle();
        Click(host, 20, 30);
        await Assert.That(app.Clicks).IsEqualTo(0);

        app.NoteTakesHits = false;
        app.Invalidate();
        host.Settle();
        Click(host, 20, 30);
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

    // A row's buttons shown on hover are away while it isn't pointed at, so the row under them has the click there.
    [Test]
    public async Task CheckLeavesButtonsShownOnHoverAlone()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        using HeadlessHost host = CommandTests.Open(new HoverToolsApp(), fonts);
        host.Settle();
        await Assert.That(host.Check().FindAll(problem => problem.Code == "covered")).IsEmpty();
    }
}

internal sealed partial class HoverToolsApp : App
{
    protected override void Render()
    {
        using (Row().Height(40))
        {
            Text("Today");
        }

        using (Row(role: Role.Article, label: "Message").Height(60).Focusable().HoverFill(Colors.Hover))
        {
            using (Row().Pin(Align.End, Align.Start, -12, -34).ShowOnHover())
            {
                Button("React", NoneCommand);
            }
        }
    }

    [Command]
    private void None()
    {
    }
}
