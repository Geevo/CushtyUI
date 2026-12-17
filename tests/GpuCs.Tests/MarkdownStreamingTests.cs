using System.Text;
using GpuCs.Text;

namespace GpuCs.Tests;

// A reply read again as it streams in: Parse with the document read before keeps the parts the text still decides,
// and while streaming, what the end leaves half made shows as it will be made.
public class MarkdownStreamingTests
{
    // Every kind of block, and the ways one changes what's around it: a setext underline, a list going loose over a
    // blank line, a quote's lazy line, a table's header, a fence in an item, a definition used before it's made.
    private const string Everything = """
        # Title

        A paragraph with **bold**, *italic*, `code`, ~~struck~~ and [a link](https://example.com) and [ref][r].
        It goes on a second line.

        Setext heading
        ==============

        - one
        - two

          still two, after a blank line
        - three
            - nested
        1. first
        2. second

        3. third, loose

        > quoted
        lazy line

        > another quote

        | Name | Count |
        |:-----|------:|
        | a    | 1     |
        | b `|` | 2    |

        ```cs
        var x = 1;

        var y = 2;
        ```

        ~~~
        tilde fence
        ~~~

            indented code

        after the code

        ---

        - item with a fence:

              ```
              inside
              ```

        [r]: https://example.com/ref
        Last paragraph.

        """;

    private static IEnumerable<string> Corpus()
    {
        yield return Everything;
        yield return Everything.Replace("\n", "\r\n");
        yield return Read("llms.txt");
        yield return Read("docs/rune-pitfalls.md");
        string reference = Read("docs/reference.md");
        yield return reference[..Math.Min(reference.Length, 40_000)];
    }

    private static string Read(string path)
    {
        string? folder = AppContext.BaseDirectory;
        while (folder != null && !File.Exists(Path.Combine(folder, "GpuCs.slnx")))
        {
            folder = Path.GetDirectoryName(folder);
        }

        return File.ReadAllText(Path.Combine(folder!, path));
    }

    // What a document shows: each part's kind and content, a rich part's blocks with their marks and numbers.
    private static string Describe(MarkdownDocument document)
    {
        var text = new StringBuilder();
        foreach (MarkdownPart part in document.Parts)
        {
            text.Append(part.Kind).Append(": ");
            switch (part.Kind)
            {
                case MarkdownPartKind.Code:
                    text.Append(part.Language).Append(" | ").Append(part.Code);
                    break;
                case MarkdownPartKind.Table:
                    text.AppendJoin(",", part.Table!.Alignments).Append(" | ");
                    foreach (RichTextState cell in part.Table.Header)
                    {
                        text.Append(cell.ToMarkdown()).Append(" | ");
                    }

                    foreach (RichTextState[] row in part.Table.Rows)
                    {
                        foreach (RichTextState cell in row)
                        {
                            text.Append(cell.ToMarkdown()).Append(" | ");
                        }

                        text.Append('\n');
                    }

                    break;
                default:
                    DescribeBlocks(part.Rich!, text);
                    break;
            }

            text.Append('\n');
        }

        return text.ToString();
    }

    private static void DescribeBlocks(RichTextState rich, StringBuilder text)
    {
        for (int block = 0; block < rich.BlockCount; block++)
        {
            text.Append(rich.Block(block)).Append(' ').Append(rich.ListNumber(block)).Append(' ')
                .Append(rich.BlockAlign(block)).Append(" [").Append(rich.BlockText(block)).Append("] ");
        }

        text.Append(rich.ToMarkdown());
    }

    // Prose is a part a block, each read on its own: run by run, the blocks are those the run read whole has.
    [Test]
    public async Task ProseReadAPartABlockReadsAsTheWholeRun()
    {
        foreach (string markdown in Corpus())
        {
            MarkdownDocument document = MarkdownDocument.Parse(markdown);
            IReadOnlyList<MarkdownPart> parts = document.Parts;
            for (int first = 0; first < parts.Count;)
            {
                if (parts[first].Kind != MarkdownPartKind.Rich)
                {
                    first++;
                    continue;
                }

                int last = first;
                while (last + 1 < parts.Count && parts[last + 1].Kind == MarkdownPartKind.Rich)
                {
                    last++;
                }

                int end = last + 1 < parts.Count ? parts[last + 1].Start : markdown.Length;
                RichTextState whole = RichTextState.FromMarkdown(
                    markdown[parts[first].Start..end].TrimEnd('\r', '\n'),
                    RichTextState.FindReferences(markdown));
                var pieces = new StringBuilder();
                var blocks = new StringBuilder();
                for (int part = first; part <= last; part++)
                {
                    RichTextState rich = parts[part].Rich!;
                    for (int block = 0; block < rich.BlockCount; block++)
                    {
                        pieces.Append(rich.Block(block)).Append(' ').Append(rich.ListNumber(block))
                            .Append(" [").Append(rich.BlockText(block)).Append("] ");
                    }
                }

                for (int block = 0; block < whole.BlockCount; block++)
                {
                    if (whole.IsEmpty && whole.Block(block).Kind == RichBlockKind.Paragraph)
                    {
                        continue;
                    }

                    blocks.Append(whole.Block(block)).Append(' ').Append(whole.ListNumber(block))
                        .Append(" [").Append(whole.BlockText(block)).Append("] ");
                }

                await Assert.That(pieces.ToString()).IsEqualTo(blocks.ToString());
                first = last + 1;
            }

            await Assert.That(parts.Count(part => part.Kind == MarkdownPartKind.Rich)).IsGreaterThan(3);
        }
    }

    // Text arriving a few characters at a time, each read with the document before it: at every step it's the
    // document the text read on its own gives.
    [Test]
    public async Task ReadingWithThePreviousDocumentGivesWhatReadingItAloneGives()
    {
        var random = new Random(7);
        foreach (string markdown in Corpus())
        {
            MarkdownDocument? document = null;
            int kept = 0;
            for (int length = 0; length < markdown.Length;)
            {
                length = Math.Min(markdown.Length, length + random.Next(1, markdown.Length > 10_000 ? 90 : 9));
                string text = markdown[..length];
                MarkdownDocument? before = document;
                document = MarkdownDocument.Parse(text, previous: document);
                kept += before == null ? 0 : document.Parts.Count(part => before.Parts.Contains(part));
                string expected = Describe(MarkdownDocument.Parse(text));
                if (Describe(document) != expected)
                {
                    await Assert.That(Describe(document))
                        .IsEqualTo(expected)
                        .Because($"at {length} of {markdown.Length}");
                }
            }

            await Assert.That(kept).IsGreaterThan(0);
        }
    }

    // While streaming, each step read with the document before it shows what the text so far shows read alone; the
    // finished text read once more without streaming is what reading it whole gives.
    [Test]
    public async Task StreamingEndsAsReadingTheWholeText()
    {
        var random = new Random(11);
        foreach (string markdown in Corpus())
        {
            MarkdownDocument? document = null;
            for (int length = 0; length < markdown.Length;)
            {
                length = Math.Min(markdown.Length, length + random.Next(1, markdown.Length > 10_000 ? 90 : 9));
                string text = markdown[..length];
                document = MarkdownDocument.Parse(text, previous: document, streaming: true);
                string expected = Describe(MarkdownDocument.Parse(text, streaming: true));
                if (Describe(document) != expected)
                {
                    await Assert.That(Describe(document))
                        .IsEqualTo(expected)
                        .Because($"at {length} of {markdown.Length}");
                }
            }

            document = MarkdownDocument.Parse(markdown, previous: document);
            await Assert.That(Describe(document)).IsEqualTo(Describe(MarkdownDocument.Parse(markdown)));
        }
    }

    // A reply growing at its end keeps the parts before its last block, the same objects, layout and selection in
    // them kept by the tree.
    [Test]
    public async Task APartBeforeTheChangeIsKeptAsItWas()
    {
        MarkdownDocument first = MarkdownDocument.Parse("# Title\n\nOne paragraph.\n\nTwo para", streaming: true);
        MarkdownDocument second = MarkdownDocument.Parse(
            "# Title\n\nOne paragraph.\n\nTwo paragraphs.\n\nThree", previous: first, streaming: true);
        await Assert.That(second.Parts.Count).IsEqualTo(4);
        await Assert.That(second.Parts[0]).IsSameReferenceAs(first.Parts[0]);
        await Assert.That(second.Parts[1]).IsSameReferenceAs(first.Parts[1]);
        await Assert.That(second.Parts[2]).IsNotSameReferenceAs(first.Parts[2]);
        await Assert.That(second.Parts[0].Rich!.Document).IsSameReferenceAs(second);
    }

    // A definition arriving after its use: every part is read again, and the earlier link goes to it.
    [Test]
    public async Task ADefinitionArrivingLaterReachesTheLinksBeforeIt()
    {
        MarkdownDocument first = MarkdownDocument.Parse("See [the docs][d].\n\nMore text.\n\nEven more.\n\n");
        MarkdownDocument second = MarkdownDocument.Parse(
            "See [the docs][d].\n\nMore text.\n\nEven more.\n\n[d]: https://example.com\n", previous: first);
        await Assert.That(second.Parts[0]).IsNotSameReferenceAs(first.Parts[0]);
        await Assert.That(second.Parts[0].Rich!.ToMarkdown()).IsEqualTo("See [the docs](https://example.com).");
    }

    private static string Shown(string markdown)
    {
        MarkdownDocument document = MarkdownDocument.Parse(markdown, streaming: true);
        var text = new StringBuilder();
        foreach (MarkdownPart part in document.Parts)
        {
            text.Append(part.Kind switch
            {
                MarkdownPartKind.Rich => part.Rich!.ToMarkdown(),
                MarkdownPartKind.Code => $"<code {part.Language}>{part.Code}</code>",
                _ => "<table>",
            }).Append('\n');
        }

        return text.ToString().TrimEnd('\n');
    }

    // What the end of a reply leaves half made shows as it will be made, and nothing of its marks.
    [Test]
    [Arguments("Run `host.Set", "Run `host.Set`")]
    [Arguments("This is **very imp", "This is **very imp**")]
    [Arguments("This is **very imp ", "This is **very imp**")]
    [Arguments("A *soft **and strong", "A *soft **and strong***")]
    [Arguments("See [the docs](https://exa", "See [the docs](https://exa)")]
    [Arguments("A tick at the end `", "A tick at the end")]
    [Arguments("Two stars at the end **", "Two stars at the end")]
    [Arguments("Done **bold** and `code`.", "Done **bold** and `code`.")]
    [Arguments("2 * 3 = 6", "2 \\* 3 = 6")]
    [Arguments("snake_case_na", "snake_case_na")]
    [Arguments("- one **item\n- two **it", "- one \\*\\*item\n- two **it**")]
    [Arguments("Intro.\n\n##", "Intro.")]
    [Arguments("Intro.\n\n```py", "Intro.")]
    [Arguments("Intro.\n\n``", "Intro.")]
    [Arguments("Intro.\n\n`code` begins this", "Intro.\n\n`code` begins this")]
    [Arguments("Intro.\n\n```py\nprint(1)\n", "Intro.\n<code py>print(1)</code>")]
    [Arguments("Intro.\n\n```py\nprint(1)\n``", "Intro.\n<code py>print(1)</code>")]
    [Arguments("Intro.\n\n| Name | Count |", "Intro.")]
    [Arguments("Intro.\n\n| Name | Count |\n|---", "Intro.")]
    [Arguments("Intro.\n\n| Name | Count |\n|---|---|\n| a", "Intro.\n<table>")]
    public async Task WhatTheEndLeavesHalfMadeShowsMade(string markdown, string shown)
    {
        await Assert.That(Shown(markdown)).IsEqualTo(shown);
    }
}
