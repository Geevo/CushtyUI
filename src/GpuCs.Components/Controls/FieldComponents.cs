using System.Runtime.CompilerServices;
using GpuCs.Imaging;
using GpuCs.Text;

namespace GpuCs.UI;

public static partial class UiComponents
{
    private static readonly VectorPath StepUpIcon =
        VectorPath.Parse("M8 14l4-4 4 4").WithStroke(2, LineCap.Round, LineJoin.Round);
    private static readonly VectorPath StepDownIcon =
        VectorPath.Parse("M8 10l4 4 4-4").WithStroke(2, LineCap.Round, LineJoin.Round);
    private static readonly VectorPath ChevronLeftIcon =
        VectorPath.Parse("M14 7l-5 5 5 5").WithStroke(2, LineCap.Round, LineJoin.Round);
    private static readonly VectorPath EyeIcon =
        VectorPath.Parse(
            "M2.5 12c2.4-4.6 5.6-7 9.5-7s7.1 2.4 9.5 7c-2.4 4.6-5.6 7-9.5 7s-7.1-2.4-9.5-7zM12 9a3 3 0 1 0 0 6" +
            "a3 3 0 1 0 0-6z")
            .WithStroke(1.8f, LineCap.Round, LineJoin.Round);
    private static readonly VectorPath EyeOffIcon =
        VectorPath.Parse(
            "M2.5 12c2.4-4.6 5.6-7 9.5-7s7.1 2.4 9.5 7c-2.4 4.6-5.6 7-9.5 7s-7.1-2.4-9.5-7zM12 9a3 3 0 1 0 0 6" +
            "a3 3 0 1 0 0-6zM4 4l16 16")
            .WithStroke(1.8f, LineCap.Round, LineJoin.Round);
    private static readonly VectorPath CalendarIcon =
        VectorPath.Parse("M6 5h12a2 2 0 0 1 2 2v11a2 2 0 0 1-2 2H6a2 2 0 0 1-2-2V7a2 2 0 0 1 2-2zM4 10h16M8 3v4M16 3v4")
            .WithStroke(1.8f, LineCap.Round, LineJoin.Round);

    // Shared field-box and inner-text builders owned by the field components (and reused by combo/chips/palette).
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

    /// <summary>A number field with steppers at its end.</summary>
    private static Element<TMsg> NumberFieldCore<TMsg>(
        Ui<TMsg> ui,
        NumberState state,
        TMsg changed,
        [CallerFilePath] string callerFile = "",
        [CallerLineNumber] int callerLine = 0,
        [CallerMemberName] string callerMember = "") where TMsg : struct
    {
        ArgumentNullException.ThrowIfNull(state);
        Theme theme = ui.Theme;
        Element<TMsg> box = FieldBox(ui, ControlPart.NumberField, callerFile, callerLine, callerMember);
        using (ui.Open(box))
        {
            FieldText(ui, state.Editor, null, false, state, changed).Id(1).Role(Role.SpinButton);
            ui.Box(id: 2).Width(1).Fill(theme.FieldBorder).Role(Role.Decoration);
            using (ui.Column(id: 3).Width(22).AlignItems(Align.Stretch))
            {
                Stepper(ui, ControlPart.StepUp, StepUpIcon, state, changed, state.CanStep(1)).Id(1);
                ui.Box(id: 2).Height(1).Fill(theme.FieldBorder).Role(Role.Decoration);
                Stepper(ui, ControlPart.StepDown, StepDownIcon, state, changed, state.CanStep(-1)).Id(3);
            }
        }

        return box;
    }

    private static Element<TMsg> Stepper<TMsg>(
        Ui<TMsg> ui,
        ControlPart part,
        VectorPath icon,
        NumberState state,
        TMsg changed,
        bool enabled) where TMsg : struct
    {
        Theme theme = ui.Theme;
        ColorF? hover = enabled ? theme.Hover : null;
        ColorF? pressed = enabled ? theme.Pressed : null;
        Element<TMsg> element = ui.Box(role: Role.Decoration)
            .Grow()
            .Center()
            .HoverFill(hover)
            .PressedFill(pressed)
            .Disabled(!enabled)
            .Part(part, state)
            .ClickMessage(changed);
        using (ui.Open(element))
        {
            ui.Icon(icon).Size(12, 12).TextColor(theme.MutedText);
        }

        return element;
    }

    /// <summary>
    /// A search field: a search icon before its text. Escape clears what it holds, an edit its OnChange hears, and
    /// with nothing to clear leaves it, unless the page binds Escape. Its box takes the layout, the name, OnChange and
    /// OnKey, as a password field's does.
    /// </summary>
    private static Element<TMsg> SearchFieldCore<TMsg>(
        Ui<TMsg> ui,
        TextEditor editor,
        string? placeholder = null,
        [CallerFilePath] string callerFile = "",
        [CallerLineNumber] int callerLine = 0,
        [CallerMemberName] string callerMember = "") where TMsg : struct
    {
        ArgumentNullException.ThrowIfNull(editor);
        Element<TMsg> box = FieldBox(ui, ControlPart.SearchBox, callerFile, callerLine, callerMember)
            .PadLeft(10)
            .Gap(8)
            .AlignItems(Align.Center);
        using (ui.Open(box))
        {
            ui.Icon(Icons.Search, id: 1).Size(16, 16).TextColor(ui.Theme.MutedText).Role(Role.Decoration);
            FieldText(ui, editor, placeholder, masked: false, null, default).Id(2).PadLeft(0);
        }

        return box;
    }

    /// <summary>A password field whose characters show as dots.</summary>
    private static Element<TMsg> PasswordFieldCore<TMsg>(
        Ui<TMsg> ui,
        TextEditor editor,
        string? placeholder = null,
        [CallerFilePath] string callerFile = "",
        [CallerLineNumber] int callerLine = 0,
        [CallerMemberName] string callerMember = "") where TMsg : struct =>
        BuildPasswordField(
            ui, editor, placeholder, revealed: false, default, hasReveal: false, callerFile, callerLine, callerMember);

    /// <summary>A password field with a reveal/hide button.</summary>
    private static Element<TMsg> PasswordFieldCore<TMsg>(
        Ui<TMsg> ui,
        TextEditor editor,
        string? placeholder,
        bool revealed,
        TMsg toggleReveal,
        [CallerFilePath] string callerFile = "",
        [CallerLineNumber] int callerLine = 0,
        [CallerMemberName] string callerMember = "") where TMsg : struct =>
        BuildPasswordField(
            ui, editor, placeholder, revealed, toggleReveal, hasReveal: true, callerFile, callerLine, callerMember);

    private static Element<TMsg> BuildPasswordField<TMsg>(
        Ui<TMsg> ui,
        TextEditor editor,
        string? placeholder,
        bool revealed,
        TMsg toggle,
        bool hasReveal,
        string callerFile,
        int callerLine,
        string callerMember) where TMsg : struct
    {
        ArgumentNullException.ThrowIfNull(editor);
        editor.KeepsUndo = false;
        Theme theme = ui.Theme;
        Element<TMsg> box = FieldBox(ui, ControlPart.PasswordBox, callerFile, callerLine, callerMember);
        using (ui.Open(box))
        {
            Element<TMsg> text = FieldText(ui, editor, placeholder, masked: !revealed, null, default).Id(1);
            if (!revealed)
            {
                text.Role(Role.PasswordText);
            }

            if (hasReveal)
            {
                Element<TMsg> button = ui.Box(
                        id: 2,
                        role: Role.Button,
                        label: revealed ? "Hide password" : "Show password")
                    .Width(32)
                    .Center()
                    .HoverFill(theme.Hover)
                    .PressedFill(theme.Pressed)
                    .OnClick(toggle)
                    .Part(ControlPart.Reveal);
                using (ui.Open(button))
                {
                    ui.Icon(revealed ? EyeOffIcon : EyeIcon).Size(18, 18).TextColor(theme.MutedText);
                }
            }
        }

        return box;
    }

    /// <summary>A date field showing the date and opening a calendar popup.</summary>
    private static Element<TMsg> DateFieldCore<TMsg>(
        Ui<TMsg> ui,
        DateState state,
        TMsg changed,
        [CallerFilePath] string callerFile = "",
        [CallerLineNumber] int callerLine = 0,
        [CallerMemberName] string callerMember = "") where TMsg : struct
    {
        ArgumentNullException.ThrowIfNull(state);
        Theme theme = ui.Theme;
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
            .Part(ControlPart.DateField, state);
        using (ui.Open(button))
        {
            Span<char> text = stackalloc char[64];
            ui.Text(text[..state.FormatValue(text)], id: 1).Grow().Ellipsis();
            ui.Icon(CalendarIcon, id: 2).Size(16, 16).TextColor(theme.MutedText).Role(Role.Decoration);
            if (state.IsOpen)
            {
                Calendar(ui, state, changed);
            }
        }

        return button;
    }

    private static void Calendar<TMsg>(Ui<TMsg> ui, DateState state, TMsg changed) where TMsg : struct
    {
        Theme theme = ui.Theme;
        DateOnly shown = state.ShownMonth;
        using (ui.Popup(id: 3, role: Role.Dialog, label: "Calendar")
            .Pad(8)
            .OnDismiss(default)
            .MatchAnchorWidth(false)
            .Part(ControlPart.FieldPopup, state))
        using (ui.Column(id: 1).Gap(6))
        {
            using (ui.Row(id: 1).AlignItems(Align.Center).Gap(4))
            {
                bool hasPrev = shown > state.FirstOfMonth(state.Min);
                DateOnly next = state.FirstOfMonth(state.AddMonths(shown, 1));
                bool hasNext = next > shown && next <= state.Max;
                MonthButton(ui, ControlPart.CalPrev, ChevronLeftIcon, state, changed, "Previous month", hasPrev).Id(1);
                Span<char> title = stackalloc char[64];
                int length = shown.TryFormat(title, out int written, "MMMM yyyy", state.Culture) ? written : 0;
                ui.Text(title[..length], id: 2).Grow().Bold().TextAlign(TextAlign.Center);
                MonthButton(ui, ControlPart.CalNext, ChevronRightIcon, state, changed, "Next month", hasNext).Id(3);
            }

            using (ui.Grid(id: 2, role: Role.Table, label: "Days")
                .Columns(7)
                .Gap(2)
                .RovingFocus(Roving.Grid)
                .Part(ControlPart.CalGrid, state))
            {
                ReadOnlySpan<string> shortNames = state.ShortDayNames;
                ReadOnlySpan<string> longNames = state.LongDayNames;
                for (int i = 0; i < 7; i++)
                {
                    ui.Text(shortNames[i], id: i + 1, role: Role.ColumnHeader, label: longNames[i])
                        .FontSize(theme.FontSize - 2)
                        .TextColor(theme.MutedText)
                        .TextAlign(TextAlign.Center)
                        .PadY(2);
                }

                DateOnly today = state.EffectiveToday;
                DateOnly value = state.Value;
                int start = state.CalendarGridStart.DayNumber;
                int end = Math.Min(start + 42, state.MaxCalendarDate.DayNumber + 1);
                for (int dayOffset = 0; start + dayOffset < end; dayOffset++)
                {
                    var day = DateOnly.FromDayNumber(start + dayOffset);
                    bool selected = day == value;
                    bool inMonth = state.SameMonth(day, shown);
                    Element<TMsg> cell = ui.Box(id: 100 + dayOffset)
                        .Height(30)
                        .MinWidth(32)
                        .Center()
                        .Radius(theme.Radius)
                        .Fill(selected ? theme.AccentFill : ColorF.Transparent)
                        .HoverFill(selected ? theme.AccentFill : theme.Hover)
                        .PressedFill(selected ? theme.AccentFill : theme.Pressed)
                        .OnClick(changed)
                        .Role(Role.TableCell, selected)
                        .Part(ControlPart.CalDay, state, day.DayNumber);
                    if (day == today && !selected)
                    {
                        cell.Border(1, theme.Accent);
                    }

                    if (!state.InRange(day))
                    {
                        cell.Disabled();
                    }

                    using (ui.Open(cell))
                    {
                        ColorF numberColor = (selected, inMonth) switch
                        {
                            (true, _) => theme.OnAccent,
                            (false, true) => theme.Text,
                            _ => theme.MutedText,
                        };
                        ui.Text(DateState.DayNumberLabel(state.DayOfMonth(day)), id: 1).TextColor(numberColor);
                    }
                }
            }
        }
    }

    private static Element<TMsg> MonthButton<TMsg>(
        Ui<TMsg> ui,
        ControlPart part,
        VectorPath icon,
        DateState state,
        TMsg changed,
        string label,
        bool enabled) where TMsg : struct
    {
        Theme theme = ui.Theme;
        Element<TMsg> element = ui.Box(role: Role.Button, label: label)
            .Size(28, 28)
            .Center()
            .Radius(theme.Radius)
            .HoverFill(theme.Hover)
            .PressedFill(theme.Pressed)
            .OnClick(changed)
            .Part(part, state);
        if (!enabled)
        {
            element.Disabled();
        }

        using (ui.Open(element))
        {
            ui.Icon(icon).Size(16, 16).TextColor(theme.Text);
        }

        return element;
    }

    /// <summary>A colour field showing a swatch and hex value and opening a colour picker popup.</summary>
    private static Element<TMsg> ColorFieldCore<TMsg>(
        Ui<TMsg> ui,
        ColorState state,
        TMsg changed,
        [CallerFilePath] string callerFile = "",
        [CallerLineNumber] int callerLine = 0,
        [CallerMemberName] string callerMember = "") where TMsg : struct
    {
        ArgumentNullException.ThrowIfNull(state);
        state.SyncHex();
        Theme theme = ui.Theme;
        ColorF color = state.Color;
        Element<TMsg> button = ui.Box(
                role: Role.ComboBox,
                callerFile: callerFile,
                callerLine: callerLine,
                callerMember: callerMember)
            .Direction(Axis.Row)
            .MinHeight(30)
            .PadX(6).PadY(4)
            .Gap(8)
            .AlignItems(Align.Center)
            .Radius(theme.Radius)
            .Fill(theme.Field)
            .Border(1, theme.FieldBorder)
            .OnClick(changed)
            .Part(ControlPart.ColorField, state);
        using (ui.Open(button))
        {
            Swatch(ui, color, 22).Id(1);
            Span<char> hex = stackalloc char[9];
            ui.Text(hex[..ColorState.WriteHex(color, state.HasAlpha, hex)], id: 2).Grow();
            ui.Icon(ChevronDownIcon, id: 3).Size(16, 16).TextColor(theme.MutedText).Role(Role.Decoration);
            if (state.IsOpen)
            {
                ColorPicker(ui, state, color, changed);
            }
        }

        return button;
    }

    private static Element<TMsg> Swatch<TMsg>(Ui<TMsg> ui, ColorF color, float size) where TMsg : struct
    {
        Element<TMsg> swatch = ui.Box(role: Role.Decoration)
            .Size(size, size)
            .Radius(4)
            .Fill(ColorF.White)
            .Border(1, ui.Theme.Border)
            .Clip();
        using (ui.Open(swatch))
        {
            ui.Box(id: 1).Absolute(0, 0).FillWidth().FillHeight().Radius(4).Fill(color);
        }

        return swatch;
    }

    private static void ColorPicker<TMsg>(Ui<TMsg> ui, ColorState state, ColorF color, TMsg changed) where TMsg : struct
    {
        Theme theme = ui.Theme;
        float padWidth = Ui<TMsg>.ColorPadWidth;
        float padHeight = Ui<TMsg>.ColorPadHeight;
        ColorF pure = ColorState.FromHsv(state.Hue, 1, 1);
        using (ui.Popup(id: 4, role: Role.Dialog, label: "Colour")
            .Pad(12)
            .OnDismiss(default)
            .MatchAnchorWidth(false)
            .Part(ControlPart.FieldPopup, state))
        using (ui.Column(id: 1).Gap(12))
        {
            Element<TMsg> pad = ui.Box(id: 1, role: Role.Slider, label: "Saturation and brightness")
                .Size(padWidth, padHeight)
                .Radius(theme.Radius)
                .Part(ControlPart.ColorPad, state)
                .ClickMessage(changed);
            using (ui.Open(pad))
            {
                using (ui.Column(id: 1).Absolute(0, 0).Size(padWidth, padHeight).Radius(theme.Radius).Fill(pure)
                    .Clip())
                {
                    ui.Box(id: 1).Absolute(0, 0).FillWidth().FillHeight().Radius(theme.Radius)
                        .LinearGradient(ColorF.White, ColorF.White with { A = 0 }, 90);
                    ui.Box(id: 2).Absolute(0, 0).FillWidth().FillHeight().Radius(theme.Radius)
                        .LinearGradient(ColorF.Black with { A = 0 }, ColorF.Black, 180);
                }

                const float HandleSize = 16;
                float handleX = (state.Saturation * padWidth) - (HandleSize / 2);
                float handleY = ((1 - state.Brightness) * padHeight) - (HandleSize / 2);
                ui.Box(id: 2).Absolute(handleX, handleY)
                    .Size(HandleSize, HandleSize)
                    .Radius(HandleSize / 2)
                    .Fill(color with { A = 1 })
                    .Border(2, ColorF.White)
                    .Shadow(0, 1, 3, ColorF.Black with { A = 0.45f });
            }

            GradientSlider(ui, state.HueSliderState, changed, "Hue", 2, pure, alpha: default);
            if (state.HasAlpha)
            {
                GradientSlider(ui, state.AlphaSliderState, changed, "Opacity", 3, theme.Knob, alpha: color);
            }

            using (ui.Row(id: 4).Gap(8).AlignItems(Align.Center))
            {
                Swatch(ui, color, 30).Id(1);
                ui.TextField(state.Hex, id: 2, label: "Hex")
                    .Grow()
                    .Part(ControlPart.FieldText, state)
                    .ClickMessage(changed);
            }
        }
    }

    private static void GradientSlider<TMsg>(
        Ui<TMsg> ui,
        SliderState slider,
        TMsg changed,
        string label,
        int key,
        ColorF knob,
        ColorF alpha) where TMsg : struct
    {
        float knobSize = Ui<TMsg>.SliderKnob;
        float padWidth = Ui<TMsg>.ColorPadWidth;
        float fraction = slider.Fraction;
        float track = padWidth - knobSize;
        using (ui.Row(id: key, label: label)
            .Width(padWidth)
            .Height(knobSize + 4)
            .AlignItems(Align.Center)
            .OnDrag(slider.Drag, changed)
            .OnStep(slider.Steps, changed)
            .Value(slider.Value, slider.Min, slider.Max, slider.KeyStep))
        {
            using (ui.Row(id: 1, role: Role.Decoration)
                .Absolute(knobSize / 2, 5)
                .Size(track, 10)
                .Radius(5)
                .Fill(ColorF.White)
                .Clip())
            {
                if (alpha.A <= 0 && alpha == default)
                {
                    for (int i = 0; i < 6; i++)
                    {
                        ui.Box(id: i + 1).Grow().FillHeight()
                            .LinearGradient(
                                ColorState.FromHsv(i * 60, 1, 1), ColorState.FromHsv((i + 1) * 60, 1, 1), 90);
                    }
                }
                else
                {
                    ui.Box(id: 7).Grow().FillHeight()
                        .LinearGradient(alpha with { A = 0 }, alpha with { A = 1 }, 90);
                }
            }

            ui.Box(id: 2).Grow(fraction).Height(1);
            ui.Box(id: 3).Size(knobSize, knobSize).Radius(knobSize / 2).Fill(knob).Border(2, ColorF.White)
                .Shadow(0, 1, 3, ColorF.Black with { A = 0.45f });
            ui.Box(id: 4).Grow(1 - fraction).Height(1);
        }
    }

    /// <summary>
    /// Opens a labelled form field (<c>using (Field("Email", error, hint)) { ... }</c>). Describe the input control
    /// (such as <c>TextField</c>, <c>Select</c>, or <c>NumberField</c>) inside its <c>using</c> block; the label,
    /// error styling, and hint are wired automatically when it closes.
    /// </summary>
    private static Element<TMsg> FieldCore<TMsg>(
        Ui<TMsg> ui,
        string label,
        string? error = null,
        string? hint = null,
        [CallerFilePath] string callerFile = "",
        [CallerLineNumber] int callerLine = 0,
        [CallerMemberName] string callerMember = "") where TMsg : struct
    {
        ArgumentNullException.ThrowIfNull(label);
        Element<TMsg> field = ui.Box(callerFile: callerFile, callerLine: callerLine, callerMember: callerMember)
            .Direction(Axis.Column)
            .Gap(6)
            .AlignItems(Align.Stretch);
        using (ui.Open(field))
        {
            ui.Text(label, id: Ui<TMsg>.FieldLabelKey).FontSize(ui.Theme.FontSize - 1).Bold();
        }

        return field.FieldMeta(label, error, hint);
    }
}
