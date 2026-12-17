using System.Numerics;
using GpuCs.Imaging;
using GpuCs.Motion;

namespace GpuCs.Compositing;

// What each command the UI thread sends does to the visuals it names.
public sealed partial class Compositor
{
    public void Apply(in CompositorCommand command)
    {
        // Never start a segment earlier than the last presented sample: that keeps what is on
        // screen continuous even if a command was stamped slightly before the previous frame.
        double time = Math.Max(command.Time, _lastSampleTime);

        switch (command.Kind)
        {
            case CommandKind.CreateVisual:
                CreateVisual(command.VisualId);
                break;
            case CommandKind.RemoveVisual:
                RemoveVisual(command.VisualId);
                break;
            case CommandKind.RetireVisual:
                RetireVisual(command, time);
                break;
            case CommandKind.SetProperty:
                SetProperty(command, time);
                break;
            case CommandKind.SetViewport:
                SetViewport(in command);
                break;
            case CommandKind.SetOrder:
                SetOrder(in command);
                break;
            case CommandKind.SetBackground:
                SetWindowColor(0, command);
                break;
            case CommandKind.Trim:
                Trim();
                break;
            case CommandKind.SetLoop:
                SetLoop(in command);
                break;
            case CommandKind.SetWindowActive:
                SetFrameActive(command.Value.X != 0, time);
                break;
            case CommandKind.SetWindowHidden:
                SetHidden(command.Value.X != 0);
                break;
            case CommandKind.SetChromeColor:
                SetWindowColor(1 + command.VisualId, command);
                break;
            case CommandKind.SetClip:
                SetClip(in command);
                break;
            case CommandKind.SetScrollFollow:
                SetScrollFollow(in command);
                break;
            case CommandKind.SetText:
                SetText(in command, time);
                break;
            case CommandKind.SetImage:
                SetImage(in command);
                break;
            case CommandKind.SetPath:
                SetPath(in command);
                break;
            case CommandKind.SetCaret:
                SetCaret(in command, time);
                break;
            case CommandKind.ClearDecorations:
                _decoVisual = command.VisualId;
                _decoCount = 0;
                break;
            case CommandKind.Highlight:
            case CommandKind.Underline:
                AddDecoration(in command);
                break;
            case CommandKind.TextGlyph:
                AddGlyph(in command);
                break;
            case CommandKind.SetRects:
                SetRects(in command);
                break;
            case CommandKind.BoxRect:
            case CommandKind.LineRect:
            case CommandKind.SelectRect:
            case CommandKind.InactiveSelectRect:
            case CommandKind.SpellRect:
            case CommandKind.MatchRect:
            case CommandKind.PlotStyle:
            case CommandKind.PlotPoint:
                AddRect(in command);
                break;
            case CommandKind.SetScrollExtent:
                SetScrollExtent(in command, time);
                break;
            case CommandKind.SetScrollRange:
                SetScrollRange(in command);
                break;
            case CommandKind.ScrollIntoView or CommandKind.ScrollIntoViewCentred:
                ScrollIntoView(in command, time);
                break;
            case CommandKind.ScrollBy:
                ScrollBy(in command, time);
                break;
            case CommandKind.ScrollTo:
                ScrollTo(in command, time);
                break;
            case CommandKind.BoundsShift:
                ShiftBounds(in command);
                break;
            case CommandKind.BoundsFollow:
                FollowBounds(in command);
                break;
            case CommandKind.ScrollShift:
                ShiftScroll(in command, time);
                break;
        }

        // A redraw, with every visual placed again unless only a colour changed.
        bool colourOnly = command.Kind == CommandKind.SetProperty
            && command.Property is VisualProperty.Fill
                or VisualProperty.BorderColor
                or VisualProperty.TextColor
                or VisualProperty.ShadowColor
                or VisualProperty.GradientColor;
        _needsRedraw = true;
        _frameStale |= !colourOnly;
    }

    // The window's size in device pixels, its scale, and the inset of a frame it draws itself.
    private void SetViewport(in CompositorCommand command)
    {
        ViewportPixelWidth = (int)command.Value.X;
        ViewportPixelHeight = (int)command.Value.Y;
        Scale = command.Value.Z;
        Inset = (int)command.Value.W;
    }

    // Where a visual paints among those beside it.
    private void SetOrder(in CompositorCommand command)
    {
        if (_indexById.TryGetValue(command.VisualId, out int index) && _visuals[index].Order != (int)command.Value.X)
        {
            _visuals[index].Order = (int)command.Value.X;
            _orderDirty = true;
        }
    }

    // Minimised or hidden, nothing is drawn; shown again, it is redrawn.
    private void SetHidden(bool hidden)
    {
        _hidden = hidden;
        if (!_hidden)
        {
            NeedsRedraw = true;
        }
    }

    // What clips a visual, and whether it is drawn past that, passes its clip on unchanged, or is hit.
    private void SetClip(in CompositorCommand command)
    {
        if (_indexById.TryGetValue(command.VisualId, out int index))
        {
            ref Visual visual = ref _visuals[index];
            visual.ClipId = (int)command.Value.X;
            visual.Unclipped = command.Value.Y != 0;
            visual.PassThrough = command.Value.Z != 0;
            visual.NoHit = command.Value.W != 0;
            _clipsDirty = true;
        }
    }

    // The scroller a visual follows rather than its parent's, how, and within what.
    private void SetScrollFollow(in CompositorCommand command)
    {
        if (_indexById.TryGetValue(command.VisualId, out int index))
        {
            ref Visual visual = ref _visuals[index];
            visual.ScrollXId = (int)command.Value.X;
            visual.ScrollXMode = (ScrollFollowMode)(int)command.Value.Y;
            visual.ScrollXLimits = new Vector2(command.Value.Z, command.Value.W);
            _clipsDirty = true;
            NeedsRedraw = true;
        }
    }

    // A visual's text begins: its glyphs follow, one command each (AddGlyph).
    private void SetText(in CompositorCommand command, double time)
    {
        if (_indexById.TryGetValue(command.VisualId, out int index))
        {
            BeginText(ref _visuals[index], (int)command.Value.X, (int)command.Value.Y, command.Value.Z, time);
            _visuals[index].ClipText = command.Value.W != 0;
        }
    }

    private void SetImage(in CompositorCommand command)
    {
        if (_indexById.TryGetValue(command.VisualId, out int index))
        {
            _visuals[index].ImageId = (int)command.Value.X;
            _visuals[index].ImageFit = (ImageFit)(int)command.Value.Y;
        }
    }

    private void SetPath(in CompositorCommand command)
    {
        if (_indexById.TryGetValue(command.VisualId, out int index))
        {
            _visuals[index].PathId = (int)command.Value.X;
        }
    }

    // A glyph of the text SetText began, as long as there is room for the count it gave.
    private void AddGlyph(in CompositorCommand command)
    {
        if (!_indexById.TryGetValue(command.VisualId, out int index))
        {
            return;
        }

        ref Visual visual = ref _visuals[index];
        if (visual.GlyphFill < visual.GlyphCount)
        {
            _glyphs[visual.GlyphStart + visual.GlyphFill++] = new GlyphRef
            {
                Glyph = (uint)command.Value.X,
                X = command.Value.Y,
                Y = command.Value.Z,
                Ink = (uint)command.Value.W,
            };
        }
    }

    // A visual's rectangles begin: its marks, a span's pieces or a plot's points follow, one command each (AddRect).
    private void SetRects(in CompositorCommand command)
    {
        if (_indexById.TryGetValue(command.VisualId, out int index))
        {
            BeginRects(ref _visuals[index], (int)command.Value.X);
        }
    }

    // Where a long document's scroll offset starts, and how far it goes: the part laid out is less than the whole.
    private void SetScrollRange(in CompositorCommand command)
    {
        if (_indexById.TryGetValue(command.VisualId, out int index))
        {
            _visuals[index].ScrollOrigin = command.Value.X;
            _visuals[index].ScrollDocument = command.Value.Y;
        }
    }

    private void ScrollIntoView(in CompositorCommand command, double time)
    {
        if (_indexById.TryGetValue(command.VisualId, out int index))
        {
            bool centred = command.Kind == CommandKind.ScrollIntoViewCentred;
            _visuals[index].Live = true;
            Reveal(ref _visuals[index], command.Value, time, centred);
        }
    }

    // Scrolled by a step: within this scroller only, or passed on to the one around it at its end.
    private void ScrollBy(in CompositorCommand command, double time)
    {
        if (!_indexById.TryGetValue(command.VisualId, out int index))
        {
            return;
        }

        _visuals[index].Live = true;
        if (command.Value.Z != 0)
        {
            ScrollWithin(index, command.Value.X, command.Value.Y, time);
        }
        else
        {
            ScrollChain(index, command.Value.X, command.Value.Y, time);
        }
    }

    private void ScrollTo(in CompositorCommand command, double time)
    {
        if (_indexById.TryGetValue(command.VisualId, out int index))
        {
            _visuals[index].Live = true;
            ScrollTo(ref _visuals[index], command.Value, time);
        }
    }

    // Where a visual is moves by so much, and its springs with it: what it was doing goes on from there.
    private void ShiftBounds(in CompositorCommand command)
    {
        if (_indexById.TryGetValue(command.VisualId, out int index))
        {
            ref Channels carried = ref _tracks[_visuals[index].TrackSlot];
            carried[X].Shift(command.Value.X);
            carried[Y].Shift(command.Value.Y);
        }
    }

    // A visual that turns, pulses or sweeps for as long as it's there.
    private void SetLoop(in CompositorCommand command)
    {
        if (!_indexById.TryGetValue(command.VisualId, out int index))
        {
            return;
        }

        ref Visual visual = ref _visuals[index];
        if (visual.Xf == 0)
        {
            if (command.Value.X == 0)
            {
                return;
            }

            visual.Xf = AllocXform();
            _xforms[visual.Xf - 1].OriginX = _xforms[visual.Xf - 1].OriginY = 0.5f;
        }

        ref Xform xform = ref _xforms[visual.Xf - 1];
        var kind = (LoopKind)command.Value.X;
        bool held = kind == LoopKind.Spin && command.Value.Z != 0;
        if (kind == LoopKind.Spin && xform.Loop == LoopKind.Spin)
        {
            // Held, resumed or turning at a new speed, a spin goes on from the angle it has now rather than
            // jumping to the one the clock gives the new speed.
            float angle = SpinAngle(xform, command.Time) % 360;
            xform.LoopPeriod = command.Value.Y;
            xform.SpinHeld = false;
            xform.SpinTurn = held
                ? angle
                : angle - SpinAngle(xform with { SpinTurn = 0 }, command.Time);
        }
        else
        {
            xform.SpinTurn = 0;
        }

        xform.SpinHeld = held;
        xform.Loop = kind;
        xform.LoopPeriod = command.Value.Y;
        xform.LoopFrom = held ? 0 : command.Value.Z;
        xform.LoopSpan = command.Value.W;
        NeedsRedraw = true;
    }

    private void SetCaret(in CompositorCommand command, double time)
    {
        if (command.Value.Z > 0)
        {
            _caretVisual = command.VisualId;
            _caret = new Vector3(command.Value.X, command.Value.Y, command.Value.Z);
            _caretEpoch = time;
            _drawnBlinkPhase = -1;
        }
        else if (_caretVisual == command.VisualId)
        {
            _caretVisual = 0;
        }
    }

    // A highlight or an underline of the one visual that has them: another's clears them first.
    private void AddDecoration(in CompositorCommand command)
    {
        if (_decoVisual != command.VisualId)
        {
            _decoVisual = command.VisualId;
            _decoCount = 0;
        }

        if (_decoCount == _decoRects.Length)
        {
            Array.Resize(ref _decoRects, _decoCount * 2);
            Array.Resize(ref _decoUnderline, _decoCount * 2);
            CapacityGrowths++;
        }

        _decoRects[_decoCount] = command.Value;
        _decoUnderline[_decoCount++] = command.Kind == CommandKind.Underline;
    }

    private void AddRect(in CompositorCommand command)
    {
        if (!_indexById.TryGetValue(command.VisualId, out int index))
        {
            return;
        }

        ref Visual visual = ref _visuals[index];
        if (visual.RectFill < visual.RectCount)
        {
            _rects[visual.RectStart + visual.RectFill++] = new TextRect
            {
                Rect = command.Value,
                Kind = command.Kind,
            };
            if (command.Kind == CommandKind.BoxRect)
            {
                bool firstPiece = visual.BoxRects == 0;
                visual.BoxExtent = Extend(visual.BoxExtent, command.Value, firstPiece);
                visual.BoxRects++;
                _boxRectLive++;
            }
        }
    }

    private void SetScrollExtent(in CompositorCommand command, double time)
    {
        if (!_indexById.TryGetValue(command.VisualId, out int index))
        {
            return;
        }

        ref Visual visual = ref _visuals[index];
        visual.Live = true;
        if (float.IsNaN(command.Value.X))
        {
            StopScrolling(ref visual);
            return;
        }

        // At the bottom (or heading there) before the content grew: go on to the new bottom, as a chat or
        // a log does when a line comes in. Scrolled up to read, it stays where it is.
        bool atEnd = visual.Scrollable && visual.StickToEnd && !visual.ScrollbarDragging
            && _tracks[visual.TrackSlot][ScrollY].Target >= MaxScroll(ref visual, 1) - 1;
        visual.Scrollable = true;
        visual.StickToEnd = command.Value.W != 0;
        visual.ScrollExtent = new Vector2(command.Value.X, command.Value.Y);
        visual.ScrollbarSize = command.Value.Z;
        if (atEnd && visual.StickToEnd)
        {
            ref SpringTrack end = ref _tracks[visual.TrackSlot][ScrollY];
            double bottom = MaxScroll(ref visual, 1);
            if (bottom > end.Target)
            {
                end.AnimateTo(bottom, ScrollSpring, time);
                if (end.IsActive)
                {
                    ActiveTrackCount++;
                }
            }
        }
        // Content shrank under the offset (a filtered list, deleted text): jump to the new end,
        // as browsers do. Springing back would sweep through every row in between, and a
        // virtualised list would re-render for each page it passed.
        if (!visual.Overscrolled)
        {
            SnapScrollIntoRange(ref visual);
        }
    }

    // A visual put where another is going, on its way with it.
    private void FollowBounds(in CompositorCommand command)
    {
        if (_indexById.TryGetValue(command.VisualId, out int followerIndex)
            && _indexById.TryGetValue((int)command.Value.X, out int ledIndex))
        {
            ref Channels follower = ref _tracks[_visuals[followerIndex].TrackSlot];
            ref Channels led = ref _tracks[_visuals[ledIndex].TrackSlot];
            follower[X] = led[X];
            follower[X].Shift(command.Value.Y);
            follower[Y] = led[Y];
            follower[Y].Shift(command.Value.Z);
            if (follower[X].IsActive || follower[Y].IsActive)
            {
                ActiveTrackCount++; // corrected on next Tick
            }
        }
    }

    // Content came or went above what a scroller shows: what's on screen stays where it is.
    private void ShiftScroll(in CompositorCommand command, double time)
    {
        if (!_indexById.TryGetValue(command.VisualId, out int index))
        {
            return;
        }

        ref Visual visual = ref _visuals[index];
        visual.Live = true;
        if (visual.Scrollable)
        {
            ref Channels tracks = ref _tracks[visual.TrackSlot];
            // Rows above measured as they came into view, on the way to the end of a list that keeps to its
            // end (jump to the newest message): holding them still would stop that many pixels short of the
            // end, and then the list no longer follows what comes in. It goes on to the end instead.
            bool toEnd = visual.StickToEnd
                && !visual.ScrollbarDragging
                && tracks[ScrollY].Target >= MaxScroll(ref visual, 1) - 1;
            if (command.Value.X != 0)
            {
                tracks[ScrollX].Shift(command.Value.X);
            }

            if (command.Value.Y != 0)
            {
                tracks[ScrollY].Shift(command.Value.Y);
            }

            if (toEnd && tracks[ScrollY].Target != MaxScroll(ref visual, 1))
            {
                if (tracks[ScrollY].IsActive)
                {
                    tracks[ScrollY].AnimateTo(MaxScroll(ref visual, 1), ScrollSpring, time);
                }
                else
                {
                    tracks[ScrollY].Snap(MaxScroll(ref visual, 1));
                }
            }
        }
    }

    private void SetProperty(in CompositorCommand command, double time)
    {
        if (!_indexById.TryGetValue(command.VisualId, out int index))
        {
            return;
        }

        ref Visual visual = ref _visuals[index];
        visual.Live = true;
        if (command.Property == VisualProperty.Reveal)
        {
            visual.Reveal = command.Value.X != 0;
            return;
        }

        if (command.Property == VisualProperty.PinnedGlyphs)
        {
            visual.PinnedGlyphs = Math.Max(0, (int)command.Value.X);
            visual.PinnedEdge = command.Value.Y;
            NeedsRedraw = true;
            return;
        }

        if (command.Property >= VisualProperty.Glass)
        {
            SetGlassProperty(ref visual, command);
            return;
        }

        if (command.Property >= VisualProperty.Transform)
        {
            SetTransformProperty(ref visual, command, time);
            return;
        }

        if (command.Property >= VisualProperty.Shadow)
        {
            SetExtraProperty(ref visual, command, time);
            return;
        }

        (int first, int count) = command.Property switch
        {
            VisualProperty.Bounds => (X, 4),
            VisualProperty.Fill => (Red, 4),
            VisualProperty.CornerRadius => (Radius, 1),
            VisualProperty.Opacity => (Opacity, 1),
            VisualProperty.BorderWidth => (BorderWidth, 1),
            VisualProperty.BorderColor => (BorderRed, 4),
            VisualProperty.TextColor => (TextRed, 4),
            VisualProperty.ScrollOffset => (ScrollX, 2),
            _ => (0, 0),
        };

        bool animate = command.SpringDuration > 0;
        SpringSpec spec = animate ? new SpringSpec(command.SpringDuration, command.SpringBounce) : default;
        // A list that keeps to its end and is at it (a chat) stays there as it gets shorter or taller: the composer
        // under it growing a line moves the newest message up with the list's bottom edge, not behind the composer.
        bool keepEnd = command.Property == VisualProperty.Bounds
            && visual.Scrollable
            && visual.StickToEnd
            && !visual.ScrollbarDragging
            && _tracks[visual.TrackSlot][ScrollY].Target >= MaxScroll(ref visual, 1) - 1;
        // Colours are animated premultiplied, so a fade to or from transparent changes only coverage. Straight
        // RGBA would pass through darker shades: transparent is (0, 0, 0, 0), so a hover fill fading in from
        // it is half as bright at half alpha, darker than what is behind it (a dark flash on every hover change).
        bool color = command.Property is VisualProperty.Fill or VisualProperty.BorderColor or VisualProperty.TextColor;
        for (int i = 0; i < count; i++)
        {
            ref SpringTrack track = ref _tracks[visual.TrackSlot][first + i];
            double target = color && i < 3 ? command.Value[i] * command.Value[3] : command.Value[i];
            if (animate)
            {
                track.AnimateTo(target, spec, time);
                if (track.IsActive)
                {
                    ActiveTrackCount++; // corrected on next Tick
                }
            }
            else
            {
                track.Snap(target);
            }
        }

        if (keepEnd)
        {
            // On the same spring as the height, so the content's bottom edge moves with the list's.
            ref SpringTrack end = ref _tracks[visual.TrackSlot][ScrollY];
            double bottom = MaxScroll(ref visual, 1);
            if (end.Target != bottom)
            {
                if (animate)
                {
                    end.AnimateTo(bottom, spec, time);
                    if (end.IsActive)
                    {
                        ActiveTrackCount++;
                    }
                }
                else
                {
                    end.Snap(bottom);
                }
            }
        }
    }

    private void SetTransformProperty(ref Visual visual, in CompositorCommand command, double time)
    {
        if (visual.Xf == 0)
        {
            visual.Xf = AllocXform();
        }

        ref Xform xform = ref _xforms[visual.Xf - 1];
        int first = MoveX, count = 4;
        if (command.Property == VisualProperty.Rotation)
        {
            first = Rotation;
            count = 1;
            xform.OriginX = command.Value.Y;
            xform.OriginY = command.Value.Z;
        }

        bool animate = command.SpringDuration > 0;
        SpringSpec spec = animate ? new SpringSpec(command.SpringDuration, command.SpringBounce) : default;
        for (int i = 0; i < count; i++)
        {
            ref SpringTrack track = ref xform.Tracks[first + i];
            if (animate)
            {
                track.AnimateTo(command.Value[i], spec, time);
                if (track.IsActive)
                {
                    ActiveTrackCount++;
                }
            }
            else
            {
                track.Snap(command.Value[i]);
            }
        }

        _xformMoved = true;
    }

    private void SetGlassProperty(ref Visual visual, in CompositorCommand command)
    {
        if (visual.Extra == 0)
        {
            visual.Extra = AllocExtra();
        }

        ref Extra extra = ref _extras[visual.Extra - 1];
        switch (command.Property)
        {
            case VisualProperty.Glass:
                extra.GlassLook.Lens = command.Value;
                break;
            case VisualProperty.GlassLook:
                extra.GlassLook.Look = new Vector4(command.Value.X, command.Value.Y, 0, command.Value.W);
                extra.Glass = command.Value.Z > 0;
                break;
            case VisualProperty.GlassText:
                extra.GlassLook.Text = command.Value;
                break;
            case VisualProperty.GlassRim:
                extra.GlassLook.Rim = command.Value;
                break;
            case VisualProperty.GlassSurface:
                extra.GlassLook.Surface = command.Value;
                break;
            case VisualProperty.BorderSides:
                extra.BorderSides = command.Value;
                break;
            case VisualProperty.BorderLine:
                extra.BorderLine = command.Value.X;
                break;
            case VisualProperty.Liquid:
                extra.LiquidBlend = MathF.Max(0, command.Value.X);
                extra.LiquidGroup = BitConverter.SingleToInt32Bits(command.Value.Y);
                break;
        }
    }

    private void SetExtraProperty(ref Visual visual, in CompositorCommand command, double time)
    {
        if (visual.Extra == 0)
        {
            visual.Extra = AllocExtra();
        }

        ref Extra extra = ref _extras[visual.Extra - 1];
        if (command.Property == VisualProperty.ScrollGutter)
        {
            extra.Gutter = new Vector2(MathF.Max(0, command.Value.X), MathF.Max(0, command.Value.Y));
            return;
        }

        (int first, int count) = command.Property switch
        {
            VisualProperty.Shadow => (ShadowX, 4),
            VisualProperty.ShadowColor => (ShadowRed, 4),
            VisualProperty.GradientColor => (GradientRed, 4),
            VisualProperty.BoundsTrail => (TrailX0, 4),
            VisualProperty.ScrollbarHover => (BarHover, 1),
            _ => (GradientAngle, 1),
        };
        if (command.Property == VisualProperty.ScrollbarHover)
        {
            extra.BarHoverThickness = command.Value.Y;
        }

        if (command.Property == VisualProperty.Gradient)
        {
            extra.Gradient = (UI.GradientKind)(int)command.Value.Y;
            extra.StripeWidth = command.Value.Z;
        }

        Vector4 value = command.Value;
        if (command.Property == VisualProperty.BoundsTrail)
        {
            if (!extra.Trail)
            {
                // First use: the trail starts where the visual is. From zero, a segmented control's pill first moved
                // (after a morph placed it without a trail) by stretching out from the corner of its parent.
                ref Channels bounds = ref _tracks[visual.TrackSlot];
                double x = bounds[X].Value(time), y = bounds[Y].Value(time);
                extra.Tracks[TrailX0].Snap(x);
                extra.Tracks[TrailX0 + 1].Snap(y);
                extra.Tracks[TrailX0 + 2].Snap(x + bounds[Width].Value(time));
                extra.Tracks[TrailX0 + 3].Snap(y + bounds[Height].Value(time));
            }

            extra.Trail = true;
            value = new Vector4(value.X, value.Y, value.X + value.Z, value.Y + value.W);
        }

        bool animate = command.SpringDuration > 0;
        SpringSpec spec = animate ? new SpringSpec(command.SpringDuration, command.SpringBounce) : default;
        bool color = command.Property is VisualProperty.ShadowColor or VisualProperty.GradientColor;
        for (int i = 0; i < count; i++)
        {
            ref SpringTrack track = ref extra.Tracks[first + i];
            double target = color && i < 3 ? value[i] * value[3] : value[i];
            if (animate)
            {
                track.AnimateTo(target, spec, time);
                if (track.IsActive)
                {
                    ActiveTrackCount++;
                }
            }
            else
            {
                track.Snap(target);
            }
        }
    }
}
