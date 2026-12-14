public sealed partial class NotesApp : ComponentApp
{
    private readonly List<(int Id, string Text)> _notes = [(1, "Buy milk")];
    private int _nextId = 2;

    // The window follows the OS's light or dark and fills itself with the theme's background; sweep checks both.
    protected override void Render()
    {
        using (Column().Grow().Pad(24).Gap(12))
        {
            Text("Notes").Title().Bold();
            Text($"{_notes.Count} to do").Muted();
            foreach ((int id, string text) in _notes)
            {
                using (Row(id: id).PadX(12).PadY(8).Gap(8).Fill(Colors.Surface).Radius(8))
                {
                    Text(text).Grow();
                    Button("Remove", RemoveCommand(id), ButtonKind.Link);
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
