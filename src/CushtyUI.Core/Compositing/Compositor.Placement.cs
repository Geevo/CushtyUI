using System.Globalization;
using System.Numerics;
using CushtyUI.Motion;
using Channel = CushtyUI.Compositing.VisualChannels.Channel;
using Reading = CushtyUI.Compositing.VisualChannels.Reading;

namespace CushtyUI.Compositing;

// Where each visual is in a frame: its springs sampled, what clips and moves it, the transform it is drawn in,
// and what it passes on to its children.
internal sealed partial class Compositor
{
    private void ResolveClips()
    {
        Compact();
        if (!_clipsDirty)
        {
            return;
        }

        _clipsDirty = false;
        _frameStale = true;
        if (_frame.Length < _count)
        {
            _frame = new Frame[_visuals.Length];
            _growths++;
        }

        for (int i = 0; i < _count; i++)
        {
            ref Visual visual = ref _visuals[i];
            // An ancestor must paint first (pre-order); anything else is treated as unclipped.
            visual.ClipIndex = visual.ClipId != 0
                && _indexById.TryGetValue(visual.ClipId, out int clipIndex)
                && clipIndex < i
                    ? clipIndex
                    : -1;
            // Only a later visual can name this one as its parent, so a single pass suffices.
            _frame[i].HasClipChildren = false;
            if (visual.ClipIndex >= 0)
            {
                _frame[visual.ClipIndex].HasClipChildren = true;
            }

            if (visual.Detail != 0)
            {
                ref Detail detail = ref _details[visual.Detail];
                bool follows = detail.ScrollXId != 0;
                detail.ScrollXIndex = follows && _indexById.TryGetValue(detail.ScrollXId, out int scrollIndex)
                    ? scrollIndex
                    : -1;
            }
        }
    }

    /// <summary>How much a stretching indicator thins: its height goes as its stretch to the minus this.</summary>
    public const float TrailThinning = 0.3f;

    // Drawn over the bounds and the trailing bounds: the leading edge from one, the trailing edge from the other.
    private static Vector4 WithTrail(Vector4 bounds, Reading trail, double time)
    {
        float x0 = MathF.Min(bounds.X, (float)trail.Value(TrailX0, time));
        float y0 = MathF.Min(bounds.Y, (float)trail.Value(TrailX0 + 1, time));
        float x1 = MathF.Max(bounds.X + bounds.Z, (float)trail.Value(TrailX0 + 2, time));
        float y1 = MathF.Max(bounds.Y + bounds.W, (float)trail.Value(TrailX0 + 3, time));
        // Like a drop it keeps its volume: stretched along its way it thins across it, about its middle.
        float width = x1 - x0, height = y1 - y0;
        float stretch = width / MathF.Max(1, bounds.Z);
        if (stretch > 1)
        {
            float thin = height * (1 - MathF.Pow(stretch, -TrailThinning));
            y0 += thin / 2;
            height -= thin;
        }

        return new Vector4(x0, y0, width, height);
    }

    private double SnapScroll(double offset) => Math.Floor((offset * Scale) + 0.5) / Scale;

    /// <summary>
    /// A scroll offset as drawn: whole device pixels at rest, exact while it moves, with <paramref name="carry"/> how
    /// far that puts what it scrolls from where the offset will rest (logical px; 0 at rest).
    /// </summary>
    private double PresentedScroll(Reading tracks, int channel, double time, out float carry)
    {
        double value = tracks.Value(channel, time);
        if (!tracks.IsActive(channel))
        {
            carry = 0;
            return SnapScroll(value);
        }

        carry = (float)(SnapScroll(tracks.Target(channel)) - value);
        return value;
    }

    private void ComputeFrame(double time)
    {
        EnsureOrder();
        ResolveClips();
        if (_frameTime == time && !NeedsRedraw)
        {
            return;
        }

        if (!_frameStale)
        {
            // Nothing placed has moved since the last frame: it stands, as a colour fades.
            _frameTime = time;
            if (_xformMoved || _xformMovedLastFrame)
            {
                ScrollVersion++;
            }

            _xformMovedLastFrame = false;
            _xformMoved = false;
            return;
        }

        FramesPlaced++;
        bool moving = false; // a spring that places something is still going: the next frame is placed again
        bool looping = false; // a transform's loop moves with the clock

        _worldCount = 1;
        // Round a window drawing its own shadow, nothing of the app's reaches the margin: a glow or a popup past the
        // window's edge is cut there, as the system's frame would cut it.
        RectF root = WindowClip;
        _cornerCount = 1;
        int rootCorners = AddCorners(WindowRadii);
        _worlds[0] = new World
        {
            Matrix = Matrix3x2.Identity,
            Inverse = Matrix3x2.Identity,
            ScreenClip = root,
            Settled = true,
        };
        bool scrollMoved = false;
        for (int i = 0; i < _count; i++)
        {
            ref Visual visual = ref _visuals[i];
            if (visual.Live || visual.Resample)
            {
                moving |= SampleBase(ref visual, time, ref scrollMoved);
            }

            Placement placement = Inherit(ref visual, root, rootCorners);
            if (_details[visual.Detail].ScrollXIndex >= 0)
            {
                FollowScroller(ref visual, ref placement, time);
            }

            looping |= Place(i, ref visual, ref placement, time);
        }

        _frameTime = time;
        bool xformMoving = false;
        for (int world = 1; world < _worldCount; world++)
        {
            xformMoving |= !_worlds[world].Settled;
        }

        if (scrollMoved || xformMoving || _xformMoved || _xformMovedLastFrame)
        {
            ScrollVersion++;
        }

        _xformMovedLastFrame = xformMoving;
        _xformMoved = false;
        _frameStale = moving || xformMoving || looping;
    }

    // What a visual takes from what clips it, and what moves it within that: the offset scrolling and pinning move it
    // by, the clip and its corners, the fade, the transform it is drawn in, and how far its text is carried from where
    // it will rest.
    private struct Placement
    {
        public double OffsetX;
        public double OffsetY;
        public RectF Clip;
        public int ClipCorners;
        public float Alpha;
        public float HitAlpha;
        public int World;
        public Vector2 Carry;
    }

    // Samples where a visual is, its opacity, corners and scroll offsets from its springs. Whether a spring that places
    // it is still going; scrollMoved is set when its scroll offset changed.
    private bool SampleBase(ref Visual visual, double time, ref bool scrollMoved)
    {
        Reading tracks = _tracks.Read(visual.TrackSlot);
        bool moving = visual.Live && PlacingActive(ref visual, tracks);
        visual.Base = new Vector4(
            (float)tracks.Value(X, time),
            (float)tracks.Value(Y, time),
            (float)tracks.Value(Width, time),
            (float)tracks.Value(Height, time));
        if (_extras[visual.Extra].Trail)
        {
            visual.Base = WithTrail(visual.Base, _extraTracks.Read(_extras[visual.Extra].Tracks), time);
        }

        visual.BaseOpacity = Math.Clamp((float)tracks.Value(Opacity, time), 0, 1);
        visual.BaseHitOpacity = (float)Math.Clamp(tracks.Target(Opacity), 0, 1);
        visual.BaseRadius = (float)tracks.Value(Radius, time);
        if (visual.Scrollable)
        {
            // At rest, whole device pixels, where text snaps. Moving, exact: snapped every frame the whole page
            // stepped a pixel at a time in a slow spring (the bounce back from overscroll), so its content is
            // drawn where it is and its text carried there from where it will rest (Frame.Carry).
            double scrolledX = PresentedScroll(tracks, ScrollX, time, out float carryX);
            double scrolledY = PresentedScroll(tracks, ScrollY, time, out float carryY);
            ref Detail detail = ref _details[visual.Detail];
            if (scrolledX != detail.BaseScrollX || scrolledY != detail.BaseScrollY)
            {
                scrollMoved = true;
            }

            detail.BaseScrollX = scrolledX;
            detail.BaseScrollY = scrolledY;
            detail.ScrollCarry = new Vector2(carryX, carryY);
        }

        visual.Resample = false;
        return moving;
    }

    // What the visual's clipping ancestor passes its children, or the window's for one with none.
    private Placement Inherit(ref Visual visual, RectF root, int rootCorners)
    {
        if (visual.ClipIndex < 0)
        {
            return new Placement { Clip = root, ClipCorners = rootCorners, Alpha = 1, HitAlpha = 1 };
        }

        ref Frame parent = ref _frame[visual.ClipIndex];
        return new Placement
        {
            OffsetX = parent.ChildOffsetX,
            OffsetY = parent.ChildOffsetY,
            Clip = visual.Unclipped ? root : parent.ChildClip,
            ClipCorners = visual.Unclipped ? rootCorners : parent.ChildClipCorners,
            Alpha = parent.Opacity,
            HitAlpha = parent.HitAlpha,
            World = parent.World,
            Carry = parent.ChildCarry,
        };
    }

    // A visual that follows another's scrolling rather than its parent's: sticky down it, pinned at a start or end
    // across it, or under pinned columns. One whose children follow is placed with them (PlaceChildren).
    private void FollowScroller(ref Visual visual, ref Placement placement, double time)
    {
        ref Detail follower = ref _details[visual.Detail];
        ref Visual scroller = ref _visuals[follower.ScrollXIndex];
        if (!scroller.Scrollable || follower.ScrollXMode == ScrollFollowMode.Children)
        {
            return;
        }

        if (follower.ScrollXMode == ScrollFollowMode.Sticky)
        {
            // Held at the scroller's top once scrolled to it, until its section's end pushes it on.
            double scrolledDown = PresentedScroll(_tracks.Read(scroller.TrackSlot), ScrollY, time, out float carryDown);
            double held = Math.Clamp(scrolledDown - follower.ScrollXLimits.X, 0, follower.ScrollXLimits.Y);
            placement.OffsetY += held;
            if (held > 0 && held < follower.ScrollXLimits.Y)
            {
                placement.Carry.Y -= carryDown;
            }

            return;
        }

        double scrolled = PresentedScroll(_tracks.Read(scroller.TrackSlot), ScrollX, time, out float scrollCarry);
        switch (follower.ScrollXMode)
        {
            case ScrollFollowMode.PinStart:
                // Put back by as far as the scroller has gone: still at its start.
                placement.OffsetX += scrolled;
                placement.Carry.X -= scrollCarry;
                break;
            case ScrollFollowMode.PinEnd:
                // Laid out at the content's end: held there as the box's own end.
                placement.OffsetX += scrolled - MaxScroll(ref scroller, 0);
                placement.Carry.X -= scrollCarry;
                break;
            case ScrollFollowMode.Under:
                // The pinned columns' edges, laid out where this is, moved as the pinned ones are moved.
                RectF clip = placement.Clip;
                double unscrolled = placement.OffsetX + scrolled;
                float left = MathF.Max(clip.X, (float)(unscrolled + follower.ScrollXLimits.X));
                float end = (float)(unscrolled - MaxScroll(ref scroller, 0) + follower.ScrollXLimits.Y);
                float right = MathF.Max(left, MathF.Min(clip.Right, end));
                placement.Clip = new RectF(left, clip.Y, right - left, clip.Height);
                break;
        }
    }

    // The visual's frame: where it is, its fade, its clip and transform, and whether it shows. Whether its transform
    // loops with the clock.
    private bool Place(int index, ref Visual visual, ref Placement placement, double time)
    {
        ref Frame frame = ref _frame[index];
        // Opacity applies to the subtree (as CSS opacity does): every link in the chain passes its own on.
        frame.Opacity = visual.BaseOpacity * placement.Alpha;
        frame.HitAlpha = placement.HitAlpha * visual.BaseHitOpacity;
        frame.Rect = new RectF(
            (float)(visual.Base.X + placement.OffsetX),
            (float)(visual.Base.Y + placement.OffsetY),
            visual.Base.Z,
            visual.Base.W);
        if (visual.Reveal)
        {
            // Growing into its place (or shrinking out of it): its text and what it holds are uncovered with its
            // box, as what follows it moves on the same spring, rather than drawn whole under what follows.
            Reading placing = _tracks.Read(visual.TrackSlot);
            if (placing.IsActive(Height) || placing.IsActive(Width) || placing.IsActive(Y))
            {
                placement.Clip = placement.Clip.Intersect(frame.Rect);
            }
            else
            {
                visual.Reveal = false;
            }
        }

        bool singular = false;
        if (visual.Xf != 0)
        {
            int outer = placement.World;
            placement.World = PushWorld(ref visual, frame.Rect, outer, ref placement.Clip, time, out singular);
            // The clip moved into the transform's space. Moved only, its rounded corners are where they were;
            // scaled or turned, it is square.
            Matrix3x2 matrix = _worlds[placement.World].Matrix;
            bool moved = matrix.M11 == 1 && matrix.M22 == 1 && matrix.M12 == 0 && matrix.M21 == 0;
            if (placement.World != outer && !moved)
            {
                placement.ClipCorners = 0;
            }
        }

        int world = placement.World;
        RectF clip = placement.Clip;
        frame.World = world;
        frame.Clip = clip;
        frame.ClipCorners = placement.ClipCorners;
        ref Detail detail = ref _details[visual.Detail];
        RectF shown = detail.BoxRects > 0 ? PiecesOf(detail.BoxExtent, visual.FontSize, frame.Rect) : frame.Rect;
        frame.Visible = !singular && shown.Intersects(clip)
            && (world == 0 || Bounds(_worlds[world].Matrix, shown).Intersects(_worlds[world].ScreenClip));
        frame.Carry = placement.Carry;
        // A field uses its own child clip for its text, marks and caret, even when it has no children.
        if (frame.HasClipChildren || visual.ClipText || visual.Id == _caretVisual || visual.Id == _decoVisual)
        {
            PlaceChildren(ref visual, ref frame, in placement, singular, time);
        }

        return visual.Xf != 0 && _xforms[visual.Xf].Loop != LoopKind.None;
    }

    // What the visual passes its children: their transform, offset, carry, clip and its corners, and its text's clip.
    private void PlaceChildren(ref Visual visual, ref Frame frame, in Placement placement, bool singular, double time)
    {
        RectF clip = placement.Clip;
        ref Detail detail = ref _details[visual.Detail];
        frame.ChildCarry = visual.Scrollable ? placement.Carry + detail.ScrollCarry : placement.Carry;
        frame.ChildOffsetX = placement.OffsetX - detail.BaseScrollX;
        if (detail.ScrollXIndex >= 0
            && detail.ScrollXMode == ScrollFollowMode.Children
            && _visuals[detail.ScrollXIndex].Scrollable)
        {
            // Sampled here, not taken from the scroller's frame: it may come later in paint order, and a header
            // a frame behind its table's columns would shear at every step of a scroll.
            ref Visual source = ref _visuals[detail.ScrollXIndex];
            Reading sourceScroll = _tracks.Read(source.TrackSlot);
            frame.ChildOffsetX -= PresentedScroll(sourceScroll, ScrollX, time, out float sourceCarry);
            frame.ChildCarry.X += sourceCarry;
        }

        frame.ChildOffsetY = placement.OffsetY - detail.BaseScrollY;
        if (singular)
        {
            frame.ChildClip = default;
        }
        else
        {
            frame.ChildClip = visual.PassThrough ? clip : clip.Intersect(ContentBox(ref visual, frame.Rect));
        }


        frame.ChildClipCorners = placement.ClipCorners;
        if (!singular && !visual.PassThrough)
        {
            float cornerRadius = visual.BaseRadius;
            if (cornerRadius > 0 || placement.ClipCorners != 0)
            {
                RectF box = ContentBox(ref visual, frame.Rect);
                Vector4 clipRadii = _corners[placement.ClipCorners];
                frame.ChildClipCorners = AddCorners(
                    ClipCorners(clip, clipRadii, box, cornerRadius, frame.ChildClip));
            }
        }
    }

    // Where these radii are in _corners: 0 for square ones, and one place for a run of the same.
    private int AddCorners(Vector4 radii)
    {
        if (radii == Vector4.Zero)
        {
            return 0;
        }

        if (_corners[_cornerCount - 1] == radii)
        {
            return _cornerCount - 1;
        }

        if (_cornerCount == _corners.Length)
        {
            Array.Resize(ref _corners, _cornerCount * 2);
            _growths++;
        }

        _corners[_cornerCount] = radii;
        return _cornerCount++;
    }

    // The channels that move where a visual is, or what it clips or hides (ComputeFrame's inputs), not its look.
    private const uint PlacingChannels = (1u << X) | (1u << Y) | (1u << Width) | (1u << Height)
        | (1u << Radius) | (1u << Opacity) | (1u << ScrollX) | (1u << ScrollY);

    // Whether any spring of the visual's that ComputeFrame samples is still going (or it is overscrolled, its trail
    // moving, or its transform moving or looping).
    private bool PlacingActive(ref Visual visual, Reading tracks)
    {
        if (visual.Overscrolled || visual.Xf != 0)
        {
            return true;
        }

        if (tracks.IsActive(X) || tracks.IsActive(Y) || tracks.IsActive(Width) || tracks.IsActive(Height)
            || tracks.IsActive(Radius) || tracks.IsActive(Opacity) || tracks.IsActive(ScrollX)
            || tracks.IsActive(ScrollY))
        {
            return true;
        }

        if (_extras[visual.Extra].Trail)
        {
            Reading extra = _extraTracks.Read(_extras[visual.Extra].Tracks);
            for (int channel = TrailX0; channel < TrailX0 + 4; channel++)
            {
                if (extra.IsActive(channel))
                {
                    return true;
                }
            }
        }

        return false;
    }

    /// <summary>
    /// The rounding of <paramref name="cut"/>'s corners, <paramref name="outer"/> (rounded by
    /// <paramref name="outerRadii"/>) cut by a box <paramref name="rect"/> rounded by <paramref name="radius"/>: each
    /// corner takes the rounding of the rect it comes from, and is square where the two rects cross.
    /// </summary>
    private static Vector4 ClipCorners(RectF outer, Vector4 outerRadii, RectF rect, float radius, RectF cut)
    {
        // A spring that overshoots can take a size below zero for a moment (a slider's fill on a bouncy spring).
        radius = Math.Clamp(radius, 0, MathF.Max(0, MathF.Min(rect.Width, rect.Height) * 0.5f));
        return new Vector4(
            Corner(cut.X, cut.Y, rect.X, rect.Y, radius, outer.X, outer.Y, outerRadii.X),
            Corner(cut.Right, cut.Y, rect.Right, rect.Y, radius, outer.Right, outer.Y, outerRadii.Y),
            Corner(cut.Right, cut.Bottom, rect.Right, rect.Bottom, radius, outer.Right, outer.Bottom, outerRadii.Z),
            Corner(cut.X, cut.Bottom, rect.X, rect.Bottom, radius, outer.X, outer.Bottom, outerRadii.W));

        static float Corner(
            float x, float y, float rectX, float rectY, float radius, float outerX, float outerY, float outerRadius)
        {
            const float Eps = 0.01f;
            bool own = MathF.Abs(x - rectX) < Eps && MathF.Abs(y - rectY) < Eps;
            bool outers = MathF.Abs(x - outerX) < Eps && MathF.Abs(y - outerY) < Eps;
            return (own, outers) switch
            {
                (true, true) => MathF.Max(radius, outerRadius),
                (true, false) => radius,
                (false, true) => outerRadius,
                (false, false) => 0,
            };
        }
    }

    /// <summary>
    /// The visual's own transform, if it isn't the identity: a new world composed onto <paramref name="parent"/>, with
    /// the clip carried into its space (exact unless an outer transform rotates: then the clip's bounding box). Returns
    /// the world the visual and what is under it are drawn in. A transform that collapses the visual (scale 0) is
    /// <paramref name="singular"/>.
    /// </summary>
    private int PushWorld(ref Visual visual, RectF rect, int parent, ref RectF clip, double time, out bool singular)
    {
        singular = false;
        ref Xform xform = ref _xforms[visual.Xf];
        ref XformChannels tracks = ref xform.Tracks;
        float tx = (float)tracks[MoveX].Value(time), ty = (float)tracks[MoveY].Value(time);
        float scaleWide = (float)tracks[ScaleX].Value(time), scaleTall = (float)tracks[ScaleY].Value(time);
        float degrees = (float)tracks[Rotation].Value(time);
        bool active = time < xform.SteppingUntil
            || tracks[MoveX].IsActive
            || tracks[MoveY].IsActive
            || tracks[ScaleX].IsActive
            || tracks[ScaleY].IsActive
            || tracks[Rotation].IsActive;
        if (xform.Loop != LoopKind.None && xform.LoopPeriod > 0)
        {
            // Looping motion counts as settled: it doesn't move what is hit (decorations), so it doesn't wake the app.
            double cycles = time / xform.LoopPeriod;
            float phase = (float)(cycles - Math.Floor(cycles));
            if (xform.Loop == LoopKind.Spin)
            {
                degrees += SpinAngle(xform, time);
            }
            else if (xform.Loop == LoopKind.Bounce)
            {
                // Up and back down in the first 40% of the period, then at rest; LoopFrom delays it.
                float bouncePhase = phase - xform.LoopFrom;
                bouncePhase -= MathF.Floor(bouncePhase);
                if (bouncePhase < 0.4f)
                {
                    ty -= xform.LoopSpan * rect.Height * MathF.Sin(bouncePhase / 0.4f * MathF.PI);
                }
            }
            else if (xform.Loop == LoopKind.Shimmer)
            {
                // Lights the glyphs where they are (Shimmer); nothing moves.
            }
            else if (xform.Loop == LoopKind.Sweep)
            {
                // From wholly off the window's left to wholly off its right at SweepSpeed, then LoopPeriod's rest;
                // where it is depends on the window and the clock, not on the visual's place.
                float across = (ViewportPixelWidth / Scale) + rect.Width;
                double cycle = (across / SweepSpeed) + xform.LoopPeriod;
                double at = time - (Math.Floor(time / cycle) * cycle);
                float travelled = (float)Math.Min(at * SweepSpeed, across);
                tx += -rect.Width + travelled - rect.X;
            }
            else
            {
                // Ease in and out.
                phase = phase < 0.5f
                    ? 4 * phase * phase * phase
                    : 1 - (4 * (1 - phase) * (1 - phase) * (1 - phase));
                tx += (xform.LoopFrom + (xform.LoopSpan * phase)) * rect.Width;
            }
        }

        if (tx == 0 && ty == 0 && scaleWide == 1 && scaleTall == 1 && degrees == 0)
        {
            return parent;
        }

        float cx = rect.X + (rect.Width * xform.OriginX), cy = rect.Y + (rect.Height * xform.OriginY);
        // Whole multiples of 90° are exact, so a quarter turn keeps edges on pixels.
        float radians = degrees * (MathF.PI / 180);
        float cos = MathF.Cos(radians), sin = MathF.Sin(radians);
        if (degrees % 90 == 0)
        {
            int quarter = (((int)(degrees / 90) % 4) + 4) % 4;
            (cos, sin) = quarter switch { 0 => (1f, 0f), 1 => (0f, 1f), 2 => (-1f, 0f), _ => (0f, -1f) };
        }
        // Row vectors (System.Numerics): scale, then rotate (clockwise on screen, y down), about the origin, then
        // translate.
        var local = new Matrix3x2(scaleWide * cos, scaleWide * sin, -scaleTall * sin, scaleTall * cos, 0, 0);
        local.Translation = new Vector2(cx + tx, cy + ty) - Vector2.Transform(new Vector2(cx, cy), local);
        if (!Matrix3x2.Invert(local, out Matrix3x2 localInverse))
        {
            singular = true;
            return parent;
        }

        ref World outer = ref _worlds[parent];
        if (_worldCount == _worlds.Length)
        {
            Array.Resize(ref _worlds, _worldCount * 2);
            _growths++;
        }

        ref World world = ref _worlds[_worldCount];
        world.Matrix = local * outer.Matrix;
        Matrix3x2.Invert(world.Matrix, out world.Inverse);
        world.Settled = !active && outer.Settled;
        bool moves = scaleWide == 1 && scaleTall == 1 && cos == 1 && sin == 0;
        if (parent == 0)
        {
            // Everything outside the outermost transform clips in the window, exactly. One that only moves keeps its
            // clip too, carried into its space, where it is still exact and its rounded corners can apply.
            world.ScreenClip = clip;
            clip = moves && clip.Width < RectF.Infinite.Width ? Bounds(localInverse, clip) : RectF.Infinite;
        }
        else
        {
            world.ScreenClip = outer.ScreenClip;
            if (clip.Width < RectF.Infinite.Width)
            {
                clip = Bounds(localInverse, clip);
            }
        }

        return _worldCount++;
    }

    /// <summary>Bounding box of <paramref name="rect"/> transformed by <paramref name="matrix"/>.</summary>
    private static RectF Bounds(in Matrix3x2 matrix, RectF rect)
    {
        Vector2 topLeft = Vector2.Transform(new Vector2(rect.X, rect.Y), matrix);
        Vector2 topRight = Vector2.Transform(new Vector2(rect.Right, rect.Y), matrix);
        Vector2 bottomLeft = Vector2.Transform(new Vector2(rect.X, rect.Bottom), matrix);
        Vector2 bottomRight = Vector2.Transform(new Vector2(rect.Right, rect.Bottom), matrix);
        Vector2 min = Vector2.Min(Vector2.Min(topLeft, topRight), Vector2.Min(bottomLeft, bottomRight));
        Vector2 max = Vector2.Max(Vector2.Max(topLeft, topRight), Vector2.Max(bottomLeft, bottomRight));
        return new RectF(min.X, min.Y, max.X - min.X, max.Y - min.Y);
    }

    /// <summary>
    /// The visuals a picture was asked for and not yet taken (<see cref="CommandKind.TakePicture"/>).
    /// </summary>
    public List<int> PicturesAsked { get; } = [];

    // How long a picture waits for motion to end (seconds): the change it was asked for with fades or slides in, and
    // a picture from the middle of that is no use. A page that never rests is taken as it is by then.
    private const double PictureWait = 1;
    private double _picturesBy;

    /// <summary>Whether the frame just drawn is the one to take the pictures asked for from.</summary>
    public bool PicturesDue(double time) => PicturesAsked.Count > 0 && (!IsAnimating || time >= _picturesBy);

    /// <summary>
    /// The part of the surface, in its pixels, that the visual shows in: its box where it's moved, scaled or turned
    /// to, less what clips it. Null when none of it is in the window.
    /// </summary>
    public (int X, int Y, int Width, int Height)? ShownPixels(int id, double time)
    {
        ComputeFrame(time);
        if (!_indexById.TryGetValue(id, out int index))
        {
            return null;
        }

        ref Frame frame = ref _frame[index];
        RectF shown = frame.Rect.Intersect(frame.Clip);
        if (frame.World > 0)
        {
            ref World world = ref _worlds[frame.World];
            shown = Bounds(world.Matrix, shown).Intersect(world.ScreenClip);
        }

        // A box between two pixels takes in both, less what rounding alone puts past an edge.
        const float Slack = 0.01f;
        int left = Math.Max(Inset, Inset + (int)MathF.Floor((shown.X * Scale) + Slack));
        int top = Math.Max(Inset, Inset + (int)MathF.Floor((shown.Y * Scale) + Slack));
        float right = MathF.Ceiling((shown.Right * Scale) - Slack);
        float bottom = MathF.Ceiling((shown.Bottom * Scale) - Slack);
        int width = (int)MathF.Min(ViewportPixelWidth - Inset, Inset + right) - left;
        int height = (int)MathF.Min(ViewportPixelHeight - Inset, Inset + bottom) - top;
        return width > 0 && height > 0 ? (left, top, width, height) : null;
    }

    /// <summary>Presented rect (after ancestors' scroll offsets) and the clip applied to it.</summary>
    public bool TryGetPresented(int id, double time, out RectF rect, out RectF clip)
    {
        ComputeFrame(time);
        if (!_indexById.TryGetValue(id, out int index))
        {
            rect = clip = default;
            return false;
        }

        rect = _frame[index].Rect;
        clip = _frame[index].Clip;
        return true;
    }

    /// <summary>
    /// Where a visual is drawn on screen, after its own and its ancestors' transforms (the bounding box, if one
    /// rotates), and the opacity it is drawn at (its own times its ancestors').
    /// </summary>
    public bool TryGetOnScreen(int id, double time, out RectF rect, out float opacity)
    {
        ComputeFrame(time);
        if (!_indexById.TryGetValue(id, out int index))
        {
            rect = default;
            opacity = 0;
            return false;
        }

        ref Frame frame = ref _frame[index];
        rect = frame.World == 0 ? frame.Rect : Bounds(_worlds[frame.World].Matrix, frame.Rect);
        opacity = frame.Opacity;
        return true;
    }

    private static readonly string[] ChannelNames =
    [
        "x", "y", "width", "height", "red", "green", "blue", "alpha", "radius", "opacity", "border width",
        "border red", "border green", "border blue", "border alpha", "text red", "text green", "text blue",
        "text alpha", "scroll x", "scroll y",
    ];

    private static readonly string[] ExtraNames =
    [
        "shadow x", "shadow y", "shadow blur", "shadow spread", "shadow red", "shadow green", "shadow blue",
        "shadow alpha", "gradient red", "gradient green", "gradient blue", "gradient alpha", "gradient angle",
        "gradient start", "trail left", "trail top", "trail right", "trail bottom", "scrollbar",
    ];

    private static readonly string[] XformNames = ["move x", "move y", "scale x", "scale y", "rotation"];

    /// <summary>
    /// Diagnostics only (allocates): what is still moving, <c>visual 12: opacity 0.4→1, move x 3→0; visual 15: …</c>,
    /// each visual as <paramref name="name"/> calls it. Past <paramref name="most"/> visuals, how many more.
    /// </summary>
    public string DescribeActive(double time, Func<int, string>? name = null, int most = 8)
    {
        Compact();
        var builder = new System.Text.StringBuilder();
        var moving = new List<string>();
        int more = 0;
        for (int i = 0; i < _count; i++)
        {
            moving.Clear();
            ref Visual visual = ref _visuals[i];
            AddMoving(_tracks[visual.TrackSlot], ChannelNames, time, moving);
            if (visual.Extra != 0)
            {
                AddMoving(_extraTracks[_extras[visual.Extra].Tracks], ExtraNames, time, moving);
            }

            if (visual.Xf != 0)
            {
                for (int channel = 0; channel < XformChannelCount; channel++)
                {
                    SpringTrack track = _xforms[visual.Xf].Tracks[channel];
                    if (track.IsActive)
                    {
                        moving.Add(Moving(XformNames[channel], track, time));
                    }
                }
            }

            if (moving.Count == 0)
            {
                continue;
            }

            if (most-- <= 0)
            {
                more++;
                continue;
            }

            builder.Append(builder.Length > 0 ? "; " : "")
                .Append(name?.Invoke(visual.Id) ?? $"visual {visual.Id}")
                .Append(": ")
                .AppendJoin(", ", moving);
        }

        return more > 0 ? builder.Append($"; and {more} more").ToString() : builder.ToString();
    }

    private static void AddMoving(
        VisualChannels.Channels channels,
        string[] names,
        double time,
        List<string> moving)
    {
        for (int channel = 0; channel < names.Length; channel++)
        {
            if (channels[channel].IsActive)
            {
                moving.Add(Moving(names[channel], channels[channel].Track, time));
            }
        }
    }

    private static string Moving(string name, in SpringTrack track, double time)
    {
        track.Sample(time, out double value, out _);
        return string.Create(CultureInfo.InvariantCulture, $"{name} {value:G4}→{track.Target:G4}");
    }
}
