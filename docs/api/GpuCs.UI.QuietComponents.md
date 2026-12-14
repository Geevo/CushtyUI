# QuietComponents

Written by `dotnet run --project eng/ApiDocs` from the libraries' doc comments: change a comment, not this.

In [GpuCs.UI](GpuCs.UI.md). Static class: A control that keeps its own value, given no command: the window renders again when it changes, as after any command, and nothing else happens. Give it one, `ui.DateField(holiday, HolidayChangedCommand)`, to run code of your own when it changes.

- `Element<Command> ColorField(this Ui<Command> ui, ColorState state, ElementId? id = null, Role? role = null, string? label = null, string callerFile = "", int callerLine = 0, string callerMember = "")`
- `Element<Command> DateField(this Ui<Command> ui, DateState state, ElementId? id = null, Role? role = null, string? label = null, string callerFile = "", int callerLine = 0, string callerMember = "")`
- `Element<Command> NumberField(this Ui<Command> ui, NumberState state, ElementId? id = null, Role? role = null, string? label = null, string callerFile = "", int callerLine = 0, string callerMember = "")`
- `Element<Command> Select(this Ui<Command> ui, SelectState state, SelectOption[] options, ElementId? id = null, Role? role = null, string? label = null, string callerFile = "", int callerLine = 0, string callerMember = "")`
- `Element<Command> Slider(this Ui<Command> ui, SliderState state, ElementId? id = null, Role? role = null, string? label = null, string callerFile = "", int callerLine = 0, string callerMember = "")`
- `Container<Command> Split(this Ui<Command> ui, SplitState state, ElementId? id = null, Role? role = null, string? label = null, string callerFile = "", int callerLine = 0, string callerMember = "")`
- `Container<Command> Table(this Ui<Command> ui, TableState state, int count, ElementId? id = null, Role? role = null, string? label = null, string callerFile = "", int callerLine = 0, string callerMember = "")`
