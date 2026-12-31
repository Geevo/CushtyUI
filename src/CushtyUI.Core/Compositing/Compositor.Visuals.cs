using System.Numerics;
using CushtyUI.Motion;
using Channel = CushtyUI.Compositing.VisualChannels.Channel;
using Channels = CushtyUI.Compositing.VisualChannels.Channels;

namespace CushtyUI.Compositing;

// The visuals' lifetimes and storage: made, removed, retired to fade out, kept in paint order, their glyphs and
// rectangles packed in shared arrays.
internal sealed partial class Compositor
{
    private void CreateVisual(int id)
    {
        if (_indexById.ContainsKey(id))
        {
            return;
        }

        if (_count == _visuals.Length)
        {
            Compact();
        }

        if (_count == _visuals.Length)
        {
            Array.Resize(ref _visuals, _count * 2);
            _growths++;
        }

        int slot = _tracks.Take();
        ref Visual visual = ref _visuals[_count];
        visual = default;
        visual.TrackSlot = slot;
        visual.Id = id;
        visual.ClipIndex = -1;
        visual.Live = true;
        // Default: paint on top of everything created before. Keeps creation order for callers that never set it.
        visual.Order = _nextOrder++;
        if (_count > 0 && _visuals[_count - 1].Order > visual.Order)
        {
            _orderDirty = true;
        }

        Channels tracks = _tracks[visual.TrackSlot];
        tracks[Opacity].Snap(1);
        tracks[TextRed].Snap(1);
        tracks[TextGreen].Snap(1);
        tracks[TextBlue].Snap(1);
        tracks[TextAlpha].Snap(1);

        int capacity = _indexById.Capacity;
        _indexById[id] = _count;
        if (_indexById.Capacity != capacity)
        {
            _growths++;
        }

        _count++;
        _clipsDirty = true;
    }

    // Where the visual the last glyphs went to was: it has moved or gone when another's id is there, or none.
    private int _filling;

    // Up to three glyphs of the run a text visual is being sent.
    private void AddGlyphs(in CompositorCommand command)
    {
        // A long run's glyphs come in thousands of commands one after another: its visual is looked up for the first.
        if (_filling >= _count || _visuals[_filling].Id != command.VisualId)
        {
            if (!_indexById.TryGetValue(command.VisualId, out int index))
            {
                return;
            }

            _filling = index;
        }

        ref Visual visual = ref _visuals[_filling];
        int count = Math.Min(command.GlyphCount, visual.GlyphCount - visual.GlyphFill);
        Span<GlyphRef> added = _glyphs.AsSpan(visual.GlyphStart + visual.GlyphFill, count);
        visual.GlyphFill += count;
        for (int i = 0; i < added.Length; i++)
        {
            ref GlyphRef glyph = ref added[i];
            glyph.Glyph = command.GlyphAt(i);
            glyph.X = command.Value[i];
            glyph.Y = command.Value.W;
            glyph.Ink = 0;
        }
    }

    private void RemoveVisual(int id)
    {
        if (!_indexById.Remove(id, out int index))
        {
            return;
        }

        if (_caretVisual == id)
        {
            _caretVisual = 0;
        }

        if (_decoVisual == id)
        {
            _decoCount = 0;
        }

        ref Visual visual = ref _visuals[index];
        _glyphLive -= visual.GlyphCount;
        _rectLive -= _details[visual.Detail].RectCount;
        _boxRectLive -= _details[visual.Detail].BoxRects;
        FreeSides(ref visual);
        // Leave a hole and close the holes once, before anything next walks the visuals: a list window
        // shift removes hundreds of rows in one batch, and shifting the array down for each of them
        // (to keep paint order) cost 15 µs a row, 4.5 ms of a 240 Hz scrollbar drag's frame.
        int slot = visual.TrackSlot;
        visual = default;
        visual.TrackSlot = slot; // freed by Compact, once the hole is closed
        visual.Dead = true;
        visual.ClipIndex = -1;
        _dead++;
        _clipsDirty = true;
    }

    /// <summary>
    /// Closes the holes <see cref="RemoveVisual"/> left, keeping paint order. One pass for any number of them.
    /// </summary>
    private void Compact()
    {
        if (_dead == 0)
        {
            return;
        }

        int write = 0;
        for (int read = 0; read < _count; read++)
        {
            if (_visuals[read].Dead)
            {
                _tracks.Free(_visuals[read].TrackSlot);
                continue;
            }

            if (write != read)
            {
                _visuals[write] = _visuals[read];
                _indexById[_visuals[write].Id] = write;
            }

            write++;
        }

        Array.Clear(_visuals, write, _count - write);
        _count = write;
        _dead = 0;
        _clipsDirty = true;
    }

    /// <summary>How many visuals, springs and glyphs the arrays hold room for (tests).</summary>
    internal (int Visuals, int Tracks, int Glyphs) Capacity => (_visuals.Length, _tracks.Capacity, _glyphs.Length);

    /// <summary>
    /// How many visuals have details, an extra and a transform of their own, and the extras there is room for (tests).
    /// </summary>
    internal (int Details, int Extras, int Transforms, int ExtraRoom) Sides =>
        (_details.Count, _extras.Count, _xforms.Count, _extras.Capacity);

    /// <summary>The glyphs the buffer they close up into has room for (tests).</summary>
    internal int SpareGlyphs => _glyphsSpare.Length;

    /// <summary>How many visuals' springs there is room for: the most that moved at once (tests).</summary>
    internal int SpringCapacity => _tracks.SpringCapacity;

    /// <summary>How many times <see cref="Trim"/> ran (tests).</summary>
    internal int Trims { get; private set; }

    /// <summary>
    /// Gives back what grew for a busier moment (<see cref="CommandKind.Trim"/>): the visuals close up, and their
    /// arrays, their springs (renumbered in the visuals' own order), the side tables, the paint order's keys, the
    /// frame and the glyph and text-rect runs shrink to what is live where each holds four times that. Nothing drawn
    /// changes.
    /// </summary>
    public void Trim()
    {
        Trims++;
        Compact();
        int visuals = Collections.Capacity.Trimmed(_visuals.Length, _count, 64);
        if (visuals < _visuals.Length)
        {
            Array.Resize(ref _visuals, visuals);
        }

        if (_frame.Length > _visuals.Length)
        {
            _frame = new Frame[_visuals.Length];
            _clipsDirty = true;
        }

        if (_orderKeys.Length > _visuals.Length)
        {
            _orderKeys = new long[_visuals.Length];
            _orderSpare = new long[_visuals.Length];
            _orderDirty = true;
        }

        _tracks.TrimSprings();
        if (_tracks.HoldsTooMany(_count))
        {
            _tracks.Trim(_count, index => _visuals[index].TrackSlot);
            for (int i = 0; i < _count; i++)
            {
                _visuals[i].TrackSlot = i;
            }
        }

        TrimSides();

        // CompactGlyphs and CompactRects copy the live runs into the spare buffer, which becomes the buffer.
        int glyphs = Collections.Capacity.Trimmed(_glyphs.Length, _glyphLive, FirstGlyphs);
        if (glyphs < _glyphs.Length)
        {
            _glyphsSpare = new GlyphRef[glyphs];
            CompactGlyphs(0);
        }

        // At rest nothing is copied: the next CompactGlyphs makes a big page's spare again. A small one isn't worth it.
        if (_glyphsSpare.Length > FirstGlyphs)
        {
            _glyphsSpare = [];
        }

        int rects = Collections.Capacity.Trimmed(_rects.Length, _rectLive, 64);
        if (rects < _rects.Length)
        {
            _rectsSpare = new TextRect[rects];
            CompactRects(0);
        }

        Collections.Capacity.TrimExcess(_indexById, 64);
        if (Images.Trim())
        {
            NeedsRedraw = true; // the images on screen, from their new places, and the GPU's copy with them
        }

        Collections.Capacity.GiveBack(); // the last of a rest's trims: the app's tree trimmed before it sent this
    }

    // The side tables, closed up and renumbered in the visuals' own order.
    private void TrimSides()
    {
        if (_details.HoldsTooMany)
        {
            Detail[] details = _details.StartOver();
            for (int i = 0; i < _count; i++)
            {
                int had = _visuals[i].Detail;
                _visuals[i].Detail = had == 0 ? 0 : _details.Keep(details[had]);
            }
        }

        if (_xforms.HoldsTooMany)
        {
            Xform[] xforms = _xforms.StartOver();
            for (int i = 0; i < _count; i++)
            {
                int had = _visuals[i].Xf;
                _visuals[i].Xf = had == 0 ? 0 : _xforms.Keep(xforms[had]);
            }
        }

        _extraTracks.TrimSprings();
        if (_extras.HoldsTooMany)
        {
            Extra[] extras = _extras.StartOver();
            for (int i = 0; i < _count; i++)
            {
                int had = _visuals[i].Extra;
                _visuals[i].Extra = had == 0 ? 0 : _extras.Keep(extras[had]);
            }

            int count = _extras.Count + 1; // the blank one's slot is the first
            _extraTracks.Trim(count, extra => _extras[extra].Tracks);
            for (int extra = 0; extra < count; extra++)
            {
                _extras[extra].Tracks = extra;
            }
        }
    }

    /// <summary>Fade used when a popup closes.</summary>
    public static readonly SpringSpec RetireFade = new(0.12);

    private int _nextGhostId = -1;
    private int _retiringGroups;
    private int[] _retireOld = new int[16], _retireNew = new int[16];

    /// <summary>Visuals still painting after their popup closed (tests/diagnostics).</summary>
    public int RetiringVisualCount { get; private set; }

    private void RetireVisual(in CompositorCommand command, double time)
    {
        Compact();
        if (!_indexById.TryGetValue(command.VisualId, out int root))
        {
            return;
        }

        int group = _nextGhostId;
        int renamed = 0;
        RenameToGhost(root, group, ref renamed);
        Channel fade = _tracks[_visuals[root].TrackSlot][Opacity];
        if (command.Value.X == 0)
        {
            fade.AnimateTo(0, RetireFade, time); // a popup closing
        }
        else if (command.Value.Y != 0)
        {
            if (command.SpringDuration > 0)
            {
                fade.AnimateTo(0, new SpringSpec(command.SpringDuration, command.SpringBounce), time);
            }
            else
            {
                fade.Snap(0);
            }
        }

        if (fade.IsActive)
        {
            ActiveTrackCount++;
        }

        _visuals[root].Live = true;
        _retiringGroups++;
        // Descendants paint after the root (pre-order); they are the visuals whose clip ancestor was renamed.
        for (int j = root + 1; j < _count; j++)
        {
            ref Visual visual = ref _visuals[j];
            int renamedAt = Array.IndexOf(_retireOld, visual.ClipId, 0, renamed);
            if (renamedAt < 0)
            {
                continue;
            }

            visual.ClipId = _retireNew[renamedAt];
            if (visual.RetireGroup == 0)
            {
                RenameToGhost(j, group, ref renamed);
            }
        }

        s_holes?.Retired(this, renamed);
        _clipsDirty = true;
        _orderDirty = true;
    }

    private void RenameToGhost(int index, int group, ref int renamed)
    {
        ref Visual visual = ref _visuals[index];
        if (renamed == _retireOld.Length)
        {
            Array.Resize(ref _retireOld, renamed * 2);
            Array.Resize(ref _retireNew, renamed * 2);
            _growths++;
        }

        int ghost = _nextGhostId--;
        if (_nextGhostId == int.MinValue)
        {
            _nextGhostId = -1;
        }

        _retireOld[renamed] = visual.Id;
        _retireNew[renamed++] = ghost;
        _indexById.Remove(visual.Id);
        if (_caretVisual == visual.Id)
        {
            _caretVisual = 0;
        }

        if (_decoVisual == visual.Id)
        {
            _decoCount = 0;
        }

        _indexById[ghost] = index;
        visual.Id = ghost;
        visual.RetireGroup = group;
        visual.Order += 1 << 28; // stay above live content until gone
        RetiringVisualCount++;
    }

    private static bool XformMoving(ref Xform xform)
    {
        ref XformChannels tracks = ref xform.Tracks;
        return tracks[MoveX].IsActive
            || tracks[MoveY].IsActive
            || tracks[ScaleX].IsActive
            || tracks[ScaleY].IsActive
            || tracks[Rotation].IsActive;
    }

    private void SweepRetired()
    {
        Compact();
        for (int i = 0; i < _count; i++)
        {
            ref Visual visual = ref _visuals[i];
            if (visual.RetireGroup != visual.Id
                || _tracks[visual.TrackSlot][Opacity].IsActive
                || (visual.Xf != 0 && XformMoving(ref _xforms[visual.Xf])))
            {
                continue;
            }

            int group = visual.Id;
            _retiringGroups--;
            int write = 0;
            for (int read = 0; read < _count; read++)
            {
                ref Visual other = ref _visuals[read];
                if (other.RetireGroup == group)
                {
                    _indexById.Remove(other.Id);
                    _glyphLive -= other.GlyphCount;
                    _rectLive -= _details[other.Detail].RectCount;
                    _boxRectLive -= _details[other.Detail].BoxRects;
                    FreeSides(ref other);
                    _tracks.Free(other.TrackSlot);
                    RetiringVisualCount--;
                    continue;
                }

                if (write != read)
                {
                    _visuals[write] = other;
                    _indexById[other.Id] = write;
                }

                write++;
            }

            for (int slot = write; slot < _count; slot++)
            {
                _visuals[slot] = default;
            }

            _count = write;
            _clipsDirty = true;
            NeedsRedraw = true;
            i = -1; // indices moved: rescan for other settled groups
            if (_retiringGroups == 0)
            {
                return;
            }
        }
    }

    /// <summary>
    /// Sorts the visuals by paint order, stably. Visuals created for new rows of a list belong in the middle of the
    /// order, ahead of everything painted after the list, so an insertion sort shifted each of them past all of that.
    /// Here (order, index) keys are sorted and each visual out of place moves once, following the permutation's cycles.
    /// </summary>
    private void EnsureOrder()
    {
        Compact();
        if (!_orderDirty)
        {
            return;
        }

        _orderDirty = false;
        _clipsDirty = true;
        int count = _count, first = 1;
        while (first < count && _visuals[first - 1].Order <= _visuals[first].Order)
        {
            first++;
        }

        if (first >= count)
        {
            return;
        }

        if (_orderKeys.Length < count)
        {
            _orderKeys = new long[_visuals.Length];
            _orderSpare = new long[_visuals.Length];
            _growths++;
        }

        for (int i = 0; i < count; i++)
        {
            _orderKeys[i] = ((long)_visuals[i].Order << 32) | (uint)i;
        }

        MergeRuns(ref _orderKeys, ref _orderSpare, count);
        long[] keys = _orderKeys;
        int start = 0;
        while ((int)(uint)keys[start] == start)
        {
            start++; // stops: the visuals were not in order
        }

        for (int slot = start; slot < count; slot++)
        {
            if ((int)(uint)keys[slot] == slot)
            {
                continue; // in place, or placed by an earlier cycle
            }

            Visual held = _visuals[slot];
            int at = slot;
            while (true)
            {
                int from = (int)(uint)keys[at];
                keys[at] = (keys[at] & ~0xFFFFFFFFL) | (uint)at;
                if (from == slot)
                {
                    _visuals[at] = held;
                    break;
                }

                _visuals[at] = _visuals[from];
                at = from;
            }
        }

        for (int i = start; i < count; i++)
        {
            _indexById[_visuals[i].Id] = i;
        }
    }

    /// <summary>
    /// Sorts <paramref name="keys"/>[0, n) by merging the ascending runs already in it, pairwise, until one is left
    /// (the result may end up in what was the spare: the two are swapped). Near linear for the few runs a frame
    /// makes; no allocation (Array.Sort allocated a little under NativeAOT).
    /// </summary>
    private static void MergeRuns(ref long[] keys, ref long[] spare, int count)
    {
        while (true)
        {
            int runs = 0;
            for (int at = 0; at < count;)
            {
                int mid = at + 1;
                while (mid < count && keys[mid - 1] <= keys[mid])
                {
                    mid++;
                }

                int end = mid;
                if (end < count)
                {
                    end++;
                    while (end < count && keys[end - 1] <= keys[end])
                    {
                        end++;
                    }
                }

                int left = at, right = mid, write = at;
                while (left < mid && right < end)
                {
                    spare[write++] = keys[left] <= keys[right] ? keys[left++] : keys[right++];
                }

                while (left < mid)
                {
                    spare[write++] = keys[left++];
                }

                while (right < end)
                {
                    spare[write++] = keys[right++];
                }

                runs++;
                at = end;
            }

            (keys, spare) = (spare, keys);
            if (runs <= 1)
            {
                return;
            }
        }
    }

    private void BeginText(ref Visual visual, int count, int font, float size, double time)
    {
        _glyphLive -= visual.GlyphCount;
        visual.GlyphCount = visual.GlyphFill = 0;
        visual.Font = font;
        if (visual.FontSize != size && visual.FontSize > 0)
        {
            // A second change soon after the first means the size is animating: every frame would
            // otherwise rasterize a new set of glyphs and churn the atlas. Draw from size buckets until
            // it has been still for FontSizeSettle, then once more sharp (a timed redraw).
            ref Detail detail = ref DetailOf(ref visual);
            if (visual.HasSizeChange && time - detail.SizeChangedAt < FontSizeSettle)
            {
                detail.SizeBucketUntil = time + FontSizeSettle;
                SettleAt(detail.SizeBucketUntil);
            }

            detail.SizeChangedAt = time;
            visual.HasSizeChange = true;
        }

        visual.FontSize = size;
        if (count <= 0)
        {
            return;
        }

        if (_glyphTop + count > _glyphs.Length)
        {
            CompactGlyphs(count);
        }

        visual.GlyphStart = _glyphTop;
        visual.GlyphCount = count;
        _glyphTop += count;
        _glyphLive += count;
    }

    private static Vector4 Extend(Vector4 extent, Vector4 piece, bool first)
    {
        var edges = new Vector4(piece.X, piece.Y, piece.X + piece.Z, piece.Y + piece.W);
        if (first)
        {
            return edges;
        }

        return new Vector4(
            MathF.Min(extent.X, edges.X), MathF.Min(extent.Y, edges.Y),
            MathF.Max(extent.Z, edges.Z), MathF.Max(extent.W, edges.W));
    }

    // Where a span's pieces are, with room for what its glyphs and marks reach past its lines, as EmitGlyphs leaves.
    private static RectF PiecesOf(Vector4 extent, float fontSize, RectF rect)
    {
        float margin = fontSize * 2;
        return new RectF(
            rect.X + extent.X - margin,
            rect.Y + extent.Y - margin,
            extent.Z - extent.X + (margin * 2),
            extent.W - extent.Y + (margin * 2));
    }

    private void BeginRects(ref Visual visual, int count)
    {
        if (visual.Detail == 0 && count <= 0)
        {
            return;
        }

        ref Detail detail = ref DetailOf(ref visual);
        _rectLive -= detail.RectCount;
        _boxRectLive -= detail.BoxRects;
        detail.RectCount = detail.RectFill = detail.BoxRects = 0;
        if (count <= 0)
        {
            return;
        }

        if (_rectTop + count > _rects.Length)
        {
            CompactRects(count);
        }

        detail.RectStart = _rectTop;
        detail.RectCount = count;
        _rectTop += count;
        _rectLive += count;
    }

    // Not Compact(): the caller holds a ref into _visuals, which closing holes would move. Dead visuals hold no rects.
    private void CompactRects(int needed)
    {
        if (_rectLive + needed > _rects.Length / 2)
        {
            int size = _rects.Length;
            while (_rectLive + needed > size / 2)
            {
                size *= 2;
            }

            _rectsSpare = new TextRect[size];
            _growths++;
        }

        int top = 0;
        for (int i = 0; i < _count; i++)
        {
            ref Detail detail = ref _details[_visuals[i].Detail];
            if (detail.RectCount == 0)
            {
                continue;
            }

            Array.Copy(_rects, detail.RectStart, _rectsSpare, top, detail.RectCount);
            detail.RectStart = top;
            top += detail.RectCount;
        }

        (_rects, _rectsSpare) = (_rectsSpare, _rects);
        if (_rectsSpare.Length != _rects.Length)
        {
            _rectsSpare = new TextRect[_rects.Length];
            _growths++;
        }

        _rectTop = top;
    }

    // Copies live runs into the spare buffer (no allocation unless the live set itself outgrew it).
    // Not Compact(): the caller holds a ref into _visuals, which closing holes would move (the run went to another
    // visual's slot, and the live count drifted up until the buffer doubled). Dead visuals hold no glyphs.
    private void CompactGlyphs(int needed)
    {
        if (_glyphLive + needed > _glyphs.Length / 2)
        {
            int size = _glyphs.Length;
            while (_glyphLive + needed > size / 2)
            {
                size *= 2;
            }

            _glyphsSpare = new GlyphRef[size];
            _growths++;
        }
        else if (_glyphsSpare.Length == 0)
        {
            _glyphsSpare = new GlyphRef[_glyphs.Length]; // let go at a rest
            _growths++;
        }

        int top = 0;
        for (int i = 0; i < _count; i++)
        {
            ref Visual visual = ref _visuals[i];
            if (visual.GlyphCount == 0)
            {
                continue;
            }

            Array.Copy(_glyphs, visual.GlyphStart, _glyphsSpare, top, visual.GlyphCount);
            visual.GlyphStart = top;
            top += visual.GlyphCount;
        }

        (_glyphs, _glyphsSpare) = (_glyphsSpare, _glyphs);
        if (_glyphsSpare.Length != _glyphs.Length)
        {
            _glyphsSpare = new GlyphRef[_glyphs.Length];
            _growths++;
        }

        _glyphTop = top;
    }
}
