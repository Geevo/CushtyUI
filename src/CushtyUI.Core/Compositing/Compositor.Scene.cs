using System.Numerics;
using CushtyUI.Imaging;
using CushtyUI.Platform;
using CushtyUI.Scene;
using CushtyUI.Text;
using Reading = CushtyUI.Compositing.VisualChannels.Reading;

namespace CushtyUI.Compositing;

// The scene drawn from the placed visuals: boxes, their shadows and rings, groups and glass, images, paths, plots,
// marks, the caret and the window's own frame.
internal sealed partial class Compositor
{
    /// <summary>Samples every visual at <paramref name="time"/> into <paramref name="scene"/>.</summary>
    public void BuildScene(Scene.Scene scene, double time)
    {
        SampleWindowColors(time);
        ComputeFrame(time);
        int resets = Glyphs?.Resets ?? 0, imageResets = Images.Resets;
        BuildSceneOnce(scene, time);
        // An atlas was full and got cleared mid-frame: earlier glyphs or images point at stale texels. Redo once.
        if ((Glyphs != null && Glyphs.Resets != resets) || Images.Resets != imageResets)
        {
            bool again;
            do
            {
                resets = Glyphs?.Resets ?? 0;
                imageResets = Images.Resets;
                BuildSceneOnce(scene, time);

                // Cleared again: the images, or the icons, on screen don't fit their atlas together.
                again = Images.Resets != imageResets && Images.ReduceDetail();
                again |= Glyphs != null && Glyphs.Resets != resets && Glyphs.ReduceDetail();
            }
            while (again);
        }

        NeedsRedraw = false;
    }

    private void BuildSceneOnce(Scene.Scene scene, double time)
    {
        _sceneTime = time;
        scene.Clear();
        Images.BeginPass();
        Glyphs?.BeginPass();
        for (int world = 1; world < _worldCount; world++)
        {
            scene.AddTransform(TransformPrimitive.From(_worlds[world].Matrix, _worlds[world].ScreenClip));
        }

        var counts = new SceneCounts();
        float scale = Scale;
        if (Inset > 0)
        {
            EmitWindowFrame(scene, scale, time);
        }

        _loopsDrawn = false;
        LastLiquidGroups = 0;
        LastLayers = 0;
        _groupDepth = 0;
        _barDepth = 0;
        for (int i = 0; i < _count; i++)
        {
            EmitVisual(scene, i, scale, time, ref counts);
        }

        CloseBefore(scene, _count);
        scene.CurrentTransform = 0;
        scene.CurrentClipRadii = default;
        if (Inset > 0)
        {
            EmitInnerOutline(scene, scale);
        }

        LastGlyphCount = counts.Glyphs;
        LastImageCount = counts.Images;
        LastCulledCount = counts.Culled;
    }

    // What a scene drew, for the frame's statistics.
    private struct SceneCounts
    {
        public int Glyphs;
        public int Images;
        public int Culled;
    }

    // One visual: the group its opacity opens, then a span's pieces of its lines, or its box and what's in it.
    private void EmitVisual(Scene.Scene scene, int index, float scale, double time, ref SceneCounts counts)
    {
        ref Frame frame = ref _frame[index];
        ref Visual visual = ref _visuals[index];
        CloseBefore(scene, index);
        // An element with an opacity of its own is drawn with what is under it as one group, faded once (CSS's
        // opacity): its fill doesn't show through its text, nor one child through another.
        if (visual.BaseOpacity < 1 && frame.Opacity > 0)
        {
            BeginGroup(scene, index);
        }

        // A loop keeps frames coming while it shows. A sweep's light rests outside its block between crossings,
        // not drawn, and comes back: it keeps them coming while what clips it shows. Any other loop moves where
        // it is, so one culled is out of sight (scrolled off) and asks for none.
        bool looping = visual.Xf != 0
            && _xforms[visual.Xf].Loop != LoopKind.None
            && !_xforms[visual.Xf].SpinHeld;
        bool sweeping = looping && _xforms[visual.Xf].Loop == LoopKind.Sweep;
        if (sweeping
            && !frame.Visible
            && visual.ClipIndex >= 0
            && _frame[visual.ClipIndex].Visible
            && frame.Opacity > 0)
        {
            _loopsDrawn = true;
        }

        if (!frame.Visible)
        {
            counts.Culled++;
            return;
        }

        float opacity = frame.Opacity / GroupAlpha;
        if (opacity <= 0)
        {
            return;
        }

        if (visual.Scrollable && _details[visual.Detail].ScrollbarSize > 0)
        {
            PushBar(index);
        }

        if (looping)
        {
            _loopsDrawn = true;
        }

        scene.CurrentTransform = frame.World;
        scene.CurrentClipRadii = _corners[frame.ClipCorners];
        _textClip = visual.ClipText ? InsideBorder(ref visual, frame.Rect, frame.ChildClip, time) : frame.Clip;
        if (_details[visual.Detail].BoxRects > 0)
        {
            counts.Glyphs += EmitSpan(scene, ref visual, ref frame, opacity, scale, time);
            return;
        }

        float width = MathF.Max(0, frame.Rect.Width);
        float height = MathF.Max(0, frame.Rect.Height);
        EmitBox(scene, index, ref visual, ref frame, width, height, opacity, time);
        if (_holeIds != null)
        {
            s_holes!.Emit(this, scene, index);
        }

        EmitPictures(scene, ref visual, ref frame, width > 0 && height > 0, opacity, scale, time, ref counts);

        counts.Glyphs += EmitText(scene, ref visual, ref frame, opacity, scale, time);
    }

    // A span: its fill and border are drawn in its pieces of each line, not over the paragraph, then its marks and
    // text in the order a box's are. The glyphs drawn.
    private int EmitSpan(Scene.Scene scene, ref Visual visual, ref Frame frame, float opacity, float scale, double time)
    {
        EmitRects(scene, ref visual, ref frame, opacity, CommandKind.BoxRect, time);
        ref Detail detail = ref _details[visual.Detail];
        bool marks = detail.RectFill > detail.BoxRects;
        if (marks)
        {
            EmitRects(scene, ref visual, ref frame, opacity, CommandKind.MatchRect, time);
            EmitRects(scene, ref visual, ref frame, opacity, CommandKind.SelectRect, time);
        }

        int glyphs = 0;
        if (visual.GlyphFill > 0 && Glyphs != null)
        {
            glyphs = EmitGlyphs(scene, ref visual, ref frame, opacity, scale, time);
        }

        if (marks)
        {
            EmitRects(scene, ref visual, ref frame, opacity, CommandKind.LineRect, time);
            EmitRects(scene, ref visual, ref frame, opacity, CommandKind.SpellRect, time);
        }

        return glyphs;
    }

    // An element's box: a liquid group's shape, its shadow, then glass, a gradient or a fill with its border, and a
    // ring's arc over its track.
    private void EmitBox(
        Scene.Scene scene, int index, ref Visual visual, ref Frame frame, float width, float height, float opacity,
        double time)
    {
        Reading tracks = _tracks.Read(visual.TrackSlot);
        ref Extra extra = ref _extras[visual.Extra];
        Reading extraTracks = _extraTracks.Read(extra.Tracks);
        // A liquid group draws its members' boxes as one shape; members then draw only their contents.
        if (extra.LiquidBlend > 0)
        {
            EmitLiquid(scene, index, ref extra, ref frame, time);
            return;
        }

        if (frame.InLiquid)
        {
            frame.InLiquid = false;
            return;
        }

        if (visual.Extra != 0)
        {
            EmitShadow(scene, extraTracks, tracks, ref frame, width, height, opacity, time);
        }

        // Invisible containers (no fill, no border) exist for layout and hit testing only.
        // Glass under an opaque tint shows nothing through: drawn as a plain fill, it costs no backdrop.
        bool sized = width > 0 && height > 0;
        // On a CPU adapter glass is its tint alone, as a fill.
        bool glass = extra.Glass && sized && !_software && tracks.Value(Alpha, time) < 0.999;
        if (glass)
        {
            ref QuadPrimitive quad = ref AddBoxQuad(scene, ref frame, tracks, width, height, opacity, time);
            quad.Background = Straight(tracks, Red, time);
            quad.BorderColor = Straight(tracks, BorderRed, time);
            quad.BorderWidth = MathF.Max(0, (float)tracks.Value(BorderWidth, time));
            quad.Kind = QuadPrimitive.KindGlass;
            quad.Glass = scene.AddGlass(extra.GlassLook);
        }

        bool gradient = !glass && extra.Gradient != GradientKind.None && sized
            && (tracks.Value(Alpha, time) > 0 || extraTracks.Value(GradientRed + 3, time) > 0);
        // A ring's arc goes over its border, the track: drawn after it, below.
        bool ring = gradient && GradientKinds.IsRing(extra.Gradient);
        if (gradient && !ring)
        {
            ref QuadPrimitive quad = ref AddBoxQuad(scene, ref frame, tracks, width, height, opacity, time);
            quad.Background = Straight(tracks, Red, time);
            quad.BorderColor = Straight(extraTracks, GradientRed, time);
            // A checker has no angle; above 0 there, it is a dot's radius.
            quad.BorderWidth = extra.Gradient switch
            {
                GradientKind.Checker => 0,
                GradientKind.Dots => MathF.Max((float)extraTracks.Value(GradientAngle, time), 0.05f),
                _ => (float)extraTracks.Value(GradientAngle, time),
            };
            quad.GlyphScale = extra.Gradient switch
            {
                GradientKind.Radial => 1,
                GradientKind.RadialToEdges => 2,
                // Stripes: 3 and up, the band's width in logical px above 2.
                GradientKind.Stripes => 2 + MathF.Max(extra.StripeWidth, 0.25f),
                // A checker or dots: below 0, the square's width in logical px.
                GradientKind.Checker or GradientKind.Dots => -MathF.Max(extra.StripeWidth, 0.25f),
                _ => 0,
            };
            quad.Kind = QuadPrimitive.KindGradient;
        }

        bool hasFill = !glass
            && ((!gradient && tracks.Value(Alpha, time) > 0)
                || (tracks.Value(BorderAlpha, time) > 0 && tracks.Value(BorderWidth, time) > 0));
        if (hasFill && sized)
        {
            ref QuadPrimitive quad = ref AddBoxQuad(scene, ref frame, tracks, width, height, opacity, time);
            quad.Background = gradient ? default : Straight(tracks, Red, time);
            quad.BorderColor = Straight(tracks, BorderRed, time);
            quad.BorderWidth = MathF.Max(0, (float)tracks.Value(BorderWidth, time));
            quad.GlyphScale = 0;
            quad.Kind = QuadPrimitive.KindRect;
            if (visual.Extra != 0 && (extra.BorderSides != Vector4.Zero || extra.BorderLine != 0))
            {
                SidedBorder(ref quad, ref extra);
            }
        }

        if (ring)
        {
            EmitRing(
                scene, ref extra, extraTracks, tracks, ref frame, width, height, opacity, time);
        }
    }

    // A quad over the element's box with its corners, fade and clip; what fills it is the caller's.
    private static ref QuadPrimitive AddBoxQuad(
        Scene.Scene scene, ref Frame frame, Reading tracks, float width, float height, float opacity, double time)
    {
        ref QuadPrimitive quad = ref scene.AddQuad();
        quad.Bounds = new Vector4(frame.Rect.X, frame.Rect.Y, width, height);
        float radius = Math.Clamp((float)tracks.Value(Radius, time), 0, MathF.Min(width, height) * 0.5f);
        quad.CornerRadii = new Vector4(radius);
        quad.Opacity = opacity;
        quad.Clip = ToVector(frame.Clip);
        return ref quad;
    }

    // What an element draws in its box besides text: an image, a path, a GPU surface or a plot.
    private void EmitPictures(
        Scene.Scene scene, ref Visual visual, ref Frame frame, bool sized, float opacity, float scale, double time,
        ref SceneCounts counts)
    {
        if (visual.ImageId != 0 && sized && EmitImage(scene, ref visual, ref frame, opacity, scale, time))
        {
            counts.Images++;
        }

        if (visual.PathId != 0 && sized && Glyphs != null)
        {
            counts.Glyphs += EmitPath(scene, ref visual, ref frame, opacity, scale, time);
        }

        ref Detail detail = ref _details[visual.Detail];
        if (sized && detail.Surface is { } content)
        {
            int limit = (int)Math.Min(MaxSurfaceSide, 4096u); // At most 64 MiB for one RGBA8 target.
            float density = Math.Min(scale, limit / Math.Max(frame.Rect.Width, frame.Rect.Height));
            int width = Math.Clamp((int)MathF.Round(frame.Rect.Width * density), 1, limit);
            int height = Math.Clamp((int)MathF.Round(frame.Rect.Height * density), 1, limit);
            int index = scene.QuadCount;
            ref QuadPrimitive quad = ref AddBoxQuad(
                scene, ref frame, _tracks.Read(visual.TrackSlot), frame.Rect.Width, frame.Rect.Height, opacity, time);
            quad.Kind = QuadPrimitive.KindImage;
            quad.Background = Vector4.One;
            quad.BorderColor = new Vector4(0, 0, width, height);
            (scene.Surfaces ??= []).Add(new SurfaceDraw(content, index, width, height, scale, time));
            _loopsDrawn |= content.Animate && visual.RetireGroup == 0;
        }

        if (detail.RectFill > 2 && _rects[detail.RectStart].Kind == CommandKind.PlotStyle)
        {
            EmitPlot(scene, ref visual, ref frame, opacity, time);
        }
    }

    // An element's text and what goes with it, in order: highlights, matches and the selection under the glyphs,
    // lines and misspellings over them, then underlines and the caret. The glyphs drawn.
    private int EmitText(Scene.Scene scene, ref Visual visual, ref Frame frame, float opacity, float scale, double time)
    {
        // A multi-line field scrolls its own text, caret and marks, not children: they move by its offset, clipped
        // to it as they always are, while its box and bar stay put.
        RectF box = frame.Rect;
        RectF textClip = _textClip;
        RectF childClip = frame.ChildClip;
        // Its run is in two parts then, each going down: the text, and the numbers after it.
        ref Detail detail = ref _details[visual.Detail];
        bool pinned = visual.ClipText && detail.PinnedGlyphs > 0;
        if (visual.ClipText && visual.Scrollable)
        {
            frame.Rect = new RectF(
                box.X - (float)detail.BaseScrollX, box.Y - (float)detail.BaseScrollY, box.Width, box.Height);
        }

        if (pinned)
        {
            // Line numbers at its left: what scrolls across goes under the gutter they stay in.
            float edge = box.X + detail.PinnedEdge;
            _textClip = ClipLeft(textClip, edge);
            frame.ChildClip = ClipLeft(childClip, edge);
        }

        bool decorated = visual.Id == _decoVisual && _decoCount > 0;
        if (decorated)
        {
            EmitDecorations(scene, ref frame, opacity, underlines: false, time);
        }

        bool marks = detail.RectFill > 0;
        if (marks)
        {
            EmitRects(scene, ref visual, ref frame, opacity, CommandKind.MatchRect, time);
            EmitRects(scene, ref visual, ref frame, opacity, CommandKind.SelectRect, time);
            EmitRects(scene, ref visual, ref frame, opacity, CommandKind.InactiveSelectRect, time);
        }

        int glyphs = 0;
        if (visual.GlyphFill > 0 && Glyphs != null)
        {
            int scrolls = pinned ? Math.Max(0, visual.GlyphFill - detail.PinnedGlyphs) : visual.GlyphFill;
            glyphs = EmitGlyphs(scene, ref visual, ref frame, opacity, scale, time, 0, scrolls);
            if (scrolls < visual.GlyphFill)
            {
                glyphs += EmitPinnedGlyphs(scene, ref visual, ref frame, opacity, scale, time, box, textClip);
            }
        }

        if (marks)
        {
            EmitRects(scene, ref visual, ref frame, opacity, CommandKind.LineRect, time);
            EmitRects(scene, ref visual, ref frame, opacity, CommandKind.SpellRect, time);
        }

        if (decorated)
        {
            EmitDecorations(scene, ref frame, opacity, underlines: true, time);
        }

        if (visual.Id == _caretVisual)
        {
            EmitCaret(scene, ref frame, opacity, scale, time);
        }

        frame.Rect = box;
        _textClip = textClip;
        frame.ChildClip = childClip;
        return glyphs;
    }

    private struct Group
    {
        public int Start;     // the group's own visual
        public int End;       // the first visual after the group's own and its descendants'
        public int Token;     // from Scene.BeginLayer
        public float Alpha;   // its whole opacity, its ancestors' included
    }

    private Group[] _groups = new Group[8];
    private int _groupDepth;

    /// <summary>Layers the last scene drew (groups whose parts overlap, faded as one).</summary>
    public int LastLayers { get; private set; }

    // The opacity what is drawn now is relative to: that of the innermost group open.
    private float GroupAlpha => _groupDepth > 0 ? _groups[_groupDepth - 1].Alpha : 1;

    private void BeginGroup(Scene.Scene scene, int root)
    {
        if (_groupDepth == _groups.Length)
        {
            Array.Resize(ref _groups, _groups.Length * 2);
            _growths++;
        }

        _groups[_groupDepth++] = new Group
        {
            Start = root,
            End = SubtreeEnd(root),
            Token = scene.BeginLayer(),
            Alpha = _frame[root].Opacity,
        };
    }

    // The first visual after root's descendants. They follow it in paint order: each is placed under it or under one of
    // them, which come before it.
    private int SubtreeEnd(int root)
    {
        int end = root + 1;
        while (end < _count && _visuals[end].ClipIndex >= root)
        {
            end++;
        }

        return end;
    }

    // Scrollbars waiting to be drawn: a container's bar goes over its own contents, drawn when they end, and under
    // whatever comes after it (a dialog over a list doesn't show the list's bar through it).
    private (int Start, int End)[] _bars = new (int, int)[8];
    private int _barDepth;

    private void PushBar(int container)
    {
        if (_barDepth == _bars.Length)
        {
            Array.Resize(ref _bars, _bars.Length * 2);
            _growths++;
        }

        _bars[_barDepth++] = (container, SubtreeEnd(container));
    }

    // Before visual `next` draws: the bars and groups that end before it, innermost first. A popup placed in a
    // scroll container but not clipped to it draws over the container's bar, which is drawn before it.
    private void CloseBefore(Scene.Scene scene, int next)
    {
        bool popup = next < _count && _visuals[next].Unclipped;
        while (true)
        {
            int groupStart = _groupDepth > 0 ? _groups[_groupDepth - 1].Start : -1;
            bool groupEnds = _groupDepth > 0 && _groups[_groupDepth - 1].End <= next;
            bool barInside = _barDepth > 0 && _bars[_barDepth - 1].Start >= groupStart;
            bool barEnds = barInside && (_bars[_barDepth - 1].End <= next || popup);
            if (barEnds)
            {
                EmitBar(scene, _bars[--_barDepth].Start);
            }
            else if (groupEnds && !barInside)
            {
                EndGroup(scene);
            }
            else if (groupEnds)
            {
                // A bar opened inside the group and ending with it: drawn before the group closes.
                EmitBar(scene, _bars[--_barDepth].Start);
            }
            else
            {
                break;
            }
        }
    }

    private double _sceneTime; // the time the scene being built is drawn at

    // Where the own text, caret and marks of the visual being drawn go: a field's inside its border, so lines it
    // scrolls pass under the border rather than over it (as they did, over a focused field's thicker one); anything
    // else's in the clip it's drawn in.
    private RectF _textClip;

    private RectF InsideBorder(ref Visual visual, RectF rect, RectF clip, double time)
    {
        float border = MathF.Max(0, (float)_tracks.Read(visual.TrackSlot).Value(BorderWidth, time));
        if (border == 0)
        {
            return clip;
        }

        RectF box = ContentBox(ref visual, rect);
        var inside = new RectF(
            box.X + border,
            box.Y + border,
            MathF.Max(0, box.Width - (2 * border)),
            MathF.Max(0, box.Height - (2 * border)));
        return clip.Intersect(inside);
    }

    // What a container's content is clipped to: all of it, or short of the strip a scroller keeps for its bars.
    private RectF ContentBox(ref Visual visual, RectF rect)
    {
        Vector2 gutter = _extras[visual.Extra].Gutter;
        if (gutter == Vector2.Zero)
        {
            return rect;
        }

        return new RectF(rect.X, rect.Y, MathF.Max(0, rect.Width - gutter.X), MathF.Max(0, rect.Height - gutter.Y));
    }

    private void EmitBar(Scene.Scene scene, int container)
    {
        ref Visual visual = ref _visuals[container];
        ref Frame frame = ref _frame[container];
        scene.CurrentTransform = frame.World;
        scene.CurrentClipRadii = _corners[frame.ClipCorners];
        // With the pointer over its bar the thumb widens towards the content and takes the hover colour.
        float hover = 0;
        ref Detail detail = ref _details[visual.Detail];
        float thickness = detail.ScrollbarSize;
        if (visual.Extra != 0)
        {
            ref Extra extra = ref _extras[visual.Extra];
            hover = Math.Clamp((float)_extraTracks[extra.Tracks][BarHover].Value(_sceneTime), 0, 1);
            if (extra.BarHoverThickness > thickness)
            {
                thickness += (extra.BarHoverThickness - thickness) * hover;
            }
        }

        for (int axis = 0; axis < 2; axis++)
        {
            double offset = axis == 0 ? detail.BaseScrollX : detail.BaseScrollY;
            Vector2 extent = detail.ScrollExtent;
            if (axis == 1 && detail.ScrollDocument > 0)
            {
                // Part of a longer document: the thumb is where the view is in all of it.
                offset += detail.ScrollOrigin;
                extent.Y = detail.ScrollDocument;
            }

            if (!Scrollbars.Thumb(frame.Rect, extent, thickness, axis, offset, out RectF thumb))
            {
                continue;
            }

            ColorF color = visual.ScrollbarDragging
                ? ScrollbarActiveColor
                : ScrollbarColor.Mix(ScrollbarHoverColor, hover);
            ref QuadPrimitive quad = ref scene.AddQuad();
            quad.Bounds = new Vector4(thumb.X, thumb.Y, thumb.Width, thumb.Height);
            quad.CornerRadii = new Vector4(thickness * 0.5f);
            quad.Background = color.ToVector4();
            quad.BorderColor = default;
            quad.BorderWidth = 0;
            quad.GlyphScale = 0;
            quad.Opacity = frame.Opacity / GroupAlpha;
            quad.Clip = ToVector(frame.Clip);
            quad.Kind = QuadPrimitive.KindRect;
        }
    }

    private void EndGroup(Scene.Scene scene)
    {
        ref Group group = ref _groups[--_groupDepth];
        if (scene.EndLayer(group.Token, group.Alpha / GroupAlpha))
        {
            LastLayers++;
        }
    }

    /// <summary>Liquid groups the last scene drew (one quad each).</summary>
    public int LastLiquidGroups { get; private set; }

    /// <summary>Most shapes a liquid group draws in one quad; further members draw their own boxes.</summary>
    public const int MaxLiquidShapes = 8;

    /// <summary>
    /// Emits liquid group <paramref name="root"/>: one quad over its members' boxes (up to
    /// <see cref="MaxLiquidShapes"/>, visible, under the same transform), and marks them so they draw only their
    /// contents. Members' shadows and borders are not drawn.
    /// </summary>
    private void EmitLiquid(Scene.Scene scene, int root, ref Extra group, ref Frame groupFrame, double time)
    {
        int id = _visuals[root].Id;
        int start = -1, count = 0;
        float x0 = float.MaxValue, y0 = float.MaxValue, x1 = float.MinValue, y1 = float.MinValue;
        float groupOpacity = MathF.Max(groupFrame.Opacity, 1e-4f);
        RectF clip = default;
        for (int j = root + 1; j < _count && count < MaxLiquidShapes; j++)
        {
            ref Visual member = ref _visuals[j];
            if (_extras[member.Extra].LiquidGroup != id)
            {
                continue;
            }

            ref Frame memberFrame = ref _frame[j];
            float width = MathF.Max(0, memberFrame.Rect.Width);
            float height = MathF.Max(0, memberFrame.Rect.Height);
            if (!memberFrame.Visible
                || memberFrame.Opacity <= 0
                || width <= 0
                || height <= 0
                || memberFrame.World != groupFrame.World)
            {
                continue;
            }

            Reading tracks = _tracks.Read(member.TrackSlot);
            float radius = Math.Clamp((float)tracks.Value(Radius, time), 0, MathF.Min(width, height) * 0.5f);
            var shape = new LiquidShape
            {
                Rect = new Vector4(memberFrame.Rect.X, memberFrame.Rect.Y, width, height),
                Fill = Straight(tracks, Red, time),
                Params = new Vector4(radius, MathF.Min(1, memberFrame.Opacity / groupOpacity), 0, 0),
            };
            int index = scene.AddLiquid(shape);
            if (count == 0)
            {
                start = index;
                clip = memberFrame.Clip;
            }
            else
            {
                clip = clip.Union(memberFrame.Clip);
            }

            count++;
            memberFrame.InLiquid = true;
            x0 = MathF.Min(x0, memberFrame.Rect.X);
            y0 = MathF.Min(y0, memberFrame.Rect.Y);
            x1 = MathF.Max(x1, memberFrame.Rect.X + width);
            y1 = MathF.Max(y1, memberFrame.Rect.Y + height);
        }

        if (count == 0)
        {
            return;
        }

        LastLiquidGroups++;
        // The smooth minimum grows the union by up to a quarter of the blend distance.
        float blend = group.LiquidBlend, grow = (blend * 0.25f) + 1;
        ref QuadPrimitive quad = ref scene.AddQuad();
        quad.Bounds = new Vector4(x0 - grow, y0 - grow, x1 - x0 + (2 * grow), y1 - y0 + (2 * grow));
        quad.CornerRadii = new Vector4(blend, 0, 0, 0);
        quad.Opacity = groupFrame.Opacity / GroupAlpha;
        quad.Clip = ToVector(clip);
        quad.Kind = QuadPrimitive.KindLiquid;
        quad.Glass = group.Glass && !_software ? scene.AddGlass(group.GlassLook) : -1;
        quad.LiquidStart = start;
        quad.LiquidCount = count;
    }

    /// <summary>
    /// Draws the visual's image with its fit: the drawn rect (snapped to device pixels) and the part of the image
    /// shown in it, from the mip level nearest above the size the whole image is drawn at.
    /// </summary>
    private bool EmitImage(
        Scene.Scene scene, ref Visual visual, ref Frame frame, float opacity, float scale, double time)
    {
        ImageSource? source = Images.Resolve(visual.ImageId);
        if (source == null)
        {
            return false;
        }

        RectF rect = frame.Rect;
        float imageWidth = source.Size.X, imageHeight = source.Size.Y;
        if (imageWidth <= 0 || imageHeight <= 0 || rect.Width <= 0 || rect.Height <= 0)
        {
            return false;
        }
        // imageScale: logical px per natural px. shownLeft, shownTop, shownRight, shownBottom: the part of the image
        // shown, as fractions.
        float imageScale, shownLeft = 0, shownTop = 0, shownRight = 1, shownBottom = 1;
        RectF drawn;
        switch (visual.ImageFit)
        {
            case ImageFit.Fill:
                drawn = rect;
                imageScale = MathF.Max(rect.Width / imageWidth, rect.Height / imageHeight);
                break;
            case ImageFit.Cover:
                {
                    imageScale = MathF.Max(rect.Width / imageWidth, rect.Height / imageHeight);
                    // The fraction shown.
                    float shownWidth = rect.Width / (imageWidth * imageScale);
                    float shownHeight = rect.Height / (imageHeight * imageScale);
                    (shownLeft, shownRight) = ((1 - shownWidth) * 0.5f, (1 + shownWidth) * 0.5f);
                    (shownTop, shownBottom) = ((1 - shownHeight) * 0.5f, (1 + shownHeight) * 0.5f);
                    drawn = rect;
                    break;
                }
            case ImageFit.None:
                {
                    imageScale = 1;
                    float x = rect.X + ((rect.Width - imageWidth) * 0.5f);
                    float y = rect.Y + ((rect.Height - imageHeight) * 0.5f);
                    float x0 = MathF.Max(x, rect.X), y0 = MathF.Max(y, rect.Y);
                    float x1 = MathF.Min(x + imageWidth, rect.Right), y1 = MathF.Min(y + imageHeight, rect.Bottom);
                    drawn = new RectF(x0, y0, x1 - x0, y1 - y0);
                    (shownLeft, shownRight) = ((x0 - x) / imageWidth, (x1 - x) / imageWidth);
                    (shownTop, shownBottom) = ((y0 - y) / imageHeight, (y1 - y) / imageHeight);
                    break;
                }
            default: // Contain
                imageScale = MathF.Min(rect.Width / imageWidth, rect.Height / imageHeight);
                drawn = new RectF(
                    rect.X + ((rect.Width - (imageWidth * imageScale)) * 0.5f),
                    rect.Y + ((rect.Height - (imageHeight * imageScale)) * 0.5f),
                    imageWidth * imageScale,
                    imageHeight * imageScale);
                break;
        }
        // Whole device pixels: a letterboxed image otherwise starts mid-pixel and every edge is soft.
        // Under a scroll still moving, snapped where it will rest and carried from there with the text (Frame.Carry).
        Vector2 carry = frame.Carry * scale;
        float left = PixelSnap.Round((drawn.X * scale) - carry.X) + carry.X;
        float top = PixelSnap.Round((drawn.Y * scale) - carry.Y) + carry.Y;
        float right = PixelSnap.Round((drawn.Right * scale) - carry.X) + carry.X;
        float bottom = PixelSnap.Round((drawn.Bottom * scale) - carry.Y) + carry.Y;
        if (right <= left || bottom <= top)
        {
            return false;
        }

        float worldScale = WorldScale(frame.World);
        float neededWidth = imageWidth * imageScale * scale * worldScale;
        float neededHeight = imageHeight * imageScale * scale * worldScale;
        ImageEntry entry;
        ImageSource.BlockImage? compressed = source.Compressed;
        if (compressed != null && Math.Max(compressed.Width, compressed.Height) > LargestBlockImage)
        {
            compressed = null;
        }

        // The GPU holds the blocks at one size. Shrunk past half, whole texels fall between the ones it reads, and fine
        // lines come out as stripes that crawl as the picture moves. The atlas has smaller sizes, already smoothed.
        // A picture on screen that shrinks this far keeps its blocks until those are decoded, so it never blinks out.
        if (compressed != null && compressed.Width > 2 * neededWidth && compressed.Height > 2 * neededHeight)
        {
            compressed.RequestPixels(source);
            if (source.HasPixels || !compressed.Drawn)
            {
                compressed = null;
            }
        }

        if (compressed != null)
        {
            entry = new ImageEntry(0, 0, compressed.Width, compressed.Height);
        }
        else
        {
            if (!source.HasPixels)
            {
                source.Compressed!.RequestPixels(source);
                return false;
            }

            int level = Images.ChooseLevel(source, neededWidth, neededHeight);
            entry = Images.Get(source, level);
        }

        ref QuadPrimitive quad = ref scene.AddQuad();
        quad.Bounds = new Vector4(left / scale, top / scale, (right - left) / scale, (bottom - top) / scale);
        float radius = Math.Clamp(
            (float)_tracks.Read(visual.TrackSlot).Value(Radius, time),
            0,
            MathF.Min(quad.Bounds.Z, quad.Bounds.W) * 0.5f);
        quad.CornerRadii = new Vector4(radius);
        quad.Background = Vector4.One;
        quad.BorderColor = new Vector4(
            entry.X + (shownLeft * entry.Width),
            entry.Y + (shownTop * entry.Height),
            (shownRight - shownLeft) * entry.Width,
            (shownBottom - shownTop) * entry.Height);
        quad.Opacity = opacity;
        quad.Clip = ToVector(frame.Clip);
        quad.Kind = QuadPrimitive.KindImage;
        if (compressed != null)
        {
            scene.HasBlockImages = true;
            compressed.Drawn = true;
            quad.BlockImage = source.Id;

            // How the shader tells it from the atlas's 1. A number, as some GPUs round an id's bits to zero.
            quad.Background.X = compressed.StraightAlpha ? 0 : 2;
        }

        quad.GlyphScale = visual.ImagePixelated ? worldScale : 0;
        return true;
    }

    /// <summary>
    /// Draws the visual's vector path in its text colour: the view box fitted into the visual (aspect kept, centred),
    /// its origin on a whole device pixel, rasterized once per path and size into the coverage atlas.
    /// </summary>
    private int EmitPath(Scene.Scene scene, ref Visual visual, ref Frame frame, float opacity, float scale, double time)
    {
        Vector4 color = Straight(_tracks.Read(visual.TrackSlot), TextRed, time);
        if (color.W <= 0)
        {
            return 0;
        }

        VectorPathInfo info = PathInfo(visual.PathId);
        if (info.Width <= 0)
        {
            return 0;
        }

        RectF rect = frame.Rect;
        float fit = MathF.Min(rect.Width / info.Width, rect.Height / info.Height);
        Vector2 origin = new(
            rect.X + ((rect.Width - (info.Width * fit)) * 0.5f), rect.Y + ((rect.Height - (info.Height * fit)) * 0.5f));
        RectF clip = frame.Clip;
        Vector2 local = origin;
        float zoom = 1;
        bool resample = false;
        if (frame.World != 0)
        {
            ref World world = ref _worlds[frame.World];
            if (SnapsToWindow(in world, out zoom))
            {
                // A settled scale and move: drawn in the window, rasterized at the size it appears.
                local = origin;
                origin = Vector2.Transform(origin, world.Matrix);
                clip = Bounds(world.Matrix, clip).Intersect(world.ScreenClip);
            }
            else
            {
                zoom = WorldScale(frame.World);
                if (NearRest(frame.World))
                {
                    // As text does (see EmitTransformedGlyphs): the bitmap it rests with, where it will be.
                    zoom = 1;
                    origin = new Vector2(PixelSnap.Round(origin.X * scale), PixelSnap.Round(origin.Y * scale)) / scale;
                }
                else if (!world.Settled)
                {
                    zoom = SizeBucket(fit * scale * zoom) / (fit * scale);
                }

                resample = true;
            }
        }

        GlyphEntry entry = Glyphs!.GetPath(visual.PathId, fit * scale * zoom, MathF.Max(info.Width, info.Height));
        if (entry.Width == 0)
        {
            return 0;
        }

        Vector4 box = GlyphBox(entry);

        scene.CurrentTransform = resample ? frame.World : 0; // snapped: in the window
        ref QuadPrimitive quad = ref scene.AddQuad();
        if (resample)
        {
            // Through the transform: the bitmap is resampled, its texels 1 / (scale · zoom) local px apart.
            float texelSize = 1 / (scale * zoom);
            quad.Bounds = new Vector4(
                origin.X + (box.X * texelSize),
                origin.Y - (box.Y * texelSize),
                box.Z * texelSize,
                box.W * texelSize);
            quad.GlyphScale = 1 / zoom;
        }
        else
        {
            float inverseScale = 1 / scale;
            // A move still moving: see EmitTransformedGlyphs.
            bool glide = frame.World != 0 && !_worlds[frame.World].Settled;
            if (glide)
            {
                origin = local;
            }

            float ox = PixelSnap.Round(origin.X * scale), oy = PixelSnap.Round(origin.Y * scale);
            if (glide)
            {
                ox += _worlds[frame.World].Matrix.M31 * scale;
                oy += _worlds[frame.World].Matrix.M32 * scale;
            }
            else if (frame.World == 0)
            {
                // Its own move, as text's (see EmitGlyphs): snapped where it rests, carried the rest of the way.
                Vector2 own = Glide(_tracks.Read(visual.TrackSlot), time, scale, out glide) + (frame.Carry * scale);
                glide |= own != Vector2.Zero;
                if (glide)
                {
                    ox = PixelSnap.Round((origin.X * scale) - own.X) + own.X;
                    oy = PixelSnap.Round((origin.Y * scale) - own.Y) + own.Y;
                }
            }

            quad.Bounds = new Vector4(
                (ox + box.X) * inverseScale,
                (oy - box.Y) * inverseScale,
                box.Z * inverseScale,
                box.W * inverseScale);
            if (glide)
            {
                quad.GlyphScale = 1;
            }
        }

        quad.CornerRadii = new Vector4(entry.X, entry.Y, entry.Width, entry.Height);
        quad.Background = color;
        quad.Opacity = opacity;
        quad.Clip = ToVector(clip);
        // A layered icon keeps its own colours.
        quad.Kind = entry.Color ? QuadPrimitive.KindColorGlyph : QuadPrimitive.KindGlyph;
        ResampleIfScaled(ref quad, entry);
        scene.CurrentTransform = frame.World;
        return 1;
    }

    private readonly record struct VectorPathInfo(float Width, float Height);
    private readonly Dictionary<int, VectorPathInfo> _pathInfo = [];

    /// <summary>A path's view box size, looked up once (the registry takes a lock).</summary>
    private VectorPathInfo PathInfo(int id)
    {
        if (_pathInfo.TryGetValue(id, out VectorPathInfo info))
        {
            return info;
        }

        info = VectorPath.Find(id) is { } path ? new VectorPathInfo(path.ViewBox.Width, path.ViewBox.Height) : default;
        _pathInfo[id] = info;
        return info;
    }

    // A window with its own frame: its shadow in the margin round it, its outline and its background, under everything
    // else, as FrameStyle says the desktop's frames are drawn. The shadow changes with focus (SetFrameActive).
    private void EmitWindowFrame(Scene.Scene scene, float scale, double time)
    {
        float inset = Inset / scale;
        float width = (ViewportPixelWidth / scale) - (2 * inset);
        float height = (ViewportPixelHeight / scale) - (2 * inset);

        if (width <= 0 || height <= 0)
        {
            return;
        }

        FrameStyle style = FrameStyle;
        var surface = new Vector4(-inset, -inset, width + (2 * inset), height + (2 * inset));
        Vector4 radii = WindowRadii;
        Span<FrameShadow> shadows = stackalloc FrameShadow[4];
        int count = style.ShadowsAt(FrameActiveAt(time, out _), shadows);
        if (_software && count > 1)
        {
            shadows[0] = Strongest(shadows[..count]);
            count = 1;
        }

        float corner = style.CornerAt(style.TopCorner, scale) + style.ShadowCornerExtra;
        // Split the window's shadow and outer outline into four perimeter strips around the opaque interior so the
        // GPU never rasterises the millions of hidden pixels behind the window background.
        float maxRadius = MathF.Max(corner, MathF.Max(MathF.Max(radii.X, radii.Y), MathF.Max(radii.Z, radii.W)));
        float cut = maxRadius + 2;
        Span<Vector4> strips = stackalloc Vector4[4];
        int stripCount = 1;
        if (width > (2 * cut) && height > (2 * cut))
        {
            strips[0] = new Vector4(-inset, -inset, width + (2 * inset), inset + cut);
            strips[1] = new Vector4(-inset, height - cut, width + (2 * inset), inset + cut);
            strips[2] = new Vector4(-inset, cut, inset + cut, height - (2 * cut));
            strips[3] = new Vector4(width - cut, cut, inset + cut, height - (2 * cut));
            stripCount = 4;
        }
        else
        {
            strips[0] = surface;
        }

        for (int i = 0; i < count; i++)
        {
            FrameShadow shadow = shadows[i];
            float alpha = shadow.Alpha * style.ShadowColor.A;
            if (alpha <= 0)
            {
                continue;
            }

            float castWidth = width + (2 * shadow.Spread), castHeight = height + (2 * shadow.Spread);
            if (castWidth <= 0 || castHeight <= 0)
            {
                continue;
            }

            var bounds = new Vector4(shadow.X - shadow.Spread, shadow.Y - shadow.Spread, castWidth, castHeight);
            var shadowRadii = new Vector4(MathF.Max(0, corner + (style.ShadowCornerGrows ? shadow.Spread : 0)));
            Vector4 shadowColor = style.ShadowColor.ToVector4() with { W = alpha };
            var cutout = new Vector4(shadow.X, shadow.Y, shadow.Spread, 0); // cut out under the window
            for (int strip = 0; strip < stripCount; strip++)
            {
                ref QuadPrimitive quad = ref scene.AddQuad();
                quad.Bounds = bounds;
                quad.CornerRadii = shadowRadii;
                quad.Background = shadowColor;
                quad.BorderColor = cutout;
                quad.BorderWidth = shadow.Sigma;
                quad.Opacity = 1;
                quad.Clip = strips[strip];
                quad.Kind = QuadPrimitive.KindShadow;
            }
        }

        if (style.OutlineContrast > 0)
        {
            // Outside the window, so under its background: a ring the outline's width round it. It's filled, which is
            // cheaper, but where the background doesn't hide what is under it.
            float outline = FrameStyle.OutlineWidth(scale);
            var outlineBounds = new Vector4(-outline, -outline, width + (2 * outline), height + (2 * outline));
            var outlineRadii = new Vector4(radii.X + outline, radii.Y + outline, radii.Z + outline, radii.W + outline);
            Vector4 outlineColor = Background.Mix(WindowTextColor, style.OutlineContrast).ToVector4() with { W = 1 };
            for (int strip = 0; strip < stripCount; strip++)
            {
                ref QuadPrimitive quad = ref scene.AddQuad();
                quad.Bounds = outlineBounds;
                quad.CornerRadii = outlineRadii;
                if (Blurred)
                {
                    quad.BorderColor = outlineColor;
                    quad.BorderWidth = outline;
                }
                else
                {
                    quad.Background = outlineColor;
                }

                quad.Opacity = 1;
                quad.Clip = strips[strip];
                quad.Kind = QuadPrimitive.KindRect;
            }
        }

        ref QuadPrimitive background = ref scene.AddQuad();
        background.Bounds = new Vector4(0, 0, width, height);
        background.CornerRadii = radii;
        background.Background = WindowFill.ToVector4() with { W = Blurred ? DesktopTintColor.A : 1 };
        background.Opacity = 1;
        background.Clip = surface;
        background.Kind = QuadPrimitive.KindRect;
    }

    // Adwaita's outline is the window's own, inside its edge, over what the app drew there.
    private void EmitInnerOutline(Scene.Scene scene, float scale)
    {
        ColorF color = FrameStyle.InnerOutline;
        if (color.A <= 0)
        {
            return;
        }

        float inset = Inset / scale;
        float width = (ViewportPixelWidth / scale) - (2 * inset);
        float height = (ViewportPixelHeight / scale) - (2 * inset);
        if (width <= 0 || height <= 0)
        {
            return;
        }

        ref QuadPrimitive quad = ref scene.AddQuad();
        quad.Bounds = new Vector4(0, 0, width, height);
        quad.CornerRadii = WindowRadii;
        quad.Background = default;
        quad.BorderColor = color.ToVector4();
        quad.BorderWidth = 1;
        quad.Opacity = 1;
        quad.Clip = new Vector4(0, 0, width, height);
        quad.Kind = QuadPrimitive.KindRect;
    }

    // The layer of the window's shadow that shows most: the one drawn alone on a CPU adapter.
    private static FrameShadow Strongest(ReadOnlySpan<FrameShadow> shadows)
    {
        FrameShadow strongest = shadows[0];
        foreach (FrameShadow shadow in shadows)
        {
            if (shadow.Alpha > strongest.Alpha)
            {
                strongest = shadow;
            }
        }

        return strongest;
    }

    /// <summary>
    /// The visual's drop shadow, behind its fill: the casting shape is its rect offset and grown by the spread.
    /// </summary>
    private static void EmitShadow(
        Scene.Scene scene,
        Reading shadow,
        Reading tracks,
        ref Frame frame,
        float width,
        float height,
        float opacity,
        double time)
    {
        Vector4 color = Straight(shadow, ShadowRed, time);
        if (color.W <= 0)
        {
            return;
        }

        float spread = (float)shadow.Value(ShadowSpread, time);
        float castWidth = width + (2 * spread), castHeight = height + (2 * spread);
        if (castWidth <= 0 || castHeight <= 0)
        {
            return;
        }

        float ox = (float)shadow.Value(ShadowX, time), oy = (float)shadow.Value(ShadowY, time);
        float blur = MathF.Max(0, (float)shadow.Value(ShadowBlur, time));
        float radius = Math.Clamp((float)tracks.Value(Radius, time), 0, MathF.Min(width, height) * 0.5f);
        if (radius > 0)
        {
            radius = Math.Clamp(radius + spread, 0, MathF.Min(castWidth, castHeight) * 0.5f);
        }

        ref QuadPrimitive quad = ref scene.AddQuad();
        quad.Bounds = new Vector4(frame.Rect.X + ox - spread, frame.Rect.Y + oy - spread, castWidth, castHeight);
        quad.CornerRadii = new Vector4(radius);
        quad.Background = color;
        quad.BorderColor = new Vector4(ox, oy, spread, 0);
        quad.BorderWidth = blur * 0.5f; // sigma
        quad.GlyphScale = 0;
        quad.Opacity = opacity;
        quad.Clip = ToVector(frame.Clip);
        quad.Kind = QuadPrimitive.KindShadow;
    }

    private static Vector4 Straight(Reading tracks, int first, double time) =>
        Straight(
            (float)tracks.Value(first, time),
            (float)tracks.Value(first + 1, time),
            (float)tracks.Value(first + 2, time),
            (float)tracks.Value(first + 3, time));

    // A premultiplied colour as straight RGBA, clamped.
    private static Vector4 Straight(float red, float green, float blue, float alpha)
    {
        alpha = Math.Clamp(alpha, 0, 1);
        if (alpha <= 0)
        {
            return default;
        }

        float inverseAlpha = 1 / alpha;
        return Clamp01(new Vector4(red * inverseAlpha, green * inverseAlpha, blue * inverseAlpha, alpha));
    }

    /// <summary>
    /// The visual's text rectangles of one kind: span boxes in its fill and border, selection in
    /// <see cref="SelectionColor"/>, lines in its text colour. Clipped like its glyphs.
    /// </summary>
    private void EmitRects(
        Scene.Scene scene, ref Visual visual, ref Frame frame, float opacity, CommandKind kind, double time)
    {
        Reading tracks = _tracks.Read(visual.TrackSlot);
        Vector4 color, border = default;
        float borderWidth = 0, radius = 0;
        if (kind == CommandKind.BoxRect)
        {
            color = tracks.Value(Alpha, time) > 0 ? Straight(tracks, Red, time) : default;
            borderWidth = tracks.Value(BorderAlpha, time) > 0
                ? MathF.Max(0, (float)tracks.Value(BorderWidth, time))
                : 0;
            if (borderWidth > 0)
            {
                border = Straight(tracks, BorderRed, time);
            }

            if (color.W <= 0 && borderWidth <= 0)
            {
                return;
            }

            radius = MathF.Max(0, (float)tracks.Value(Radius, time));
        }
        else
        {
            color = kind switch
            {
                CommandKind.SelectRect => SelectionColor.ToVector4(),
                CommandKind.InactiveSelectRect => (SelectionColor with { A = SelectionColor.A * 0.5f }).ToVector4(),
                CommandKind.SpellRect => SpellErrorColor.ToVector4(),
                CommandKind.MatchRect => MatchColor.ToVector4(),
                _ => Straight(tracks, TextRed, time),
            };
        }

        if (kind != CommandKind.BoxRect && color.W <= 0)
        {
            return;
        }

        Vector4 clip = ToVector(_textClip);
        if (visual.ClipText)
        {
            scene.CurrentClipRadii = _corners[frame.ChildClipCorners];
        }

        float scale = Scale;
        ref Detail detail = ref _details[visual.Detail];
        ReadOnlySpan<TextRect> rects = _rects.AsSpan(detail.RectStart, detail.RectFill);
        foreach (ref readonly TextRect textRect in rects)
        {
            if (textRect.Kind != kind)
            {
                continue;
            }

            if (kind == CommandKind.SpellRect)
            {
                float squiggleX = frame.Rect.X + textRect.Rect.X;
                float squiggleY = frame.Rect.Y + textRect.Rect.Y;
                Vector4 ink = textRect.Rect.W > 0 ? InkColor((uint)textRect.Rect.W - 1, color.W) : color;
                EmitSquiggle(scene, squiggleX, squiggleY, textRect.Rect.Z, ink, opacity, clip, scale);
                continue;
            }

            ref QuadPrimitive quad = ref scene.AddQuad();
            float x = frame.Rect.X + textRect.Rect.X;
            float y = frame.Rect.Y + textRect.Rect.Y;
            float width = textRect.Rect.Z;
            float height = textRect.Rect.W;
            if (kind == CommandKind.LineRect)
            {
                // Whole device pixels, at least one thick, so a thin underline stays crisp and even.
                float y0 = PixelSnap.Round(y * scale), thickness = MathF.Max(1, MathF.Round(height * scale));
                y = y0 / scale;
                height = thickness / scale;
            }

            quad.Bounds = new Vector4(x, y, width, height);
            quad.CornerRadii = new Vector4(Math.Clamp(radius, 0, MathF.Min(width, height) * 0.5f));
            quad.Background = color;
            quad.BorderColor = border;
            quad.BorderWidth = borderWidth;
            quad.GlyphScale = 0;
            quad.Opacity = opacity;
            quad.Clip = clip;
            quad.Kind = QuadPrimitive.KindRect;
        }
    }

    /// <summary>
    /// Draws the visual's plot (see <see cref="CommandKind.PlotStyle"/>): one quad per segment, the line in the text
    /// colour with round ends and joins, and under it the same colour at the style's opacity fading to nothing at
    /// the visual's bottom edge, or even all the way down. A NaN point leaves a gap.
    /// </summary>
    private void EmitPlot(Scene.Scene scene, ref Visual visual, ref Frame frame, float opacity, double time)
    {
        Vector4 color = Straight(_tracks.Read(visual.TrackSlot), TextRed, time);
        if (color.W <= 0)
        {
            return;
        }

        ref Detail detail = ref _details[visual.Detail];
        ReadOnlySpan<TextRect> rects = _rects.AsSpan(detail.RectStart, detail.RectFill);
        float width = MathF.Max(0, rects[0].Rect.X), area = Math.Clamp(rects[0].Rect.Y, 0, 1);
        Vector4 fill = area > 0 ? color with { W = color.W * area } : default;
        RectF rect = frame.Rect;
        float fadesFrom = rects[0].Rect.Z > 0 ? rect.Bottom : rect.Y; // from the bottom, none of it has faded
        Vector4 clip = ToVector(frame.Clip);
        float reach = width + 1;
        for (int i = 2; i < rects.Length; i++)
        {
            Vector4 fromPoint = rects[i - 1].Rect, toPoint = rects[i].Rect;
            if (float.IsNaN(fromPoint.Y) || float.IsNaN(toPoint.Y))
            {
                continue;
            }

            float ax = rect.X + (fromPoint.X * rect.Width), ay = rect.Y + ((1 - fromPoint.Y) * rect.Height);
            float bx = rect.X + (toPoint.X * rect.Width), by = rect.Y + ((1 - toPoint.Y) * rect.Height);
            if (bx < ax)
            {
                (ax, ay, bx, by) = (bx, by, ax, ay);
            }

            float top = MathF.Min(ay, by) - reach, bottom = MathF.Max(ay, by) + reach;
            if (area > 0)
            {
                bottom = MathF.Max(bottom, rect.Bottom);
            }

            ref QuadPrimitive quad = ref scene.AddQuad();
            quad.Bounds = new Vector4(ax - reach, top, bx - ax + (2 * reach), bottom - top);
            quad.CornerRadii = new Vector4(ax, ay, bx, by);
            quad.Background = color;
            quad.BorderColor = fill;
            quad.BorderWidth = width;
            quad.GlyphScale = fadesFrom;
            quad.Glass = rect.Bottom;
            quad.LiquidStart = quad.LiquidCount = 0;
            quad.Opacity = opacity;
            quad.Clip = clip;
            quad.Kind = QuadPrimitive.KindPlot;
        }
    }

    /// <summary>
    /// Draws a <see cref="GradientKind.Ring"/>: an arc from 12 o'clock through the gradient's angle, as wide as its
    /// stripe width, from the fill colour to the gradient's; or a <see cref="GradientKind.RingSlice"/>, from the
    /// angle it starts at and with square ends. Nothing when the angle has sprung to 0 or below.
    /// </summary>
    private static void EmitRing(
        Scene.Scene scene, ref Extra extra, Reading extraTracks, Reading tracks, ref Frame frame, float width,
        float height, float opacity, double time)
    {
        float sweep = (float)extraTracks.Value(GradientAngle, time);
        if (sweep <= 0)
        {
            return;
        }

        ref QuadPrimitive quad = ref scene.AddQuad();
        quad.Bounds = new Vector4(frame.Rect.X, frame.Rect.Y, width, height);
        float start = (float)extraTracks.Value(GradientStart, time);
        float squareEnds = extra.Gradient == GradientKind.RingSlice ? 1 : 0;
        quad.CornerRadii = new Vector4(start, sweep, squareEnds, 0);
        quad.Background = Straight(tracks, Red, time);
        quad.BorderColor = Straight(extraTracks, GradientRed, time);
        quad.BorderWidth = MathF.Max(extra.StripeWidth, 0.5f);
        quad.Opacity = opacity;
        quad.Clip = ToVector(frame.Clip);
        quad.Kind = QuadPrimitive.KindArc;
    }

    // A rect quad's border with its own width per side, or dashed or dotted: see QuadPrimitive.KindRect.
    private static void SidedBorder(ref QuadPrimitive quad, ref Extra extra)
    {
        float width = quad.BorderWidth;
        Vector4 sides = extra.BorderSides == Vector4.Zero ? Vector4.One : extra.BorderSides;
        quad.GlyphScale = 1 + extra.BorderLine;
        quad.BorderWidth = width * sides.X;
        quad.Glass = width * sides.Y;
        quad.LiquidStart = width * sides.Z;
        quad.LiquidCount = width * sides.W;
    }

    /// <summary>
    /// A wavy line from (x, y), <paramref name="length"/> long: a zigzag of whole-pixel steps (one device pixel, or
    /// more at higher scales) going down two steps and up two, as desktops draw spelling errors.
    /// </summary>
    private static void EmitSquiggle(
        Scene.Scene scene, float x, float y, float length, Vector4 color, float opacity, Vector4 clip, float scale)
    {
        float step = MathF.Max(1, MathF.Round(scale)); // device pixels per step
        float x0 = PixelSnap.Round(x * scale), y0 = PixelSnap.Round(y * scale);
        int steps = (int)MathF.Floor(length * scale / step);
        if (steps < 2)
        {
            steps = 2;
        }

        float inverseScale = 1 / scale;
        ReadOnlySpan<int> wave = [0, 1, 2, 1];
        for (int i = 0; i < steps; i++)
        {
            ref QuadPrimitive quad = ref scene.AddQuad();
            quad.Bounds = new Vector4(
                (x0 + (i * step)) * inverseScale,
                (y0 + (wave[i & 3] * step)) * inverseScale,
                step * inverseScale,
                step * inverseScale);
            quad.CornerRadii = default;
            quad.Background = color;
            quad.BorderColor = default;
            quad.BorderWidth = 0;
            quad.GlyphScale = 0;
            quad.Opacity = opacity;
            quad.Clip = clip;
            quad.Kind = QuadPrimitive.KindRect;
        }
    }

    private void EmitDecorations(Scene.Scene scene, ref Frame frame, float opacity, bool underlines, double time)
    {
        int decoIndex = _indexById[_decoVisual];
        Reading tracks = _tracks.Read(_visuals[decoIndex].TrackSlot);
        Vector4 color = underlines
            ? Straight(tracks, TextRed, time)
            : SelectionColor.ToVector4();
        Vector4 clip = ToVector(frame.ChildClip);
        Vector4 radii = scene.CurrentClipRadii;
        scene.CurrentClipRadii = _corners[frame.ChildClipCorners];
        for (int i = 0; i < _decoCount; i++)
        {
            if (_decoUnderline[i] != underlines)
            {
                continue;
            }

            Vector4 rect = _decoRects[i];
            ref QuadPrimitive quad = ref scene.AddQuad();
            quad.Bounds = new Vector4(frame.Rect.X + rect.X, frame.Rect.Y + rect.Y, rect.Z, rect.W);
            quad.Background = color;
            quad.Opacity = opacity;
            quad.Clip = clip;
            quad.Kind = QuadPrimitive.KindRect;
        }

        scene.CurrentClipRadii = radii;
    }

    private long BlinkPhase(double time)
    {
        double age = time - _caretEpoch;
        return age >= CaretBlinkTimeout ? long.MaxValue : (long)Math.Floor(Math.Max(0, age) / CaretBlinkHalfPeriod);
    }

    private void EmitCaret(Scene.Scene scene, ref Frame frame, float opacity, float scale, double time)
    {
        long phase = BlinkPhase(time);
        _drawnBlinkPhase = phase;
        if (phase != long.MaxValue && (phase & 1) != 0)
        {
            return; // the "off" half
        }

        int caretIndex = _indexById[_caretVisual];
        Reading tracks = _tracks.Read(_visuals[caretIndex].TrackSlot);
        // One device pixel per logical px, never thinner than one.
        float width = MathF.Max(1, MathF.Round(scale)) / scale;
        float x = PixelSnap.Round((frame.Rect.X + _caret.X) * scale) / scale;
        float y = PixelSnap.Round((frame.Rect.Y + _caret.Y) * scale) / scale;
        ref QuadPrimitive quad = ref scene.AddQuad();
        quad.Bounds = new Vector4(x, y, width, PixelSnap.Round(_caret.Z * scale) / scale);
        // The text colour, opaque: an empty field's dimmed placeholder must not dim the caret.
        quad.Background = Straight(tracks, TextRed, time) with { W = 1 };
        quad.Opacity = opacity;
        quad.Clip = ToVector(frame.ChildClip);
        quad.ClipRadii = _corners[frame.ChildClipCorners];
        quad.Kind = QuadPrimitive.KindRect;
    }
}
