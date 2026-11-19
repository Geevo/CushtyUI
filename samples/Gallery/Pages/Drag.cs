// Drag and drop: reordering a list, moving things between groups, placing them anywhere, swiping one away
// with a pointer drag, and taking files and text from other apps. A drag carries a number the app picks; the
// app decides what a drop means.

using GpuCs;
using GpuCs.Desktop;
using GpuCs.Imaging;
using GpuCs.Platform;
using GpuCs.Text;
using GpuCs.UI;

public sealed partial class GalleryApp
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

    private void DragPage(Ui<Command> ui)
    {
        Header(ui, "COMPONENTS", "Drag and drop",
            "Draggable makes a source that carries a number of your choosing, and OnDrop a target. The app is told " +
            "what was dropped where, and draws the preview, the highlight and the insertion line itself.");
        ReorderCard(ui, 2);
        SortCard(ui, 3);
        BoardCard(ui, 4);
        SwipeCard(ui, 5);
        OtherAppsCard(ui, 6);
        DragPreviewFor(ui);
    }

    private bool Dragging(long payload) => Drag.Active && !Drag.External && Drag.Payload == payload;

    private bool DraggingIn(int first, int count)
    {
        return Drag.Active && !Drag.External && PayloadIn(Drag.Payload, first, count);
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
        using (ui.Row().Key(1).Gap(28).WrapItems().AlignItems(Align.Start).Begin())
        {
            int dragged = -1;
            if (DraggingIn(TaskPayload, TaskNames.Length))
                dragged = (int)(Drag.Payload - TaskPayload);
            int gap = -1;
            if (dragged >= 0)
                gap = ui.DropSlot(new Msg(Act.DragListDrop), Array.IndexOf(_order, dragged));
            using (ui.Column().Key(1).Role(Role.List).Label("Today")
                .Width(380).Height(264).Scroll().Scrollbars()
                .Radius(Look.ControlRadius).Fill(StageFill(theme)).Border(1, theme.Border)
                .Begin())
            using (ui.Column().Key(1).FillWidth().Padding(ListPad).OnDrop(new Msg(Act.DragListDrop)).Begin())
            {
                // The rows in the order they show: the dragged one left out, the gap in its place.
                for (int shown = 0, at = 0; shown < _order.Length; shown++)
                {
                    if (shown == gap)
                    {
                        ui.DropGap().Key(99).Radius(10);
                        continue;
                    }
                    if (_order[at] == dragged)
                        at++;
                    TaskRow(ui, theme, at, shown);
                    at++;
                }
            }
            using (ui.Column().Key(2).Gap(10).Width(320).Begin())
            {
                ui.Text("The list is the drop target. Drag.Slot says where the row would land, from the rows' own " +
                        "sizes, and DropGap draws the gap there. The row and its Lifted preview share a Morph key, " +
                        "so it lifts out of the list and settles back in.")
                    .Key(1).FontSize(Look.Small).TextColor(theme.MutedText).Wrap().LineHeight(1.4f);
                if (_taskMoved >= 0)
                {
                    int place = Array.IndexOf(_order, _taskMoved) + 1;
                    ui.Text($"Moved “{TaskNames[_taskMoved]}” to place {place}.").Key(2).FontSize(Look.Small).Wrap();
                }
                ui.Button(new Msg(Act.DragListReset), "Put them back").Key(3).AlignSelf(Align.Start);
            }
        }
    }

    private void TaskRow(Ui<Command> ui, Theme theme, int at, int shown)
    {
        int id = _order[at];
        ColorF fill = _taskMoved == id ? theme.Accent.WithAlpha(0.10f) : ColorF.Transparent;
        using (ui.Row().Key(100 + id).Role(Role.Option).Label(TaskNames[id])
            .FillWidth().Height(RowHeight).Padding(10, 0).Gap(10).AlignItems(Align.Center)
            .Radius(10).Fill(fill).Morph(9000 + id)
            .Draggable(TaskPayload + id, DragAxis.Vertical).OnKey(_taskKey, new Msg(Act.DragRowKey, at)).Focusable()
            .Cursor(PointerCursor.Grab)
            .Begin())
        {
            Grip(ui, 1, theme.MutedText.WithAlpha(0.7f));
            ui.Text(TaskNames[id]).Key(2).Grow().Ellipsis();
            ui.Text($"{shown + 1}").Key(3).FontSize(Look.Small).TextColor(theme.MutedText);
        }
    }

    // Six dots: the grip a row is held by, two columns of three.
    private static void Grip(Ui<Command> ui, int key, ColorF colour)
    {
        using (ui.Box().Key(key).Size(10, 16).Role(Role.Decoration).Begin())
        {
            for (int dot = 0; dot < 6; dot++)
            {
                int column = dot % 2;
                int row = dot / 2;
                ui.Box().Key(dot + 1).Absolute(column * 6, row * 6).Size(4, 4).Radius(2).Fill(colour);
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
                placed++;
            if (_fileBucket[i] == SortKinds[i])
                right++;
        }
        using (Card(ui, key, "Between groups",
            "Drop each file in its group. The group under the drag lights up. A disabled source doesn't drag, and " +
            "a disabled target takes nothing: the contract is locked, and the archive is closed."))
        {
            bool overTray = ui.IsDragOver(new Msg(Act.DragTray)) && DraggingIn(FilePayload, SortFiles.Length);
            ColorF trayBorder = overTray ? theme.Accent : theme.Border;
            using (ui.Row().Key(1).Role(Role.Group).Label("Unsorted")
                .FillWidth().MinHeight(64).Padding(12).Gap(8).WrapItems().AlignItems(Align.Center)
                .Radius(Look.ControlRadius).Fill(StageFill(theme)).Border(1, trayBorder)
                .OnDrop(new Msg(Act.DragTray))
                .Begin())
            {
                if (placed == SortFiles.Length)
                    ui.Text("Nothing left to sort.").Key(99).FontSize(Look.Small).TextColor(theme.MutedText);
                for (int i = 0; i < SortFiles.Length; i++)
                {
                    if (_fileBucket[i] < 0)
                        FileChip(ui, i, theme);
                }
            }
            using (ui.Row().Key(2).Gap(12).WrapItems(balance: true).Begin())
            {
                for (int bucket = 0; bucket < BucketNames.Length; bucket++)
                    Bucket(ui, theme, bucket);
            }
            using (ui.Row().Key(3).Gap(16).AlignItems(Align.Center).Begin())
            {
                if (placed == 0)
                {
                    ui.Text("Seven files to sort.").Key(1).FontSize(Look.Small).TextColor(theme.MutedText);
                }
                else
                {
                    ColorF scoreColor = right == placed ? theme.Success : theme.MutedText;
                    ui.Text($"{right} of {placed} in the right group.")
                        .Key(1).FontSize(Look.Small).TextColor(scoreColor);
                }
                ui.Button(new Msg(Act.DragSortReset), "Start again").Key(2);
            }
        }
    }

    private void Bucket(Ui<Command> ui, Theme theme, int bucket)
    {
        bool closed = bucket == ArchiveBucket;
        var msg = new Msg(Act.DragBucket, bucket);
        bool over = ui.IsDragOver(msg) && DraggingIn(FilePayload, SortFiles.Length);
        ColorF fill = over ? theme.Accent.WithAlpha(0.12f) : StageFill(theme);
        float borderWidth = over ? 2 : 1;
        ColorF border = over ? theme.Accent : theme.Border;
        ColorF iconColor = closed ? theme.MutedText : theme.AccentText;
        using (ui.Column().Key(bucket + 1).Role(Role.Group).Label(BucketNames[bucket])
            .Width(212).MinHeight(150).Padding(12).Gap(8)
            .Radius(Look.ControlRadius).Fill(fill).Border(borderWidth, border)
            .OnDrop(msg).Disabled(closed)
            .Begin())
        {
            using (ui.Row().Key(1).Gap(8).AlignItems(Align.Center).Begin())
            {
                ui.Icon(BucketIcons[bucket]).Key(1).Role(Role.Decoration).Size(16, 16).TextColor(iconColor);
                ui.Text(BucketNames[bucket]).Key(2).Bold().Grow();
                if (closed)
                    ui.Text("Closed").Key(3).FontSize(Look.Caption).TextColor(theme.MutedText);
            }
            using (ui.Row().Key(2).Gap(6).WrapItems().Begin())
            {
                for (int i = 0; i < SortFiles.Length; i++)
                {
                    if (_fileBucket[i] == bucket)
                        FileChip(ui, i, theme);
                }
            }
        }
    }

    private void FileChip(Ui<Command> ui, int file, Theme theme)
    {
        bool locked = file == SortFiles.Length - 1;
        float opacity = Dragging(FilePayload + file) ? 0.35f : 1;
        PointerCursor cursor = locked ? PointerCursor.NotAllowed : PointerCursor.Grab;
        using (ui.Row().Key(10 + file).Role(Role.Option).Label(SortFiles[file])
            .Height(32).Padding(10, 0).Gap(6).AlignItems(Align.Center)
            .Radius(16).Fill(theme.RaisedSurface).Border(1, theme.Border).Opacity(opacity)
            .Draggable(FilePayload + file).Disabled(locked).Morph(8100 + file).Cursor(cursor)
            .Begin())
        {
            ui.Icon(BucketIcons[SortKinds[file]]).Key(1).Size(14, 14).TextColor(theme.MutedText).Role(Role.Decoration);
            ui.Text(SortFiles[file]).Key(2).FontSize(Look.Small);
            if (locked)
                ui.Text("locked").Key(3).FontSize(Look.Caption).TextColor(theme.MutedText);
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
        using (ui.Row().Key(1).Gap(20).WrapItems().AlignItems(Align.Start).Begin())
        {
            bool stickerDragged = DraggingIn(NewStickerPayload, 4) || DraggingIn(StickerPayload, MaxStickers);
            bool overBoard = ui.IsDragOver(new Msg(Act.DragBoard)) && stickerDragged;
            float boardBorderWidth = overBoard ? 2 : 1;
            ColorF boardBorder = overBoard ? theme.Accent : theme.Border;
            using (ui.Box().Key(1).Role(Role.Group).Label("Board")
                .Size(BoardWidth, BoardHeight)
                .Radius(Look.ControlRadius).Fill(StageFill(theme)).Border(boardBorderWidth, boardBorder).Clip()
                .OnDrop(new Msg(Act.DragBoard))
                .Begin())
            {
                if (_stickers == 0)
                {
                    ui.Text("Drop stickers here.").Key(99)
                        .Absolute(0, BoardHeight / 2 - 10).FillWidth()
                        .TextAlign(TextAlign.Center).FontSize(Look.Small).TextColor(theme.MutedText);
                }
                for (int sticker = 0; sticker < _stickers; sticker++)
                {
                    int payload = StickerPayload + sticker;
                    float stickerX = _stickerX[sticker];
                    float stickerY = _stickerY[sticker];
                    Sticker(ui, 1 + sticker, _stickerKind[sticker], payload, theme, true, stickerX, stickerY);
                }
            }
            using (ui.Column().Key(2).Gap(14).Begin())
            {
                using (ui.Row().Key(1).Gap(10).Begin())
                {
                    for (int icon = 0; icon < StickerIcons.Length; icon++)
                        Sticker(ui, 1 + icon, icon, NewStickerPayload + icon, theme, false, 0, 0);
                }
                Bin(ui, theme);
                if (_stickers == MaxStickers)
                {
                    ui.Text("The board is full: it holds twelve.").Key(3).FontSize(Look.Small)
                        .TextColor(theme.MutedText);
                }
                else
                {
                    ui.Text($"{_stickers} of {MaxStickers} on the board.")
                        .Key(3).FontSize(Look.Small).TextColor(theme.MutedText);
                }
                ui.Button(new Msg(Act.DragBoardClear), "Clear the board").Key(4).AlignSelf(Align.Start);
            }
        }
    }

    private void Bin(Ui<Command> ui, Theme theme)
    {
        bool overBin = ui.IsDragOver(new Msg(Act.DragBin)) && DraggingIn(StickerPayload, MaxStickers);
        ColorF fill = overBin ? theme.Error.WithAlpha(0.14f) : ColorF.Transparent;
        float borderWidth = overBin ? 2 : 1;
        ColorF border = overBin ? theme.Error : theme.Border;
        ColorF iconColor = overBin ? theme.Error : theme.MutedText;
        using (ui.Column().Key(2).Role(Role.Group).Label("Bin")
            .Width(4 * StickerSize + 30).Height(96).Gap(6).Center()
            .Radius(Look.ControlRadius).Fill(fill).Border(borderWidth, border)
            .OnDrop(new Msg(Act.DragBin))
            .Begin())
        {
            ui.Icon(Look.Trash).Key(1).Role(Role.Decoration).Size(22, 22).TextColor(iconColor);
            ui.Text("Bin").Key(2).FontSize(Look.Small).TextColor(theme.MutedText);
        }
    }

    private void Sticker(Ui<Command> ui, int key, int kind, int payload, Theme theme, bool placed, float x, float y)
    {
        float opacity = Dragging(payload) ? 0.3f : 1;
        var sticker = ui.Box().Key(key).Role(Role.Image).Label(StickerNames[kind])
            .Size(StickerSize, StickerSize).Center()
            .Radius(StickerSize / 2).Fill(StickerColors[kind]).Shadow(0, 3, 8, new ColorF(0, 0, 0, 0.18f))
            .Opacity(opacity)
            .Draggable(payload).Cursor(PointerCursor.Grab);
        if (placed)
            sticker.Absolute(x, y);
        else
            sticker.Tooltip(StickerNames[kind]);
        using (sticker.Begin())
            ui.Icon(StickerIcons[kind]).Key(1).Size(24, 24).TextColor(ColorF.White).Role(Role.Decoration);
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
            using (ui.Column().Key(1).Width(SwipeWidth).Begin())
            {
                for (int i = 0; i < SwipeTitles.Length; i++)
                {
                    if (!_gone[i])
                        left++;
                    SwipeNotice(ui, theme, i);
                }
            }
            using (ui.Row().Key(2).Gap(16).AlignItems(Align.Center).Begin())
            {
                if (left == 0)
                    ui.Text("All clear.").Key(1).FontSize(Look.Small).TextColor(theme.MutedText);
                else
                    ui.Text($"{left} left.").Key(1).FontSize(Look.Small).TextColor(theme.MutedText);
                ui.Button(new Msg(Act.DragSwipeReset), "Bring them back").Key(2);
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
            opacity = Math.Max(0.2f, 1 - Math.Abs(x) / SwipeWidth);
        var shadow = new ColorF(0, 0, 0, theme.IsDark ? 0.3f : 0.06f);
        PointerCursor cursor = _swipeHeld[notice] ? PointerCursor.Grabbing : PointerCursor.Grab;
        using (ui.Box().Key(notice + 1).FillWidth().Height(slotHeight).Begin())
        {
            var card = ui.Row().Key(1).Role(Role.Group).Label(SwipeLabels[notice])
                .Absolute(0, 0).Width(SwipeWidth).Height(68).Padding(14, 0).Gap(12).AlignItems(Align.Center)
                .Radius(14).Fill(theme.RaisedSurface).Border(1, theme.Border).Shadow(0, 2, 6, shadow)
                .Translate(x, 0).Opacity(opacity)
                .OnDrag(_swipe[notice], new Msg(Act.DragSwipe, notice))
                .OnKey(_swipeKey, new Msg(Act.DragSwipeKey, notice)).Focusable()
                .Cursor(cursor);
            using (card.Begin())
            {
                ui.Box().Key(1).Size(36, 36).Radius(18).Fill(LaneColors[notice]).Role(Role.Decoration);
                using (ui.Column().Key(2).Grow().Gap(2).Begin())
                {
                    ui.Text(SwipeTitles[notice]).Key(1).Bold().Ellipsis();
                    ui.Text(SwipeTexts[notice]).Key(2).FontSize(Look.Small).TextColor(theme.MutedText).Ellipsis();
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
            bool over = ui.IsDragOver(new Msg(Act.DragFiles));
            ColorF fill = over ? theme.Accent.WithAlpha(0.12f) : StageFill(theme);
            float borderWidth = over ? 2 : 1;
            ColorF border = over ? theme.Accent : theme.Border;
            ColorF iconColor = over ? theme.AccentText : theme.MutedText;
            using (ui.Column().Key(1).Role(Role.Group).Label("Drop files or text here")
                .FillWidth().MinHeight(150).Padding(18).Gap(8).Center()
                .Radius(Look.ControlRadius).Fill(fill).Border(borderWidth, border)
                .OnFileDrop(new Msg(Act.DragFiles))
                .Begin())
            {
                ui.Icon(Look.Open).Key(1).Size(26, 26).TextColor(iconColor).Role(Role.Decoration);
                if (over)
                    ui.Text("Let go to drop it here.").Key(2).Bold();
                else if (_droppedFiles.Count == 0 && _droppedText is null)
                    ui.Text("Drop files or text here.").Key(2).Bold();
                else if (_droppedText is not null)
                    ui.Text("Text dropped:").Key(2).Bold();
                else if (_droppedFiles.Count == 1)
                    ui.Text("One file dropped:").Key(2).Bold();
                else
                    ui.Text($"{_droppedFiles.Count} files dropped:").Key(2).Bold();
                if (_droppedText is not null)
                {
                    ui.Text(_droppedText).Key(3)
                        .MaxWidth(560)
                        .FontSize(Look.Small).TextColor(theme.MutedText).TextAlign(TextAlign.Center)
                        .Wrap();
                }
                for (int i = 0; i < _droppedFiles.Count && i < MaxFilesShown; i++)
                {
                    ui.Text(_droppedFiles[i]).Key(10 + i)
                        .MaxWidth(560)
                        .FontSize(Look.Small).TextColor(theme.MutedText)
                        .Ellipsis();
                }
                if (_droppedFiles.Count > MaxFilesShown)
                {
                    ui.Text($"and {_droppedFiles.Count - MaxFilesShown} more.")
                        .Key(20).FontSize(Look.Small).TextColor(theme.MutedText);
                }
            }
            if (_droppedFiles.Count > 0 || _droppedText is not null)
                ui.Button(new Msg(Act.DragFilesClear), "Clear").Key(2).AlignSelf(Align.Start);
        }
    }

    // What follows the pointer: a copy of the row, chip or sticker, a little lifted.
    private void DragPreviewFor(Ui<Command> ui)
    {
        DragState drag = Drag;
        if (!drag.Active || drag.External)
            return;
        Theme theme = ui.Theme;
        long payload = drag.Payload;
        if (PayloadIn(payload, TaskPayload, TaskNames.Length))
        {
            // Lifted: a solid card, a little larger, on a soft shadow, with the grip in the accent.
            int id = (int)(payload - TaskPayload);
            using (ui.DragPreview().Key(900).Begin())
            using (ui.Row().Key(1)
                .Size(drag.SourceSize.X, drag.SourceSize.Y).Padding(10, 0).Gap(10).AlignItems(Align.Center)
                .Radius(10).Fill(theme.RaisedSurface).Lifted().Morph(9000 + id)
                .Begin())
            {
                Grip(ui, 1, theme.Accent);
                ui.Text(TaskNames[id]).Key(2).Grow().Ellipsis().Bold();
            }
        }
        else if (PayloadIn(payload, FilePayload, SortFiles.Length))
        {
            int file = (int)(payload - FilePayload);
            var shadow = new ColorF(0, 0, 0, theme.IsDark ? 0.45f : 0.18f);
            using (ui.DragPreview().Key(901).Begin())
            using (ui.Row().Key(1)
                .Height(32).Padding(10, 0).Gap(6).AlignItems(Align.Center)
                .Radius(16).Fill(theme.RaisedSurface).Border(1, theme.Accent).Shadow(0, 8, 18, shadow)
                .Begin())
            {
                ui.Icon(BucketIcons[SortKinds[file]]).Key(1).Size(14, 14).TextColor(theme.AccentText);
                ui.Text(SortFiles[file]).Key(2).FontSize(Look.Small);
            }
        }
        else if (PayloadIn(payload, NewStickerPayload, 4) || PayloadIn(payload, StickerPayload, MaxStickers))
        {
            int kind;
            if (payload >= StickerPayload)
                kind = _stickerKind[(int)(payload - StickerPayload)]; // one on the board: its kind
            else
                kind = (int)(payload - NewStickerPayload); // one from the tray: the tray's order is the kinds'
            using (ui.DragPreview().Key(902).Begin())
            using (ui.Box().Key(1)
                .Size(StickerSize, StickerSize).Center()
                .Radius(StickerSize / 2).Fill(StickerColors[kind]).Shadow(0, 10, 20, new ColorF(0, 0, 0, 0.3f))
                .Scale(1.08f)
                .Begin())
            {
                ui.Icon(StickerIcons[kind]).Key(1).Size(24, 24).TextColor(ColorF.White);
            }
        }
    }

    private void UpdateDrag(Msg msg)
    {
        DragState drag = Drag;
        long payload = drag.Payload;
        switch (msg.Action)
        {
            case Act.DragListDrop when PayloadIn(payload, TaskPayload, TaskNames.Length):
                {
                    // The drop lands where the gap was.
                    MoveTask((int)(payload - TaskPayload), drag.Slot);
                    break;
                }
            case Act.DragRowKey:
                {
                    int at = msg.Id;
                    if (_taskKey.Is(Keys.Up, KeyModifiers.Alt) && at > 0)
                        MoveTask(_order[at], at - 1);
                    else if (_taskKey.Is(Keys.Down, KeyModifiers.Alt) && at < _order.Length - 1)
                        MoveTask(_order[at], at + 1);
                    else
                        _taskKey.Handled = false;
                    break;
                }
            case Act.DragListReset:
                for (int i = 0; i < _order.Length; i++)
                    _order[i] = i;
                _taskMoved = -1;
                break;
            case Act.DragBucket when PayloadIn(payload, FilePayload, SortFiles.Length):
                _fileBucket[payload - FilePayload] = msg.Id;
                break;
            case Act.DragTray when PayloadIn(payload, FilePayload, SortFiles.Length):
                _fileBucket[payload - FilePayload] = -1;
                break;
            case Act.DragSortReset:
                Array.Fill(_fileBucket, -1);
                break;
            case Act.DragBoard:
                {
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
                    break;
                }
            case Act.DragBin when PayloadIn(payload, StickerPayload, _stickers):
                {
                    // The ones after it move down a place, keeping their order.
                    for (int sticker = (int)(payload - StickerPayload); sticker < _stickers - 1; sticker++)
                    {
                        _stickerX[sticker] = _stickerX[sticker + 1];
                        _stickerY[sticker] = _stickerY[sticker + 1];
                        _stickerKind[sticker] = _stickerKind[sticker + 1];
                    }
                    _stickers--;
                    break;
                }
            case Act.DragBoardClear:
                _stickers = 0;
                break;
            case Act.DragSwipe:
                {
                    PointerDrag swipe = _swipe[msg.Id];
                    if (_gone[msg.Id])
                        break;
                    if (swipe.Phase == DragPhase.Up)
                    {
                        _swipeHeld[msg.Id] = false;
                        if (Math.Abs(swipe.Travel.X) > SwipeDismissAt)
                            Dismiss(msg.Id, swipe.Travel.X);
                        else
                            _swipeX[msg.Id] = 0;
                    }
                    else
                    {
                        _swipeHeld[msg.Id] = true;
                        _swipeX[msg.Id] = swipe.Travel.X;
                    }
                    break;
                }
            case Act.DragSwipeKey:
                if (_swipeKey.Is(Keys.Delete) || _swipeKey.Is(Keys.Backspace))
                    Dismiss(msg.Id, 1);
                else
                    _swipeKey.Handled = false;
                break;
            case Act.DragSwipeReset:
                for (int i = 0; i < _gone.Length; i++)
                {
                    _gone[i] = false;
                    _swipeX[i] = 0;
                    _swipeHeld[i] = false;
                }
                break;
            case Act.DragFiles:
                _droppedFiles.Clear();
                _droppedText = drag.Text;
                for (int i = 0; i < drag.Files.Count; i++)
                    _droppedFiles.Add(drag.Files[i]);
                break;
            case Act.DragFilesClear:
                _droppedFiles.Clear();
                _droppedText = null;
                break;
        }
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
            return;
        Reorder.Move(_order.AsSpan(), Array.IndexOf(_order, id), to);
        _taskMoved = id;
    }
}
