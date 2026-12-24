// Follows FreeType 2.14.3's src/psaux/pshints.c, the Adobe engine's hint maps, and the hint masks of
// src/psaux/psintrp.c (FreeType License; Adobe Systems Incorporated).

namespace CushtyUI.Text.Fonts.Cff;

/// <summary>One edge of a hint map, CF2_HintRec: a stem's edge in character space and where it goes.</summary>
internal struct CffHintEdge
{
    public const int GhostBottom = 0x1;
    public const int GhostTop = 0x2;
    public const int PairBottom = 0x4;
    public const int PairTop = 0x8;
    public const int Locked = 0x10;
    public const int Synthetic = 0x20;

    public int Flags;
    public int Index;
    public int CharacterY;
    public int DeviceY;
    public int Scale;

    public readonly bool IsValid => Flags != 0;

    public readonly bool IsPair => (Flags & (PairBottom | PairTop)) != 0;

    public readonly bool IsPairTop => (Flags & PairTop) != 0;

    public readonly bool IsTop => (Flags & (PairTop | GhostTop)) != 0;

    public readonly bool IsBottom => (Flags & (PairBottom | GhostBottom)) != 0;

    public readonly bool IsLocked => (Flags & Locked) != 0;

    public readonly bool IsSynthetic => (Flags & Synthetic) != 0;
}

/// <summary>A stem hint as the charstring gives it, and where it went the first time a hint map used it.</summary>
internal struct CffStemHint
{
    public bool Used;
    public int Min;
    public int Max;
    public int DeviceMin;
    public int DeviceMax;
}

/// <summary>A charstring's stem hints in one direction, kept to grow once to the most a glyph has.</summary>
internal sealed class CffStemHints
{
    private CffStemHint[] _items = new CffStemHint[16];

    public int Count;

    public ref CffStemHint this[int index] => ref _items[index];

    public void Push(CffStemHint hint)
    {
        if (Count == _items.Length)
        {
            Array.Resize(ref _items, (_items.Length * 2) + 16);
        }

        _items[Count++] = hint;
    }
}

/// <summary>Which stem hints are on, CF2_HintMaskRec: horizontal hints first, then vertical, at most 96.</summary>
internal sealed class CffHintMask
{
    public const int MaximumHints = 96;

    public readonly byte[] Mask = new byte[(MaximumHints + 7) / 8];
    public bool IsValid;
    public bool IsNew;
    public int BitCount;
    public int ByteCount;

    /// <summary>cf2_hintmask_init.</summary>
    public void Init()
    {
        IsValid = false;
        IsNew = false;
        BitCount = 0;
        ByteCount = 0;
        Array.Clear(Mask);
    }

    public void CopyFrom(CffHintMask other)
    {
        IsValid = other.IsValid;
        IsNew = other.IsNew;
        BitCount = other.BitCount;
        ByteCount = other.ByteCount;
        other.Mask.CopyTo(Mask, 0);
    }

    // cf2_hintmask_setCounts: more than 96 hints is an error, and leaves the mask as it was.
    private bool SetCounts(int bitCount, CffInterpreter font)
    {
        if (bitCount > MaximumHints)
        {
            font.SetError(FontError.InvalidOutline);
            return false;
        }

        BitCount = bitCount;
        ByteCount = (bitCount + 7) / 8;
        IsValid = true;
        IsNew = true;
        return bitCount != 0;
    }

    /// <summary>cf2_hintmask_read: the mask's bytes, which follow the operator in the charstring.</summary>
    public void Read(ReadOnlySpan<byte> file, ref CffBuffer charstring, int bitCount, CffInterpreter font)
    {
        if (!SetCounts(bitCount, font))
        {
            return;
        }

        for (int i = 0; i < ByteCount; i++)
        {
            Mask[i] = charstring.ReadByte(file);
        }
    }

    /// <summary>cf2_hintmask_setAll: every hint on.</summary>
    public void SetAll(int bitCount, CffInterpreter font)
    {
        if (!SetCounts(bitCount, font))
        {
            return;
        }

        for (int i = 0; i < ByteCount; i++)
        {
            Mask[i] = 0xFF;
        }

        int unused = (1 << (-bitCount & 7)) - 1;
        Mask[ByteCount - 1] &= (byte)~unused;
    }
}

/// <summary>
/// CF2_HintMapRec: a piecewise linear map of y from character space to device space whose edges are the stem
/// hints on, so stems land on whole pixels; unhinted it is the scale alone.
/// </summary>
internal sealed class CffHintMap
{
    // CF2_MAX_HINT_EDGES.
    public const int MaximumEdges = CffHintMask.MaximumHints * 2;

    public readonly CffHintEdge[] Edges = new CffHintEdge[MaximumEdges];
    public CffHintMap? Initial;
    public bool IsValid;
    public bool Hinted;
    public int Scale;
    public int Count;
    public int LastIndex;

    /// <summary>cf2_hintmap_init.</summary>
    public void Init(bool hinted, int scale, CffHintMap initial)
    {
        Hinted = hinted;
        Scale = scale;
        Initial = initial;
        IsValid = false;
        Count = 0;
        LastIndex = 0;
    }

    /// <summary>A copy of another map, as FreeType copies the structure.</summary>
    public void CopyFrom(CffHintMap other)
    {
        Initial = other.Initial;
        IsValid = other.IsValid;
        Hinted = other.Hinted;
        Scale = other.Scale;
        Count = other.Count;
        LastIndex = other.LastIndex;
        Array.Copy(other.Edges, Edges, other.Count);
    }

    /// <summary>cf2_hintmap_map: a character space y in device space.</summary>
    public int Map(int characterY)
    {
        if (Count == 0 || !Hinted)
        {
            return CffFixed.MulFix(characterY, Scale);
        }

        // A linear search from the last edge found.
        int edge = LastIndex;
        while (edge < Count - 1 && characterY >= Edges[edge + 1].CharacterY)
        {
            edge++;
        }

        while (edge > 0 && characterY < Edges[edge].CharacterY)
        {
            edge--;
        }

        LastIndex = edge;
        if (edge == 0 && characterY < Edges[0].CharacterY)
        {
            // Below the first edge, the uniform scale.
            return CffFixed.MulFix(characterY - Edges[0].CharacterY, Scale) + Edges[0].DeviceY;
        }

        return CffFixed.MulFix(characterY - Edges[edge].CharacterY, Edges[edge].Scale) + Edges[edge].DeviceY;
    }

    /// <summary>
    /// cf2_hintmap_build: the map of the hints <paramref name="mask"/> has on, those a blue zone captures or
    /// already placed first, each placed so an edge of it is on a pixel; the initial map, of captured hints only,
    /// built first if it isn't yet. A hint's place is kept for the next map that uses it.
    /// </summary>
    public void Build(CffCharstringRun run, CffHintMask mask, int hintOrigin, bool initialMap)
    {
        CffInterpreter font = run.Font;
        CffStemHints stems = run.HorizontalStems;
        Span<byte> tempMask = stackalloc byte[(CffHintMask.MaximumHints + 7) / 8];
        if (!initialMap && !Initial!.IsValid)
        {
            // The initial map, with a mask of all the hints.
            run.TemporaryMask.Init();
            Initial.Build(run, run.TemporaryMask, hintOrigin, true);
        }

        if (!mask.IsValid)
        {
            mask.SetAll(stems.Count + run.VerticalStems.Count, font);
            if (!mask.IsValid)
            {
                // Too many stem hints.
                return;
            }
        }

        Count = 0;
        LastIndex = 0;
        mask.Mask.CopyTo(tempMask);
        int bitCount = stems.Count;
        if (bitCount > mask.BitCount)
        {
            return;
        }

        if (font.Blues.UseIdeographicBox)
        {
            CffHintEdge none = default;
            InsertHint(ref font.Blues.IdeographicBottom, ref none);
            none = default;
            InsertHint(ref none, ref font.Blues.IdeographicTop);
        }

        // The hints a blue zone captures, or placed before, first.
        for (int i = 0; i < bitCount; i++)
        {
            byte bit = (byte)(0x80 >> (i & 7));
            if ((tempMask[i >> 3] & bit) == 0)
            {
                continue;
            }

            CffHintEdge bottom = EdgeOf(stems, i, hintOrigin, true);
            CffHintEdge top = EdgeOf(stems, i, hintOrigin, false);
            if (bottom.IsLocked || top.IsLocked || font.Blues.Capture(ref bottom, ref top))
            {
                InsertHint(ref bottom, ref top);
                tempMask[i >> 3] &= (byte)~bit;
            }
        }

        if (initialMap)
        {
            // A locked edge at 0 unless the edges straddle it, so the baseline stays put.
            if (Count == 0 || Edges[0].CharacterY > 0 || Edges[Count - 1].CharacterY < 0)
            {
                var edge = new CffHintEdge
                {
                    Flags = CffHintEdge.GhostBottom | CffHintEdge.Locked | CffHintEdge.Synthetic,
                    Scale = Scale,
                };
                CffHintEdge invalid = default;
                InsertHint(ref edge, ref invalid);
            }
        }
        else
        {
            for (int i = 0; i < bitCount; i++)
            {
                byte bit = (byte)(0x80 >> (i & 7));
                if ((tempMask[i >> 3] & bit) == 0)
                {
                    continue;
                }

                CffHintEdge bottom = EdgeOf(stems, i, hintOrigin, true);
                CffHintEdge top = EdgeOf(stems, i, hintOrigin, false);
                InsertHint(ref bottom, ref top);
            }
        }

        AdjustHints(run.HintMoves);
        if (!initialMap)
        {
            // Each hint used keeps where it went, for the next map.
            for (int i = 0; i < Count; i++)
            {
                ref CffHintEdge edge = ref Edges[i];
                if (edge.IsSynthetic)
                {
                    continue;
                }

                ref CffStemHint stem = ref stems[edge.Index];
                if (edge.IsTop)
                {
                    stem.DeviceMax = edge.DeviceY;
                }
                else
                {
                    stem.DeviceMin = edge.DeviceY;
                }

                stem.Used = true;
            }
        }

        IsValid = true;
        mask.IsNew = false;
    }

    // cf2_hint_init: an edge of a stem hint, a ghost hint giving only one; the stem's earlier place if it has one.
    private CffHintEdge EdgeOf(CffStemHints stems, int index, int hintOrigin, bool bottom)
    {
        ref CffStemHint stem = ref stems[index];
        var hint = default(CffHintEdge);
        int width = stem.Max - stem.Min;
        if (width == CffFixed.FromInt(-21))
        {
            if (bottom)
            {
                hint.CharacterY = stem.Max;
                hint.Flags = CffHintEdge.GhostBottom;
            }
        }
        else if (width == CffFixed.FromInt(-20))
        {
            if (!bottom)
            {
                hint.CharacterY = stem.Min;
                hint.Flags = CffHintEdge.GhostTop;
            }
        }
        else if (width < 0)
        {
            // An inverted pair, read the other way round.
            hint.CharacterY = bottom ? stem.Max : stem.Min;
            hint.Flags = bottom ? CffHintEdge.PairBottom : CffHintEdge.PairTop;
        }
        else
        {
            hint.CharacterY = bottom ? stem.Min : stem.Max;
            hint.Flags = bottom ? CffHintEdge.PairBottom : CffHintEdge.PairTop;
        }

        hint.CharacterY += hintOrigin;
        hint.Scale = Scale;
        hint.Index = index;
        if (hint.Flags != 0 && stem.Used)
        {
            hint.DeviceY = hint.IsTop ? stem.DeviceMax : stem.DeviceMin;
            hint.Flags |= CffHintEdge.Locked;
        }
        else
        {
            hint.DeviceY = CffFixed.MulFix(hint.CharacterY, Scale);
        }

        return hint;
    }

    // cf2_hintmap_insertHint: the edges in order of character space y, unless they overlap one there already in
    // either space or the map is full.
    private void InsertHint(ref CffHintEdge bottom, ref CffHintEdge top)
    {
        bool isPair = true;
        ref CffHintEdge first = ref bottom;
        ref CffHintEdge second = ref top;
        if (!bottom.IsValid)
        {
            first = ref top;
            isPair = false;
        }
        else if (!top.IsValid)
        {
            isPair = false;
        }

        if (isPair && top.CharacterY < bottom.CharacterY)
        {
            return;
        }

        int insert = 0;
        while (insert < Count && Edges[insert].CharacterY < first.CharacterY)
        {
            insert++;
        }

        if (insert < Count)
        {
            if (Edges[insert].CharacterY == first.CharacterY)
            {
                return;
            }

            if (isPair && Edges[insert].CharacterY <= second.CharacterY)
            {
                return;
            }

            if (Edges[insert].IsPairTop)
            {
                return;
            }
        }

        // Placed by the initial map: a pair's centre by the map, its edges by the nominal scale.
        if (Initial!.IsValid && !first.IsLocked)
        {
            if (isPair)
            {
                int midpoint = Initial.Map(first.CharacterY + ((second.CharacterY - first.CharacterY) / 2));
                int halfWidth = CffFixed.MulFix((second.CharacterY - first.CharacterY) / 2, Scale);
                first.DeviceY = midpoint - halfWidth;
                second.DeviceY = midpoint + halfWidth;
            }
            else
            {
                first.DeviceY = Initial.Map(first.CharacterY);
            }
        }

        if (insert > 0 && first.DeviceY < Edges[insert - 1].DeviceY)
        {
            return;
        }

        if (insert < Count)
        {
            int upper = isPair ? second.DeviceY : first.DeviceY;
            if (upper > Edges[insert].DeviceY)
            {
                return;
            }
        }

        int destination = isPair ? Count + 1 : Count;
        if (destination >= MaximumEdges)
        {
            return;
        }

        int source = Count - 1;
        for (int moved = Count - insert; moved > 0; moved--)
        {
            Edges[destination--] = Edges[source--];
        }

        Edges[insert] = first;
        Count++;
        if (isPair)
        {
            Edges[insert + 1] = second;
            Count++;
        }
    }

    // cf2_hintmap_adjustHints: each unlocked edge or pair moved the least way that puts an edge on a pixel without
    // crowding its neighbours, then a second pass from the top for those that couldn't move the best way.
    private void AdjustHints(CffHintMoves moves)
    {
        moves.Count = 0;
        for (int i = 0; i < Count; i++)
        {
            bool isPair = Edges[i].IsPair;
            int top = isPair ? i + 1 : i;
            int move = 0;
            int lower = Edges[i].DeviceY;
            int upper = Edges[top].DeviceY;
            if (!Edges[i].IsLocked)
            {
                int fractionDown = CffFixed.Fraction(lower);
                int fractionUp = CffFixed.Fraction(upper);
                int downMoveDown = -fractionDown;
                int upMoveDown = -fractionUp;
                int downMoveUp = fractionDown == 0 ? 0 : CffFixed.One - fractionDown;
                int upMoveUp = fractionUp == 0 ? 0 : CffFixed.One - fractionUp;
                int moveUp = Math.Min(downMoveUp, upMoveUp);
                int moveDown = Math.Max(downMoveDown, upMoveDown);
                bool saveEdge = false;
                bool roomBelow = i == 0 || Edges[i - 1].DeviceY <= lower + moveDown - CffBlues.MinimumCounter;
                if (top >= Count - 1 || Edges[top + 1].DeviceY >= upper + moveUp + CffBlues.MinimumCounter)
                {
                    if (roomBelow)
                    {
                        move = -moveDown < moveUp ? moveDown : moveUp;
                    }
                    else
                    {
                        move = moveUp;
                    }
                }
                else if (roomBelow)
                {
                    move = moveDown;
                    saveEdge = moveUp < -moveDown;
                }
                else
                {
                    saveEdge = true;
                }

                // A move short of the best, tried again in the second pass if the edge above may move.
                if (saveEdge && top < Count - 1 && !Edges[top + 1].IsLocked)
                {
                    moves.Push(top, moveUp - move);
                }

                Edges[i].DeviceY = lower + move;
                if (isPair)
                {
                    Edges[top].DeviceY = upper + move;
                }
            }

            if (i > 0 && Edges[i].CharacterY != Edges[i - 1].CharacterY)
            {
                Edges[i - 1].Scale = CffFixed.DivFix(
                    Edges[i].DeviceY - Edges[i - 1].DeviceY, Edges[i].CharacterY - Edges[i - 1].CharacterY);
            }

            if (isPair)
            {
                if (Edges[top].CharacterY != Edges[top - 1].CharacterY)
                {
                    Edges[top - 1].Scale = CffFixed.DivFix(
                        Edges[top].DeviceY - Edges[top - 1].DeviceY, Edges[top].CharacterY - Edges[top - 1].CharacterY);
                }

                i++;
            }
        }

        for (int saved = moves.Count; saved > 0; saved--)
        {
            int edge = moves.Edges[saved - 1];
            int moveUp = moves.MovesUp[saved - 1];
            if (Edges[edge + 1].DeviceY >= Edges[edge].DeviceY + moveUp + CffBlues.MinimumCounter)
            {
                Edges[edge].DeviceY += moveUp;
                if (Edges[edge].IsPair)
                {
                    Edges[edge - 1].DeviceY += moveUp;
                }
            }
        }
    }
}

/// <summary>The second pass of cf2_hintmap_adjustHints: the upper edge of each move and how far up it wanted.</summary>
internal sealed class CffHintMoves
{
    public readonly int[] Edges = new int[CffHintMap.MaximumEdges];
    public readonly int[] MovesUp = new int[CffHintMap.MaximumEdges];
    public int Count;

    public void Push(int edge, int moveUp)
    {
        Edges[Count] = edge;
        MovesUp[Count] = moveUp;
        Count++;
    }
}
