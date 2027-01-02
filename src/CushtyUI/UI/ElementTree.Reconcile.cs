using System.Numerics;
using CushtyUI.Compositing;
using CushtyUI.Motion;

namespace CushtyUI;

// Matching what a render described to the tree it had: each element's node takes its description, a step for each kind
// of thing one says, and its children are matched to the ones it had by their keys.
internal sealed partial class ElementTree<TMsg>
{
    // What an element takes from what it's in, and, with its own word on each, hands to what's in it.
    private struct Inherited
    {
        public SpringSpec Spring;
        public int Clip; // the nearest ancestor that clips, scrolls or groups what's in it, -1 for none
        public bool Animated;
        public bool Own; // animated by an Animate() of the app's, not by default
        public bool Disabled; // or inert: takes no input
        public bool Inert;
        public bool Tray;
        public bool NoHit;
        public bool ReadOnly;
    }

    private bool ClipsChildren(in ElementDesc<TMsg> desc) =>
        _render.Overlays[desc.Overlay].Shown || desc.Layout.Clip || desc.Layout.Scroll != ScrollMode.None;

    // It calls itself for each level of the page, so it holds only what its children need: the element's own part is
    // TakeDescription's.
    private void Reconcile(ElementDesc<TMsg>[] items, int item, int index, in Inherited parent)
    {
        ref ElementDesc<TMsg> desc = ref items[item];
        ref readonly ListDesc list = ref _render.Lists[desc.List];
        Inherited state = Inherit(in desc, in parent);
        if (TakeDescription(items, index, ref desc, in state, out int rowsCame))
        {
            return; // its spans are what they were
        }

        ref Node node = ref _nodes[index]; // until a child is made: that may move them all
        bool clipsChildren = ClipsChildren(in desc) || node.AlphaGroup || node.TransformGroup;
        if (clipsChildren)
        {
            state.Clip = index;
        }

        NoteSpans(ref node, index, in desc, state.Clip);
        // A virtualised list's rows may be matched by slot, so a scroll would slide each one to another row's
        // place: they move by default only when rows came or went, which a scroll never does.
        if (list.Virtual)
        {
            state.Animated = state.Own || rowsCame != 0;
        }

        // Remember the previous child order, then rebuild the child list from the description.
        int oldStart = _scratchTop;
        for (int child = node.FirstChild; child >= 0; child = _nodes[child].NextSibling)
        {
            PushScratch(child);
        }

        int oldEnd = _scratchTop;
        int cursor = oldStart; // the old children met again so far, in the order they had
        bool orderChanged = false;
        int prev = -1;
        int position = 0;
        float carried = 0; // how far the last row that stayed moves: one that comes after it is carried in with it
        int run = -1;      // the first row of the run being inserted
        CallSiteKeys(items, desc.FirstChild);
        for (int childItem = desc.FirstChild; childItem >= 0; childItem = items[childItem].NextSibling, position++)
        {
            int next = cursor < oldEnd && !orderChanged ? _scratch[cursor] : -1;
            int child = MatchChild(in items[childItem], childItem, index, position, next);
            if (cursor < oldEnd && _scratch[cursor] == child && !orderChanged)
            {
                cursor++;
            }
            else
            {
                if (!orderChanged && !list.Virtual)
                {
                    MakeRoom(items, items[childItem].NextSibling, index, position + 1, cursor, oldEnd);
                }

                orderChanged = true;
            }

            if (prev < 0)
            {
                _nodes[index].FirstChild = child;
            }
            else
            {
                _nodes[prev].NextSibling = child;
            }

            ref Node met = ref _nodes[child];
            met.NextSibling = -1;
            prev = child;
            if (list.Virtual)
            {
                int row = list.First + position;
                if (rowsCame != 0)
                {
                    EnterRow(index, child, row, ref carried, ref run);
                }

                met.RowIndex = row;
            }

            Reconcile(items, childItem, child, in state);
        }

        if (prev < 0)
        {
            _nodes[index].FirstChild = -1;
        }

        // Every old child met again, in order: none went.
        if (cursor != oldEnd)
        {
            orderChanged = true;
            RemoveGone(index, oldStart, oldEnd, rowsCame);
        }

        _pageSelection.GoneSide = EndSide.Unknown;
        _scratchTop = oldStart;

        if (orderChanged)
        {
            _nodes.MarkDirty(index);
            _orderDirty = true;
        }
    }

    private Inherited Inherit(in ElementDesc<TMsg> desc, in Inherited parent)
    {
        ref readonly MotionDesc motion = ref _render.Motions[desc.Motion];
        Inherited state = default;
        state.Clip = parent.Clip;
        state.Inert = desc.Inert || parent.Inert;
        state.Tray = desc.Tray || parent.Tray;
        state.NoHit = desc.NoHit || parent.NoHit;
        // inert and read-only take no input, as disabled does, but aren't dimmed; the system's tray gives its icon's
        // items theirs
        state.Disabled = desc.Disabled || parent.Disabled || (state.Inert && !state.Tray);
        state.ReadOnly = !state.Disabled && (desc.ReadOnly || parent.ReadOnly);
        // A drag preview follows the pointer, so it and what's in it are placed at once, as Snap does.
        bool snap = motion.Snap || _render.Overlays[desc.Overlay].Follow;
        state.Own = motion.Animated || (parent.Own && !snap);
        state.Animated = state.Own || (parent.Animated && !snap);
        state.Spring = motion.Animated ? motion.Spring : parent.Spring;
        return state;
    }

    // The element's own part: its node takes all its description says but its children. Each feature keeps what it is
    // given in the node first, and what every element has, its clip, text and paint, reads it there. True for a
    // paragraph that keeps the spans it has. rowsCame is how many rows a list that moves them gained, or lost below 0.
    private bool TakeDescription(
        ElementDesc<TMsg>[] items, int index, ref ElementDesc<TMsg> desc, in Inherited state, out int rowsCame)
    {
        ref Node node = ref _nodes[index];
        // A read-only text field still takes the pointer and keys: it is selected, scrolled and copied from, and its
        // editor refuses the edits.
        bool disabled = state.Disabled || (state.ReadOnly && _render.Fields[desc.Field].Editor == null);
        bool showedOnHover = node.HasReveals && !node.Disabled && TakesHover(index);
        bool keepsSpans = KeepsSpans(ref node, index, in desc, in state, disabled);
        // A feature is taken by an element that has it, or had it last time and is to be rid of it. A new element has
        // them all to begin with, and so takes each one's defaults once.
        Features parts = desc.Parts | node.Parts;
        node.Parts = desc.Parts;
        bool drawnToggled = node.HasText != desc.HasText;
        if ((parts & Features.Field) != 0)
        {
            TakeLineNumbers(index, ref desc);
        }

        if ((desc.Parts & Features.Overlay) != 0 && _render.Overlays[desc.Overlay].Modal)
        {
            LetDialogBeItsWidth(ref desc.Layout);
        }

        TakeLayout(ref node, index, ref desc);
        TakeState(ref node, index, in desc, in state, disabled);
        if ((parts & Features.Handlers) != 0)
        {
            TakeHandlers(ref node, index, desc.Handlers);
        }

        if ((parts & Features.Input) != 0)
        {
            TakeInput(ref node, index, in desc);
        }

        if ((parts & Features.Tooltip) != 0)
        {
            TakeTooltip(index, in _render.Tooltips[desc.Tooltip]);
        }

        if ((parts & Features.Semantics) != 0)
        {
            TakeSemantics(ref node, index, in _render.Semantics[desc.Semantics]);
        }

        if ((parts & Features.Focus) != 0)
        {
            TakeFocus(ref node, index, in _render.Focuses[desc.Focus]);
        }

        if ((parts & Features.Control) != 0)
        {
            TakeControl(ref node, index, ref desc);
        }

        if ((parts & Features.Drag) != 0)
        {
            TakeDrag(ref node, in _render.Drags[desc.Drag]);
        }

        if ((parts & Features.Sticky) != 0)
        {
            TakeSticky(ref node, index, in _render.Stickies[desc.Sticky]);
        }

        if ((parts & Features.Width) != 0)
        {
            SyncWidthAsks(ref node, index, ref desc);
        }

        if ((parts & Features.Grid) != 0)
        {
            SyncGridTracks(index, ref desc);
        }

        if ((parts & Features.Picture) != 0)
        {
            SyncImage(ref node, index, ref desc);
            drawnToggled |= SyncPath(ref node, index, ref desc);
            drawnToggled |= SyncPlot(ref node, index, ref desc);
        }

        if ((parts & Features.Motion) != 0)
        {
            TakeMotion(ref node, index, in desc);
        }

        if ((parts & Features.Overlay) != 0)
        {
            TakeOverlay(ref node, index, in _render.Overlays[desc.Overlay]);
        }

        TakeArrival(ref node, index, in desc);
        TakeClip(ref node, index, in desc, in state);
        if ((parts & Features.Section) != 0)
        {
            _sections.Take(index, in _render.Sections[desc.Section], _render.SectionKeyArray, desc.Layout.Gap);
        }

        rowsCame = 0;
        if ((parts & Features.List) != 0)
        {
            rowsCame = TakeRows(ref node, index, in desc, in state);
        }

        if ((parts & Features.Field) != 0)
        {
            drawnToggled |= node.ShowsPlaceholder != _render.Fields[desc.Field].ShowsPlaceholder;
            TakeField(ref node, index, ref desc, state.ReadOnly);
        }

        keepsSpans = TakeText(items, ref node, index, ref desc, in state, keepsSpans);
        TakePaint(ref node, index, in desc, drawnToggled);
        if (node.HasReveals && showedOnHover != (!node.Disabled && TakesHover(index)))
        {
            SyncReveals(index); // what it showed is for whatever is hovered round it now
        }

        return keepsSpans;
    }

    // A dialog given a width is that wide: the limits every dialog starts with are for one as wide as its content.
    private static void LetDialogBeItsWidth(ref LayoutStyle layout)
    {
        if (layout.Width.Kind != SizeKind.Fixed)
        {
            return;
        }

        if (layout.MinWidth == Ui<TMsg>.DialogMinWidth)
        {
            layout.MinWidth = 0;
        }

        if (layout.MaxWidth == Ui<TMsg>.DialogMaxWidth)
        {
            layout.MaxWidth = 0;
        }
    }

    private void TakeLayout(ref Node node, int index, ref ElementDesc<TMsg> desc)
    {
        if (desc.Layout.ScrollbarGutter && !desc.GutterTaken)
        {
            // Taken into the padding once: a description met again keeps the padding it was given.
            node.Gutter = AddScrollbarGutter(ref desc.Layout);
            desc.GutterTaken = true;
        }
        else if (!desc.Layout.ScrollbarGutter)
        {
            // Given up, though the padding may be what it was with the strip in it: the clip goes too.
            node.Gutter = default;
        }

        if (node.IsNew || !SameBits(in node.Layout, in desc.Layout))
        {
            node.Layout = desc.Layout;
            if (node.Layout.FollowsSideways && node.Parent >= 0)
            {
                _nodes[node.Parent].HasFollower = true;
            }

            _nodes.MarkDirty(index);
        }
    }

    // What it is and takes from what it's in.
    private void TakeState(ref Node node, int index, in ElementDesc<TMsg> desc, in Inherited state, bool disabled)
    {
        _sources[index] = new SourceRef(desc.SourceFile, desc.SourceLine, desc.SourceMember);
        node.Animated = state.Animated;
        node.OwnSpring = state.Own;
        node.Spring = state.Spring;
        node.Disabled = disabled;
        node.Inert = state.Inert;
        node.Tray = state.Tray;
        if (desc.Tray)
        {
            _render.TrayWork!.Described(index, _generation);
        }

        node.ReadOnly = state.ReadOnly;
        node.Selectable = desc.Selectable;
        ref readonly SpanDesc span = ref _render.Spans[desc.Span];
        node.ContinuesText = span.ContinuesText;
        if (span.IsParagraph)
        {
            node.Decoration = desc.Decoration;
        }
    }

    // What it does with the pointer and keys.
    private void TakeInput(ref Node node, int index, in ElementDesc<TMsg> desc)
    {
        if (desc.Input == 0)
        {
            if (node.HasInput)
            {
                DropInput(index);
                node.HasInput = false;
            }

            return;
        }

        ControlState? had = _inputs[index].ControlKind != null ? _inputs[index].Control : null;
        ControlState? kept = _controls.Keep(_render.Inputs[desc.Input].ControlKind, had);
        _inputs.Set(index, _render.Inputs[desc.Input]);
        if (kept != null)
        {
            _inputs.Of(index).Control = kept;
        }

        node.HasInput = true;
        if (_inputs[index].Control != null)
        {
            _controls.Add(index);
        }

        if (!_inputs[index].FocusKey.IsNone)
        {
            _focusAreas.Add(index, _inputs[index].FocusKey, _inputs[index].FocusesLast);
        }
    }

    private void TakeTooltip(int index, in TooltipDesc tooltip)
    {
        _tooltips[index] = tooltip.Text;
        _tooltipImages[index] = tooltip.Image;
        _tooltipImageSizes[index] = tooltip.ImageSize;
    }

    // What a screen reader is told it is.
    private void TakeSemantics(ref Node node, int index, in SemanticsDesc semantics)
    {
        if (semantics.Label == null && semantics.LabelLength > 0)
        {
            // A name formatted this render: its characters kept, the string made from them forgotten if it changed.
            ReadOnlySpan<char> label = _chars.AsSpan(semantics.LabelStart, semantics.LabelLength);
            if (!label.SequenceEqual(_labelChars[index].AsSpan(0, _labelLengths[index])))
            {
                if ((_labelChars[index]?.Length ?? 0) < label.Length)
                {
                    _labelChars[index] = new char[Math.Max(label.Length, 2 * (_labelChars[index]?.Length ?? 0))];
                }

                label.CopyTo(_labelChars[index]);
                _labelLengths[index] = label.Length;
                _labels[index] = null;
            }
        }
        else
        {
            _labels[index] = semantics.Label;
            _labelLengths[index] = 0;
        }

        _a11y[index] = new A11y
        {
            LabelledBy = semantics.LabelledBy,
            DescribedBy = semantics.DescribedBy,
            Description = semantics.Description,
            Language = semantics.Language,
            LabelIsFallback = semantics.LabelIsFallback,
        };
        node.Role = semantics.Role;
        node.Level = semantics.Level;
        node.NamesParent = semantics.NamesParent;
        node.NamedByParent = semantics.NamedByParent;
        node.Invalid = semantics.Invalid;
        node.Busy = semantics.Busy;
        node.Untranslated = semantics.Untranslated;
    }

    // How it takes the focus, its shortcut and a press.
    private void TakeFocus(ref Node node, int index, in FocusDesc focus)
    {
        node.Shortcut = focus.Shortcut;
        node.IsDefault = focus.IsDefault;
        node.RingsFocus = focus.RingsFocus;
        node.RingsForParent = focus.RingsForParent;
        node.NoFocusRing = focus.NoFocusRing;
        node.PressGoesOn = focus.PressGoesOn;
        // An error that comes under a field already shown is scrolled to: it may be below the window's edge.
        if (node.IsNew && focus.RevealOnAppear && node.Parent >= 0 && _nodes[node.Parent].HasSentRect)
        {
            _revealNew.Add(index);
        }
    }

    // The control it is, or the piece of one.
    private void TakeControl(ref Node node, int index, ref ElementDesc<TMsg> desc)
    {
        ref readonly ControlDesc control = ref _render.Controls[desc.Control];
        _tags[index] = control.State;
        if (node.Part != control.Part)
        {
            // What a document marked on its block, or on those it had, isn't this one's.
            _documents.Drop(index);
            _matches.Drop(index);
            _marks.Clear(index);
        }

        node.Part = control.Part;
        node.TellsClick = control.TellsClick;
        node.MainPart = control.MainPart;
        node.HasProgress = control.HasProgress;
        node.Progress = control.Progress;
        node.RovingStart = control.RovingStart;
        node.Roving = control.Roving;
        node.TabIndicator = control.TabIndicator;
        if (!control.TabIndicator)
        {
            node.OptionIndex = control.OptionIndex; // an underline keeps the tab it was under
        }

        // A tab list's underline follows its selected tab: a selection change re-lays out the list.
        if (node.Checked != control.Checked
            && node.Parent >= 0
            && _nodes[node.Parent].Roving is Roving.Tabs or Roving.Segments)
        {
            _nodes.MarkDirty(node.Parent);
        }

        node.Checked = control.Checked;
        if (node.Droplet != control.Droplet || node.LayoutVersion != control.LayoutVersion)
        {
            node.Droplet = control.Droplet;
            node.LayoutVersion = control.LayoutVersion;
            _nodes.MarkDirty(index);
        }

        if (control.Part == DocumentPart.Document)
        {
            _documents.Take(index, (DocumentState)control.State!, control.DocumentShape);
            _matches.Take(index);
        }
    }

    // What dragging it does.
    private static void TakeDrag(ref Node node, in DragDesc drag)
    {
        node.Draggable = drag.Draggable;
        node.WindowPart = drag.WindowPart;
        node.Payload = drag.Payload;
        node.DragAxis = drag.DragAxis;
        node.DropGap = drag.DropGap;
    }

    // Whether it sticks to the top of its scroller.
    private void TakeSticky(ref Node node, int index, in StickyDesc sticky)
    {
        if (node.Sticky != sticky.On)
        {
            _orderDirty = true;
        }

        node.Sticky = sticky.On;
        node.StickyTop = sticky.Top;
        if (sticky.On || node.SentStickTo != 0)
        {
            _stickies.Add(index);
        }
    }

    // How it moves, and how it comes in.
    private void TakeMotion(ref Node node, int index, in ElementDesc<TMsg> desc)
    {
        ref readonly MotionDesc motion = ref _render.Motions[desc.Motion];
        bool own = motion.Loop != default || motion.Transition != default;
        if (!own && !node.HasOwnMotion)
        {
            return;
        }

        if (motion.Loop != _ownMotions[index].SentLoop)
        {
            Send(CompositorCommand.Loop(
                index + 1, (LoopKind)motion.Loop.X, motion.Loop.Y, Now, motion.Loop.Z, motion.Loop.W));
        }

        node.HasOwnMotion = own;
        if (own)
        {
            _ownMotions.Set(index, new OwnMotion { Transition = motion.Transition, SentLoop = motion.Loop });
        }
        else
        {
            _ownMotions.Drop(index);
        }
    }

    // Whether it is laid out over the page, and where.
    private void TakeOverlay(ref Node node, int index, in OverlayDesc overlay)
    {
        node.Scrim = overlay.Scrim;
        node.Modal = overlay.Modal;
        node.DismissOnScrim = overlay.DismissOnScrim;
        node.ControlPopup = overlay.ControlPopup;
        node.DialogTop = overlay.DialogTop;
        node.ArrangeDirty |= node.FillsWindow != overlay.FillWindow;
        node.FillsWindow = overlay.FillWindow;
        bool placementChanged = node.InWindow != overlay.InWindow
            || node.WindowMargin != overlay.WindowMargin
            || node.Placement != overlay.Placement
            || node.MatchAnchorWidth != overlay.MatchAnchorWidth
            || node.HasPoint != overlay.HasPoint
            || node.Point != overlay.Point
            || node.AtCaret != overlay.AtCaret
            || node.CaretBack != overlay.CaretBack
            || node.Follow != overlay.Follow
            || node.HasPointer != overlay.HasPointer
            || node.Pointer != overlay.Pointer;
        if (overlay.Shown != node.Overlay || (overlay.Shown && placementChanged))
        {
            node.Overlay = overlay.Shown;
            node.InWindow = overlay.InWindow;
            node.WindowMargin = overlay.WindowMargin;
            node.Placement = overlay.Placement;
            node.MatchAnchorWidth = overlay.MatchAnchorWidth;
            node.HasPoint = overlay.HasPoint;
            node.Point = overlay.Point;
            node.AtCaret = overlay.AtCaret;
            node.CaretBack = overlay.CaretBack;
            node.Follow = overlay.Follow;
            node.HasPointer = overlay.HasPointer;
            node.Pointer = overlay.Pointer;
            node.ArrangeDirty = true;
            _orderDirty = true;
        }

        if (overlay.Shown)
        {
            node.AnchorNode = overlay.AnchorVisual > 0 ? _nodes.OfVisual(overlay.AnchorVisual) : -1;
            _popups.Open.Add(index);
        }
    }

    // How it comes in, if it is new.
    private void TakeArrival(ref Node node, int index, in ElementDesc<TMsg> desc)
    {
        // What comes into a parent already on screen fades in, as what moves springs, unless something else
        // brings it: a popup, a morph or transition, a virtual list's rows (EnterRow).
        if (node.IsNew)
        {
            node.Appears = node.Animated
                && _animateLayout
                && node.Parent >= 0
                && _nodes[node.Parent].HasSentRect
                && !_nodes[node.Parent].Virtual
                && !node.Overlay
                && desc.Paint.Morph == 0
                && _ownMotions[index].Transition.Kind == TransitionKind.Morph;
        }
    }

    private static bool MovesContents(in OwnMotion motion) =>
        motion.SentLoop.X != 0 || motion.Transition.Kind != TransitionKind.Morph;

    // What clips it and moves it, and whether it groups what it holds.
    private void TakeClip(ref Node node, int index, in ElementDesc<TMsg> desc, in Inherited state)
    {
        // A popup keeps its clip ancestor for the scroll offset it moves with, but isn't clipped by it.
        // Opacity other than 1 makes the node a group for good (an animation ending at 1 doesn't re-place
        // the subtree); a group that doesn't clip passes opacity through without clipping.
        if (desc.Paint.Opacity != 1
            || desc.Disabled
            || desc.Paint.ShowOnHover
            || desc.Paint.HideOnHover
            || node.Appears)
        {
            node.AlphaGroup = true;
        }

        // A loop moves its subtree too, and so does a transition, and so does a sticky element held where it's
        // held: what it holds (a search row's field) moves with it, not with the scroller.
        bool moves = (desc.Paint.HasTransform && !_render.Extras[desc.Extras].Transform.IsIdentity)
            || (node.HasOwnMotion && MovesContents(in _ownMotions[index]))
            || node.Sticky;
        if (moves)
        {
            node.TransformGroup = true;
        }

        // A drag preview doesn't clip what it holds: a card scaled up as it lifts keeps its edges.
        bool passThrough = (node.AlphaGroup || node.TransformGroup) && !ClipsChildren(in desc) || node.Follow;
        if (node.SentClip != state.Clip
            || node.SentUnclipped != node.Overlay
            || node.SentPassThrough != passThrough
            || node.NoHit != state.NoHit)
        {
            node.SentClip = state.Clip;
            node.SentUnclipped = node.Overlay;
            node.SentPassThrough = passThrough;
            node.NoHit = state.NoHit;
            Send(CompositorCommand.Clip(
                index + 1,
                state.Clip + 1,
                Now,
                unclipped: node.Overlay,
                passThrough: passThrough,
                noHit: state.NoHit));
        }
    }

    // A virtual list's rows: how many came, or went below 0, when they are to move for it, and 0 when not.
    private int TakeRows(ref Node node, int index, in ElementDesc<TMsg> desc, in Inherited state)
    {
        ref readonly ListDesc list = ref _render.Lists[desc.List];
        if (!list.Virtual)
        {
            if (node.Virtual)
            {
                DropRows(ref node, index);
            }

            return 0;
        }

        // An animated list whose row count changed (a node opened or closed): its rows, keyed by the app's
        // ids, move to their new places; those that come are tucked under the row before them, those that go
        // tuck away. A scroll changes no count, so rows realised by scrolling just appear.
        int countChange = list.Count - node.VCount;
        var rows = _render.Controls[desc.Control].State as ListRows;
        // Rows of their own heights don't slide by a stride; a new message can bring its own transition.
        // By default (no Animate of its own) only when the window stayed where it was: a filter that drops a
        // list scrolled deep to a few rows jumps to the new end at once.
        bool rowMotion = node.Virtual
            && (state.Own || (state.Animated && list.First == node.VFirst))
            && _animateLayout
            && node.HasSentRect
            && countChange != 0
            && rows == null;
        if (!node.Virtual)
        {
            _virtualByPath[node.Path] = index;
        }

        if (!node.Virtual
            || node.VCount != list.Count
            || node.VRowHeight != list.RowHeight
            || node.VFirst != list.First
            || !ReferenceEquals(node.VRows, rows)
            || (rows != null && (rows.Version != node.VRowsVersion || rows.WantRow >= 0)))
        {
            _nodes.MarkDirty(index);
        }

        if (!ReferenceEquals(node.VRows, rows) && rows is { Fresh: false })
        {
            node.VRowsSwapped = true;
        }

        node.VRows = rows;
        node.VRowsVersion = rows?.Version ?? 0;
        if (RowPlaces.TakeHeaders(ref node, _render.Lists[desc.List]))
        {
            _nodes.MarkDirty(index);
        }

        node.Virtual = true;
        node.VCount = list.Count;
        node.VDataCount = list.DataCount;
        node.VRowHeight = list.RowHeight;
        node.VFirst = list.First;
        node.VEnd = list.End;
        return rowMotion ? countChange : 0;
    }

    private void DropRows(ref Node node, int index)
    {
        _virtualByPath.Remove(node.Path);
        node.Virtual = false;
        node.VHeaderCount = 0;
        node.VRows = null;
        node.VOrigin = 0;
        _nodes.MarkDirty(index);
    }

    // A field that numbers its lines has their gutter added to its padding at the left, or, asked to, in it: there
    // the padding stays unless the gutter and this much room before it don't fit.
    private const float LeastRoomBeforeNumbers = 8;

    private void TakeLineNumbers(int index, ref ElementDesc<TMsg> desc)
    {
        ref readonly FieldDesc field = ref _render.Fields[desc.Field];
        if (field.NumbersTaken)
        {
            return;
        }

        float gutter = _fieldDrawing.TakeNumbers(index, in field, Shaper, desc.Text.Font, desc.Text.Size);
        if (gutter > 0)
        {
            Edges padding = desc.Layout.Padding;
            float start = field.NumbersInPadding
                ? MathF.Max(padding.Start, gutter + LeastRoomBeforeNumbers)
                : padding.Start + gutter;
            desc.Layout.Padding = padding with { Start = start };
            _render.Fields.Of(ref desc.Field, ref desc.Parts).NumbersTaken = true;
        }
    }

    // The text field it is, or the document: its editor, and what is marked in its text.
    private void TakeField(ref Node node, int index, ref ElementDesc<TMsg> desc, bool readOnly)
    {
        ref readonly FieldDesc field = ref _render.Fields[desc.Field];
        bool document = _render.Controls[desc.Control].Part == DocumentPart.Document;
        _fields.Take(index, in field, readOnly);
        node.ShowsPlaceholder = field.ShowsPlaceholder;
        ReadOnlySpan<ColorF> inks = _render.Inks.AsSpan(field.InkStart, field.InkCount);
        if (_fieldDrawing.Take(index, in field, inks, _theme))
        {
            _nodes.MarkDirty(index);
        }

        SetTextMarks(index, in field);
        bool spell = field.Spellcheck && !field.Masked && (field.Editor != null || document);
        _misspellings.Take(index, field.Editor, spell);
    }

    // Its text, or its spans, unless it keeps those it has. Returns whether it does: what it clips can change it.
    private bool TakeText(
        ElementDesc<TMsg>[] items,
        ref Node node,
        int index,
        ref ElementDesc<TMsg> desc,
        in Inherited state,
        bool keepsSpans)
    {
        ref readonly SpanDesc span = ref _render.Spans[desc.Span];
        bool spansClipped = ClipsChildren(in desc) || node.AlphaGroup || node.TransformGroup;
        keepsSpans &= node.KeptChildClip == (spansClipped ? index : state.Clip);
        if (SpansLeftOut(in desc) && !keepsSpans)
        {
            // The page left out spans it was told were kept, but something they take from the paragraph changed
            // (or it is new): what it has stays for this update, and the page renders again to give them.
            _renderRequested = true;
            _spansRefused.Add(span.SpansVersion);
            keepsSpans = !node.IsNew && node.IsParagraph && node.HasText && _nodes[index].TextLayout != null;
            node.KeptSpansVersion = 0;
        }

        if (span.IsSpan)
        {
            ReconcileSpan(ref node, index, ref desc);
        }
        else if (keepsSpans)
        {
            // its text and its spans are what they were
        }
        else if (desc.HasText)
        {
            ReconcileText(ref node, index, items, ref desc);
        }
        else if (node.HasText)
        {
            ClearText(ref node, index);
        }

        if (!span.IsSpan && node.IsSpan)
        {
            ClearSpan(ref node, index);
        }

        return keepsSpans;
    }

    // A paragraph told that its spans were kept, so described without them.
    private bool SpansLeftOut(in ElementDesc<TMsg> desc) =>
        _render.Spans[desc.Span].SpansKept && desc.FirstChild < 0;

    // What a paragraph's spans were taken at, for the next update to know whether it keeps them (KeepsSpans).
    private void NoteSpans(ref Node node, int index, in ElementDesc<TMsg> desc, int childClip)
    {
        ref readonly SpanDesc span = ref _render.Spans[desc.Span];
        node.KeptSpansVersion = span.IsParagraph && !SpansLeftOut(in desc) ? span.SpansVersion : 0;
        node.KeptChildClip = childClip;
        if (node.KeptSpansVersion != 0)
        {
            _spanKeepers.Add(index);
        }
    }

    // Everything above an element that shows or lights with a hover round it knows there is one below. Not only what
    // can be hovered now: a row that is disabled, or has no look of its own under the pointer, may be hovered later,
    // when this element is as it was and isn't asked again.
    private void NoteFollowers(in Node node)
    {
        if (node.Paint.ShowOnHover || node.Paint.HideOnHover)
        {
            for (int above = node.Parent; above >= 0 && !_nodes[above].HasReveals; above = _nodes[above].Parent)
            {
                _nodes[above].HasReveals = true;
            }
        }

        if (node.Paint.SharesHover)
        {
            for (int above = node.Parent; above >= 0 && !_nodes[above].HasSharers; above = _nodes[above].Parent)
            {
                _nodes[above].HasSharers = true;
            }
        }
    }

    // Its colours and shape, sent if they, or what is drawn in them, changed.
    private void TakePaint(ref Node node, int index, in ElementDesc<TMsg> desc, bool drawnToggled)
    {
        bool disabledToggled = node.OwnDisabled != desc.Disabled;
        node.HasExtras = desc.Extras > 0;
        bool extrasChanged = TakeExtras(index, desc.Extras);
        if (node.IsNew || drawnToggled || disabledToggled || extrasChanged
            || !SameBits(in node.Paint, in desc.Paint))
        {
            bool isNew = node.IsNew;
            node.Paint = desc.Paint;
            node.OwnDisabled = desc.Disabled;
            NoteFollowers(in node);

            SyncPaint(index, interaction: disabledToggled && !isNew);
            if (isNew && node.Paint.Morph != 0 && _animateLayout)
            {
                AddMorphTarget(index);
            }
        }

        // A child of a liquid group is one of its shapes.
        int liquidGroup = node.Parent >= 0 && _nodes[node.Parent].Paint.LiquidBlend > 0 ? node.Parent + 1 : 0;
        ref readonly SentEffects sent = ref _sentEffects[index];
        if (sent.LiquidBlend != node.Paint.LiquidBlend || sent.LiquidGroup != liquidGroup)
        {
            Send(CompositorCommand.Set(index + 1, VisualProperty.Liquid,
                new Vector4(node.Paint.LiquidBlend, BitConverter.Int32BitsToSingle(liquidGroup), 0, 0), Now));
            ref SentEffects effects = ref _sentEffects.Of(index);
            effects.LiquidBlend = node.Paint.LiquidBlend;
            effects.LiquidGroup = liquidGroup;
        }
    }

    // The node a described child had last update, by its key, or a new one. It's nearly always the one that came next
    // last time, so that one's key is compared before any is looked up. Only while every child so far was met again in
    // order (next is -1 after that): a node that was replaced has its key still, and isn't the one that answers to it.
    private int MatchChild(in ElementDesc<TMsg> desc, int item, int parent, int position, int next)
    {
        ref readonly MotionDesc motion = ref _render.Motions[desc.Motion];
        long key = KeyOf(in desc, item, position);
        int child = next >= 0 && _nodes[next].Key == key ? next : _nodes.Find(parent, key);
        bool found = child >= 0;
        long described = key;
        if (found && _nodes[child].Generation == _generation)
        {
            // A key already used by an earlier sibling this update (or a Key() equal to an unkeyed
            // sibling's position). Don't fail the frame: the first keeps the key and this one gets a
            // derived key, stable across updates as long as the sibling order is.
            key = ResolveDuplicateKey(parent, key);
            child = _nodes.Find(parent, key);
            found = child >= 0;
        }

        int replaced = -1;
        if (found)
        {
            ref Node met = ref _nodes[child];
            // An element that starts or stops looping under the same key, a button that becomes a spinner, is a new
            // element: kept, the spinner sprang from the button's box and drew its fill, turned by the spin, a tall
            // tilted pill. The old one shrinks into the new one's box as it fades, and the new one comes in where it
            // is (FinishReplacements). Role alone isn't the test: a password field shown and hidden changes role and
            // keeps its focus.
            bool loops = _ownMotions[child].SentLoop.X != motion.Loop.X;
            // So is one placed over the window where an element in the flow was, or the other way: a palette's scrim,
            // made on the line of the empty box the palette leaves while shut, took the box's node and, in a page
            // that springs, grew across the window out of the box's place rather than fading in over all of it.
            bool lifted = met.Overlay != _render.Overlays[desc.Overlay].Shown;
            if (!met.IsNew && (loops || lifted))
            {
                _nodes.ForgetKey(child);
                found = false;
                replaced = loops ? child : -1;
            }
        }

        if (!found)
        {
            child = CreateNode(parent, key);
            _nodes[child].Path = ElementPath.Mix(_nodes[parent].Path, key);
            if (replaced >= 0)
            {
                ref Arrival old = ref _arrivals.Of(replaced);
                old.ReplacedBy = child + 1;
                old.ReplacerLoops = motion.Loop.X != 0;
            }
        }

        if (key != described)
        {
            _sharedIds.Add((child, described));
        }

        _nodes[child].Generation = _generation;
        return child;
    }

    // Before what's new is made: what the children that go hold and nobody sees goes now, so the new take their places
    // and a page changed for another needs no room for both. What fades, morphs or holds the selection goes after, in
    // RemoveGone. From the first child that isn't the one that was there, so an update that changes nothing skips it.
    private void MakeRoom(ElementDesc<TMsg>[] items, int nextItem, int index, int position, int cursor, int oldEnd)
    {
        // With an id used twice, which child is met again isn't known until all are.
        if (cursor == oldEnd || DuplicateIds > 0 || _pageSelection.Root >= 0)
        {
            return;
        }

        for (int item = nextItem; item >= 0; item = items[item].NextSibling, position++)
        {
            int met = _nodes.Find(index, KeyOf(in items[item], item, position));
            if (met >= 0)
            {
                _nodes[met].StaysGeneration = _generation;
            }
        }

        RectF area = _onScreen.MayShowIn(index);
        for (int i = cursor; i < oldEnd; i++)
        {
            int old = _scratch[i];
            ref Node node = ref _nodes[old];
            bool stays = node.Generation == _generation || node.StaysGeneration == _generation;
            if (stays || node.Overlay || node.Paint.Morph != 0 || _arrivals[old].ReplacedBy != 0)
            {
                continue;
            }

            RemoveUnseen(old, Disappears(old, index) ? area : default);
        }
    }

    private long KeyOf(in ElementDesc<TMsg> desc, int item, int position)
    {
        if (desc.HasKey)
        {
            return desc.Key;
        }

        return desc.SourceFile != null ? _callSiteKeys[item] : position;
    }

    // The children not met again: a row of a list tucks away, what morphs or fades goes when it has, the rest at once.
    private void RemoveGone(int index, int oldStart, int oldEnd, int rowsCame)
    {
        int gone = int.MinValue, goneRun = 0; // the last row that went, and the first of its run
        for (int i = oldStart; i < oldEnd; i++)
        {
            int old = _scratch[i];
            if (!_nodes[old].Alive || _nodes[old].Generation == _generation)
            {
                continue;
            }

            NoteGoneSide(old, i, oldStart, oldEnd);

            if (rowsCame != 0 && _nodes[old].HasSentRect)
            {
                // Rows pushed past the window's end go down with the rest; closed rows tuck under the row before them.
                int row = _nodes[old].RowIndex;
                if (row != gone + 1)
                {
                    goneRun = row;
                }

                gone = row;
                float stride = _nodes[index].VRowHeight + _nodes[index].Layout.Gap;
                float dy = rowsCame > 0
                    ? rowsCame * stride
                    : RowPlaces.TopOf(ref _nodes[index], goneRun) - stride
                        - RowPlaces.TopOf(ref _nodes[index], row);
                LeaveRow(old, dy, _nodes[old].Spring);
                RemoveSubtree(old);
                continue;
            }

            if (_nodes[old].HasSentRect
                && _nodes[old].HasSentPaint
                && _animateLayout
                && (_nodes[old].Paint.Morph != 0 || _arrivals[old].ReplacedBy != 0))
            {
                AddMorphSource(old);
            }
            else
            {
                if (Disappears(old, index))
                {
                    // Once all is matched: whether something comes after it is known only when what follows its
                    // parent has been matched too.
                    _leaving.Add((old, index));
                    continue;
                }

                RemoveSubtree(old);
            }
        }
    }

    // Whether a paragraph of a StyledText keeps the spans it has: the version is the one its spans were taken at,
    // and nothing they take from it or the update has changed, its text style, colour and decoration, the theme, what
    // it inherits. (A paragraph's node keeps its decoration, as a span's does, for this.)
    private bool KeepsSpans(ref Node node, int index, in ElementDesc<TMsg> desc, in Inherited state, bool disabled)
    {
        ref readonly SpanDesc span = ref _render.Spans[desc.Span];
        return span.IsParagraph
            && span.SpansVersion != 0
            && node.KeptSpansVersion == span.SpansVersion
            && !node.IsNew
            && node.IsParagraph
            && node.HasText
            && !_themeChanged
            && _nodes[index].TextLayout is { } layout
            && layout.Style == desc.Text
            && node.Paint.TextColor == desc.Paint.TextColor
            && node.Decoration == desc.Decoration
            && node.Animated == state.Animated
            && node.OwnSpring == state.Own
            && node.Spring == state.Spring
            && node.Disabled == disabled
            && node.Inert == state.Inert
            && node.ReadOnly == state.ReadOnly
            && node.NoHit == state.NoHit
            && node.SentClip == state.Clip;
    }
}
