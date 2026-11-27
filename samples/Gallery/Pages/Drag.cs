// Drag and drop: reordering a list, moving things between groups, placing them anywhere, swiping one away
// with a pointer drag, taking files and text from other apps and giving them to other apps. A drag carries a
// number the app picks; the app decides what a drop means.

using GpuCs;
using GpuCs.Desktop;
using GpuCs.Imaging;
using GpuCs.Platform;
using GpuCs.Text;
using GpuCs.UI;
using static Parts;

// The drag in progress comes from the window: its payload, where it is and what it carries.
public sealed partial class DragPage(DragState drag, GalleryApp app)
{
    // Payloads: a task is 1-12, a file 100-107, a sticker from the tray 200-203, a sticker on the board 300-311.
    private const int TaskPayload = 1;
    private const int FilePayload = 100;
    private const int NewStickerPayload = 200;
    private const int StickerPayload = 300;

    private static readonly string[] TaskNames =
    [
        "Answer the landlord",
        "Book the dentist",
        "Water the plants",
        "Renew the passport",
        "Back up the laptop",
        "Return the library books",
        "Call Grandma",
        "Fix the bike light",
        "Pay the gas bill",
        "Plan Saturday",
        "Order printer ink",
        "Clean the oven",
    ];
    private static readonly string[] SortFiles =
    [
        "Beach.jpg", "Budget.xlsx", "Intro.mp3", "Notes.txt", "Sunset.png", "Chorus.wav", "Letter.docx", "Contract.pdf",
    ];
    private static readonly int[] SortKinds = [0, 1, 2, 1, 0, 2, 1, 1]; // each file's right group in BucketNames
    private static readonly string[] BucketNames = ["Photos", "Documents", "Music", "Archive"];
    private static readonly VectorPath[] BucketIcons = [Look.Eye, Look.Doc, Look.Wave, Look.Folder];
    private static readonly VectorPath[] StickerIcons = [Look.Star, Look.Heart, Look.Bolt, Look.Sparkle];
    private static readonly string[] StickerNames = ["Star", "Heart", "Bolt", "Sparkle"];
    private static readonly ColorF[] StickerColors =
    [
        ColorF.FromRgb(0xF2A516),
        ColorF.FromRgb(0xF2506A),
        ColorF.FromRgb(0x4F8CFF),
        ColorF.FromRgb(0x2BB894),
    ];
    private static readonly string[] SwipeTitles =
    [
        "Your parcel is out for delivery",
        "Maya liked your photo",
        "Backup finished",
        "Meeting moved to 3 pm",
    ];
    private static readonly string[] SwipeTexts =
    [
        "It should arrive before noon.",
        "The one from the beach.",
        "412 files, 3.1 GB.",
        "Same room, an hour later.",
    ];
    private static readonly string[] SwipeLabels =
    [
        "Your parcel is out for delivery. Swipe or press Delete to dismiss",
        "Maya liked your photo. Swipe or press Delete to dismiss",
        "Backup finished. Swipe or press Delete to dismiss",
        "Meeting moved to 3 pm. Swipe or press Delete to dismiss",
    ];
    private static readonly ColorF[] NoticeColors =
    [
        ColorF.FromRgb(0x4F8CFF),
        ColorF.FromRgb(0x2BB894),
        ColorF.FromRgb(0xF2A516),
        ColorF.FromRgb(0x9B6BFF),
    ];
    private const float StickerSize = 56;
    private const float BoardWidth = 520;
    private const float BoardHeight = 240;
    private const int MaxStickers = 12;
    private const int ArchiveBucket = 3; // closed: it takes nothing
    private const float SwipeWidth = 420;
    private const float SwipeDismissAt = 140; // a third of the width
    private const float SwipeFlyTo = 460; // off the side, past the width

    private readonly int[] _order = [0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11];
    private readonly KeyState _taskKey = new();
    private int _taskMoved = -1; // the task last moved, for the line under the list
    private readonly int[] _fileBucket = [-1, -1, -1, -1, -1, -1, -1, -1];
    private readonly float[] _stickerX = new float[MaxStickers];
    private readonly float[] _stickerY = new float[MaxStickers];
    private readonly int[] _stickerKind = new int[MaxStickers];
    private int _stickers;
    private readonly PointerDrag[] _swipe = [new(), new(), new(), new()];
    private readonly KeyState _swipeKey = new();
    private readonly float[] _swipeX = new float[4];
    private readonly bool[] _swipeHeld = new bool[4];
    private readonly bool[] _gone = new bool[4];
    private readonly List<string> _droppedFiles = new(16);
    private string? _droppedText;
    private static readonly string[] OutNames = ["Shopping list.txt", "A line of text"];
    private const string OutText = "Dragged out of a gpu-cs window.";
    private const float DragOutDistance = 6; // px the pointer moves before the system takes the drag
    private readonly PointerDrag[] _outDrag = [new(), new()];
    private bool _draggingOut;
    private string _outcome = "";

    public void Render(Ui<Command> ui)
    {
        Header(ui, "COMPONENTS", "Drag and drop",
            "Draggable makes a source that carries a number of your choosing, and OnDrop a target. The app is told " +
            "what was dropped where, and draws the preview, the highlight and the insertion line itself.");
        ReorderCard(ui, 2);
        SortCard(ui, 3);
        BoardCard(ui, 4);
        SwipeCard(ui, 5);
        OtherAppsCard(ui, 6);
        ToOtherAppsCard(ui, 7);
        DragPreviewFor(ui);
    }

    private bool Dragging(long payload) => drag.Active && !drag.External && drag.Payload == payload;

    private bool DraggingIn(int first, int count)
    {
        return drag.Active && !drag.External && PayloadIn(drag.Payload, first, count);
    }

    private static bool PayloadIn(long payload, int first, int count) => payload >= first && payload < first + count;

    // A list in a short scroller. While a row is dragged it leaves the list, and the rows part to open a gap
    // where it would land; let go and it settles into the gap. Held at the top or bottom edge, the list
    // scrolls. Alt+Up and Alt+Down move the focused row.
    private const float RowHeight = 42;
    private const float ListPad = 6;

    private void ReorderCard(Ui<Command> ui, int key)
    {
        Theme theme = ui.Theme;
        using (Card(ui, key, "Reorder a list",
            "Drag a row and the others move aside to make room for it; let go and it drops into the gap. Hold it " +
            "at the top or bottom edge and the list scrolls. From the keyboard, Alt+Up and Alt+Down move the " +
            "focused row."))
        using (ui.Row(key: 1, gap: 28, wrapItems: true, alignItems: Align.Start))
        {
            int dragged = -1;
            if (DraggingIn(TaskPayload, TaskNames.Length))
            {
                dragged = (int)(drag.Payload - TaskPayload);
            }

            int gap = -1;
            if (dragged >= 0)
            {
                gap = ui.DropSlot(DropTaskCommand, Array.IndexOf(_order, dragged));
            }

            using (ui.Column(
                key: 1,
                role: Role.List,
                label: "Today",
                width: 380,
                height: 264,
                scroll: ScrollMode.Vertical,
                scrollbars: true,
                radius: Look.ControlRadius,
                fill: StageFill(theme),
                border: (1, theme.Border)))
            using (ui.Column(key: 1, fillWidth: true, padding: ListPad).OnDrop(DropTaskCommand))
            {
                // The rows in the order they show: the dragged one left out, the gap in its place.
                for (int shown = 0, at = 0; shown < _order.Length; shown++)
                {
                    if (shown == gap)
                    {
                        ui.DropGap(key: 99, radius: 10);
                        continue;
                    }

                    if (_order[at] == dragged)
                    {
                        at++;
                    }

                    TaskRow(ui, theme, at, shown);
                    at++;
                }
            }

            using (ui.Column(key: 2, gap: 10, width: 320))
            {
                ui.Text(
                    "The list is the drop target. Drag.Slot says where the row would land, from the rows' own " +
                    "sizes, and DropGap draws the gap there. The row and its Lifted preview share a Morph key, " +
                    "so it lifts out of the list and settles back in.",
                    key: 1,
                    fontSize: Look.Small,
                    textColor: theme.MutedText,
                    wrap: true,
                    lineHeight: 1.4f);
                if (_taskMoved >= 0)
                {
                    int place = Array.IndexOf(_order, _taskMoved) + 1;
                    ui.Text(
                        $"Moved “{TaskNames[_taskMoved]}” to place {place}.",
                        key: 2,
                        fontSize: Look.Small,
                        wrap: true);
                }

                ui.Button(ResetTasksCommand, "Put them back", key: 3, alignSelf: Align.Start);
            }
        }
    }

    private void TaskRow(Ui<Command> ui, Theme theme, int at, int shown)
    {
        int id = _order[at];
        ColorF fill = _taskMoved == id ? theme.Accent.WithAlpha(0.10f) : ColorF.Transparent;
        using (ui.Row(
            key: 100 + id,
            role: Role.Option,
            label: TaskNames[id],
            fillWidth: true,
            height: RowHeight,
            padding: (10, 0),
            gap: 10,
            alignItems: Align.Center,
            radius: 10,
            fill: fill,
            morph: 9000 + id,
            cursor: PointerCursor.Grab)
            .Draggable(TaskPayload + id, DragAxis.Vertical)
            .OnKey(_taskKey, TaskKeyCommand(at))
            .Focusable())
        {
            Grip(ui, 1, theme.MutedText.WithAlpha(0.7f));
            ui.Text(TaskNames[id], key: 2, grow: true, ellipsis: true);
            ui.Text($"{shown + 1}", key: 3, fontSize: Look.Small, textColor: theme.MutedText);
        }
    }

    // Six dots: the grip a row is held by, two columns of three.
    private static void Grip(Ui<Command> ui, int key, ColorF colour)
    {
        using (ui.Column(key: key, width: 10, height: 16, role: Role.Decoration))
        {
            for (int dot = 0; dot < 6; dot++)
            {
                int column = dot % 2;
                int row = dot / 2;
                ui.Box(key: dot + 1, size: 4, radius: 2, fill: colour, absolute: (column * 6, row * 6));
            }
        }
    }

    // Files dropped into groups. One file is locked and doesn't drag; the archive is closed and takes nothing.
    private void SortCard(Ui<Command> ui, int key)
    {
        Theme theme = ui.Theme;
        int right = 0;
        int placed = 0;
        for (int i = 0; i < SortFiles.Length; i++)
        {
            if (_fileBucket[i] >= 0)
            {
                placed++;
            }

            if (_fileBucket[i] == SortKinds[i])
            {
                right++;
            }
        }

        using (Card(ui, key, "Between groups",
            "Drop each file in its group. The group under the drag lights up. A disabled source doesn't drag, and " +
            "a disabled target takes nothing: the contract is locked, and the archive is closed."))
        {
            bool overTray = ui.IsDragOver(DropInTrayCommand) && DraggingIn(FilePayload, SortFiles.Length);
            ColorF trayBorder = overTray ? theme.Accent : theme.Border;
            using (ui.Row(
                key: 1,
                role: Role.Group,
                label: "Unsorted",
                fillWidth: true,
                minHeight: 64,
                padding: 12,
                gap: 8,
                wrapItems: true,
                alignItems: Align.Center,
                radius: Look.ControlRadius,
                fill: StageFill(theme),
                border: (1, trayBorder)).OnDrop(DropInTrayCommand))
            {
                if (placed == SortFiles.Length)
                {
                    ui.Text("Nothing left to sort.", key: 99, fontSize: Look.Small, textColor: theme.MutedText);
                }

                for (int i = 0; i < SortFiles.Length; i++)
                {
                    if (_fileBucket[i] < 0)
                    {
                        FileChip(ui, i, theme);
                    }
                }
            }

            using (ui.Row(key: 2, gap: 12).WrapItems(balance: true))
            {
                for (int bucket = 0; bucket < BucketNames.Length; bucket++)
                {
                    Bucket(ui, theme, bucket);
                }
            }

            using (ui.Row(key: 3, gap: 16, alignItems: Align.Center))
            {
                if (placed == 0)
                {
                    ui.Text("Seven files to sort.", key: 1, fontSize: Look.Small, textColor: theme.MutedText);
                }
                else
                {
                    ColorF scoreColor = right == placed ? theme.Success : theme.MutedText;
                    ui.Text(
                        $"{right} of {placed} in the right group.",
                        key: 1,
                        fontSize: Look.Small,
                        textColor: scoreColor);
                }

                ui.Button(ResetFilesCommand, "Start again", key: 2);
            }
        }
    }

    private void Bucket(Ui<Command> ui, Theme theme, int bucket)
    {
        bool closed = bucket == ArchiveBucket;
        Command drop = DropInBucketCommand(bucket);
        bool over = ui.IsDragOver(drop) && DraggingIn(FilePayload, SortFiles.Length);
        ColorF fill = over ? theme.Accent.WithAlpha(0.12f) : StageFill(theme);
        float borderWidth = over ? 2 : 1;
        ColorF border = over ? theme.Accent : theme.Border;
        ColorF iconColor = closed ? theme.MutedText : theme.AccentText;
        using (ui.Column(
            key: bucket + 1,
            role: Role.Group,
            label: BucketNames[bucket],
            width: 212,
            minHeight: 150,
            padding: 12,
            gap: 8,
            radius: Look.ControlRadius,
            fill: fill,
            border: (borderWidth, border),
            disabled: closed).OnDrop(drop))
        {
            using (ui.Row(key: 1, gap: 8, alignItems: Align.Center))
            {
                ui.Icon(BucketIcons[bucket], key: 1, role: Role.Decoration, size: 16, textColor: iconColor);
                ui.Text(BucketNames[bucket], key: 2, bold: true, grow: true);
                if (closed)
                {
                    ui.Text("Closed", key: 3, fontSize: Look.Caption, textColor: theme.MutedText);
                }
            }

            using (ui.Row(key: 2, gap: 6, wrapItems: true))
            {
                for (int i = 0; i < SortFiles.Length; i++)
                {
                    if (_fileBucket[i] == bucket)
                    {
                        FileChip(ui, i, theme);
                    }
                }
            }
        }
    }

    private void FileChip(Ui<Command> ui, int file, Theme theme)
    {
        bool locked = file == SortFiles.Length - 1;
        float opacity = Dragging(FilePayload + file) ? 0.35f : 1;
        PointerCursor cursor = locked ? PointerCursor.NotAllowed : PointerCursor.Grab;
        using (ui.Row(
            key: 10 + file,
            role: Role.Option,
            label: SortFiles[file],
            height: 32,
            padding: (10, 0),
            gap: 6,
            alignItems: Align.Center,
            radius: 16,
            fill: theme.RaisedSurface,
            border: (1, theme.Border),
            opacity: opacity,
            disabled: locked,
            morph: 8100 + file,
            cursor: cursor).Draggable(FilePayload + file))
        {
            ui.Icon(BucketIcons[SortKinds[file]], key: 1, size: 14, textColor: theme.MutedText, role: Role.Decoration);
            ui.Text(SortFiles[file], key: 2, fontSize: Look.Small);
            if (locked)
            {
                ui.Text("locked", key: 3, fontSize: Look.Caption, textColor: theme.MutedText);
            }
        }
    }

    // Stickers dragged from a tray onto a board, placed where they're let go. On the board they drag again;
    // dropped on the bin, they go.
    private void BoardCard(Ui<Command> ui, int key)
    {
        Theme theme = ui.Theme;
        using (Card(ui, key, "Place it anywhere",
            "Drag a sticker onto the board. Drag.TargetPoint less Drag.Grab is where its corner lands, so it stays " +
            "under the spot you held. Stickers on the board move the same way; drop one on the bin to take it off."))
        using (ui.Row(key: 1, gap: 20, wrapItems: true, alignItems: Align.Start))
        {
            bool stickerDragged = DraggingIn(NewStickerPayload, 4) || DraggingIn(StickerPayload, MaxStickers);
            bool overBoard = ui.IsDragOver(DropOnBoardCommand) && stickerDragged;
            float boardBorderWidth = overBoard ? 2 : 1;
            ColorF boardBorder = overBoard ? theme.Accent : theme.Border;
            using (ui.Column(
                key: 1,
                role: Role.Group,
                label: "Board",
                width: BoardWidth,
                height: BoardHeight,
                radius: Look.ControlRadius,
                fill: StageFill(theme),
                border: (boardBorderWidth, boardBorder),
                clip: true).OnDrop(DropOnBoardCommand))
            {
                if (_stickers == 0)
                {
                    ui.Text(
                        "Drop stickers here.",
                        key: 99,
                        fillWidth: true,
                        textAlign: TextAlign.Center,
                        fontSize: Look.Small,
                        textColor: theme.MutedText,
                        absolute: (0, BoardHeight / 2 - 10));
                }

                for (int sticker = 0; sticker < _stickers; sticker++)
                {
                    int payload = StickerPayload + sticker;
                    float stickerX = _stickerX[sticker];
                    float stickerY = _stickerY[sticker];
                    Sticker(ui, 1 + sticker, _stickerKind[sticker], payload, theme, true, stickerX, stickerY);
                }
            }

            using (ui.Column(key: 2, gap: 14))
            {
                using (ui.Row(key: 1, gap: 10))
                {
                    for (int icon = 0; icon < StickerIcons.Length; icon++)
                    {
                        Sticker(ui, 1 + icon, icon, NewStickerPayload + icon, theme, false, 0, 0);
                    }
                }

                Bin(ui, theme);
                if (_stickers == MaxStickers)
                {
                    ui.Text(
                        "The board is full: it holds twelve.",
                        key: 3,
                        fontSize: Look.Small,
                        textColor: theme.MutedText);
                }
                else
                {
                    ui.Text(
                        $"{_stickers} of {MaxStickers} on the board.",
                        key: 3,
                        fontSize: Look.Small,
                        textColor: theme.MutedText);
                }

                ui.Button(ClearBoardCommand, "Clear the board", key: 4, alignSelf: Align.Start);
            }
        }
    }

    private void Bin(Ui<Command> ui, Theme theme)
    {
        bool overBin = ui.IsDragOver(DropInBinCommand) && DraggingIn(StickerPayload, MaxStickers);
        ColorF fill = overBin ? theme.Error.WithAlpha(0.14f) : ColorF.Transparent;
        float borderWidth = overBin ? 2 : 1;
        ColorF border = overBin ? theme.Error : theme.Border;
        ColorF iconColor = overBin ? theme.Error : theme.MutedText;
        using (ui.Column(
            key: 2,
            role: Role.Group,
            label: "Bin",
            width: 4 * StickerSize + 30,
            height: 96,
            gap: 6,
            center: true,
            radius: Look.ControlRadius,
            fill: fill,
            border: (borderWidth, border)).OnDrop(DropInBinCommand))
        {
            ui.Icon(Look.Trash, key: 1, role: Role.Decoration, size: 22, textColor: iconColor);
            ui.Text("Bin", key: 2, fontSize: Look.Small, textColor: theme.MutedText);
        }
    }

    private void Sticker(Ui<Command> ui, int key, int kind, int payload, Theme theme, bool placed, float x, float y)
    {
        float opacity = Dragging(payload) ? 0.3f : 1;
        using (Element<Command> sticker = ui.Column(
            key: key,
            role: Role.Image,
            label: StickerNames[kind],
            size: StickerSize,
            center: true,
            radius: StickerSize / 2,
            fill: StickerColors[kind],
            opacity: opacity,
            shadow: new BoxShadow(0, 3, 8, new ColorF(0, 0, 0, 0.18f)),
            cursor: PointerCursor.Grab).Draggable(payload))
        {
            if (placed)
            {
                sticker.Absolute(x, y);
            }
            else
            {
                sticker.Tooltip(StickerNames[kind]);
            }

            ui.Icon(StickerIcons[kind], key: 1, size: 24, textColor: ColorF.White, role: Role.Decoration);
        }
    }

    // Not drag and drop: OnDrag hands the element the pointer while it's held, for things that move themselves.
    private void SwipeCard(Ui<Command> ui, int key)
    {
        Theme theme = ui.Theme;
        using (Card(ui, key, "Swipe it away",
            "OnDrag gives an element the pointer from press to release, with how far it has gone. A notice follows " +
            "the pointer while held, snapping to it; let go past a third of its width and it flies off, short of " +
            "that and it springs back."))
        {
            int left = 0;
            using (ui.Column(key: 1, width: SwipeWidth))
            {
                for (int i = 0; i < SwipeTitles.Length; i++)
                {
                    if (!_gone[i])
                    {
                        left++;
                    }

                    SwipeNotice(ui, theme, i);
                }
            }

            using (ui.Row(key: 2, gap: 16, alignItems: Align.Center))
            {
                if (left == 0)
                {
                    ui.Text("All clear.", key: 1, fontSize: Look.Small, textColor: theme.MutedText);
                }
                else
                {
                    ui.Text($"{left} left.", key: 1, fontSize: Look.Small, textColor: theme.MutedText);
                }

                ui.Button(ResetSwipesCommand, "Bring them back", key: 2);
            }
        }
    }

    private void SwipeNotice(Ui<Command> ui, Theme theme, int notice)
    {
        float x = _swipeX[notice];
        float slotHeight = _gone[notice] ? 0 : 76;
        // It fades as it goes, to a fifth at its width away; gone, it's invisible.
        float opacity = 0;
        if (!_gone[notice])
        {
            opacity = Math.Max(0.2f, 1 - Math.Abs(x) / SwipeWidth);
        }

        var shadow = new ColorF(0, 0, 0, theme.IsDark ? 0.3f : 0.06f);
        PointerCursor cursor = _swipeHeld[notice] ? PointerCursor.Grabbing : PointerCursor.Grab;
        using (ui.Column(key: notice + 1, fillWidth: true, height: slotHeight))
        {
            using (Element<Command> card = ui.Row(
                key: 1,
                role: Role.Group,
                label: SwipeLabels[notice],
                width: SwipeWidth,
                height: 68,
                padding: (14, 0),
                gap: 12,
                alignItems: Align.Center,
                radius: 14,
                fill: theme.RaisedSurface,
                border: (1, theme.Border),
                opacity: opacity,
                absolute: (0, 0),
                shadow: new BoxShadow(0, 2, 6, shadow),
                cursor: cursor)
                .Translate(x, 0)
                .OnDrag(_swipe[notice], SwipeCommand(notice))
                .OnKey(_swipeKey, SwipeKeyCommand(notice))
                .Focusable())
            {
                ui.Box(key: 1, size: 36, radius: 18, fill: NoticeColors[notice], role: Role.Decoration);
                using (ui.Column(key: 2, grow: true, gap: 2))
                {
                    ui.Text(SwipeTitles[notice], key: 1, bold: true, ellipsis: true);
                    ui.Text(
                        SwipeTexts[notice],
                        key: 2,
                        fontSize: Look.Small,
                        textColor: theme.MutedText,
                        ellipsis: true);
                }
            }
        }
    }

    // Files and text from a file manager, a browser or an editor.
    private void OtherAppsCard(Ui<Command> ui, int key)
    {
        Theme theme = ui.Theme;
        const int MaxFilesShown = 6;
        using (Card(ui, key, "From other apps",
            "OnFileDrop takes files and text dragged in from another app: a file manager, a browser, an editor. " +
            "Drag.Files and Drag.Text hold what came while the drop is handled."))
        {
            bool over = ui.IsDragOver(DropFilesCommand);
            ColorF fill = over ? theme.Accent.WithAlpha(0.12f) : StageFill(theme);
            float borderWidth = over ? 2 : 1;
            ColorF border = over ? theme.Accent : theme.Border;
            ColorF iconColor = over ? theme.AccentText : theme.MutedText;
            using (ui.Column(
                key: 1,
                role: Role.Group,
                label: "Drop files or text here",
                fillWidth: true,
                minHeight: 150,
                padding: 18,
                gap: 8,
                center: true,
                radius: Look.ControlRadius,
                fill: fill,
                border: (borderWidth, border)).OnFileDrop(DropFilesCommand))
            {
                ui.Icon(Look.Open, key: 1, size: 26, textColor: iconColor, role: Role.Decoration);
                if (over)
                {
                    ui.Text("Let go to drop it here.", key: 2, bold: true);
                }
                else if (_droppedFiles.Count == 0 && _droppedText is null)
                {
                    ui.Text("Drop files or text here.", key: 2, bold: true);
                }
                else if (_droppedText is not null)
                {
                    ui.Text("Text dropped:", key: 2, bold: true);
                }
                else if (_droppedFiles.Count == 1)
                {
                    ui.Text("One file dropped:", key: 2, bold: true);
                }
                else
                {
                    ui.Text($"{_droppedFiles.Count} files dropped:", key: 2, bold: true);
                }

                if (_droppedText is not null)
                {
                    ui.Text(
                        _droppedText,
                        key: 3,
                        maxWidth: 560,
                        fontSize: Look.Small,
                        textColor: theme.MutedText,
                        textAlign: TextAlign.Center,
                        wrap: true);
                }

                for (int i = 0; i < _droppedFiles.Count && i < MaxFilesShown; i++)
                {
                    ui.Text(
                        _droppedFiles[i],
                        key: 10 + i,
                        maxWidth: 560,
                        fontSize: Look.Small,
                        textColor: theme.MutedText,
                        ellipsis: true);
                }

                if (_droppedFiles.Count > MaxFilesShown)
                {
                    ui.Text(
                        $"and {_droppedFiles.Count - MaxFilesShown} more.",
                        key: 20,
                        fontSize: Look.Small,
                        textColor: theme.MutedText);
                }
            }

            if (_droppedFiles.Count > 0 || _droppedText is not null)
            {
                ui.Button(ClearFilesCommand, "Clear", key: 2, alignSelf: Align.Start);
            }
        }
    }

    // A file and a line of text dragged out to another app. The system draws the drag from the first few px.
    private void ToOtherAppsCard(Ui<Command> ui, int key)
    {
        Theme theme = ui.Theme;
        using (Card(ui, key, "To other apps",
            "BeginDragOut hands a held drag to the system, which carries files or text to another app: a file " +
            "manager, an editor, a mail. Drag one out, or onto the box above, which takes it as any app's drop."))
        {
            using (ui.Row(key: 1, gap: 10, wrap: true))
            {
                for (int chip = 0; chip < OutNames.Length; chip++)
                {
                    VectorPath icon = chip == 0 ? Look.Doc : Look.TextIcon;
                    using (ui.Row(
                        key: 10 + chip,
                        role: Role.Group,
                        label: OutNames[chip],
                        height: 32,
                        padding: (12, 0),
                        gap: 6,
                        alignItems: Align.Center,
                        radius: 16,
                        fill: theme.RaisedSurface,
                        border: (1, theme.Border),
                        cursor: PointerCursor.Grab).OnDrag(_outDrag[chip], DragOutCommand(chip)))
                    {
                        ui.Icon(icon, key: 1, size: 14, textColor: theme.MutedText, role: Role.Decoration);
                        ui.Text(OutNames[chip], key: 2, fontSize: Look.Small);
                    }
                }
            }

            if (!ui.CanDragOut)
            {
                // Asked before the drag, so a file manager needn't prepare files the system can't take.
                ui.Text("This system can't drag out to other apps yet.", key: 3, fontSize: Look.Small,
                    textColor: theme.MutedText);
            }
            else if (_outcome.Length > 0)
            {
                ui.Text(_outcome, key: 2, fontSize: Look.Small, textColor: theme.MutedText);
            }
        }
    }

    // What follows the pointer: a copy of the row, chip or sticker, a little lifted.
    private void DragPreviewFor(Ui<Command> ui)
    {
        if (!drag.Active || drag.External)
        {
            return;
        }

        Theme theme = ui.Theme;
        long payload = drag.Payload;
        if (PayloadIn(payload, TaskPayload, TaskNames.Length))
        {
            // Lifted: a solid card, a little larger, on a soft shadow, with the grip in the accent.
            int id = (int)(payload - TaskPayload);
            using (ui.DragPreview(key: 900))
            using (ui.Row(
                key: 1,
                width: drag.SourceSize.X,
                height: drag.SourceSize.Y,
                padding: (10, 0),
                gap: 10,
                alignItems: Align.Center,
                radius: 10,
                fill: theme.RaisedSurface).Lifted().Morph(9000 + id))
            {
                Grip(ui, 1, theme.Accent);
                ui.Text(TaskNames[id], key: 2, grow: true, ellipsis: true, bold: true);
            }
        }
        else if (PayloadIn(payload, FilePayload, SortFiles.Length))
        {
            int file = (int)(payload - FilePayload);
            var shadow = new ColorF(0, 0, 0, theme.IsDark ? 0.45f : 0.18f);
            using (ui.DragPreview(key: 901))
            using (ui.Row(
                key: 1,
                height: 32,
                padding: (10, 0),
                gap: 6,
                alignItems: Align.Center,
                radius: 16,
                fill: theme.RaisedSurface,
                border: (1, theme.Accent),
                shadow: new BoxShadow(0, 8, 18, shadow)))
            {
                ui.Icon(BucketIcons[SortKinds[file]], key: 1, size: 14, textColor: theme.AccentText);
                ui.Text(SortFiles[file], key: 2, fontSize: Look.Small);
            }
        }
        else if (PayloadIn(payload, NewStickerPayload, 4) || PayloadIn(payload, StickerPayload, MaxStickers))
        {
            int kind;
            if (payload >= StickerPayload)
            {
                kind = _stickerKind[(int)(payload - StickerPayload)]; // one on the board: its kind
            }
            else
            {
                kind = (int)(payload - NewStickerPayload); // one from the tray: the tray's order is the kinds'
            }

            using (ui.DragPreview(key: 902))
            using (ui.Column(
                key: 1,
                size: StickerSize,
                center: true,
                radius: StickerSize / 2,
                fill: StickerColors[kind],
                shadow: new BoxShadow(0, 10, 20, new ColorF(0, 0, 0, 0.3f))).Scale(1.08f))
            {
                ui.Icon(StickerIcons[kind], key: 1, size: 24, textColor: ColorF.White);
            }
        }
    }

    // The drop lands where the gap was.
    [Command]
    private void DropTask()
    {
        long payload = drag.Payload;
        if (PayloadIn(payload, TaskPayload, TaskNames.Length))
        {
            MoveTask((int)(payload - TaskPayload), drag.Slot);
        }
    }

    [Command]
    private void TaskKey(int at)
    {
        if (_taskKey.Is(Keys.Up, KeyModifiers.Alt) && at > 0)
        {
            MoveTask(_order[at], at - 1);
        }
        else if (_taskKey.Is(Keys.Down, KeyModifiers.Alt) && at < _order.Length - 1)
        {
            MoveTask(_order[at], at + 1);
        }
        else
        {
            _taskKey.Handled = false;
        }
    }

    [Command]
    private void ResetTasks()
    {
        for (int i = 0; i < _order.Length; i++)
        {
            _order[i] = i;
        }

        _taskMoved = -1;
    }

    [Command]
    private void DropInBucket(int bucket)
    {
        long payload = drag.Payload;
        if (PayloadIn(payload, FilePayload, SortFiles.Length))
        {
            _fileBucket[payload - FilePayload] = bucket;
        }
    }

    [Command]
    private void DropInTray()
    {
        long payload = drag.Payload;
        if (PayloadIn(payload, FilePayload, SortFiles.Length))
        {
            _fileBucket[payload - FilePayload] = -1;
        }
    }

    [Command]
    private void ResetFiles() => Array.Fill(_fileBucket, -1);

    [Command]
    private void DropOnBoard()
    {
        long payload = drag.Payload;
        // Where the sticker's corner lands, kept on the board.
        float x = Math.Clamp(drag.TargetPoint.X - drag.Grab.X, 0, BoardWidth - StickerSize);
        float y = Math.Clamp(drag.TargetPoint.Y - drag.Grab.Y, 0, BoardHeight - StickerSize);
        if (PayloadIn(payload, StickerPayload, _stickers))
        {
            _stickerX[payload - StickerPayload] = x;
            _stickerY[payload - StickerPayload] = y;
        }
        else if (PayloadIn(payload, NewStickerPayload, 4) && _stickers < MaxStickers)
        {
            _stickerKind[_stickers] = (int)(payload - NewStickerPayload);
            _stickerX[_stickers] = x;
            _stickerY[_stickers] = y;
            _stickers++;
        }
    }

    [Command]
    private void DropInBin()
    {
        long payload = drag.Payload;
        if (!PayloadIn(payload, StickerPayload, _stickers))
        {
            return;
        }

        // The ones after it move down a place, keeping their order.
        for (int sticker = (int)(payload - StickerPayload); sticker < _stickers - 1; sticker++)
        {
            _stickerX[sticker] = _stickerX[sticker + 1];
            _stickerY[sticker] = _stickerY[sticker + 1];
            _stickerKind[sticker] = _stickerKind[sticker + 1];
        }

        _stickers--;
    }

    [Command]
    private void ClearBoard() => _stickers = 0;

    [Command]
    private void Swipe(int notice)
    {
        PointerDrag swipe = _swipe[notice];
        if (_gone[notice])
        {
            return;
        }

        if (swipe.Phase == DragPhase.Up)
        {
            _swipeHeld[notice] = false;
            if (Math.Abs(swipe.Travel.X) > SwipeDismissAt)
            {
                Dismiss(notice, swipe.Travel.X);
            }
            else
            {
                _swipeX[notice] = 0;
            }
        }
        else
        {
            _swipeHeld[notice] = true;
            _swipeX[notice] = swipe.Travel.X;
        }
    }

    [Command]
    private void SwipeKey(int notice)
    {
        if (_swipeKey.Is(Keys.Delete) || _swipeKey.Is(Keys.Backspace))
        {
            Dismiss(notice, 1);
        }
        else
        {
            _swipeKey.Handled = false;
        }
    }

    [Command]
    private void ResetSwipes()
    {
        for (int i = 0; i < _gone.Length; i++)
        {
            _gone[i] = false;
            _swipeX[i] = 0;
            _swipeHeld[i] = false;
        }
    }

    [Command]
    private void DropFiles()
    {
        _droppedFiles.Clear();
        _droppedText = drag.Text;
        for (int i = 0; i < drag.Files.Count; i++)
        {
            _droppedFiles.Add(drag.Files[i]);
        }
    }

    [Command]
    private void DragOut(UiContext ui, int chip)
    {
        PointerDrag held = _outDrag[chip];
        if (held.Phase == DragPhase.Down)
        {
            _draggingOut = false;
            return;
        }

        if (_draggingOut || held.Phase != DragPhase.Move || held.Travel.Length() < DragOutDistance)
        {
            return;
        }

        DragOutData data;
        if (chip == 0)
        {
            // A real file for the target to copy: a note written to the temporary folder as the drag starts.
            string folder = Path.Combine(Path.GetTempPath(), "gpu-cs-gallery");
            string note = Path.Combine(folder, OutNames[0]);
            if (!ui.IsHeadless)
            {
                Directory.CreateDirectory(folder);
                File.WriteAllText(note, OutText + "\n");
            }

            data = DragOutData.FromFiles(note);
        }
        else
        {
            data = DragOutData.FromText(OutText);
        }

        _draggingOut = app.DragOut(ui, data, DraggedOutCommand);
        _outcome = _draggingOut ? "" : "This platform can't drag out to other apps yet.";
    }

    [Command]
    private void DraggedOut()
    {
        _draggingOut = false;
        _outcome = app.DragOutAnswer switch
        {
            DragOutResult.Copied => "The other app took a copy.",
            DragOutResult.Moved => "The other app moved it.",
            _ => "Nothing took it.",
        };
    }

    [Command]
    private void ClearFiles()
    {
        _droppedFiles.Clear();
        _droppedText = null;
    }

    private void Dismiss(int notice, float direction)
    {
        _gone[notice] = true;
        _swipeX[notice] = direction < 0 ? -SwipeFlyTo : SwipeFlyTo;
    }

    // Moves a task to place `to`.
    private void MoveTask(int id, int to)
    {
        if (to < 0)
        {
            return;
        }

        Reorder.Move(_order.AsSpan(), Array.IndexOf(_order, id), to);
        _taskMoved = id;
    }
}
