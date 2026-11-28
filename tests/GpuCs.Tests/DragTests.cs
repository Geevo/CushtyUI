using System.Numerics;
using GpuCs.Desktop;
using GpuCs.Platform;
using GpuCs.Text.FreeType;
using GpuCs.UI;

namespace GpuCs.Tests;

public enum DAct : byte { None, Open, OnRow, OnList, Files }

public readonly record struct DMsg(DAct Act, int List = 0, int Index = 0);

/// <summary>
/// Two lists whose rows can be dragged within and between them, and a box that takes files from other apps.
/// </summary>
internal sealed class DragApp : UiApp<DMsg>
{
    public static readonly string[] Names = [.. Enumerable.Range(0, 200).Select(index => $"Item {index}")];
    public readonly List<int>[] Lists = [[.. Enumerable.Range(0, 30)], [.. Enumerable.Range(100, 5)]];
    public int Opens, Drops, FileDrops, DisabledId = 3;
    public bool ArchiveOff;
    public (long Payload, int List, int Index) LastDrop = (-1, -1, -1);
    public List<string> Files = [];
    public string? Text;
    // What Render saw during the last drag (drawn as the preview and the insertion highlight).
    public int RendersDragging, OverRow = -1, OverRowList = -1, OverList = -1;
    public bool OverFiles;


    public bool Asking;

    public void SetArchiveOff(bool off)
    {
        ArchiveOff = off;
        Invalidate();
    }

    public void SetAsking(bool asking)
    {
        Asking = asking;
        Invalidate();
    }

    protected override void Render(Ui<DMsg> ui)
    {
        ui.Root.Padding(0).Gap(8).Direction(Axis.Row).AlignItems(Align.Start);
        if (ui.Drag.Active)
        {
            RendersDragging++;
        }

        OverRow = OverRowList = OverList = -1;
        OverFiles = false;
        for (int list = 0; list < 2; list++)
        {
            var listDrop = new DMsg(DAct.OnList, list);
            if (ui.IsDragOver(listDrop))
            {
                OverList = list;
            }

            using (ui.Column().Key(list + 1).Width(200).Height(300).Scroll().Gap(0).Fill(Scenes.Panel)
                .OnDrop(listDrop).Label(list == 0 ? "Inbox" : "Archive").Disabled(list == 1 && ArchiveOff).Begin())
            {
                List<int> items = Lists[list];
                for (int i = 0; i < items.Count; i++)
                {
                    int id = items[i];
                    var rowDrop = new DMsg(DAct.OnRow, list, i);
                    bool over = ui.IsDragOver(rowDrop);
                    if (over)
                    {
                        (OverRow, OverRowList) = (i, list);
                    }

                    ui.Text(Names[id]).Key(id)
                        .Height(30).Padding(8, 6)
                        .Fill(over ? Scenes.Accent : Scenes.Panel)
                        .Draggable(id).OnClick(new DMsg(DAct.Open, list, id))
                        .OnDrop(rowDrop).Disabled(id == DisabledId);
                }
            }
        }

        var files = new DMsg(DAct.Files);
        OverFiles = ui.IsDragOver(files);
        using (ui.Box().Key(3)
            .Size(150, 100)
            .Fill(OverFiles ? Scenes.Accent : Scenes.Panel)
            .OnFileDrop(files).Label("Attachments").Begin())
        {
            ui.Text("Drop files here");
        }

        if (Asking)
        {
            using (ui.Dialog(key: 4, label: "Saving").Begin())
            {
                ui.Button(new DMsg(DAct.None), "Done").Key(1);
            }
        }

        if (ui.Drag.Active && !ui.Drag.External)
        {
            using (ui.DragPreview().Key("preview")
                .Size(ui.Drag.SourceSize.X, ui.Drag.SourceSize.Y)
                .Opacity(0.85f).Fill(Scenes.Accent).Begin())
            {
                ui.Text(Names[(int)ui.Drag.Payload]).Padding(8, 6);
            }
        }
    }

    protected override void Update(UiContext ui, DMsg message)
    {
        switch (message.Act)
        {
            case DAct.Open:
                Opens++;
                break;
            case DAct.OnRow or DAct.OnList:
                {
                    Drops++;
                    int id = (int)Drag.Payload;
                    List<int> to = Lists[message.List];
                    int at = message.Act == DAct.OnList
                        ? to.Count
                        : Drag.InUpperHalf ? message.Index : message.Index + 1;
                    for (int list = 0; list < 2; list++)
                    {
                        int was = Lists[list].IndexOf(id);
                        if (was < 0)
                        {
                            continue;
                        }

                        Lists[list].RemoveAt(was);
                        if (list == message.List && was < at)
                        {
                            at--;
                        }
                    }

                    to.Insert(at, id);
                    LastDrop = (Drag.Payload, message.List, at);
                    break;
                }
            case DAct.Files:
                FileDrops++;
                Files = [.. Drag.Files];
                Text = Drag.Text;
                break;
        }
    }
}

public class DragTests
{
    private static (HeadlessHost Host, DragApp App) Make(FontLibrary fonts)
    {
        var app = new DragApp();
        var host = new HeadlessHost(app,
            new HeadlessOptions { Width = 600, Height = 320, Fonts = fonts, Render = false });
        host.Settle();
        return (host, app);
    }

    private static Vector2 Mid(HeadlessHost host, string name)
    {
        RectF bounds = host.Find(name).Bounds;
        return new Vector2(bounds.X + bounds.Width / 2, bounds.Y + bounds.Height / 2);
    }

    [Test]
    public async Task DraggingARowReordersTheList()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var (host, app) = Make(fonts);
        using (host)
        {
            // A press that doesn't move (or moves less than the threshold) is still a click.
            Vector2 item0 = Mid(host, "Item 0");
            host.DragTo(item0.X, item0.Y, item0.X + 2, item0.Y + 2, steps: 2);
            host.Settle();
            await Assert.That((app.Opens, app.Drops, app.RendersDragging)).IsEqualTo((1, 0, 0));

            // Drag it into the lower half of Item 5, holding: the preview follows and the row is highlighted.
            Vector2 item5 = Mid(host, "Item 5");
            host.DragTo(item0.X, item0.Y, item5.X, item5.Y + 8, release: false);
            await Assert.That(app.Drag.Active).IsTrue();
            await Assert.That(app.Drag.Payload).IsEqualTo(0L);
            await Assert.That((app.OverRow, app.OverRowList)).IsEqualTo((5, 0));
            await Assert.That(app.Drag.InUpperHalf).IsFalse();
            await Assert.That(app.Drag.Grab.Y).IsEqualTo(15f).Within(0.5f);
            await Assert.That(app.RendersDragging).IsGreaterThan(1);
            await Assert.That(host.Find("Item 5").Is(SemanticState.Hovered)).IsTrue();
            // The preview is drawn under the pointer, never hit, and not in the semantic tree.
            await Assert.That(app.Tree.NoHitVisualIds.Length).IsGreaterThan(0);
            host.Settle();
            await Assert.That(host.Snapshot.TryGetBounds(app.Tree.NoHitVisualIds[0], out RectF preview)).IsTrue();
            await Assert.That(preview.Y).IsEqualTo(item5.Y + 8 - 15).Within(0.5f);
            await Assert.That(host.Semantics().Count(node => node.Name == "Item 0")).IsEqualTo(1);

            host.PointerUp(item5.X, item5.Y + 8);
            host.Settle();
            await Assert.That(app.Drops).IsEqualTo(1);
            await Assert.That(app.Opens).IsEqualTo(1); // a drag is not a click
            await Assert.That(app.LastDrop).IsEqualTo((0L, 0, 5));
            await Assert.That(string.Join(",", app.Lists[0].Take(7))).IsEqualTo("1,2,3,4,5,0,6");
            await Assert.That(app.Drag.Active).IsFalse();
            await Assert.That(app.Tree.NoHitVisualIds.Length).IsEqualTo(0);

            // Into the upper half of a row: before it.
            Vector2 item2 = Mid(host, "Item 2"), item0Now = Mid(host, "Item 0");
            host.DragTo(item2.X, item2.Y, item0Now.X, item0Now.Y - 8);
            host.Settle();
            await Assert.That(string.Join(",", app.Lists[0].Take(7))).IsEqualTo("1,3,4,5,2,0,6");
        }
    }

    [Test]
    public async Task DroppingOntoAnotherListMovesTheItem()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var (host, app) = Make(fonts);
        using (host)
        {
            host.Drag("Item 7", "Item 101");
            await Assert.That(app.LastDrop.Payload).IsEqualTo(7L);
            await Assert.That(string.Join(",", app.Lists[1])).IsEqualTo("100,101,7,102,103,104");
            await Assert.That(app.Lists[0].Contains(7)).IsFalse();

            // Onto the list's empty space below its rows: appended.
            RectF archive = host.Find("Archive").Bounds;
            Vector2 item8 = Mid(host, "Item 8");
            host.DragTo(item8.X, item8.Y, archive.X + 50, archive.Bottom - 20);
            host.Settle();
            await Assert.That(app.Lists[1][^1]).IsEqualTo(8);
            await Assert.That(app.LastDrop).IsEqualTo((8L, 1, 6));
        }
    }

    [Test]
    public async Task EscapeReleaseOutsideAndDisabledCancel()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var (host, app) = Make(fonts);
        using (host)
        {
            Vector2 item0 = Mid(host, "Item 0"), item102 = Mid(host, "Item 102");
            // Escape cancels and the window is described without the drag.
            host.DragTo(item0.X, item0.Y, item102.X, item102.Y, release: false);
            await Assert.That(app.OverRowList).IsEqualTo(1);
            host.Key(Keys.Escape);
            await Assert.That(app.Drag.Active).IsFalse();
            await Assert.That(app.OverRowList).IsEqualTo(-1);
            host.PointerUp(item102.X, item102.Y);
            host.Settle();
            await Assert.That((app.Drops, app.Opens)).IsEqualTo((0, 0));

            // Released over no target (the window background): nothing.
            host.DragTo(item0.X, item0.Y, 580, 300);
            host.Settle();
            await Assert.That(app.Drops).IsEqualTo(0);
            await Assert.That(app.Drag.Active).IsFalse();

            // A disabled row can't be dragged (and isn't clicked either).
            Vector2 off = Mid(host, "Item 3");
            int renders = app.RendersDragging;
            host.DragTo(off.X, off.Y, item102.X, item102.Y);
            host.Settle();
            await Assert.That((app.Drops, app.Opens, app.RendersDragging)).IsEqualTo((0, 0, renders));

            // A disabled list takes no drops, and nothing in it is a target.
            app.SetArchiveOff(true);
            host.Settle();
            host.DragTo(item0.X, item0.Y, item102.X, item102.Y, release: false);
            await Assert.That((app.OverRow, app.OverList, app.Drag.OverTarget)).IsEqualTo((-1, -1, false));
            host.PointerUp(item102.X, item102.Y);
            host.Settle();
            await Assert.That(app.Drops).IsEqualTo(0);
            await Assert.That(app.Lists[1].Count).IsEqualTo(5);
        }
    }

    // A drag held at a list's edge went on scrolling it after a dialog opened, the pointer not moving: its drop was
    // turned down but its timer still scrolled the list behind the dialog, from 153 px to 760 in 0.8 s.
    [Test]
    public async Task AHeldDragScrollsNoListBehindADialog()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var (host, app) = Make(fonts);
        using (host)
        {
            int inbox = host.Find("Inbox").VisualId;
            Vector2 item1 = Mid(host, "Item 1");
            host.DragTo(item1.X, item1.Y, item1.X, 296, release: false);
            host.Advance(0.3);
            app.SetAsking(true);
            host.Advance(0.3); // the last step's scroll eases out
            host.Snapshot.TryGetScrollOffset(inbox, out Vector2 opened);
            await Assert.That(opened.Y).IsGreaterThan(0f);
            host.Advance(0.8);
            host.Snapshot.TryGetScrollOffset(inbox, out Vector2 later);
            await Assert.That(later.Y).IsEqualTo(opened.Y).Within(1f);
            host.PointerUp(item1.X, 296);
            host.Settle();
            await Assert.That(app.Drops).IsEqualTo(0);
        }
    }

    // A drag held at a list's edge went on scrolling it after the list was turned off, from 153 px to 760 in 0.8 s:
    // its drop was turned down but its timer didn't ask whether the list was still on.
    [Test]
    public async Task AHeldDragScrollsNoListTurnedOff()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var (host, app) = Make(fonts);
        using (host)
        {
            int archive = host.Find("Archive").VisualId;
            app.Lists[1].AddRange(Enumerable.Range(105, 25));
            app.Invalidate();
            host.Settle();
            Vector2 item1 = Mid(host, "Item 1");
            RectF list = host.Find("Archive").Bounds;
            float x = list.X + 40;
            host.DragTo(item1.X, item1.Y, x, list.Bottom - 4, release: false);
            host.Advance(0.3);
            host.Snapshot.TryGetScrollOffset(archive, out Vector2 held);
            await Assert.That(held.Y).IsGreaterThan(0f);
            app.SetArchiveOff(true);
            host.Advance(0.3); // the last step's scroll eases out
            host.Snapshot.TryGetScrollOffset(archive, out Vector2 off);
            host.Advance(0.8);
            host.Snapshot.TryGetScrollOffset(archive, out Vector2 later);
            await Assert.That(later.Y).IsEqualTo(off.Y).Within(1f);
            host.PointerUp(x, list.Bottom - 4);
            host.Settle();
            await Assert.That(app.Drops).IsEqualTo(0);
        }
    }

    [Test]
    public async Task DraggingToTheEdgeScrollsTheList()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var (host, app) = Make(fonts);
        using (host)
        {
            int inbox = host.Find("Inbox").VisualId;
            Vector2 item1 = Mid(host, "Item 1");
            // Hold the drag just above the bottom edge of the Inbox (300 tall): it scrolls by itself.
            host.DragTo(item1.X, item1.Y, item1.X, 296, release: false);
            host.Advance(0.5);
            host.Snapshot.TryGetScrollOffset(inbox, out Vector2 half);
            await Assert.That(half.Y).IsGreaterThan(100f);
            host.Advance(2);
            host.Snapshot.TryGetScrollOffset(inbox, out Vector2 end);
            await Assert.That(end.Y).IsEqualTo(30 * 30 - 300f).Within(1f); // to the end, and no further
            // With nothing left to scroll, nothing ticks: the window goes idle while the drag is held.
            int frames = host.FramesRendered;
            host.Advance(0.5);
            await Assert.That(host.FramesRendered).IsEqualTo(frames);

            // Drop on the row now under the pointer, far below what was first on screen.
            await Assert.That(app.OverRowList).IsEqualTo(0);
            int target = app.OverRow;
            await Assert.That(target).IsGreaterThan(20);
            host.PointerUp(item1.X, 296);
            host.Settle();
            await Assert.That(app.LastDrop.Payload).IsEqualTo(1L);
            // After the row it was over (lower half), less the row it left.
            await Assert.That(app.Lists[0].IndexOf(1)).IsEqualTo(target);
        }
    }

    [Test]
    public async Task FilesAndTextFromAnotherAppReachTheTargetUnderThePointer()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var (host, app) = Make(fonts);
        using (host)
        {
            Vector2 box = Mid(host, "Attachments");
            string longPath = "/home/someone/Documents/" + new string('x', 150) + "/report final (2).pdf";
            // Over the box, before the drop: the app sees the drag and highlights the target.
            host.BeginExternalDrop(box.X, box.Y);
            host.Settle();
            await Assert.That(app.Drag.External).IsTrue();
            await Assert.That(app.OverFiles).IsTrue();
            await Assert.That(host.Find("Attachments").Is(SemanticState.Hovered)).IsTrue();
            // The app draws no preview for external drags.
            await Assert.That(app.Tree.NoHitVisualIds.Length).IsEqualTo(0);
            host.Post(new PlatformEvent { Kind = PlatformEventKind.DropComplete }); // left without dropping
            host.Settle();
            await Assert.That((app.FileDrops, app.Drag.Active, app.OverFiles)).IsEqualTo((0, false, false));

            host.DropFiles(box.X, box.Y, "/tmp/a.txt", longPath);
            host.Settle();
            await Assert.That(app.FileDrops).IsEqualTo(1);
            await Assert.That(string.Join("|", app.Files)).IsEqualTo(string.Join("|", "/tmp/a.txt", longPath));
            await Assert.That(app.Drag.Active).IsFalse();
            await Assert.That(app.Drag.Files.Count).IsEqualTo(0);

            host.DropText(box.X, box.Y, "hello from another app");
            host.Settle();
            await Assert.That((app.FileDrops, app.Text)).IsEqualTo((2, "hello from another app"));

            // An empty item (SDL hands one over for some sources) is no data: the drop does nothing.
            host.DropFiles(box.X, box.Y, "");
            host.Settle();
            await Assert.That((app.FileDrops, app.Drag.Active)).IsEqualTo((2, false));

            // The lists only take in-app drags; the box only external ones.
            Vector2 row = Mid(host, "Item 4");
            host.DropFiles(row.X, row.Y, "/tmp/b.txt");
            host.Settle();
            await Assert.That((app.FileDrops, app.Drops)).IsEqualTo((2, 0));
            Vector2 item0 = Mid(host, "Item 0");
            host.DragTo(item0.X, item0.Y, box.X, box.Y);
            host.Settle();
            await Assert.That((app.FileDrops, app.Drops)).IsEqualTo((2, 0));
        }
    }

    [Test]
    public async Task TheDumpAndScriptShowDragAndDrop()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var (host, app) = Make(fonts);
        using (host)
        {
            string dump = host.Dump();
            await Assert.That(dump).Contains("button \"Item 0\" draggable drop focusable");
            await Assert.That(dump).Contains("button \"Item 3\" disabled draggable drop");
            await Assert.That(dump).Contains("scrollview \"Inbox\" drop");
            await Assert.That(dump).Contains("group \"Attachments\" drop");

            string path = Path.Combine(Path.GetTempPath(), "gpu-cs-drop.txt");
            var output = new StringWriter();
            int code = HeadlessScript.Execute(host, new StringReader($"""
                drag "Item 1" "Item 101"
                dropfile "Attachments" "{path}"
                droptext "Attachments" "some text"
                """), output, interactive: false);
            await Assert.That(code).IsEqualTo(0).Because(output.ToString());
            await Assert.That(app.Lists[1].Contains(1)).IsTrue();
            await Assert.That(app.FileDrops).IsEqualTo(2);
            await Assert.That(app.Text).IsEqualTo("some text");
        }
    }

    /// <summary>
    /// Under NativeAOT: dragging a row about, with its preview and highlight, and dropping it allocate nothing once
    /// warm.
    /// </summary>
    [Test]
    [NotInParallel] // allocation counters
    public async Task DraggingAllocatesNothing()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var (host, app) = Make(fonts);
        using (host)
        {
            // Over to the Archive and back again, dropped where it started: the lists end as they began. The
            // positions are found once (finding by name builds the semantic tree, which allocates).
            Vector2 item5 = Mid(host, "Item 5"), item103 = Mid(host, "Item 103");
            host.DragTo(item5.X, item5.Y, item103.X, item103.Y - 8, steps: 10);
            host.Settle();
            Vector2 from = Mid(host, "Item 5"), back = Mid(host, "Item 6");
            host.DragTo(from.X, from.Y, back.X, back.Y - 8, steps: 10);
            host.Settle();
            void Round()
            {
                host.DragTo(item5.X, item5.Y, item103.X, item103.Y - 8, steps: 10);
                host.Settle();
                host.DragTo(from.X, from.Y, back.X, back.Y - 8, steps: 10);
                host.Settle();
            }

            for (int i = 0; i < 5; i++)
            {
                Round();
            }

            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 20; i++)
            {
                Round();
            }

            long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
            await Assert.That(app.Drops).IsEqualTo(52);
            await Assert.That(app.Lists[0][5]).IsEqualTo(5);
            await Allocations.AssertNone(bytes);
        }
    }

    /// <summary>A card with two lines of text and a dot, lifted a little larger as it drags.</summary>
    private sealed class CardDragApp : UiApp<DMsg>
    {

        protected override void Update(UiContext ctx, DMsg msg) { }

        private static void Face(Ui<DMsg> ui)
        {
            ui.Text("Pick a typeface").Key(1).FontSize(15).Bold();
            ui.Text("Nov 24, two steps").Key(2).FontSize(12);
            // The clock 28.4 px in: half a device pixel at 1.25, where float error rounded it either way as the card
            // moved.
            using (ui.Row().Key(3).Gap(6.4f).AlignItems(Align.Center).Begin())
            {
                ui.Box().Key(1).Size(10, 10).Radius(5).Fill(Scenes.Accent);
                ui.Icon(Clock).Key(2).Size(14, 14).TextColor(new ColorF(0.8f, 0.8f, 0.85f));
                ui.Text("Nov 24").Key(3).FontSize(12);
            }
        }

        private static readonly GpuCs.Imaging.VectorPath Clock = GpuCs.Imaging.VectorPath
            .Parse("M12 3.5a8.5 8.5 0 1 1 0 17 8.5 8.5 0 0 1 0-17zM12 7.5V12l3 2")
            .WithStroke(1.75f, GpuCs.Imaging.LineCap.Round, GpuCs.Imaging.LineJoin.Round);

        protected override void Render(Ui<DMsg> ui)
        {
            ui.Root.Padding(20).Fill(new ColorF(1, 1, 1));
            using (ui.Column().Key(1)
                .Size(180, 90).Padding(12).Gap(6)
                .Radius(10).Fill(Scenes.Panel).Morph(77).Draggable(1).Begin())
            {
                Face(ui);
            }

            if (ui.Drag.Active)
            {
                using (ui.DragPreview().Key(2).Begin())
                using (ui.Column().Key(1)
                    .Size(180, 90).Padding(12).Gap(6)
                    .Radius(10).Fill(Scenes.Panel).Scale(1.03f).Morph(77).Begin())
                {
                    Face(ui);
                }
            }
        }
    }

    [Test]
    public async Task ADraggedCardMovesAsOnePieceAtAFractionalScale()
    {
        // At scale 1.25 the pointer's logical positions fall between device pixels. Each line of text and each shape
        // inside the preview used to snap on its own and step a pixel against the others: the card wobbled inside.
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new CardDragApp();
        using var host = new HeadlessHost(app,
            new HeadlessOptions { Width = 600, Height = 400, Scale = 1.25f, Fonts = fonts });
        host.Settle();
        const float Scale = 1.25f;
        host.PointerDown(60, 50);
        host.PointerMove(80, 70);
        host.PointerMove(200, 150);
        host.Settle();
        byte[]? first = null;
        int width = (int)(200 * Scale), height = (int)(110 * Scale), worst = 0;
        for (int i = 0; i < 40; i++)
        {
            // One move a frame, as a hand drags: nothing gets to rest between moves.
            host.PointerMove(200 + i * 0.3f, 150 + i * 0.7f);
            host.Advance(1.0 / 60, 1.0 / 60);
            await Assert.That(host.Snapshot.TryGetBounds(app.Tree.NoHitVisualIds[0], out RectF preview)).IsTrue();
            GpuCs.Diagnostics.RgbaImage img = host.Capture();
            int ox = (int)MathF.Round(preview.X * Scale) - 8, oy = (int)MathF.Round(preview.Y * Scale) - 8;
            var crop = new byte[width * height * 4];
            for (int y = 0; y < height; y++)
            {
                img.Pixels.AsSpan(((oy + y) * img.Width + ox) * 4, width * 4).CopyTo(crop.AsSpan(y * width * 4));
            }

            if (first is null)
            {
                first = crop;
                continue;
            }

            for (int index = 0; index < crop.Length; index++)
            {
                worst = Math.Max(worst, Math.Abs(crop[index] - first[index]));
            }
        }

        host.PointerUp(200, 150);
        await Assert.That(worst).IsLessThanOrEqualTo(2);
    }
}

public enum HintAct : byte { Enter, Leave, Files }

public readonly record struct HintMsg(HintAct Act);

/// <summary>
/// A page that shows a drop card only while a drag from another app is over the window, as a file manager's
/// "drop to extract" hint, and notes the clock each render.
/// </summary>
internal sealed class DropHintApp : UiApp<HintMsg>
{
    public bool Hinting;
    public bool Twin;
    public double RenderedAt;
    public readonly List<HintAct> Heard = [];

    protected override void Render(Ui<HintMsg> ui)
    {
        RenderedAt = ui.Now;
        ui.OnFileDrag(new HintMsg(HintAct.Enter), new HintMsg(HintAct.Leave));
        ui.Root.Padding(16);
        ui.Text("Archive");
        if (Twin)
        {
            ui.Button(new HintMsg(HintAct.Leave), "Drop to extract", key: "twin");
        }

        if (Hinting)
        {
            using (ui.Box().Key("hint").Role(Role.Group).Label("Drop to extract").Size(200, 120)
                .OnFileDrop(new HintMsg(HintAct.Files)).Begin())
            {
                ui.Text("Drop to extract");
            }
        }
    }

    protected override void Update(UiContext ui, HintMsg message)
    {
        Heard.Add(message.Act);
        Hinting = message.Act == HintAct.Enter;
    }
}

public class DropHintTests
{
    // What the page heard, in order.
    private static string Heard(DropHintApp app) => string.Join(" ", app.Heard);

    // A drag from another app coming in and going sends the page's OnFileDrag messages: enter as it arrives, leave
    // when it leaves or after the drop's own message, once a drag each.
    [Test]
    public async Task ADragFromAnotherAppSaysWhenItComesAndGoes()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new DropHintApp();
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 480, Height = 320, Fonts = fonts });
        host.Settle();
        host.DragExternalTo(240, 160);
        host.DragExternalTo(250, 170);
        host.Settle();
        await Assert.That(Heard(app)).IsEqualTo("Enter");
        await Assert.That(host.Find("Drop to extract", Role.Group)).IsNotNull();

        host.LeaveExternalDrag();
        host.Settle();
        await Assert.That(Heard(app)).IsEqualTo("Enter Leave");
        await Assert.That(app.Hinting).IsFalse();

        app.Heard.Clear();
        host.DragExternalTo(240, 160);
        host.Settle();
        SemanticNode hint = host.Find("Drop to extract", Role.Group);
        host.DragExternalTo(hint.Bounds.X + 20, hint.Bounds.Y + 20);
        host.DropHeldFiles("/tmp/a.7z");
        host.Settle();
        await Assert.That(Heard(app)).IsEqualTo("Enter Files Leave");
    }

    // A render reads the window's clock as Update does.
    [Test]
    public async Task ARenderReadsTheClock()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new DropHintApp();
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 480, Height = 320, Fonts = fonts });
        host.Settle();
        host.Advance(2);
        host.DragExternalTo(240, 160);
        host.Settle();
        await Assert.That(app.RenderedAt).IsGreaterThan(1.9);
    }

    // A script holds a drag from another app over the window, names what the page shows only during it, looks, and
    // drops on it or takes it away again.
    [Test]
    public async Task AScriptHoldsADragFromAnotherAppAndDropsOnWhatItShows()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new DropHintApp();
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 480, Height = 320, Fonts = fonts });
        host.Settle();
        var output = new StringWriter();
        int code = HeadlessScript.Execute(host, new StringReader("""
            dragfile "Drop to extract" group
            find "Drop to extract"
            leavedrag
            dropfile "Drop to extract" "/tmp/a.7z"
            """), output, interactive: false);
        await Assert.That(code).IsEqualTo(0).Because(output.ToString());
        await Assert.That(Heard(app)).IsEqualTo("Enter Leave Enter Files Leave");
        await Assert.That(host.ExternalDragHeld).IsFalse();
    }

    // A drop names its target as other commands do, by name and role, the role read from the word after the name
    // when it names one and no file: here a button shares the drop card's name.
    [Test]
    public async Task AScriptDropsOnTheElementOfTheRoleItNames()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new DropHintApp { Twin = true };
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 480, Height = 320, Fonts = fonts });
        host.Settle();
        var output = new StringWriter();
        int code = HeadlessScript.Execute(host, new StringReader("""
            dropfile "Drop to extract" group "/tmp/a.7z"
            """), output, interactive: false);
        await Assert.That(code).IsEqualTo(0).Because(output.ToString());
        await Assert.That(Heard(app)).IsEqualTo("Enter Files Leave");
    }
}
