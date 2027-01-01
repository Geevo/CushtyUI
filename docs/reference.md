# CushtyUI reference

A minimal, NativeAOT-first, GPU-accelerated UI framework for C# and .NET (10 and 11).
The windows and input are CushtyUI's own: on user32 on Windows, on AppKit on macOS, and on Linux Wayland in a Wayland session, else X11 (`CUSHTY_PLATFORM=wayland` or `x11` picks one as the app starts). CushtyUI draws with D3D11 itself on Windows, Vulkan or OpenGL ES 3.0 itself on Linux and Metal itself on macOS, with precompiled offline shaders. An app has no native library in it or beside it, and no bundled graphics runtime.
Animation runs on a render thread that owns analytic springs, so the app never re-runs to advance motion.

![The Gallery's home page](../tests/CushtyUI.Tests/Goldens/page-home-dark@1x.png)

## The element API

```csharp
public sealed partial class Counter : App
{
    private bool _on;

    protected override void Render()
    {
        Root.Pad(24).Gap(12);
        using (Row().Height(60).Pad(12).Fill(Colors.Surface).HoverFill(Colors.Hover).Radius(14))
        {
            Box().Decorative().Size(36).Fill(Colors.Accent).Radius(9);
            Spacer();
            Justify knob = _on ? Justify.End : Justify.Start;          // the knob springs: layout moved it
            using (Row(label: "Dark panels")
                .Width(56).Height(30).Pad(3).Justify(knob)
                .Pill()
                .OnClick(SwitchCommand))
            {
                Box().Decorative().Size(24).Fill(ColorF.White).Pill();
            }
        }
    }

    [Command]
    private void Switch() => _on = !_on;
}
```

`Render` describes the whole UI into a reused arena of structs. The retained tree reconciles it by id,
re-lays out only dirty nodes, and sends only the properties that changed. Motion then runs on the render thread. A
`HoverFill` shows while the pointer is anywhere in its element, over the switch inside the row too, as CSS's
`:hover` does, and so do `HoverTextColor` and `HoverBorder`; `PressedFill` and `PressedTextColor` while it's held,
and `DragOverFill` and `DragOverBorder` while a drag is over a drop target. Each is sent to the render thread when
the state changes, so none re-runs `Render`.

### How the API fits together

- **Views, state, and commands (`App`, `View` and `Page`).** Every view follows one predictable shape: **State** (plain
  C# fields and control state objects) → **`Render()`** (pure description of UI from state) → **`[Command]`**
  methods (the only place state mutates). Both `App` (window root) and `View` (reusable widgets,
  panels; `Page` is a `View` that is one of the app's pages) inherit `UiApp` / `UiView` and expose both the core primitives and the built-in widgets (`Row`,
  `Column`, `Text`, `Button`, `Card`, `Table`, `Colors`, `Below`, `Shortcut`, `Divider`, ...) directly as `protected`
  methods with zero runtime overhead (`AggressiveInlining`) — no `ui.` prefix and no `Ui<Command>` parameter
  threading. Apps building a custom design system on the primitives alone (the `CushtyUI` project) inherit `UiApp` / `UiView` directly.
  Compose child views with `Place(_sidebar)`, which renders one where the call is (a `using` nests, a `Place`
  puts a view there), share look presets via extension
  methods on `Element` (aliased to `Element<Command>` by `CushtyUI.App.targets`, as `Container` is to
  `Container<Command>`), and wire clicks with `[Command]`
  methods on a `partial` class (`SwitchCommand`, `PickSizeCommand(size)` for one taking a value, `MoveCommand(card, -1)` for
  one taking two: two ints, an int and an enum, or a reference and one such value). A command reaches the window in bare calls, as a render does: `Now`, `Focus("email")`,
  `SetClipboard(text)` (or a picture, `SetClipboard(_photo)`; false when the system didn't take it), `ClipboardText()`, `ClipboardFiles()`, `ClipboardImage()`,
  `OpenWindow(...)`, `ShowFileDialog(...)`, `await PictureOf("chart")` (an element as the window shows it, an `ImageSource` to copy or
  `SavePng(path)`), and `Context` for the rest. A command is a struct holding the
  view, a delegate made once and the value, so a click allocates nothing. The window renders again after every
  command by itself; call `Invalidate()` only when state changes somewhere else (a method called from
  outside). A timer is asked for in a render, as an element is described: `At(_next, StepCommand)` runs a command
  when the clock reaches a time, `RenderAt(time)` renders then, `RenderNextFrame()` renders at the next frame.
- **Nested bodies.** Use `using (Row().Gap(12)) { ... }` and `using (Column().Pad(12)) { ... }` to describe
  children. Builders such as `Row`, `Column`, and `Card` open as they are made and return a `Container`, which the
  `using` closes; `Box`, `Text` and `Button` add a leaf, an `Element`, which goes in no `using`: one round it
  doesn't compile. A container takes every setting an element does and is one where an element is asked for.
  CUSHTY009 catches a container made with no `using` to close it. The `using` is .NET's scope pattern, as in
  `using (logger.BeginScope(...))`: it closes what was opened, here a container, at its closing brace, and the
  container is a struct, so a page allocates nothing for it.
  What an element is goes in the call: its own content
  (label/text, state, command) and its `id:`, `role:` and `label:`. How it's laid out, looks and acts chains
  after it, layout first, then look, then input: `Row(id: id).Width(200).PadX(12).PadY(8).Fill(Colors.Surface)
  .OnClick(OpenCommand)`. Padding is `.Pad(12)` on every side, then `.PadX()` (both sides), `.PadY()` (top and
  bottom), `.PadTop()`, `.PadBottom()`, `.PadStart()` and `.PadEnd()` (left and right, or right and left in a
  language written right to left), each changing only its sides:
  `.PadX(12).PadY(8)`, `.Pad(12).PadTop(16)`. A column stretches its children across, except a button, which keeps
  its own width at the column's start: `.FillWidth()` or `.SelfStretch()` widens it, and `.NaturalWidth()` keeps
  any other element at its width.
  Zero-cost shorthands keep chains crisp for a fixed value (`.ItemsCenter/Start/End/Baseline()`,
  `.SelfStart/Center/End/Stretch()`, `.ScrollY/X/Both()`, `.BorderTop/Bottom/Start/End(1, Colors.Border)`, `.Muted()`, `.Pill()`,
  `.Decorative()`, `Divider()`, `VDivider()`, and the theme's type scale, `.Caption()`, `.Small()`, `.Body()`,
  `.Lead()`, `.Heading()`, `.Title()` and `.Display()`, whose sizes a theme sets as `CaptionSize` to `DisplaySize`);
  a value worked out from state takes the long form
  (`.AlignItems(align)`, `.TextSize(compact ? TextSize.Small : TextSize.Body)`). A setting that may be absent can
  stay in the chain, or go in an `if` if that reads better: each setter takes
  its value as nullable too and does nothing for null (`.TextColor(invalid ? Colors.Error : null)`,
  `.OnClick(row.Open)` with a `Command?`), and one that turns something on takes a bool too (`.Center(centred)`,
  `.Scrollbars(overflows)`, `.Muted(done)`, `.Bold(unread)`). A shorthand for one value of several (`.Small()`,
  `.ItemsCenter()`) takes none: its long form takes the value. A virtual list walks the rows on screen in its using,
  `foreach (int row in list.RowsOnScreen)`.
- **Controls that keep their own value need no command**: `Slider(_volume)`, `Select(_role, options)`,
  `Split(_split)`, `NumberField(_count)`, `DecimalField(_price)`, `DateField(_from)`, `TimeField(_start)`, `ColorField(_tint)` and the text fields
  write into their state and the window renders again. Give one a command to run code of your own when it changes.
  `SearchField(_search, "Search mail")` is a text field with a search icon in one box that takes its layout,
  `OnChange` and `OnKey` (`.Width(240).OnChange(FilterCommand).OnKey(Keys.Down, NextCommand)`); Escape clears what
  it holds, and with nothing to clear leaves it, unless the page binds Escape.
  `DateField` is typed in as people write a date (`8/3/2026`, `8.3.26`, `8 mar`, `March 8th, 2026`, `2026-03-08`; the
  day and month in the language's order, no year meaning this one), read on Enter or as the focus leaves; Up and Down
  move it a day, and a click or Alt+Down opens its calendar. What can't be read goes back to the date it had, and a date
  outside `Min` and `Max` to the nearer of them.
  A date that may be left out (a due date) is `_due = new DateState(null)`: the field shows "No date"
  (`Placeholder`) while it has none and a × that clears it while it has one (deleting its text too), and `_due.Date` is
  null while empty; `new DateState(day) { Optional = true }` starts with one.
  `TimeField` is a time of day, `_start = new TimeState(new TimeOnly(9, 0), step: 15)`: typed as people write one
  (`9:30`, `930`, `9.30 pm`, `14:05`), shown on the language's 12 or 24 hour clock, moved to the next quarter hour by
  Up, Down and its arrows and an hour by Page Up and Page Down. `new TimeState(null)` may be left empty, and
  `_start.Time` is null while it is.
  `DecimalField` is an exact amount, a price, a weight or a rate: `_weight = new DecimalState(2.125m, decimals: 3)`, or
  `_price = new DecimalState(12.50m, currency: "£")` with a currency's sign. `.Value` is a `decimal` and follows the
  typing, so a total beside it keeps up (`NumberField` reads its number on Enter or as the focus leaves). The sign and
  the thousands' marks go where the app's language puts them.
- **Ring and pie charts.** `.RingSlice(colour, fromDegrees, angleDegrees, thickness)` on a `Box` a slice, laid over
  each other, each with an `id`: 0 is 12 o'clock, going clockwise, and a change of either angle springs. The ends are
  square and meet the next slice's with no line between; a thickness of half the box or more leaves no hole, a pie.
  `.RingArc(start, end, angleDegrees, thickness, track)` is one arc with round ends over a track: a gauge.
- **Lines, arrows and a dot grid.** `Line(x0, y0, x1, y1, colour, width)` and `Arrow(...)`, the same with a head at
  its second point, join two points of the element they're in, in its own pixels, whichever way they run and on top of
  its layout (it needs no room for them). With no colour they take the theme's muted text. Clicks go through to what's
  under; `.HitTest()` with `.OnClick(...)` takes them, on the line's box. `.Dots(colour, spacing, size, background)`
  fills any element with a grid of dots, one in the middle of each `spacing` square: a canvas's.
- **Loading as it's scrolled.** `Virtualize(_rows, EdgesCommand)` with a `ListRows` runs the command as the list comes
  within a screen of an end: load older rows while `_rows.NearStart`, more while `_rows.NearEnd`, which runs again
  while what was added leaves it so.
- **Something loading.** `Skeleton()` is a grey block where content will be; a screen reader is told of it only with a
  `label: "Loading people"`, given to one of a group.
- **People and sidebars.** `Avatar("Ada Lovelace", color, size: 36)` is a person's initials in a circle of their
  colour, readable at 4.5:1 whatever the colour, `AvatarLook.Soft` a pale tint for lists; it is an image named for
  the person, so beside the name written out make it `.Decorative()`. A sidebar is `Tabs(TabLook.Sidebar)` with a
  `Tab` a page, `Tab("Inbox", selected, PickCommand(0), inboxIcon, count: unread)` its count at the end, and
  `TabLook.Rail` the same narrowed to its icons, each named in `.Tooltip(name)`: one Tab stop, Up and Down moving.
  An editor's open documents are `Tab(doc.Name, selected, SelectCommand(i), CloseCommand(i), unsaved: doc.Dirty)`,
  a close button after the name (shown on the selected tab and under the pointer, named "Close" and the name), a dot
  in its place while unsaved, and a middle click closing too; `.Draggable(id, DragAxis.Horizontal)` on each and
  `.OnDrop(MoveCommand)` on the strip lets them be put in another order.
- **Apps with messages of their own.** `UiApp<TMsg>` takes any struct as its message and an
  `Update(ui, msg)` that applies it, `record struct Msg(Act Action, int Id = 0)` being the usual shape; `UiApp`
  is `UiApp<Command>`, whose `Update` runs the command. Both draw the same; the quick start and the examples here use commands.
- **Work on other threads.** `Post(command)` is safe from any thread and wakes the window without allocating: a
  server's stream read on a task of its own posts each event so, and isn't counted as the app's work, so a headless
  `settle` doesn't wait on it (`wait "Reply" 5` waits for what it brings). `Started(ui)` runs once before the first
  render as a command does, so the first load awaits there, not in the constructor (CUSHTY014).
  `Run(async () => await Fetch(), result => LoadedCommand, e => FailedCommand)` runs the work on the thread pool
  and runs the command on the app thread. A page has these as the app does (`Post`, `Run`, `TrackWork` for work
  begun and not awaited, `WaitingOnUser`), as it has every call a command makes that finds an element by id
  (`Focus`, `ScrollIntoView`, `ScrollToBlock`, `ScrollTo`, `BoundsOf`), each taking a number, a string or a `Guid`. `Invalidate()`
  is safe from any thread too: a parse ending on the thread pool asks for the render that shows it. An `OnResize`
  command reads its new size with `LaidOutBoundsOf(id)` (`BoundsOf` is still the frame on screen), and Copy reads
  `HasTextSelection` and `SelectedText(ref buffer)`; the page renders again when text comes to be selected or isn't.
- **An `await` in a command carries on on the app thread**, as an event handler's does, and the window renders again after it:
  `[Command] async void Refresh() { _loading = true; _files = await LoadAsync(); _loading = false; }`. So never
  wait on a task on the app thread (`.Result`, `.Wait()`, `.GetAwaiter().GetResult()`): its await waits for the
  thread the wait holds and the window hangs (CUSHTY015); await it. Only change the page's state there; a field set from another thread is a race nothing reports. Two searches in
  flight can answer in either order: a headless host given `ShuffleSeed` (or `CUSHTY_HEADLESS_SHUFFLE=random`)
  runs what's waiting in an order the seed picks and prints the seed, so a page that shows a stale answer is
  caught; keep a count of what was asked and drop an answer that isn't the newest.
- **Window settings live on the app**: `Theme`, `ReducedMotion` and `ReducedTransparency`. Set them before
  the window opens (`new MyApp { Theme = Theme.Dark }`) or in a command; the theme follows the OS's light or dark
  (`Theme.System`) unless set, and the window is filled with its `Background` without a `Fill`. `Colors` in `Render()` (on both `UiApp`
  and `UiView`) is the resolved theme to read colours from (`Colors.Background`, `Colors.Surface`, `Colors.AccentFill`,
  `Colors.SuccessFill`, `Colors.ErrorFill`, ...). A colour as a soft fill is `Colors.Tint(colour, alpha)`, the
  alpha on light and 1.75 times it on dark, and a faint neutral one `Colors.Well`. An app's own colours ride on each
  of its themes, `Theme.Follow(Theme.Light with { AppColors = MyColors.Light }, ...)`, read as
  `Colors.App<MyColors>()`. Counters for benches and tests are in `app.RenderStats`.
- **A theme can choose the fonts**: `Theme.Fonts`, the same `UiFontFiles` as `DesktopOptions.Fonts` takes at the
  start: files the app ships, or the names of families installed on the system (`Regular = "Georgia"`, whose own bold
  and italics it then takes). Setting such a theme changes every text of the window at once, bold, italic and
  monospace, fields and menus too, and each window has its own theme's. A face left out, or whose file is missing or
  no font, stays the app's own, as does one a `CUSHTY_FONT` variable names; a monospace family's styles are found
  beside its regular file. A theme carries its fonts itself, so give them to each one the app switches between; on one
  that follows the OS (`Theme.System`, a `Theme.Follow`) `with { Fonts = ... }` sets both. A font's files stay open
  once used, so changing back is quick. In a browser the text keeps the browser's fonts.
- **Every window's fonts at once**: `AppFonts.Set(new UiFontFiles { Regular = "Inter", Monospace = "JetBrains Mono" })`
  in a command, a settings page's say, changes them in the windows open and those opened later, and `AppFonts.Set(null)`
  goes back to those the app started with. A window whose theme has fonts of its own keeps them, and takes what they
  leave out from these. A control that lays out its own text measures it with `Context.Shaper`, which is in the
  window's fonts from the start of the render that changes to them.
- **Fallback fonts, in your order**: `Fallbacks = ["Noto Sans SC", "Fonts/Icons.ttf"]` in the same `UiFontFiles`, the
  app's or a theme's, are looked in one after the other for the characters a text's font lacks, before any the system
  would choose, and `MonospaceFallbacks` is a list of its own for monospace text, a code editor's say. Changed with
  the theme, they change the text on show. Bold and italic text takes a family's own bold and italic; a font that
  isn't there is passed over; an emoji font draws the emoji wherever it is in the list. A theme's list takes the place
  of the app's, and an empty one leaves it out. A monospace font added or asked for by name takes the monospace list
  too. `fonts.AddFallback(path)` in `DesktopOptions.AddFonts` adds one for
  every text of the app, looked in after these.
- **Any text can have a font of its own**: `Text("Chapter one").Font("Georgia")` names a family installed on the
  system, `.Font("Fonts/Lora.ttf")` a file of the app's own (`.ttf`, `.otf` or `.ttc`), and on a container either is
  the font of the text in it that names no other, a menu's and a dialog's opened inside it too. A file is looked for
  in the current folder, then beside the app. `.Bold()` and `.Italic()` take the family's own faces, a file's from
  those beside it (`Lora-Bold.ttf`, `Lora-Italic.ttf`, `Lora-BoldItalic.ttf`); with no italic the letters lean, and
  with no bold they stay as they are. A font that isn't there leaves the text in the app's, and only the fonts an app
  ships are sure to be on every machine. A name is looked up once, the first time it's drawn, so one installed after
  that is found when the app next starts. The theme's fonts don't change such a text. In a browser it keeps the
  browser's font.
- **The system's reduced motion and text size apply by themselves**: on Linux from the settings portal
  (`reduced-motion`, GNOME's `enable-animations` and `text-scaling-factor`, which KDE's portal answers too), on
  Windows from Animation effects and Text size, read again as a window is activated. Every text's size is the
  page's times the system's (`TextScale`, 0.5 to 3), and the system asking for less motion holds
  `ReducedMotion` on whatever the app set. They're read off the app's thread and followed as they change; headless,
  `textscale 1.5` and `motion reduced` play the system (`HeadlessOptions.TextScale`, `host.SetSystemPreferences`).
  The accent colour the user picked for the whole system is `Context.SystemAccent` (Linux's portal gives it as
  `accent-color`), null where there is none: `Theme = Theme.System.WithAccent(accent)` takes it.
- **Motion is on by default, one rule for every element.** What moves or changes size springs on the theme's
  spring, colours fade, what comes in fades in and what goes fades out where it was, rows of a virtual list
  included, and a theme change fades. What comes into a row or column with something after it grows into the
  room made for it, uncovered as it grows, and what goes shrinks out of it, so an expanded section is never drawn
  under what moves aside for it. An element inherits this from its parent: `.Snap()` places it and what
  is inside it at once, and `.Animate(spring)` picks another spring or brings motion back inside a `Snap()`.
  `Motion = MotionMode.Off` on the app leaves only `.Animate` parts moving (popups, hover and the focus ring
  change at once too), and `ReducedMotion` snaps
  everything but what says something is loading: a `Spinner()`, a `Skeleton()` and a `Progress` with no value keep
  going, as a still one looks stuck. `.Spin(0.9f, !ReducedMotion)` holds a spinner still too.
  Placed at once whatever the page says: what follows the pointer (a drag preview, and all an
  `OnDrag`, slider or column edge changes while held), what typing reflows, a virtual list's rows as it
  scrolls or when an update also moves its window, an element's first frame, a window resize, and text with no fill
  or border that only grows or shrinks where it stands (a number gaining a digit), its colour too when its words change. A drag and drop is not a hold: the cards and
  buckets it opens room in spring.
- **An element can turn into another.** Give both the same key, `.Morph(card.Id)` on a card in a list and on the panel
  it opens as. When one render drops the first and adds the second, the second starts at the first's place, size,
  corners and fill and springs to its own, on its `.Animate(spring)` if it has one, their contents fading over. They
  can be anywhere in the window. A key with no match does nothing: the element comes or goes as any other.
- **Glass is liquid.** `.Glass()` shows what is behind an element, blurred and bent at its rim, and `.Liquid()`
  runs its children together like drops. A control on glass shows its selection as a droplet (a
  `Segmented`'s, or `Tabs(TabLook.Droplet)`'s; `Tabs` has an underline by default) that thins as it stretches
  to the next and lands with a wobble, and any slider's knob turns into a clear droplet while it is held.
  With reduced transparency each is solid.
- **Ids.** An element is known by the line that made it, and among elements from one line (a loop) by which
  one it is, so a part shown or hidden above it doesn't move it and most elements need no id. Give one to
  - a loop's rows that can be added, removed or moved, so each keeps its focus, typed text and motion
    (`id: order.Id`, a number, a string or a `Guid`, taken with nothing made; CUSHTY004 and `check` ask for it);
  - anything found by name: `id: "label"` with `LabelledBy("label")`, `Focus("email")`, `ScrollTo("list", y)`;
    `Focus` on what doesn't take the focus (a `Field`, a card) focuses the first thing inside it that does;
  - one element made on two lines (an `if` and its `else`) that should stay one rather than be made again;
  - what a helper makes when it's called more than once in one parent and an earlier call comes and goes.
  Ids are per parent, so `id: 1` in two different rows doesn't clash; a lookup by one (`Focus(1)`) takes the first,
  and says so as a `note:` when more than one has it. A control's own parts, numbered inside it, never answer a page's
  lookup.
- **Visible text, accessible names, and ids.** A text button gets its accessible name from its text. Give an
  icon-only button a `label:`. Add an `id:` when code needs to find an element or a dynamic row needs a stable
  identity. A `Field` can supply both the visible label and the name of the input inside it.

  ```csharp
  Button("Save", SaveCommand);
  Button(Icons.Close, DismissCommand, label: "Dismiss");

  using (Field("Email address"))
  {
      TextField(_email, "name@cushtyui.test", id: "email");  // Focus("email") uses this id
  }
  ```

  Fields side by side align to their tops, so an error under one grows it and moves none of the others; a button
  after them goes in a field with no label, which keeps the label's line and names nothing:

  ```csharp
  using (Row().Gap(12).ItemsStart())
  {
      using (Field("Title", _titleError)) { TextField(_title); }
      using (Field("Priority")) { Select(_priority, Priorities); }
      using (Field("")) { Button("Add", AddCommand, ButtonKind.Primary); }
  }
  ```

- **Controls are label-first** so UI copy reads straight down the left edge:
  `Checkbox("Wrap", _wrap, ToggleWrapCommand)`, `Switch("Dark", _on, SwitchCommand)`,
  `Radio("Large", i == _size, PickSizeCommand(i))`, `Tab("Inbox", i == _tab, PickTabCommand(i))`,
  `Button("Save", SaveCommand, ButtonKind.Primary)` (`Standard`, `Primary`, `Destructive`, `Link`, or `Ghost`).
  (No-text `Checkbox`/`Switch`/`Radio` overloads also exist when named via `label:`.)
  - On/off and pick-one controls take a `bool` you own: they run the command and it changes the bool.
  - Controls that change continuously or keep more than a bool (`Slider`, `Select`, `TextField`) take a
    state object you keep in a field (`SliderState`, `SelectState`, `TextEditor`). They write the new value
    into it as the user drags or types, then run the command if there is one, which can just read it.
- **Sharing a line.** `Grow()`, `Share()`, and `Shrink()` use the parent's main axis: width in a `Row` and height
  in a `Column`. `FillWidth()` always asks for width, such as when a heading should span a column.

  ```csharp
  using (Row().Width(300).Gap(8))
  {
      Text("ID").Grow();
      Text("Description").Grow();  // wider: each label starts at its own width and gets half the spare room
  }

  using (Row().Width(300).Gap(8))
  {
      Text("ID").Share();
      Text("Description").Share();  // both are 146 px wide: the row splits 292 px by weight
  }
  ```

  In a row, `.Width(200).Shrink().MinWidth(120)` starts at 200 px and can give up space down to 120 px when siblings
  need room. In a column, use `.Height()` and `.MinHeight()` for the corresponding behavior. Growth and shares
  need space along that axis. A column that sizes to its contents keeps each child's natural height. A
  `Scroll()` box given no size takes the room it's given; with `Shrink()` it fits its content until its parent runs
  out of room and scrolls past that, its content's size across a row too. A `ListBox` is one: it fits its rows,
  and scrolls when given a height they don't fit. What gives way by default (an ellipsised or wrapping text, a
  growing child) holds its size with `KeepSize()`, and its siblings give way instead.
- **Text built each render.** `Text($"{n} items")` writes into the frame's own buffer and allocates
  nothing, and so does a control taking one text: `MenuItem($"Add {word} to the dictionary", LearnCommand)`,
  `DialogTitle($"Save {name}?")`, `Avatar($"{first} {last}", tone)`, and a name, `label: $"More options for {name}"`
  in the call or `.Label($"...")` after it (a name chosen between two is chained, `.Label(busy ? "..." :
  Format($"..."))`). Elsewhere `Format($"...")` gives the same as a
  span: a `? :` choosing between texts, a local, `Confirm`'s title and text, a helper's return
  (`ReadOnlySpan<char> Activity() => Format($"{shells} shells")`), held until the next render. A `string` built with `$""` and passed
  anywhere else allocates on every render. A hole is formatted into the text itself when its value is a number, a
  date, an enum, a `bool` or text; a tuple, or a record or a struct with no `ToString` of its own, makes a string, and
  CUSHTY001 says so.
- **Opacity fades the whole element.** `.Opacity(0.5f)` (and a disabled control's dimming) fades an element and
  everything in it as one picture, as CSS's `opacity` does: a faded card's fill doesn't show through its text.
  Where the parts don't overlap that is drawn part by part at no cost; where they do, the element is drawn into
  a layer, about 6 µs of GPU a layer on an RTX 5080. A group holding glass fades part by part.
- **Popups.** A popup you describe yourself (a menu, a custom dropdown) exists while you describe it: keep an
  `_open` flag, describe the popup when it is set, and clear it in its `.OnDismiss()` command. `Select` and
  tooltips manage their own popups. `Popup().AtCaret()` opens at the caret of the text being typed in, under its line or
  over it where there's no room, and goes with it: suggestions, under the start of their word with
  `AtCaret(back: _word.Length)`. In a text field set `editor.Suggesting` while it shows, which leaves the focus there; over
  a rich text editor describe it with no `.OnDismiss()`, and close it from the editor's keys.
- **Positions.** `Absolute(x, y)` places an element in its parent, out of the flow. `HitTest(false)` lets the pointer through an element and what's in it to what's under, as CSS's
  `pointer-events: none`: a shade, a badge or a glow drawn over a control, still drawn and read. `At(x, y)` places a popup at
  a point in the window (a context menu at the pointer). `BoundsOf(id)` in a command reads where an element
  was laid out, in the window.
- **Your own controls** use what the built-ins use (the slider and the splitter are built this way):
  - `.Focusable()` and `.TabIndex(n)` (positive first, negative skipped by Tab); `.Focusable(false)` keeps even a
    box with `OnClick` out of the focus, no Tab stop and not focused by a press, as a click handler on a web nav; `.TabGroup()` on a container makes
    the indices inside it count among themselves, the group taking its place in the page's order as one stop;
  - `.OnKey(Keys.Enter, OpenCommand)`, `.OnKey(Keys.Up, KeyModifiers.Alt, MoveUpCommand)`: one key and its
    command while it or anything inside has the focus, innermost first; a key it doesn't bind goes on to the
    elements around it, and a null command binds nothing (`.OnKey(Keys.Escape, replying ? CancelCommand : null)`).
    `Keys.Enter` is the keypad's too; docs/quick-start.md lists every key's name. On a one-line field, a bound Escape, Up, Down or Enter is the page's,
    and on any field a chord with Ctrl or Command bound on the field itself (`.OnKey(Keys.Delete, KeyModifiers.Ctrl, RemoveCommand)`);
    Enter with Ctrl, Command or Alt adds no line, so a `Shortcut` on it runs from a field too; an
    Escape bound neither on the field nor on what it's in leaves the field. `.OnKey(KeyState, command)` sees every key, for a control reading the
    modifiers or the repeat itself, passed on when the command sets `Handled = false` (Tab never comes here);
  - `.OnKeyUp(Keys.F8, StopCommand)`: the key let go, once a press, for hold to talk. It runs wherever the focus has
    gone since, and when the window loses the keyboard with the key down, so nothing stays stuck on;
  - `KeyHeld(Keys.Left)`: whether a key is down in the window now, for a game that moves while it is, in the command
    `At(_next, StepCommand)` runs each step or in `Render()`, which runs again as keys go down and up;
  - `.OnFocusChange(command)`: the focus came into it or anything inside from outside, or left for outside, as
    `focusin` and `focusout`; `FocusIsIn("id")` in the command says which (a path field closing back to its crumbs).
    `ClearFocus()` in a command takes the focus off whatever has it, as a press on an empty part of the window does;
  - `.OnDrag(PointerDrag, command)` delivers Down, Move (once a frame) and Up with the point and the travel.
    `Button` and `Modifiers` stay as they were at the press, even on a `Cancelled` Up (Escape, the window losing
    the pointer, or the element going, disabled or under a modal). `new PointerDrag()` takes the main button.
    To pan with the wheel pressed and draw with the main button, use
    `new PointerDrag(PointerButton.Left, PointerButton.Middle)` and read `Button` in the command. A button the drag
    takes starts it in place of its usual action, such as middle-click scrolling. What lies on the element keeps the
    presses it answers itself, so a board pans from on top of a button with the wheel pressed, and a card with its
    own `.OnContextMenu` still opens it. Only the button that started the drag ends the hold. With an `.OnClick`
    too, a main-button press that moves 4 or more is no click;
    `.OnPointerMove`, `.OnWheel`, `.OnDoubleClick`,
    `.Cursor(PointerCursor.Grab)`;
  - `.OnText(TextState, command)`: the characters typed, from the keyboard or an input method, while it or anything in
    it that isn't a text field has the focus: `_typed.Text` in the command, with `readonly TextState _typed = new();`
    in a field. Add `.Focusable()` for it to take the focus itself. A terminal reads its typing this way and its other
    keys with `.OnKey`;
  - `Modifiers`, in any command: the keys held at the click, key or wheel that ran it, so a row's `OnClick` adds to a
    selection with Ctrl and extends it with Shift, `Modifiers.HasFlag(KeyModifiers.Shift)`;
  - `.OnStep(StepState, command)`: arrows, Page keys, Home and End as steps, from screen readers too;
  - `.Value`, `.ValueText`, `.Checked`, `.Expanded`, `.Selected` and `.Role` for screen readers
    (`Role.Document` for a viewer's text or bytes, read as content rather than controls; the landmarks a screen
    reader jumps between on a container, `Column(role: Role.Navigation)`, `Region` and `Complementary`
    named with `label:` (the main one is `Content(title)`), and `Article` for a message in a `Log`);
  - `.Control(ControlState, command)`: a timer (`Due`, `OnTimer`), the pointer or the focus coming inside (`OnInside`)
    and a click on one of its parts (`.ClickPart(2)` on a button in it, `OnClick(2)`), for a control that keeps its own
    time, as the toasts do; and keys before its text has them (`OnKey`), the focus going (`OnFocus`), a part held down
    (`OnPress`, `Held`, `OnRelease`) and a value set by a screen reader (`OnSetValue`), as the number field does;
  - `.ControlPopup()` on a `Popup` the control opens and closes itself (`OnOpened`, `OnDismiss`), with the keys its own
    meanwhile and `FocusPart(3)` to move through it, and `.OnClick()` for a click only the control hears;
    for one that finds as it's typed in, as a combo box does, `OnTyping`, `OnEdited`, `OnPressOutside`, and
    `RevealRow(row)` in its virtual list; and `OnUnusedKey` for the keys a page may want first, as a dropdown's
    arrows;
  - `.Control<T>()` for one with nothing an app would keep, its state the window's own, and `.ClickPart()` for parts
    numbered as they come: a menu, which opens what the pointer rests on (`OnHover`, `HoveredPart`, `ClickOn(part)`)
    and goes along its items (`PartAfter`, `FocusPart`, `FocusLetter`);
  - `RowsState` for a list of rows over the app's data, most of them not built: one Tab stop, the arrows and pages
    (`RowForKey`, `MoveToRow`), a press with the cell it was on (`OnRowPress`), typing to find a row (`RowTyped`), a box
    drawn over them (`OnBox`) and how far down they're shown (`OnRowsShown`), to ask for more; with `.PinCells(1)` on a
    row for columns that stay as it scrolls sideways, `.FollowSideways()` on what holds their titles, and `DraggedPart`,
    `OnDrop` and `WidestCell` to move a column and fit it, as a table does;
  - `DocumentState` for a text of several paragraphs edited as one, its text and how it's edited the app's:
    `Column().Edits(script, ChangedCommand)`, with `Paragraph().ShowsBlock(line)` for each, has the caret, the
    selection, the pointer and the keys every text has; `OnKey` is for its own, such as undo, `LinkAt` and `OnFollow`
    for links, and `HighlightAt` for what a search found, as the rich text editor does;
  - `.OverWindow(16).Pin(Align.End, Align.End)`: laid over the window in the corner its pin names, and
    `.FocusKey(new KeyChord(Keys.F6))`: the key moves the focus in, and back;
  - `.Layout(LayoutState)`: the control places its children itself, in `OnLayout`, as a split does;
  - `.Tag(object)`, read by what's made inside from `CurrentUi.Parent.Tag`; `.OnClose(...)`, to add to or reorder
    (`.MoveAfter`) what the page put in it; `.MainPart()` on the child its id focuses (a `TextField` takes the
    box's name, keys, `OnChange` and `Error`, and the box its ring), `.NamesParent()` on the one whose words name it.

  Each state class can be subclassed: override `OnDrag`, `OnKey` or `OnStep` to handle the event where it
  happens and return false to run no command.

Text, clipping and scrolling (from the Inbox sample):

```csharp
Text(Paragraph).Wrap().LineHeight(1.4f);           // wraps at whatever width layout gives it
Text($"Clicked {_count} times");                   // interpolation formats into the arena: no string allocated
using (Column().Grow().Gap(2).ScrollY())           // scrolling clips
{
    for (int i = 0; i < _subjects.Length; i++)
    {
        using (Row(id: i).Height(40).Gap(12).OnClick(SelectCommand(i)))
        {
            Text($"#{i + 1}").Width(56).TextAlign(TextAlign.End);
            Text(_senders[i]).Width(84).Bold();
            Text(_subjects[i]).Grow().Ellipsis();
        }
    }
}
```

A label is re-shaped only when its characters or style change; a new arranged width only re-breaks its lines.
Wheel and trackpad deltas become one `ScrollBy` command each. Nested scroll containers chain: the inner one
scrolls to its end, then the outer one takes over. A run of wheel events less than 0.5 s apart stays on the
scroller its first one moved while the pointer is in it, so a fling down a page goes past a list or an `OnWheel`
element that comes under the pointer; after a rest, or over another scroller, it starts where the pointer is.
The render thread springs the offset and culls
off-screen rows, and the app is not re-run while it scrolls; hover still follows the row under a still
pointer. Tab and Shift+Tab move focus through clickable elements and draw a focus
ring; Enter or Space activates the focused element, and focus scrolls it into view. The ring is drawn once a key
has moved the focus, as Windows' focus cues: Tab where it moves it, the arrows, Home, End and the page keys outside a
text field, F6, F10, Alt and the Menu key (`Keys.IsNavigation`). A click, typing, a shortcut or an editor's own Tab
hides it or leaves it hidden, and what the app or a dialog focuses then shows none until such a key. The focused element can keep Tab by binding it,
`.OnKey(Keys.Tab, IndentCommand)` and `.OnKey(Keys.Tab, KeyModifiers.Shift, OutdentCommand)` on an editor: a
keyboard trap, so give a key that unbinds it (`tabMoves ? null : IndentCommand`), as Ctrl+M does in VS Code.
A window used with a TV's remote (`IWindowControls.Remote`, Android's) moves the focus by direction: each arrow
goes to the nearest control its way on the screen, first within what scrolls round the focus (scrolling it a third
of its view at a press where there's none, or the nearest is further than that out of view), where what has the
focus doesn't take it (a slider keeps Left and Right, a field its caret's keys up to its ends, a list its rows).
A scroll area with nothing to focus in it (a code block, long text) is a stop the arrows scroll, which a dialog
opens on, and a dialog's arrows don't wrap round. Radio buttons and tabs are each a stop and Enter picks one, the ring is wider, and Escape (Back) with nothing
open to close leaves. Headless, `remote on` plays one.

Large lists and text fields:

```csharp
private readonly TextEditor _search = new(32);         // app state: text, caret, selection, undo

TextField(_search, "Search senders…")       // re-shaped only when its text changes
    .OnKey(Keys.Enter, SearchCommand);      // Enter in the field submits it
using (Container list = Column().Grow().Scrollbars().Virtualize(_matchCount, 40))
{
    foreach (int r in list.RowsOnScreen)                 // only the visible rows plus overscan
    {
        Text(Sender(_matches[r]), id: r).Height(40);
    }
}
```

A long column that is one part of a page scrolling as a whole (a heading, 700 models, more settings below) describes
only its rows near the view: `foreach (int model in models.RowsNearView(_modelKeys))` inside the column's `using`,
one key a row so a row's height stays with it as rows come and go, the rows above and below standing as space as tall
as they were laid out. A virtual list's narrow rows sit where its `ItemsCenter()` or `ItemsEnd()` puts them, as a
column's do.

The app re-renders a virtualised list only when scrolling moves it across a page of rows; the render
thread scrolls, draws the scrollbars and blinks the caret. Moving the caret or changing the selection
never re-runs the app. A command reads where a scroller is with `ScrollOffsetOf("id")` (a `Scroll()` box, a
`Virtualize` list, a table by its own id) and puts it back with `ScrollTo("id", y)`, as a file manager's Back
returns to the rows as they were scrolled. `ScrollRangeOf("id")` is how far it goes, and `.OnScroll(Msg)` on the
scroller runs a message as it moves, however it moved (the wheel, its bar, keys, following new lines to its end), so
a chat shows "jump to latest" once it has left its end and `ScrollTo("chat", float.MaxValue)` goes back. A child
marked `.Sticky()` is held at its scroller's top as the content scrolls under it, until its parent's end pushes it
on: a group's header, held with what's in it. `.Sticky(top: 40)` holds one 40 px down, under a search row held
above it. A scrollbar is thin and stays so; a theme with
`ScrollbarHoverThickness = 10` has it widen towards the content under the pointer, on a spring, and take a press as
far in as it's drawn, and `ScrollbarHover` lights it there. A bar lies over the content; `Scrollbars(gutter: true)`
(code, a document) keeps a strip for it, so the content is laid out and clipped short of the bar. A single-line field is as an `<input>`: it clips its text, and what it
holds doesn't widen it past the room it is given (its least width is 0), so a long text scrolls in the field.

Controls:

```csharp
private readonly SliderState _volume = new(0, 100, value: 40, step: 1);   // app state, like a TextEditor

Checkbox("Wrap long lines", _wrap, ToggleWrapCommand);
Switch("Dark panels", _dark, ToggleDarkCommand);
Slider(_volume).Grow();                             // sets _volume.Value; no command needed
Slider(_volume, VolumeCommand).Grow();              // each step, and as it's let go: if (!_volume.Held) { Save(); }
Button("Save", SaveCommand, ButtonKind.Primary);    // Standard, Primary, Destructive, Link or Ghost
using (RadioGroup(label: "Size"))
{
    for (int i = 0; i < Sizes.Length; i++)
    {
        Radio(Sizes[i], i == _size, PickSizeCommand(i), id: i);
    }
}
Button(Icons.Back, "Orders", BackCommand);          // an icon before the text; Icons has the stock ones
using (ListBox(label: "Orders"))                    // one Tab stop: Up, Down, Home, End move and select
{
    for (int i = 0; i < _orders.Count; i++)
    {
        using (ListItem(i == _selected, PickOrderCommand(i), id: _orders[i].Id))
        {
            Text(_orders[i].Customer);
        }
    }
}
using (Row().Tooltip("Font used by the editor").OnClick(OpenFontCommand))
{
    Text(Fonts[_font]);
    if (_fontOpen)                                       // a popup is described only while it is open
    {
        using (Popup().OnDismiss(CloseFontCommand))
        {
            for (int i = 0; i < Fonts.Length; i++)
            {
                Text(Fonts[i], id: i).OnClick(PickFontCommand(i));
            }
        }
    }
}
```

A popup is anchored to the element it is described in. It is placed after layout, below it by default
(`Popup(PopupPlacement.Start)` and so on for other sides), and kept in the window. `UiApp` adds the
tooltip bubble itself, below its element with its left edge where the pointer rested, as a browser's title, so a
wide row's isn't far off at the row's left edge; on an element taller than 48 px it goes just below the pointer. A
picture goes in it with `.TooltipImage(_thumb)`, fitted in a 160 px square (`.TooltipImage(_thumb, 120)` for
another), a `.Tooltip("cat.png")` beside it its caption: an image file's thumbnail in a file list, the image an
`ImageSource` the app keeps. An app's own timers are asked for in its renders
(`At`, `RenderAt`, `RenderNextFrame`); `NextTimer` is sealed so that tooltip timing can share it, and a timer's
command runs as a click's does, an `await` in it coming back on the app's thread with the window rendering after it.

For a 2D drawing, a 3D viewport or custom shaders, use
`GpuSurface(static () => new ModelView(), camera, animate: true, label: "Model preview").Size(480, 320)`.
The app implements `IGpuSurface` using the active renderer's native handles.
See [Drawing into a GPU surface](gpu-surfaces.md).

Images and disabled controls:

```csharp
private readonly ImageSource _photo = ImageSource.Load("photo.jpg");       // decodes on a worker; keep it in a field
private readonly ImageSource _logo = ImageSource.Load("logo@2x.png", density: 2);

Image(_photo, label: "Harbour at dusk").Width(300).Radius(12);        // height follows the aspect ratio
Image(_photo, label: "Thumbnail").Width(120).Height(80).Fit(ImageFit.Cover); // Contain (default), Cover, Fill, None
Image(_sprite, label: "Player").Width(320).Pixelated();               // enlarged with sharp pixels, not smoothed
Image(_logo).Decorative();                                                   // decorative: no name needed
Button("Save", SaveCommand).Disabled(!_dirty);                               // no clicks, focus or AT actions; dimmed
using (Column().Disabled(_busy)) { /* the whole group is off */ }
Checkbox("Reviewed", task.Done, ToggleCommand(task.Id)).ReadOnly();              // no input, not dimmed; read-only
```

An image measures as an empty box until it has decoded, then the window lays out again by itself. A file
that is missing or isn't an image draws nothing; `_photo.Error` says why and the dump shows `failed`.
An app that loads an image or sets an icon decodes every format by default; one that does neither has no decoder in
its published executable. Set `<CushtyImageFormats>png;jpeg</CushtyImageFormats>` to leave out those yours doesn't use. The other choices are `webp`, `gif`, `bmp`, `qoi`, `tga` and
`dds`. PNG and SVG are always included. Save SVG text as paths. A format left out fails with an `Error`
that says how to add it.

For a single 2D DDS texture in BC1, BC3 or BC7 (including DXT1 and DXT5), you can give the size in physical
pixels at which you plan to draw it. Both loaders pick the smallest mip that covers that size. Without a
size they use the full image. Other formats ignore the hint.

These pictures stay compressed in the GPU's memory, where BC1 takes an eighth of the room and BC3 and BC7 a
quarter. A GPU that can't read them, and a browser, gets them unpacked, where several large ones at once can be
drawn softer.

```csharp
ImageSource portrait = ImageSource.FromEncoded(bytes, width: 160, height: 200);
ImageSource logo = ImageSource.Load("logo.dds", width: 96, height: 64, density: 2);
```

`PixelWidth` and `PixelHeight` always describe the original picture. `Size` divides those dimensions by
`density`. Keep the input bytes unchanged until loading finishes. PNG export and clipboard copies use
the selected mip's resolution.

Direct3D 11 uploads the selected blocks directly and keeps them for device recovery. `BlockBytes` reports
their size. Other renderers decode the same mip to RGBA on a worker. A mip over 8 MiB or over four times
either requested dimension uses the regular RGBA atlas on every renderer, and so does a picture drawn at less
than half its mip's size, which stays smooth that way. Give the size you draw it at to keep the saving.

<a id="web-pages"></a>
Web pages, drawn by the browser engine the system has (WebView2 on Windows, WKWebView on macOS, WebKitGTK
on Linux; CushtyUI ships none):

```csharp
private readonly WebViewState _web = new("https://cushtyui.test/");    // or new() and _web.ShowHtml(html)

WebView(_web, ChangedCommand).Grow();       // ChangedCommand runs when its address, title, loading or history change

[Command]
private void Changed()
{
    while (_web.TryTakeMessage(out string text)) { /* what the page sent: text, parsed, never run */ }
}
// _web.Navigate(address), GoBack(), GoForward(), Reload(), Stop(), PostMessage(text), RunScript(js);
// _web.Address, Title, IsLoading, CanGoBack, CanGoForward, Error, Status, Problem read back
// _web.AllowNavigation = address => ...;   // false cancels; _web.NewWindow = address => ... (true: the app took it)
```

In the page, `cushtyui.postMessage(text)` sends the app a message and `cushtyui.addEventListener('message', e => ...)`
hears `PostMessage`'s. The page is untrusted: it shows http, https, about and data addresses, `file:` only with
`new WebViewSettings { Files = true }`, and an app's own schemes (`Schemes = ["myapp"]`) go to `AllowNavigation`
and nowhere else; a link the page opens in a new window goes to the system's browser when the person clicked it and
`Links.CanOpen` passes it, and a download is cancelled unless `Downloads`. `Scripts`, `DevTools`, `ContextMenu`,
`Dark` (the app's light or dark by default) and `DataFolder` (`%LOCALAPPDATA%\<app id>\WebView2`) are the rest.

The app draws over a page as over anything else: menus, a dialog and the scrim that dims the page, shadows, pinned
elements. On Windows and macOS, glass over a page blurs the app under it, not the page. Tab goes into the page and out
at its ends, a key the window binds (a `Shortcut`) reaches the window from inside it, and a press outside gives the
keyboard back. Where there's no engine (Android and the web among them) the element says why and the app goes on.
Headless, it shows its address and starts nothing; an app that never shows one keeps none of it (2 KB in the Notes
app's NativeAOT executable).

On Windows the page is a layer between two of the window's in the system's compositor, and its corners, opacity,
clips and transforms are the element's, springs too. The runtime is found in the registry (or
`WEBVIEW2_BROWSER_EXECUTABLE_FOLDER`) and called with no loader DLL. With a renderer other than D3D11 the page is a
child window, cut round what covers it: its corners are square, a scrim doesn't dim it and it doesn't fade.

On Linux each frame of WebKitGTK's is drawn by the window's Vulkan renderer as any image, clipped, rounded and faded
as the element is, on Wayland and X11. It needs WebKitGTK installed (6.0, 4.1 or 4.0) and a window drawn with Vulkan,
not OpenGL ES.

On macOS (12 or later) the page is a `WKWebView` placed on the element in the window's own view, between the
window's Metal layer and a second one over it where the app draws what comes after the page (popups, a dialog's
scrim, shadows), so they dim and fade over it as over the rest; with the same Tab order, focus, menus, downloads, sign-in, certificates, find, zoom, print, PDF,
cookies and the app's own address (`cushtyui-app://app/`). WebKit is opened only when a page is first shown. What the
Mac can't do: `SetMuted` and the audio state (WebKit has no call for them); location, notification and clipboard
asks (it answers them itself); `Find` counts its matches by a script in the page, and the active one as the
person steps; the page's corners and a fade are not followed, only where its rectangle moves.

Context menus and shortcuts:

```csharp
Button("Save", SaveCommand).Shortcut(Keys.S, KeyModifiers.Ctrl);             // Ctrl+S sends the click
Shortcut(Keys.N, KeyModifiers.Ctrl, NewCommand);                             // no element needed
Shortcut(Keys.Delete, DeleteCommand);                                        // a key alone; a field typed in keeps it

using (Row(id: i).OnClick(OpenCommand(i)).OnContextMenu(MenuCommand(i)))
{
    Text(_subjects[i]);
    if (_menuFor == i)                                    // right click, Menu key or Shift+F10 ran Menu(i)
    {
        using (ContextMenu().OnDismiss(CloseMenuCommand))   // at the pointer or the focus
        {
            Text("Archive").OnClick(ArchiveCommand(i)).Shortcut(Keys.E);   // only while it is open
            Text("Delete").OnClick(DeleteCommand(i)).Shortcut(Keys.Delete);
        }
    }
}
```

Choosing an item closes the menu: once the item's command has run, a menu still open is sent its `OnDismiss`. A
`MenuCheck` leaves it open, to tick several, and its command closes it if one is all there is to choose (`_menuFor = -1`).

A press outside a context menu closes it and goes on to what it's on, so a right click on another row opens
that row's menu and a left click opens the row, each in one click; a press outside a menu beside its opener (a
menu button's, a menu bar's) only closes it.

A shortcut fires once per press, never from a disabled element, and a focused text field keeps its keys
(only chords with Ctrl, Alt or Meta, or F-keys, get past it). The dump shows `shortcut=Ctrl+S` and the
screen reader gets it as the action's key binding.

Menu bars, dialogs and segmented controls:

```csharp
using (MenuBar())                                                     // F10 focuses it; arrows move along it
{
    using (MenuTitle("File", _menu == 0, ToggleMenuCommand(0)))
    {
        if (_menu == 0)
        {
            using (Menu().OnDismiss(CloseMenuCommand))
            {
                var save = new KeyChord(Keys.S, KeyModifiers.Ctrl);
                MenuItem("Save", SaveCommand, save, _saveIcon);       // a VectorPath; "Ctrl+S" at the right
                MenuCheck("Wrap", _wrap, ToggleWrapCommand);          // its label lines up with Save's
                MenuSeparator();
                using (SubMenu("Theme", _sub, ToggleSubCommand))      // opens on a rest
                {
                    if (_sub)
                    {
                        using (Menu(PopupPlacement.End).OnDismiss(ToggleSubCommand))
                        {
                            MenuCheck("Dark", _dark, PickDarkCommand, role: Role.RadioMenuItem);   // one of several
                        }
                    }
                }
            }
        }
    }
}
Shortcut(Keys.S, KeyModifiers.Ctrl, SaveCommand);                     // for when the menu is closed

using (MenuButton(_agent, _picking, TogglePickerCommand))              // a label and a chevron; a picker
{
    if (_picking)
    {
        using (Menu(PopupPlacement.Above).OnDismiss(TogglePickerCommand))
        {
            MenuItem("Build", AgentCommand(0));
        }
    }
}

using (Segmented(label: "View"))                                      // one Tab stop; a pill slides to the pick
{
    for (int view = 0; view < Views.Length; view++)
    {
        Segment(Views[view], _view == view, PickViewCommand(view), id: view);
    }
}

if (_asking)                                                          // modal: a scrim blocks the window behind
{
    Confirm("Discard changes?", "They will be lost.", "Discard", DiscardCommand, CancelCommand,
        ButtonKind.Destructive);                                      // destructive: Cancel is the default
}
```

On a Mac a `MenuBar()` shows in the system's menu bar, between the app's menu and Window. What CushtyUI's own menus
there say is English until `DesktopOptions.MacMenuWords` gives the app's words for it:

```csharp
new DesktopOptions
{
    MacMenuWords = english => english switch
    {
        "Quit {app}" => "Quitter {app}",
        "Edit" => "Édition",                                          // its own menu of that name takes the place
        _ => null,                                                    // left in English
    },
}
```

A command that asks and then goes on awaits `Ask`, which shows the same dialog with nothing for the page to describe
or keep. Cancel and Escape are false; several asked at once show one after another:

```csharp
[Command]
private async void Remove(Item item)
{
    if (await Ask($"Remove {item.Name}?", "It can't be undone.", "Remove", ButtonKind.Destructive))
    {
        _items.Remove(item);
    }
}
```

`Dialog()` is the general form: a card over a scrim, with `OnDismiss` for Escape and `.Default()` on the
button Enter presses. A screen reader hears it named by its `label:`, or else by the `DialogTitle(...)` inside it.
Opening it focuses its first line field, or else the default button, and closing it gives
the focus back, to what opened the menu when a menu's item opened it. Escape in a field inside a dialog closes the dialog. Outside a dialog, `.Default()` marks the
button Enter presses in its window while no dialog or popup is open: the OK of a window used as a dialog.
`MessageBox(title, text, ok)` is the one-button helper. A picture looked at alone or a page of
settings covers the window to its edges: `Dialog(label: "Photo").FillWindow()`. A key moving the focus in a menu or a list clears
the hover of what the pointer rests on until the pointer moves, so only what Enter takes is lit. Screen readers get a menu bar, menus, check menu
items, a dialog or alert named by its title, and the default button.

A sidebar that closes is a `Drawer`: the panel, then the page, in its `using`. Wide, the page widens on a spring as
the panel slides away; under `overlayBelow` the panel starts closed and opens over the page, with a shade that closes
it, as Escape does. `DrawerButton` opens and closes it, read as expanded, with Ctrl+B (⌘B on a Mac):

```csharp
readonly DrawerState _drawer = new(width: 260, overlayBelow: 1000);  // the wide window's choice is kept

[Command] void ToggleDrawer() => _drawer.Toggle();

DrawerButton(_drawer, ToggleDrawerCommand);                           // in the title bar, after WindowButtons(Start)
using (Drawer(_drawer, ToggleDrawerCommand))
{
    using (Column(role: Role.Navigation, label: "Pages")) { ... }    // the panel
    using (Content("Inbox")) { ... }                                  // the page beside it, or under it when narrow
}
```

Splitters, trees and tables:

```csharp
readonly SplitState _split = new(position: 260, minFirst: 160, minSecond: 320);
readonly TreeState _folders = new();
readonly TableState _table = new(new TableColumn("Name", 280), new TableColumn("Size", 110, Align: TextAlign.End));

using (Split(_split, SplitMovedCommand))                              // a divider between the two panes
{
    TreeView(_folders, _rows, _rowCount, TreeChangedCommand);         // _rows: the open folders, flattened
    using (Container table = Table(_table, _files.Length, TableChangedCommand))  // or none: no sort or selection to hear
    {
        foreach (int r in table.RowsOnScreen)                         // only the rows near the viewport
        {
            using (TableRow(_table, r))
            {
                Text(_files[r].Name);                                 // one element per column
                Text(_files[r].Size);
            }
        }
    }
}

[Command]
private void TreeChanged()                                            // what the user asked for
{
    if (_folders.Action is TreeAction.Expand or TreeAction.Collapse) { /* open it, flatten again */ }
}

[Command]
private void TableChanged()
{
    if (_table.Action == TableAction.Sort) { /* sort by _table.SortColumn, SortDescending */ }
}
```

The app keeps its data; the tree and table keep the selection, the column widths and the sort shown, and
say in `Action` and `Target` what a command is about. The divider drags and takes the arrow keys;
`Split(_split, SplitMovedCommand).Direction(Axis.Column)` splits down the page, one pane over the other. The tree
is one Tab stop: arrows move, Right opens or steps in, Left closes or steps out, typing finds a row.
Its rows take a right click and a drop through the tree: `TreeView(...).OnContextMenu(MenuCommand).OnDrop(DropCommand)`,
with `_folders.MenuRow` the row the menu is for (the Menu key's too) and `_folders.DropRow` the one under the drag, which
shows it, each -1 under the rows. A table does the same: `Table(...).OnContextMenu(MenuCommand)`, and `_table.MenuRow` in the
command. A tree whose rows hold more than an icon
and a name is opened, as a table is, each row drawing its indent and arrow and the page the rest:

```csharp
using (Container tree = TreeItems(_folders, _rows, _rowCount, TreeChangedCommand))
{
    foreach (int row in tree.RowsOnScreen)
    {
        using (TreeItem(_folders, row).Draggable(_rows[row].HasChildren ? null : _rows[row].Id))  // null: stays put
        {
            Text(_methods[row]).TextColor(Colors.Success);
            Text(_rows[row].Label).Grow();
        }
    }
}
```

The
table selects with Ctrl and Shift as a file manager does (Ctrl+Shift+click adding the range to what is selected, a
double click opening its row whatever is held), and with a box dragged from a row (anywhere but a
control in it) or from under the rows, which scrolls them at their edge and adds to the selection with Ctrl
(`TableState.SelectionBox`, on by default; a row the app drags itself keeps its drag, so drag files out from the
name cell). `TableState.Boxing` is true while a box is held, and letting it go sends a `Select` with it false, so
work a row's focus starts (a preview) can wait for the row the box ends on. `TableState.IsSelected(row)` says whether
a row is selected, `SelectedCount` how many are. From a command, `Focus("table", row)` (the table's id, or a tree's)
selects that row alone, scrolls it into view and gives it the keyboard focus: a row just added, or the next one after a
delete. `TableState.Choose(row)` selects it the same but leaves the focus where it is, for a list that changes as a
search box is typed in. Neither sends the table's command. `TableState.FocusRow` is the row the keyboard is on; set it
to move there with the selection left as it was. The table sorts by a title's click and
resizes by a title's edge, a double click on the edge fitting the column to its title and the cells of the rows built
(`TableAction.Resize`), or with `TableState.EdgeDoubleClick = EdgeDoubleClick.Reset` putting back the width it
was made with. With `TableState.MovableColumns` set, a title dragged sideways moves its column, the cells
following it while it's held, and sends `TableAction.MoveColumn`; the app still describes each row's cells in the
order of the columns, and `TableState.ColumnOrder` (and `MoveColumn(column, place)`) says where each is shown. With
`ScrollSideways`, `TableState.PinnedAtStart` and `PinnedAtEnd` hold that many columns at each side as the rest
scroll under them, as a spreadsheet's frozen columns. `TableState.Striped` lays `Theme.Stripe` over every other
row, and `TableState.Density` (`Compact`, `Standard`, `Large`) sets the rows' height, 24, 28 or 40 px, with the
header's height and the cells' padding following it. With `TableState.CellSelection` it chooses cells, as a
spreadsheet does: a click picks the cell under it, Left and Right move across the columns in the order they're shown
and Up and Down along the rows, and the chosen cell (`FocusRow`, `FocusColumn`) is filled and has the focus ring
round it in place of its row; one row is selected, the cell's. For a list read a page at a time, set
`TableState.MoreToLoad`: when the rows on screen come within `LoadAhead` (20) of the last, the table sends
`TableAction.LoadMore` once for that count, with `Loading` set and a row with a spinner after the last; the app
fetches the next rows, raises the count and sets `Loading` false, and `MoreToLoad` false when there are no more.
A sortable title's tooltip says "Sort by Name", or its `TableColumn.Tooltip` (`""` for none). Space selects
the focused row alone, or toggles it with Ctrl or with `TableState.SpaceToggles` set. With `TableState.TypeAhead` set, letters typed choose the row they name,
looking from the row after the focused one, and a row out of view is scrolled to the middle. Screen readers get a separator with a value, a tree
of items with levels, and a table of rows and cells with column headers.

Toasts, banners, expanders, combo boxes and chips:

```csharp
readonly ToastState _toasts = new();
readonly ComboState _country = new();                              // new(mustMatch: true): only a suggestion
readonly ChipState _to = new();
readonly string[] _countries = [...], _people = [...];              // all of them: the list shows what holds the text

if (_offline)
{
    Banner(NoticeKind.Warning, "You're offline.", HideBannerCommand);
}
if (_syncFailed)
{
    using (BannerWithContent(NoticeKind.Error, "Sync failed.", HideBannerCommand))
    {
        Button("Retry", RetrySyncCommand);
    }
}
using (Expander("Advanced", _advanced, ToggleAdvancedCommand))
{
    Checkbox("Use a proxy", _proxy, ToggleProxyCommand);
}
ComboBox(_country, _countries, CountryCommand, "Country", label: "Country").Width(260);
ChipField(_to, _people, ToCommand, "Name or address", label: "To").Width(420);
Toasts(_toasts, ToastCommand);                                        // last: a stack in the window's corner

[Command]
private void Country()
{
    if (_country.Event == ComboEvent.Picked) { /* _countries[_country.Picked], or _country.Value */ }
}

[Command]
private void SendMail() => _undo = _toasts.Show("Message sent.", NoticeKind.Success, "Undo");

[Command]
private void Toast()
{
    if (_toasts.Event == ToastEvent.Action && _toasts.Target == _undo) { /* put it back */ }
}
```

Toasts time out, but not while hovered or focused; F6 reaches them, and errors stay. They stack in the bottom right
corner, newest last, or where a chained `Pin` says: `Toasts(_toasts, ToastCommand).Pin(Align.End, Align.Start, 0,
96)` stacks them down from the top right, under 96 px of title bar and toolbar. Banners and toasts are
read as a status or a notification (an alert for errors) and announced without taking the focus. Use `Banner`
for a standalone message and `BannerWithContent` in a `using` block for actions or custom content. To supply
the banner's own words, omit `text:` and put a `Paragraph` first in the block. Its words name the banner and take
the room the actions leave. An expander's
body springs open and shut; `Accordion()` holds several. The combo box and chip field keep the focus in
their text while Down, Up and Enter work the list (`descriptions:` puts what each suggestion is for beside it,
4480m with "4480 MB (DVD)", as a datalist's labels do). Their list shows the suggestions that hold the typed text; with `Filters = false` on the
state it shows what it's given, for an app that looks them up itself on `ComboEvent.Edited`. Chips wrap onto more lines as the box fills, and
`.WrapItems()` does the same for any row, each line placed by its `Justify` as CSS's `flex-wrap` does;
`.WrapItems(Wrapping.Balanced)` fills its lines evenly, so seven tiles that fit six to a line go four and three.

A command palette, as an editor's Ctrl+Shift+P: a search near the window's top and the commands it finds, best
first, their matching letters bold, each with its group and shortcut.

```csharp
readonly PaletteState _palette = new();
readonly PaletteCommand<Command>[] _commands;                      // made once: the palette keeps the list

_commands = [new("Bold", ToggleBoldCommand, "Format", new KeyChord(Keys.B, KeyModifiers.Ctrl)),
             new("Paper: Sepia", PaperCommand(1), "View", Keywords: "background")];

Shortcut(Keys.P, KeyModifiers.Ctrl | KeyModifiers.Shift, OpenPaletteCommand);
CommandPalette(_palette, _commands, ClosePaletteCommand, "Search commands");   // nothing while closed
// Its look, each left out as it is: new PaletteStyle { Width = 680, RowHeight = 32, FieldRule = Colors.Border }.
// Theme.KeyCaps draws shortcuts as a cap a key, here, in menus and in tooltips (which name an element's Shortcut).
// Listing files or headings rather than commands, it says so (each left out says commands):
// words: new PaletteWords { Name = "Files", Search = "Search files", NoMatches = "No files match" }.

[Command]
private void OpenPalette() => _palette.Open();

[Command]
private void ClosePalette() => _palette.Close();                  // Escape or a press outside
```

The text keeps the focus while Up and Down move through the list, and Enter or a click takes a command: the
palette closes and sends its `Run`. A command is found by its name's letters in order, the whole query at a
word's start first, then its `Keywords` and `Group` after every name. With nothing typed, the five taken lately
come first, "recently used". `PaletteState.Score(text, query)` is the ranking, for a search of the app's own.

A search in place, its results listed below the field rather than in a dialog (a sidebar's search):

```csharp
readonly ResultsState _results = new();

using (Results(_results).Grow())                                  // the keys in it go to the results first
{
    SearchField(_query, "Search pages").OnChange(SearchCommand);
    using (ResultList(label: "Search results").Grow().ScrollY())
    {
        foreach (Match match in _matches)
        {
            Result(_results, match.Name, OpenCommand(match.Id), match.Icon, id: match.Id);
        }
    }
}
```

The field keeps the focus: Down and Up light a result, Enter takes the lit one as a click would, and typing lights
the first, so Enter takes the best, also when the results come renders later (a search that waits, then runs). A
result `.Disabled()` is passed over. A result takes no focus of its own, and a screen reader hears the lit one as
the list's selected option. Headings between results are the app's own, `Text(...).Decorative()`.

A rich-text editor:

```csharp
readonly RichTextState _body = RichTextState.FromHtml(draft);      // app-owned, like a TextEditor

RichTextEditor(_body, BodyCommand, LinkCommand, style, "Message", label: "Message").Grow();
using (Row().KeepsFocus())                                         // presses here leave the caret in the body
{
    bool bold = _body.MarkState(RichMark.Bold) == RichMarkState.On;
    Text("B").OnClick(BoldCommand).Checked(bold);
}

[Command]
private void Bold() => _body.ToggleMark(RichMark.Bold);

[Command]
private void Link()
{
    if (_body.LinkAction == RichLinkAction.Edit) { /* Ctrl+K: ask for an address, then */ _body.SetLink(address); }
}

[Command]
private void Send() => Send(_body.ToHtml(), _body.ToPlainText());
```

The document is paragraphs, headings at six levels, rules, bullet, numbered and task items with levels, quotes
and code blocks, with bold, italic, underline, strikethrough, inline code and links. It is kept flat, so typing allocates nothing. Enter splits
a block and leaves an empty list item; Shift+Enter breaks the line; Backspace joins, outdents or leaves the
list; Tab and Shift+Tab indent only in a list. Copy puts HTML beside plain text on the clipboard, and paste
takes HTML first (Ctrl+Shift+V takes plain text). Screen readers get the text's attributes and its links.
`Markdown(document)` shows a `MarkdownDocument` read-only; `Markdown(document, LinkCommand)` makes each link
a Tab stop that a click or Enter follows, its address in `document.LinkClicked` (`RichText(state, link)` and
`MarkdownTable(table, link)` do the same). `Markdown(document, codeBlocks: DrawBlock)` offers each fenced code block
to the page first: `bool DrawBlock(MarkdownPart part)` draws in its place with the usual calls (a diagram for a
`mermaid` block, from whichever library or layout the app picks, or its own) and returns true, or returns false,
having drawn nothing, to show it as code, as every block is without it. Keep the method in a field
(`_drawBlock = DrawBlock`) so a render doesn't make a delegate. Headings read as headings with their level, lists as lists of items
by depth and a quote as a block quote. `document.LoadImage = address => ...` gives the document its images (the
image, or null for its text): a paragraph of only images, a logo or a row of badges, is drawn as them, each its own
size up to the text's width, and one inside a link follows it; an image's text, amid text or not loaded, is a link to
its address. Reference links and images,
`[text][label]`, `[text][]`, `[label]` and `![text][label]`, take their address from a `[label]: address` line,
which isn't drawn. HTML in the Markdown is read as a forge reads it:
`<a href>` is a link, `<img src alt>` an image, `<b>`, `<i>`, `<code>`, `<kbd>` and `<br>` mark the text, a
`<script>` or `<style>` goes with what it holds, `align` on a `<p>`, `<div>` or `<h1>` to `<h6>` that starts a
paragraph aligns it (`<h1>` making it a heading), `width` and `height` on an `<img>` size it, any other tag goes leaving its text, and a `<` starting no tag
(`a < b`) is text.

A reply that streams in is parsed with the document before it, `MarkdownDocument.Parse(text, previous: reply,
streaming: true)`: the blocks before the change are kept as they were, so a step costs what changed rather than the
whole text, and what the end leaves half made (`**bold`, a code span, a link's address, a fence or a table's header)
shows as if made; the finished text is parsed once more without `streaming`. The previous document is given up to the
new one. A document in a scroller of more than 48 blocks, or of more than 160 with each row of a table and line of code
counted as one, draws the blocks near what the scroller shows, the rest standing as space as tall as they were laid out;
every block above the view has been laid out, so nothing being read moves as blocks below it are.

A text field colours stretches of its text, a code editor's highlighting, and a multiline one numbers its lines in a
gutter at its left, the caret's line in the accent colour. Each run names its colour by number, a token's kind, so a
theme change needs no new runs; the field colours its own glyphs by the character each came from, so wrapped, scrolled
and right-to-left text keeps its colours. It draws a wavy line under each of its marks too, what a compiler or a
linter found, in its kind's colour from the theme. Read the runs and marks again when the text changes:

```csharp
TextField(_code, label: "Code")
    .Font(FontId.Monospace)
    .TextColors(_runs, kinds)     // _runs: StyledRun(start, length, look); kinds[look] its colour
    .TextMarks(_marks)            // _marks: TextMark(start, length, NoticeKind.Error), Warning, Info...
    .TextMatches(_found, _at)     // _found: TextMatch(start, length) a search found; _at the current one
    .LineNumbers()
    .Wrap(_wordWrap);             // false: long lines scroll across, the numbers staying at the left
```

`CodeEditor` below does this for code; for a language of your own, fill `_runs` from its lexer. For a long text make
them a `StyledRunList` and read only what was edited: `_code.ChangeSince(version)` says where the text differs from what
it was at a `TextVersion` read before (null: read it all), and `Replace` puts new runs there and moves the later ones.

```csharp
if (_code.ChangeSince(_version) is { } change)
{
    // (start, end) are the lines round change.Start..change.End, and lexed the runs read from them
    int first = _runs.FirstFrom(start);
    _runs.Replace(first, _runs.FirstFrom(end - change.Moved), lexed, change.Moved);
}

_version = _code.TextVersion;
```

`.ReadOnly()`
on the field makes it a code viewer: it is still focused, selected, copied from (without its numbers) and scrolled,
but typing, pasting, cutting, deleting, undo and a drop change nothing, and it draws no caret;
`_code.SetText(...)` still sets it.
The numbers' gutter is added to the padding at the left; `.LineNumbers(on, inPadding: true)` puts it in that padding,
so the text starts in the same place with the numbers shown or not, lined up with a page of the same text beside it
(`.PadStart(48).LineNumbers(_numbers, inPadding: true)`).
A find box beside a field finds the matches itself and gives them to `TextMatches`, highlighted behind the text in the
theme's `Match` colour, the current one twice as strong; selecting the current one (`_code.Select(start, end)`) shows
it too, since a field's selection stays, paler, while the focus is in the find box, as an editor's does.

A long document in a field stays quick: an edit shapes and breaks again only the paragraphs it touched, the glyphs after
it are moved along only as far as they're read, and a field of more than 10,000 glyphs places and sends only the lines
within a screen of what's shown, sending more as it's scrolled. A list of colour runs is compared as bytes each render, half a million of them in well under a millisecond; a
`StyledRunList` isn't compared at all. A letter typed in an 85,000-line (3.4 MB) file in a `CodeEditor` takes about
0.4 ms of the app's thread, and its frame is presented in 2.4 ms. The app holds about 117 MB once the file is open and
87 MB after some seconds at rest.
Glyphs are placed only for the lines read, as a field reads what it draws: `LineGlyphs(first, end)` gives a range of
lines' glyphs, and `Glyphs`, all of them, lays out the whole text. A long text that isn't wrapped (64K characters or
more, as a source file in an editor) is shaped lazily too: its lines are estimated from their characters and each is
shaped when read, taking its real width and height then. A long wrapped text in a field is shaped once to find where
its lines break, and keeps two bytes a character of that, its glyphs shaped again for the lines read: a 20 MB text
takes about 140 MB with its editor's own copy. `ScrollToRow("code", line - 1)` is an editor's Go to line: a field's rows are its text's lines.
It goes to the nearer edge, or the middle. For the top, as an outline jumping to a heading, scroll to where the line is:
`if (LineTopOf("code", offset) is { } top) { ScrollTo("code", top); }`. It counts wrapped lines, and is null until the
field's text, once changed, is laid out.

**A code editor** is `CodeEditor`, a text field with what writing code needs. Its state is the app's, one an open file:

```csharp
private readonly CodeEditorState _code = new(source, "cs");   // text, and the language as a Markdown fence names it

CodeEditor(_code, ChangedCommand, label: "Code").Grow();      // the command is optional
Text($"Line {_code.Line}, column {_code.Column}");            // follows the caret
```

`placeholder: "Start writing"` shows a hint, dimmed, while it's empty.

It colours the code from the theme as it's written, reading again only the lines an edit touched, lights the bracket
that matches the one at the caret, and keeps the indent on Enter, a step further in after an opening bracket (a colon in
Python). Brackets and quotes close as they're opened, are typed over, and go round a selection
(`ClosesBrackets = false` stops it). Every command is one undo, and a method too, for a menu or a toolbar:

| Keys | Method | |
|---|---|---|
| Tab, Ctrl+] | `IndentLines()` | indents the lines selected; Tab with none goes to the next stop |
| Shift+Tab, Ctrl+[ | `OutdentLines()` | takes an indent off |
| Ctrl+/ | `ToggleComment()` | comments the lines out, or back in |
| Alt+Up, Alt+Down | `MoveLinesUp()`, `MoveLinesDown()` | moves the lines |
| Alt+Shift+Up, Alt+Shift+Down | `CopyLinesUp()`, `CopyLinesDown()` | copies them |
| Ctrl+Shift+K | `DeleteLines()` | deletes them |
| Ctrl+M (Ctrl+Shift+M on a Mac) | `TabMovesFocus` | gives Tab back to the focus, so the keyboard isn't kept in |

`IndentSize` is 4 spaces unless set, `IndentWithTabs` uses tabs, `SetText(...)` opens another text with nothing to undo,
and `Editor` is the field's own `TextEditor`. The settings above chain on it as on any field: `.TextMarks(problems)`,
`.ReadOnly()`, `.Wrap()`, and `.TextMatches(found, at)`, which takes the place of the matching brackets while there's a
find. Two editors given the same state (a split view of one file) show one text, with one undo and one caret between
them; each scrolls on its own. An edit of your own is `_code.Editor.Replace(start, length, text, anchor, caret)`, one undo that leaves the
selection from `anchor` to `caret`.

Spellchecking:

```csharp
var checker = new SpellChecker();                                  // the session's language; or ("en_GB", "de_DE")
checker.LearnedWordsFile = Path.Combine(configDir, "words");       // Add to dictionary writes here
_ = checker.LoadAsync();                                           // off the app thread; squiggles follow
Spelling = checker;                                                // on the app (UiApp)

TextField(_subject).Spellcheck();
RichTextEditor(_body, BodyCommand, LinkCommand).Spellcheck(_prefs.Spelling).OnContextMenu(ContextCommand);

[Command]                                    // the right-click menu: a right press puts the caret on the word first
private void Context() => _wrong = _body.SpellingAt(_body.Caret);       // the word, where it is, its suggestions

[Command]
private void Suggestion(int pick) => _body.ReplaceSpelling(_wrong!.Value, _wrong.Value.Suggestions[pick]); // one undo

[Command]
private void Learn() => _checker.Learn(_wrong!.Value.Word);           // every field drops the squiggle
```

`SpellChecker` reads the Hunspell dictionaries the desktop already has (`/usr/share/hunspell`), or ones an app
ships, in C# with no native library. On Windows, which keeps none, a language with no dictionary file is checked by
Windows' own spelling service, the languages Settings › Language has installed, with no allocation a word. It agrees with libhunspell on every word tried. Only the words an edit
touches are checked again; the word being typed is left alone until the caret leaves it; words with digits,
addresses, paths, code names and code are skipped. Misspelled words get a wavy line in the theme's `SpellError`
colour and read as `invalid:spelling` to screen readers. `ISpellChecker` lets a platform's own checker stand in.

Drag and drop:

```csharp
for (int i = 0; i < items.Count; i++)
{
    Command drop = DropOnCommand(i);
    ColorF fill = IsDragOver(drop) ? Colors.Accent : Colors.Surface;  // highlight the row under the drag
    Text(names[i], id: items[i]).Fill(fill).OnClick(OpenCommand(i))   // a press that doesn't move still clicks
        .Draggable(items[i])                                          // the payload: the app's own id
        .OnDrop(drop);
}
if (Drag.Active && !Drag.External)                                    // follows the pointer, never hit
{
    using (DragPreview().Width(Drag.SourceSize.X).Height(Drag.SourceSize.Y).Opacity(0.85f))
    {
        Text(names[(int)Drag.Payload]);
    }
}
Box().Width(200).Height(100).OnFileDrop(AttachCommand);               // files or text from other apps
OnFileDrag(enter: ShowHintCommand, leave: HideHintCommand);           // such a drag coming into the window and going
Dialog(label: "Add files").OnFileDrop(AddCommand);                    // a dialog takes them on its scrim too

[Command]                                                            // Drag still describes the drop
private void DropOn(int row) => Move((int)Drag.Payload, Drag.InUpperHalf ? row : row + 1);

[Command]
private void Attach()
{
    foreach (string path in Drag.Files)
    {
        Attach(path);
    }
}

[Command]                                                            // on a text field: where in its text it landed
private void DropIntoNotes()
{
    _notes.MoveTo(Drag.TextIndex);
    _notes.Insert(Drag.Text);
}
```

Dragging near the top or bottom of a scroll view scrolls it. Escape or a release outside every target
cancels, and disabled elements are neither sources nor targets. The dump shows `draggable` and `drop`.

Files and text go out to other apps too, as a file manager drags files: while an `OnDrag` is held, its command
hands the press to the system, which draws the drag until the release. The element's drag hears a release given up
(`Cancelled`), the app hears nothing more of that press, and the ended command comes, on the app's thread, with
what the target did:

```csharp
[Command]
private void DragName(int row)
{
    if (_nameDrag.Phase == DragPhase.Move && _nameDrag.Travel >= 6)
    {
        DragOutData files = DragOutData.FromFiles(_paths[row]) with
        {
            Actions = DragOutActions.Copy | DragOutActions.Move,      // the target picks; Copy alone by default
        };
        DragOut(files, DraggedOutCommand);                             // false where the platform can't
    }
}

[Command]
private void DraggedOut()
{
    if (DragOutAnswer == DragOutResult.Moved)                         // Copied, Moved or Cancelled
    {
        Refresh();
    }
}
```

Files go as `text/uri-list` and, as `file://` addresses, as text too; `DragOutData.FromText` carries text alone.
It works on Wayland and X11; Windows and macOS return false for now, and the system draws no picture of what's
dragged. `CanDragOut`, in a render or a command, says whether a drag out can begin before any files are
prepared for one. Headless, a drag out is recorded in `host.WindowControls.DragsOut`, and `End(result)`
ends it; `host.WindowControls.CanDragOut = false` tries a system with none.

Windows and file dialogs:

```csharp
[Command]                  // another window running its own app, on the same app thread
private void OpenSettings() =>
    OpenWindow(new SettingsApp(this), new WindowOptions { Title = "Settings", Width = 300, Height = 200 });

[Command]                  // modal: this window takes no input until it closes
private void AskDelete() =>
    OpenWindow(new ConfirmApp(), new WindowOptions { Title = "Delete?", Modal = true });

[Command]                  // the answer comes back to the line after the await, on the app's thread
private async void OpenFiles()
{
    var dialog = new FileDialog
    {
        Kind = FileDialogKind.Open,
        AllowMany = true,
        Filters = [new FileFilter("Images", "png;jpg")],
    };
    FileDialogResult answer = await ShowFileDialog(dialog);
    foreach (string path in answer.Paths)  // empty if cancelled
    {
        Load(path);
    }
}
// To save: new FileDialog { Kind = FileDialogKind.Save, FileName = "report.csv" }, the name suggested; Location is the
// folder any of them starts in. answer.Path is where to write, null if cancelled.
// ShowFileDialog(dialog, OpenedCommand) runs a command with the answer instead, read there as FileDialogAnswer.

[Command]
internal void Applied() { }

// in SettingsApp, talk to the main window's app
[Command]
private void Apply()
{
    main.Post(main.AppliedCommand);   // delivered after this batch
    CloseWindow();
}
```

What the window shows is its content, one a window: `Content("Inbox")` is a column that fills the room it's given and
takes the chain as any (`using (Content(folder.Name).Pad(24).Gap(12))`), the window's main landmark for a screen
reader, named after it, and the window's title, in its title bar and the task switcher. An app that shows one page at
a time places the page (`Place(_inbox)`, a `Page`) and each page has its own `Content`, so the title follows the
page; a render with none gives the window back its `Title`. `WindowTitle(text)` alone renames the window without a
landmark (a dirty marker on a document's name). A second `Content` in one render is CUSHTY016 (one in an if and one in its else, or in two cases, is a page
showing one or the other), and one anywhere in the window `check`'s `two-content`. A mouse's side buttons
come as the keys `Keys.BrowserBack` and `Keys.BrowserForward`, as a keyboard's Back and Forward keys do, so
`Shortcut(Keys.BrowserBack, BackCommand)` takes both, a focused text field too.

Closing a window asks its app (`OnCloseRequested(ui, reason)`) and closes the windows it owns; closing the main
window quits, or with `DesktopOptions.QuitWhenLastWindowCloses` closing the last one does. `OnClosed(UiContext ui)` is
called once it has.

An `async void` command still running as its window closes, such as a save, carries on. When the app quits, the windows
go at once and the process waits up to 5 seconds for such commands, then ends. End a loop of your own (a poll each
second) from `OnClosed`, or it takes all 5. For work that may take longer, keep the window open until it's done, as
below. A task nothing awaits isn't waited for: give it to `TrackWork(task)`.

**Asking before a window closes.** Answer false, show a dialog, and close from its button: `CloseWindow()` asks nothing.

```csharp
public override bool OnCloseRequested(UiContext ui, CloseReason reason)
{
    _asksToClose = _unsaved;
    return !_unsaved;                                    // false keeps it open, and renders again
}

protected override void Render()
{
    // ...
    if (_asksToClose)
    {
        Confirm("Discard your changes?", "They aren't saved.", "Discard", DiscardCommand, KeepCommand,
            ButtonKind.Destructive);
    }
}

[Command]
private void Discard() => CloseWindow();

[Command]
private void Keep() => _asksToClose = false;
```

A test plays the close button with `host.RequestClose()`.

Shadows, gradients and icons:

```csharp
static readonly VectorPath Check = VectorPath.Parse("M4 12l5 5L20 6").WithStroke(2.5f, LineCap.Round, LineJoin.Round);

ColorF from = done ? Green : White;
ColorF to = done ? Teal : Grey;
var shadow = new BoxShadow(0, done ? 12 : 2, done ? 28 : 6, new ColorF(0, 0, 0, 0.3f));   // x, y, blur, colour (spread)
using (Row(label: "Done").Pad(16).Radius(12).Shadow(shadow).Animate(SpringSpec.Smooth).OnClick(DoneCommand)
    .LinearGradient(from, to, 135))                                  // CSS angle
{
    Icon(Check).Size(24).TextColor(done ? ColorF.White : Green);
}
Box().Size(90).Radius(45).RadialGradient(ColorF.White, Green);                      // to the corners
Box().Size(90).Radius(45).RadialGradient(Green, Green.WithAlpha(0), RadialExtent.Edges); // a glow with no rim
```

`VectorPath.Parse` takes SVG path data in a 24-unit view box by default (or any `RectF`), with
`FillRule.EvenOdd` if needed; `PathBuilder` builds one in code, and `VectorPath.Circle` and `VectorPath.Rect` are
SVG's `<circle>` and `<rect>`. Icons are drawn in the text colour. An icon of several shapes in colours of its own, a
file-kind icon or an SVG of filled shapes, is `VectorPath.Layered(24, new IconLayer(sheet, paper), new IconLayer(front,
Gradient: new IconGradient(from, to, light, dark)))`, still one `Icon`; make it once, in a field.

Rich and selectable text:

```csharp
using (Column().Gap(8).Selectable())                       // the text inside can be selected and copied
{
    using (Paragraph().Wrap())                             // spans shaped, ordered and broken as one text
    {
        Span("Read the ");
        Span("release notes").TextColor(LinkBlue).OnClick(OpenNotesCommand).Underline();   // an inline link
        Span(" before you ");
        Span("upgrade").Bold().Italic();
        Span($" to {_version}.").FontSize(12);
    }
    Text("A label below it, in the same selection");
}
```

A span starts with the paragraph's font, size and colour and can change any of them, plus underline and
strikethrough. `Span("[1]").Superscript()` and `Span("2").Subscript()` set it at three quarters of its size, a third
of it up or a fifth down, as HTML's `sup` and `sub`, and the line makes room. `Text("Installation").HeadingLevel(2)`
makes text a heading at a level, as `h2`, that a screen reader names and moves between. Each span is its own element: its colour animates, and with `OnClick` it is hovered, focused
and hit only in its own pieces of each line. Selecting text (drag, double-click a word, triple-click a
paragraph, Shift+click, Shift+arrows, Ctrl+A, Ctrl+C) never re-runs the app. One selection runs through the
outermost `Selectable()`, so a paragraph that is `Selectable()` itself in a `Selectable()` reader still selects
on into the next. A click on a link or a control
still goes to it, and a press in the text focuses the `Focusable()` view around it, if any. A press on a button or
anything else outside the text that takes a click, or anywhere in a menu, leaves the selection as it is, so a menu's
Copy reads it; a press on anything else outside the text clears it. Text that is `Role.Decoration` (a list's number,
a menu's shortcut) is drawn, not read, and isn't selected, as a browser's `::marker`.
On Linux a finished selection, here or in a field or rich editor (not a password field), is
offered as the primary selection, and a middle click in a field or rich editor pastes it at the click, as other
Linux apps do. On Windows a middle click over anything that scrolls scrolls it with the pointer, as Windows apps do: a
mark shows where it was pressed, and the farther the pointer goes from it the faster it scrolls that way, until a click,
a key or the wheel (or, held while moved, until it's let go). `MiddleClickScrolls` on the app turns it on or off. A
document that shows only the lines on screen takes Ctrl+A and Ctrl+C itself:
`.Selectable().OnSelectAll(SelectAllCommand).OnCopy(CopyCommand)` sends those for the keys in its text, in place of
selecting what's shown and copying it.

A paragraph of thousands of spans, such as highlighted code, is given as data: a `StyledText` holds the text and
its runs, each `StyledRun(start, length, look)` naming its look by number, and `Paragraph(text, looks)` draws
each run with `looks[look]`, a `SpanLook` of colour, bold, italic, underline and strikethrough read from the theme
each render. Make the `StyledText` when the text or its highlighting changes and give the same one each render:
the paragraph keeps the spans it made from it, so a render costs nothing for them, and a new text, a look changed
or a theme switch makes them again.

**A long text that keeps growing.** A build log, or code as it's written, is laid out again from its first line each
time a line is added, so it gets slower the longer it is. Draw it as several paragraphs and only the last one is laid
out again. `ContinuesText()` on them keeps it one text to the user, who can't tell where one ends and the next starts:

```csharp
private const int LinesInPiece = 64;
private readonly List<StyledText> _pieces = [];          // the last one grows, those before it are finished
private string _last = "";
private int _lines;

private void AddLine(string line)
{
    bool starts = _pieces.Count == 0 || _lines == LinesInPiece;
    _last = starts ? line : $"{_last}\n{line}";
    _lines = starts ? 1 : _lines + 1;
    var piece = new StyledText(_last, []);
    if (starts)
    {
        _pieces.Add(piece);
    }
    else
    {
        _pieces[^1] = piece;
    }
}

protected override void Render()
{
    using (Column().Selectable())
    {
        for (int piece = 0; piece < _pieces.Count; piece++)
        {
            Paragraph(_pieces[piece], [], id: piece).ContinuesText();   // the first has none to continue: no effect
        }
    }
}
```

| | With `ContinuesText()` | Without |
|---|---|---|
| Triple click | selects the whole text | selects one piece |
| Pasted as rich text | one paragraph | a paragraph for each piece |
| Screen reader | reads one text, its blank lines and indents kept | reads each piece as a text of its own |

Most text needs none of this: `Markdown` does it for its own code blocks, a reply that streams in included, and a short
text or one that doesn't change is one paragraph. Paragraphs that are texts of their own, such as an article's or a
chat's messages, don't take it.

- Split at a line break and leave that break out of both pieces, as above.
- Leave no gap between the pieces, and put `Selectable()` on what holds them and a label on the first.
- It joins paragraphs that stand straight after one another. A heading, or a paragraph that takes clicks or keys, stays
  a text of its own.
- In a virtual list only the rows near the view exist, so only those are joined. A `SearchIndex` finds what's in a
  piece, not a match that runs on into the next.

Glyphs are fitted to the pixel grid before they're drawn. On Windows a TrueType font's own instructions do it, at
whole-pixel sizes, run as a grayscale renderer runs them (mostly up and down, so text still sits on subpixel
positions): Segoe UI, Arial or Calibri at 9 to 12 px come out darker and crisper than by light hinting. Elsewhere,
and at fractional sizes, the light auto-hinter does it. `CUSHTY_HINTING=light` or `instructions`, or a `FontLibrary`'s
`Hinting`, picks one; old CJK fonts built from strokes their instructions place always use them.

Transforms and grid:

```csharp
using (Grid().Gap(12).Columns(Track.Px(160), Track.Auto, Track.Fr(1)).Rows(Track.Auto, Track.Fr(1)))
{
    Text("Wide header").Cell(0, 0, columnSpan: 3);                    // 0-based column and row, then spans
    foreach (var card in _cards)                                      // the rest fill the next free cells
    {
        using (Column(id: card.Id)
            .Pad(12)
            .Fill(White).Radius(10).Animate(SpringSpec.Smooth)
            .OnClick(ToggleCommand(card.Id))
            .Rotate(card.Open ? 0 : -6).Scale(card.Open ? 1.1f : 1))  // drawn turned and grown; layout unchanged
        {
            Text(card.Title);
        }
    }
}
```

`.Translate(x, y)`, `.Scale(s)`, `.Rotate(degrees)` and `.TransformOrigin(fx, fy)` work like CSS `transform`:
the element keeps its place in the layout, and everything inside it is drawn, hit and selected through the
transform. With `.Animate` they spring on the render thread. `Columns(3)` is three `Track.Fr(1)` columns; a
child without `.Cell` takes the next free cell row by row, and `.CellSpan(columns, rows)` spans without a place.

## The app's id and icon

```csharp
DesktopHost.Run(new Viewer(), new WindowOptions { Title = "Viewer" }, new DesktopOptions
{
    AppId = "org.example.Viewer",                    // matches org.example.Viewer.desktop
    Icon = File.ReadAllBytes("viewer.svg"),          // PNG, SVG or any image the decoder reads
});
```

`AppId` is each window's app_id on Wayland and WM_CLASS on X11: the desktop matches it to the app's `.desktop`
file for its name and icon in the task bar and groups its windows by it; without it, it's the executable's name.
`Icon` is drawn in the title bar, the task bar and the window switcher of every window the app opens, an SVG at
`IconSize` px square (128 by default), other images at their own size. On Wayland the icon needs a compositor
with xdg-toplevel-icon (KWin has it); where there's none, the `.desktop` file's icon is shown.
A custom frame shows it too: under Breeze, `WindowButtons(TitleBarSide.Start)` puts it where KWin puts its
menu button (ButtonsOnLeft's `M`, first by default), and a click on it opens the window menu below it. libadwaita
and Windows 11 title bars show no icon, and nor does a custom frame under them.

## The window

The window is asked for in one `WindowOptions`, the main one's given to `DesktopHost.Run` and another's to
`OpenWindow`; what the app is and how it runs (fonts, its id and icon, the renderer) is `DesktopOptions`, after it:

```csharp
DesktopHost.Run(new Viewer(), new WindowOptions
{
    Title = "Viewer",
    Width = saved.Width,                             // the size it opens at (logical px), 0 for the host's own
    Height = saved.Height,
    X = saved.X,                                     // null: centred on the screen (Start), or where the system puts it
    Y = saved.Y,
    State = settings.State,                          // Normal, Minimized, Maximized or FullScreen
    MinWidth = 640, MinHeight = 400,                 // and MaxWidth, MaxHeight
    SizeToContent = SizeToContent.None,              // or Width, Height, WidthAndHeight: as big as what it lays out
    MinimizeButton = true, MaximizeButton = true,    // false leaves a button out, and takes that state away
    TopMost = false,                                 // kept above other windows
    DesktopBlur = false,                             // true: the blurred desktop shows where nothing is filled
    Frame = WindowFrame.System,                      // System, Custom (the page draws the title bar) or None
});
```

A view or the app reaches its own window, in a command or a render, as `Window`, and nothing else does: no static
or ambient path leads to it, so a window is changed only by what it shows.

```csharp
[Command]
private void Present()
{
    Window.State = WindowState.FullScreen;           // asked now, done after the batch; State reads what it is
}

[Command]
private void Remember()
{
    settings.Bounds = Window.RestoredBounds;         // the bounds it restores to, maximized or not
    settings.State = Window.State;
}

public override void OnWindowChanged(UiContext ui, WindowChanges changes)
{
    if (changes.HasFlag(WindowChanges.Scale))        // moved to a screen of another scale
    {
        ReloadIcons(Window.Scale);
    }
}
```

`Window.State` is the state the platform says the window is in; setting it asks for another, as do `Minimize()` and
`ToggleMaximize()`, and reading it again after the batch gives what was done. `Bounds` (its top-left in screen
coordinates, its size in logical px) and `TopMost` are the same: asked now, done after the batch, read back as they are. `RestoredBounds` is
the window's own bounds while it is neither maximized, minimized nor full screen, and the last of those it had
otherwise. `Window.Screen` is the screen it's on (name, scale, refresh rate, its bounds and work area where the
system says), `Window.Scale` its pixels to a logical px, `Window.IsActive` whether it has the keyboard, and
`Window.Native` the platform's handle (an HWND, a wl_surface, an X11 window id) for what CushtyUI doesn't do.
`Window.RequestAttention()` flashes its task bar button or marks it urgent, when it isn't the active window;
`Window.GetActivationToken()` gives what lets an app this one starts open in front on Wayland, to set as
`XDG_ACTIVATION_TOKEN` in its environment (null elsewhere);
`Window.RequestClose()` asks the app (`OnCloseRequested(ui, CloseReason.App)`), as the close button would, where
`CloseWindow()` closes it without asking.

**Hiding a window.** `Window.Hide()` takes it off the screen and the task bar or Dock, with the windows it owns, and
keeps it open; `Window.Show()` puts it back as it was, in front and with the keyboard. An app that goes on in the
background when its window is closed:

```csharp
public override bool OnCloseRequested(UiContext ui, CloseReason reason)
{
    if (reason != CloseReason.User)                      // the computer is shutting down, or the user quits the app
    {
        return true;
    }

    Window.Hide();
    return false;
}
```

While hidden (`Window.IsVisible` is false) it draws nothing and gives back the memory it was drawn with. Its timers,
its background work and what the page holds carry on. `new WindowOptions { Visible = false }` opens it hidden, for an
app started at login: it takes no keyboard and no memory for its window until the first `Show()`.

On macOS, Quit in the Dock's or the app's menu asks each window with `CloseReason.Quit`, hidden ones too, so the app
above ends. One that asks about unsaved changes for `CloseReason.User` alone asks for `Quit` as well.

macOS hands a link of the app's own scheme, or a file opened with it, to the app that runs rather than starting it with
one: `OnOpenRequested(ui, address)` hears each, at the start too. The app's `Info.plist` names the schemes
(`CFBundleURLTypes`), and a hidden app shows its window itself. Windows and Linux put the address on the command line.
Headless, `host.RequestOpen("notes://today")` plays it.

The app needs a way back: a hidden window has none of its own. An icon in the tray is one (below). On macOS a click on
the Dock icon shows the main window, and an app whose `Info.plist` sets `LSUIElement` has no Dock icon. On Wayland the
desktop decides where the window reappears. A modal window can't be hidden by itself, and on Android and in a browser
both calls do nothing.

**An icon in the tray.** `TrayIcon` is described on the page like anything else, and is in the system's tray (the menu
bar on macOS) for as long as it is, with its window shown or hidden. What's in its `using` is its menu:

```csharp
using (TrayIcon(_recording ? _redDot : _icon, "Clips", ShowCommand))      // picture, name, what a click does
{
    MenuItem("Record", RecordCommand);
    MenuCheck("Record sound", _sound, ToggleSoundCommand);
    MenuSeparator();
    MenuItem("Quit", QuitCommand);
}
```

The icon, the name and the menu follow the page's data. A right click opens the menu, which the system draws; leave out
the command and a click opens it too. `MenuHeading` and `SubMenu` work in it as in any menu, and a shortcut on an item
is only shown there. A `VectorPath` in one colour is drawn in the tray's own, light or dark; one with colours and an
`ImageSource` keep theirs (give a picture 64 pixels a side or more). The name is what the pointer over it and a screen
reader say, so `check` reports an icon without one.

It takes no room on the page and no focus. Each icon belongs to the window that describes it and goes when that closes.
A page can describe several. Hide a window only where the desktop has a tray to bring it back from:

```csharp
public override bool OnCloseRequested(UiContext ui, CloseReason reason)
{
    if (reason != CloseReason.User || !HasTray)
    {
        return true;
    }

    Window.Hide();
    return false;
}
```

`HasTray` is true on Windows and macOS, and false on Android and in a browser, where a described icon does nothing. On
Linux it is true where the desktop shows such icons, which GNOME does only with an extension; the page renders again
when that changes. A script reaches the icon and its menu whether or not the window is shown:
`click "Clips" trayicon`, `click "Record"`.

**Panels, docks and wallpapers.** `Layer` makes a window part of the desktop: held to the screen's edges, over or under
the windows, with no frame and no place in the task switcher. A panel along the top, which maximised windows stop at:

```csharp
DesktopHost.Run(new Panel(), new WindowOptions
{
    Title = "Panel",
    Height = 36,                                     // no Width: from edge to edge, being held to both
    Layer = new LayerOptions
    {
        Layer = DesktopLayer.Top,                    // Background, Bottom, Top or Overlay
        Edges = LayerEdges.Top | LayerEdges.Left | LayerEdges.Right,
        ReservedSpace = 36,                          // kept clear of other windows; -1 goes under the room others keep
        Margin = 0,                                  // from its edges; or each: new LayerMargin(Left: 300, Top: 4)
        Keyboard = LayerKeyboard.Never,              // or WhenClicked, or Always while it's shown
    },
});
```

It needs a Wayland desktop with the layer-shell protocol (`zwlr_layer_shell_v1`): KDE Plasma, COSMIC, Sway, Hyprland,
niri and others. GNOME, X11, Windows and macOS have none, and there the window opens as an ordinary one, with a
warning in the error output and `Window.IsLayer` false; a program that is nothing but a panel can say so and end. A
layer can be resized (`Window.Bounds`) and hidden, and does nothing when asked to be maximised, minimised, moved or
raised. The desktop picks its screen. When that is unplugged the window moves to another, or waits, hidden, until
there is one. Its menus are drawn inside it, as in any window, so one opened from a thin panel is cut off at the
panel's edge.

What changed is told once after each batch, to `OnWindowChanged(ui, changes)`, whose flags are `State`, `Size`,
`Position`, `Active`, `Screen`, `Scale`, `TopMost`, `Visible`, `Capabilities`, `Blurred` (below) and `Resizing` (a resize
by the frame began or ended: `Window.IsResizing`). The page renders again after any change but a move or a resize. A
resize lays it out again, and renders it only if it read a size as it rendered (the window's, an element's bounds or
scroll position) or crossed a width it asked `Below`; to fit content to an element read `LaidOutBoundsOf(id)`, its size
in the new layout, where `BoundsOf(id)` is the frame still on screen: page state changed outside a command shows after `Invalidate()`,
not at the next resize. A window moved to a screen of another scale renders at the new scale at the same logical size, its text and
images sharp there; headless, `scale 2` plays it (`host.SetScale(2)`).

With `DesktopBlur = true` the desktop shows through the window, blurred and tinted with the theme's background,
wherever the page fills nothing: leave a toolbar or a side panel without a fill, and fill the part that is read.

```csharp
using (Content("Notes").Pad(0))
{
    Toolbar();                                       // no fill: over the desktop
    using (Column().Grow().Fill(Colors.Surface))     // solid
    {
        Notes();
    }
}
```

Where the system can't blur, the window has its solid background, so a page needs no second version. One that wants
to differ asks `Window.IsBlurred`, which changes as the app runs: it goes solid when the user turns transparency off
in the system's settings, when the app sets `ReducedTransparency`, and under software drawing. The page renders again
each time.

The theme says how strong the tint is, so a dark and a light theme can differ, and an app can change it as it runs:
`Theme.Dark with { DesktopTint = 0.7f }`. 1 hides the desktop and 0 adds no tint. At the default, 0.85, body text
can be read over any desktop, and muted text is fainter over a bright one behind a dark window. The lower the tint, the
harder both are to read, so put what matters on a fill.

`.Glass()` blurs the page behind it, not the desktop, so over a part without a fill it shows the window's background.
On macOS the window stays solid for now. Windows shows its blur as flat grey while the window isn't the active one,
title bar included. A test sets `host.WindowControls.CanBlurDesktop`.

A request the platform can't honour does nothing: `Window.Can(WindowCapabilities.Position)` says before asking.

| | Windows | Wayland | X11 |
|---|---|---|---|
| `State` (min, max, full screen) | yes | yes (minimised can't be read back) | yes |
| `Hide`, `Show` | yes | yes (the desktop places it again) | yes |
| `Bounds` position | yes | no, the compositor places | yes |
| `Bounds` size, min and max size | yes | yes | yes |
| `TopMost` | yes | no | yes (`_NET_WM_STATE_ABOVE`) |
| `DesktopBlur` | Windows 11 22H2, on Direct3D 11 | where the desktop offers it (KDE Plasma does) | no |
| `Start` centring | primary screen | the compositor places | screen with the pointer |
| `SizeToContent` | yes | yes | yes |
| `MinimizeButton`, `MaximizeButton` | style bits | custom frame only | `_MOTIF_WM_HINTS` |
| `RequestAttention` | flashes the task bar | xdg-activation | `_NET_WM_STATE_DEMANDS_ATTENTION` |
| `GetActivationToken` | null: not needed | xdg-activation | null |
| `CloseReason.Shutdown`, `LogOff` | `WM_QUERYENDSESSION` | logind (delay inhibitor) | logind (delay inhibitor) |
| `CloseReason.Quit` | no: a window is closed | no | no |
| `Resizing` | `WM_ENTERSIZEMOVE` | the resizing state | no |
| `.WindowResize(edge)`, `BeginWindowResize` | yes | yes | with `_NET_WM_MOVERESIZE` |
| `WindowFrame.None` | yes | yes | yes |

On Wayland and X11, the window opens on the screen with the pointer, centred where the system lets the app place
it; on Windows on the primary screen. `Start = WindowStart.CenterOwner` centres another window on the one that opened
it, `WindowStart.System` leaves it to the system. A window opened by another is owned by it (`Owned`): it closes with
it and stays above it. `SizeToContent` lays the page out before the window shows and opens it as big as that, kept
within its minimum and maximum and the screen's work area; what scrolls asks for no room of its own.

As the computer shuts down or the user signs out, each window's app is asked as the user's close is, with
`CloseReason.Shutdown` or `LogOff`: it can save, and answering false asks the system to wait (Windows shows the app's
window in its list of apps keeping the session open; logind waits up to its delay, 5 s by default; macOS calls it off).
The app's own `Window.Close()` asks nothing. On Linux the app holds up a shutdown only when it can act on it, its
`OnCloseRequested` its own or `DesktopOptions.WatchShutdown` set (an app that saves as it quits), as the watch costs a
thread and a system bus connection. Headless, `host.RequestClose(CloseReason.Shutdown)` plays it.

## A title bar of the app's own

`Frame = WindowFrame.Custom` in `WindowOptions` opens the window with no frame from the system, and the page draws
its title bar (`WindowFrame.None` opens it with no title bar either: a splash screen, a panel):

```csharp
using (TitleBar())                             // drags, double click maximises, right click opens the window menu
{
    WindowButtons(TitleBarSide.Start);         // the desktop's on the left, if any; a Mac's traffic lights' room
    Text("Notes").Grow().PadX(12);
    Button("Share", ShareCommand);             // anything clickable in the bar keeps its click
    WindowButtons();                           // and on the right: minimise, maximise or restore, close
}
```

On a Mac the close, minimise and zoom buttons stay the system's, at the start of the bar over the page: there
`WindowButtons(TitleBarSide.Start)` leaves them their room and `WindowButtons()` draws nothing, the bar is a system
title bar's 28 pt high, and a double click on it zooms the window as the system's does.

Alt+Space opens the window menu. `Window.Frame`, `Window.State` and `Window.IsActive` say how the window stands;
`.WindowResize(FrameEdge.Right)` on an element makes it a handle that resizes the window from that edge, and
`BeginWindowResize(edge)` in a command starts one; with the system's frame the bar is an ordinary row and `WindowButtons` draws nothing. A dialog open over
the page leaves the window's own parts working, as a system frame does: what's marked `WindowDrag()` still moves
and maximizes the window, and the caption buttons still minimize, maximize and close it (close asks
`OnCloseRequested` first). Anything else in the bar, a button or a field of the app's, is behind the dialog with
the rest of the page. On Wayland the
window draws the frame the desktop's own windows have (`FrameStyle.Current`): under Plasma, KWin's Breeze
decoration as the user's breezerc and kdeglobals set it (shadow size, strength and colour, outline, rounded
corners, animation speed), elsewhere libadwaita's. Its shadow fades with focus as theirs does, its corners are
theirs, and it resizes from as far outside the edge as they do and not from inside. The buttons are the
desktop's too, where it puts them: Breeze's circles that light at once, in the order kwinrc's `ButtonsOnLeft`
and `ButtonsOnRight` give, or libadwaita's round buttons that fade in over GTK's transition, laid out by GNOME's
`button-layout` (read from the settings portal) or GTK's `gtk-decoration-layout`; close asks `OnCloseRequested`.
Under libadwaita the bar fades to half while the window is inactive, as a header bar does. `CUSHTY_FRAME_STYLE=breeze`,
`adwaita` or `windows` picks one. A compositor that can't minimise or maximise a window (a tiling one) says so, and
`WindowButtons` leaves those buttons out (`Window.Capabilities`), as it does those `WindowOptions` leaves out. On X11 it resizes from 6 px inside and has no
shadow; macOS isn't done.

On Windows the window is an ordinary overlapped window whose client area is all of it but the system's unseen sizing
border, so DWM draws the shadow and
Windows 11's rounded corners and 1 px border, and Windows snaps, animates and minimises it from the taskbar as any
other. The bar is 30 px with Windows 11's flat 46 x 30 buttons flush in the corner (the bar, buttons, glyphs and
colours measured against a system window), the pointer on the maximise button shows the snap layouts, and a drag of
the bar moves the window as a real title bar does, so it snaps at an edge. It resizes as a system window does, from
the border a few pixels outside its left, right and bottom edges and from the top 6 px inside.

## The app's words in other languages

A folder `Strings` in the app holds a text file a language, named by its tag. The source language's (`en.txt`, or
`<CushtySourceLanguage>de</CushtySourceLanguage>`'s) declares each key, the types of its holes and its words; the
others translate it. At build time CushtyUI's generator makes a class `Strings` of them (the folder's name; another
with `<CushtyStrings>Words</CushtyStrings>`), in the global namespace, so every page sees it. Nothing is read at run
time and nothing is looked up by name.

```text
# Strings/en.txt
Notes = Notes
AddNote = Add note
Remove = Remove
RemoveNote(string name) = Remove {name}
ToDo(int count) =
    one   {count} to do
    other {count} to do
Due(DateOnly date) = Due {date:d MMM}
```

```text
# Strings/fr.txt
Notes = Notes
AddNote = Ajouter une note
Remove = Supprimer
RemoveNote = Supprimer {name}
ToDo =
    one   {count} à faire
    many  {count} à faire
    other {count} à faire
Due = À rendre le {date:d MMM}
```

A key with no holes is a `string`, `Strings.AddNote`; one with holes a method returning a `Phrase`,
`Strings.RemoveNote(text)`. A phrase goes wherever a text does, `Text`, `Span`, `Button`, `MenuItem`, `Tab`, a
`.Label(...)`, a `label:` and every call that takes one text, and into a sentence of the page's, `Text($"{Strings.Due(date)} ·
{project}")`; `Format(phrase)` gives the span for the rest and `phrase.ToString()` a string to keep (a toast).
It is written into the render's text as `Text($"...")` is: 0 B a frame. A hole is a string, a number, an enum of the
app's (written as its member's name), or a `DateTime`, `DateTimeOffset`, `DateOnly`, `TimeOnly` or `TimeSpan`, with
a format after a colon; a key takes up to four. `{{` and `}}` are braces. A key whose forms follow on indented lines
is a plural, its form picked by its first number hole, or by the one named after the word `plural`
(`Pages(int page, int total) = plural total`), by CLDR's rules for the language: `zero one two few many other`,
`other` always needed. A fraction counts too, `Hours(double count)`: 1.5 is `other` in English and `one` in French,
by the digits the value has after its point (1.0 as a `double` is 1; a `decimal` 1.50 is 1.5).

A select key takes a line for each member of an enum hole, as a language changes its words with a noun's gender or
a person's: `SettingsSaved(Section section) = select section`, then indented lines `Profile Profile saved.`,
`Security Security settings saved.` and `other Settings saved.` for a member with no line of its own. French writes
`Profil enregistré.` and `Préférences enregistrées.` there; a translation takes its lines after
`SettingsSaved =`, or one line for every member.

Numbers and dates are written as the language writes them: `{amount:N2}` is `1 234,50` in French and `1.234,50` in
German, `{date:dddd d MMMM}` `dimanche 8 mars`, and a date field's calendar names its days and starts its week as
the language does. In the person's own language they are written the way their system is set to
(`CultureInfo.CurrentCulture` as the app starts, and on Linux the formats its region settings name, `LC_TIME`,
`LC_MONETARY` and `LC_NUMERIC`): `{price:C}` in an English app is `£7.99` in Britain and `$7.99` in the US. It's the
same where the app doesn't have their language and shows its own in place of it: an English app writes 9 March as
`09.03.2026` for someone in Germany. In another language that was asked for (`Language = "fr"`) they are written as
that language does, with the person's currency. For money in a currency of the
data's own, give the culture: `Text(euros, $"{price:C}")`. The other languages' data is CLDR's, written by the
generator into the app for each it ships, and for no other. CushtyUI has it for French, German, Spanish, Arabic (Latin digits) and
Hebrew; English, and a language it has no data for, take English names of months and days and the
person's own numbers, short dates and clock. A hole with no culture in a render's text
(`Text($"{total:N2}")`, `Format(...)`, a label) is written this way, read as `AppLanguage.Culture`; the
process's own culture doesn't change, so what the app writes to a log or a file stays as it was.

CushtyUI's own words, a dialog's OK and Cancel, a date field's month buttons, a chip's remove button, are English, and
in each language the app ships that CushtyUI has them in (French so far): an app shipping `fr.txt` shows `Annuler`,
one that doesn't carries none of it. A line `CushtyUI.Cancel = Laisser` in the app's file changes one, in any language.

```csharp
using (Content(Strings.Notes).Pad(24).Gap(12))
{
    Text(Strings.Notes).Title().Bold();
    Text(Strings.ToDo(_notes.Count)).Muted();
    foreach ((int id, string text) in _notes)
    {
        using (Row(id: id).PadX(12).PadY(8).Gap(8).Fill(Colors.Surface).Radius(8))
        {
            Text(text).Grow(); // the person's own words: not translated
            Button(Strings.Remove, RemoveCommand(id), ButtonKind.Link).Label(Strings.RemoveNote(text));
        }
    }

    Button(Strings.AddNote, AddCommand, ButtonKind.Primary);
}
```

`Language` on a page is the language shown, read in a render and set in a command, `Language = "fr"`: each key
then gives the best match the app ships (`fr` for `fr-CA`, the source language where none matches) and every window
renders again. `Strings.Languages` lists what ships, each named in itself (`Français`), for a picker
(`samples/Gallery/Pages/SettingsPage.cs` has one). At start the language is the system's preferred one (Windows'
first UI language, `LANGUAGE`, `LC_ALL`, `LC_MESSAGES` or `LANG` elsewhere), or `DesktopOptions.Language`; a
headless script shows the source language until `lang fr`, and `lang` alone says which it is and what ships.
`CUSHTY_LANG=fr` in the environment starts any build in that language. A web app starts in the browser's first
language (`navigator.languages`), and the page's `lang` and `dir` follow what it shows.

A debug build has two pseudo languages more, made from the source file: `lang pseudo` shows every key's words a
third longer, accented and bracketed, `⟦Àdd ñöţé···⟧`, so text cut off in a longer language shows at once and text
with no brackets came from no key; `lang pseudo-rtl` the same, right to left. `check untranslated`, in either, lists
the words shown and the names a screen reader says that came from no key, each at its line; the person's own words
(a note's body, a name) are marked `.Untranslated()`, which changes nothing on screen, and those a hole writes of a
date or a time (`Text($"{day:dddd d MMMM}")`) pass, as the region gives them. `lang reset` goes back to the
language the app opened in. On a page showing words from keys, `sweep` checks each size in both after the usual
passes, and says what they found that the others didn't (`[800x600 light pseudo]`), the first few words from no key
with it: `sweep untranslated` lists them all, `sweep -untranslated` none. `sweep fr ar` checks in the languages named. A release build has neither
(`-p:CushtyPseudoLanguages=true` adds them).

In a language written right to left (Arabic, Hebrew, Persian, Urdu, `pseudo-rtl`) the window is laid out turned
round: a row's first child at its right, text aligned to the right, the sidebar on the right, the scrollbar on the
left. The sides a page names are its start and end, not left and right: `.PadStart(12)` and `.PadEnd()`,
`.BorderStart()`, `new Edges(Start: 8, Top: 4, End: 8, Bottom: 4)`, `Justify.Start`, `Pin(Align.End, ...)`,
`PopupPlacement.End`, `TransitionEdge.Start`; each is the left in English and the right in Arabic, with nothing to
write twice. Popups open on the side the line runs to, toasts pin to the mirrored corner, Left and Right step a
slider, a tab strip and a menu bar the way they point on screen, and an icon marked `.Directional()` (`Icons.Back`,
`Icons.Forward`, an arrow of the app's own) points the other way. What runs left to right in every language stays
so: a code field (`.LineNumbers()`), a horizontal scroller's content (a tab strip's turns round), a colour square;
`.Mirror(false)` keeps any other element and what's in it left to right, a media player's controls or a chart's axis,
and `.Mirror(true)` in one of those follows the language again, a panel of text over a map.
That is where things go; the text in them still reads the language's way, and an address, a path or a status code
takes `.TextDirection(TextDirection.LeftToRight)`, on itself or on what holds it. `sweep ar` checks a page
in Arabic, `lang pseudo-rtl` without a translation.

An element in another language than the window's, a quote, a name in its own script, a language picker's entries,
says so: `Text(quote).Language("ar")`, or `.Language("ar")` on a container for all in it. It runs the way that
language is written, its letters are shaped as that language draws them (text is otherwise shaped in the app's
language), and a screen reader reads it in that language: UI Automation's culture, AT-SPI's locale and the web's
`lang` say it, as they say the window's language for the rest.

`lang report` in a debug build lists, for a translator, each language the app ships, how many of the source's keys
it has and the ones it lacks; the build's CUSHTY019 warnings say the same at each file.

The build checks the files at their lines: CUSHTY017 a translated key the source lacks (with the nearest key),
CUSHTY018 a line it can't use (a hole the key doesn't take, a type it can't hold, a translation redeclaring holes, a
plural with no `other`), CUSHTY019 the keys a translation lacks, shown in the source language until translated, and
CUSHTY020 a plural form the language uses that a key lacks, or a language CushtyUI has no plural rule for yet, and
CUSHTY021 a format that doesn't suit its hole (`{name:N0}` on a string, `{count:dddd}` on a number). In the pages of
an app with a `Strings` folder, CUSHTY022 (info) points at words passed as they are written, `Text("Save")`,
`label: "Close"`, with the key to add, and CUSHTY023 (info) at a sentence made of two keys, `$"{Strings.New}
{Strings.Messages}"`, which another language may need in another order. The
rules it has: English, German, Dutch, the Nordic languages, Finnish, Estonian, Greek, Hungarian, Turkish,
Bulgarian, Spanish, Italian, Portuguese, French, Polish, Russian, Ukrainian, Czech, Slovak, Arabic, Hebrew,
Japanese, Chinese, Korean, Vietnamese, Thai, Indonesian and Malay.

## In a browser

The same `App` runs in a browser as WebAssembly, drawn with WebGPU or WebGL 2. It's built from this repository: the
NuGet package has the desktop only. `samples/WebGallery` is a whole one. Copy its project file and `wwwroot`, and
Program.cs is one line:

```csharp
BrowserWasmHost.Register(new NotesApp());
```

`dotnet publish -c Release` makes `wwwroot`, a folder of plain files for any web server.

- A command that awaits, a `Post` and an image that finishes loading each draw the page by themselves, as on a desktop.
  A tab in the background draws when it's next shown: browsers stop its frames.
- Layout for a phone is in docs/quick-start.md, under Phone layouts. The page's HTML needs
  `<meta name="viewport" content="width=device-width, initial-scale=1">`, or a phone reports a desktop's width.

### A loading screen

The first visit downloads .NET and the app, and nothing of the app can draw until it has. So the loading screen is
the page's own HTML and CSS, over the canvas, and takes any look you give it (samples/WebGallery/wwwroot/index.html):

```html
<canvas id="cushtyui-canvas"></canvas>
<div id="loading">
  <h1>Notes</h1>
  <div class="bar"></div>
  <p role="status">Loading</p>
</div>
```

```css
#loading { position: fixed; inset: 0; background: #14131b; transition: opacity 0.25s, visibility 0.25s; }
#loading.done { opacity: 0; visibility: hidden; }
.bar::after {
  content: ""; display: block; height: 4px; background: #8b7cf6;
  transform: scaleX(var(--progress, 0)); transform-origin: left;
}
```

main.mjs moves the bar as files arrive, fades the screen out once the first frame is drawn, and says so if the app
can't start:

```js
import { dotnet } from "./_framework/dotnet.js";
import * as bridge from "./_content/CushtyUI.Web.BrowserWasm/browserwasm-bridge.mjs";

const loading = document.getElementById("loading");
const showProgress = (loaded, total) => loading.style.setProperty("--progress", loaded / total);

try {
    const { setModuleImports, getAssemblyExports, runMain } = await dotnet
        .withModuleConfig({ onDownloadResourceProgress: showProgress })
        .create();
    setModuleImports("cushtyui-browserwasm", bridge);

    const exports = await getAssemblyExports("CushtyUI.Web.BrowserWasm");
    const hostExports = exports.CushtyUI.Web.BrowserWasm.BrowserWasmHost;

    await runMain();
    await bridge.mountCanvas(document.getElementById("cushtyui-canvas"), hostExports);

    // mountCanvas has asked for the first frame, so this runs once it's drawn.
    requestAnimationFrame(() => loading.classList.add("done"));
} catch (error) {
    loading.classList.add("failed");
    loading.querySelector("p").textContent = `The app didn't start: ${error.message ?? error}`;
    throw error;
}
```

## Requirements

| | Version / note |
|---|---|
| .NET SDK | 10 or 11 |
| Images | `BuiltInDecoder` reads PNG, JPEG, WebP, GIF, BMP, QOI, TGA, DDS and SVG in C# with no native dependency. A project can list fewer in `CushtyImageFormats`. |
| GPU | D3D11 (Windows; where it can't start, Vulkan), Vulkan or OpenGL ES 3.0 (Linux, CushtyUI's own), Metal (macOS, CushtyUI's own), WebGPU or WebGL 2 (browsers). On Linux a GPU comes before the CPU whichever API reaches it: Vulkan on a GPU, then OpenGL ES on a GPU (a virtual machine, an older GPU or a remote session with no Vulkan driver for it), then Vulkan on the CPU (lavapipe), then OpenGL ES on it (llvmpipe), and the other API where the one picked can't start; on the CPU motion is reduced. `CUSHTY_RENDERER=vulkan`, `gles` or `metal` names one. In a browser WebGL 2 draws where WebGPU can't start (`?webgl` in the page's address asks for it). Tried on NVIDIA under Windows and on NVIDIA and Intel under Linux, not yet on AMD. |
| Fonts and shaping | None: reading, hinting, rasterizing, colour glyphs and shaping are in C# (`CushtyUI.Text.Fonts`) |
| Bidi, line and word breaking | None: UAX #9, #14 and #29 are in C# (`CushtyUI.Text.Unicode`, Unicode 17.0.0) |
| ICU, fontconfig | Optional system libraries for Thai, Lao, Khmer and Myanmar word breaking and for font fallback (`libicuuc.so.NN`, `libfontconfig.so.1`). Without them those scripts break at spaces and fallback fonts come from a fixed list. `CUSHTY_FONT_FALLBACK=0` turns fallback discovery off; `CUSHTY_ICU=0` turns ICU off; `CUSHTY_COLOR_EMOJI=0` turns colour emoji off |
| A font | Noto Sans or DejaVu Sans in the usual system paths, Segoe UI on Windows, Arial on macOS. Override with `CUSHTY_FONT` / `CUSHTY_FONT_BOLD` / `CUSHTY_FONT_ITALIC` / `CUSHTY_FONT_BOLD_ITALIC`; a monospace face (Noto Sans Mono, Liberation Mono, DejaVu Sans Mono, Consolas, Menlo) with `CUSHTY_FONT_MONO` |

## Build, test, run

```bash
dotnet build
dotnet run --project tests/CushtyUI.Tests -c Release   # about 2,850 tests (springs, compositor, tree, layout, text, scroll, focus, controls, lists, 0-alloc, goldens, semantics, AT-SPI)
dotnet run --project tests/CushtyUI.Analyzers.Tests -c Release   # the analyzers' rules, under JIT
dotnet run --project samples/Gallery
```

No native library is needed. The tests that compare CushtyUI's C# with SDL and the libraries it replaced, against drift,
skip without them; those who work on CushtyUI have them (`eng/native.cs`).

Hot reload: under `dotnet watch`, or an IDE's hot reload, an edit to a page is patched into the running app and
every open window renders again with it, keeping the page's state. It works in a debug build under JIT, which
`build/CushtyUI.App.targets` keeps it on for (an app with `PublishAot` had it off); a published build is never patched.
A method holding a `stackalloc` can't be patched, and `dotnet watch` restarts the app for an edit to one: format
text with `Text($"...")` or `Format($"...")` rather than into a stack buffer.

A headless session under `dotnet watch` never answers from the page as it was before an edit: a command sent as a file
is saved waits for its patch (0.3 s; 3 s for a session's first). With no patch in the time one takes, most often because
the code doesn't compile, the command isn't run: `error: the window is older than Team.cs, saved 2.0 s ago`. Sent again
it runs on the window as it is, with a note. An edit counts as in once a patch names a type its file declares.
`dotnet watch` never sees one saved as the app comes up, and with some SDKs leaves out one saved together with a new
file: an `--ask` session starts the app again then, with every edit in.

After the patch it says what the edit did to the page, with the line that made each element, and where a picture of that
part is. What only moved is counted, and rows made by one line are one entry:

```
note: the code was patched (hot reload) and the windows rendered again
  Button "Cancel" border 1 → 0, fill #1C1F27 → #D9375C [457,318 74x31] · Buttons.cs:44
  new Text "Try one" [324,315 924x16] · Buttons.cs:52
  8 more moved or resized only
  picture of it: bin/Debug/net10.0/headless-changed.png (98x55)
```

An edit that can't be patched (a field's type, a new base class) restarts the app, about 7 s for the Gallery. So does a
new field with a value (`_name = new()`) under `--ask`: a page already open has the field without the value, as its
constructor has run. In a session kept by hand the app closes there, and starts again at the next save. The
session goes on at the same size, theme, language and scales with the same tabs, sidebar page and tree row
selected, and runs the command that was waiting. Other clicks aren't done again, as one may have saved or sent
something: what was typed, scrolled or opened is as at a start.

Problems `check` finds that it didn't before the edit are listed under what changed, with their lines and fixes.

`--ask` keeps such a session for you. The first ask starts it (4 s for a small app), later ones find it open:

```bash
dotnet run --project samples/Gallery -- --ask 'click "Inbox" tab; check'
```

It prints the commands' answer alone and exits with 1 when one failed. An app that doesn't compile, or fails as it
starts, answers with why. Paths are relative to the folder it's asked from, and two asks at once take turns. The session
is built in the project's `obj/live`, so it never holds the app's own build locked. `dotnet run` checks the build first,
about 1 s an ask; the built app asked directly (`bin/Debug/net10.0/Gallery --ask 'check'`) answers in about 0.2 s. An
edit keeps the data a page holds: `restart` starts the app again with what it starts with. `quit` ends the session, and
so does half an hour with nothing asked. A published build has no source beside it to run, so it has no `--ask`.

`save` turns the session into a test:

```bash
dotnet run -- --ask 'typeinto "New item" "Milk"; click "Add"; expect "Remove Milk" present; save tests/add-milk.txt'
dotnet run -- --headless tests/add-milk.txt
```

It writes a script of what the session did since the app started: each click, key, wait and `expect` that worked, after
the size, theme and tabs a restart put back. Commands that only look (`check`, `find`, `tree`, `shot`) or that failed
are left out, and `save` says when one failed. The app starts again and runs it first, and the file is written only
when every command works; otherwise `save` says which one failed, and the session stays there to look at. A script with
no `expect` fails only where a command can't be done, and `save` says so. It writes over a script it wrote, and over no
other file. What was typed is in it as it was typed, so type no real password.

An app that keeps its data between runs starts each one with what the last left: point it at a folder of its own for
tests, or have the script clear up after itself.

```bash
dotnet watch --project samples/Gallery
```

NativeAOT, everything linked into one file (10.3 MB for the Gallery on Windows):

```bash
dotnet publish samples/Gallery -c Release -p:CushtyStaticNative=true -o artifacts/gallery && artifacts/gallery/Gallery
```

On Linux the executable runs on glibc 2.34 and later (Ubuntu 22.04, Debian 12, RHEL 9, Fedora 35 and on), whatever
glibc built it: the maths functions glibc has given new versions since are bound to their first ones
(`build/glibc-floor.c`), and the build fails, naming them, if the executable asks for anything newer.
`-p:CushtyGlibcFloor=none` leaves the build machine's versions in.

The 0-byte allocation checks only count under NativeAOT, so run the AOT test build before calling
anything allocation-free:

```bash
dotnet publish tests/CushtyUI.Tests -c Release -p:CushtyStaticNative=true -o artifacts/tests-aot && artifacts/tests-aot/CushtyUI.Tests
```

## The Gallery

`samples/Gallery` has a page for each area of the framework (Text, Buttons and choices, Fields,
Rich editor, Lists and data, Layout, Menus, Dialogs, Drawing, Motion, Drag and drop, Custom controls) and
showcase apps built from them (Board, Inbox, Files, Editor, Stocks, RMM, Chat, Mail, Settings, Glass, Springs,
Web view), in a window drawing its own frame. Ctrl+K searches the pages. `GALLERY_PAGE=Inbox` opens on a page;
`--shot <dir> [2x]` writes every page in light and dark. Each page's golden, which the tests compare against:

| Page | Light | Dark |
|---|---|---|
| Home | [light](../tests/CushtyUI.Tests/Goldens/page-home-light@1x.png) | [dark](../tests/CushtyUI.Tests/Goldens/page-home-dark@1x.png) |
| Text | [light](../tests/CushtyUI.Tests/Goldens/page-text-light@1x.png) | [dark](../tests/CushtyUI.Tests/Goldens/page-text-dark@1x.png) |
| Buttons and choices | [light](../tests/CushtyUI.Tests/Goldens/page-buttons-light@1x.png) | [dark](../tests/CushtyUI.Tests/Goldens/page-buttons-dark@1x.png) |
| Fields | [light](../tests/CushtyUI.Tests/Goldens/page-fields-light@1x.png) | [dark](../tests/CushtyUI.Tests/Goldens/page-fields-dark@1x.png) |
| Rich editor | [light](../tests/CushtyUI.Tests/Goldens/page-rich-light@1x.png) | [dark](../tests/CushtyUI.Tests/Goldens/page-rich-dark@1x.png) |
| Lists and data | [light](../tests/CushtyUI.Tests/Goldens/page-lists-light@1x.png) | [dark](../tests/CushtyUI.Tests/Goldens/page-lists-dark@1x.png) |
| Layout | [light](../tests/CushtyUI.Tests/Goldens/page-layout-light@1x.png) | [dark](../tests/CushtyUI.Tests/Goldens/page-layout-dark@1x.png) |
| Menus | [light](../tests/CushtyUI.Tests/Goldens/page-menus-light@1x.png) | [dark](../tests/CushtyUI.Tests/Goldens/page-menus-dark@1x.png) |
| Dialogs | [light](../tests/CushtyUI.Tests/Goldens/page-dialogs-light@1x.png) | [dark](../tests/CushtyUI.Tests/Goldens/page-dialogs-dark@1x.png) |
| Drawing | [light](../tests/CushtyUI.Tests/Goldens/page-drawing-light@1x.png) | [dark](../tests/CushtyUI.Tests/Goldens/page-drawing-dark@1x.png) |
| Motion | [light](../tests/CushtyUI.Tests/Goldens/page-motion-light@1x.png) | [dark](../tests/CushtyUI.Tests/Goldens/page-motion-dark@1x.png) |
| Drag and drop | [light](../tests/CushtyUI.Tests/Goldens/page-drag-light@1x.png) | [dark](../tests/CushtyUI.Tests/Goldens/page-drag-dark@1x.png) |
| Custom controls | [light](../tests/CushtyUI.Tests/Goldens/page-custom-light@1x.png) | [dark](../tests/CushtyUI.Tests/Goldens/page-custom-dark@1x.png) |
| Board | [light](../tests/CushtyUI.Tests/Goldens/page-board-light@1x.png) | [dark](../tests/CushtyUI.Tests/Goldens/page-board-dark@1x.png) |
| Inbox | [light](../tests/CushtyUI.Tests/Goldens/page-inbox-light@1x.png) | [dark](../tests/CushtyUI.Tests/Goldens/page-inbox-dark@1x.png) |
| Files | [light](../tests/CushtyUI.Tests/Goldens/page-files-light@1x.png) | [dark](../tests/CushtyUI.Tests/Goldens/page-files-dark@1x.png) |
| Editor | [light](../tests/CushtyUI.Tests/Goldens/page-editor-light@1x.png) | [dark](../tests/CushtyUI.Tests/Goldens/page-editor-dark@1x.png) |
| Stocks | [light](../tests/CushtyUI.Tests/Goldens/page-stocks-light@1x.png) | [dark](../tests/CushtyUI.Tests/Goldens/page-stocks-dark@1x.png) |
| RMM | [light](../tests/CushtyUI.Tests/Goldens/page-rmm-light@1x.png) | [dark](../tests/CushtyUI.Tests/Goldens/page-rmm-dark@1x.png) |
| Chat | [light](../tests/CushtyUI.Tests/Goldens/page-chat-light@1x.png) | [dark](../tests/CushtyUI.Tests/Goldens/page-chat-dark@1x.png) |
| Mail | [light](../tests/CushtyUI.Tests/Goldens/page-mail-light@1x.png) | [dark](../tests/CushtyUI.Tests/Goldens/page-mail-dark@1x.png) |
| Settings | [light](../tests/CushtyUI.Tests/Goldens/page-settings-light@1x.png) | [dark](../tests/CushtyUI.Tests/Goldens/page-settings-dark@1x.png) |
| Glass | [light](../tests/CushtyUI.Tests/Goldens/page-glass-light@1x.png) | [dark](../tests/CushtyUI.Tests/Goldens/page-glass-dark@1x.png) |
| Springs | [light](../tests/CushtyUI.Tests/Goldens/page-springs-light@1x.png) | [dark](../tests/CushtyUI.Tests/Goldens/page-springs-dark@1x.png) |
| Web view | [light](../tests/CushtyUI.Tests/Goldens/page-web-light@1x.png) | [dark](../tests/CushtyUI.Tests/Goldens/page-web-dark@1x.png) |

## Live: drive the real window

`--live "<script>"` (or `CUSHTY_LIVE=<file>`) runs a script against the real window at real speed, through the
same input path as a person's mouse and keyboard, for frame times and allocations under real input. It finds
elements as the headless script does, by name and an optional role, scrolling one into view first. `--live help`
lists the commands. A published app has it only when published with `-p:CushtyDevTools=true`. The benchmarks are
scripts against the Gallery's pages, published that way:

```bash
Gallery --live 'click "Lists and data" tab; wait 1; wheel "People" 3; measure; wheel "People" 10; quit'
Gallery --live 'click "Inbox" tab; wait 1; thumb "Inbox" list 3; measure; thumb "Inbox" list 10; quit'
Gallery --live 'click "Fields" tab; wait 1; click "Notes"; type "the quick brown fox " 3; measure; type "the quick brown fox " 10; quit'
Gallery --live 'click "Board" tab; wait 1; drag "Survey the pricing page" 480 0 3; measure; drag "Survey the pricing page" 480 0 10; quit'
```

`measure` starts the summary's counts over after a warm-up; `quit` prints the summary (frame times, present
intervals, input to present, and on Wayland input to screen) and what the app's thread allocated since
`measure`, keystrokes that allocated, for `thumb` frames presented with a gap in the list, and the slowest
command and `Render` with their times, a `[Command]` by its page and method (`[live] slowest command:
InboxPage.Archive, 12.4 ms`) and the render with the command it followed. A script that can't find its element
exits 1.

Diagnostics (any app): `CUSHTY_TEST_DEVICE_LOSS=<s>` forces a GPU device loss every `s` seconds to
exercise recovery; `CUSHTY_TRACE_RESIZE=1` traces live resize;
`CUSHTY_DEBUG_ACTIVE=1` lists the springs still moving each second; `CUSHTY_LAT_TRACE=1` prints why an input took
more than 9 ms to reach the screen; `CUSHTY_TRACE_ALLOC=1` prints each frame the render thread allocated in, and which
part of the frame did; `CUSHTY_TRACE_X11=1` prints an X server's errors, its wheel and its close requests. On Wayland,
frames are paced to the compositor's presentation times
(`wp_presentation`), and the summary reports input→screen and submit→screen times from them. On Windows they are
paced to DWM's refresh and presented without waiting for a vertical blank (Mailbox), one frame a refresh: a frame of an
animation is sampled about its own work plus 1.5 ms before the refresh that shows it, and DWM takes it at its next
composition. Under FIFO a present first waited for a blank and DWM composed it at the one after, so a wheel step
reached the screen in 16.4 ms at 240 Hz (PresentMon); now 8.1 ms, a key 4.7 ms against 7.7. The summary reports
`sample->refresh`. `CUSHTY_PACING=fifo` turns the pacing off on either (plain FIFO, still measured).

## Headless: drive and look at an app with no window

On Windows an app is a `WinExe`, and prints in the terminal it was started from, or to the pipe or file it is given.
PowerShell doesn't wait for a window app and throws away what `>` should keep: there, use `dotnet run`, or send the
built app's output on, `Gallery.exe --headless script.txt | Set-Content out.log`.

Any app run through `DesktopHost` can run headless from a script: no window or display, a manual clock,
frames rendered offscreen. An agent or a person finds elements by role and name in a semantic tree dump,
drives them, and saves screenshots:

```bash
dotnet run --project samples/Gallery -- --headless script.txt   # stops at the first error, exit code 1
dotnet run --project samples/Gallery -- --headless              # commands from stdin, one at a time; goes on past errors, exit code 1 at the end if one failed (0 typed at a terminal)
dotnet run --project samples/Gallery -- --headless -c "size 900 640; check; shot c.png"   # commands inline, ; between
```

```text
dump                              # window / checkbox "Wrap long lines" checked focusable id=10 #4 [36,69 328x25] ...
                                  # rows scrolled off fold to "… 24 more hidden: ..."; dump all prints every line
click "Wrap long lines" checkbox   # scrolled into view first if it's out of sight
click "Item 3" double             # a double click (OnDoubleClick); click 420 780 double at a point
click 420 810 clicks 2            # one press the system counts as a second: a double click only on what was pressed
expect "Wrap long lines" unchecked
key tab
scroll "build.log (0)" 300
scroll "Conversation" bottom        # or top: as far as it goes
click "Rename" #2                   # the second of two elements of that name, as the error listing them numbers them
wait "Reply arrived" 5              # real time passes, what other threads post running, until it's there (wait 2: two seconds, the page as it is then, its own work still running)
menu "build.log (0)"                # right click: opens its context menu, if it has one
middleclick "Report" tab            # the wheel's button; middleclick 420 310 at a point
key ctrl+s
key alt                             # a modifier alone: alt, shift, ctrl or meta
key shift hold                      # held for the clicks, wheels and keys after it, until key shift release
drag "Item 3" "Done"               # in an app with draggable rows: press, move in steps, release
dropfile "Attachments" /tmp/a.txt   # files dropped from another app (droptext for text)
clipboard files /tmp/a.png   # or text "..." or image <file>, as a copy in another app leaves it; key ctrl+v pastes
scroll 420 310 -120 ctrl     # a wheel at a point with Ctrl held; scroll "Board" takes keys too
drag 40 40 300 200 shift     # a drag with Shift held; menu 420 310 right-clicks a point
dragfile "Drop to attach"           # hold such a drag over what it shows (leavedrag takes it away)
dragout moved                       # the last drag out to another app: its files, ended as the target took it
windows                             # window "Main" active / window "Settings" [300x200] ...
window "Settings"                   # later commands go to that window; close closes it
dialog /tmp/a.png /tmp/b.png        # answer the pending file dialog (dialog cancel; dialog alone lists them)
size 900 640                        # lay the window out at another size
theme light                         # as if the system switched to light
lang fr                             # the app's Strings in French, every window rendered again (lang alone: which, and what ships)
lang pseudo                         # a debug build's words longer, accented, bracketed; pseudo-rtl right to left too
lang reset                          # back to the language the app opened in
lang report                         # each language shipped: how many keys it has, the ones it lacks (debug build)
check untranslated                  # in a pseudo language: words shown that came from no key, at their lines
tree "Settings" depth=2             # elements with bounds, flags and the app's line: Button "Save" [..]  #3 · Toolbar · Pages/Edit.cs:212
find "Save"                         # one element, then "at Pages/Edit.cs:212 in Toolbar"
actions "Invoice" listitem          # what it does: "click, Space or Enter → InboxPage.Open  Pages/Inbox.cs:320",
                                    # then the keys of what it's in, "Escape inside → EditDialog.Close  Edit.cs:88"
find "Notes" full                   # a value past 200 characters is cut, with its length, unless full (dump, actions too)
check                               # what a person would trip on, each with file:line and a fix (see below)
sweep shots=out                     # check at the smallest size, each side of each breakpoint and its own size, light and dark,
                                    # then at scales 1.5 and 2, with larger text, and in the pseudo languages
scale 2                             # the window on a screen of another scale: same logical size, twice the pixels
diff before.png after.png out=d.png # where two pictures differ, as a box in logical px (one picture: against now)
alloc scroll "Inbox" 600            # what the app's frames allocated while the command ran (run it once before)
gpu                                 # the layers and passes drawn (no renderer measures the GPU's time yet)
stats                               # frames so far, the renderer, and the last frame's layers, passes and glass blurs
capture shot.png                    # or shot shot.png
shot order.png "Order" group        # scrolled into view and cut to the element and 24 px round it (pad=N for more)
click "Restart" nosettle            # don't wait for what the click starts (key and type take it too)...
film morph.png 0.3 "Restarting" pad=60  # ...and render each frame of the next 0.3 s into one sheet, cut to an element and 60 px round it
record demo.mp4 blur=4              # from here every frame goes into a video, until record stop (see below)
move "Send" over=0.5                # the pointer to the middle of an element, taking half a second; move 420 310 to a point
type "Shipped it" over=1.2          # letter by letter, the last at 1.2 s
zoom "Message" over=0.8             # the video closes in on an element, all of it in view; zoom out goes back
```

### Recording a video

`record` films the app as the script drives it, for a README, a bug report or a demo that is made again with each
release:

```text
size 960 540
scale 2
record demo.mp4 blur=4
move "New message" over=0.5
click "New message"
type "Shipped it" over=1.2
zoom "Message" over=0.8
advance 1
record stop
```

```csharp
using (Recording film = host.Record("demo.mp4", blur: 4))
{
    film.Move("New message", over: 0.5);
    film.Click("New message");
    film.Type("Shipped it", over: 1.2);
    film.Zoom("Message", over: 0.8);
    film.Wait(1);
}
```

- **Every frame is there.** The clock is the script's, so a slow machine takes longer to record and drops nothing.
  `fps=` is 60 unless given.
- **A pointer is drawn and takes its time.** While recording, a click travels to what it presses and `type` writes a
  letter at a time. Without a recording both happen at once, as before.
- **The page glides** to what is out of sight before the pointer goes to it, in about half a second.
- **The camera works on the finished picture.** The window is drawn at twice its size, so a zoom up to 2 is sharp, and
  the app's own layout never changes.
- **`blur=4`** draws four moments in each frame and mixes them, so what moves blurs. It takes four times as long;
  8 is smoother for something fast.
- **A command waits half a second at most for motion**, so an app that never rests still films. `advance 1` holds
  for longer.
- **An .mp4 needs [ffmpeg](https://ffmpeg.org) on the PATH.** It isn't part of CushtyUI. A folder in place of the
  file (`record frames`) gets a numbered PNG a frame, in place of an earlier recording's, and needs nothing.
- **`size` and `scale` come before `record`**: a video has one size from start to end. Pick a size the page fills and
  enlarge it: 960 by 540 at `scale 2` is a 1920×1080 video.
- **`zoom "Message"` fits what it names**, with room around it, and stops at twice its size. A number after it
  (`zoom "Message" 1.5`) says how close instead. Something as wide or as high as the window leaves the camera where it
  shows everything.
- **`sound=music.wav`** lays a file under an .mp4 from its start, in any format ffmpeg reads, and fades it out over the
  last second. A shorter one is followed by silence. The app's own sounds aren't recorded.
- **What the app times follows the film** when it is on the window's clock: `Now`, `At(time, command)`, and any wait
  given `Context.Clock`, as in `await Task.Delay(TimeSpan.FromSeconds(5), Context.Clock)`. The clock is a .NET
  `TimeProvider`, so code that knows nothing of CushtyUI can take one. A plain `Task.Delay` runs on real time and comes
  in at the wrong moment. A test's `Settle` moves the clock for such a wait, so it takes no real time.

### Developer tools in a published app

**`dotnet publish` leaves the developer tools out.** They are the headless script (`--headless`, with `check`, `sweep`,
`shot`, `record` and the rest), the script for the real window (`--live`) and the inspector (Ctrl+Shift+I). The app
people get is smaller for it, and nobody can drive it from a script.

| How it's built | Developer tools |
|---|---|
| `dotnet run`, `dotnet build`, with `-c Release` too | in |
| `dotnet publish` | **left out** |
| `dotnet publish -p:CushtyDevTools=true` | in, to debug the published app |
| `<CushtyDevTools>false</CushtyDevTools>` in the project | left out of every build |

Asked for a tool it doesn't have, a published app says so, with the setting to publish with, and exits with code 2.
Use a build with the tools for testing, and ship one published without them. `--ask` is in no published app: it runs
the app from its source. In code, `DevTools.IsEnabled` says whether a build has them.

The inspector (Ctrl+Shift+I) is the same tree for a person.

- **Pick, then point at the window:** what's under the pointer is shown, and a click keeps it. Hovering a row
  outlines its element.
- **Each row gives only what changes from the one above:** `Button "Save"  #1 · :30`. A control's own parts are
  counted on its row (`+3 parts`), and **Parts** shows them.
- **The filter** keeps what matches a name, kind, method or `File.cs:12`, with the rows that lead to it. Enter picks
  the first match and Escape clears it.
- **The details** give the path to the element, each step a link, then what a screen reader is told and what the
  element does when used, as the script's `actions` says it.
- **Open in editor** goes to the element's line: in the command `CUSHTY_EDITOR` names, with `{file}` and `{line}` in
  it (`rider --line {line} {file}`), else VS Code if `code` is on the path, else the file in the system's app for
  it.

`check` lists what it finds, one line a problem in the form a compiler reports, so an agent can go straight
to the line. The rest of the script still runs (the `shot` after it, say) and the script exits 1 at the end:

```text
samples/Gallery/Pages/Rmm.cs:503: text-fit: Text "66% up to date" (in RmSummary) is 206 px wide in a 182 px box. Fix: let it wrap (Wrap()), ...
```

It looks for controls with no name a screen reader could say (`unnamed`), text wider or taller than its box
(`text-fit`), content cut off by a box that clips and doesn't scroll, or in a list left 0 px high (`cut-off`), or
running past the window
(`off-window`), controls under 24 × 24 with another close by (`small-target`), text a neighbour has pressed into
a letter or two before an ellipsis or a word a line (`squeezed`), a word cut in two at the end of a line
(`split-word`), text with a control drawn over some of it (`hidden-text`) and text under 4.5:1 against what's behind it,
3:1 from 24 px (`contrast`). It also finds what only eyes caught before: three or more siblings from one line
(a loop) with no id (`no-id`), two siblings with one id (`same-id`), a tile alone on the last line of a wrapping row (`lone-item`), a grid
child with a fixed width narrower than its cell (`cell-fill`), text at the very edge of the card it sits on
(`no-padding`), content running past a card that doesn't clip it (`spills`) and a control whose shortcut another one with the same chord answers first from everywhere but the control itself (`shortcut`), and a box that draws nothing and takes nothing lying over a control, which takes its clicks (`covered`; give it `.HitTest(false)`), and an element whose size or place isn't a number,
`float.NaN` given for no size where `Length.Auto` is meant (`not-a-number`), and a control missing one of the children it lays out, a `Drawer` with its panel and no page in it (`lacks-child`; a `LayoutState` of the app's own says so in `Lacks`). `ColorF.ReadableOn(background)`, `Theme.AccentText` and `Theme.Readable(text,
tint)` give a colour that passes. `check text-fit cut-off` checks only those; `check -contrast` leaves one
out. Decorations, disabled text and content inside a scroller are left alone. A problem the same line causes
many times (a list's rows) is reported once with how many. `sweep` runs `check` at the smallest size the
window allows (`WindowOptions.MinWidth`, `MinHeight`), just under and at each width the layout changes at, and
at its own, in light and dark, then each of those sizes at scales 1.5 and 2 (as laptops' screens have) in the
first theme, or at the sizes and themes given (`sweep 800x600 1400x900 dark`), labels each problem
`[800x600 dark]` or `[800x600 light@2x]` (`light+dark` where it's found in each; a problem at every scale says
none), then with the system's text at 1.5 times its size, at those sizes and each side of the widths the layout
changes at in that text (`Below(600 * TextScale)`), saying what only that broke (`[800x600 light text
1.5x]`: `Width(44)` round "100%"), and goes back to where it was. A layout that changes with the window says where with
`Below(1200)`, `ByWidth(1200, narrow, wide)` or `ByWidth(900, small, 1300, medium, large)`, and `Ui`
remembers each width asked (`Ui.Breakpoints`), so `sweep` finds them with nothing to keep in step: the tightest
a wide layout gets, at the breakpoint itself, is where it most often breaks. A part of a page that lays out by the
room it's given rather than the window's (a container query: a panel beside a sidebar, a card in a grid) asks its
own container, open in its `using`: `bool stacked = panel.Below(600)`, or `panel.ByWidth(...)`. The answer is from
the width it was last laid out at, the window's before its first layout, and where the layout that follows
crosses the width the window is described again before it's shown, so its first frame is right. `sweep` finds the
window widths where such an answer changes, by resizing the window, and checks each side of them too.
docs/quick-start.md has a whole page that does it, under Phone layouts.

Every command prints `ok` or `error: ...` (a lookup that finds nothing lists up to five names it likely meant; one
that finds several lists them, and `tree "name"` prints each; with a dialog open, a name means the dialog's
element). A request from the app that matched nothing, a `Focus`, `ScrollIntoView` or `ScrollToRow` whose id no
element has, prints `note: ...` before the `ok` of the command that caused it. `help` lists
the commands on one screen, `help click` says all that `click` takes and `help all` prints everything. A `tree` past
6,000 characters is an outline, as deep as fits; `tree "name"` opens a part and `depth=all` the whole. `CUSHTY_HEADLESS_GPU=0` runs with no GPU (everything but `capture`), in an app's own tests too: a build
machine with none draws in software, which is most of a test's time.
`CUSHTY_HEADLESS_SCALE=1.5` sets the pixel density, and `CUSHTY_HEADLESS_SHUFFLE=random` (or a seed) runs the rest
of awaiting commands shuffled, printing the seed. In tests, `HeadlessHost` does the same from C#
(`host.Click("Save", Role.Button)`, `host.FindAll("Save")`, `host.Dump()`, `host.Capture()`, `host.Close()`); docs/quick-start.md has
a whole test.

## Analyzers: mistakes found as you type

An app (an `Exe` or `WinExe`) built in this repository, or outside it importing `build/CushtyUI.App.targets`, gets CushtyUI's Roslyn analyzers, so the
compiler and the editor report these at the line:

| Rule | Severity | Finds |
|---|---|---|
| CUSHTY001 | warning | a `string` built with `$""` each render and passed to a `Ui` or `Element` call, or chosen by `? :` before `Text`, or made by a call passed straight in (`n.ToString()`, `string.Format`, `string.Join`, `FormattableString.Invariant`); a helper of the app's own isn't followed; the message says which fix (`Text` in each branch, `Format`, a field) |
| CUSHTY002 | info | a literal colour (`new ColorF(...)`, `ColorF.FromRgb(0x...)`) passed to a fill, border or text colour, where a theme colour follows light and dark; shadows are left alone |
| CUSHTY003 | warning | `.Width(1).Grow()` and the like along the line's axis, a basis of one pixel to make growing elements equal: use `.Share()` |
| CUSHTY004 | warning | an element made in a loop with no `Id()`, where neither it nor a parent with an id inside the loop says which one it is; calls marked `[SetsId]` give themselves one (`TableRow`) |
| CUSHTY005 | warning | a clickable element holding only icons, or `Button("", SaveCommand)` / `Button(icon, SaveCommand)`, with no `.Label()` or `.Tooltip()`, so a screen reader has nothing to say. A tooltip names an element with no label of its own, so `.Tooltip("Larger text")` alone does both; a `label:` beside it is only for a name that differs |
| CUSHTY006 | error | a `[Command]` method that can't be made a command: static, returning a value (an `async Task` one is made `async void`), generic, taking more than two values, two references, values over 8 bytes together, a struct with references in it (a `Command`) or a `ref`, or in a class that isn't `partial` |
| CUSHTY007 | warning | a lambda in a method taking a `Ui` that captures something: capturing a local, its closure is made where the local's scope starts, every render, whether or not the lambda's line runs; capturing the page, a new delegate each time it runs. Use a loop for `Find` or `Any`, a `[Command]` for a click, or move the code into a method of its own |
| CUSHTY009 | warning | a container that opens made as a statement of its own, `Row().Gap(8);`, or as the body of a `void Bar() => Row();`, with nothing to close it: what follows goes in it to the end of the render and the frame ends with "Unbalanced Open/Dispose". Put a `using` round it; its block is what goes in it |
| CUSHTY011 | warning | a page's field, property, event or nested type named as one of its calls (a `TableState` called `Table`, a `bool Menu`): in the page the name finds the member, so `Table(...)` fails at every call. Name it for what it holds (`TableState`, `OpenMenu`) |
| CUSHTY012 | warning | a container kept in an `Element` local, `Element list = ListBox();` or `row = Row();`: it can't go in the `using` that closes it and has no `RowsOnScreen` or `Below`. Declare it `Container`. Passing a container where an element is asked for, or returning one after its `using`, is fine |
| CUSHTY013 | warning | a page's `[Command]` method taking a `UiContext`, `void Copy(UiContext ui)`: the page's bare calls reach the window the command runs for (`Now`, `Focus("id")`, `SetClipboard(text)`, `OpenWindow(...)`, `Context` for the rest), so drop the parameter |
| CUSHTY014 | warning | a page's constructor starting async work, `LoadSessions()` an `async void` or `_ = LoadAsync()`: nothing awaits it there and its awaits carry on on the thread pool, writing state the render reads; start it in `Started(ui)`, which runs as a command does |
| CUSHTY015 | warning | waiting on a task on the app thread, `task.Result`, `task.Wait()`, `task.GetAwaiter().GetResult()` or `Task.WaitAll`, in a page or a class it calls: an await in the task carries on on the app thread, which the wait holds, so the window hangs; `await` it in an async command or `Run(...)` it. `Main`, a lambda, `Task.Run(...)`'s task and one awaited or checked `IsCompleted` first are left alone |
| CUSHTY016 | warning | a second `Content(...)` in one render: after one that runs on every path to it, before one on every path from it, or in a loop; two in an if and its else, two cases of a switch or the sides of a `?:` are one or the other and left alone |
| CUSHTY017 | error | a key in a translation (`Strings/fr.txt`) that the source language's file doesn't declare: a typo, or a key renamed there; the message names the nearest key |
| CUSHTY018 | error | a line of a `Strings` file it can't use: no `=`, a hole the key doesn't take (`{nmae}`), a hole of a type a phrase can't hold, more than four holes, a translation declaring holes, a plural with no `other` form, a key twice |
| CUSHTY019 | warning | a translation lacking keys the source has, counted and named once a file: they show in the source language until translated |
| CUSHTY020 | warning | a plural key lacking a form its language uses for whole numbers (French `one many other`, Polish `one few many other`), or a language CushtyUI has no plural rule for yet |
| CUSHTY021 | warning | a hole's format that doesn't suit its type: a number's (`{name:N0}`) on a string or an enum, a date's letters (`{count:dddd}`) on a number, a number's (`{day:N0}`) on a date, a format .NET can't read |
| CUSHTY022 | info | in an app with a `Strings` folder, words a person reads passed as written, `Text("Save changes")`, `label: "Close"`: shown in English in every language; the message names the file and the key to add (`Strings.SaveChanges`) |
| CUSHTY023 | info | one sentence made of two keys, `$"{Strings.New} {Strings.Messages}"`: another language may need the words in another order, so make it one key with holes |
| CUSHTY100 | warning (build) | `CushtyPlatform` is `sdl` or `any`, which bring SDL and are for CushtyUI's own tests: leave it out; `-p:CushtySystemLibraries=true` if it's meant |

`<CushtyAnalyzers>false</CushtyAnalyzers>` in the project turns CUSHTY001 to 005, 007, 009, 011 to 016, 022 and 023 off
(the commands are still made, and a `Strings` folder is still checked), and `<NoWarn>CUSHTY002</NoWarn>` or a
line in `.editorconfig` (`dotnet_diagnostic.CUSHTY004.severity = none`) turns one off. They run in the
compiler only, nothing ships with the app.

## Accessibility

On Linux, apps are on the AT-SPI accessibility bus whenever the desktop has accessibility on (Orca or
another assistive tool asked for it). Roles, names, states, values and text come from the same
semantic tree as the headless dump. Assistive tools act through the same handlers as pointer and
keyboard input: focus, click and toggle, slider values, and text, caret and selection.

On Windows the same tree is exposed through UI Automation (Narrator, NVDA, Inspect): each window answers
`WM_GETOBJECT` with a provider, and each element is a fragment with the name, control type, bounds, state and the
patterns its role has (Invoke, Toggle, Value, RangeValue, SelectionItem, ExpandCollapse); a table's rows join and
leave its selection as Ctrl+click does, and anything the tree says expands answers ExpandCollapse; focus moves are
raised as events. Nothing is built until a client asks. Not yet there: text patterns (caret and selection), grid and table
patterns, and live-region announcements.

On macOS VoiceOver reads the same tree as NSAccessibility elements, described only once it asks.

A control is named by its own text, or by `.Label("...")`, or by a label elsewhere with
`.LabelledBy(id)`. The lookup finds the nearest element with that id, so a repeated row can use the
same id in each copy. `.DescribedBy(id)`, `.Description("...")` and tooltips give the description a
screen reader reads after the name:

```csharp
Text("Volume", id: "label");
Slider(volume).LabelledBy("label");
```

The dump marks a control with no name as `unnamed`, and the script command `names` fails if there are
any.

The bridge speaks D-Bus itself, in C# (`CushtyUI.DesktopBus`), so it needs no D-Bus library. It does its slow work
on a background thread and costs nothing per frame unless a screen reader is listening.

| Variable | Effect |
|---|---|
| `CUSHTY_ACCESSIBILITY=0` | turns the bridge off |
| `CUSHTY_ACCESSIBILITY=1` | connects even when accessibility is off, and logs problems |
| `CUSHTY_ACCESSIBILITY_TRACE=1` | logs every request and event |

The test `AScreenReaderCanReadAndDriveTheAppOverAtSpi` drives an app over the real bus from Python
(PyGObject `Atspi`, as Orca does). It is skipped where there is no bus or no Python.

## The package

`CushtyUI`, on NuGet, is the one package: the components, the primitives, the window host, every renderer and
the analyzers. An app that wants the components inherits `App`; one that makes everything
itself inherits `UiApp`, and NativeAOT leaves out the components it doesn't use.

```bash
dotnet pack packaging -c Release   # in artifacts/packages
```

The package has `build/CushtyUI.App.targets`, the same file as the repository's, and no native library, so one package does
every system and processor. `dotnet publish` of a `PublishAot` app on it makes one executable without
`CushtyStaticNative` being set. `PackageTests` packs it and runs an app of each kind.

## Layout

```
src/CushtyUI.Imaging.Codecs   the image decoders (PNG, JPEG, GIF, BMP, QOI, WebP and the rest), depending on nothing
src/CushtyUI.Text.Unicode     Unicode's bidi, line breaking and character tables, depending on nothing
src/CushtyUI.Text.Fonts       font files read in C#: outlines, CFF, colour glyphs, character maps (on Unicode, Codecs)
src/CushtyUI.DesktopBus       D-Bus for Linux's desktop services, depending on nothing
src/CushtyUI.Core             pure engine (on Imaging.Codecs alone): geometry, Motion (SpringSpec, Spring, SpringTrack,
                              clocks), Scene, Compositing (commands, SPSC queue, Compositor, PresentationSnapshot),
                              Text (ITextShaper/IGlyphRasterizer, TextLayout, GlyphCache), Diagnostics
src/CushtyUI                  UI primitives (Ui/Element fluent builder, ElementTree reconciliation, flex/grid layout,
                              styles, semantics) and portable app runtime (AppBase, UiApp, UiView, UiContext)
src/CushtyUI.Components       built-in themed widgets (Button, Card, Table, TreeView, Tabs, Menus, Fields, RichText, ...)
                              and App / View bare-call shorthands, all on the primitives' public calls
src/CushtyUI.Hosting          what runs an app: DesktopHost in its windows, HeadlessHost in none, the loop and the render
                              thread, and the platform's screen-reader bridges, which read the UI:
  Platform/Uia                the accessibility tree over UI Automation (Windows)
  Platform/AtSpi              the accessibility tree over AT-SPI (D-Bus), and the settings portal
src/CushtyUI.Platform         what's asked of the system and the GPU, knowing Core, the text libraries and DesktopBus,
                              never the UI; no folder names another's:
  Platform/Win32              CushtyUI's own windows and input on Windows
  Platform/Wayland, X11       the same on Linux, with what the two share in Platform/Linux
  Platform/Cocoa              the same on macOS
  Platform/Pacing             when each frame starts, from DWM's timing on Windows and Wayland's presentation feedback
  Platform/Sdl3               SDL3's windows and input, in the tests' build alone: LibraryImport bindings, event translation
  Graphics/D3D11              Direct3D 11 renderer, the default on Windows
  Graphics/Vulkan             Vulkan renderer, the default on Linux
  Graphics/Metal              Metal renderer, the default on macOS
  Graphics/Gles               OpenGL ES 3.0 renderer through EGL, its GLSL ES made from the HLSL (eng/gles-shaders.cs);
                              the quads' data in storage buffers under 3.1, in textures under 3.0 and WebGL 2
  Graphics/SdlGpu             SDL_GPU renderer, in the tests' build alone: one instanced SDF quad pipeline (HLSL, compiled ahead of time)
  Text/FreeType               the app's fonts, mapped from their files; shaper, rasterizer and system font lookup
src/CushtyUI.Web              shared WebGPU (WebGL 2 where there's none) + Canvas2D browser host (WebAppHost,
                              cushtyui-web.mjs, cushtyui-webgl.mjs), and the
                              accessibility tree as hidden DOM elements over the canvas (WebSemantics)
src/CushtyUI.Web.BrowserWasm  .NET browser-wasm provider
src/CushtyUI.Web.NetWasm      NetWasm.Sdk provider
src/CushtyUI.Analyzers        Roslyn analyzers (CUSHTY001 to 023) every app builds with, never shipped in one

Which project may reference which, and which may see another's internals, is held by ArchitectureTests: a new
reference or friend assembly is added there, on purpose, with the reason.
packaging                     the NuGet package, CushtyUI, made from the libraries above
samples/WebGallery            the Gallery in a browser
samples/Gallery               every control and showcase app, the benchmarks' target (--live)
samples/TvLauncher            a home screen for an Android TV, in a window with made-up apps on a PC
tests/CushtyUI.Tests          TUnit tests (also run under NativeAOT)
```

An app is built on five: `CushtyUI`, and its Core, Components, Platform and Hosting, with the analyzers.
`CushtyUI.Core` depends on the image decoders alone; its text interfaces are implemented by `CushtyUI.Text.FreeType` (in CushtyUI.Platform) on desktop and Canvas2D in the browser. The portable app API (`AppBase`, `App`, `UiApp`, `UiContext`) exposes no SDL or OS types.

See [docs/architecture.md](architecture.md) for the design.

## Licences

CushtyUI is under the MIT licence ([LICENSE](../LICENSE)), but for `HunspellDictionary.cs` and
`HunspellDictionary.Suggest.cs`, made from Hunspell and under its MPL 1.1. The libraries it links in, and what an app
built on it should include when it ships, are in [THIRD-PARTY-NOTICES.md](../THIRD-PARTY-NOTICES.md).
