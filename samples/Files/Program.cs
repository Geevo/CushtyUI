// Files: a sample. A file browser over a made-up disk: a folder tree beside a table of the open folder,
// in a splitter. The Logs folder holds 100,000 files.
//
//   (no args)                                interactive
//   --shot <file.png> [light] [2x]           a screenshot: Projects open, its table sorted by size, three rows selected
//
// Tree: arrows move, Right opens, Left closes or goes up, typing finds a folder. Table: click, Ctrl+click and
// Shift+click select; arrows with Shift extend; Ctrl+A selects all; Enter or a double click opens a folder. Click a
// column title to sort, drag its right edge to resize. Drag the divider, or Tab to it and use the arrows.

using GpuCs;
using GpuCs.Desktop;
using GpuCs.Diagnostics;
using GpuCs.Imaging;
using GpuCs.Platform;
using GpuCs.Text;
using GpuCs.Text.FreeType;
using GpuCs.UI;

if (args.Length > 1 && args[0] == "--shot")
    return FilesShot.Run(args[1], Array.IndexOf(args, "light") > 1, Array.IndexOf(args, "2x") > 1 ? 2 : 1);

return DesktopHost.Run(new FilesApp(), new DesktopOptions { Title = "gpu-cs · Files", Width = FilesApp.Width, Height = FilesApp.Height });

public enum Act : byte { Tree, Table, Split }

public readonly record struct Msg(Act Action);

/// <summary>A folder of the made-up disk: its subfolders, and files made from a seed when it is first shown.</summary>
public sealed class Folder(string name, Folder? parent, int files, int seed)
{
    public readonly string Name = name;
    public readonly Folder? Parent = parent;
    public readonly List<Folder> Children = [];
    public readonly int FileCount = files, Seed = seed;
    public bool Open;
    public int Depth => Parent == null ? 0 : Parent.Depth + 1;

    public Folder Add(string name, int files = 0)
    {
        var f = new Folder(name, this, files, Seed * 31 + Children.Count + 7);
        Children.Add(f);
        return f;
    }

    public string Path => Parent == null ? Name : Parent.Path + " / " + Name;
}

/// <summary>A row of the table: a subfolder or a file, with its cells' text made once.</summary>
public readonly record struct Entry(string Name, string Size, string Modified, string Kind, long Bytes, long Ticks, Folder? Folder);

public sealed class FilesApp : UiApp<Msg>
{
    public const int Width = 980, Height = 620;

    private static readonly VectorPath FolderIcon =
        VectorPath.Parse("M3 7a2 2 0 0 1 2-2h4l2 2h8a2 2 0 0 1 2 2v8a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2z").WithStroke(1.6f, LineCap.Round, LineJoin.Round);
    private static readonly VectorPath FileIcon =
        VectorPath.Parse("M6 3h8l4 4v14H6zM14 3v4h4").WithStroke(1.6f, LineCap.Round, LineJoin.Round);
    private static readonly string[] Extensions = ["txt", "png", "cs", "json", "log", "md"];
    private static readonly string[] Kinds = ["Text", "PNG image", "C# source", "JSON", "Log", "Markdown"];

    public readonly Folder Root = new("Disk", null, 3, 1);
    public readonly TreeState Folders = new(0);
    public readonly TableState Table = new(new TableColumn("Name", 280, 80), new TableColumn("Size", 110, 60, Align: TextAlign.End),
        new TableColumn("Modified", 160, 80), new TableColumn("Kind", 120, 60));
    public readonly SplitState Split = new(260, 160, 320);

    private TreeRow[] _rows = new TreeRow[64];
    private Folder[] _rowFolders = new Folder[64];
    private int _rowCount;
    private Folder _shown;
    private Entry[] _entries = [];
    private int[] _order = []; // table row -> entry
    private string _status = "";

    public FilesApp()
    {
        Folder projects = Root.Add("Projects", 4);
        Folder gpu = projects.Add("gpu-cs", 12);
        gpu.Add("src", 40).Add("UI", 60);
        gpu.Add("samples", 6);
        gpu.Add("docs", 18);
        projects.Add("website", 25).Add("assets", 140);
        projects.Add("notes", 9);
        Folder pictures = Root.Add("Pictures", 2);
        pictures.Add("2025", 320);
        pictures.Add("2026", 210);
        Root.Add("Music", 0).Add("Albums", 48);
        Root.Add("Logs", 100_000);
        Root.Add("Downloads", 57);
        Root.Open = true;
        _shown = Root;
        Flatten();
        Show(Root);
    }

    // Shot setup: Projects open and shown, sorted by size (largest first), three rows selected.
    public void Prepare()
    {
        Folder projects = Root.Children[0];
        projects.Open = true;
        Flatten();
        Folders.Selected = Array.IndexOf(_rowFolders, projects, 0, _rowCount);
        Show(projects);
        Table.SortColumn = 1;
        Table.SortDescending = true;
        Sort();
        Table.Select(2);
        Table.Select(3);
        Table.Select(5);
        Table.FocusRow = 5;
        Status();
        Invalidate();
    }

    // The open folders, flattened into the tree's rows.
    private void Flatten()
    {
        _rowCount = 0;
        Add(Root);

        void Add(Folder f)
        {
            if (_rowCount == _rows.Length)
            {
                Array.Resize(ref _rows, _rows.Length * 2);
                Array.Resize(ref _rowFolders, _rowFolders.Length * 2);
            }
            _rows[_rowCount] = new TreeRow(f.Name, f.Depth, f.Children.Count > 0, f.Open, FolderIcon);
            _rowFolders[_rowCount++] = f;
            if (f.Open)
                foreach (Folder c in f.Children) Add(c);
        }
    }

    private void Show(Folder f)
    {
        _shown = f;
        _entries = new Entry[f.Children.Count + f.FileCount];
        int i = 0;
        var day = new DateTime(2026, 11, 1);
        foreach (Folder c in f.Children)
            _entries[i++] = new Entry(c.Name, "", day.AddDays(-(c.Seed % 300)).ToString("yyyy-MM-dd HH:mm"), "Folder", -1, -(c.Seed % 300), c);
        var random = new Random(f.Seed);
        for (int k = 0; k < f.FileCount; k++)
        {
            int ext = random.Next(Extensions.Length);
            long bytes = (long)(Math.Pow(10, 2 + random.NextDouble() * 5));
            DateTime when = day.AddMinutes(-random.Next(60 * 24 * 400));
            _entries[i++] = new Entry($"{f.Name.ToLowerInvariant()}-{k + 1:00000}.{Extensions[ext]}", SizeText(bytes),
                when.ToString("yyyy-MM-dd HH:mm"), Kinds[ext], bytes, when.Ticks, null);
        }
        _order = new int[_entries.Length];
        for (int r = 0; r < _order.Length; r++) _order[r] = r;
        Table.ClearSelection();
        Table.FocusRow = -1;
        Table.Anchor = -1;
        Sort();
        Status();
    }

    private static string SizeText(long bytes) => bytes switch
    {
        < 1024 => $"{bytes} B",
        < 1024 * 1024 => $"{bytes / 1024.0:0.0} KB",
        _ => $"{bytes / (1024.0 * 1024):0.0} MB",
    };

    // Sorts by the table's column, folders first; the selected entries stay selected.
    private void Sort()
    {
        int column = Table.SortColumn;
        if (column < 0) return;
        var selected = new bool[_entries.Length];
        for (int r = 0; r < _order.Length; r++)
            if (Table.IsSelected(r)) selected[_order[r]] = true;
        int focus = Table.FocusRow >= 0 && Table.FocusRow < _order.Length ? _order[Table.FocusRow] : -1;
        int sign = Table.SortDescending ? -1 : 1;
        Entry[] e = _entries;
        Array.Sort(_order, (a, b) =>
        {
            bool fa = e[a].Folder != null, fb = e[b].Folder != null;
            if (fa != fb) return fa ? -1 : 1;
            int c = column switch
            {
                1 => e[a].Bytes.CompareTo(e[b].Bytes),
                2 => e[a].Ticks.CompareTo(e[b].Ticks),
                3 => string.CompareOrdinal(e[a].Kind, e[b].Kind),
                _ => 0,
            };
            if (c == 0) c = string.Compare(e[a].Name, e[b].Name, StringComparison.OrdinalIgnoreCase);
            return sign * c;
        });
        Table.ClearSelection();
        for (int r = 0; r < _order.Length; r++)
        {
            if (selected[_order[r]]) Table.Select(r);
            if (_order[r] == focus) Table.FocusRow = r;
        }
    }

    private void Status()
    {
        int folders = _shown.Children.Count, files = _shown.FileCount;
        _status = Table.SelectedCount > 0
            ? $"{Table.SelectedCount:N0} of {_entries.Length:N0} selected"
            : $"{folders} folder{(folders == 1 ? "" : "s")}, {files:N0} file{(files == 1 ? "" : "s")}";
    }

    protected override void Render(Ui<Msg> ui)
    {
        ui.Root.Fill(ui.Theme.Background);
        using (ui.Row().Key(1).Padding(12, 10).Gap(8).AlignItems(Align.Center).Begin())
        {
            ui.Icon(FolderIcon).Key(1).Size(18, 18).TextColor(ui.Theme.Accent).Role(Role.Decoration);
            ui.Text(_shown.Path).Key(2).Bold().Ellipsis().Grow(1);
        }
        using (ui.Split(Split, new Msg(Act.Split)).Key(2).Grow(1).Label("Folders and files").Begin())
        {
            using (ui.Column().Key(1).Fill(ui.Theme.Surface).Begin())
                ui.TreeView(Folders, _rows, _rowCount, new Msg(Act.Tree)).Key(1).Label("Folders");
            using (ui.Column().Key(2).Begin())
            using (ChildScope<Msg> rows = ui.Table(Table, _order.Length, new Msg(Act.Table)).Key(1).Label("Files").Begin())
                for (int r = rows.First; r < rows.End; r++)
                {
                    ref readonly Entry e = ref _entries[_order[r]];
                    using (ui.TableRow(Table, r).Begin())
                    {
                        using (ui.Row().Key(1).Gap(8).AlignItems(Align.Center).Begin())
                        {
                            ui.Icon(e.Folder != null ? FolderIcon : FileIcon).Key(1).Size(16, 16)
                                .TextColor(e.Folder != null ? ui.Theme.Accent : ui.Theme.MutedText).Role(Role.Decoration);
                            ui.Text(e.Name).Key(2).Ellipsis().Grow(1);
                        }
                        ui.Text(e.Size).Key(2);
                        ui.Text(e.Modified).Key(3).TextColor(ui.Theme.MutedText);
                        ui.Text(e.Kind).Key(4).TextColor(ui.Theme.MutedText);
                    }
                }
        }
        using (ui.Row().Key(3).Padding(12, 5).Fill(ui.Theme.Surface).Begin())
            ui.Text(_status).Key(1).FontSize(ui.Theme.FontSize - 2).TextColor(ui.Theme.MutedText);
    }

    protected override void Update(UiContext ctx, Msg message)
    {
        switch (message.Action)
        {
            case Act.Tree:
            {
                int row = Folders.Target;
                if ((uint)row >= (uint)_rowCount) break;
                Folder f = _rowFolders[row];
                switch (Folders.Action)
                {
                    case TreeAction.Select: Show(f); break;
                    case TreeAction.Expand or TreeAction.Collapse: Toggle(f, Folders.Action == TreeAction.Expand); break;
                    case TreeAction.Activate: Toggle(f, !f.Open); break;
                }
                break;
            }
            case Act.Table:
                switch (Table.Action)
                {
                    case TableAction.Sort: Sort(); break;
                    case TableAction.Activate when (uint)Table.Target < (uint)_order.Length && _entries[_order[Table.Target]].Folder is { } f:
                        Reveal(f);
                        break;
                }
                Status();
                break;
        }
    }

    // Opens or closes a folder in the tree, keeping the selection on the same folder (or the closed one, if the
    // selection was inside it).
    private void Toggle(Folder f, bool open)
    {
        Folder? selected = (uint)Folders.Selected < (uint)_rowCount ? _rowFolders[Folders.Selected] : null;
        f.Open = open && f.Children.Count > 0;
        Flatten();
        if (selected != null && !Visible(selected))
        {
            selected = f;
            Show(f);
        }
        if (selected != null) Folders.Selected = Array.IndexOf(_rowFolders, selected, 0, _rowCount);
    }

    // Opens a folder from the table: its parents open in the tree, and it is selected there.
    private void Reveal(Folder f)
    {
        for (Folder? p = f.Parent; p != null; p = p.Parent) p.Open = true;
        Flatten();
        Folders.Selected = Array.IndexOf(_rowFolders, f, 0, _rowCount);
        Show(f);
    }

    private static bool Visible(Folder f)
    {
        for (Folder? p = f.Parent; p != null; p = p.Parent)
            if (!p.Open) return false;
        return true;
    }
}

/// <summary>--shot: a screenshot with Projects open, sorted by size, three rows selected.</summary>
public static class FilesShot
{
    public static int Run(string path, bool light, float scale)
    {
        using FontLibrary fonts = FontLibrary.CreateDefault() ?? throw new InvalidOperationException("No fonts.");
        var app = new FilesApp { Theme = light ? Theme.Light : Theme.Dark };
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = FilesApp.Width, Height = FilesApp.Height, Scale = scale, Fonts = fonts });
        host.Advance(0.3);
        app.Prepare();
        host.Advance(1);
        Png.Save(host.Capture(), path);
        Console.WriteLine($"wrote {path}");
        return 0;
    }
}
