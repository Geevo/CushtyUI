# IElementInspector

Written by `dotnet run --project eng/ApiDocs` from the libraries' doc comments: change a comment, not this.

In [GpuCs.UI](GpuCs.UI.md). Interface: A window's element tree as an inspector reads it, whatever the app's message type.

- `ColorF InspectBackground { get; }`: The window's colour where no element fills: the theme's background.
- `int InspectRoot { get; }`: The root (0) once the tree has one, else -1.
- `int InspectVersion { get; }`: Changes whenever the tree is described again: read it again when it moves on.
- `int ElementOfVisual(int visualId)`: The element a hit-tested visual belongs to, or -1.
- `void Highlight(int id)`: Outlines `id` in the window, over everything and never hit by the pointer, where it is presented now (scrolled and moved); -1 takes the outline away. Call `RefreshHighlight` as what's presented changes (a scroll) to keep it on the element.
- `void InspectActions(int id, List<ElementAction> into)`: What `id` does when used, added to `into`: what it and its parts (the elements inside it no line of the app made) run on a click, a key, a drop and the rest, then the keys bound by what it's in, which it takes while the focus is in it.
- `int InspectFirstChild(int id)`: The first child of `id`, or -1. Popups are children of what they belong to.
- `int InspectNextSibling(int id)`: The next sibling of `id`, or -1.
- `void RefreshHighlight()`: Moves the outline to where its element is presented now, if that changed.
- `bool TryInspect(int id, out ElementInfo info)`: The element `id`, if it lives.
