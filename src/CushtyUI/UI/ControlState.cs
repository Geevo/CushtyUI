using CushtyUI.Platform;

namespace CushtyUI;

/// <summary>
/// What a control of the app's own keeps from render to render, with the moments it can act on: keep one per control
/// and give it to its element with <c>Control(state, message)</c> every render. A stack of notices that times them out
/// while nobody is reading one is such a control: it sets <see cref="Due"/>, and holds it while
/// <see cref="Inside"/>; a number with steppers takes the arrow keys before its text does, and repeats while one is
/// held. The hooks run on the app's thread, between renders, and allocate nothing.
/// </summary>
public abstract class ControlState
{
    private bool _sent;
    private bool _redraw;
    private int _running; // hooks running: one may move the focus, which runs another
    private int? _focusPart;

    // The element tree and the element, while a hook runs.
    internal IControlHost? Host { get; private set; }

    internal int Node { get; private set; }

    private int _hovered = -1; // the element in it the pointer is over

    /// <summary>When <see cref="OnTimer"/> runs, on the window's clock; infinity, as at first, for never.</summary>
    public double Due { get; protected set; } = double.PositiveInfinity;

    /// <summary>The window's clock as the hook runs, in seconds.</summary>
    protected double Now { get; private set; }

    /// <summary>The pointer is over the control's element or something in it, or the focus is in it.</summary>
    protected bool Inside { get; private set; }

    /// <summary>The focus is on the control's element or something in it.</summary>
    protected bool Focused { get; private set; }

    /// <summary>
    /// The part with the focus: the number given with <c>ClickPart</c> to the focused element, or to what it's in. Null
    /// when the focus is elsewhere, or in none of the parts.
    /// </summary>
    protected int? FocusedPart { get; private set; }

    /// <summary>The pointer is over something in the control that can be clicked, one of its parts or not.</summary>
    protected bool Hovered => _hovered >= 0;

    /// <summary>
    /// The part the pointer is over, as <see cref="FocusedPart"/> is the one with the focus; null when it's elsewhere,
    /// or over none of the parts.
    /// </summary>
    protected int? HoveredPart { get; private set; }

    /// <summary>The first part that is open (<c>Expanded(true)</c>), or null: the title whose menu shows.</summary>
    protected int? ExpandedPart => Host?.ExpandedPart(Node);

    /// <summary>From <see cref="OnClick"/>: a key or a screen reader clicked, not the pointer.</summary>
    protected bool ClickedByKey { get; private set; }

    /// <summary>The part being pressed, from an <see cref="OnPress"/> that took it until its release.</summary>
    protected int? Held { get; private set; }

    /// <summary>From <see cref="OnPress"/>: 2 for the second press of a double click, and so on.</summary>
    protected int Clicks { get; private set; } = 1;

    /// <summary>
    /// The part being dragged (<c>Draggable</c>), from when the pointer has moved off with it until it's let go; null
    /// otherwise.
    /// </summary>
    protected int? DraggedPart { get; private set; }

    internal void SetDragged(int? part) => DraggedPart = part;

    /// <summary>
    /// The window was rendered with the control in it: what the app changed meanwhile is known now.
    /// </summary>
    protected virtual void OnRendered()
    {
    }

    /// <summary><see cref="Inside"/> changed.</summary>
    protected virtual void OnInside()
    {
    }

    /// <summary>
    /// The pointer moved onto something else that can be clicked in the control, or off all of it:
    /// <see cref="Hovered"/> and <see cref="HoveredPart"/> say what it's over now.
    /// </summary>
    protected virtual void OnHover()
    {
    }

    /// <summary>
    /// <see cref="Focused"/> or <see cref="FocusedPart"/> changed, as it does: a field reads what was typed when the
    /// focus goes.
    /// </summary>
    protected virtual void OnFocus()
    {
    }

    /// <summary>
    /// A key was pressed with the focus in the control or its popup (<c>ControlPopup</c>) open, before a text field or
    /// anything else in it sees it. Return true for one the control used: it goes no further.
    /// </summary>
    protected virtual bool OnKey(int key, KeyModifiers modifiers) => false;

    /// <summary>
    /// A key no one took, with the focus in the control or its popup open: not a text field, nor an <c>OnKey</c> or a
    /// shortcut of the page's. It's where a control's keys belong when a page may want them for itself: the arrows on a
    /// closed dropdown. Return true for one the control used.
    /// </summary>
    protected virtual bool OnUnusedKey(int key, KeyModifiers modifiers) => false;

    /// <summary>
    /// Text was typed or pasted and is about to go into a text field in the control. Return true for text the control
    /// has dealt with, what's left of it put in the field or not: a comma that makes a chip of what's before it.
    /// </summary>
    protected virtual bool OnTyping(ReadOnlySpan<char> text) => false;

    /// <summary>
    /// The text of a field in the control was edited: typed, pasted, undone or set by a screen reader. Not when the app
    /// or the control sets it.
    /// </summary>
    protected virtual void OnEdited()
    {
    }

    /// <summary>
    /// The caret or the selection of the field with the focus in the control moved with no edit: by a key, a press or
    /// a drag. A window isn't described again for that; a control that shows something of where the caret is asks for
    /// it (<see cref="Redraw"/>) when that changes, as an editor lighting the bracket that matches the one there.
    /// </summary>
    protected virtual void OnCaretMoved()
    {
    }

    /// <summary>
    /// With the focus in the control, a press landed outside it, and goes on to what it landed on: a list of
    /// suggestions closes.
    /// </summary>
    protected virtual void OnPressOutside()
    {
    }

    /// <summary>
    /// A screen reader asked for the element in it that has <c>Expanded</c> to open or close. Return true if the
    /// control did; otherwise it's clicked when that would change it. <paramref name="part"/> is the part it is, or
    /// is in; null for none.
    /// </summary>
    protected virtual bool OnExpand(int? part, bool expand) => false;

    /// <summary>
    /// The element in it made with <c>ClickPart(part)</c> was pressed. Return true to take the press: the focus stays
    /// where it is, unless this moves it, no click comes of it, and <see cref="Held"/> is the part until
    /// <see cref="OnRelease"/>.
    /// </summary>
    protected virtual bool OnPress(int part) => false;

    /// <summary>
    /// The press <see cref="OnPress"/> took is over: released, or its element gone or disabled meanwhile.
    /// </summary>
    protected virtual void OnRelease()
    {
    }

    /// <summary>
    /// What was being dragged was let go over an element in the control that takes it (<c>OnDrop</c>), which is or is
    /// in <paramref name="part"/>, among that element's children at <paramref name="slot"/>, -1 for nowhere among
    /// them: one of its own parts if <see cref="DraggedPart"/> is set. The element's own message comes after.
    /// </summary>
    protected virtual void OnDrop(int? part, int slot)
    {
    }

    /// <summary>
    /// A screen reader set the value of the element in it that has one (<c>Value</c>). Return true if the control
    /// takes it.
    /// </summary>
    protected virtual bool OnSetValue(double value) => false;

    /// <summary>
    /// What a screen reader calls the element made with <c>ClickPart(part)</c>, unless it has a <c>Label</c>: asked for
    /// as one reads it, so a name worked out from values is made only then. Null for its own text.
    /// </summary>
    protected virtual string? NameOf(int part) => null;

    internal string? ReadName(int part) => NameOf(part);

    /// <summary>The control's popup (<c>ControlPopup</c>) has just opened: the focus may go into it.</summary>
    protected virtual void OnOpened()
    {
    }

    /// <summary>
    /// Escape, or a press outside the control's open popup, the control itself included: it should close, by not
    /// being described next time. The focus has already gone from it, back to the control after Escape.
    /// </summary>
    protected virtual void OnDismiss()
    {
    }

    /// <summary>The clock reached <see cref="Due"/>. It runs again while that stays in the past.</summary>
    protected virtual void OnTimer()
    {
    }

    /// <summary>
    /// The element in it made with <c>ClickPart(part)</c> was clicked, pressed with a key or by a screen reader. That
    /// element's own <c>OnClick</c> message comes after.
    /// </summary>
    protected virtual void OnClick(int part)
    {
    }

    /// <summary>
    /// The window is about to use this state for another element, one it made itself (<c>Control&lt;T&gt;()</c>) whose
    /// element has gone: what the control keeps goes back to how a new one has it.
    /// </summary>
    protected virtual void OnReset()
    {
    }

    /// <summary>From a hook: sends the control's message.</summary>
    protected void Send() => _sent = true;

    /// <summary>
    /// From a hook: sends <paramref name="message"/>, one of the window's, in place of the control's own: a palette's
    /// command.
    /// </summary>
    protected void Send<TMsg>(TMsg message) where TMsg : struct
    {
        if (Host is not IControlHost<TMsg> host)
        {
            throw new InvalidOperationException(
                $"A {typeof(TMsg).Name} can be sent only from a hook, in a window whose messages it is one of.");
        }

        host.Send(message);
    }

    /// <summary>
    /// From a hook: scrolls the element made with <c>ClickPart(part)</c> into view, the focus staying where it is.
    /// </summary>
    protected void RevealPart(int part) => Host?.RevealPart(Node, part);

    /// <summary>From a hook: scrolls the control's virtual list so that <paramref name="row"/> shows.</summary>
    protected void RevealRow(int row) => Host?.RevealRow(Node, row);

    /// <summary>From a hook: the control's virtual list is at its top at once, its rows found anew.</summary>
    protected void ScrollToTop() => Host?.ScrollToTop(Node);

    /// <summary>
    /// From <see cref="OnKey"/>: whether Escape does something more if the control doesn't take it, a command the page
    /// binds to it on the control or around it, or closing the dialog or menu the control is in.
    /// </summary>
    protected bool EscapeGoesOn => Host?.EscapeGoesOn() ?? false;

    /// <summary>From a hook: describes the window again without a message.</summary>
    protected void Redraw() => _redraw = true;

    /// <summary>
    /// From a hook: moves the focus to the control's <c>MainPart()</c>, or to its element if it has none.
    /// </summary>
    protected void FocusMainPart() => Host?.FocusMainPart(Node);

    /// <summary>
    /// From a hook: moves the focus to the element made with <c>ClickPart(part)</c>, once the window is described again
    /// if the hook asks for that too: a day in the month just turned to.
    /// </summary>
    protected void FocusPart(int part) => _focusPart = part;

    /// <summary>
    /// From a hook: moves the focus to the next element in the control whose text starts with
    /// <paramref name="letter"/>, round from the last to the first: a letter typed in a menu.
    /// </summary>
    protected void FocusLetter(char letter) => Host?.FocusLetter(Node, letter);

    /// <summary>From a hook: clicks the element made with <c>ClickPart(part)</c>, as a key on it would.</summary>
    protected void ClickOn(int part) => Host?.Click(Node, part);

    /// <summary>
    /// From a hook: sends the <c>OnDismiss</c> of the popup open in the element made with <c>ClickPart(part)</c>. False
    /// if there is none.
    /// </summary>
    protected bool DismissPart(int part) => Host?.Dismiss(Node, part) ?? false;

    /// <summary>
    /// The part after <paramref name="from"/> that can have the focus, or before it with a <paramref name="step"/> of
    /// -1; from null, the first, or the last. Null past the end.
    /// </summary>
    protected int? PartAfter(int? from, int step) => Host?.PartAfter(Node, from, step);

    /// <summary>Whether a part is open (<c>Expanded</c>), or null for one that doesn't open.</summary>
    protected bool? IsExpanded(int part) => Host?.IsExpanded(Node, part);

    /// <summary>From a hook: where the element made with <c>ClickPart(part)</c> is in the window, as shown.</summary>
    protected RectF BoundsOf(int part) => Host?.BoundsOf(Node, part) ?? default;

    /// <summary>
    /// From a hook: how wide the element made with <c>ClickPart(part)</c> would be to show all in it on one line.
    /// </summary>
    protected float NaturalWidthOf(int part) => Host?.NaturalWidthOf(Node, part) ?? 0;

    // As a new one, for another element.
    internal void Reset()
    {
        Due = double.PositiveInfinity;
        Inside = Focused = ClickedByKey = false;
        FocusedPart = HoveredPart = Held = DraggedPart = null;
        _hovered = -1;
        OnReset();
    }

    internal void FireRendered(IControlHost host, int node, bool inside, bool focused, int? focusedPart)
    {
        Begin(host, node);
        Inside = inside;
        Focused = focused;
        FocusedPart = focusedPart;
        OnRendered();
        End();
    }

    internal void FireInside(IControlHost host, int node, bool inside)
    {
        if (inside == Inside)
        {
            return;
        }

        Begin(host, node);
        Inside = inside;
        OnInside();
        End();
    }

    internal void FireHover(IControlHost host, int node, int hovered, int? hoveredPart)
    {
        if (hovered == _hovered)
        {
            return;
        }

        Begin(host, node);
        _hovered = hovered;
        HoveredPart = hoveredPart;
        OnHover();
        End();
    }

    internal void FireFocus(IControlHost host, int node, bool focused, int? focusedPart)
    {
        if (focused == Focused && focusedPart == FocusedPart)
        {
            return;
        }

        Begin(host, node);
        Focused = focused;
        FocusedPart = focusedPart;
        OnFocus();
        End();
    }

    internal bool FireKey(IControlHost host, int node, int key, KeyModifiers modifiers)
    {
        Begin(host, node);
        bool used = OnKey(key, modifiers);
        End();
        return used;
    }

    internal bool FireUnusedKey(IControlHost host, int node, int key, KeyModifiers modifiers)
    {
        Begin(host, node);
        bool used = OnUnusedKey(key, modifiers);
        End();
        return used;
    }

    internal bool FireTyping(IControlHost host, int node, ReadOnlySpan<char> text)
    {
        Begin(host, node);
        bool used = OnTyping(text);
        End();
        return used;
    }

    internal void FireEdited(IControlHost host, int node)
    {
        Begin(host, node);
        OnEdited();
        End();
    }

    internal void FireCaretMoved(IControlHost host, int node)
    {
        Begin(host, node);
        OnCaretMoved();
        End();
    }

    internal void FirePressOutside(IControlHost host, int node)
    {
        Begin(host, node);
        OnPressOutside();
        End();
    }

    internal bool FireExpand(IControlHost host, int node, int? part, bool expand)
    {
        Begin(host, node);
        bool done = OnExpand(part, expand);
        End();
        return done;
    }

    internal bool FirePress(IControlHost host, int node, int part, int clicks)
    {
        Begin(host, node);
        Clicks = clicks;
        Held = part;
        bool taken = OnPress(part);
        if (!taken)
        {
            Held = null;
        }

        End();
        return taken;
    }

    internal void FireDrop(IControlHost host, int node, int? part, int slot)
    {
        Begin(host, node);
        OnDrop(part, slot);
        End();
    }

    internal void FireRelease(IControlHost host, int node)
    {
        Begin(host, node);
        Held = null;
        OnRelease();
        End();
    }

    internal bool FireSetValue(IControlHost host, int node, double value)
    {
        Begin(host, node);
        bool taken = OnSetValue(value);
        End();
        return taken;
    }

    internal void FireTimer(IControlHost host, int node)
    {
        Begin(host, node);
        OnTimer();
        End();
    }

    internal void FireOpened(IControlHost host, int node)
    {
        Begin(host, node);
        OnOpened();
        End();
    }

    internal void FireDismiss(IControlHost host, int node)
    {
        Begin(host, node);
        OnDismiss();
        End();
    }

    internal void FireClick(IControlHost host, int node, int part, bool byKey)
    {
        Begin(host, node);
        ClickedByKey = byKey;
        OnClick(part);
        End();
    }

    internal void Begin(IControlHost host, int node)
    {
        _running++;
        Host = host;
        Node = node;
        Now = host.Now;
    }

    // What the hooks asked for is done once the outermost is over.
    internal void End()
    {
        _running--;
        if (_running > 0)
        {
            return;
        }

        bool send = _sent;
        bool redraw = _redraw;
        _sent = _redraw = false;
        IControlHost host = Host!;
        Host = null;
        int? focusPart = _focusPart;
        _focusPart = null;
        host.AfterHook(Node, send, redraw);
        if (focusPart is { } part)
        {
            host.FocusPart(Node, part, afterRender: send || redraw);
        }
    }
}

// What a control's hooks reach of the element tree they run in.
internal interface IControlHost
{
    double Now { get; }

    void AfterHook(int node, bool send, bool redraw);

    void FocusMainPart(int node);

    void FocusPart(int node, int part, bool afterRender);

    void FocusLetter(int node, char letter);

    void Click(int node, int part);

    bool Dismiss(int node, int part);

    int? PartAfter(int node, int? from, int step);

    int? ExpandedPart(int node);

    bool? IsExpanded(int node, int part);

    void RevealPart(int node, int part);

    void RevealRow(int node, int row);

    void ScrollToTop(int node);

    bool EscapeGoesOn();

    void MoveToRow(int node, int row, int cell, bool centred);

    int RowsInView(int node);

    float WidestCell(int node, int place);

    float NaturalWidthOf(int node, int part);

    RectF BoundsOf(int node, int part);
}

internal interface IControlHost<TMsg> : IControlHost where TMsg : struct
{
    void Send(TMsg message);
}

// The kind of state an element asked the window to keep for it (Control<T>()).
internal abstract class ControlKind
{
    public abstract ControlState Make();

    public abstract bool Is(ControlState state);
}

internal sealed class ControlKind<T> : ControlKind where T : ControlState, new()
{
    public static readonly ControlKind<T> Instance = new();

    public override ControlState Make() => new T();

    public override bool Is(ControlState state) => state.GetType() == typeof(T);
}
