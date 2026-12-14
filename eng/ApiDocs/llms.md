# gpu-cs

> A minimal, NativeAOT-first, GPU-accelerated UI framework for C#/.NET 10. SDL3 for windows, input and
> drawing (SDL_GPU), springs on a render thread. Apps describe the window from state in `Render()`, a
> container's children nested in its `using` block and its settings chained after the call, and change state in
> `[Command]` methods; steady frames allocate nothing.

Every app runs headless from a script (`--headless -c "check; shot a.png"`), so an agent can find elements,
drive them, check a page for problems with file and line, and look at screenshots without a display.

## A new app

A folder with three files. `GpuCs.App.targets` brings the analyzers, the native libraries, NativeAOT and the
usings (`GpuCs.UI`, `GpuCs.Text`, `GpuCs.Text.FreeType`, `GpuCs.Desktop`), so no file needs a `using` line.

{{app}}

Builders like `Row`, `Column`, `Card`, and `Field` open a scope as they are made. Put their children in a `using`
block. Use `Box()` for a leaf and `using (Column()) { ... }` for a box with children. A call takes what the element is:
its own content (a text, a command and a label) and its
`id:`, `role:` and `label:`; how it's laid out, looks and acts chains after it, layout first, then look, then
input: `Row(id: note.Id).Gap(8).PadX(12).PadY(8).Fill(Colors.Surface).Border(1, Colors.Border).Radius(8).OnClick(OpenCommand)`.
A value that may be absent stays in the chain: a setter given null does nothing (`.TextColor(bad ? Colors.Danger : null)`),
and one that takes nothing takes a bool (`.Center(centred)`). A `[Command]` method in a partial
class becomes `AddCommand`, `RemoveCommand(id)` for one taking a value and `MoveCommand(card, -1)` for one taking
two; the window renders again after each.
A field given no command (`DateField(_from, label: "From")`) keeps its own value and re-renders as it changes;
so does a table (`Table(state, count, id: "files")`), which keeps its selection and sort.

`dotnet run -- --headless -c "size 900 600; check; sweep; shot a.png"` checks it; AGENTS.md has the loop and a session
kept open (`tail -f cmds.txt | dotnet run --no-build -- --headless > out.log`, 0.1 s a command, not 5 to 8 s a run).
A card titled by bold text first in it (or `.Role(Role.Heading)`) is named by it: `shot c.png "Ingredients" group`. `theme light` or
`theme dark` picks one; a script types only into what has focus (`click "Email" textfield; type "a@b.c"`, or
`typeinto "Email" "a@b.c"`); `tree :41` shows what line 41 of your page made; `expect "Order 3" option selected`,
`expect "Refund order" gone`; `advance 0.5` moves the clock (a toast timing out). A `shot` after a click shows what
it settles to; a transition as it runs is `click "Reader" tab nosettle; film t.png 0.45`, every frame in one sheet. With a dialog open, a name
means the dialog's element (`click "Refund" button`).

## What there is

- Layout: `Row Column Box Grid Spacer Split`, `.Scroll()` on a column to scroll it, and the settings under
  [Every call](#every-call) (`.PadX(12).PadY(8)`, `.PadTop(8)` for one side, `.Pad(12).PadTop(16)` for all but
  one, each changing only its sides; `.Margin(new Edges(Top: 16))` for room above one child of a column, on top of its gap); a column stretches
  its children across but a button keeps its width (`.SelfStretch()` or `.FillWidth()` widens it);
  `Grow()` splits spare space after sizing to content. `Share()` splits by weight alone. Both follow the parent's
  main axis, as does `Shrink()`. `FillWidth()` always asks for width.
  breakpoints `Below(w)`, `ByWidth(w, narrow, wide)`; by a container's own width, inside its using,
  `using (Container<Msg> panel = Column(id: "panel").Grow()) { bool stacked = panel.Below(600); ... }`.
  Side by side when wide, stacked when narrow:
  `Row().Gap(16).Direction(narrow ? Axis.Column : Axis.Row)`, its columns `.Share()` (stacked, each keeps
  its height). A value worked out from state goes in a local before the call: `bool stacked = Below(900);` then
  `Column().FillWidth(stacked).Share(!stacked)`. What shrinks by default (an ellipsised or wrapping text, a growing
  child) keeps its size with `.Shrink(false)`. Over its parent, out of flow: `.Pin(Align.End, Align.Start)`,
  or moved from there, `.Pin(Align.Center, Align.End, 0, -14)`. Both count from inside the parent's padding.
  One drawn over a control that shouldn't take its clicks (a shade, a badge): `.HitTest(false)`.
  A share of the parent: `.MaxHeightOfParent(0.55f)` (CSS's `max-height: 55%`). A `.MinWidth(0)` lets a child shrink
  below its content, as in CSS. A fixed `.Height()` below a control's own minimum (a select's 30) wins. A split sizes
  either pane with a max for each: `new SplitState(320, sized: SplitPane.Second, maxSecond: 400)`. A box whose
  content the page moves itself (a reader by line): `.ScrollsItself(ScrollMode.Both)`, clipped, not cut-off to check.
  Its `OnWheel` hears a text selection dragged past its edge too, in pixels, faster the further past (10 px/s a
  px, 80 to 4,000), and a selection in rows with ids outlives them: rows that leave and come back are selected again.
- Gradients: `.Gradient(GradientFill.Linear(from, to, 90))` (`Radial`, `Stripes`, and `Checker(colour,
  ColorF.Transparent, 8)` behind a transparent image).
- Look: `.Fill(Colors.Surface).Border(1, Colors.Border).Radius(8).Shadow(...)` and the rest under
  [Every call](#every-call); motion is on by default, `.Snap()` off, `.Animate(spring)` another; the system's
  reduced motion and text size apply by themselves (`TextScale`; headless `textscale 1.5`, `motion reduced`). A path keeps its end with
  `.Ellipsis(EllipsisAt.Start)` (or `Middle`). Code and checksums: `.Font(FontId.Monospace)`, the system's, with
  `.Bold()` and `.Italic()` staying monospace; tabs stop every 8 spaces, or `.TabSize(4)`. Text is left to right,
  as a browser's is; text in any language (a message's body) sets `.TextDirection(TextDirection.Auto)` to run as
  its first strong letter does, and a right-to-left app sets its theme's `TextDirection`.
  A checkbox's, radio button's or switch's `.TextColor()` is its label's.
  Highlighted code, a run a token: `_code = new StyledText(text, runs)` when highlighted, each
  `new StyledRun(start, length, (int)kind)`, then `Paragraph(_code, looks).Wrap()` with
  `ReadOnlySpan<SpanLook> looks = [new(Colors.Text), new(Colors.Accent, Bold: true), ...]` a kind each; the same text costs
  a render nothing.
- Controls: `Button("text", SaveCommand, ButtonKind.Standard|Primary|Destructive|Link|Ghost)`,
  `Button(Icons.Back, "Orders", BackCommand)` (the stock icons are under [Every call](#every-call); with no text,
  `label: "Close"`; a picker showing its value, `Button("Large", PickCommand, label: "Model: Large")`),
  `Badge(text, NoticeKind.Success|Warning|Error|Info|Neutral)`, `Avatar(name, color, size)`, and every other
  control under [Every call](#every-call).
- A sidebar: `using (Tabs(TabLook.Sidebar, label: "Folders")) { Tab("Inbox", on, PickCommand(0), icon, count: n); }`;
  `TabLook.Rail` shows the icons alone (add `.Tooltip(name)` to each tab).
- Open documents: `Tab(name, on, SelectCommand(i), CloseCommand(i), unsaved: dirty)` adds a close button, a dot
  while unsaved, and middle-click close.
- A text button already has a name. Give an icon-only button `label: "Close"`. Add `id: "email"` when code calls
  `Focus("email")`, or use a data id for a row whose identity must survive reordering.
- `ComboBox(state, values, Changed, descriptions: labels)`: each value with what it's for beside it, muted.
- Command palette: `readonly PaletteState _palette = new();`, a `PaletteCommand<Command>[]` made once
  (`new("Bold", BoldCommand, "Format", chord, icon, Keywords: "strong")`), `CommandPalette(_palette, commands,
  ClosePaletteCommand)` (nothing while closed), opened by `_palette.Open()` from `Shortcut(Keys.P, Ctrl|Shift, ...)`;
  taking a command closes it and sends its `Run`, the close command calls `_palette.Close()`. Its look:
  `style: new PaletteStyle { Width = 680, RowHeight = 32, FieldFill = ColorF.Transparent, ... }`. Listing files or
  headings: `words: new PaletteWords { Name = "Files", Search = "Search files", NoMatches = "No files match" }`.
- `MenuButton("Build", _open, ToggleCommand)` holds its `Menu(PopupPlacement.Above)` as a `MenuTitle` does: a
  picker; `color: Colors.MutedText, chevron: 16` restyle its label and chevron. `Theme.KeyCaps` draws shortcuts as a cap a key (menus, palette, tooltips, `ShortcutKeys(chord)`), and a
  tooltip names its element's `Shortcut`.
- `Banner(kind, text, close)` is standalone. Put custom content or actions in `using (BannerWithContent(kind,
  close: close)) { ... }`. Supply `text:` for a built-in label, or describe the banner's words first inside the block.
- Menus: `Menu`, `ContextMenu` (at the pointer, moved up to fit; a press outside goes on to what it's on) and
  `SubMenu` hold `MenuItem`, `MenuCheck`, `MenuSeparator` and `MenuHeading("Sort by")`, a muted heading over a
  group, lined up with the items' labels; a
  menu that may outgrow a short window takes `.Scroll(ScrollMode.Vertical)` and is its items' height until it can't be.
- A look for a state, chained, with no re-render: `.HoverFill(Colors.Hover)`, `.HoverTextColor(Colors.Accent)`,
  `.HoverBorder(Colors.Accent)`, `.PressedFill(Colors.Pressed)`, `.PressedTextColor(...)`, and on a drop target
  `.DragOverFill(lit).DragOverBorder(litBorder)`, where `ColorF? lit` is null unless the drag is one it takes.
- Drags from other apps: `.OnFileDrop(DropCommand)` on a target (on a dialog, its scrim too), `Drag.Files`/`Drag.Text`
  in the command;
  `OnFileDrag(enter: ShowHintCommand, leave: HideHintCommand)` for a hint while one is over the window, and
  `Now` for anything a render shows by time. Headless: `dragfile "name"` holds one, `dropfile`, `leavedrag`.
- Drags out to other apps: in an `OnDrag`'s command while it moves, `DragOut(DragOutData.FromFiles(path),
  DraggedOutCommand)` hands the press to the system (Wayland and X11; false elsewhere, as `CanDragOut` says
  beforehand), and `DragOutAnswer` says Copied,
  Moved or Cancelled in that command. Headless: `dragout copied` ends the last one.
- State and input: a control holds its state in an object you keep in a field. `TextField(editor, "hint")` with
  `editor = new TextEditor()`, `.OnChange(EditedCommand)` after each edit, `editor.Value` to read or set; `Select(new
  SelectState(), SelectOption[] { "Admin", "Viewer" }, RoleChangedCommand)`, `.Selected`; keys one at a time,
  `.OnKey(Keys.Enter, OpenCommand).OnKey(Keys.Up, KeyModifiers.Alt, MoveUpCommand)`, a key not bound going on to the
  elements around and a null command binding nothing (`.OnKey(Keys.Escape, replying ? CancelCommand : null)`; on a
  one-line field an unbound Escape leaves it). Window-wide keys:
  `Shortcut(Keys.F, KeyModifiers.Ctrl, FindCommand)`; `Keys.Down Up Enter Escape Tab F1..` are the key codes, and `Keys.BrowserBack`/`BrowserForward` a mouse's
  side buttons too. `WindowTitle(text)` in a render renames the window. Timers are asked for in a render too, each
  render that still wants one: `At(_uploadNext, StepCommand)` runs a command when the clock (`Now`) reaches a time,
  once for that time, and an infinite time asks for nothing; `RenderAt(Math.Floor(Now) + 1)` renders at a time (a
  clock, "3 s ago"); `RenderNextFrame()` renders at the next frame (a game, live data). A page not shown asks for none,
  so its timers wait while it's away. Something
  of your own that takes the focus: `.Focusable()`. From a command, in bare calls as in a
  render: `Focus("id")`, `ScrollIntoView("id")` (an
  error that appears under a field), `ScrollToRow("listId", row)` (a row of a Virtualize list that isn't realised
  yet), `rows.ShowAtTop(row)` (a `ListRows` list: a line at the top, `rows.TopRow` read in render, the
  `Virtualize(rows, edges, moved)` message as it changes; any number of rows, ten million lines or a hex view's
  268 million, to the pixel), `ScrollOffsetOf("id")` and
  `ScrollTo("id", y)` (where a scroller or table is, put back on Back), `ScrollRangeOf("id")` (how far it goes;
  `.OnScroll(Msg)` on the scroller hears it move, for a "jump to latest" button), `.Sticky()` on a child of a scroller
  (a group's header held at the top while its group shows, with what's in it; `.Sticky(top: 40)` holds it under a
  40 px row held above it), `BoundsOf`, `PointerIsIn("id")` and
  `FocusIsIn("id")` (a panel closing on a timer stays while used; `.OnFocusChange(Msg)` on a box hears the focus
  come into it or leave it); an id
  is an int, a long or a string, `id: "ing-7-name"` then `Focus("ing-7-name")`. A miss (no element with that id) is
  printed by the headless script as `note:`. `SetClipboard(text)` and `ClipboardText()` copy and paste;
  `IsHeadless` is true under `--headless` and in tests (don't open a file manager then). `.Error("Wrong password")`
  on a field turns its border, and its focus ring, red and marks it invalid.
- Landmarks a screen reader jumps between go on the container as its role: `Column(role: Role.Navigation, label:
  "Sessions")`, `Role.Main`, `Role.Region` and `Role.Complementary` (name them), `Role.Log` round a chat's
  messages and `Role.Article` round each.
- Markdown (a chat reply, a README): parse once and keep it, `_reply = MarkdownDocument.Parse(text)`, then
  `Markdown(_reply)` in Render draws headings, lists, quotes, tables and code blocks; `Markdown(_reply,
  OpenLinkCommand)` makes its links clickable, `_reply.LinkClicked` saying which in the command. A reply arriving
  in pieces: `_reply = MarkdownDocument.Parse(text, previous: _reply, streaming: true)` each piece reads only what
  changed and shows half-made `**bold` or a fence as made; parse the finished text once more without `streaming`.
  A long document in a scroller draws only the parts near what it shows. `Markdown(_reply, codeBlocks: DrawBlock)`
  lets the page draw fenced blocks itself (`bool DrawBlock(MarkdownPart part)`: `part.Language`, `part.Code`;
  true if it drew, false to show the code), a `mermaid` diagram from a library the app adds, say.
  `CodeBlock(code, "cs")` is one highlighted block. Their look: `new RichTextStyle { Code = FontId.Monospace,
  CodeFill = ..., CodeBorder = ..., WrapCode = true, InlineCodeFill = ..., LinkColor = ..., Syntax = ... }`.
- Work that waits: a `[Command] async void Refresh()` carries on on the app thread after each `await` and the
  window renders after it. The first load goes in `protected override async void Started(UiContext ui)`, which runs
  once before the first render as a command does, never in the constructor (GPUCS014), where an await carries on on
  the thread pool. Never wait on a task on the app thread (`.Result`, `.Wait()`, `.GetAwaiter().GetResult()`), in a
  page or a class it calls: its await waits for the thread the wait holds and the window hangs (GPUCS015); await it. A stream that never ends (a server's events) runs on a task of its own,
  `_ = Task.Run(() => ReadEvents())`, that hands what comes to the app with `Post(EventCommand(item))`, safe from
  any thread; a headless `wait "Reply" 5` lets real time pass for it.
- Files and popups: `ShowFileDialog(new FileDialog { Kind = FileDialogKind.Open, AllowMany = true },
  OpenedCommand)`, then `FileDialogAnswer.Paths` in that command (empty if cancelled; headless `dialog a.txt b.txt`
  answers it). `using (Popup(PopupPlacement.AboveEnd).OnDismiss(CloseCommand))` inside the button it opens from
  (`Below Above Left Right BelowEnd AboveEnd`). An app styled like a web page sets
  `ClickCursor = PointerCursor.Pointer` for the hand over what can be clicked; a chromeless top bar takes
  `.WindowDrag()`. A dialog that closes on a press outside it, as a picker does: `Dialog().OnDismiss(CloseCommand)
  .DismissOnScrim()` (the command palette does). A light through a text's glyphs, for "Working…":
  `Text("Working").Loop(LoopKind.Shimmer, 2)`.
- More state: `new TextEditor { Multiline = true }` for a text area (give it a Height or MinHeight), a code
  editor with `.TextColors(runs, colours)` (`StyledRun(start, length, look)`, look an index into the colours),
  `.TextMarks(marks)` (`TextMark(start, length, NoticeKind.Warning)`, a wavy line in that colour),
  `.TextMatches(matches, current)` (`TextMatch(start, length)`, what a find box found, highlighted; a field's
  selection stays, paler, while the focus is elsewhere),
  `.LineNumbers()` and `.Wrap(false)` (long lines scroll across instead of wrapping); `.ReadOnly()` to read, select
  and copy but not edit (a code viewer);
  `NumberField(new NumberState(value: 4, min: 1, max: 24))` (no command needed), read `.Value`, set with `.Set(6)`;
  `ChipField(chips, suggestions, TagsCommand)` with `chips = new ChipState()`, `chips.Chips` the list, `chips.Event` in
  that command (`ComboEvent.ChipAdded`, `ChipRemoved`, `ChipRefused` for one already there, `chips.Refused` naming it);
  each chip's button reads "Remove <chip>". `Icon(Icons.Menu)` draws in `theme.Text` unless given `.TextColor()`;
  an SVG path of any scale filling its box: `VectorPath.ParseToFit(data)`; `<circle>` and `<rect>`:
  `VectorPath.Circle(cx, cy, r)`, `VectorPath.Rect(x, y, w, h, rx)`; shapes in their own colours, one element:
  `VectorPath.Layered(24, new IconLayer(path, colour), new IconLayer(path, Gradient: ...))`, made once; a layer's
  colour from the theme, `ThemeColor: t => t.Field`; `Clip: shape`; `IconGradient.Down(start, end)` in the shape's
  bounds, as SVG's default units. Shapes and path data in one path: `new PathBuilder().Circle(12, 12, 4)
  .Path("M2 2h4v4h-4z").Build()`.
  A tree's rows: `new TreeRow(..., IconColor: Colors.Accent)`, `treeState.RowHeight = 24`. A code font without
  ligatures, in `DesktopOptions.AddFonts`: `fonts.Add(path, ligatures: false)`.
- A list to pick from (an inbox, a master-detail list): `using (ListBox(label: "Orders"))` and per row
  `using (ListItem(i == selected, PickCommand(i), id: id)) { ...row content... }`. One Tab stop; Up, Down,
  Home and End move and select; the selected row fills with `Theme.Selection` and its text stays readable. Long:
  `using (Container<Command> list = ListBox().Scrollbars().Virtualize(count, 48))`, then in it
  `foreach (int row in list.RowsOnScreen) { ... }`, the rows on screen. A long column among other content of a
  scrolling page: `foreach (int row in column.RowsNearView(keys))`, a key a row, the rest standing as space.
- A form field: `using (Field("Email address", error, "hint", id: "email")) TextField(...)`: the label
  names the control; a non-null error turns its border red, marks it invalid and shows under it, scrolled into view.
- A table on a page: `new TableState(new TableColumn("Member", 160, Share: 1), new TableColumn("Role", 100)) {
  RowHeight = 48, FitRows = true, Selectable = false }`, then `using (Container<Command> list = Table(table, n,
  ChangedCommand))` with `foreach (int row in list.RowsOnScreen)` in it, and per row
  `using (TableRow(table, row))` with one element per column (a Column for name over email).
  Without FitRows it fills its parent and scrolls, for a long list in a pane. `MovableColumns = true` lets titles
  be dragged to move their columns (`table.ColumnOrder`); a double click on a title's edge fits its column, or
  resets it with `EdgeDoubleClick = EdgeDoubleClick.Reset`; with `ScrollSideways = true`, `PinnedAtStart = 1` keeps
  the first column in place as the rest scroll sideways under it. `Striped = true` stripes the rows, and
  `Density = TableDensity.Compact` (or `Large`) sets them closer or further apart. `CellSelection = true` chooses
  cells rather than rows, the arrow keys moving across and down; read the cell from `FocusRow` and `FocusColumn`.
  A list read a page at a time: `MoreToLoad = true`, and on `TableAction.LoadMore` fetch the next rows (`Run`),
  then raise the count and set `MoreToLoad` and `Loading = false`; a row with a spinner shows while they come.
- Theme colours, `Colors.Surface` and the rest under [Every call](#every-call);
  `Colors.Readable(text, fill, under)` for a colour of your own that has to read.
  A colour as a soft fill behind text, never `IsDark ? ... : ...`: `Colors.Tint(Colors.Accent)` (a selected row),
  `Colors.Tint(tag, 0.16f)` stronger, `Colors.Tint(Colors.Success)` and `Colors.Tint(Colors.Error)` for a diff's
  lines; `Colors.Well` behind a count, a search box or inline code.
  An app's own pair of themes, following the OS between them: `Theme = Theme.Follow(myLight, myDark)`. Colours of
  the app's own ride on each: `myLight = Theme.Light with { AppColors = MyColors.Light }`, read in a render as
  `Colors.App<MyColors>().Faint`.
- Text with values in it, formatted into the render's own text with nothing allocated: `Text($"{n} items")`, and
  any control taking one text, `MenuItem($"Add {word}", AddCommand)`, `DialogTitle($"Save {name}?")`, and a name
  chained, `.Label($"Remove {name}")` (not `label:`, where it's a string first); a format
  after a colon, `{date:d MMM}`, and a culture first, `Text(culture, $"...")`. `Format($"...")` gives a span for the
  rest (a `? :`, a local, `Confirm`, a helper returning it). A record or a tuple in a hole makes a string each render: its parts go in.
- A heading a screen reader moves between: `.HeadingLevel(2)`. A footnote's number: `Span("1").Superscript()`;
  `.Subscript()` for H₂O. A value shown, not changed (a ticked task in a document): `.ReadOnly()`, not dimmed as
  `.Disabled()` is.
- Text sizes from the theme's scale: `.Caption() .Small() .Body() .Lead() .Heading() .Title() .Display()`, 12 to 32
  px unless the theme sets `CaptionSize` to `DisplaySize` (`Theme.Dark with { TitleSize = 28 }`); `.FontSize(n)` for
  a size off the scale. A scrollbar easier to grab:
  `Theme.Dark with { ScrollbarHoverThickness = 10, ScrollbarHover = ... }` widens and lights it under the pointer;
  `.Scrollbars(gutter: true)` keeps text out from under the bars (code, a document).

## Every call

Each name a page can use, from the libraries themselves; [docs/api](docs/api/README.md) has what each takes and
does, from its doc comment.

- Elements, made in `Render()`:
  {{elements}}
- Settings, chained after an element:
  {{settings}}
- A container's own, in its `using`:
  {{container}}
- From a render or a command, bare:
  {{page}}
- `Icons`:
  {{icons}}
- `Colors`:
  {{colors}}

## Docs

- [API](docs/api/README.md): each public type and member with its doc comment, a page a namespace
- [README](README.md): the element API, controls, text, layout, the headless script, analyzers, accessibility, building
- [AGENTS.md](AGENTS.md): how to build and check a page without seeing it, and how to change the framework
- [Architecture](docs/architecture.md): design, threads, measurements and known risks

## Examples

- [Gallery](samples/Gallery/GalleryApp.cs): 24 pages, one per area of the framework (`samples/Gallery/Pages/`)
- [Inbox page](samples/Gallery/Pages/Inbox.cs): text, scrolling, a virtualised list, text fields
- [Buttons and choices](samples/Gallery/Pages/Buttons.cs): checkboxes, switches, sliders, popups, tooltips
- [Mail page](samples/Gallery/Pages/Mail.cs): a message being written, with a rich-text editor and spellchecking

## Optional

- [Rune pitfalls](docs/rune-pitfalls.md): lessons from another GPU UI framework, mapped onto gpu-cs
- [Windows bring-up](docs/windows-bringup.md)
