using CushtyUI.Hosting;
using CushtyUI.Platform;
using CushtyUI.Text.FreeType;

namespace CushtyUI.Tests;

/// <summary>A part that drags inside something focusable, and an element that both drags and clicks.</summary>
public class DragHandleTests
{
    private enum Act { Drag, Click }

    private sealed class CardApp : App<Act>
    {
        public readonly PointerDrag Edge = new();
        public PointerDrag Block { get; init; } = new();
        public int Clicks;

        protected override void Render()
        {
            Root.Fill(Colors.Background).Pad(20).Gap(20);
            using (Column(id: 1, label: "Card").Size(120, 80).OnClick(Act.Click))
            {
                Box(label: "Edge", role: Role.Image).Height(20).FillWidth().OnDrag(Edge, Act.Drag);
                Text("Meeting");
            }

            Box(id: 2, label: "Block", role: Role.Button).Size(80)
                .OnDrag(Block, Act.Drag).OnClick(Act.Click)
                .OnMiddleClick(Act.Click).OnContextMenu(Act.Click);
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

    [Test]
    public async Task ByDefaultOnlyTheMainButtonDrags()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new CardApp();
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 300, Height = 300, Fonts = fonts });
        host.Settle();
        host.ContextClick("Block");
        host.MiddleClick("Block");
        await Assert.That(app.Clicks).IsEqualTo(2);
        await Assert.That(app.Block.Button).IsEqualTo(PointerButton.None);
        host.PointerDown(60, 160);
        await Assert.That(app.Block.Button).IsEqualTo(PointerButton.Left);
        host.PointerUp(60, 160);
    }

    [Test]
    [Arguments(PointerButton.Middle)]
    [Arguments(PointerButton.Right)]
    [Arguments(PointerButton.Back)]
    [Arguments(PointerButton.Forward)]
    public async Task OnlyTheButtonThatStartedTheDragCanEndIt(PointerButton button)
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new CardApp { Block = new PointerDrag(PointerButton.Left, button) };
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 300, Height = 300, Fonts = fonts });
        host.Settle();
        await Assert.That(app.Block.Button).IsEqualTo(PointerButton.None);
        var press = new PlatformEvent
        {
            Kind = PlatformEventKind.PointerDown,
            Button = button,
            X = 60,
            Y = 160,
            Modifiers = KeyModifiers.Shift,
        };
        host.Post(press);
        host.Pump();
        await Assert.That(app.Block.Phase).IsEqualTo(DragPhase.Down);
        await Assert.That(app.Block.Button).IsEqualTo(button);

        host.Click(60, 160);
        host.PointerMove(61, 160);
        await Assert.That(app.Block.Phase).IsEqualTo(DragPhase.Move);
        await Assert.That(app.Block.Button).IsEqualTo(button);
        await Assert.That(app.Block.Modifiers).IsEqualTo(KeyModifiers.Shift);

        host.Post(press with { Kind = PlatformEventKind.PointerUp, Modifiers = KeyModifiers.None });
        host.Pump();
        await Assert.That(app.Block.Phase).IsEqualTo(DragPhase.Up);
        await Assert.That(app.Block.Button).IsEqualTo(button);
        await Assert.That(app.Clicks).IsEqualTo(0);

        host.PointerDown(60, 160);
        host.Key(Keys.Escape);
        await Assert.That(app.Block.Cancelled).IsTrue();
        await Assert.That(app.Block.Button).IsEqualTo(PointerButton.Left);
    }

    private sealed class BandApp : App<Act>
    {
        public readonly PointerDrag Band = new();
        public readonly PointerDrag Knob = new();
        public int Clicks;

        protected override void Render()
        {
            using (Column(label: "Area").Grow().Pad(20).Gap(20).ItemsStart().OnDrag(Band, Act.Drag))
            {
                Button("Save", Act.Click);
                Box(id: "tile", label: "Tile", role: Role.Option).Size(60).OnClick(Act.Click);
                Box(id: "moved", label: "Moved", role: Role.Option).Size(60).Draggable(1);
                Box(id: "knob", label: "Knob", role: Role.Image).Size(60).OnDrag(Knob, Act.Drag);
                Text("Notes");
            }
        }

        protected override void Update(UiContext ui, Act message)
        {
            if (message == Act.Click)
            {
                Clicks++;
            }
        }
    }

    // A pane drawing a selection box took every press in it, so nothing in it could be clicked or dragged.
    [Test]
    [Arguments("Save", 1, false)]
    [Arguments("Tile", 1, false)]
    [Arguments("Moved", 0, false)]
    [Arguments("Knob", 0, false)]
    [Arguments("Notes", 0, true)]
    public async Task APressOnAControlInADraggedPaneIsTheControls(string name, int clicks, bool drags)
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new BandApp();
        using var host = new HeadlessHost(
            app, new HeadlessOptions { Width = 300, Height = 400, Fonts = fonts, Render = false });
        host.Settle();
        RectF at = host.Find(name).Bounds;
        host.PointerDown(at.Center.X, at.Center.Y);
        host.Settle();
        await Assert.That(app.Band.Phase != DragPhase.Up).IsEqualTo(drags);
        host.PointerUp(at.Center.X, at.Center.Y);
        host.Settle();
        await Assert.That(app.Clicks).IsEqualTo(clicks);
    }
}
