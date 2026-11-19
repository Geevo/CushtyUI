// Files: a file browser over a made-up disk. A folder tree beside a table of the open folder, in a splitter, with
// back, forward, up and a path you can click above them. The Logs folder holds 100,000 files. Each file is made from
// its number when its row scrolls into view, so opening, sorting and filtering the big folder makes no strings.

using GpuCs;
using GpuCs.Imaging;
using GpuCs.Platform;
using GpuCs.Text;
using GpuCs.UI;

public sealed partial class GalleryApp
{
    // Above every sort key: a key subtracted from FbBig - 1 sorts the other way and stays positive.
    private const long FbBig = 1L << 40;
    private const int FbMinutesPerDay = 60 * 24;

    private static readonly string[] FbExtensions = ["txt", "png", "cs", "json", "log", "md"];
    private static readonly string[] FbKinds = ["Text", "PNG image", "C# source", "JSON", "Log", "Markdown"];
    // The kinds in name order: C#, JSON, Log, Markdown, PNG, Text.
    private static readonly int[] FbKindRank = [5, 4, 0, 1, 2, 3];
    private static readonly DateTime FbNow = new(2026, 11, 16, 9, 41, 0);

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
        public int MinutesAgo => (int)(MailHash(Seed) % (FbMinutesPerDay * 300));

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
    private readonly TreeState _fbTree = new(0);
    private readonly TableState _fbTable = new(
        new TableColumn("Name", 300, 120),
        new TableColumn("Size", 120, 60, Align: TextAlign.End),
        new TableColumn("Modified", 160, 100),
        new TableColumn("Kind", 120, 60))
    {
        SortColumn = 0,
    };
    private readonly SplitState _fbSplit = new(230, 160, 320);
    private readonly TextEditor _fbFilter = new(32) { KeepsUndo = false };
    private readonly KeyState _fbKey = new();
    private TreeRow[] _fbTreeRows = new TreeRow[32];
    private DiskFolder[] _fbTreeFolders = new DiskFolder[32];
    private int _fbTreeCount;

    // The open folder's rows, filtered and sorted: an entry is a subfolder (below its child count) or a file.
    private DiskFolder _fbShown = null!;
    private int[] _fbRows = [];
    private long[] _fbKeys = [];
    private bool[] _fbMarks = [];
    private int _fbCount;
    private int _fbFilterVersion = -1;
    private bool _fbReady;

    // Back and forward: the folders visited, and where in them we are.
    private readonly DiskFolder[] _fbHistory = new DiskFolder[64];
    private int _fbHistoryCount;
    private int _fbHistoryAt;

    private long _fbSelectedBytes;
    private int _fbMenuRow = -1;  // the context menu's row
    private int _fbConfirm;       // how many the delete dialog will delete
    private int _fbNewFolders;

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
        _fbReady = true;
        FbFlatten();
        FbGo(_disk, true);
    }

    // A file's made-up facts, from its folder's seed and its number. The prime keeps folders' files apart.
    private static uint FbHash(DiskFolder folder, int file) => MailHash((folder.Seed * 1_000_003) + file);

    private static int FbExt(DiskFolder folder, int file) => (int)(FbHash(folder, file) % 6);

    // From 100 B to 10 MB, as many of each order of magnitude: 10 to the power of 2 to 7.
    private static long FbBytes(DiskFolder folder, int file)
    {
        double power = 2 + ((FbHash(folder, file) >> 8) % 5000 / 1000.0);
        return (long)Math.Pow(10, power);
    }

    // Changed some time in the last 400 days.
    private static int FbMinutesAgo(DiskFolder folder, int file)
    {
        return (int)((FbHash(folder, file) >> 4) % (FbMinutesPerDay * 400));
    }

    // The open folders, flattened into the tree's rows.
    private void FbFlatten()
    {
        _fbTreeCount = 0;
        Add(_disk);

        void Add(DiskFolder folder)
        {
            if (_fbTreeCount == _fbTreeRows.Length)
            {
                Array.Resize(ref _fbTreeRows, _fbTreeRows.Length * 2);
                Array.Resize(ref _fbTreeFolders, _fbTreeFolders.Length * 2);
            }
            bool hasChildren = folder.Children.Count > 0;
            _fbTreeRows[_fbTreeCount] =
                new TreeRow(folder.Name, folder.Depth, hasChildren, folder.Open, Look.Folder, folder.Id);
            _fbTreeFolders[_fbTreeCount] = folder;
            _fbTreeCount++;
            if (folder.Open)
            {
                foreach (DiskFolder child in folder.Children)
                    Add(child);
            }
        }
    }

    // Opens a folder: in the table, and selected in the tree with its parents open. A new visit cuts the forward
    // history, as in a browser.
    private void FbGo(DiskFolder folder, bool record)
    {
        for (DiskFolder? parent = folder.Parent; parent != null; parent = parent.Parent)
            parent.Open = true;
        FbFlatten();
        _fbTree.Selected = Array.IndexOf(_fbTreeFolders, folder, 0, _fbTreeCount);
        bool visited = _fbHistoryCount > 0 && _fbHistory[_fbHistoryAt] == folder;
        if (record && !visited)
        {
            if (_fbHistoryCount > 0)
                _fbHistoryAt++;
            if (_fbHistoryAt == _fbHistory.Length)
            {
                // Full: the oldest visit goes.
                Array.Copy(_fbHistory, 1, _fbHistory, 0, _fbHistory.Length - 1);
                _fbHistoryAt--;
            }
            _fbHistory[_fbHistoryAt] = folder;
            _fbHistoryCount = _fbHistoryAt + 1;
        }
        _fbShown = folder;
        _fbFilter.SetText("");
        _fbFilterVersion = _fbFilter.TextVersion;
        int most = folder.Children.Count + folder.FileCount;
        if (_fbRows.Length < most)
        {
            _fbRows = new int[most];
            _fbKeys = new long[most];
            _fbMarks = new bool[most];
        }
        FbRebuild(keepSelection: false);
    }

    // Steps back or forward through the history, past folders that have been deleted.
    private void FbStep(int by)
    {
        for (int at = _fbHistoryAt + by; at >= 0 && at < _fbHistoryCount; at += by)
        {
            if (!_fbHistory[at].Gone)
            {
                _fbHistoryAt = at;
                FbGo(_fbHistory[at], false);
                return;
            }
        }
    }

    private bool FbCanStep(int by)
    {
        for (int at = _fbHistoryAt + by; at >= 0 && at < _fbHistoryCount; at += by)
        {
            if (!_fbHistory[at].Gone)
                return true;
        }
        return false;
    }

    // Fills the rows with the open folder's entries that match the filter, in the table's sort. With keepSelection,
    // the entries that were selected (and the one with the focus) still are, wherever they move.
    private void FbRebuild(bool keepSelection)
    {
        DiskFolder folder = _fbShown;
        int folders = folder.Children.Count;
        int focus = -1;
        if (keepSelection)
        {
            for (int row = 0; row < _fbCount; row++)
                _fbMarks[_fbRows[row]] = _fbTable.IsSelected(row);
            if ((uint)_fbTable.FocusRow < (uint)_fbCount)
                focus = _fbRows[_fbTable.FocusRow];
        }
        ReadOnlySpan<char> query = _fbFilter.Text.Trim();
        Span<char> name = stackalloc char[64];
        int count = 0;
        for (int entry = 0; entry < folders + folder.FileCount; entry++)
        {
            bool deleted = entry >= folders && folder.Deleted != null && folder.Deleted[entry - folders];
            if (deleted)
                continue;
            if (query.Length > 0)
            {
                ReadOnlySpan<char> entryName = FbName(folder, entry, name);
                if (entryName.IndexOf(query, StringComparison.OrdinalIgnoreCase) < 0)
                    continue;
            }
            _fbRows[count] = entry;
            count++;
        }
        _fbCount = count;
        FbSort();
        _fbTable.Reset(count);
        if (keepSelection)
        {
            for (int row = 0; row < count; row++)
            {
                int entry = _fbRows[row];
                if (_fbMarks[entry])
                    _fbTable.Select(row);
                if (entry == focus)
                    _fbTable.FocusRow = row;
            }
            Array.Clear(_fbMarks);
        }
        FbSelectionChanged();
    }

    // An entry's name, in a buffer: a folder's own, or a file's from its folder and number.
    private static ReadOnlySpan<char> FbName(DiskFolder folder, int entry, Span<char> buffer)
    {
        int folders = folder.Children.Count;
        if (entry < folders)
            return folder.Children[entry].Name;
        int file = entry - folders;
        buffer.TryWrite($"{folder.Prefix}-{file + 1:D5}.{FbExtensions[FbExt(folder, file)]}", out int written);
        return buffer[..written];
    }

    // Sorts the rows by the table's column, the other way if it says so, folders always first. Each row gets a key
    // that sorts the way the column does, ties broken by the entry's own order.
    private void FbSort()
    {
        const int ModifiedColumn = 2;
        DiskFolder folder = _fbShown;
        int folders = folder.Children.Count;
        int column = _fbTable.SortColumn;
        bool down = _fbTable.SortDescending;
        for (int row = 0; row < _fbCount; row++)
        {
            int entry = _fbRows[row];
            long key;
            if (entry < folders)
            {
                // Folders by name, or by when they changed, newest first.
                DiskFolder child = folder.Children[entry];
                key = column == ModifiedColumn
                    ? FbBig - 1 - child.MinutesAgo
                    : FbFolderRank(folder, entry);
            }
            else
            {
                int file = entry - folders;
                key = column switch
                {
                    1 => FbBytes(folder, file),
                    ModifiedColumn => FbBig - 1 - FbMinutesAgo(folder, file),  // newest first
                    3 => ((long)FbKindRank[FbExt(folder, file)] << 20) | (uint)file,  // by kind, then by number
                    _ => file,
                };
            }
            if (down)
                key = FbBig - 1 - key;
            // Files after folders (bit 60), then the column's key, then the entry, in the low 18 bits.
            long filesAfterFolders = entry < folders ? 0 : 1L << 60;
            _fbKeys[row] = filesAfterFolders | (key << 18) | (uint)entry;
        }
        Array.Sort(_fbKeys, _fbRows, 0, _fbCount);
    }

    // A subfolder's place among its siblings by name.
    private static int FbFolderRank(DiskFolder folder, int entry)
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

    private void FbSelectionChanged()
    {
        _fbSelectedBytes = 0;
        if (_fbTable.SelectedCount == 0)
            return;
        int folders = _fbShown.Children.Count;
        for (int row = 0; row < _fbCount; row++)
        {
            if (_fbTable.IsSelected(row) && _fbRows[row] >= folders)
                _fbSelectedBytes += FbBytes(_fbShown, _fbRows[row] - folders);
        }
    }

    private void FilesPage(Ui<Msg> ui)
    {
        if (!_fbReady)
            InitFiles();
        if (_fbFilterVersion != _fbFilter.TextVersion)
        {
            _fbFilterVersion = _fbFilter.TextVersion;
            FbRebuild(keepSelection: true);
        }
        Theme t = ui.Theme;
        Header(ui, "SHOWCASE", "Files",
            "A file browser over a made-up disk. Logs holds 100,000 files, and only the rows in view exist. Click a " +
            "column to sort, Ctrl and Shift to select more than one, Enter or a double click to open a folder. " +
            "Right-click for a menu; Delete deletes. Back, forward and up work as in a browser, and so does the path.");
        float shadowAlpha = t.IsDark ? 0.25f : 0.04f;
        using (ui.Column().Key(2)
            .FillWidth().Height(640)
            .Radius(Look.CardRadius).Fill(t.Surface).Border(1, t.Border).Clip()
            .Shadow(0, 1, 2, new ColorF(0, 0, 0, shadowAlpha))
            .Begin())
        {
            FbToolbar(ui, t);
            ui.Box().Key(2).FillWidth().Height(1).Fill(t.Border).Role(Role.Decoration);
            using (ui.Split(_fbSplit, new Msg(Act.FbSplit)).Key(3).Label("Folders and files")
                .FillWidth().Grow()
                .Begin())
            {
                using (ui.Column().Key(1).Padding(6).Begin())
                    ui.TreeView(_fbTree, _fbTreeRows, _fbTreeCount, new Msg(Act.FbTree)).Key(1).Label("Folders");
                using (ui.Column().Key(2).Fill(t.Background).Begin())
                {
                    FbFolderTable(ui, t);
                    FbMenu(ui);
                }
            }
            ui.Box().Key(4).FillWidth().Height(1).Fill(t.Border).Role(Role.Decoration);
            FbStatus(ui, t);
        }
        if (_fbConfirm > 0)
        {
            Span<char> buffer = stackalloc char[48];
            ReadOnlySpan<char> title = _fbConfirm == 1
                ? "Delete this item?"
                : Format(buffer, $"Delete {_fbConfirm:N0} items?");
            ui.Confirm(
                title,
                "They go for good. It's a made-up disk, so nothing real is touched.",
                "Delete",
                new Msg(Act.FbDeleteYes),
                new Msg(Act.FbDeleteNo),
                ButtonKind.Destructive).Key(5);
        }
    }

    // The open folder's table, only the rows in view described, and a line where it has none.
    private void FbFolderTable(Ui<Msg> ui, Theme t)
    {
        using (ChildScope<Msg> rows = ui.Table(_fbTable, _fbCount, new Msg(Act.FbTable)).Key("fb-table")
            .Label(_fbShown.Name)
            .OnKey(_fbKey, new Msg(Act.FbKey))
            .Begin())
        {
            for (int row = rows.First; row < rows.End; row++)
                FbRow(ui, t, row);
        }
        if (_fbCount == 0)
        {
            string empty = _fbFilter.Text.Length > 0 ? "Nothing here matches." : "This folder is empty.";
            ui.Text(empty).Key(2)
                .Absolute(0, 60).FillWidth()
                .TextAlign(TextAlign.Center).TextColor(t.MutedText);
        }
    }

    private void FbToolbar(Ui<Msg> ui, Theme t)
    {
        using (ui.Row().Key(1).Role(Role.ToolBar).Label("Navigation")
            .FillWidth().Padding(10, 8).Gap(4).AlignItems(Align.Center)
            .Begin())
        {
            IconButton(ui, 1, Look.Back, "Back", t.Text, new Msg(Act.FbBack)).Disabled(!FbCanStep(-1));
            IconButton(ui, 2, Look.Forward, "Forward", t.Text, new Msg(Act.FbForward)).Disabled(!FbCanStep(1));
            IconButton(ui, 3, Look.Up, "Up a folder", t.Text, new Msg(Act.FbUp)).Disabled(_fbShown.Parent == null);
            FbPath(ui, t);
            using (ui.Row().Key(5)
                .Width(220).Height(36).Gap(8).AlignItems(Align.Center).Padding(10, 0)
                .Radius(Look.ControlRadius).Fill(t.Field).Border(1, t.FieldBorder).RingsFocus()
                .Begin())
            {
                ui.Icon(Look.Search).Key(1).Size(16, 16).TextColor(t.MutedText).Role(Role.Decoration);
                ui.TextField(_fbFilter, "Filter this folder").Key("fb-filter").Label("Filter this folder")
                    .Grow().Padding(0, 6)
                    .Fill(ColorF.Transparent).Border(0, ColorF.Transparent)
                    .OnChange(new Msg(Act.FbFilter));
            }
            IconButton(ui, 6, Look.FolderPlus, "New folder", t.Text, new Msg(Act.FbNewFolder));
            IconButton(ui, 7, Look.Trash, "Delete", t.Text, new Msg(Act.FbDelete))
                .Disabled(_fbTable.SelectedCount == 0);
        }
    }

    // The path from the disk down: each folder a button that opens it.
    private void FbPath(Ui<Msg> ui, Theme t)
    {
        using (ui.Row().Key(4).Role(Role.Group).Label("Path")
            .Grow().Height(36).Gap(2).Padding(6, 0).AlignItems(Align.Center)
            .Radius(Look.ControlRadius).Fill(t.Field).Border(1, t.FieldBorder).Clip()
            .Begin())
        {
            Span<DiskFolder?> path = [null, null, null, null, null, null, null, null];
            int depth = 0;
            for (DiskFolder? folder = _fbShown; folder != null && depth < path.Length; folder = folder.Parent)
            {
                path[depth] = folder;
                depth++;
            }
            // Level 0 is the open folder, the last on the line; each level is a name and a chevron after it.
            for (int level = depth - 1; level >= 0; level--)
            {
                DiskFolder folder = path[level]!;
                bool last = level == 0;
                ColorF color = last ? t.Text : t.MutedText;
                ui.Text(folder.Name).Key(10 + (level * 2)).Role(Role.Button).Label(folder.Name)
                    .Padding(6, 4)
                    .Radius(6).FontSize(Look.Small).Bold(last).TextColor(color).HoverFill(t.Hover)
                    .OnClick(new Msg(Act.FbCrumb, level));
                if (!last)
                {
                    ui.Icon(Look.Chevron).Key(11 + (level * 2)).Role(Role.Decoration)
                        .Size(12, 12)
                        .TextColor(t.MutedText);
                }
            }
        }
    }

    private void FbRow(Ui<Msg> ui, Theme t, int row)
    {
        DiskFolder folder = _fbShown;
        int entry = _fbRows[row];
        int folders = folder.Children.Count;
        using (ui.TableRow(_fbTable, row).OnContextMenu(new Msg(Act.FbMenu, row)).Begin())
        {
            if (entry < folders)
            {
                DiskFolder child = folder.Children[entry];
                using (ui.Row().Key(1).Gap(8).AlignItems(Align.Center).Begin())
                {
                    ui.Icon(Look.Folder).Key(1).Size(16, 16).TextColor(t.AccentText).Role(Role.Decoration);
                    ui.Text(child.Name).Key(2).Ellipsis().Grow();
                }
                FbCount(ui, t, child.Children.Count + child.Files);
                FbWhen(ui, t, child.MinutesAgo);
                ui.Text("Folder").Key(4).TextColor(t.MutedText);
                return;
            }
            int file = entry - folders;
            int extension = FbExt(folder, file);
            using (ui.Row().Key(1).Gap(8).AlignItems(Align.Center).Begin())
            {
                ui.Icon(Look.FileIcon).Key(1).Size(16, 16).TextColor(t.MutedText).Role(Role.Decoration);
                ui.Text($"{folder.Prefix}-{file + 1:D5}.{FbExtensions[extension]}").Key(2).Ellipsis().Grow();
            }
            FbSize(ui, FbBytes(folder, file), 2);
            FbWhen(ui, t, FbMinutesAgo(folder, file));
            ui.Text(FbKinds[extension]).Key(4).TextColor(t.MutedText);
        }
    }

    // A size in the units that suit it; each form is its own ui.Text, so none makes a string.
    private static Element<Msg> FbSize(Ui<Msg> ui, long bytes, int key)
    {
        if (bytes < 1024)
            return ui.Text($"{bytes} B").Key(key);
        if (bytes < 1024 * 1024)
            return ui.Text($"{bytes / 1024.0:0.0} KB").Key(key);
        if (bytes < 1024L * 1024 * 1024)
            return ui.Text($"{bytes / (1024.0 * 1024):0.0} MB").Key(key);
        return ui.Text($"{bytes / (1024.0 * 1024 * 1024):0.0} GB").Key(key);
    }

    private static void FbCount(Ui<Msg> ui, Theme t, int items)
    {
        if (items == 1)
            ui.Text("1 item").Key(2).TextColor(t.MutedText);
        else
            ui.Text($"{items:N0} items").Key(2).TextColor(t.MutedText);
    }

    private static void FbWhen(Ui<Msg> ui, Theme t, int minutesAgo)
    {
        DateTime when = FbNow.AddMinutes(-minutesAgo);
        ui.Text($"{when:d MMM yyyy, HH:mm}").Key(3).TextColor(t.MutedText);
    }

    private void FbStatus(Ui<Msg> ui, Theme t)
    {
        using (ui.Row().Key(5).FillWidth().Padding(14, 8).Gap(16).AlignItems(Align.Center).Begin())
        {
            int folders = _fbShown.Children.Count;
            int files = _fbShown.Files;
            if (_fbTable.SelectedCount > 0)
            {
                ui.Text($"{_fbTable.SelectedCount:N0} of {_fbCount:N0} selected").Key(1)
                    .FontSize(Look.Small).TextColor(t.MutedText);
                if (_fbSelectedBytes > 0)
                    FbSize(ui, _fbSelectedBytes, 2).FontSize(Look.Small).TextColor(t.MutedText);
            }
            else if (_fbCount < folders + files)
            {
                ui.Text($"{_fbCount:N0} of {folders + files:N0} match").Key(3)
                    .FontSize(Look.Small).TextColor(t.MutedText);
            }
            else
            {
                ui.Text($"{folders} folders, {files:N0} files").Key(4).FontSize(Look.Small).TextColor(t.MutedText);
            }
        }
    }

    // The context menu, for the rows selected when it opened.
    private void FbMenu(Ui<Msg> ui)
    {
        if ((uint)_fbMenuRow >= (uint)_fbCount)
            return;
        int entry = _fbRows[_fbMenuRow];
        bool folder = entry < _fbShown.Children.Count && _fbTable.SelectedCount == 1;
        using (ui.Menu().Key(3).Label("Actions")
            .At(ui.ContextPoint.X, ui.ContextPoint.Y)
            .OnDismiss(new Msg(Act.FbMenuClose))
            .Begin())
        {
            ui.MenuItem(new Msg(Act.FbOpen, _fbMenuRow), "Open", default, Look.Open).Key(1).Disabled(!folder);
            ui.MenuItem(new Msg(Act.FbSelectAll), "Select all", new KeyChord(Keys.A, KeyModifiers.Ctrl)).Key(2);
            ui.MenuSeparator().Key(3);
            ui.MenuItem(new Msg(Act.FbDelete), "Delete", new KeyChord(Keys.Delete), Look.Trash).Key(4);
        }
    }

    // Whether a row of the table is there and holds a subfolder.
    private bool FbIsFolderRow(int row)
    {
        return (uint)row < (uint)_fbCount && _fbRows[row] < _fbShown.Children.Count;
    }

    private void UpdateFiles(Msg msg)
    {
        switch (msg.Action)
        {
            case Act.FbTree:
                FbTreeChanged();
                break;
            case Act.FbTable:
                switch (_fbTable.Action)
                {
                    case TableAction.Sort:
                        FbRebuild(keepSelection: true);
                        break;
                    case TableAction.Activate when FbIsFolderRow(_fbTable.Target):
                        FbGo(_fbShown.Children[_fbRows[_fbTable.Target]], true);
                        break;
                    default:
                        FbSelectionChanged();
                        break;
                }
                break;
            case Act.FbKey:
                if (_fbKey.Is(Keys.Delete) && _fbTable.SelectedCount > 0)
                    _fbConfirm = _fbTable.SelectedCount;
                else if (_fbKey.Is(Keys.Backspace) && _fbShown.Parent != null)
                    FbGo(_fbShown.Parent, true);
                else
                    _fbKey.Handled = false;
                break;
            case Act.FbBack:
                FbStep(-1);
                break;
            case Act.FbForward:
                FbStep(1);
                break;
            case Act.FbUp:
                if (_fbShown.Parent != null)
                    FbGo(_fbShown.Parent, true);
                break;
            case Act.FbCrumb:
                {
                    // The crumb's level is how many folders up from the open one.
                    DiskFolder folder = _fbShown;
                    for (int level = 0; level < msg.Id && folder.Parent != null; level++)
                        folder = folder.Parent;
                    if (folder != _fbShown)
                        FbGo(folder, true);
                    break;
                }
            case Act.FbFilter:
                break; // the table filters as it renders
            case Act.FbNewFolder:
                FbMakeFolder();
                break;
            case Act.FbMenu:
                if (!_fbTable.IsSelected(msg.Id))
                {
                    _fbTable.ClearSelection();
                    _fbTable.Select(msg.Id);
                    FbSelectionChanged();
                }
                _fbTable.FocusRow = msg.Id;
                _fbMenuRow = msg.Id;
                break;
            case Act.FbMenuClose:
                _fbMenuRow = -1;
                break;
            case Act.FbOpen:
                _fbMenuRow = -1;
                if (FbIsFolderRow(msg.Id))
                    FbGo(_fbShown.Children[_fbRows[msg.Id]], true);
                break;
            case Act.FbSelectAll:
                _fbMenuRow = -1;
                _fbTable.SelectAll();
                FbSelectionChanged();
                break;
            case Act.FbDelete:
                _fbMenuRow = -1;
                if (_fbTable.SelectedCount > 0)
                    _fbConfirm = _fbTable.SelectedCount;
                break;
            case Act.FbDeleteNo:
                _fbConfirm = 0;
                Focus("fb-table");
                break;
            case Act.FbDeleteYes:
                _fbConfirm = 0;
                FbDeleteSelected();
                Focus("fb-table");
                break;
        }
    }

    // A folder in the tree selected, opened or closed.
    private void FbTreeChanged()
    {
        int row = _fbTree.Target;
        if ((uint)row >= (uint)_fbTreeCount)
            return;
        DiskFolder folder = _fbTreeFolders[row];
        switch (_fbTree.Action)
        {
            case TreeAction.Select:
                FbGo(folder, true);
                break;
            case TreeAction.Expand or TreeAction.Collapse:
                FbToggle(folder, _fbTree.Action == TreeAction.Expand);
                break;
            case TreeAction.Activate:
                FbToggle(folder, !folder.Open);
                break;
        }
    }

    // Makes a folder in the open one, and selects it in the table, the filter cleared so it shows.
    private void FbMakeFolder()
    {
        _fbNewFolders++;
        string name = _fbNewFolders == 1 ? "New folder" : $"New folder {_fbNewFolders}";
        DiskFolder made = _fbShown.Add(name);
        FbFlatten();
        _fbTree.Selected = Array.IndexOf(_fbTreeFolders, _fbShown, 0, _fbTreeCount);
        if (_fbRows.Length < _fbShown.Children.Count + _fbShown.FileCount)
            FbGo(_fbShown, false);
        _fbFilter.SetText("");
        _fbFilterVersion = _fbFilter.TextVersion;
        FbRebuild(keepSelection: false);
        int row = Array.IndexOf(_fbRows, _fbShown.Children.IndexOf(made), 0, _fbCount);
        _fbTable.Select(row);
        _fbTable.Anchor = row;
        _fbTable.FocusRow = row;
        FbSelectionChanged();
        ScrollToRow("fb-table", row);
    }

    // Deletes the selected rows: files are marked gone, folders leave their parent. The row after the last one
    // deleted takes the focus.
    private void FbDeleteSelected()
    {
        DiskFolder folder = _fbShown;
        int folders = folder.Children.Count;
        int after = -1;
        int last = -1;
        for (int row = 0; row < _fbCount; row++)
        {
            if (_fbTable.IsSelected(row))
                last = row;
        }
        if (last + 1 < _fbCount)
            after = _fbRows[last + 1];
        for (int row = 0; row < _fbCount; row++)
        {
            if (!_fbTable.IsSelected(row) || _fbRows[row] < folders)
                continue;
            folder.Deleted ??= new bool[folder.FileCount];
            folder.Deleted[_fbRows[row] - folders] = true;
            folder.DeletedCount++;
        }
        // Folders last, highest first, so the indices of the rest hold while they go; a file's entry moves down
        // by one for each folder removed.
        int removed = 0;
        for (int entry = folders - 1; entry >= 0; entry--)
        {
            int row = Array.IndexOf(_fbRows, entry, 0, _fbCount);
            if (!_fbTable.IsSelected(row))
                continue;
            folder.Children.RemoveAt(entry);
            removed++;
            if (after > entry)
                after--;
        }
        if (removed > 0)
            FbFlatten();
        _fbTree.Selected = Array.IndexOf(_fbTreeFolders, folder, 0, _fbTreeCount);
        FbRebuild(keepSelection: false);
        int next = after < 0 ? _fbCount - 1 : Array.IndexOf(_fbRows, after, 0, _fbCount);
        if (next >= 0)
        {
            _fbTable.Select(next);
            _fbTable.Anchor = next;
            _fbTable.FocusRow = next;
        }
        FbSelectionChanged();
    }

    // Opens or closes a folder in the tree. Closing the one that holds the open folder opens it instead.
    private void FbToggle(DiskFolder folder, bool open)
    {
        folder.Open = open && folder.Children.Count > 0;
        bool inside = false;
        for (DiskFolder? parent = _fbShown.Parent; parent != null; parent = parent.Parent)
            inside |= parent == folder;
        if (!folder.Open && inside)
        {
            FbGo(folder, true);
        }
        else
        {
            FbFlatten();
            _fbTree.Selected = Array.IndexOf(_fbTreeFolders, _fbShown, 0, _fbTreeCount);
        }
    }
}
