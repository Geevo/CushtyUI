# ImageFit

Written by `dotnet run --project eng/ApiDocs` from the libraries' doc comments: change a comment, not this.

In [GpuCs.Imaging](GpuCs.Imaging.md). Enum: How an image fills its element.

- `Contain`: As large as fits, keeping its aspect ratio, centred (letterboxed). The default.
- `Cover`: Covers the whole element, keeping its aspect ratio, centred; what overflows is cropped.
- `Fill`: Stretched to the element's size.
- `None`: At its natural size, centred; cropped to the element.
