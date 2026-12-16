using GpuCs.Compositing;
using GpuCs.Text;

namespace GpuCs.UI;

// A document's highlights, as what a search found: each is a MatchRect behind the text on its block's own visual,
// beside the selection's rects; the strong one is sent twice. They show whether the document has the focus or not, so
// a find bar can keep it. Sent again only when the matches, the blocks or the current match change.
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
        if (_controls[root] is not DocumentState document || !DocumentIsCurrent(root))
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
                _documentShapes[root],
                _documentGeneration);
            key = shape | 1;
        }

        if (key == node.FindKey)
        {
            return;
        }

        node.FindKey = key;
        MapDocument(root);
        for (int block = 0; block < _documentMapCount; block++)
        {
            int paragraph = _documentMap[block];
            if (paragraph >= 0 && MatchHashOf(paragraph) != _nodes[paragraph].MatchHash)
            {
                SendSelectRects(paragraph);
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
        int paragraph = BlockParagraph(root, block);
        if (paragraph < 0)
        {
            return;
        }

        ref Node para = ref _nodes[paragraph];
        TextLayout layout = _texts[paragraph]!;
        int at = DocumentToDisplay(document, block, start);
        int line = layout.LineOf(at);
        float top = 0;
        float lineHeight = layout.LineHeight;
        if (line < layout.LineCount)
        {
            top = layout.Lines[line].Top;
            lineHeight = layout.Lines[line].Height;
        }

        System.Numerics.Vector4 textBox = para.SentTextBox;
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
            Send(CompositorCommand.Reveal(scroller + 1, around, _now));
            return;
        }
    }

    /// <summary>
    /// The matches shown on block node <paramref name="blockNode"/>: its editor's state, the block's range
    /// [<paramref name="from"/>, <paramref name="to"/>), its first match, and a composition of <paramref name="pre"/>
    /// characters at <paramref name="caret"/>. False if it shows none.
    /// </summary>
    private bool MatchSource(
        int blockNode,
        out DocumentState document,
        out int from,
        out int to,
        out int first,
        out int caret,
        out int pre)
    {
        document = null!;
        from = to = first = caret = pre = 0;
        ref Node node = ref _nodes[blockNode];
        if (node.Part != DocumentPart.Block || node.ShowsPlaceholder)
        {
            return false;
        }

        int root = DocumentAbove(blockNode);
        if (root < 0 || _controls[root] is not DocumentState st || st.LitCount == 0 || !DocumentIsCurrent(root))
        {
            return false;
        }

        int block = node.OptionIndex;
        if ((uint)block >= (uint)st.BlockCount)
        {
            return false;
        }

        document = st;
        from = st.BlockStart(block);
        to = st.BlockEnd(block);
        first = st.FirstLitFrom(from);
        if (first >= st.LitCount || st.LitAt(first).Start >= to)
        {
            return false;
        }

        caret = st.Caret;
        pre = st.BlockOf(st.Caret) == block ? st.Preedit.Length : 0;
        return true;
    }

    private int MatchHashOf(int blockNode)
    {
        if (!MatchSource(
            blockNode, out DocumentState document, out int from, out int to, out int first, out int caret, out int pre))
        {
            return 0;
        }

        int hash = 17;
        int current = document.LitStrong;
        for (int match = first; match < document.LitCount && document.LitAt(match).Start < to; match++)
        {
            int matchEnd = Math.Min(document.LitAt(match).End, to);
            hash = unchecked((hash * 31) + SpellDisplay(document.LitAt(match).Start, from, caret, pre, start: true));
            hash = unchecked((hash * 31) + SpellDisplay(matchEnd, from, caret, pre, start: false));
            if (match == current)
            {
                hash = unchecked((hash * 7) + 1);
            }
        }

        return hash | 1;
    }

    /// <summary>
    /// Node n's find highlights: each match's glyphs on each line, the current match twice. Counts them, or sends them.
    /// </summary>
    private int MatchRects(int blockNode, TextLayout layout, bool send)
    {
        if (!MatchSource(
            blockNode, out DocumentState document, out int from, out int to, out int first, out int caret, out int pre))
        {
            if (send)
            {
                _nodes[blockNode].MatchHash = 0;
            }

            return 0;
        }

        ref Node node = ref _nodes[blockNode];
        int length = layout.Text.Length;
        int current = document.LitStrong;
        System.Numerics.Vector4 box = node.SentTextBox;
        float dy = layout.PlaceOffsetY(box.W);
        ReadOnlySpan<TextLine> lines = layout.Lines;
        ReadOnlySpan<LayoutGlyph> glyphs = layout.Glyphs;
        int rects = 0;
        for (int match = first; match < document.LitCount && document.LitAt(match).Start < to; match++)
        {
            int shownStart = SpellDisplay(document.LitAt(match).Start, from, caret, pre, start: true);
            int shownEnd = SpellDisplay(Math.Min(document.LitAt(match).End, to), from, caret, pre, start: false);
            int matchStart = Math.Clamp(shownStart, 0, length);
            int matchEnd = Math.Clamp(shownEnd, matchStart, length);
            int times = match == current ? 2 : 1;
            for (int lineIndex = 0; lineIndex < lines.Length; lineIndex++)
            {
                ref readonly TextLine line = ref lines[lineIndex];
                if (matchEnd <= line.CharStart || matchStart >= line.CharEnd)
                {
                    continue;
                }

                float align = layout.AlignOffset(lineIndex, box.Z);
                float top = box.Y + dy + line.Top;
                for (int i = line.Start; i < line.Start + line.Count;)
                {
                    if (!Selected(glyphs[i].Cluster, matchStart, matchEnd, in line))
                    {
                        i++;
                        continue;
                    }

                    float x0 = glyphs[i].X;
                    float x1 = x0 + glyphs[i].Advance;
                    int lineEnd = line.Start + line.Count;
                    for (i++; i < lineEnd && Selected(glyphs[i].Cluster, matchStart, matchEnd, in line); i++)
                    {
                        x0 = MathF.Min(x0, glyphs[i].X);
                        x1 = MathF.Max(x1, glyphs[i].X + glyphs[i].Advance);
                    }

                    for (int copy = 0; copy < times; copy++)
                    {
                        if (send)
                        {
                            Send(CompositorCommand.Rect(
                                blockNode + 1,
                                CommandKind.MatchRect,
                                box.X + align + x0,
                                top,
                                x1 - x0,
                                line.Height,
                                _now));
                        }

                        rects++;
                    }
                }
            }
        }

        if (send)
        {
            node.MatchHash = MatchHashOf(blockNode);
        }

        return rects;
    }
}
