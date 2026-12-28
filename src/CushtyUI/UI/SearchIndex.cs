namespace CushtyUI;

/// <summary>
/// Where an element is in a view, to find it again once the view is placed: its key among its siblings at each level
/// from the view's own elements down to it, as the window's tree keys it (its id, else the line that made it). A
/// <see cref="SearchHit"/> carries one; <c>ScrollIntoView(hit.Element)</c> shows it.
/// </summary>
public readonly struct ElementLocator : IEquatable<ElementLocator>
{
    private readonly long[]? _keys;

    internal ElementLocator(long[] keys) => _keys = keys;

    /// <summary>Whether it names no element (the default).</summary>
    public bool IsNone => _keys == null;

    // The keys from the view's own element down to the element.
    internal ReadOnlySpan<long> Keys => _keys;

    /// <inheritdoc/>
    public bool Equals(ElementLocator other) => Keys.SequenceEqual(other.Keys);

    /// <inheritdoc/>
    public override bool Equals(object? obj) => obj is ElementLocator other && Equals(other);

    /// <inheritdoc/>
    public override int GetHashCode()
    {
        var hash = default(HashCode);
        foreach (long key in Keys)
        {
            hash.Add(key);
        }

        return hash.ToHashCode();
    }

    /// <summary>Whether two name the same element.</summary>
    public static bool operator ==(ElementLocator left, ElementLocator right) => left.Equals(right);

    /// <summary>Whether two name different elements.</summary>
    public static bool operator !=(ElementLocator left, ElementLocator right) => !left.Equals(right);
}

/// <summary>What kind of words a <see cref="SearchHit"/> matched, the first ranked highest.</summary>
public enum SearchRank : byte
{
    /// <summary>A heading: a page's or a card's title.</summary>
    Title,

    /// <summary>The name of a control or a group: a button's text, a slider's or a field's label.</summary>
    Name,

    /// <summary>Text: a paragraph, a caption, a value.</summary>
    Text,
}

/// <summary>
/// One element a <see cref="SearchIndex"/> found: the view it is in (<see cref="Group"/>, as it was indexed), its
/// words and where in them the query starts (<see cref="At"/>, -1 when what it is matched), what it is, and where it
/// is, to show it.
/// </summary>
public readonly record struct SearchHit(
    int Group, string Text, int At, Role Role, SearchRank Rank, ElementLocator Element);

/// <summary>
/// The words of views that needn't be on screen, to search in: each element's text or accessible name, what it is and
/// where it is. <c>Index(view, index, group)</c> on the app or a view describes a view off screen, as it would show
/// in the window now, with no layout or drawing, and adds what it says; <see cref="Find"/> looks for a query in it.
/// Decorative elements, a shut expander's body and popups that aren't open are left out, as a screen reader leaves
/// them; a text inside a control (a button's) counts as the control's name, and finds the control.
/// </summary>
public sealed class SearchIndex
{
    private readonly List<Entry> _entries = [];

    private readonly record struct Entry(int Group, string Text, Role Role, SearchRank Rank, ElementLocator Element);

    /// <summary>How many elements' words it holds.</summary>
    public int Count => _entries.Count;

    /// <summary>Forgets every view's words.</summary>
    public void Clear() => _entries.Clear();

    /// <summary>Whether it holds the words of the view indexed as <paramref name="group"/>.</summary>
    public bool Contains(int group)
    {
        foreach (Entry entry in _entries)
        {
            if (entry.Group == group)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Forgets the words of the view indexed as <paramref name="group"/>, to index it again.</summary>
    public void Remove(int group) => _entries.RemoveAll(entry => entry.Group == group);

    /// <summary>
    /// Adds to <paramref name="into"/> each element whose words hold <paramref name="query"/>, case ignored and
    /// anywhere in a word, by view in the order they were indexed, and in each view titles first, then names, then
    /// text, each in the order the view describes them. A control is found by what it is too: "slider" finds every
    /// slider, by its name, its <see cref="SearchHit.At"/> -1. Nothing for an empty query. Allocates nothing once
    /// <paramref name="into"/> has room.
    /// </summary>
    public void Find(ReadOnlySpan<char> query, List<SearchHit> into)
    {
        query = query.Trim();
        if (query.IsEmpty)
        {
            return;
        }

        int start = 0;
        while (start < _entries.Count)
        {
            int group = _entries[start].Group;
            int end = start;
            while (end < _entries.Count && _entries[end].Group == group)
            {
                end++;
            }

            for (SearchRank rank = SearchRank.Title; rank <= SearchRank.Text; rank++)
            {
                for (int i = start; i < end; i++)
                {
                    Entry entry = _entries[i];
                    if (entry.Rank != rank)
                    {
                        continue;
                    }

                    int at = entry.Text.AsSpan().IndexOf(query, StringComparison.OrdinalIgnoreCase);
                    bool what = at < 0 && entry.Rank == SearchRank.Name
                        && WordFor(entry.Role).Contains(query, StringComparison.OrdinalIgnoreCase);
                    if (at >= 0 || what)
                    {
                        into.Add(new SearchHit(entry.Group, entry.Text, at, entry.Role, entry.Rank, entry.Element));
                    }
                }
            }

            start = end;
        }
    }

    /// <summary>
    /// What a control is, as a search finds it by and a list of matches can say: "slider", "text field". Empty for a
    /// role that isn't a control's.
    /// </summary>
    public static string WordFor(Role role) => role switch
    {
        Role.Button => "button",
        Role.Checkbox => "checkbox",
        Role.Switch => "switch",
        Role.Slider => "slider",
        Role.TextField => "text field",
        Role.Link => "link",
        Role.RadioButton => "radio button",
        Role.Tab => "tab",
        Role.ComboBox => "combo box",
        Role.SpinButton => "spin button",
        Role.MenuItem or Role.CheckMenuItem or Role.RadioMenuItem => "menu item",
        Role.ProgressBar => "progress bar",
        _ => "",
    };

    // Adds an element's words, unless the element says the same already (a button's label and its text).
    internal void Add(int group, string text, Role role, SearchRank rank, ElementLocator element)
    {
        for (int i = _entries.Count - 1; i >= 0 && i >= _entries.Count - 4; i--)
        {
            Entry before = _entries[i];
            if (before.Group == group && before.Element == element
                && before.Text.Equals(text, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }
        }

        _entries.Add(new Entry(group, text, role, rank, element));
    }
}
