namespace CushtyUI.Text;

/// <summary>
/// Where a text differs from what it was: the characters from <paramref name="Start"/> to <paramref name="End"/> are
/// new, in place of those that went from <paramref name="Start"/> to <paramref name="OldEnd"/>. Before them the text is
/// the same, and after them it's the same moved by <see cref="Moved"/>.
/// </summary>
public readonly record struct TextChange(int Start, int End, int OldEnd)
{
    /// <summary>How far the text after the change moved.</summary>
    public int Moved => End - OldEnd;
}

public sealed partial class TextEditor
{
    // One stretch of edits: from the text at one version to the text at another, what both share at each end.
    private struct Edited
    {
        public int From;
        public int SameAtStart, SameAtEnd;
        public int Added; // characters more than there were
    }

    // The last few stretches, the latest last. A stretch ends when it's asked about, so any number of edits between
    // two frames is one.
    private const int KeptStretches = 4;
    private Edited[] _stretches = [];
    private int _stretchCount;
    private bool _stretchEnded = true;
    private int _lineBreaks = -1; // counted when first asked for, and kept as the text is edited

    /// <summary>
    /// What the edits since <paramref name="textVersion"/> (a <see cref="TextVersion"/> read before) changed, as one
    /// stretch of the text, so what's worked out from a long text (its colours, an outline) is worked out again only
    /// there. Null where that isn't known, as after <see cref="SetText(ReadOnlySpan{char})"/>: read the whole text.
    /// Ask each time the text is read, the first time too: edits are told apart only where they were asked about.
    /// </summary>
    public TextChange? ChangeSince(int textVersion)
    {
        _stretchEnded = true;
        if (textVersion == TextVersion)
        {
            return new TextChange(_length, _length, _length);
        }

        int first = _stretchCount - 1;
        while (first >= 0 && _stretches[first].From != textVersion)
        {
            first--;
        }

        if (first < 0)
        {
            return null;
        }

        Edited all = _stretches[first];
        for (int stretch = first + 1; stretch < _stretchCount; stretch++)
        {
            Join(ref all, _stretches[stretch]);
        }

        // What the two ends share may overlap, as when one of two equal letters goes.
        int oldLength = _length - all.Added;
        int start = Math.Min(all.SameAtStart, Math.Min(_length, oldLength));
        int sameAtEnd = Math.Min(all.SameAtEnd, Math.Min(_length, oldLength) - start);
        return new TextChange(start, _length - sameAtEnd, oldLength - sameAtEnd);
    }

    /// <summary>How many line breaks the text has.</summary>
    internal int LineBreaks
    {
        get
        {
            if (_lineBreaks < 0)
            {
                _lineBreaks = Text.Count('\n');
            }

            return _lineBreaks;
        }
    }

    // An edit about to be made, which takes the text to its next version.
    private void NoteEdit(int start, int removed, int added)
    {
        var edit = new Edited
        {
            From = TextVersion,
            SameAtStart = start,
            SameAtEnd = _length - start - removed,
            Added = added - removed
        };
        if (!_stretchEnded && _stretchCount > 0)
        {
            Join(ref _stretches[_stretchCount - 1], edit);
            return;
        }

        if (_stretches.Length == 0)
        {
            _stretches = new Edited[KeptStretches];
        }

        if (_stretchCount == KeptStretches)
        {
            Array.Copy(_stretches, 1, _stretches, 0, KeptStretches - 1);
            _stretchCount--;
        }

        _stretches[_stretchCount++] = edit;
        _stretchEnded = false;
    }

    private static void Join(ref Edited edited, in Edited next)
    {
        edited.SameAtStart = Math.Min(edited.SameAtStart, next.SameAtStart);
        edited.SameAtEnd = Math.Min(edited.SameAtEnd, next.SameAtEnd);
        edited.Added += next.Added;
    }

    private void ForgetEdits()
    {
        _stretchCount = 0;
        _stretchEnded = true;
        _lineBreaks = -1;
    }
}
