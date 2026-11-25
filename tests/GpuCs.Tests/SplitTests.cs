using GpuCs.Desktop;
using GpuCs.Diagnostics;
using GpuCs.Platform;
using GpuCs.Text.FreeType;
using GpuCs.UI;

namespace GpuCs.Tests;

public readonly record struct SplitMsg(int Kind);

internal sealed class SplitApp : UiApp<SplitMsg>
{
    public const int Width = 640, Height = 400;
    public SplitState Split = new(200, 120, 160);
    public readonly SplitState Stack = new(150, 60, 60);
    public bool Column;
    public int Moves;

    protected override void Render(Ui<SplitMsg> ui)
    {
        ui.Root.Fill(ui.Theme.Background);
        using (ui.Row().Key(1).Padding(8).Begin())
        {
            ui.Button(new SplitMsg(9), "Before").Key(1);
        }

        using (ui.Split(Split, new SplitMsg(1)).Key(2).Label("Panes").Begin())
        {
            using (ui.Column().Key(1).Fill(ui.Theme.Surface).Padding(8).Begin())
            {
                ui.Text("Left").Key(1);
            }

            if (Column)
            {
                using (ui.Split(Stack, new SplitMsg(2)).Key(2).Direction(Axis.Column).Begin())
                {
                    using (ui.Column().Key(1).Padding(8).Begin())
                    {
                        ui.Text("Top").Key(1);
                    }

                    using (ui.Column().Key(2).Padding(8).Begin())
                    {
                        ui.Text("Bottom").Key(1);
                    }
                }
            }
            else
            {
                using (ui.Column().Key(2).Padding(8).Begin())
                {
                    ui.Text("Right").Key(1);
                }
            }
        }
    }

    protected override void Update(UiContext ctx, SplitMsg msg)
    {
        if (msg.Kind is 1 or 2)
        {
            Moves++;
        }
    }
}

public class SplitTests
{
    private static HeadlessHost Open(SplitApp app, FontLibrary fonts, float scale = 1, int width = SplitApp.Width) =>
        new(app, new HeadlessOptions { Width = width, Height = SplitApp.Height, Scale = scale, Fonts = fonts });

    private static SemanticNode Divider(HeadlessHost host, int which = 0)
    {
        int seen = 0;
        foreach (SemanticNode node in host.Semantics())
        {
            if (node.Role == Role.Separator && seen++ == which)
            {
                return node;
            }
        }

        throw new InvalidOperationException("no divider\n" + host.Dump());
    }

    [Test]
    public async Task TheFirstPaneHasThePositionAndTheDividerReadsAsASeparator()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new SplitApp();
        using HeadlessHost host = Open(app, fonts);
        host.Settle();
        SemanticNode divider = Divider(host);
        await Assert.That(divider.Bounds.X).IsEqualTo(200f);
        await Assert.That(divider.Bounds.Width).IsEqualTo(Ui<SplitMsg>.DividerSize);
        await Assert.That(divider.Value).IsEqualTo("200");
        await Assert.That(divider.Min).IsEqualTo(120f);
        await Assert.That(divider.Max).IsEqualTo(SplitApp.Width - Ui<SplitMsg>.DividerSize - 160);
        await Assert.That(divider.Is(SemanticState.Focusable)).IsTrue();
        await Assert.That(host.Find("Right", Role.Text).Bounds.X).IsEqualTo(200 + Ui<SplitMsg>.DividerSize + 8);
    }

    [Test]
    public async Task DraggingTheDividerMovesItWithinTheMinimums()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new SplitApp();
        using HeadlessHost host = Open(app, fonts);
        host.Settle();
        SemanticNode divider = Divider(host);
        float y = divider.Bounds.Y + 50;
        host.PointerMove(divider.Bounds.X + 2, y);
        await Assert.That(host.TextInput.Cursor).IsEqualTo(PointerCursor.ResizeHorizontal);
        host.PointerDown(divider.Bounds.X + 2, y);
        host.PointerMove(divider.Bounds.X + 62, y);
        host.Settle();
        await Assert.That(app.Split.Position).IsEqualTo(260f);
        await Assert.That(Divider(host).Bounds.X).IsEqualTo(260f);
        host.PointerMove(10, y); // past the first pane's minimum
        host.Settle();
        await Assert.That(app.Split.Position).IsEqualTo(120f);
        host.PointerMove(SplitApp.Width - 1, y); // past the second's
        host.PointerUp(SplitApp.Width - 1, y);
        host.Settle();
        await Assert.That(app.Split.Position).IsEqualTo(SplitApp.Width - Ui<SplitMsg>.DividerSize - 160f);
        await Assert.That(app.Moves).IsGreaterThan(0);
        host.PointerMove(SplitApp.Width / 2, y - 40);
        await Assert.That(host.TextInput.Cursor).IsEqualTo(PointerCursor.Default);
    }

    [Test]
    public async Task ArrowsHomeAndEndMoveAFocusedDivider()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new SplitApp();
        using HeadlessHost host = Open(app, fonts);
        host.Settle();
        host.Key(Keys.Tab);
        host.Key(Keys.Tab);
        host.Settle();
        await Assert.That(Divider(host).Is(SemanticState.Focused)).IsTrue();
        host.Key(Keys.Right);
        host.Settle();
        await Assert.That(app.Split.Position).IsEqualTo(210f);
        host.Key(Keys.Left, KeyModifiers.Shift);
        host.Settle();
        await Assert.That(app.Split.Position).IsEqualTo(209f);
        host.Key(Keys.Home);
        host.Settle();
        await Assert.That(app.Split.Position).IsEqualTo(120f);
        host.Key(Keys.End);
        host.Settle();
        await Assert.That(Divider(host).Value).IsEqualTo($"{SplitApp.Width - Ui<SplitMsg>.DividerSize - 160}");
        host.Key(Keys.Up); // across a side-by-side split: not its key
        host.Settle();
        await Assert.That(app.Split.Position).IsEqualTo(SplitApp.Width - Ui<SplitMsg>.DividerSize - 160f);
    }

    [Test]
    public async Task AStackedSplitMovesUpAndDown()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new SplitApp { Column = true };
        using HeadlessHost host = Open(app, fonts);
        host.Settle();
        SemanticNode divider = Divider(host, 1);
        await Assert.That(divider.Bounds.Height).IsEqualTo(Ui<SplitMsg>.DividerSize);
        float x = divider.Bounds.X + 40;
        host.PointerMove(x, divider.Bounds.Y + 2);
        await Assert.That(host.TextInput.Cursor).IsEqualTo(PointerCursor.ResizeVertical);
        host.PointerDown(x, divider.Bounds.Y + 2);
        host.PointerMove(x, divider.Bounds.Y + 32);
        host.PointerUp(x, divider.Bounds.Y + 32);
        host.Settle();
        await Assert.That(app.Stack.Position).IsEqualTo(180f);
        await Assert.That(host.Find("Bottom", Role.Text).Bounds.Y).IsGreaterThan(Divider(host, 1).Bounds.Bottom);
    }

    [Test]
    public async Task ANarrowWindowKeepsTheSecondPaneAtItsMinimumAndTheSizeComesBack()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new SplitApp();
        app.Split.Position = 420;
        using HeadlessHost host = Open(app, fonts, width: 480);
        host.Settle();
        await Assert.That(Divider(host).Bounds.X).IsEqualTo(480 - Ui<SplitMsg>.DividerSize - 160f);
        await Assert.That(app.Split.Position).IsEqualTo(420f);
    }

    // A preview pane beside a list is 320 px, dragged between 220 and 900, and keeps its size as the window grows,
    // the list taking the rest: Position sized only the first pane, which grew with the window, and had no maximum.
    [Test]
    public async Task ASplitCanSizeItsSecondPaneAndKeepEachUnderItsMaximum()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new SplitApp();
        app.Split = new SplitState(
            position: 320, minFirst: 120, minSecond: 220, maxSecond: 400, sized: SplitPane.Second);
        using HeadlessHost host = Open(app, fonts);
        host.Settle();
        float divider = Ui<SplitMsg>.DividerSize;
        await Assert.That(Divider(host).Bounds.X).IsEqualTo(SplitApp.Width - divider - 320);
        host.Resize(900, SplitApp.Height);
        await Assert.That(Divider(host).Bounds.X).IsEqualTo(900 - divider - 320);
        float y = Divider(host).Bounds.Y + 50;
        host.PointerDown(Divider(host).Bounds.X + 2, y);
        host.PointerMove(10, y); // the second pane would pass its maximum
        host.PointerUp(10, y);
        host.Settle();
        await Assert.That(app.Split.Position).IsEqualTo(400f);
        await Assert.That(Divider(host).Bounds.X).IsEqualTo(900 - divider - 400);
        await Assert.That(Divider(host).Value).IsEqualTo($"{900 - divider - 400}");
    }
}
