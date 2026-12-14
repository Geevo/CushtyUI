# Role

Written by `dotnet run --project eng/ApiDocs` from the libraries' doc comments: change a comment, not this.

In [GpuCs.UI](GpuCs.UI.md). Enum: What an element is, for accessibility and for tools that find elements by role and name. Most elements get theirs from how they were built (a `Checkbox` is a checkbox, a clickable box is a button, a `Virtualize` list is a list); `Role(...)` overrides it.

- `Alert`: A dialog that tells or asks (`MessageBox`, `Confirm`).
- `Article`: One self-contained item in a feed or conversation: a chat message, a post.
- `BlockQuote`: Text quoted from elsewhere, as the web's `<blockquote>`: a Markdown `>` block's lines.
- `Button`
- `CheckMenuItem`: A `MenuCheck`: a menu item that is checked or not.
- `Checkbox`
- `ColumnHeader`: A column's title in a `Table`'s header.
- `ComboBox`: A `Select`: its value is the selected option's text; expanded while its list is open.
- `Complementary`: Content beside the main content that supports it, as the web's `<aside>`: a details panel.
- `Decoration`: Drawn but not meaningful (a check mark, an icon next to a label): left out with its subtree.
- `Dialog`: A `Dialog`, named by its title.
- `Document`: Content to read rather than a set of controls: a viewer's text or bytes, as the web's `role="document"`. A screen reader browses it line by line. Name it (`label:`), as "Text" or "Bytes".
- `Group`: A plain container. Left out of the semantic tree unless it has a label; its children are kept.
- `Heading`: A heading over a part of the window: a list's title, a dialog's section. Screen readers jump between them.
- `Image`: An `Image`. Named by its `Label`; one that says nothing should be a `Role.Decoration`.
- `Link`: A `Span` with `OnClick`: an inline link, a child of its paragraph's text.
- `List`
- `ListBox`: The list a `Select` opens.
- `ListItem`: An item of a `Role.List` that is neither an option nor a row: a chip in a `ChipField`.
- `Log`: A list that grows as things happen, newest last: a chat's messages, a build's output.
- `Main`: The window's main content, one a window: a chat's conversation, an editor's file.
- `Menu`
- `MenuBar`: A `MenuBar`: a row of menu titles.
- `MenuItem`
- `Navigation`: The links or tabs that move between pages or places: a sidebar's list of pages.
- `None`: Not set: worked out from the element (see `Role`).
- `Notification`: A toast (`Toasts`): announced when it appears, without taking the focus.
- `Option`: An option in a `Role.ListBox`; selected when it is the select's value.
- `PasswordText`: A `PasswordField` while its text is hidden: its value reads as dots.
- `Popup`
- `ProgressBar`: A `Progress` bar or `Spinner`: value 0..1, or busy when indeterminate.
- `RadioButton`: A `Radio`: checked when it is the group's selected option.
- `RadioGroup`: A `RadioGroup`, named by its `Label`.
- `Region`: A part of the window worth jumping to that is none of the others. Name it (`label:`).
- `ScrollView`
- `Separator`: A `Split`'s divider: its value is the first pane's size, between a minimum and a maximum.
- `Slider`
- `SpinButton`: A `NumberField`: an editable number with a value, a minimum and a maximum.
- `Status`: A `Banner` that informs: announced politely when it appears.
- `Switch`
- `Tab`: A `Tab`; selected when it is the shown one.
- `TabList`: A `Tabs` row.
- `TabPanel`: The content a tab shows (`TabPanel`).
- `Table`: A `Table`.
- `TableCell`: A cell of a `Role.TableRow`.
- `TableRow`: A row of a `Table` (or its header row); selected when the app's selection holds it.
- `Text`
- `TextField`
- `ToolBar`: A row of buttons that act on something (a list's selection, an editor's text).
- `Tooltip`
- `Tree`: A `TreeView`.
- `TreeItem`: A row of a `TreeView`, with a level; expanded or collapsed when it has children.
- `Window`
