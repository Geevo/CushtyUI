# TextStyle

Written by `dotnet run --project eng/ApiDocs` from the libraries' doc comments: change a comment, not this.

In [GpuCs.Text](GpuCs.Text.md). Struct: Layout-affecting text properties (colour lives in `PaintStyle`).

- `TextAlign Align`
- `TextDirection Direction`: Which way each paragraph runs, as CSS's `direction`: from its first strong character unless set. A page's text starts from the theme's (`Theme.TextDirection`), left to right unless set.
- `bool Ellipsis`: Truncate lines that don't fit the arranged width with "…".
- `EllipsisAt EllipsisAt`: Where an `TextStyle.Ellipsis` cuts a line: at its end, by default, at its start (a path, whose end says most) or in its middle.
- `FontId Font`
- `float LetterSpacing`: Logical px added after each character, as CSS's `letter-spacing`: negative tightens a heading (-0.75 at 30 px), positive spaces out small capitals. The last character keeps its spacing too, as in a browser.
- `float LineHeight`: Line height as a multiple of the font size; 0 = the font's natural line height.
- `float Size`
- `byte TabSize`: How many spaces apart a tab's stops are, as CSS's `tab-size`: a tab reaches the next stop from its paragraph's start. 0 is 8, CSS's default; code and a text viewer often want 4.
- `bool Top`: Sit at the top of a taller box instead of in its middle (a multiline text field).
- `bool Wrap`: Wrap at spaces to the element's fixed width or max width.
