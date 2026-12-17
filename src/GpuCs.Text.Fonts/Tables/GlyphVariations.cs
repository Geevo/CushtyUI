namespace GpuCs.Text.Fonts.Tables;

/// <summary>
/// gvar's deltas for one glyph, applied as FreeType's TT_Vary_Apply_Glyph_Deltas (ttgxvar.c, FreeType License)
/// applies them.
/// </summary>
internal static class GlyphVariations
{
    /// <summary>
    /// FreeType's ft_var_apply_tuple: how much of a tuple's deltas apply at the normalised coordinates, 16.16. An
    /// axis the tuple doesn't name leaves it be; one at 0 where the tuple names it stops it.
    /// </summary>
    public static long ApplyTuple(ReadOnlySpan<long> normalized, bool intermediate, ReadOnlySpan<long> peak,
        ReadOnlySpan<long> start, ReadOnlySpan<long> end)
    {
        long apply = 0x10000;
        for (int axis = 0; axis < normalized.Length; axis++)
        {
            long tuple = peak[axis];
            long coordinate = normalized[axis];
            if (tuple == 0)
            {
                continue;
            }

            if (coordinate == 0)
            {
                return 0;
            }

            if (tuple == coordinate)
            {
                continue;
            }

            if (!intermediate)
            {
                bool within = (tuple > coordinate && coordinate > 0) || (tuple < coordinate && coordinate < 0);
                if (!within)
                {
                    return 0;
                }

                apply = FixedMath.MulDiv(apply, coordinate, tuple);
                continue;
            }

            if (coordinate <= start[axis] || coordinate >= end[axis])
            {
                return 0;
            }

            apply = coordinate < tuple
                ? FixedMath.MulDiv(apply, coordinate - start[axis], tuple - start[axis])
                : FixedMath.MulDiv(apply, end[axis] - coordinate, end[axis] - tuple);
        }

        return apply;
    }
}
