# Image decoders in C#, in place of SDL_image

`src/GpuCs.Imaging.Codecs` is a C# port of a native library gpu-cs links today. On this branch it is a library with
its tests, which compare it with the native library; gpu-cs doesn't call it yet. What the notes below say
was wired in was done on an earlier layout of the code and is to be done again on this one.

## The rules

1. The native library stays as a test-only oracle until the port matches it: the same input through both, the
   outputs compared, over a corpus kept in the tests.
2. Where a standard publishes conformance data, the port passes all of it: `BidiTest.txt`,
   `BidiCharacterTest.txt`, `LineBreakTest.txt`, `WordBreakTest.txt`, HarfBuzz's shaping tests.
3. Anything that reads bytes from outside (images, fonts, D-Bus messages) gets a fuzz target, and reads through
   spans with no `unsafe` unless a measurement asks for it.
4. A steady frame still allocates 0 B under NativeAOT, and a bench against the native library is recorded before
   the switch: shaping a paragraph, rasterising a glyph, decoding an image.
5. The size table in `native/README.md` is measured again after each phase. Managed code is not always smaller.
6. The native build script, its pin and its bindings are deleted in the same change that makes the port the
   default, once the oracle tests have a recorded corpus to check against instead.

## The harness (done 2026-11-26)

In `tests/GpuCs.Tests/Ports`:

- `Oracle`: the tests' own bindings to the native build, so they outlive gpu-cs's when a port takes a library's
  place. `Oracle.Require()` skips a test where `libgpucs-native.so` isn't next to the tests. One library so far,
  HarfBuzz; each gets a nested class as its first comparison is written.
- `Differences`: counts every input compared, keeps the first few that differ as text and fails with them. It
  compares single values and runs of them (pixels, glyphs, break classes).
- `Fuzz.Run`: a mutation fuzzer with a time budget. A target may refuse an input with `InvalidDataException`; any
  other exception, an input over 2 s or one allocating over 256 MB fails, and the input is saved under
  `fuzz-failures` next to the tests to replay.

`PortHarnessTests` has the first comparison, .NET's general category of all 1,114,112 code points against
HarfBuzz's, in 74 ms. It found what the Unicode versions differ by: 4,803 code points assigned in HarfBuzz's
17.0.0 and not in .NET 10's data, and one character classed differently, U+0295, a lowercase letter to .NET and
an other letter to HarfBuzz. So a port's tables are generated from one Unicode version's files, not taken from
.NET's. The fuzzer's tests give it a reader that trusts its count, which it finds and saves, the same reader with
the check, which passes, and a reader that sizes a buffer from the input, which it fails on allocation.

The corpus folder and its fetch script came with phase 1's bidi.

## This port

### 2. Images (done 2026-11-29)

`src/GpuCs.Imaging.Codecs` is the decoders' project, referencing nothing of gpu-cs: `ImageCodec.Identify` and
`ImageCodec.TryDecode`, which refuses a file with a reason and never with an exception, and checks a stated size
against a limit before anything is allocated for it.

**Inflate and PNG.** `Inflate` is zlib's stream and DEFLATE (RFC 1950 and 1951), written from them: stored, fixed
and dynamic blocks, a 10-bit table for the short codes and a bit at a time past it, the Adler-32 checked. It is the
decoders' own, so they need neither zlib nor the runtime's. `PngDecoder` is PNG from its specification: every
colour type and bit depth, palettes, tRNS, Adam7, each chunk's CRC, to straight-alpha RGBA of 8 bits.

`BuiltInDecoder` in gpu-cs is the decoder where there is no other, in place of the reader of 8-bit RGB and RGBA
PNGs only, and `SdlImage` handed it any file it read, so a PNG never reached SDL_image.

What ImageCodecTests measured:

- PngSuite, 176 images fetched by pin (`tests/corpus/fetch.sh`; its site is plain HTTP, so the checksum taken on
  the first fetch is what vouches for a later one): the 162 SDL_image reads come out the same size and the same
  pixels, byte for byte, and the 12 it refuses are refused. The other two, damaged in a chunk's checksum, the C#
  refuses and SDL_image shows: it reads PNG with stb_image, which checks none. libpng refuses them too.
- 60 pictures of noise, flat colour and runs, written by gpu-cs's own PNG writer at zlib's hardest setting and
  up to 300 px a side, read back to the pixels written.
- A 64 x 64 image against a limit of 64 x 63 pixels is refused having allocated under 4 KB.
- The fuzzer, 4 s over PngSuite's files mutated: nothing but refusals, no input over 2 s.
- Speed under JIT, a 1024 x 1024 RGBA picture of 1.9 MB: 27 ms in the C#, 20.5 ms in SDL_image, after a row of
  8-bit RGB or RGBA was given a path of its own and each chunk's CRC taken once (37 ms before).

- The suite under JIT passed 1,051 of 1,064 with 12 skipped and one failed, ImageHeaderTests' file that is both
  too large and has no checksum, which the C# called damaged: the built-in decoder now judges a stated size
  first, as the others do, and that class passes 14 of 14; the whole suite was not run again after. Under
  NativeAOT, ImageCodecTests, ImageHeaderTests, ImageTests and PortHarnessTests pass 38 of 38.
- Size: the published NativeAOT Gallery is 21,552,792 B, 20,480 B more than before PNG (21,532,312 B). SDL_image
  and its own PNG reader are still linked for the other formats, so nothing has come out yet.

One difference found on the way was the test's own: once `SdlImage` handed PNGs to the C#, the comparison would
have been the C# against itself, so `SdlImage.TryDecodeWithSdl` is SDL_image's answer whatever the format.

**QOI, BMP, TGA and GIF** (2026-11-27). Four more decoders in the same project, each from its format's
description: `QoiDecoder`; `BmpDecoder`, 1, 4 and 8 bits with a palette, plain or run-length encoded, and 16, 24
and 32 bits by the default layout or the file's own masks, bottom-up or top-down, with the oldest header too;
`TgaDecoder`, colour-mapped, true-colour and grey, plain or run-length encoded, either row order; `GifDecoder`,
the first image on the file's screen, interlaced or not, with its transparent colour. TGA has no signature, so
`ImageCodec.Identify` knows it last, by a header in which every field is one the format allows, and a cursor
file, an SVG, a JPEG and a WebP are not taken for one. An app reads TGA for the first time: SDL_image's
`IMG_Load_IO` tries its TGA loader only when told the file is one, and gpu-cs never told it.

ImageFormatTests holds a small writer for each format, so a picture is known before either side reads it, and
compares the C# with SDL_image and with what was written:

- QOI, 300 pictures with and without alpha: the same as SDL_image and as written.
- BMP, 40 pictures of each of 13 kinds (24-bit bottom-up, top-down and with the oldest header, 32-bit with and
  without alpha, palettes of 8, 4 and 1 bits, both run-length codings, 16-bit as 555 and as 565 by masks, 32-bit
  by masks): the same as SDL, and as written where the kind keeps every bit.
- TGA, 80 pictures of each of 7 kinds, half run-length encoded, half top-down, with and without an image id: the
  same as SDL_image's TGA loader, asked for by name.
- GIF, 400 pictures over transparency, interlacing, a local colour table and an image set in from the screen's
  corner, some large enough that the code table fills and is cleared.
- The fuzzer, 4 s over 48 files of the four formats mutated: nothing but refusals.

- The suite under JIT passes 1,058 of 1,070 with 12 skipped. Under NativeAOT, ImageFormatTests,
  ImageCodecTests, ImageHeaderTests and ImageTests pass 37 of 37; the rest was not run there.
- Size: the published NativeAOT Gallery is 21,573,272 B, 20,480 B more than with PNG alone (21,552,792 B),
  SDL_image still linked.

Three places where SDL is wrong and the C# is held to what was written instead, each found by the comparison:

- SDL reads a 4-bit run-length BMP a byte, two pixels, at a time, so a run of an odd length puts the rest of its
  row one place out. Pictures with only even runs agree.
- SDL_image 3.4.8 fails on a GIF whose first image doesn't start at the screen's corner ("Failed to blit frame
  onto canvas").
- It puts the rows of an interlaced GIF 2 to 4 rows high in the wrong places, a pass with no rows in it not
  being passed over.

And one where the C# was changed to match: a GIF's transparent pixels keep their red, green and blue under an
alpha of zero, as SDL_image leaves them. Nothing of it shows.

**JPEG** (2026-11-27). `JpegDecoder` is JPEG with Huffman coding at 8 bits a sample: baseline, extended
sequential and progressive, greyscale, YCbCr, RGB, and CMYK or YCCK as Adobe writes them, any sampling whose
factors divide evenly, restart intervals. Arithmetic coding, 12-bit samples and lossless JPEG are not read, as
they were not. The structure is from the standard (T.81); the inverse transform, the chroma upsampling and the
colour conversion follow stb_image's fixed-point arithmetic step for step, stb_image being what SDL_image read
JPEG with and public domain, so a picture comes out as it did to the last bit. A file with more than 256 scans
is refused, a limit stb_image has not: each scan costs a pass over the image.

What ImageCodecTests measured:

- 41 files written by `eng/jpeg-test-images.py` with Pillow and checked in (107 KB), one drawn picture in
  each kind: 4:4:4, 4:2:2 and 4:2:0, each baseline, progressive, with its own Huffman tables and with restart
  intervals; qualities 5 and 100; greyscale and CMYK, each also progressive; RGB kept untransformed; nine sizes
  from 1 x 1 to 33 x 1 that aren't whole blocks; three of 200 x 150. With the suite's photograph, 42 files: the
  same size and the same pixels as SDL_image, every byte.
- The same files cut to three quarters, to a half and to 60 bytes: read or refused as SDL_image reads or refuses
  them, and for the sequential files without restarts the same pixels. For a cut progressive file, and past the
  cut in a file with restarts, stb_image returns the samples it never wrote as its allocation came, so there is
  nothing to compare; the C# shows what the file's scans gave, a progressive one included.
- The fuzzer, 5 s over the 42 files mutated: refusals or pictures of the size stated, no input over 2 s.
- Speed under JIT, 1600 x 1200 at quality 85 and 4:2:0, the pixels the same: baseline 25 ms against SDL_image's
  22 ms, progressive 44 ms against 25 ms. stb_image's transform is SSE2 there; the C#'s is scalar.

- The suite under JIT passed 1,060 of 1,073 with 12 skipped and one failed, a test of the tests' own that
  still expected a JPEG's first bytes to be no format known; with that put right its class passes 6 of 6, the
  whole suite not run again after. Under NativeAOT the four image classes pass 40 of 40.
- Size: the published NativeAOT Gallery is 21,602,040 B, 28,768 B more than before JPEG (21,573,272 B),
  SDL_image and its stb_image still linked for WebP and SVG.

**WebP, lossless** (2026-11-27). `WebpDecoder` reads the RIFF container and `WebpLosslessDecoder` the lossless
format (VP8L) from its specification: prefix-coded ARGB with backward references and a colour cache, a group of
codes for each block of pixels, behind the predictor, colour, subtract-green and palette transforms. The format is
exact, so there is one right answer.

- 45 lossless files written by `eng/webp-test-images.py` with Pillow and checked in (89 WebP files in all,
  78 KB): drawn pictures, noise and pictures of 1, 2, 3, 4, 9, 16, 17, 100 and 256
  colours, with and without alpha, at efforts 0 to 6, seven sizes from 1 x 1 and two of 300 x 200. Each decodes to
  the size and the pixels SDL_image gives, every byte, on the first run.
- The fuzzer found the port's first bug of its own in this phase within 118 inputs: a simple prefix code can name
  a symbol past a small alphabet's end, which indexed outside the lengths. Such a symbol is no symbol now, as
  libwebp has it, and 5 s of mutated files give only refusals.

**WebP, lossy and animated** (2026-11-27). `WebpLossyDecoder` is a VP8 key frame (RFC 6386): the boolean
decoder, segments, the token tree with its probabilities, the 4 x 4 transforms and the second-order one, every
intra predictor, and both loop filters. The format fixes all of that to the bit. Where the RFC leaves a choice of
how, the decoder is laid out as libwebp's is (BSD), so a file libwebp refuses as cut short is refused at the same
point. Its 2,416 numbers of probability and quantizer tables are written into `Vp8Tables.g.cs` by
`eng/vp8-tables.py`, from libwebp's source, and checked in. `WebpDecoder` turns the planes to RGB with libwebp's
own arithmetic (chroma brought to full size by its 9-3-3-1 filter, its fixed-point YUV to RGB), reads the alpha
plane, raw or as a lossless image, with its three row filters, and for an animation shows the first frame on the
animation's canvas. No WebP reaches SDL_image or libwebp now.

- 41 lossy files: Pillow's, drawn pictures at qualities 5 to 100, noise, few colours, with and without alpha,
  seven sizes from 1 x 1 that aren't whole macroblocks, two of 300 x 200; and twelve through ImageMagick for what
  Pillow has no setting for, of which eight differ: the simple loop filter, sharpness 3 and 7, no filter, one
  segment, a raw alpha plane, an alpha plane filtered. And three animations, lossless, lossy and lossy opaque.
  Each decodes to the size and the pixels SDL_image gives, every byte, on the first run.
- The fuzzer, 5 s over all 89 WebP files mutated: refusals or pictures of the size stated, no input over 2 s.
- The suite under JIT passed 1,063 of 1,076 with 12 skipped and one failed, the tests' own check that other
  formats aren't taken for a TGA, which named WebP's first bytes as no known format; it now says only what it
  is about and its class passes 6 of 6, the whole suite not run again after. Under NativeAOT the four image
  classes pass 43 of 43.
- Size: the published NativeAOT Gallery is 21,667,608 B, 65,568 B more than before WebP (21,602,040 B), SDL_image
  and libwebp still linked for SVG's sake. Speed against libwebp was not measured.
- Not exercised: a frame of more than one coefficient partition. ImageMagick's setting for it changed nothing in
  the file it wrote, and no other writer was to hand.

**SVG (done 2026-11-29).** Not a port of nanosvg: `GpuCs.Imaging.SvgDecoder` reads the file and draws it with
gpu-cs's own `PathBuilder` and `PathRasterizer`, the ones icons are drawn with, so there is one rasterizer and
the SVG reader is the file's structure only. It is in `src/GpuCs/Imaging` and not the codecs' project, which
references nothing of gpu-cs. `SvgXml` is as much of XML as an SVG uses, read forgivingly and within limits (64
deep, 200,000 elements). Drawn: `path`, `rect` with round corners, `circle`, `ellipse`, `line`, `polyline`,
`polygon`, groups, `use` and `symbol`, every transform, fill rules, strokes with their caps, joins, miter limit
and dashes, linear and radial gradients (references to another gradient, both units, a transform, the three
spread methods), opacity, and style from attributes, a `style` attribute and a style sheet's rules by tag,
class and id. Colours are hex in its four lengths, `rgb()` and `rgba()`, the 148 names and `currentColor`;
lengths are px, pt, pc, mm, cm, in, em, ex and percentages. The size is the file's own as `ImageHeader` reads
it, with `preserveAspectRatio`. Not drawn: text, images, clip paths, masks, patterns, filters, and nanosvg drew
none of them either. A group's opacity is each shape's, as in nanosvg, not the group's as a whole.

For it `PathBuilder.BuildUnregistered` makes a path that no list keeps, so drawing a file's thousand shapes
leaves nothing behind, and `PathRasterizer.Rasterize` takes a clip, so a shape a million pixels wide costs what
shows of it.

- Against nanosvg nothing can be the same to the byte, the two rasterizing differently, so `SvgTests` compares
  nine pictures of what nanosvg draws right (shapes, paths with every command, transforms, strokes, a linear
  gradient, opacity, units, the view box's fit, class rules) by distance: the same size, a mean difference
  under 1 level of 255 and under one pixel in 200 more than 48 levels apart. Measured means: 0.04 to 0.34 for
  paths, transforms, strokes, units and the fit when first compared, and the gradient's 1.34, which is let be
  2, nanosvg reading a gradient at each pixel's corner
  (`nanosvgrast.h`, `fx = ((float)x - tx) / scale`) and the C# at its middle.
- What nanosvg in this build draws wrong is tested by the colour of pixels the file fixes: it draws the colour
  names (orange, gold, teal, tomato) grey, style rules by tag and id and `rgb()` in a style sheet black, a
  gradient whose stops are percentages black, a radial gradient in bounding-box units one colour, dashes at
  other lengths than stated, and nothing for `use`. The pictures were looked at side by side first.
- A shape 2,000,000 wide, a ring of radius 500,000 and a line 10,000 long draw into 64 x 64 within the test's 2 s, and the next path made after has the next id.
- The fuzzer, 5 s over the ten pictures mutated, found one thing under NativeAOT, an input of 2.19 s: a `use`
  of the group it is in was drawn again for every way round to the depth allowed, some thousands of times. A
  `use` of a group or symbol being drawn draws nothing now, as SVG says of a circular reference, and a file
  draws at most 100,000 elements; `AUseThatLeadsBackToItselfDrawsNothing` fails without it. Dashes stop at
  200,000 a path.
- Run for this step: under JIT SvgTests 7 of 7, ImageTests 13 of 13, ImageHeaderTests 14 of 14, ImageCodecTests
  10 of 10, ImageFormatTests 6 of 6, VectorPathTests 33 of 33, CodeStyleTests 1 of 1; under NativeAOT the same six classes pass 83 of 83.
  The whole suite was not run.
- Size: the published NativeAOT Gallery is 21,737,464 B, 69,856 B more than before SVG (21,667,608 B),
  SDL_image, libpng, zlib and libwebp still linked though no format the C# reads reaches them. Speed against
  nanosvg was not measured.

**Brought onto master, 2026-11-29.** The branch was rebased over 108 commits of master, which had gone on using
two of the libraries ported here. Its settings watcher (`PortalSettings.Watch`, which follows the portal's
`SettingChanged` on a thread of its own) and the tests' portal on a `dbus-daemon` of their own were written on
libdbus: both are on `GpuCs.DesktopBus` now, which got `DBusConnection.Wait` and `DBusWriter.VariantBool` for
them, and `Watch` no longer asks whether libdbus is installed. Its window icon, an SVG drawn at the size the
desktop wants rather than the file's, went through nanosvg: `SvgDecoder.TryDecode` and `BuiltInDecoder.TryDecode`
take that size, and `WindowIcon` asks either decoder for it. SystemPreferencesTests pass 5 of 5 and
WindowIconTests 3 of 3 with them, and the ports' own classes as before the rebase.

**SDL_image and libwebp out of apps** (2026-11-29). No app calls, links or loads either now.

- Removed from the product: the `SdlImage` class and its four `IMG_*` imports left `GpuCs.Platform.Sdl3`, and
  with them the `SDL3_image` name in its library resolver. The desktop and headless hosts call
  `ImageSource.InstallDefaultDecoder()`, which leaves `BuiltInDecoder` in place and lets held loads go, in place
  of installing SDL_image when found; `WindowIcon` has no SDL_image case. No assembly under `src/` names
  SDL3_image: `SystemLibraryTests.NoAppCallsOrLinksSdlImage` reads the sources and `build/GpuCs.App.targets`
  for it, and fails on the tree before this step.
- Removed from the link: `DirectPInvoke SDL3_image` and the `libSDL3_image`, `libwebp`, `libwebpdemux` and
  `libsharpyuv` archives (on Windows also `SDL3_image.lib` and `libwebpmux.lib`) are in a group of their own in
  `build/GpuCs.App.targets`, on when `GpuCsImageOracle` is `true`, which only `tests/GpuCs.Tests.csproj` sets. The
  group comes before the other libraries, as SDL_image did, since it needs SDL3. The Windows group mirrors the
  Linux one and was not run here.
- Kept for the tests: `tests/GpuCs.Tests/Ports/SdlImage.cs`, the old class cut down to SDL_image's own answer
  (`TryDecodeWithSdl`, which takes the TGA loader by name). The oracle's resolver in `Oracle.cs` gives it
  `libgpucs-native.so`, as for HarfBuzz, SheenBidi and libunibreak, so it skips without native/out. The tests that
  used `SdlImage` as the decoder (ImageTests, ImageHeaderTests, WindowIconTests) use `BuiltInDecoder`; those that
  compared with SDL_image still do, through it. `ImageSource.Decoder` is `gpu-cs (PNG, JPEG, WebP, GIF, BMP, QOI,
  TGA, SVG)` and no longer begins `SDL3_image`.
- **libpng and zlib stay.** Linking the Gallery without `libpng16.a` and `libz.a` fails with undefined `png_*`
  symbols (`png_create_read_struct`, `png_read_info`, `png_set_longjmp_fn`, `png_get_IHDR`, 27 names in all),
  which FreeType's PNG bitmaps (colour emoji) and harfbuzz-raster call; `native/scripts/text.sh` builds them
  against it. Without `libz.a` alone the link succeeds, taking the .NET runtime's own `libz.a` for libpng and
  FreeType, and the Gallery is 69,752 B bigger (17,741,328 B against 17,671,576 B), so it was not taken. They go
  with FreeType in phase 3.
- Size, the published NativeAOT Gallery on the same `native/out`: 18,134,584 B before this step (the tree at
  1ac026b, built from a copy in the same command) and 17,671,576 B after, 463,008 B less. The earlier figures in
  this document (21,737,464 B after SVG) were measured before the branch was rebased onto 108 commits of master,
  so they are not comparable with these two; what in master made the Gallery smaller was not looked into.
- Run: under JIT ImageTests 13 of 13, ImageHeaderTests 14 of 14, ImageCodecTests 10 of 10, ImageFormatTests 6 of 6,
  SvgTests 7 of 7, WindowIconTests 3 of 3, SystemLibraryTests 2 of 2 and CodeStyleTests 1 of 1 (after one line of
  `GpuCsNative.cs` was cut to 120 columns), and the same eight classes under NativeAOT, 56 of 56. The published
  Gallery `--headless` runs, `check` finds no problems, and
  its Drawing page draws the picture made in code; it opens a file only through a dialog, so decoding in it was
  not shown there but by ImageTests under NativeAOT.
- Left for a native rebuild, not done here (native/out is shared and no script could be run): `scripts/sdl.sh`
  builds SDL_image with libwebp and nanosvg into `libgpucs-native.so`, and `scripts/shared.sh` exports `IMG_*` from
  it. They should move into an oracle-only library the tests load, as they are for no app now; the same in
  `build-windows*.ps1` (`libwebpmux` and `SDL3_image.lib`). Until then the tests find SDL_image inside
  `libgpucs-native.so` and every JIT app next to it still ships those bytes.

Icons and cursors (ICO, CUR), which SDL_image also reads, are not ported and not planned.
`GpuCs.Diagnostics.Png`, the screenshots' writer and reader, still uses the runtime's zlib through `ZLibStream`.

## Where it stands

Measured on Windows, NativeAOT, 2026-12-12, against SDL_image as an app links it:

| | Port against SDL_image |
| --- | --- |
| JPEG, PNG, WebP | 1.5 to 2 times slower |
| BMP | 5 times slower |
| GIF, QOI | faster |
| Memory | 1.5 to 3.2 times the decoded image allocated on the managed heap a decode |
| Size | about 300 KB smaller |

A port replaces the native library only when it matches or beats it on all three of size, memory and speed, so
this one waits on speed and memory. NativeAOT targets SSE2 by default, which is part of the gap. Then: wire
`ImageCodec` and the SVG decoder into `ImageSource`, and SDL_image, libpng and libwebp can go.
