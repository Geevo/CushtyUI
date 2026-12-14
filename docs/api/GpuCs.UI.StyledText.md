# StyledText

Written by `dotnet run --project eng/ApiDocs` from the libraries' doc comments: change a comment, not this.

In [GpuCs.UI](GpuCs.UI.md). Sealed class: A paragraph's text and the looks of its stretches, given whole to `ui.Paragraph(text, looks)`: highlighted code, a log with its levels coloured. Make it when the text or its highlighting changes, off the app's thread if it's big, and give the same one each render: the paragraph keeps the spans it made from it, so a render costs nothing for them however many there are. It can't be changed once made.

- `StyledText(string text, IEnumerable<StyledRun> runs)`: The text and its runs, in order and not overlapping; text in no run takes the paragraph's own look.
- `StyledText(string text, ReadOnlySpan<StyledRun> runs)`: The text and its runs, in order and not overlapping; text in no run takes the paragraph's own look.
- `ReadOnlySpan<StyledRun> Runs { get; }`: The runs, in order.
- `string Text { get; }`: The whole text.
