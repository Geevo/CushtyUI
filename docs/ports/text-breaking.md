# Bidi and line and word breaking in C#, in place of SheenBidi and libunibreak

`src/GpuCs.Text.Unicode` is a C# port of a native library gpu-cs links today. On this branch it is a library with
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

### Bidi and breaking (done 2026-11-27)

Done: bidi, line and word breaking, and the script and general category tables. D-Bus, done with them, is
on its own branch.

**Bidi.** `src/GpuCs.Text.Unicode` is the first port's project, referencing nothing of gpu-cs. `BidiResolver` is
UAX #9 up to a paragraph's embedding levels (P2, P3, X1 to X10, W1 to W7, N0 to N2, I1, I2, and L1 as
`ResetLineEnds`), written from the standard, not translated from SheenBidi. Its Bidi_Class and bracket tables are
`UnicodeTables.Bidi.g.cs`, written by `eng/unicode-tables.py` from the Unicode Character Database 17.0.0 and checked
in (111 KB of source; 184 different blocks of 128 code points, the size that makes it smallest).
`tests/corpus/fetch.sh` fetches the database by pin and checksum into `tests/corpus/data`, ignored by git; a test
that needs it is skipped where it isn't.

`HarfBuzzShaper` asks the resolver for its levels now. SheenBidi's bindings, its resolver entries and its link
items are gone from the product, and `FontLibrary.SupportsBidi` with them: right-to-left text no longer depends on
what is installed. `GpuCsNative.Present` says whether an app is on gpu-cs's own native build, which the tests'
fonts check in its place. SheenBidi is still built and still in `libgpucs-native.so`, for the tests to compare
with; the tests project links it for its NativeAOT build.

What BidiTests measured:

- Bidi_Class of all 1,114,112 code points is SheenBidi's.
- `BidiTest.txt` passes: 490,845 sequences of classes, each in the directions it lists, levels and visual order.
- `BidiCharacterTest.txt` passes: 91,707 lines, paragraph level, levels and visual order.
- Levels are SheenBidi's, paragraph by paragraph as the shaper asks, over the character test's texts and 200,000
  random ones of 1 to 48 characters from 55 chosen ones, but for 448 of the random texts, all of one kind: where
  SheenBidi leaves the standard. Rule X10 takes the level after an isolating run sequence as the paragraph's when
  the sequence ends in an isolate initiator with no matching pop. SheenBidi does for a sequence of one level run,
  but for one joined from several by an earlier isolate it takes the level of the character after: in
  `FSI SPACE PDI Z RLM RLI Z` it gives the RLI level 1 and the standard gives 0. The port follows the standard. The
  test cuts a disagreeing text down to its shortest form and passes over this kind only.
- A warm resolver allocates 0 B over 1,000 paragraphs, under JIT and NativeAOT.
- The fuzzer ran it for 2 s on mutated text and on 400 nested isolates, embeddings and brackets with no exception
  and no input over 2 s.
- Speed, under JIT, a 205 code point paragraph of Hebrew, Latin, digits and brackets: 3.7 us in the port, 2.5 us
  in SheenBidi as gpu-cs called it (an algorithm and a paragraph object made and freed each time). Not yet tuned,
  and the speed not yet measured under NativeAOT.
- The suite under JIT passes 1,033 of 1,046 with 13 skipped. Under NativeAOT with the libraries linked in,
  BidiTests, PortHarnessTests, InternationalTextTests and FreeTypeSmokeTests pass 34 of 34; the rest of the suite
  was not run there.

Two bugs the comparison found in the port on the way, neither caught by reading: level runs were read from the
levels I1 and I2 had already raised, so a character could be raised twice (104,580 of 1,898,118 comparisons
differed), fixed by keeping the explicit levels apart; and the conformance test's own buffer was too short.

**Line and word breaking.** `LineBreaker` is UAX #14, rules LB1 to LB31 as Unicode 17.0.0 has them, untailored,
and `WordBreaker` is UAX #29's word boundaries, WB1 to WB999; both written from the standards, in the same
project. Each gathers a character and the marks that follow it into a unit (LB9 and LB10, WB4) and decides each
boundary by the first rule that says, keeping what a rule looks back for (the character before a run of spaces,
where a number stands, the count of regional indicators) as it goes, so a text is read once. Their tables are
`UnicodeTables.LineBreak.g.cs` and `UnicodeTables.WordBreak.g.cs`, a byte a code point: the class with rule LB1
already applied and quotation marks split by Pi and Pf, a bit for East Asian width and a bit for a pictograph
(212 and 225 different blocks of 128). The enums are written by the script too, from Unicode's own names.

`HarfBuzzShaper.LineBreaks` and `UnicodeWordBreaker` ask them now; ICU's dictionaries still overlay Thai, Lao,
Khmer, Myanmar, Chinese and Japanese as before. libunibreak's bindings, resolver entries and link items are gone
from apps, and `HarfBuzzShaper.SupportsLineBreaking` with them. It is still built, for the tests to compare with.

What BreakTests measured:

- `LineBreakTest.txt` passes, all 19,338 lines, and `WordBreakTest.txt`, all 1,944.
- libunibreak 6.1 is not a strict oracle for lines: its rules and data are Unicode 15.0's. Over 100,000 random
  texts of 59 chosen characters the two differ in 747 shortest forms, the 150 commonest each a rule that has
  changed since: quotation marks (LB15a, LB15b, LB19a), prefixes, postfixes and the solidus round brackets and
  digits (LB25, which no longer holds `$(` or `)%` together without a digit), a hyphen at a word's start (LB20a),
  a tab or soft hyphen after Hebrew (LB21a), Devanagari's virama (LB28a). So the test compares only texts
  without those 20 characters, byte for byte with surrogate pairs: they agree but for two kinds it passes over.
  A space, a full stop or comma and a digit, which LB15c (Unicode 16) breaks before; and a flag after earlier
  regional indicators and a space or line end, where libunibreak carries its count across and splits the flag
  (it allows a break inside the second flag of two on consecutive lines).
- Words agree with libunibreak over 100,000 random texts of all 59 characters but for two kinds where it leaves
  the standard and `WordBreakTest.txt`: it breaks after a zero width joiner that WB4 passes over (`1 ZWJ b`),
  and after an apostrophe between Hebrew letters (WB7 with WB7a).
- libunibreak says "undecided" after a text's last character; the breaker says a mandatory break (LB3). gpu-cs's
  layout asks only whether a break is allowed, so nothing changes there.
- Warm breakers allocate 0 B over 1,000 paragraphs, and the fuzzer finds no exception or slow input in 2 s,
  8,000 spaces round a quotation mark included.
- The suite under JIT passes 1,040 of 1,052 with 12 skipped: no test or golden moved with the newer rules.
  Under NativeAOT with the libraries linked in, BreakTests, BidiTests, PortHarnessTests, InternationalTextTests,
  WordBoundaryTests and FreeTypeSmokeTests pass 46 of 46, the 0 B checks among them; the rest was not run there.
- Size: the published NativeAOT Gallery is 21,422,648 B with bidi and both breakers in C# and neither library
  linked, against 21,422,488 B before the ports: 160 B more. The tables take about what the two libraries did.
- One wrong reading found by the conformance file: `LineBreak.txt`'s header says unassigned code points of some
  blocks default to ID, and the file and `LineBreakTest.txt` take the unlisted ones as XX (U+1F8FF). 71 of 19,338
  lines failed until the file was taken as it stands.

What changes for an app: line breaks follow Unicode 17.0.0 where libunibreak followed 15.0. The visible ones are
in the list above; `$(` and `)%` may now break, a line no longer breaks before a closing quotation mark after a
space at a text's end, or after a hyphen that starts a word.

**Script and general category.** `UnicodeCharacter.Script` gives a code point's script as its ISO 15924 tag, as
OpenType and HarfBuzz write one, and `UnicodeCharacter.Category` its General_Category as .NET's `UnicodeCategory`,
both from `UnicodeTables.Script.g.cs` (165 and 162 different blocks of 256). The shaper's run splitter asks them
where it called `hb_unicode_script` and `hb_unicode_general_category`; those imports are gone, and with them the
two caches each shaper kept for them, 60 KB a shaper. PortHarnessTests finds the script and the category of all
1,114,112 code points to be HarfBuzz's, with nothing set aside, both being Unicode 17.0.0. The suite passes 1,048
of 1,060 with 12 skipped under JIT, and the port and text classes 48 of 48 under NativeAOT.

This part costs size for now: HarfBuzz keeps its own copy of the same data for shaping, so until phase 4 takes
HarfBuzz out the tables are in the file twice. The published NativeAOT Gallery went from 21,442,200 B to
21,532,312 B, 90,112 B more.

**The phase as a whole.** SheenBidi and libunibreak are out of every app, libdbus is no longer loaded, and
right-to-left text, line breaking and accessibility no longer depend on a library being found. The published
NativeAOT Gallery is 21,532,312 B against 21,422,488 B before the phase, 109,824 B more: 160 B for bidi and
breaking in place of two linked libraries, 19,552 B for D-Bus in place of one the OS supplied, 90,112 B for the
tables HarfBuzz still duplicates. The by-component table in `native/README.md` was not measured again.

Left open: the speed of the breakers against libunibreak is not measured, nor a tailoring looked at (the rules are
Unicode's defaults, as libunibreak's were with no language given); the D-Bus connection writes with a blocking
`send`, so a bus that stopped reading would hold the app thread, where libdbus queued (a bus daemon doesn't, and it
is not tested); the full suite has not been run under NativeAOT since the phase began; and SheenBidi and
libunibreak are still built by `native/scripts/text.sh` for the tests to compare with, until a recorded corpus
takes their place (rule 6).
