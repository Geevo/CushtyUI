// Lists and data: a hundred thousand people in a list with a heading per letter and a search over them; a hundred
// thousand orders in a table that sorts, selects and resizes its columns; a project's folders in a tree; and tiles in
// a grid. Only the rows on screen are described, so a list of any length scrolls as a short one does.

using GpuCs;
using GpuCs.Imaging;
using GpuCs.Text;
using GpuCs.UI;

public sealed partial class GalleryApp
{
    private const int PeopleCount = 100_000, OrderCount = 100_000;
    private const float PersonRow = 52, LetterHeading = 30;

    private static readonly string[] FirstNames =
    [
        "Ada", "Aiko", "Alan", "Amara", "Ana", "Anika", "Arjun", "Astrid", "Beatrix", "Ben", "Bianca", "Carmen", "Chloe",
        "Dara", "Diego", "Elena", "Eli", "Emeka", "Esme", "Farah", "Felix", "Finn", "Grace", "Hana", "Hugo", "Ines",
        "Isla", "Ivan", "Jonas", "Juno", "Kai", "Kenji", "Lena", "Leo", "Lucia", "Luka", "Maya", "Mei", "Milo",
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

    private static readonly string[] Months = ["Jan", "Feb", "Mar", "Apr", "May", "Jun", "Jul", "Aug", "Sep", "Oct", "Nov", "Dec"];

    private static readonly string[] Statuses = ["Paid", "Shipped", "Pending", "Refunded"];

    private struct Person
    {
        public byte First, Last, Initial, Role, City;
        public int Joined; // months since Jan 2015
    }

    private struct Order
    {
        public int Number, Customer, Day, Pence; // Customer indexes _people
        public byte Status;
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

    // Orders: _orderRows maps a table row to an order, in the table's sort.
    private readonly Order[] _orders = MakeOrders();
    private readonly int[] _orderRows = new int[OrderCount];
    private readonly long[] _orderKeys = new long[OrderCount];
    private readonly TableState _orderTable = new(
        new TableColumn("Order", 120),
        new TableColumn("Customer", 300),
        new TableColumn("Status", 150),
        new TableColumn("Date", 170),
        new TableColumn("Amount", 140, Align: TextAlign.End)) { ScrollSideways = true };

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
        for (int i = 0; i < names; i++) place[rank[i]] = i;

        var people = new Person[PeopleCount];
        var keys = new long[PeopleCount];
        uint seed = 2026;
        for (int i = 0; i < PeopleCount; i++)
        {
            ref Person p = ref people[i];
            p.First = (byte)(Next(ref seed) % FirstNames.Length);
            p.Last = (byte)(Next(ref seed) % LastNames.Length);
            p.Initial = (byte)(Next(ref seed) % 26);
            p.Role = (byte)(Next(ref seed) % Roles.Length);
            p.City = (byte)(Next(ref seed) % Cities.Length);
            p.Joined = (int)(Next(ref seed) % 143);
            keys[i] = (long)(place[p.Last * FirstNames.Length + p.First] * 26 + p.Initial) << 32 | (uint)i;
        }
        Array.Sort(keys, people);
        return people;
    }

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
            ref Order o = ref orders[i];
            o.Number = 240_001 + i;
            o.Customer = (int)(Next(ref seed) % PeopleCount);
            o.Day = (i + (int)(Next(ref seed) % 20)) / 30; // days since 1 Jan 2016: later orders, later days, about 30 a day
            uint s = Next(ref seed) % 20;
            o.Status = (byte)(s < 11 ? 0 : s < 17 ? 1 : s < 19 ? 2 : 3);
            o.Pence = 499 + (int)(Next(ref seed) % 48_000);
        }
        return orders;
    }

    private static Node MakeProject()
    {
        static Node F(string n, params Node[] c) => new(n, Look.Folder, c);
        static Node D(string n) => new(n, Look.Doc);
        Node root = F("gpu-cs",
            F("docs", D("architecture.md"), D("reference.md")),
            F("samples",
                F("Gallery", F("Pages", D("Buttons.cs"), D("Fields.cs"), D("Home.cs"), D("Lists.cs"), D("Text.cs")),
                    F("Fonts", D("Inter-Regular.ttf"), D("Inter-SemiBold.ttf")), D("GalleryApp.cs"), D("Look.cs"), D("Program.cs"))),
            F("src",
                F("GpuCs",
                    F("Compositing", D("Compositor.cs"), D("CompositorCommand.cs"), D("Springs.cs")),
                    F("Desktop", D("DesktopHost.cs"), D("Window.cs")),
                    F("Gpu", D("Device.cs"), D("Pipelines.cs"), D("Shaders.wgsl")),
                    F("Text", F("FreeType", D("FreeTypeRasterizer.cs"), D("ColrPainter.cs")), D("GlyphCache.cs"), D("Shaper.cs")),
                    F("UI", D("ElementTree.cs"), D("Transition.cs"), D("Ui.cs"), D("Ui.Lists.cs"), D("TableState.cs"), D("TreeState.cs"))),
                F("GpuCs.Native", D("dawn.c"), D("CMakeLists.txt"))),
            F("tests", F("GpuCs.Tests", D("TransitionTests.cs"), D("TableTests.cs"), D("TreeTests.cs"), D("GoldenTests.cs"))),
            D("README.md"), D("LICENSE"));
        root.Open = true;
        root.Children[2].Open = true; // src
        root.Children[2].Children[0].Open = true; // src/GpuCs
        return root;
    }

    private void InitLists()
    {
        FilterPeople();
        SortOrders();
        FlattenTree();
    }

    private void ListsPage(Ui<Msg> ui)
    {
        Theme t = ui.Theme;
        Header(ui, "COMPONENTS", "Lists and data",
            "A hundred thousand rows in every list on this page. Only the rows on screen are described, so each scrolls, sorts and searches as a short list does, and nothing is allocated while it scrolls.");

        using (Card(ui, 2, "A virtual list", "People, by surname, with a heading for each letter that starts a group. Type to search their names, roles and cities."))
        {
            using (ui.Row().Key(1).Gap(12).AlignItems(Align.Center).Begin())
            {
                using (ui.Row().Key(1).Width(320).Height(38).Padding(12, 0).Gap(8).AlignItems(Align.Center).Radius(Look.ControlRadius)
                    .Fill(t.Field).Border(1, t.FieldBorder).RingsFocus().Begin())
                {
                    ui.Icon(Look.Search).Key(1).Size(16, 16).TextColor(t.MutedText).Role(Role.Decoration);
                    ui.TextField(_peopleSearch, "Search people").Key(2).Grow().Border(0, ColorF.Transparent).Fill(ColorF.Transparent)
                        .Padding(0).Label("Search people").OnChange(new Msg(Act.PeopleSearch));
                }
                ui.Text($"{_shownCount:N0} of {PeopleCount:N0}").Key(2).FontSize(Look.Small).TextColor(t.MutedText);
                ui.Spacer().Key(3);
                if (_person >= 0)
                {
                    ref Person p = ref _people[_person];
                    ui.Text($"Selected: {FirstNames[p.First]} {LastNames[p.Last]}").Key(4).FontSize(Look.Small).TextColor(t.AccentText);
                }
            }

            Element<Msg> list = ui.Column().Key(2).FillWidth().Height(440).Radius(Look.ControlRadius).Border(1, t.Border).Padding(6)
                .Virtualize(_shownCount, PersonRow).VirtualHeaders(_letters, _letterCount, LetterHeading).Scrollbars()
                .Role(Role.List).Label("People");
            using (ChildScope<Msg> rows = list.Begin())
            {
                int letter = 0;
                while (letter < _letterCount && _letters[letter] < rows.First) letter++;
                for (int r = rows.First; r < rows.End; r++)
                {
                    bool headed = letter < _letterCount && _letters[letter] == r;
                    if (headed) letter++;
                    PersonItem(ui, r, headed);
                }
            }
            if (_shownCount == 0)
                ui.Text("No one by that name.").Key(3).FontSize(Look.Small).TextColor(t.MutedText);
        }

        using (Card(ui, 3, "A table", "Orders. Click a title to sort by it, again for the other way; drag a title's edge to resize. Ctrl and Shift select more than one."))
        {
            using (ui.Column().Key(1).FillWidth().Height(400).Radius(Look.ControlRadius).Border(1, t.Border).Clip().Begin())
            using (ChildScope<Msg> rows = ui.Table(_orderTable, OrderCount, new Msg(Act.OrderTable)).Key(1).Label("Orders").Begin())
                for (int r = rows.First; r < rows.End; r++)
                    OrderItem(ui, r);
            OrderStatus(ui).Key(2).FontSize(Look.Small).TextColor(t.MutedText);
        }

        using (ui.Grid().Key(4).Columns(Track.Fr(2), Track.Fr(3)).Gap(16).Begin())
        {
            using (Card(ui, 1, "A tree", "A project's folders. The arrow keys move and open them; typing finds one by its name."))
            {
                using (ui.Column().Key(1).FillWidth().Grow().MinHeight(300).Radius(Look.ControlRadius).Border(1, t.Border).Clip().Begin())
                    ui.TreeView(_folders, _treeRows, _treeCount, new Msg(Act.Folders)).Key(1).Label("Project");
                FolderStatus(ui).Key(2).FontSize(Look.Small).TextColor(t.MutedText).Ellipsis();
            }
            using (Card(ui, 2, "A grid", "Tiles that wrap into columns. Click to pick as many as you like."))
            {
                using (ui.Grid().Key(1).Columns(3).Gap(12).Begin())
                    for (int i = 0; i < _tiles.Length; i++) Tile(ui, i);
                TileStatus(ui).Key(2).FontSize(Look.Small).TextColor(t.MutedText);
            }
        }
    }

    private void PersonItem(Ui<Msg> ui, int row, bool headed)
    {
        Theme t = ui.Theme;
        int index = _shownPeople[row];
        ref Person p = ref _people[index];
        bool selected = index == _person;
        using (ui.Column().Key(row).FillWidth().Begin())
        {
            if (headed)
                using (ui.Row().Key(1).Height(LetterHeading).Padding(12, 0).AlignItems(Align.End).Begin())
                    ui.Text(LastNames[p.Last].AsSpan(0, 1)).Key(1).FontSize(Look.Caption).Bold().TextColor(t.AccentText);
            using (ui.Row().Key(2).Height(PersonRow).FillWidth().Padding(12, 0).Gap(12).AlignItems(Align.Center).Radius(Look.ControlRadius - 2)
                .Fill(selected ? t.Selection : ColorF.Transparent).HoverFill(selected ? t.Selection : t.Hover)
                .OnClick(new Msg(Act.Person, index)).Role(Role.Option, selected).Begin())
            {
                ColorF tone = Look.Accents[(p.First + p.Last) % Look.Accents.Length];
                using (ui.Row().Key(1).Size(34, 34).Radius(17).Fill(tone.WithAlpha(t.IsDark ? 0.28f : 0.16f))
                    .Justify(Justify.Center).AlignItems(Align.Center).Role(Role.Decoration).Begin())
                {
                    Span<char> initials = [FirstNames[p.First][0], LastNames[p.Last][0]];
                    ui.Text(initials).Key(1).FontSize(Look.Caption).Bold().TextColor(t.Readable(tone, tone.WithAlpha(t.IsDark ? 0.28f : 0.16f)));
                }
                using (ui.Column().Key(2).Grow().Gap(2).Begin())
                {
                    ui.Text($"{FirstNames[p.First]} {(char)('A' + p.Initial)}. {LastNames[p.Last]}").Key(1).Bold().Ellipsis();
                    ui.Text($"{Roles[p.Role]} · {Cities[p.City]}").Key(2).FontSize(Look.Small).TextColor(t.MutedText).Ellipsis();
                }
                ui.Text($"Joined {Months[p.Joined % 12]} {2015 + p.Joined / 12}").Key(3).FontSize(Look.Small).TextColor(t.MutedText);
            }
        }
    }

    private void OrderItem(Ui<Msg> ui, int row)
    {
        Theme t = ui.Theme;
        ref Order o = ref _orders[_orderRows[row]];
        ref Person c = ref _people[o.Customer];
        using (ui.TableRow(_orderTable, row).Begin())
        {
            ui.Text($"#{o.Number}").Key(1).TextColor(t.MutedText);
            ui.Text($"{FirstNames[c.First]} {LastNames[c.Last]}").Key(2);
            ColorF tone = o.Status switch { 0 => t.Success, 1 => t.Accent, 2 => t.Warning, _ => t.MutedText };
            using (ui.Row().Key(3).Gap(6).AlignItems(Align.Center).Begin())
            {
                ui.Box().Key(1).Size(7, 7).Radius(3.5f).Fill(tone).Role(Role.Decoration);
                ui.Text(Statuses[o.Status]).Key(2);
            }
            int month = o.Day / 28, day = o.Day % 28 + 1; // a calendar where every month has 28 days is fine for a demo
            ui.Text($"{day} {Months[month % 12]} {2016 + month / 12}").Key(4).TextColor(t.MutedText);
            ui.Text($"£{o.Pence / 100}.{o.Pence % 100:D2}").Key(5);
        }
    }

    private void Tile(Ui<Msg> ui, int i)
    {
        Theme t = ui.Theme;
        bool picked = _tiles[i];
        ColorF tone = Look.Accents[i % Look.Accents.Length];
        using (ui.Column().Key(i).Height(96).Padding(12).Gap(6).Radius(Look.ControlRadius)
            .Fill(picked ? tone.WithAlpha(t.IsDark ? 0.3f : 0.16f) : t.Field).HoverFill(picked ? tone.WithAlpha(t.IsDark ? 0.36f : 0.22f) : t.Hover)
            .Border(picked ? 2 : 1, picked ? tone : t.Border).OnClick(new Msg(Act.Tile, i)).Role(Role.Checkbox, picked)
            .Animate(t.Spring).Begin())
        {
            using (ui.Row().Key(1).Begin())
            {
                ui.Icon(TileIcons[i % TileIcons.Length]).Key(1).Size(22, 22).TextColor(tone).Role(Role.Decoration);
                ui.Spacer().Key(2);
                if (picked) ui.Icon(Look.Check).Key(3).Size(18, 18).TextColor(tone).Role(Role.Decoration);
            }
            ui.Spacer().Key(2);
            ui.Text(TileNames[i]).Key(3).Bold().Ellipsis();
            ui.Text($"{(i * 37 + 11) % 90 + 4} items").Key(4).FontSize(Look.Caption).TextColor(t.MutedText);
        }
    }

    private static readonly string[] TileNames =
    [
        "Sketches", "Photos", "Invoices", "Music", "Drafts", "Exports", "Fonts", "Icons", "Recordings", "Notes", "Shaders", "Archive",
    ];

    private static readonly VectorPath[] TileIcons = [Look.Pen, Look.Shapes, Look.Doc, Look.Wave, Look.Mail, Look.Arrow, Look.TextIcon, Look.Sparkle, Look.Knob, Look.Dialog, Look.Bolt, Look.Folder];

    private string OrderStatus()
    {
        int n = _orderTable.SelectedCount;
        if (n == 0) return "Nothing selected. Up and Down move; Shift extends; Ctrl+A selects all.";
        if (n == 1) return "1 order selected";
        return $"{n:N0} orders selected";
    }

    // The lines under the cards, written straight into the frame's text: rendering them allocates nothing.
    private Element<Msg> TileStatus(Ui<Msg> ui)
    {
        int n = 0;
        foreach (bool on in _tiles) if (on) n++;
        return n == 0 ? ui.Text("None picked") : ui.Text($"{n} picked");
    }

    private Element<Msg> OrderStatus(Ui<Msg> ui)
    {
        int n = _orderTable.SelectedCount;
        if (n == 0) return ui.Text("Nothing selected. Up and Down move; Shift extends; Ctrl+A selects all.");
        return n == 1 ? ui.Text("1 order selected") : ui.Text($"{n:N0} orders selected");
    }

    private Element<Msg> FolderStatus(Ui<Msg> ui)
    {
        int s = _folders.Selected;
        if ((uint)s >= (uint)_treeCount) return ui.Text("Nothing selected");
        Node n = _treeNodes[s];
        return n.Children.Length > 0 ? ui.Text($"{n.Name}: {n.Children.Length} items") : ui.Text(n.Name);
    }

    private void UpdateLists(Msg msg)
    {
        switch (msg.Action)
        {
            case Act.PeopleSearch: FilterPeople(); break;
            case Act.Person: _person = _person == msg.Id ? -1 : msg.Id; break;
            case Act.OrderTable when _orderTable.Action == TableAction.Sort:
                SortOrders();
                break;
            case Act.Folders:
            {
                int row = _folders.Target;
                if ((uint)row >= (uint)_treeCount) break;
                Node n = _treeNodes[row];
                switch (_folders.Action)
                {
                    case TreeAction.Expand or TreeAction.Collapse: Toggle(n, _folders.Action == TreeAction.Expand); break;
                    case TreeAction.Activate: Toggle(n, !n.Open); break;
                }
                break;
            }
            case Act.Tile: _tiles[msg.Id] = !_tiles[msg.Id]; break;
        }
    }

    // The search keeps people whose name, role or city holds what was typed; the names are checked once each, not
    // once a person.
    private void FilterPeople()
    {
        ReadOnlySpan<char> query = _peopleSearch.Text.Trim();
        bool all = query.Length == 0;
        for (int i = 0; i < _nameMatches.Length; i++)
        {
            string first = FirstNames[i % FirstNames.Length], last = LastNames[i / FirstNames.Length];
            _nameMatches[i] = all || first.AsSpan().Contains(query, StringComparison.OrdinalIgnoreCase) || last.AsSpan().Contains(query, StringComparison.OrdinalIgnoreCase)
                || (first.Length + 1 + last.Length >= query.Length && Joined(first, last, query));
        }
        Span<bool> roles = stackalloc bool[Roles.Length];
        for (int i = 0; i < Roles.Length; i++) roles[i] = !all && Roles[i].AsSpan().Contains(query, StringComparison.OrdinalIgnoreCase);
        Span<bool> cities = stackalloc bool[Cities.Length];
        for (int i = 0; i < Cities.Length; i++) cities[i] = !all && Cities[i].AsSpan().Contains(query, StringComparison.OrdinalIgnoreCase);

        _shownCount = 0;
        _letterCount = 0;
        char letter = '\0';
        for (int i = 0; i < _people.Length; i++)
        {
            ref Person p = ref _people[i];
            if (!_nameMatches[p.Last * FirstNames.Length + p.First] && !roles[p.Role] && !cities[p.City]) continue;
            char l = LastNames[p.Last][0];
            if (l != letter && _letterCount < _letters.Length)
            {
                letter = l;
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
        return ((ReadOnlySpan<char>)name).Contains(query, StringComparison.OrdinalIgnoreCase);
    }

    // Sorts the orders by the table's column (by number when none), keeping the selected orders selected.
    private void SortOrders()
    {
        var selected = new List<int>(_orderTable.SelectedCount);
        for (int r = 0; r < OrderCount && selected.Count < _orderTable.SelectedCount; r++)
            if (_orderTable.IsSelected(r)) selected.Add(_orderRows[r]);
        int focus = (uint)_orderTable.FocusRow < OrderCount ? _orderRows[_orderTable.FocusRow] : -1;

        int column = _orderTable.SortColumn;
        bool down = _orderTable.SortDescending;
        for (int i = 0; i < OrderCount; i++)
        {
            ref Order o = ref _orders[i];
            long key = column switch
            {
                1 => o.Customer, // people are in name order
                2 => o.Status,
                3 => o.Day,
                4 => o.Pence,
                _ => i,
            };
            if (down) key = -key;
            _orderKeys[i] = key << 20 | (uint)i; // ties keep the orders' own order
            _orderRows[i] = i;
        }
        Array.Sort(_orderKeys, _orderRows);

        if (selected.Count == 0 && focus < 0) return;
        var place = new int[OrderCount];
        for (int r = 0; r < OrderCount; r++) place[_orderRows[r]] = r;
        _orderTable.ClearSelection();
        foreach (int o in selected) _orderTable.Select(place[o]);
        if (focus >= 0) _orderTable.FocusRow = place[focus];
    }

    private void FlattenTree()
    {
        _treeCount = 0;
        Add(_project, 0);

        void Add(Node n, int depth)
        {
            if (_treeCount == _treeRows.Length)
            {
                Array.Resize(ref _treeRows, _treeCount * 2);
                Array.Resize(ref _treeNodes, _treeCount * 2);
            }
            _treeNodes[_treeCount] = n;
            _treeRows[_treeCount++] = new TreeRow(n.Name, depth, n.Children.Length > 0, n.Open, n.Icon, n.Id);
            if (n.Open)
                foreach (Node c in n.Children) Add(c, depth + 1);
        }
    }

    // Opens or closes a folder, keeping the selection on the same row's node (or the closed folder, if it was inside).
    private void Toggle(Node n, bool open)
    {
        Node? selected = (uint)_folders.Selected < (uint)_treeCount ? _treeNodes[_folders.Selected] : null;
        n.Open = open && n.Children.Length > 0;
        FlattenTree();
        int at = selected == null ? -1 : Array.IndexOf(_treeNodes, selected, 0, _treeCount);
        _folders.Selected = at >= 0 ? at : Array.IndexOf(_treeNodes, n, 0, _treeCount);
    }
}
