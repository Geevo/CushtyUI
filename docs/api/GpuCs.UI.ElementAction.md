# ElementAction

Written by `dotnet run --project eng/ApiDocs` from the libraries' doc comments: change a comment, not this.

In [GpuCs.UI](GpuCs.UI.md). Readonly struct: One thing an element does when used: `ElementAction.Input` what a person does ("click", "Ctrl+S anywhere", "Escape inside"), `ElementAction.Runs` the command it runs (its method's name) or, for what a control does by itself, empty, and `ElementAction.From` the element that set it up, whose line says where.

- `ElementAction(string Input, string Runs, int From)`: One thing an element does when used: `ElementAction.Input` what a person does ("click", "Ctrl+S anywhere", "Escape inside"), `ElementAction.Runs` the command it runs (its method's name) or, for what a control does by itself, empty, and `ElementAction.From` the element that set it up, whose line says where.
- `int From { get; init; }`
- `string Input { get; init; }`
- `string Runs { get; init; }`
- `void Deconstruct(out string Input, out string Runs, out int From)`
