# D-Bus in C#, in place of libdbus

`src/GpuCs.DesktopBus` is a C# port of a native library gpu-cs links today. On this branch it is a library with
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

**D-Bus.** `src/GpuCs.DesktopBus` is a D-Bus client in C#, referencing nothing of gpu-cs: `DBusMessage`, a
`DBusWriter` and `DBusReader` for the wire format (every basic type, arrays, structs, dictionary entries and
variants, each value on its boundary, either byte order read), and `DBusConnection`, a Unix socket through libc's
`socket`, `connect`, `send`, `recv` and `poll`, the EXTERNAL handshake, Hello, and calls that wait for their
answer while other messages queue. It reads nothing until asked, so the bridge's watcher thread still waits on the
socket and the app thread still does the reading, as with libdbus. .NET's `Socket` was left out for its size.

The AT-SPI bridge and the portal settings reader use it. The bridge's writer and reader kept their calls, so its
2,300 lines of objects changed only where a message was a native handle; `DBusNative.cs`'s 46 imports and the
unmanaged filter callback are gone, and nothing loads `libdbus-1.so.3`.

What DesktopBusTests measured, with libdbus bound by the tests alone (`Ports/LibDBus.cs`):

- 20,000 random messages of all four kinds, with bodies of random types nested four deep, go out as the very
  bytes libdbus marshals for the same message, header fields in its order, and read back as written.
- 200 messages fed in pieces of 1 to 700 bytes are each read whole, in order; a big-endian message is read; a
  value of another type is refused and a container can be left half read.
- The fuzzer, 3 s over 40 mutated messages with every value read: nothing but a refusal, no input over 2 s.
- On the session bus: Hello gives a name, `GetId` and `ListNames` answer, an unknown method comes back as its
  error, `AddMatch` is accepted.
- AccessibilityTests' four, which drive the app from libatspi in Python over the real accessibility bus, pass
  unchanged, so libdbus on the far side reads what the C# writes.
- The suite under JIT passes 1,047 of 1,059 with 12 skipped. Under NativeAOT with the libraries linked in,
  DesktopBusTests, AccessibilityTests, BreakTests, BidiTests and PortHarnessTests pass 29 of 29; the rest was not
  run there.
- Size: libdbus was the OS's and never in the file, so this port adds to it. The published NativeAOT Gallery is
  21,442,200 B, 19,552 B more than before D-Bus (21,422,648 B), and an app no longer needs `libdbus-1.so.3`
  installed for accessibility or the portal's settings.
