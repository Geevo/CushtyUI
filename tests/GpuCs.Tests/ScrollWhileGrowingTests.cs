using GpuCs.Diagnostics;
using GpuCs.Hosting;
using GpuCs.Text;
using GpuCs.UI;

namespace GpuCs.Tests;

/// <summary>
/// A chat whose message far above the view keeps growing as it streams in: the rows being read stay where they are,
/// and a thumb held or a wheel turned meanwhile goes on from there rather than jumping by what grew.
/// </summary>
public class ScrollWhileGrowingTests
{
    private sealed class StreamingChat : App<SubMsg>
    {
        public const float ListHeight = 300;
        public readonly List<string> Messages = [];
        public readonly ListRows Rows = new(30);

        public StreamingChat()
        {
            for (int i = 0; i < 80; i++)
            {
                Messages.Add($"Message {i}: the van leaves at seven and the route changes on Thursday morning.");
            }

            Rows.Reset(Messages.Count);
        }

        protected override void Render()
        {
            Root.Fill(Colors.Background);
            using (var list = Column().Id("chat").Role(Role.List).Label("Chat")
                .Width(300).Height(ListHeight).Gap(4)
                .Virtualize(Rows, new SubMsg(0)).Scrollbars())
            {
                foreach (int row in list.RowsOnScreen)
                {
                    Text(Messages[row]).Id(row).Wrap();
                }
            }
        }

        // Act 1: the first message streams on by Arg lines.
        protected override void Update(UiContext ui, SubMsg message)
        {
            if (message.Act != 1)
            {
                return;
            }

            for (int line = 0; line < message.Arg; line++)
            {
                Messages[0] += " And then the driver phoned to say the bakery wants two more trays of rolls.";
            }
        }
    }

    // The message whose top is lowest in view yet wholly inside the list.
    private static (string Name, float Y) Reading(HeadlessHost host)
    {
        SemanticNode list = host.Find("Chat", Role.List);
        foreach (SemanticNode node in host.Semantics())
        {
            if (node.Role == Role.Text && node.Bounds.Y > list.Bounds.Y + 40 && node.Bounds.Bottom < list.Bounds.Bottom)
            {
                return (node.Name, node.Bounds.Y);
            }
        }

        throw new InvalidOperationException("No message in view.");
    }

    private static float YOf(HeadlessHost host, string name) => host.Find(name, Role.Text).Bounds.Y;

    [Test]
    public async Task AHeldThumbGoesOnFromWhereARowGrowingAboveLeftTheView()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new StreamingChat();
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 400, Height = 400, Fonts = fonts });
        host.Settle();
        SemanticNode list = host.Find("Chat", Role.List);
        float x = list.Bounds.Right - 5, y = list.Bounds.Y + 10;
        host.PointerMove(x, y);
        host.PointerDown(x, y);
        for (int step = 1; step <= 10; step++)
        {
            host.PointerMove(x, y + step * 12);
            host.Pump();
        }

        host.Settle();
        (string reading, float before) = Reading(host);
        // Rows of their own heights, unlike rows of one height, are laid out around the row at the top: one the drag
        // reached past the rows realised was left blank, the window kept at the rows from before.
        await Assert.That(reading).DoesNotStartWith("Message 0:").And.DoesNotStartWith("Message 1:");

        // The first message, far above, grows by forty lines while the thumb is held.
        app.Post(new SubMsg(1, 40));
        host.Settle();
        await Assert.That(YOf(host, reading)).IsEqualTo(before).Within(0.5f);

        // A pixel more of the thumb scrolls about a pixel's worth of the list, not back by what grew.
        host.PointerMove(x, y + 121);
        host.Settle();
        float moved = before - YOf(host, reading);
        await Assert.That(moved).IsGreaterThanOrEqualTo(0f);
        await Assert.That(moved).IsLessThan(40f);
        host.PointerUp(x, y + 121);
        host.Settle();
        await Assert.That(before - YOf(host, reading)).IsEqualTo(moved).Within(0.5f);
    }

    [Test]
    public async Task AWheelTurnedAfterARowGrewAboveScrollsOnlyByItsTurn()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new StreamingChat();
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 400, Height = 400, Fonts = fonts });
        host.Settle();
        host.Wheel(100, 150, 0, 1500);
        host.Settle();
        (string reading, float before) = Reading(host);
        app.Post(new SubMsg(1, 40));
        host.Settle();
        await Assert.That(YOf(host, reading)).IsEqualTo(before).Within(0.5f);

        // Turned while it grows on, then after: each turn moves the view by the turn alone.
        host.Wheel(100, 150, 0, 30);
        app.Post(new SubMsg(1, 10));
        host.Settle();
        await Assert.That(before - YOf(host, reading)).IsEqualTo(30f).Within(0.5f);
        host.Wheel(100, 150, 0, 30);
        host.Settle();
        await Assert.That(before - YOf(host, reading)).IsEqualTo(60f).Within(0.5f);
    }

    // Rows added at the end, and the top asked for before the list has gone back to its first row.
    [Test]
    public async Task TheTopOfALogBeingStreamedIsItsFirstRow()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new StreamedLogApp();
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 400, Height = 300, Fonts = fonts });
        host.Settle();
        for (int batch = 0; batch < 40; batch++)
        {
            app.Stream(4);
            host.Advance(0.016);
        }

        HeadlessScript.Execute(host, new StringReader("scroll \"Log\" top\n"), new StringWriter(), interactive: false);
        float top = host.Find("Log", Role.Log).Bounds.Y + StreamedLogApp.Pad;
        await Assert.That(host.Find("Line 0", Role.Text).Bounds.Y).IsEqualTo(top).Within(0.5f);
    }
}

// A log that keeps to its end as lines come, each a little shorter than the list guesses.
internal sealed partial class StreamedLogApp : App
{
    public const float Pad = 4;
    private readonly ListRows _rows = new(22);

    protected override void Render()
    {
        using (Container<Command> log = Column(id: "log", role: Role.Log).Label("Log").Grow().Scrollbars()
            .Virtualize(_rows, EdgesCommand).StickToEnd().PadY(Pad))
        {
            foreach (int row in log.RowsOnScreen)
            {
                Text($"Line {row}", id: row + 1).Small();
            }
        }
    }

    public void Stream(int lines) => Post(AddCommand(lines));

    [Command]
    private void Add(int lines) => _rows.Add(lines);

    [Command]
    private void Edges()
    {
    }
}
