# Links

Written by `dotnet run --project eng/ApiDocs` from the libraries' doc comments: change a comment, not this.

In [GpuCs.Platform](GpuCs.Platform.md). Static class: Which addresses an app may hand to the desktop to open. A link's address comes from content: pasted HTML, a Markdown document, a mail. The desktop opens whatever it is given with the program registered for it, so a `file:` address or a Windows share runs the program it names, and a custom scheme starts its handler (`ms-msdt:`, `search-ms:`). Only web pages and mail addresses are opened.

- `bool CanOpen(string? address)`: True for an absolute http or https address with a host, or a mailto address. False for anything else: other schemes, file paths, shares, relative addresses, and text with control characters or surrounding spaces.
