using GpuCs.Hosting;
using GpuCs.Platform;
using GpuCs.Text.FreeType;
using GpuCs.UI;

namespace GpuCs.Tests;

// A row of drawers, one open at a time, with no component and nothing kept by the app but which is open: the pointer
// opens the others once one is, the arrows go along it and a letter goes to the drawer it starts.
internal sealed class DrawersState : ControlState
{
    protected override bool OnUnusedKey(int key, KeyModifiers modifiers)
    {
        if (key is >= 'a' and <= 'z')
        {
            FocusLetter((char)key);
            return true;
        }

        if (key is not (Keys.Left or Keys.Right) || FocusedPart is not { } focused)
        {
            return false;
        }

        int step = key == Keys.Right ? 1 : -1;
        if ((PartAfter(focused, step) ?? PartAfter(null, step)) is { } next)
        {
            FocusPart(next);
        }

        return true;
    }

    protected override void OnHover()
    {
        if (ExpandedPart is not null && HoveredPart is { } drawer && IsExpanded(drawer) == false)
        {
            ClickOn(drawer);
        }
    }
}

internal sealed class DrawersApp : UiApp<ControlMsg>
{
    public static readonly string[] Names = ["Forks", "Knives", "Spoons"];
    public int Open = -1;
    public bool Shown = true;

    protected override void Render()
    {
        if (!Shown)
        {
            return;
        }

        using (Row(id: "drawers").Gap(8).Pad(20).Control<DrawersState>())
        {
            for (int i = 0; i < Names.Length; i++)
            {
                using (Row(id: Names[i], role: Role.Button)
                    .Size(80, 40)
                    .OnClick(new ControlMsg(i))
                    .ClickPart()
                    .Expanded(Open == i)
                    .Disabled(i == 1))
                {
                    Text(Names[i]);
                }
            }
        }
    }

    protected override void Update(UiContext ctx, ControlMsg msg) => Open = msg.Kind;
}

public class OwnMenuTests
{
    private static string Focused(HeadlessHost host) =>
        DrawersApp.Names.FirstOrDefault(name => host.Find(name, Role.Button).Is(SemanticState.Focused)) ?? "";

    private static void MoveOver(HeadlessHost host, string name)
    {
        RectF bounds = host.Find(name, Role.Button).Bounds;
        host.PointerMove(bounds.X + (bounds.Width / 2), bounds.Y + (bounds.Height / 2));
        host.Settle();
    }

    [Test]
    public async Task AControlTheAppKeepsNothingOfMovesAmongItsPartsAndOpensThemUnderThePointer()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new DrawersApp();
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 400, Height = 200, Fonts = fonts });
        host.Settle();

        // The arrows pass over the disabled one, and go round.
        host.Focus("Forks", Role.Button);
        host.Key(Keys.Right);
        host.Settle();
        await Assert.That(Focused(host)).IsEqualTo("Spoons");
        host.Key(Keys.Right);
        host.Settle();
        await Assert.That(Focused(host)).IsEqualTo("Forks");
        host.Key('s');
        host.Settle();
        await Assert.That(Focused(host)).IsEqualTo("Spoons");

        // The pointer opens one only once another is open.
        MoveOver(host, "Forks");
        await Assert.That(app.Open).IsEqualTo(-1);
        host.Click("Forks", Role.Button);
        host.Settle();
        MoveOver(host, "Spoons");
        await Assert.That(app.Open).IsEqualTo(2);

        // Gone and back, it starts anew.
        app.Shown = false;
        app.Invalidate();
        host.Settle();
        app.Shown = true;
        app.Invalidate();
        host.Settle();
        host.Focus("Forks", Role.Button);
        host.Key(Keys.Left);
        host.Settle();
        await Assert.That(Focused(host)).IsEqualTo("Spoons");
    }

    [Test]
    public async Task APartIsNumberedOnlyInAControl()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        await Assert.That(() =>
        {
            using var host = new HeadlessHost(new StrayPartApp(), new HeadlessOptions { Fonts = fonts });
            host.Settle();
        }).Throws<InvalidOperationException>();
    }

    private sealed class StrayPartApp : UiApp<ControlMsg>
    {
        protected override void Render() => Box().Size(10, 10).OnClick(default).ClickPart();

        protected override void Update(UiContext ctx, ControlMsg msg)
        {
        }
    }
}
