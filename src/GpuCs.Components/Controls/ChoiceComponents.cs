using System.Runtime.CompilerServices;
using GpuCs.Imaging;
using GpuCs.Text;

namespace GpuCs.UI;

public static partial class UiComponents
{
    private static readonly VectorPath CheckBoxTick =
        VectorPath.Parse("M1.6 6.7l3.2 3.2 5.8-7.6", 12).WithStroke(2.3f, LineCap.Round, LineJoin.Round);

    private static Element<TMsg> Knob<TMsg>(Ui<TMsg> ui, Element<TMsg> knob) where TMsg : struct =>
        ui.Theme.KnobShadow.A > 0 ? knob.Shadow(0, 1, 2.5f, ui.Theme.KnobShadow) : knob;

    private static ColorF Or(ColorF? given, ColorF fallback) =>
        given is { } colour && colour != default ? colour : fallback;

    private static Element<TMsg> ButtonCore<TMsg>(
        Ui<TMsg> ui,
        TMsg click,
        ReadOnlySpan<char> label,
        ButtonKind kind = ButtonKind.Standard,
        [CallerFilePath] string callerFile = "",
        [CallerLineNumber] int callerLine = 0,
        [CallerMemberName] string callerMember = "") where TMsg : struct
    {
        Theme theme = ui.Theme;
        Element<TMsg> button = ui.Text(
                label, callerFile: callerFile, callerLine: callerLine, callerMember: callerMember)
            .Padding(14, 7)
            .Radius(theme.Radius)
            .TextAlign(TextAlign.Center)
            .OnClick(click)
            .Role(Role.Button);
        if (kind == ButtonKind.Link)
        {
            return button.Padding(6, 4).TextColor(theme.AccentText).HoverFill(theme.Hover).PressedFill(theme.Pressed);
        }

        if (kind == ButtonKind.Ghost)
        {
            return button.Padding(8, 6).TextColor(theme.Text).HoverFill(theme.Hover).PressedFill(theme.Pressed);
        }

        ColorF fill = kind switch
        {
            ButtonKind.Primary => theme.AccentFill,
            ButtonKind.Destructive => theme.ErrorFill,
            _ => theme.RaisedSurface,
        };
        button.Fill(fill)
            .HoverFill(ColorF.Over(fill, theme.Hover))
            .PressedFill(ColorF.Over(fill, theme.Pressed))
            .TextColor(kind == ButtonKind.Standard ? theme.Text : theme.OnAccent);
        if (kind == ButtonKind.Standard)
        {
            button.Border(1, theme.Border);
        }

        return button;
    }

    private static Element<TMsg> ButtonCore<TMsg>(
        Ui<TMsg> ui,
        TMsg click,
        VectorPath icon,
        ReadOnlySpan<char> label = default,
        ButtonKind kind = ButtonKind.Standard,
        [CallerFilePath] string callerFile = "",
        [CallerLineNumber] int callerLine = 0,
        [CallerMemberName] string callerMember = "") where TMsg : struct
    {
        ArgumentNullException.ThrowIfNull(icon);
        Theme theme = ui.Theme;
        bool bare = label.IsEmpty;
        Element<TMsg> button = ui.Box(callerFile: callerFile, callerLine: callerLine, callerMember: callerMember)
            .Direction(Axis.Row)
            .Gap(6)
            .AlignItems(Align.Center)
            .Padding(bare ? 7 : 10, 7)
            .Radius(theme.Radius)
            .OnClick(click)
            .Role(Role.Button);
        ColorF text = theme.Text;
        if (kind == ButtonKind.Link)
        {
            button.Padding(bare ? 4 : 6, 4).HoverFill(theme.Hover).PressedFill(theme.Pressed);
            text = theme.AccentText;
        }
        else if (kind == ButtonKind.Ghost)
        {
            button.Padding(bare ? 6 : 8, 6).HoverFill(theme.Hover).PressedFill(theme.Pressed);
        }
        else
        {
            ColorF fill = kind switch
            {
                ButtonKind.Primary => theme.AccentFill,
                ButtonKind.Destructive => theme.ErrorFill,
                _ => theme.RaisedSurface,
            };
            button.Fill(fill).HoverFill(ColorF.Over(fill, theme.Hover)).PressedFill(ColorF.Over(fill, theme.Pressed));
            if (kind == ButtonKind.Standard)
            {
                button.Border(1, theme.Border);
            }
            else
            {
                text = theme.OnAccent;
            }
        }

        using (button.Begin())
        {
            Element<TMsg> mark = ui.Icon(icon).Size(16, 16).TextColor(text).Role(Role.Decoration);
            button.ForwardIconTo(mark);
            if (!bare)
            {
                Element<TMsg> words = ui.Text(label).TextColor(text);
                button.ForwardTextTo(words);
            }
        }

        return button;
    }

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
            .AlignItems(Align.Center)
            .Padding(4, 3)
            .Radius(6)
            .HoverFill(theme.Hover)
            .OnClick(toggle)
            .Role(Role.Checkbox, isChecked);
        using (row.Begin())
        {
            using (ui.Box().Size(18, 18).Radius(5).Animate(theme.Spring)
                .Fill(isChecked ? theme.Accent : theme.Field)
                .Border(isChecked ? 0 : 1.5f, isChecked ? theme.Accent : theme.FieldBorder)
                .Justify(Justify.Center).AlignItems(Align.Center).Begin())
            {
                ui.Icon(CheckBoxTick).Size(14, 14).TextColor(isChecked ? theme.OnAccent : ColorF.Transparent)
                    .Role(Role.Decoration);
            }

            if (!label.IsEmpty)
            {
                ui.Text(label);
            }
        }

        return row;
    }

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
            .AlignItems(Align.Center)
            .Padding(4, 3)
            .Radius(theme.Radius)
            .HoverFill(theme.Hover)
            .OnClick(select)
            .Role(Role.RadioButton, selected);
        using (row.Begin())
        {
            using (ui.Box().Size(18, 18).Radius(9).Animate(theme.Spring)
                .Fill(selected ? theme.Accent : theme.Field)
                .Border(selected ? 0 : 1.5f, selected ? theme.Accent : theme.FieldBorder)
                .Justify(Justify.Center).AlignItems(Align.Center).Begin())
            {
                ui.Box().Size(8, 8).Radius(4).Fill(theme.OnAccent).Scale(selected ? 1 : 0).Animate(theme.Spring)
                    .Role(Role.Decoration);
            }

            if (!label.IsEmpty)
            {
                ui.Text(label);
            }
        }

        return row;
    }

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
            .AlignItems(Align.Center)
            .Padding(padX, padY)
            .Radius(6)
            .HoverFill(hover)
            .OnClick(toggle)
            .Role(Role.Switch, on);
        using (row.Begin())
        {
            float knobX = on ? width - inset - knob : inset;
            float knobY = (height - knob) / 2;
            using (ui.Box().Size(width, height).Radius(height / 2).Fill(track).Animate(theme.Spring).Begin())
            {
                Knob(ui, ui.Box().Absolute(knobX, knobY).Size(knob, knob).Radius(knob / 2).Fill(knobFill)
                    .Animate(theme.Spring));
            }

            if (!label.IsEmpty)
            {
                ui.Text(label);
            }
        }

        return row;
    }

    private static Element<TMsg> ListBoxCore<TMsg>(
        Ui<TMsg> ui,
        [CallerFilePath] string callerFile = "",
        [CallerLineNumber] int callerLine = 0,
        [CallerMemberName] string callerMember = "") where TMsg : struct
    {
        return ui.Box(callerFile: callerFile, callerLine: callerLine, callerMember: callerMember)
            .Direction(Axis.Column)
            .Gap(2)
            .Role(Role.ListBox)
            .RovingFocus(Roving.Options);
    }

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
            .Padding(8, 6)
            .Radius(theme.Radius)
            .Fill(selected ? theme.Selection : ColorF.Transparent)
            .HoverFill(selected ? theme.Selection : theme.Hover)
            .OnClick(select)
            .Role(Role.Option, selected)
            .PreserveSelectionFill(selected);
    }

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

    private static Element<TMsg> MessageBoxCore<TMsg>(
        Ui<TMsg> ui,
        ReadOnlySpan<char> title,
        ReadOnlySpan<char> text,
        TMsg ok,
        [CallerFilePath] string callerFile = "",
        [CallerLineNumber] int callerLine = 0,
        [CallerMemberName] string callerMember = "") where TMsg : struct
    {
        Element<TMsg> dialog = ui.Dialog(callerFile: callerFile, callerLine: callerLine, callerMember: callerMember)
            .OnDismiss(ok)
            .Role(Role.Alert)
            .LabelledBy(Ui<TMsg>.DialogTitleKey)
            .DescribedBy(Ui<TMsg>.DialogTextKey);
        using (dialog)
        {
            ui.DialogTitle(title);
            ui.Text(text, id: Ui<TMsg>.DialogTextKey).Wrap().TextColor(ui.Theme.MutedText);
            using (ui.Row(id: "gpu-cs.dialog.buttons").Gap(8).Justify(Justify.End))
            {
                ui.Button("OK", ok, ButtonKind.Primary, id: 1).Default().MinWidth(80);
            }
        }

        return dialog;
    }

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
        Element<TMsg> dialog = ui.Dialog(callerFile: callerFile, callerLine: callerLine, callerMember: callerMember)
            .OnDismiss(cancel)
            .Role(Role.Alert)
            .LabelledBy(Ui<TMsg>.DialogTitleKey)
            .DescribedBy(Ui<TMsg>.DialogTextKey);
        bool destructive = kind == ButtonKind.Destructive;
        using (dialog)
        {
            ui.DialogTitle(title);
            ui.Text(text, id: Ui<TMsg>.DialogTextKey).Wrap().TextColor(ui.Theme.MutedText);
            using (ui.Row(id: "gpu-cs.dialog.buttons").Gap(8).Justify(Justify.End))
            {
                ui.Button("Cancel", cancel, id: 1).Default(destructive).MinWidth(80);
                ui.Button(confirmLabel, confirm, kind, id: 2).Default(!destructive).MinWidth(80);
            }
        }

        return dialog;
    }
}
