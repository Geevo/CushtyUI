# Working on CushtyUI, and building apps with it

Notes for a coding agent (and anyone new). docs/reference.md is the reference; this is what to do and in what order.
Each command here exists in the tree; if one doesn't work, that's a bug to report or fix.

## A new app

docs/quick-start.md has a whole app in three files (csproj, Program.cs, a page) and a one-screen list of the layout calls,
controls and theme colours. Start from it rather than from the reference or a sample.

## You can't see the window, so ask the app

Every app built on `DesktopHost` runs headless from a script when it's made by `dotnet run` or `dotnet build`, a release
build too. `dotnet publish` leaves these tools out (`--headless`, `--live`, the inspector): to drive or measure a
published build, publish it with `-p:CushtyDevTools=true`.

```bash
dotnet run --project samples/Gallery -- --headless -c "size 1000 640; check; shot /tmp/page.png"
```

Better, ask a session that stays open and takes up each edit as it's saved:

```bash
dotnet run --project samples/Gallery -- --ask 'click "Inbox" tab; check'
```

The first ask builds and starts it (25 s for the Gallery from nothing, about 5 s after that), later ones answer in about
1 s, or 0.2 s when the built app is asked directly (`samples/Gallery/bin/Debug/net10.0/Gallery --ask 'check'`). After an
edit the answer says what changed on the page, where a picture of it is and which problems it brought; one that
doesn't compile answers with the error. `--ask 'restart'` starts its data afresh, `--ask 'quit'` ends it.

When it works, keep it as a test: `--ask 'save tests/invite.txt'` writes the clicks, keys and `expect` lines the session
ran since the app started, once they have worked from a fresh start. `dotnet run -- --headless tests/invite.txt` runs it
again and exits with 1 when it fails. A test is only as good as its `expect` lines, and it holds what was typed, so
type no real password.

`dotnet build -v:q -nologo` prints the errors and little else. The same by hand, the app reading commands appended to a
file (each echoed in the log with `ok` or `error:` after it, about 0.1 s a command, `quit` ends it):

```bash
: > cmds.txt; tail -f cmds.txt | timeout 1800 dotnet run --project samples/Gallery --no-build -- --headless > out.log &
```

then `echo 'click "Inbox" tab' >> cmds.txt` and read `out.log`. The page's code is what was built: `quit` the
session, rebuild and start it again after an edit (a build while it runs fails with MSB3021, the exe locked), or run the session under `dotnet watch --project samples/Gallery --non-interactive
run -- --headless` in place of `dotnet run`, and an edit to a page is patched in (hot reload) and taken up before the
next command (`note: the code was patched`), which waits for it, so it can be sent as soon as the file is saved. `error: the window is
older than Team.cs` means the edit isn't in, most often because it doesn't compile: `dotnet watch` prints why in the
same log. Under the note are the elements the edit changed (`Button "Cancel" fill #1C1F27 → #D9375C`), came or went,
each with its line, and the path of a picture of that part: read those before a `shot`. An edit it can't patch restarts the app (about 7 s), back at its size, theme and tabs; what was typed, scrolled
or opened has to be done again.

The loop for a page you wrote:

1. `check`: unnamed controls, text past its box or under a control, words cut in two, content cut off, targets under
   24 px, contrast under 4.5:1, rows with no id and more, one line a problem with `file:line` and a fix in the
   framework's calls.
2. `sweep`: `check` at the window's smallest size, each side of each breakpoint (`Below`, `ByWidth`,
   a container's `panel.Below`) and its own size, light and dark, then at scales 1.5 and 2 (`scale 2` alone
   moves the window to such a screen), with the system's text 1.5 times as large (`textscale 1.5`) and in the
   pseudo languages, where it finds words from no key too. A layout breaks most often at a breakpoint
   itself. A state the page reaches by input (an error shown, a dialog open) is checked by getting there first:
   `click "Invite"; sweep`.
3. `shot page.png`, or `shot part.png "Order" group` for one element scrolled into view, then look at the
   picture. `check` passes pages that look wrong: a tile alone on a line, two labels touching.
4. `tree "name" depth=2` and `find "name"` say where an element is, how big, and the line that made it.
   `tree` gives a file only where it changes (`· :240` is the file above), counts a control's own parts
   (`+3 parts`; `tree parts` lists them), folds a loop's rows past three (`… 8 more from :303: 'names'`) and
   says what's in a row it cut off at `depth=` (`> "Buy milk" "Remove"`). A name that matches nothing lists the nearest names; `dump` lists all, three or more hidden siblings (rows scrolled off) as one line, and `dump all` everything.
   `tree :88` (or `tree Team.cs:88`) is the tree of what that line of your page made, named or not.
   `actions "name"` says what an element does when used, each click, key, right click and drop with the command it
   runs and its file and line, then the keys bound by what it's in (`Escape inside → EditDialog.Close`). A name or
   value past 200 characters is cut, with its length; `full` at the end of `find`, `actions` or `dump` shows it whole.
5. `alloc <command>` after one warm-up run: what a frame allocates. Steady frames allocate nothing.
6. `film sheet.png 0.3 "name"` after `click ... nosettle` (or `key`): every frame of an animation in one picture.
   To film the app for people to watch, see "Filming an app" below.
7. `gpu`: how many layers and passes this page draws (no renderer measures the GPU's time yet).

8. On a real desktop, `--live "<script>"` drives the real window at real speed through the same input
   path as a person, and `quit` prints frame times, input to present, what the app's thread allocated
   and the slowest command and Render, named, since `measure`: `Gallery --live 'click "Inbox" tab; wait 1; wheel "Inbox" list 3; measure; wheel "Inbox" list 10; quit'`.
   `--live help` lists its commands. The benchmarks in docs/reference.md are such scripts.

`help` in the script lists the commands on one screen, `help click` says all that one takes and `help all` everything. From C#, `HeadlessHost` does the same (`host.Check()`,
`host.Click("Save", Role.Button)`, `host.Capture()`).

## Benchmarking

Turn motion off first, `Motion = MotionMode.Off` in the app's constructor, and say so beside the numbers. By default a
change of place, size or colour glides for about 0.4 s, and the window draws at every refresh of the screen until it
is done: a page whose data changes many times a second never rests, and what gets timed is the gliding, not the work.
It's also the only fair way to compare with something that doesn't animate. Leave motion on to measure how an app runs
as shipped. Time the NativeAOT app, published with `-p:CushtyDevTools=true` so `--live` is in it,
not a debug build. Take its size from one published without.

## Filming an app

A video of an app is a script it runs, kept in a file so it can be made again after a change:

```text
size 640 360
scale 2
record demo.mp4
advance 0.5
click "Add note"
zoom "Remove Buy milk"
click "Remove Buy milk"
zoom out
advance 1
record stop
```

`dotnet run -- --headless demo.txt` films it (an .mp4 needs ffmpeg on the PATH). Then look at it, as
a picture of two frames a second, up to 10 s of it:
`ffmpeg -v error -y -i demo.mp4 -vf "fps=2,scale=426:-1,tile=4x5" -frames:v 1 sheet.png`.

- Pick a `size` the page fills and enlarge it with `scale 2`: 640 by 360 makes a 1280×720 video, 960 by 540 a
  1920×1080 one. A small page in a large window films as empty space.
- `zoom "name"` goes as close as shows all of what it names, twice its size at most, so name what the viewer should
  look at: a row or a card, not the page. `zoom "name" 1.5` says how close.
- `record demo.mp4 sound=music.wav` lays a track under it, faded out at the end.
- Show one thing the app really does, from start to end, with data worth looking at: what comes before `record`
  isn't filmed, so add it there. Give a result a moment (`advance 1`) before the next step.
- `type "Shipped it" over=1.2` writes letter by letter, `move "Save" over=0.5` points without pressing, and `blur=4`
  after the file's name blurs what moves, at four times the wait: leave it for the last take.
- What the app times must be on its own clock, which the film runs: `Now`, `At(time, command)`, and a wait given it,
  `await Task.Delay(TimeSpan.FromSeconds(5), Context.Clock)`. A plain `Task.Delay` runs on real time and comes in at the
  wrong moment.

docs/reference.md has the rest, under Recording a video.

## The compiler finds the rest

The analyzers (CUSHTY001 to 023, in docs/reference.md) run in every app's build. Fix what they report rather than
silencing them: a `$""` string each render, a literal colour, `Width(1).Grow()`, an element in a
loop with no id, an icon button with no name, a lambda capturing a local in a render, a container with no `using`,
page state named as a call (`Table`), a container kept as an `Element`, a command taking a `UiContext`, async work
begun in a constructor, a wait on a task (`.Result`, `.Wait()`). A `using` round a leaf (a `Box`, a `Text`) doesn't compile: only a
`Container` (`Row()`, `Column()`, `Card()`, `Within(...)`) goes in one. An app needs no native library, so
leave `CushtyPlatform=sdl` and `any` (CUSHTY100) to CushtyUI's own tests.

## Writing pages

- `Render()` describes the window from state, in bare calls on the page: `Row()`, `Text(...)`, `Button(...)`,
  `Colors.Surface`, with no `ui.` in front. A click runs a command: a method marked `[Command]` on a
  `partial` page makes `SaveCommand`, `RemoveCommand(id)` for one taking a value, or `MoveCommand(card, -1)` for
  two. The window renders after any command; a field that keeps its own value needs none. A command reaches the window in bare calls as a render does:
  `Now`, `Focus("email")`, `SetClipboard(text)`, `OpenWindow(...)`, `ShowFileDialog(...)`, `Context` for the rest.
  The page's own window is `Window`: `Window.State = WindowState.Maximized`, `Window.Bounds`, `Window.Scale`, and
  `OnWindowChanged` hears what changed.
- What the window shows is `Content("Inbox")`, one a window: the column round a page that fills its room, names
  the window and is its main landmark. A view is a `View` (a `Page` for one of the app's pages), put where it goes
  with `Place(view)`; an app showing one page at a time places it, and the page has the `Content`.
- A page reads as nested bodies: a container opens as it's made and closes at the end of its `using`. What an
  element is goes in the call (its content, id, role and label), how it's laid out and looks chains after it,
  `using (Card(Axis.Row).Gap(12).Pad(16)) { ... }`.
  A virtual list walks its rows on screen inside its using: `foreach (int row in list.RowsOnScreen)`. A popup
  anchored to a button goes inside it: `using (Within(Button("Sort", ToggleSortCommand))) { ... }`.
- An element is known by the line that made it, so most need no id. Give one to a loop's rows that can be added,
  removed or moved (`id: order.Id`), to anything found by name (`Focus("email")` in a command,
  `.LabelledBy("label")`), and to one element made on two lines that should stay one.
- A timer is asked for in `Render()`, each render that still wants it, as an element is described: `At(_next,
  StepCommand)` runs a command at a time on the clock (`Now`), `RenderAt(time)` renders then, `RenderNextFrame()`
  renders at the next frame. A page not shown asks for none.
- Colours from `Colors` (`Colors.Accent`, `Colors.AccentText`, `Colors.Readable(text, fill, under)`), not literals,
  and not picked by `IsDark`: `Colors.Tint(colour)` for a soft fill, `Colors.Well` for a faint one, an app's own on
  its themes as `AppColors`, read with `Colors.App<MyColors>()`.
- Text with numbers in it: `Text($"{n} items")`, `MenuItem($"Add {word}", AddCommand)`, any control taking one
  text; `Format($"...")` for the rest (a `? :`, a local, `Confirm`'s several). A format
  goes after a colon in the hole and a culture first, `Text(culture, $"{date:dddd d MMMM}")` (another call takes
  `Format(culture, $"...")`), never
  `{x.ToString(...)}`, which makes a string each render (CUSHTY001 says so).
- Keys one at a time, each with its command: `.OnKey(Keys.Enter, OpenCommand).OnKey(Keys.Escape, CloseCommand)`.
  A key not bound goes on by itself; `.OnKey(KeyState, ...)` is for a control that reads every key.
- Text sizes from the theme's scale, `.Small()`, `.Heading()`, `.Title()` and the rest, not `.FontSize(24)`: an
  app's look changes in its theme, and every page with it.
- Equal columns: `.Share()`. Content-sized growth: `.Grow()`. A fixed width that may give way: `.Shrink()`; what
  gives way by default (an ellipsised text) and must not: `.KeepSize()`.
- Padding is `.Pad(12)` on every side, `.PadX(12)` and `.PadY(8)`, one side `.PadTop(8)`, and each after the
  first changes only its sides: `.PadX(12).PadY(8)`, `.Pad(12).PadTop(16)`. A column stretches its children but a
  button keeps its width: `.SelfStretch()` or `.FillWidth()` widens it. A fixed
  value takes the short form (`.ItemsCenter()`, `.SelfStart()`, `.ScrollY()`, `.Muted()`), a value worked out
  from state the long one (`.AlignItems(align)`).
- Sides are a start and an end, not left and right (`.PadStart(12)`, `.BorderEnd(1, ...)`, `Justify.End`): in a
  language written right to left the window turns round and they with it. `.Mirror(false)` keeps an element left to
  right, an arrow icon of the app's own is `.Directional()`, and `lang pseudo-rtl; shot rtl.png` shows the page.
- A layout that changes with the window: `Below(1200)` or `ByWidth(1200, narrow, wide)`, so `sweep`
  knows the breakpoint. One that changes with the room its container is given (a panel beside a sidebar):
  `panel.Below(600)` on the container, open in its `using`, which `sweep` finds too.
  docs/quick-start.md has a page for phone and desktop, under Phone layouts.
- Name every control a screen reader would meet: its own text, `label: "..."` or `.LabelledBy(id)`; a name with
  a value in it, `label: $"Remove {name}"`, formats into the render's text as `Text($"...")` does.

## Writing code people can read

The repository follows the .NET conventions in `.editorconfig`. The build enforces them where that file makes them
warnings (the Gallery, src and tests), and `CodeStyleTests` keeps lines to 120 columns.

- One statement a line. Every body has braces, a one-line `if` or loop too, and a blank line follows a block
  before the next statement, so where it ends shows: code behind puts this code in front of people. The build
  enforces both in the Gallery, src and tests (IDE0011, IDE2003); `dotnet format style <project>` adds them.
- Name what an expression means rather than compressing it. Use a `switch` expression or an if/else, not chained
  or nested ternaries. Give a number that means something a name or a comment.
- A name says what it holds: short is fine, a letter isn't (`stock`, `row`, `order`, `theme`). Only a `for` loop's
  plain counter is `i` or `j`, a coordinate `x` or `y`, and a vector's or colour's parts `X Y Z W`, `R G B A`; an
  `int` that picks a mail, a tab or a lane is `mail`, `tab`, `lane`. No two-letter prefixes for a page's names (`IbStar`, `_edZoom`): its word (`InboxStar`,
  `_editorZoom`). `NamingTests` checks the rewritten folders.
- What an element is goes in its call: its content, then `id:`, `role:` and `label:`. Everything else chains
  after it, layout first, then look, then input. A chain too long for a line breaks with each line one kind of
  setting. Work out conditional values in a local before the call (`bool stacked = Below(900);` then
  `.FillWidth(stacked)`).
- `dotnet format whitespace <project>` fixes the layout, and the build names the rest.

## Changing the framework

When a page is hard to write, the fix usually belongs in CushtyUI, not in the page: a missing call, a check
that should have caught it, a default that's wrong. Add it with a test that fails without the change, and
say in the commit what was measured.

- Build: `dotnet build CushtyUI.slnx -c Release -v:q -nologo` (warnings are errors).
- One test class: `dotnet run --project tests/CushtyUI.Tests -c Release -- --treenode-filter "/*/*/LayoutChecksTests/*"`.
- The full suite renders on the GPU and runs many windows at once: give it a memory cap and a timeout.
  It runs under JIT and, for anything claimed allocation-free, under NativeAOT
  (`dotnet publish tests/CushtyUI.Tests -c Release -p:CushtyStaticNative=true`), where the 0 B checks count.
- Analyzer tests: `dotnet run --project tests/CushtyUI.Analyzers.Tests -c Release`.
- What an app sees has help that says something its name doesn't; the rest is `internal`. The build fails on a public
  member with none (CS1591), and `HelpTests` on an `inheritdoc` that leads nowhere or to a member an app can't see,
  whose help its editor can't show either. A generated call's help is written on its `...Core` method.
- The API may still change in a breaking way before 1.0: say so in the commit, with what to write instead.
- Which library builds on which, and which sees another's internals, is in `ArchitectureTests`: a new reference or
  friend assembly goes there with its reason, or it doesn't go in. New behaviour that needs only part of
  `ElementTree`'s state goes in a type of its own (as `ElementLayout`, `KeyboardFocus`), not another partial, and
  nothing of one app's goes in a static.
- Measure before claiming: a number from a run, a screenshot looked at, a test that fails without the fix.
