using GpuCs.Desktop;
using GpuCs.Platform;
using GpuCs.Text.FreeType;
using GpuCs.UI;

namespace GpuCs.Tests;

// A drag out of the window to another app, as a file manager drags files: the app hands the held press to the
// system, which keeps it until the release, and hears how the target took it.
public class DragOutTests
{
    private sealed class FilesApp : ComponentApp<TableMsg>
    {
        public readonly TableState TableState =
            new(new TableColumn("Name", 200, Share: 1), new TableColumn("Size", 100));
        public readonly PointerDrag NameDrag = new();
        public bool HandedOff;
        public bool Refused;
        public int MovesAfter;
        public int Ups;
        public bool UpCancelled;
        public DragOutResult? Ended;
        public int EndedThread = -1;

        protected override void Render()
        {
            using (Container<TableMsg> grid = Table(TableState, 6, new TableMsg(1)).Id(1).Label("Files"))
            {
                VirtualWindow rows = grid.RowsOnScreen;
                for (int row = rows.First; row < rows.End; row++)
                {
                    using (TableRow(TableState, row))
                    {
                        Text(TableApp.Name(row)).Id(1).OnDrag(NameDrag, new TableMsg(2));
                        Text(TableApp.Size(row)).Id(2);
                    }
                }
            }
        }

        protected override void Update(UiContext ui, TableMsg message)
        {
            if (message.Kind == 3)
            {
                Ended = DragOutAnswer;
                EndedThread = Environment.CurrentManagedThreadId;
                return;
            }

            if (message.Kind != 2)
            {
                return;
            }

            if (NameDrag.Phase == DragPhase.Up)
            {
                Ups++;
                UpCancelled = NameDrag.Cancelled;
                return;
            }

            if (NameDrag.Phase != DragPhase.Move)
            {
                return;
            }

            if (HandedOff)
            {
                MovesAfter++;
                return;
            }

            // Out past the window's edge: the system takes it from here.
            bool outside = NameDrag.WindowPoint.X >= ui.Width || NameDrag.WindowPoint.Y >= ui.Height;
            if (outside)
            {
                HandedOff = DragOut(ui, DragOutData.FromFiles("/home/me/Report 1.txt") with
                {
                    Actions = DragOutActions.Copy | DragOutActions.Move,
                }, new TableMsg(3));
                Refused = !HandedOff;
            }
        }
    }

    [Test]
    public async Task ADragPastTheWindowsEdgeGoesToTheSystemAndEndsThePress()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new FilesApp();
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 480, Height = 300, Fonts = fonts });
        host.Settle();
        RectF name = host.Find(TableApp.Name(2)).Bounds;
        float x = name.X + 10;
        float y = name.Y + (name.Height / 2);
        host.DragTo(x, y, 520, y, release: false);
        host.Settle();
        await Assert.That(app.HandedOff).IsTrue();
        await Assert.That(host.WindowControls.DragsOut).Count().IsEqualTo(1);
        HeadlessDragOut drag = host.WindowControls.DragsOut[0];
        await Assert.That(string.Join('|', drag.Data.Files)).IsEqualTo("/home/me/Report 1.txt");
        await Assert.That(drag.Data.UriList()).IsEqualTo($"file://{DriveForUri}/home/me/Report%201.txt\r\n");

        // The press ended there: the drag heard its release as given up, and what the system sends after is not
        // the app's, nor its release a click.
        await Assert.That(app.Ups).IsEqualTo(1);
        await Assert.That(app.UpCancelled).IsTrue();
        host.PointerMove(560, y);
        host.PointerUp(560, y);
        host.Settle();
        await Assert.That(app.MovesAfter).IsEqualTo(0);
        await Assert.That(app.Ups).IsEqualTo(1);
        await Assert.That(app.TableState.Action).IsNotEqualTo(TableAction.Activate);

        // The target moved the file: the system says so from its own thread, and Update hears it on the app's.
        int appThread = Environment.CurrentManagedThreadId;
        var system = new Thread(() => drag.End(DragOutResult.Moved));
        system.Start();
        system.Join();
        await Assert.That(app.Ended).IsNull();
        host.Settle();
        await Assert.That(app.Ended).IsEqualTo(DragOutResult.Moved);
        await Assert.That(app.EndedThread).IsEqualTo(appThread);

        // A press after it is the app's again.
        host.DragTo(x, y, x, y + 60);
        host.Settle();
        await Assert.That(app.Ups).IsEqualTo(2);
        await Assert.That(app.UpCancelled).IsFalse();
    }

    private sealed class AskingApp : ComponentApp<TableMsg>
    {
        public bool RenderSaw;
        public bool CommandSaw;
        public bool Begun;

        protected override void Render()
        {
            RenderSaw = CanDragOut;
            Text("Report 1.txt").Id(1).OnClick(new TableMsg(1));
        }

        protected override void Update(UiContext ui, TableMsg message)
        {
            CommandSaw = ui.CanDragOut;
            Begun = ui.BeginDragOut(DragOutData.FromFiles("/home/me/Report 1.txt"));
        }
    }

    // A page asks before it prepares files for a drag out, in a render or a command: a system that can't take one
    // says so before any work is done, rather than only when the files are ready.
    [Test]
    public async Task APageCanAskWhetherADragOutWillWorkBeforeItBegins()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new AskingApp();
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 300, Height = 200, Fonts = fonts });
        host.Settle();
        await Assert.That(app.RenderSaw).IsTrue();
        host.Click("Report 1.txt");
        host.Settle();
        await Assert.That(app.CommandSaw).IsTrue();
        await Assert.That(app.Begun).IsTrue();

        host.WindowControls.CanDragOut = false;
        host.Resize(320, 200); // renders again
        host.Settle();
        await Assert.That(app.RenderSaw).IsFalse();
        host.Click("Report 1.txt");
        host.Settle();
        await Assert.That(app.CommandSaw).IsFalse();
        await Assert.That(app.Begun).IsFalse();
        await Assert.That(host.WindowControls.DragsOut).Count().IsEqualTo(1);
    }

    // A path with no drive is on the current one on Windows, and its address says which: file:///C:/tmp/x.
    private static string DriveForUri => OperatingSystem.IsWindows() ? "/" + Path.GetFullPath("/")[..2] : "";

    [Test]
    public async Task UriListEscapesWhatAnAddressCantHold()
    {
        DragOutData data = DragOutData.FromFiles("/tmp/a b/ü#%.txt", "/tmp/x");
        string drive = DriveForUri;
        await Assert.That(data.UriList())
            .IsEqualTo($"file://{drive}/tmp/a%20b/%C3%BC%23%25.txt\r\nfile://{drive}/tmp/x\r\n");
        await Assert.That(data.PlainText()).IsEqualTo(data.UriList());
        await Assert.That(DragOutData.FromText("hi").PlainText()).IsEqualTo("hi");
    }
}
