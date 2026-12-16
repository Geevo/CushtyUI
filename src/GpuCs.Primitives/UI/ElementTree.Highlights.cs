using System.Numerics;
using GpuCs.Compositing;
using GpuCs.Text;

namespace GpuCs.UI;

// A document's highlights, as what a search found: each is marked on its block's text, which Marks draws. They show
// whether the document has the focus or not, so a find bar can keep it, and are worked out again only when the matches,
// the blocks or the current match change.
public sealed partial class ElementTree<TMsg>
{
    private int[] _findRoots = new int[4];
    private int _findRootCount;
    private int _findPass;

    private void AddFindRoot(int node)
    {
        if (_findRootCount == _findRoots.Length)
        {
            Array.Resize(ref _findRoots, _findRootCount * 2);
        }

        _findRoots[_findRootCount++] = node;
    }

    // After each render: every document whose matches, blocks or current match changed sends its highlights again.
    private void SyncFind()
    {
        if (_findRootCount == 0)
        {
            return;
        }

        _findPass++;
        int kept = 0;
        for (int i = 0; i < _findRootCount; i++)
        {
            int root = _findRoots[i];
            ref Node node = ref _nodes[root];
            if (!node.Alive || node.Part != DocumentPart.Document || node.FindPass == _findPass)
            {
                if (node.FindPass != _findPass)
                {
                    node.FindRoot = false;
                }

                continue;
            }

            node.FindPass = _findPass;
            _findRoots[kept++] = root;
            SyncFind(root);
        }

        _findRootCount = kept;
    }

    private void SyncFind(int root)
    {
        if (_documents.At(root) is not { } document || !_documents.IsCurrent(root))
        {
            return;
        }

        ref Node node = ref _nodes[root];
        int key = 0;
        if (document.LitCount > 0)
        {
            int shape = HashCode.Combine(
                document.LitVersion,
                document.ShapeVersion,
                document.LitStrong,
                _documents.ShapeOf(root),
                _documents.Generation);
            key = shape | 1;
        }

        if (key == node.FindKey)
        {
            return;
        }

        node.FindKey = key;
        ReadOnlySpan<int> paragraphs = _documents.Paragraphs(root);
        for (int block = 0; block < paragraphs.Length; block++)
        {
            int paragraph = paragraphs[block];
            if (paragraph < 0)
            {
                continue;
            }

            if (!_nodes[paragraph].ShowsPlaceholder)
            {
                AddMatches(document, block);
            }

            if (_marks.Set(paragraph, MarkSource.Find))
            {
                _marks.Send(paragraph);
            }
        }

        RevealMatch(root, document);
    }

    // Scrolls a new current match into view, with room around it, as find does in a browser: the find bar keeps the
    // focus, so the caret's own reveal doesn't run.
    private void RevealMatch(int root, DocumentState document)
    {
        int match = document.LitStrong;
        if (match < 0)
        {
            return;
        }

        int start = document.LitAt(match).Start;
        long shown = ((long)document.LitVersion << 32) | (uint)start;
        if (_nodes[root].FindShown == shown)
        {
            return;
        }

        _nodes[root].FindShown = shown;
        int block = document.BlockOf(start);
        int paragraph = _documents.Paragraph(root, block);
        if (paragraph < 0)
        {
            return;
        }

        ref Node para = ref _nodes[paragraph];
        TextLayout layout = _nodes[paragraph].TextLayout!;
        int at = Documents.ToDisplay(document, block, start);
        int line = layout.LineOf(at);
        float top = 0;
        float lineHeight = layout.LineHeight;
        if (line < layout.LineCount)
        {
            top = layout.Lines[line].Top;
            lineHeight = layout.Lines[line].Height;
        }

        Vector4 textBox = para.SentTextBox;
        float x = para.SentRect.X + textBox.X + layout.CaretX(at, line) + layout.AlignOffset(line, textBox.Z);
        float y = para.SentRect.Y + textBox.Y + layout.PlaceOffsetY(textBox.W) + top;
        for (int scroller = root; scroller >= 0; scroller = _nodes[scroller].Parent)
        {
            if (_nodes[scroller].Layout.Scroll == ScrollMode.None)
            {
                continue;
            }

            RectF origin = _nodes[scroller].Rect;
            const float Room = 48;
            var around = new RectF(x - origin.X - Room, y - origin.Y - Room, 2 * Room, lineHeight + (2 * Room));
            Send(CompositorCommand.Reveal(scroller + 1, around, Now));
            return;
        }
    }

    // What was found in a block of document.
    private void AddMatches(DocumentState document, int block)
    {
        int from = document.BlockStart(block);
        int to = document.BlockEnd(block);
        int composing = document.BlockOf(document.Caret) == block ? document.Preedit.Length : 0;
        for (int match = document.FirstLitFrom(from); match < document.LitCount; match++)
        {
            (int start, int end) = document.LitAt(match);
            if (start >= to)
            {
                break;
            }

            _marks.Add(new MarkRange(
                SpellDisplay(start, from, document.Caret, composing, start: true),
                SpellDisplay(Math.Min(end, to), from, document.Caret, composing, start: false),
                match == document.LitStrong ? MarkLook.CurrentMatch : MarkLook.Match));
        }
    }
}
