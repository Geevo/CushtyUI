using CushtyUI.Collections;
using CushtyUI.Text;

namespace CushtyUI.Imaging;

/// <summary>Where one mip level of an image lives in the image atlas (texels).</summary>
internal readonly record struct ImageEntry(int X, int Y, int Width, int Height);

/// <summary>
/// Render-thread image cache: for each image drawn, the mip level that matches its presented size is copied into
/// a shelf-packed premultiplied RGBA atlas page, which the renderer mirrors to the GPU. The level is the smallest
/// one at least as large as the image is drawn, so sampling it bilinearly minifies by less than 2×. Memory is
/// bounded: the page grows by doubling to its maximum, then is cleared and refilled from what is on screen. When that
/// doesn't fit either, the largest images are drawn from smaller levels until it does.
/// </summary>
internal sealed class ImageCache(int initialSize = 256, int maxSize = 4096)
{
    private readonly Dictionary<long, ImageEntry> _entries = new(64);
    private readonly Dictionary<int, ImageSource> _sources = new(64);

    /// <summary>The atlas page: premultiplied RGBA.</summary>
    public AtlasPage Page { get; } = new AtlasPage(4, initialSize, maxSize);

    /// <summary>Times the page was full at its maximum size and was cleared.</summary>
    public int Resets { get; private set; }

    /// <summary>Mip levels copied into the atlas so far.</summary>
    public int LevelsAdded { get; private set; }

    public int EntryCount => _entries.Count;

    /// <summary>Times the page or a lookup table grew: new high-water marks, each allocating once.</summary>
    public int Growths => _lookupGrowths + Page.Size;

    private int _lookupGrowths;

    // The images disposed anywhere when this cache last let its own go.
    private int _disposalsSeen;

    // The longest side a level may have, halved while one frame's images don't fit the page together.
    private int _longestSide = int.MaxValue;
    private long _texelsWanted;
    private long _texelsTooMany;

    /// <summary>
    /// Starts a pass over the frame's images. Full detail comes back once the last pass wanted clearly less than what
    /// didn't fit: at once, a window near the limit would clear the page each frame.
    /// </summary>
    public void BeginPass()
    {
        if (_texelsWanted < _texelsTooMany * 3 / 4)
        {
            _longestSide = int.MaxValue;
        }

        _texelsWanted = 0;
        LetGoDisposed();
    }

    /// <summary>
    /// At rest: makes the page smaller when it's at least four times what the images not yet disposed need, as after
    /// a gallery is left. An open gallery's images aren't disposed, so scrolling it never shrinks a page only to grow
    /// it again. True when it did, and what's on screen has to be drawn again from the new page.
    /// </summary>
    public bool Trim()
    {
        LetGoDisposed();
        long texels = 0;
        int longest = 0;
        foreach ((long key, ImageEntry entry) in _entries)
        {
            if (_sources.ContainsKey(SourceOf(key)))
            {
                texels += (long)entry.Width * entry.Height;
                longest = Math.Max(longest, Math.Max(entry.Width, entry.Height));
            }
        }

        // Twice what they cover, as shelves leave gaps, and with room for the longest: a page that had to grow for it
        // would shrink again at the next rest.
        int size = initialSize;
        while ((long)size * size < texels * 2 || size <= longest)
        {
            size *= 2;
        }

        if (size > Page.Size / 2)
        {
            return false;
        }

        Capacity.CountLetGo(Page.Pixels.Length);
        _entries.Clear();
        Page.StartOver(size);
        return true;
    }

    /// <summary>
    /// After a pass from a cleared page that filled it again: halves the largest images. False when they can't be
    /// any smaller.
    /// </summary>
    public bool ReduceDetail()
    {
        _texelsTooMany = _texelsWanted;
        _longestSide = Math.Min(_longestSide, Page.MaxSize) / 2;
        return _longestSide > 0;
    }

    /// <summary>The ready, undisposed image with this id, or null.</summary>
    public ImageSource? Resolve(int id)
    {
        if (_sources.TryGetValue(id, out ImageSource? source))
        {
            if (!source.IsDisposed)
            {
                return source;
            }

            _sources.Remove(id); // its texels stay until the next clear
            return null;
        }

        source = ImageSource.Find(id);
        if (source == null || source.State != ImageState.Ready)
        {
            return null;
        }

        int capacity = _sources.Capacity;
        _sources[id] = source;
        if (_sources.Capacity != capacity)
        {
            _lookupGrowths++;
        }

        return source;
    }

    /// <summary>
    /// The level to draw <paramref name="source"/> at when the whole image covers <paramref name="pixelWidth"/> ×
    /// <paramref name="pixelHeight"/> physical px: the smallest level at least that large that fits the atlas, with
    /// the frame's other images.
    /// </summary>
    public int ChooseLevel(ImageSource source, float pixelWidth, float pixelHeight)
    {
        ReadOnlySpan<ImageLevel> levels = source.Levels;
        int level = levels.Length - 1;
        while (level > 0 && (levels[level].Width < pixelWidth - 0.01f || levels[level].Height < pixelHeight - 0.01f))
        {
            level--;
        }

        while (level < levels.Length - 1 && !Page.CanEverFit(levels[level].Width, levels[level].Height))
        {
            level++;
        }

        _texelsWanted += (long)levels[level].Width * levels[level].Height;
        while (level < levels.Length - 1 && Math.Max(levels[level].Width, levels[level].Height) > _longestSide)
        {
            level++;
        }

        return level;
    }

    /// <summary>
    /// The atlas entry for a level, copying it in on first use. Callers watch <see cref="Resets"/> and redo the frame.
    /// </summary>
    public ImageEntry Get(ImageSource source, int level)
    {
        long key = ((long)source.Id << LevelBits) | (uint)level;
        if (_entries.TryGetValue(key, out ImageEntry entry))
        {
            return entry;
        }

        ImageLevel levelImage = source.Levels[level];
        if (!Page.Allocate(levelImage.Width, levelImage.Height, out int x, out int y))
        {
            Clear();
            if (!Page.Allocate(levelImage.Width, levelImage.Height, out x, out y))
            {
                throw new InvalidOperationException("Image level did not fit an empty atlas page.");
            }
        }

        Page.Blit(levelImage.Pixels, levelImage.Width, levelImage.Height, x, y);
        entry = new ImageEntry(x, y, levelImage.Width, levelImage.Height);
        int capacity = _entries.Capacity;
        _entries[key] = entry;
        if (_entries.Capacity != capacity)
        {
            _lookupGrowths++;
        }

        LevelsAdded++;
        return entry;
    }

    // An entry's key is its image's id and, in the low bits, the level.
    private const int LevelBits = 6;

    private static int SourceOf(long key) => (int)(key >> LevelBits);

    // Nothing draws a disposed image again, so it would never be looked up and dropped: all of them go here, on the
    // thread that reads their pixels and between two frames. One comparison when none was disposed.
    private void LetGoDisposed()
    {
        int disposals = ImageSource.Disposals;
        if (disposals == _disposalsSeen)
        {
            return;
        }

        _disposalsSeen = disposals;
        foreach ((int id, ImageSource source) in _sources)
        {
            if (!source.IsDisposed)
            {
                continue;
            }

            foreach (ImageLevel level in source.Levels)
            {
                Capacity.CountLetGo(level.Pixels.Length);
            }

            _sources.Remove(id); // its texels stay until the next clear
        }
    }

    private void Clear()
    {
        _entries.Clear();
        Page.Clear();
        Resets++;
    }
}
