using System.Runtime.CompilerServices;
using CushtyUI.Imaging;
using CushtyUI.Text;

namespace CushtyUI;

public static partial class UiComponents
{
    private static readonly VectorPath CheckBoxTick =
        VectorPath.Parse("M1.6 6.7l3.2 3.2 5.8-7.6", 12).WithStroke(2.3f, LineCap.Round, LineJoin.Round);

    private static Element<TMsg> Knob<TMsg>(Ui<TMsg> ui, Element<TMsg> knob) where TMsg : struct =>
        ui.Theme.KnobShadow.A > 0 ? knob.Shadow(0, 1, 2.5f, ui.Theme.KnobShadow) : knob;

    private static ColorF Or(ColorF? given, ColorF fallback) =>
        given is { } colour && colour != default ? colour : fallback;

    // Applies ButtonKind fill, hover/pressed states, and border in one place, returning the foreground colour.
    private static ColorF ApplyButtonLook<TMsg>(Element<TMsg> button, Theme theme, ButtonKind kind)
        where TMsg : struct
    {
        if (kind == ButtonKind.Link)
        {
            button.HoverFill(theme.Hover).PressedFill(theme.Pressed);
            return theme.AccentText;
        }

        if (kind == ButtonKind.Ghost)
        {
            button.HoverFill(theme.Hover).PressedFill(theme.Pressed);
            return theme.Text;
        }

        ColorF fill = kind switch
        {
            ButtonKind.Primary => theme.AccentFill,
            ButtonKind.Destructive => theme.ErrorFill,
            _ => theme.RaisedSurface,
        };
        button.Fill(fill)
            .HoverFill(ColorF.Over(fill, theme.Hover))
            .PressedFill(ColorF.Over(fill, theme.Pressed));
        if (kind == ButtonKind.Standard)
        {
            button.Border(1, theme.Border);
            return theme.Text;
        }

        return theme.OnAccent;
    }

    /// <summary>
    /// A button saying <paramref name="text"/> that runs <paramref name="click"/> on a click, Enter or Space.
    /// <paramref name="kind"/> is how much it stands out: <c>Primary</c> for the one main action, <c>Destructive</c>
    /// for one that can't be undone, <c>Ghost</c> or <c>Link</c> for a quiet one. It keeps its content's width in a
    /// column: <c>FillWidth()</c> widens it. <c>Disabled()</c> after it turns it off.
    /// </summary>
    private static Element<TMsg> ButtonCore<TMsg>(
        Ui<TMsg> ui,
        TMsg click,
        ReadOnlySpan<char> text,
        ButtonKind kind = ButtonKind.Standard,
        [CallerFilePath] string callerFile = "",
        [CallerLineNumber] int callerLine = 0,
        [CallerMemberName] string callerMember = "") where TMsg : struct
    {
        Theme theme = ui.Theme;
        (float padX, float padY) = kind switch
        {
            ButtonKind.Link => (6f, 4f),
            ButtonKind.Ghost => (8f, 6f),
            _ => (14f, 7f),
        };
        Element<TMsg> button = ui.Text(
                text, callerFile: callerFile, callerLine: callerLine, callerMember: callerMember)
            .NaturalWidth()
            .PadX(padX).PadY(padY)
            .Radius(theme.Radius)
            .TextAlign(TextAlign.Center)
            .OnClick(click)
            .Role(Role.Button);
        ColorF look = ApplyButtonLook(button, theme, kind);
        return button.TextColor(look);
    }

    /// <summary>
    /// A button with an icon, and a text after it or none. An icon alone needs a name for screen readers,
    /// <c>label:</c>, and a <c>Tooltip</c> helps everyone else. It runs <paramref name="click"/> on a click, Enter or
    /// Space.
    /// </summary>
    private static Element<TMsg> ButtonCore<TMsg>(
        Ui<TMsg> ui,
        TMsg click,
        VectorPath icon,
        ReadOnlySpan<char> text = default,
        ButtonKind kind = ButtonKind.Standard,
        [CallerFilePath] string callerFile = "",
        [CallerLineNumber] int callerLine = 0,
        [CallerMemberName] string callerMember = "") where TMsg : struct
    {
        ArgumentNullException.ThrowIfNull(icon);
        Theme theme = ui.Theme;
        bool bare = text.IsEmpty;
        (float padX, float padY) = kind switch
        {
            ButtonKind.Link => (bare ? 4f : 6f, 4f),
            ButtonKind.Ghost => (bare ? 6f : 8f, 6f),
            _ => (bare ? 7f : 10f, 7f),
        };
        Element<TMsg> button = ui.Box(callerFile: callerFile, callerLine: callerLine, callerMember: callerMember)
            .Direction(Axis.Row)
            .Gap(6)
            .Justify(Justify.Center).AlignItems(Align.Center)
            .NaturalWidth()
            .PadX(padX).PadY(padY)
            .Radius(theme.Radius)
            .OnClick(click)
            .Role(Role.Button);
        ColorF look = ApplyButtonLook(button, theme, kind);

        using (ui.Open(button))
        {
            Element<TMsg> mark = ui.Icon(icon).Size(16, 16).TextColor(look).Role(Role.Decoration);
            button.ForwardIconTo(mark);
            if (!bare)
            {
                Element<TMsg> words = ui.Text(text).TextColor(look);
                button.ForwardTextTo(words);
            }
        }

        return button;
    }

    /// <summary>
    /// A checkbox and its label, for a choice that takes effect when a form is saved, or one of several. It shows
    /// <paramref name="isChecked"/> and changes nothing itself: <paramref name="toggle"/> runs on a click or Space, and
    /// the app flips the value.
    /// </summary>
    private static Element<TMsg> CheckboxCore<TMsg>(
        Ui<TMsg> ui,
        bool isChecked,
        TMsg toggle,
        ReadOnlySpan<char> label = default,
        [CallerFilePath] string callerFile = "",
        [CallerLineNumber] int callerLine = 0,
        [CallerMemberName] string callerMember = "") where TMsg : struct
    {
        Theme theme = ui.Theme;
        Element<TMsg> row = ui.Box(callerFile: callerFile, callerLine: callerLine, callerMember: callerMember)
            .Direction(Axis.Row)
            .Gap(8)
            .AlignItems(Align.FirstLine)
            .PadX(4).PadY(3)
            .Radius(6)
            .HoverFill(theme.Hover)
            .OnClick(toggle)
            .Role(Role.Checkbox, isChecked);
        using (ui.Open(row))
        {
            using (ui.Column().Size(18, 18).Radius(5).Animate(theme.Spring)
                .Fill(isChecked ? theme.Accent : theme.Field)
                .Border(isChecked ? 0 : 1.5f, isChecked ? theme.Accent : theme.FieldBorder)
                .Justify(Justify.Center).AlignItems(Align.Center))
            {
                ui.Icon(CheckBoxTick).Size(14, 14).TextColor(isChecked ? theme.OnAccent : ColorF.Transparent)
                    .Role(Role.Decoration);
            }

            if (!label.IsEmpty)
            {
                Label(ui, row, label);
            }
        }

        return row;
    }

    // A choice's label: it wraps and gives way in a narrow row, as a statement read whole to know what is ticked, its
    // first line beside the mark (the row aligns on first lines). Text settings on the control (Wrap(false),
    // Ellipsis(), a colour) reach it.
    private static void Label<TMsg>(Ui<TMsg> ui, Element<TMsg> control, ReadOnlySpan<char> label) where TMsg : struct
    {
        Element<TMsg> words = ui.Text(label).Wrap().Shrink();
        control.ForwardTextTo(words);
    }

    /// <summary>
    /// Holds the <c>Radio</c>s that answer one question, in its <c>using</c>: Tab reaches the group once and the arrow
    /// keys choose within it. Name it with <c>label:</c> or <c>LabelledBy</c>.
    /// </summary>
    private static Element<TMsg> RadioGroupCore<TMsg>(
        Ui<TMsg> ui,
        [CallerFilePath] string callerFile = "",
        [CallerLineNumber] int callerLine = 0,
        [CallerMemberName] string callerMember = "") where TMsg : struct
    {
        return ui.Box(callerFile: callerFile, callerLine: callerLine, callerMember: callerMember)
            .Direction(Axis.Column)
            .Gap(2)
            .Role(Role.RadioGroup)
            .RovingFocus(Roving.Radio);
    }

    /// <summary>
    /// One choice of several, in a <c>RadioGroup</c>. It shows <paramref name="selected"/> and runs
    /// <paramref name="select"/> when it's chosen, by a click or the arrow keys.
    /// </summary>
    private static Element<TMsg> RadioCore<TMsg>(
        Ui<TMsg> ui,
        bool selected,
        TMsg select,
        ReadOnlySpan<char> label = default,
        [CallerFilePath] string callerFile = "",
        [CallerLineNumber] int callerLine = 0,
        [CallerMemberName] string callerMember = "") where TMsg : struct
    {
        Theme theme = ui.Theme;
        Element<TMsg> row = ui.Box(callerFile: callerFile, callerLine: callerLine, callerMember: callerMember)
            .Direction(Axis.Row)
            .Gap(8)
            .AlignItems(Align.FirstLine)
            .PadX(4).PadY(3)
            .Radius(theme.Radius)
            .HoverFill(theme.Hover)
            .OnClick(select)
            .Role(Role.RadioButton, selected);
        using (ui.Open(row))
        {
            using (ui.Column().Size(18, 18).Radius(9).Animate(theme.Spring)
                .Fill(selected ? theme.Accent : theme.Field)
                .Border(selected ? 0 : 1.5f, selected ? theme.Accent : theme.FieldBorder)
                .Justify(Justify.Center).AlignItems(Align.Center))
            {
                ui.Box().Size(8, 8).Radius(4).Fill(theme.OnAccent).Scale(selected ? 1 : 0).Animate(theme.Spring)
                    .Role(Role.Decoration);
            }

            if (!label.IsEmpty)
            {
                Label(ui, row, label);
            }
        }

        return row;
    }

    /// <summary>
    /// A switch and its label, for a setting that takes effect at once. It shows <paramref name="on"/> and changes
    /// nothing itself: <paramref name="toggle"/> runs on a click or Space, and the app flips the value.
    /// <paramref name="style"/> changes its size and colours.
    /// </summary>
    private static Element<TMsg> SwitchCore<TMsg>(
        Ui<TMsg> ui,
        bool on,
        TMsg toggle,
        ReadOnlySpan<char> label = default,
        SwitchStyle? style = null,
        [CallerFilePath] string callerFile = "",
        [CallerLineNumber] int callerLine = 0,
        [CallerMemberName] string callerMember = "") where TMsg : struct
    {
        Theme theme = ui.Theme;
        float width = style?.Width ?? 36;
        float height = style?.Height ?? 20;
        float knob = style?.Knob ?? 16;
        float inset = style?.Inset ?? 2;
        ColorF track = on ? Or(style?.On, theme.Accent) : Or(style?.Off, theme.Track);
        ColorF knobFill = on ? Or(style?.KnobOn, theme.Knob) : Or(style?.KnobOff, theme.Knob);
        ColorF hover = style is null ? theme.Hover : style.HoverFill;
        float padX = MathF.Max(style is null ? 4 : 0, (24 - width) / 2);
        float padY = MathF.Max(style is null ? 3 : 0, (24 - height) / 2);
        Element<TMsg> row = ui.Box(callerFile: callerFile, callerLine: callerLine, callerMember: callerMember)
            .Direction(Axis.Row)
            .Gap(8)
            .AlignItems(Align.FirstLine)
            .PadX(padX).PadY(padY)
            .Radius(6)
            .HoverFill(hover)
            .OnClick(toggle)
            .Role(Role.Switch, on);
        using (ui.Open(row))
        {
            float knobX = on ? width - inset - knob : inset;
            float knobY = (height - knob) / 2;
            using (ui.Column().Size(width, height).Radius(height / 2).Fill(track).Animate(theme.Spring))
            {
                Knob(ui, ui.Box().Absolute(knobX, knobY).Size(knob, knob).Radius(knob / 2).Fill(knobFill)
                    .Animate(theme.Spring));
            }

            if (!label.IsEmpty)
            {
                Label(ui, row, label);
            }
        }

        return row;
    }

    /// <summary>
    /// A list the user picks one row of, its rows <see cref="ListItemCore{TMsg}"/>: one Tab stop, Up and Down moving
    /// the selection. Given no height it fits its rows; given one they don't fit, it scrolls.
    /// </summary>
    private static Element<TMsg> ListBoxCore<TMsg>(
        Ui<TMsg> ui,
        [CallerFilePath] string callerFile = "",
        [CallerLineNumber] int callerLine = 0,
        [CallerMemberName] string callerMember = "") where TMsg : struct
    {
        return ui.Box(callerFile: callerFile, callerLine: callerLine, callerMember: callerMember)
            .Direction(Axis.Column)
            .Gap(2)
            .Scroll().Shrink()
            .Role(Role.ListBox)
            .RovingFocus(Roving.Options);
    }

    /// <summary>
    /// A row of a <c>ListBox</c>, holding what goes in its <c>using</c>. It shows <paramref name="selected"/> and runs
    /// <paramref name="select"/> when it's chosen. Rows that come, go or move need an <c>id:</c>.
    /// </summary>
    private static Element<TMsg> ListItemCore<TMsg>(
        Ui<TMsg> ui,
        bool selected,
        TMsg select,
        [CallerFilePath] string callerFile = "",
        [CallerLineNumber] int callerLine = 0,
        [CallerMemberName] string callerMember = "") where TMsg : struct
    {
        Theme theme = ui.Theme;
        return ui.Box(callerFile: callerFile, callerLine: callerLine, callerMember: callerMember)
            .Direction(Axis.Row)
            .Gap(8)
            .AlignItems(Align.Center)
            .PadX(8).PadY(6)
            .Radius(theme.Radius)
            .Fill(selected ? theme.Selection : ColorF.Transparent)
            .HoverFill(selected ? theme.Selection : theme.Hover)
            .OnClick(select)
            .Role(Role.Option, selected)
            .PreserveSelectionFill(selected);
    }

    /// <summary>
    /// What the chosen tab shows, a column under the <c>Tabs</c>: a screen reader finds it from its tab.
    /// </summary>
    private static Element<TMsg> TabPanelCore<TMsg>(
        Ui<TMsg> ui,
        [CallerFilePath] string callerFile = "",
        [CallerLineNumber] int callerLine = 0,
        [CallerMemberName] string callerMember = "") where TMsg : struct
    {
        return ui.Box(callerFile: callerFile, callerLine: callerLine, callerMember: callerMember)
            .Direction(Axis.Column)
            .Role(Role.TabPanel);
    }

    /// <summary>
    /// A dialog's heading, first in its <c>using</c>. It also names the dialog for a screen reader.
    /// </summary>
    private static Element<TMsg> DialogTitleCore<TMsg>(
        Ui<TMsg> ui,
        ReadOnlySpan<char> title,
        [CallerFilePath] string callerFile = "",
        [CallerLineNumber] int callerLine = 0,
        [CallerMemberName] string callerMember = "") where TMsg : struct
    {
        return ui.Text(title, id: Ui<TMsg>.DialogTitleKey,
                callerFile: callerFile, callerLine: callerLine, callerMember: callerMember)
            .FontSize(ui.Theme.FontSize + 3)
            .Bold()
            .Wrap();
    }

    /// <summary>
    /// A dialog that tells the person something, with an OK button. Describe it while it should show: it has no
    /// <c>using</c>, and <paramref name="ok"/> runs on OK, Enter or Escape, for the app to stop describing it.
    /// </summary>
    private static Element<TMsg> MessageBoxCore<TMsg>(
        Ui<TMsg> ui,
        ReadOnlySpan<char> title,
        ReadOnlySpan<char> text,
        TMsg ok,
        [CallerFilePath] string callerFile = "",
        [CallerLineNumber] int callerLine = 0,
        [CallerMemberName] string callerMember = "") where TMsg : struct
    {
        Container<TMsg> dialog = ui.Dialog(callerFile: callerFile, callerLine: callerLine, callerMember: callerMember)
            .OnDismiss(ok)
            .Role(Role.Alert)
            .LabelledBy(Ui<TMsg>.DialogTitleKey)
            .DescribedBy(Ui<TMsg>.DialogTextKey);
        using (dialog)
        {
            ui.DialogTitle(title);
            ui.Text(text, id: Ui<TMsg>.DialogTextKey).Wrap().TextColor(ui.Theme.MutedText);
            using (ui.Row(id: "cushtyui.dialog.buttons").Gap(8).Justify(Justify.End))
            {
                ui.Button(CushtyWords.Ok, ok, ButtonKind.Primary, id: 1).Default().MinWidth(80);
            }
        }

        return dialog;
    }

    /// <summary>
    /// A dialog that asks before doing something, with a button to do it, saying <paramref name="confirmLabel"/>, and
    /// a Cancel button. Describe it while it should show: it has no <c>using</c>. <paramref name="cancel"/> runs on
    /// Cancel or Escape. <see cref="ButtonKind.Destructive"/> as <paramref name="kind"/> is for what can't be undone:
    /// Enter then cancels.
    /// </summary>
    private static Element<TMsg> ConfirmCore<TMsg>(
        Ui<TMsg> ui,
        ReadOnlySpan<char> title,
        ReadOnlySpan<char> text,
        ReadOnlySpan<char> confirmLabel,
        TMsg confirm,
        TMsg cancel,
        ButtonKind kind = ButtonKind.Primary,
        [CallerFilePath] string callerFile = "",
        [CallerLineNumber] int callerLine = 0,
        [CallerMemberName] string callerMember = "") where TMsg : struct
    {
        Container<TMsg> dialog = ui.Dialog(callerFile: callerFile, callerLine: callerLine, callerMember: callerMember)
            .OnDismiss(cancel)
            .Role(Role.Alert)
            .LabelledBy(Ui<TMsg>.DialogTitleKey)
            .DescribedBy(Ui<TMsg>.DialogTextKey);
        bool destructive = kind == ButtonKind.Destructive;
        using (dialog)
        {
            ui.DialogTitle(title);
            ui.Text(text, id: Ui<TMsg>.DialogTextKey).Wrap().TextColor(ui.Theme.MutedText);
            using (ui.Row(id: "cushtyui.dialog.buttons").Gap(8).Justify(Justify.End))
            {
                ui.Button(CushtyWords.Cancel, cancel, id: 1).Default(destructive).MinWidth(80);
                ui.Button(confirmLabel, confirm, kind, id: 2).Default(!destructive).MinWidth(80);
            }
        }

        return dialog;
    }
}
