using System.Runtime.CompilerServices;
using GpuCs.Imaging;
using GpuCs.Text;

namespace GpuCs.UI;

// An editable combo box and chips: a text that keeps the focus while a list of the app's suggestions opens below it.
// The tree runs the keys (the list's, Enter, Escape, a chip field's Backspace, comma and arrows) itself.
public sealed partial class Ui<TMsg>
{
    /// <summary>Most suggestions a combo box's list shows before it scrolls.</summary>
    public const int ComboVisibleRows = 8;

    private const float ComboRowHeight = 28;
    private static readonly VectorPath CloseIcon =
        VectorPath.Parse("M7 7l10 10M17 7l-10 10").WithStroke(2, LineCap.Round, LineJoin.Round);

    /// <summary>
    /// An editable combo box: a text field with suggestions below it, which the app filters for the text. Typing sets
    /// <see cref="ComboState.Event"/> to <see cref="ComboEvent.Edited"/>, delivers <paramref name="changed"/> and opens
    /// the list; Down and Up (or Alt+Down) move through it while the text keeps the focus, and Enter or a click takes a
    /// suggestion (<see cref="ComboEvent.Picked"/>). Escape closes the list; with it closed, Escape clears the text.
    /// Enter on other text, or focus leaving, accepts it (<see cref="ComboEvent.Committed"/>) unless
    /// <see cref="ComboState.MustMatch"/>, which puts the last value back. The part of each suggestion that matches the
    /// text is bold; the list is virtualised. <paramref name="suggestions"/> is the app's list (kept, not copied).
    /// <paramref name="descriptions"/>, one for each suggestion, are shown muted beside them and read after them, as
    /// a datalist's labels are: 4480m with "4480 MB (DVD)"; what's put in the field is the suggestion.
    /// Give it a width; <c>Label</c> names it.
    /// </summary>
    private Element<TMsg> ComboBoxCore(
        ComboState state, IReadOnlyList<string> suggestions, TMsg changed, string? placeholder = null,
        IReadOnlyList<string>? descriptions = null, [CallerFilePath] string callerFile = "",
        [CallerLineNumber] int callerLine = 0, [CallerMemberName] string callerMember = "")
    {
        Source(callerFile, callerLine, callerMember);
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(suggestions);
        Element<TMsg> box = FieldBox(ControlPart.Combo);
        ref ElementDesc<TMsg> desc = ref Items[box.Index];
        desc.Role = Role.ComboBox;
        desc.Control = state;
        using (box.Begin())
        {
            FieldText(state.Editor, placeholder, false, state, changed).Id(1);
            using (BoxCore().Id(2).Width(28).Center().Role(Role.Decoration).Begin())
            {
                Icon(ChevronDownIcon).Size(16, 16).TextColor(Theme.MutedText);
            }

            ComboList(state, suggestions, changed, descriptions);
        }

        return box;
    }

    /// <summary>
    /// A chip: a label in a rounded pill, with a remove button when <paramref name="remove"/> is given (it delivers
    /// that message). Read as a list item, its button as "Remove" and the label ("Remove dessert").
    /// </summary>
    private Element<TMsg> ChipCore(
        string label, TMsg remove, [CallerFilePath] string callerFile = "", [CallerLineNumber] int callerLine = 0,
        [CallerMemberName] string callerMember = "")
    {
        Source(callerFile, callerLine, callerMember);
        return Chip(label, remove, hasRemove: true, selected: false, null);
    }

    /// <inheritdoc cref="Chip(string, TMsg)"/>
    private Element<TMsg> ChipCore(
        string label, [CallerFilePath] string callerFile = "", [CallerLineNumber] int callerLine = 0,
        [CallerMemberName] string callerMember = "")
    {
        Source(callerFile, callerLine, callerMember);
        return Chip(label, default, hasRemove: false, selected: false, null);
    }

    private Element<TMsg> Chip(string label, TMsg remove, bool hasRemove, bool selected, ComboState? state)
    {
        Element<TMsg> chip = RowCore().Height(24).Padding(new Edges(10, 0, hasRemove ? 2 : 10, 0)).Gap(2)
            .AlignItems(Align.Center).Radius(12).Fill(selected ? Theme.Selection : Theme.Track)
            .Border(1, selected ? Theme.Accent : ColorF.Transparent).Role(Role.ListItem).Label(label);
        ref ElementDesc<TMsg> desc = ref Items[chip.Index];
        desc.Part = ControlPart.Chip;
        desc.Control = state;
        using (chip.Begin())
        {
            Text(label).Id(1).FontSize(Theme.FontSize - 1);
            if (hasRemove)
            {
                Element<TMsg> button = BoxCore().Id(2).Size(20, 20).Center().Radius(10)
                    .HoverFill(Theme.Hover).PressedFill(Theme.Pressed)
                    .OnClick(remove).Role(Role.Button); // each its own: click "Remove dessert"
                if (state is ChipState chips)
                {
                    button.Label(chips.RemoveName(label));
                }
                else
                {
                    button.Label(Format($"Remove {label}"));
                }

                ref ElementDesc<TMsg> buttonDesc = ref Items[button.Index];
                buttonDesc.Part = ControlPart.ChipRemove;
                buttonDesc.Control = state;
                using (button.Begin())
                {
                    Icon(CloseIcon).Size(12, 12).TextColor(Theme.MutedText);
                }
            }
        }

        return chip;
    }

    /// <summary>
    /// A chip field: the chips of <see cref="ChipState.Chips"/> followed by a text for the next one, with suggestions
    /// below it as a <see cref="ComboBox"/> has. Enter, a comma or taking a suggestion makes the text a chip
    /// (<see cref="ComboEvent.ChipAdded"/>); Backspace in an empty text selects the last chip and again removes it
    /// (<see cref="ComboEvent.ChipRemoved"/>), as does a chip's remove button; Left and Right move between the chips
    /// and back to the text, which keeps the focus. Every change delivers <paramref name="changed"/>; typing sets
    /// <see cref="ComboEvent.Edited"/>. A chip already there (ignoring case) isn't added again: the text stays and the
    /// event is
    /// <see cref="ComboEvent.ChipRefused"/>, with <see cref="ChipState.Refused"/> to say so
    /// (<see cref="ChipState.AllowDuplicates"/>
    /// allows them). Each chip reads as a list item with a "Remove ..." button naming it, before the text. Give it a
    /// width;
    /// <c>Label</c> names it. The chips and the text wrap onto more lines as the box fills.
    /// </summary>
    private Element<TMsg> ChipFieldCore(
        ChipState state, IReadOnlyList<string> suggestions, TMsg changed, string? placeholder = null,
        [CallerFilePath] string callerFile = "", [CallerLineNumber] int callerLine = 0,
        [CallerMemberName] string callerMember = "")
    {
        Source(callerFile, callerLine, callerMember);
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(suggestions);
        // The chips and the text flow onto more lines as they fill the box; the text takes the rest of its line.
        Element<TMsg> box = FieldBox(ControlPart.ChipField).Padding(3).Gap(4, 3).AlignItems(Align.Center).WrapItems();
        ref ElementDesc<TMsg> desc = ref Items[box.Index];
        desc.Role = Role.ComboBox;
        desc.Control = state;
        using (box.Begin())
        {
            for (int i = 0; i < state.Chips.Count; i++)
            {
                Element<TMsg> chip = Chip(state.Chips[i], changed, hasRemove: true, i == state.SelectedChip, state)
                    .Id(i);
                Items[chip.Index].OptionIndex = i;
            }

            FieldText(state.Editor, state.Chips.Count == 0 ? placeholder : null, false, state, changed).Id(ChipTextKey)
                .Padding(5, 2).MinWidth(60); // no deeper than a chip: one line is as tall as other fields
            ComboList(state, suggestions, changed);
        }

        return box;
    }

    private const string ChipTextKey = "gpu-cs.chips.text", ComboListKey = "gpu-cs.combo.list";

    // The open list of suggestions under a combo box or chip field.
    private void ComboList(
        ComboState state, IReadOnlyList<string> suggestions, TMsg changed,
        IReadOnlyList<string>? descriptions = null)
    {
        state.Suggestions = suggestions;
        state.Count = suggestions.Count;
        if (state.Active >= state.Count)
        {
            state.Active = state.Count - 1;
        }

        if (!state.IsOpen || state.Count == 0)
        {
            return;
        }

        int shown = Math.Min(state.Count, ComboVisibleRows);
        Element<TMsg> popup = PopupCore().Id(ComboListKey).Padding(0);
        ref ElementDesc<TMsg> popupDesc = ref Items[popup.Index];
        popupDesc.Part = ControlPart.ComboList;
        popupDesc.Control = state;
        popupDesc.Role = Role.ListBox;
        using (popup.Begin())
        {
            Element<TMsg> list = ColumnCore().Id(1).FillWidth().Height((shown * ComboRowHeight) + 8).Padding(4)
                .Virtualize(state.Count, ComboRowHeight).Scrollbars();
            // found by its state: its path isn't known yet (the caller keys the box after this)
            Items[list.Index].Control = state;
            using ChildScope<TMsg> rows = list.Begin();
            ReadOnlySpan<char> typed = state.Editor.Text.Trim();
            for (int i = rows.First; i < rows.End; i++)
            {
                string? description = descriptions != null && i < descriptions.Count ? descriptions[i] : null;
                ComboRow(state, suggestions[i], description, typed, i, changed);
            }
        }
    }

    private void ComboRow(
        ComboState state, string suggestion, string? description, ReadOnlySpan<char> typed, int index, TMsg changed)
    {
        bool active = index == state.Active;
        Element<TMsg> row = RowCore().Id(index).Height(ComboRowHeight).Padding(8, 0).Gap(12).AlignItems(Align.Center)
            .Radius(MathF.Max(0, Theme.Radius - 2)).Fill(active ? Theme.Selection : ColorF.Transparent)
            .HoverFill(active ? Theme.Selection : Theme.Hover).OnClick(changed).Role(Role.Option, active)
            .Label(suggestion);
        ref ElementDesc<TMsg> desc = ref Items[row.Index];
        desc.Part = ControlPart.ComboOption;
        desc.Control = state;
        desc.OptionIndex = index;
        if (!string.IsNullOrEmpty(description))
        {
            desc.Description = description;
        }

        using (row.Begin())
        {
            int at = typed.IsEmpty ? -1 : suggestion.AsSpan().IndexOf(typed, StringComparison.OrdinalIgnoreCase);
            if (at < 0)
            {
                Text(suggestion).Id(1).Grow().Ellipsis();
            }
            else
            {
                using (ParagraphCore().Id(2).Grow().Ellipsis().Begin())
                {
                    ReadOnlySpan<char> shown = suggestion;
                    if (at > 0)
                    {
                        Span(shown[..at]).Id(1);
                    }

                    Span(shown.Slice(at, typed.Length)).Id(2).Bold();
                    if (at + typed.Length < shown.Length)
                    {
                        Span(shown[(at + typed.Length)..]).Id(3);
                    }
                }
            }

            if (!string.IsNullOrEmpty(description))
            {
                Text(description).Id(3).Shrink().Ellipsis().FontSize(Theme.FontSize - 1).TextColor(Theme.MutedText)
                    .Role(Role.Decoration);
            }
        }
    }
}
