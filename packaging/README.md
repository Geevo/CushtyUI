# CushtyUI

Desktop apps in C#, drawn on the GPU and published with NativeAOT as one executable.

One package, with every renderer in it and no native library, so there is nothing else to install or build. An app
inherits one of:

- `App`, with the components: buttons, fields, lists, dialogs and the rest.
- `UiApp`, without them, to make its own from rows, columns, text, images and input. NativeAOT leaves out what an app
  doesn't use.

```xml
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <OutputType>WinExe</OutputType>
    <TargetFramework>net10.0</TargetFramework>
    <Nullable>enable</Nullable>
    <ImplicitUsings>enable</ImplicitUsings>
    <PublishAot>true</PublishAot>
    <TreatWarningsAsErrors>true</TreatWarningsAsErrors>
    <WarningsNotAsErrors>NU1901;NU1902;NU1903;NU1904</WarningsNotAsErrors>
  </PropertyGroup>
  <ItemGroup>
    <PackageReference Include="CushtyUI" Version="0.1.0" />
  </ItemGroup>
</Project>
```

```csharp
return DesktopHost.Run(new HelloApp(), new WindowOptions { Title = "Hello", Width = 480, Height = 320 });

public sealed partial class HelloApp : App
{
    private int _count;

    protected override void Render()
    {
        using (Content("Hello").Pad(24).Gap(12))
        {
            Text($"Clicked {_count} times").Title();
            Button("Click", ClickCommand, ButtonKind.Primary);
        }
    }

    [Command]
    private void Click()
    {
        _count++;
    }
}
```

`dotnet run` starts it. `dotnet publish -r win-x64` makes one executable, which
needs the C++ build tools NativeAOT asks for. Every layout call, control, colour and script command is in
`docs/cushtyui.md` in this package (the first build prints its path): search it rather than reading it whole.

## The loop

1. `dotnet build -v:q -nologo`. Warnings are errors. A `CUSHTYnnn` error says what to write instead: do that.
2. `dotnet run -- --headless -c "size 900 600; check; sweep; shot shot.png"`, then look at `shot.png`. `check`
   prints one line a problem with `file:line` and the fix; `sweep` checks every size and light and dark. Drive it
   first to check a state: `-c "typeinto \"Name\" \"Milk\"; key Enter; check; shot added.png"`.
3. `help` in a script lists the commands; `find "Add"` and `tree "Name" depth=2` say where an element is and which
   line made it; `click "Remove Milk" button`. `expect "name" [role] <state>` needs a state: `present`, `gone`,
   `checked`, `focused`, `value=Milk` and more. The window follows the system's light or dark, and `sweep` leaves it
   so: `theme light` or `theme dark` before a `shot` picks one.

## A page

```csharp
public sealed partial class MainApp : App          // partial: [Command] methods become AddCommand, RemoveCommand(id)
{
    private readonly TextEditor _name = new();       // a control's state lives in a field
    private readonly List<Item> _items = [];

    protected override void Render()                 // describes the window from state; runs again after a command
    {
        using (Content("Shopping").Pad(24).Gap(12))  // what the window shows, and its title
        {
            Text($"{_items.Count} in the list").Muted();   // values in $"" cost nothing a frame
            foreach (Item item in _items)
            {
                using (Row(id: item.Id).Gap(8).ItemsCenter())   // a loop's rows take an id
                {
                    Checkbox(item.Name, item.Done, ToggleCommand(item.Id)).Grow();
                    Button("Remove", RemoveCommand(item.Id), ButtonKind.Link, label: $"Remove {item.Name}");
                }
            }
        }
    }

    [Command] private void Toggle(int id) { ... }    // change state; the window renders after
}
```

- A container (`Row Column Card Field Content`) holds its children in a `using`; a leaf (`Text Button Box`) doesn't.
- What an element is goes in the call (content, `id:`, `role:`, `label:`); layout, then look, then input chain after:
  `.Gap(8).Pad(12).Grow().Fill(Colors.Surface).Radius(8).OnKey(Keys.Enter, AddCommand)`.
- Colours from `Colors` (`Surface Border Text MutedText Accent Error Success`), sizes from `.Small() .Heading()
  .Title()`. No literal colours, no `IsDark ? a : b`.
- `.Grow()` takes spare room, `.Share()` gives equal columns, `.FillWidth()` widens a button in a column.
- Name what a screen reader meets: an icon button `label: "Close"`, a name with a value `label: $"Remove {name}"`.
- Work that waits: `[Command] async void Load()`, or the first load in `protected override async void
  Started(UiContext ui)`; never in the constructor, never `.Result` or `.Wait()`.
- A form field with an error: `using (Field("Email", _emailError)) { TextField(_email); }`. A tick with its label,
  `Checkbox(name, done, ToggleCommand(id))`; a count in a pill, `Badge(text, NoticeKind.Success)`.
- A word that changes with a count: `Format($"{days} {(days == 1 ? "day" : "days")}")` where one text goes.
- From a command: `Focus("id")`, `Focus("tableId", row)`, `SetClipboard(text)`, `ShowFileDialog(...)`, `Now` for the time.
- Saving data: System.Text.Json with a source-generated context, as NativeAOT needs
  (`[JsonSerializable(typeof(MyData))] partial class MyJson : JsonSerializerContext;`, then
  `JsonSerializer.Serialize(data, MyJson.Default.MyData)`), in
  `Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "MyApp")`. Let an
  environment variable move that folder, so headless test runs keep their data out of the real one.

