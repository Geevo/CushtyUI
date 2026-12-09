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
    private const string PaletteSearchKey = "gpu-cs.palette.search";
    private const string PaletteListKey = "gpu-cs.palette.list";
    private const int PaletteMarkedLength = 256;

    // Shared field-box & inner-text builders used by combo, chips, palette and form fields.
    private static Element<TMsg> FieldBox<TMsg>(
        Ui<TMsg> ui,
        ControlPart part,
        string callerFile = "",
        int callerLine = 0,
        string callerMember = "") where TMsg : struct
    {
        Theme theme = ui.Theme;
        return ui.Box(callerFile: callerFile, callerLine: callerLine, callerMember: callerMember)
            .Direction(Axis.Row)
            .MinHeight(30)
            .AlignItems(Align.Stretch)
            .Radius(theme.Radius)
            .Fill(theme.Field)
            .Border(1, theme.FieldBorder)
            .Clip()
            .Part(part);
    }

    private static Element<TMsg> FieldText<TMsg>(
        Ui<TMsg> ui,
        TextEditor editor,
        string? placeholder,
        bool masked,
        object? control,
        TMsg changed) where TMsg : struct =>
        ui.TextField(editor, placeholder)
            .Masked(masked)
            .Grow()
            .Fill(ColorF.Transparent)
            .Border(0, ColorF.Transparent)
            .Radius(0)
            .Part(ControlPart.FieldText, control)
            .ClickMessage(changed);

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
            .Padding(10, 4)
            .Gap(8)
            .AlignItems(Align.Center)
            .Radius(theme.Radius)
            .Fill(theme.Field)
            .Border(1, theme.FieldBorder)
            .OnClick(changed)
            .SelectRole(SelectPart.Button, state);
        using (button.Begin())
        {
            ui.Text((uint)selected < (uint)options.Length ? options[selected].Label : "", id: 1).Grow().Ellipsis();
            ui.Icon(ChevronDownIcon, id: 2).Size(16, 16).TextColor(theme.MutedText).Role(Role.Decoration);
            if (state.IsOpen)
            {
                using (ui.Popup(id: 3, role: Role.ListBox)
                    .Padding(0)
                    .OnDismiss(default)
                    .SelectRole(SelectPart.List, state))
                using (ui.Column(id: 1).Padding(4).Gap(1).MaxHeight(280).Scroll().Scrollbars())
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
            .Padding(8, 5)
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

        using (row.Begin())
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
        Element<TMsg> box = FieldBox(ui, ControlPart.Combo, callerFile, callerLine, callerMember)
            .Role(Role.ComboBox)
            .Control(state);
        using (box.Begin())
        {
            FieldText(ui, state.Editor, placeholder, false, state, changed).Id(1);
            using (ui.Box(id: 2).Width(28).Center().Role(Role.Decoration).Begin())
            {
                ui.Icon(ChevronDownIcon).Size(16, 16).TextColor(ui.Theme.MutedText);
            }

            ComboList(ui, state, suggestions, changed, descriptions);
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
        BuildChip(ui, label, remove, hasRemove: true, selected: false, null, callerFile, callerLine, callerMember);

    /// <summary>A chip: a label in a rounded pill without a remove button.</summary>
    private static Element<TMsg> ChipCore<TMsg>(
        Ui<TMsg> ui,
        string label,
        [CallerFilePath] string callerFile = "",
        [CallerLineNumber] int callerLine = 0,
        [CallerMemberName] string callerMember = "") where TMsg : struct =>
        BuildChip(ui, label, default, hasRemove: false, selected: false, null, callerFile, callerLine, callerMember);

    private static Element<TMsg> BuildChip<TMsg>(
        Ui<TMsg> ui,
        string label,
        TMsg remove,
        bool hasRemove,
        bool selected,
        ComboState? state,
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
            .Padding(new Edges(10, 0, hasRemove ? 2 : 10, 0))
            .Gap(2)
            .AlignItems(Align.Center)
            .Radius(12)
            .Fill(selected ? theme.Selection : theme.Track)
            .Border(1, selected ? theme.Accent : ColorF.Transparent)
            .Part(ControlPart.Chip, state);
        using (chip.Begin())
        {
            ui.Text(label, id: 1).FontSize(theme.FontSize - 1);
            if (hasRemove)
            {
                Element<TMsg> button = ui.Box(id: 2, role: Role.Button)
                    .Size(20, 20)
                    .Center()
                    .Radius(10)
                    .HoverFill(theme.Hover)
                    .PressedFill(theme.Pressed)
                    .OnClick(remove)
                    .Part(ControlPart.ChipRemove, state);
                if (state is ChipState chips)
                {
                    button.Label(chips.RemoveButtonLabel(label));
                }
                else
                {
                    button.Label(ui.Format($"Remove {label}"));
                }

                using (button.Begin())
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
        Element<TMsg> box = FieldBox(ui, ControlPart.ChipField, callerFile, callerLine, callerMember)
            .Padding(3)
            .Gap(4, 3)
            .AlignItems(Align.Center)
            .WrapItems()
            .Role(Role.ComboBox)
            .Control(state);
        using (box.Begin())
        {
            for (int i = 0; i < state.Chips.Count; i++)
            {
                BuildChip(ui, state.Chips[i], changed, hasRemove: true, i == state.SelectedChip, state)
                    .Id(i)
                    .Part(ControlPart.Chip, state, i);
            }

            FieldText(ui, state.Editor, state.Chips.Count == 0 ? placeholder : null, false, state, changed)
                .Id(ChipTextKey)
                .Padding(5, 2)
                .MinWidth(60);
            ComboList(ui, state, suggestions, changed);
        }

        return box;
    }

    private static void ComboList<TMsg>(
        Ui<TMsg> ui,
        ComboState state,
        IReadOnlyList<string> suggestions,
        TMsg changed,
        IReadOnlyList<string>? descriptions = null) where TMsg : struct
    {
        state.BindSuggestions(suggestions);
        if (!state.IsOpen || suggestions.Count == 0)
        {
            return;
        }

        int shown = Math.Min(suggestions.Count, Ui<TMsg>.ComboVisibleRows);
        using (ui.Popup(id: ComboListKey, role: Role.ListBox)
            .Padding(0)
            .Part(ControlPart.ComboList, state))
        {
            Element<TMsg> list = ui.Column(id: 1)
                .FillWidth()
                .Height((shown * ComboRowHeight) + 8)
                .Padding(4)
                .Virtualize(suggestions.Count, ComboRowHeight)
                .Scrollbars()
                .Control(state);
            using (list)
            {
                VirtualWindow rows = list.RowsOnScreen;
                ReadOnlySpan<char> typed = state.Editor.Text.Trim();
                for (int i = rows.First; i < rows.End; i++)
                {
                    string? description = descriptions != null && i < descriptions.Count ? descriptions[i] : null;
                    ComboRow(ui, state, suggestions[i], description, typed, i, changed);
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
        int index,
        TMsg changed) where TMsg : struct
    {
        Theme theme = ui.Theme;
        bool active = index == state.Active;
        Element<TMsg> row = ui.Box(id: index, label: suggestion)
            .Direction(Axis.Row)
            .Height(ComboRowHeight)
            .Padding(8, 0)
            .Gap(12)
            .AlignItems(Align.Center)
            .Radius(MathF.Max(0, theme.Radius - 2))
            .Fill(active ? theme.Selection : ColorF.Transparent)
            .HoverFill(active ? theme.Selection : theme.Hover)
            .OnClick(changed)
            .Role(Role.Option, active)
            .Part(ControlPart.ComboOption, state, index);
        if (!string.IsNullOrEmpty(description))
        {
            row.Description(description);
        }

        using (row.Begin())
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
        Element<TMsg> dialog = ui.Dialog(
                label: "Commands",
                callerFile: callerFile,
                callerLine: callerLine,
                callerMember: callerMember)
            .DialogTop(PaletteTop)
            .Width(PaletteWidth)
            .MaxWidth(PaletteWidth)
            .Padding(6)
            .Gap(4)
            .OnDismiss(close);
        using (dialog)
        {
            using (ui.Row(id: PaletteSearchKey, role: Role.ComboBox, label: "Search commands")
                .MinHeight(40)
                .Padding(10, 0)
                .Gap(8)
                .AlignItems(Align.Center)
                .Radius(MathF.Max(0, ui.Theme.Radius - 2))
                .Fill(ui.Theme.Field)
                .Part(ControlPart.Combo, combo))
            {
                ui.Icon(Icons.Search, id: 1).Size(16, 16).TextColor(ui.Theme.MutedText).Role(Role.Decoration);
                FieldText(ui, state.Query, placeholder ?? "Type a command", false, combo, default).Id(2);
            }

            PaletteList(ui, state, commands);
        }

        return dialog;
    }

    private static void PaletteList<TMsg>(
        Ui<TMsg> ui,
        PaletteState state,
        IReadOnlyList<PaletteCommand<TMsg>> commands) where TMsg : struct
    {
        ComboState combo = state.ComboState;
        ReadOnlySpan<int> shownCommands = state.ShownCommands;
        using (ui.Column(id: PaletteListKey, role: Role.ListBox, label: "Commands")
            .FillWidth()
            .Part(ControlPart.ComboList, combo))
        {
            if (shownCommands.IsEmpty)
            {
                ui.Text("No commands match", id: 2).Padding(10, 8).TextColor(ui.Theme.MutedText);
                return;
            }

            int shown = Math.Min(shownCommands.Length, Ui<TMsg>.PaletteVisibleRows);
            bool scrolls = shownCommands.Length > Ui<TMsg>.PaletteVisibleRows;
            Element<TMsg> list = ui.Column(id: 1)
                .FillWidth()
                .Height(shown * PaletteRowHeight)
                .Virtualize(shownCommands.Length, PaletteRowHeight)
                .Scrollbars(gutter: scrolls)
                .Control(combo);
            using (list)
            {
                VirtualWindow rows = list.RowsOnScreen;
                ReadOnlySpan<char> query = state.Query.Text.Trim();
                for (int i = rows.First; i < rows.End; i++)
                {
                    PaletteCommand<TMsg> found = commands[shownCommands[i]];
                    bool recent = query.IsEmpty && state.IsRecent(found.Name, found.Group);
                    PaletteRow(ui, state, found, query, i, recent);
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
        bool recent) where TMsg : struct
    {
        Theme theme = ui.Theme;
        bool active = index == state.Active;
        Element<TMsg> row = ui.Box(id: index, label: command.Name)
            .Direction(Axis.Row)
            .Height(PaletteRowHeight)
            .Padding(10, 0)
            .Gap(10)
            .AlignItems(Align.Center)
            .Radius(MathF.Max(0, theme.Radius - 2))
            .Fill(active ? theme.Selection : ColorF.Transparent)
            .HoverFill(active ? theme.Selection : theme.Hover)
            .OnClick(command.Run)
            .Role(Role.Option, active)
            .Part(ControlPart.ComboOption, state.ComboState, index);

        string? aside = recent ? "recently used" : command.Group;
        if (aside != null)
        {
            row.Description(aside);
        }

        using (row.Begin())
        {
            if (command.Icon is { } icon)
            {
                ui.Icon(icon, id: 1).Size(16, 16).TextColor(theme.MutedText).Role(Role.Decoration);
            }
            else if (state.HasAnyIcon)
            {
                ui.Box(id: 1).Size(16, 16).Role(Role.Decoration);
            }

            PaletteName(ui, command.Name, query);
            if (aside != null)
            {
                ui.Text(aside, id: 4)
                    .Shrink()
                    .Ellipsis()
                    .FontSize(theme.FontSize - 1)
                    .TextColor(theme.MutedText)
                    .Role(Role.Decoration);
            }

            if (!command.Shortcut.IsNone)
            {
                Span<char> keys = stackalloc char[32];
                using (ui.Row(id: 5, role: Role.Decoration).Padding(6, 1).Radius(4).Border(1, theme.Border))
                {
                    ui.Text(keys[..command.Shortcut.Format(keys)], id: 1)
                        .FontSize(theme.FontSize - 2)
                        .TextColor(theme.MutedText);
                }
            }
        }
    }

    private static void PaletteName<TMsg>(Ui<TMsg> ui, string name, ReadOnlySpan<char> query) where TMsg : struct
    {
        if (query.IsEmpty || name.Length > PaletteMarkedLength)
        {
            ui.Text(name, id: 2).Grow().Ellipsis();
            return;
        }

        Span<bool> matched = stackalloc bool[name.Length];
        if (PaletteState.Score(name, query, matched) < 0 || matched.IndexOf(true) < 0)
        {
            ui.Text(name, id: 2).Grow().Ellipsis();
            return;
        }

        using (ui.Paragraph(id: 3).Grow().Ellipsis())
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
