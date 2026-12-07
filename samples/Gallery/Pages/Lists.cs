// Lists and data: a hundred thousand people in a list with a heading per letter and a search over them; a
// hundred thousand orders in a table that sorts, selects and resizes its columns; a project's folders in a tree;
// and tiles in a grid. Only the rows on screen are described, so a list of any length scrolls as a short one does.

using GpuCs;
using GpuCs.Desktop;
using GpuCs.Imaging;
using GpuCs.Text;
using GpuCs.UI;

public sealed partial class ListsPage : GalleryView
{
    private readonly GalleryApp _gallery;
    private const int PeopleCount = 100_000;
    private const int OrderCount = 100_000;
    private const float PersonRow = 52;
    private const float LetterHeading = 30;

    private static readonly string[] FirstNames =
    [
        "Ada", "Aiko", "Alan", "Amara", "Ana", "Anika", "Arjun", "Astrid", "Beatrix", "Ben", "Bianca", "Carmen",
        "Chloe", "Dara", "Diego", "Elena", "Eli", "Emeka", "Esme", "Farah", "Felix", "Finn", "Grace", "Hana", "Hugo",
        "Ines", "Isla", "Ivan", "Jonas", "Juno", "Kai", "Kenji", "Lena", "Leo", "Lucia", "Luka", "Maya", "Mei", "Milo",
        "Nadia", "Nia", "Noah", "Olu", "Omar", "Oscar", "Pia", "Priya", "Rafael", "Rosa", "Sam", "Sana", "Sofia",
        "Tariq", "Theo", "Uma", "Vera", "Wren", "Yara", "Yusuf", "Zoe",
    ];

    private static readonly string[] LastNames =
    [
        "Abbott", "Adeyemi", "Alvarez", "Bauer", "Bennett", "Brennan", "Castillo", "Chen", "Costa", "Dubois", "Dunn",
        "Eriksen", "Evans", "Fischer", "Fontaine", "Garcia", "Gupta", "Haddad", "Hughes", "Ibrahim", "Ito", "Jansen",
        "Jovanovic", "Kaur", "Kim", "Kowalski", "Larsen", "Lindqvist", "Lopez", "Mendes", "Morales", "Murphy",
        "Nakamura", "Nguyen", "Novak", "Okafor", "Olsen", "O'Neill", "Park", "Patel", "Petrov", "Quinn", "Reyes",
        "Rossi", "Santos", "Schmidt", "Silva", "Sato", "Tanaka", "Torres", "Usman", "Varga", "Volkov", "Walsh",
        "Weber", "Xu", "Yilmaz", "Young", "Zhang", "Zielinski",
    ];

    private static readonly string[] Roles =
    [
        "Designer", "Engineer", "Writer", "Researcher", "Product lead", "Support", "Data analyst", "Illustrator",
        "Producer", "Tester",
    ];

    private static readonly string[] Months =
        ["Jan", "Feb", "Mar", "Apr", "May", "Jun", "Jul", "Aug", "Sep", "Oct", "Nov", "Dec"];

    private static readonly string[] Statuses = ["Paid", "Shipped", "Pending", "Refunded"];

    private struct Person
    {
        // Indexes into FirstNames, LastNames, the alphabet (the middle initial), Roles and SampleData.Cities.
        public byte First;
        public byte Last;
        public byte Initial;
        public byte Role;
        public byte City;
        public int Joined; // months since Jan 2015
    }

    private struct Order
    {
        public int Number;
        public int Customer; // an index into _people
        public int Day;
        public int Pence;
        public byte Status; // an index into Statuses
    }

    private sealed class Node(string name, VectorPath icon, params Node[] children)
    {
        public readonly string Name = name;
        public readonly VectorPath Icon = icon;
        public readonly Node[] Children = children;
        public readonly int Id = s_nextNode++; // the tree's rows are keyed by it, so they move when a folder opens
        public bool Open;
    }

    private static int s_nextNode;

    // People: sorted by surname, then first name; _shownPeople holds the ones the search keeps, _letters the rows
    // among them that start a letter.
    private readonly Person[] _people = MakePeople();
    private readonly bool[] _nameMatches = new bool[FirstNames.Length * LastNames.Length];
    private readonly int[] _shownPeople = new int[PeopleCount];
    private int _shownCount;
    private readonly int[] _letters = new int[26];
    private int _letterCount;
    private readonly TextEditor _peopleSearch = new();
    private int _person = -1; // index into _people

    // Events: read a page at a time, as from a server, while the table scrolls near the last one read.
    private const int EventPage = 50, EventTotal = 500;
    private static readonly string[] EventActions =
    [
        "signed in", "opened an order", "paid an invoice", "changed a password", "exported a report",
        "invited a colleague", "left a comment", "closed a ticket",
    ];

    private readonly TableState _eventTable = new(
        new TableColumn("Time", 100),
        new TableColumn("Who", 200),
        new TableColumn("What", 220))
    { MoreToLoad = true, Striped = true, Density = TableDensity.Compact };

    private int _eventCount = EventPage;

    /// <summary>How long reading the next page of events takes, in milliseconds.</summary>
    public int EventDelay { get; set; } = 700;

    // Orders: _orderRows maps a table row to an order, in the table's sort.
    private readonly Order[] _orders = MakeOrders();
    private readonly int[] _orderRows = new int[OrderCount];
    private readonly long[] _orderKeys = new long[OrderCount];
    private readonly TableState _orderTable = new(
        new TableColumn("Order", 120),
        new TableColumn("Customer", 300),
        new TableColumn("Status", 150),
        new TableColumn("Date", 170),
        new TableColumn("Amount", 140, Align: TextAlign.End))
    { ScrollSideways = true, MovableColumns = true, PinnedAtStart = 1 };

    // The table's densities, closest first, and their names.
    private static readonly TableDensity[] Densities =
        [TableDensity.Compact, TableDensity.Standard, TableDensity.Large];
    private static readonly string[] DensityNames = ["Compact", "Standard", "Large"];

    // The tree: its open folders flattened into rows.
    private readonly Node _project = MakeProject();
    private readonly TreeState _folders = new(0) { OpenOnClick = true };
    private TreeRow[] _treeRows = new TreeRow[64];
    private Node[] _treeNodes = new Node[64];
    private int _treeCount;

    // The grid: tiles that can be picked, more than one at a time.
    private readonly bool[] _tiles = new bool[12];

    private static Person[] MakePeople()
    {
        // The names in surname order, so a person's place in the list is the order of their name's number.
        int names = FirstNames.Length * LastNames.Length;
        var byName = new string[names];
        var rank = new int[names];
        for (int i = 0; i < names; i++)
        {
            byName[i] = LastNames[i / FirstNames.Length] + " " + FirstNames[i % FirstNames.Length];
            rank[i] = i;
        }

        Array.Sort(byName, rank, StringComparer.Ordinal);
        var place = new int[names];
        for (int i = 0; i < names; i++)
        {
            place[rank[i]] = i;
        }

        var people = new Person[PeopleCount];
        var keys = new long[PeopleCount];
        uint seed = 2026;
        for (int i = 0; i < PeopleCount; i++)
        {
            ref Person person = ref people[i];
            person.First = (byte)(Next(ref seed) % FirstNames.Length);
            person.Last = (byte)(Next(ref seed) % LastNames.Length);
            person.Initial = (byte)(Next(ref seed) % 26);
            person.Role = (byte)(Next(ref seed) % Roles.Length);
            person.City = (byte)(Next(ref seed) % SampleData.Cities.Length);
            person.Joined = (int)(Next(ref seed) % 143); // up to Nov 2026
            // Sorted by the name's place, then the initial, in the high half; the person's own index in the low half
            // keeps the sort stable.
            int nameOrder = (place[(person.Last * FirstNames.Length) + person.First] * 26) + person.Initial;
            keys[i] = ((long)nameOrder << 32) | (uint)i;
        }

        Array.Sort(keys, people);
        return people;
    }

    // Xorshift: a fast, repeatable pseudo-random sequence, so the sample data is the same on every run.
    private static uint Next(ref uint seed)
    {
        seed ^= seed << 13;
        seed ^= seed >> 17;
        seed ^= seed << 5;
        return seed;
    }

    private static Order[] MakeOrders()
    {
        var orders = new Order[OrderCount];
        uint seed = 1815;
        for (int i = 0; i < OrderCount; i++)
        {
            ref Order order = ref orders[i];
            order.Number = 240_001 + i;
            order.Customer = (int)(Next(ref seed) % PeopleCount);
            // Days since 1 Jan 2016: later orders, later days, about 30 a day.
            order.Day = (i + (int)(Next(ref seed) % 20)) / 30;
            uint roll = Next(ref seed) % 20;
            int status = roll switch
            {
                < 11 => 0, // paid: 11 in 20
                < 17 => 1, // shipped: 6 in 20
                < 19 => 2, // pending: 2 in 20
                _ => 3,    // refunded: 1 in 20
            };
            order.Status = (byte)status;
            order.Pence = 499 + (int)(Next(ref seed) % 48_000);
        }

        return orders;
    }

    private static Node MakeProject()
    {
        static Node Folder(string name, params Node[] children) => new(name, Look.Folder, children);
        static Node Doc(string name) => new(name, Look.Doc);
        Node root = Folder("gpu-cs",
            Folder("docs", Doc("architecture.md"), Doc("reference.md")),
            Folder("samples",
                Folder("Gallery",
                    Folder("Pages",
                        Doc("Buttons.cs"),
                        Doc("Fields.cs"),
                        Doc("Home.cs"),
                        Doc("Lists.cs"),
                        Doc("Text.cs")),
                    Folder("Fonts", Doc("Inter-Regular.ttf"), Doc("Inter-SemiBold.ttf")),
                    Doc("GalleryApp.cs"),
                    Doc("Look.cs"),
                    Doc("Program.cs"))),
            Folder("src",
                Folder("GpuCs",
                    Folder("Compositing", Doc("Compositor.cs"), Doc("CompositorCommand.cs"), Doc("Springs.cs")),
                    Folder("Desktop", Doc("DesktopHost.cs"), Doc("Window.cs")),
                    Folder("Gpu", Doc("Device.cs"), Doc("Pipelines.cs"), Doc("Shaders.wgsl")),
                    Folder("Text",
                        Folder("FreeType", Doc("FreeTypeRasterizer.cs"), Doc("ColrPainter.cs")),
                        Doc("GlyphCache.cs"),
                        Doc("Shaper.cs")),
                    Folder("UI",
                        Doc("ElementTree.cs"),
                        Doc("Transition.cs"),
                        Doc("Ui.cs"),
                        Doc("Ui.Lists.cs"),
                        Doc("TableState.cs"),
                        Doc("TreeState.cs"))),
                Folder("GpuCs.Native", Doc("native.c"), Doc("CMakeLists.txt"))),
            Folder("tests",
                Folder("GpuCs.Tests",
                    Doc("TransitionTests.cs"),
                    Doc("TableTests.cs"),
                    Doc("TreeTests.cs"),
                    Doc("GoldenTests.cs"))),
            Doc("README.md"),
            Doc("LICENSE"));
        root.Open = true;
        root.Children[2].Open = true; // src
        root.Children[2].Children[0].Open = true; // src/GpuCs
        return root;
    }

    public ListsPage(GalleryApp gallery)
    {
        _gallery = gallery;
        FilterPeople();
        SortOrders();
        FlattenTree();
    }

    protected override void Render()
    {
        Header("COMPONENTS", "Lists and data",
            "A hundred thousand rows in every list on this page. Only the rows on screen are described, so each " +
            "scrolls, sorts and searches as a short list does, and nothing is allocated while it scrolls.");

        using (Card(2, "A virtual list",
            "People, by surname, with a heading for each letter that starts a group. Type to search their names, " +
            "roles and cities."))
        {
            PeopleSearch();
            PeopleList();
            if (_shownCount == 0)
            {
                Text("No one by that name.").FontSize(Look.Small).TextColor(Colors.MutedText);
            }
        }

        using (Card(3, "A table",
            "Orders. Click a title to sort by it, again for the other way. Drag a title to move its column, its " +
            "edge to resize it, or double-click the edge to fit what it shows. The first column stays put as the " +
            "rest scroll sideways. Ctrl and Shift select more than one. Set the rows closer or further apart, " +
            "stripe them, or choose cells as a spreadsheet does."))
        {
            using (Row().Gap(16).ItemsCenter())
            {
                using (Segmented(label: "Density"))
                {
                    for (int i = 0; i < Densities.Length; i++)
                    {
                        bool picked = _orderTable.Density == Densities[i];
                        Segment(picked, PickDensityCommand(i), DensityNames[i], id: i + 1);
                    }
                }

                Switch(_orderTable.Striped, StripeOrdersCommand, "Striped rows");
                Switch(_orderTable.CellSelection, ChooseCellsCommand, "Choose cells");
            }

            using (Column().Height(400).FillWidth().Radius(Look.ControlRadius).Border(1, Colors.Border).Clip())
            using (Element<Command> table = Table(
                _orderTable,
                OrderCount,
                OrdersChangedCommand,
                label: "Orders"))
            {
                VirtualWindow rows = table.RowsOnScreen;
                for (int row = rows.First; row < rows.End; row++)
                {
                    OrderItem(row);
                }
            }

            OrderStatus().FontSize(Look.Small).TextColor(Colors.MutedText);
        }

        using (Card(6, "A table read as it scrolls",
            "Events, fifty at a time. As the rows on screen come near the last one read, the table asks for the " +
            "next fifty and shows a row saying so until they come."))
        {
            using (Column().Height(240).FillWidth().Radius(Look.ControlRadius).Border(1, Colors.Border).Clip())
            using (Element<Command> table = Table(
                _eventTable,
                _eventCount,
                EventsChangedCommand,
                label: "Events"))
            {
                VirtualWindow rows = table.RowsOnScreen;
                for (int row = rows.First; row < rows.End; row++)
                {
                    EventItem(row);
                }
            }

            EventStatus().FontSize(Look.Small).TextColor(Colors.MutedText);
        }

        using (Grid().Gap(16).Columns(Track.Fr(2), Track.Fr(3)))
        {
            using (Card(1, "A tree",
                "A project's folders. The arrow keys move and open them; typing finds one by its name."))
            {
                using (Column()
                    .MinHeight(300).FillWidth().Grow()
                    .Radius(Look.ControlRadius).Border(1, Colors.Border).Clip())
                {
                    TreeView(_folders, _treeRows, _treeCount, FoldersChangedCommand, label: "Project");
                }

                FolderStatus().FontSize(Look.Small).TextColor(Colors.MutedText).Ellipsis();
            }

            using (Card(2, "A grid", "Tiles that wrap into columns. Click to pick as many as you like."))
            {
                using (Grid().Gap(12).Columns(3))
                {
                    for (int i = 0; i < _tiles.Length; i++)
                    {
                        Tile(i);
                    }
                }

                TileStatus().FontSize(Look.Small).TextColor(Colors.MutedText);
            }
        }
    }

    // The search box, the count it leaves and who is selected.
    private void PeopleSearch()
    {
        using (Row().Gap(12).ItemsCenter())
        {
            using (Row()
                .Width(320).Height(38).Pad(12, 0).Gap(8).ItemsCenter()
                .Fill(Colors.Field).Radius(Look.ControlRadius).Border(1, Colors.FieldBorder).RingsFocus())
            {
                Icon(Look.Search, role: Role.Decoration).Size(16).TextColor(Colors.MutedText);
                TextField(_peopleSearch, "Search people", label: "Search people")
                    .Grow().Pad(0)
                    .Fill(ColorF.Transparent).Border(0, ColorF.Transparent)
                    .OnChange(FilterPeopleCommand);
            }

            Text($"{_shownCount:N0} of {PeopleCount:N0}").FontSize(Look.Small).TextColor(Colors.MutedText);
            Spacer();
            if (_person >= 0)
            {
                ref Person person = ref _people[_person];
                Text($"Selected: {FirstNames[person.First]} {LastNames[person.Last]}")
                    .FontSize(Look.Small).TextColor(Colors.AccentText);
            }
        }
    }

    private void PeopleList()
    {
        using (Element<Command> list = Column(role: Role.List, label: "People")
            .Height(440).FillWidth().Pad(6).Scrollbars()
            .Radius(Look.ControlRadius).Border(1, Colors.Border).Virtualize(_shownCount, PersonRow)
            .VirtualHeaders(_letters, _letterCount, LetterHeading))
        {
            VirtualWindow rows = list.RowsOnScreen;
            // The first letter heading at or after the first row on screen; each row that starts one shows it.
            int letter = 0;
            while (letter < _letterCount && _letters[letter] < rows.First)
            {
                letter++;
            }

            for (int row = rows.First; row < rows.End; row++)
            {
                bool headed = letter < _letterCount && _letters[letter] == row;
                if (headed)
                {
                    letter++;
                }

                PersonItem(row, headed);
            }
        }
    }

    private void PersonItem(int row, bool headed)
    {
        int index = _shownPeople[row];
        ref Person person = ref _people[index];
        bool selected = index == _person;
        string first = FirstNames[person.First];
        string last = LastNames[person.Last];
        using (Column(id: row).FillWidth())
        {
            if (headed)
            {
                using (Row().Height(LetterHeading).Pad(12, 0).ItemsEnd())
                {
                    Text(last.AsSpan(0, 1)).FontSize(Look.Caption).Bold().TextColor(Colors.AccentText);
                }
            }

            ColorF fill = selected ? Colors.Selection : ColorF.Transparent;
            ColorF hoverFill = selected ? Colors.Selection : Colors.Hover;
            using (Row()
                .Height(PersonRow).FillWidth().Pad(12, 0).Gap(12).ItemsCenter()
                .Fill(fill).HoverFill(hoverFill).Radius(Look.ControlRadius - 2)
                .OnClick(PickPersonCommand(index)).Role(Role.Option, selected))
            {
                // An avatar: the initials on a tint of a colour picked from the name.
                ColorF tone = Look.Accents[(person.First + person.Last) % Look.Accents.Length];
                ColorF tint = tone.WithAlpha(Colors.IsDark ? 0.28f : 0.16f);
                using (Row(role: Role.Decoration)
                    .Size(34).ItemsCenter().Justify(Justify.Center)
                    .Fill(tint).Radius(17))
                {
                    Span<char> initials = [first[0], last[0]];
                    Text(initials).FontSize(Look.Caption).Bold().TextColor(Colors.Readable(tone, tint));
                }

                using (Column().Grow().Gap(2))
                {
                    char initial = (char)('A' + person.Initial);
                    Text($"{first} {initial}. {last}").Bold().Ellipsis();
                    Text($"{Roles[person.Role]} · {SampleData.Cities[person.City]}")
                        .FontSize(Look.Small).TextColor(Colors.MutedText).Ellipsis();
                }

                int joinedYear = 2015 + (person.Joined / 12);
                Text($"Joined {Months[person.Joined % 12]} {joinedYear}")
                    .FontSize(Look.Small).TextColor(Colors.MutedText);
            }
        }
    }

    private void OrderItem(int row)
    {
        ref Order order = ref _orders[_orderRows[row]];
        ref Person customer = ref _people[order.Customer];
        using (TableRow(_orderTable, row))
        {
            Text($"#{order.Number}").TextColor(Colors.MutedText);
            Text($"{FirstNames[customer.First]} {LastNames[customer.Last]}");
            ColorF tone = order.Status switch
            {
                0 => Colors.Success,
                1 => Colors.Accent,
                2 => Colors.Warning,
                _ => Colors.MutedText,
            };
            using (Row().Gap(6).ItemsCenter())
            {
                Box(role: Role.Decoration).Size(7).Fill(tone).Radius(3.5f);
                Text(Statuses[order.Status]);
            }

            // A calendar where every month has 28 days is fine for a demo.
            int month = order.Day / 28;
            int day = (order.Day % 28) + 1;
            int year = 2016 + (month / 12);
            Text($"{day} {Months[month % 12]} {year}").TextColor(Colors.MutedText);
            Text($"£{order.Pence / 100}.{order.Pence % 100:D2}");
        }
    }

    private void Tile(int tile)
    {
        bool picked = _tiles[tile];
        ColorF tone = Look.Accents[tile % Look.Accents.Length];
        ColorF fill = Colors.Field;
        ColorF hoverFill = Colors.Hover;
        if (picked)
        {
            fill = tone.WithAlpha(Colors.IsDark ? 0.3f : 0.16f);
            hoverFill = tone.WithAlpha(Colors.IsDark ? 0.36f : 0.22f);
        }

        float borderWidth = picked ? 2 : 1;
        ColorF border = picked ? tone : Colors.Border;
        int items = (((tile * 37) + 11) % 90) + 4; // a made-up count, 4 to 93, different for each tile
        using (Column(id: tile)
            .Height(96).Pad(12).Gap(6)
            .Fill(fill).HoverFill(hoverFill).Radius(Look.ControlRadius).Border(borderWidth, border)
            .Animate(Colors.Spring)
            .OnClick(ToggleTileCommand(tile)).Role(Role.Checkbox, picked))
        {
            using (Row())
            {
                Icon(TileIcons[tile % TileIcons.Length], role: Role.Decoration).Size(22).TextColor(tone);
                Spacer();
                if (picked)
                {
                    Icon(Look.Check, role: Role.Decoration).Size(18).TextColor(tone);
                }
            }

            Spacer();
            Text(TileNames[tile]).Bold().Ellipsis();
            Text($"{items} items").FontSize(Look.Caption).TextColor(Colors.MutedText);
        }
    }

    private static readonly string[] TileNames =
    [
        "Sketches", "Photos", "Invoices", "Music", "Drafts", "Exports",
        "Fonts", "Icons", "Recordings", "Notes", "Shaders", "Archive",
    ];

    private static readonly VectorPath[] TileIcons =
    [
        Look.Pen, Look.Shapes, Look.Doc, Look.Wave, Look.Mail, Look.Arrow,
        Look.TextIcon, Look.Sparkle, Look.Knob, Look.Dialog, Look.Bolt, Look.Folder,
    ];

    // The lines under the cards, written straight into the frame's text: rendering them allocates nothing.
    private Element<Command> TileStatus()
    {
        int count = 0;
        foreach (bool on in _tiles)
        {
            if (on)
            {
                count++;
            }
        }

        return count == 0 ? Text("None picked") : Text($"{count} picked");
    }

    private Element<Command> OrderStatus()
    {
        int count = _orderTable.SelectedCount;
        if (_orderTable.CellSelection)
        {
            int row = _orderTable.FocusRow;
            int column = _orderTable.FocusColumn;
            if (count == 0 || column < 0)
            {
                return Text("No cell chosen. The arrow keys move across and down.");
            }

            string title = _orderTable.Columns[column].Header;
            return Text($"{title} of order #{_orders[_orderRows[row]].Number}");
        }

        if (count == 0)
        {
            return Text("Nothing selected. Up and Down move; Shift extends; Ctrl+A selects all.");
        }

        return count == 1 ? Text("1 order selected") : Text($"{count:N0} orders selected");
    }

    private Element<Command> FolderStatus()
    {
        int selected = _folders.Selected;
        if ((uint)selected >= (uint)_treeCount) // none, or past the rows: -1 is a large uint
        {
            return Text("Nothing selected");
        }

        Node node = _treeNodes[selected];
        if (node.Children.Length > 0)
        {
            return Text($"{node.Name}: {node.Children.Length} items");
        }

        return Text(node.Name);
    }

    // A person clicked again is let go.
    [Command]
    private void PickPerson(int person) => _person = _person == person ? -1 : person;

    // One event, the latest first: a few minutes apart, back from midnight.
    private void EventItem(int row)
    {
        const int MinutesApart = 3, MinutesInADay = 24 * 60;
        int minutes = MinutesInADay - 1 - (row * MinutesApart % MinutesInADay);
        using (TableRow(_eventTable, row).Begin())
        {
            Text($"{minutes / 60:00}:{minutes % 60:00}");
            Text($"{FirstNames[row * 7 % FirstNames.Length]} {LastNames[row * 13 % LastNames.Length]}");
            Text(EventActions[row % EventActions.Length]);
        }
    }

    private Element<Command> EventStatus()
    {
        if (_eventTable.Loading)
        {
            return Text($"{_eventCount} of {EventTotal} events read, reading the next {EventPage}");
        }

        if (_eventTable.MoreToLoad)
        {
            return Text($"{_eventCount} of {EventTotal} events read");
        }

        return Text($"All {EventTotal} events read");
    }

    // The table asks for more events: read them on the pool, as a server would answer.
    [Command]
    private void EventsChanged()
    {
        if (_eventTable.Action != TableAction.LoadMore)
        {
            return;
        }

        int delay = EventDelay;
        _gallery.Run(
            async () => await System.Threading.Tasks.Task.Delay(delay).ConfigureAwait(false),
            EventsReadCommand,
            _ => EventsReadCommand);
    }

    [Command]
    private void EventsRead()
    {
        _eventCount = Math.Min(_eventCount + EventPage, EventTotal);
        _eventTable.MoreToLoad = _eventCount < EventTotal;
        _eventTable.Loading = false;
    }

    // The table selects and resizes by itself; a sort puts the orders in the new order.
    [Command]
    private void PickDensity(int density)
    {
        _orderTable.Density = Densities[density];
    }

    // Cells or rows: what was chosen goes, as the two don't map onto each other.
    [Command]
    private void ChooseCells()
    {
        _orderTable.CellSelection = !_orderTable.CellSelection;
        _orderTable.ClearSelection();
        _orderTable.FocusColumn = -1;
    }

    [Command]
    private void StripeOrders()
    {
        _orderTable.Striped = !_orderTable.Striped;
    }

    [Command]
    private void OrdersChanged()
    {
        if (_orderTable.Action == TableAction.Sort)
        {
            SortOrders();
        }
    }

    [Command]
    private void FoldersChanged()
    {
        int row = _folders.Target;
        if ((uint)row >= (uint)_treeCount)
        {
            return;
        }

        Node node = _treeNodes[row];
        switch (_folders.Action)
        {
            case TreeAction.Expand or TreeAction.Collapse:
                Toggle(node, _folders.Action == TreeAction.Expand);
                break;
            case TreeAction.Activate:
                Toggle(node, !node.Open);
                break;
        }
    }

    [Command]
    private void ToggleTile(int tile) => _tiles[tile] = !_tiles[tile];

    // The search keeps people whose name, role or city holds what was typed; the names are checked once each, not
    // once a person.
    [Command]
    private void FilterPeople()
    {
        ReadOnlySpan<char> query = _peopleSearch.Text.Trim();
        bool all = query.Length == 0;
        for (int i = 0; i < _nameMatches.Length; i++)
        {
            string first = FirstNames[i % FirstNames.Length];
            string last = LastNames[i / FirstNames.Length];
            bool longEnough = first.Length + 1 + last.Length >= query.Length;
            _nameMatches[i] = all
                || first.AsSpan().Contains(query, StringComparison.OrdinalIgnoreCase)
                || last.AsSpan().Contains(query, StringComparison.OrdinalIgnoreCase)
                || (longEnough && Joined(first, last, query));
        }

        Span<bool> roles = stackalloc bool[Roles.Length];
        for (int i = 0; i < Roles.Length; i++)
        {
            roles[i] = !all && Roles[i].AsSpan().Contains(query, StringComparison.OrdinalIgnoreCase);
        }

        Span<bool> cities = stackalloc bool[SampleData.Cities.Length];
        for (int i = 0; i < SampleData.Cities.Length; i++)
        {
            cities[i] = !all && SampleData.Cities[i].AsSpan().Contains(query, StringComparison.OrdinalIgnoreCase);
        }

        _shownCount = 0;
        _letterCount = 0;
        char letter = '\0';
        for (int i = 0; i < _people.Length; i++)
        {
            ref Person person = ref _people[i];
            bool nameMatches = _nameMatches[(person.Last * FirstNames.Length) + person.First];
            if (!nameMatches && !roles[person.Role] && !cities[person.City])
            {
                continue;
            }

            char initial = LastNames[person.Last][0];
            if (initial != letter && _letterCount < _letters.Length)
            {
                letter = initial;
                _letters[_letterCount++] = _shownCount;
            }

            _shownPeople[_shownCount++] = i;
        }
    }

    // "ada love" finds Ada Lovelace: the query against "First Last".
    private static bool Joined(string first, string last, ReadOnlySpan<char> query)
    {
        Span<char> name = stackalloc char[first.Length + 1 + last.Length];
        first.CopyTo(name);
        name[first.Length] = ' ';
        last.CopyTo(name[(first.Length + 1)..]);
        return name.Contains(query, StringComparison.OrdinalIgnoreCase);
    }

    // Sorts the orders by the table's column (by number when none), keeping the selected orders selected.
    private void SortOrders()
    {
        var selected = new List<int>(_orderTable.SelectedCount);
        for (int row = 0; row < OrderCount && selected.Count < _orderTable.SelectedCount; row++)
        {
            if (_orderTable.IsSelected(row))
            {
                selected.Add(_orderRows[row]);
            }
        }

        int focus = (uint)_orderTable.FocusRow < OrderCount ? _orderRows[_orderTable.FocusRow] : -1;

        int column = _orderTable.SortColumn;
        bool down = _orderTable.SortDescending;
        for (int i = 0; i < OrderCount; i++)
        {
            ref Order order = ref _orders[i];
            long key = column switch
            {
                1 => order.Customer, // people are in name order
                2 => order.Status,
                3 => order.Day,
                4 => order.Pence,
                _ => i,
            };
            if (down)
            {
                key = -key;
            }

            _orderKeys[i] = (key << 20) | (uint)i; // ties keep the orders' own order
            _orderRows[i] = i;
        }

        Array.Sort(_orderKeys, _orderRows);

        if (selected.Count == 0 && focus < 0)
        {
            return;
        }

        var place = new int[OrderCount];
        for (int row = 0; row < OrderCount; row++)
        {
            place[_orderRows[row]] = row;
        }

        _orderTable.ClearSelection();
        foreach (int order in selected)
        {
            _orderTable.Select(place[order]);
        }

        if (focus >= 0)
        {
            _orderTable.FocusRow = place[focus];
        }
    }

    private void FlattenTree()
    {
        _treeCount = 0;
        Add(_project, 0);

        void Add(Node node, int depth)
        {
            if (_treeCount == _treeRows.Length)
            {
                Array.Resize(ref _treeRows, _treeCount * 2);
                Array.Resize(ref _treeNodes, _treeCount * 2);
            }

            _treeNodes[_treeCount] = node;
            bool isFolder = node.Children.Length > 0;
            _treeRows[_treeCount++] = new TreeRow(node.Name, depth, isFolder, node.Open, node.Icon, node.Id);
            if (node.Open)
            {
                foreach (Node child in node.Children)
                {
                    Add(child, depth + 1);
                }
            }
        }
    }

    // Opens or closes a folder, keeping the selection on the same row's node (or the closed folder, if it was
    // inside).
    private void Toggle(Node folder, bool open)
    {
        Node? selected = (uint)_folders.Selected < (uint)_treeCount ? _treeNodes[_folders.Selected] : null;
        folder.Open = open && folder.Children.Length > 0;
        FlattenTree();
        int at = selected == null ? -1 : Array.IndexOf(_treeNodes, selected, 0, _treeCount);
        _folders.Selected = at >= 0 ? at : Array.IndexOf(_treeNodes, folder, 0, _treeCount);
    }
}
