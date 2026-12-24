namespace CushtyUI.Text;

// Find: every match of a query, kept up to date as the text changes. The editor highlights them behind the text,
// focused or not, and the one the selection is on more strongly, so a find bar can keep the focus while it steps.
public sealed partial class RichTextState
{
    private char[] _findQuery = [];
    private int _findLength;
    private bool _findCase;
    private int[] _matches = [];
    private int _matchCount;
    private int _matchesOf = -1; // the TextVersion the matches were found in
    private int _findVersion;

    /// <summary>What <see cref="Find"/> looks for; empty finds nothing.</summary>
    public ReadOnlySpan<char> FindQuery => _findQuery.AsSpan(0, _findLength);

    /// <summary>
    /// Looks for <paramref name="query"/> (ignoring case unless <paramref name="matchCase"/>), and selects the first
    /// match from the selection's start on, wrapping to the top, as a browser's find does while you type. Every match
    /// stays highlighted until the query changes or <see cref="ClearFind"/>. A query that hasn't changed does nothing.
    /// True if there is a match.
    /// </summary>
    public bool Find(ReadOnlySpan<char> query, bool matchCase = false)
    {
        if (query.SequenceEqual(FindQuery) && matchCase == _findCase)
        {
            return MatchCount > 0;
        }

        if (_findQuery.Length < query.Length)
        {
            _findQuery = new char[Math.Max(16, query.Length * 2)];
        }

        query.CopyTo(_findQuery);
        _findLength = query.Length;
        _findCase = matchCase;
        _matchesOf = -1;
        return SelectMatch(SelectionStart, backward: false);
    }

    /// <summary>Stops highlighting matches.</summary>
    public void ClearFind() => Find(default);

    /// <summary>How many matches there are.</summary>
    public int MatchCount
    {
        get
        {
            UpdateMatches();
            return _matchCount;
        }
    }

    /// <summary>Where match <paramref name="match"/> starts; they are in order.</summary>
    public int MatchStart(int match)
    {
        UpdateMatches();
        if ((uint)match >= (uint)_matchCount)
        {
            throw new ArgumentOutOfRangeException(nameof(match));
        }

        return _matches[match];
    }

    /// <summary>Where match <paramref name="match"/> ends.</summary>
    public int MatchEnd(int match) => MatchStart(match) + _findLength;

    /// <summary>The match the selection is exactly on, or -1.</summary>
    public int CurrentMatch
    {
        get
        {
            UpdateMatches();
            if (_matchCount == 0 || SelectionEnd - SelectionStart != _findLength)
            {
                return -1;
            }

            int match = FirstMatchFrom(SelectionStart);
            return match < _matchCount && _matches[match] == SelectionStart ? match : -1;
        }
    }

    /// <summary>Selects the next match after the selection, wrapping to the first. False if there is none.</summary>
    public bool FindNext() => SelectMatch(HasSelection ? SelectionStart + 1 : Caret, backward: false);

    /// <summary>Selects the match before the selection, wrapping to the last. False if there is none.</summary>
    public bool FindPrevious() => SelectMatch(HasSelection ? SelectionStart : Caret, backward: true);

    /// <inheritdoc/>
    protected override int HighlightCount => MatchCount;

    /// <inheritdoc/>
    protected override (int Start, int End) HighlightAt(int highlight)
    {
        int start = MatchStart(highlight);
        return (start, start + _findLength);
    }

    /// <inheritdoc/>
    protected override int StrongHighlight => CurrentMatch;

    /// <inheritdoc/>
    protected override int HighlightsVersion
    {
        get
        {
            UpdateMatches();
            return _findVersion;
        }
    }

    // The first match starting at or after i (MatchCount if none).
    private int FirstMatchFrom(int index)
    {
        UpdateMatches();
        int lo = 0, hi = _matchCount;
        while (lo < hi)
        {
            int mid = (lo + hi) >>> 1;
            if (_matches[mid] < index)
            {
                lo = mid + 1;
            }
            else
            {
                hi = mid;
            }
        }

        return lo;
    }

    // Forward: the first match at or after from, else the first. Backward: the last before from, else the last.
    private bool SelectMatch(int from, bool backward)
    {
        UpdateMatches();
        if (_matchCount == 0)
        {
            return false;
        }

        int match = FirstMatchFrom(from);
        if (backward)
        {
            match = match == 0 ? _matchCount - 1 : match - 1;
        }
        else if (match == _matchCount)
        {
            match = 0;
        }

        Select(_matches[match], _matches[match] + _findLength);
        return true;
    }

    private void UpdateMatches()
    {
        if (_matchesOf == TextVersion)
        {
            return;
        }

        _matchesOf = TextVersion;
        _findVersion++;
        _matchCount = 0;
        if (_findLength == 0)
        {
            return;
        }

        ReadOnlySpan<char> text = Text, query = FindQuery;
        StringComparison comparison = _findCase ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
        for (int at = 0; at <= text.Length - query.Length;)
        {
            int found = text[at..].IndexOf(query, comparison);
            if (found < 0)
            {
                break;
            }

            if (_matchCount == _matches.Length)
            {
                Array.Resize(ref _matches, Math.Max(16, _matchCount * 2));
            }

            _matches[_matchCount++] = at + found;
            at += found + query.Length;
        }
    }
}
