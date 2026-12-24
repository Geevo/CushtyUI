using System.Numerics;
using CushtyUI.Imaging;
using CushtyUI.Platform;

namespace CushtyUI;

// What a custom control is made with: focus, keys, the pointer, drags and drops, steps, its value and state, its
// tooltip, and how its parts hand their names, keys and clicks to the control they are in.
public readonly partial struct Element<TMsg> where TMsg : struct
{
    /// <summary>
    /// Where Tab enters the group of items it's in (<see cref="RovingFocus"/>), in place of the selected item or the
    /// first: the day the keyboard was on in a calendar.
    /// </summary>
    public Element<TMsg> RovingStart(bool starts = true)
    {
        ControlPart.RovingStart = starts;
        return this;
    }

    /// <summary>Configures roving-tabindex arrow-key navigation across this container's items.</summary>
    public Element<TMsg> RovingFocus(Roving kind)
    {
        ControlPart.Roving = kind;
        return this;
    }

    /// <summary>
    /// Marks this element as its container's selection indicator: layout places it under (or, on a droplet tab
    /// list or segmented track, over) the selected item and it springs from one to the next. It takes no room
    /// among its siblings. Make it the container's first child.
    /// </summary>
    public Element<TMsg> SelectionIndicator(bool indicator = true)
    {
        ControlPart.TabIndicator = indicator;
        return this;
    }

    /// <summary>
    /// On a tab list: how it and its tabs look. A droplet's selection indicator covers the whole selected tab, as a
    /// segmented control's pill does, rather than underlining it.
    /// </summary>
    public Element<TMsg> TabList(TabLook look)
    {
        ControlPart.TabLook = look;
        ControlPart.Droplet = look == CushtyUI.TabLook.Droplet;
        return this;
    }

    /// <summary>Controls whether a popup matches its anchor's width.</summary>
    public Element<TMsg> MatchAnchorWidth(bool match = true)
    {
        OverlayPart.MatchAnchorWidth = match;
        return this;
    }

    /// <summary>Marks a custom-frame caption button's window action (minimize, maximize, close, menu).</summary>
    public Element<TMsg> WindowCaption(WindowPart part)
    {
        DragPart.WindowPart = part;
        return this;
    }

    /// <summary>
    /// A click on this tells <paramref name="target"/> <paramref name="part"/> before its message is sent, for a
    /// message that many elements share: which link of a text it was. It takes the place of a <see cref="Tag"/>.
    /// </summary>
    public Element<TMsg> TellsClick(IClickTarget target, int part = 0)
    {
        ref ElementDesc<TMsg> desc = ref Desc;
        ref ControlDesc control = ref _ui.Controls.Of(ref desc.Control, ref desc.Parts);
        control.TellsClick = true;
        control.State = target;
        control.OptionIndex = part;
        return this;
    }

    /// <summary>
    /// An object a control puts on an element of its own to know it by while the window is described: read back from
    /// the element (<see cref="TagObject"/>) or, by what is made in it, from <see cref="Ui{TMsg}.Parent"/>.
    /// </summary>
    public Element<TMsg> Tag(object? tag)
    {
        ControlPart.State = tag;
        return this;
    }

    /// <summary>
    /// For a <c>TextField</c>: Escape empties it, an edit its <c>OnChange</c> hears, and leaves it only when there is
    /// nothing to clear. A key the page binds to Escape comes first.
    /// </summary>
    public Element<TMsg> EscapeClears()
    {
        FieldPart.EscapeClears = true;
        return this;
    }

    /// <summary>
    /// This element stands for the control it is directly in: focusing or scrolling to the control by its id goes to
    /// this, as an expander's header. A <c>TextField</c> that does makes what it's in its box: the box has the focus
    /// ring, its name is the field's, and its <c>OnChange</c>, <c>OnKey</c> and <c>Error</c> are the field's too.
    /// </summary>
    public Element<TMsg> MainPart()
    {
        ref ElementDesc<TMsg> desc = ref Desc;
        _ui.Controls.Of(ref desc.Control, ref desc.Parts).MainPart = true;
        if (_ui.Fields[desc.Field].Editor != null)
        {
            _ui.TakeFromBox(Index);
        }

        return this;
    }

    /// <summary>
    /// The words in this element name the one it is directly in to a screen reader, unless that has a name of its own.
    /// </summary>
    public Element<TMsg> NamesParent()
    {
        SemanticsPart.NamesParent = true;
        return this;
    }

    /// <summary>
    /// A screen reader calls this element what it calls the one it is directly in, unless it has a name of its own: the
    /// divider of a named split.
    /// </summary>
    public Element<TMsg> NamedByParent()
    {
        SemanticsPart.NamedByParent = true;
        return this;
    }

    /// <summary>Grows as <c>Grow()</c>, unless the element was given a width or a share of the room already.</summary>
    public Element<TMsg> GrowUnlessSized()
    {
        ref LayoutStyle layout = ref Desc.Layout;
        if (layout.Grow == 0 && layout.Width.Kind == SizeKind.Auto)
        {
            layout.Grow = 1;
            layout.Shrink = true;
        }

        return this;
    }

    /// <summary>Masks a text field's characters as dots (for password inputs).</summary>
    public Element<TMsg> Masked(bool masked = true)
    {
        ref ElementDesc<TMsg> desc = ref Desc;
        ref FieldDesc field = ref _ui.Fields.Of(ref desc.Field, ref desc.Parts);
        field.Masked = masked;
        if (masked && field.ReadsEditor)
        {
            field.ReadsEditor = false;
            int length = field.Editor!.Text.Length;
            _ui.EnsureChars(length);
            desc.TextStart = _ui.CharCount;
            desc.TextLength = length;
            _ui.CharCount += length;
        }

        if (masked && !field.ShowsPlaceholder && desc.TextLength > 0)
        {
            _ui.Chars.AsSpan(desc.TextStart, desc.TextLength).Fill('\u2022');
        }

        return this;
    }

    /// <summary>Marks a text element or paragraph as showing placeholder text.</summary>
    public Element<TMsg> Placeholder(bool showsPlaceholder = true)
    {
        FieldPart.ShowsPlaceholder = showsPlaceholder;
        return this;
    }

    /// <summary>
    /// Sets a fallback accessible label that an explicit <c>Label</c> or <c>LabelledBy</c> overrides.
    /// </summary>
    public Element<TMsg> FallbackLabel(string? label)
    {
        ref ElementDesc<TMsg> desc = ref Desc;
        ref SemanticsDesc semantics = ref _ui.Semantics.Of(ref desc.Semantics, ref desc.Parts);
        semantics.Label = label;
        semantics.LabelIsFallback = true;
        return this;
    }

    /// <summary>
    /// Edits <paramref name="document"/>, a text of several paragraphs: the column that holds them, each a paragraph
    /// with <see cref="ShowsBlock"/>. <paramref name="changed"/> is sent as the text, the caret or the selection
    /// changes.
    /// </summary>
    public Element<TMsg> Edits(DocumentState document, TMsg changed)
    {
        ref ElementDesc<TMsg> desc = ref Desc;
        ref ControlDesc control = ref _ui.Controls.Of(ref desc.Control, ref desc.Parts);
        control.Part = DocumentPart.Document;
        control.State = document;
        control.DocumentShape = document.ShapeVersion;
        HandlersPart.Click = changed;
        return this;
    }

    /// <summary>
    /// For the element that <see cref="Edits"/> a document with links: sent when one is followed (Ctrl+click, or a
    /// screen reader's press), and when the document asks for it, as a key that edits a link does.
    /// </summary>
    public Element<TMsg> OnLink(TMsg link)
    {
        ref HandlerDesc<TMsg> handlers = ref HandlersPart;
        handlers.LinkMessage = link;
        handlers.HasLinkMessage = true;
        return this;
    }

    /// <summary>
    /// This paragraph shows block <paramref name="block"/> of the document the element around it
    /// <see cref="Edits"/>: its text, with the composition at the caret, or its <see cref="Placeholder"/>.
    /// </summary>
    public Element<TMsg> ShowsBlock(int block)
    {
        ref ElementDesc<TMsg> desc = ref Desc;
        ref ControlDesc control = ref _ui.Controls.Of(ref desc.Control, ref desc.Parts);
        control.Part = DocumentPart.Block;
        control.OptionIndex = block;
        return this;
    }

    /// <summary>
    /// Forwards <c>Id</c> calls on this element (a control's body) to its <paramref name="outer"/> element.
    /// </summary>
    public Element<TMsg> ForwardKeyTo(Element<TMsg> outer)
    {
        ScopePart.KeyTo = outer.Index + 1;
        return this;
    }

    /// <summary>
    /// Transfers this element's accessible label to <paramref name="outer"/> when this scope closes, if
    /// <paramref name="outer"/> has no label of its own.
    /// </summary>
    public Element<TMsg> ForwardLabelTo(Element<TMsg> outer)
    {
        ScopePart.LabelTo = outer.Index + 1;
        return this;
    }

    /// <summary>
    /// Declares that disposing this scope also closes its enclosing wrapper scopes up through
    /// <paramref name="outer"/>.
    /// </summary>
    public Element<TMsg> ClosesOuter(Element<TMsg> outer)
    {
        ScopePart.CloseOuter = outer.Index + 1;
        return this;
    }

    /// <summary>
    /// Runs <paramref name="finalize"/> while this element's scope is still open, right before it closes: a control
    /// adds to what the page put in it, or puts it in order (<see cref="FirstChild"/>, <see cref="MoveAfter"/>). Pass a
    /// static method group to avoid per-frame allocations. A control's own and one of the page's both run, the page's
    /// first.
    /// </summary>
    public Element<TMsg> OnClose(Action<Ui<TMsg>, Element<TMsg>> finalize)
    {
        ref ScopeDesc<TMsg> scope = ref ScopePart;
        if (scope.OnClose == null)
        {
            scope.OnClose = finalize;
        }
        else
        {
            scope.OnCloseToo = finalize;
        }

        return this;
    }

    /// <summary>The first element made in this one so far, or null.</summary>
    public Element<TMsg>? FirstChild => At(Desc.FirstChild);

    /// <summary>The element after this one in what they're in, or null.</summary>
    public Element<TMsg>? NextSibling => At(Desc.NextSibling);

    private Element<TMsg>? At(int index) => index >= 0 ? new Element<TMsg>(_ui, index) : null;

    /// <summary>
    /// Puts this element after <paramref name="sibling"/> in the element they're both in, which is open still: a close
    /// button after the actions a page added. What it is known by stays as it was.
    /// </summary>
    public Element<TMsg> MoveAfter(Element<TMsg> sibling)
    {
        _ui.MoveAfter(Index, sibling.Index);
        return this;
    }

    /// <summary>
    /// Attaches a notification <paramref name="message"/> for a stateful control without making the element itself
    /// clickable.
    /// </summary>
    public Element<TMsg> ClickMessage(TMsg message)
    {
        HandlersPart.Click = message;
        return this;
    }

    /// <summary>Forwards icon styling (<c>TextColor</c>, size) from a composite control to its inner icon.</summary>
    public Element<TMsg> ForwardIconTo(Element<TMsg> icon)
    {
        ScopePart.IconTo = icon.Index + 1;
        return this;
    }

    /// <summary>Forwards text styling (<c>TextColor</c>, <c>FontSize</c>) from a control to its label.</summary>
    public Element<TMsg> ForwardTextTo(Element<TMsg> text)
    {
        ScopePart.TextTo = text.Index + 1;
        return this;
    }

    /// <summary>
    /// Keeps the selection fill when selected so an explicit fill only applies when unselected. Turned off, a fill set
    /// while it was on applies, before or after this in the chain.
    /// </summary>
    public Element<TMsg> PreserveSelectionFill(bool preserve = true)
    {
        ControlPart.KeepsSelection = preserve;
        if (!preserve && _ui.Controls[Desc.Control].HasHeldFill)
        {
            ControlPart.HasHeldFill = false;
            Fill(_ui.Controls[Desc.Control].HeldFill);
        }

        if (!preserve && _ui.Controls[Desc.Control].HasHeldHoverFill)
        {
            ControlPart.HasHeldHoverFill = false;
            HoverFill(_ui.Controls[Desc.Control].HeldHoverFill);
        }

        return this;
    }

    /// <summary>
    /// Makes the element a Tab stop that a press focuses, with the focus ring shown for the keyboard. <c>OnStep</c>
    /// does this too; <c>OnKey</c> doesn't (a container can take the keys of what is focused inside it).
    /// <c>Focusable(false)</c> keeps it out of the focus, a box with <c>OnClick</c> too: no Tab stop, and a press on it
    /// focuses nothing of it, as a click handler on a web page's nav (a crumb bar's room between its crumbs).
    /// </summary>
    public Element<TMsg> Focusable(bool focusable = true)
    {
        InputPart.Focusable = focusable;
        InputPart.Unfocusable = !focusable;
        return this;
    }

    /// <summary>
    /// Whether a press gives this element the focus, as it does a button. Off, a press leaves nothing with the focus,
    /// and Tab still reaches it: a field whose popup has the keys once it's open.
    /// </summary>
    public Element<TMsg> FocusOnPress(bool takes = true)
    {
        InputPart.NoPressFocus = !takes;
        return this;
    }

    /// <summary>
    /// A press on this element, or on anything inside it, leaves the focus where it was: a formatting toolbar's
    /// buttons act on the editor's selection without taking the caret away. A menu opened from here gives the focus
    /// back when it closes. Keyboard users still reach the buttons with Tab.
    /// </summary>
    public Element<TMsg> KeepsFocus(bool keeps = true)
    {
        InputPart.KeepsFocus = keeps;
        return this;
    }

    /// <summary>
    /// For a <c>TextField</c> or <c>RichTextEditor</c>: misspelled words get a wavy line, checked with the app's
    /// <c>Spelling</c> checker. Only the words an edit touches are checked again, and the word being typed is left
    /// alone until the caret leaves it. Never for a password field. <c>SpellingAt</c> on the editor gives the
    /// word under a point with its suggestions, for the field's context menu.
    /// </summary>
    public Element<TMsg> Spellcheck(bool on = true)
    {
        FieldPart.Spellcheck = on;
        return this;
    }

    /// <summary>
    /// Colours stretches of a text field's text, as a highlighter colours code: each run names its colour by number
    /// in <paramref name="colors"/> (a token's kind, its colour read from the theme at render), and text in no run, or
    /// in one past the colours' end, has the field's own. The runs are in the editor's text, in order and not
    /// overlapping. The field colours the glyphs it laid out, so wrapping, scrolling and right-to-left text keep their
    /// colours and nothing is drawn twice. An edit moves text the runs don't follow: give them again for the new text.
    /// </summary>
    public Element<TMsg> TextColors(IReadOnlyList<StyledRun>? runs, ReadOnlySpan<ColorF> colors)
    {
        ref ElementDesc<TMsg> desc = ref Desc;
        ref FieldDesc field = ref _ui.Fields.Of(ref desc.Field, ref desc.Parts);
        field.ColorRuns = runs;
        field.InkStart = _ui.InkCount;
        field.InkCount = colors.Length;
        _ui.AddInks(colors);
        return this;
    }

    /// <summary>
    /// Draws a wavy line under stretches of a text field's text, as an editor marks a compiler's errors and warnings:
    /// each mark in its kind's colour from the theme (an error's, a warning's, the accent for information, success's,
    /// the muted text's for neutral). The marks are in the editor's text, and an edit moves text they don't follow:
    /// give them again for the new text. They're drawn with the field's text, scrolling and wrapping with it.
    /// </summary>
    public Element<TMsg> TextMarks(IReadOnlyList<TextMark>? marks)
    {
        FieldPart.TextMarks = marks;
        return this;
    }

    /// <summary>
    /// Highlights what a search found in a text field, behind its text in the theme's match colour, as an editor's find
    /// does: <paramref name="current"/>, an index into the matches, the one the find is on, twice as strong. The app
    /// finds them and selects or scrolls to the current one; they're drawn with the field's text, scrolling and
    /// wrapping with it, whether or not the field has the focus. An edit moves text they don't follow: give them again.
    /// </summary>
    public Element<TMsg> TextMatches(IReadOnlyList<TextMatch>? matches, int current = -1)
    {
        FieldPart.TextMatches = matches;
        FieldPart.CurrentMatch = current;
        return this;
    }

    /// <summary>
    /// Numbers a multiline text field's lines in a gutter at its left, the caret's line in the accent colour, as a
    /// code editor does. A line is the text between line breaks: one wrapped onto several rows has one number. The
    /// numbers are drawn with the field's text, scrolling with it, and aren't text: not selected, copied or read.
    /// Code runs left to right in every language, so the field does too, its gutter at the left. The gutter is added
    /// to the padding at the left; with <paramref name="inPadding"/> it goes in that padding instead, so the text
    /// starts in the same place with the numbers shown or not (as a page of the same text beside it does), the
    /// padding growing only where they don't fit with 8 px before them.
    /// </summary>
    public Element<TMsg> LineNumbers(bool on = true, bool inPadding = false)
    {
        FieldPart.LineNumbers = on;
        FieldPart.NumbersInPadding = inPadding;
        if (on)
        {
            Desc.Layout.Flow = Flow.LeftToRight;
            Desc.Text.Direction = CushtyUI.Text.TextDirection.LeftToRight;
            Desc.DirectionSet = true;
        }

        return this;
    }

    /// <summary>
    /// Tab order: elements with a positive index come first, lowest first, then the rest in document order. A
    /// negative index takes the focus from a press (or a screen reader) but Tab skips it. Makes the element focusable.
    /// </summary>
    public Element<TMsg> TabIndex(int index)
    {
        ref InputDesc<TMsg> input = ref InputPart;
        input.TabIndex = index;
        input.Focusable = true;
        return this;
    }

    /// <summary>
    /// Makes this container a tab group: the tab indices inside it order its own stops, among themselves, and the
    /// group as a whole takes its place in the order around it as one element with <paramref name="index"/> would,
    /// so a panel's <c>TabIndex(1)</c> goes first in the panel, not first on the page. Doesn't make it focusable.
    /// </summary>
    public Element<TMsg> TabGroup(int index = 0)
    {
        ref InputDesc<TMsg> input = ref InputPart;
        input.TabGroup = true;
        input.TabIndex = index;
        return this;
    }

    /// <summary>
    /// Runs <paramref name="command"/> when <paramref name="key"/>, with no modifier, is pressed while this element
    /// or anything inside it has the focus: <c>.OnKey(Keys.Enter, OpenCommand).OnKey(Keys.Escape, CloseCommand)</c>.
    /// A key it doesn't bind goes on to the elements around it, then shortcuts. <see cref="Keys.Enter"/> is the
    /// keypad's Enter too, and a held key repeats. On a single-line text field, Escape, Up, Down and Enter come here
    /// when bound (Escape otherwise leaves the field). Tab and Shift+Tab move the focus past every binding but the
    /// focused element's own: an editor binding <c>OnKey(Keys.Tab, IndentCommand)</c> keeps Tab, a keyboard trap that
    /// needs a way out, a key that unbinds it (<c>OnKey(Keys.Tab, tabMoves ? null : IndentCommand)</c>) as Ctrl+M
    /// does in VS Code. Add <c>Focusable</c> for a control that takes the focus itself; <c>OnKey(KeyState, ...)</c>
    /// sees every key, for a control reading the modifiers or the repeat.
    /// </summary>
    public Element<TMsg> OnKey(int key, TMsg command) => OnKey(key, KeyModifiers.None, command);

    /// <summary>
    /// Runs <paramref name="command"/> when <paramref name="key"/> with exactly <paramref name="modifiers"/> is
    /// pressed while this element or anything inside it has the focus, as <see cref="OnKey(int, TMsg)"/>:
    /// <c>.OnKey(Keys.Up, KeyModifiers.Alt, MoveUpCommand)</c>.
    /// </summary>
    public Element<TMsg> OnKey(int key, KeyModifiers modifiers, TMsg command) =>
        BindKey(new KeyChord(key, modifiers), command, up: false);

    private Element<TMsg> BindKey(KeyChord chord, TMsg command, bool up)
    {
        ref InputDesc<TMsg> input = ref InputPart;
        if (_ui.KeyBindingCount == _ui.KeyBindings.Length)
        {
            Array.Resize(ref _ui.KeyBindings, _ui.KeyBindingCount * 2);
        }

        _ui.KeyBindings[_ui.KeyBindingCount] = new KeyBinding<TMsg>
        {
            Up = up,
            Chord = chord,
            Message = command,
            Next = input.KeyBindings,
        };
        input.KeyBindings = ++_ui.KeyBindingCount;
        return this;
    }

    /// <summary>
    /// As <see cref="OnKey(int, TMsg)"/> when <paramref name="command"/> has one; null leaves the key unbound, to go
    /// on to the elements around: <c>.OnKey(Keys.Escape, replying ? CancelReplyCommand : null)</c>.
    /// </summary>
    public Element<TMsg> OnKey(int key, TMsg? command) =>
        command.HasValue ? OnKey(key, KeyModifiers.None, command.Value) : this;

    /// <inheritdoc cref="OnKey(int, TMsg?)"/>
    public Element<TMsg> OnKey(int key, KeyModifiers modifiers, TMsg? command) =>
        command.HasValue ? OnKey(key, modifiers, command.Value) : this;

    /// <summary>
    /// Runs <paramref name="command"/> when <paramref name="key"/> is let go, having been pressed while this element or
    /// anything inside it had the focus, with any modifiers: hold to talk is
    /// <c>.OnKey(Keys.F8, TalkCommand).OnKeyUp(Keys.F8, StopCommand)</c> (a held key repeats its <c>OnKey</c>). It runs
    /// once a press, wherever the focus has gone since, and when the window loses the keyboard with the key still
    /// down. A key a text field typed, or something inside took, isn't this element's to let go. Whether a key is
    /// down now, for a game that moves while it is, is <c>KeyHeld(Keys.Left)</c>.
    /// </summary>
    public Element<TMsg> OnKeyUp(int key, TMsg command) =>
        BindKey(new KeyChord(key, KeyModifiers.None), command, up: true);

    /// <summary>
    /// As <see cref="OnKeyUp(int, TMsg)"/> when <paramref name="command"/> has one; null binds nothing.
    /// </summary>
    public Element<TMsg> OnKeyUp(int key, TMsg? command) => command.HasValue ? OnKeyUp(key, command.Value) : this;

    /// <summary>
    /// Delivers <paramref name="message"/> for each key pressed while this element, or anything inside it, has the
    /// focus, with <paramref name="key"/> filled in: for a control that reads the modifiers or the repeat itself (a
    /// game, a terminal, a colour pad). A few keys, each with its command, are <see cref="OnKey(int, TMsg)"/>. Keys
    /// that type go to a focused text field first. Set <see cref="KeyState.Handled"/> to false in <c>Update</c> to
    /// pass a key on to the elements around this one, then shortcuts and <c>OnKeyDown</c>. On a single-line text
    /// field it also gets Escape, which otherwise leaves the field, and Up, Down and Enter.
    /// </summary>
    public Element<TMsg> OnKey(KeyState key, TMsg message)
    {
        ArgumentNullException.ThrowIfNull(key);
        ref InputDesc<TMsg> input = ref InputPart;
        input.Key = key;
        input.KeyMessage = message;
        return this;
    }

    /// <summary>
    /// Delivers <paramref name="message"/> with the text a key (or an input method) types while this element, or
    /// anything inside it that isn't a text field, has the focus, <paramref name="text"/> filled in. Text input runs
    /// while it's focused, as it does for a field: a terminal takes its typing this way, and its other keys (Enter,
    /// the arrows, Ctrl and a letter) with <see cref="OnKey"/>, passing on the keys that type. Add
    /// <c>Focusable</c> for the element to take the focus itself.
    /// </summary>
    public Element<TMsg> OnText(TextState text, TMsg message)
    {
        ArgumentNullException.ThrowIfNull(text);
        ref InputDesc<TMsg> input = ref InputPart;
        input.Text = text;
        input.TextMessage = message;
        return this;
    }

    /// <summary>
    /// Delivers <paramref name="message"/> when the element is pressed, as the pointer moves while held (at most once a
    /// frame) and when it is released or the drag is given up, with <paramref name="drag"/> filled in. The element
    /// holds the pointer meanwhile. The press also focuses it, or the nearest element round it that can be focused.
    /// With an <c>OnClick</c> too, a press that moves 4 or more is a drag and no click, even if it comes back. A press
    /// on a button or another control in it is that control's, and no drag.
    /// </summary>
    public Element<TMsg> OnDrag(PointerDrag drag, TMsg message)
    {
        ArgumentNullException.ThrowIfNull(drag);
        ref InputDesc<TMsg> input = ref InputPart;
        input.Drag = drag;
        input.DragMessage = message;
        return this;
    }

    /// <summary>
    /// Turns the arrow keys (one step), Page Up and Page Down (ten) and Home and End into <paramref name="step"/> and
    /// delivers <paramref name="message"/>; a screen reader's increment, decrement and set value come the same way.
    /// <paramref name="axis"/> limits the arrows to Left and Right (<see cref="Axis.Row"/>) or Up and Down
    /// (<see cref="Axis.Column"/>, where Down moves forward); by default Right and Up move forward. The element becomes
    /// focusable and reads as a slider unless it has another role. Give it a <c>Value</c> for the screen reader.
    /// </summary>
    public Element<TMsg> OnStep(StepState step, TMsg message, Axis? axis = null)
    {
        ArgumentNullException.ThrowIfNull(step);
        ref InputDesc<TMsg> input = ref InputPart;
        input.Step = step;
        input.StepMessage = message;
        input.StepAxis = axis switch { Axis.Row => 1, Axis.Column => 2, _ => 0 };
        return this;
    }

    /// <summary>
    /// Delivers <paramref name="message"/> as the pointer moves over the element (at most once a frame), and once when
    /// it leaves.
    /// </summary>
    public Element<TMsg> OnPointerMove(PointerState pointer, TMsg message)
    {
        ArgumentNullException.ThrowIfNull(pointer);
        ref InputDesc<TMsg> input = ref InputPart;
        input.Move = pointer;
        input.MoveMessage = message;
        return this;
    }

    /// <summary>
    /// Delivers <paramref name="message"/> for a wheel or touchpad scroll over the element, instead of scrolling what
    /// is around it.
    /// </summary>
    public Element<TMsg> OnWheel(WheelState wheel, TMsg message)
    {
        ArgumentNullException.ThrowIfNull(wheel);
        ref InputDesc<TMsg> input = ref InputPart;
        input.Wheel = wheel;
        input.WheelMessage = message;
        return this;
    }

    /// <summary>
    /// Delivers <paramref name="message"/> on the second press of a double click (the first press is a press as usual).
    /// </summary>
    public Element<TMsg> OnDoubleClick(TMsg message)
    {
        ref InputDesc<TMsg> input = ref InputPart;
        input.HasDoubleClick = true;
        input.DoubleClick = message;
        return this;
    }

    /// <summary>
    /// Delivers <paramref name="message"/> when the focus comes into this element or anything inside it from outside,
    /// and when it leaves for somewhere outside (or nowhere), as a web page's <c>focusin</c> and <c>focusout</c>:
    /// <c>FocusIsIn(key)</c> in the command says which. A path field that closes back to its crumbs on a click
    /// elsewhere takes it. A move between two things inside it sends nothing.
    /// </summary>
    public Element<TMsg> OnFocusChange(TMsg message)
    {
        ref InputDesc<TMsg> input = ref InputPart;
        input.HasFocusChange = true;
        input.FocusChange = message;
        return this;
    }

    /// <summary>
    /// Makes the element a control of the app's own, with what it keeps in <paramref name="state"/>: the element tree
    /// runs its hooks (a timer, the pointer or the focus coming in, a click on one of its parts), and
    /// <paramref name="message"/> is delivered when one of them sends it.
    /// </summary>
    public Element<TMsg> Control(ControlState state, TMsg message)
    {
        ArgumentNullException.ThrowIfNull(state);
        ref InputDesc<TMsg> input = ref InputPart;
        input.Control = state;
        input.ControlMessage = message;
        return this;
    }

    /// <summary>
    /// As <see cref="Control(ControlState, TMsg)"/>, with a <typeparamref name="T"/> that the window makes and keeps
    /// for as long as the element is there: a control with nothing in its state an app would want, as a menu's.
    /// </summary>
    public Element<TMsg> Control<T>() where T : ControlState, new()
    {
        InputPart.ControlKind = ControlKind<T>.Instance;
        return this;
    }

    /// <summary>
    /// As <see cref="ClickPart(int)"/>, numbered from 0 in the order the control's parts are made: a menu's items,
    /// which the page puts in it.
    /// </summary>
    public Element<TMsg> ClickPart()
    {
        InputPart.ClickPart = _ui.NextPartNumber();
        return this;
    }

    /// <summary>
    /// A click on this element tells the control round it which of its parts it was, as
    /// <see cref="ControlState.OnClick"/>'s <paramref name="part"/>, before the <c>OnClick</c> message is delivered: a
    /// list's remove buttons, all with one message and each its row's number.
    /// </summary>
    public Element<TMsg> ClickPart(int part)
    {
        InputPart.ClickPart = part;
        return this;
    }

    /// <summary>
    /// <paramref name="key"/>, pressed anywhere in the window, moves the focus into this element, to the first thing
    /// in it that takes it; with <paramref name="last"/>, to the first in the last of its children that has one (the
    /// newest of a stack). Pressed again it moves on to the next element with the same key, then back where the focus
    /// was: F6, which goes round a window's panes. Something focused that uses the key itself has it first.
    /// </summary>
    public Element<TMsg> FocusKey(KeyChord key, bool last = false)
    {
        ref InputDesc<TMsg> input = ref InputPart;
        input.FocusKey = key;
        input.FocusesLast = last;
        return this;
    }

    /// <summary>
    /// The pointer's shape over this element and its children (unless one sets its own), and while it is dragged.
    /// </summary>
    public Element<TMsg> Cursor(PointerCursor cursor)
    {
        ref InputDesc<TMsg> input = ref InputPart;
        input.HasCursor = true;
        input.Cursor = cursor;
        return this;
    }

    /// <summary>
    /// The value a screen reader reads, between <paramref name="min"/> and <paramref name="max"/>, moving by
    /// <paramref name="step"/> (0: a hundredth of the range). It reads as a number unless <c>ValueText</c> says it.
    /// </summary>
    public Element<TMsg> Value(double value, double min, double max, double step = 0)
    {
        ref InputDesc<TMsg> input = ref InputPart;
        input.HasValue = true;
        input.Value = value;
        input.Min = min;
        input.Max = max;
        input.ValueStep = step > 0 ? step : (max - min) / 100;
        return this;
    }

    /// <summary>
    /// The value a screen reader reads, taken from <paramref name="source"/> when it asks.
    /// </summary>
    public Element<TMsg> Value(IValueSource source)
    {
        ArgumentNullException.ThrowIfNull(source);
        ref InputDesc<TMsg> input = ref InputPart;
        input.HasValue = true;
        input.LiveValue = source;
        return this;
    }

    /// <summary>
    /// The value as words, such as "3 of 5 stars", with <c>Value</c> or alone. Keep the string in app state;
    /// don't build it here.
    /// </summary>
    public Element<TMsg> ValueText(string? text)
    {
        InputPart.ValueText = text;
        return this;
    }

    /// <summary>Read as checked, unchecked, or (null) mixed.</summary>
    public Element<TMsg> Checked(bool? isChecked)
    {
        InputPart.Checked = isChecked switch { true => 2, false => 1, null => 3 };
        return this;
    }

    /// <summary>
    /// Read as expanded or collapsed. A screen reader's expand or collapse is a click on the element when it is in the
    /// other state. Null for one with nothing to open, a tree's leaf.
    /// </summary>
    public Element<TMsg> Expanded(bool? expanded)
    {
        InputPart.Expanded = expanded switch { true => 2, false => 1, null => 0 };
        return this;
    }

    /// <summary>Read as selected or not (an option, a row, a star).</summary>
    public Element<TMsg> Selected(bool selected)
    {
        InputPart.Selected = selected ? (byte)2 : (byte)1;
        return this;
    }

    /// <summary>
    /// Sends this element's <c>OnClick</c> message when <paramref name="key"/> with exactly
    /// <paramref name="modifiers"/>
    /// is pressed anywhere in the window (not on key repeat, not while the element is disabled). While a text field
    /// has focus only chords with Ctrl, Alt or Super, or a function key, are shortcuts; while a menu is open only
    /// the menu's own shortcuts work. Reported to screen readers as the element's key binding.
    /// </summary>
    public Element<TMsg> Shortcut(int key, KeyModifiers modifiers = KeyModifiers.None)
    {
        FocusPart.Shortcut = new KeyChord(key, modifiers);
        return this;
    }

    /// <inheritdoc cref="Shortcut(int, KeyModifiers)"/>
    public Element<TMsg> Shortcut(KeyChord chord)
    {
        FocusPart.Shortcut = chord;
        return this;
    }

    /// <summary>
    /// In a window with a custom frame (<c>WindowFrame.Custom</c>), the element moves the window as the system's title
    /// bar does: dragging it moves the window, a double click maximizes or restores it, a right click opens the
    /// window menu. What inside it takes a click, focus or a drag of its own keeps it. <c>TitleBar</c>
    /// is a row with it; use it for a bar of another shape, a sidebar's top or a tab strip's empty end.
    /// </summary>
    public Element<TMsg> WindowDrag()
    {
        DragPart.WindowPart = WindowPart.TitleBar;
        return this;
    }

    /// <summary>
    /// In a window the app frames itself (<c>WindowFrame.Custom</c> or <c>None</c>), a press on the element resizes
    /// the window from <paramref name="edge"/>, as a press on the system frame's edge does: a grip in a corner, say.
    /// Nothing where the platform can't hand a resize over (<c>WindowCapabilities.Resize</c>).
    /// </summary>
    public Element<TMsg> WindowResize(FrameEdge edge)
    {
        DragPart.WindowPart = edge == FrameEdge.None
            ? WindowPart.None
            : (WindowPart)((int)WindowPart.ResizeTopLeft + (int)edge - (int)FrameEdge.TopLeft);
        return this;
    }

    /// <summary>
    /// Places a dialog this far from the window's top, centred across it, rather than in the window's middle: a
    /// command palette's place, which stays put as its results come and go. Kept <c>DialogMargin</c> from the
    /// bottom; in a window too short for it, it moves up.
    /// </summary>
    public Element<TMsg> DialogTop(float top)
    {
        OverlayPart.DialogTop = top;
        return this;
    }

    /// <summary>
    /// A dialog over the whole window, to its edges, with square corners and no border: a picture looked at alone, a
    /// slide show, a page of settings. It keeps a dialog's behaviour (the keyboard stays inside, Escape sends its
    /// <c>OnDismiss</c>) and follows the window as it's resized. Set what differs after it, a <c>Fill</c> or a
    /// <c>Pad</c>.
    /// </summary>
    public Element<TMsg> FillWindow()
    {
        OverlayPart.FillWindow = true;
        return MinWidth(0).MaxWidth(0).Radius(0).Border(0, default).Shadow(0, 0, 0, default);
    }

    /// <summary>
    /// For a <see cref="Ui{TMsg}.Popup"/> that the control round it opens and closes (<see cref="Control"/>): Escape
    /// and a press outside it run the control's <see cref="ControlState.OnDismiss"/>, its opening
    /// <see cref="ControlState.OnOpened"/>, and the keys are the control's while it's open.
    /// </summary>
    public Element<TMsg> ControlPopup()
    {
        OverlayPart.ControlPopup = true;
        HandlersPart.HasDismiss = true;
        return this;
    }

    /// <summary>
    /// On a <see cref="Ui{TMsg}.Popup"/>: a press that closes a popup opened from this one goes on to what it hit in
    /// this one, so an item is picked though a submenu was open; and so does a right click outside it where the
    /// system's menus let one through (Windows). Otherwise such a press only closes the popup.
    /// </summary>
    public Element<TMsg> PressGoesOn(bool on = true)
    {
        FocusPart.PressGoesOn = on;
        return this;
    }

    /// <summary>
    /// A press on a dialog's scrim, anywhere outside it, sends its <c>OnDismiss</c>, as a command palette or a picker
    /// closes; the press goes no further. A dialog without it is closed only by Escape or its own buttons.
    /// </summary>
    public Element<TMsg> DismissOnScrim(bool on = true)
    {
        OverlayPart.DismissOnScrim = on;
        return this;
    }

    /// <summary>
    /// The look of a dialog's scrim, the cover over the rest of the window: its colour, and how much what's under it
    /// is blurred (the sigma, as CSS's <c>backdrop-filter: blur()</c> takes it; 0: none). With reduced transparency
    /// there's no blur.
    /// </summary>
    public Element<TMsg> Scrim(ColorF fill, float blur = 0)
    {
        if (Index == 0 || !_ui.Overlays[_ui.Items[Index - 1].Overlay].Scrim)
        {
            throw new InvalidOperationException("Scrim() is for a dialog, whose scrim comes just before it.");
        }

        ref ElementDesc<TMsg> scrim = ref _ui.Items[Index - 1];
        scrim.Paint.Fill = fill;
        if (blur > 0 && !_ui.ReducedTransparency)
        {
            scrim.Paint.IsGlass = true;
            ref PaintExtras extras = ref _ui.Extras.Of(ref _ui.Items[Index - 1].Extras, ref _ui.Items[Index - 1].Parts);
            extras.Glass = new GlassStyle { Tint = fill, Blur = blur, Saturation = 1 };
            extras.GlassText = _ui.Theme.Text;
        }

        return this;
    }

    /// <summary>
    /// Makes the element a drag source: pressing on it and moving the pointer 4 px starts a drag that carries
    /// <paramref name="payload"/> (an id of the app's choosing, read back from <see cref="DragState.Payload"/>).
    /// A press that doesn't move still clicks. Not while disabled. With <paramref name="axis"/> the drag moves only
    /// that way, inside the source's parent: a tab slides along its strip, a row up and down its list.
    /// <see cref="DragState.Point"/> is then the pointer held on that line, so the preview, the target under it
    /// and the drop all follow the line, wherever the pointer goes. A null payload makes it no source: a row that may
    /// not be moved.
    /// </summary>
    public Element<TMsg> Draggable(long? payload, DragAxis axis = DragAxis.Both)
    {
        DragPart.Draggable = payload.HasValue;
        DragPart.Payload = payload ?? 0;
        DragPart.DragAxis = axis;
        return this;
    }

    /// <summary>
    /// Makes the element a drop target for drags inside the app: releasing a drag over it (or over anything in it
    /// that isn't a target itself) sends <paramref name="message"/>, with <see cref="Ui{TMsg}.Drag"/> describing
    /// the drop while <c>Update</c> runs. Not while disabled.
    /// </summary>
    public Element<TMsg> OnDrop(TMsg message)
    {
        ref HandlerDesc<TMsg> handlers = ref HandlersPart;
        handlers.Drop = message;
        handlers.HasDrop = true;
        return this;
    }

    /// <summary>
    /// <paramref name="message"/> is sent after a layout gives this element a size other than the one last reported
    /// (its first layout included): read it with <c>LaidOutBoundsOf(id)</c> to fit the content to it, as a toolbar
    /// putting what doesn't fit under More (<c>TryGetBounds</c> still gives the size on screen from before). The app
    /// describes again after it, before the frame is shown.
    /// </summary>
    public Element<TMsg> OnResize(TMsg message)
    {
        ref HandlerDesc<TMsg> handlers = ref HandlersPart;
        handlers.Resize = message;
        handlers.HasResize = true;
        return this;
    }

    /// <summary>
    /// Makes the element a target for files or text dragged in from another app: <paramref name="message"/> is sent
    /// on the drop, with <see cref="DragState.Files"/> or <see cref="DragState.Text"/> holding what was dropped. On a
    /// <see cref="Ui{TMsg}.Dialog"/>, its scrim takes them too: files let go of anywhere in the window go to it.
    /// </summary>
    public Element<TMsg> OnFileDrop(TMsg message)
    {
        ref HandlerDesc<TMsg> handlers = ref HandlersPart;
        handlers.FileDrop = message;
        handlers.HasFileDrop = true;
        if (Index > 0 && _ui.Overlays[Desc.Overlay].Modal && _ui.Overlays[_ui.Items[Index - 1].Overlay].Scrim)
        {
            ref ElementDesc<TMsg> scrim = ref _ui.Items[Index - 1];
            ref HandlerDesc<TMsg> scrimHandlers = ref _ui.Handlers.Of(ref scrim.Handlers, ref scrim.Parts);
            scrimHandlers.FileDrop = message;
            scrimHandlers.HasFileDrop = true;
        }

        return this;
    }

    /// <summary>
    /// For a <see cref="Ui{TMsg}.Popup"/>: opens at this window point (logical px) rather than beside its anchor.
    /// </summary>
    public Element<TMsg> At(float x, float y)
    {
        OverlayPart.HasPoint = true;
        OverlayPart.Point = new Vector2(x, y);
        OverlayPart.MatchAnchorWidth = false;
        return this;
    }

    /// <summary>
    /// For a <see cref="Ui{TMsg}.Popup"/>: opens at the caret of the text being typed in rather than beside its
    /// anchor, under the caret's line or over it where there's no room, and goes with the caret. Suggestions stay
    /// under the start of the word they are for with <paramref name="back"/>, how many characters before the caret that
    /// is. With no text focused it stays where it last was, or goes beside its anchor.
    /// </summary>
    /// <example>
    /// <code>
    /// using (Popup().AtCaret(back: _word.Length).OnDismiss(CloseCommand)) { ... }
    /// </code>
    /// </example>
    public Element<TMsg> AtCaret(int back = 0)
    {
        OverlayPart.AtCaret = true;
        OverlayPart.CaretBack = back;
        OverlayPart.MatchAnchorWidth = false;
        return this;
    }

    /// <summary>
    /// Turns the element and everything in it off: clicks, hover, presses, drags, typing and assistive
    /// actions are ignored, Tab skips it, it loses focus, and it is dimmed by the theme's
    /// <see cref="Theme.DisabledOpacity"/>. Tooltips still show. Reported as disabled in the semantic tree.
    /// </summary>
    public Element<TMsg> Disabled(bool disabled = true)
    {
        Desc.Disabled = disabled;
        return this;
    }

    /// <summary>
    /// Shows a value that can't be changed here, as <c>aria-readonly</c>: a checkbox ticked in a document, a switch set
    /// elsewhere. It and everything in it take no input, as <see cref="Disabled"/> does (no click, hover, press, Tab or
    /// assistive action), but keep their full colours, and a screen reader hears it read-only, not unavailable.
    /// </summary>
    public Element<TMsg> ReadOnly(bool readOnly = true)
    {
        Desc.ReadOnly = readOnly;
        return this;
    }

    /// <summary>What this element holds is still loading (skeletons stand in for it): a screen reader says so, as
    /// for <c>aria-busy</c>.</summary>
    public Element<TMsg> Busy(bool busy = true)
    {
        SemanticsPart.Busy = busy;
        return this;
    }

    /// <summary>For an <see cref="Ui{TMsg}.Image"/>: how the image is fitted into the element's box.</summary>
    public Element<TMsg> Fit(ImageFit fit)
    {
        PicturePart.Fit = fit;
        return this;
    }

    /// <summary>
    /// For an <see cref="Ui{TMsg}.Image"/> drawn larger than it is: shows its pixels as squares with sharp edges rather
    /// than smoothing between them, for pixel art, an icon being drawn or a photo zoomed right in. One drawn at its
    /// size or smaller looks the same either way.
    /// </summary>
    public Element<TMsg> Pixelated(bool pixelated = true)
    {
        PicturePart.Pixelated = pixelated;
        return this;
    }

    /// <summary>
    /// Text shown in a bubble below this element after the pointer rests on it for <c>UiApp.TooltipDelay</c>; null
    /// for none, so one only some sizes need reads <c>.Tooltip(narrow ? name : null)</c>.
    /// </summary>
    public Element<TMsg> Tooltip(string? text)
    {
        TooltipPart.Text = text;
        return this;
    }

    /// <summary>
    /// A picture shown in the tooltip bubble, fitted in a <paramref name="size"/> px square with its aspect kept, a
    /// <c>Tooltip</c> text as its caption: an image file's thumbnail, <c>.TooltipImage(_thumb).Tooltip("cat.png")</c>.
    /// It shows, moves and hides as a text tooltip does; null for none. The picture is decoration: the caption, if
    /// any, is the element's description. <paramref name="image"/> is app state, made once and kept.
    /// </summary>
    public Element<TMsg> TooltipImage(ImageSource? image, float size = 160)
    {
        TooltipPart.Image = image;
        TooltipPart.ImageSize = size;
        return this;
    }
}
