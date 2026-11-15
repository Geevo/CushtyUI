using System.Numerics;
using GpuCs.Compositing;
using GpuCs.Text;

namespace GpuCs.UI;

// Spellchecking: text fields and rich editors marked .Spellcheck() keep their misspelled words in
// SpellMarks on their editor state, brought up to date after each update and on a timer while a whole-text check
// has words left or the caret left the word being typed. Each misspelling is a SpellRect on the text's own visual,
// beside the selection's rects, so marks moving re-renders nothing.
public sealed partial class ElementTree<TMsg>
{
    private int[] _spellRoots = new int[8];
    private int _spellRootCount;
    private int _spellPass;
    private ISpellChecker? _spelling;

    /// <summary>The checker for fields marked <c>Spellcheck</c>; null checks nothing. Setting it checks them again.</summary>
    public ISpellChecker? Spelling
    {
        get => _spelling;
        set
        {
            if (ReferenceEquals(_spelling, value)) return;
            _spelling = value;
            SyncSpelling(typed: false, force: true);
        }
    }

    private void AddSpellRoot(int n)
    {
        if (_spellRootCount == _spellRoots.Length) Array.Resize(ref _spellRoots, _spellRootCount * 2);
        _spellRoots[_spellRootCount++] = n;
    }

    /// <summary>When the spelling timer wants to run: now while there is checking left to do, else never.</summary>
    public double SpellTimerDue
    {
        get
        {
            if (_spellRootCount == 0) return double.PositiveInfinity;
            for (int i = 0; i < _spellRootCount; i++)
            {
                int n = _spellRoots[i];
                if (!_nodes[n].Alive || !_nodes[n].Spellcheck) return 0; // to drop it
                if (SpellMarksOf(n) is { Pending: true }) return 0;
                if (_spelling != null && SpellKey(n) != _nodes[n].SpellKey) return 0;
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

    private SpellMarks? SpellMarksOf(int n) =>
        _editors[n] is { } ed ? ed.SpellMarks : _controls[n] is RichTextState s ? s.SpellMarks : null;

    // What a root's marks depend on besides the checker's answers: its text, caret, composition and focus.
    private int SpellKey(int n)
    {
        bool focused = n == _focused;
        if (_editors[n] is { } ed)
            return HashCode.Combine(ed.Version, ed.SpellMarks?.Version ?? -1, focused, _spelling?.Version ?? 0);
        if (_controls[n] is RichTextState s)
            return HashCode.Combine(s.Version, s.ShapeVersion, s.SpellMarks?.Version ?? -1, focused, _spelling?.Version ?? 0, _richShapes[n]);
        return 0;
    }

    private void SyncSpelling(bool typed, bool force)
    {
        if (_spellRootCount == 0) return;
        _spellPass++;
        int w = 0;
        for (int i = 0; i < _spellRootCount; i++)
        {
            int n = _spellRoots[i];
            ref Node node = ref _nodes[n];
            if (!node.Alive || !node.Spellcheck || node.SpellPass == _spellPass)
            {
                if (node.Alive && node.SpellPass != _spellPass) ClearSpelling(n);
                continue; // dropped (or listed twice)
            }
            node.SpellPass = _spellPass;
            _spellRoots[w++] = n;
            if (_spelling == null) { ClearSpelling(n); continue; }
            int key = SpellKey(n);
            if (!force && key == node.SpellKey && SpellMarksOf(n) is not { Pending: true }) continue;
            bool focused = n == _focused;
            if (_editors[n] is { } ed)
            {
                SpellMarks marks = ed.SpellMarks ??= new SpellMarks();
                if (marks.Update(ed.Text, focused ? ed.Caret : -1, typed && focused, _spelling)) _semanticChanges++;
                if (SpellHashOf(n) != node.SpellHash) SendSelectRects(n);
            }
            else if (_controls[n] is RichTextState s)
            {
                if (!RichCurrent(n)) { node.SpellKey = key; continue; } // its blocks are from before the edit
                SpellMarks marks = s.SpellMarks ??= new SpellMarks();
                marks.Skip ??= s.IsCode;
                if (marks.Update(s.Text, focused ? s.Caret : -1, typed && focused, _spelling)) _semanticChanges++;
                MapRich(n);
                for (int b = 0; b < _richMapCount; b++)
                {
                    int p = _richMap[b];
                    if (p >= 0 && SpellHashOf(p) != _nodes[p].SpellHash) SendSelectRects(p);
                }
            }
            _nodes[n].SpellKey = SpellKey(n);
        }
        _spellRootCount = w;
    }

    // A root that stopped checking: its marks go, and so do their squiggles.
    private void ClearSpelling(int n)
    {
        if (SpellMarksOf(n) is { Count: > 0 }) _semanticChanges++;
        if (_editors[n] is { } ed) ed.SpellMarks = null;
        else if (_controls[n] is RichTextState s) s.SpellMarks = null;
        else return;
        if (_nodes[n].SpellHash != 0) SendSelectRects(n);
        if (_controls[n] is RichTextState && _nodes[n].Part == ControlPart.RichText)
        {
            MapRich(n);
            for (int b = 0; b < _richMapCount; b++)
            {
                int p = _richMap[b];
                if (p >= 0 && _nodes[p].SpellHash != 0) SendSelectRects(p);
            }
        }
    }

    /// <summary>
    /// The misspellings shown on text node <paramref name="n"/>: its marks, the part of the text it shows
    /// [<paramref name="from"/>, <paramref name="to"/>) with <paramref name="origin"/> at its display index 0, and a
    /// composition of <paramref name="pre"/> characters at <paramref name="caret"/>. False if it shows none.
    /// </summary>
    private bool SpellSource(int n, out SpellMarks marks, out int from, out int to, out int origin, out int caret, out int pre)
    {
        marks = null!;
        from = to = origin = caret = pre = 0;
        ref Node node = ref _nodes[n];
        if (node.ShowsPlaceholder || _spelling == null) return false;
        if (_editors[n] is { } ed)
        {
            if (!node.Spellcheck || ed.SpellMarks is not { Count: > 0 } m) return false;
            marks = m;
            to = ed.Text.Length;
            caret = ed.Caret;
            pre = ed.Preedit.Length;
            return true;
        }
        if (node.Part != ControlPart.RichBlock) return false;
        int root = RichRootAbove(n);
        if (root < 0 || !_nodes[root].Spellcheck || Rich(root).SpellMarks is not { Count: > 0 } rm || !RichCurrent(root)) return false;
        RichTextState s = Rich(root);
        int b = node.OptionIndex;
        if ((uint)b >= (uint)s.BlockCount) return false;
        marks = rm;
        from = origin = s.BlockStart(b);
        to = s.BlockEnd(b);
        caret = s.Caret;
        pre = s.BlockOf(s.Caret) == b ? s.Preedit.Length : 0;
        return true;
    }

    // Where the marks of node n are in its displayed text, folded into one number (0: none).
    private int SpellHashOf(int n)
    {
        if (!SpellSource(n, out SpellMarks marks, out int from, out int to, out int origin, out int caret, out int pre)) return 0;
        int h = 17;
        bool any = false;
        for (int k = 0; k < marks.Count; k++)
        {
            int a = marks.StartOf(k), e = marks.EndOf(k);
            if (e <= from || a >= to) continue;
            any = true;
            h = unchecked(h * 31 + SpellDisplay(a, origin, caret, pre, start: true));
            h = unchecked(h * 31 + SpellDisplay(e, origin, caret, pre, start: false));
        }
        return any ? h | 1 : 0;
    }

    // An index of the text as an index of what is shown: the composition sits at the caret.
    private static int SpellDisplay(int i, int origin, int caret, int pre, bool start) =>
        i - origin + (pre > 0 && (start ? i >= caret : i > caret) ? pre : 0);

    /// <summary>
    /// Node n's squiggles: on each line, each stretch of a misspelled word's glyphs, as a wavy line under it. Counts
    /// them, or with <paramref name="send"/> sends them; records what was sent.
    /// </summary>
    private int SpellRects(int n, TextLayout layout, bool send)
    {
        if (!SpellSource(n, out SpellMarks marks, out int from, out int to, out int origin, out int caret, out int pre))
        {
            if (send) _nodes[n].SpellHash = 0;
            return 0;
        }
        ref Node node = ref _nodes[n];
        int length = layout.Text.Length;
        Vector4 box = node.SentTextBox;
        float dy = layout.PlaceOffsetY(box.W);
        ReadOnlySpan<TextLine> lines = layout.Lines;
        ReadOnlySpan<LayoutGlyph> glyphs = layout.Glyphs;
        TextStyle style = layout.Style;
        DecorationMetrics m = Shaper!.GetDecorationMetrics(style.Font, style.Size);
        float below = MathF.Max(1, m.UnderlineOffset - m.UnderlineThickness * 0.5f);
        int rects = 0;
        for (int k = 0; k < marks.Count; k++)
        {
            int ma = marks.StartOf(k), me = marks.EndOf(k);
            if (me <= from || ma >= to) continue;
            int a = Math.Clamp(SpellDisplay(ma, origin, caret, pre, start: true), 0, length);
            int b = Math.Clamp(SpellDisplay(me, origin, caret, pre, start: false), a, length);
            if (b <= a) continue;
            for (int l = 0; l < lines.Length; l++)
            {
                ref readonly TextLine line = ref lines[l];
                if (b <= line.CharStart || a >= line.CharEnd) continue;
                float align = layout.AlignOffset(l, box.Z);
                float y = box.Y + dy + line.Baseline + below;
                for (int i = line.Start; i < line.Start + line.Count;)
                {
                    if (!Selected(glyphs[i].Cluster, a, b, in line)) { i++; continue; }
                    float x0 = glyphs[i].X, x1 = x0 + glyphs[i].Advance;
                    for (i++; i < line.Start + line.Count && Selected(glyphs[i].Cluster, a, b, in line); i++)
                    {
                        x0 = MathF.Min(x0, glyphs[i].X);
                        x1 = MathF.Max(x1, glyphs[i].X + glyphs[i].Advance);
                    }
                    if (send) Send(CompositorCommand.Rect(n + 1, CommandKind.SpellRect, box.X + align + x0, y, x1 - x0, 3, _now));
                    rects++;
                }
            }
        }
        if (send) node.SpellHash = rects > 0 ? SpellHashOf(n) : 0;
        return rects;
    }

    /// <summary>
    /// A text's formatting runs with its misspelled words folded in, for assistive technology (AT-SPI's
    /// invalid:spelling): runs split where a misspelling starts or ends. <paramref name="runs"/> unchanged if none.
    /// </summary>
    private List<TextAttributeRun>? SpellRuns(int n, List<TextAttributeRun>? runs, int length)
    {
        if (!_nodes[n].Spellcheck || _spelling == null || SpellMarksOf(n) is not { Count: > 0 } marks) return runs;
        var result = new List<TextAttributeRun>();
        int r = 0, k = 0, count = runs?.Count ?? 0;
        int i = 0;
        while (i < length)
        {
            // what applies at i, and the next index where that changes
            while (r < count && runs![r].End <= i) r++;
            while (k < marks.Count && marks.EndOf(k) <= i) k++;
            RichMark m = r < count && runs![r].Start <= i ? runs[r].Marks : RichMark.None;
            bool wrong = k < marks.Count && marks.StartOf(k) <= i;
            int next = length;
            if (r < count) next = Math.Min(next, runs![r].Start > i ? runs[r].Start : runs[r].End);
            if (k < marks.Count) next = Math.Min(next, marks.StartOf(k) > i ? marks.StartOf(k) : marks.EndOf(k));
            if (m != RichMark.None || wrong) result.Add(new TextAttributeRun(i, next, m, wrong));
            i = next;
        }
        return result;
    }

    /// <summary>
    /// A right-button press on a text field or rich editor, before its context menu opens: it takes the focus, and the
    /// caret goes to the press unless that is inside the selection, as desktops do, so the menu can offer the
    /// spelling of the word under the pointer. True if it was in one.
    /// </summary>
    public bool EditorContextPress(int hitVisualId, float x, float y, PresentationSnapshot? snapshot, double now)
    {
        _now = now;
        int hit = NodeOf(hitVisualId);
        int n = EditorAbove(hit);
        if (n >= 0)
        {
            TextEditor ed = _editors[n]!;
            int index = EditorIndexAt(n, x, y, snapshot);
            if (_focused == n && ed.HasSelection && index >= ed.SelectionStart && index <= ed.SelectionEnd) return true;
            ClearTextSelection();
            SetFocus(n);
            ed.MoveTo(index);
            _stickyX = float.NaN;
            SyncEditor(n);
            SyncSpelling(typed: false, force: false);
            return true;
        }
        int root = RichRootAbove(hit);
        if (root < 0) return false;
        RichTextState s = Rich(root);
        int at = RichIndexAt(root, x, y, snapshot);
        if (_focused == root && s.HasSelection && at >= s.SelectionStart && at <= s.SelectionEnd) return true;
        ClearTextSelection();
        int version = s.Version;
        SetFocus(root);
        s.MoveTo(at);
        _stickyX = float.NaN;
        SyncRich(root);
        SyncSpelling(typed: false, force: false);
        if (s.Version != version) QueueMessage(_clicks[root]);
        return true;
    }
}
