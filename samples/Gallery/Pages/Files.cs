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
    private const long FbBig = 1L << 40;

    private static readonly string[] FbExtensions = ["txt", "png", "cs", "json", "log", "md"];
    private static readonly string[] FbKinds = ["Text", "PNG image", "C# source", "JSON", "Log", "Markdown"];
    private static readonly int[] FbKindRank = [5, 4, 0, 1, 2, 3]; // the kinds in name order: C#, JSON, Log, Markdown, PNG, Text
    private static readonly DateTime FbNow = new(2026, 11, 16, 9, 41, 0);

    /// <summary>A folder of the made-up disk: its subfolders, and files made from its seed.</summary>
    private sealed class DiskFolder(string name, DiskFolder? parent, int files, int seed)
    {
        public readonly string Name = name, Prefix = name.ToLowerInvariant();
        public DiskFolder? Parent = parent;
        public readonly List<DiskFolder> Children = [];
        public readonly int FileCount = files, Seed = seed;
        private static int s_ids;
        public readonly int Id = s_ids++;   // the tree's row id, so rows slide and chevrons turn as folders open
        public bool[]? Deleted;   // made on the first delete in this folder
        public int DeletedCount;
        public bool Open;
        public int Depth => Parent == null ? 0 : Parent.Depth + 1;
        public int Files => FileCount - DeletedCount;
        public int MinutesAgo => (int)(MailHash(Seed) % (60 * 24 * 300));

        public DiskFolder Add(string name, int files = 0)
        {
            var f = new DiskFolder(name, this, files, Seed * 31 + Children.Count + 7);
            Children.Add(f);
            return f;
        }

        // A folder that was deleted, or is inside one: it's no longer on the disk.
        public bool Gone
        {
            get
            {
                for (DiskFolder f = this; f.Parent != null; f = f.Parent)
                    if (!f.Parent.Children.Contains(f)) return true;
                return false;
            }
        }
    }

    private readonly DiskFolder _disk = MakeDisk();
    private readonly TreeState _fbTree = new(0);
    private readonly TableState _fbTable = new(new TableColumn("Name", 300, 120), new TableColumn("Size", 120, 60, Align: TextAlign.End),
        new TableColumn("Modified", 160, 100), new TableColumn("Kind", 120, 60)) { SortColumn = 0 };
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
    private int _fbCount, _fbFilterVersion = -1;
    private bool _fbReady;

    // Back and forward: the folders visited, and where in them we are.
    private readonly DiskFolder[] _fbHistory = new DiskFolder[64];
    private int _fbHistoryCount, _fbHistoryAt;

    private long _fbSelectedBytes;
    private int _fbMenuRow = -1, _fbConfirm;  // the context menu's row; how many the delete dialog will delete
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

    // A file's made-up facts, from its folder's seed and its number.
    private static uint FbHash(DiskFolder f, int k) => MailHash(f.Seed * 1_000_003 + k);
    private static int FbExt(DiskFolder f, int k) => (int)(FbHash(f, k) % 6);
    private static long FbBytes(DiskFolder f, int k) => (long)Math.Pow(10, 2 + (FbHash(f, k) >> 8) % 5000 / 1000.0);
    private static int FbMinutesAgo(DiskFolder f, int k) => (int)((FbHash(f, k) >> 4) % (60 * 24 * 400));

    // The open folders, flattened into the tree's rows.
    private void FbFlatten()
    {
        _fbTreeCount = 0;
        Add(_disk);

        void Add(DiskFolder f)
        {
            if (_fbTreeCount == _fbTreeRows.Length)
            {
                Array.Resize(ref _fbTreeRows, _fbTreeRows.Length * 2);
                Array.Resize(ref _fbTreeFolders, _fbTreeFolders.Length * 2);
            }
            _fbTreeRows[_fbTreeCount] = new TreeRow(f.Name, f.Depth, f.Children.Count > 0, f.Open, Look.Folder, f.Id);
            _fbTreeFolders[_fbTreeCount++] = f;
            if (f.Open)
                foreach (DiskFolder c in f.Children) Add(c);
        }
    }

    // Opens a folder: in the table, and selected in the tree with its parents open. A new visit cuts the forward
    // history, as in a browser.
    private void FbGo(DiskFolder f, bool record)
    {
        for (DiskFolder? p = f.Parent; p != null; p = p.Parent) p.Open = true;
        FbFlatten();
        _fbTree.Selected = Array.IndexOf(_fbTreeFolders, f, 0, _fbTreeCount);
        if (record && (_fbHistoryCount == 0 || _fbHistory[_fbHistoryAt] != f))
        {
            if (_fbHistoryCount > 0) _fbHistoryAt++;
            if (_fbHistoryAt == _fbHistory.Length)
            {
                Array.Copy(_fbHistory, 1, _fbHistory, 0, _fbHistory.Length - 1);
                _fbHistoryAt--;
            }
            _fbHistory[_fbHistoryAt] = f;
            _fbHistoryCount = _fbHistoryAt + 1;
        }
        _fbShown = f;
        _fbFilter.SetText("");
        _fbFilterVersion = _fbFilter.TextVersion;
        int most = f.Children.Count + f.FileCount;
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
            if (!_fbHistory[at].Gone)
            {
                _fbHistoryAt = at;
                FbGo(_fbHistory[at], false);
                return;
            }
    }

    private bool FbCanStep(int by)
    {
        for (int at = _fbHistoryAt + by; at >= 0 && at < _fbHistoryCount; at += by)
            if (!_fbHistory[at].Gone) return true;
        return false;
    }

    // Fills the rows with the open folder's entries that match the filter, in the table's sort. With keepSelection,
    // the entries that were selected (and the one with the focus) still are, wherever they move.
    private void FbRebuild(bool keepSelection)
    {
        DiskFolder f = _fbShown;
        int folders = f.Children.Count;
        int focus = -1;
        if (keepSelection)
        {
            for (int r = 0; r < _fbCount; r++) _fbMarks[_fbRows[r]] = _fbTable.IsSelected(r);
            if ((uint)_fbTable.FocusRow < (uint)_fbCount) focus = _fbRows[_fbTable.FocusRow];
        }
        ReadOnlySpan<char> q = _fbFilter.Text.Trim();
        Span<char> name = stackalloc char[64];
        int n = 0;
        for (int e = 0; e < folders + f.FileCount; e++)
        {
            if (e >= folders && f.Deleted != null && f.Deleted[e - folders]) continue;
            if (q.Length > 0 && FbName(f, e, name).IndexOf(q, StringComparison.OrdinalIgnoreCase) < 0) continue;
            _fbRows[n++] = e;
        }
        _fbCount = n;
        FbSort();
        _fbTable.Reset(n);
        if (keepSelection)
        {
            for (int r = 0; r < n; r++)
            {
                int e = _fbRows[r];
                if (_fbMarks[e]) _fbTable.Select(r);
                if (e == focus) _fbTable.FocusRow = r;
            }
            Array.Clear(_fbMarks);
        }
        FbSelectionChanged();
    }

    // An entry's name, in a buffer: a folder's own, or a file's from its folder and number.
    private static ReadOnlySpan<char> FbName(DiskFolder f, int e, Span<char> buffer)
    {
        int folders = f.Children.Count;
        if (e < folders) return f.Children[e].Name;
        int k = e - folders;
        buffer.TryWrite($"{f.Prefix}-{k + 1:D5}.{FbExtensions[FbExt(f, k)]}", out int n);
        return buffer[..n];
    }

    // Sorts the rows by the table's column, the other way if it says so, folders always first. Each row gets a key
    // that sorts the way the column does, ties broken by the entry's own order.
    private void FbSort()
    {
        DiskFolder f = _fbShown;
        int folders = f.Children.Count;
        int column = _fbTable.SortColumn;
        bool down = _fbTable.SortDescending;
        for (int r = 0; r < _fbCount; r++)
        {
            int e = _fbRows[r];
            long key;
            if (e < folders)
            {
                DiskFolder c = f.Children[e];
                key = column == 2 ? FbBig - 1 - c.MinutesAgo : FbFolderRank(f, e);
            }
            else
            {
                int k = e - folders;
                key = column switch
                {
                    1 => FbBytes(f, k),
                    2 => FbBig - 1 - FbMinutesAgo(f, k),
                    3 => (long)FbKindRank[FbExt(f, k)] << 20 | (uint)k,
                    _ => k,
                };
            }
            if (down) key = FbBig - 1 - key;
            _fbKeys[r] = (e < folders ? 0 : 1L << 60) | key << 18 | (uint)e;
        }
        Array.Sort(_fbKeys, _fbRows, 0, _fbCount);
    }

    // A subfolder's place among its siblings by name.
    private static int FbFolderRank(DiskFolder f, int e)
    {
        int rank = 0;
        string name = f.Children[e].Name;
        foreach (DiskFolder c in f.Children)
            if (string.Compare(c.Name, name, StringComparison.OrdinalIgnoreCase) < 0) rank++;
        return rank;
    }

    private void FbSelectionChanged()
    {
        _fbSelectedBytes = 0;
        if (_fbTable.SelectedCount == 0) return;
        int folders = _fbShown.Children.Count;
        for (int r = 0; r < _fbCount; r++)
            if (_fbTable.IsSelected(r) && _fbRows[r] >= folders) _fbSelectedBytes += FbBytes(_fbShown, _fbRows[r] - folders);
    }

    private void FilesPage(Ui<Msg> ui)
    {
        if (!_fbReady) InitFiles();
        if (_fbFilterVersion != _fbFilter.TextVersion)
        {
            _fbFilterVersion = _fbFilter.TextVersion;
            FbRebuild(keepSelection: true);
        }
        Theme t = ui.Theme;
        Header(ui, "SHOWCASE", "Files",
            "A file browser over a made-up disk. Logs holds 100,000 files, and only the rows in view exist. Click a column to sort, Ctrl and Shift to select more than one, Enter or a double click to open a folder. Right-click for a menu; Delete deletes. Back, forward and up work as in a browser, and so does the path.");
        using (ui.Column().Key(2).FillWidth().Height(640).Radius(Look.CardRadius).Fill(t.Surface).Border(1, t.Border).Clip()
            .Shadow(0, 1, 2, new ColorF(0, 0, 0, t.IsDark ? 0.25f : 0.04f)).Begin())
        {
            FbToolbar(ui, t);
            ui.Box().Key(2).FillWidth().Height(1).Fill(t.Border).Role(Role.Decoration);
            using (ui.Split(_fbSplit, new Msg(Act.FbSplit)).Key(3).FillWidth().Grow().Label("Folders and files").Begin())
            {
                using (ui.Column().Key(1).Padding(6).Begin())
                    ui.TreeView(_fbTree, _fbTreeRows, _fbTreeCount, new Msg(Act.FbTree)).Key(1).Label("Folders");
                using (ui.Column().Key(2).Fill(t.Background).Begin())
                {
                    using (ChildScope<Msg> rows = ui.Table(_fbTable, _fbCount, new Msg(Act.FbTable)).Key("fb-table")
                        .OnKey(_fbKey, new Msg(Act.FbKey)).Label(_fbShown.Name).Begin())
                        for (int r = rows.First; r < rows.End; r++) FbRow(ui, t, r);
                    if (_fbCount == 0)
                        ui.Text(_fbFilter.Text.Length > 0 ? "Nothing here matches." : "This folder is empty.").Key(2)
                            .Absolute(0, 60).FillWidth().TextAlign(TextAlign.Center).TextColor(t.MutedText);
                    FbMenu(ui);
                }
            }
            ui.Box().Key(4).FillWidth().Height(1).Fill(t.Border).Role(Role.Decoration);
            FbStatus(ui, t);
        }
        if (_fbConfirm > 0)
        {
            Span<char> title = stackalloc char[48];
            ui.Confirm(_fbConfirm == 1 ? "Delete this item?" : Format(title, $"Delete {_fbConfirm:N0} items?"),
                "They go for good. It's a made-up disk, so nothing real is touched.", "Delete",
                new Msg(Act.FbDeleteYes), new Msg(Act.FbDeleteNo), ButtonKind.Destructive).Key(5);
        }
    }

    private void FbToolbar(Ui<Msg> ui, Theme t)
    {
        using (ui.Row().Key(1).FillWidth().Padding(10, 8).Gap(4).AlignItems(Align.Center).Role(Role.ToolBar).Label("Navigation").Begin())
        {
            IconButton(ui, 1, Look.Back, "Back", t.Text, new Msg(Act.FbBack)).Disabled(!FbCanStep(-1));
            IconButton(ui, 2, Look.Forward, "Forward", t.Text, new Msg(Act.FbForward)).Disabled(!FbCanStep(1));
            IconButton(ui, 3, Look.Up, "Up a folder", t.Text, new Msg(Act.FbUp)).Disabled(_fbShown.Parent == null);
            using (ui.Row().Key(4).Grow().Height(36).Gap(2).Padding(6, 0).AlignItems(Align.Center).Radius(Look.ControlRadius)
                .Fill(t.Field).Border(1, t.FieldBorder).Clip().Role(Role.Group).Label("Path").Begin())
            {
                // The path from the disk down: each folder a button that opens it.
                Span<DiskFolder?> path = [null, null, null, null, null, null, null, null];
                int depth = 0;
                for (DiskFolder? p = _fbShown; p != null && depth < path.Length; p = p.Parent) path[depth++] = p;
                for (int d = depth - 1; d >= 0; d--)
                {
                    DiskFolder p = path[d]!;
                    bool last = d == 0;
                    ui.Text(p.Name).Key(10 + d * 2).Padding(6, 4).Radius(6).FontSize(Look.Small).Bold(last)
                        .TextColor(last ? t.Text : t.MutedText).HoverFill(t.Hover).OnClick(new Msg(Act.FbCrumb, d))
                        .Role(Role.Button).Label(p.Name);
                    if (!last) ui.Icon(Look.Chevron).Key(11 + d * 2).Size(12, 12).TextColor(t.MutedText).Role(Role.Decoration);
                }
            }
            using (ui.Row().Key(5).Width(220).Height(36).Gap(8).AlignItems(Align.Center).Padding(10, 0).Radius(Look.ControlRadius)
                .Fill(t.Field).Border(1, t.FieldBorder).RingsFocus().Begin())
            {
                ui.Icon(Look.Search).Key(1).Size(16, 16).TextColor(t.MutedText).Role(Role.Decoration);
                ui.TextField(_fbFilter, "Filter this folder").Key("fb-filter").Grow().Fill(ColorF.Transparent).Border(0, ColorF.Transparent)
                    .Padding(0, 6).Label("Filter this folder").OnChange(new Msg(Act.FbFilter));
            }
            IconButton(ui, 6, Look.FolderPlus, "New folder", t.Text, new Msg(Act.FbNewFolder));
            IconButton(ui, 7, Look.Trash, "Delete", t.Text, new Msg(Act.FbDelete)).Disabled(_fbTable.SelectedCount == 0);
        }
    }

    private void FbRow(Ui<Msg> ui, Theme t, int r)
    {
        DiskFolder f = _fbShown;
        int e = _fbRows[r], folders = f.Children.Count;
        using (ui.TableRow(_fbTable, r).OnContextMenu(new Msg(Act.FbMenu, r)).Begin())
        {
            if (e < folders)
            {
                DiskFolder c = f.Children[e];
                using (ui.Row().Key(1).Gap(8).AlignItems(Align.Center).Begin())
                {
                    ui.Icon(Look.Folder).Key(1).Size(16, 16).TextColor(t.AccentText).Role(Role.Decoration);
                    ui.Text(c.Name).Key(2).Ellipsis().Grow();
                }
                FbCount(ui, t, c.Children.Count + c.Files);
                FbWhen(ui, t, c.MinutesAgo);
                ui.Text("Folder").Key(4).TextColor(t.MutedText);
                return;
            }
            int k = e - folders, ext = FbExt(f, k);
            using (ui.Row().Key(1).Gap(8).AlignItems(Align.Center).Begin())
            {
                ui.Icon(Look.FileIcon).Key(1).Size(16, 16).TextColor(t.MutedText).Role(Role.Decoration);
                ui.Text($"{f.Prefix}-{k + 1:D5}.{FbExtensions[ext]}").Key(2).Ellipsis().Grow();
            }
            FbSize(ui, FbBytes(f, k), 2);
            FbWhen(ui, t, FbMinutesAgo(f, k));
            ui.Text(FbKinds[ext]).Key(4).TextColor(t.MutedText);
        }
    }

    // A size in the units that suit it; each form is its own ui.Text, so none makes a string.
    private static Element<Msg> FbSize(Ui<Msg> ui, long bytes, int key)
    {
        if (bytes < 1024) return ui.Text($"{bytes} B").Key(key);
        if (bytes < 1024 * 1024) return ui.Text($"{bytes / 1024.0:0.0} KB").Key(key);
        if (bytes < 1024L * 1024 * 1024) return ui.Text($"{bytes / (1024.0 * 1024):0.0} MB").Key(key);
        return ui.Text($"{bytes / (1024.0 * 1024 * 1024):0.0} GB").Key(key);
    }

    private static void FbCount(Ui<Msg> ui, Theme t, int items)
    {
        if (items == 1) ui.Text("1 item").Key(2).TextColor(t.MutedText);
        else ui.Text($"{items:N0} items").Key(2).TextColor(t.MutedText);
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
            int folders = _fbShown.Children.Count, files = _fbShown.Files;
            if (_fbTable.SelectedCount > 0)
            {
                ui.Text($"{_fbTable.SelectedCount:N0} of {_fbCount:N0} selected").Key(1).FontSize(Look.Small).TextColor(t.MutedText);
                if (_fbSelectedBytes > 0) FbSize(ui, _fbSelectedBytes, 2).FontSize(Look.Small).TextColor(t.MutedText);
            }
            else if (_fbCount < folders + files)
                ui.Text($"{_fbCount:N0} of {folders + files:N0} match").Key(3).FontSize(Look.Small).TextColor(t.MutedText);
            else
                ui.Text($"{folders} folders, {files:N0} files").Key(4).FontSize(Look.Small).TextColor(t.MutedText);
        }
    }

    // The context menu, for the rows selected when it opened.
    private void FbMenu(Ui<Msg> ui)
    {
        if ((uint)_fbMenuRow >= (uint)_fbCount) return;
        int e = _fbRows[_fbMenuRow];
        bool folder = e < _fbShown.Children.Count && _fbTable.SelectedCount == 1;
        using (ui.Menu().At(ui.ContextPoint.X, ui.ContextPoint.Y).Key(3).OnDismiss(new Msg(Act.FbMenuClose)).Label("Actions").Begin())
        {
            ui.MenuItem(new Msg(Act.FbOpen, _fbMenuRow), "Open", default, Look.Open).Key(1).Disabled(!folder);
            ui.MenuItem(new Msg(Act.FbSelectAll), "Select all", new KeyChord(Keys.A, KeyModifiers.Ctrl)).Key(2);
            ui.MenuSeparator().Key(3);
            ui.MenuItem(new Msg(Act.FbDelete), "Delete", new KeyChord(Keys.Delete), Look.Trash).Key(4);
        }
    }

    private void UpdateFiles(Msg msg)
    {
        switch (msg.Action)
        {
            case Act.FbTree:
            {
                int row = _fbTree.Target;
                if ((uint)row >= (uint)_fbTreeCount) break;
                DiskFolder f = _fbTreeFolders[row];
                switch (_fbTree.Action)
                {
                    case TreeAction.Select: FbGo(f, true); break;
                    case TreeAction.Expand or TreeAction.Collapse: FbToggle(f, _fbTree.Action == TreeAction.Expand); break;
                    case TreeAction.Activate: FbToggle(f, !f.Open); break;
                }
                break;
            }
            case Act.FbTable:
                switch (_fbTable.Action)
                {
                    case TableAction.Sort: FbRebuild(keepSelection: true); break;
                    case TableAction.Activate when (uint)_fbTable.Target < (uint)_fbCount && _fbRows[_fbTable.Target] < _fbShown.Children.Count:
                        FbGo(_fbShown.Children[_fbRows[_fbTable.Target]], true);
                        break;
                    default: FbSelectionChanged(); break;
                }
                break;
            case Act.FbKey:
                if (_fbKey.Is(Keys.Delete) && _fbTable.SelectedCount > 0) _fbConfirm = _fbTable.SelectedCount;
                else if (_fbKey.Is(Keys.Backspace) && _fbShown.Parent != null) FbGo(_fbShown.Parent, true);
                else _fbKey.Handled = false;
                break;
            case Act.FbBack: FbStep(-1); break;
            case Act.FbForward: FbStep(1); break;
            case Act.FbUp: if (_fbShown.Parent != null) FbGo(_fbShown.Parent, true); break;
            case Act.FbCrumb:
            {
                DiskFolder f = _fbShown;
                for (int d = 0; d < msg.Id && f.Parent != null; d++) f = f.Parent;
                if (f != _fbShown) FbGo(f, true);
                break;
            }
            case Act.FbFilter: break; // the table filters as it renders
            case Act.FbNewFolder:
            {
                _fbNewFolders++;
                DiskFolder made = _fbShown.Add(_fbNewFolders == 1 ? "New folder" : $"New folder {_fbNewFolders}");
                FbFlatten();
                _fbTree.Selected = Array.IndexOf(_fbTreeFolders, _fbShown, 0, _fbTreeCount);
                if (_fbRows.Length < _fbShown.Children.Count + _fbShown.FileCount) { FbGo(_fbShown, false); }
                _fbFilter.SetText("");
                _fbFilterVersion = _fbFilter.TextVersion;
                FbRebuild(keepSelection: false);
                int r = Array.IndexOf(_fbRows, _fbShown.Children.IndexOf(made), 0, _fbCount);
                _fbTable.Select(r);
                _fbTable.FocusRow = _fbTable.Anchor = r;
                FbSelectionChanged();
                ScrollToRow("fb-table", r);
                break;
            }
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
            case Act.FbMenuClose: _fbMenuRow = -1; break;
            case Act.FbOpen:
                _fbMenuRow = -1;
                if ((uint)msg.Id < (uint)_fbCount && _fbRows[msg.Id] < _fbShown.Children.Count) FbGo(_fbShown.Children[_fbRows[msg.Id]], true);
                break;
            case Act.FbSelectAll:
                _fbMenuRow = -1;
                _fbTable.SelectAll();
                FbSelectionChanged();
                break;
            case Act.FbDelete:
                _fbMenuRow = -1;
                if (_fbTable.SelectedCount > 0) _fbConfirm = _fbTable.SelectedCount;
                break;
            case Act.FbDeleteNo: _fbConfirm = 0; Focus("fb-table"); break;
            case Act.FbDeleteYes:
                _fbConfirm = 0;
                FbDeleteSelected();
                Focus("fb-table");
                break;
        }
    }

    // Deletes the selected rows: files are marked gone, folders leave their parent. The row after the last one
    // deleted takes the focus.
    private void FbDeleteSelected()
    {
        DiskFolder f = _fbShown;
        int folders = f.Children.Count, after = -1, last = -1;
        for (int r = 0; r < _fbCount; r++)
            if (_fbTable.IsSelected(r)) last = r;
        if (last + 1 < _fbCount) after = _fbRows[last + 1];
        for (int r = 0; r < _fbCount; r++)
        {
            if (!_fbTable.IsSelected(r) || _fbRows[r] < folders) continue;
            f.Deleted ??= new bool[f.FileCount];
            f.Deleted[_fbRows[r] - folders] = true;
            f.DeletedCount++;
        }
        // Folders last, highest first, so the indices of the rest hold while they go; a file's entry moves down
        // by one for each folder removed.
        int removed = 0;
        for (int e = folders - 1; e >= 0; e--)
        {
            int r = Array.IndexOf(_fbRows, e, 0, _fbCount);
            if (!_fbTable.IsSelected(r)) continue;
            f.Children.RemoveAt(e);
            removed++;
            if (after > e) after--;
        }
        if (removed > 0) FbFlatten();
        _fbTree.Selected = Array.IndexOf(_fbTreeFolders, f, 0, _fbTreeCount);
        FbRebuild(keepSelection: false);
        int next = after < 0 ? _fbCount - 1 : Array.IndexOf(_fbRows, after, 0, _fbCount);
        if (next >= 0)
        {
            _fbTable.Select(next);
            _fbTable.FocusRow = _fbTable.Anchor = next;
        }
        FbSelectionChanged();
    }

    // Opens or closes a folder in the tree. Closing the one that holds the open folder opens it instead.
    private void FbToggle(DiskFolder f, bool open)
    {
        f.Open = open && f.Children.Count > 0;
        bool inside = false;
        for (DiskFolder? p = _fbShown.Parent; p != null; p = p.Parent) inside |= p == f;
        if (!f.Open && inside) FbGo(f, true);
        else
        {
            FbFlatten();
            _fbTree.Selected = Array.IndexOf(_fbTreeFolders, _fbShown, 0, _fbTreeCount);
        }
    }
}
