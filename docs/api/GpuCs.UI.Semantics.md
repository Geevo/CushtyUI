# Semantics

Written by `dotnet run --project eng/ApiDocs` from the libraries' doc comments: change a comment, not this.

In [GpuCs.UI](GpuCs.UI.md). Static class: Formatting and lookup over a semantic tree.

- `int LineLength = 200`: How many characters of a name, description or value a line written for someone to read shows: the headless script's `find`, `dump` and errors, where a field holding a document would otherwise be the page.
- `string Dump(IReadOnlyList<SemanticNode> nodes, int longest = 2147483647)`: The tree as indented text, one element per line: `checkbox "Wi-Fi" checked focusable id=3 #12 [16,40 140x24]`. Stable across runs for the same state, so it can be diffed or checked in.
- `string DumpFolded(IReadOnlyList<SemanticNode> nodes, int longest = 2147483647)`: `Dump` with each run of three or more hidden siblings (rows scrolled off screen, a closed page's parts) as its first, in full, and one line naming the rest: `… 24 more hidden: "Row 3", "Row 4", … "Row 26"`. A scrolled list's off-screen rows were most of a page's dump.
- `SemanticNode Find(IReadOnlyList<SemanticNode> nodes, string name, Role role = None)`
- `SemanticNode Find(IReadOnlyList<SemanticNode> nodes, string name, Role role, int match)`: As `Find`, or with `match` above 0 that match of several in the order they're listed (a script's `click "Rename" #2`).
- `List<SemanticNode> FindAll(IReadOnlyList<SemanticNode> nodes, string? name, Role role = None)`: Elements whose name is `name` (ordinal; null matches any) and whose role is `role` (`Role.None` matches any).
- `List<SemanticNode> FindUnnamed(IReadOnlyList<SemanticNode> nodes)`: Every control in the tree that has no name, for a check that an app is usable with a screen reader.
- `string Nearest(IReadOnlyList<SemanticNode> nodes, string name, Role role = None, int max = 5)`: What a name that matched nothing was likely meant to be, for an error a person or an agent reads: the same name with another role, then names differing in case, containing it or contained in it, then a typo or two away, visible ones first, at most `max`. The whole tree would be thousands of tokens; this is a few lines, and `dump` in a script still lists everything.
- `bool NeedsName(Role role)`: Roles a user operates, which a screen reader can't present without a name, and images (which need alt text or `Role(Decoration)`).
- `bool TryParseRole(string text, out Role role)`: Parses a role name as `Dump` writes it ("checkbox", "menuitem"), case-insensitively.
