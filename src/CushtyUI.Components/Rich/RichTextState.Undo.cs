namespace CushtyUI.Text;

// Undo: each step replaced [Pos, Pos + Other) — what it put in — and keeps what it took out in an arena, so
// undoing a step is the same replace the other way. Steps made by one command share a group and are undone
// together; typing is merged into the step on top a word at a time, and runs of Backspace or Delete into one.
public sealed partial class RichTextState
{
    private enum Coalesce : byte { None, Typing, Composing, Backward, Forward }

    private struct Edit
    {
        public int Pos;
        public int Start, Length;   // what was taken out, in the arena
        public int Other;           // how much was put in
        public int AnchorBefore, CaretBefore;
        public int Group;
        public Coalesce Kind;
    }

    // Allocated on the first edit: a document of many states, one a table cell, mostly never edited.
    private Edit[] _undo = [], _redo = [];
    private int _undoCount, _redoCount;
    private char[] _undoChars = [], _redoChars = [];
    private uint[] _undoAttrs = [], _redoAttrs = [];
    private int _undoUsed, _redoUsed;
    private int _group;
    private Coalesce _coalesce;

    /// <summary>Whether there is something to undo.</summary>
    public bool CanUndo => _undoCount > 0;

    /// <summary>Whether there is something to redo.</summary>
    public bool CanRedo => _redoCount > 0;

    private int NextGroup() => ++_group;

    private bool CanCoalesce(Coalesce kind, int pos, int remove)
    {
        if (kind == Coalesce.None || _coalesce != kind || _undoCount == 0)
        {
            return false;
        }

        ref Edit top = ref _undo[_undoCount - 1];
        if (top.Kind != kind || top.Group != _group || top.Other != 0)
        {
            return false;
        }

        return kind == Coalesce.Backward ? pos + remove == top.Pos : pos == top.Pos;
    }

    private void Record(int pos, int remove, int insert, int group, Coalesce kind)
    {
        if (_undoCount > 0 && kind != Coalesce.None)
        {
            ref Edit top = ref _undo[_undoCount - 1];
            if (top.Group == group && top.Kind == kind)
            {
                switch (kind)
                {
                    case Coalesce.Typing:
                        top.Other += insert;
                        return;
                    case Coalesce.Backward:
                        // Its text is at the arena's end: what Backspace takes now goes in front of it.
                        EnsureArena(ref _undoChars, ref _undoAttrs, _undoUsed + remove);
                        Array.Copy(_undoChars, top.Start, _undoChars, top.Start + remove, top.Length);
                        Array.Copy(_undoAttrs, top.Start, _undoAttrs, top.Start + remove, top.Length);
                        Array.Copy(_text, pos, _undoChars, top.Start, remove);
                        Array.Copy(_attr, pos, _undoAttrs, top.Start, remove);
                        top.Length += remove;
                        top.Pos = pos;
                        _undoUsed += remove;
                        return;
                    case Coalesce.Forward:
                        EnsureArena(ref _undoChars, ref _undoAttrs, _undoUsed + remove);
                        Array.Copy(_text, pos, _undoChars, _undoUsed, remove);
                        Array.Copy(_attr, pos, _undoAttrs, _undoUsed, remove);
                        top.Length += remove;
                        _undoUsed += remove;
                        return;
                }
            }
        }

        if (_undoCount == MaxUndo)
        {
            DropOldest();
        }

        if (_undoCount == _undo.Length)
        {
            Array.Resize(ref _undo, Math.Max(32, _undoCount * 2));
        }

        EnsureArena(ref _undoChars, ref _undoAttrs, _undoUsed + remove);
        Array.Copy(_text, pos, _undoChars, _undoUsed, remove);
        Array.Copy(_attr, pos, _undoAttrs, _undoUsed, remove);
        _undo[_undoCount++] = new Edit
        {
            Pos = pos,
            Start = _undoUsed,
            Length = remove,
            Other = insert,
            AnchorBefore = Anchor,
            CaretBefore = Caret,
            Group = group,
            Kind = kind,
        };
        _undoUsed += remove;
    }

    private void DropOldest()
    {
        int shift = _undo[0].Length;
        Array.Copy(_undo, 1, _undo, 0, _undoCount - 1);
        _undoCount--;
        Array.Copy(_undoChars, shift, _undoChars, 0, _undoUsed - shift);
        Array.Copy(_undoAttrs, shift, _undoAttrs, 0, _undoUsed - shift);
        _undoUsed -= shift;
        for (int i = 0; i < _undoCount; i++)
        {
            _undo[i].Start -= shift;
        }
    }

    private static void EnsureArena(ref char[] chars, ref uint[] attrs, int length)
    {
        if (chars.Length >= length)
        {
            return;
        }

        int size = Math.Max(Math.Max(length, 256), chars.Length * 2);
        Array.Resize(ref chars, size);
        Array.Resize(ref attrs, size);
    }

    /// <summary>
    /// Takes back the last step (a word of typing, a run of deletion, a formatting or block change, a paste).
    /// </summary>
    public bool Undo() => Step(ref _undo, ref _undoCount, ref _undoChars, ref _undoAttrs, ref _undoUsed,
        ref _redo, ref _redoCount, ref _redoChars, ref _redoAttrs, ref _redoUsed);

    /// <summary>Puts back the last step undone.</summary>
    public bool Redo() => Step(ref _redo, ref _redoCount, ref _redoChars, ref _redoAttrs, ref _redoUsed,
        ref _undo, ref _undoCount, ref _undoChars, ref _undoAttrs, ref _undoUsed);

    // Pops one group from one stack, applying each step and pushing its inverse on the other.
    private bool Step(ref Edit[] from, ref int fromCount, ref char[] fromChars, ref uint[] fromAttrs, ref int fromUsed,
        ref Edit[] to, ref int toCount, ref char[] toChars, ref uint[] toAttrs, ref int toUsed)
    {
        if (fromCount == 0)
        {
            return false;
        }

        SetPreedit(default, 0);
        int group = from[fromCount - 1].Group;
        int anchor = Anchor, caret = Caret;
        while (fromCount > 0 && from[fromCount - 1].Group == group)
        {
            Edit edit = from[--fromCount];
            if (toCount == to.Length)
            {
                Array.Resize(ref to, Math.Max(32, toCount * 2));
            }

            EnsureArena(ref toChars, ref toAttrs, toUsed + edit.Other);
            Array.Copy(_text, edit.Pos, toChars, toUsed, edit.Other);
            Array.Copy(_attr, edit.Pos, toAttrs, toUsed, edit.Other);
            to[toCount++] = new Edit
            {
                Pos = edit.Pos,
                Start = toUsed,
                Length = edit.Other,
                Other = edit.Length,
                AnchorBefore = Anchor,
                CaretBefore = Caret,
                Group = group,
                Kind = Coalesce.None,
            };
            toUsed += edit.Other;
            Splice(edit.Pos, edit.Other, fromChars, fromAttrs, edit.Start, edit.Length);
            fromUsed = edit.Start;
            anchor = edit.AnchorBefore;
            caret = edit.CaretBefore;
        }

        if (toCount > MaxUndo && ReferenceEquals(to, _undo))
        {
            DropOldest();
        }

        Anchor = Math.Clamp(anchor, 0, Length);
        Caret = Math.Clamp(caret, 0, Length);
        _coalesce = Coalesce.None;
        _hasPending = false;
        _group++; // what comes next doesn't merge into a step put back
        TextChanged();
        return true;
    }
}
