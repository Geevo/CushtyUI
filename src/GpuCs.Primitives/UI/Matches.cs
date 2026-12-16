using System.Numerics;
using GpuCs.Compositing;
using GpuCs.Text;

namespace GpuCs.UI;

/// <summary>
/// What a search found in each document: every match is marked on its block's text, and a new current match is
/// scrolled into view. They show whether the document has the focus or not, so a find bar can keep it. What is found
/// is the document's to say (<see cref="DocumentState"/>'s highlights): this shows it, and only where it changed.
/// </summary>
internal sealed class Matches(Nodes nodes, Sender sender, Marks marks, Documents documents)
{
    // Kept clear round a match that is scrolled to.
    private const float Room = 48;

    private readonly Dictionary<int, Shown> _shown = new(2);

    // What was last shown of a document's matches.
    private sealed class Shown
    {
        public int Key;           // the matches and blocks they were marked for, 0 for none
        public long Current = -1; // the current match scrolled to: the version of the matches, and its start
    }

    /// <summary>Element <paramref name="root"/> is a document, whose matches are shown from now.</summary>
    public void Take(int root)
    {
        if (!_shown.ContainsKey(root))
        {
            _shown.Add(root, new Shown());
        }
    }

    /// <summary>Element <paramref name="root"/> is no document any more.</summary>
    public void Drop(int root) => _shown.Remove(root);

    /// <summary>After an update: marks the matches of each document where they, or its blocks, changed.</summary>
    public void Sync()
    {
        foreach ((int root, Shown shown) in _shown)
        {
            if (documents.At(root) is { } document && documents.IsCurrent(root))
            {
                Sync(root, document, shown);
            }
        }
    }

    private void Sync(int root, DocumentState document, Shown shown)
    {
        int key = Key(root, document);
        if (key == shown.Key)
        {
            return;
        }

        shown.Key = key;
        ReadOnlySpan<int> paragraphs = documents.Paragraphs(root);
        for (int block = 0; block < paragraphs.Length; block++)
        {
            int paragraph = paragraphs[block];
            if (paragraph < 0)
            {
                continue;
            }

            if (!nodes[paragraph].ShowsPlaceholder)
            {
                Add(document, block);
            }

            if (marks.Set(paragraph, MarkSource.Find))
            {
                marks.Send(paragraph);
            }
        }

        Reveal(root, document, shown);
    }

    // What the marks of a document depend on, 0 where nothing is found.
    private int Key(int root, DocumentState document)
    {
        if (document.LitCount == 0)
        {
            return 0;
        }

        int found = HashCode.Combine(
            document.LitVersion,
            document.ShapeVersion,
            document.LitStrong,
            documents.ShapeOf(root),
            documents.Generation);
        return found | 1;
    }

    // What was found in a block of document.
    private void Add(DocumentState document, int block)
    {
        int from = document.BlockStart(block);
        int to = document.BlockEnd(block);
        int composing = Documents.Composing(document, block);
        for (int match = document.FirstLitFrom(from); match < document.LitCount; match++)
        {
            (int start, int end) = document.LitAt(match);
            if (start >= to)
            {
                break;
            }

            MarkLook look = match == document.LitStrong ? MarkLook.CurrentMatch : MarkLook.Match;
            var range = new MarkRange(start - from, Math.Min(end, to) - from, look);
            marks.Add(in range, document.Caret - from, composing);
        }
    }

    // Scrolls a new current match into view, with room around it, as find does in a browser: the find bar keeps the
    // focus, so the caret's own reveal doesn't run.
    private void Reveal(int root, DocumentState document, Shown shown)
    {
        int match = document.LitStrong;
        if (match < 0)
        {
            return;
        }

        int start = document.LitAt(match).Start;
        long current = ((long)document.LitVersion << 32) | (uint)start;
        if (shown.Current == current)
        {
            return;
        }

        shown.Current = current;
        int block = document.BlockOf(start);
        int paragraph = documents.Paragraph(root, block);
        if (paragraph < 0)
        {
            return;
        }

        ref Node node = ref nodes[paragraph];
        TextLayout layout = node.TextLayout!;
        int at = Documents.ToDisplay(document, block, start);
        int line = layout.LineOf(at);
        float top = 0;
        float lineHeight = layout.LineHeight;
        if (line < layout.LineCount)
        {
            top = layout.Lines[line].Top;
            lineHeight = layout.Lines[line].Height;
        }

        Vector4 textBox = node.SentTextBox;
        float x = node.SentRect.X + textBox.X + layout.CaretX(at, line) + layout.AlignOffset(line, textBox.Z);
        float y = node.SentRect.Y + textBox.Y + layout.PlaceOffsetY(textBox.W) + top;
        for (int scroller = root; scroller >= 0; scroller = nodes[scroller].Parent)
        {
            if (nodes[scroller].Layout.Scroll == ScrollMode.None)
            {
                continue;
            }

            RectF origin = nodes[scroller].Rect;
            var around = new RectF(x - origin.X - Room, y - origin.Y - Room, 2 * Room, lineHeight + (2 * Room));
            sender.Send(CompositorCommand.Reveal(scroller + 1, around, sender.Now));
            return;
        }
    }
}
