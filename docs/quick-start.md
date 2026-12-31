# CushtyUI

> A minimal, NativeAOT-first, GPU-accelerated UI framework for C#/.NET 10. Its own windows on Windows, Linux
> (Wayland, X11) and macOS, D3D11 to draw on Windows, Vulkan or OpenGL ES on Linux and Metal on macOS, springs on a
> render thread.
> Apps describe the window from state in `Render()`, a container's children nested in its `using` block and its
> settings chained after the call, and change state in `[Command]` methods; steady frames allocate nothing.

Every app you run or build runs headless from a script (`dotnet run -- --ask 'check; shot a.png'`), so an agent can find elements,
drive them, check a page for problems with file and line, and look at screenshots without a display.

## A new app

A folder with three files, below, and `dotnet run` in it opens the window. (`dotnet new install CushtyUI.Templates`
adds a template, `dotnet new cushtyui -n Notes`, that writes them with an `AGENTS.md`; it isn't needed.) The package
brings the analyzers, NativeAOT and the usings (`CushtyUI`, `CushtyUI.Text`, `CushtyUI.Text.FreeType`,
`CushtyUI.Hosting`) by itself, so no file needs a `using` line and the project no `<Import>`.

```xml
<!-- Notes.csproj -->
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <OutputType>WinExe</OutputType>
    <TargetFramework>net10.0</TargetFramework>
    <Nullable>enable</Nullable>
    <ImplicitUsings>enable</ImplicitUsings>
    <PublishAot>true</PublishAot>
    <TreatWarningsAsErrors>true</TreatWarningsAsErrors>
    <WarningsNotAsErrors>NU1901;NU1902;NU1903;NU1904</WarningsNotAsErrors>
  </PropertyGroup>
  <ItemGroup>
    <PackageReference Include="CushtyUI" Version="0.2.4" />
  </ItemGroup>
</Project>
```

`WinExe` opens the window with no console: on Windows an `Exe` waits about half a second for one. It is the same as
`Exe` elsewhere. The `NU19` line keeps a security advisory on a package the SDK brings a warning: update the SDK.

To build against a checkout of CushtyUI instead of the package, reference two projects and the build file:
`<ProjectReference Include="../cushtyui/src/CushtyUI.Hosting/CushtyUI.Hosting.csproj" />`, the same for `CushtyUI.Components`, and `<Import
Project="../cushtyui/build/CushtyUI.App.targets" />`.

```csharp
// Program.cs. Fonts: the system's (Noto, DejaVu) unless given, as the Gallery gives Inter:
// new DesktopOptions { Fonts = new UiFontFiles { Regular = "Fonts/Inter-Regular.ttf", Bold = "Fonts/Inter-SemiBold.ttf" } }
// after the window. A variable font at two weights: { Regular = inter, Bold = inter, Weight = 440, BoldWeight = 530 }
var window = new WindowOptions { Title = "Notes", Width = 900, Height = 600, MinWidth = 360, MinHeight = 400 };
return DesktopHost.Run(new NotesApp(), window);
```

```csharp
// NotesApp.cs
public sealed partial class NotesApp : App
{
    private readonly List<(int Id, string Text)> _notes = [(1, "Buy milk")];
    private int _nextId = 2;

    // The window follows the OS's light or dark and fills itself with the theme's background; sweep checks both.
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

Builders like `Row`, `Column`, `Card`, and `Field` open a scope as they are made. Put their children in a `using`
block: .NET's scope pattern, as in `using (logger.BeginScope(...))`, closing the container at its brace. Use `Box()`
for a leaf and `using (Column()) { ... }` for a box with children. A call takes what the element is:
its own content (a text, a command and a label) and its
`id:`, `role:` and `label:`; how it's laid out, looks and acts chains after it, layout first, then look, then
input: `Row(id: note.Id).Gap(8).PadX(12).PadY(8).Fill(Colors.Surface).Border(1, Colors.Border).Radius(8).OnClick(OpenCommand)`.
A value that may be absent can stay in the chain: a setter given null does nothing (`.TextColor(bad ? Colors.Error : null)`),
and one that turns something on takes a bool (`.Center(centred)`, `.Muted(done)`), but for scrolling
(`.Scroll(narrow ? ScrollMode.Vertical : ScrollMode.None)`); one value of several worked
out from state takes the long form, `.TextSize(compact ? TextSize.Small : TextSize.Body)`, not `.Small()`. A `[Command]` method in a partial
class becomes `AddCommand`, `RemoveCommand(id)` for one taking a value and `MoveCommand(card, -1)` for one taking
two; the window renders again after each.
A field given no command (`DateField(_from, label: "From")`) keeps its own value and re-renders as it changes;
so does a table (`Table(state, count, id: "files")`), which keeps its selection and sort.

`dotnet run -- --ask 'size 900 600; check; sweep; shot a.png'` checks it, in a session the first ask starts and the next ones
find open: an edit is in it as soon as it's saved, and an answer takes about 1 s. The package's README (AGENTS.md in the
repository) has the loop. What a call takes is a line of the package's `docs/calls.txt`: `grep "^Table(" calls.txt`.
A card titled by bold text first in it (or `.Role(Role.Heading)`) is named by it: `shot c.png "Ingredients" group`. `theme light` or
`theme dark` picks one; a script types only into what has focus (`click "Email" textfield; type "a@b.c"`, or
`typeinto "Email" "a@b.c"`); `tree :41` shows what line 41 of your page made; `expect "Order 3" option selected`,
`expect "Refund order" gone`, `expect "Pharmacy" tablecell gone` (a table's row removed);
`advance 0.5` moves the clock (a toast timing out). A `shot` after a click shows what
it settles to; a transition as it runs is `click "Reader" tab nosettle; film t.png 0.45`, every frame in one sheet, and `record demo.mp4` films the rest of the script as a video ([how](reference.md#recording-a-video)). With a dialog open, a name
means the dialog's element (`click "Refund" button`).

## Publishing

`dotnet publish -r win-x64` (or `linux-x64`, `osx-arm64`) makes one executable, which needs the C++ build tools
NativeAOT asks for. **It leaves the developer tools out**: `--headless`, `--live` and the inspector (Ctrl+Shift+I) work
in what `dotnet run` and `dotnet build` make, and not in the app you ship.

| How it's built | Developer tools |
|---|---|
| `dotnet run`, `dotnet build`, with `-c Release` too | in |
| `dotnet publish` | **left out** |
| `dotnet publish -p:CushtyDevTools=true` | in, to debug the published app |
| `<CushtyDevTools>false</CushtyDevTools>` in the project | left out of every build |

A published app asked for one says it isn't there and how to publish with it.

## What there is

- Layout: `Row Column Box Grid Spacer Split Drawer`, `.Scroll()` on a column to scroll it; `Gap Pad PadX PadY PadTop PadBottom PadStart PadEnd Margin Size Width
  Height Min/MaxWidth Grow Share Shrink KeepSize FillWidth Justify JustifyCenter JustifyEnd AlignItems ItemsCenter ItemsEnd Wrap WrapItems Direction(Axis.Row|Column)`
  (`.PadX(12).PadY(8)`, `.PadTop(8)` for one side, `.Pad(12).PadTop(16)` for all but one, each changing only its
  sides; `.Margin(new Edges(Top: 16))` for room above one child of a column, on top of its gap); a column stretches
  its children across but a button keeps its width (`.SelfStretch()` or `.FillWidth()` widens it); Start and End
  are left and right, turned round in a language written right to left (`.Mirror(false)` keeps one left to right, `.Mirror(true)` in it follows the language again);
  `Grow()` splits spare space after sizing to content. `Share()` splits by weight alone. Both follow the parent's
  main axis, as does `Shrink()`. `FillWidth()` always asks for width.
  breakpoints `Below(w)`, `ByWidth(w, narrow, wide)` (a whole page under Phone layouts, below); by a container's own width, inside its using,
  `using (Container<Msg> panel = Column(id: "panel").Grow()) { bool stacked = panel.Below(600); ... }`.
  Side by side when wide, stacked when narrow:
  `Row().Gap(16).Direction(narrow ? Axis.Column : Axis.Row)`, its columns `.Share()` (stacked, each keeps
  its height). A value worked out from state goes in a local before the call: `bool stacked = Below(900);` then
  `Column().FillWidth(stacked).Share(!stacked)`. What shrinks by default (an ellipsised or wrapping text, a growing
  child) keeps its size with `.KeepSize()`. Over its parent, out of flow: `.Pin(Align.End, Align.Start)`,
  or moved from there, `.Pin(Align.Center, Align.End, 0, -14)`. Both count from inside the parent's padding.
  One drawn over a control that shouldn't take its clicks (a shade, a badge): `.HitTest(false)`.
  A share of the parent, whatever is beside it: `.WidthOfParent(0.5f)` (CSS's `width: 50%`), or at most,
  `.MaxHeightOfParent(0.55f)`. Texts of two sizes on one line (a number and its unit):
  `Row().ItemsBaseline()`. A `.MinWidth(0)` lets a child shrink
  below its content, as in CSS. A fixed `.Height()` below a control's own minimum (a select's 30) wins. A split sizes
  either pane with a max for each: `new SplitState(320, sized: SplitPane.Second, maxSecond: 400)`. A box whose
  content the page moves itself (a reader by line): `.ScrollsItself(ScrollMode.Both)`, clipped, not cut-off to check.
  Its `OnWheel` hears a text selection dragged past its edge too, in pixels, faster the further past (10 px/s a
  px, 80 to 4,000), and a selection in rows with ids outlives them: rows that leave and come back are selected again.
- Gradients: `.Gradient(GradientFill.Linear(from, to, 90))` (`Radial`, `Stripes`, and `Checker(colour,
  ColorF.Transparent, 8)` behind a transparent image).
- Drawing: `.Dots(Colors.Border, 20)` fills with a grid of dots 20 px apart, `Line(x0, y0, x1, y1)` and
  `Arrow(x0, y0, x1, y1, Colors.Accent, 3)` run between two points of the element they are in, over or under its
  other children as they come in the code. A click goes through them (`.HitTest()` with an `.OnClick(...)` takes it).
- Look: `Fill Border(1, theme.Border) Radius Shadow Opacity Glass LinearGradient TextColor FontSize Bold Italic Underline TextAlign
  Ellipsis`; motion is on by default, `.Snap()` off, `.Animate(spring)` another; the system's reduced motion and
  text size apply by themselves (`TextScale`; headless `textscale 1.5`, `motion reduced`). A path keeps its end with
  `.Ellipsis(EllipsisAt.Start)` (or `Middle`). Code and checksums: `.Font(FontId.Monospace)`, the system's, with
  `.Bold()` and `.Italic()` staying monospace; tabs stop every 8 spaces, or `.TabSize(4)`. Text is left to right,
  as a browser's is; text in any language (a message's body) sets `.TextDirection(TextDirection.Auto)` to run as
  its first strong letter does, and a right-to-left app sets its theme's `TextDirection`. Both reach the text in a
  container they're set on.
  A checkbox's, radio button's or switch's `.TextColor()` is its label's.
  Highlighted code, a run a token: `_code = new StyledText(text, runs)` when highlighted, each
  `new StyledRun(start, length, (int)kind)`, then `Paragraph(_code, looks).Wrap()` with
  `ReadOnlySpan<SpanLook> looks = [new(Colors.Text), new(Colors.Accent, Bold: true), ...]` a kind each; the same text costs
  a render nothing.
- Controls: `Button("text", SaveCommand, ButtonKind.Standard|Primary|Destructive|Link|Ghost)`, `Button(Icons.Back, "Orders", BackCommand)`
  (stock `Icons`: `Back Forward ChevronDown ChevronUp Search Close Check Plus Minus Menu More`; with no text,
  `label: "Close"`; a picker showing its value, `Button("Large", PickCommand, label: "Model: Large")`), `Checkbox Switch Radio RadioGroup
  Segmented Slider Select ComboBox CommandPalette Results TextField PasswordField SearchField NumberField DecimalField DateField TimeField
  ColorField Chip
  ChipField Tabs Tab
  TabPanel Menu MenuBar ContextMenu TrayIcon Tooltip Dialog Confirm MessageBox Toasts Banner Progress ProgressRing Spinner
  Skeleton Accordion Expander TreeView TreeItems TreeItem Table TableRow Virtualize RichTextEditor CodeEditor Plot Image Icon
  Paragraph Span Field
  Badge(text, NoticeKind.Success|Warning|Error|Info|Neutral) Avatar(name, color, size)`.
- A line chart: `readonly PlotSeries _sales = new(30);` (room for 30 values) in a field, `_sales.Set(values)` or
  `_sales.Add(value)` in a command (when full the oldest goes, so it scrolls; fewer fill part of the width, or all of it with `_sales.Slots = _sales.Count`), then
  `Plot(_sales, area: 0.2f, label: "Sales this month").FillWidth().Height(120).TextColor(Colors.Accent)`: the line in
  the text colour, `area` how strong the fill under it is, `fade: false` to keep it even to the bottom. It fills its height from the lowest value to the highest;
  `_sales.SetRange(0, 100)` fixes them. A value that's missing is `float.NaN`, which leaves a gap. Axis labels and a crosshair are elements of yours, placed with `XOf(i)`,
  `YOf(value)` and `IndexAt(x)`, each 0 to 1.
- A web page: `readonly WebViewState _web = new(address);` then `WebView(_web, ChangedCommand).Grow()`; the page's
  `cushtyui.postMessage(text)` arrives as `_web.TryTakeMessage(out text)`, `_web.PostMessage(text)` answers.
- A sidebar: `using (Tabs(TabLook.Sidebar, label: "Folders")) { Tab("Inbox", on, PickCommand(0), icon, count: n); }`;
  `TabLook.Rail` shows the icons alone (add `.Tooltip(name)` to each tab).
- Open documents: `Tab(name, on, SelectCommand(i), CloseCommand(i), unsaved: dirty)` adds a close button, a dot
  while unsaved, and middle-click close.
- A text button already has a name. Give an icon-only button `label: "Close"`. Add `id: "email"` when code calls
  `Focus("email")`, or use a data id for a row whose identity must survive reordering.
- A tree's rows: `TreeView(...).OnContextMenu(MenuCommand).OnDrop(DropCommand)`, the row read from the state in the
  command, `_tree.MenuRow` and `_tree.DropRow` (-1 under the rows). A table's the same, on `Table(...)` and its state
  (`_table.MenuRow`). Rows of your own content: `TreeItems(...)` with a
  `TreeItem(_tree, row)` for each of its `RowsOnScreen`.
- `ComboBox(state, values, Changed)` shows the values that hold what's typed (`Filters = false` on its state: all it's
  given); `descriptions: labels` puts what each is for beside it, muted.
- Command palette: `readonly PaletteState _palette = new();`, a `PaletteCommand<Command>[]` made once
  (`new("Bold", BoldCommand, "Format", chord, icon, Keywords: "strong")`), `CommandPalette(_palette, commands,
  ClosePaletteCommand)` (nothing while closed), opened by `_palette.Open()` from `Shortcut(Keys.P, Ctrl|Shift, ...)`;
  taking a command closes it and sends its `Run`, the close command calls `_palette.Close()`. Its look:
  `style: new PaletteStyle { Width = 680, RowHeight = 32, FieldFill = ColorF.Transparent, ... }`. Listing files or
  headings: `words: new PaletteWords { Name = "Files", Search = "Search files", NoMatches = "No files match" }`.
- A search with its results below it: `using (Results(_results)) { field; using (ResultList(label: "Results")) {
  Result(_results, name, OpenCommand(id), icon, id: id); } }`; the field keeps the focus, Down and Up light a
  result, Enter takes it.
- `MenuButton("Build", _open, ToggleCommand)` holds its `Menu(PopupPlacement.Above)` as a `MenuTitle` does: a
  picker; `color: Colors.MutedText, chevron: 16` restyle its label and chevron. `Theme.KeyCaps` draws shortcuts as a cap a key (menus, palette, tooltips, `ShortcutKeys(chord)`), and a
  tooltip names its element's `Shortcut`.
- Toasts: `Toasts(_toasts, ToastCommand)` last in `Render()`, `_toasts.Show("Saved", NoticeKind.Success)` from a
  command; they stack in the bottom right, or down from the top right under a title bar and toolbar with
  `.Pin(Align.End, Align.Start, 0, 96)`.
- A bar for a share (a chart's row, a quota): `Progress(fraction).Height(14).Radius(7).Label("Food")`, its fill
  clipped to the track's round ends and springing to each new value, in the accent or `color: Colors.Warning`. Two `Box().Share()`s give the same widths,
  but a share narrower than the bar is tall draws as a dot of its own.
- A ring or pie chart: in a `Row().Size(160)`, a `Box(id: slice).Absolute(0, 0).Size(160)` a slice with
  `.RingSlice(colour, fromDegrees, angleDegrees, thickness)`, 0 at 12 o'clock, going clockwise, square ends that meet;
  a thickness of half the size or more is a pie. `.RingArc(...)` is a gauge's one arc, round ends over a track.
- `Banner(kind, text, close)` is standalone. Put custom content or actions in `using (BannerWithContent(kind,
  close: close)) { ... }`. Supply `text:` for a built-in label, or describe the banner's words first inside the block.
- Menus: `Menu`, `ContextMenu` (at the pointer, moved up to fit; a press outside goes on to what it's on) and
  `SubMenu` hold `MenuItem`, `MenuCheck`, `MenuSeparator` and `MenuHeading("Sort by")`, a muted heading over a
  group, lined up with the items' labels; a
  menu that may outgrow a short window takes `.Scroll(ScrollMode.Vertical)` and is its items' height until it can't be.
- An icon in the system's tray: `using (TrayIcon(_icon, "Clips", ShowCommand)) { MenuItem(...); }`, there while it is
  described, the window hidden too. Its `using` is its menu; with no command a click opens it. `HasTray` says whether
  this desktop has a tray: ask before `Window.Hide()`.
- A look for a state, chained, with no re-render: `.HoverFill(Colors.Hover)`, `.HoverTextColor(Colors.Accent)`,
  `.HoverBorder(Colors.Accent)`, `.PressedFill(Colors.Pressed)`, `.PressedTextColor(...)`, and on a drop target
  `.DragOverFill(lit).DragOverBorder(litBorder)`, where `ColorF? lit` is null unless the drag is one it takes.
- A small picture enlarged (pixel art, a photo zoomed right in): `.Pixelated()` keeps its pixels sharp.
- A thumbnail on hover: `.TooltipImage(_thumb).Tooltip("cat.png")`, the picture fitted in a 160 px square
  (`.TooltipImage(_thumb, 120)`) over its caption, `_thumb` an `ImageSource` kept in a field.
- Drags from other apps: `.OnFileDrop(DropCommand)` on a target (on a dialog, its scrim too), `Drag.Files`/`Drag.Text`
  in the command;
  `OnFileDrag(enter: ShowHintCommand, leave: HideHintCommand)` for a hint while one is over the window, and
  `Now` for anything a render shows by time. Headless: `dragfile "name"` holds one, `dropfile`, `leavedrag`.
- Drags out to other apps: in an `OnDrag`'s command while it moves, `DragOut(DragOutData.FromFiles(path),
  DraggedOutCommand)` hands the press to the system (Wayland and X11; false elsewhere, as `CanDragOut` says
  beforehand), and `DragOutAnswer` says Copied,
  Moved or Cancelled in that command. Headless: `dragout copied` ends the last one.
- State and input: a control holds its state in an object you keep in a field. `TextField(editor, "hint")` with
  `editor = new TextEditor()`, `.OnChange(EditedCommand)` after each edit, `.OnKey(Keys.Enter, SearchCommand)` for
  Enter to submit it, `editor.Value` to read or set; `Select(new
  SelectState(), SelectOption[] { "Admin", "Viewer" }, RoleChangedCommand)`, `.Selected`; keys one at a time,
  `.OnKey(Keys.Enter, OpenCommand).OnKey(Keys.Up, KeyModifiers.Alt, MoveUpCommand)`, a key not bound going on to the
  elements around and a null command binding nothing (`.OnKey(Keys.Escape, replying ? CancelCommand : null)`; on a
  one-line field an Escape bound neither on it nor around it leaves it; Tab is bound only on the focused element itself, an editor indenting,
  and then needs a key that unbinds it, `tabMoves ? null : IndentCommand`). What's held at a click is `Modifiers`
  in its command, `if (Modifiers.HasFlag(KeyModifiers.Shift)) { ExtendTo(row); }`. A key let go is `.OnKeyUp(Keys.F8,
  StopCommand)`, and whether one is down now, for a game, `KeyHeld(Keys.Left)`. Characters typed with no field
  (a terminal, a game): `readonly TextState _typed = new();`, `.Focusable().OnText(_typed, TypedCommand)`, and
  `_typed.Text` in the command. Window-wide keys:
  `Shortcut(Keys.F, KeyModifiers.Ctrl, FindCommand)`, `Shortcut(Keys.Delete, DeleteCommand)`; the codes are
  under "Key names" below. `Content("Inbox")`, one a window, is what it shows: a column that fills its room, the
  window's main landmark and its title, following the page placed in it. Timers are asked for in a render too, each
  render that still wants one: `At(_uploadNext, StepCommand)` runs a command when the clock (`Now`) reaches a time,
  once for that time, and an infinite time asks for nothing; `RenderAt(Math.Floor(Now) + 1)` renders at a time (a
  clock, "3 s ago"); `RenderNextFrame()` renders at the next frame (a game, live data). A page not shown asks for none,
  so its timers wait while it's away. Something
  of your own that takes the focus: `.Focusable()`. From a command, in bare calls as in a
  render: `Focus("id")`, `Focus("tableId", row)` (a table's or tree's row), `ClearFocus()` (nothing has it, as after
  a press on an empty part of the window), `ScrollIntoView("id")` (an
  error that appears under a field), `ScrollToRow("listId", row)` (a row of a Virtualize list that isn't realised
  yet, or a line of a text field), `LineTopOf("fieldId", offset)` (how far down a field's text a character's line is,
  for `ScrollTo` to put it at the top), `ScrollToBlock("documentId", block)` (a rich text's or Markdown's heading, from an
  outline), `rows.ShowAtTop(row)` (a `ListRows` list: a line at the top, `rows.TopRow` read in render, the
  `Virtualize(rows, edges, moved)` message as it changes; `edges` comes near either end too, to load more rows while
  `rows.NearEnd` or `rows.NearStart`; any number of rows, ten million lines or a hex view's
  268 million, to the pixel), `ScrollOffsetOf("id")` and
  `ScrollTo("id", y)` (where a scroller or table is, put back on Back), `ScrollRangeOf("id")` (how far it goes;
  `.OnScroll(Msg)` on the scroller hears it move, for a "jump to latest" button), `.Sticky()` on a child of a scroller
  (a group's header held at the top while its group shows, with what's in it; `.Sticky(top: 40)` holds it under a
  40 px row held above it), `BoundsOf`, `PointerIsIn("id")` and
  `FocusIsIn("id")` (a panel closing on a timer stays while used; `.OnFocusChange(Msg)` on a box hears the focus
  come into it or leave it); an id
  is an int, a long or a string, `id: "ing-7-name"` then `Focus("ing-7-name")`. A miss (no element with that id) is
  printed by the headless script as `note:`. `SetClipboard(text)` and `ClipboardText()` copy and paste;
  `SetClipboard(_photo)` copies an `ImageSource`; each is false when the system didn't take it (another Windows app
  holding the clipboard) or the picture hasn't loaded;
  `await PictureOf("chart")` in an `async void` command is an element as the window shows it, to copy or
  `picture.SavePng(path)`: only what's on screen, so `ScrollIntoView("chart")` first, and null when none of it is;
  `ClipboardFiles()` are the files copied in a file manager and `ClipboardImage()` a copied picture as a PNG's bytes
  (`ImageSource.FromEncoded`): read them in a command bound to `.OnKey(Keys.V, KeyModifiers.Ctrl, PasteCommand)` on
  the page, which a focused field passes on when the clipboard has no text;
  `IsHeadless` is true under `--headless` and in tests (don't open a file manager then). `.Error("Wrong password")`
  on a field turns its border, and its focus ring, red and marks it invalid.
- Landmarks a screen reader jumps between go on the container as its role: `Column(role: Role.Navigation, label:
  "Sessions")`, `Role.Region` and `Role.Complementary` (name them), `Role.Log` round a chat's
  messages and `Role.Article` round each.
- Markdown (a chat reply, a README): parse once and keep it, `_reply = MarkdownDocument.Parse(text)`, then
  `Markdown(_reply)` in Render draws headings, lists, quotes, tables and code blocks; `Markdown(_reply,
  OpenLinkCommand)` makes its links clickable, `_reply.LinkClicked` saying which in the command. A reply arriving
  in pieces: `_reply = MarkdownDocument.Parse(text, previous: _reply, streaming: true)` each piece reads only what
  changed and shows half-made `**bold` or a fence as made; parse the finished text once more without `streaming`.
  A long code block stays quick as it grows, with nothing more to call. A long document in a scroller draws only the
  parts near what it shows. `Markdown(_reply, codeBlocks: DrawBlock)`
  lets the page draw fenced blocks itself (`bool DrawBlock(MarkdownPart part)`: `part.Language`, `part.Code`;
  true if it drew, false to show the code), a `mermaid` diagram from a library the app adds, say.
  `CodeBlock(code, "cs")` is one highlighted block. Their look: `new RichTextStyle { Code = FontId.Monospace,
  CodeFill = ..., CodeBorder = ..., WrapCode = true, InlineCodeFill = ..., LinkColor = ..., Syntax = ... }`.
- Work that waits: a `[Command] async void Refresh()` carries on on the app thread after each `await` and the
  window renders after it. The first load goes in `protected override async void Started(UiContext ui)`, which runs
  once before the first render as a command does, never in the constructor (CUSHTY014), where an await carries on on
  the thread pool. Never wait on a task on the app thread (`.Result`, `.Wait()`, `.GetAwaiter().GetResult()`), in a
  page or a class it calls: its await waits for the thread the wait holds and the window hangs (CUSHTY015); await it. A stream that never ends (a server's events) runs on a task of its own,
  `_ = Task.Run(() => ReadEvents())`, that hands what comes to the app with `Post(EventCommand(item))`, safe from
  any thread; a headless `wait "Reply" 5` lets real time pass for it.
- Files and popups: `FileDialogResult answer = await ShowFileDialog(new FileDialog { Kind = FileDialogKind.Open,
  AllowMany = true })` in an `async void` command, then `answer.Paths` (empty if cancelled; headless `dialog a.txt
  b.txt` answers it). To save, `Kind = FileDialogKind.Save, FileName = "report.csv"` suggests the name
  (`Location` is the folder to start in), and `answer.Path` is where to write, null if cancelled. `using (Popup(PopupPlacement.AboveEnd).OnDismiss(CloseCommand))` inside the button it opens from
  (`Below Above Start End BelowEnd AboveEnd`). A control that isn't opened with `using` opens with `Within`:
  `using (Within(Button("Sort", ToggleSortCommand))) { if (_sorting) { using (Menu().OnDismiss(ToggleSortCommand)) { ... } } }`.
  Choosing a menu item closes the menu, by its `OnDismiss`; a `MenuCheck` leaves it open (`role: Role.RadioMenuItem` for one choice of several). An app styled like a web page sets
  `ClickCursor = PointerCursor.Pointer` for the hand over what can be clicked; a chromeless top bar takes
  `.WindowDrag()`. A question in an `async void` command is `if (await Ask("Remove Milk?", "It can't be undone.", "Remove"))
  { ... }`, false for Cancel and Escape; the same dialog shown by the page while a field says so is
  `Confirm("Remove Milk?", "It can't be undone.", "Remove", RemoveCommand, CancelCommand)`. The other button always says Cancel. A dialog with buttons of your own, shown while a field says so:
  `if (_renaming) { using (Dialog().OnDismiss(CancelCommand)) { DialogTitle("Rename"); TextField(_name, label: "Name").FillWidth();
  using (Row().Gap(8).Justify(Justify.End)) { Button("Keep it", CancelCommand); Button("Rename", RenameCommand, ButtonKind.Primary).Default(); } } }`.
  A dialog that closes on a press outside it, as a picker does: `Dialog().OnDismiss(CloseCommand)
  .DismissOnScrim()` (the command palette does), and one over the whole window: `Dialog().FillWindow()`. A light through a text's glyphs, for "Working…":
  `Text("Working").Loop(LoopKind.Shimmer, 2)`.
- More state: `new TextEditor { Multiline = true }` for a text area (give it a Height or MinHeight), a code
  editor with `.TextColors(runs, colours)` (`StyledRun(start, length, look)`, look an index into the colours),
  `.TextMarks(marks)` (`TextMark(start, length, NoticeKind.Warning)`, a wavy line in that colour),
  `.TextMatches(matches, current)` (`TextMatch(start, length)`, what a find box found, highlighted; a field's
  selection stays, paler, while the focus is elsewhere),
  suggestions under a field, typing going on: `editor.Suggesting = true` while their `Popup` shows, which leaves the
  focus in the field, and Up, Down, Enter and Tab to its `.OnKey(Keys.Down, NextCommand)`;
  `Popup().AtCaret(back: _word.Length)` opens it at the caret, under the start of the word (over a rich text editor leave
  out `.OnDismiss`, which would take the focus from it);
  `.LineNumbers()` and `.Wrap(false)` (long lines scroll across instead of wrapping); `.ReadOnly()` to read, select
  and copy but not edit (a code viewer);
  `NumberField(new NumberState(value: 4, min: 1, max: 24))` (no command needed), read `.Value`, set with `.Set(6)`,
  which always holds a number (cleared, it goes back to the one before);
  an exact amount is `DecimalField(_price)` with `_price = new DecimalState(12.50m, currency: "£")` (the sign is
  optional), its `.Value` a `decimal`;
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
  Home and End move and select; the selected row fills with `Theme.Selection` and its text stays readable. It fits
  its rows, and scrolls when given a height they don't fit. Long:
  `using (Container<Command> list = ListBox().Scrollbars().Virtualize(count, 48))`, then in it
  `foreach (int row in list.RowsOnScreen) { ... }`, the rows on screen. A long column among other content of a
  scrolling page: `foreach (int row in column.RowsNearView(keys))`, a key a row, the rest standing as space.
- A form field: `using (Field("Email address", error, "hint", id: "email")) { TextField(_email); }`: the label
  names the control, a text field or any other (`using (Field("Priority")) { Select(_priority, ["Low", "High"]); }`,
  a `Segmented`, a `DateField`); a non-null error turns its border red, marks it invalid and shows under it, scrolled
  into view. Fields side by side: `Row().Gap(12).ItemsStart()`, a button after them in `Field("")` (the label's line,
  no name) so it lines up and an error moves nothing. A date is typed as people write one (`8/3/2026`, `8 mar`,
  `2026-03-08`), read on Enter or as the focus leaves, or picked in the calendar. A date that may be left out: `_due = new DateState(null)`,
  `_due.Date` null until picked, a × clears it; in its calendar Page Up and Page Down go a month, with Shift a year. A time of
  day: `_start = new TimeState(new TimeOnly(9, 0), step: 15)`, `TimeField(_start, label: "Starts")`, `_start.Value`. `Focus("email")` on the field's id focuses its control (a page's
  ids only, never a control's own parts). Checked on save:

  ```csharp
  [Command]
  private void Save()
  {
      _emailError = _email.Value.Contains('@') ? null : "Enter an email address";
      if (_emailError != null)
      {
          Focus("email");
      }
  }
  ```
- Pages under a header of tabs: each a `Page` (a `View`) with its own `Content`, placed by the app, which names the
  window after it:

  ```csharp
  protected override void Render()   // the app's
  {
      using (Tabs(label: "Sections").PadX(16))
      {
          Tab("Orders", _tab == 0, ShowCommand(0));
          Tab("Stock", _tab == 1, ShowCommand(1));
      }

      using (TabPanel())
      {
          Place(_tab == 0 ? _orders : _stock);   // fields: readonly OrdersPage _orders = new();
      }
  }
  ```
- A table on a page: `new TableState(new TableColumn("Member", 160, Share: 1), new TableColumn("Role", 100)) {
  RowHeight = 48, FitRows = true, Selectable = false }`, then `using (Container<Command> list = Table(table, n))`
  (it keeps its own sort and selection, `table.IsSelected(row)` and `table.SelectedCount`; `Table(table, n, ChangedCommand)` to hear them change;
  `Focus("tableId", row)` in a command selects a row, shows it and puts the keyboard on it, `table.Choose(row)` only
  selects it) with
  `foreach (int row in list.RowsOnScreen)` in it, and per row
  `using (TableRow(table, row))` with one element per column (a Column for name over email).
  Clip a pane whose content reaches its rounded corners with `.Clip()`.
  Without FitRows it fills its parent and scrolls, for a long list in a pane. It draws no surface of its own but
  takes what it's in, a pane's or a card's: on a page, put it in a `Card()`. `MovableColumns = true` lets titles
  be dragged to move their columns (`table.ColumnOrder`); a double click on a title's edge fits its column, or
  resets it with `EdgeDoubleClick = EdgeDoubleClick.Reset`; with `ScrollSideways = true`, `PinnedAtStart = 1` keeps
  the first column in place as the rest scroll sideways under it. `Striped = true` stripes the rows, and
  `Density = TableDensity.Compact` (or `Large`) sets them closer or further apart. `CellSelection = true` chooses
  cells rather than rows, the arrow keys moving across and down; read the cell from `FocusRow` and `FocusColumn`.
  A list read a page at a time: `MoreToLoad = true`, and on `TableAction.LoadMore` fetch the next rows (`Run`),
  then raise the count and set `MoreToLoad` and `Loading = false`; a row with a spinner shows while they come.
- Theme colours (`Colors`): `Background Surface RaisedSurface Border Text MutedText Accent AccentFill AccentText
  OnAccent Error ErrorFill Success SuccessFill Warning Field FieldBorder Hover Pressed Stripe Well Selection
  FocusRing Scrim`;
  `theme.Readable(text, fill, under)` for a colour of your own that has to read.
  A brand's accent: `Theme = Theme.Follow(Theme.Light, Theme.Dark).WithAccent(ColorF.FromRgb(0x0F766E))`, which
  gives the focus ring and the selection it too; `with { Accent = ... }` leaves those blue.
  A colour as a soft fill behind text, never `IsDark ? ... : ...`: `Colors.Tint(Colors.Accent)` (a selected row),
  `Colors.Tint(tag, 0.16f)` stronger, `Colors.Tint(Colors.Success)` and `Colors.Tint(Colors.Error)` for a diff's
  lines; `Colors.Well` behind a count, a search box or inline code.
  A dark switch: `Switch("Dark", Colors.IsDark, ToggleThemeCommand)`, the command setting
  `Theme = Colors.IsDark ? Theme.Light : Theme.Dark;`; the window follows the OS until it's used. A control's state
  read from `IsDark` is fine; a colour picked by it isn't.
  An app's own pair of themes, following the OS between them: `Theme = Theme.Follow(myLight, myDark)`. Colours of
  the app's own ride on each: `myLight = Theme.Light with { AppColors = MyColors.Light }`, read in a render as
  `Colors.App<MyColors>().Faint`.
- Fonts changed while the app runs, a font setting say: in a command,
  `Theme = Theme.Dark with { Fonts = new UiFontFiles { Regular = "Fonts/Lora.ttf", Bold = "Fonts/Lora-Bold.ttf" } };`.
  Every text of the window takes them at once, and `Fonts = null` gives the app's own back. `Theme = Theme with { ... }`
  keeps the theme there is, following the OS or not.
  One installed on the system goes by its name, `new UiFontFiles { Regular = "Georgia" }`, its bold and italic with it.
  Characters a font lacks, Chinese or Japanese say, come from the first of its `Fallbacks` that has them:
  `new UiFontFiles { Regular = "Georgia", Fallbacks = ["Noto Sans SC", "Noto Sans JP"] }`, and `MonospaceFallbacks`
  for code.
- The desktop blurred behind a toolbar or side panel: `new WindowOptions { Title = "Notes", DesktopBlur = true }`, and it
  shows wherever nothing is filled. Solid where the system can't. `Theme = Theme with { DesktopTint = 0.7f }` shows more.
- One text in a font of its own: `Text("Chapter one").Font("Georgia")`, a family installed on the system, or
  `.Font("Fonts/Lora.ttf")`, a file shipped with the app; `using (Column().Font("Georgia"))` for all the text in it.
  `.Bold()` and `.Italic()` take that family's own faces. A font that isn't there leaves the app's.
- Text with values in it, formatted into the render's own text with nothing allocated: `Text($"{n} items")`, and
  any control taking one text, `MenuItem($"Add {word}", AddCommand)`, `DialogTitle($"Save {name}?")`, and a name,
  `label: $"Remove {name}"` (one chosen between two, `.Label(busy ? "..." : Format($"..."))`); a format
  after a colon, `{date:d MMM}`, written as the person's own system is set to (`{price:C}` is £7.99 in Britain); a
  culture first for another's, `Text(culture, $"...")`, or in any other call
  `Button(Format(culture, $"..."), SaveCommand)`. `Format($"...")` gives a span for the
  rest (a `? :`, a local, `Confirm`, a helper returning it). A record or a tuple in a hole makes a string each render: its parts go in.
- Other languages: `Strings/en.txt` declares keys, `Save = Save`, `RemoveNote(string name) = Remove {name}`, a
  plural's forms on indented lines (`one {count} file`, `other {count} files`); `Strings/fr.txt` translates them
  (`RemoveNote = Supprimer {name}`). The build makes `Strings.Save`, a string, and `Strings.RemoveNote(name)`, a
  `Phrase` that goes where a text does, 0 B a frame: `Button(Strings.Remove, ...).Label(Strings.RemoveNote(text))`,
  or `label: Strings.RemoveNote(text)`.
  `Language = "fr"` in a command shows every window in French, its numbers and dates as French writes them;
  headless `lang fr`, and in a debug build `lang pseudo` (longer, bracketed words) then `check untranslated`.
  The person's own words (a note's body) are marked `.Untranslated()`. An enum hole picks a line of a select key
  (`Saved(Section section) = select section`, then `Profile Profile saved.` and `other Settings saved.`). Arabic
  and Hebrew turn the window round (`lang pseudo-rtl` shows it); words in another language than the window's say
  so, `.Language("ar")`. `lang report` lists what each language lacks. docs/reference.md has the rest.
- A heading a screen reader moves between: `.HeadingLevel(2)`. A footnote's number: `Span("1").Superscript()`;
  `.Subscript()` for H₂O. A value shown, not changed (a ticked task in a document): `.ReadOnly()`, not dimmed as
  `.Disabled()` is.
- Text sizes from the theme's scale: `.Caption() .Small() .Body() .Lead() .Heading() .Title() .Display()`
  (`.TextSize(size)` for one worked out from state), 12 to 32
  px unless the theme sets `CaptionSize` to `DisplaySize` (`Theme.Dark with { TitleSize = 28 }`); `.FontSize(n)` for
  a size off the scale. A scrollbar easier to grab:
  `Theme.Dark with { ScrollbarHoverThickness = 10, ScrollbarHover = ... }` widens and lights it under the pointer;
  `.Scrollbars(gutter: true)` keeps text out from under the bars (code, a document).

- Moving between two places: give what goes and what comes in the same key, `.Morph(card.Id)` on a card in a list and
  on the panel it opens as. When one render drops the first and adds the second, the second starts at the first's
  place, size, corners and fill and springs to its own. A key with no match does nothing.
- One text in two editors: give both the same state, `CodeEditor(_code, id: "left")` and `CodeEditor(_code, id:
  "right")`. They share its text, its undo and its caret.
- The window: `Window.State`, `Window.Bounds`; the app overrides
  `protected override void Started(UiContext ui)`, and the public `OnWindowChanged(UiContext ui, WindowChanges changes)`,
  `bool OnCloseRequested(UiContext ui, CloseReason reason)` and `OnClosed(UiContext ui)`. Asking about unsaved work before it closes: docs/reference.md,
  "Asking before a window closes".

## Phone layouts

`Below(600)` is true while the window is narrower than 600, so one page serves a phone and a desktop. Here the list and
the open note sit side by side when there's room, and take turns on a phone:

```csharp
public sealed partial class NotesApp : App
{
    private readonly string[] _notes = ["Buy milk", "Ring the bank", "Water the plants"];
    private int? _open;

    protected override void Render()
    {
        bool phone = Below(600);

        using (Content("Notes").Direction(Axis.Row))
        {
            if (!phone || _open == null)
            {
                NoteList(phone);
            }

            if (!phone || _open != null)
            {
                OpenNote(phone);
            }
        }
    }

    private void NoteList(bool phone)
    {
        using (Column().Width(phone ? null : 280).Grow(phone ? 1 : 0).Pad(16).Gap(8).ScrollY())
        {
            for (int note = 0; note < _notes.Length; note++)
            {
                Button(_notes[note], OpenCommand(note), id: note).MinHeight(phone ? 48 : 36).FillWidth();
            }
        }
    }

    private void OpenNote(bool phone)
    {
        using (Column().Grow().Pad(phone ? 16 : 32).Gap(16).ScrollY())
        {
            if (phone)
            {
                Button("Back", BackCommand).MinHeight(48);
            }

            Text(_open is int note ? _notes[note] : "Pick a note").Title().Wrap();
        }
    }

    [Command]
    private void Open(int note) => _open = note;

    [Command]
    private void Back() => _open = null;
}
```

- `Below(w)` for a yes or no, `ByWidth(w, narrow, wide)` for a value: `.Pad(ByWidth(600, 16, 32))`. Both count in the
  window's units, not its pixels, so a phone is about 360 to 430 wide.
- A row that stacks: `Row().Gap(16).Direction(phone ? Axis.Column : Axis.Row)`.
- A part that goes by its own width, not the window's (a card in a grid, a panel beside a sidebar), asks its container
  inside its `using`: `panel.Below(600)`.
- Fingers need about 48: `.MinHeight(48)`, not `.Height(48)`, so larger system text still fits.
- `size 390 844; check; shot phone.png` shows it at a phone's size. `sweep` finds each width you asked about and
  checks both sides of it. A window goes no narrower than its `MinWidth`.
- In a browser: [the reference](https://github.com/Geevo/CushtyUI/blob/HEAD/docs/reference.md#in-a-browser).

## Key names

`Keys.` and one of: `A` to `Z`, `D0` to `D9`, `F1` to `F12`; `Enter Escape Tab Space Backspace Delete Insert`;
`Left Right Up Down Home End PageUp PageDown`; `Comma Period Slash Backslash Semicolon Quote LeftBracket RightBracket
Minus EqualsSign Backquote`, each by what it types without Shift, so Ctrl and + is `EqualsSign` with `KeyModifiers.Ctrl`;
`KeypadEnter` (a binding for `Enter` hears it too); `Application`, the context-menu key (`Menu` on some keyboards); `BrowserBack` and
`BrowserForward`, a mouse's side buttons too. Modifiers: `KeyModifiers.Ctrl`, `Shift`, `Alt` and `Meta` (the Windows
key, or Command on a Mac), joined with `|`. A script writes them in small letters: `key ctrl+shift+p`, `key pagedown`,
`key ctrl+equals`, and a modifier alone, `key alt` (`Keys.LeftAlt`).

## A test

The quickest is a session you have already had. Try the page with `--ask`, say what should be there, and save it:

```bash
dotnet run -- --ask 'click "Add note"; expect "Remove Note 2" present; save tests/add-note.txt'
dotnet run -- --headless tests/add-note.txt   # runs it again: exit code 1 when it fails
```

`save` keeps each click, key, wait and `expect` that worked since the app started, and leaves out what only looked. It
starts the app again to run them first, and writes the file when all of them work. The file is plain commands, one a
line, to edit as you like. It has what was typed as it was typed, so type no real password.

In C#, `HeadlessHost` runs the app in a test as a script does, with no window. In a test project of any kind (this one is
xUnit) that references the app's project:

```csharp
public sealed class NotesTests
{
    [Fact]
    public void ANoteIsAddedAndRemoved()
    {
        using FontLibrary? fonts = FontLibrary.CreateDefault();   // the system's; with none, text has no size
        using var host = new HeadlessHost(
            new NotesApp(), new HeadlessOptions { Width = 900, Height = 600, Fonts = fonts });
        host.Settle();                                            // the first render, and any motion, done

        host.Click("Add note", Role.Button);
        host.Settle();
        Assert.Equal("Remove Note 2", host.Find("Remove Note 2", Role.Button).Name);

        host.Click("Remove Note 2", Role.Button);
        host.Settle();
        Assert.Empty(host.FindAll("Remove Note 2"));
        Assert.Empty(host.Check());                               // unnamed controls, cut-off text and the rest
    }
}
```

`host.Type("milk")` types into what has the focus and `host.Key(Keys.S, KeyModifiers.Ctrl)` presses keys;
`host.Advance(5)` moves the clock, for a timer or a toast; `host.Find("Save", Role.Button).Bounds` is where an element
is; `host.Capture()` is a picture of the window,
`Png.Save(picture, "page.png")` (`CushtyUI.Diagnostics`) a file of it or of any `RgbaImage`. `host.WaitFor(() => app.Loaded)` lets real time pass for another
thread's work, and `Language = "ar"` in the options shows the app in Arabic while the host is open.
`Render = false` needs no GPU, and has no `Capture`.

`host.RequestClose()` closes the window as its close button does, so an app with unsaved changes can ask first
(`host.QuitRequested` is whether it let go), and `host.Close()` ends the app without asking. Either runs its `OnClosed`,
once, where it saves; the `using` that disposes the host doesn't.

## More, in the CushtyUI repository (not in the package)

- `docs/reference.md`: the element API, controls, text, layout, the headless script, analyzers, accessibility, building
- `AGENTS.md`: how to build and check a page without seeing it, and how to change the framework
- `docs/architecture.md`: how it is built: threads, motion, rendering, layout and text
- `samples/TvLauncher`: a home screen for an Android TV, worked with a remote
- `samples/Gallery`: 25 pages, one per area of the framework; `Pages/Inbox.cs` (a virtualised list, text fields),
  `Pages/Buttons.cs` (checkboxes, switches, sliders, popups), `Pages/Mail.cs` (a rich-text editor, spellchecking)
