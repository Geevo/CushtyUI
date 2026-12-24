namespace CushtyUI.Text;

/// <summary>A misspelled word in a text: where it is, and what it might have been.</summary>
public readonly record struct Misspelling(int Start, int End, string Word, string[] Suggestions);

/// <summary>
/// The misspelled words of one text, kept up to date as it changes. Only the words an edit touched are checked
/// again; a new text, or new answers (a word learned), are checked a slice at a time. The word being typed is
/// left alone until the caret leaves it. Allocates nothing once its arrays have grown.
/// </summary>
internal sealed class SpellMarks
{
    /// <summary>How many words a slice checks (about a millisecond).</summary>
    public const int SliceWords = 400;

    private char[] _text = new char[64];
    private int _length;
    private int[] _starts = new int[16], _ends = new int[16];
    private int _count;
    private int _pendingStart = -1, _pendingEnd = -1; // the word typed at the caret, not checked yet
    private int _scanAt = -1;                         // a sliced check of the whole text goes on from here
    private int _checkerVersion = int.MinValue;
    private ISpellChecker? _checker;
    private bool _primed;

    /// <summary>A span the text's owner says to leave alone (inline code, a code block). Null: none.</summary>
    public Func<int, int, bool>? Skip;

    /// <summary>Bumps whenever the marks change.</summary>
    public int Version { get; private set; }

    public int Count => _count;
    public int StartOf(int mark) => _starts[mark];
    public int EndOf(int mark) => _ends[mark];
    public ISpellChecker? Checker => _checker;

    /// <summary>True while a sliced check of the whole text has words left.</summary>
    public bool Pending => _scanAt >= 0;

    /// <summary>
    /// Brings the marks up to date with <paramref name="text"/>. <paramref name="caret"/> is -1 when the text isn't
    /// focused; <paramref name="typed"/> says the change came from typing at the caret. Returns true if marks changed.
    /// </summary>
    public bool Update(ReadOnlySpan<char> text, int caret, bool typed, ISpellChecker checker)
    {
        bool changed = false;
        if (!ReferenceEquals(checker, _checker) || checker.Version != _checkerVersion)
        {
            // New answers: everything again, a slice at a time, keeping the old marks until each is checked.
            _checker = checker;
            _checkerVersion = checker.Version;
            if (!_primed || !text.SequenceEqual(_text.AsSpan(0, _length)))
            {
                Clear(); // old marks would be misplaced
            }

            _primed = true;
            Snapshot(text);
            _scanAt = 0;
            _pendingStart = _pendingEnd = -1;
            changed |= Slice(caret, typed: false);
            return changed;
        }

        if (!text.SequenceEqual(_text.AsSpan(0, _length)))
        {
            changed |= Edited(text, caret, typed);
        }
        else if (_pendingStart >= 0 && (caret < _pendingStart || caret > _pendingEnd))
        {
            // The caret left the word being typed: check it now.
            int pendingStart = _pendingStart, pendingEnd = _pendingEnd;
            _pendingStart = _pendingEnd = -1;
            changed |= CheckRange(pendingStart, pendingEnd, -1);
        }

        if (_scanAt >= 0)
        {
            changed |= Slice(caret, typed);
        }

        return changed;
    }

    /// <summary>Checks the next slice of a whole-text check; true if marks changed.</summary>
    public bool Slice(int caret, bool typed)
    {
        if (_scanAt < 0)
        {
            return false;
        }

        ReadOnlySpan<char> text = _text.AsSpan(0, _length);
        int words = 0, position = _scanAt;
        bool changed = false;
        // marks at or after the scan point are dropped as their words come up again
        while (position < text.Length && words < SliceWords)
        {
            int wordStart = NextWordStart(text, position);
            if (wordStart >= text.Length)
            {
                position = text.Length;
                break;
            }

            int wordEnd = WordEnd(text, wordStart);
            changed |= RemoveMarks(position, wordEnd);
            changed |= CheckWord(text, wordStart, wordEnd, caret, typed);
            words++;
            position = wordEnd;
        }

        if (position >= text.Length)
        {
            changed |= RemoveMarks(position, int.MaxValue);
            _scanAt = -1;
        }
        else
        {
            _scanAt = position;
        }

        if (changed)
        {
            Version++;
        }

        return changed;
    }

    private bool Edited(ReadOnlySpan<char> text, int caret, bool typed)
    {
        ReadOnlySpan<char> old = _text.AsSpan(0, _length);
        int prefix = old.CommonPrefixLength(text);
        int max = Math.Min(old.Length, text.Length) - prefix;
        int suffix = 0;
        while (suffix < max && old[^(suffix + 1)] == text[^(suffix + 1)])
        {
            suffix++;
        }

        int delta = text.Length - old.Length;
        // the words around the change, in the new text
        int changeStart = prefix, changeEnd = text.Length - suffix;
        while (changeStart > 0 && IsWordChar(text, changeStart - 1))
        {
            changeStart--;
        }

        while (changeEnd < text.Length && IsWordChar(text, changeEnd))
        {
            changeEnd++;
        }

        int changeEndBefore = changeEnd - delta;
        bool changed = false;
        // drop marks over the change, shift those after it
        int kept = 0;
        for (int mark = 0; mark < _count; mark++)
        {
            int markStart = _starts[mark], markEnd = _ends[mark];
            // changeStart and changeEnd are word boundaries, so a mark is wholly before, wholly after, or over the
            // change
            if (markEnd <= changeStart)
            {
                _starts[kept] = markStart;
                _ends[kept++] = markEnd;
                continue;
            }

            if (markStart >= changeEndBefore)
            {
                _starts[kept] = markStart + delta;
                _ends[kept++] = markEnd + delta;
                if (delta != 0)
                {
                    changed = true;
                }

                continue;
            }

            changed = true;
        }

        _count = kept;
        if (_pendingStart >= 0)
        {
            if (_pendingEnd < changeStart)
            {
                // the word being typed is before the change: it stays where it is
            }
            else if (_pendingStart > changeEndBefore)
            {
                _pendingStart += delta;
                _pendingEnd += delta;
            }
            else
            {
                _pendingStart = _pendingEnd = -1;
            }
        }

        if (_scanAt >= 0 && _scanAt > prefix)
        {
            _scanAt = Math.Max(changeStart, _scanAt + delta);
        }

        int oldPendingStart = _pendingStart, oldPendingEnd = _pendingEnd;
        Snapshot(text);
        // a pending word elsewhere is checked once the edit has moved away from it
        if (oldPendingStart >= 0 && (caret < oldPendingStart || caret > oldPendingEnd))
        {
            _pendingStart = _pendingEnd = -1;
            changed |= CheckRange(oldPendingStart, oldPendingEnd, -1);
        }

        changed |= CheckRange(changeStart, changeEnd, typed ? caret : -1);
        if (changed)
        {
            Version++;
        }

        return changed;
    }

    // Checks every word in [rangeStart, rangeEnd) of the snapshot.
    private bool CheckRange(int rangeStart, int rangeEnd, int typingCaret)
    {
        ReadOnlySpan<char> text = _text.AsSpan(0, _length);
        bool changed = false;
        for (int i = Math.Max(0, rangeStart); i < Math.Min(rangeEnd, text.Length);)
        {
            int wordStart = NextWordStart(text, i);
            if (wordStart >= Math.Min(rangeEnd, text.Length))
            {
                break;
            }

            int wordEnd = WordEnd(text, wordStart);
            changed |= RemoveMarks(wordStart, wordEnd);
            changed |= CheckWord(text, wordStart, wordEnd, typingCaret, typingCaret >= 0);
            i = wordEnd;
        }

        if (changed)
        {
            Version++;
        }

        return changed;
    }

    private bool CheckWord(ReadOnlySpan<char> text, int wordStart, int wordEnd, int caret, bool typed)
    {
        // trim apostrophes at the ends ('quoted', dogs')
        while (wordStart < wordEnd && IsApostrophe(text[wordStart]))
        {
            wordStart++;
        }

        while (wordEnd > wordStart && IsApostrophe(text[wordEnd - 1]))
        {
            wordEnd--;
        }

        if (wordEnd - wordStart < 2)
        {
            return false; // a single letter
        }

        if (typed && caret >= wordStart && caret <= wordEnd)
        {
            // still being typed: decide once the caret leaves it
            _pendingStart = wordStart;
            _pendingEnd = wordEnd;
            return false;
        }

        if (LeaveAlone(text, wordStart, wordEnd))
        {
            return false;
        }

        if (Skip != null && Skip(wordStart, wordEnd))
        {
            return false;
        }

        if (_checker!.Check(text[wordStart..wordEnd]))
        {
            return false;
        }

        AddMark(wordStart, wordEnd);
        return true;
    }

    // What isn't prose: a word with digits, or one in an address, a link, a file name, a path or a code name.
    private static bool LeaveAlone(ReadOnlySpan<char> text, int wordStart, int wordEnd)
    {
        for (int i = wordStart; i < wordEnd; i++)
        {
            if (char.IsDigit(text[i]))
            {
                return true;
            }
        }
        // the whitespace-separated chunk this word is in
        int chunkStart = wordStart, chunkEnd = wordEnd;
        while (chunkStart > 0 && !char.IsWhiteSpace(text[chunkStart - 1]))
        {
            chunkStart--;
        }

        while (chunkEnd < text.Length && !char.IsWhiteSpace(text[chunkEnd]))
        {
            chunkEnd++;
        }

        ReadOnlySpan<char> chunk = text[chunkStart..chunkEnd];
        if (chunk.IndexOf('@') >= 0)
        {
            return true;
        }

        if (chunk.IndexOf("://", StringComparison.Ordinal) >= 0)
        {
            return true;
        }

        if (chunk.StartsWith("www.", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }
        // a dotted name with no spaces (cushtyui.test, file.txt): a dot between letters
        for (int i = chunkStart + 1; i < chunkEnd - 1; i++)
        {
            if (text[i] == '.' && char.IsLetter(text[i - 1]) && char.IsLetter(text[i + 1]))
            {
                return true;
            }
        }
        // a path or a code-ish name: a slash, a backslash, an underscore, or camelCase after the first letter
        if (chunk.IndexOfAny('/', '\\', '_') >= 0)
        {
            return true;
        }

        for (int i = wordStart + 1; i < wordEnd; i++)
        {
            if (char.IsUpper(text[i]) && char.IsLower(text[i - 1]))
            {
                return true;
            }
        }

        return false;
    }

    private void AddMark(int markStart, int markEnd)
    {
        if (_count == _starts.Length)
        {
            Array.Resize(ref _starts, _count * 2);
            Array.Resize(ref _ends, _count * 2);
        }

        int at = _count;
        while (at > 0 && _starts[at - 1] > markStart)
        {
            at--;
        }

        Array.Copy(_starts, at, _starts, at + 1, _count - at);
        Array.Copy(_ends, at, _ends, at + 1, _count - at);
        _starts[at] = markStart;
        _ends[at] = markEnd;
        _count++;
    }

    // Removes marks that start in [rangeStart, rangeEnd).
    private bool RemoveMarks(int rangeStart, int rangeEnd)
    {
        int kept = 0;
        bool removed = false;
        for (int mark = 0; mark < _count; mark++)
        {
            if (_starts[mark] >= rangeStart && _starts[mark] < rangeEnd)
            {
                removed = true;
                continue;
            }

            _starts[kept] = _starts[mark];
            _ends[kept++] = _ends[mark];
        }

        _count = kept;
        return removed;
    }

    private void Clear()
    {
        if (_count > 0)
        {
            Version++;
        }

        _count = 0;
    }

    private void Snapshot(ReadOnlySpan<char> text)
    {
        if (_text.Length < text.Length)
        {
            _text = new char[Math.Max(text.Length, _text.Length * 2)];
        }

        text.CopyTo(_text);
        _length = text.Length;
    }

    private int NextWordStart(ReadOnlySpan<char> text, int index)
    {
        while (index < text.Length && !IsWordChar(text, index))
        {
            index++;
        }

        return index;
    }

    private int WordEnd(ReadOnlySpan<char> text, int index)
    {
        while (index < text.Length && IsWordChar(text, index))
        {
            index++;
        }

        return index;
    }

    // A letter, a combining mark, a digit (so "abc123" is one word, and skipped), or one of the checker's word
    // characters between letters (don't, l'homme).
    private bool IsWordChar(ReadOnlySpan<char> text, int index)
    {
        char character = text[index];
        if (char.IsLetterOrDigit(character))
        {
            return true;
        }

        var category = char.GetUnicodeCategory(character);
        if (category is System.Globalization.UnicodeCategory.NonSpacingMark
            or System.Globalization.UnicodeCategory.SpacingCombiningMark)
        {
            return true;
        }

        if (_checker == null || _checker.WordChars.IndexOf(character) < 0)
        {
            return false;
        }

        return index > 0 && index + 1 < text.Length && char.IsLetter(text[index - 1]) && char.IsLetter(text[index + 1]);
    }

    private static bool IsApostrophe(char character) => character is '\'' or '’';

    /// <summary>The first misspelled word ending after <paramref name="index"/>, or Count: they are in order.</summary>
    public int FirstEndingAfter(int index)
    {
        int low = 0;
        int high = _count;
        while (low < high)
        {
            int middle = (low + high) / 2;
            if (_ends[middle] > index)
            {
                high = middle;
            }
            else
            {
                low = middle + 1;
            }
        }

        return low;
    }

    /// <summary>The misspelled word at or just before <paramref name="index"/>, as a mark index; -1 if none.</summary>
    public int MarkAt(int index)
    {
        for (int mark = 0; mark < _count; mark++)
        {
            if (index >= _starts[mark] && index <= _ends[mark])
            {
                return mark;
            }
        }

        return -1;
    }

    /// <summary>Drops a mark at once (after its word was replaced or learned), before the next check.</summary>
    public void Forget(int mark)
    {
        if ((uint)mark >= (uint)_count)
        {
            return;
        }

        Array.Copy(_starts, mark + 1, _starts, mark, _count - mark - 1);
        Array.Copy(_ends, mark + 1, _ends, mark, _count - mark - 1);
        _count--;
        Version++;
    }
}
