using System.Numerics;
using CushtyUI.Imaging;
using CushtyUI.Motion;
using Channel = CushtyUI.Compositing.VisualChannels.Channel;
using Channels = CushtyUI.Compositing.VisualChannels.Channels;

namespace CushtyUI.Compositing;

// What each command the UI thread sends does to the visuals it names.
internal sealed partial class Compositor
{
    /// <summary>
    /// Does what a command says, with the glyphs that came with it (<see cref="CommandQueue.GlyphsOf"/>).
    /// </summary>
    public void Apply(in CompositorCommand command, ReadOnlySpan<PlacedGlyph> glyphs = default)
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
                FrameOnceResized(in command);
                ViewportPixelWidth = (int)command.Value.X;
                ViewportPixelHeight = (int)command.Value.Y;
                Scale = command.Value.Z;
                Inset = (int)command.Value.W;
                break;
            case CommandKind.SetOrder:
                if (_indexById.TryGetValue(command.VisualId, out int orderIndex)
                    && _visuals[orderIndex].Order != (int)command.Value.X)
                {
                    _visuals[orderIndex].Order = (int)command.Value.X;
                    _orderDirty = true;
                }

                break;
            case CommandKind.SetBackground:
                SetWindowColor(0, command);
                break;
            case CommandKind.TakePicture:
                if (PicturesAsked.Count == 0)
                {
                    _picturesBy = command.Time + PictureWait;
                }

                PicturesAsked.Add(command.VisualId);
                NeedsRedraw = true;
                break;
            case CommandKind.Trim:
                Trim();
                break;
            case CommandKind.Expect:
                Expect((int)command.Value.X);
                break;
            case CommandKind.SetLoop:
                SetLoop(in command);
                break;
            case CommandKind.SetWindowActive:
                SetFrameActive(command.Value.X != 0, time);
                break;
            case CommandKind.SetWindowBlurred:
                Blurred = command.Value.X != 0;
                NeedsRedraw = true;
                break;
            case CommandKind.SetWindowHidden:
                _hidden = command.Value.X != 0;
                if (!_hidden)
                {
                    NeedsRedraw = true;
                }

                break;
            case CommandKind.SetScreenLocked:
                _screenLocked = command.Value.X != 0;
                if (!_screenLocked)
                {
                    NeedsRedraw = true;
                }

                break;
            case CommandKind.SetChromeColor:
                {
                    SetWindowColor(1 + command.VisualId, command);
                    break;
                }
            case CommandKind.SetClip:
                if (_indexById.TryGetValue(command.VisualId, out int clippedIndex))
                {
                    _visuals[clippedIndex].ClipId = (int)command.Value.X;
                    _visuals[clippedIndex].Unclipped = command.Value.Y != 0;
                    _visuals[clippedIndex].PassThrough = command.Value.Z != 0;
                    _visuals[clippedIndex].NoHit = command.Value.W != 0;
                    _clipsDirty = true;
                }

                break;
            case CommandKind.SetHole:
                s_holes?.Set(this, command);

                break;
            case CommandKind.SetScrollFollow:
                if (_indexById.TryGetValue(command.VisualId, out int followIndex))
                {
                    ref Detail follower = ref DetailOf(ref _visuals[followIndex]);
                    follower.ScrollXId = (int)command.Value.X;
                    follower.ScrollXMode = (ScrollFollowMode)(int)command.Value.Y;
                    follower.ScrollXLimits = new Vector2(command.Value.Z, command.Value.W);
                    _clipsDirty = true;
                    NeedsRedraw = true;
                }

                break;
            case CommandKind.SetText:
                if (_indexById.TryGetValue(command.VisualId, out int textIndex))
                {
                    BeginText(
                        ref _visuals[textIndex], (int)command.Value.X, (int)command.Value.Y, command.Value.Z, time);
                    _visuals[textIndex].ClipText = command.Value.W != 0;
                }

                break;
            case CommandKind.SetSurface:
                SurfaceUpdate update = SurfaceUpdates.Take();
                if (MaxSurfaceSide != 0 && _indexById.TryGetValue(command.VisualId, out int surfaceIndex))
                {
                    ref SurfaceContent? content = ref DetailOf(ref _visuals[surfaceIndex]).Surface;
                    if (update.Create == null)
                    {
                        content = null;
                        break;
                    }

                    if (content?.Create != update.Create)
                    {
                        content = new SurfaceContent(update.Create);
                    }

                    content.State = update.State;
                    content.Animate = update.Animate;
                }

                break;
            case CommandKind.SetImage:
                if (_indexById.TryGetValue(command.VisualId, out int imageIndex))
                {
                    _visuals[imageIndex].ImageId = (int)command.Value.X;
                    _visuals[imageIndex].ImageFit = (ImageFit)(int)command.Value.Y;
                    _visuals[imageIndex].ImagePixelated = command.Value.W != 0;
                }

                break;
            case CommandKind.SetPath:
                if (_indexById.TryGetValue(command.VisualId, out int pathIndex))
                {
                    _visuals[pathIndex].PathId = (int)command.Value.X;
                }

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
                if (_indexById.TryGetValue(command.VisualId, out int glyphIndex))
                {
                    ref Visual glyphVisual = ref _visuals[glyphIndex];
                    if (glyphVisual.GlyphFill < glyphVisual.GlyphCount)
                    {
                        _glyphs[glyphVisual.GlyphStart + glyphVisual.GlyphFill++] = new PlacedGlyph
                        {
                            Glyph = (uint)command.Value.X,
                            X = command.Value.Y,
                            Y = command.Value.Z,
                            Ink = (uint)command.Value.W,
                        };
                    }
                }

                break;
            case CommandKind.SetTextFrom:
                if (_indexById.TryGetValue(command.VisualId, out int keptIndex))
                {
                    ref Visual keptText = ref _visuals[keptIndex];
                    keptText.GlyphFill = Math.Min(keptText.GlyphFill, (int)command.Value.X);
                }

                break;
            case CommandKind.TextGlyphs:
                AddGlyphs(command.VisualId, glyphs);
                break;
            case CommandKind.SetRects:
                if (_indexById.TryGetValue(command.VisualId, out int rectsIndex))
                {
                    BeginRects(ref _visuals[rectsIndex], (int)command.Value.X);
                }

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
                if (_indexById.TryGetValue(command.VisualId, out int rangeIndex))
                {
                    ref Detail range = ref DetailOf(ref _visuals[rangeIndex]);
                    range.ScrollOrigin = command.Value.X;
                    range.ScrollDocument = command.Value.Y;
                }

                break;
            case CommandKind.ScrollIntoView or CommandKind.ScrollIntoViewCentred:
                if (_indexById.TryGetValue(command.VisualId, out int revealIndex))
                {
                    bool centred = command.Kind == CommandKind.ScrollIntoViewCentred;
                    _visuals[revealIndex].Live = true;
                    SpringSpec spring = command.SpringDuration > 0 ? new(command.SpringDuration, 0) : ScrollSpring;
                    Reveal(ref _visuals[revealIndex], command.Value, time, centred, spring);
                }

                break;
            case CommandKind.SeekScroll:
                if (_indexById.TryGetValue(command.VisualId, out int seekIndex))
                {
                    _visuals[seekIndex].Live = true;
                    Seek(ref _visuals[seekIndex], command.Value, time);
                }

                break;
            case CommandKind.ScrollBy:
                if (_indexById.TryGetValue(command.VisualId, out int scrollByIndex))
                {
                    _visuals[scrollByIndex].Live = true;
                    if (command.Value.Z != 0)
                    {
                        ScrollWithin(scrollByIndex, command.Value.X, command.Value.Y, time);
                    }
                    else
                    {
                        ScrollChain(scrollByIndex, command.Value.X, command.Value.Y, time);
                    }
                }

                break;
            case CommandKind.ScrollTo:
                if (_indexById.TryGetValue(command.VisualId, out int scrollToIndex))
                {
                    _visuals[scrollToIndex].Live = true;
                    ScrollTo(ref _visuals[scrollToIndex], command.Value, time);
                }

                break;
            case CommandKind.BoundsShift:
                if (_indexById.TryGetValue(command.VisualId, out int carriedIndex))
                {
                    Channels carried = _tracks[_visuals[carriedIndex].TrackSlot];
                    carried[X].Shift(command.Value.X);
                    carried[Y].Shift(command.Value.Y);
                    carried[Width].Shift(command.Value.Z);
                    carried[Height].Shift(command.Value.W);
                    ShiftTrail(in _visuals[carriedIndex], command.Value);
                }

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

    // A visual that turns, pulses or sweeps for as long as it's there.
    private void SetLoop(in CompositorCommand command)
    {
        if (!_indexById.TryGetValue(command.VisualId, out int index))
        {
            return;
        }

        ref Visual visual = ref _visuals[index];
        if (visual.Xf == 0 && command.Value.X == 0)
        {
            return;
        }

        ref Xform xform = ref XformOf(ref visual);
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
            _growths++;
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

        ref Detail detail = ref _details[_visuals[index].Detail];
        if (detail.RectFill < detail.RectCount)
        {
            _rects[detail.RectStart + detail.RectFill++] = new TextRect
            {
                Rect = command.Value,
                Kind = command.Kind,
            };
            if (command.Kind == CommandKind.BoxRect)
            {
                bool firstPiece = detail.BoxRects == 0;
                detail.BoxExtent = Extend(detail.BoxExtent, command.Value, firstPiece);
                detail.BoxRects++;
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
        ref Detail detail = ref DetailOf(ref visual);
        detail.ScrollExtent = new Vector2(command.Value.X, command.Value.Y);
        detail.ScrollbarSize = command.Value.Z;
        if (atEnd && visual.StickToEnd)
        {
            Channel end = _tracks[visual.TrackSlot][ScrollY];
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
            Channels follower = _tracks[_visuals[followerIndex].TrackSlot];
            Channels led = _tracks[_visuals[ledIndex].TrackSlot];
            follower[X].Follow(led[X]);
            follower[X].Shift(command.Value.Y);
            follower[Y].Follow(led[Y]);
            follower[Y].Shift(command.Value.Z);
            TrailFollows(in _visuals[followerIndex], led, command.Value.Y, command.Value.Z);
            if (follower[X].IsActive || follower[Y].IsActive)
            {
                ActiveTrackCount++; // corrected on next Tick
            }
        }
    }

    // The trailing edges of what stretches as it moves go where the rest of it is put.
    private void ShiftTrail(ref readonly Visual visual, Vector4 shift)
    {
        if (visual.Extra != 0 && _extras[visual.Extra].Trail)
        {
            Channels trail = _extraTracks[_extras[visual.Extra].Tracks];
            trail[TrailX0].Shift(shift.X);
            trail[TrailX0 + 1].Shift(shift.Y);
            trail[TrailX0 + 2].Shift(shift.X + shift.Z);
            trail[TrailX0 + 3].Shift(shift.Y + shift.W);
        }
    }

    private void TrailFollows(ref readonly Visual visual, Channels led, float dx, float dy)
    {
        if (visual.Extra != 0 && _extras[visual.Extra].Trail)
        {
            Channels size = _tracks[visual.TrackSlot];
            Channels trail = _extraTracks[_extras[visual.Extra].Tracks];
            trail[TrailX0].Follow(led[X]);
            trail[TrailX0 + 1].Follow(led[Y]);
            trail[TrailX0 + 2].Follow(led[X]);
            trail[TrailX0 + 2].Shift(size[Width].Target);
            trail[TrailX0 + 3].Follow(led[Y]);
            trail[TrailX0 + 3].Shift(size[Height].Target);
            ShiftTrail(in visual, new Vector4(dx, dy, 0, 0));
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
            Channels tracks = _tracks[visual.TrackSlot];
            // Rows above measured as they came into view, on the way to the end of a list that keeps to its
            // end (jump to the newest message): holding them still would stop that many pixels short of the
            // end, and then the list no longer follows what comes in. It goes on to the end instead.
            bool toEnd = visual.StickToEnd
                && !visual.ScrollbarDragging
                && tracks[ScrollY].Target >= MaxScroll(ref visual, 1) - 1;
            // And on the way to the very top, rows measured above don't move where that is.
            bool toTop = command.Value.Z != 0 && tracks[ScrollY].IsActive && tracks[ScrollY].Target <= 0;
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
            else if (toTop)
            {
                tracks[ScrollY].AnimateTo(0, ScrollSpring, time);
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
            ref Detail detail = ref DetailOf(ref visual);
            detail.PinnedGlyphs = Math.Max(0, (int)command.Value.X);
            detail.PinnedEdge = command.Value.Y;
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
            Channel track = _tracks[visual.TrackSlot][first + i];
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
            Channel end = _tracks[visual.TrackSlot][ScrollY];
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
        ref Xform xform = ref XformOf(ref visual);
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
        bool stepped = false;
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
                stepped |= track.Target != command.Value[i];
                track.Snap(command.Value[i]);
            }
        }

        if (stepped)
        {
            StepTransform(ref xform, time);
        }

        _xformMoved = true;
    }

    private void SetGlassProperty(ref Visual visual, in CompositorCommand command)
    {
        ref Extra extra = ref ExtraOf(ref visual);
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
        ref Extra extra = ref ExtraOf(ref visual);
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
            _ => (GradientAngle, 2),
        };
        if (command.Property == VisualProperty.ScrollbarHover)
        {
            extra.BarHoverThickness = command.Value.Y;
        }

        if (command.Property == VisualProperty.Gradient)
        {
            extra.Gradient = (GradientKind)(int)command.Value.Y;
            extra.StripeWidth = command.Value.Z;
        }

        Channels tracks = _extraTracks[extra.Tracks];
        Vector4 value = command.Value;
        if (command.Property == VisualProperty.Gradient)
        {
            value.Y = value.W; // its angle, then its start
        }

        if (command.Property == VisualProperty.BoundsTrail)
        {
            if (!extra.Trail)
            {
                // First use: the trail starts where the visual is. From zero, a segmented control's pill first moved
                // (after a morph placed it without a trail) by stretching out from the corner of its parent.
                Channels bounds = _tracks[visual.TrackSlot];
                double x = bounds[X].Value(time), y = bounds[Y].Value(time);
                tracks[TrailX0].Snap(x);
                tracks[TrailX0 + 1].Snap(y);
                tracks[TrailX0 + 2].Snap(x + bounds[Width].Value(time));
                tracks[TrailX0 + 3].Snap(y + bounds[Height].Value(time));
            }

            extra.Trail = true;
            value = new Vector4(value.X, value.Y, value.X + value.Z, value.Y + value.W);
        }

        bool animate = command.SpringDuration > 0;
        SpringSpec spec = animate ? new SpringSpec(command.SpringDuration, command.SpringBounce) : default;
        bool color = command.Property is VisualProperty.ShadowColor or VisualProperty.GradientColor;
        for (int i = 0; i < count; i++)
        {
            Channel track = tracks[first + i];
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
