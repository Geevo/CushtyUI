public sealed partial class MainApp : App
{
    private readonly TextEditor _name = new();
    private readonly List<(int Id, string Name)> _items = [(1, "First item")];
    private int _nextId = 2;

    protected override void Render()
    {
        using (Content("CushtyApp").Pad(24).Gap(12))
        {
            Text("CushtyApp").Title().Bold();
            Text($"{_items.Count} in the list").Muted();
            using (Row().Gap(8).ItemsStart())
            {
                using (Field("Name").Grow())
                {
                    TextField(_name, "What to add").OnKey(Keys.Enter, AddCommand);
                }

                using (Field(""))   // the label's line, so the button lines up and an error under the field moves nothing
                {
                    Button("Add", AddCommand, ButtonKind.Primary);
                }
            }

            using (Column().Grow().Gap(8).ScrollY())     // the list scrolls; the field above it stays in view
            {
                foreach ((int id, string name) in _items)
                {
                    using (Row(id: id).PadX(12).PadY(8).Gap(8).ItemsCenter().Fill(Colors.Surface).Radius(8))
                    {
                        Text(name).Grow().Wrap();
                        Button("Remove", RemoveCommand(id), ButtonKind.Link, label: $"Remove {name}");
                    }
                }
            }
        }
    }

    [Command]
    private void Add()
    {
        string name = _name.Value.Trim();
        if (name.Length == 0)
        {
            return;
        }

        _items.Add((_nextId, name));
        _nextId++;
        _name.Value = "";
    }

    [Command]
    private void Remove(int id) => _items.RemoveAll(item => item.Id == id);
}
