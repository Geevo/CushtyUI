using System.Runtime.CompilerServices;
using GpuCs.Imaging;
using GpuCs.Text;

namespace GpuCs.UI;

public static partial class UiComponents
{
    private static readonly VectorPath ChevronDownIcon =
        VectorPath.Parse("M7 10l5 5 5-5").WithStroke(2, LineCap.Round, LineJoin.Round);

    private const float ComboRowHeight = 28;
    private const string ChipTextKey = "gpu-cs.chips.text";
    private const string ComboListKey = "gpu-cs.combo.list";

    private const float PaletteRowHeight = 34;
    private const float PaletteTop = 72;
    private const float PaletteWidth = 600;
    private const float PaletteFieldHeight = 40;
    private const string PaletteSearchKey = "gpu-cs.palette.search";
    private const string PaletteListKey = "gpu-cs.palette.list";
    private const int PaletteMarkedLength = 256;

    extension<TMsg>(Ui<TMsg>) where TMsg : struct
    {
        /// <summary>Most suggestions a combo box's list shows before it scrolls.</summary>
        public static int ComboVisibleRows => ComboState.VisibleRows;

        /// <summary>Most commands a palette shows before its list scrolls.</summary>
        public static int PaletteVisibleRows => 10;
    }

    /// <summary>A dropdown button showing the selected option and a chevron, opening a list of options.</summary>
    private static Element<TMsg> SelectCore<TMsg>(
        Ui<TMsg> ui,
        SelectState state,
        SelectOption[] options,
        TMsg changed,
        [CallerFilePath] string callerFile = "",
        [CallerLineNumber] int callerLine = 0,
        [CallerMemberName] string callerMember = "") where TMsg : struct
    {
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(options);
        state.BindOptions(options);
        Theme theme = ui.Theme;
        int selected = state.Selected;
        Element<TMsg> button = ui.Box(
                role: Role.ComboBox,
                callerFile: callerFile,
                callerLine: callerLine,
                callerMember: callerMember)
            .Direction(Axis.Row)
            .MinHeight(30)
            .PadX(10).PadY(4)
            .Gap(8)
            .AlignItems(Align.Center)
            .Radius(theme.Radius)
            .Fill(theme.Field)
            .Border(1, theme.FieldBorder)
            .OnClick(changed)
            .SelectRole(SelectPart.Button, state);
        using (ui.Open(button))
        {
            ui.Text((uint)selected < (uint)options.Length ? options[selected].Label : "", id: 1).Grow().Ellipsis();
            ui.Icon(ChevronDownIcon, id: 2).Size(16, 16).TextColor(theme.MutedText).Role(Role.Decoration);
            if (state.IsOpen)
            {
                using (ui.Popup(id: 3, role: Role.ListBox)
                    .Pad(0)
                    .OnDismiss(default)
                    .SelectRole(SelectPart.List, state))
                using (ui.Column(id: 1).Pad(4).Gap(1).MaxHeight(280).Scroll().Scrollbars())
                {
                    for (int i = 0; i < options.Length; i++)
                    {
                        SelectRow(ui, state, options[i], i, i == selected, changed);
                    }
                }
            }
        }

        return button;
    }

    private static void SelectRow<TMsg>(
        Ui<TMsg> ui,
        SelectState state,
        in SelectOption option,
        int index,
        bool selected,
        TMsg changed) where TMsg : struct
    {
        Theme theme = ui.Theme;
        Element<TMsg> row = ui.Box(id: index + 1)
            .Direction(Axis.Row)
            .PadX(8).PadY(5)
            .Gap(8)
            .AlignItems(Align.Center)
            .Radius(MathF.Max(0, theme.Radius - 2))
            .Fill(selected ? theme.Pressed : ColorF.Transparent)
            .HoverFill(selected ? theme.Pressed : theme.Hover)
            .OnClick(changed)
            .Role(Role.Option, selected)
            .SelectRole(SelectPart.Option, state, index);
        if (option.Disabled)
        {
            row.Disabled();
        }

        using (ui.Open(row))
        {
            if (option.Icon is { } icon)
            {
                ui.Icon(icon, id: 1).Size(16, 16).Role(Role.Decoration);
            }

            if (option.Secondary is { } secondary)
            {
                using (ui.Column(id: 2))
                {
                    ui.Text(option.Label);
                    ui.Text(secondary).FontSize(theme.FontSize - 2).TextColor(theme.MutedText);
                }
            }
            else
            {
                ui.Text(option.Label, id: 3);
            }
        }

        if (option.Secondary != null)
        {
            row.Label(option.Label);
        }
    }

    /// <summary>An editable combo box: a text field with suggestions below it.</summary>
    private static Element<TMsg> ComboBoxCore<TMsg>(
        Ui<TMsg> ui,
        ComboState state,
        IReadOnlyList<string> suggestions,
        TMsg changed,
        string? placeholder = null,
        IReadOnlyList<string>? descriptions = null,
        [CallerFilePath] string callerFile = "",
        [CallerLineNumber] int callerLine = 0,
        [CallerMemberName] string callerMember = "") where TMsg : struct
    {
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(suggestions);
        state.BindSuggestions(suggestions);
        Element<TMsg> box = FieldBox(ui, callerFile, callerLine, callerMember)
            .Role(Role.ComboBox)
            .Control(state, changed)
            .Value(state)
            .Expanded(state.ListShows)
            .Tag(state);
        using (ui.Open(box))
        {
            FieldText(ui, state.Editor, placeholder)
                .Id(1)
                .MainPart();
            using (ui.Column(id: 2).Width(28).Center().Role(Role.Decoration))
            {
                ui.Icon(ChevronDownIcon).Size(16, 16).TextColor(ui.Theme.MutedText);
            }

            ComboList(ui, state, suggestions, descriptions);
        }

        return box;
    }

    /// <summary>A chip: a label in a rounded pill with a remove button.</summary>
    private static Element<TMsg> ChipCore<TMsg>(
        Ui<TMsg> ui,
        string label,
        TMsg remove,
        [CallerFilePath] string callerFile = "",
        [CallerLineNumber] int callerLine = 0,
        [CallerMemberName] string callerMember = "") where TMsg : struct =>
        BuildChip(ui, label, remove, hasRemove: true, selected: false, null, 0, callerFile, callerLine, callerMember);

    /// <summary>A chip: a label in a rounded pill without a remove button.</summary>
    private static Element<TMsg> ChipCore<TMsg>(
        Ui<TMsg> ui,
        string label,
        [CallerFilePath] string callerFile = "",
        [CallerLineNumber] int callerLine = 0,
        [CallerMemberName] string callerMember = "") where TMsg : struct =>
        BuildChip(
            ui, label, default, hasRemove: false, selected: false, null, 0, callerFile, callerLine, callerMember);

    private static Element<TMsg> BuildChip<TMsg>(
        Ui<TMsg> ui,
        string label,
        TMsg remove,
        bool hasRemove,
        bool selected,
        ChipState? field,
        int index,
        string callerFile = "",
        int callerLine = 0,
        string callerMember = "") where TMsg : struct
    {
        Theme theme = ui.Theme;
        Element<TMsg> chip = ui.Box(
                role: Role.ListItem,
                label: label,
                callerFile: callerFile,
                callerLine: callerLine,
                callerMember: callerMember)
            .Direction(Axis.Row)
            .Height(24)
            .Pad(new Edges(10, 0, hasRemove ? 2 : 10, 0))
            .Gap(2)
            .AlignItems(Align.Center)
            .Radius(12)
            .Fill(selected ? theme.Selection : theme.Track)
            .Border(1, selected ? theme.Accent : ColorF.Transparent);
        using (ui.Open(chip))
        {
            ui.Text(label, id: 1).FontSize(theme.FontSize - 1);
            if (hasRemove)
            {
                Element<TMsg> button = ui.Box(id: 2, role: Role.Button)
                    .Size(20, 20)
                    .Center()
                    .Radius(10)
                    .HoverFill(theme.Hover)
                    .TabIndex(-1);
                if (field != null)
                {
                    // It goes on the press, before it could look pressed.
                    button.OnClick()
                        .ClickPart(ChipState.RemovePart(index))
                        .Label(field.RemoveButtonLabel(label));
                }
                else
                {
                    button.PressedFill(theme.Pressed)
                        .OnClick(remove)
                        .Label(ui.Format($"Remove {label}"));
                }

                using (ui.Open(button))
                {
                    ui.Icon(CloseIcon).Size(12, 12).TextColor(theme.MutedText);
                }
            }
        }

        return chip;
    }

    /// <summary>A chip field: chips followed by a text input and suggestions list.</summary>
    private static Element<TMsg> ChipFieldCore<TMsg>(
        Ui<TMsg> ui,
        ChipState state,
        IReadOnlyList<string> suggestions,
        TMsg changed,
        string? placeholder = null,
        [CallerFilePath] string callerFile = "",
        [CallerLineNumber] int callerLine = 0,
        [CallerMemberName] string callerMember = "") where TMsg : struct
    {
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(suggestions);
        state.BindSuggestions(suggestions);
        Element<TMsg> box = FieldBox(ui, callerFile, callerLine, callerMember)
            .Pad(3)
            .Gap(4, 3)
            .AlignItems(Align.Center)
            .WrapItems()
            .Role(Role.ComboBox)
            .Control(state, changed)
            .Value(state)
            .Expanded(state.ListShows)
            .Tag(state);
        using (ui.Open(box))
        {
            for (int i = 0; i < state.Chips.Count; i++)
            {
                BuildChip(ui, state.Chips[i], default, hasRemove: true, i == state.SelectedChip, state, i).Id(i);
            }

            FieldText(ui, state.Editor, state.Chips.Count == 0 ? placeholder : null)
                .MainPart()
                .Id(ChipTextKey)
                .PadX(5).PadY(2)
                .MinWidth(60);
            ComboList(ui, state, suggestions);
        }

        return box;
    }

    private static void ComboList<TMsg>(
        Ui<TMsg> ui,
        ComboState state,
        IReadOnlyList<string> suggestions,
        IReadOnlyList<string>? descriptions = null) where TMsg : struct
    {
        if (!state.ListShows)
        {
            return;
        }

        int shown = Math.Min(suggestions.Count, Ui<TMsg>.ComboVisibleRows);
        using (ui.Popup(id: ComboListKey, role: Role.ListBox)
            .Pad(0))
        {
            Container<TMsg> list = ui.Column(id: 1)
                .FillWidth()
                .Height((shown * ComboRowHeight) + 8)
                .Pad(4)
                .Virtualize(suggestions.Count, ComboRowHeight)
                .Scrollbars()
                .Tag(state);
            using (list)
            {
                ReadOnlySpan<char> typed = state.Editor.Text.Trim();
                foreach (int row in list.RowsOnScreen)
                {
                    string? description = descriptions != null && row < descriptions.Count ? descriptions[row] : null;
                    ComboRow(ui, state, suggestions[row], description, typed, row);
                }
            }
        }
    }

    private static void ComboRow<TMsg>(
        Ui<TMsg> ui,
        ComboState state,
        string suggestion,
        string? description,
        ReadOnlySpan<char> typed,
        int index) where TMsg : struct
    {
        Theme theme = ui.Theme;
        bool active = index == state.Active;
        Element<TMsg> row = ui.Box(id: index, label: suggestion)
            .Direction(Axis.Row)
            .Height(ComboRowHeight)
            .PadX(8)
            .Gap(12)
            .AlignItems(Align.Center)
            .Radius(MathF.Max(0, theme.Radius - 2))
            .Fill(active ? theme.Selection : ColorF.Transparent)
            .HoverFill(active ? theme.Selection : theme.Hover)
            .OnClick()
            .ClickPart(index)
            .TabIndex(-1)
            .Role(Role.Option, active);
        if (!string.IsNullOrEmpty(description))
        {
            row.Description(description);
        }

        using (ui.Open(row))
        {
            int at = typed.IsEmpty ? -1 : suggestion.AsSpan().IndexOf(typed, StringComparison.OrdinalIgnoreCase);
            if (at < 0)
            {
                ui.Text(suggestion, id: 1).Grow().Ellipsis();
            }
            else
            {
                using (ui.Paragraph(id: 2).Grow().Ellipsis())
                {
                    ReadOnlySpan<char> shown = suggestion;
                    if (at > 0)
                    {
                        ui.Span(shown[..at], id: 1);
                    }

                    ui.Span(shown.Slice(at, typed.Length), id: 2).Bold();
                    if (at + typed.Length < shown.Length)
                    {
                        ui.Span(shown[(at + typed.Length)..], id: 3);
                    }
                }
            }

            if (!string.IsNullOrEmpty(description))
            {
                ui.Text(description, id: 3)
                    .Shrink()
                    .Ellipsis()
                    .FontSize(theme.FontSize - 1)
                    .TextColor(theme.MutedText)
                    .Role(Role.Decoration);
            }
        }
    }

    /// <summary>A command palette dialog with fuzzy search and keyboard navigation.</summary>
    private static Element<TMsg> CommandPaletteCore<TMsg>(
        Ui<TMsg> ui,
        PaletteState state,
        IReadOnlyList<PaletteCommand<TMsg>> commands,
        TMsg close,
        string? placeholder = null,
        PaletteStyle style = default,
        PaletteWords words = default,
        [CallerFilePath] string callerFile = "",
        [CallerLineNumber] int callerLine = 0,
        [CallerMemberName] string callerMember = "") where TMsg : struct
    {
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(commands);
        if (!state.IsOpen)
        {
            state.SyncClosed(commands);
            return ui.Box(
                    role: Role.Decoration,
                    callerFile: callerFile,
                    callerLine: callerLine,
                    callerMember: callerMember)
                .Absolute(0, 0)
                .Size(0, 0);
        }

        state.PrepareOpen(commands);
        ComboState combo = state.ComboState;
        float width = style.Width > 0 ? style.Width : PaletteWidth;
        // A height given is the row's own, the text's padding dropped to fit it; the default is the least it takes.
        bool fieldSized = style.FieldHeight > 0;
        float? fieldHeight = fieldSized ? style.FieldHeight : null;
        float? fieldLeast = fieldSized ? null : PaletteFieldHeight;
        Container<TMsg> dialog = ui.Dialog(
                label: words.Name ?? "Commands",
                callerFile: callerFile,
                callerLine: callerLine,
                callerMember: callerMember)
            .DialogTop(style.Top > 0 ? style.Top : PaletteTop)
            .Width(width)
            .MaxWidth(width)
            .Pad(6)
            .Gap(4)
            .OnDismiss(close)
            .DismissOnScrim()
            .Control(combo, default);
        using (dialog)
        {
            using (ui.Row(id: PaletteSearchKey, role: Role.ComboBox, label: words.Search ?? "Search commands")
                .MinHeight(fieldLeast)
                .Height(fieldHeight)
                .PadX(10)
                .Gap(8)
                .AlignItems(Align.Center)
                .Radius(MathF.Max(0, ui.Theme.Radius - 2))
                .Fill(style.FieldFill ?? ui.Theme.Field)
                .Value(combo)
                .Expanded(combo.ListShows))
            {
                ui.Icon(Icons.Search, id: 1).Size(16, 16).TextColor(ui.Theme.MutedText).Role(Role.Decoration);
                Element<TMsg> field = FieldText(ui, state.Query, placeholder ?? "Type a command")
                    .MainPart()
                    .Id(2);
                if (fieldSized)
                {
                    field.PadY(0);
                }
            }

            if (style.FieldRule is { } rule)
            {
                ui.Box(id: "rule", role: Role.Decoration).Height(1).Fill(rule);
            }

            PaletteList(ui, state, commands, style, words);
        }

        return dialog;
    }

    private static void PaletteList<TMsg>(
        Ui<TMsg> ui,
        PaletteState state,
        IReadOnlyList<PaletteCommand<TMsg>> commands,
        in PaletteStyle style,
        in PaletteWords words) where TMsg : struct
    {
        float rowHeight = style.RowHeight > 0 ? style.RowHeight : PaletteRowHeight;
        ComboState combo = state.ComboState;
        ReadOnlySpan<int> shownCommands = state.ShownCommands;
        using (ui.Column(id: PaletteListKey, role: Role.ListBox, label: words.Name ?? "Commands")
            .FillWidth())
        {
            if (shownCommands.IsEmpty)
            {
                ui.Text(words.NoMatches ?? "No commands match", id: 2).PadX(10).PadY(8).TextColor(ui.Theme.MutedText);
                return;
            }

            // Keep the icon column steady while filtering, using the icons on the current command list.
            bool reserveIconColumn = false;
            for (int i = 0; i < commands.Count && !reserveIconColumn; i++)
            {
                reserveIconColumn = commands[i].Icon != null;
            }

            int shown = Math.Min(shownCommands.Length, Ui<TMsg>.PaletteVisibleRows);
            bool scrolls = shownCommands.Length > Ui<TMsg>.PaletteVisibleRows;
            Container<TMsg> list = ui.Column(id: 1)
                .FillWidth()
                .Height(shown * rowHeight)
                .Virtualize(shownCommands.Length, rowHeight)
                .Scrollbars(gutter: scrolls)
                .Tag(combo);
            using (list)
            {
                ReadOnlySpan<char> query = state.Query.Text.Trim();
                string recentWord = words.Recent ?? "recently used";
                foreach (int row in list.RowsOnScreen)
                {
                    PaletteCommand<TMsg> found = commands[shownCommands[row]];
                    bool recent = query.IsEmpty && state.IsRecent(found.Name, found.Group);
                    string? aside = recent ? recentWord : found.Group;
                    PaletteRow(ui, state, found, query, row, aside, reserveIconColumn, style, rowHeight);
                }
            }
        }
    }

    private static void PaletteRow<TMsg>(
        Ui<TMsg> ui,
        PaletteState state,
        in PaletteCommand<TMsg> command,
        ReadOnlySpan<char> query,
        int index,
        string? aside,
        bool reserveIconColumn,
        in PaletteStyle style,
        float rowHeight) where TMsg : struct
    {
        Theme theme = ui.Theme;
        bool active = index == state.Active;
        ColorF lit = style.LitFill ?? theme.Selection;
        Element<TMsg> row = ui.Box(id: index, label: command.Name)
            .Direction(Axis.Row)
            .Height(rowHeight)
            .PadX(10)
            .Gap(10)
            .AlignItems(Align.Center)
            .Radius(MathF.Max(0, theme.Radius - 2))
            .Fill(active ? lit : ColorF.Transparent)
            .HoverFill(active ? lit : theme.Hover)
            .OnClick(command.Run)
            .ClickPart(index)
            .TabIndex(-1)
            .Role(Role.Option, active);

        // What a screen reader reads after the name: the group, or the detail where there's none (a session's age).
        if ((aside ?? command.Detail) is { } description)
        {
            row.Description(description);
        }

        using (ui.Open(row))
        {
            if (command.Icon is { } icon)
            {
                ui.Icon(icon, id: 1).Size(16, 16).TextColor(theme.MutedText).Role(Role.Decoration);
            }
            else if (reserveIconColumn)
            {
                ui.Box(id: 1).Size(16, 16).Role(Role.Decoration);
            }

            PaletteName(ui, command.Name, query, grow: !style.GroupBesideName);
            if (aside != null)
            {
                ui.Text(aside, id: 4)
                    .Shrink()
                    .Ellipsis()
                    .FontSize(theme.FontSize - 1)
                    .TextColor(theme.MutedText)
                    .Role(Role.Decoration);
            }

            if (style.GroupBesideName)
            {
                ui.Spacer();
            }

            if (command.Detail is { } detail)
            {
                ui.Text(detail, id: 6)
                    .Shrink()
                    .Ellipsis()
                    .FontSize(theme.FontSize - 1)
                    .TextColor(theme.MutedText);
            }

            if (!command.Shortcut.IsNone && theme.KeyCaps)
            {
                ui.ShortcutKeys(command.Shortcut, id: 5);
            }
            else if (!command.Shortcut.IsNone)
            {
                Span<char> keys = stackalloc char[32];
                using (ui.Row(id: 5, role: Role.Decoration).PadX(6).PadY(1).Radius(4).Border(1, theme.Border))
                {
                    ui.Text(keys[..command.Shortcut.Format(keys)], id: 1)
                        .FontSize(theme.FontSize - 2)
                        .TextColor(theme.MutedText);
                }
            }
        }
    }

    private static void PaletteName<TMsg>(Ui<TMsg> ui, string name, ReadOnlySpan<char> query, bool grow)
        where TMsg : struct
    {
        if (query.IsEmpty || name.Length > PaletteMarkedLength)
        {
            ui.Text(name, id: 2).Grow(grow).Ellipsis();
            return;
        }

        Span<bool> matched = stackalloc bool[name.Length];
        if (PaletteState.Score(name, query, matched) < 0 || matched.IndexOf(true) < 0)
        {
            ui.Text(name, id: 2).Grow(grow).Ellipsis();
            return;
        }

        using (ui.Paragraph(id: 3).Grow(grow).Ellipsis())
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

                ui.Span(text[start..end], id: run++).Bold(bold);
                start = end;
            }
        }
    }
}
