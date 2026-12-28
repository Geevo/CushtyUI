using CushtyUI.Imaging;
using CushtyUI.Scene;

namespace CushtyUI.Rendering;

/// <summary>
/// The textures of the compressed pictures a renderer has drawn, one each, kept until the picture is disposed.
/// </summary>
internal sealed class BlockTextures<TTexture>(
    Func<ImageSource.BlockImage, TTexture> make, Action<TTexture> release)
{
    private readonly record struct Entry(ImageSource Source, TTexture Texture);

    private readonly Dictionary<int, Entry> _entries = [];

    /// <summary>
    /// Lets go of the pictures disposed since the last frame and makes what this one needs, before any of it is drawn:
    /// some renderers can't copy to a texture inside a pass.
    /// </summary>
    /// <returns>How many quads show a compressed picture.</returns>
    public int Prepare(Scene.Scene scene)
    {
        Release(all: false);
        if (!scene.HasBlockImages)
        {
            return 0;
        }

        int count = 0;
        foreach (ref QuadPrimitive quad in scene.WritableQuads)
        {
            if (quad.Kind != QuadPrimitive.KindImage || quad.BlockImage == 0)
            {
                continue;
            }

            if (Ensure(quad.BlockImage))
            {
                count++;
            }
            else
            {
                // Disposed after the scene was made. It's no longer anywhere to read, so the quad draws nothing.
                quad.BlockImage = 0;
                quad.Opacity = 0;
            }
        }

        return count;
    }

    /// <summary>The texture of a picture <see cref="Prepare"/> found in the scene.</summary>
    public TTexture this[int image] => _entries[image].Texture;

    public void Release() => Release(all: true);

    private void Release(bool all)
    {
        foreach ((int image, Entry entry) in _entries)
        {
            if (all || entry.Source.IsDisposed)
            {
                release(entry.Texture);
                _entries.Remove(image);
            }
        }
    }

    private bool Ensure(int image)
    {
        if (_entries.ContainsKey(image))
        {
            return true;
        }

        if (ImageSource.Find(image) is not { Compressed: { } blocks } source)
        {
            return false;
        }

        _entries.Add(image, new Entry(source, make(blocks)));
        return true;
    }
}
