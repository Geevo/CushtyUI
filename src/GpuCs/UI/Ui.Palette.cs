using System.Runtime.CompilerServices;
using GpuCs.Platform;

namespace GpuCs.UI;

// A command palette: a dialog near the window's top with a search and the commands it finds below, run on a combo
// box's keys (the text keeps the focus while Up and Down move through the list).
public sealed partial class Ui<TMsg>
{
    /// <summary>Most commands a palette shows before its list scrolls.</summary>
    public const int PaletteVisibleRows = 10;

    private const float PaletteRowHeight = 34;
    private const float PaletteTop = 72;
    private const float PaletteWidth = 600;
    private const string PaletteSearchKey = "gpu-cs.palette.search", PaletteListKey = "gpu-cs.palette.list";

    // Longest name whose matched letters are shown bold; a longer one is shown plain.
    private const int PaletteMarkedLength = 256;

    /// <summary>
    /// A command palette, as an editor's Ctrl+Shift+P: while <see cref="PaletteState.IsOpen"/>, a dialog near the
    /// window's top with a search, and below it the <paramref name="commands"/> that match what's typed, best first,
    /// their matching letters bold, each with its group and shortcut. Up and Down move through them while the text
    /// keeps the focus; Enter or a click takes one, which closes the palette and sends its
    /// <see cref="PaletteCommand{TMsg}.Run"/>. With nothing typed, the commands taken lately come first. Escape, or a
    /// press outside, sends <paramref name="close"/>, which should call <see cref="PaletteState.Close"/>. The commands
    /// are the app's list, kept and not copied: make it once, not each render. Renders nothing while closed.
    /// </summary>
    private Element<TMsg> CommandPaletteCore(
        PaletteState state, IReadOnlyList<PaletteCommand<TMsg>> commands, TMsg close, string? placeholder = null,
        [CallerFilePath] string callerFile = "", [CallerLineNumber] int callerLine = 0,
        [CallerMemberName] string callerMember = "")
    {
        Source(callerFile, callerLine, callerMember);
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(commands);
        if (!state.IsOpen)
        {
            // Nothing to see, and out of the flow: a gap before it would be a gap in the page.
            state.Commands = commands;
            Element<TMsg> nothing = BoxCore().Absolute(0, 0).Size(0, 0).Role(Role.Decoration);
            return nothing;
        }

        if (state.NeedsFilter(commands))
        {
            FilterPalette(state, commands);
            state.AnyIcon = false;
            for (int i = 0; i < commands.Count && !state.AnyIcon; i++)
            {
                state.AnyIcon = commands[i].Icon != null;
            }
        }

        PaletteCombo combo = state.Combo;
        combo.IsOpen = true;
        combo.Count = state.ShownCount;
        combo.Active = Math.Clamp(combo.Active, state.ShownCount == 0 ? -1 : 0, state.ShownCount - 1);
        Element<TMsg> dialog = DialogCore(callerFile, callerLine, callerMember)
            .DialogTop(PaletteTop)
            .Width(PaletteWidth)
            .MaxWidth(PaletteWidth)
            .Padding(6)
            .Gap(4)
            .Label("Commands")
            .OnDismiss(close);
        using (dialog.Begin())
        {
            Element<TMsg> box = RowCore().Key(PaletteSearchKey).Label("Search commands")
                .MinHeight(40).Padding(10, 0).Gap(8).AlignItems(Align.Center)
                .Radius(MathF.Max(0, Theme.Radius - 2)).Fill(Theme.Field);
            ref ElementDesc<TMsg> boxDesc = ref Items[box.Index];
            boxDesc.Part = ControlPart.Combo;
            boxDesc.Role = Role.ComboBox;
            boxDesc.Control = combo;
            using (box.Begin())
            {
                Icon(Icons.Search).Key(1).Size(16, 16).TextColor(Theme.MutedText).Role(Role.Decoration);
                FieldText(state.Query, placeholder ?? "Type a command", false, combo, default!).Key(2);
            }

            PaletteList(state, commands);
        }

        return dialog;
    }

    // The commands that match the query, best first, into state.Shown: with nothing typed, the recent ones and then
    // the rest in order.
    private static void FilterPalette(PaletteState state, IReadOnlyList<PaletteCommand<TMsg>> commands)
    {
        ReadOnlySpan<char> query = state.Query.Text.Trim();
        int count = 0;
        if (query.IsEmpty)
        {
            for (int recent = 0; recent < state.Recent.Length; recent++)
            {
                int found = state.Recent[recent] is { } name
                    ? IndexOfCommand(commands, name, state.RecentGroups[recent])
                    : -1;
                if (found >= 0)
                {
                    state.Shown[count++] = found;
                }
            }

            int recents = count;
            for (int i = 0; i < commands.Count; i++)
            {
                if (state.Shown.AsSpan(0, recents).IndexOf(i) < 0)
                {
                    state.Shown[count++] = i;
                }
            }

            state.ShownCount = count;
            return;
        }

        const int KeywordsBelowName = 3000;
        const int RecentBonus = 20;
        for (int i = 0; i < commands.Count; i++)
        {
            PaletteCommand<TMsg> command = commands[i];
            int score = PaletteState.Score(command.Name, query);
            if (score < 0)
            {
                // Found by its other words or its group only: after every command found by its name.
                int byKeywords = command.Keywords is { } keywords ? PaletteState.Score(keywords, query) : -1;
                int byGroup = command.Group is { } group ? PaletteState.Score(group, query) : -1;
                int other = Math.Max(byKeywords, byGroup);
                if (other < 0)
                {
                    continue;
                }

                score = other - KeywordsBelowName;
            }

            if (state.RecentIndex(command.Name, command.Group) >= 0)
            {
                score += RecentBonus;
            }

            // Best first and, for the same score, in the app's order: the rank sorts both at once.
            state.Ranks[count] = -(score * 65536) + i;
            state.Shown[count++] = i;
        }

        Array.Sort(state.Ranks, state.Shown, 0, count);
        state.ShownCount = count;
    }

    private static int IndexOfCommand(IReadOnlyList<PaletteCommand<TMsg>> commands, string name, string? group)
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

    private void PaletteList(PaletteState state, IReadOnlyList<PaletteCommand<TMsg>> commands)
    {
        Element<TMsg> holder = ColumnCore().Key(PaletteListKey).Label("Commands").FillWidth();
        ref ElementDesc<TMsg> holderDesc = ref Items[holder.Index];
        holderDesc.Part = ControlPart.ComboList;
        holderDesc.Control = state.Combo;
        holderDesc.Role = Role.ListBox;
        using (holder.Begin())
        {
            if (state.ShownCount == 0)
            {
                Text("No commands match").Key(2).Padding(10, 8).TextColor(Theme.MutedText);
                return;
            }

            int shown = Math.Min(state.ShownCount, PaletteVisibleRows);
            bool scrolls = state.ShownCount > PaletteVisibleRows;
            Element<TMsg> list = ColumnCore().Key(1).FillWidth().Height(shown * PaletteRowHeight)
                .Virtualize(state.ShownCount, PaletteRowHeight).Scrollbars(gutter: scrolls);
            Items[list.Index].Control = state.Combo;
            using ChildScope<TMsg> rows = list.Begin();
            ReadOnlySpan<char> query = state.Query.Text.Trim();
            for (int i = rows.First; i < rows.End; i++)
            {
                int command = state.Shown[i];
                PaletteCommand<TMsg> found = commands[command];
                bool recent = query.IsEmpty && state.RecentIndex(found.Name, found.Group) >= 0;
                PaletteRow(state, found, query, i, recent);
            }
        }
    }

    private void PaletteRow(
        PaletteState state, in PaletteCommand<TMsg> command, ReadOnlySpan<char> query, int index, bool recent)
    {
        bool active = index == state.Active;
        Element<TMsg> row = RowCore().Key(index).Height(PaletteRowHeight).Padding(10, 0).Gap(10)
            .AlignItems(Align.Center).Radius(MathF.Max(0, Theme.Radius - 2))
            .Fill(active ? Theme.Selection : ColorF.Transparent).HoverFill(active ? Theme.Selection : Theme.Hover)
            .OnClick(command.Run).Role(Role.Option, active).Label(command.Name);
        ref ElementDesc<TMsg> desc = ref Items[row.Index];
        desc.Part = ControlPart.ComboOption;
        desc.Control = state.Combo;
        desc.OptionIndex = index;

        // Shown muted after the name and heard after it, as the option's description.
        string? aside = recent ? "recently used" : command.Group;
        if (aside != null)
        {
            row.Description(aside);
        }

        using (row.Begin())
        {
            if (command.Icon is { } icon)
            {
                Icon(icon).Key(1).Size(16, 16).TextColor(Theme.MutedText).Role(Role.Decoration);
            }
            else if (state.AnyIcon)
            {
                // Names line up under each other when some commands have an icon and this one hasn't.
                BoxCore().Key(1).Size(16, 16).Role(Role.Decoration);
            }

            PaletteName(command.Name, query);
            if (aside != null)
            {
                Text(aside).Key(4).Shrink().Ellipsis().FontSize(Theme.FontSize - 1).TextColor(Theme.MutedText)
                    .Role(Role.Decoration);
            }

            if (!command.Shortcut.IsNone)
            {
                Span<char> keys = stackalloc char[32];
                using (RowCore().Key(5).Padding(6, 1).Radius(4).Border(1, Theme.Border).Role(Role.Decoration).Begin())
                {
                    Text(keys[..command.Shortcut.Format(keys)]).Key(1).FontSize(Theme.FontSize - 2)
                        .TextColor(Theme.MutedText);
                }
            }
        }
    }

    // The name, its letters that match the query bold.
    private void PaletteName(string name, ReadOnlySpan<char> query)
    {
        if (query.IsEmpty || name.Length > PaletteMarkedLength)
        {
            Text(name).Key(2).Grow().Ellipsis();
            return;
        }

        Span<bool> matched = stackalloc bool[name.Length];
        if (PaletteState.Score(name, query, matched) < 0 || matched.IndexOf(true) < 0)
        {
            Text(name).Key(2).Grow().Ellipsis();
            return;
        }

        using (ParagraphCore().Key(3).Grow().Ellipsis().Begin())
        {
            ReadOnlySpan<char> text = name;
            int run = 0;
            for (int start = 0; start < text.Length;)
            {
                bool bold = matched[start];
                int end = start + 1;
                while (end < text.Length && matched[end] == bold)
                {
                    end++;
                }

                Span(text[start..end]).Key(run++).Bold(bold);
                start = end;
            }
        }
    }
}
