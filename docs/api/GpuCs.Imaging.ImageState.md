# ImageState

Written by `dotnet run --project eng/ApiDocs` from the libraries' doc comments: change a comment, not this.

In [GpuCs.Imaging](GpuCs.Imaging.md). Enum: Where an `ImageSource` is in its life.

- `Failed`: The file was missing or not an image; `ImageSource.Error` says why. Nothing is drawn.
- `Loading`: Being read and decoded on a worker thread; nothing is drawn yet.
- `Ready`: Decoded: `ImageSource.PixelWidth`, `ImageSource.PixelHeight` and the pixels are known.
