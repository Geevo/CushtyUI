using System.Numerics;
using GpuCs.Compositing;
using GpuCs.Text;

namespace GpuCs.UI;

// Spellchecking: text fields and documents marked .Spellcheck() keep their misspelled words in
// SpellMarks on their editor state, brought up to date after each update and on a timer while a whole-text check
// has words left or the caret left the word being typed. Each misspelling is a SpellRect on the text's own visual,
// beside the selection's rects, so marks moving re-renders nothing.
public sealed partial class ElementTree<TMsg>
{
    private int[] _spellRoots = new int[8];
    private int _spellRootCount;
    private int _spellPass;

    /// <summary>
    /// The checker for fields marked <c>Spellcheck</c>; null checks nothing. Setting it checks them again.
    /// </summary>
    public ISpellChecker? Spelling
    {
        get;
        set
        {
            if (ReferenceEquals(field, value))
            {
                return;
            }

            field = value;
            SyncSpelling(typed: false, force: true);
        }
    }

    private void AddSpellRoot(int node)
    {
        if (_spellRootCount == _spellRoots.Length)
        {
            Array.Resize(ref _spellRoots, _spellRootCount * 2);
        }

        _spellRoots[_spellRootCount++] = node;
    }

    /// <summary>When the spelling timer wants to run: now while there is checking left to do, else never.</summary>
    public double SpellTimerDue
    {
        get
        {
            if (_spellRootCount == 0)
            {
                return double.PositiveInfinity;
            }

            for (int i = 0; i < _spellRootCount; i++)
            {
                int root = _spellRoots[i];
                if (!_nodes[root].Alive || !_nodes[root].Spellcheck)
                {
                    return 0; // to drop it
                }

                if (SpellMarksOf(root) is { Pending: true })
                {
                    return 0;
                }

                if (Spelling != null && SpellKey(root) != _nodes[root].SpellKey)
                {
                    return 0;
                }
            }

            return double.PositiveInfinity;
        }
    }

    /// <summary>Checks the next slice of words, and the word the caret has left; sends the changed squiggles.</summary>
    public void SpellTimer(double now)
    {
        _now = now;
        SyncSpelling(typed: false, force: false);
    }

    private SpellMarks? SpellMarksOf(int node)
    {
        if (_editors[node] is { } editor)
        {
            return editor.SpellMarks;
        }

        if (_controls[node] is DocumentState document)
        {
            return document.SpellMarks;
        }

        return null;
    }

    // What a root's marks depend on besides the checker's answers: its text, caret, composition and focus.
    private int SpellKey(int node)
    {
        bool focused = node == _focused;
        if (_editors[node] is { } editor)
        {
            return HashCode.Combine(editor.Version, editor.SpellMarks?.Version ?? -1, focused, Spelling?.Version ?? 0);
        }

        if (_controls[node] is DocumentState document)
        {
            return HashCode.Combine(
                document.Version,
                document.ShapeVersion,
                document.SpellMarks?.Version ?? -1,
                focused,
                Spelling?.Version ?? 0,
                _documentShapes[node]);
        }

        return 0;
    }

    private void SyncSpelling(bool typed, bool force)
    {
        if (_spellRootCount == 0)
        {
            return;
        }

        _spellPass++;
        int kept = 0;
        for (int i = 0; i < _spellRootCount; i++)
        {
            int root = _spellRoots[i];
            ref Node node = ref _nodes[root];
            if (!node.Alive || !node.Spellcheck || node.SpellPass == _spellPass)
            {
                if (node.Alive && node.SpellPass != _spellPass)
                {
                    ClearSpelling(root);
                }

                continue; // dropped (or listed twice)
            }

            node.SpellPass = _spellPass;
            _spellRoots[kept++] = root;
            if (Spelling == null)
            {
                ClearSpelling(root);
                continue;
            }

            int key = SpellKey(root);
            if (!force && key == node.SpellKey && SpellMarksOf(root) is not { Pending: true })
            {
                continue;
            }

            bool focused = root == _focused;
            if (_editors[root] is { } editor)
            {
                SpellMarks marks = editor.SpellMarks ??= new SpellMarks();
                if (marks.Update(editor.Text, focused ? editor.Caret : -1, typed && focused, Spelling))
                {
                    _semanticChanges++;
                }

                if (SpellHashOf(root) != node.SpellHash)
                {
                    SendSelectRects(root);
                }
            }
            else if (_controls[root] is DocumentState document)
            {
                if (!DocumentIsCurrent(root))
                {
                    node.SpellKey = key;
                    continue; // its blocks are from before the edit
                }

                SpellMarks marks = document.KeepSpellMarks();
                if (marks.Update(document.Text, focused ? document.Caret : -1, typed && focused, Spelling))
                {
                    _semanticChanges++;
                }

                MapDocument(root);
                for (int block = 0; block < _documentMapCount; block++)
                {
                    int paragraph = _documentMap[block];
                    if (paragraph >= 0 && SpellHashOf(paragraph) != _nodes[paragraph].SpellHash)
                    {
                        SendSelectRects(paragraph);
                    }
                }
            }

            _nodes[root].SpellKey = SpellKey(root);
        }

        _spellRootCount = kept;
    }

    // A root that stopped checking: its marks go, and so do their squiggles.
    private void ClearSpelling(int node)
    {
        if (SpellMarksOf(node) is { Count: > 0 })
        {
            _semanticChanges++;
        }

        if (_editors[node] is { } editor)
        {
            editor.SpellMarks = null;
        }
        else if (_controls[node] is DocumentState document)
        {
            document.DropSpellMarks();
        }
        else
        {
            return;
        }

        if (_nodes[node].SpellHash != 0)
        {
            SendSelectRects(node);
        }

        if (_controls[node] is DocumentState && _nodes[node].Part == DocumentPart.Document)
        {
            MapDocument(node);
            for (int block = 0; block < _documentMapCount; block++)
            {
                int paragraph = _documentMap[block];
                if (paragraph >= 0 && _nodes[paragraph].SpellHash != 0)
                {
                    SendSelectRects(paragraph);
                }
            }
        }
    }

    /// <summary>
    /// The misspellings shown on text node <paramref name="index"/>: its marks, the part of the text it shows
    /// [<paramref name="from"/>, <paramref name="to"/>) with <paramref name="origin"/> at its display index 0, and a
    /// composition of <paramref name="pre"/> characters at <paramref name="caret"/>. False if it shows none.
    /// </summary>
    private bool SpellSource(
        int index,
        out SpellMarks marks,
        out int from,
        out int to,
        out int origin,
        out int caret,
        out int pre)
    {
        marks = null!;
        from = to = origin = caret = pre = 0;
        ref Node node = ref _nodes[index];
        if (node.ShowsPlaceholder || Spelling == null)
        {
            return false;
        }

        if (_editors[index] is { } editor)
        {
            if (!node.Spellcheck || editor.SpellMarks is not { Count: > 0 } editorMarks)
            {
                return false;
            }

            marks = editorMarks;
            to = editor.Text.Length;
            caret = editor.Caret;
            pre = editor.Preedit.Length;
            return true;
        }

        if (node.Part != DocumentPart.Block)
        {
            return false;
        }

        int root = DocumentAbove(index);
        if (root < 0
            || !_nodes[root].Spellcheck
            || DocumentAt(root).SpellMarks is not { Count: > 0 } documentMarks
            || !DocumentIsCurrent(root))
        {
            return false;
        }

        DocumentState document = DocumentAt(root);
        int block = node.OptionIndex;
        if ((uint)block >= (uint)document.BlockCount)
        {
            return false;
        }

        marks = documentMarks;
        from = origin = document.BlockStart(block);
        to = document.BlockEnd(block);
        caret = document.Caret;
        pre = document.BlockOf(document.Caret) == block ? document.Preedit.Length : 0;
        return true;
    }

    // Where the marks of node n are in its displayed text, folded into one number (0: none).
    private int SpellHashOf(int node)
    {
        if (!SpellSource(
            node, out SpellMarks marks, out int from, out int to, out int origin, out int caret, out int pre))
        {
            return 0;
        }

        int hash = 17;
        bool any = false;
        for (int mark = 0; mark < marks.Count; mark++)
        {
            int markStart = marks.StartOf(mark);
            int markEnd = marks.EndOf(mark);
            if (markEnd <= from || markStart >= to)
            {
                continue;
            }

            any = true;
            hash = unchecked((hash * 31) + SpellDisplay(markStart, origin, caret, pre, start: true));
            hash = unchecked((hash * 31) + SpellDisplay(markEnd, origin, caret, pre, start: false));
        }

        return any ? hash | 1 : 0;
    }

    // An index of the text as an index of what is shown: the composition sits at the caret.
    private static int SpellDisplay(int index, int origin, int caret, int pre, bool start)
    {
        // A start at the caret goes after the composition; an end at the caret stays before it.
        bool pastCaret = start ? index >= caret : index > caret;
        int shift = pre > 0 && pastCaret ? pre : 0;
        return index - origin + shift;
    }

    /// <summary>
    /// Text node <paramref name="index"/>'s squiggles: on each line, each stretch of a misspelled word's glyphs, as
    /// a wavy line under it. Counts them, or with <paramref name="send"/> sends them; records what was sent.
    /// </summary>
    private int SpellRects(int index, TextLayout layout, bool send)
    {
        if (!SpellSource(
            index, out SpellMarks marks, out int from, out int to, out int origin, out int caret, out int pre))
        {
            if (send)
            {
                _nodes[index].SpellHash = 0;
            }

            return 0;
        }

        ref Node node = ref _nodes[index];
        int length = layout.Text.Length;
        Vector4 box = node.SentTextBox;
        float dy = layout.PlaceOffsetY(box.W);
        ReadOnlySpan<TextLine> lines = layout.Lines;
        ReadOnlySpan<LayoutGlyph> glyphs = layout.Glyphs;
        TextStyle style = layout.Style;
        DecorationMetrics metrics = Shaper!.GetDecorationMetrics(style.Font, style.Size);
        float below = MathF.Max(1, metrics.UnderlineOffset - (metrics.UnderlineThickness * 0.5f));
        int rects = 0;
        for (int mark = 0; mark < marks.Count; mark++)
        {
            int markStart = marks.StartOf(mark);
            int markEnd = marks.EndOf(mark);
            if (markEnd <= from || markStart >= to)
            {
                continue;
            }

            int displayStart = Math.Clamp(SpellDisplay(markStart, origin, caret, pre, start: true), 0, length);
            int displayEnd = Math.Clamp(SpellDisplay(markEnd, origin, caret, pre, start: false), displayStart, length);
            if (displayEnd <= displayStart)
            {
                continue;
            }

            for (int lineIndex = 0; lineIndex < lines.Length; lineIndex++)
            {
                ref readonly TextLine line = ref lines[lineIndex];
                if (displayEnd <= line.CharStart || displayStart >= line.CharEnd)
                {
                    continue;
                }

                float align = layout.AlignOffset(lineIndex, box.Z);
                float y = box.Y + dy + line.Baseline + below;
                for (int i = line.Start; i < line.Start + line.Count;)
                {
                    if (!Selected(glyphs[i].Cluster, displayStart, displayEnd, in line))
                    {
                        i++;
                        continue;
                    }

                    float x0 = glyphs[i].X;
                    float x1 = x0 + glyphs[i].Advance;
                    int lineEnd = line.Start + line.Count;
                    for (i++; i < lineEnd && Selected(glyphs[i].Cluster, displayStart, displayEnd, in line); i++)
                    {
                        x0 = MathF.Min(x0, glyphs[i].X);
                        x1 = MathF.Max(x1, glyphs[i].X + glyphs[i].Advance);
                    }

                    if (send)
                    {
                        float left = box.X + align + x0;
                        Send(CompositorCommand.Squiggle(index + 1, left, y, x1 - x0, _now));
                    }

                    rects++;
                }
            }
        }

        if (send)
        {
            node.SpellHash = rects > 0 ? SpellHashOf(index) : 0;
        }

        return rects;
    }

    /// <summary>
    /// A text's formatting runs with its misspelled words folded in, for assistive technology (AT-SPI's
    /// invalid:spelling): runs split where a misspelling starts or ends. <paramref name="runs"/> unchanged if none.
    /// </summary>
    private List<TextAttributeRun>? SpellRuns(int node, List<TextAttributeRun>? runs, int length)
    {
        if (!_nodes[node].Spellcheck || Spelling == null || SpellMarksOf(node) is not { Count: > 0 } marks)
        {
            return runs;
        }

        var result = new List<TextAttributeRun>();
        int run = 0;
        int mark = 0;
        int count = runs?.Count ?? 0;
        int position = 0;
        while (position < length)
        {
            // what applies at i, and the next index where that changes
            while (run < count && runs![run].End <= position)
            {
                run++;
            }

            while (mark < marks.Count && marks.EndOf(mark) <= position)
            {
                mark++;
            }

            RichMark shown = run < count && runs![run].Start <= position ? runs[run].Marks : RichMark.None;
            bool wrong = mark < marks.Count && marks.StartOf(mark) <= position;
            int next = length;
            if (run < count)
            {
                next = Math.Min(next, runs![run].Start > position ? runs[run].Start : runs[run].End);
            }

            if (mark < marks.Count)
            {
                next = Math.Min(next, marks.StartOf(mark) > position ? marks.StartOf(mark) : marks.EndOf(mark));
            }

            if (shown != RichMark.None || wrong)
            {
                result.Add(new TextAttributeRun(position, next, shown, wrong));
            }

            position = next;
        }

        return result;
    }

    /// <summary>
    /// A right-button press on a text field or document, before its context menu opens: it takes the focus, and the
    /// caret goes to the press unless that is inside the selection, as desktops do, so the menu can offer the
    /// spelling of the word under the pointer. True if it was in one.
    /// </summary>
    public bool EditorContextPress(int hitVisualId, float x, float y, PresentationSnapshot? snapshot, double now)
    {
        _now = now;
        int hit = _nodes.OfVisual(hitVisualId);
        int node = EditorAbove(hit);
        if (node >= 0)
        {
            TextEditor editor = _editors[node]!;
            int index = EditorIndexAt(node, x, y, snapshot);
            if (_focused == node
                && editor.HasSelection
                && index >= editor.SelectionStart
                && index <= editor.SelectionEnd)
            {
                return true;
            }

            ClearTextSelection();
            SetFocus(node);
            editor.MoveTo(index);
            _stickyX = float.NaN;
            SyncEditor(node);
            SyncSpelling(typed: false, force: false);
            return true;
        }

        int root = DocumentAbove(hit);
        if (root < 0)
        {
            return false;
        }

        DocumentState document = DocumentAt(root);
        int at = DocumentIndexAt(root, x, y, snapshot);
        if (_focused == root && document.HasSelection && at >= document.SelectionStart && at <= document.SelectionEnd)
        {
            return true;
        }

        ClearTextSelection();
        int version = document.Version;
        SetFocus(root);
        document.MoveTo(at);
        _stickyX = float.NaN;
        SyncDocument(root);
        SyncSpelling(typed: false, force: false);
        if (document.Version != version)
        {
            QueueMessage(_clicks[root]);
        }

        return true;
    }
}
