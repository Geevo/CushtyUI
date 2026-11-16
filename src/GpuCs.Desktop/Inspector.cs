using System.Text;
using GpuCs.Platform;
using GpuCs.UI;

namespace GpuCs.Desktop;

public enum InspectorAct : byte { Tree, Pick, Split, CopySource, Parent }

public readonly record struct InspectorMsg(InspectorAct Act);

/// <summary>The window an <see cref="Inspector"/> looks at.</summary>
internal interface IInspected
{
    IElementInspector Elements { get; }
    void InspectorClosed(Inspector inspector);
}

/// <summary>
/// A window that shows another window's elements: their tree, and for the one picked, what it is, where it is, how it
/// is laid out and painted, and the app's line that described it. Ctrl+Shift+I opens it on any <see cref="UiApp{TMsg}"/>
/// (and closes it). Pick, then point at the app: what's under the pointer is outlined and shown here, and a click
/// keeps it. Picking a row here outlines its element there.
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

    /// <summary>Pointing at the inspected window picks what's under the pointer; a click there keeps it and stops.</summary>
    public bool Picking { get; private set; }

    /// <summary>The element shown (an <see cref="ElementInfo.Id"/>), or -1.</summary>
    public int Selected => _selected;

    /// <summary>The rows the tree shows now.</summary>
    public int RowCount => _count;

    /// <summary>The element ids of the rows, in order.</summary>
    public ReadOnlySpan<int> RowIds => _rowIds.AsSpan(0, _count);

    /// <summary>What the details pane shows for the selected element, as name and value pairs.</summary>
    public IReadOnlyList<(string Name, string Value)> Details => _details;

    /// <summary>The selected element's source line (<c>file:line</c>, short), or its nearest ancestor's, or null.</summary>
    public string? Source => _source;

    /// <summary>Picks <paramref name="id"/>: its rows open down to it, it is selected, shown and outlined.</summary>
    public void Select(int id)
    {
        _selected = id;
        IElementInspector e = _target.Elements;
        for (int p = Parent(e, id); p >= 0; p = Parent(e, p)) Open(e, p);
        _target.Elements.Highlight(id);
        _reveal = true;
        Refresh();
    }

    private static int Parent(IElementInspector e, int id) => e.TryInspect(id, out ElementInfo info) ? info.Parent : -1;

    private void Open(IElementInspector e, int id)
    {
        if (!e.TryInspect(id, out ElementInfo info)) return;
        if (info.Depth < OpenDepth) _toggled.Remove(id);
        else _toggled.Add(id);
    }

    private bool IsOpen(int id, int depth) => (depth < OpenDepth) != _toggled.Contains(id);

    internal void CloseWindow() => Context?.CloseWindow();

    // Called by the inspected window --------------------------------------------------------------

    /// <summary>The inspected window described itself again: read it again soon (at most five times a second).</summary>
    internal void TargetChanged(double now)
    {
        if (_stale) return;
        _stale = true;
        _due = now + 0.2;
    }

    /// <summary>The pointer is over <paramref name="id"/> while picking.</summary>
    internal void PickHover(int id)
    {
        if (id == _selected || id < 0) return;
        Select(id);
    }

    /// <summary>A click while picking: keep <paramref name="id"/> and stop.</summary>
    internal void PickDone(int id)
    {
        Picking = false;
        if (id >= 0) Select(id);
        else Refresh();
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
        IElementInspector e = _target.Elements;
        _version = e.InspectVersion;
        _stale = false;
        _count = 0;
        _elements = 0;
        int root = e.InspectRoot;
        if (root >= 0) Flatten(e, root);
        _tree.Selected = Array.IndexOf(_rowIds, _selected, 0, _count);
        Describe(e);
        if (_reveal && _tree.Selected >= 0) ScrollToRow("elements", _tree.Selected); // a picked row comes into view
        _reveal = false;
        Invalidate();
    }

    private void Flatten(IElementInspector e, int id)
    {
        if (!e.TryInspect(id, out ElementInfo info)) return;
        _elements++;
        int first = e.InspectFirstChild(id);
        bool open = first >= 0 && IsOpen(id, info.Depth);
        if (_count == _rows.Length)
        {
            Array.Resize(ref _rows, _count * 2);
            Array.Resize(ref _rowIds, _count * 2);
        }
        _rows[_count] = new TreeRow(RowLabel(in info), info.Depth, first >= 0, open, Id: id, Detail: RowDetail(in info));
        _rowIds[_count++] = id;
        if (open)
            for (int c = first; c >= 0; c = e.InspectNextSibling(c)) Flatten(e, c);
        else
            for (int c = first; c >= 0; c = e.InspectNextSibling(c)) Count(e, c);
    }

    private void Count(IElementInspector e, int id)
    {
        _elements++;
        for (int c = e.InspectFirstChild(id); c >= 0; c = e.InspectNextSibling(c)) Count(e, c);
    }

    // What the row is called: what the element is and what it says or is labelled, "Tab 'general'", "Text "CHANNELS"".
    internal static string RowLabel(in ElementInfo info)
    {
        var sb = new StringBuilder(info.Kind);
        if (info.Text is { Length: > 0 } text)
        {
            ReadOnlySpan<char> t = text.AsSpan().Trim();
            int nl = t.IndexOfAny('\n', '\r');
            if (nl >= 0) t = t[..nl];
            sb.Append(" \"").Append(t.Length > 32 ? t[..32] : t).Append(t.Length > 32 ? "…\"" : "\"");
        }
        else if (info.Label is { Length: > 0 } label) sb.Append(" '").Append(label).Append('\'');
        return sb.ToString();
    }

    // Shown after it, muted: its key, the app's method that described it and the file and line, "#12 · ChSidebar · Chat.cs:456".
    internal static string? RowDetail(in ElementInfo info)
    {
        var sb = new StringBuilder(info.KeyText);
        if (info.SourceMember is { Length: > 0 } member) Sep(sb).Append(member);
        if (info.SourceFile != null) Sep(sb).Append(FileName(info.SourceFile)).Append(':').Append(info.SourceLine);
        return sb.Length > 0 ? sb.ToString() : null;

        static StringBuilder Sep(StringBuilder sb) => sb.Length > 0 ? sb.Append(" · ") : sb;
    }

    private static ReadOnlySpan<char> FileName(string path)
    {
        int slash = path.LastIndexOfAny(['/', '\\']);
        return path.AsSpan(slash + 1);
    }

    private void Describe(IElementInspector e)
    {
        _details.Clear();
        _source = null;
        if (!e.TryInspect(_selected, out ElementInfo info))
        {
            _title = _selected < 0 ? "Pick an element, or choose one in the tree." : "That element is gone.";
            return;
        }
        _title = RowLabel(in info);
        if (info.SourceFile != null)
        {
            _source = $"{info.SourceShort}:{info.SourceLine}";
            _details.Add(("Source", info.SourceMember is { Length: > 0 } m ? $"{_source}, in {m}" : _source));
        }
        else
        {
            // A control's inner part: say where the control was described.
            for (int p = info.Parent; p >= 0 && e.TryInspect(p, out ElementInfo up); p = up.Parent)
                if (up.SourceFile != null)
                {
                    _source = $"{up.SourceShort}:{up.SourceLine}";
                    _details.Add(("Source", up.SourceMember is { Length: > 0 } m
                        ? $"inside {RowLabel(in up)} at {_source}, in {m}" : $"inside {RowLabel(in up)} at {_source}"));
                    break;
                }
        }
        if (info.KeyText.Length > 0) _details.Add(("Key", info.KeyText));
        RectF b = info.Bounds;
        _details.Add(("Bounds", $"{b.X:0.#}, {b.Y:0.#}  {b.Width:0.#} × {b.Height:0.#}"));
        if (info.Role != Role.None) _details.Add(("Role", info.Role.ToString()));
        if (info.Label != null) _details.Add(("Label", info.Label));
        if (info.Text != null) _details.Add(("Text", info.Text));
        if (info.Tooltip != null) _details.Add(("Tooltip", info.Tooltip));
        if (info.Flags != ElementFlags.None) _details.Add(("Flags", info.Flags.ToString()));
        AddChanged("Layout", info.Layout.ToString(), default(LayoutStyle).ToString());
        AddChanged("Paint", info.Paint.ToString(), DefaultPaint.ToString());
        int children = 0;
        for (int c = e.InspectFirstChild(info.Id); c >= 0; c = e.InspectNextSibling(c)) children++;
        _details.Add(("Children", children.ToString()));
    }

    private static readonly PaintStyle DefaultPaint = new() { Opacity = 1, Transform = Transform2D.Identity };

    // A record's members that differ from its default: "Name = value" pairs split at the top level.
    private void AddChanged(string group, string now, string none)
    {
        List<string> a = Members(now), b = Members(none);
        foreach (string m in a)
            if (!b.Contains(m))
            {
                int eq = m.IndexOf(" = ", StringComparison.Ordinal);
                if (eq <= 0)
                {
                    _details.Add((group, m));
                    continue;
                }
                string name = m[..eq], value = m[(eq + 3)..];
                // A morph key is kept as a key is: say it the way it was described.
                if (name == "Morph" && long.TryParse(value, out long key)) value = ElementInspection.KeyText(key);
                _details.Add(($"{group}.{name}", value));
            }
    }

    // ", Name = " starts the next member; a comma inside a value ("top 36, right 48") doesn't.
    private static bool StartsMember(string record, int at)
    {
        while (at < record.Length && record[at] == ' ') at++;
        if (at >= record.Length || !char.IsAsciiLetterUpper(record[at])) return false;
        while (at < record.Length && (char.IsAsciiLetterOrDigit(record[at]) || record[at] == '_')) at++;
        return string.CompareOrdinal(record, at, " = ", 0, 3) == 0;
    }

    private static List<string> Members(string record)
    {
        var list = new List<string>();
        int open = record.IndexOf('{'), close = record.LastIndexOf('}');
        if (open < 0 || close <= open) return list;
        int depth = 0, start = open + 1;
        for (int i = open + 1; i < close; i++)
        {
            char c = record[i];
            if (c is '{' or '(' or '[') depth++;
            else if (c is '}' or ')' or ']') depth--;
            else if (c == ',' && depth == 0 && StartsMember(record, i + 1))
            {
                list.Add(record[start..i].Trim());
                start = i + 1;
            }
        }
        string last = record[start..close].Trim();
        if (last.Length > 0) list.Add(last);
        return list;
    }

    // The window ------------------------------------------------------------------------------------

    protected override void Started(UiContext ui) => Refresh();

    protected override double NextTick(UiContext ui) => _stale ? _due : double.PositiveInfinity;

    protected override void OnTick(UiContext ui)
    {
        if (_target.Elements.InspectVersion != _version) Refresh();
        else _stale = false;
    }

    protected override void Render(Ui<InspectorMsg> ui)
    {
        Theme t = ui.Theme;
        ui.Root.Fill(t.Background);
        using (ui.Column().Grow().FillWidth().Begin())
        {
            using (ui.Row().Key(1).FillWidth().Padding(8).Gap(8).AlignItems(Align.Center).Begin())
            {
                ui.Button(new InspectorMsg(InspectorAct.Pick), Picking ? "Picking…" : "Pick", Picking ? ButtonKind.Primary : ButtonKind.Standard)
                    .Key(1).Tooltip("Point at the window to pick what's under the pointer (Esc stops)");
                ui.Text($"{_elements} elements").Key(2).TextColor(t.MutedText);
            }
            using (ui.Split(_split, new InspectorMsg(InspectorAct.Split)).Key(2).Begin())
            {
                using (ui.Column().Key(1).Begin())
                    ui.TreeView(_tree, _rows, _count, new InspectorMsg(InspectorAct.Tree)).Key("elements").Label("Elements");
                using (ui.Column().Key(2).Padding(12).Gap(6).Scroll(ScrollMode.Vertical).Scrollbars().Begin())
                {
                    ui.Text(_title).Key(1).Bold().FontSize(t.FontSize + 3);
                    if (_source != null)
                        using (ui.Row().Key(2).Gap(8).Begin())
                        {
                            ui.Button(new InspectorMsg(InspectorAct.CopySource), "Copy source line").Key(1);
                            ui.Button(new InspectorMsg(InspectorAct.Parent), "Parent").Key(2);
                        }
                    for (int i = 0; i < _details.Count; i++)
                        using (ui.Row().Key(10 + i).Gap(12).FillWidth().Begin())
                        {
                            ui.Text(_details[i].Name).Key(1).Width(130).TextColor(t.MutedText);
                            ui.Text(_details[i].Value).Key(2).Grow().Wrap().Selectable();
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
                if (!Picking) _target.Elements.Highlight(_selected);
                ui.WakeWindows();
                break;
            case InspectorAct.Tree:
                int row = _tree.Target;
                if (row < 0 || row >= _count) break;
                int id = _rowIds[row];
                switch (_tree.Action)
                {
                    case TreeAction.Expand or TreeAction.Collapse:
                        if (_target.Elements.TryInspect(id, out ElementInfo info))
                        {
                            bool open = _tree.Action == TreeAction.Expand;
                            if (open == (info.Depth < OpenDepth)) _toggled.Remove(id);
                            else _toggled.Add(id);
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
                if (_source != null) ui.TextInput?.SetClipboardText(_source);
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
}
