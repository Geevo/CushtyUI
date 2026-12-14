# IImageDecoder

Written by `dotnet run --project eng/ApiDocs` from the libraries' doc comments: change a comment, not this.

In [GpuCs.Imaging](GpuCs.Imaging.md). Interface: Turns encoded image bytes (PNG, JPEG, ...) into straight-alpha RGBA, 8 bits per channel. Called on worker threads.

- `string Name { get; }`: A short description for logs ("SDL3_image 3.4.0").
- `bool TryDecode(ReadOnlySpan<byte> data, out int width, out int height, out byte[] rgba, out string? error)`: Decodes `data`. On success `rgba` holds width × height × 4 bytes, rows top to bottom, straight (not premultiplied) alpha. On failure `error` says why.
