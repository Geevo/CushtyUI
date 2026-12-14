# GpuCs.Imaging

Written by `dotnet run --project eng/ApiDocs` from the libraries' doc comments: change a comment, not this.

- [FillRule](GpuCs.Imaging.FillRule.md), enum: How a filled path decides what is inside where its outlines overlap (SVG `fill-rule`).
- [IImageDecoder](GpuCs.Imaging.IImageDecoder.md), interface: Turns encoded image bytes (PNG, JPEG, ...) into straight-alpha RGBA, 8 bits per channel.
- [IconGradient](GpuCs.Imaging.IconGradient.md), readonly struct: A linear gradient across an icon layer, as SVG's `<linearGradient>`: `IconGradient.From` where it is `IconGradient.Start`, `IconGradient.To` where it is `IconGradient.End`, and the colours held beyond them.
- [IconLayer](GpuCs.Imaging.IconLayer.md), readonly struct: One layer of a layered icon (`Layered`): a path filled with a colour, `new IconLayer(sheet, paper)`, with a colour from the theme, `new IconLayer(sheet, ThemeColor: theme => theme.Field)`, or with a linear gradient across it, `new IconLayer(front, Gradient: ...)`; and cut to `IconLayer.Clip`'s shape if it has one, as SVG's `clip-path`.
- [ImageCache](GpuCs.Imaging.ImageCache.md), sealed class: Render-thread image cache: for each image drawn, the mip level that matches its presented size is copied into a shelf-packed premultiplied RGBA atlas page, which the renderer mirrors to the GPU.
- [ImageEntry](GpuCs.Imaging.ImageEntry.md), readonly struct: Where one mip level of an image lives in the image atlas (texels).
- [ImageFit](GpuCs.Imaging.ImageFit.md), enum: How an image fills its element.
- [ImageHeader](GpuCs.Imaging.ImageHeader.md), static class: An image's size read from its header, before anything decodes it, so a file that states a size past `ImageHeader.MaxPixels` is refused before a decoder asks for the memory: a 20,000 px PNG square compresses to a few kB and would decode to 1.6 GB, and `<svg width="100000" height="100000">` asks nanosvg for a 40 GB raster.
- [ImageLevel](GpuCs.Imaging.ImageLevel.md), sealed class: One level of an image's mip chain: premultiplied RGBA, rows top to bottom.
- [ImageSource](GpuCs.Imaging.ImageSource.md), sealed class: An image for `ui.Image(...)`.
- [ImageState](GpuCs.Imaging.ImageState.md), enum: Where an `ImageSource` is in its life.
- [LineCap](GpuCs.Imaging.LineCap.md), enum: The shape of an open stroke's ends (SVG `stroke-linecap`).
- [LineJoin](GpuCs.Imaging.LineJoin.md), enum: The shape of a stroke's corners (SVG `stroke-linejoin`).
- [PathBuilder](GpuCs.Imaging.PathBuilder.md), sealed class: Builds a `VectorPath` from moves, lines, curves and arcs.
- [PathRasterizer](GpuCs.Imaging.PathRasterizer.md), sealed class: Turns a `VectorPath` into 8-bit coverage with exact-area anti-aliasing (signed area accumulation, as in font-rs): curves are flattened to lines, each line adds its signed area to the cells it crosses, and a running sum gives the winding per pixel.
- [PathStroke](GpuCs.Imaging.PathStroke.md), readonly struct: A path's stroke: width in view-box units; 0 = the path is filled.
- [PathVerb](GpuCs.Imaging.PathVerb.md), enum: A segment kind of a `VectorPath`.
- [SvgViewBox](GpuCs.Imaging.SvgViewBox.md), static class: SVG that states its size but no viewBox.
- [VectorPath](GpuCs.Imaging.VectorPath.md), sealed class: A vector shape for `ui.Icon(...)`: outlines in a view box, filled (non-zero or even-odd) or stroked, drawn in the element's text colour.
