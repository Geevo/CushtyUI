using System.Numerics;
using CushtyUI.Platform;

namespace CushtyUI;

// The input an app's own controls take: one state object per handler, kept by the app from render to render, filled
// in by the element tree just before the handler's message is delivered. Each has a virtual hook that runs first;
// a control written as a subclass keeps its logic with its state, as the built-in slider and splitter do.

/// <summary>Where a pointer drag is: pressed, moving with the button held, or released.</summary>
public enum DragPhase : byte
{
    /// <summary>The button went down on it.</summary>
    Down,
    /// <summary>The pointer moved with the button held.</summary>
    Move,
    /// <summary>The button was let go: the drag is over.</summary>
    Up,
}

/// <summary>
/// A press, the moves while held and the release on an element with <c>OnDrag</c>. Keep one per control (app state,
/// passed on every render). The element holds the pointer from press to release: nothing else hovers or scrolls
/// meanwhile. Moves are delivered at most once per presented frame, the last one winning.
/// </summary>
public class PointerDrag
{
    private readonly int _buttons;

    /// <summary>Takes presses of the main button, including a touch.</summary>
    public PointerDrag() : this(PointerButton.Left) { }

    /// <summary>
    /// Takes presses of the given buttons. A press it takes starts a drag in place of the button's usual action,
    /// such as opening a context menu or scrolling with the middle button. A control inside keeps the presses it
    /// answers itself: its click, its middle click, its context menu.
    /// </summary>
    public PointerDrag(params ReadOnlySpan<PointerButton> buttons)
    {
        foreach (PointerButton button in buttons)
        {
            _buttons |= 1 << (int)button;
        }
    }

    internal bool Takes(PointerButton button) => button != PointerButton.None && (_buttons & (1 << (int)button)) != 0;

    /// <summary>Down, Move or Up; Up until the first press, so a drag never pressed isn't held.</summary>
    public DragPhase Phase { get; internal set; } = DragPhase.Up;

    /// <summary>
    /// The pointer in the element's own space (0,0 is its top left; transforms such as a rotation are undone).
    /// </summary>
    public Vector2 Point { get; internal set; }

    /// <summary>The pointer in the window, in logical px.</summary>
    public Vector2 WindowPoint { get; internal set; }

    /// <summary>Where the press was, in the element's own space.</summary>
    public Vector2 StartPoint { get; internal set; }

    /// <summary>Where the press was, in the window.</summary>
    public Vector2 StartWindowPoint { get; internal set; }

    /// <summary>How far the pointer has gone since the press, in window px.</summary>
    public Vector2 Travel => WindowPoint - StartWindowPoint;

    /// <summary>The element's size as presented.</summary>
    public Vector2 Size { get; internal set; }

    /// <summary>
    /// The element is laid out right to left, as in Arabic: its start, where a slider's least value is, on the right.
    /// </summary>
    public bool RightToLeft { get; internal set; }

    /// <summary>
    /// How far the pointer is from the element's start, along it: <see cref="Point"/>'s x, or its distance from the
    /// right edge right to left. A slider's value goes by it.
    /// </summary>
    public float Along => RightToLeft ? Size.X - Point.X : Point.X;

    /// <summary>The element's rectangle in the window when it was pressed.</summary>
    public RectF Bounds { get; internal set; }

    /// <summary>1 for a single press, 2 for the second of a double click, and so on.</summary>
    public int Clicks { get; internal set; }

    /// <summary>The button that started the drag, kept through Up or cancellation. None before a press.</summary>
    public PointerButton Button { get; internal set; }

    /// <summary>Modifier keys held at the press.</summary>
    public KeyModifiers Modifiers { get; internal set; }

    /// <summary>
    /// On Up: the drag was given up (Escape, the window lost the pointer, or the element went, was disabled or had a
    /// modal opened over it), not released over the window.
    /// </summary>
    public bool Cancelled { get; internal set; }

    /// <summary>True from the press until the release.</summary>
    public bool Held => Phase != DragPhase.Up;

    /// <summary>
    /// Runs after the fields are filled, before the message goes to <c>Update</c>. Return false to send no message
    /// (nothing changed). The default sends every press, move and release.
    /// </summary>
    protected virtual bool OnDrag() => true;

    /// <summary>
    /// From <see cref="OnDrag"/>: describe the window again without sending a message, for a look that follows the
    /// hold itself (a slider's knob turning to a droplet while held) rather than the app's state.
    /// </summary>
    protected void Redraw() => _redraw = true;

    private bool _redraw;

    internal bool Fire(out bool redraw)
    {
        _redraw = false;
        bool deliver = OnDrag();
        redraw = _redraw;
        return deliver;
    }
}

/// <summary>
/// A key pressed while an element with <c>OnKey</c>, or something inside it, has the focus. The innermost handler
/// runs first, then its ancestors', then shortcuts and the app's <c>OnKeyDown</c>. A key counts as handled unless
/// <c>Update</c> (or <see cref="OnKey"/>) sets <see cref="Handled"/> to false: then it goes on to the next one.
/// Tab and Shift+Tab always move the focus and never come here, so a control can't trap it.
/// </summary>
public class KeyState
{
    /// <summary>The key (<see cref="Keys"/>).</summary>
    public int Key { get; internal set; }

    /// <summary>The modifier keys held with it.</summary>
    public KeyModifiers Modifiers { get; internal set; }

    /// <summary>Held down: the system is repeating it.</summary>
    public bool Repeat { get; internal set; }

    /// <summary>True when the message is delivered; set it to false to pass the key on.</summary>
    public bool Handled { get; set; }

    /// <summary>True when this is <paramref name="key"/> with exactly <paramref name="modifiers"/>.</summary>
    public bool Is(int key, KeyModifiers modifiers = KeyModifiers.None) => Key == key && Modifiers == modifiers;

    /// <summary>
    /// Runs after the fields are filled, before the message goes to <c>Update</c>. Return false for a key this control
    /// doesn't use: no message is sent and the key goes on.
    /// </summary>
    protected virtual bool OnKey() => true;

    internal bool Fire() => OnKey();
}

/// <summary>
/// Text typed into an element with <c>OnText</c>: what the keyboard (or an input method) committed, as a text field
/// would have taken it. A terminal turns it into what it sends its program.
/// </summary>
public class TextState
{
    private char[] _chars = new char[16];
    private int _length;

    /// <summary>The characters typed, valid until the next text arrives.</summary>
    public ReadOnlySpan<char> Text => _chars.AsSpan(0, _length);

    internal void Set(ReadOnlySpan<char> text)
    {
        if (_chars.Length < text.Length)
        {
            _chars = new char[Math.Max(text.Length, _chars.Length * 2)];
        }

        text.CopyTo(_chars);
        _length = text.Length;
    }
}

/// <summary>
/// A move by steps on an element with <c>OnStep</c>: the arrow keys (one step), Page Up and Page Down (ten),
/// Home and End (to the start or the end), or a screen reader's increment, decrement or value.
/// </summary>
public class StepState
{
    /// <summary>
    /// Steps to move: positive towards the end (right, up, or down on a vertical stepper), negative back.
    /// </summary>
    public int Steps { get; internal set; }

    /// <summary>Home: go to the start.</summary>
    public bool ToStart { get; internal set; }

    /// <summary>End: go to the end.</summary>
    public bool ToEnd { get; internal set; }

    /// <summary>
    /// The value a screen reader asked for, or NaN (keys and increments). <see cref="Steps"/> is the same move in whole
    /// steps.
    /// </summary>
    public double Target { get; internal set; }

    /// <summary>Modifier keys held (Shift may mean a finer step).</summary>
    public KeyModifiers Modifiers { get; internal set; }

    /// <summary>
    /// The new value for a control that keeps one between <paramref name="min"/> and <paramref name="max"/>,
    /// moving by <paramref name="step"/>: the target if a screen reader set one, otherwise the steps, clamped.
    /// </summary>
    public double Apply(double value, double min, double max, double step)
    {
        double result;
        if (ToStart)
        {
            result = min;
        }
        else if (ToEnd)
        {
            result = max;
        }
        else if (!double.IsNaN(Target))
        {
            result = Target;
        }
        else
        {
            result = value + (Steps * step);
        }

        return Math.Clamp(result, min, Math.Max(min, max));
    }

    /// <summary>
    /// Runs after the fields are filled, before the message goes to <c>Update</c>. Return false to send no message
    /// (nothing changed). The key is used either way.
    /// </summary>
    protected virtual bool OnStep() => true;

    internal bool Fire() => OnStep();
}

/// <summary>
/// The pointer moving over an element with <c>OnPointerMove</c> (at most once a frame), and leaving it.
/// </summary>
public class PointerState
{
    /// <summary>The pointer in the element's own space.</summary>
    public Vector2 Point { get; internal set; }

    /// <summary>The pointer in the window.</summary>
    public Vector2 WindowPoint { get; internal set; }

    /// <summary>The element's size as presented.</summary>
    public Vector2 Size { get; internal set; }

    /// <summary>False once, when the pointer has left the element.</summary>
    public bool Inside { get; internal set; }

    /// <summary>Runs before the message goes to <c>Update</c>; return false to send none.</summary>
    protected virtual bool OnPointerMove() => true;

    internal bool Fire() => OnPointerMove();
}

/// <summary>
/// A mouse wheel or touchpad scroll over an element with <c>OnWheel</c>. Pass <paramref name="accept"/> to take only
/// matching wheel events (for example, <c>Ctrl+wheel</c> for zoom or horizontal deltas for pan) and let the rest bubble
/// to the scroll container around the element.
/// </summary>
public class WheelState(Func<WheelState, bool>? accept = null)
{
    /// <summary>The scroll in logical px (positive: content moves up, as for a scroll container).</summary>
    public Vector2 Delta { get; internal set; }

    /// <summary>The pointer in the element's own space.</summary>
    public Vector2 Point { get; internal set; }

    /// <summary>The modifier keys held: a page zooms on Ctrl and the wheel.</summary>
    public KeyModifiers Modifiers { get; internal set; }

    /// <summary>
    /// Runs before the message goes to <c>Update</c>. Return false to leave the wheel to the scroll container
    /// around the element (no message is sent).
    /// </summary>
    protected virtual bool OnWheel() => accept is null || accept(this);

    internal bool Fire() => OnWheel();
}

/// <summary>
/// An element's input handlers and what a screen reader reads of it, kept by the builder and the tree.
/// </summary>
internal struct InputDesc<TMsg> where TMsg : struct
{
    public bool Focusable;
    public bool Unfocusable;         // Focusable(false): no Tab stop and no press focuses it, a click or not
    public bool KeepsFocus;          // a press here leaves the focus where it is
    public int TabIndex;
    public bool TabGroup;            // the tab indices inside count among themselves
    public KeyState? Key;
    public TMsg KeyMessage;
    public int KeyBindings;          // the first of OnKey(key, ...)'s bindings in the render's pool, its index + 1
    public TextState? Text;
    public TMsg TextMessage;
    public PointerDrag? Drag;
    public TMsg DragMessage;
    public StepState? Step;
    public TMsg StepMessage;
    // 0 both (right and up increase), 1 Row (left and right), 2 Column (up and down, down increases)
    public byte StepAxis;
    public PointerState? Move;
    public TMsg MoveMessage;
    public WheelState? Wheel;
    public TMsg WheelMessage;
    public bool HasDoubleClick;
    public TMsg DoubleClick;
    public bool HasFocusChange;
    public TMsg FocusChange;
    public bool HasCursor;
    public PointerCursor Cursor;
    public bool HasValue;
    public double Value, Min, Max, ValueStep;
    public string? ValueText;
    public byte Checked;             // 0 not said, 1 false, 2 true, 3 mixed
    public byte Expanded;            // 0 not said, 1 collapsed, 2 expanded
    public byte Selected;            // 0 not said, 1 false, 2 true
    public LayoutState? Layout;      // places the element's children
    public IValueSource? LiveValue;  // the value read when asked, in place of Value
    public ControlState? Control;    // a control of the app's own
    public TMsg ControlMessage;
    public ControlKind? ControlKind; // the state is the window's to keep, not the app's
    public int PartsMade;            // the parts in it that ClickPart() has numbered
    public int? ClickPart;           // what a click on it tells the control round it
    public bool ClickIsQuiet;        // a click is for the control only: no message
    public bool NoPressFocus;        // a press leaves nothing with the focus
    public KeyChord FocusKey;        // moves the focus into it from anywhere in the window
    public bool FocusesLast;         // into the last of its children that takes it, not the first

    /// <summary>
    /// Tab reaches it, or a press focuses it. OnKey alone doesn't: a container can take its children's keys.
    /// </summary>
    public readonly bool TakesFocus => !Unfocusable && (Focusable || Step != null);
}
