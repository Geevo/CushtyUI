# Architecture

How gpu-cs is put together. [reference.md](reference.md) is the API; this is what runs underneath it.

## Projects

| Project | What it is |
|---|---|
| `GpuCs.Core` | The engine, with no dependencies: geometry, springs, the scene, the compositor and its command queue, the text interfaces and layout |
| `GpuCs.Primitives` | The element API, the element tree and its reconciliation, flex and grid layout, input, focus, semantics, and the app base classes |
| `GpuCs.Components` | The themed controls (buttons, fields, tables, trees, menus, rich text, ...), built only on the primitives' public calls |
| `GpuCs.Platform` | What's asked of the system and the GPU: windows and input (our own on user32, Wayland, X11 and AppKit, or SDL3's), the renderers, and the system's fonts |
| `GpuCs.Text.Fonts` | Fonts read, hinted and rasterized, and text shaped |
| `GpuCs.Text.Unicode` | Bidi, line and word breaking and the character tables |
| `GpuCs.Imaging.Codecs` | The image decoders |
| `GpuCs.DesktopBus` | A D-Bus client, for Linux's screen readers and desktop services |
| `GpuCs.Web`, `.BrowserWasm`, `.NetWasm` | What runs an app in a browser, and the two ways to compile one for it |
| `GpuCs.Hosting` | What runs an app: `DesktopHost` in windows, `HeadlessHost` in none, the render thread, and the screen-reader bridges |
| `GpuCs.Analyzers` | The Roslyn analyzers every app builds with |

An app can be written on the primitives alone (`UiApp`) or with the components (`App`); NativeAOT leaves out
what an app doesn't use. The app API exposes no SDL or OS types.

## Two threads

```
app thread                                    render thread
----------                                    -------------
wait for an event (blocks when idle)          wait for work when nothing animates  <- idle draws 0 frames
event -> command -> Render() -> tree diff     drain the compositor's commands
changes -> compositor commands                step the springs, build the scene
Commit() ---- single-producer ring ---------> one instanced draw, present
hit test <--- snapshot of what is on screen -- publish the snapshot
```

- **The app owns targets; the render thread owns what is shown.** A change of target is one command, and the app
  isn't called again while a spring runs towards it. Scrolling, rubber-banding and culling also run on the render
  thread.
- **Commands carry the clock time.** A late command never rewinds what has already been shown.
- **Hit testing uses what is on screen.** The render thread publishes the presented geometry through a sequence
  lock, so a click lands on a moving element where it is drawn, and publishing never waits for the app.
- **A frame never shows half an update.** Each update ends with `Commit()`, and the render thread presents only on
  a commit point. If the ring fills, the app thread waits; commands are never dropped.

## Motion

- `SpringSpec(duration, bounce)` takes the parameters designers use: ω = 2π / duration, ζ = 1 − bounce.
- A spring is evaluated in closed form from absolute time, never stepped per frame, so motion is the same at 30 Hz,
  240 Hz or a variable refresh rate. A retarget starts from the exact position and velocity at that moment.
- A value settles when it is within 0.05 logical px (geometry) or 0.001 (colour and opacity) and snaps to its
  target.
- Tests run on a manual clock. Reduced motion turns animations into snaps.

## Element tree and layout

- `Render()` describes the whole window each time. The tree matches the new description to the old by the line
  that made each element (plus an `id` in loops), keeps what is unchanged, and sends the compositor only what
  changed.
- Layout is flex and grid, incremental: only boxes whose size or content changed are measured again.
- Lists are virtual: a list of 100,000 rows makes nodes only for the rows on screen.
- Every element has a role, a name and states (the semantic tree). The screen-reader bridges (UI Automation on
  Windows, AT-SPI on Linux), the headless script and `check` all read the same tree.

## Text

- `GpuCs.Text.Fonts` shapes and rasterizes, and glyphs live in an atlas on the GPU (a second one holds colour emoji).
- Text runs through bidi, line breaking by the Unicode rules, font fallback and grapheme-aware editing. Thai, Lao,
  Khmer and Myanmar break by words.
- Shaped text is cached, and a paragraph that hasn't changed isn't shaped again.

## In place of native libraries

Fonts, shaping, bidi and breaking, image decoding and D-Bus are C#, where an app would otherwise load FreeType,
HarfBuzz, SheenBidi, libunibreak, SDL_image and libdbus. The tests alone still load those libraries, to check the C#
against them (`tests/GpuCs.Tests/Ports`):

- **Compared:** each part's output is checked against its library's over the same input, and against the conformance
  data the standard publishes where there is some (`tests/corpus/fetch.sh` gets it).
- **Fuzzed:** whatever reads bytes from outside is given damaged ones. It may refuse them, but not crash, hang or
  allocate without limit.
- **Bounds checked:** the font and image readers use no pointers, and a test keeps out the calls that skip the checks.

## Rendering

- The scene is an array of 128-byte quads, uploaded once a frame and drawn as one instanced draw. The pixel shader
  draws rounded boxes from a signed distance field: per-corner radii, borders, clipping, gradients, shadows and
  glyphs, anti-aliased to a physical pixel.
- The renderers sit behind one interface (`IRenderer`):

| Renderer | Where |
|---|---|
| D3D11, our own | The Windows default |
| Vulkan, our own | The Linux default; on Windows chosen with `GPUCS_RENDERER=vulkan` |
| OpenGL ES, our own | Linux, where it reaches a GPU and Vulkan doesn't |
| Metal, our own | The macOS default |
| WebGPU, or WebGL 2 without it | Browsers |
| `SDL_GPU` | `GPUCS_RENDERER=sdl`, and the fallback in SDL's windows where the default can't start |

- Shaders are compiled ahead of time and embedded; nothing is compiled at run time.
- A lost GPU device is recreated and the window drawn again.

## Frame pacing

A frame queued behind others reaches the screen late, however fast it was drawn. On Wayland the render thread
reads when each frame was actually shown (the presentation-time protocol) and starts the next one so that it makes
the coming refresh, not one two refreshes away.

## Allocation

Geometry, colours, commands, quads and springs are value types; classes are kept for things with identity. Steady
frames allocate nothing, and tests assert it: 0 bytes over hundreds of frames of animation, scrolling and typing.
Those checks count only in the NativeAOT test build, as the JIT can allocate on its own schedule.
