# Fonts in C#, in place of FreeType

`src/GpuCs.Text.Fonts` is a C# port of FreeType, as gpu-cs used it, and of harfbuzz-raster's colour glyph painting.
Since 2026-12-18 the app draws every glyph with it (`FontRasterizer` in GpuCs.Platform); FreeType, harfbuzz-raster,
libpng and zlib are left in the tests alone, as the oracle the port is compared with.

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

### 3. Fonts and rasterising

- Font tables: `cmap`, `head`, `hhea`, `hmtx`, `maxp`, `OS/2`, `name`, `glyf`/`loca`, CFF and CFF2, the variation
  tables (`fvar`, `gvar`, `avar`, `HVAR`, `MVAR`), and `CBDT`/`sbix` bitmap emoji through phase 2's PNG.
- An anti-aliased scanline rasteriser for outlines, compared with FreeType's coverage a pixel at a time. Whether
  hinting is needed depends on the load flags `FontLibrary.cs` uses today; check before starting.
- COLRv0 and v1 painting on `VectorPath` in place of harfbuzz-raster.

A month or two.

Done so far (2026-11-29), in `GpuCs.Text.Fonts`, none of it switched to: FreeType still opens, hints and draws
every glyph. Each is tested against FreeType 2.14.3 as gpu-cs builds it (no HarfBuzz coverages, no stem
darkening), with FreeType's own output as the oracle so only the ported part is tested.

- Tables (`FontFile`, `FontFace`, `Tables/`): the table directory and its checks, `head`, `hhea`, `OS/2`, `post`,
  `name`, `maxp`, `loca`/`glyf` with composites, every `cmap` format with variation selectors, and the face's
  metrics, flags and names as `FT_FaceRec` gives them. `FontTableTests`: 35 faces, 164,471 unscaled outlines,
  38,993,920 code points and 844,231 variant lookups, none different. Two bugs found on the way, each with a test:
  a face of bitmaps alone has no underline, and `Math.Abs` of a -32768 descender overflowed. Opening NotoSans-Regular
  and reading every outline: 1.15 ms against 1.20 under JIT, 1.53 against 1.16 under NativeAOT.
- Rasteriser (`Rasterizing/OutlineRasterizer`): ftgrays.c as compiled with `FT_INT64` on x86-64 (the 64-bit line walk,
  conics by forward differences, cubics by halving) and ftsmooth.c's bitmap sizing and overlap rendering.
  `OutlineRasterizerTests`: 553,224 renderings of five fonts at six sizes, hinted and not, offset and slanted, plus 270
  hand-made outlines and 5 s of random ones, every byte the same. 0 B once warm. Its cells are kept otherwise than
  FreeType's, which links each row's in order of x and searches the list: here each pixel of a band of rows has its
  cell, found by arithmetic, with a mark for each four an edge has been in, so a row's sweep visits those, four pixels
  at a time. Times are below.
- Hinting (`Hinting/AutoHinter`): `FT_LOAD_TARGET_LIGHT` on a TrueType font is FreeType's auto-hinter, so it is
  ported, light mode only: the style analysis, Latin, dummy, CJK (also the fallback for glyphs no style covers) and
  Indic. `eng/autofit-tables.cs` writes its tables from FreeType's sources. `AutoHinterTests`: 1,190,028 loadings
  of fifteen fonts at twelve sizes, every point, tag, metric and side bearing delta the same; a half-pixel CJK
  rounding FreeType keeps inside `#if 0` was the one difference found. 0 B once warm. Hinting all of NotoSans-Regular at
  16 px takes 1.04 times FreeType's time under JIT and 1.13 under NativeAOT (1.08 over a font whose outlines are
  loaded already), after branch-free `Abs`, min/max and direction, spans in the point loops, a vector control box,
  small helpers inlined (NativeAOT has no PGO to inline them), the link searches visiting only segments going the
  other way (from 1.35 and 1.52, measured the same way: the unscaled load taken off both sides, where FreeType's
  side had first had a scaled one taken off), and then FreeType's structure left where it cost instructions:
  references in place of bounds checks over the point links (which `LinkPoints` alone sets, to indices of the
  points), a segment's bounds and a run's direction sums in int locals, SSE4.2's 64-bit compare for the control box
  where the processor has it (checked at run time, so the default target stays), the weak and strong point loops one
  per dimension, edges moved by four vectors rather than through the stack, 32-bit divisions where the operands are
  differences of shorts, and segment heights extended without branches. That took a pass from about 103 million
  instructions to 87.5, against FreeType's 75 at the same rate; IBS sampling puts the rest in the reload (24 million
  against 21), the weak points (7.6 against 5.5) and the CJK edges, each a little over FreeType's in many places. A
  branch the predictor misses costs more than the instructions saved, so two branch-free tries at the weak marking,
  which ran more instructions, went back. NativeAOT's defaults (blended, SSE2) are kept:
  `IlcInstructionSet=x86-64-v3` bought 3.5 % and `OptimizationPreference=Speed` 1.5 % at 143 KB, both apps' choice.

Run on the merged tree: `FontTableTests` 11 of 11, `AutoHinterTests` 24 of 24 and `OutlineRasterizerTests` 12 of 12,
under JIT and under NativeAOT.

A hinted glyph timed in its three parts under NativeAOT on Windows (2026-12-16) showed the rasteriser, not the
hinter, holding the gap to FreeType, and it and the reading were worked on from there. 94 ASCII glyphs of
NotoSans-Regular at 13 px, microseconds a glyph, the lower quartile of 1500 rounds with the two sides taking turns
(a glyph's parts are differences of whole timings, so they add up to within 0.03):

| | Before | After | FreeType |
| --- | --- | --- | --- |
| Read | 0.30 | 0.25 | 0.25 |
| Hint | 1.39 | 1.32 | 1.33 |
| Rasterise | 1.48 | 0.85 | 1.01 |
| In all, 13 px | 3.14 | 2.40 | 2.59 |
| In all, 16 px | 3.40 | 2.55 | 2.76 |
| In all, 32 px | 4.70 | 3.21 | 3.53 |
| In all, 64 px | 6.75 | 4.64 | 4.79 |
| In all, 128 px | 11.4 | 7.53 | 7.73 |
| In all, 256 px | 21.0 | 13.8 | 13.5 |

All 3883 glyphs at 13 px take 3.48 against 3.56. At 256 px FreeType is 2 % ahead: bands of 32768 cells put the port
5 % ahead there, but hold 131 KB more, so they stay at 16384.

A small NativeAOT program that hints and draws glyphs is 182,784 B bigger than the same program without fonts with
the port in it, and 710,144 B bigger with FreeType, libpng and zlib linked in. FreeType's also reads CFF,
variations and bitmap fonts, which the port doesn't yet. What each holds having drawn all of NotoSans-Regular, the
font file apart:

| | Port | FreeType | FreeType at its most |
| --- | --- | --- | --- |
| 13 px | 135 KB | 259 KB | 277 KB |
| 32 px | 157 KB | 259 KB | 277 KB |
| 64 px | 238 KB | 260 KB | 277 KB |
| 128 px | 296 KB | 263 KB | 285 KB |
| 256 px | 376 KB | 274 KB | 364 KB |

The port's buffers stay the size of the largest glyph, which at 256 px is 131 KB of cells and 113 KB of pixels,
where FreeType frees a bitmap with its glyph and takes a 16 KB pool on the stack. Two ways to hold less were tried
and put back: a cell as one number, its cover and area already summed as the sweep would, has half the bytes and the
same output, but rasterises 10 to 18 % slower; and flattening a glyph of many bands once and keeping its lines, so
that smaller bands would cost less, gained nothing.

## Wired in (2026-12-18)

`FontRasterizer` opens each of the app's faces with `FontFace`, sets its weight on the `wght` axis, and draws a glyph
as FreeType did: COLR first, then a colour bitmap strike, then the outline through `FontGlyphRenderer` (the
auto-hinter for TrueType, the CFF hinter for CFF, then the transform, then the rasteriser at 4x where the glyph says
its contours overlap). `FontGlyphRendererTests` renders about 300 glyphs of each of the app's faces and a CFF face at
ten sizes, upright, moved and leaned, against FreeType: 123,643 renderings, every byte the same, and the overlap flag
of 122,670 glyphs the same. `FontGlyphBenchmarks` times a page of glyphs under NativeAOT: Segoe UI opened and 432
glyphs drawn in 1.50 ms against FreeType's 1.89.

Not followed: a monochrome `EBDT` strike at its own size, which FreeType chose over the outline and the app drew as
nothing; the port draws the outline.

## Instructions (2026-12-18)

`Instructions/` runs a TrueType font's own programs (fpgm, prep, cvt and each glyph's) as the OpenType spec
describes them, with a grayscale renderer's backward compatibility mode (x moves kept out), and loads the glyph with
its phantom points. `InstructionHinterTests` compares every glyph of 44 faces (36 of Windows' own, Segoe UI, Arial,
Consolas, Times New Roman, Calibri, the CJK faces and MingLiU-ExtB among them, and the test and Gallery fonts) at 9
to 20 px with FreeType's v40 interpreter as the oracle: 3,249,540 loadings, every point the same.
Tricky fonts are found by family name only; FreeType's list of 31 faces known by their table checksums is not kept.
On Windows `FontRasterizer` uses the instructions at whole-pixel sizes; elsewhere the auto-hinter stays.

## Shaping wired in (2026-12-18)

`FontShaper` shapes each run with `TextShaper` on a `ShapingFont` of the face, and reads line and decoration metrics
from the face, scaled as HarfBuzz scales them; the library maps each font file itself (`MappedFontFile`), so HarfBuzz
is left to the tests' oracle with FreeType. The NativeAOT Gallery on Windows went from 12,704,256 to 12,446,208 B, and
all 24 pages, light and dark, and the whole Text page with its eight scripts and emoji, drew the same pixels as before.
