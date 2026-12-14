# HeadlessScript

Written by `dotnet run --project eng/ApiDocs` from the libraries' doc comments: change a comment, not this.

In [GpuCs.Desktop](GpuCs.Desktop.md). Static class: Runs any app headless from a line-based script, so a person or an agent can drive it and look at it with no window: `MyApp --headless script.txt`, `MyApp --headless -c "check; shot page.png"` for commands on the command line (separated by `;`), or `--headless` alone (or `--headless -`) to read commands from stdin one at a time. `GPUCS_HEADLESS=script.txt` does the same without the argument. Every command prints its result and then `ok` or `error: ...`. A script file stops at the first error with exit code 1; stdin carries on. `check` finding problems is not such an error: the script goes on (to the `shot` after it, say) and exits with 1 at its end. Run `help` for the commands.

- `string Help`
- `int Execute(HeadlessHost host, TextReader input, TextWriter output, bool interactive, bool echo = false)`: Runs commands from `input` against `host`; 1 if a script line failed.
- `bool Requested(out string source, out bool inline)`: True if the command line or environment asks for a headless run; `source` is a file, "-" for stdin, or with `inline` the commands themselves (`--headless -c "..."`).
- `int Run(AppBase app, DesktopOptions options, string source, bool inline = false)`
