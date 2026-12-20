// The quick start's app (docs/quick-start.md, NotesApp.cs) word for word, compiled: QuickStartTests checks the
// two are the same and that the app keeps to a small window.

public sealed partial class NotesApp : App
{
    private readonly List<(int Id, string Text)> _notes = [(1, "Buy milk")];
    private int _nextId = 2;

    // The window follows the OS's light or dark and fills itself with the theme's background; sweep checks both.
    protected override void Render()
    {
        using (Content("Notes").Pad(24).Gap(12))    // what the window shows, and its title
        {
            Text("Notes").Title().Bold();
            Text($"{_notes.Count} to do").Muted();
            using (Column().Grow().Gap(8).ScrollY())     // the list scrolls; the button under it stays in view
            {
                foreach ((int id, string text) in _notes)
                {
                    using (Row(id: id).PadX(12).PadY(8).Gap(8).Fill(Colors.Surface).Radius(8))
                    {
                        Text(text).Grow().Wrap();
                        Button("Remove", RemoveCommand(id), ButtonKind.Link, label: $"Remove {text}");
                    }
                }
            }

            Button("Add note", AddCommand, ButtonKind.Primary);
        }
    }

    [Command]
    private void Add()
    {
        _notes.Add((_nextId, $"Note {_nextId}"));
        _nextId++;
    }

    [Command]
    private void Remove(int id) => _notes.RemoveAll(note => note.Id == id);
}
