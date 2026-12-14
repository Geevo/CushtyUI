# TraceWriter

Written by `dotnet run --project eng/ApiDocs` from the libraries' doc comments: change a comment, not this.

In [GpuCs.Diagnostics](GpuCs.Diagnostics.md). Sealed class: Writes diagnostic lines from a thread of its own, so the thread that draws never waits on the terminal, a pipe or a file: a line is copied into a ring and written out as it arrives. When the output falls so far behind that the ring is full, lines are dropped and counted, and a line saying how many goes out once it catches up. `TraceWriter.Standard` writes to the standard output, waiting up to a second at the process's exit for what it holds. Copying a line in allocates nothing.

- `TraceWriter(Stream output, int capacity)`: Writes diagnostic lines from a thread of its own, so the thread that draws never waits on the terminal, a pipe or a file: a line is copied into a ring and written out as it arrives. When the output falls so far behind that the ring is full, lines are dropped and counted, and a line saying how many goes out once it catches up. `TraceWriter.Standard` writes to the standard output, waiting up to a second at the process's exit for what it holds. Copying a line in allocates nothing.
- `int DroppedLines { get; private set; }`: Lines dropped because the ring was full, since the writer was made.
- `static TraceWriter Standard { get; }`: The writer to the standard output, made at its first use.
- `static int StandardCapacity = 262144`: The ring's size for `TraceWriter.Standard`: about 2,000 lines of 128 bytes.
- `bool Flush(TimeSpan timeout)`: Waits until everything copied in before the call is written out, and the notice of any lines dropped, or `timeout` passes; returns whether it was.
- `void Write(StringBuilder text)`: Copies `text` in as it is, a line break at its end included, to be written out.
- `void WriteLine(ReadOnlySpan<char> line)`: Copies `line` and a line break in, to be written out.
