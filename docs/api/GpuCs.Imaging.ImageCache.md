# ImageCache

Written by `dotnet run --project eng/ApiDocs` from the libraries' doc comments: change a comment, not this.

In [GpuCs.Imaging](GpuCs.Imaging.md). Sealed class: Render-thread image cache: for each image drawn, the mip level that matches its presented size is copied into a shelf-packed premultiplied RGBA atlas page, which the renderer mirrors to the GPU. The level is the smallest one at least as large as the image is drawn, so sampling it bilinearly minifies by less than 2×. Memory is bounded: the page grows by doubling to its maximum, then is cleared and refilled from what is on screen.

- `ImageCache(int initialSize = 256, int maxSize = 4096)`: Render-thread image cache: for each image drawn, the mip level that matches its presented size is copied into a shelf-packed premultiplied RGBA atlas page, which the renderer mirrors to the GPU. The level is the smallest one at least as large as the image is drawn, so sampling it bilinearly minifies by less than 2×. Memory is bounded: the page grows by doubling to its maximum, then is cleared and refilled from what is on screen.
- `int EntryCount { get; }`
- `int Growths { get; }`: Times the page or a lookup table grew: new high-water marks, each allocating once.
- `int LevelsAdded { get; private set; }`: Mip levels copied into the atlas so far.
- `AtlasPage Page { get; }`: The atlas page: premultiplied RGBA.
- `int Resets { get; private set; }`: Times the page was full at its maximum size and was cleared.
- `int ChooseLevel(ImageSource source, float pixelWidth, float pixelHeight)`: The level to draw `source` at when the whole image covers `pixelWidth` × `pixelHeight` physical px: the smallest level at least that large that fits the atlas.
- `ImageEntry Get(ImageSource source, int level)`: The atlas entry for a level, copying it in on first use. Callers watch `ImageCache.Resets` and redo the frame.
- `ImageSource? Resolve(int id)`: The ready, undisposed image with this id, or null.
