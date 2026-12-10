using GpuCs.Platform;

namespace GpuCs.UI;

// Number, password, date and colour fields: commit on leaving, steppers that repeat, the calendar's keys and the
// pickers' popups, which the tree opens and closes itself (as a select's list).
public sealed partial class ElementTree<TMsg>
{
    // Messages the tree owes the app from places that return none (focus leaving a field commits it).
    private TMsg[] _fieldMessages = new TMsg[4];
    private int _fieldMessageCount;

    private void QueueMessage(TMsg message)
    {
        if (_fieldMessageCount == _fieldMessages.Length)
        {
            Array.Resize(ref _fieldMessages, _fieldMessageCount * 2);
        }

        _fieldMessages[_fieldMessageCount++] = message;
    }

    /// <summary>
    /// A message the tree owes the app (a number or hex field read back as focus left it), oldest first. The host
    /// drains these after each event.
    /// </summary>
    public bool TryTakeMessage(out TMsg message)
    {
        if (_focused != _focusSeen)
        {
            NoteFocusChange();
        }

        if (_fieldMessageCount == 0)
        {
            message = default;
            return false;
        }

        message = _fieldMessages[0];
        _fieldMessageCount--;
        Array.Copy(_fieldMessages, 1, _fieldMessages, 0, _fieldMessageCount);
        _fieldMessages[_fieldMessageCount] = default;
        return true;
    }

    private int _focusSeen = -1; // the focus as the app last heard of it
    private int[] _focusHolders = new int[4]; // the elements with OnFocusChange round it then
    private int _focusHolderCount;

    // The focus moved since the app last heard: each OnFocusChange element round only one of where it was and where it
    // is hears so, those it left first. Read from the elements now, as a render may have changed their handlers.
    private void NoteFocusChange()
    {
        int seen = _focusHolderCount;
        int focused = _focused >= 0 && _nodes[_focused].Alive ? _focused : -1;
        _focusSeen = _focused;
        int now = 0;
        for (int node = focused; node >= 0; node = _nodes[node].Parent)
        {
            if (_nodes[node].HasInput && _inputs[node].HasFocusChange)
            {
                now++;
            }
        }

        if (seen == 0 && now == 0)
        {
            return;
        }

        if (_focusHolders.Length < seen + now)
        {
            Array.Resize(ref _focusHolders, (seen + now) * 2);
        }

        // Where it is goes after where it was, in the same array.
        int count = seen;
        for (int node = focused; node >= 0; node = _nodes[node].Parent)
        {
            if (_nodes[node].HasInput && _inputs[node].HasFocusChange)
            {
                _focusHolders[count++] = node;
            }
        }

        for (int i = 0; i < seen; i++)
        {
            int left = _focusHolders[i];
            if (_nodes[left].Alive
                && _nodes[left].HasInput
                && _inputs[left].HasFocusChange
                && Array.IndexOf(_focusHolders, left, seen, now) < 0)
            {
                QueueMessage(_inputs[left].FocusChange);
            }
        }

        for (int i = seen; i < count; i++)
        {
            if (Array.IndexOf(_focusHolders, _focusHolders[i], 0, seen) < 0)
            {
                QueueMessage(_inputs[_focusHolders[i]].FocusChange);
            }
        }

        Array.Copy(_focusHolders, seen, _focusHolders, 0, now);
        _focusHolderCount = now;
    }

    // Focus left a field that reads its text back (a number, a hex colour).
    private void FieldBlurred(int old)
    {
        if (_nodes[old].Part != ControlPart.FieldText || _controls[old] is not ICommitField field)
        {
            return;
        }

        if (field.Commit())
        {
            QueueMessage(_clicks[old]);
        }

        _renderRequested = true;
    }

    // Who draws the focus ring for f: a number or password field's box rings round its text and buttons, and so does
    // a box the app marked RingsFocus round its text field.
    private int RingOwner(int field)
    {
        if (field < 0)
        {
            return field;
        }

        if (_editors[field] != null && _nodes[field].Parent >= 0 && _nodes[_nodes[field].Parent].RingsFocus)
        {
            return _nodes[field].Parent;
        }

        if (_nodes[field].Part == ControlPart.TableRow && _controls[field] is TableState { CellSelection: true })
        {
            int cell = ActiveCellOf(field);
            return cell >= 0 ? cell : field;
        }

        if (_nodes[field].Part != ControlPart.FieldText)
        {
            return field;
        }

        int box = _nodes[field].Parent;
        bool ringsRound = box >= 0
            && (IsFieldBox(_nodes[box].Part) || _nodes[box].Part is ControlPart.Combo or ControlPart.ChipField);
        return ringsRound ? box : field;
    }

    // A box round a field's text, which takes the field's name, focus, ring and keys: a number, password or search
    // field's.
    internal static bool IsFieldBox(ControlPart part) =>
        part is ControlPart.NumberField or ControlPart.PasswordBox or ControlPart.SearchBox;

    // The field's text inside its box (a number field's, beside a stepper).
    private int FieldTextIn(int box)
    {
        for (int child = _nodes[box].FirstChild; child >= 0; child = _nodes[child].NextSibling)
        {
            if (_nodes[child].Alive && _nodes[child].Part == ControlPart.FieldText)
            {
                return child;
            }
        }

        return -1;
    }

    private int BoxOf(int node, ControlPart part)
    {
        for (; node >= 0; node = _nodes[node].Parent)
        {
            if (_nodes[node].Part == part)
            {
                return node;
            }
        }

        return -1;
    }

    // Steppers ------------------------------------------------------------------------------------

    /// <summary>A held stepper first repeats after this, then every <see cref="StepRepeat"/>.</summary>
    public const double StepDelay = 0.4;
    public const double StepRepeat = 0.06;

    private int _stepping = -1;
    private double _stepDue = double.PositiveInfinity;
    private bool _pendingDay;

    /// <summary>
    /// A press that a field takes before anything else: a number field's stepper (it steps, focuses the field's text
    /// and repeats while held) or a password field's reveal button (pressed, the focus stays in the field). Returns
    /// true if a field took it; <paramref name="send"/> and its message if the value changed.
    /// </summary>
    public bool FieldPointerDown(int hitVisualId, double now, out bool send, out TMsg message)
    {
        send = false;
        message = default;
        for (int current = NodeOf(hitVisualId); current >= 0; current = _nodes[current].Parent)
        {
            ref Node node = ref _nodes[current];
            if (node.Disabled)
            {
                return false;
            }

            if (node.Part is ControlPart.StepUp or ControlPart.StepDown && _controls[current] is NumberState number)
            {
                _now = now;
                LastCommands = 0;
                int box = BoxOf(current, ControlPart.NumberField);
                int text = box >= 0 ? FieldTextIn(box) : -1;
                if (text >= 0)
                {
                    SetFocus(text);
                }

                _pressed = current;
                SyncPaint(current, interaction: true);
                send = Step(current, number, StepDelay);
                message = _clicks[current];
                return true;
            }

            if (node.Part == ControlPart.Reveal)
            {
                _now = now;
                LastCommands = 0;
                _pressed = current;
                SyncPaint(current, interaction: true);
                return true;
            }

            if (node.Part is ControlPart.ComboOption or ControlPart.ChipRemove)
            {
                _now = now;
                LastCommands = 0;
                if (ComboPointerDown(current, out send, out message))
                {
                    return true;
                }
            }

            if (node.HasClick
                || node.Overlay
                || IsInputControl(current)
                || _editors[current] != null
                || IsHandle(current))
            {
                return false;
            }
        }

        return false;
    }

    private bool Step(int stepper, NumberState number, double repeatDelay)
    {
        int direction = _nodes[stepper].Part == ControlPart.StepUp ? 1 : -1;
        bool changed = number.StepBy(direction);
        if (number.CanStep(direction))
        {
            _stepping = stepper;
            _stepDue = _now + repeatDelay;
        }
        else
        {
            FieldPointerUp();
        }

        _renderRequested = true;
        return changed;
    }

    /// <summary>When a held stepper next repeats (infinity when none is held).</summary>
    public double FieldTimerDue => _stepping >= 0 ? _stepDue : double.PositiveInfinity;

    /// <summary>
    /// A held stepper's repeat, when due: <paramref name="send"/> and its message if the value changed.
    /// </summary>
    public bool FieldTimer(double now, out bool send, out TMsg message)
    {
        send = false;
        message = default;
        int stepping = _stepping;
        if (stepping < 0 || now < _stepDue)
        {
            return false;
        }

        int modal = TopModal();
        bool underModal = modal >= 0 && !IsInside(stepping, modal);
        if (!_nodes[stepping].Alive
            || _pressed != stepping
            || _nodes[stepping].Disabled
            || underModal
            || _controls[stepping] is not NumberState number)
        {
            FieldPointerUp();
            return false;
        }

        _now = now;
        LastCommands = 0;
        send = Step(stepping, number, StepRepeat);
        message = _clicks[stepping];
        return true;
    }

    /// <summary>The button was released: a held stepper stops repeating.</summary>
    public void FieldPointerUp()
    {
        _stepping = -1;
        _stepDue = double.PositiveInfinity;
    }

    // Popups ---------------------------------------------------------------------------------------

    // The open calendar or colour picker on top, or -1.
    private int OpenFieldPopup()
    {
        int top = TopDismissible();
        return top >= 0 && _nodes[top].Part == ControlPart.FieldPopup && _controls[top] is IFieldPopup ? top : -1;
    }

    // The date or colour field a popup opened from.
    private int FieldOf(int popup)
    {
        for (int ancestor = _nodes[popup].Parent; ancestor >= 0; ancestor = _nodes[ancestor].Parent)
        {
            if (_nodes[ancestor].Part is ControlPart.DateField or ControlPart.ColorField)
            {
                return ancestor;
            }
        }

        return -1;
    }

    private void CloseFieldPopup(int popup, bool focusField)
    {
        bool inside = _focused >= 0 && IsInside(_focused, popup);
        int field = FieldOf(popup);
        if (inside)
        {
            SetFocus(focusField && field >= 0 ? field : -1); // first: a hex being edited is read
        }

        ((IFieldPopup)_controls[popup]!).IsOpen = false;
        _renderRequested = true;
    }

    // A press outside an open calendar or picker (its field included) closes it; the press goes no further.
    private bool CloseFieldOutside(int hitVisualId)
    {
        int popup = OpenFieldPopup();
        if (popup < 0 || IsInside(NodeOf(hitVisualId), popup))
        {
            return false;
        }

        CloseFieldPopup(popup, focusField: false);
        return true;
    }

    // Just opened: from the keyboard, focus goes to the calendar's day, or the picker's square.
    private void FieldOpened(int popup)
    {
        var field = (IFieldPopup)_controls[popup]!;
        if (!field.OpenedByKey)
        {
            return;
        }

        int target = -1;
        if (field is DateState date)
        {
            target = CalendarCell(popup, date.Focus);
        }
        else
        {
            int end = NextOutside(popup);
            for (int node = _nodes[popup].FirstChild; node >= 0 && node != end; node = NextPreOrder(node))
            {
                if (_nodes[node].Part == ControlPart.ColorPad)
                {
                    target = node;
                    break;
                }
            }
        }

        if (target >= 0 && IsFocusable(target))
        {
            SetFocus(target);
        }
        else
        {
            MenuEdge(popup, last: false);
        }
    }

    // The calendar's cell for a day, or -1 (not shown).
    private int CalendarCell(int within, DateOnly day)
    {
        int end = NextOutside(within);
        for (int node = _nodes[within].FirstChild; node >= 0 && node != end; node = NextPreOrder(node))
        {
            if (_nodes[node].Part == ControlPart.CalDay && _nodes[node].OptionIndex == day.DayNumber)
            {
                return node;
            }
        }

        return -1;
    }

    // Where Tab enters the calendar's grid: the keyboard's day.
    private int CalendarFocusCell(int grid) =>
        _controls[grid] is DateState date
        && CalendarCell(grid, date.Focus) is var cell
        && cell >= 0
        && IsFocusable(cell)
            ? cell
            : -1;

    // After a render that showed another month: focus its day.
    private void ApplyPendingDay()
    {
        if (!_pendingDay)
        {
            return;
        }

        _pendingDay = false;
        int popup = OpenFieldPopup();
        if (popup < 0 || _controls[popup] is not DateState date)
        {
            return;
        }

        int cell = CalendarCell(popup, date.Focus);
        if (cell >= 0)
        {
            SetFocus(cell);
        }
    }

    private bool IsFieldClick(int node) =>
        _nodes[node].Part is ControlPart.DateField
            or ControlPart.ColorField
            or ControlPart.CalDay
            or ControlPart.CalPrev
            or ControlPart.CalNext
        && _controls[node] != null;

    // A click on a date or colour field opens or closes its popup; on a day, picks it; on the month buttons, turns
    // the month. The field's message only when the value changed.
    private bool FieldClick(int node, out TMsg message)
    {
        message = _clicks[node];
        switch (_nodes[node].Part)
        {
            case ControlPart.DateField or ControlPart.ColorField:
                {
                    var field = (IFieldPopup)_controls[node]!;
                    if (!field.IsOpen)
                    {
                        field.Opening();
                    }

                    field.IsOpen = !field.IsOpen;
                    field.OpenedByKey = false;
                    _renderRequested = true;
                    return false;
                }
            case ControlPart.CalDay when _controls[node] is DateState date:
                return PickDay(date, DateOnly.FromDayNumber(_nodes[node].OptionIndex));
            case ControlPart.CalPrev or ControlPart.CalNext when _controls[node] is DateState date:
                {
                    int by = _nodes[node].Part == ControlPart.CalNext ? 1 : -1;
                    DateOnly shown = date.FirstOfMonth(date.AddMonths(date.Shown, by));
                    if (shown == date.Shown)
                    {
                        return false;
                    }

                    date.Shown = shown;
                    int day = Math.Min(date.DayOfMonth(date.Focus), date.DaysInMonth(shown));
                    date.Focus = date.Clamp(shown.AddDays(day - 1));
                    _renderRequested = true;
                    return false;
                }
            default:
                return false;
        }
    }

    // Picks a day: the calendar closes and focus, if it was in the calendar, goes back to the field.
    private bool PickDay(DateState date, DateOnly day)
    {
        int popup = OpenFieldPopup();
        bool inside = popup >= 0 && _focused >= 0 && IsInside(_focused, popup);
        bool changed = date.Pick(day);
        _renderRequested = true;
        if (inside)
        {
            int field = FieldOf(popup);
            SetFocus(field);
        }

        return changed;
    }

    private static DateOnly AddDays(DateOnly day, int days)
    {
        long dayNumber = (long)day.DayNumber + days;
        long clamped = Math.Clamp(dayNumber, DateOnly.MinValue.DayNumber, DateOnly.MaxValue.DayNumber);
        return DateOnly.FromDayNumber((int)clamped);
    }

    // Keys ------------------------------------------------------------------------------------------

    /// <summary>
    /// Keys for fields, before a text field sees them. A number field: Up and Down step (Page Up and Page Down ten
    /// steps), Enter reads the text. A date or colour field: Space, Enter and Alt+Down open it; Up and Down on a closed
    /// date field move a day. In the calendar: the arrows, Home, End, Page Up and Page Down (Shift: a year) move the
    /// day, Enter and Space pick it. Escape closes the popup; Tab stays in it. Returns true if the key was used;
    /// <paramref name="send"/> and the field's message if the value changed.
    /// </summary>
    public bool FieldKey(int key, KeyModifiers modifiers, double now, out bool send, out TMsg message)
    {
        send = false;
        message = default!;
        bool alt = (modifiers & KeyModifiers.Alt) != 0;
        bool shift = (modifiers & KeyModifiers.Shift) != 0;
        bool plain = (modifiers & (KeyModifiers.Ctrl | KeyModifiers.Alt | KeyModifiers.Meta)) == 0;
        int popup = OpenFieldPopup();
        if (popup >= 0)
        {
            bool altUpFromDay = alt && key == Keys.Up && _focused >= 0 && _nodes[_focused].Part == ControlPart.CalDay;
            if (key == Keys.Escape || altUpFromDay)
            {
                _now = now;
                LastCommands = 0;
                CloseFieldPopup(popup, focusField: true);
                return true;
            }
            // Opened with the pointer, nothing in it has focus: the keys that move go to the day, or the square.
            bool moves = key is Keys.Up
                or Keys.Down
                or Keys.Left
                or Keys.Right
                or Keys.PageUp
                or Keys.PageDown
                or Keys.Home
                or Keys.End;
            if (plain && moves && (_focused < 0 || !IsInside(_focused, popup)))
            {
                _now = now;
                LastCommands = 0;
                var field = (IFieldPopup)_controls[popup]!;
                field.OpenedByKey = true;
                FieldOpened(popup);
                return true;
            }

            if (key == Keys.Tab && plain && _focused >= 0 && IsInside(_focused, popup))
            {
                _now = now;
                LastCommands = 0;
                FocusNextWithin(popup, NextOutside(popup), shift);
                return true;
            }
        }

        if (_focused < 0 || !_nodes[_focused].Alive || _nodes[_focused].Disabled)
        {
            return false;
        }

        int focused = _focused;
        if (FocusedCombo is { } combo)
        {
            _now = now;
            if (ComboKey(focused, combo, key, modifiers, out send, out message))
            {
                LastCommands = 0;
                return true;
            }

            send = false;
            message = default!;
            return false;
        }

        bool activate = plain && key is Keys.Enter or Keys.KeypadEnter or Keys.Space;
        switch (_nodes[focused].Part)
        {
            case ControlPart.FieldText when _controls[focused] is NumberState number && plain:
                {
                    int steps = key switch
                    {
                        Keys.Up => 1,
                        Keys.Down => -1,
                        Keys.PageUp => 10,
                        Keys.PageDown => -10,
                        _ => 0,
                    };
                    if (steps != 0)
                    {
                        _now = now;
                        LastCommands = 0;
                        send = number.StepBy(steps);
                        message = _clicks[focused];
                        _renderRequested = true;
                        return true;
                    }

                    if (key is Keys.Enter or Keys.KeypadEnter)
                    {
                        if (number.Commit())
                        {
                            QueueMessage(_clicks[focused]);
                        }

                        _renderRequested = true;
                        return false; // Enter goes on: a dialog's default button
                    }

                    return false;
                }
            case ControlPart.FieldText
                when _controls[focused] is ColorState color && plain && key is Keys.Enter or Keys.KeypadEnter:
                send = color.Commit();
                message = _clicks[focused];
                _renderRequested = true;
                return true;
            case ControlPart.DateField or ControlPart.ColorField when _controls[focused] is IFieldPopup field:
                {
                    if (activate || (alt && key is Keys.Down or Keys.Up))
                    {
                        if (field.IsOpen)
                        {
                            return false;
                        }

                        _now = now;
                        LastCommands = 0;
                        field.Opening();
                        field.IsOpen = true;
                        field.OpenedByKey = true;
                        _renderRequested = true;
                        return true;
                    }

                    if (field is DateState date && plain && !date.IsOpen && key is Keys.Up or Keys.Down)
                    {
                        DateOnly before = date.Value;
                        date.Value = AddDays(before, key == Keys.Up ? 1 : -1);
                        send = date.Value != before;
                        message = _clicks[focused];
                        _renderRequested = send;
                        return true;
                    }

                    return false;
                }
            case ControlPart.CalDay when _controls[focused] is DateState date:
                {
                    if (!plain && !(shift && key is Keys.PageUp or Keys.PageDown))
                    {
                        return false;
                    }

                    var day = DateOnly.FromDayNumber(_nodes[focused].OptionIndex);
                    int week = ((int)day.DayOfWeek - (int)date.FirstDayOfWeek + 7) % 7;
                    DateOnly to;
                    switch (key)
                    {
                        case Keys.Enter or Keys.KeypadEnter or Keys.Space when plain:
                            _now = now;
                            LastCommands = 0;
                            send = PickDay(date, day);
                            message = _clicks[focused];
                            return true;
                        case Keys.Left:
                            to = AddDays(day, -1);
                            break;
                        case Keys.Right:
                            to = AddDays(day, 1);
                            break;
                        case Keys.Up:
                            to = AddDays(day, -7);
                            break;
                        case Keys.Down:
                            to = AddDays(day, 7);
                            break;
                        case Keys.Home:
                            to = AddDays(day, -week);
                            break;
                        case Keys.End:
                            to = AddDays(day, 6 - week);
                            break;
                        case Keys.PageUp:
                            to = shift ? date.AddYears(day, -1) : date.AddMonths(day, -1);
                            break;
                        case Keys.PageDown:
                            to = shift ? date.AddYears(day, 1) : date.AddMonths(day, 1);
                            break;
                        default:
                            return false;
                    }

                    _now = now;
                    LastCommands = 0;
                    DateOnly shown = date.Shown;
                    date.Focus = day;
                    if (!date.MoveFocus(to))
                    {
                        return true;
                    }

                    if (date.Shown != shown)
                    {
                        _pendingDay = true;
                        _renderRequested = true;
                    }
                    else
                    {
                        int cell = CalendarCell(popup >= 0 ? popup : 0, date.Focus);
                        if (cell >= 0)
                        {
                            SetFocus(cell);
                        }
                    }

                    return true;
                }
            case ControlPart.CalPrev or ControlPart.CalNext when activate:
                _now = now;
                LastCommands = 0;
                FieldClick(focused, out _);
                return true;
            default:
                return false;
        }
    }

    // The colour square's keys: Left and Right move saturation, Up and Down brightness, by 1% (Shift: 10%).
    private bool ColorPadKey(ColorState pad, int key, KeyModifiers modifiers, out bool changed, out TMsg message)
    {
        changed = false;
        message = _clicks[_focused];
        float by = (modifiers & KeyModifiers.Shift) != 0 ? 0.1f : 0.01f;
        float saturation = pad.Saturation;
        float brightness = pad.Brightness;
        switch (key)
        {
            case Keys.Right:
                saturation += by;
                break;
            case Keys.Left:
                saturation -= by;
                break;
            case Keys.Up:
                brightness += by;
                break;
            case Keys.Down:
                brightness -= by;
                break;
            case Keys.PageUp:
                brightness += 0.1f;
                break;
            case Keys.PageDown:
                brightness -= 0.1f;
                break;
            case Keys.Home:
                saturation = 0;
                break;
            case Keys.End:
                saturation = 1;
                break;
            default:
                return false;
        }

        changed = pad.SetSv(saturation, brightness);
        return true;
    }
}
