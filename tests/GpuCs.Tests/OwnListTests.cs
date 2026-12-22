using GpuCs.Hosting;
using GpuCs.Platform;
using GpuCs.Text.FreeType;
using GpuCs.UI;

namespace GpuCs.Tests;

// A playlist with no component: a list of rows of its own over a thousand songs, with a star to press in each.
internal sealed class PlaylistState : RowsState
{
    public const int Count = 1000;

    public int Song = -1;
    public int Starred = -1;

    protected override int CurrentRow => Song;

    public override void Choose(int row) => Song = row;

    protected override bool TakesTyping => true;

    protected override string? TextOfRow(int row) => PlaylistApp.Songs[row];

    protected override bool OnRowPress(int row, int cell, int clicks, KeyModifiers modifiers)
    {
        if (cell == 1)
        {
            Starred = row;
        }

        Song = row;
        return true;
    }

    protected override bool OnUnusedKey(int key, KeyModifiers modifiers)
    {
        if (RowForKey(key, Count) is not { } row)
        {
            return false;
        }

        Play(row);
        return true;
    }

    protected override bool OnTyping(ReadOnlySpan<char> text)
    {
        if (RowTyped(text, Count) is { } row)
        {
            Play(row);
        }

        return true;
    }

    private void Play(int row)
    {
        Song = row;
        Send();
        MoveToRow(row);
    }
}

internal sealed class PlaylistApp : UiApp<ControlMsg>
{
    public static readonly string[] Songs =
        [.. Enumerable.Range(0, PlaylistState.Count).Select(song => song == 700 ? "Waltz" : $"Song {song}")];

    public readonly PlaylistState Playlist = new();
    public int Told;

    protected override void Render()
    {
        Root.Fill(Colors.Background);
        using (Container<ControlMsg> list = Column(id: "songs", role: Role.ListBox)
            .FillWidth()
            .Grow()
            .Virtualize(PlaylistState.Count, 20)
            .RovingFocus(Roving.List)
            .Control(Playlist, new ControlMsg(1)))
        {
            foreach (int row in list.RowsOnScreen)
            {
                using (Row(id: row)
                    .Role(Role.Option, row == Playlist.Song)
                    .OnClick(new ControlMsg(1))
                    .ClickPart(row))
                {
                    Text(Songs[row]).Width(200);
                    Text("*", role: Role.Decoration).Width(20);
                }
            }
        }
    }

    protected override void Update(UiContext ctx, ControlMsg msg) => Told++;
}

// A ledger with no component, its titles over a list wider than the window: a box picks its rows, a title sorts it,
// moves its column or fits it, and it hears how far down it's been read. The first column stays put.
internal sealed class LedgerState : RowsState
{
    public const int Count = 200;
    public const int Titles = -10;

    public int Row = -1;
    public int First;
    public int Last = -1;
    public int BoxesDrawn;
    public int Sorted = -1;
    public int MovedTo = -1;
    public int Moving = -1;
    public int Read;
    public float Fitted;

    public bool Drawing => IsBoxing;

    protected override int CurrentRow => Row;

    public override void Choose(int row) => Row = row;

    protected override bool DrawsBox => true;

    protected override bool OnRowPress(int row, int cell, int clicks, KeyModifiers modifiers)
    {
        Row = row;
        return true;
    }

    protected override void OnBox(int first, int last, bool up)
    {
        (First, Last) = (first, last);
        Row = up ? first : last;
    }

    protected override void OnBoxEnd(bool cancelled) => BoxesDrawn += cancelled ? 0 : 1;

    protected override void OnRowsShown(int end) => Read = Math.Max(Read, end);

    protected override void OnClick(int part) => Sorted = part < 0 ? ~part : Sorted;

    protected override bool OnPress(int part)
    {
        if (Clicks < 2 || part >= 0)
        {
            return false;
        }

        Fitted = MathF.Max(NaturalWidthOf(part), WidestCell(~part));
        return true;
    }

    protected override void OnDrop(int? part, int slot)
    {
        if (part == Titles && DraggedPart is { } title)
        {
            (Moving, MovedTo) = (~title, slot);
        }
    }
}

internal sealed class LedgerApp : UiApp<ControlMsg>
{
    private static readonly string[] Titles = ["Day", "Payee", "Amount"];

    public readonly LedgerState Ledger = new();
    public string Notes = "none"; // in a pane under the rows that scrolls up and down only

    protected override void Render()
    {
        Root.Fill(Colors.Background);
        using (Column(id: "ledger").FillWidth().Grow().Control(Ledger, new ControlMsg(1)))
        {
            using (Column(id: "head").FillWidth().Height(24).Clip().FollowSideways())
            {
                using (Row(id: "titles").Width(450).FillHeight()
                    .PinCells(1)
                    .ClickPart(LedgerState.Titles)
                    .OnDrop(new ControlMsg(1)))
                {
                    for (int column = 0; column < Titles.Length; column++)
                    {
                        Text(Titles[column], id: column)
                            .Width(150)
                            .FillHeight()
                            .Fill(Colors.Surface)
                            .Draggable(column)
                            .OnClick(new ControlMsg(1))
                            .ClickPart(~column);
                    }
                }
            }

            using (Container<ControlMsg> list = Column(id: "rows", role: Role.Table)
                .FillWidth()
                .Grow()
                .Virtualize(LedgerState.Count, 20)
                .Scroll(ScrollMode.Both)
                .RovingFocus(Roving.List)
                .MainPart())
            {
                foreach (int row in list.RowsOnScreen)
                {
                    using (Row(id: row)
                        .Width(450)
                        .PinCells(1)
                        .Role(Role.TableRow, row == Ledger.Row)
                        .OnClick(new ControlMsg(1))
                        .ClickPart(row))
                    {
                        Text($"day {row}", role: Role.TableCell).Width(150).Fill(Colors.Surface);
                        Text(row == 2 ? "a payee with a long name" : "payee", role: Role.TableCell).Width(150);
                        Text("amount").Width(150);
                    }
                }
            }

            using (Column(id: "notes").FillWidth().Height(20).ScrollY())
            {
                Text(Notes);
            }
        }
    }

    protected override void Update(UiContext ctx, ControlMsg msg)
    {
    }
}

public class OwnListTests
{
    private static HeadlessHost Open(LedgerApp app, FontLibrary fonts)
    {
        var host = new HeadlessHost(app, new HeadlessOptions { Width = 300, Height = 244, Fonts = fonts });
        host.Settle();
        return host;
    }

    [Test]
    public async Task ABoxDrawnOverTheRowsSaysWhichItSpans()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new LedgerApp();
        using HeadlessHost host = Open(app, fonts);

        host.DragTo(200, 24 + 110, 250, 24 + 50, release: false); // from row 5 up to row 2
        host.Settle();
        await Assert.That(app.Ledger.Drawing).IsTrue();
        await Assert.That((app.Ledger.First, app.Ledger.Last)).IsEqualTo((2, 5));
        await Assert.That(host.Semantics().Single(node => node.Is(SemanticState.Focused)).Bounds.Y)
            .IsEqualTo(24 + 40f);

        host.PointerUp(250, 24 + 50);
        host.Settle();
        await Assert.That(app.Ledger.Drawing).IsFalse();
        await Assert.That(app.Ledger.BoxesDrawn).IsEqualTo(1);
    }

    [Test]
    public async Task ATitleIsPressedFittedAndDraggedToAnotherPlace()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new LedgerApp();
        using HeadlessHost host = Open(app, fonts);

        host.Click("Payee");
        await Assert.That(app.Ledger.Sorted).IsEqualTo(1);
        host.Click(200, 12, clicks: 2);
        await Assert.That(app.Ledger.Fitted).IsGreaterThan(150f); // the long name's, wider than its column

        host.DragTo(200, 12, 20, 12);
        host.Settle();
        await Assert.That((app.Ledger.Moving, app.Ledger.MovedTo)).IsEqualTo((1, 0));
    }

    // The titles go sideways with the rows, and the first cell of each stays where it was.
    [Test]
    public async Task PinnedCellsStayAndTheRestGoWithTheirTitles()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new LedgerApp();
        using HeadlessHost host = Open(app, fonts);
        app.Notes = "one\ntwo\nthree"; // laid out after the rows: the titles still go with those
        app.Invalidate();
        host.Settle();
        RectF Presented(string name) =>
            host.Snapshot.TryGetBounds(host.Find(name).VisualId, out RectF bounds) ? bounds : default;

        host.Wheel(200, 100, 100, 0);
        host.Settle();
        await Assert.That(Presented("Day").X).IsEqualTo(0f);
        await Assert.That(Presented("day 0").X).IsEqualTo(0f);
        float payee = Presented("Payee").X;
        await Assert.That(payee).IsLessThan(130f);
        await Assert.That(Presented("a payee with a long name").X).IsEqualTo(payee);
    }

    [Test]
    public async Task TheListHearsHowFarDownItsRowsAreShown()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new LedgerApp();
        using HeadlessHost host = Open(app, fonts);
        await Assert.That(app.Ledger.Read).IsEqualTo(10);

        host.Wheel(200, 100, 0, 100);
        host.Settle();
        await Assert.That(app.Ledger.Read).IsBetween(12, 20);
    }

    private static HeadlessHost Open(PlaylistApp app, FontLibrary fonts)
    {
        var host = new HeadlessHost(app, new HeadlessOptions { Width = 300, Height = 200, Fonts = fonts });
        host.Settle();
        return host;
    }

    private static bool Focused(HeadlessHost host, string song) =>
        host.Find(song, Role.Option).Is(SemanticState.Focused);

    [Test]
    public async Task APressSaysWhichRowAndWhatInItAndGivesItTheFocus()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new PlaylistApp();
        using HeadlessHost host = Open(app, fonts);

        host.Click(50, 50);
        host.Settle();
        await Assert.That(app.Playlist.Song).IsEqualTo(2);
        await Assert.That(app.Playlist.Starred).IsEqualTo(-1);
        await Assert.That(app.Told).IsEqualTo(1);
        await Assert.That(Focused(host, "Song 2")).IsTrue();

        host.Click(210, 70);
        host.Settle();
        await Assert.That(app.Playlist.Starred).IsEqualTo(3);
        await Assert.That(app.Told).IsEqualTo(2);
    }

    // The rows past the few built are reached all the same, and the focus goes with them.
    [Test]
    public async Task KeysAndTypingReachRowsThatAreNotBuilt()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new PlaylistApp();
        using HeadlessHost host = Open(app, fonts);
        host.Click(50, 10);
        host.Settle();

        host.Key(Keys.End);
        host.Settle();
        await Assert.That(app.Playlist.Song).IsEqualTo(999);
        await Assert.That(Focused(host, "Song 999")).IsTrue();

        host.Key(Keys.PageUp);
        host.Settle();
        await Assert.That(app.Playlist.Song).IsEqualTo(990); // ten rows fit, so a page is nine

        host.Type("wa");
        host.Settle();
        await Assert.That(app.Playlist.Song).IsEqualTo(700);
        await Assert.That(Focused(host, "Waltz")).IsTrue();
    }

    [Test]
    public async Task TheFocusFollowsTheRowTheAppMovesTo()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new PlaylistApp();
        using HeadlessHost host = Open(app, fonts);
        host.Click(50, 10);
        host.Settle();

        app.Playlist.Song = 4;
        app.Invalidate();
        host.Settle();
        await Assert.That(Focused(host, "Song 4")).IsTrue();
        host.Key(Keys.Down);
        await Assert.That(app.Playlist.Song).IsEqualTo(5);
    }
}
