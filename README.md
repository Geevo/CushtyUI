# CushtyUI

![CushtyUI: C# apps, drawn on the GPU](brand/banner.png)

[![NuGet](https://img.shields.io/nuget/v/CushtyUI)](https://www.nuget.org/packages/CushtyUI)
[![Build](https://img.shields.io/github/actions/workflow/status/Geevo/CushtyUI/ci.yml?branch=master&label=build)](https://github.com/Geevo/CushtyUI/actions/workflows/ci.yml)
[![Licence: MIT](https://img.shields.io/github/license/Geevo/CushtyUI)](LICENSE)

A cross-platform UI framework for C# and .NET, for high performance desktop apps. Everything is drawn on the GPU, and
animation stays smooth at high refresh rates, even while your page is busy.

- **Declarative, in plain C#.** No XAML, no bindings, no reflection: a page describes its window from your state.
- **Smooth at 240 Hz.** Animation, and a scroll in motion, run on a thread of their own, so a page that takes 40 ms to
  make doesn't hold them up. Measured on Windows.
- **One small executable.** Built for NativeAOT, for Windows, Linux or macOS, with little memory and frames that
  allocate nothing.
- **It moves by itself.** What changes place or size springs there, and what comes in or goes fades. You write where
  things are, not how they get there. One more call and a card grows into the page it opens.
- **Batteries included.** Buttons, fields, lists, tables, menus, dialogs, charts, rich-text and code editors, glass and
  blur, light and dark themes, tray icons and screen reader support, all in one package.
- **It runs in a browser too,** as WebAssembly, from the same C# ([how](docs/reference.md#in-a-browser)). Early, and
  built from this repository for now.

## What a page looks like

`Render()` describes the window from your state, a container's
children nest in its `using` block, and a `[Command]` method changes state, after which the window renders again.
Read each `using` as a [scoped body](docs/why-using.md): what's in the braces is in the container.

```csharp
public sealed partial class NotesApp : App
{
    private readonly List<(int Id, string Text)> _notes = [(1, "Buy milk")];
    private int _nextId = 2;

    protected override void Render()
    {
        using (Content("Notes").Pad(24).Gap(12))    // what the window shows, and its title
        {
            Text("Notes").Title().Bold();
            Text($"{_notes.Count} to do").Muted();
            using (Column().Grow().Gap(8).ScrollY())     // the list scrolls; the button under it stays in view
            {
                foreach ((int id, string text) in _notes)
                {
                    using (Row(id: id).PadX(12).PadY(8).Gap(8).Fill(Colors.Surface).Radius(8))
                    {
                        Text(text).Grow().Wrap();
                        Button("Remove", RemoveCommand(id), ButtonKind.Link, label: $"Remove {text}");
                    }
                }
            }

            Button("Add note", AddCommand, ButtonKind.Primary);
        }
    }

    [Command]
    private void Add()
    {
        _notes.Add((_nextId, $"Note {_nextId}"));
        _nextId++;
    }

    [Command]
    private void Remove(int id) => _notes.RemoveAll(note => note.Id == id);
}
```

```csharp
// Program.cs
return DesktopHost.Run(new NotesApp(), new WindowOptions { Title = "Notes", Width = 900, Height = 600 });
```

`Text($"{_notes.Count} to do")` allocates nothing, as no render does. Light and dark themes, keyboard focus,
screen readers and hot reload come with it.

A web page is an element too. `WebView(_web).Grow()` shows one with the browser engine the system has, so your app
ships none, and menus, dialogs, shadows and fades draw over it on Windows, macOS and Linux as over anything else
([how](docs/reference.md#web-pages)).

So is a 3D view or a shader of your own: `GpuSurface` draws your Direct3D 11, Vulkan, Metal or OpenGL inside a page, on
the device the app already uses ([how](docs/gpu-surfaces.md)).

Change the font while the app runs, or put the blurred desktop behind a toolbar:

```csharp
Theme = Theme with { Fonts = new UiFontFiles { Regular = "Georgia" } };    // installed, or a file you ship
var window = new WindowOptions { Title = "Notes", DesktopBlur = true };    // shows wherever nothing is filled
```

`Fallbacks = ["Noto Sans SC", "Noto Sans JP"]` in the same place says which fonts to try, in order, for characters your
font lacks.

The blur is for Windows 11 and Wayland desktops that offer it, KDE Plasma for one. Elsewhere the window stays solid.

## Try it

You need the .NET 10 or 11 SDK. An app can target `net10.0` or `net11.0`.

```bash
dotnet new install CushtyUI.Templates
dotnet new cushtyui -n Notes
cd Notes
dotnet run
```

In a project you have, `dotnet add package CushtyUI`. [The quick start](docs/quick-start.md) is a whole app on one page.

To publish your app as one executable, which needs the C++ build tools NativeAOT
[asks for](https://learn.microsoft.com/dotnet/core/deploying/native-aot/#prerequisites), name the system it's for
(`win-x64`, `linux-x64`, `osx-arm64`):

```bash
dotnet publish -r win-x64
```

A published app leaves out the developer tools (`--headless`, `--live` and the Ctrl+Shift+I inspector), which
`dotnet run` and `dotnet build` have. To debug the published app itself, keep them with
`dotnet publish -r win-x64 -p:CushtyDevTools=true`.

To run the Gallery, the sample app with every control:

```bash
git clone https://github.com/Geevo/CushtyUI
cd CushtyUI
dotnet run --project samples/Gallery
```

[samples/TvLauncher](samples/TvLauncher/README.md) is a home screen for an Android TV or Google TV, and runs in a
window on a PC too.

## Built with it

Pages from [the Gallery](samples/Gallery), the sample app that shows every control:

| | |
|---|---|
| ![Inbox](tests/CushtyUI.Tests/Goldens/page-inbox-dark@1x.png) | ![Rich editor](tests/CushtyUI.Tests/Goldens/page-rich-light@1x.png) |
| ![Stocks](tests/CushtyUI.Tests/Goldens/page-stocks-dark@1x.png) | ![Board](tests/CushtyUI.Tests/Goldens/page-board-light@1x.png) |

## Your app films itself

The app that ships is the app in the video. Write what a person would do, and CushtyUI records it: the pointer
travels, the camera moves in, and no frame is dropped. This films the notes app above:

```text
size 640 360
scale 2
record demo.mp4
advance 0.5
click "Add note"
click "Add note"
zoom "Remove Buy milk"
click "Remove Buy milk"
zoom out
advance 1
record stop
```

```bash
dotnet run -- --headless demo.txt
```

That is five seconds of 1280×720 video. Run it again after a redesign and the video is up to date. There is no screen to
capture and no editor to open, and an agent can write the script. `record demo.mp4 sound=music.wav` puts a track under
it. An .mp4 needs [ffmpeg](https://ffmpeg.org) installed.
[More on recording](docs/reference.md#recording-a-video).

## Made for people and for AI agents

- **It reads top to bottom.** What an element is goes in the call, how it looks chains after it, and nesting
  follows the window.
- **Mistakes show as you type.** Analyzers catch a string built every frame, a hard-coded colour, a row
  in a loop with no id or a button with no name, and say how to fix each one.
- **Every app you're building runs without a window.** `--headless -c "check; sweep; shot page.png"` finds problems with their
  file and line (text cut off, poor contrast, unnamed controls), checks each size and theme, and takes
  screenshots. An agent can see, drive and check its own work. [The quick start](docs/quick-start.md) is a whole app
  and the API on one page, and [AGENTS.md](AGENTS.md) is the working loop.
- **Accessible from the start.** Screen readers get the tree through UI Automation on Windows, AT-SPI on Linux and
  NSAccessibility on macOS.

## The numbers

Measured on the app a new project starts with: a text field, a button and a list.
Published with NativeAOT, on Windows 11 with an RTX 5080 and a 240 Hz screen:

| | |
|---|---|
| Executable | 5.5 MB, one file, nothing to install |
| Memory (working set) | 52 MB at start, 54 MB after typing and adding to the list |
| First frame | about 210 ms after launch |
| Frame CPU time | 0.1 ms typical, 0.2 ms at the 99th percentile |
| Allocations | 0 bytes in a steady frame |
| Key press to its frame presented | 0.2 ms typical, 4 ms at the 99th percentile |

An app grows with what it uses: the Gallery, with 25 pages, a 100,000-message inbox, a rich-text editor and live
charts, is 9.8 MB.

That's one machine, and yours will differ. Publish an app with `-p:CushtyDevTools=true` and its `--live` scripts
measure the same things on yours.

## C# all the way down

The layout, text layout, compositor, animation springs, accessibility bridges, renderers and windows are C#, and so
is everything that reads a font or an image and shapes text. An app ships no native library: what
it loads is the system's own.

| Platform | Status |
|---|---|
| Windows | D3D11, in our own windows |
| Linux | Vulkan, or OpenGL ES where only that has a GPU, in our own Wayland or X11 windows |
| macOS | Metal, in our own windows; run in CI, and on their own Macs by people using it |
| Android TV | Vulkan, full screen, with a remote; early, tried on one 64-bit TV box, no typing in text fields yet |
| Browsers | WebAssembly, drawn with WebGPU or WebGL 2; early, tried in Chromium only; built from this repository, not in the NuGet package yet |

Tested on NVIDIA and Intel GPUs, and run on AMD by people using it.

## More

- [docs/reference.md](docs/reference.md): the whole API, controls, text, layout, the scripts and analyzers
- [docs/quick-start.md](docs/quick-start.md): one page for an AI agent writing an app
- [AGENTS.md](AGENTS.md): working on CushtyUI, and the check loop for a page
- [docs/why-using.md](docs/why-using.md): why we landed on `using` for containers
- [docs/architecture.md](docs/architecture.md): how it's built
- [CONTRIBUTING.md](CONTRIBUTING.md): reporting bugs and changing the code

The API may change before 1.0. macOS needs you most: we have no Mac of our own, so a Mac owner's bug reports and fixes
are very welcome ([CONTRIBUTING.md](CONTRIBUTING.md)).

[MIT licensed](LICENSE), but for the spelling dictionary reader's two files, made from Hunspell and under its MPL 1.1.
[THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md) lists the libraries it builds on, and goes with an app you ship.
