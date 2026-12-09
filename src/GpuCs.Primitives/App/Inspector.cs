using System.Text;
using GpuCs.Platform;

namespace GpuCs.UI;

public enum InspectorAct : byte
{
    Tree, Pick, Split, CopySource, Parent
}

public readonly record struct InspectorMsg(InspectorAct Act);

/// <summary>The window an <see cref="Inspector"/> looks at.</summary>
internal interface IInspected
{
    IElementInspector Elements { get; }
    ReadOnlySpan<float> Breakpoints { get; }
    /// <summary>The last render's container queries (<c>Element.Below</c>): how many, answers mixed.</summary>
    (int Count, long Answers) ContainerAnswers { get; }
    /// <summary>
    /// What the app's own Render calls have allocated so far, so alloc can say whose bytes they were.
    /// </summary>
    long AppRenderAllocatedBytes { get; }
    bool Reveal(int visualId, float margin);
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
public sealed class Inspector : UiApp<InspectorMsg>
{
    /// <summary>Rows deeper than this start closed.</summary>
    public const int OpenDepth = 4;

    private readonly IInspected _target;
    private readonly TreeState _tree = new() { OpenOnClick = false };
    private readonly SplitState _split = new(380, 200, 240);
    private TreeRow[] _rows = new TreeRow[256];
    private int[] _rowIds = new int[256];
    private int _count;
    private readonly HashSet<int> _toggled = []; // opened past OpenDepth, or closed above it
    private int _selected = -1;
    private int _version = int.MinValue;
    private bool _stale = true;
    private double _due;
    private bool _reveal;
    private readonly List<(string Name, string Value)> _details = [];
    private string _title = "";
    private string? _source;
    private int _elements;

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
    public int RowCount => _count;

    /// <summary>The element ids of the rows, in order.</summary>
    public ReadOnlySpan<int> RowIds => _rowIds.AsSpan(0, _count);

    /// <summary>What the details pane shows for the selected element, as name and value pairs.</summary>
    public IReadOnlyList<(string Name, string Value)> Details => _details;

    /// <summary>
    /// The selected element's source line (<c>file:line</c>, short), or its nearest ancestor's, or null.
    /// </summary>
    public string? Source => _source;

    /// <summary>Picks <paramref name="id"/>: its rows open down to it, it is selected, shown and outlined.</summary>
    public void Select(int id)
    {
        _selected = id;
        IElementInspector elements = _target.Elements;
        for (int parent = Parent(elements, id); parent >= 0; parent = Parent(elements, parent))
        {
            Open(elements, parent);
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

    internal void CloseWindow() => Context?.CloseWindow();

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
        _count = 0;
        _elements = 0;
        int root = elements.InspectRoot;
        if (root >= 0)
        {
            Flatten(elements, root);
        }

        _tree.Selected = Array.IndexOf(_rowIds, _selected, 0, _count);
        Describe(elements);
        if (_reveal && _tree.Selected >= 0)
        {
            ScrollToRow("elements", _tree.Selected); // a picked row comes into view
        }

        _reveal = false;
        Invalidate();
    }

    private void Flatten(IElementInspector elements, int id)
    {
        if (!elements.TryInspect(id, out ElementInfo info))
        {
            return;
        }

        _elements++;
        int first = elements.InspectFirstChild(id);
        bool open = first >= 0 && IsOpen(id, info.Depth);
        if (_count == _rows.Length)
        {
            Array.Resize(ref _rows, _count * 2);
            Array.Resize(ref _rowIds, _count * 2);
        }

        bool hasChildren = first >= 0;
        _rows[_count] = new TreeRow(
            RowLabel(in info),
            info.Depth,
            hasChildren,
            open,
            Id: id,
            Detail: RowDetail(in info));
        _rowIds[_count++] = id;
        if (open)
        {
            for (int child = first; child >= 0; child = elements.InspectNextSibling(child))
            {
                Flatten(elements, child);
            }
        }
        else
        {
            for (int child = first; child >= 0; child = elements.InspectNextSibling(child))
            {
                Count(elements, child);
            }
        }
    }

    private void Count(IElementInspector elements, int id)
    {
        _elements++;
        for (int child = elements.InspectFirstChild(id); child >= 0; child = elements.InspectNextSibling(child))
        {
            Count(elements, child);
        }
    }

    // What the row is called: what the element is and what it says or is labelled, "Tab 'general'", "Text "CHANNELS"".
    internal static string RowLabel(in ElementInfo info) => ElementInspection.Describe(in info);

    // Shown after it, muted: its key, the app's method that described it and the file and line, "#12 · ChatSidebar ·
    // Chat.cs:456".
    internal static string? RowDetail(in ElementInfo info)
    {
        var text = new StringBuilder(info.KeyText);
        if (info.SourceMember is { Length: > 0 } member)
        {
            Sep(text).Append(member);
        }

        if (info.SourceFile != null)
        {
            Sep(text).Append(FileName(info.SourceFile)).Append(':').Append(info.SourceLine);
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
        _source = null;
        if (!elements.TryInspect(_selected, out ElementInfo info))
        {
            _title = _selected < 0 ? "Pick an element, or choose one in the tree." : "That element is gone.";
            return;
        }

        _title = RowLabel(in info);
        if (info.SourceFile != null)
        {
            _source = $"{info.SourceShort}:{info.SourceLine}";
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

        AddChanged("Layout", info.Layout.ToString(), default(LayoutStyle).ToString());
        AddChanged("Paint", info.Paint.ToString(), DefaultPaint.ToString());
        int children = 0;
        for (int child = elements.InspectFirstChild(info.Id); child >= 0; child = elements.InspectNextSibling(child))
        {
            children++;
        }

        _details.Add(("Children", children.ToString()));
    }

    private static readonly PaintStyle DefaultPaint = new() { Opacity = 1, Transform = Transform2D.Identity };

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

    protected override double NextTick(UiContext ui) => _stale ? _due : double.PositiveInfinity;

    protected override void OnTick(UiContext ui)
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

    protected override void Render(Ui<InspectorMsg> ui)
    {
        Theme theme = ui.Theme;
        ui.Root.Fill(theme.Background);
        using (ui.Column().Grow().FillWidth().Begin())
        {
            using (ui.Row().Id(1).FillWidth().Padding(8).Gap(8).AlignItems(Align.Center).Begin())
            {
                string pickLabel = Picking ? "Picking…" : "Pick";
                InspectorButton(ui, pickLabel, new InspectorMsg(InspectorAct.Pick), primary: Picking, id: 1)
                    .Tooltip("Point at the window to pick what's under the pointer (Esc stops)");
                ui.Text($"{_elements} elements").Id(2).TextColor(theme.MutedText);
            }

            using (InspectorSplit(ui, _split, new InspectorMsg(InspectorAct.Split)).Id(2).Begin())
            {
                using (ui.Column().Id(1).Begin())
                {
                    InspectorTree(ui, _tree, _rows, _count, new InspectorMsg(InspectorAct.Tree))
                        .Id("elements")
                        .Label("Elements");
                }

                using (ui.Column().Id(2).Padding(12).Gap(6).Scroll(ScrollMode.Vertical).Scrollbars().Begin())
                {
                    ui.Text(_title).Id(1).Bold().FontSize(theme.FontSize + 3);
                    if (_source != null)
                    {
                        using (ui.Row().Id(2).Gap(8).Begin())
                        {
                            InspectorButton(
                                ui, "Copy source line", new InspectorMsg(InspectorAct.CopySource), false, 1);
                            InspectorButton(ui, "Parent", new InspectorMsg(InspectorAct.Parent), false, 2);
                        }
                    }

                    for (int i = 0; i < _details.Count; i++)
                    {
                        using (ui.Row().Id(10 + i).Gap(12).FillWidth().Begin())
                        {
                            ui.Text(_details[i].Name).Id(1).Width(130).TextColor(theme.MutedText);
                            ui.Text(_details[i].Value).Id(2).Grow().Wrap().Selectable();
                        }
                    }
                }
            }
        }
    }

    protected override void Update(UiContext ui, InspectorMsg message)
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
                int row = _tree.Target;
                if (row < 0 || row >= _count)
                {
                    break;
                }

                int id = _rowIds[row];
                switch (_tree.Action)
                {
                    case TreeAction.Expand or TreeAction.Collapse:
                        if (_target.Elements.TryInspect(id, out ElementInfo info))
                        {
                            bool open = _tree.Action == TreeAction.Expand;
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
                        break;
                    case TreeAction.Select or TreeAction.Activate:
                        _selected = id;
                        _target.Elements.Highlight(id);
                        Describe(_target.Elements);
                        ui.WakeWindows();
                        break;
                }

                break;
            case InspectorAct.CopySource:
                if (_source != null)
                {
                    ui.TextInput?.SetClipboardText(_source);
                }

                break;
            case InspectorAct.Parent:
                if (_target.Elements.TryInspect(_selected, out ElementInfo self) && self.Parent >= 0)
                {
                    Select(self.Parent);
                    ui.WakeWindows();
                }

                break;
        }
    }

    public override void OnClosed(UiContext ui) => _target.InspectorClosed(this);

    private static readonly GpuCs.Imaging.VectorPath InspectorChevronRight =
        GpuCs.Imaging.VectorPath.Parse("M10 7l5 5-5 5")
            .WithStroke(2, GpuCs.Imaging.LineCap.Round, GpuCs.Imaging.LineJoin.Round);
    private static readonly GpuCs.Imaging.VectorPath InspectorChevronDown =
        GpuCs.Imaging.VectorPath.Parse("M7 10l5 5 5-5")
            .WithStroke(2, GpuCs.Imaging.LineCap.Round, GpuCs.Imaging.LineJoin.Round);

    private static Element<InspectorMsg> InspectorSplit(Ui<InspectorMsg> ui, SplitState state, InspectorMsg changed) =>
        ui.Box()
            .Direction(Axis.Row)
            .FillWidth()
            .FillHeight()
            .AlignItems(Align.Stretch)
            .Part(ControlPart.Split, state)
            .ClickMessage(changed)
            .SplitPosition(state.Position);

    private static Element<InspectorMsg> InspectorTree(
        Ui<InspectorMsg> ui, TreeState state, TreeRow[] rows, int count, InspectorMsg changed)
    {
        count = state.BindRows(rows, count);
        Theme theme = ui.Theme;
        Element<InspectorMsg> list = ui.Box(role: Role.Tree)
            .Direction(Axis.Column)
            .FillWidth()
            .Grow()
            .Padding(4)
            .Virtualize(count, MathF.Max(1, state.RowHeight))
            .Scrollbars()
            .Part(ControlPart.Tree, state)
            .ClickMessage(changed)
            .RovingFocus(Roving.List);
        if (count > 0 && rows[0].Id >= 0)
        {
            list.Animate(theme.Spring);
        }
        else
        {
            list.Snap();
        }

        using (ChildScope<InspectorMsg> window = list.Begin())
        {
            for (int i = window.First; i < window.End; i++)
            {
                TreeRow row = rows[i];
                bool selected = i == state.Selected;
                Element<InspectorMsg> item = ui.Box(id: row.Id >= 0 ? row.Id : i)
                    .Direction(Axis.Row)
                    .Padding(new Edges(0, 0, 8, 0))
                    .Gap(4)
                    .AlignItems(Align.Center)
                    .Radius(MathF.Max(0, theme.Radius - 2))
                    .Fill(selected ? theme.Selection : ColorF.Transparent)
                    .HoverFill(selected ? theme.Selection : theme.Hover)
                    .OnClick(changed)
                    .Role(Role.TreeItem, selected)
                    .Part(ControlPart.TreeRow, state, i);
                if (row.HasChildren)
                {
                    item.Expanded(row.Expanded);
                }

                using (item.Begin())
                {
                    Element<InspectorMsg> chevron = ui.Box(id: 1, role: Role.Decoration)
                        .Direction(Axis.Row)
                        .Width(4 + (row.Depth * 16) + 16)
                        .FillHeight()
                        .AlignItems(Align.Center)
                        .Justify(Justify.End)
                        .Part(ControlPart.TreeChevron, state, i);
                    if (row.HasChildren)
                    {
                        using (chevron.Begin())
                        {
                            ui.Icon(row.Expanded ? InspectorChevronDown : InspectorChevronRight, id: 1)
                                .Size(16, 16)
                                .TextColor(theme.MutedText);
                        }
                    }

                    if (row.Detail is null)
                    {
                        ui.Text(row.Label, id: 3).Grow().Ellipsis();
                    }
                    else
                    {
                        ui.Text(row.Label, id: 3).Ellipsis();
                        ui.Text(row.Detail, id: 4).Grow().Ellipsis().TextColor(theme.MutedText);
                    }
                }
            }
        }

        return list;
    }

    private static Element<InspectorMsg> InspectorButton(
        Ui<InspectorMsg> ui, string label, InspectorMsg click, bool primary, int id)
    {
        Theme theme = ui.Theme;
        ColorF fill = primary ? theme.AccentFill : theme.RaisedSurface;
        Element<InspectorMsg> button = ui.Text(label, id: id)
            .Padding(12, 6)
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
