using GpuCs.Desktop;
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

public class OwnListTests
{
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
