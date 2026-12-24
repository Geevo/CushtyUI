using System.Runtime.CompilerServices;
using CushtyUI.Imaging;
using CushtyUI.Text;

namespace CushtyUI;

public static partial class UiComponents
{
    private static readonly VectorPath StepUpIcon =
        VectorPath.Parse("M8 14l4-4 4 4").WithStroke(2, LineCap.Round, LineJoin.Round);
    private static readonly VectorPath StepDownIcon =
        VectorPath.Parse("M8 10l4 4 4-4").WithStroke(2, LineCap.Round, LineJoin.Round);
    private static readonly VectorPath ChevronLeftIcon =
        VectorPath.Parse("M14 7l-5 5 5 5").WithStroke(2, LineCap.Round, LineJoin.Round).Directional();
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
            .Clip();
    }

    private static Element<TMsg> FieldText<TMsg>(
        Ui<TMsg> ui,
        TextEditor editor,
        string? placeholder,
        bool masked = false) where TMsg : struct =>
        ui.TextField(editor, placeholder)
            .Masked(masked)
            .Grow()
            .Fill(ColorF.Transparent)
            .Border(0, ColorF.Transparent)
            .Radius(0);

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
        state.FollowLanguage();
        Element<TMsg> box = FieldBox(ui, callerFile, callerLine, callerMember).Control(state, changed);
        using (ui.Open(box))
        {
            FieldText(ui, state.Editor, null).Id(1).Role(Role.SpinButton).MainPart().Value(state);
            Steppers(ui, state);
        }

        return box;
    }

    /// <summary>
    /// An exact amount, typed or stepped, in a <see cref="decimal"/>: a price, a weight, a rate.
    /// <c>DecimalField(_price)</c> with <c>_price = new DecimalState(12.50m, currency: "£")</c>, the currency's sign
    /// only if it has one. It's shown with its thousands parted, as the app's language writes them, and
    /// <see cref="DecimalState.Value"/> follows the typing.
    /// </summary>
    private static Element<TMsg> DecimalFieldCore<TMsg>(
        Ui<TMsg> ui,
        DecimalState state,
        TMsg changed,
        [CallerFilePath] string callerFile = "",
        [CallerLineNumber] int callerLine = 0,
        [CallerMemberName] string callerMember = "") where TMsg : struct
    {
        ArgumentNullException.ThrowIfNull(state);
        state.FollowLanguage();
        bool signAfter = DecimalState.SignIsAfter;
        Element<TMsg> box = FieldBox(ui, callerFile, callerLine, callerMember).Control(state, changed);
        using (ui.Open(box))
        {
            if (state.Currency is { } sign && !signAfter)
            {
                CurrencySign(ui, sign).PadStart(8);
            }

            FieldText(ui, state.Editor, null).Id(1).Role(Role.SpinButton).MainPart().Value(state);
            if (state.Currency is { } last && signAfter)
            {
                CurrencySign(ui, last).PadEnd(8);
            }

            Steppers(ui, state);
        }

        return box;
    }

    // Read with the amount, not on its own.
    private static Element<TMsg> CurrencySign<TMsg>(Ui<TMsg> ui, string sign) where TMsg : struct =>
        ui.Text(sign, id: 4).TextColor(ui.Theme.MutedText).KeepSize().SelfCenter().Role(Role.Decoration);

    /// <summary>
    /// A time of day, typed or stepped, shown as the language writes it. An optional one (<c>new TimeState(null)</c>)
    /// shows its placeholder while empty.
    /// </summary>
    private static Element<TMsg> TimeFieldCore<TMsg>(
        Ui<TMsg> ui,
        TimeState state,
        TMsg changed,
        [CallerFilePath] string callerFile = "",
        [CallerLineNumber] int callerLine = 0,
        [CallerMemberName] string callerMember = "") where TMsg : struct
    {
        ArgumentNullException.ThrowIfNull(state);
        state.FollowLanguage();
        Element<TMsg> box = FieldBox(ui, callerFile, callerLine, callerMember).Control(state, changed);
        using (ui.Open(box))
        {
            string? placeholder = state.Optional ? state.Placeholder : null;
            FieldText(ui, state.Editor, placeholder).Id(1).Role(Role.SpinButton).MainPart().Value(state);
            Steppers(ui, state);
        }

        return box;
    }

    // The two arrows at a stepped field's end, and the lines round them.
    private static void Steppers<TMsg>(Ui<TMsg> ui, StepperState state) where TMsg : struct
    {
        Theme theme = ui.Theme;
        ui.Box(id: 2).Width(1).Fill(theme.FieldBorder).Role(Role.Decoration);
        using (ui.Column(id: 3).Width(22).AlignItems(Align.Stretch))
        {
            Stepper(ui, StepperState.Up, StepUpIcon, state).Id(1);
            ui.Box(id: 2).Height(1).Fill(theme.FieldBorder).Role(Role.Decoration);
            Stepper(ui, StepperState.Down, StepDownIcon, state).Id(3);
        }
    }

    private static Element<TMsg> Stepper<TMsg>(
        Ui<TMsg> ui,
        int direction,
        VectorPath icon,
        StepperState state) where TMsg : struct
    {
        bool enabled = state.CanStep(direction);
        Theme theme = ui.Theme;
        ColorF? hover = enabled ? theme.Hover : null;
        ColorF? pressed = enabled ? theme.Pressed : null;
        Element<TMsg> element = ui.Box(role: Role.Decoration)
            .Grow()
            .Center()
            .HoverFill(hover)
            .PressedFill(pressed)
            .Disabled(!enabled)
            .ClickPart(direction);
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
        Element<TMsg> box = FieldBox(ui, callerFile, callerLine, callerMember)
            .PadStart(10)
            .Gap(8)
            .AlignItems(Align.Center);
        using (ui.Open(box))
        {
            ui.Icon(Icons.Search, id: 1).Size(16, 16).TextColor(ui.Theme.MutedText).Role(Role.Decoration);
            FieldText(ui, editor, placeholder).Id(2).PadStart(0).MainPart().EscapeClears();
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
        Element<TMsg> box = FieldBox(ui, callerFile, callerLine, callerMember);
        using (ui.Open(box))
        {
            Element<TMsg> text = FieldText(ui, editor, placeholder, masked: !revealed).Id(1).MainPart();
            if (!revealed)
            {
                text.Role(Role.PasswordText);
            }

            if (hasReveal)
            {
                Element<TMsg> button = ui.Box(
                        id: 2,
                        role: Role.Button,
                        label: revealed ? CushtyWords.HidePassword : CushtyWords.ShowPassword)
                    .Width(32)
                    .Center()
                    .HoverFill(theme.Hover)
                    .PressedFill(theme.Pressed)
                    .OnClick(toggle)
                    .TabIndex(-1)
                    .KeepsFocus();
                using (ui.Open(button))
                {
                    ui.Icon(revealed ? EyeOffIcon : EyeIcon).Size(18, 18).TextColor(theme.MutedText);
                }
            }
        }

        return box;
    }

    // The look of a button that opens what its value is picked from: a select, a date, a colour.
    private static Element<TMsg> PickerButton<TMsg>(this Element<TMsg> button, Theme theme, float padX = 10)
        where TMsg : struct =>
        button
            .Direction(Axis.Row)
            .MinHeight(30)
            .PadX(padX).PadY(4)
            .Gap(8)
            .AlignItems(Align.Center)
            .Radius(theme.Radius)
            .Fill(theme.Field)
            .Border(1, theme.FieldBorder);

    /// <summary>
    /// A date, typed as people write one or picked in the calendar it opens, shown as the language writes it. An
    /// optional one (<c>new DateState(null)</c>) shows its placeholder while empty, and while set a button to clear it.
    /// </summary>
    private static Element<TMsg> DateFieldCore<TMsg>(
        Ui<TMsg> ui,
        DateState state,
        TMsg changed,
        [CallerFilePath] string callerFile = "",
        [CallerLineNumber] int callerLine = 0,
        [CallerMemberName] string callerMember = "") where TMsg : struct
    {
        ArgumentNullException.ThrowIfNull(state);
        state.ShowDate();
        Theme theme = ui.Theme;
        Element<TMsg> box = FieldBox(ui, callerFile, callerLine, callerMember)
            .Role(Role.ComboBox)
            .Control(state, changed)
            .Value(state)
            .Expanded(state.IsOpen);
        using (ui.Open(box))
        {
            string? placeholder = state.Optional ? state.Placeholder : null;
            Element<TMsg> text = FieldText(ui, state.Editor, placeholder).Id(1);
            box.ForwardTextTo(text.MainPart().ClickPart(DateState.FieldPart));
            if (state.Optional && state.Date is not null)
            {
                ClearDateButton(ui, theme);
            }

            // The keyboard opens the calendar from the text, and so does a screen reader.
            Element<TMsg> open = ui.Box(id: 2, role: Role.Decoration)
                .Width(28)
                .Center()
                .HoverFill(theme.Hover)
                .PressedFill(theme.Pressed)
                .OnClick()
                .FocusOnPress(false)
                .TabIndex(-1)
                .ClickPart(DateState.ButtonPart);
            using (ui.Open(open))
            {
                ui.Icon(CalendarIcon).Size(16, 16).TextColor(theme.MutedText);
            }

            if (state.IsOpen)
            {
                Calendar(ui, state);
            }
        }

        return box;
    }

    // An optional date's ×, which empties it; deleting the text does as much from the keyboard.
    private static void ClearDateButton<TMsg>(Ui<TMsg> ui, Theme theme) where TMsg : struct
    {
        Element<TMsg> clear = ui.Box(id: 4, role: Role.Button, label: CushtyWords.ClearDate)
            .Width(24)
            .Center()
            .HoverFill(theme.Hover)
            .PressedFill(theme.Pressed)
            .OnClick()
            .FocusOnPress(false)
            .TabIndex(-1)
            .ClickPart(DateState.ClearPart);
        using (ui.Open(clear))
        {
            ui.Icon(CloseIcon).Size(14, 14).TextColor(theme.MutedText);
        }
    }

    private static void Calendar<TMsg>(Ui<TMsg> ui, DateState state) where TMsg : struct
    {
        Theme theme = ui.Theme;
        DateOnly shown = state.ShownMonth;
        using (ui.Popup(id: 3, role: Role.Dialog, label: CushtyWords.Calendar)
            .Pad(8)
            .MatchAnchorWidth(false)
            .ControlPopup())
        using (ui.Column(id: 1).Gap(6))
        {
            using (ui.Row(id: 1).AlignItems(Align.Center).Gap(4))
            {
                bool hasPrev = shown > state.FirstOfMonth(state.Min);
                DateOnly next = state.FirstOfMonth(state.AddMonths(shown, 1));
                bool hasNext = next > shown && next <= state.Max;
                MonthButton(ui, DateState.PreviousPart, ChevronLeftIcon, CushtyWords.PreviousMonth, hasPrev).Id(1);
                Span<char> title = stackalloc char[64];
                int length = shown.TryFormat(title, out int written, "MMMM yyyy", state.Culture) ? written : 0;
                ui.Text(title[..length], id: 2).Grow().Bold().TextAlign(TextAlign.Center);
                MonthButton(ui, DateState.NextPart, ChevronRightIcon, CushtyWords.NextMonth, hasNext).Id(3);
            }

            using (ui.Grid(id: 2, role: Role.Table, label: CushtyWords.Days)
                .Columns(7)
                .Gap(2)
                .RovingFocus(Roving.Grid))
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
                DateOnly? value = state.Date;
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
                        .OnClick()
                        .ClickPart(day.DayNumber)
                        .RovingStart(day == state.Focus)
                        .Role(Role.TableCell, selected);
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
        int part,
        VectorPath icon,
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
            .OnClick()
            .FocusOnPress(false)
            .ClickPart(part);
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
            .PickerButton(theme, padX: 6)
            .Control(state, changed)
            .OnClick()
            .FocusOnPress(false)
            .ClickPart(ColorState.FieldPart)
            .Value(state)
            .Expanded(state.IsOpen);
        using (ui.Open(button))
        {
            Swatch(ui, color, 22).Id(1);
            Span<char> hex = stackalloc char[9];
            Element<TMsg> shown = ui.Text(hex[..ColorState.WriteHex(color, state.HasAlpha, hex)], id: 2)
                .TextDirection(TextDirection.LeftToRight) // #C0392B, not C0392B#, right to left too
                .Grow().Ellipsis()
                .Untranslated();
            button.ForwardTextTo(shown);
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
        using (ui.Popup(id: 4, role: Role.Dialog, label: CushtyWords.Colour)
            .Pad(12)
            .MatchAnchorWidth(false)
            .ControlPopup())
        using (ui.Column(id: 1).Gap(12))
        {
            Element<TMsg> pad = ui.Box(id: 1, role: Role.Slider, label: CushtyWords.SaturationAndBrightness)
                .Size(padWidth, padHeight)
                .Radius(theme.Radius)
                .Focusable()
                .ClickPart(ColorState.SquarePart)
                .OnDrag(state.Square, changed)
                .Value(state.Square)
                .Mirror(false); // its colours go left to right in every language, and its handle with them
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

            GradientSlider(ui, state.HueSliderState, changed, CushtyWords.Hue, 2, pure, alpha: default);
            if (state.HasAlpha)
            {
                GradientSlider(ui, state.AlphaSliderState, changed, CushtyWords.Opacity, 3, theme.Knob, alpha: color);
            }

            using (ui.Row(id: 4).Gap(8).AlignItems(Align.Center))
            {
                Swatch(ui, color, 30).Id(1);
                ui.TextField(state.Hex, id: 2, label: CushtyWords.Hex)
                    .Grow()
                    .TextDirection(TextDirection.LeftToRight)
                    .ClickPart(ColorState.HexPart);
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
            .Mirror(false) // a spectrum, drawn left to right in every language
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

    extension<TMsg>(Ui<TMsg>) where TMsg : struct
    {
        /// <summary>Width of the colour picker's saturation and brightness square, in logical px.</summary>
        public static float ColorPadWidth => 216;

        /// <summary>Height of the colour picker's saturation and brightness square, in logical px.</summary>
        public static float ColorPadHeight => 148;
    }

    /// <summary>
    /// Opens a labelled form field (<c>using (Field("Email", error, hint)) { ... }</c>). Describe the input control
    /// (such as <c>TextField</c>, <c>Select</c>, or <c>NumberField</c>) inside its <c>using</c> block; the label,
    /// error styling, and hint are wired automatically when it closes. An empty label keeps the label's line and names
    /// nothing: in a row of fields aligned to their tops, <c>using (Field("")) { Button(...); }</c> lines a button up
    /// with the controls, and an error under one field moves none of them.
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
            // No label: a space as tall as one, which no one reads, so what's in it lines up with its neighbours.
            Element<TMsg> shown = label.Length > 0
                ? ui.Text(label, id: "cushtyui.field.label")
                : ui.Text(NoLabel, id: "cushtyui.field.label").Role(Role.Decoration);
            shown.FontSize(ui.Theme.FontSize - 1).Bold();
        }

        return DescribeField(field, label, error, hint, hasLabel: true);
    }

    extension<TMsg>(Element<TMsg> field) where TMsg : struct
    {
        /// <summary>
        /// Makes a container a field, as <c>Field()</c> does but with no label shown: the first thing put in it takes
        /// the label and the error, and the error or the hint goes under it.
        /// </summary>
        public Element<TMsg> FieldMeta(string label, string? error = null, string? hint = null) =>
            DescribeField(field, label, error, hint, hasLabel: false);
    }

    extension<TMsg>(Container<TMsg> field) where TMsg : struct
    {
        /// <summary>
        /// Makes a container a field, as <c>Field()</c> does but with no label shown: the first thing put in it takes
        /// the label and the error, and the error or the hint goes under it.
        /// </summary>
        public Container<TMsg> FieldMeta(string label, string? error = null, string? hint = null)
        {
            DescribeField<TMsg>(field, label, error, hint, hasLabel: false);
            return field;
        }
    }

    private const string NoLabel = "\u00a0";

    // What a field says, kept from where it opens to where it closes, then used for the next.
    private sealed class FieldWords
    {
        [ThreadStatic]
        private static Stack<FieldWords>? s_spare;

        public string Label = "";
        public string? Error;
        public string? Hint;
        public bool HasLabel; // the label is the first thing in it, before the control

        public static FieldWords Take()
        {
            s_spare ??= new Stack<FieldWords>();
            return s_spare.TryPop(out FieldWords? words) ? words : new FieldWords();
        }

        public void Return()
        {
            Label = "";
            Error = Hint = null;
            s_spare!.Push(this);
        }
    }

    private static Element<TMsg> DescribeField<TMsg>(
        Element<TMsg> field, string label, string? error, string? hint, bool hasLabel) where TMsg : struct
    {
        var words = FieldWords.Take();
        words.Label = label;
        words.Error = error;
        words.Hint = hint;
        words.HasLabel = hasLabel;
        return field.Tag(words).OnClose(CloseField);
    }

    // Closing a field: its control takes the label and the error, and the message or hint goes under it.
    private static void CloseField<TMsg>(Ui<TMsg> ui, Element<TMsg> field) where TMsg : struct
    {
        var words = (FieldWords)field.TagObject!;
        Element<TMsg>? first = field.FirstChild;
        Element<TMsg>? control = words.HasLabel ? first?.NextSibling : first;
        if (control is { } described)
        {
            if (!described.HasLabel && words.Label.Length > 0)
            {
                described.Label(words.Label);
            }

            string? message = words.Error ?? words.Hint;
            if (message != null && !described.HasDescription)
            {
                described.Description(message);
            }

            if (words.Error != null)
            {
                described.Error(""); // the description says what is wrong
            }
        }

        Theme theme = ui.Theme;
        if (words.Error != null)
        {
            ui.Text(words.Error, id: "cushtyui.field.error")
                .FontSize(theme.FontSize - 1)
                .TextColor(theme.Readable(theme.Error))
                .Wrap()
                .RevealOnAppear();
        }
        else if (words.Hint != null)
        {
            ui.Text(words.Hint, id: "cushtyui.field.hint")
                .FontSize(theme.FontSize - 1)
                .TextColor(theme.MutedText)
                .Wrap();
        }

        words.Return();
    }
}
