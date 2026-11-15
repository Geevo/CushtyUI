namespace GpuCs.Text;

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
    public int StartOf(int i) => _starts[i];
    public int EndOf(int i) => _ends[i];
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
            if (!_primed || !text.SequenceEqual(_text.AsSpan(0, _length))) Clear(); // old marks would be misplaced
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
            int a = _pendingStart, b = _pendingEnd;
            _pendingStart = _pendingEnd = -1;
            changed |= CheckRange(a, b, -1);
        }
        if (_scanAt >= 0) changed |= Slice(caret, typed);
        return changed;
    }

    /// <summary>Checks the next slice of a whole-text check; true if marks changed.</summary>
    public bool Slice(int caret, bool typed)
    {
        if (_scanAt < 0) return false;
        ReadOnlySpan<char> text = _text.AsSpan(0, _length);
        int words = 0, i = _scanAt;
        bool changed = false;
        // marks at or after the scan point are dropped as their words come up again
        while (i < text.Length && words < SliceWords)
        {
            int s = NextWordStart(text, i);
            if (s >= text.Length) { i = text.Length; break; }
            int e = WordEnd(text, s);
            changed |= RemoveMarks(i, e);
            changed |= CheckWord(text, s, e, caret, typed);
            words++;
            i = e;
        }
        if (i >= text.Length)
        {
            changed |= RemoveMarks(i, int.MaxValue);
            _scanAt = -1;
        }
        else _scanAt = i;
        if (changed) Version++;
        return changed;
    }

    private bool Edited(ReadOnlySpan<char> text, int caret, bool typed)
    {
        ReadOnlySpan<char> old = _text.AsSpan(0, _length);
        int p = old.CommonPrefixLength(text);
        int max = Math.Min(old.Length, text.Length) - p;
        int q = 0;
        while (q < max && old[^(q + 1)] == text[^(q + 1)]) q++;
        int delta = text.Length - old.Length;
        // the words around the change, in the new text
        int rs = p, re = text.Length - q;
        while (rs > 0 && IsWordChar(text, rs - 1)) rs--;
        while (re < text.Length && IsWordChar(text, re)) re++;
        int reOld = re - delta;
        bool changed = false;
        // drop marks over the change, shift those after it
        int w = 0;
        for (int k = 0; k < _count; k++)
        {
            int a = _starts[k], b = _ends[k];
            // rs and re are word boundaries, so a mark is wholly before, wholly after, or over the change
            if (b <= rs) { _starts[w] = a; _ends[w++] = b; continue; }
            if (a >= reOld) { _starts[w] = a + delta; _ends[w++] = b + delta; if (delta != 0) changed = true; continue; }
            changed = true;
        }
        _count = w;
        if (_pendingStart >= 0)
        {
            if (_pendingEnd < rs) { }
            else if (_pendingStart > reOld) { _pendingStart += delta; _pendingEnd += delta; }
            else _pendingStart = _pendingEnd = -1;
        }
        if (_scanAt >= 0 && _scanAt > p) _scanAt = Math.Max(rs, _scanAt + delta);
        int oldPendingStart = _pendingStart, oldPendingEnd = _pendingEnd;
        Snapshot(text);
        // a pending word elsewhere is checked once the edit has moved away from it
        if (oldPendingStart >= 0 && (caret < oldPendingStart || caret > oldPendingEnd))
        {
            _pendingStart = _pendingEnd = -1;
            changed |= CheckRange(oldPendingStart, oldPendingEnd, -1);
        }
        changed |= CheckRange(rs, re, typed ? caret : -1);
        if (changed) Version++;
        return changed;
    }

    // Checks every word in [a, b) of the snapshot.
    private bool CheckRange(int a, int b, int typingCaret)
    {
        ReadOnlySpan<char> text = _text.AsSpan(0, _length);
        bool changed = false;
        for (int i = Math.Max(0, a); i < Math.Min(b, text.Length);)
        {
            int s = NextWordStart(text, i);
            if (s >= Math.Min(b, text.Length)) break;
            int e = WordEnd(text, s);
            changed |= RemoveMarks(s, e);
            changed |= CheckWord(text, s, e, typingCaret, typingCaret >= 0);
            i = e;
        }
        if (changed) Version++;
        return changed;
    }

    private bool CheckWord(ReadOnlySpan<char> text, int s, int e, int caret, bool typed)
    {
        // trim apostrophes at the ends ('quoted', dogs')
        while (s < e && IsApostrophe(text[s])) s++;
        while (e > s && IsApostrophe(text[e - 1])) e--;
        if (e - s < 2) return false; // a single letter
        if (typed && caret >= s && caret <= e)
        {
            // still being typed: decide once the caret leaves it
            _pendingStart = s;
            _pendingEnd = e;
            return false;
        }
        if (LeaveAlone(text, s, e)) return false;
        if (Skip != null && Skip(s, e)) return false;
        if (_checker!.Check(text[s..e])) return false;
        AddMark(s, e);
        return true;
    }

    // What isn't prose: a word with digits, or one in an address, a link, a file name, a path or a code name.
    private static bool LeaveAlone(ReadOnlySpan<char> text, int s, int e)
    {
        for (int i = s; i < e; i++) if (char.IsDigit(text[i])) return true;
        // the whitespace-separated chunk this word is in
        int cs = s, ce = e;
        while (cs > 0 && !char.IsWhiteSpace(text[cs - 1])) cs--;
        while (ce < text.Length && !char.IsWhiteSpace(text[ce])) ce++;
        ReadOnlySpan<char> chunk = text[cs..ce];
        if (chunk.IndexOf('@') >= 0) return true;
        if (chunk.IndexOf("://", StringComparison.Ordinal) >= 0) return true;
        if (chunk.StartsWith("www.", StringComparison.OrdinalIgnoreCase)) return true;
        // a dotted name with no spaces (example.com, file.txt): a dot between letters
        for (int i = cs + 1; i < ce - 1; i++)
            if (text[i] == '.' && char.IsLetter(text[i - 1]) && char.IsLetter(text[i + 1])) return true;
        // a path or a code-ish name: a slash, a backslash, an underscore, or camelCase after the first letter
        if (chunk.IndexOfAny('/', '\\', '_') >= 0) return true;
        for (int i = s + 1; i < e; i++)
            if (char.IsUpper(text[i]) && char.IsLower(text[i - 1])) return true;
        return false;
    }

    private void AddMark(int s, int e)
    {
        if (_count == _starts.Length)
        {
            Array.Resize(ref _starts, _count * 2);
            Array.Resize(ref _ends, _count * 2);
        }
        int at = _count;
        while (at > 0 && _starts[at - 1] > s) at--;
        Array.Copy(_starts, at, _starts, at + 1, _count - at);
        Array.Copy(_ends, at, _ends, at + 1, _count - at);
        _starts[at] = s;
        _ends[at] = e;
        _count++;
    }

    // Removes marks that start in [a, b).
    private bool RemoveMarks(int a, int b)
    {
        int w = 0;
        bool removed = false;
        for (int k = 0; k < _count; k++)
        {
            if (_starts[k] >= a && _starts[k] < b) { removed = true; continue; }
            _starts[w] = _starts[k];
            _ends[w++] = _ends[k];
        }
        _count = w;
        return removed;
    }

    private void Clear()
    {
        if (_count > 0) Version++;
        _count = 0;
    }

    private void Snapshot(ReadOnlySpan<char> text)
    {
        if (_text.Length < text.Length) _text = new char[Math.Max(text.Length, _text.Length * 2)];
        text.CopyTo(_text);
        _length = text.Length;
    }

    private int NextWordStart(ReadOnlySpan<char> text, int i)
    {
        while (i < text.Length && !IsWordChar(text, i)) i++;
        return i;
    }

    private int WordEnd(ReadOnlySpan<char> text, int i)
    {
        while (i < text.Length && IsWordChar(text, i)) i++;
        return i;
    }

    // A letter, a combining mark, a digit (so "abc123" is one word, and skipped), or one of the checker's word
    // characters between letters (don't, l'homme).
    private bool IsWordChar(ReadOnlySpan<char> text, int i)
    {
        char c = text[i];
        if (char.IsLetterOrDigit(c)) return true;
        var cat = char.GetUnicodeCategory(c);
        if (cat is System.Globalization.UnicodeCategory.NonSpacingMark or System.Globalization.UnicodeCategory.SpacingCombiningMark) return true;
        if (_checker == null || _checker.WordChars.IndexOf(c) < 0) return false;
        return i > 0 && i + 1 < text.Length && char.IsLetter(text[i - 1]) && char.IsLetter(text[i + 1]);
    }

    private static bool IsApostrophe(char c) => c is '\'' or '’';

    /// <summary>The misspelled word at or just before <paramref name="index"/>, as a mark index; -1 if none.</summary>
    public int MarkAt(int index)
    {
        for (int k = 0; k < _count; k++)
            if (index >= _starts[k] && index <= _ends[k]) return k;
        return -1;
    }

    /// <summary>Drops a mark at once (after its word was replaced or learned), before the next check.</summary>
    public void Forget(int k)
    {
        if ((uint)k >= (uint)_count) return;
        Array.Copy(_starts, k + 1, _starts, k, _count - k - 1);
        Array.Copy(_ends, k + 1, _ends, k, _count - k - 1);
        _count--;
        Version++;
    }
}
