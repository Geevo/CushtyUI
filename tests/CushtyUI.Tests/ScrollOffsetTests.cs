using System.Numerics;
using CushtyUI.Diagnostics;
using CushtyUI.Hosting;
using CushtyUI.Text;
using CushtyUI.Text.FreeType;

namespace CushtyUI.Tests;

// A scroller's offset read in a command and put back later, as a file manager keeps each folder's place in its
// history: Back goes to the rows as they were scrolled, not only to the focused one.
public class ScrollOffsetTests
{
    private sealed class PlacesApp : App<TableMsg>
    {
        public readonly TableState TableState = new(
            new TableColumn("Name", 180, Share: 1),
            new TableColumn("Size", 100, Align: TextAlign.End));
        public int Count = 1000;

        protected override void Render()
        {
            Root.AlignItems(Align.Stretch);
            using (Container<TableMsg> grid = Table(TableState, Count, new TableMsg(1))
                .Id("files").Label("Files").Height(300))
            {
                foreach (int row in grid.RowsOnScreen)
                {
                    using (TableRow(TableState, row))
                    {
                        Text(TableApp.Name(row)).Id(1);
                        Text(TableApp.Size(row)).Id(2);
                    }
                }
            }

            using (Column(id: "notes").Height(200).Scroll(ScrollMode.Vertical))
            {
                for (int line = 0; line < 60; line++)
                {
                    Text(TableApp.Name(line), id: line);
                }
            }
        }

        protected override void Update(UiContext ui, TableMsg message)
        {
        }
    }

    // A chat that shows "jump to latest" once it's scrolled up from its end, as a chat app's timeline does.
    private sealed class ChatApp : App<TableMsg>
    {
        public int Lines = 40, Scrolls;
        public Vector2 Offset, Range;

        protected override void Render()
        {
            using (Column(id: "chat").Height(200).Scroll(ScrollMode.Vertical).StickToEnd()
                .OnScroll(new TableMsg(1)))
            {
                for (int line = 0; line < Lines; line++)
                {
                    Text(TableApp.Name(line), id: line);
                }
            }
        }

        protected override void Update(UiContext ui, TableMsg message)
        {
            Scrolls++;
            Offset = ScrollOffsetOf("chat");
            Range = ScrollRangeOf("chat");
        }
    }

    // OnScroll is sent as the scroller moves, however it moved (the wheel, a scroll to the end, following new lines),
    // and ScrollRangeOf says how far it goes, so a page knows when it has left the end.
    [Test]
    public async Task AScrollerSaysItMovedAndHowFarItGoes()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new ChatApp();
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 480, Height = 400, Fonts = fonts });
        host.Settle();
        RectF chat = app.BoundsOf("chat");
        float range = app.ScrollRangeOf("chat").Y;
        await Assert.That(range).IsGreaterThan(300f);
        await Assert.That(app.ScrollOffsetOf("chat").Y).IsEqualTo(range).Within(0.5f);

        host.Wheel(chat.X + 100, chat.Y + 100, 0, -120);
        host.Settle();
        await Assert.That(app.Scrolls).IsGreaterThan(0);
        await Assert.That(app.Offset.Y).IsLessThan(app.Range.Y - 50);
        await Assert.That(app.Range.Y).IsEqualTo(range).Within(0.5f);

        app.ScrollTo("chat", float.MaxValue);
        host.Settle();
        await Assert.That(app.Offset.Y).IsEqualTo(range).Within(0.5f);

        // Ten lines more, followed to the new end: the message says so, with the new range.
        int before = app.Scrolls;
        app.Lines = 50;
        app.Invalidate();
        host.Settle();
        await Assert.That(app.Scrolls).IsGreaterThan(before);
        await Assert.That(app.Range.Y).IsGreaterThan(range + 100);
        await Assert.That(app.Offset.Y).IsEqualTo(app.Range.Y).Within(0.5f);
    }

    // Three groups of ten lines, each under a header held at the list's top while its group shows (Home's groups and
    // Settings' page header in a chat app); each header is its own colour, filled to the list's right edge.
    private sealed class GroupsApp : App<TableMsg>
    {
        public static readonly ColorF[] Headers =
            [new(0.9f, 0.1f, 0.1f, 1), new(0.1f, 0.1f, 0.9f, 1), new(0.1f, 0.7f, 0.1f, 1)];

        protected override void Render()
        {
            using (Column(id: "groups").Height(200).Scroll(ScrollMode.Vertical))
            {
                for (int group = 0; group < Headers.Length; group++)
                {
                    using (Column(id: group))
                    {
                        Text("Group", id: "header").Height(24).Fill(Headers[group]).Sticky();
                        for (int line = 0; line < 10; line++)
                        {
                            Text(TableApp.Name(line), id: line).Height(20);
                        }
                    }
                }
            }
        }

        protected override void Update(UiContext ui, TableMsg message)
        {
        }
    }

    // A sticky header is held at the scroller's top while its group scrolls under it, drawn over the lines, and its
    // group's end pushes it off as the next header comes up.
    [Test]
    public async Task AStickyHeaderIsHeldAtTheTopUntilItsGroupEnds()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new GroupsApp();
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 480, Height = 400, Fonts = fonts });
        host.Settle();
        RectF list = app.BoundsOf("groups");
        int x = (int)list.Right - 10;
        int top = (int)list.Y;

        // 150 px down, a third of the way into group 0's lines: its header still at the top.
        app.ScrollTo("groups", 150);
        host.Settle();
        await Assert.That(HeaderAt(host.Capture(), x, top + 12)).IsEqualTo(0);
        await Assert.That(HeaderAt(host.Capture(), x, top + 40)).IsEqualTo(-1);

        // Group 0 ends 10 px below the top (it's 224 tall): its header pushed up, group 1's following it.
        app.ScrollTo("groups", 214);
        host.Settle();
        await Assert.That(HeaderAt(host.Capture(), x, top + 5)).IsEqualTo(0);
        await Assert.That(HeaderAt(host.Capture(), x, top + 20)).IsEqualTo(1);

        // Into group 1: its header held, group 0's gone.
        app.ScrollTo("groups", 300);
        host.Settle();
        await Assert.That(HeaderAt(host.Capture(), x, top + 12)).IsEqualTo(1);
    }

    // A chat app's Home holds its search row at the top and each project's header under it. A sticky container held
    // its own fill while what was inside it scrolled away, and a header could be held only at the very top.
    private sealed class HomeApp : App<TableMsg>
    {
        public static readonly ColorF Search = new(0.9f, 0.1f, 0.1f, 1);
        public static readonly ColorF Project = new(0.1f, 0.1f, 0.9f, 1);

        protected override void Render()
        {
            using (Column(id: "home").Height(300).Scroll(ScrollMode.Vertical))
            {
                using (Row(id: "search").Height(40).Pad(8).Fill(Colors.Surface).Sticky())
                {
                    Box(id: "field").Width(60).FillHeight().Fill(Search);
                }

                for (int project = 0; project < 3; project++)
                {
                    using (Column(id: project))
                    {
                        using (Row(id: "header").Height(24).Fill(Colors.Surface).Sticky(top: 40))
                        {
                            Box(id: "mark").Width(60).FillHeight().Fill(Project);
                        }

                        for (int line = 0; line < 12; line++)
                        {
                            Text(TableApp.Name(line), id: line).Height(20);
                        }
                    }
                }
            }
        }

        protected override void Update(UiContext ui, TableMsg message)
        {
        }
    }

    [Test]
    public async Task AStickyContainerHoldsWhatIsInItAndAHeaderIsHeldBelowIt()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new HomeApp();
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 480, Height = 400, Fonts = fonts });
        host.Settle();
        RectF home = app.BoundsOf("home");
        int x = (int)home.X + 30;
        int top = (int)home.Y;

        // 120 px down, halfway into project 0: the field held at the top and its header just under it.
        app.ScrollTo("home", 120);
        host.Settle();
        RgbaImage image = host.Capture();
        await Assert.That(Same(image, x, top + 20, HomeApp.Search)).IsTrue();
        await Assert.That(Same(image, x, top + 52, HomeApp.Project)).IsTrue();
        await Assert.That(Same(image, x, top + 75, HomeApp.Project)).IsFalse();
    }

    private static bool Same(RgbaImage image, int x, int y, ColorF colour)
    {
        Span<byte> pixel = image.Pixel(x, y);
        return Math.Abs(pixel[0] - (colour.R * 255)) < 30
            && Math.Abs(pixel[1] - (colour.G * 255)) < 30
            && Math.Abs(pixel[2] - (colour.B * 255)) < 30;
    }

    // Which group's header colour the pixel is, or -1.
    private static int HeaderAt(RgbaImage image, int x, int y)
    {
        Span<byte> pixel = image.Pixel(x, y);
        for (int group = 0; group < GroupsApp.Headers.Length; group++)
        {
            ColorF colour = GroupsApp.Headers[group];
            bool same = Math.Abs(pixel[0] - (colour.R * 255)) < 30
                && Math.Abs(pixel[1] - (colour.G * 255)) < 30
                && Math.Abs(pixel[2] - (colour.B * 255)) < 30;
            if (same)
            {
                return group;
            }
        }

        return -1;
    }

    [Test]
    public async Task AnOffsetReadIsPutBackLater()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new PlacesApp();
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 480, Height = 600, Fonts = fonts });
        host.Settle();
        RectF table = app.BoundsOf("files");
        host.Wheel(table.X + 100, table.Y + 150, 0, 400);
        host.Settle();
        Vector2 kept = app.ScrollOffsetOf("files");
        RectF notes = app.BoundsOf("notes");
        host.Wheel(notes.X + 100, notes.Y + 100, 0, 120);
        host.Settle();
        Vector2 keptNotes = app.ScrollOffsetOf("notes");
        await Assert.That(kept.Y).IsGreaterThan(200);
        await Assert.That(keptNotes.Y).IsGreaterThan(50);
        string topRow = TopName(app, table);

        // Elsewhere, then back: the rows are where they were, the ones at the top realised.
        app.ScrollTo("files", 0);
        app.ScrollTo("notes", 0);
        host.Settle();
        await Assert.That(app.ScrollOffsetOf("files").Y).IsEqualTo(0);
        await Assert.That(app.ScrollOffsetOf("notes").Y).IsEqualTo(0);
        app.ScrollTo("files", kept.Y);
        app.ScrollTo("notes", keptNotes.Y);
        host.Settle();
        await Assert.That(app.ScrollOffsetOf("files").Y).IsEqualTo(kept.Y).Within(0.5f);
        await Assert.That(app.ScrollOffsetOf("notes").Y).IsEqualTo(keptNotes.Y).Within(0.5f);
        await Assert.That(TopName(app, table)).IsEqualTo(topRow);

        // Past the end it stops at the end, as a scroller does; a key nothing has is said so.
        app.ScrollTo("files", 1e7f);
        host.Settle();
        float end = (1000 * app.TableState.RowHeight) + 8 - (table.Height - 33);
        await Assert.That(app.ScrollOffsetOf("files").Y).IsLessThanOrEqualTo(end + 40);
        await Assert.That(host.Find(TableApp.Name(999)).Bounds.Bottom).IsLessThanOrEqualTo(table.Bottom + 1);
        app.ScrollTo("nothing", 10);
        host.Settle();
        await Assert.That(string.Join("\n", app.RequestMisses)).Contains("ScrollTo(\"nothing\")");
    }

    // A list of rows and a box of lines, scrolled from a command and by the page as it renders.
    private sealed class ScrolledApp : App<TableMsg>
    {
        public float? ScrollInRender;

        protected override void Render()
        {
            if (ScrollInRender is { } offset)
            {
                ScrollInRender = null;
                ScrollTo("rows", offset);
            }

            using (Container<TableMsg> rows = Column(id: "rows").Height(200).Virtualize(1000, 20))
            {
                foreach (int row in rows.RowsOnScreen)
                {
                    Text(TableApp.Name(row), id: row).Height(20);
                }
            }

            using (Column(id: "lines").Height(200).Scroll(ScrollMode.Vertical))
            {
                for (int line = 0; line < 60; line++)
                {
                    Text(TableApp.Name(line), id: line);
                }
            }
        }

        protected override void Update(UiContext ui, TableMsg message)
        {
        }
    }

    // A scroll is the render thread's to make: the page isn't rendered a second time for one over rows already there.
    [Test]
    public async Task AScrollRendersThePageOnce()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new ScrolledApp();
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 480, Height = 600, Fonts = fonts });
        host.Settle();

        int before = app.RenderStats.RenderCount;
        app.ScrollTo("lines", 100);
        host.Settle();
        await Assert.That(app.ScrollOffsetOf("lines").Y).IsEqualTo(100);
        await Assert.That(app.RenderStats.RenderCount - before).IsEqualTo(1);

        before = app.RenderStats.RenderCount;
        app.ScrollTo("rows", 60);
        host.Settle();
        await Assert.That(app.ScrollOffsetOf("rows").Y).IsEqualTo(60);
        await Assert.That(app.RenderStats.RenderCount - before).IsEqualTo(1);

        before = app.RenderStats.RenderCount;
        app.ScrollInRender = 80;
        app.Invalidate();
        host.Settle();
        await Assert.That(app.ScrollOffsetOf("rows").Y).IsEqualTo(80);
        await Assert.That(app.RenderStats.RenderCount - before).IsEqualTo(1);
    }

    // Far down the list the rows aren't made yet: they are in the same frame, from a command or as the page renders.
    [Test]
    public async Task AScrollToRowsNotMadeYetShowsThem()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new ScrolledApp();
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 480, Height = 600, Fonts = fonts });
        host.Settle();
        RectF list = app.BoundsOf("rows");

        app.ScrollTo("rows", 10_000);
        host.Settle();
        await Assert.That(host.Find(TableApp.Name(500)).Bounds.Y).IsEqualTo(list.Y).Within(0.5f);

        app.ScrollInRender = 4_000;
        app.Invalidate();
        host.Settle();
        await Assert.That(host.Find(TableApp.Name(200)).Bounds.Y).IsEqualTo(list.Y).Within(0.5f);
    }

    // The name of the row whose middle is nearest under the table's header, as a person sees it.
    private static string TopName(PlacesApp app, RectF table)
    {
        for (int row = 0; row < app.Count; row++)
        {
            bool shown = app.Tree.TryGetBounds(TableApp.Name(row), out RectF bounds);
            if (shown && bounds.Y + (bounds.Height / 2) > table.Y + 40)
            {
                return TableApp.Name(row);
            }
        }

        return "";
    }
}
