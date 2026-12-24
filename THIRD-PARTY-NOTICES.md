# Third-party notices

CushtyUI links or ships these libraries, or has C# made from them or their data. An app built on CushtyUI that
it gives to others should include this notice. Each library's full licence text is in its own source, at the
release named here.

| Library | Release | Used for | Licence |
|---|---|---|---|
| [SDL3](https://github.com/libsdl-org/SDL) | 3.4.20 | Windows and a renderer in CushtyUI's own tests; no app has it | zlib |
| [stb_image](https://github.com/nothings/stb) | SDL_image 3.4.8's copy | The C# JPEG decoder's transform, upsampling and colour arithmetic | MIT or public domain |
| [libwebp](https://chromium.googlesource.com/webm/libwebp) | SDL_image 3.4.8's copy, commit 0b4545ee | The C# WebP decoder's tables, layout and colour arithmetic | BSD 3-Clause |
| [FreeType](https://gitlab.freedesktop.org/freetype/freetype) | 2.14.3 | Font loading, hinting and rasterizing, ported to C# | FreeType License (FTL) |
| [HarfBuzz](https://github.com/harfbuzz/harfbuzz) | 14.1.0 | Text shaping, ported to C#; the C# colour glyph painter follows harfbuzz-raster's | MIT ("Old MIT") |
| [Unicode Character Database](https://www.unicode.org/ucd/) | 17.0.0 | The tables bidi, breaking and shaping read | Unicode License V3, below |

**FreeType asks for credit** in an app's documentation, in this form, with the year of the FreeType release:

> Portions of this software are copyright © <year> The FreeType Project (www.freetype.org). All rights reserved.

On Linux an app also loads, from the system and only when present: fontconfig (font fallback, MIT-style), ICU (word
breaking for Thai, Lao, Khmer and Myanmar, Unicode licence), libdecor (title bars on GNOME, MIT) and the system's
graphics and display libraries. On Windows it uses only Windows' own DLLs.

The Gallery sample includes the [Inter](https://github.com/rsms/inter) typeface (SIL Open Font License 1.1) and
the tests include Noto fonts (SIL Open Font License 1.1); neither is part of the package.

## Unicode License V3

```
UNICODE LICENSE V3

COPYRIGHT AND PERMISSION NOTICE

Copyright © 1991-2026 Unicode, Inc.

NOTICE TO USER: Carefully read the following legal agreement. BY
DOWNLOADING, INSTALLING, COPYING OR OTHERWISE USING DATA FILES, AND/OR
SOFTWARE, YOU UNEQUIVOCALLY ACCEPT, AND AGREE TO BE BOUND BY, ALL OF THE
TERMS AND CONDITIONS OF THIS AGREEMENT. IF YOU DO NOT AGREE, DO NOT
DOWNLOAD, INSTALL, COPY, DISTRIBUTE OR USE THE DATA FILES OR SOFTWARE.

Permission is hereby granted, free of charge, to any person obtaining a
copy of data files and any associated documentation (the "Data Files") or
software and any associated documentation (the "Software") to deal in the
Data Files or Software without restriction, including without limitation
the rights to use, copy, modify, merge, publish, distribute, and/or sell
copies of the Data Files or Software, and to permit persons to whom the
Data Files or Software are furnished to do so, provided that either (a)
this copyright and permission notice appear with all copies of the Data
Files or Software, or (b) this copyright and permission notice appear in
associated Documentation.

THE DATA FILES AND SOFTWARE ARE PROVIDED "AS IS", WITHOUT WARRANTY OF ANY
KIND, EXPRESS OR IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF
MERCHANTABILITY, FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT OF
THIRD PARTY RIGHTS.

IN NO EVENT SHALL THE COPYRIGHT HOLDER OR HOLDERS INCLUDED IN THIS NOTICE
BE LIABLE FOR ANY CLAIM, OR ANY SPECIAL INDIRECT OR CONSEQUENTIAL DAMAGES,
OR ANY DAMAGES WHATSOEVER RESULTING FROM LOSS OF USE, DATA OR PROFITS,
WHETHER IN AN ACTION OF CONTRACT, NEGLIGENCE OR OTHER TORTIOUS ACTION,
ARISING OUT OF OR IN CONNECTION WITH THE USE OR PERFORMANCE OF THE DATA
FILES OR SOFTWARE.

Except as contained in this notice, the name of a copyright holder shall
not be used in advertising or otherwise to promote the sale, use or other
dealings in these Data Files or Software without prior written
authorization of the copyright holder.
```
