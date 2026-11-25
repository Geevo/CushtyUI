using GpuCs.Desktop;
using GpuCs.Platform;
using GpuCs.Text;
using GpuCs.Text.FreeType;
using GpuCs.UI;

namespace GpuCs.Tests;

// A list whose rows are each their own height: a chat. It starts at its end, follows messages added there while at
// the end, and holds what is being read still when messages arrive below it, history loads above it, or rows above it
// turn out taller than estimated. The app hears when it leaves the end and nears the start.
public class ListRowsTests
{
    [Test]
    public async Task HeightsAddUpAsRowsComeAndGo()
    {
        var rows = new ListRows(20);
        var naive = new List<float>();
        var rng = new Random(7);
        float Height(int index) => naive[index] < 0 ? 20 : naive[index];
        for (int step = 0; step < 400; step++)
        {
            int op = rng.Next(4);
            if (op == 0 || naive.Count < 5)
            {
                int at = rng.Next(naive.Count + 1), count = rng.Next(1, 6);
                rows.Insert(at, count);
                for (int i = 0; i < count; i++)
                {
                    naive.Insert(at, -1);
                }
            }
            else if (op == 1)
            {
                int at = rng.Next(naive.Count), count = Math.Min(rng.Next(1, 4), naive.Count - at);
                rows.Remove(at, count);
                naive.RemoveRange(at, count);
            }
            else
            {
                int row = rng.Next(naive.Count);
                float height = rng.Next(10, 200);
                rows.Measure(row, height);
                naive[row] = height;
            }

            await Assert.That(rows.Count).IsEqualTo(naive.Count);
            float top = 0;
            for (int i = 0; i < naive.Count; i++)
            {
                if (MathF.Abs(rows.TopOf(i) - top) > 0.01f)
                {
                    throw new Exception($"step {step}: row {i} top {rows.TopOf(i)}, should be {top}");
                }
                // Just inside the row, and with a gap of 3 between rows.
                if (rows.RowAt(top + Height(i) * 0.5f) != i)
                {
                    throw new Exception($"step {step}: RowAt in row {i} gave {rows.RowAt(top + Height(i) * 0.5f)}");
                }

                if (rows.RowAt(top + i * 3 + 0.5f, 3) != i)
                {
                    throw new Exception($"step {step}: RowAt with a gap in row {i}");
                }

                top += Height(i);
            }

            await Assert.That(rows.Total).IsEqualTo(top).Within(0.05f);
        }
    }

    private sealed class ChatApp : UiApp<SubMsg>
    {
        public const float Top = 40, ListHeight = 300;
        public readonly List<string> Messages = [];
        public readonly ListRows Rows = new(30);
        public int Edges, Next = 1000;
        public bool AtEnd = true, NearStart;

        public ChatApp()
        {
            for (int i = 0; i < 60; i++)
            {
                Messages.Add(Line(i));
            }

            Rows.Reset(Messages.Count);
        }

        // Some short, some long enough to wrap onto three or four lines.
        private static string Line(int number) => number % 3 == 0
            ? $"Message {number}: the delivery to Harbour Street Bakery moved to Thursday morning, so the route changes"
                + " and the van leaves at seven."
            : $"Message {number}: fine";

        protected override void Render(Ui<SubMsg> ui)
        {
            ui.Root.Fill(new ColorF(0, 0, 0, 1));
            using (ui.Row().Key(1).Height(Top).Begin())
            {
                ui.Box().Key(1).Size(30, 30).OnClick(new SubMsg(1)).Role(Role.Button).Label("Add");
                ui.Box().Key(2).Size(30, 30).OnClick(new SubMsg(2)).Role(Role.Button).Label("Older");
            }

            using (var rows = ui.Column().Key("chat")
                .Width(300).Height(ListHeight).Gap(4)
                .Virtualize(Rows, new SubMsg(3)).StickToEnd().Begin())
            {
                for (int i = rows.First; i < rows.End; i++)
                {
                    ui.Text(Messages[i]).Key(Messages[i].GetHashCode()).Wrap();
                }
            }
        }

        protected override void Update(UiContext ui, SubMsg message)
        {
            switch (message.Act)
            {
                case 1:
                    Messages.Add(Line(Next++));
                    Rows.Add();
                    break;
                case 2:
                    for (int i = 0; i < 30; i++)
                    {
                        Messages.Insert(0, Line(-1 - i - (Next++ - 1000) * 100));
                    }

                    Rows.Insert(0, 30);
                    break;
                case 3:
                    Edges++;
                    AtEnd = Rows.AtEnd;
                    NearStart = Rows.NearStart;
                    break;
            }
        }
    }

    private static RectF Bounds(HeadlessHost host, string text) => host.Find(text, Role.Text).Bounds;

    [Test]
    public async Task AChatStartsAtItsEndFollowsItAndHoldsWhatIsBeingRead()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new ChatApp();
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 400, Height = 400, Fonts = fonts });
        host.Settle();
        float bottom = ChatApp.Top + ChatApp.ListHeight;

        // It opens on the newest message, at the bottom.
        RectF last = Bounds(host, app.Messages[^1]);
        await Assert.That(last.Bottom).IsEqualTo(bottom).Within(1f);
        // Rows are their own heights: a long message wraps and is taller than a short one.
        float shortHeight = Bounds(host, app.Messages[^1]).Height;
        await Assert.That(Bounds(host, app.Messages[57]).Height).IsGreaterThan(shortHeight * 1.5f);

        // At the end, a new message scrolls into view.
        var add = host.Find("Add", Role.Button).Bounds.Center;
        host.Click(add.X, add.Y);
        host.Settle();
        await Assert.That(Bounds(host, app.Messages[^1]).Bottom).IsEqualTo(bottom).Within(1f);
        await Assert.That(app.AtEnd).IsTrue();

        // Scrolled up to read: the app hears it has left the end, and new messages don't move what is in view.
        host.Wheel(100, 200, 0, -500);
        host.Settle();
        await Assert.That(app.AtEnd).IsFalse();
        string reading = Visible(host, app);
        float at = Bounds(host, reading).Y;
        for (int i = 0; i < 3; i++)
        {
            host.Click(add.X, add.Y);
        }

        host.Settle();
        await Assert.That(Bounds(host, reading).Y).IsEqualTo(at).Within(0.5f);

        // Scrolled to the top: near the start. Older messages loaded above leave the one at the top where it was,
        // though they wrap to heights the list had only estimated.
        host.Wheel(100, 200, 0, -100000);
        host.Settle();
        await Assert.That(app.NearStart).IsTrue();
        string first = app.Messages[0];
        float firstY = Bounds(host, first).Y;
        var older = host.Find("Older", Role.Button).Bounds.Center;
        host.Click(older.X, older.Y);
        host.Settle();
        await Assert.That(Bounds(host, first).Y).IsEqualTo(firstY).Within(0.5f);
        await Assert.That(app.NearStart).IsFalse();

        // Scrolling up through the older messages, the rows measure as they come into view; the one being read
        // still doesn't move while they do.
        host.Wheel(100, 200, 0, -150);
        host.Settle();
        reading = Visible(host, app);
        at = Bounds(host, reading).Y;
        host.Advance(0.5);
        await Assert.That(Bounds(host, reading).Y).IsEqualTo(at).Within(0.5f);
    }

    // A message wholly inside the list, about the middle.
    private static string Visible(HeadlessHost host, ChatApp app)
    {
        foreach (string message in app.Messages)
        {
            SemanticNode node;
            try
            {
                node = host.Find(message, Role.Text);
            }
            catch
            {
                continue;
            }

            if (node.Bounds.Y > ChatApp.Top + 60 && node.Bounds.Bottom < ChatApp.Top + ChatApp.ListHeight - 20)
            {
                return message;
            }
        }

        throw new Exception("No message in view.");
    }

    // A reader of wrapped lines, which says the line at the top and goes to a line with context above it.
    private sealed class ReaderApp : UiApp<SubMsg>
    {
        public const float Top = 40, ListHeight = 300;
        public readonly string[] Lines =
        [
            .. Enumerable.Range(0, 500).Select(line => line % 4 == 0
                ? $"Line {line}: a long line that wraps onto a second and a third line in a view this narrow, as text "
                    + "set without breaks does"
                : $"Line {line}"),
        ];
        public readonly ListRows Rows = new(20);
        public int Moves, ShownTop;

        public ReaderApp() => Rows.Reset(Lines.Length);

        protected override void Render(Ui<SubMsg> ui)
        {
            ui.Root.Fill(new ColorF(0, 0, 0, 1));
            using (ui.Row().Key(1).Height(Top).Begin())
            {
                ui.Box().Key(1).Size(30, 30).OnClick(new SubMsg(1, 250)).Role(Role.Button).Label("Go to 250");
                ui.Box().Key(2).Size(30, 30).OnClick(new SubMsg(1, 499)).Role(Role.Button).Label("Go to the end");
            }

            ShownTop = Rows.TopRow;
            using (var rows = ui.Column().Key("reader")
                .Width(300).Height(ListHeight)
                .Virtualize(Rows, new SubMsg(2), new SubMsg(3)).Begin())
            {
                for (int i = rows.First; i < rows.End; i++)
                {
                    ui.Text(Lines[i]).Key(i).Wrap();
                }
            }
        }

        protected override void Update(UiContext ui, SubMsg message)
        {
            switch (message.Act)
            {
                case 1:
                    Rows.ShowAtTop(message.Arg - 3); // three lines of context above it
                    break;
                case 3:
                    Moves++;
                    break;
            }
        }
    }

    // A list of measured rows says which row is at its top, in render and with a message as it changes, and a command
    // can put a row there.
    [Test]
    public async Task AListSaysWhichRowIsAtItsTopAndCanBeToldOne()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new ReaderApp();
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 400, Height = 400, Fonts = fonts });
        host.Settle();
        await Assert.That(app.ShownTop).IsEqualTo(0);

        var go = host.Find("Go to 250", Role.Button).Bounds.Center;
        host.Click(go.X, go.Y);
        host.Settle();
        await Assert.That(Bounds(host, app.Lines[247]).Y).IsEqualTo(ReaderApp.Top).Within(0.5f);
        await Assert.That(Bounds(host, app.Lines[249]).Y - Bounds(host, app.Lines[248]).Y).IsGreaterThan(40f)
            .Because("line 248 wraps, and the list measures it");
        await Assert.That((app.Rows.TopRow, app.Rows.TopWithin)).IsEqualTo((247, 0f));
        await Assert.That(app.ShownTop).IsEqualTo(247);

        // Scrolled by the wheel: the page hears the top row change and reads the new one in render.
        int moves = app.Moves;
        host.Wheel(100, 200, 0, 90);
        host.Settle();
        await Assert.That(app.Moves).IsGreaterThan(moves);
        await Assert.That(app.ShownTop).IsGreaterThan(247);
        await Assert.That(app.ShownTop).IsEqualTo(app.Rows.TopRow);
        // The next row starts where the top one, begun TopWithin above the list, ends.
        float next = ReaderApp.Top - app.Rows.TopWithin + app.Rows.HeightOf(app.ShownTop);
        await Assert.That(app.Rows.TopWithin).IsGreaterThan(0f);
        await Assert.That(Bounds(host, app.Lines[app.ShownTop + 1]).Y).IsEqualTo(next).Within(0.5f);

        // Near the end the list stops at its end.
        var end = host.Find("Go to the end", Role.Button).Bounds.Center;
        host.Click(end.X, end.Y);
        host.Settle();
        await Assert.That(Bounds(host, app.Lines[^1]).Bottom).IsEqualTo(ReaderApp.Top + ReaderApp.ListHeight)
            .Within(1f);
    }

    // Two chats on one list: each keeps its own place.
    private sealed class TwoChatsApp : UiApp<SubMsg>
    {
        public readonly List<string>[] Messages = [[], []];
        public readonly ListRows[] Rows = [new(30), new(30)];
        public int Chat;

        public TwoChatsApp()
        {
            for (int chat = 0; chat < 2; chat++)
            {
                for (int i = 0; i < 50 + chat * 20; i++)
                {
                    Messages[chat].Add(i % 4 == 0
                        ? $"Chat {chat} message {i}: the order from Northgate Vets needs a second signature before"
                            + " Friday, and the courier wants a gate code."
                        : $"Chat {chat} message {i}: ok");
                }

                Rows[chat].Reset(Messages[chat].Count);
            }
        }

        protected override void Render(Ui<SubMsg> ui)
        {
            ui.Root.Fill(new ColorF(0, 0, 0, 1));
            ui.Box().Key(1).Size(30, 30).OnClick(new SubMsg(1)).Role(Role.Button).Label("Switch");
            List<string> messages = Messages[Chat];
            using (var rows = ui.Column().Key("chat")
                .Width(300).Height(ChatApp.ListHeight).Gap(4)
                .Virtualize(Rows[Chat], new SubMsg(3)).StickToEnd().Begin())
            {
                for (int i = rows.First; i < rows.End; i++)
                {
                    ui.Text(messages[i]).Key(messages[i].GetHashCode()).Wrap();
                }
            }
        }

        protected override void Update(UiContext ui, SubMsg message)
        {
            if (message.Act == 1)
            {
                Chat ^= 1;
            }
        }
    }

    [Test]
    public async Task EachChatOnOneListKeepsItsPlace()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new TwoChatsApp();
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 400, Height = 400, Fonts = fonts });
        host.Settle();
        var sw = host.Find("Switch", Role.Button).Bounds.Center;
        float top = host.Find("Switch", Role.Button).Bounds.Bottom, bottom = top + ChatApp.ListHeight;

        // Chat 0, scrolled up to read.
        host.Wheel(100, 200, 0, -700);
        host.Settle();
        string reading = "";
        foreach (string message in app.Messages[0])
        {
            SemanticNode node;
            try
            {
                node = host.Find(message, Role.Text);
            }
            catch
            {
                continue;
            }

            if (node.Bounds.Y > top + 40 && node.Bounds.Bottom < bottom - 20)
            {
                reading = message;
                break;
            }
        }

        float at = Bounds(host, reading).Y;

        // Chat 1 opens at its end, not at chat 0's offset.
        host.Click(sw.X, sw.Y);
        host.Settle();
        await Assert.That(Bounds(host, app.Messages[1][^1]).Bottom).IsEqualTo(bottom).Within(1f);

        // Back in chat 0, the message being read is where it was.
        host.Click(sw.X, sw.Y);
        host.Settle();
        await Assert.That(Bounds(host, reading).Y).IsEqualTo(at).Within(0.5f);

        // And chat 1, left at its end, is at its end again.
        host.Click(sw.X, sw.Y);
        host.Settle();
        await Assert.That(Bounds(host, app.Messages[1][^1]).Bottom).IsEqualTo(bottom).Within(1f);
    }

    // A chat whose list shares a column with a composer that grows a line at a time: the list gets shorter, not the
    // messages fewer.
    private sealed class ResizingChatApp : UiApp<SubMsg>
    {
        public const float Height = 360;
        public readonly List<string> Messages = [];
        public readonly ListRows Rows = new(30);
        public float Composer = 40;

        public ResizingChatApp()
        {
            // Every third wraps onto three lines: far from the estimate, so rows found as they come into view shift
            // everything under them.
            for (int i = 0; i < 200; i++)
            {
                Messages.Add(i % 3 == 0
                    ? $"Message {i}: the van for Harbour Street Bakery leaves at seven now, so the route changes"
                        + " and the drop at the market moves."
                    : $"Message {i}");
            }

            Rows.Reset(Messages.Count);
        }

        protected override void Render(Ui<SubMsg> ui)
        {
            ui.Root.Fill(new ColorF(0, 0, 0, 1));
            using (ui.Column().Key(1).Width(300).Height(Height).Begin())
            {
                using (var rows = ui.Column().Key("chat")
                    .FillWidth().Grow().Padding(8).Gap(4)
                    .Virtualize(Rows, new SubMsg(0)).StickToEnd().Begin())
                {
                    for (int i = rows.First; i < rows.End; i++)
                    {
                        ui.Text(Messages[i]).Key(Messages[i].GetHashCode()).Wrap();
                    }
                }

                ui.Box().Key(2).Role(Role.Group).Label("Composer")
                    .FillWidth().Height(Composer)
                    .Fill(new ColorF(0.2f, 0.2f, 0.2f, 1));
            }
        }

        public void Grow(float composer)
        {
            Composer = composer;
            Invalidate();
        }

        public void Latest() => ScrollToRow("chat", Messages.Count - 1);
        public void First() => ScrollToRow("chat", 0);

        public void Send()
        {
            {
                // Sent: the message goes in and the composer is back to one line, in the same update.
                Messages.Add($"Message {Messages.Count}\nand its second line,\nand a third, taller than the estimate");
                Rows.Add();
                Composer = 40;
            }

            Invalidate();
        }

        protected override void Update(UiContext ui, SubMsg message) { }
    }

    [Test]
    public async Task AtItsEndAChatStaysThereAsItsListGetsShorterOrTaller()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new ResizingChatApp();
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 400, Height = 400, Fonts = fonts });
        host.Settle();
        const float Pad = 8;
        await Assert.That(Bounds(host, app.Messages[^1]).Bottom)
            .IsEqualTo(ResizingChatApp.Height - 40 - Pad).Within(1f);

        // Up to the start, then back with a jump to the newest message, past rows never measured: that's the end,
        // padding and all.
        app.First();
        host.Settle();
        app.Latest();
        host.Settle();
        await Assert.That(Bounds(host, app.Messages[^1]).Bottom)
            .IsEqualTo(ResizingChatApp.Height - 40 - Pad).Within(1f);

        // The composer grows to three lines: the newest message moves up with the list's bottom edge.
        app.Grow(100);
        host.Settle();
        await Assert.That(Bounds(host, app.Messages[^1]).Bottom)
            .IsEqualTo(ResizingChatApp.Height - 100 - Pad).Within(1f);

        // Sent: the new message shows at the bottom as the composer shrinks back.
        app.Send();
        host.Settle();
        await Assert.That(Bounds(host, app.Messages[^1]).Bottom)
            .IsEqualTo(ResizingChatApp.Height - 40 - Pad).Within(1f);
    }
}
