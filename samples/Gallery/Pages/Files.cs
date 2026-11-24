// Files: a file browser over a made-up disk. A folder tree beside a table of the open folder, in a splitter, with
// back, forward, up and a path you can click above them. The Logs folder holds 100,000 files. Each file is made from
// its number when its row scrolls into view, so opening, sorting and filtering the big folder makes no strings.

using GpuCs;
using GpuCs.Imaging;
using GpuCs.Platform;
using GpuCs.Text;
using GpuCs.UI;
using static Parts;

public sealed partial class GalleryApp
{
    // Above every sort key: a key subtracted from BrowserBig - 1 sorts the other way and stays positive.
    private const long BrowserBig = 1L << 40;
    private const int BrowserMinutesPerDay = 60 * 24;

    private static readonly string[] BrowserExtensions = ["txt", "png", "cs", "json", "log", "md"];
    private static readonly string[] BrowserKinds = ["Text", "PNG image", "C# source", "JSON", "Log", "Markdown"];
    // The kinds in name order: C#, JSON, Log, Markdown, PNG, Text.
    private static readonly int[] BrowserKindRank = [5, 4, 0, 1, 2, 3];
    private static readonly DateTime BrowserNow = new(2026, 11, 16, 9, 41, 0);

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
        public int MinutesAgo => (int)(MailHash(Seed) % (BrowserMinutesPerDay * 300));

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
                        return true;
                }
                return false;
            }
        }
    }

    private readonly DiskFolder _disk = MakeDisk();
    private readonly TreeState _browserTree = new(0);
    private readonly TableState _browserTable = new(
        new TableColumn("Name", 300, 120),
        new TableColumn("Size", 120, 60, Align: TextAlign.End),
        new TableColumn("Modified", 160, 100),
        new TableColumn("Kind", 120, 60))
    {
        SortColumn = 0,
    };
    private readonly SplitState _browserSplit = new(230, 160, 320);
    private readonly TextEditor _browserFilter = new(32) { KeepsUndo = false };
    private readonly KeyState _browserKey = new();
    private TreeRow[] _browserTreeRows = new TreeRow[32];
    private DiskFolder[] _browserTreeFolders = new DiskFolder[32];
    private int _browserTreeCount;

    // The open folder's rows, filtered and sorted: an entry is a subfolder (below its child count) or a file.
    private DiskFolder _browserShown = null!;
    private int[] _browserRows = [];
    private long[] _browserKeys = [];
    private bool[] _browserMarks = [];
    private int _browserCount;
    private int _browserFilterVersion = -1;
    private bool _browserReady;

    // Back and forward: the folders visited, and where in them we are.
    private readonly DiskFolder[] _browserHistory = new DiskFolder[64];
    private int _browserHistoryCount;
    private int _browserHistoryAt;

    private long _browserSelectedBytes;
    private int _browserMenuRow = -1;  // the context menu's row
    private int _browserConfirm;       // how many the delete dialog will delete
    private int _browserNewFolders;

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

    private void InitFiles()
    {
        _browserReady = true;
        BrowserFlatten();
        BrowserGo(_disk, true);
    }

    // A file's made-up facts, from its folder's seed and its number. The prime keeps folders' files apart.
    private static uint BrowserHash(DiskFolder folder, int file) => MailHash((folder.Seed * 1_000_003) + file);

    private static int BrowserExt(DiskFolder folder, int file) => (int)(BrowserHash(folder, file) % 6);

    // From 100 B to 10 MB, as many of each order of magnitude: 10 to the power of 2 to 7.
    private static long BrowserBytes(DiskFolder folder, int file)
    {
        double power = 2 + ((BrowserHash(folder, file) >> 8) % 5000 / 1000.0);
        return (long)Math.Pow(10, power);
    }

    // Changed some time in the last 400 days.
    private static int BrowserMinutesAgo(DiskFolder folder, int file)
    {
        return (int)((BrowserHash(folder, file) >> 4) % (BrowserMinutesPerDay * 400));
    }

    // The open folders, flattened into the tree's rows.
    private void BrowserFlatten()
    {
        _browserTreeCount = 0;
        Add(_disk);

        void Add(DiskFolder folder)
        {
            if (_browserTreeCount == _browserTreeRows.Length)
            {
                Array.Resize(ref _browserTreeRows, _browserTreeRows.Length * 2);
                Array.Resize(ref _browserTreeFolders, _browserTreeFolders.Length * 2);
            }
            bool hasChildren = folder.Children.Count > 0;
            _browserTreeRows[_browserTreeCount] =
                new TreeRow(folder.Name, folder.Depth, hasChildren, folder.Open, Look.Folder, folder.Id);
            _browserTreeFolders[_browserTreeCount] = folder;
            _browserTreeCount++;
            if (folder.Open)
            {
                foreach (DiskFolder child in folder.Children)
                    Add(child);
            }
        }
    }

    // Opens a folder: in the table, and selected in the tree with its parents open. A new visit cuts the forward
    // history, as in a browser.
    private void BrowserGo(DiskFolder folder, bool record)
    {
        for (DiskFolder? parent = folder.Parent; parent != null; parent = parent.Parent)
            parent.Open = true;
        BrowserFlatten();
        _browserTree.Selected = Array.IndexOf(_browserTreeFolders, folder, 0, _browserTreeCount);
        bool visited = _browserHistoryCount > 0 && _browserHistory[_browserHistoryAt] == folder;
        if (record && !visited)
        {
            if (_browserHistoryCount > 0)
                _browserHistoryAt++;
            if (_browserHistoryAt == _browserHistory.Length)
            {
                // Full: the oldest visit goes.
                Array.Copy(_browserHistory, 1, _browserHistory, 0, _browserHistory.Length - 1);
                _browserHistoryAt--;
            }
            _browserHistory[_browserHistoryAt] = folder;
            _browserHistoryCount = _browserHistoryAt + 1;
        }
        _browserShown = folder;
        _browserFilter.SetText("");
        _browserFilterVersion = _browserFilter.TextVersion;
        int most = folder.Children.Count + folder.FileCount;
        if (_browserRows.Length < most)
        {
            _browserRows = new int[most];
            _browserKeys = new long[most];
            _browserMarks = new bool[most];
        }
        BrowserRebuild(keepSelection: false);
    }

    // Steps back or forward through the history, past folders that have been deleted.
    private void BrowserStep(int by)
    {
        for (int at = _browserHistoryAt + by; at >= 0 && at < _browserHistoryCount; at += by)
        {
            if (!_browserHistory[at].Gone)
            {
                _browserHistoryAt = at;
                BrowserGo(_browserHistory[at], false);
                return;
            }
        }
    }

    private bool BrowserCanStep(int by)
    {
        for (int at = _browserHistoryAt + by; at >= 0 && at < _browserHistoryCount; at += by)
        {
            if (!_browserHistory[at].Gone)
                return true;
        }
        return false;
    }

    // Fills the rows with the open folder's entries that match the filter, in the table's sort. With keepSelection,
    // the entries that were selected (and the one with the focus) still are, wherever they move.
    private void BrowserRebuild(bool keepSelection)
    {
        DiskFolder folder = _browserShown;
        int folders = folder.Children.Count;
        int focus = -1;
        if (keepSelection)
        {
            for (int row = 0; row < _browserCount; row++)
                _browserMarks[_browserRows[row]] = _browserTable.IsSelected(row);
            if ((uint)_browserTable.FocusRow < (uint)_browserCount)
                focus = _browserRows[_browserTable.FocusRow];
        }
        ReadOnlySpan<char> query = _browserFilter.Text.Trim();
        Span<char> name = stackalloc char[64];
        int count = 0;
        for (int entry = 0; entry < folders + folder.FileCount; entry++)
        {
            bool deleted = entry >= folders && folder.Deleted != null && folder.Deleted[entry - folders];
            if (deleted)
                continue;
            if (query.Length > 0)
            {
                ReadOnlySpan<char> entryName = BrowserName(folder, entry, name);
                if (entryName.IndexOf(query, StringComparison.OrdinalIgnoreCase) < 0)
                    continue;
            }
            _browserRows[count] = entry;
            count++;
        }
        _browserCount = count;
        BrowserSort();
        _browserTable.Reset(count);
        if (keepSelection)
        {
            for (int row = 0; row < count; row++)
            {
                int entry = _browserRows[row];
                if (_browserMarks[entry])
                    _browserTable.Select(row);
                if (entry == focus)
                    _browserTable.FocusRow = row;
            }
            Array.Clear(_browserMarks);
        }
        BrowserSelectionChanged();
    }

    // An entry's name, in a buffer: a folder's own, or a file's from its folder and number.
    private static ReadOnlySpan<char> BrowserName(DiskFolder folder, int entry, Span<char> buffer)
    {
        int folders = folder.Children.Count;
        if (entry < folders)
            return folder.Children[entry].Name;
        int file = entry - folders;
        string extension = BrowserExtensions[BrowserExt(folder, file)];
        buffer.TryWrite($"{folder.Prefix}-{file + 1:D5}.{extension}", out int written);
        return buffer[..written];
    }

    // Sorts the rows by the table's column, the other way if it says so, folders always first. Each row gets a key
    // that sorts the way the column does, ties broken by the entry's own order.
    private void BrowserSort()
    {
        const int ModifiedColumn = 2;
        DiskFolder folder = _browserShown;
        int folders = folder.Children.Count;
        int column = _browserTable.SortColumn;
        bool down = _browserTable.SortDescending;
        for (int row = 0; row < _browserCount; row++)
        {
            int entry = _browserRows[row];
            long key;
            if (entry < folders)
            {
                // Folders by name, or by when they changed, newest first.
                DiskFolder child = folder.Children[entry];
                key = column == ModifiedColumn
                    ? BrowserBig - 1 - child.MinutesAgo
                    : BrowserFolderRank(folder, entry);
            }
            else
            {
                int file = entry - folders;
                key = column switch
                {
                    1 => BrowserBytes(folder, file),
                    ModifiedColumn => BrowserBig - 1 - BrowserMinutesAgo(folder, file),  // newest first
                    // by kind, then by number
                    3 => ((long)BrowserKindRank[BrowserExt(folder, file)] << 20) | (uint)file,
                    _ => file,
                };
            }
            if (down)
                key = BrowserBig - 1 - key;
            // Files after folders (bit 60), then the column's key, then the entry, in the low 18 bits.
            long filesAfterFolders = entry < folders ? 0 : 1L << 60;
            _browserKeys[row] = filesAfterFolders | (key << 18) | (uint)entry;
        }
        Array.Sort(_browserKeys, _browserRows, 0, _browserCount);
    }

    // A subfolder's place among its siblings by name.
    private static int BrowserFolderRank(DiskFolder folder, int entry)
    {
        int rank = 0;
        string name = folder.Children[entry].Name;
        foreach (DiskFolder sibling in folder.Children)
        {
            if (string.Compare(sibling.Name, name, StringComparison.OrdinalIgnoreCase) < 0)
                rank++;
        }
        return rank;
    }

    private void BrowserSelectionChanged()
    {
        _browserSelectedBytes = 0;
        if (_browserTable.SelectedCount == 0)
            return;
        int folders = _browserShown.Children.Count;
        for (int row = 0; row < _browserCount; row++)
        {
            if (_browserTable.IsSelected(row) && _browserRows[row] >= folders)
                _browserSelectedBytes += BrowserBytes(_browserShown, _browserRows[row] - folders);
        }
    }

    private void ShowFiles(Ui<Command> ui)
    {
        if (!_browserReady)
            InitFiles();
        if (_browserFilterVersion != _browserFilter.TextVersion)
        {
            _browserFilterVersion = _browserFilter.TextVersion;
            BrowserRebuild(keepSelection: true);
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
            BrowserToolbar(ui, theme);
            ui.Box(key: 2, fillWidth: true, height: 1, fill: theme.Border, role: Role.Decoration);
            using (ui.Split(
                _browserSplit,
                new Msg(Act.BrowserSplit),
                key: 3,
                label: "Folders and files",
                fillWidth: true,
                grow: true))
            {
                using (ui.Column(key: 1, padding: 6))
                    ui.TreeView(
                        _browserTree,
                        _browserTreeRows,
                        _browserTreeCount,
                        new Msg(Act.BrowserTree),
                        key: 1,
                        label: "Folders");
                using (ui.Column(key: 2, fill: theme.Background))
                {
                    BrowserFolderTable(ui, theme);
                    BrowserMenu(ui);
                }
            }
            ui.Box(key: 4, fillWidth: true, height: 1, fill: theme.Border, role: Role.Decoration);
            BrowserStatus(ui, theme);
        }
        if (_browserConfirm > 0)
        {
            Span<char> buffer = stackalloc char[48];
            ReadOnlySpan<char> title = _browserConfirm == 1
                ? "Delete this item?"
                : Format(buffer, $"Delete {_browserConfirm:N0} items?");
            ui.Confirm(
                title,
                "They go for good. It's a made-up disk, so nothing real is touched.",
                "Delete",
                new Msg(Act.BrowserDeleteYes),
                new Msg(Act.BrowserDeleteNo),
                ButtonKind.Destructive).Key(5);
        }
    }

    // The open folder's table, only the rows in view described, and a line where it has none.
    private void BrowserFolderTable(Ui<Command> ui, Theme theme)
    {
        var changed = new Msg(Act.BrowserTable);
        using (Element<Command> table = ui.Table(
            _browserTable,
            _browserCount,
            changed,
            key: "fb-table",
            label: _browserShown.Name).OnKey(_browserKey, new Msg(Act.BrowserKey)))
        {
            VirtualWindow rows = table.RowsOnScreen;
            for (int row = rows.First; row < rows.End; row++)
                BrowserRow(ui, theme, row);
        }
        if (_browserCount == 0)
        {
            string empty = _browserFilter.Text.Length > 0 ? "Nothing here matches." : "This folder is empty.";
            ui.Text(
                empty,
                key: 2,
                fillWidth: true,
                textAlign: TextAlign.Center,
                textColor: theme.MutedText,
                absolute: (0, 60));
        }
    }

    private void BrowserToolbar(Ui<Command> ui, Theme theme)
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
            IconButton(ui, 1, Look.Back, "Back", theme.Text, new Msg(Act.BrowserBack)).Disabled(!BrowserCanStep(-1));
            IconButton(ui, 2, Look.Forward, "Forward", theme.Text, new Msg(Act.BrowserForward))
                .Disabled(!BrowserCanStep(1));
            IconButton(ui, 3, Look.Up, "Up a folder", theme.Text, new Msg(Act.BrowserUp))
                .Disabled(_browserShown.Parent == null);
            BrowserPath(ui, theme);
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
                    _browserFilter,
                    "Filter this folder",
                    key: "fb-filter",
                    label: "Filter this folder",
                    grow: true,
                    padding: (0, 6),
                    fill: ColorF.Transparent,
                    border: (0, ColorF.Transparent),
                    onChange: new Msg(Act.BrowserFilter));
            }
            IconButton(ui, 6, Look.FolderPlus, "New folder", theme.Text, new Msg(Act.BrowserNewFolder));
            IconButton(ui, 7, Look.Trash, "Delete", theme.Text, new Msg(Act.BrowserDelete))
                .Disabled(_browserTable.SelectedCount == 0);
        }
    }

    // The path from the disk down: each folder a button that opens it.
    private void BrowserPath(Ui<Command> ui, Theme theme)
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
            for (DiskFolder? folder = _browserShown; folder != null && depth < path.Length; folder = folder.Parent)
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
                    onClick: new Msg(Act.BrowserCrumb, level)).Bold(last);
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

    private void BrowserRow(Ui<Command> ui, Theme theme, int row)
    {
        DiskFolder folder = _browserShown;
        int entry = _browserRows[row];
        int folders = folder.Children.Count;
        using (ui.TableRow(_browserTable, row).OnContextMenu(new Msg(Act.BrowserMenu, row)))
        {
            if (entry < folders)
            {
                DiskFolder child = folder.Children[entry];
                using (ui.Row(key: 1, gap: 8, alignItems: Align.Center))
                {
                    ui.Icon(Look.Folder, key: 1, size: 16, textColor: theme.AccentText, role: Role.Decoration);
                    ui.Text(child.Name, key: 2, ellipsis: true, grow: true);
                }
                BrowserCount(ui, theme, child.Children.Count + child.Files);
                BrowserWhen(ui, theme, child.MinutesAgo);
                ui.Text("Folder", key: 4, textColor: theme.MutedText);
                return;
            }
            int file = entry - folders;
            int extension = BrowserExt(folder, file);
            using (ui.Row(key: 1, gap: 8, alignItems: Align.Center))
            {
                ui.Icon(Look.FileIcon, key: 1, size: 16, textColor: theme.MutedText, role: Role.Decoration);
                ui.Text(
                    $"{folder.Prefix}-{file + 1:D5}.{BrowserExtensions[extension]}",
                    key: 2,
                    ellipsis: true,
                    grow: true);
            }
            BrowserSize(ui, BrowserBytes(folder, file), 2);
            BrowserWhen(ui, theme, BrowserMinutesAgo(folder, file));
            ui.Text(BrowserKinds[extension], key: 4, textColor: theme.MutedText);
        }
    }

    // A size in the units that suit it; each form is its own ui.Text, so none makes a string.
    private static Element<Command> BrowserSize(Ui<Command> ui, long bytes, int key)
    {
        if (bytes < 1024)
            return ui.Text($"{bytes} B", key: key);
        if (bytes < 1024 * 1024)
            return ui.Text($"{bytes / 1024.0:0.0} KB", key: key);
        if (bytes < 1024L * 1024 * 1024)
            return ui.Text($"{bytes / (1024.0 * 1024):0.0} MB", key: key);
        return ui.Text($"{bytes / (1024.0 * 1024 * 1024):0.0} GB", key: key);
    }

    private static void BrowserCount(Ui<Command> ui, Theme theme, int items)
    {
        if (items == 1)
            ui.Text("1 item", key: 2, textColor: theme.MutedText);
        else
            ui.Text($"{items:N0} items", key: 2, textColor: theme.MutedText);
    }

    private static void BrowserWhen(Ui<Command> ui, Theme theme, int minutesAgo)
    {
        DateTime when = BrowserNow.AddMinutes(-minutesAgo);
        ui.Text($"{when:d MMM yyyy, HH:mm}", key: 3, textColor: theme.MutedText);
    }

    private void BrowserStatus(Ui<Command> ui, Theme theme)
    {
        using (ui.Row(key: 5, fillWidth: true, padding: (14, 8), gap: 16, alignItems: Align.Center))
        {
            int folders = _browserShown.Children.Count;
            int files = _browserShown.Files;
            if (_browserTable.SelectedCount > 0)
            {
                ui.Text(
                    $"{_browserTable.SelectedCount:N0} of {_browserCount:N0} selected",
                    key: 1,
                    fontSize: Look.Small,
                    textColor: theme.MutedText);
                if (_browserSelectedBytes > 0)
                    BrowserSize(ui, _browserSelectedBytes, 2).FontSize(Look.Small).TextColor(theme.MutedText);
            }
            else if (_browserCount < folders + files)
            {
                ui.Text(
                    $"{_browserCount:N0} of {folders + files:N0} match",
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
    private void BrowserMenu(Ui<Command> ui)
    {
        if ((uint)_browserMenuRow >= (uint)_browserCount)
            return;
        int entry = _browserRows[_browserMenuRow];
        bool folder = entry < _browserShown.Children.Count && _browserTable.SelectedCount == 1;
        using (ui.Menu(
            key: 3,
            label: "Actions",
            onDismiss: new Msg(Act.BrowserMenuClose)).At(ui.ContextPoint.X, ui.ContextPoint.Y))
        {
            ui.MenuItem(
                new Msg(Act.BrowserOpen, _browserMenuRow),
                "Open",
                default,
                Look.Open,
                key: 1,
                disabled: !folder);
            ui.MenuItem(new Msg(Act.BrowserSelectAll), "Select all", new KeyChord(Keys.A, KeyModifiers.Ctrl), key: 2);
            ui.MenuSeparator(key: 3);
            ui.MenuItem(new Msg(Act.BrowserDelete), "Delete", new KeyChord(Keys.Delete), Look.Trash, key: 4);
        }
    }

    // Whether a row of the table is there and holds a subfolder.
    private bool BrowserIsFolderRow(int row)
    {
        return (uint)row < (uint)_browserCount && _browserRows[row] < _browserShown.Children.Count;
    }

    private void UpdateFiles(Msg msg)
    {
        switch (msg.Action)
        {
            case Act.BrowserTree:
                BrowserTreeChanged();
                break;
            case Act.BrowserTable:
                switch (_browserTable.Action)
                {
                    case TableAction.Sort:
                        BrowserRebuild(keepSelection: true);
                        break;
                    case TableAction.Activate when BrowserIsFolderRow(_browserTable.Target):
                        BrowserGo(_browserShown.Children[_browserRows[_browserTable.Target]], true);
                        break;
                    default:
                        BrowserSelectionChanged();
                        break;
                }
                break;
            case Act.BrowserKey:
                if (_browserKey.Is(Keys.Delete) && _browserTable.SelectedCount > 0)
                    _browserConfirm = _browserTable.SelectedCount;
                else if (_browserKey.Is(Keys.Backspace) && _browserShown.Parent != null)
                    BrowserGo(_browserShown.Parent, true);
                else
                    _browserKey.Handled = false;
                break;
            case Act.BrowserBack:
                BrowserStep(-1);
                break;
            case Act.BrowserForward:
                BrowserStep(1);
                break;
            case Act.BrowserUp:
                if (_browserShown.Parent != null)
                    BrowserGo(_browserShown.Parent, true);
                break;
            case Act.BrowserCrumb:
                {
                    // The crumb's level is how many folders up from the open one.
                    DiskFolder folder = _browserShown;
                    for (int level = 0; level < msg.Id && folder.Parent != null; level++)
                        folder = folder.Parent;
                    if (folder != _browserShown)
                        BrowserGo(folder, true);
                    break;
                }
            case Act.BrowserFilter:
                break; // the table filters as it renders
            case Act.BrowserNewFolder:
                BrowserMakeFolder();
                break;
            case Act.BrowserMenu:
                if (!_browserTable.IsSelected(msg.Id))
                {
                    _browserTable.ClearSelection();
                    _browserTable.Select(msg.Id);
                    BrowserSelectionChanged();
                }
                _browserTable.FocusRow = msg.Id;
                _browserMenuRow = msg.Id;
                break;
            case Act.BrowserMenuClose:
                _browserMenuRow = -1;
                break;
            case Act.BrowserOpen:
                _browserMenuRow = -1;
                if (BrowserIsFolderRow(msg.Id))
                    BrowserGo(_browserShown.Children[_browserRows[msg.Id]], true);
                break;
            case Act.BrowserSelectAll:
                _browserMenuRow = -1;
                _browserTable.SelectAll();
                BrowserSelectionChanged();
                break;
            case Act.BrowserDelete:
                _browserMenuRow = -1;
                if (_browserTable.SelectedCount > 0)
                    _browserConfirm = _browserTable.SelectedCount;
                break;
            case Act.BrowserDeleteNo:
                _browserConfirm = 0;
                Focus("fb-table");
                break;
            case Act.BrowserDeleteYes:
                _browserConfirm = 0;
                BrowserDeleteSelected();
                Focus("fb-table");
                break;
        }
    }

    // A folder in the tree selected, opened or closed.
    private void BrowserTreeChanged()
    {
        int row = _browserTree.Target;
        if ((uint)row >= (uint)_browserTreeCount)
            return;
        DiskFolder folder = _browserTreeFolders[row];
        switch (_browserTree.Action)
        {
            case TreeAction.Select:
                BrowserGo(folder, true);
                break;
            case TreeAction.Expand or TreeAction.Collapse:
                BrowserToggle(folder, _browserTree.Action == TreeAction.Expand);
                break;
            case TreeAction.Activate:
                BrowserToggle(folder, !folder.Open);
                break;
        }
    }

    // Makes a folder in the open one, and selects it in the table, the filter cleared so it shows.
    private void BrowserMakeFolder()
    {
        _browserNewFolders++;
        string name = _browserNewFolders == 1 ? "New folder" : $"New folder {_browserNewFolders}";
        DiskFolder made = _browserShown.Add(name);
        BrowserFlatten();
        _browserTree.Selected = Array.IndexOf(_browserTreeFolders, _browserShown, 0, _browserTreeCount);
        if (_browserRows.Length < _browserShown.Children.Count + _browserShown.FileCount)
            BrowserGo(_browserShown, false);
        _browserFilter.SetText("");
        _browserFilterVersion = _browserFilter.TextVersion;
        BrowserRebuild(keepSelection: false);
        int row = Array.IndexOf(_browserRows, _browserShown.Children.IndexOf(made), 0, _browserCount);
        _browserTable.Select(row);
        _browserTable.Anchor = row;
        _browserTable.FocusRow = row;
        BrowserSelectionChanged();
        ScrollToRow("fb-table", row);
    }

    // Deletes the selected rows: files are marked gone, folders leave their parent. The row after the last one
    // deleted takes the focus.
    private void BrowserDeleteSelected()
    {
        DiskFolder folder = _browserShown;
        int folders = folder.Children.Count;
        int after = -1;
        int last = -1;
        for (int row = 0; row < _browserCount; row++)
        {
            if (_browserTable.IsSelected(row))
                last = row;
        }
        if (last + 1 < _browserCount)
            after = _browserRows[last + 1];
        for (int row = 0; row < _browserCount; row++)
        {
            if (!_browserTable.IsSelected(row) || _browserRows[row] < folders)
                continue;
            folder.Deleted ??= new bool[folder.FileCount];
            folder.Deleted[_browserRows[row] - folders] = true;
            folder.DeletedCount++;
        }
        // Folders last, highest first, so the indices of the rest hold while they go; a file's entry moves down
        // by one for each folder removed.
        int removed = 0;
        for (int entry = folders - 1; entry >= 0; entry--)
        {
            int row = Array.IndexOf(_browserRows, entry, 0, _browserCount);
            if (!_browserTable.IsSelected(row))
                continue;
            folder.Children.RemoveAt(entry);
            removed++;
            if (after > entry)
                after--;
        }
        if (removed > 0)
            BrowserFlatten();
        _browserTree.Selected = Array.IndexOf(_browserTreeFolders, folder, 0, _browserTreeCount);
        BrowserRebuild(keepSelection: false);
        int next = after < 0 ? _browserCount - 1 : Array.IndexOf(_browserRows, after, 0, _browserCount);
        if (next >= 0)
        {
            _browserTable.Select(next);
            _browserTable.Anchor = next;
            _browserTable.FocusRow = next;
        }
        BrowserSelectionChanged();
    }

    // Opens or closes a folder in the tree. Closing the one that holds the open folder opens it instead.
    private void BrowserToggle(DiskFolder folder, bool open)
    {
        folder.Open = open && folder.Children.Count > 0;
        bool inside = false;
        for (DiskFolder? parent = _browserShown.Parent; parent != null; parent = parent.Parent)
            inside |= parent == folder;
        if (!folder.Open && inside)
        {
            BrowserGo(folder, true);
        }
        else
        {
            BrowserFlatten();
            _browserTree.Selected = Array.IndexOf(_browserTreeFolders, _browserShown, 0, _browserTreeCount);
        }
    }
}
