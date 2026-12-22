using GpuCs.Hosting;
using GpuCs.Text.FreeType;
using GpuCs.UI;

namespace GpuCs.Tests;

/// <summary>A part that drags inside something focusable, and an element that both drags and clicks.</summary>
public class DragHandleTests
{
    private enum Act { Drag, Click }

    private sealed class CardApp : App<Act>
    {
        public readonly PointerDrag Edge = new();
        public readonly PointerDrag Block = new();
        public int Clicks;

        protected override void Render()
        {
            Root.Fill(Colors.Background).Pad(20).Gap(20);
            using (Column(id: 1, label: "Card").Size(120, 80).OnClick(Act.Click))
            {
                Box(label: "Edge", role: Role.Image).Height(20).FillWidth().OnDrag(Edge, Act.Drag);
                Text("Meeting");
            }

            Box(id: 2, label: "Block", role: Role.Button).Size(80).OnDrag(Block, Act.Drag).OnClick(Act.Click);
        }

        protected override void Update(UiContext ui, Act message)
        {
            if (message == Act.Click)
            {
                Clicks++;
            }
        }
    }

    [Test]
    public async Task PressingAHandleFocusesWhatItIsIn()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new CardApp();
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 300, Height = 300, Fonts = fonts });
        host.Settle();
        host.PointerDown(60, 30);
        await Assert.That(host.Focused?.Name).IsEqualTo("Card");
        host.PointerUp(60, 30);

        // And it stays there when it was there already.
        host.Focus("Card", Role.Button);
        host.PointerDown(60, 30);
        await Assert.That(host.Focused?.Name).IsEqualTo("Card");
        host.PointerUp(60, 30);
        await Assert.That(app.Clicks).IsEqualTo(0);
    }

    [Test]
    [Arguments(2f, 1)]
    [Arguments(30f, 0)]
    public async Task ADragIsNoClickButAPressThatHardlyMovesIs(float distance, int clicks)
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new CardApp();
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 300, Height = 300, Fonts = fonts });
        host.Settle();
        host.PointerDown(60, 160);
        host.PointerMove(60 + distance, 160);
        host.Settle();
        host.PointerMove(61, 160); // back where it was pressed
        host.PointerUp(61, 160);
        host.Settle();
        await Assert.That(app.Clicks).IsEqualTo(clicks);
        await Assert.That(app.Block.Phase).IsEqualTo(DragPhase.Up);
    }
}
