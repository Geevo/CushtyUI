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
    private const int TaskPayload = 1, FilePayload = 100, NewStickerPayload = 200, StickerPayload = 300;

    private static readonly string[] TaskNames =
    [
        "Answer the landlord", "Book the dentist", "Water the plants", "Renew the passport", "Back up the laptop",
        "Return the library books", "Call Grandma", "Fix the bike light", "Pay the gas bill", "Plan Saturday",
        "Order printer ink", "Clean the oven",
    ];
    private static readonly string[] SortFiles = ["Beach.jpg", "Budget.xlsx", "Intro.mp3", "Notes.txt", "Sunset.png", "Chorus.wav", "Letter.docx", "Contract.pdf"];
    private static readonly int[] SortKinds = [0, 1, 2, 1, 0, 2, 1, 1];
    private static readonly string[] BucketNames = ["Photos", "Documents", "Music", "Archive"];
    private static readonly VectorPath[] BucketIcons = [Look.Eye, Look.Doc, Look.Wave, Look.Folder];
    private static readonly VectorPath[] StickerIcons = [Look.Star, Look.Heart, Look.Bolt, Look.Sparkle];
    private static readonly string[] StickerNames = ["Star", "Heart", "Bolt", "Sparkle"];
    private static readonly ColorF[] StickerColors = [ColorF.FromRgb(0xF2A516), ColorF.FromRgb(0xF2506A), ColorF.FromRgb(0x4F8CFF), ColorF.FromRgb(0x2BB894)];
    private static readonly string[] SwipeTitles = ["Your parcel is out for delivery", "Maya liked your photo", "Backup finished", "Meeting moved to 3 pm"];
    private static readonly string[] SwipeTexts = ["It should arrive before noon.", "The one from the beach.", "412 files, 3.1 GB.", "Same room, an hour later."];
    private static readonly string[] SwipeLabels =
    [
        "Your parcel is out for delivery. Swipe or press Delete to dismiss", "Maya liked your photo. Swipe or press Delete to dismiss",
        "Backup finished. Swipe or press Delete to dismiss", "Meeting moved to 3 pm. Swipe or press Delete to dismiss",
    ];
    private const float StickerSize = 56, BoardWidth = 520, BoardHeight = 240;
    private const int MaxStickers = 12;

    private readonly int[] _order = [0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11];
    private readonly KeyState _taskKey = new();
    private int _taskMoved = -1; // the task last moved, for the line under the list
    private readonly int[] _fileBucket = [-1, -1, -1, -1, -1, -1, -1, -1];
    private readonly float[] _stickerX = new float[MaxStickers], _stickerY = new float[MaxStickers];
    private readonly int[] _stickerKind = new int[MaxStickers];
    private int _stickers;
    private readonly PointerDrag[] _swipe = [new(), new(), new(), new()];
    private readonly KeyState _swipeKey = new();
    private readonly float[] _swipeX = new float[4];
    private readonly bool[] _swipeHeld = new bool[4], _gone = new bool[4];
    private readonly List<string> _droppedFiles = new(16);
    private string? _droppedText;

    private void DragPage(Ui<Msg> ui)
    {
        Header(ui, "COMPONENTS", "Drag and drop",
            "Draggable makes a source that carries a number of your choosing, and OnDrop a target. The app is told what was dropped where, and draws the preview, the highlight and the insertion line itself.");
        ReorderCard(ui, 2);
        SortCard(ui, 3);
        BoardCard(ui, 4);
        SwipeCard(ui, 5);
        OtherAppsCard(ui, 6);
        DragPreviewFor(ui);
    }

    private bool Dragging(long payload) => Drag.Active && !Drag.External && Drag.Payload == payload;

    private bool DraggingIn(int first, int count) =>
        Drag.Active && !Drag.External && Drag.Payload >= first && Drag.Payload < first + count;

    // A list in a short scroller. While a row is dragged it leaves the list, and the rows part to open a gap
    // where it would land; let go and it settles into the gap. Held at the top or bottom edge, the list
    // scrolls. Alt+Up and Alt+Down move the focused row.
    private const float RowHeight = 42, ListPad = 6;

    private void ReorderCard(Ui<Msg> ui, int key)
    {
        Theme t = ui.Theme;
        using (Card(ui, key, "Reorder a list", "Drag a row and the others move aside to make room for it; let go and it drops into the gap. Hold it at the top or bottom edge and the list scrolls. From the keyboard, Alt+Up and Alt+Down move the focused row."))
        using (ui.Row().Key(1).Gap(28).WrapItems().AlignItems(Align.Start).Begin())
        {
            int dragged = DraggingIn(TaskPayload, TaskNames.Length) ? (int)(Drag.Payload - TaskPayload) : -1;
            int gap = dragged < 0 ? -1 : GapSlot(ui, dragged);
            using (ui.Column().Key(1).Width(380).Height(264).Scroll().Scrollbars().Radius(Look.ControlRadius).Fill(StageFill(t))
                .Border(1, t.Border).Role(Role.List).Label("Today").Begin())
            // Animate: what moves while the pointer drags snaps unless it asks for a spring, and the rows should slide.
            using (ui.Column().Key(1).FillWidth().Padding(ListPad).OnDrop(new Msg(Act.DdListDrop)).Animate(t.Spring).Begin())
            {
                // The rows in the order they show: the dragged one left out, the gap in its place.
                for (int v = 0, i = 0; v < _order.Length; v++)
                {
                    if (v == gap)
                    {
                        ui.Box().Key(99).FillWidth().Height(RowHeight).Radius(10).Fill(t.Accent.WithAlpha(0.07f))
                            .Border(1.5f, t.Accent.WithAlpha(0.35f)).Role(Role.Decoration);
                        continue;
                    }
                    if (_order[i] == dragged) i++;
                    TaskRow(ui, t, i, v);
                    i++;
                }
            }
            using (ui.Column().Key(2).Gap(10).Width(320).Begin())
            {
                ui.Text("The list is the drop target. Where the dragged row's middle is in the list, read from Drag.TargetPoint less Drag.Grab, picks the gap. The row and its preview share a Morph key, so it lifts out of the list and settles back in.")
                    .Key(1).FontSize(Look.Small).TextColor(t.MutedText).Wrap().LineHeight(1.4f);
                if (_taskMoved >= 0)
                    ui.Text($"Moved “{TaskNames[_taskMoved]}” to place {Array.IndexOf(_order, _taskMoved) + 1}.").Key(2).FontSize(Look.Small).Wrap();
                ui.Button(new Msg(Act.DdListReset), "Put them back").Key(3).AlignSelf(Align.Start);
            }
        }
    }

    private void TaskRow(Ui<Msg> ui, Theme t, int at, int shown)
    {
        int id = _order[at];
        using (ui.Row().Key(100 + id).FillWidth().Height(RowHeight).Padding(10, 0).Gap(10).AlignItems(Align.Center).Radius(10)
            .Fill(_taskMoved == id ? t.Accent.WithAlpha(0.10f) : ColorF.Transparent).Morph(9000 + id)
            .Draggable(TaskPayload + id).OnKey(_taskKey, new Msg(Act.DdRowKey, at)).Focusable().Cursor(PointerCursor.Grab)
            .Role(Role.Option).Label(TaskNames[id]).Begin())
        {
            Grip(ui, 1, t.MutedText.WithAlpha(0.7f));
            ui.Text(TaskNames[id]).Key(2).Grow().Ellipsis();
            ui.Text($"{shown + 1}").Key(3).FontSize(Look.Small).TextColor(t.MutedText);
        }
    }

    // Where the dragged row would land: the slot its middle is over, or where it came from while it's off the list.
    private int GapSlot(Ui<Msg> ui, int dragged)
    {
        if (!ui.IsDragOver(new Msg(Act.DdListDrop))) return Array.IndexOf(_order, dragged);
        float middle = Drag.TargetPoint.Y - Drag.Grab.Y + RowHeight / 2 - ListPad;
        return Math.Clamp((int)MathF.Floor(middle / RowHeight), 0, _order.Length - 1);
    }

    // Six dots: the grip a row is held by.
    private static void Grip(Ui<Msg> ui, int key, ColorF colour)
    {
        using (ui.Box().Key(key).Size(10, 16).Role(Role.Decoration).Begin())
            for (int d = 0; d < 6; d++)
                ui.Box().Key(d + 1).Absolute(d % 2 * 6, d / 2 * 6).Size(4, 4).Radius(2).Fill(colour);
    }

    // Files dropped into groups. One file is locked and doesn't drag; the archive is closed and takes nothing.
    private void SortCard(Ui<Msg> ui, int key)
    {
        Theme t = ui.Theme;
        int right = 0, placed = 0;
        for (int i = 0; i < SortFiles.Length; i++)
        {
            if (_fileBucket[i] >= 0) placed++;
            if (_fileBucket[i] == SortKinds[i]) right++;
        }
        using (Card(ui, key, "Between groups", "Drop each file in its group. The group under the drag lights up. A disabled source doesn't drag, and a disabled target takes nothing: the contract is locked, and the archive is closed."))
        {
            bool overTray = ui.IsDragOver(new Msg(Act.DdTray)) && DraggingIn(FilePayload, SortFiles.Length);
            using (ui.Row().Key(1).FillWidth().MinHeight(64).Padding(12).Gap(8).WrapItems().AlignItems(Align.Center).Radius(Look.ControlRadius)
                .Fill(StageFill(t)).Border(1, overTray ? t.Accent : t.Border).OnDrop(new Msg(Act.DdTray)).Role(Role.Group).Label("Unsorted").Begin())
            {
                if (placed == SortFiles.Length)
                    ui.Text("Nothing left to sort.").Key(99).FontSize(Look.Small).TextColor(t.MutedText);
                for (int i = 0; i < SortFiles.Length; i++)
                    if (_fileBucket[i] < 0) FileChip(ui, i, t);
            }
            using (ui.Row().Key(2).Gap(12).WrapItems().Animate(t.Spring).Begin())
                for (int b = 0; b < BucketNames.Length; b++)
                {
                    bool closed = b == 3;
                    var msg = new Msg(Act.DdBucket, b);
                    bool over = ui.IsDragOver(msg) && DraggingIn(FilePayload, SortFiles.Length);
                    using (ui.Column().Key(b + 1).Width(212).MinHeight(150).Padding(12).Gap(8).Radius(Look.ControlRadius)
                        .Fill(over ? t.Accent.WithAlpha(0.12f) : StageFill(t)).Border(over ? 2 : 1, over ? t.Accent : t.Border)
                        .OnDrop(msg).Disabled(closed).Role(Role.Group).Label(BucketNames[b]).Begin())
                    {
                        using (ui.Row().Key(1).Gap(8).AlignItems(Align.Center).Begin())
                        {
                            ui.Icon(BucketIcons[b]).Key(1).Size(16, 16).TextColor(closed ? t.MutedText : t.Accent).Role(Role.Decoration);
                            ui.Text(BucketNames[b]).Key(2).Bold().Grow();
                            if (closed) ui.Text("Closed").Key(3).FontSize(Look.Caption).TextColor(t.MutedText);
                        }
                        using (ui.Row().Key(2).Gap(6).WrapItems().Begin())
                            for (int i = 0; i < SortFiles.Length; i++)
                                if (_fileBucket[i] == b) FileChip(ui, i, t);
                    }
                }
            using (ui.Row().Key(3).Gap(16).AlignItems(Align.Center).Begin())
            {
                if (placed == 0)
                    ui.Text("Seven files to sort.").Key(1).FontSize(Look.Small).TextColor(t.MutedText);
                else
                    ui.Text($"{right} of {placed} in the right group.").Key(1).FontSize(Look.Small).TextColor(right == placed ? t.Success : t.MutedText);
                ui.Button(new Msg(Act.DdSortReset), "Start again").Key(2);
            }
        }
    }

    private void FileChip(Ui<Msg> ui, int i, Theme t)
    {
        bool locked = i == SortFiles.Length - 1;
        using (ui.Row().Key(10 + i).Height(32).Padding(10, 0).Gap(6).AlignItems(Align.Center).Radius(16).Fill(t.RaisedSurface).Border(1, t.Border)
            .Opacity(Dragging(FilePayload + i) ? 0.35f : 1).Draggable(FilePayload + i).Disabled(locked).Morph(8100 + i)
            .Cursor(locked ? PointerCursor.NotAllowed : PointerCursor.Grab).Role(Role.Option).Label(SortFiles[i]).Begin())
        {
            ui.Icon(BucketIcons[SortKinds[i]]).Key(1).Size(14, 14).TextColor(t.MutedText).Role(Role.Decoration);
            ui.Text(SortFiles[i]).Key(2).FontSize(Look.Small);
            if (locked) ui.Text("locked").Key(3).FontSize(Look.Caption).TextColor(t.MutedText);
        }
    }

    // Stickers dragged from a tray onto a board, placed where they're let go. On the board they drag again;
    // dropped on the bin, they go.
    private void BoardCard(Ui<Msg> ui, int key)
    {
        Theme t = ui.Theme;
        using (Card(ui, key, "Place it anywhere", "Drag a sticker onto the board. Drag.TargetPoint less Drag.Grab is where its corner lands, so it stays under the spot you held. Stickers on the board move the same way; drop one on the bin to take it off."))
        using (ui.Row().Key(1).Gap(20).WrapItems().AlignItems(Align.Start).Begin())
        {
            bool overBoard = ui.IsDragOver(new Msg(Act.DdBoard)) && (DraggingIn(NewStickerPayload, 4) || DraggingIn(StickerPayload, MaxStickers));
            using (ui.Box().Key(1).Size(BoardWidth, BoardHeight).Radius(Look.ControlRadius).Fill(StageFill(t)).Border(overBoard ? 2 : 1, overBoard ? t.Accent : t.Border)
                .Clip().OnDrop(new Msg(Act.DdBoard)).Role(Role.Group).Label("Board").Begin())
            {
                if (_stickers == 0)
                    ui.Text("Drop stickers here.").Key(99).Absolute(0, BoardHeight / 2 - 10).FillWidth().TextAlign(TextAlign.Center).FontSize(Look.Small).TextColor(t.MutedText);
                for (int s = 0; s < _stickers; s++)
                    Sticker(ui, 1 + s, _stickerKind[s], StickerPayload + s, t, true, _stickerX[s], _stickerY[s]);
            }
            using (ui.Column().Key(2).Gap(14).Begin())
            {
                using (ui.Row().Key(1).Gap(10).Begin())
                    for (int k = 0; k < StickerIcons.Length; k++)
                        Sticker(ui, 1 + k, k, NewStickerPayload + k, t, false, 0, 0);
                bool overBin = ui.IsDragOver(new Msg(Act.DdBin)) && DraggingIn(StickerPayload, MaxStickers);
                using (ui.Column().Key(2).Width(4 * StickerSize + 30).Height(96).Gap(6).Center().Radius(Look.ControlRadius)
                    .Fill(overBin ? t.Error.WithAlpha(0.14f) : ColorF.Transparent).Border(overBin ? 2 : 1, overBin ? t.Error : t.Border)
                    .OnDrop(new Msg(Act.DdBin)).Role(Role.Group).Label("Bin").Begin())
                {
                    ui.Icon(Look.Trash).Key(1).Size(22, 22).TextColor(overBin ? t.Error : t.MutedText).Role(Role.Decoration);
                    ui.Text("Bin").Key(2).FontSize(Look.Small).TextColor(t.MutedText);
                }
                if (_stickers == MaxStickers)
                    ui.Text("The board is full: it holds twelve.").Key(3).FontSize(Look.Small).TextColor(t.MutedText);
                else
                    ui.Text($"{_stickers} of {MaxStickers} on the board.").Key(3).FontSize(Look.Small).TextColor(t.MutedText);
                ui.Button(new Msg(Act.DdBoardClear), "Clear the board").Key(4).AlignSelf(Align.Start);
            }
        }
    }

    private void Sticker(Ui<Msg> ui, int key, int kind, int payload, Theme t, bool placed, float x, float y)
    {
        var sticker = ui.Box().Key(key).Size(StickerSize, StickerSize).Radius(StickerSize / 2).Fill(StickerColors[kind]).Center()
            .Shadow(0, 3, 8, new ColorF(0, 0, 0, 0.18f)).Opacity(Dragging(payload) ? 0.3f : 1).Draggable(payload).Cursor(PointerCursor.Grab)
            .Role(Role.Image).Label(StickerNames[kind]);
        if (placed) sticker.Absolute(x, y);
        else sticker.Tooltip(StickerNames[kind]);
        using (sticker.Begin())
            ui.Icon(StickerIcons[kind]).Key(1).Size(24, 24).TextColor(ColorF.White).Role(Role.Decoration);
    }

    // Not drag and drop: OnDrag hands the element the pointer while it's held, for things that move themselves.
    private void SwipeCard(Ui<Msg> ui, int key)
    {
        Theme t = ui.Theme;
        using (Card(ui, key, "Swipe it away", "OnDrag gives an element the pointer from press to release, with how far it has gone. A notice follows the pointer while held, snapping to it; let go past a third of its width and it flies off, short of that and it springs back."))
        {
            int left = 0;
            using (ui.Column().Key(1).Width(420).Begin())
                for (int i = 0; i < SwipeTitles.Length; i++)
                {
                    if (!_gone[i]) left++;
                    float x = _swipeX[i];
                    using (ui.Box().Key(i + 1).FillWidth().Height(_gone[i] ? 0 : 76).Begin())
                    {
                        var card = ui.Row().Key(1).Absolute(0, 0).Width(420).Height(68).Padding(14, 0).Gap(12).AlignItems(Align.Center).Radius(14)
                            .Fill(t.RaisedSurface).Border(1, t.Border).Shadow(0, 2, 6, new ColorF(0, 0, 0, t.IsDark ? 0.3f : 0.06f))
                            .Translate(x, 0).Opacity(_gone[i] ? 0 : Math.Max(0.2f, 1 - Math.Abs(x) / 420))
                            .OnDrag(_swipe[i], new Msg(Act.DdSwipe, i)).OnKey(_swipeKey, new Msg(Act.DdSwipeKey, i)).Focusable()
                            .Cursor(_swipeHeld[i] ? PointerCursor.Grabbing : PointerCursor.Grab).Role(Role.Group).Label(SwipeLabels[i]);
                        if (_swipeHeld[i]) card.Snap();
                        using (card.Begin())
                        {
                            ui.Box().Key(1).Size(36, 36).Radius(18).Fill(LaneColors[i]).Role(Role.Decoration);
                            using (ui.Column().Key(2).Grow().Gap(2).Begin())
                            {
                                ui.Text(SwipeTitles[i]).Key(1).Bold().Ellipsis();
                                ui.Text(SwipeTexts[i]).Key(2).FontSize(Look.Small).TextColor(t.MutedText).Ellipsis();
                            }
                        }
                    }
                }
            using (ui.Row().Key(2).Gap(16).AlignItems(Align.Center).Begin())
            {
                if (left == 0)
                    ui.Text("All clear.").Key(1).FontSize(Look.Small).TextColor(t.MutedText);
                else
                    ui.Text($"{left} left.").Key(1).FontSize(Look.Small).TextColor(t.MutedText);
                ui.Button(new Msg(Act.DdSwipeReset), "Bring them back").Key(2);
            }
        }
    }

    // Files and text from a file manager, a browser or an editor.
    private void OtherAppsCard(Ui<Msg> ui, int key)
    {
        Theme t = ui.Theme;
        using (Card(ui, key, "From other apps", "OnFileDrop takes files and text dragged in from another app: a file manager, a browser, an editor. Drag.Files and Drag.Text hold what came while the drop is handled."))
        {
            bool over = ui.IsDragOver(new Msg(Act.DdFiles));
            using (ui.Column().Key(1).FillWidth().MinHeight(150).Padding(18).Gap(8).Center().Radius(Look.ControlRadius)
                .Fill(over ? t.Accent.WithAlpha(0.12f) : StageFill(t)).Border(over ? 2 : 1, over ? t.Accent : t.Border)
                .OnFileDrop(new Msg(Act.DdFiles)).Role(Role.Group).Label("Drop files or text here").Begin())
            {
                ui.Icon(Look.Open).Key(1).Size(26, 26).TextColor(over ? t.Accent : t.MutedText).Role(Role.Decoration);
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
                    ui.Text(_droppedText).Key(3).FontSize(Look.Small).TextColor(t.MutedText).Wrap().MaxWidth(560).TextAlign(TextAlign.Center);
                for (int i = 0; i < _droppedFiles.Count && i < 6; i++)
                    ui.Text(_droppedFiles[i]).Key(10 + i).FontSize(Look.Small).TextColor(t.MutedText).Ellipsis().MaxWidth(560);
                if (_droppedFiles.Count > 6)
                    ui.Text($"and {_droppedFiles.Count - 6} more.").Key(20).FontSize(Look.Small).TextColor(t.MutedText);
            }
            if (_droppedFiles.Count > 0 || _droppedText is not null)
                ui.Button(new Msg(Act.DdFilesClear), "Clear").Key(2).AlignSelf(Align.Start);
        }
    }

    // What follows the pointer: a copy of the row, chip or sticker, a little lifted.
    private void DragPreviewFor(Ui<Msg> ui)
    {
        DragState drag = Drag;
        if (!drag.Active || drag.External) return;
        Theme t = ui.Theme;
        long p = drag.Payload;
        if (p >= TaskPayload && p < TaskPayload + TaskNames.Length)
        {
            // Lifted: a solid card, a little larger, on a soft shadow, with the grip in the accent.
            int id = (int)(p - TaskPayload);
            using (ui.DragPreview().Key(900).Begin())
            using (ui.Row().Key(1).Size(drag.SourceSize.X, drag.SourceSize.Y).Padding(10, 0).Gap(10).AlignItems(Align.Center).Radius(10)
                .Fill(t.RaisedSurface).Border(1, t.Accent.WithAlpha(0.45f)).Scale(1.03f).Morph(9000 + id)
                .Shadow(0, 14, 30, new ColorF(0, 0, 0, t.IsDark ? 0.5f : 0.16f)).Begin())
            {
                Grip(ui, 1, t.Accent);
                ui.Text(TaskNames[id]).Key(2).Grow().Ellipsis().Bold();
            }
        }
        else if (p >= FilePayload && p < FilePayload + SortFiles.Length)
        {
            int i = (int)(p - FilePayload);
            using (ui.DragPreview().Key(901).Begin())
            using (ui.Row().Key(1).Height(32).Padding(10, 0).Gap(6).AlignItems(Align.Center).Radius(16).Fill(t.RaisedSurface).Border(1, t.Accent)
                .Shadow(0, 8, 18, new ColorF(0, 0, 0, t.IsDark ? 0.45f : 0.18f)).Begin())
            {
                ui.Icon(BucketIcons[SortKinds[i]]).Key(1).Size(14, 14).TextColor(t.Accent);
                ui.Text(SortFiles[i]).Key(2).FontSize(Look.Small);
            }
        }
        else if (p >= NewStickerPayload && p < NewStickerPayload + 4 || p >= StickerPayload && p < StickerPayload + MaxStickers)
        {
            int kind = p >= StickerPayload ? _stickerKind[(int)(p - StickerPayload)] : (int)(p - NewStickerPayload);
            using (ui.DragPreview().Key(902).Begin())
            using (ui.Box().Key(1).Size(StickerSize, StickerSize).Radius(StickerSize / 2).Fill(StickerColors[kind]).Center()
                .Shadow(0, 10, 20, new ColorF(0, 0, 0, 0.3f)).Scale(1.08f).Begin())
                ui.Icon(StickerIcons[kind]).Key(1).Size(24, 24).TextColor(ColorF.White);
        }
    }

    private void UpdateDrag(Msg msg)
    {
        DragState drag = Drag;
        long p = drag.Payload;
        switch (msg.Action)
        {
            case Act.DdListDrop when p >= TaskPayload && p < TaskPayload + TaskNames.Length:
            {
                // The drop lands where the gap was: the same slot Render worked out.
                int id = (int)(p - TaskPayload);
                float middle = drag.TargetPoint.Y - drag.Grab.Y + RowHeight / 2 - ListPad;
                int slot = Math.Clamp((int)MathF.Floor(middle / RowHeight), 0, _order.Length - 1);
                int from = Array.IndexOf(_order, id);
                MoveTask(id, slot > from ? slot + 1 : slot);
                break;
            }
            case Act.DdRowKey:
            {
                int at = msg.Id;
                if (_taskKey.Is(Keys.Up, KeyModifiers.Alt) && at > 0) MoveTask(_order[at], at - 1);
                else if (_taskKey.Is(Keys.Down, KeyModifiers.Alt) && at < _order.Length - 1) MoveTask(_order[at], at + 2);
                else _taskKey.Handled = false;
                break;
            }
            case Act.DdListReset:
                for (int i = 0; i < _order.Length; i++) _order[i] = i;
                _taskMoved = -1;
                break;
            case Act.DdBucket when p >= FilePayload && p < FilePayload + SortFiles.Length:
                _fileBucket[p - FilePayload] = msg.Id;
                break;
            case Act.DdTray when p >= FilePayload && p < FilePayload + SortFiles.Length:
                _fileBucket[p - FilePayload] = -1;
                break;
            case Act.DdSortReset:
                Array.Fill(_fileBucket, -1);
                break;
            case Act.DdBoard:
            {
                float x = Math.Clamp(drag.TargetPoint.X - drag.Grab.X, 0, BoardWidth - StickerSize);
                float y = Math.Clamp(drag.TargetPoint.Y - drag.Grab.Y, 0, BoardHeight - StickerSize);
                if (p >= StickerPayload && p < StickerPayload + _stickers)
                {
                    _stickerX[p - StickerPayload] = x;
                    _stickerY[p - StickerPayload] = y;
                }
                else if (p >= NewStickerPayload && p < NewStickerPayload + 4 && _stickers < MaxStickers)
                {
                    _stickerKind[_stickers] = (int)(p - NewStickerPayload);
                    _stickerX[_stickers] = x;
                    _stickerY[_stickers] = y;
                    _stickers++;
                }
                break;
            }
            case Act.DdBin when p >= StickerPayload && p < StickerPayload + _stickers:
            {
                // The ones after it move down a place, keeping their order.
                for (int s = (int)(p - StickerPayload); s < _stickers - 1; s++)
                {
                    _stickerX[s] = _stickerX[s + 1];
                    _stickerY[s] = _stickerY[s + 1];
                    _stickerKind[s] = _stickerKind[s + 1];
                }
                _stickers--;
                break;
            }
            case Act.DdBoardClear:
                _stickers = 0;
                break;
            case Act.DdSwipe:
            {
                PointerDrag d = _swipe[msg.Id];
                if (_gone[msg.Id]) break;
                if (d.Phase == DragPhase.Up)
                {
                    _swipeHeld[msg.Id] = false;
                    if (Math.Abs(d.Travel.X) > 140) Dismiss(msg.Id, d.Travel.X);
                    else _swipeX[msg.Id] = 0;
                }
                else
                {
                    _swipeHeld[msg.Id] = true;
                    _swipeX[msg.Id] = d.Travel.X;
                }
                break;
            }
            case Act.DdSwipeKey:
                if (_swipeKey.Is(Keys.Delete) || _swipeKey.Is(Keys.Backspace)) Dismiss(msg.Id, 1);
                else _swipeKey.Handled = false;
                break;
            case Act.DdSwipeReset:
                for (int i = 0; i < _gone.Length; i++) { _gone[i] = false; _swipeX[i] = 0; _swipeHeld[i] = false; }
                break;
            case Act.DdFiles:
                _droppedFiles.Clear();
                _droppedText = drag.Text;
                for (int i = 0; i < drag.Files.Count; i++) _droppedFiles.Add(drag.Files[i]);
                break;
            case Act.DdFilesClear:
                _droppedFiles.Clear();
                _droppedText = null;
                break;
        }
    }

    private void Dismiss(int i, float direction)
    {
        _gone[i] = true;
        _swipeX[i] = direction < 0 ? -460 : 460;
    }

    // Moves a task to before the row at `to` (the row count puts it last).
    private void MoveTask(int id, int to)
    {
        int from = Array.IndexOf(_order, id);
        if (from < to) to--;
        if (from == to) return;
        if (from < to) Array.Copy(_order, from + 1, _order, from, to - from);
        else Array.Copy(_order, to, _order, to + 1, from - to);
        _order[to] = id;
        _taskMoved = id;
    }
}
