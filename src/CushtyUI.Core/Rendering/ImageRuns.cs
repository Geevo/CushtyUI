using CushtyUI.Scene;

namespace CushtyUI.Rendering;

/// <summary>
/// Cuts a pass's quads where the texture its images are read from changes: the atlas, or a compressed picture's own.
/// Only images read it, so the rectangles and glyphs around them stay in the same draw.
/// </summary>
internal ref struct ImageRuns
{
    private readonly ReadOnlySpan<QuadPrimitive> _quads;
    private readonly bool _cut;
    private readonly int _last;

    /// <param name="quads">The scene's.</param>
    /// <param name="start">The pass's first quad.</param>
    /// <param name="end">After its last.</param>
    /// <param name="cut">False where every image is in the atlas, which makes one run without looking.</param>
    public ImageRuns(ReadOnlySpan<QuadPrimitive> quads, int start, int end, bool cut)
    {
        _quads = quads;
        _cut = cut;
        _last = end;
        End = start;
    }

    public int Start { get; private set; }
    public int End { get; private set; }

    /// <summary>The compressed picture this run's images show, by its source's id; 0 for the atlas.</summary>
    public int Image { get; private set; }

    public bool MoveNext()
    {
        Start = End;
        Image = 0;
        if (Start >= _last)
        {
            return false;
        }

        End = _last;
        if (!_cut)
        {
            return true;
        }

        bool found = false;
        for (int index = Start; index < _last; index++)
        {
            ref readonly QuadPrimitive quad = ref _quads[index];
            if (quad.Kind != QuadPrimitive.KindImage)
            {
                continue;
            }

            int image = quad.BlockImage;
            if (!found)
            {
                found = true;
                Image = image;
            }
            else if (image != Image)
            {
                End = index;
                break;
            }
        }

        return true;
    }
}
