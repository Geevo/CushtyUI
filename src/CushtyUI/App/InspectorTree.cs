using CushtyUI.Imaging;
using CushtyUI.Platform;

namespace CushtyUI;

// One element of the inspected window: what its row says, and after it in grey what's less often wanted.
internal readonly record struct InspectorRow(
    string Label,
    string? Detail,
    int Id,
    int Depth,
    bool HasChildren,
    bool Open);

// The inspector's list of elements, as a tree: what was last asked of which row is in Asked and Target.
internal sealed class InspectorTree : RowsState
{
    public const float RowHeight = 28;
    private const float Indent = 12; // less than a file tree's: elements go deep

    private static readonly VectorPath Chevron =
        VectorPath.Parse("M10 7l5 5-5 5").WithStroke(2, LineCap.Round, LineJoin.Round);

    public InspectorRow[] Rows = new InspectorRow[256];
    public int Count;
    public int Selected = -1;

    // The row the last message is about, and whether it's to open or close rather than be selected.
    public int Target { get; private set; }

    public bool? Opens { get; private set; }

    protected override int CurrentRow => Selected;

    public override void Choose(int row) => Selected = (uint)row < (uint)Count ? row : Selected;

    protected override string? TextOfRow(int row) => Rows[row].Label;

    protected override bool OnRowPress(int row, int cell, int clicks, KeyModifiers modifiers)
    {
        bool onChevron = cell == 0 && Rows[row].HasChildren;
        Selected = onChevron ? Selected : row;
        Target = row;
        Opens = onChevron ? !Rows[row].Open : null;
        return true;
    }

    protected override bool OnUnusedKey(int key, KeyModifiers modifiers)
    {
        if ((modifiers & ~KeyModifiers.Shift) != 0)
        {
            return false;
        }

        int current = FocusedPart ?? Selected;
        if (RowForKey(key, Count) is { } target)
        {
            return target < 0 || Select(target);
        }

        if ((uint)current >= (uint)Count)
        {
            return false;
        }

        InspectorRow row = Rows[current];
        switch (key)
        {
            case Keys.Right when row.HasChildren && !row.Open:
                return Open(current, true);
            case Keys.Right:
                bool holdsNext = current + 1 < Count && Rows[current + 1].Depth > row.Depth;
                return !holdsNext || Select(current + 1);
            case Keys.Left when row.HasChildren && row.Open:
                return Open(current, false);
            case Keys.Left:
                int above = current - 1;
                while (above >= 0 && Rows[above].Depth >= row.Depth)
                {
                    above--;
                }

                return above < 0 || Select(above);
            case Keys.Enter or Keys.KeypadEnter:
                return Select(current);
            case > Keys.Space and < 0x7F:
                char letter = (char)key;
                return RowTyped(new ReadOnlySpan<char>(in letter), Count) is not { } found || Select(found);
        }

        return key == Keys.Space;
    }

    protected override bool OnExpand(int? part, bool expand)
    {
        if (part is not { } row || !Rows[row].HasChildren)
        {
            return false;
        }

        return Rows[row].Open == expand || Open(row, expand);
    }

    private bool Select(int row)
    {
        Selected = Target = row;
        Opens = null;
        Send();
        MoveToRow(row);
        return true;
    }

    private bool Open(int row, bool open)
    {
        Target = row;
        Opens = open;
        Send();
        return true;
    }

    public Element<Command> Render(Ui<Command> ui, Command changed)
    {
        Element<Command> list = ui.Box(id: "elements", role: Role.Tree, label: "Elements")
            .Direction(Axis.Column)
            .FillWidth()
            .Grow()
            .Pad(4)
            .Virtualize(Count, RowHeight)
            .Scrollbars()
            .Control(this, changed)
            .RovingFocus(Roving.List)
            .Animate(ui.Theme.Spring);
        using (Container<Command> open = ui.Open(list))
        {
            foreach (int row in open.RowsOnScreen)
            {
                RenderRow(ui, in Rows[row], row, changed);
            }
        }

        return list;
    }

    private void RenderRow(Ui<Command> ui, in InspectorRow row, int index, Command changed)
    {
        Theme theme = ui.Theme;
        bool selected = index == Selected;
        Element<Command> item = ui.Box(id: row.Id)
            .Direction(Axis.Row)
            .PadEnd(8)
            .Gap(4)
            .AlignItems(Align.Center)
            .Radius(MathF.Max(0, theme.Radius - 2))
            .Fill(selected ? theme.Selection : ColorF.Transparent)
            .HoverFill(selected ? theme.Selection : theme.Hover)
            .OnClick(changed)
            .Role(Role.TreeItem, selected)
            .Level(row.Depth + 1)
            .ClickPart(index);
        if (row.HasChildren)
        {
            item.Expanded(row.Open);
        }

        using (ui.Open(item))
        {
            using (ui.Row(id: 1, role: Role.Decoration)
                .Width(4 + (row.Depth * Indent) + 16)
                .FillHeight()
                .AlignItems(Align.Center)
                .Justify(Justify.End))
            {
                if (row.HasChildren)
                {
                    ui.Icon(Chevron, id: 1).Size(16, 16).TextColor(theme.MutedText).Rotate(row.Open ? 90 : 0);
                }
            }

            using (ui.Paragraph(id: 3).Grow().Ellipsis())
            {
                ui.Span(row.Label);
                if (row.Detail != null)
                {
                    ui.Span("  ");
                    ui.Span(row.Detail).TextColor(theme.MutedText);
                }
            }
        }
    }
}
