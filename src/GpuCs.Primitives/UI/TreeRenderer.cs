using System.Runtime.CompilerServices;
using GpuCs.Imaging;

namespace GpuCs.UI;

/// <summary>
/// Shared virtualised tree builder used by both <c>GpuCs.Components</c> (<c>TreeView</c>) and the built-in
/// <see cref="Inspector"/> so there is a single implementation of row layout, selection styling, and chevron motion.
/// </summary>
public static class TreeRenderer
{
    private static readonly VectorPath ChevronRightIcon =
        VectorPath.Parse("M10 7l5 5-5 5").WithStroke(2, LineCap.Round, LineJoin.Round);
    private static readonly VectorPath ChevronDownIcon =
        VectorPath.Parse("M7 10l5 5 5-5").WithStroke(2, LineCap.Round, LineJoin.Round);

    /// <summary>Renders a virtualised tree over <paramref name="rows"/>[0..<paramref name="count"/>).</summary>
    public static Element<TMsg> Render<TMsg>(
        Ui<TMsg> ui,
        TreeState state,
        TreeRow[] rows,
        int count,
        TMsg changed,
        [CallerFilePath] string callerFile = "",
        [CallerLineNumber] int callerLine = 0,
        [CallerMemberName] string callerMember = "") where TMsg : struct
    {
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(rows);
        count = state.BindRows(rows, count);
        Element<TMsg> list = ui.Box(
                role: Role.Tree,
                callerFile: callerFile,
                callerLine: callerLine,
                callerMember: callerMember)
            .Direction(Axis.Column)
            .FillWidth()
            .Grow()
            .Pad(4)
            .Virtualize(count, MathF.Max(1, state.RowHeight))
            .Scrollbars()
            .Part(ControlPart.Tree, state)
            .ClickMessage(changed)
            .RovingFocus(Roving.List);
        if (count > 0 && rows[0].Id >= 0)
        {
            list.Animate(ui.Theme.Spring);
        }
        else
        {
            list.Snap();
        }

        using (Container<TMsg> open = ui.Open(list))
        {
            foreach (int row in open.RowsOnScreen)
            {
                RenderItem(ui, state, in rows[row], row, changed);
            }
        }

        return list;
    }

    private static void RenderItem<TMsg>(Ui<TMsg> ui, TreeState state, in TreeRow row, int index, TMsg changed)
        where TMsg : struct
    {
        Theme theme = ui.Theme;
        bool selected = index == state.Selected;
        Element<TMsg> item = ui.Box(id: row.Id >= 0 ? row.Id : index)
            .Direction(Axis.Row)
            .PadRight(8)
            .Gap(4)
            .AlignItems(Align.Center)
            .Radius(MathF.Max(0, theme.Radius - 2))
            .Fill(selected ? theme.Selection : ColorF.Transparent)
            .HoverFill(selected ? theme.Selection : theme.Hover)
            .OnClick(changed)
            .Role(Role.TreeItem, selected)
            .Part(ControlPart.TreeRow, state, index);
        if (row.HasChildren)
        {
            item.Expanded(row.Expanded);
        }

        using (ui.Open(item))
        {
            Element<TMsg> chevron = ui.Box(id: 1, role: Role.Decoration)
                .Direction(Axis.Row)
                .Width(4 + (row.Depth * state.Indent) + 16)
                .FillHeight()
                .AlignItems(Align.Center)
                .Justify(Justify.End)
                .Part(ControlPart.TreeChevron, state, index);
            if (row.HasChildren)
            {
                using (ui.Open(chevron))
                {
                    if (row.Id >= 0)
                    {
                        ui.Icon(ChevronRightIcon, id: 1)
                            .Size(16, 16)
                            .TextColor(theme.MutedText)
                            .Rotate(row.Expanded ? 90 : 0);
                    }
                    else
                    {
                        ui.Icon(row.Expanded ? ChevronDownIcon : ChevronRightIcon, id: 1)
                            .Size(16, 16)
                            .TextColor(theme.MutedText);
                    }
                }
            }

            if (row.Icon is { } icon)
            {
                ui.Icon(icon, id: 2)
                    .Size(16, 16)
                    .TextColor(row.IconColor ?? theme.MutedText)
                    .Role(Role.Decoration);
            }

            if (row.Detail is null)
            {
                ui.Text(row.Label, id: 3).Grow().Ellipsis();
            }
            else
            {
                // One line, the label first: a narrow row cuts the detail before the label, not both by half.
                using (ui.Paragraph(id: 3).Grow().Ellipsis())
                {
                    ui.Span(row.Label);
                    ui.Span("  ");
                    ui.Span(row.Detail).TextColor(theme.MutedText);
                }
            }
        }
    }
}
