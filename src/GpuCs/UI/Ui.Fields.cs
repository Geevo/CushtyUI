using System.Runtime.CompilerServices;
using GpuCs.Imaging;
using GpuCs.Text;

namespace GpuCs.UI;

// Fields: numbers, passwords, dates and colours. The tree runs their keys, steppers and popups itself.
public sealed partial class Ui<TMsg>
{
    /// <summary>Size of the colour picker's saturation and brightness square, in logical px.</summary>
    public const float ColorPadWidth = 216, ColorPadHeight = 148;

    private static readonly VectorPath s_stepUp = VectorPath.Parse("M8 14l4-4 4 4").WithStroke(2, LineCap.Round, LineJoin.Round);
    private static readonly VectorPath s_stepDown = VectorPath.Parse("M8 10l4 4 4-4").WithStroke(2, LineCap.Round, LineJoin.Round);
    private static readonly VectorPath s_chevronLeft = VectorPath.Parse("M14 7l-5 5 5 5").WithStroke(2, LineCap.Round, LineJoin.Round);
    private static readonly VectorPath s_eye =
        VectorPath.Parse("M2.5 12c2.4-4.6 5.6-7 9.5-7s7.1 2.4 9.5 7c-2.4 4.6-5.6 7-9.5 7s-7.1-2.4-9.5-7zM12 9a3 3 0 1 0 0 6a3 3 0 1 0 0-6z")
            .WithStroke(1.8f, LineCap.Round, LineJoin.Round);
    private static readonly VectorPath s_eyeOff =
        VectorPath.Parse("M2.5 12c2.4-4.6 5.6-7 9.5-7s7.1 2.4 9.5 7c-2.4 4.6-5.6 7-9.5 7s-7.1-2.4-9.5-7zM12 9a3 3 0 1 0 0 6a3 3 0 1 0 0-6zM4 4l16 16")
            .WithStroke(1.8f, LineCap.Round, LineJoin.Round);
    private static readonly VectorPath s_calendar =
        VectorPath.Parse("M6 5h12a2 2 0 0 1 2 2v11a2 2 0 0 1-2 2H6a2 2 0 0 1-2-2V7a2 2 0 0 1 2-2zM4 10h16M8 3v4M16 3v4")
            .WithStroke(1.8f, LineCap.Round, LineJoin.Round);

    // The bordered box of a number or password field: the text, and its buttons, inside.
    private Element<TMsg> FieldBox(ControlPart part)
    {
        Element<TMsg> box = RowCore().MinHeight(30).AlignItems(Align.Stretch).Radius(Theme.Radius).Fill(Theme.Field)
            .Border(1, Theme.FieldBorder).Clip();
        Items[box.Index].Part = part;
        return box;
    }

    // The text inside a field box (or a picker's hex field): the ring goes on the box, the box is what is named.
    private Element<TMsg> FieldText(TextEditor editor, string? placeholder, bool masked, object? control, TMsg changed)
    {
        Element<TMsg> e = TextField(editor, placeholder, masked).Grow().Fill(ColorF.Transparent).Border(0, ColorF.Transparent).Radius(0);
        ref ElementDesc<TMsg> d = ref Items[e.Index];
        d.Part = ControlPart.FieldText;
        d.Control = control;
        d.Click = changed;
        return e;
    }

    /// <summary>
    /// A number field: the value as text, with a pair of steppers at its end. Typing takes digits, a sign and a
    /// decimal point; Up and Down add or take a step (Page Up and Page Down ten), as do the steppers, which repeat
    /// while held. What was typed becomes the value (clamped to the range and rounded) on Enter or when focus
    /// leaves the field, and something that isn't a number puts the value back. Each change of
    /// <see cref="NumberState.Value"/> delivers <paramref name="changed"/>. Give it a width; <c>Label</c> names it.
    /// </summary>
    private Element<TMsg> NumberFieldCore(NumberState state, TMsg changed, [CallerFilePath] string callerFile = "", [CallerLineNumber] int callerLine = 0, [CallerMemberName] string callerMember = "")
    {
        Source(callerFile, callerLine, callerMember);
        ArgumentNullException.ThrowIfNull(state);
        Element<TMsg> box = FieldBox(ControlPart.NumberField);
        using (box.Begin())
        {
            Element<TMsg> text = FieldText(state.Editor, null, false, state, changed).Key(1);
            Items[text.Index].Role = UI.Role.SpinButton;
            BoxCore().Key(2).Width(1).Fill(Theme.FieldBorder).Role(UI.Role.Decoration);
            using (ColumnCore().Key(3).Width(22).AlignItems(Align.Stretch).Begin())
            {
                Stepper(ControlPart.StepUp, s_stepUp, state, changed, state.Value < state.Max).Key(1);
                BoxCore().Key(2).Height(1).Fill(Theme.FieldBorder).Role(UI.Role.Decoration);
                Stepper(ControlPart.StepDown, s_stepDown, state, changed, state.Value > state.Min).Key(3);
            }
        }
        return box;
    }

    private Element<TMsg> Stepper(ControlPart part, VectorPath icon, NumberState state, TMsg changed, bool enabled)
    {
        Element<TMsg> e = BoxCore().Grow().Center().HoverFill(Theme.Hover).PressedFill(Theme.Pressed).Role(UI.Role.Decoration);
        ref ElementDesc<TMsg> d = ref Items[e.Index];
        d.Part = part;
        d.Control = state;
        d.Click = changed;
        using (e.Begin()) Icon(icon).Size(12, 12).TextColor(enabled ? Theme.MutedText : Theme.MutedText with { A = Theme.MutedText.A * 0.4f });
        return e;
    }

    /// <summary>
    /// A password field: what is typed shows as dots, and it can't be copied or cut. It turns off the editor's undo
    /// history (<see cref="TextEditor.KeepsUndo"/>), so deleted characters don't stay in memory. Otherwise a text
    /// field (<see cref="TextField(TextEditor, string?)"/>). Give it a width; <c>Label</c> names it.
    /// </summary>
    private Element<TMsg> PasswordFieldCore(TextEditor editor, string? placeholder = null, [CallerFilePath] string callerFile = "", [CallerLineNumber] int callerLine = 0, [CallerMemberName] string callerMember = "")
    {
        Source(callerFile, callerLine, callerMember);
        return PasswordField(editor, placeholder, revealed: false, default, hasReveal: false);
    }

    /// <summary>
    /// A password field with a button at its end that shows and hides the text: pressing it delivers
    /// <paramref name="toggleReveal"/> (the app flips <paramref name="revealed"/>) and leaves focus in the field.
    /// The button isn't a Tab stop; screen readers can press it.
    /// </summary>
    private Element<TMsg> PasswordFieldCore(TextEditor editor, string? placeholder, bool revealed, TMsg toggleReveal, [CallerFilePath] string callerFile = "", [CallerLineNumber] int callerLine = 0, [CallerMemberName] string callerMember = "")
    {
        Source(callerFile, callerLine, callerMember);
        return PasswordField(editor, placeholder, revealed, toggleReveal, hasReveal: true);
    }

    private Element<TMsg> PasswordField(TextEditor editor, string? placeholder, bool revealed, TMsg toggle, bool hasReveal)
    {
        ArgumentNullException.ThrowIfNull(editor);
        editor.KeepsUndo = false;
        Element<TMsg> box = FieldBox(ControlPart.PasswordBox);
        using (box.Begin())
        {
            Element<TMsg> text = FieldText(editor, placeholder, masked: !revealed, null, default).Key(1);
            if (!revealed) Items[text.Index].Role = UI.Role.PasswordText;
            if (hasReveal)
            {
                Element<TMsg> button = BoxCore().Key(2).Width(32).Center().HoverFill(Theme.Hover).PressedFill(Theme.Pressed)
                    .OnClick(toggle).Role(UI.Role.Button).Label(revealed ? "Hide password" : "Show password");
                Items[button.Index].Part = ControlPart.Reveal;
                using (button.Begin()) Icon(revealed ? s_eyeOff : s_eye).Size(18, 18).TextColor(Theme.MutedText);
            }
        }
        return box;
    }

    /// <summary>
    /// A date field: a button showing the date (in <see cref="DateState.Format"/>) that opens a calendar below it.
    /// Space, Enter or Alt+Down open it; Up and Down on the closed field move a day. In the calendar the arrows move
    /// a day or a week, Page Up and Page Down a month (with Shift, a year), Home and End to the week's ends; Enter or
    /// a click picks the day, Escape or a click outside closes. Days outside the range can't be picked. Picking
    /// another day sets <see cref="DateState.Value"/> and delivers <paramref name="changed"/>.
    /// </summary>
    private Element<TMsg> DateFieldCore(DateState state, TMsg changed, [CallerFilePath] string callerFile = "", [CallerLineNumber] int callerLine = 0, [CallerMemberName] string callerMember = "")
    {
        Source(callerFile, callerLine, callerMember);
        ArgumentNullException.ThrowIfNull(state);
        Element<TMsg> button = RowCore().MinHeight(30).Padding(10, 4).Gap(8).AlignItems(Align.Center).Radius(Theme.Radius)
            .Fill(Theme.Field).Border(1, Theme.FieldBorder).OnClick(changed);
        ref ElementDesc<TMsg> d = ref Items[button.Index];
        d.Part = ControlPart.DateField;
        d.Control = state;
        d.Role = UI.Role.ComboBox;
        using (button.Begin())
        {
            Span<char> text = stackalloc char[64];
            Text(text[..state.FormatValue(text)]).Key(1).Grow().Ellipsis();
            Icon(s_calendar).Key(2).Size(16, 16).TextColor(Theme.MutedText).Role(UI.Role.Decoration);
            if (state.IsOpen) Calendar(state, changed);
        }
        return button;
    }

    private void Calendar(DateState state, TMsg changed)
    {
        Element<TMsg> popup = PopupCore().Key(3).Padding(8).Label("Calendar");
        ref ElementDesc<TMsg> p = ref Items[popup.Index];
        p.Part = ControlPart.FieldPopup;
        p.Control = state;
        p.HasDismiss = true;
        p.MatchAnchorWidth = false;
        p.Role = UI.Role.Dialog;
        DateOnly shown = state.Shown;
        using (popup.Begin())
        using (ColumnCore().Key(1).Gap(6).Begin())
        {
            using (RowCore().Key(1).AlignItems(Align.Center).Gap(4).Begin())
            {
                bool hasPrev = shown > DateState.FirstOfMonth(state.Min);
                bool hasNext = !(shown.Year == 9999 && shown.Month == 12) && shown.AddMonths(1) <= state.Max;
                MonthButton(ControlPart.CalPrev, s_chevronLeft, state, changed, "Previous month", hasPrev).Key(1);
                Span<char> title = stackalloc char[64];
                int n = shown.TryFormat(title, out int written, "MMMM yyyy", state.Culture) ? written : 0;
                Text(title[..n]).Key(2).Grow().Bold().TextAlign(TextAlign.Center);
                MonthButton(ControlPart.CalNext, s_chevronRight, state, changed, "Next month", hasNext).Key(3);
            }
            Element<TMsg> grid = GridCore().Key(2).Columns(7).Gap(2).Label("Days");
            ref ElementDesc<TMsg> g = ref Items[grid.Index];
            g.Part = ControlPart.CalGrid;
            g.Control = state;
            g.Roving = Roving.Grid;
            g.Role = UI.Role.Table;
            using (grid.Begin())
            {
                for (int i = 0; i < 7; i++)
                    Text(state.DayNames[i]).Key(i + 1).FontSize(Theme.FontSize - 2).TextColor(Theme.MutedText)
                        .TextAlign(TextAlign.Center).Padding(0, 2).Role(UI.Role.ColumnHeader).Label(state.DayFullNames[i]);
                DateOnly today = state.TodayOrNow, value = state.Value;
                int start = state.GridStart.DayNumber;
                for (int c = 0; c < 42 && start + c <= DateOnly.MaxValue.DayNumber; c++)
                {
                    DateOnly day = DateOnly.FromDayNumber(start + c);
                    bool selected = day == value, inMonth = day.Month == shown.Month && day.Year == shown.Year;
                    Element<TMsg> cell = BoxCore().Key(100 + c).Height(30).MinWidth(32).Center().Radius(Theme.Radius)
                        .Fill(selected ? Theme.AccentFill : ColorF.Transparent).HoverFill(selected ? Theme.AccentFill : Theme.Hover)
                        .PressedFill(selected ? Theme.AccentFill : Theme.Pressed).OnClick(changed).Role(UI.Role.TableCell, selected);
                    if (day == today && !selected) cell.Border(1, Theme.Accent);
                    if (!state.InRange(day)) cell.Disabled();
                    ref ElementDesc<TMsg> cd = ref Items[cell.Index];
                    cd.Part = ControlPart.CalDay;
                    cd.Control = state;
                    cd.OptionIndex = day.DayNumber;
                    using (cell.Begin())
                        Text(DateState.Numbers[day.Day]).Key(1)
                            .TextColor(selected ? Theme.OnAccent : inMonth ? Theme.Text : Theme.MutedText);
                }
            }
        }
    }

    private Element<TMsg> MonthButton(ControlPart part, VectorPath icon, DateState state, TMsg changed, string label, bool enabled)
    {
        Element<TMsg> e = BoxCore().Size(28, 28).Center().Radius(Theme.Radius).HoverFill(Theme.Hover).PressedFill(Theme.Pressed)
            .OnClick(changed).Role(UI.Role.Button).Label(label);
        ref ElementDesc<TMsg> d = ref Items[e.Index];
        d.Part = part;
        d.Control = state;
        if (!enabled) e.Disabled();
        using (e.Begin()) Icon(icon).Size(16, 16).TextColor(Theme.Text);
        return e;
    }

    /// <summary>
    /// A colour field: a button showing a swatch and the hex value that opens a picker below it: a square for
    /// saturation (across) and brightness (up), a hue slider, an alpha slider (if the state has alpha) and the hex
    /// text. The square takes drags and the arrow keys (Shift moves further); the hex is read on Enter or when focus
    /// leaves it. Space, Enter or Alt+Down open the picker; Escape or a click outside closes it. Each change of the
    /// colour delivers <paramref name="changed"/>.
    /// </summary>
    private Element<TMsg> ColorFieldCore(ColorState state, TMsg changed, [CallerFilePath] string callerFile = "", [CallerLineNumber] int callerLine = 0, [CallerMemberName] string callerMember = "")
    {
        Source(callerFile, callerLine, callerMember);
        ArgumentNullException.ThrowIfNull(state);
        state.SyncHex();
        ColorF color = state.Color;
        Element<TMsg> button = RowCore().MinHeight(30).Padding(6, 4).Gap(8).AlignItems(Align.Center).Radius(Theme.Radius)
            .Fill(Theme.Field).Border(1, Theme.FieldBorder).OnClick(changed);
        ref ElementDesc<TMsg> d = ref Items[button.Index];
        d.Part = ControlPart.ColorField;
        d.Control = state;
        d.Role = UI.Role.ComboBox;
        using (button.Begin())
        {
            Swatch(color, 22).Key(1);
            Span<char> hex = stackalloc char[9];
            Text(hex[..ColorState.WriteHex(color, state.HasAlpha, hex)]).Key(2).Grow();
            Icon(s_chevron).Key(3).Size(16, 16).TextColor(Theme.MutedText).Role(UI.Role.Decoration);
            if (state.IsOpen) ColorPicker(state, color, changed);
        }
        return button;
    }

    // A colour over white (so alpha shows), in a thin frame.
    private Element<TMsg> Swatch(ColorF color, float size)
    {
        Element<TMsg> swatch = BoxCore().Size(size, size).Radius(4).Fill(ColorF.White).Border(1, Theme.Border).Clip().Role(UI.Role.Decoration);
        using (swatch.Begin()) BoxCore().Key(1).Absolute(0, 0).FillWidth().FillHeight().Radius(4).Fill(color);
        return swatch;
    }

    private void ColorPicker(ColorState state, ColorF color, TMsg changed)
    {
        Element<TMsg> popup = PopupCore().Key(4).Padding(12).Label("Colour");
        ref ElementDesc<TMsg> p = ref Items[popup.Index];
        p.Part = ControlPart.FieldPopup;
        p.Control = state;
        p.HasDismiss = true;
        p.MatchAnchorWidth = false;
        p.Role = UI.Role.Dialog;
        ColorF pure = ColorState.FromHsv(state.Hue, 1, 1);
        using (popup.Begin())
        using (ColumnCore().Key(1).Gap(12).Begin())
        {
            // Saturation runs left to right over the hue, brightness bottom to top: white fades out across, black in down.
            Element<TMsg> pad = BoxCore().Key(1).Size(ColorPadWidth, ColorPadHeight).Radius(Theme.Radius).Label("Saturation and brightness");
            ref ElementDesc<TMsg> pd = ref Items[pad.Index];
            pd.Part = ControlPart.ColorPad;
            pd.Control = state;
            pd.Click = changed;
            pd.Role = UI.Role.Slider;
            using (pad.Begin())
            {
                using (BoxCore().Key(1).Absolute(0, 0).Size(ColorPadWidth, ColorPadHeight).Radius(Theme.Radius).Fill(pure).Clip().Begin())
                {
                    BoxCore().Key(1).Absolute(0, 0).FillWidth().FillHeight().Radius(Theme.Radius).LinearGradient(ColorF.White, ColorF.White with { A = 0 }, 90);
                    BoxCore().Key(2).Absolute(0, 0).FillWidth().FillHeight().Radius(Theme.Radius).LinearGradient(ColorF.Black with { A = 0 }, ColorF.Black, 180);
                }
                const float K = 16;
                BoxCore().Key(2).Absolute(state.Saturation * ColorPadWidth - K / 2, (1 - state.Brightness) * ColorPadHeight - K / 2)
                    .Size(K, K).Radius(K / 2).Fill(color with { A = 1 }).Border(2, ColorF.White).Shadow(0, 1, 3, ColorF.Black with { A = 0.45f });
            }
            GradientSlider(state.HueSlider, changed, "Hue", 2, pure, alpha: default);
            if (state.HasAlpha) GradientSlider(state.AlphaSlider, changed, "Opacity", 3, Theme.Knob, alpha: color);
            using (RowCore().Key(4).Gap(8).AlignItems(Align.Center).Begin())
            {
                Swatch(color, 30).Key(1);
                Element<TMsg> hex = TextField(state.Hex).Key(2).Grow().Label("Hex");
                ref ElementDesc<TMsg> h = ref Items[hex.Index];
                h.Part = ControlPart.FieldText;
                h.Control = state;
                h.Click = changed;
            }
        }
    }

    // A hue track (the six hues in turn), or an alpha track (the colour from clear to solid, over white).
    private void GradientSlider(SliderState slider, TMsg changed, string label, int key, ColorF knob, ColorF alpha)
    {
        float f = slider.Fraction, track = ColorPadWidth - SliderKnob;
        Element<TMsg> row = RowCore().Key(key).Width(ColorPadWidth).Height(SliderKnob + 4).AlignItems(Align.Center).Label(label)
            .OnDrag(slider.Drag, changed).OnStep(slider.Steps, changed).Value(slider.Value, slider.Min, slider.Max, slider.KeyStep);
        using (row.Begin())
        {
            using (RowCore().Key(1).Absolute(SliderKnob / 2, 5).Size(track, 10).Radius(5).Fill(ColorF.White).Clip().Role(UI.Role.Decoration).Begin())
            {
                if (alpha.A <= 0 && alpha == default)
                    for (int i = 0; i < 6; i++)
                        BoxCore().Key(i + 1).Grow().FillHeight().LinearGradient(ColorState.FromHsv(i * 60, 1, 1), ColorState.FromHsv((i + 1) * 60, 1, 1), 90);
                else BoxCore().Key(7).Grow().FillHeight().LinearGradient(alpha with { A = 0 }, alpha with { A = 1 }, 90);
            }
            BoxCore().Key(2).Grow(f).Height(1);
            BoxCore().Key(3).Size(SliderKnob, SliderKnob).Radius(SliderKnob / 2).Fill(knob).Border(2, ColorF.White)
                .Shadow(0, 1, 3, ColorF.Black with { A = 0.45f });
            BoxCore().Key(4).Grow(1 - f).Height(1);
        }
    }
}

// A labelled field: the label over the app's control, and an error or a hint under it.
public sealed partial class Ui<TMsg>
{
    /// <summary>
    /// A field with its <paramref name="label"/> over it: open it with <c>Begin()</c> and describe the control in it
    /// (a <c>TextField</c>, <c>Select</c>, <c>NumberField</c>...). The label names the control. With an
    /// <paramref name="error"/> the control is marked wrong (<see cref="Element{TMsg}.Error"/>: a red border, invalid
    /// to a screen reader, the message as its description) and the message shows under it, scrolled into view when it
    /// appears so an error under a field submitted at the bottom of a window isn't missed; without one, a
    /// <paramref name="hint"/> shows there in muted text and describes the control. Give the field the width.
    /// </summary>
    /// <example><code>
    /// using (ui.Field("Email address", _emailError, "We send the invite here.").Key("email").Begin())
    ///     ui.TextField(_email, "name@example.com").OnChange(new Msg(Act.EmailEdited));
    /// </code></example>
    private Element<TMsg> FieldCore(string label, string? error = null, string? hint = null, [CallerFilePath] string callerFile = "", [CallerLineNumber] int callerLine = 0, [CallerMemberName] string callerMember = "")
    {
        Source(callerFile, callerLine, callerMember);
        ArgumentNullException.ThrowIfNull(label);
        Element<TMsg> field = ColumnCore().Gap(6).AlignItems(Align.Stretch);
        ref ElementDesc<TMsg> d = ref Items[field.Index];
        d.Part = ControlPart.Field;
        d.FieldLabel = label;
        d.FieldError = error;
        d.FieldHint = hint;
        return field; // the label goes in when it closes, over the app's control
    }

    // Closing a field: its control takes the label and the error, and the message or hint goes under it.
    private void CloseField(int field)
    {
        ref ElementDesc<TMsg> f = ref Items[field];
        string label = f.FieldLabel!;
        string? error = f.FieldError, hint = f.FieldHint;
        int control = f.FirstChild;
        if (control >= 0)
        {
            ref ElementDesc<TMsg> c = ref Items[control];
            if (c.Label == null && c.LabelLength == 0 || c.LabelIsFallback)
            {
                c.Label = label;
                c.LabelIsFallback = false;
            }
            if (error != null)
            {
                c.Invalid = true;
                c.Paint.BorderColor = Theme.Error;
                c.Paint.BorderWidth = MathF.Max(1, c.Paint.BorderWidth);
                c.Description ??= error;
            }
            else if (hint != null) c.Description ??= hint;
        }
        // The label, made last and moved first (paths are by key, so order doesn't change identity).
        int index = Text(label).Key("gpu-cs.field.label").FontSize(Theme.FontSize - 1).Bold().Index;
        ref ElementDesc<TMsg> fd = ref Items[field];
        if (fd.FirstChild != index)
        {
            int prev = fd.FirstChild;
            while (Items[prev].NextSibling != index) prev = Items[prev].NextSibling;
            Items[prev].NextSibling = -1;
            fd.LastChild = prev;
            Items[index].NextSibling = fd.FirstChild;
            fd.FirstChild = index;
        }
        if (error != null)
        {
            Element<TMsg> e = Text(error).Key("gpu-cs.field.error").FontSize(Theme.FontSize - 1).TextColor(Theme.Readable(Theme.Error)).Wrap();
            Items[e.Index].RevealOnAppear = true;
        }
        else if (hint != null) Text(hint).Key("gpu-cs.field.hint").FontSize(Theme.FontSize - 1).TextColor(Theme.MutedText).Wrap();
    }
}
