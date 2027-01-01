using CushtyUI.Compositing;

namespace CushtyUI.Tests;

/// <summary>What a search found in a document, shown on its blocks with no tree round them.</summary>
public class MatchesTests
{
    private sealed class Sent : ICompositorSink
    {
        public readonly List<CompositorCommand> Commands = [];

        public void Send(in CompositorCommand command) => Commands.Add(command);

        public void SendGlyphs(int visual, ReadOnlySpan<PlacedGlyph> glyphs) { }

        public int Reveals => Commands.Count(command => command.Kind == CommandKind.ScrollIntoView);
    }

    private static string Found(Nodes nodes, int paragraph) =>
        MarksTests.Marked(nodes, paragraph, MarkSource.Find);

    [Test]
    public async Task EachMatchIsMarkedOnItsBlockAndOnlyWhereItChanged()
    {
        var sent = new Sent();
        (Documents documents, Nodes nodes, ScriptState script, int root, Marks marks) =
            DocumentsTests.Of("an ox\nox, ox", sent);
        var matches = new Matches(nodes, marks, new Scrollers(nodes, new Sender(sent)), documents);
        matches.Take(root);
        script.Light("ox");

        matches.Sync();

        int first = documents.Paragraph(root, 0);
        int second = documents.Paragraph(root, 1);
        await Assert.That(Found(nodes, first)).IsEqualTo("3-5 Match");
        await Assert.That(Found(nodes, second)).IsEqualTo("0-2 Match, 4-6 Match");

        sent.Commands.Clear();
        matches.Sync();
        await Assert.That(sent.Commands).IsEmpty();

        script.Light("");
        matches.Sync();
        await Assert.That(nodes[first].Marks == null && nodes[second].Marks == null).IsTrue();
    }

    [Test]
    public async Task ANewCurrentMatchIsScrolledToOnce()
    {
        var sent = new Sent();
        (Documents documents, Nodes nodes, ScriptState script, int root, Marks marks) =
            DocumentsTests.Of("ox\nox", sent);
        nodes[root].Layout.Scroll = ScrollMode.Vertical;
        var matches = new Matches(nodes, marks, new Scrollers(nodes, new Sender(sent)), documents);
        matches.Take(root);
        script.Light("ox");
        script.Current = 1;

        matches.Sync();
        int reveals = sent.Reveals;
        documents.Updated(); // an update that changed nothing of the document: it may have been scrolled away from
        matches.Sync();
        int again = sent.Reveals;
        script.Current = 0;
        matches.Sync();

        await Assert.That((reveals, again, sent.Reveals)).IsEqualTo((1, 1, 2));
        await Assert.That(Found(nodes, documents.Paragraph(root, 0))).IsEqualTo("0-2 CurrentMatch");
    }

    [Test]
    public async Task ADocumentThatWentIsLookedAtNoMore()
    {
        var sent = new Sent();
        (Documents documents, Nodes nodes, ScriptState script, int root, Marks marks) =
            DocumentsTests.Of("ox", sent);
        var matches = new Matches(nodes, marks, new Scrollers(nodes, new Sender(sent)), documents);
        matches.Take(root);
        script.Light("ox");
        matches.Drop(root);
        documents.Drop(root);

        matches.Sync();

        await Assert.That(sent.Commands).IsEmpty();
    }
}
