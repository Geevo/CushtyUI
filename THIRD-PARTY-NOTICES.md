# Third-party notices

gpu-cs links these libraries into an app's executable, or ships them next to it. An app built on gpu-cs that
it gives to others should include this notice. Each library's full licence text is in its own source, at the
release `native/pins.sh` names.

| Library | Used for | Licence |
|---|---|---|
| [SDL3](https://github.com/libsdl-org/SDL) | Windows, input, the `SDL_GPU` renderer | zlib |
| [SDL_image](https://github.com/libsdl-org/SDL_image) | Decoding images | zlib |
| — stb_image (in SDL_image) | JPEG, PNG, GIF, BMP, TGA | MIT or public domain |
| — libwebp (in SDL_image) | WebP | BSD 3-Clause |
| — nanosvg (in SDL_image) | SVG | zlib |
| [FreeType](https://gitlab.freedesktop.org/freetype/freetype) | Font loading and rasterizing | FreeType License (FTL) |
| [HarfBuzz](https://github.com/harfbuzz/harfbuzz) | Text shaping, colour emoji painting | MIT ("Old MIT") |
| [SheenBidi](https://github.com/Tehreer/SheenBidi) | Bidirectional text (UAX #9) | Apache 2.0 |
| [libunibreak](https://github.com/adah1972/libunibreak) | Line breaking (UAX #14) | zlib |
| [zlib](https://github.com/madler/zlib) | Compression for PNG | zlib |
| [libpng](https://github.com/pnggroup/libpng) | PNG for colour emoji fonts | libpng (PNG Reference Library License v2) |

**FreeType asks for credit** in an app's documentation, in this form, with the year of the FreeType release:

> Portions of this software are copyright © <year> The FreeType Project (www.freetype.org). All rights reserved.

On Linux an app also loads, from the system and only when present: fontconfig (font fallback, MIT-style), ICU (word
breaking for Thai, Lao, Khmer and Myanmar, Unicode licence), libdecor (title bars on GNOME, MIT) and the system's
graphics and display libraries. On Windows it uses only Windows' own DLLs.

The Gallery sample includes the [Inter](https://github.com/rsms/inter) typeface (SIL Open Font License 1.1) and
the tests include Noto fonts (SIL Open Font License 1.1); neither is part of the package.
