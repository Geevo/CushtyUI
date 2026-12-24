using CushtyUI.Imaging;
using CushtyUI.Platform;
using CushtyUI.Text;

namespace CushtyUI;

/// <summary>
/// One command in a <c>CommandPalette</c>: its name, what taking it sends, and how it's shown and
/// found.
/// </summary>
/// <param name="Name">What it's called and found by, "Toggle word wrap".</param>
/// <param name="Run">Sent when it's taken (Enter on it, or a click).</param>
/// <param name="Group">Shown muted beside the name, "View".</param>
/// <param name="Shortcut">Shown at the row's end as the keys that run it elsewhere; the palette doesn't bind
/// it.</param>
/// <param name="Icon">Drawn before the name.</param>
/// <param name="Keywords">Other words it's found by, "wrap lines soft": matched as the name is, ranked after
/// it.</param>
/// <param name="Detail">Shown faint at the row's end, before its keys: a session's "5m ago". Not searched; read
/// after the name where there's no group.</param>
public readonly record struct PaletteCommand<TMsg>(
    string Name,
    TMsg Run,
    string? Group = null,
    KeyChord Shortcut = default,
    VectorPath? Icon = null,
    string? Keywords = null,
    string? Detail = null);

/// <summary>
/// A <c>CommandPalette</c>'s look where an app's differs from CushtyUI's: each left unset is the
/// default. A palette's keys follow <see cref="Theme.KeyCaps"/>.
/// </summary>
public readonly record struct PaletteStyle
{
    /// <summary>Its width in logical px; 0 is 600.</summary>
    public float Width { get; init; }

    /// <summary>How far below the window's top it opens; 0 is 72.</summary>
    public float Top { get; init; }

    /// <summary>A row's height; 0 is 34.</summary>
    public float RowHeight { get; init; }

    /// <summary>The search row's height; 0 is 40.</summary>
    public float FieldHeight { get; init; }

    /// <summary>The search row's fill; null is the theme's field, transparent none.</summary>
    public ColorF? FieldFill { get; init; }

    /// <summary>A 1 px line under the search row; null is none.</summary>
    public ColorF? FieldRule { get; init; }

    /// <summary>The fill of the row Enter takes; null is the theme's selection.</summary>
    public ColorF? LitFill { get; init; }

    /// <summary>The group drawn faint right after the name rather than at the row's end.</summary>
    public bool GroupBesideName { get; init; }
}

/// <summary>
/// What a <c>CommandPalette</c> calls what it lists, where it lists something other than commands
/// (files, a document's headings): each left unset is the default.
/// </summary>
/// <example><c>new PaletteWords { Name = "Files", Search = "Search files", NoMatches = "No files match" }</c></example>
public readonly record struct PaletteWords
{
    /// <summary>The dialog's and its list's name, read by a screen reader; null is "Commands".</summary>
    public string? Name { get; init; }

    /// <summary>The search field's name, read by a screen reader; null is "Search commands".</summary>
    public string? Search { get; init; }

    /// <summary>Shown when nothing matches what's typed; null is "No commands match".</summary>
    public string? NoMatches { get; init; }

    /// <summary>Beside one taken lately, listed first while nothing is typed; null is "recently used".</summary>
    public string? Recent { get; init; }
}

/// <summary>
/// App-owned state of a <c>CommandPalette</c>: whether it's open, what's typed in it and the commands
/// taken lately. Keep one per window. <see cref="Open"/> it from a command (a button, a shortcut such as Ctrl+Shift+P)
/// and <see cref="Close"/> it from the palette's close message; taking a command closes it.
/// </summary>
public sealed class PaletteState
{
    /// <summary>Most commands taken lately that an empty palette lists first.</summary>
    public const int RecentCount = 5;

    internal readonly PaletteCombo Combo;

    /// <summary>A palette, closed, with no commands taken yet.</summary>
    public PaletteState()
    {
        Combo = new PaletteCombo(this);
    }

    /// <summary>Whether it's shown.</summary>
    public bool IsOpen { get; private set; }

    /// <summary>What's typed: the commands are found by it.</summary>
    public TextEditor Query => Combo.Editor;

    /// <summary>The name of the command last taken, or null.</summary>
    public string? LastTaken { get; private set; }

    /// <summary>
    /// The commands shown, as indexes into the list the palette was last given, best first: those taken lately, then
    /// the rest in order, while nothing is typed.
    /// </summary>
    public ReadOnlySpan<int> Matches => Shown.AsSpan(0, ShownCount);

    /// <summary>The command the keyboard is on (Enter takes it), as an index into <see cref="Matches"/>.</summary>
    public int Active => Combo.Active;

    /// <summary>Shows the palette with nothing typed and the first command active.</summary>
    public void Open()
    {
        IsOpen = true;
        Combo.Editor.SetText("");
        Combo.IsOpen = true;
        Combo.Active = 0;
        Stale = true;
    }

    /// <summary>Hides the palette.</summary>
    public void Close()
    {
        IsOpen = false;
        Combo.Close();
    }

    // The commands of the last render (the app's list, not copied), and those shown, best first.
    internal object? Commands;
    internal int[] Shown = [];
    internal int ShownCount;
    internal int[] Ranks = [];
    internal bool Stale = true;

    private char[] _filteredFor = new char[32];
    private int _filteredLength;
    private int _filteredCount;

    // The words each command was found by when the matches were found: its name, other words and group.
    private string?[] _filteredWords = [];
    // The commands taken lately, latest first, each known by its name and group: two of one name in different
    // groups are two commands.
    internal readonly string?[] Recent = new string?[RecentCount];
    internal readonly string?[] RecentGroups = new string?[RecentCount];

    // Whether the matches are for these commands, as many as before and found by the same words, and this query; if
    // not, they're to be found again (and the query kept). The app's list may have changed in place: a match past its
    // end is gone, and a command put in another's place is found, or not, by its own words.
    internal bool NeedsFilter<TMsg>(IReadOnlyList<PaletteCommand<TMsg>> commands)
    {
        int count = commands.Count;
        ReadOnlySpan<char> query = Combo.Editor.Text;
        bool same = !Stale
            && ReferenceEquals(commands, Commands)
            && count == _filteredCount
            && Shown.Length >= count
            && query.SequenceEqual(_filteredFor.AsSpan(0, _filteredLength))
            && SameWords(commands);
        if (same)
        {
            return false;
        }

        Commands = commands;
        _filteredCount = count;
        Stale = false;
        if (_filteredWords.Length < count * 3)
        {
            _filteredWords = new string?[Math.Max(count * 3, 48)];
        }

        for (int i = 0; i < count; i++)
        {
            PaletteCommand<TMsg> command = commands[i];
            _filteredWords[i * 3] = command.Name;
            _filteredWords[(i * 3) + 1] = command.Keywords;
            _filteredWords[(i * 3) + 2] = command.Group;
        }

        if (_filteredFor.Length < query.Length)
        {
            _filteredFor = new char[Math.Max(query.Length, _filteredFor.Length * 2)];
        }

        query.CopyTo(_filteredFor);
        _filteredLength = query.Length;
        if (Shown.Length < count)
        {
            Shown = new int[Math.Max(count, 16)];
            Ranks = new int[Shown.Length];
        }

        return true;
    }

    // Whether each command has the words it was found by, the same strings or equal ones.
    private bool SameWords<TMsg>(IReadOnlyList<PaletteCommand<TMsg>> commands)
    {
        for (int i = 0; i < commands.Count; i++)
        {
            PaletteCommand<TMsg> command = commands[i];
            bool same = command.Name == _filteredWords[i * 3]
                && command.Keywords == _filteredWords[(i * 3) + 1]
                && command.Group == _filteredWords[(i * 3) + 2];
            if (!same)
            {
                return false;
            }
        }

        return true;
    }

    // The command of this name and group was taken: the palette closes and it goes to the front of the recent ones.
    internal void Taken(string name, string? group)
    {
        LastTaken = name;
        int at = RecentIndex(name, group);
        int from = at >= 0 ? at : Recent.Length - 1;
        for (int i = from; i > 0; i--)
        {
            Recent[i] = Recent[i - 1];
            RecentGroups[i] = RecentGroups[i - 1];
        }

        Recent[0] = name;
        RecentGroups[0] = group;
        Stale = true;
        Close();
    }

    internal int RecentIndex(string name, string? group)
    {
        for (int i = 0; i < Recent.Length; i++)
        {
            if (Recent[i] is { } recent && recent == name && RecentGroups[i] == group)
            {
                return i;
            }
        }

        return -1;
    }

    /// <summary>Underlying combo state used for keyboard navigation while the palette is open.</summary>
    public ComboState ComboState => Combo;

    /// <summary>Indices of the currently matching commands, best first.</summary>
    public ReadOnlySpan<int> ShownCommands => Shown.AsSpan(0, ShownCount);

    /// <summary>
    /// Whether the command with <paramref name="name"/> and <paramref name="group"/> was recently used.
    /// </summary>
    public bool IsRecent(string name, string? group) => RecentIndex(name, group) >= 0;

    /// <summary>Updates the bound command list while the palette is closed.</summary>
    public void SyncClosed(object commands) => Commands = commands;

    /// <summary>Filters <paramref name="commands"/> if stale and prepares the open combo state.</summary>
    public void PrepareOpen<TMsg>(IReadOnlyList<PaletteCommand<TMsg>> commands) where TMsg : struct
    {
        if (NeedsFilter(commands))
        {
            FilterCommands(commands);
        }

        Combo.Runner = Combo.Runner as PaletteRunner<TMsg> ?? new PaletteRunner<TMsg>();
        Combo.IsOpen = true;
        Combo.Count = ShownCount;
        Combo.Active = Math.Clamp(Combo.Active, ShownCount == 0 ? -1 : 0, ShownCount - 1);
    }

    private void FilterCommands<TMsg>(IReadOnlyList<PaletteCommand<TMsg>> commands) where TMsg : struct
    {
        ReadOnlySpan<char> query = Query.Text.Trim();
        int count = 0;
        if (query.IsEmpty)
        {
            for (int recent = 0; recent < Recent.Length; recent++)
            {
                int found = Recent[recent] is { } name
                    ? IndexOfCommand(commands, name, RecentGroups[recent])
                    : -1;
                if (found >= 0)
                {
                    Shown[count++] = found;
                }
            }

            int recents = count;
            for (int i = 0; i < commands.Count; i++)
            {
                if (Shown.AsSpan(0, recents).IndexOf(i) < 0)
                {
                    Shown[count++] = i;
                }
            }

            ShownCount = count;
            return;
        }

        const int KeywordsBelowName = 3000;
        const int RecentBonus = 20;
        for (int i = 0; i < commands.Count; i++)
        {
            PaletteCommand<TMsg> command = commands[i];
            int score = Score(command.Name, query);
            if (score < 0)
            {
                int byKeywords = command.Keywords is { } keywords ? Score(keywords, query) : -1;
                int byGroup = command.Group is { } group ? Score(group, query) : -1;
                int other = Math.Max(byKeywords, byGroup);
                if (other < 0)
                {
                    continue;
                }

                score = other - KeywordsBelowName;
            }

            if (RecentIndex(command.Name, command.Group) >= 0)
            {
                score += RecentBonus;
            }

            Ranks[count] = -(score * 65536) + i;
            Shown[count++] = i;
        }

        Array.Sort(Ranks, Shown, 0, count);
        ShownCount = count;
    }

    private static int IndexOfCommand<TMsg>(IReadOnlyList<PaletteCommand<TMsg>> commands, string name, string? group)
        where TMsg : struct
    {
        for (int i = 0; i < commands.Count; i++)
        {
            if (commands[i].Name == name && commands[i].Group == group)
            {
                return i;
            }
        }

        return -1;
    }

    /// <summary>
    /// How well <paramref name="query"/> matches <paramref name="text"/>, ignoring case: below 0 if its letters don't
    /// all appear in order. The whole query at the start of a word ranks first, then anywhere, then its letters
    /// spread out, each better at the start of a word or next to the one before. <paramref name="matched"/>, when as
    /// long as the text, says which letters matched.
    /// </summary>
    public static int Score(ReadOnlySpan<char> text, ReadOnlySpan<char> query, Span<bool> matched = default)
    {
        bool marks = matched.Length >= text.Length;
        if (marks)
        {
            matched[..text.Length].Clear();
        }

        query = query.Trim();
        if (query.IsEmpty)
        {
            return 0;
        }

        // As typed, whole: at a word's start, best of all, and the earlier the better.
        int whole = WholeAt(text, query);
        if (whole >= 0)
        {
            if (marks)
            {
                matched.Slice(whole, query.Length).Fill(true);
            }

            const int WholeAtWord = 2000;
            const int WholeInside = 1000;
            int bonus = IsWordStart(text, whole) ? WholeAtWord : WholeInside;
            return bonus - Math.Min(whole, 500);
        }

        // Letter by letter, each at the next start of a word that leaves room for the rest, or else the next one.
        int score = 0;
        int position = 0;
        int previous = -2;
        for (int letter = 0; letter < query.Length; letter++)
        {
            char wanted = query[letter];
            if (wanted == ' ')
            {
                continue;
            }

            int next = Next(text, wanted, position, wordStart: false);
            if (next < 0)
            {
                return -1;
            }

            int atWord = Next(text, wanted, position, wordStart: true);
            if (atWord > next && Fits(text, query[(letter + 1)..], atWord + 1))
            {
                next = atWord;
            }

            const int PerLetter = 1;
            const int AtWordStart = 8;
            const int AfterTheLast = 5;
            score += PerLetter;
            if (IsWordStart(text, next))
            {
                score += AtWordStart;
            }

            if (next == previous + 1)
            {
                score += AfterTheLast;
            }

            if (marks)
            {
                matched[next] = true;
            }

            previous = next;
            position = next + 1;
        }

        return score;
    }

    // Where the query is in the text, at a word's start if it's at one anywhere, ignoring case; -1 if nowhere.
    private static int WholeAt(ReadOnlySpan<char> text, ReadOnlySpan<char> query)
    {
        int first = -1;
        for (int from = 0; from <= text.Length - query.Length;)
        {
            int at = text[from..].IndexOf(query, StringComparison.OrdinalIgnoreCase);
            if (at < 0)
            {
                break;
            }

            at += from;
            if (IsWordStart(text, at))
            {
                return at;
            }

            if (first < 0)
            {
                first = at;
            }

            from = at + 1;
        }

        return first;
    }

    private static int Next(ReadOnlySpan<char> text, char wanted, int from, bool wordStart)
    {
        char lower = char.ToLowerInvariant(wanted);
        for (int i = from; i < text.Length; i++)
        {
            if (char.ToLowerInvariant(text[i]) == lower && (!wordStart || IsWordStart(text, i)))
            {
                return i;
            }
        }

        return -1;
    }

    // Whether the rest of the query's letters still appear in order from here.
    private static bool Fits(ReadOnlySpan<char> text, ReadOnlySpan<char> rest, int from)
    {
        foreach (char wanted in rest)
        {
            if (wanted == ' ')
            {
                continue;
            }

            from = Next(text, wanted, from, wordStart: false);
            if (from < 0)
            {
                return false;
            }

            from++;
        }

        return true;
    }

    // A word starts at the text's start, after a space or a mark, and at a capital after a small letter.
    private static bool IsWordStart(ReadOnlySpan<char> text, int index)
    {
        if (index == 0)
        {
            return true;
        }

        char before = text[index - 1];
        char at = text[index];
        return !char.IsLetterOrDigit(before) || (char.IsLower(before) && char.IsUpper(at));
    }
}

// The palette's text and list run on a combo box's keys; what it does on Enter, a click and Escape is its own.
internal sealed class PaletteCombo(PaletteState palette) : ComboState
{
    // Sends the commands' messages, whose type only the render knows.
    internal PaletteRunner? Runner;

    // The best match, which Enter takes, and the list back at its top to show it: scrolled down the last matches, the
    // one Enter takes was out of sight.
    protected override void OnEdited()
    {
        Active = 0;
        ScrollToTop();
        Redraw();
    }

    // A palette's list is open while it is: the focus, a press outside and Escape are the dialog's.
    protected override void OnFocus()
    {
    }

    protected override void OnPressOutside()
    {
    }

    protected override bool OnExpand(int? part, bool expand) => false;

    private protected override void TakePart(int part)
    {
        Redraw();
        Runner?.Take(this, part, send: true);
    }

    // A screen reader's click sends the command's message itself.
    protected override void OnClick(int part)
    {
        Redraw();
        Runner?.Take(this, part, send: false);
    }

    protected override bool OnKey(int key, KeyModifiers modifiers)
    {
        if (!IsPlain(modifiers))
        {
            return false;
        }

        if (key is Keys.Enter or Keys.KeypadEnter)
        {
            TakePart(Active); // with none matching, nothing
            return true;
        }

        // One is always active, while there are any.
        return Count > 0 && MoveKey(key, lowest: 0);
    }

    // The command at index of the matches: its message, and the palette closed and told of it.
    internal void TakeCommand<TMsg>(int index, bool send) where TMsg : struct
    {
        if (palette.Commands is not IReadOnlyList<PaletteCommand<TMsg>> commands
            || (uint)index >= (uint)palette.ShownCount)
        {
            return;
        }

        int at = palette.Shown[index];
        if ((uint)at >= (uint)commands.Count)
        {
            return;
        }

        PaletteCommand<TMsg> command = commands[at];
        if (send)
        {
            Send(command.Run);
        }

        palette.Taken(command.Name, command.Group);
    }
}

internal abstract class PaletteRunner
{
    public abstract void Take(PaletteCombo palette, int index, bool send);
}

internal sealed class PaletteRunner<TMsg> : PaletteRunner where TMsg : struct
{
    public override void Take(PaletteCombo palette, int index, bool send) => palette.TakeCommand<TMsg>(index, send);
}
