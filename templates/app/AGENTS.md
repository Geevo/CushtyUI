# CushtyApp

A desktop app on CushtyUI: drawn on the GPU, published with NativeAOT as one executable. `MainApp.cs` is the window.
`cushtyui.md` lists every layout call, control, colour and headless command: search it (`grep -n "Table" cushtyui.md`)
rather than reading it whole.

## The loop

1. `dotnet run -- --ask 'check'` builds the app, runs commands in a window you can't see and prints their answer.
   The first ask starts a session (about 5 s); it stays open, takes up each edit as you save it and answers in about
   1 s, so ask after every edit. An answer that starts with `note: the code was patched` says what the edit changed,
   where a picture of it is and which problems it brought. A `CUSHTYnnn` error says what to write instead: do that.
2. Commands go together with `;`: `--ask 'click "Add" button; typeinto "Name" "Milk"; key enter; expect "Milk" present'`.
   `check` prints one line a problem with `file:line` and the fix. `find "Add"` says where an element is and which line
   made it. `help` is one screen, `help expect click` says all those two take.
3. Before you finish: `--ask 'sweep'` checks every size, light and dark, and `--ask 'theme light; shot shot.png'`
   takes a picture: look at it. An edit keeps the data the page holds:
   `--ask 'restart; check'` starts the app again with what it starts with. `--ask 'quit'` ends the session.
4. Keep what works as a test. Do what a person would, say what should be there, and save it:
   `--ask 'click "Add"; expect "Milk" present; save tests/add-milk.txt'`. The file holds the clicks, keys and `expect`
   lines that worked since the app started, one command a line, and is written once they have worked again from a fresh
   start. `dotnet run -- --headless tests/add-milk.txt` runs it and exits with 1 when it fails: run the saved ones
   after a change. A script with no `expect` checks very little. It holds what was typed, so type no real password.
5. What a call takes is a line in the package's `docs/calls.txt` (`~/.nuget/packages/cushtyui/<version>/docs/`): `grep "^Confirm(" calls.txt`, `grep "^Scroll" calls.txt` for a setting
   chained after an element.
6. To film the app for a README or a release, write what a person would do in `demo.txt`, one command a line, and
   `dotnet run -- --headless demo.txt` makes the video (it needs ffmpeg on the PATH):
   `size 640 360`, `scale 2`, `record demo.mp4`, `advance 0.5`, `click "Name"`, `type "Oat milk" over=1.2`,
   `click "Add"`, `advance 1`, `record stop`. Pick a size the page fills. What comes before `record` isn't filmed: add
   the data worth looking at there. `move "Save" over=0.5` points without pressing; `zoom "Save"` moves in as
   close as shows all of it, `zoom out` back; `record demo.mp4 sound=music.wav` lays a track under it. A wait in the app
   follows the film when it is given the window's clock: `await Task.Delay(TimeSpan.FromSeconds(5), Context.Clock)`.
   Look at the result, up to 10 s of it in one picture:
   `ffmpeg -v error -y -i demo.mp4 -vf "fps=2,scale=426:-1,tile=4x5" -frames:v 1 sheet.png`.
7. `dotnet publish` leaves the developer tools out of the app: `--headless`, `--live` and the Ctrl+Shift+I inspector work
   in what `dotnet run` and `dotnet build` make. To test or measure the published app itself, publish it with
   `-p:CushtyDevTools=true`; ship one published without it.
8. To benchmark the app, publish it with `-p:CushtyDevTools=true` and turn motion off, `Motion = MotionMode.Off` in its constructor: by default each
   change glides for about 0.4 s, drawn at every refresh of the screen, so the gliding is what gets timed.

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
- Enter in a text field submits it with `.OnKey(Keys.Enter, AddCommand)`.
- A question: `if (await Ask("Remove Milk?", "It can't be undone.", "Remove")) { ... }` in an `async void` command, or
  shown by the page `Confirm("Remove Milk?", "It can't be undone.", "Remove", RemoveCommand, CancelCommand)`, whose other
  button says Cancel; `cushtyui.md` has a dialog with buttons of your own (`grep -n "DialogTitle" cushtyui.md`).
- A word that changes with a count: `Format($"{days} {(days == 1 ? "day" : "days")}")` where one text goes.
- From a command: `Focus("id")`, `SetClipboard(text)`, `ShowFileDialog(...)`, `Now` for the time.
- Saving data: System.Text.Json with a source-generated context, as NativeAOT needs
  (`[JsonSerializable(typeof(MyData))] partial class MyJson : JsonSerializerContext;`, then
  `JsonSerializer.Serialize(data, MyJson.Default.MyData)`), in
  `Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "CushtyApp")`. Let an
  environment variable move that folder, so headless test runs keep their data out of the real one.
