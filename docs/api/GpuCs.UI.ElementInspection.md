# ElementInspection

Written by `dotnet run --project eng/ApiDocs` from the libraries' doc comments: change a comment, not this.

In [GpuCs.UI](GpuCs.UI.md). Static class: Helpers shared by inspectors.

- `int HighlightVisualId = 2130706433`: The visual id of the inspector's outline: at the top of the range no element uses, never hit.
- `string Describe(in ElementInfo info)`: What the element is and what it says or is labelled, as an inspector's row reads: `Tab 'general'`, `Text "CHANNELS"`, `Button "Send"`. Text is cut at its first line and 32 characters.
- `string Dump(IElementInspector tree, int id = 0, int depth = 2147483647, bool parts = false)`: The tree from `id` down `depth` levels as indented text, one element a line: what it is, its bounds, its flags, its key and where the app described it, `Button "Send" [812,640 64x32] clickable #3 · Composer · samples/Gallery/Pages/Chat.cs:612`. Written to be read in few tokens: a source file or method the same as the line above it gives is left out (`:614`), motion is shown only where it changes from the parent's (`snap`, `animated`), and a control's inner parts, which the app didn't describe and have no role or name, are counted on the control's line (`+3 parts`) unless `parts` asks for them.
- `string KeyText(long key)`: A key as described: `#3` for `Key(3)`, `#3L` for a long, `"…"` for a string (only its hash is kept), empty for none. Morph keys are kept the same way.
- `string ShortPath(string file)`: `file` relative to the folder above the framework's `src`, when it's in it.
- `string? SourceOf(IElementInspector tree, int id, out ElementInfo at)`: Where the app described `id`, "samples/Gallery/Pages/Chat.cs:612 in Composer", or for a control's inner part where the control was; `at` is the element that has the line. Null when none has one.
