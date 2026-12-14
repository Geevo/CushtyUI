# ImageSource

Written by `dotnet run --project eng/ApiDocs` from the libraries' doc comments: change a comment, not this.

In [GpuCs.Imaging](GpuCs.Imaging.md). Sealed class: An image for `ui.Image(...)`. Loading reads and decodes on a worker thread, premultiplies, and builds a mip chain (each level half the size of the one before, box filtered), so the app and render threads never wait on a decode and a large image drawn small is not aliased. Create it once and keep it (a field of the app), not in `Render`. `Dispose` lets the renderer drop its copy.

- `static int Completions { get; }`: Goes up by one each time any image finishes loading (ready or failed).
- `static IImageDecoder Decoder { get; set; }`: The decoder used for files and bytes. The default reads only 8-bit RGB and RGBA PNGs; the desktop and headless hosts install SDL3_image when it is present (PNG, JPEG, WebP, GIF, AVIF, ...).
- `float Density { get; }`: Image pixels per logical pixel: 2 for an "@2x" asset. The natural size is the pixel size divided by this.
- `string? Error { get; private set; }`: Why loading failed, or null.
- `int Id { get; }`: Process-wide id, used by the compositor to find the pixels. Never reused.
- `bool IsDisposed { get; private set; }`
- `ReadOnlySpan<ImageLevel> Levels { get; }`: The mip chain, largest first; empty until `ImageState.Ready`.
- `static Action? Loaded { get; set; }`: Called on the worker thread after any image finishes loading (the desktop host wakes its event loop).
- `string? Path { get; }`: The file it was loaded from, if any (for messages).
- `static int Pending { get; }`: Loads that have not finished yet, across all images.
- `int PixelHeight { get; private set; }`
- `int PixelWidth { get; private set; }`
- `Vector2 Size { get; }`: Natural size in logical px (pixel size / `ImageSource.Density`); zero until `ImageState.Ready`.
- `ImageState State { get; }`
- `void Dispose()`
- `static ImageSource? Find(int id)`: The image with this id, if it exists and isn't disposed (render thread).
- `static ImageSource FromEncoded(byte[] data, float density = 1)`: Starts decoding encoded bytes (a PNG, JPEG, ... file's contents) in the background.
- `static ImageSource FromPixels(int width, int height, ReadOnlySpan<byte> rgba, float density = 1)`: An image from straight-alpha RGBA pixels (width × height × 4 bytes). The mip chain is built on the calling thread, so the image is ready on return.
- `static void InstallDefaultDecoder(IImageDecoder? decoder)`: Hosts call this: sets `decoder` unless the app already chose one (null: none available, keep the built-in one). Loads started before a decoder was chosen (an image in an app's field initialiser, made before the host exists) are held until now, so they use the host's decoder and not the PNG-only fallback.
- `static ImageSource Load(string path, float density = 1)`: Starts loading `path` in the background.
- `bool Wait(TimeSpan timeout)`: Blocks until loading has finished (tests, tools). Returns false on timeout. If no host has chosen a decoder yet, held loads start now with the current one, rather than waiting for a host that may never come.
