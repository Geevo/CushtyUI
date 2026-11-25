// Files: a file browser over a made-up disk. A folder tree beside a table of the open folder, in a splitter, with
// back, forward, up and a path you can click above them. The Logs folder holds 100,000 files. Each file is made from
// its number when its row scrolls into view, so opening, sorting and filtering the big folder makes no strings.

using GpuCs;
using GpuCs.Imaging;
using GpuCs.Platform;
using GpuCs.Text;
using GpuCs.UI;
using static Parts;

public sealed partial class FilesPage
{
    // Above every sort key: a key subtracted from AboveEveryKey - 1 sorts the other way and stays positive.
    private const long AboveEveryKey = 1L << 40;
    private const int MinutesPerDay = 60 * 24;

    private static readonly string[] Extensions = ["txt", "png", "cs", "json", "log", "md"];
    private static readonly string[] Kinds = ["Text", "PNG image", "C# source", "JSON", "Log", "Markdown"];
    // The kinds in name order: C#, JSON, Log, Markdown, PNG, Text.
    private static readonly int[] KindRank = [5, 4, 0, 1, 2, 3];
    private static readonly DateTime Now = new(2026, 11, 16, 9, 41, 0);

    /// <summary>A folder of the made-up disk: its subfolders, and files made from its seed.</summary>
    private sealed class DiskFolder(string name, DiskFolder? parent, int files, int seed)
    {
        public readonly string Name = name;
        public readonly string Prefix = name.ToLowerInvariant();
        public DiskFolder? Parent = parent;
        public readonly List<DiskFolder> Children = [];
        public readonly int FileCount = files;
        public readonly int Seed = seed;
        private static int s_ids;
        public readonly int Id = s_ids++;   // the tree's row id, so rows slide and chevrons turn as folders open
        public bool[]? Deleted;   // made on the first delete in this folder
        public int DeletedCount;
        public bool Open;
        public int Depth => Parent == null ? 0 : Parent.Depth + 1;
        public int Files => FileCount - DeletedCount;
        // Changed some time in the last 300 days.
        public int MinutesAgo => (int)(SampleData.Hash(Seed) % (MinutesPerDay * 300));

        public DiskFolder Add(string name, int files = 0)
        {
            // A seed of its own, from its parent's and its place among its siblings.
            int childSeed = (Seed * 31) + Children.Count + 7;
            var folder = new DiskFolder(name, this, files, childSeed);
            Children.Add(folder);
            return folder;
        }

        // A folder that was deleted, or is inside one: it's no longer on the disk.
        public bool Gone
        {
            get
            {
                for (DiskFolder folder = this; folder.Parent != null; folder = folder.Parent)
                {
                    if (!folder.Parent.Children.Contains(folder))
                    {
                        return true;
                    }
                }

                return false;
            }
        }
    }

    private readonly DiskFolder _disk = MakeDisk();
    private readonly TreeState _tree = new(0);
    private readonly TableState _table = new(
        new TableColumn("Name", 300, 120),
        new TableColumn("Size", 120, 60, Align: TextAlign.End),
        new TableColumn("Modified", 160, 100),
        new TableColumn("Kind", 120, 60))
    {
        SortColumn = 0,
    };
    private readonly SplitState _split = new(230, 160, 320);
    private readonly TextEditor _filter = new(32) { KeepsUndo = false };
    private readonly KeyState _tableKey = new();
    private TreeRow[] _treeRows = new TreeRow[32];
    private DiskFolder[] _treeFolders = new DiskFolder[32];
    private int _treeCount;

    // The open folder's rows, filtered and sorted: an entry is a subfolder (below its child count) or a file.
    private DiskFolder _shown = null!;
    private int[] _rows = [];
    private long[] _sortKeys = [];
    private bool[] _marks = [];
    private int _count;
    private int _filterVersion = -1;

    // Back and forward: the folders visited, and where in them we are.
    private readonly DiskFolder[] _history = new DiskFolder[64];
    private int _historyCount;
    private int _historyAt;

    private long _selectedBytes;
    private int _menuRow = -1;  // the context menu's row
    private int _confirm;       // how many the delete dialog will delete
    private int _newFolders;
    private readonly GalleryApp _app;

    public FilesPage(GalleryApp app)
    {
        _app = app;
        _table.TypeAhead = RowName; // letters typed on the table choose the file they start
        Flatten();
        Go(_disk, true);
    }

    private string RowName(int row)
    {
        Span<char> buffer = stackalloc char[64];
        return EntryName(_shown, _rows[row], buffer).ToString();
    }

    private static DiskFolder MakeDisk()
    {
        var root = new DiskFolder("Disk", null, 3, 1);
        DiskFolder projects = root.Add("Projects", 4);
        DiskFolder gpu = projects.Add("gpu-cs", 12);
        gpu.Add("src", 40).Add("UI", 60);
        gpu.Add("samples", 6);
        gpu.Add("docs", 18);
        projects.Add("website", 25).Add("assets", 140);
        projects.Add("notes", 9);
        DiskFolder pictures = root.Add("Pictures", 2);
        pictures.Add("2025", 320);
        pictures.Add("2026", 210);
        root.Add("Music").Add("Albums", 48);
        root.Add("Logs", 100_000);
        root.Add("Downloads", 57);
        root.Open = true;
        return root;
    }

    // A file's made-up facts, from its folder's seed and its number. The prime keeps folders' files apart.
    private static uint Hash(DiskFolder folder, int file) => SampleData.Hash((folder.Seed * 1_000_003) + file);

    private static int Extension(DiskFolder folder, int file) => (int)(Hash(folder, file) % 6);

    // From 100 B to 10 MB, as many of each order of magnitude: 10 to the power of 2 to 7.
    private static long Bytes(DiskFolder folder, int file)
    {
        double power = 2 + ((Hash(folder, file) >> 8) % 5000 / 1000.0);
        return (long)Math.Pow(10, power);
    }

    // Changed some time in the last 400 days.
    private static int FileMinutesAgo(DiskFolder folder, int file)
    {
        return (int)((Hash(folder, file) >> 4) % (MinutesPerDay * 400));
    }

    // The open folders, flattened into the tree's rows.
    private void Flatten()
    {
        _treeCount = 0;
        Add(_disk);

        void Add(DiskFolder folder)
        {
            if (_treeCount == _treeRows.Length)
            {
                Array.Resize(ref _treeRows, _treeRows.Length * 2);
                Array.Resize(ref _treeFolders, _treeFolders.Length * 2);
            }

            bool hasChildren = folder.Children.Count > 0;
            _treeRows[_treeCount] =
                new TreeRow(folder.Name, folder.Depth, hasChildren, folder.Open, Look.Folder, folder.Id);
            _treeFolders[_treeCount] = folder;
            _treeCount++;
            if (folder.Open)
            {
                foreach (DiskFolder child in folder.Children)
                {
                    Add(child);
                }
            }
        }
    }

    // Opens a folder: in the table, and selected in the tree with its parents open. A new visit cuts the forward
    // history, as in a browser.
    private void Go(DiskFolder folder, bool record)
    {
        for (DiskFolder? parent = folder.Parent; parent != null; parent = parent.Parent)
        {
            parent.Open = true;
        }

        Flatten();
        _tree.Selected = Array.IndexOf(_treeFolders, folder, 0, _treeCount);
        bool visited = _historyCount > 0 && _history[_historyAt] == folder;
        if (record && !visited)
        {
            if (_historyCount > 0)
            {
                _historyAt++;
            }

            if (_historyAt == _history.Length)
            {
                // Full: the oldest visit goes.
                Array.Copy(_history, 1, _history, 0, _history.Length - 1);
                _historyAt--;
            }

            _history[_historyAt] = folder;
            _historyCount = _historyAt + 1;
        }

        _shown = folder;
        _filter.SetText("");
        _filterVersion = _filter.TextVersion;
        int most = folder.Children.Count + folder.FileCount;
        if (_rows.Length < most)
        {
            _rows = new int[most];
            _sortKeys = new long[most];
            _marks = new bool[most];
        }

        Rebuild(keepSelection: false);
    }

    // Steps back or forward through the history, past folders that have been deleted.
    private void Step(int by)
    {
        for (int at = _historyAt + by; at >= 0 && at < _historyCount; at += by)
        {
            if (!_history[at].Gone)
            {
                _historyAt = at;
                Go(_history[at], false);
                return;
            }
        }
    }

    private bool CanStep(int by)
    {
        for (int at = _historyAt + by; at >= 0 && at < _historyCount; at += by)
        {
            if (!_history[at].Gone)
            {
                return true;
            }
        }

        return false;
    }

    // Fills the rows with the open folder's entries that match the filter, in the table's sort. With keepSelection,
    // the entries that were selected (and the one with the focus) still are, wherever they move.
    private void Rebuild(bool keepSelection)
    {
        DiskFolder folder = _shown;
        int folders = folder.Children.Count;
        int focus = -1;
        if (keepSelection)
        {
            for (int row = 0; row < _count; row++)
            {
                _marks[_rows[row]] = _table.IsSelected(row);
            }

            if ((uint)_table.FocusRow < (uint)_count)
            {
                focus = _rows[_table.FocusRow];
            }
        }

        ReadOnlySpan<char> query = _filter.Text.Trim();
        Span<char> name = stackalloc char[64];
        int count = 0;
        for (int entry = 0; entry < folders + folder.FileCount; entry++)
        {
            bool deleted = entry >= folders && folder.Deleted != null && folder.Deleted[entry - folders];
            if (deleted)
            {
                continue;
            }

            if (query.Length > 0)
            {
                ReadOnlySpan<char> entryName = EntryName(folder, entry, name);
                if (entryName.IndexOf(query, StringComparison.OrdinalIgnoreCase) < 0)
                {
                    continue;
                }
            }

            _rows[count] = entry;
            count++;
        }

        _count = count;
        Sort();
        _table.Reset(count);
        if (keepSelection)
        {
            for (int row = 0; row < count; row++)
            {
                int entry = _rows[row];
                if (_marks[entry])
                {
                    _table.Select(row);
                }

                if (entry == focus)
                {
                    _table.FocusRow = row;
                }
            }

            Array.Clear(_marks);
        }

        SelectionChanged();
    }

    // An entry's name, in a buffer: a folder's own, or a file's from its folder and number.
    private static ReadOnlySpan<char> EntryName(DiskFolder folder, int entry, Span<char> buffer)
    {
        int folders = folder.Children.Count;
        if (entry < folders)
        {
            return folder.Children[entry].Name;
        }

        int file = entry - folders;
        string extension = Extensions[Extension(folder, file)];
        buffer.TryWrite($"{folder.Prefix}-{file + 1:D5}.{extension}", out int written);
        return buffer[..written];
    }

    // Sorts the rows by the table's column, the other way if it says so, folders always first. Each row gets a key
    // that sorts the way the column does, ties broken by the entry's own order.
    private void Sort()
    {
        const int ModifiedColumn = 2;
        DiskFolder folder = _shown;
        int folders = folder.Children.Count;
        int column = _table.SortColumn;
        bool down = _table.SortDescending;
        for (int row = 0; row < _count; row++)
        {
            int entry = _rows[row];
            long key;
            if (entry < folders)
            {
                // Folders by name, or by when they changed, newest first.
                DiskFolder child = folder.Children[entry];
                key = column == ModifiedColumn
                    ? AboveEveryKey - 1 - child.MinutesAgo
                    : FolderRank(folder, entry);
            }
            else
            {
                int file = entry - folders;
                key = column switch
                {
                    1 => Bytes(folder, file),
                    ModifiedColumn => AboveEveryKey - 1 - FileMinutesAgo(folder, file),  // newest first
                    // by kind, then by number
                    3 => ((long)KindRank[Extension(folder, file)] << 20) | (uint)file,
                    _ => file,
                };
            }

            if (down)
            {
                key = AboveEveryKey - 1 - key;
            }

            // Files after folders (bit 60), then the column's key, then the entry, in the low 18 bits.
            long filesAfterFolders = entry < folders ? 0 : 1L << 60;
            _sortKeys[row] = filesAfterFolders | (key << 18) | (uint)entry;
        }

        Array.Sort(_sortKeys, _rows, 0, _count);
    }

    // A subfolder's place among its siblings by name.
    private static int FolderRank(DiskFolder folder, int entry)
    {
        int rank = 0;
        string name = folder.Children[entry].Name;
        foreach (DiskFolder sibling in folder.Children)
        {
            if (string.Compare(sibling.Name, name, StringComparison.OrdinalIgnoreCase) < 0)
            {
                rank++;
            }
        }

        return rank;
    }

    private void SelectionChanged()
    {
        _selectedBytes = 0;
        if (_table.SelectedCount == 0)
        {
            return;
        }

        int folders = _shown.Children.Count;
        for (int row = 0; row < _count; row++)
        {
            if (_table.IsSelected(row) && _rows[row] >= folders)
            {
                _selectedBytes += Bytes(_shown, _rows[row] - folders);
            }
        }
    }

    public void Render(Ui<Command> ui)
    {
        if (_filterVersion != _filter.TextVersion)
        {
            _filterVersion = _filter.TextVersion;
            Rebuild(keepSelection: true);
        }

        Theme theme = ui.Theme;
        Header(ui, "SHOWCASE", "Files",
            "A file browser over a made-up disk. Logs holds 100,000 files, and only the rows in view exist. Click a " +
            "column to sort, Ctrl and Shift to select more than one, Enter or a double click to open a folder. " +
            "Right-click for a menu; Delete deletes. Back, forward and up work as in a browser, and so does the path.");
        float shadowAlpha = theme.IsDark ? 0.25f : 0.04f;
        using (ui.Column(
            key: 2,
            fillWidth: true,
            height: 640,
            radius: Look.CardRadius,
            fill: theme.Surface,
            border: (1, theme.Border),
            clip: true,
            shadow: new BoxShadow(0, 1, 2, new ColorF(0, 0, 0, shadowAlpha))))
        {
            Toolbar(ui, theme);
            ui.Box(key: 2, fillWidth: true, height: 1, fill: theme.Border, role: Role.Decoration);
            using (ui.Split(
                _split,
                key: 3,
                label: "Folders and files",
                fillWidth: true,
                grow: true))
            {
                using (ui.Column(key: 1, padding: 6))
                {
                    ui.TreeView(
                        _tree,
                        _treeRows,
                        _treeCount,
                        TreeChangedCommand,
                        key: 1,
                        label: "Folders");
                }

                using (ui.Column(key: 2, fill: theme.Background))
                {
                    FolderTable(ui, theme);
                    ContextMenu(ui);
                }
            }

            ui.Box(key: 4, fillWidth: true, height: 1, fill: theme.Border, role: Role.Decoration);
            StatusBar(ui, theme);
        }

        if (_confirm > 0)
        {
            Span<char> buffer = stackalloc char[48];
            ReadOnlySpan<char> title = _confirm == 1
                ? "Delete this item?"
                : Format(buffer, $"Delete {_confirm:N0} items?");
            ui.Confirm(
                title,
                "They go for good. It's a made-up disk, so nothing real is touched.",
                "Delete",
                ConfirmDeleteCommand,
                CancelDeleteCommand,
                ButtonKind.Destructive).Key(5);
        }
    }

    // The open folder's table, only the rows in view described, and a line where it has none.
    private void FolderTable(Ui<Command> ui, Theme theme)
    {
        using (Element<Command> table = ui.Table(
            _table,
            _count,
            TableChangedCommand,
            key: "fb-table",
            label: _shown.Name).OnKey(_tableKey, TableKeyCommand))
        {
            VirtualWindow rows = table.RowsOnScreen;
            for (int row = rows.First; row < rows.End; row++)
            {
                FileRow(ui, theme, row);
            }
        }

        if (_count == 0)
        {
            string empty = _filter.Text.Length > 0 ? "Nothing here matches." : "This folder is empty.";
            ui.Text(
                empty,
                key: 2,
                fillWidth: true,
                textAlign: TextAlign.Center,
                textColor: theme.MutedText,
                absolute: (0, 60));
        }
    }

    private void Toolbar(Ui<Command> ui, Theme theme)
    {
        using (ui.Row(
            key: 1,
            role: Role.ToolBar,
            label: "Navigation",
            fillWidth: true,
            padding: (10, 8),
            gap: 4,
            alignItems: Align.Center))
        {
            IconButton(ui, 1, Look.Back, "Back", theme.Text, BackCommand).Disabled(!CanStep(-1));
            IconButton(ui, 2, Look.Forward, "Forward", theme.Text, ForwardCommand)
                .Disabled(!CanStep(1));
            IconButton(ui, 3, Look.Up, "Up a folder", theme.Text, UpCommand)
                .Disabled(_shown.Parent == null);
            PathBar(ui, theme);
            using (ui.Row(
                key: 5,
                width: 220,
                height: 36,
                gap: 8,
                alignItems: Align.Center,
                padding: (10, 0),
                radius: Look.ControlRadius,
                fill: theme.Field,
                border: (1, theme.FieldBorder)).RingsFocus())
            {
                ui.Icon(Look.Search, key: 1, size: 16, textColor: theme.MutedText, role: Role.Decoration);
                ui.TextField(
                    _filter,
                    "Filter this folder",
                    key: "fb-filter",
                    label: "Filter this folder",
                    grow: true,
                    padding: (0, 6),
                    fill: ColorF.Transparent,
                    border: (0, ColorF.Transparent));
            }

            IconButton(ui, 6, Look.FolderPlus, "New folder", theme.Text, NewFolderCommand);
            IconButton(ui, 7, Look.Trash, "Delete", theme.Text, DeleteCommand)
                .Disabled(_table.SelectedCount == 0);
        }
    }

    // The path from the disk down: each folder a button that opens it.
    private void PathBar(Ui<Command> ui, Theme theme)
    {
        using (ui.Row(
            key: 4,
            role: Role.Group,
            label: "Path",
            grow: true,
            height: 36,
            gap: 2,
            padding: (6, 0),
            alignItems: Align.Center,
            radius: Look.ControlRadius,
            fill: theme.Field,
            border: (1, theme.FieldBorder),
            clip: true))
        {
            Span<DiskFolder?> path = [null, null, null, null, null, null, null, null];
            int depth = 0;
            for (DiskFolder? folder = _shown; folder != null && depth < path.Length; folder = folder.Parent)
            {
                path[depth] = folder;
                depth++;
            }

            // Level 0 is the open folder, the last on the line; each level is a name and a chevron after it.
            for (int level = depth - 1; level >= 0; level--)
            {
                DiskFolder folder = path[level]!;
                bool last = level == 0;
                ColorF color = last ? theme.Text : theme.MutedText;
                ui.Text(
                    folder.Name,
                    key: 10 + (level * 2),
                    role: Role.Button,
                    label: folder.Name,
                    padding: (6, 4),
                    radius: 6,
                    fontSize: Look.Small,
                    textColor: color,
                    hoverFill: theme.Hover,
                    onClick: OpenCrumbCommand(level)).Bold(last);
                if (!last)
                {
                    ui.Icon(
                        Look.Chevron,
                        key: 11 + (level * 2),
                        role: Role.Decoration,
                        size: 12,
                        textColor: theme.MutedText);
                }
            }
        }
    }

    private void FileRow(Ui<Command> ui, Theme theme, int row)
    {
        DiskFolder folder = _shown;
        int entry = _rows[row];
        int folders = folder.Children.Count;
        using (ui.TableRow(_table, row).OnContextMenu(OpenMenuCommand(row)))
        {
            if (entry < folders)
            {
                DiskFolder child = folder.Children[entry];
                using (ui.Row(key: 1, gap: 8, alignItems: Align.Center))
                {
                    ui.Icon(Look.Folder, key: 1, size: 16, textColor: theme.AccentText, role: Role.Decoration);
                    ui.Text(child.Name, key: 2, ellipsis: true, grow: true);
                }

                ItemCount(ui, theme, child.Children.Count + child.Files);
                When(ui, theme, child.MinutesAgo);
                ui.Text("Folder", key: 4, textColor: theme.MutedText);
                return;
            }

            int file = entry - folders;
            int extension = Extension(folder, file);
            using (ui.Row(key: 1, gap: 8, alignItems: Align.Center))
            {
                ui.Icon(Look.FileIcon, key: 1, size: 16, textColor: theme.MutedText, role: Role.Decoration);
                ui.Text(
                    $"{folder.Prefix}-{file + 1:D5}.{Extensions[extension]}",
                    key: 2,
                    ellipsis: true,
                    grow: true);
            }

            SizeText(ui, Bytes(folder, file), 2);
            When(ui, theme, FileMinutesAgo(folder, file));
            ui.Text(Kinds[extension], key: 4, textColor: theme.MutedText);
        }
    }

    // A size in the units that suit it; each form is its own ui.Text, so none makes a string.
    private static Element<Command> SizeText(Ui<Command> ui, long bytes, int key)
    {
        if (bytes < 1024)
        {
            return ui.Text($"{bytes} B", key: key);
        }

        if (bytes < 1024 * 1024)
        {
            return ui.Text($"{bytes / 1024.0:0.0} KB", key: key);
        }

        if (bytes < 1024L * 1024 * 1024)
        {
            return ui.Text($"{bytes / (1024.0 * 1024):0.0} MB", key: key);
        }

        return ui.Text($"{bytes / (1024.0 * 1024 * 1024):0.0} GB", key: key);
    }

    private static void ItemCount(Ui<Command> ui, Theme theme, int items)
    {
        if (items == 1)
        {
            ui.Text("1 item", key: 2, textColor: theme.MutedText);
        }
        else
        {
            ui.Text($"{items:N0} items", key: 2, textColor: theme.MutedText);
        }
    }

    private static void When(Ui<Command> ui, Theme theme, int minutesAgo)
    {
        DateTime when = Now.AddMinutes(-minutesAgo);
        ui.Text($"{when:d MMM yyyy, HH:mm}", key: 3, textColor: theme.MutedText);
    }

    private void StatusBar(Ui<Command> ui, Theme theme)
    {
        using (ui.Row(key: 5, fillWidth: true, padding: (14, 8), gap: 16, alignItems: Align.Center))
        {
            int folders = _shown.Children.Count;
            int files = _shown.Files;
            if (_table.SelectedCount > 0)
            {
                ui.Text(
                    $"{_table.SelectedCount:N0} of {_count:N0} selected",
                    key: 1,
                    fontSize: Look.Small,
                    textColor: theme.MutedText);
                if (_selectedBytes > 0)
                {
                    SizeText(ui, _selectedBytes, 2).FontSize(Look.Small).TextColor(theme.MutedText);
                }
            }
            else if (_count < folders + files)
            {
                ui.Text(
                    $"{_count:N0} of {folders + files:N0} match",
                    key: 3,
                    fontSize: Look.Small,
                    textColor: theme.MutedText);
            }
            else
            {
                ui.Text(
                    $"{folders} folders, {files:N0} files",
                    key: 4,
                    fontSize: Look.Small,
                    textColor: theme.MutedText);
            }
        }
    }

    // The context menu, for the rows selected when it opened.
    private void ContextMenu(Ui<Command> ui)
    {
        if ((uint)_menuRow >= (uint)_count)
        {
            return;
        }

        int entry = _rows[_menuRow];
        bool folder = entry < _shown.Children.Count && _table.SelectedCount == 1;
        using (ui.Menu(
            key: 3,
            label: "Actions",
            onDismiss: CloseMenuCommand).At(ui.ContextPoint.X, ui.ContextPoint.Y))
        {
            ui.MenuItem(
                OpenRowCommand(_menuRow),
                "Open",
                default,
                Look.Open,
                key: 1,
                disabled: !folder);
            ui.MenuItem(SelectAllCommand, "Select all", new KeyChord(Keys.A, KeyModifiers.Ctrl), key: 2);
            ui.MenuSeparator(key: 3);
            ui.MenuItem(DeleteCommand, "Delete", new KeyChord(Keys.Delete), Look.Trash, key: 4);
        }
    }

    // Whether a row of the table is there and holds a subfolder.
    private bool IsFolderRow(int row)
    {
        return (uint)row < (uint)_count && _rows[row] < _shown.Children.Count;
    }

    // The table sorted, a row opened with Enter or a double click, or the selection changed.
    [Command]
    private void TableChanged()
    {
        switch (_table.Action)
        {
            case TableAction.Sort:
                Rebuild(keepSelection: true);
                break;
            case TableAction.Activate when IsFolderRow(_table.Target):
                Go(_shown.Children[_rows[_table.Target]], true);
                break;
            default:
                SelectionChanged();
                break;
        }
    }

    // Delete asks to delete what's selected; Backspace goes up a folder.
    [Command]
    private void TableKey()
    {
        if (_tableKey.Is(Keys.Delete) && _table.SelectedCount > 0)
        {
            _confirm = _table.SelectedCount;
        }
        else if (_tableKey.Is(Keys.Backspace) && _shown.Parent != null)
        {
            Go(_shown.Parent, true);
        }
        else
        {
            _tableKey.Handled = false;
        }
    }

    [Command]
    private void Back() => Step(-1);

    [Command]
    private void Forward() => Step(1);

    [Command]
    private void Up()
    {
        if (_shown.Parent != null)
        {
            Go(_shown.Parent, true);
        }
    }

    // The crumb's level is how many folders up from the open one.
    [Command]
    private void OpenCrumb(int level)
    {
        DiskFolder folder = _shown;
        for (int up = 0; up < level && folder.Parent != null; up++)
        {
            folder = folder.Parent;
        }

        if (folder != _shown)
        {
            Go(folder, true);
        }
    }

    // A right-click on a row: the menu acts on the selection, which becomes that row unless it was already in it.
    [Command]
    private void OpenMenu(int row)
    {
        if (!_table.IsSelected(row))
        {
            _table.ClearSelection();
            _table.Select(row);
            SelectionChanged();
        }

        _table.FocusRow = row;
        _menuRow = row;
    }

    [Command]
    private void CloseMenu() => _menuRow = -1;

    [Command]
    private void OpenRow(int row)
    {
        _menuRow = -1;
        if (IsFolderRow(row))
        {
            Go(_shown.Children[_rows[row]], true);
        }
    }

    [Command]
    private void SelectAll()
    {
        _menuRow = -1;
        _table.SelectAll();
        SelectionChanged();
    }

    [Command]
    private void Delete()
    {
        _menuRow = -1;
        if (_table.SelectedCount > 0)
        {
            _confirm = _table.SelectedCount;
        }
    }

    [Command]
    private void CancelDelete()
    {
        _confirm = 0;
        _app.Focus("fb-table");
    }

    [Command]
    private void ConfirmDelete()
    {
        _confirm = 0;
        DeleteSelected();
        _app.Focus("fb-table");
    }

    // A folder in the tree selected, opened or closed.
    [Command]
    private void TreeChanged()
    {
        int row = _tree.Target;
        if ((uint)row >= (uint)_treeCount)
        {
            return;
        }

        DiskFolder folder = _treeFolders[row];
        switch (_tree.Action)
        {
            case TreeAction.Select:
                Go(folder, true);
                break;
            case TreeAction.Expand or TreeAction.Collapse:
                Toggle(folder, _tree.Action == TreeAction.Expand);
                break;
            case TreeAction.Activate:
                Toggle(folder, !folder.Open);
                break;
        }
    }

    // Makes a folder in the open one, and selects it in the table, the filter cleared so it shows.
    [Command]
    private void NewFolder()
    {
        _newFolders++;
        string name = _newFolders == 1 ? "New folder" : $"New folder {_newFolders}";
        DiskFolder made = _shown.Add(name);
        Flatten();
        _tree.Selected = Array.IndexOf(_treeFolders, _shown, 0, _treeCount);
        if (_rows.Length < _shown.Children.Count + _shown.FileCount)
        {
            Go(_shown, false);
        }

        _filter.SetText("");
        _filterVersion = _filter.TextVersion;
        Rebuild(keepSelection: false);
        int row = Array.IndexOf(_rows, _shown.Children.IndexOf(made), 0, _count);
        _table.Select(row);
        _table.Anchor = row;
        _table.FocusRow = row;
        SelectionChanged();
        _app.ScrollToRow("fb-table", row);
    }

    // Deletes the selected rows: files are marked gone, folders leave their parent. The row after the last one
    // deleted takes the focus.
    private void DeleteSelected()
    {
        DiskFolder folder = _shown;
        int folders = folder.Children.Count;
        int after = -1;
        int last = -1;
        for (int row = 0; row < _count; row++)
        {
            if (_table.IsSelected(row))
            {
                last = row;
            }
        }

        if (last + 1 < _count)
        {
            after = _rows[last + 1];
        }

        for (int row = 0; row < _count; row++)
        {
            if (!_table.IsSelected(row) || _rows[row] < folders)
            {
                continue;
            }

            folder.Deleted ??= new bool[folder.FileCount];
            folder.Deleted[_rows[row] - folders] = true;
            folder.DeletedCount++;
        }

        // Folders last, highest first, so the indices of the rest hold while they go; a file's entry moves down
        // by one for each folder removed.
        int removed = 0;
        for (int entry = folders - 1; entry >= 0; entry--)
        {
            int row = Array.IndexOf(_rows, entry, 0, _count);
            if (!_table.IsSelected(row))
            {
                continue;
            }

            folder.Children.RemoveAt(entry);
            removed++;
            if (after > entry)
            {
                after--;
            }
        }

        if (removed > 0)
        {
            Flatten();
        }

        _tree.Selected = Array.IndexOf(_treeFolders, folder, 0, _treeCount);
        Rebuild(keepSelection: false);
        int next = after < 0 ? _count - 1 : Array.IndexOf(_rows, after, 0, _count);
        if (next >= 0)
        {
            _table.Select(next);
            _table.Anchor = next;
            _table.FocusRow = next;
        }

        SelectionChanged();
    }

    // Opens or closes a folder in the tree. Closing the one that holds the open folder opens it instead.
    private void Toggle(DiskFolder folder, bool open)
    {
        folder.Open = open && folder.Children.Count > 0;
        bool inside = false;
        for (DiskFolder? parent = _shown.Parent; parent != null; parent = parent.Parent)
        {
            inside |= parent == folder;
        }

        if (!folder.Open && inside)
        {
            Go(folder, true);
        }
        else
        {
            Flatten();
            _tree.Selected = Array.IndexOf(_treeFolders, _shown, 0, _treeCount);
        }
    }
}
