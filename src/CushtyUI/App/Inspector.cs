using System.Text;
using CushtyUI.Platform;
using CushtyUI.Text;

namespace CushtyUI;

internal enum InspectorAct : byte
{
    Tree, Pick, Split, CopySource, Go, Filter, FirstMatch, ClearFilter, Parts, Hover, OpenSource, CopyDetail
}

/// <summary>
/// An inspector's message: what was asked, and for <see cref="InspectorAct.Go"/> the element to go to.
/// </summary>
internal readonly record struct InspectorMsg(InspectorAct Act, int Id = -1);

/// <summary>The window an <see cref="Inspector"/> looks at.</summary>
internal interface IInspected
{
    IElementInspector Elements { get; }
    /// <summary>What a screen reader is told of element <c>id</c>: its name, value and state; null when it tells
    /// nothing of it (a box only laying out others).</summary>
    SemanticNode? SemanticsOf(int id);
    ReadOnlySpan<float> Breakpoints { get; }
    /// <summary>The last render's container queries (<c>Element.Below</c>): how many, answers mixed.</summary>
    (int Count, long Answers) ContainerAnswers { get; }
    /// <summary>
    /// What the app's own Render calls have allocated so far, so alloc can say whose bytes they were.
    /// </summary>
    long AppRenderAllocatedBytes { get; }
    bool Reveal(int visualId, float margin) => Reveal(visualId, margin, seconds: 0);
    /// <summary>Scrolls the element into view in <paramref name="seconds"/>; 0 is the usual speed.</summary>
    bool Reveal(int visualId, float margin, double seconds);
    /// <summary>
    /// Moves the focus on from an editor that would take Tab as its own, indenting; false, doing nothing, from
    /// anything Tab leaves by itself.
    /// </summary>
    bool FocusPastEditor();
    void InspectorClosed(Inspector inspector);
    /// <summary>The slowest Update and Render since <see cref="StartWorkTimesOver"/>, for the live report.</summary>
    WorkTimes SlowestWork { get; }
    void StartWorkTimesOver();
}

/// <summary>
/// The slowest <c>Update</c> (a command) and <c>Render</c> in a stretch, in seconds, the command's name and the
/// command the render followed (null when none had come).
/// </summary>
internal readonly record struct WorkTimes(
    double CommandSeconds,
    string? Command,
    double RenderSeconds,
    string? RenderAfter);

/// <summary>
/// A window that shows another window's elements: their tree, and for the one picked, what it is, where it is, how it
/// is laid out and painted, and the app's line that described it. Ctrl+Shift+I opens it on any
/// <see cref="UiApp{TMsg}"/> (and closes it). Pick, then point at the app: what's under the pointer is outlined and
/// shown here, and a click keeps it. Picking a row here outlines its element there.
/// </summary>
internal sealed class Inspector : UiApp
{
    /// <summary>Rows deeper than this start closed.</summary>
    public const int OpenDepth = 4;

    private readonly IInspected _target;
    private readonly InspectorTree _tree = new();
    private readonly InspectorPanes _panes = new(380, 200, 240);
    private int[] _rowIds = new int[256];
    private readonly HashSet<int> _toggled = []; // opened past OpenDepth, or closed above it
    private int _selected = -1;
    private int _version = int.MinValue;
    private bool _stale = true;
    private double _due;
    private bool _reveal;
    private readonly List<(string Name, string Value)> _details = [];
    private string _title = "";
    private string? _source;
    private string? _sourceFile;
    private int _sourceLine;
    private string? _status;
    private int _copied = -1; // the detail line last copied, which shows a check
    private int _elements;
    private readonly TextEditor _filter = new();
    private string _query = "";
    private int _matches;
    private bool _showParts;
    private readonly HashSet<int> _partsOpen = []; // controls opened to show their parts
    private readonly HashSet<int> _pathParts = []; // and those whose parts lead to the selection
    private readonly PointerState _hover = new();
    private int _hovered = -1;
    private readonly List<(int Id, string Label)> _path = [];
    private readonly List<ElementAction> _actions = [];

    internal Inspector(IInspected target)
    {
        _target = target;
        InspectorShortcut = false; // no inspector of the inspector
    }

    /// <summary>
    /// Pointing at the inspected window picks what's under the pointer; a click there keeps it and stops.
    /// </summary>
    public bool Picking { get; private set; }

    /// <summary>The element shown (an <see cref="ElementInfo.Id"/>), or -1.</summary>
    public int Selected => _selected;

    /// <summary>The rows the tree shows now.</summary>
    public int RowCount => _tree.Count;

    /// <summary>The element ids of the rows, in order.</summary>
    public ReadOnlySpan<int> RowIds => _rowIds.AsSpan(0, _tree.Count);

    /// <summary>What the details pane shows for the selected element, as name and value pairs.</summary>
    public IReadOnlyList<(string Name, string Value)> Details => _details;

    /// <summary>
    /// The selected element's source line (<c>file:line</c>, short), or its nearest ancestor's, or null.
    /// </summary>
    public string? Source => _source;

    /// <summary>The element the pointer is over in the tree, outlined in the window, or -1.</summary>
    public int Hovered => _hovered;

    /// <summary>The elements the selected one is in, from the window's root down, as the path above its details.
    /// </summary>
    public IReadOnlyList<(int Id, string Label)> Path => _path;

    /// <summary>The filter typed over the tree: only rows that match it, or lead to one, show. Empty shows all.
    /// </summary>
    public string Filter
    {
        get => _query;
        set
        {
            _filter.SetText(value);
            _query = value;
            Refresh();
        }
    }

    /// <summary>
    /// Whether a control's own parts (a button's icon, a slider's track) have rows; off, they're counted on the
    /// control's row ("+2 parts") but for those on the way to the selection.
    /// </summary>
    public bool ShowParts
    {
        get => _showParts;
        set
        {
            _showParts = value;
            Refresh();
        }
    }

    /// <summary>Picks <paramref name="id"/>: its rows open down to it, it is selected, shown and outlined.</summary>
    public void Select(int id)
    {
        _selected = id;
        IElementInspector elements = _target.Elements;
        _pathParts.Clear();
        for (int node = id, parent = Parent(elements, id);
            parent >= 0;
            node = parent, parent = Parent(elements, parent))
        {
            Open(elements, parent);
            if (!ElementInspection.Described(elements, node))
            {
                _pathParts.Add(parent); // a part picked: its control's parts show
            }
        }

        _target.Elements.Highlight(id);
        _reveal = true;
        Refresh();
    }

    private static int Parent(IElementInspector elements, int id)
        => elements.TryInspect(id, out ElementInfo info) ? info.Parent : -1;

    private void Open(IElementInspector elements, int id)
    {
        if (!elements.TryInspect(id, out ElementInfo info))
        {
            return;
        }

        if (info.Depth < OpenDepth)
        {
            _toggled.Remove(id);
        }
        else
        {
            _toggled.Add(id);
        }
    }

    private bool IsOpen(int id, int depth) => (depth < OpenDepth) != _toggled.Contains(id);

    internal void CloseIfStarted() => StartedContext?.CloseWindow();

    // Called by the inspected window --------------------------------------------------------------

    /// <summary>
    /// The inspected window described itself again: read it again soon (at most five times a second).
    /// </summary>
    internal void TargetChanged(double now)
    {
        if (_stale)
        {
            return;
        }

        _stale = true;
        _due = now + 0.2;
    }

    /// <summary>The pointer is over <paramref name="id"/> while picking.</summary>
    internal void PickHover(int id)
    {
        if (id == _selected || id < 0)
        {
            return;
        }

        Select(id);
    }

    /// <summary>A click while picking: keep <paramref name="id"/> and stop.</summary>
    internal void PickDone(int id)
    {
        Picking = false;
        if (id >= 0)
        {
            Select(id);
        }
        else
        {
            Refresh();
        }
    }

    internal void StopPicking()
    {
        Picking = false;
        _target.Elements.Highlight(_selected);
        Refresh();
    }

    // Reading the tree ------------------------------------------------------------------------------

    private void Refresh()
    {
        IElementInspector elements = _target.Elements;
        _version = elements.InspectVersion;
        _stale = false;
        _tree.Count = 0;
        _matches = 0;
        int root = elements.InspectRoot;
        _elements = root >= 0 ? ElementInspection.Count(elements, root) : 0;
        if (root >= 0)
        {
            Flatten(elements, root, null, null);
        }

        _tree.Selected = Array.IndexOf(_rowIds, _selected, 0, _tree.Count);
        Describe(elements);
        if (_reveal && _tree.Selected >= 0)
        {
            // a picked row comes into view, with what's round it
            ScrollToRow("elements", _tree.Selected, centred: true);
        }

        _reveal = false;
        Invalidate();
    }

    // Adds id's row and, when it's open, its children's. A control's own parts are counted on its row, not shown,
    // unless they're asked for or lead to the selection. With a filter, every row is open and only those that match or
    // lead to one are kept: returns whether any was. aboveFile and aboveMember are where the nearest element above
    // that has a line was described, so a row gives only what changes.
    // shown: a control's part under a row the filter kept, opened to show its parts, which the filter doesn't hide.
    private bool Flatten(IElementInspector elements, int id, string? aboveFile, string? aboveMember, bool shown = false)
    {
        if (!elements.TryInspect(id, out ElementInfo info))
        {
            return false;
        }

        bool filtering = _query.Length > 0;
        bool parts = _showParts || _partsOpen.Contains(id) || _pathParts.Contains(id);
        int described = 0;
        int folded = 0;
        for (int child = elements.InspectFirstChild(id); child >= 0; child = elements.InspectNextSibling(child))
        {
            if (ElementInspection.Described(elements, child))
            {
                described++;
            }
            else
            {
                folded += ElementInspection.Count(elements, child);
            }
        }

        bool hasChildren = described > 0 || folded > 0;
        // A control with only parts (a button's icon and label) opens to them; one with the app's elements in it
        // opens as any row, its parts shown with them only when asked for.
        bool onlyParts = described == 0 && !_showParts;
        bool open = onlyParts ? parts && hasChildren : hasChildren && (filtering || IsOpen(id, info.Depth));
        if (parts)
        {
            folded = 0; // shown, not counted
        }

        if (_tree.Count == _tree.Rows.Length)
        {
            Array.Resize(ref _tree.Rows, _tree.Count * 2);
            Array.Resize(ref _rowIds, _tree.Count * 2);
        }

        int row = _tree.Count++;
        string? detail = RowDetail(in info, aboveFile, aboveMember, folded);
        _tree.Rows[row] = new InspectorRow(RowLabel(in info), detail, id, info.Depth, hasChildren, open);
        _rowIds[row] = id;
        bool matches = filtering && Matches(in info, _tree.Rows[row].Detail);
        if (matches)
        {
            _matches++;
        }

        bool childKept = false;
        bool partsShown = shown || (matches && onlyParts && parts);
        if (open)
        {
            string? member = info.SourceMember is { Length: > 0 } named ? named : null;
            string? file = info.SourceFile ?? aboveFile;
            string? nextMember = info.SourceFile != null ? member : member ?? aboveMember;
            for (int child = elements.InspectFirstChild(id); child >= 0; child = elements.InspectNextSibling(child))
            {
                if (parts || ElementInspection.Described(elements, child))
                {
                    childKept |= Flatten(elements, child, file, nextMember, partsShown);
                }
            }
        }

        if (filtering && !childKept && !partsShown && !(matches && onlyParts))
        {
            // a match whose children don't: nothing to open, but a control's parts can still be
            _tree.Rows[row] = _tree.Rows[row] with { HasChildren = false, Open = false };
        }

        bool kept = !filtering || shown || matches || childKept;
        if (!kept)
        {
            _tree.Count = row; // nothing here matches: its rows go
        }

        return kept;
    }

    // What a filter matches: the row as it reads, its kind, label or text then its key, method and file:line ("Tab
    // #3"), and its method and file:line in full, any case.
    private bool Matches(in ElementInfo info, string? detail)
    {
        string row = detail != null ? $"{RowLabel(in info)} {detail}" : RowLabel(in info);
        if (row.Contains(_query, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (info.SourceFile == null)
        {
            return false;
        }

        string where = $"{FileName(info.SourceFile)}:{info.SourceLine}";
        return where.Contains(_query, StringComparison.OrdinalIgnoreCase)
            || (info.SourceMember?.Contains(_query, StringComparison.OrdinalIgnoreCase) ?? false);
    }

    // What the row is called: what the element is and what it says or is labelled, "Tab 'general'", "Text "CHANNELS"".
    internal static string RowLabel(in ElementInfo info) => ElementInspection.Describe(in info);

    // Shown after it, muted: its key, the app's method that described it and the file and line, "#12 · ChatSidebar ·
    // Chat.cs:456".
    internal static string? RowDetail(in ElementInfo info) => RowDetail(in info, null, null, 0);

    // The same, giving only what changes from the element above with a line: its method where it's another, its file
    // where it's another (":458" in the same one), and the parts folded into it ("+2 parts"). A string key, kept only
    // as its hash, says nothing and is left out.
    internal static string? RowDetail(in ElementInfo info, string? aboveFile, string? aboveMember, int folded)
    {
        string key = info.KeyText;
        var text = new StringBuilder(key == "\"…\"" ? "" : key);
        if (info.SourceMember is { Length: > 0 } member && member != aboveMember)
        {
            Sep(text).Append(member);
        }

        if (info.SourceFile != null)
        {
            if (info.SourceFile == aboveFile)
            {
                Sep(text).Append(':').Append(info.SourceLine);
            }
            else
            {
                Sep(text).Append(FileName(info.SourceFile)).Append(':').Append(info.SourceLine);
            }
        }

        if (folded > 0)
        {
            Sep(text).Append(folded == 1 ? "+1 part" : $"+{folded} parts");
        }

        return text.Length > 0 ? text.ToString() : null;

        static StringBuilder Sep(StringBuilder text) => text.Length > 0 ? text.Append(" · ") : text;
    }

    private static ReadOnlySpan<char> FileName(string path)
    {
        int slash = path.LastIndexOfAny(['/', '\\']);
        return path.AsSpan(slash + 1);
    }

    private void Describe(IElementInspector elements)
    {
        _details.Clear();
        _copied = -1;
        _path.Clear();
        _actions.Clear();
        _source = null;
        _sourceFile = null;
        if (!elements.TryInspect(_selected, out ElementInfo info))
        {
            _title = _selected < 0 ? "Pick an element, or choose one in the tree." : "That element is gone.";
            return;
        }

        _title = RowLabel(in info);
        for (int parent = info.Parent;
            parent >= 0 && elements.TryInspect(parent, out ElementInfo up);
            parent = up.Parent)
        {
            _path.Insert(0, (parent, RowLabel(in up)));
        }

        if (info.SourceFile != null)
        {
            _source = $"{info.SourceShort}:{info.SourceLine}";
            _sourceFile = info.SourceFile;
            _sourceLine = info.SourceLine;
            _details.Add(("Source", info.SourceMember is { Length: > 0 } member ? $"{_source}, in {member}" : _source));
        }
        else
        {
            // A control's inner part: say where the control was described.
            for (int parent = info.Parent;
                parent >= 0 && elements.TryInspect(parent, out ElementInfo up);
                parent = up.Parent)
            {
                if (up.SourceFile != null)
                {
                    _source = $"{up.SourceShort}:{up.SourceLine}";
                    _sourceFile = up.SourceFile;
                    _sourceLine = up.SourceLine;
                    string inside = $"inside {RowLabel(in up)} at {_source}";
                    string where = up.SourceMember is { Length: > 0 } member ? $"{inside}, in {member}" : inside;
                    _details.Add(("Source", where));
                    break;
                }
            }
        }

        if (info.KeyText.Length > 0)
        {
            _details.Add(("Id", info.KeyText));
        }

        RectF bounds = info.Bounds;
        _details.Add(("Bounds", $"{bounds.X:0.#}, {bounds.Y:0.#}  {bounds.Width:0.#} × {bounds.Height:0.#}"));
        if (info.Role != Role.None)
        {
            _details.Add(("Role", info.Role.ToString()));
        }

        if (info.Label != null)
        {
            _details.Add(("Label", info.Label));
        }

        if (info.Text != null)
        {
            _details.Add(("Text", info.Text));
        }

        if (info.Tooltip != null)
        {
            _details.Add(("Tooltip", info.Tooltip));
        }

        if (info.Flags != ElementFlags.None)
        {
            _details.Add(("Flags", info.Flags.ToString()));
        }

        // What a screen reader is told of it, as the headless script's find says it.
        if (_target.SemanticsOf(info.Id) is { } node)
        {
            string line = node.ToString(Semantics.LineLength).TrimEnd();
            int visual = line.LastIndexOf(" #", StringComparison.Ordinal);
            _details.Add(("Screen reader", visual > 0 ? line[..visual] : line));
        }
        else if (info.Role == Role.Decoration)
        {
            _details.Add(("Screen reader", "nothing: it's decorative, hidden from screen readers"));
        }
        else if (info.Text != null || info.Role != Role.None)
        {
            _details.Add(("Screen reader", "nothing of its own: read as part of what it's in"));
        }

        elements.InspectActions(info.Id, _actions);
        foreach (ElementAction action in _actions)
        {
            string runs = action.Runs.Length > 0 ? $" → {action.Runs}" : "";
            string where = "";
            if (ElementInspection.SourceOf(elements, action.From, out ElementInfo at) != null)
            {
                where = $"  ({FileName(at.SourceFile!)}:{at.SourceLine})";
            }

            _details.Add(("Action", $"{action.Input}{runs}{where}"));
        }

        AddChanged("Layout", info.Layout.ToString(), default(LayoutStyle).ToString());
        AddChanged("Paint", info.Paint.ToString(), DefaultPaint.ToString());
        PaintExtras extras = info.Paint.HasTransform
            ? info.Extras
            : info.Extras with { Transform = Transform2D.Identity };
        AddChanged("Paint", extras.ToString(), DefaultExtras.ToString());
        int children = 0;
        for (int child = elements.InspectFirstChild(info.Id); child >= 0; child = elements.InspectNextSibling(child))
        {
            children++;
        }

        _details.Add(("Children", children.ToString()));
    }

    private static readonly PaintStyle DefaultPaint = new() { Opacity = 1 };
    private static readonly PaintExtras DefaultExtras = new() { Transform = Transform2D.Identity };

    // A record's members that differ from its default: "Name = value" pairs split at the top level.
    private void AddChanged(string group, string now, string none)
    {
        List<string> nowMembers = Members(now), noneMembers = Members(none);
        foreach (string member in nowMembers)
        {
            if (!noneMembers.Contains(member))
            {
                int equalsAt = member.IndexOf(" = ", StringComparison.Ordinal);
                if (equalsAt <= 0)
                {
                    _details.Add((group, member));
                    continue;
                }

                string name = member[..equalsAt];
                string value = member[(equalsAt + 3)..];
                // A morph key is kept as a key is: say it the way it was described.
                if (name == "Morph" && long.TryParse(value, out long key))
                {
                    value = ElementInspection.KeyText(key);
                }

                _details.Add(($"{group}.{name}", value));
            }
        }
    }

    // ", Name = " starts the next member; a comma inside a value ("top 36, right 48") doesn't.
    private static bool StartsMember(string record, int at)
    {
        while (at < record.Length && record[at] == ' ')
        {
            at++;
        }

        if (at >= record.Length || !char.IsAsciiLetterUpper(record[at]))
        {
            return false;
        }

        while (at < record.Length && (char.IsAsciiLetterOrDigit(record[at]) || record[at] == '_'))
        {
            at++;
        }

        return string.CompareOrdinal(record, at, " = ", 0, 3) == 0;
    }

    private static List<string> Members(string record)
    {
        var list = new List<string>();
        int open = record.IndexOf('{');
        int close = record.LastIndexOf('}');
        if (open < 0 || close <= open)
        {
            return list;
        }

        int depth = 0;
        int start = open + 1;
        for (int i = open + 1; i < close; i++)
        {
            char character = record[i];
            if (character is '{' or '(' or '[')
            {
                depth++;
            }
            else if (character is '}' or ')' or ']')
            {
                depth--;
            }
            else if (character == ',' && depth == 0 && StartsMember(record, i + 1))
            {
                list.Add(record[start..i].Trim());
                start = i + 1;
            }
        }

        string last = record[start..close].Trim();
        if (last.Length > 0)
        {
            list.Add(last);
        }

        return list;
    }

    // The window ------------------------------------------------------------------------------------

    protected override void Started(UiContext ui) => Refresh();

    internal override double InnerTimerDue => _stale ? _due : double.PositiveInfinity;

    internal override void InnerTimer(UiContext ui)
    {
        if (_target.Elements.InspectVersion != _version)
        {
            Refresh();
        }
        else
        {
            _stale = false;
        }
    }

    protected override void Render()
    {
        Theme theme = Colors;
        Root.Fill(theme.Background);
        using (Column().Grow().FillWidth())
        {
            using (Row().Id(1).FillWidth().Pad(8).Gap(8).AlignItems(Align.Center))
            {
                string pickLabel = Picking ? "Picking…" : "Pick";
                InspectorButton(CurrentUi, pickLabel, Act(InspectorAct.Pick), primary: Picking, id: 1)
                    .Tooltip("Point at the window to pick what's under the pointer (Esc stops)");
                TextField(_filter, "Filter: a name, kind, method or File.cs:12", id: 3, label: "Filter elements")
                    .Width(300)
                    .Shrink()
                    .OnChange(Act(InspectorAct.Filter))
                    .OnKey(Keys.Enter, Act(InspectorAct.FirstMatch))
                    .OnKey(Keys.Escape, Act(InspectorAct.ClearFilter));
                InspectorButton(CurrentUi, "Parts", Act(InspectorAct.Parts), primary: _showParts, id: 4)
                    .Tooltip("Show each control's own parts: a button's icon, a slider's track")
                    .Role(Role.Checkbox, _showParts);
                string count = _query.Length > 0 ? $"{_matches} of {_elements} match" : $"{_elements} elements";
                Text(count, id: 2).TextColor(theme.MutedText);
            }

            using (Row(id: 2).FillWidth().FillHeight().AlignItems(Align.Stretch).Layout(_panes))
            {
                using (Column().Id(1))
                {
                    _tree.Render(CurrentUi, Act(InspectorAct.Tree))
                        .OnPointerMove(_hover, Act(InspectorAct.Hover));
                }

                if (_panes.Divider.Held)
                {
                    CurrentUi.PlaceAtOnce();
                }

                Element<Command> divider = Box(id: 3, role: Role.Separator, label: "Elements and details")
                    .Direction(Axis.Row)
                    .AlignItems(Align.Stretch)
                    .Justify(Justify.Center)
                    .HoverFill(theme.Hover)
                    .PressedFill(theme.Pressed)
                    .Cursor(PointerCursor.ResizeHorizontal)
                    .OnDrag(_panes.Divider, Act(InspectorAct.Split));
                using (Within(divider))
                {
                    Box(role: Role.Decoration).Width(1).Fill(theme.Border);
                }

                using (Column().Id(2).Pad(12).Gap(6).Scroll(ScrollMode.Vertical).Scrollbars())
                {
                    RenderPath(theme);
                    Text(_title).Id(1).Bold().FontSize(theme.FontSize + 3);
                    if (_source != null)
                    {
                        using (Row().Id(2).Gap(8).AlignItems(Align.Center))
                        {
                            InspectorButton(
                                CurrentUi, "Open in editor", Act(InspectorAct.OpenSource), false, 2)
                                .Tooltip("CUSHTY_EDITOR, a command with {file} and {line}, or VS Code, or " +
                                    "the system's");
                            InspectorButton(
                                CurrentUi, "Copy source line", Act(InspectorAct.CopySource), false, 1);
                            if (_status != null)
                            {
                                Text(_status, id: 3).TextColor(theme.MutedText).Small();
                            }
                        }
                    }

                    for (int i = 0; i < _details.Count; i++)
                    {
                        // The pointer over a line shows its copy button at the end.
                        Container<Command> line = Row().Id(10 + i).Gap(12).FillWidth()
                            .PadX(6).PadEnd(30)
                            .Radius(4).HoverFill(theme.Hover);
                        using (line)
                        {
                            Text(_details[i].Name).Id(1).Width(150).Ellipsis().TextColor(theme.MutedText);
                            Text(_details[i].Value).Id(2).Grow().Wrap().Selectable();
                            Element<Command> copy = Box(id: 3, role: Role.Button)
                                .Size(24).Pin(Align.End, Align.Center, 27).Center()
                                .Radius(4).HoverFill(theme.Hover).ShowOnHover()
                                .OnClick(Act(InspectorAct.CopyDetail, i))
                                .Label($"Copy {_details[i].Name}");
                            using (Within(copy))
                            {
                                Icon(i == _copied ? Icons.Check : Icons.Copy, role: Role.Decoration)
                                    .Size(14).TextColor(theme.MutedText);
                            }
                        }
                    }
                }
            }
        }
    }

    // The elements the selected one is in, root first, each a link to it: Root › Row › Column › Text.
    private void RenderPath(Theme theme)
    {
        if (_path.Count == 0)
        {
            return;
        }

        using (Row(id: 3, role: Role.Group, label: "Path").Gap(4).Wrap().AlignItems(Align.Center))
        {
            for (int i = 0; i < _path.Count; i++)
            {
                (int id, string label) = _path[i];
                if (i > 0)
                {
                    Text("›", id: 2 * i).TextColor(theme.MutedText).Small().Role(Role.Decoration);
                }

                Text(label, id: (2 * i) + 1)
                    .Small()
                    .TextColor(theme.Accent)
                    .MaxWidth(220)
                    .Ellipsis()
                    .Role(Role.Link)
                    .OnClick(Act(InspectorAct.Go, id));
            }
        }
    }

    // The inspector's commands carry what was asked, so it makes no copy of the UI's generic code for a message type
    // of its own (about 190 KB of every executable with the dev tools in it).
    private static readonly Action<Inspector, UiContext, InspectorMsg> Asked =
        static (inspector, ui, message) => inspector.Handle(ui, message);

    private Command Act(InspectorAct act, int id = -1) => Command.Of(this, Asked, new InspectorMsg(act, id));

    private void Handle(UiContext ui, InspectorMsg message)
    {
        switch (message.Act)
        {
            case InspectorAct.Pick:
                Picking = !Picking;
                if (!Picking)
                {
                    _target.Elements.Highlight(_selected);
                }

                ui.WakeWindows();
                break;
            case InspectorAct.Tree:
                TreeChanged(ui);
                break;
            case InspectorAct.CopySource:
                if (_source != null)
                {
                    ui.TextInput?.SetClipboardText(_source);
                }

                break;
            case InspectorAct.CopyDetail when message.Id >= 0 && message.Id < _details.Count:
                ui.TextInput?.SetClipboardText(_details[message.Id].Value);
                _copied = message.Id;
                break;
            case InspectorAct.OpenSource:
                if (_sourceFile != null)
                {
                    _status = SourceOpener.Open(_sourceFile, _sourceLine);
                }

                break;
            case InspectorAct.Go:
                Select(message.Id);
                ui.WakeWindows();
                break;
            case InspectorAct.Filter:
                _query = _filter.Text.Trim().ToString();
                Refresh();
                break;
            case InspectorAct.FirstMatch:
                SelectFirstMatch(ui);
                break;
            case InspectorAct.ClearFilter:
                Filter = "";
                _reveal = true;
                Refresh();
                break;
            case InspectorAct.Parts:
                ShowParts = !_showParts;
                break;
            case InspectorAct.Hover:
                HoverChanged(ui);
                break;
        }
    }

    private void TreeChanged(UiContext ui)
    {
        int row = _tree.Target;
        if (row < 0 || row >= _tree.Count)
        {
            return;
        }

        int id = _rowIds[row];
        if (_tree.Opens is not { } open)
        {
            _selected = id;
            _status = null;
            _target.Elements.Highlight(id);
            Describe(_target.Elements);
            ui.WakeWindows();
            return;
        }

        if (!_showParts && OnlyParts(_target.Elements, id))
        {
            if (open)
            {
                _partsOpen.Add(id);
            }
            else
            {
                _partsOpen.Remove(id);
                _pathParts.Remove(id);
            }
        }
        else if (_target.Elements.TryInspect(id, out ElementInfo info))
        {
            if (open == (info.Depth < OpenDepth))
            {
                _toggled.Remove(id);
            }
            else
            {
                _toggled.Add(id);
            }
        }

        Refresh();
    }

    // Whether everything in id is a control's own part: it opens to them, not as its depth would have it.
    private static bool OnlyParts(IElementInspector elements, int id)
    {
        for (int child = elements.InspectFirstChild(id); child >= 0; child = elements.InspectNextSibling(child))
        {
            if (ElementInspection.Described(elements, child))
            {
                return false;
            }
        }

        return true;
    }

    // Enter in the filter: the first row that matches itself, not one only on the way to it.
    private void SelectFirstMatch(UiContext ui)
    {
        IElementInspector elements = _target.Elements;
        for (int row = 0; row < _tree.Count; row++)
        {
            if (elements.TryInspect(_rowIds[row], out ElementInfo info) && Matches(in info, _tree.Rows[row].Detail))
            {
                Select(_rowIds[row]);
                ui.WakeWindows();
                return;
            }
        }
    }

    // The pointer over the tree outlines the row's element in the window; leaving it goes back to the selection.
    private void HoverChanged(UiContext ui)
    {
        if (Picking)
        {
            return;
        }

        int id = -1;
        if (_hover.Inside)
        {
            const float ListPad = 4; // the tree's padding above its first row
            float y = _hover.Point.Y - ListPad + ScrollOffsetOf("elements").Y;
            int row = (int)MathF.Floor(y / MathF.Max(1, InspectorTree.RowHeight));
            id = row >= 0 && row < _tree.Count ? _rowIds[row] : -1;
        }

        if (id == _hovered)
        {
            return;
        }

        _hovered = id;
        _target.Elements.Highlight(id >= 0 ? id : _selected);
        ui.WakeWindows();
    }

    public override void OnClosed(UiContext ui) => _target.InspectorClosed(this);

    private static Element<Command> InspectorButton(
        Ui<Command> ui, string label, Command click, bool primary, int id)
    {
        Theme theme = ui.Theme;
        ColorF fill = primary ? theme.AccentFill : theme.RaisedSurface;
        Element<Command> button = ui.Text(label, id: id)
            .PadX(12).PadY(6)
            .Radius(theme.Radius)
            .Fill(fill)
            .HoverFill(ColorF.Over(fill, theme.Hover))
            .PressedFill(ColorF.Over(fill, theme.Pressed))
            .TextColor(primary ? theme.OnAccent : theme.Text)
            .OnClick(click)
            .Role(Role.Button);
        if (!primary)
        {
            button.Border(1, theme.Border);
        }

        return button;
    }
}

// The inspector's tree, a divider that is dragged and the element's details: what it keeps of where the divider is.
internal sealed class InspectorPanes(float position, float minFirst, float minSecond) : LayoutState
{
    private const float DividerWidth = 6;
    private float _position = position;
    private float _shown = position;
    private float _most = position;

    private float Least => minFirst;

    public PointerDrag Divider => field ??= new Drag(this);

    protected override void OnLayout()
    {
        float room = Room.X - DividerWidth;
        _most = MathF.Max(minFirst, room - minSecond);
        _shown = MathF.Round(Math.Clamp(_position, minFirst, _most));
        Place(0, 0, 0, _shown, Room.Y);
        Place(1, _shown, 0, DividerWidth, Room.Y);
        Place(2, _shown + DividerWidth, 0, MathF.Max(0, room - _shown), Room.Y);
    }

    private sealed class Drag(InspectorPanes panes) : PointerDrag
    {
        private float _start;

        protected override bool OnDrag()
        {
            if (Phase == DragPhase.Down)
            {
                _start = panes._shown;
            }

            panes._position = Math.Clamp(_start + Travel.X, panes.Least, panes._most);
            panes.Changed();
            return true;
        }
    }
}
