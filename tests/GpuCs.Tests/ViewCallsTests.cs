using System.Numerics;
using System.Reflection;
using GpuCs.Hosting;
using GpuCs.Text;
using GpuCs.UI;

namespace GpuCs.Tests;

// What a command can call on the app it can call on a page or view too, by the same name and with the same values
// (less the UiContext the app's own takes first): a page awaiting a file dialog, focusing a field or scrolling a
// list writes it as the app does. One added to the app alone fails here until its view twin is added, or it's
// named below as the app's own.
public class ViewCallsTests
{
    // The app's alone: its settings for the window (a page reads Colors, not Theme), the tree and what a host,
    // the inspector or a screen reader drives.
    private static readonly HashSet<string> AppsOwn =
    [
        "Theme", "FollowsSystemTheme", "Motion", "TooltipDelay", "MiddleClickScrolls", "RightClickGoesOnPastMenus",
        "Spelling", "Tree", "SemanticTree", "SemanticActions", "RenderStats",
        "Inspector", "InspectorShortcut", "OpenInspector", "CloseInspector",
    ];

    [Test]
    public async Task EveryCallACommandMakesOnTheAppAViewMakesToo()
    {
        const BindingFlags Any = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        Type app = typeof(UiApp<Command>);
        HashSet<string> view = [.. typeof(UiView<Command>).GetMethods(Any)
            .Where(method => method.IsPublic || method.IsFamily)
            .Select(method => Signature(method, false))];
        HashSet<string> viewProperties =
            [.. typeof(UiView<Command>).GetProperties(Any).Select(property => property.Name)];
        List<string> missing = [];
        const BindingFlags Own = BindingFlags.Instance | BindingFlags.Public | BindingFlags.DeclaredOnly;
        foreach (MethodInfo method in app.GetMethods(Own))
        {
            string signature = Signature(method, true);
            bool viewHasIt = view.Contains(signature) || AppsOwn.Contains(method.Name);
            if (!method.IsSpecialName && !method.IsVirtual && !viewHasIt)
            {
                missing.Add(signature);
            }
        }

        foreach (PropertyInfo property in app.GetProperties(Own))
        {
            if (!viewProperties.Contains(property.Name) && !AppsOwn.Contains(property.Name))
            {
                missing.Add(property.Name);
            }
        }

        missing.Sort(StringComparer.Ordinal);
        await Assert.That(string.Join("\n", missing.Distinct())).IsEqualTo("");
    }

    private static string Signature(MethodInfo method, bool dropContext)
    {
        IEnumerable<ParameterInfo> values = method.GetParameters();
        if (dropContext && method.GetParameters() is [{ ParameterType.Name: "UiContext" }, ..])
        {
            values = values.Skip(1);
        }

        return $"{method.Name}({string.Join(", ", values.Select(value => value.ParameterType.Name))})";
    }
}

// A reader made a View, as an app's dialogs and viewers are: its text parsed on another thread, Copy greyed with no
// selection, and its rows fitted to the height it's been given.
internal sealed partial class ReaderView : View
{
    public string Body = "Loading";
    public bool CanCopy, HadSelection;
    public string Copied = "";
    public float LaidOutHeight, ShownHeight;
    private char[] _copy = new char[8];

    protected override void Render()
    {
        CanCopy = HasTextSelection;
        Button("Select all", SelectAllCommand);
        Button("Copy", CopyCommand);
        using (Column(id: "reader").Grow().Selectable().OnResize(FitRowsCommand))
        {
            Text(Body, id: "body");
        }
    }

    // The parse ends on the thread pool, and asks for a render.
    public void Parsed(string body)
    {
        Body = body;
        Invalidate();
    }

    [Command]
    private void SelectAll() => SelectAllText("reader");

    [Command]
    private void Copy()
    {
        HadSelection = HasTextSelection;
        int length = SelectedText(ref _copy);
        Copied = new string(_copy, 0, length);
    }

    [Command]
    private void FitRows()
    {
        LaidOutHeight = LaidOutBoundsOf("reader").Height;
        ShownHeight = BoundsOf("reader").Height;
    }
}

internal sealed partial class ReaderApp : App
{
    public readonly ReaderView Reader = new();

    protected override void Render()
    {
        using (Content("Reader"))
        {
            Place(Reader);
        }
    }
}

public class ViewGapsTests
{
    // Work finishing on another thread asks for a render, and the window draws what it left; before the view is
    // shown it asks nothing (the first render draws it anyway).
    [Test]
    public async Task AViewsWorkOnAnotherThreadRendersItAgain()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new ReaderApp();
        app.Reader.Parsed("Early");
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 400, Height = 300, Fonts = fonts });
        host.Settle();
        await Assert.That(host.Find("Early", Role.Text).Name).IsEqualTo("Early");

        var worker = new Thread(() => app.Reader.Parsed("Parsed on a worker"));
        worker.Start();
        worker.Join();
        host.Settle();
        await Assert.That(host.Find("Parsed on a worker", Role.Text).Name).IsEqualTo("Parsed on a worker");
    }

    // Copy finds nothing selected, then the selection once there is one.
    [Test]
    public async Task AViewReadsTheSelectedText()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new ReaderApp();
        app.Reader.Body = "Read me";
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 400, Height = 300, Fonts = fonts });
        host.Settle();
        await Assert.That(app.Reader.CanCopy).IsFalse();

        host.Click("Copy", Role.Button);
        await Assert.That(app.Reader.HadSelection).IsFalse();
        await Assert.That(app.Reader.Copied).IsEqualTo("");

        host.Click("Select all", Role.Button);
        host.Settle();
        host.Click("Copy", Role.Button);
        await Assert.That(app.Reader.HadSelection).IsTrue();
        await Assert.That(app.Reader.Copied).IsEqualTo("Read me");
    }

    // Text selected with the pointer renders the page again, so a Copy greyed by HasTextSelection lights up.
    [Test]
    public async Task SelectingWithThePointerRendersThePageAgain()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new ReaderApp();
        app.Reader.Body = "Read me please";
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 400, Height = 300, Fonts = fonts });
        host.Settle();
        RectF body = host.Find("Read me please", Role.Text).Bounds;
        host.DragTo(body.X + 1, body.Y + (body.Height / 2), body.Right - 1, body.Y + (body.Height / 2));
        host.Settle();
        await Assert.That(app.Reader.CanCopy).IsTrue();
    }

    // A drop command in a view reads the drag it ends, and a context menu's where it was asked for, as one in the
    // app does: no render is running then.
    [Test]
    public async Task AViewsDropCommandReadsTheDrag()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new BoardApp();
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 400, Height = 300, Fonts = fonts });
        host.Settle();
        host.Drag("Build", "Done");
        await Assert.That(string.Join(",", app.Board.Done)).IsEqualTo("Build");

        RectF ship = host.Find("Ship", Role.Text).Bounds;
        host.ContextClick(ship.X + 4, ship.Y + 4);
        await Assert.That(app.Board.MenuAt).IsEqualTo(new Vector2(ship.X + 4, ship.Y + 4));
    }

    // A resize command reads the height the layout just gave, where the frame on screen still has the old one.
    [Test]
    public async Task AViewsResizeCommandReadsItsNewSize()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new ReaderApp();
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 400, Height = 300, Fonts = fonts });
        host.Settle();
        float before = app.Reader.LaidOutHeight;
        host.Resize(400, 500);
        host.Settle();
        await Assert.That(app.Reader.LaidOutHeight).IsEqualTo(before + 200).Within(1f);
        await Assert.That(app.Reader.ShownHeight).IsEqualTo(before).Within(1f);
    }
}

// A board made a View: its drop command reads what's dragged, as an app's does, outside any render.
internal sealed partial class BoardView : View
{
    public readonly List<string> Done = [];
    public Vector2 MenuAt;
    private static readonly string[] Cards = ["Plan", "Build", "Ship"];

    protected override void Render()
    {
        using (Row().Gap(40).Pad(20))
        {
            using (Column(id: "todo", role: Role.List, label: "To do").Width(120).Gap(8))
            {
                for (int card = 0; card < Cards.Length; card++)
                {
                    Text(Cards[card], id: card).Pad(6).Draggable(card).OnContextMenu(MenuCommand);
                }
            }

            Box(id: "done", role: Role.List, label: "Done").Width(120).Height(200).OnDrop(DroppedCommand);
        }
    }

    [Command]
    private void Dropped() => Done.Add(Cards[(int)Drag.Payload]);

    [Command]
    private void Menu() => MenuAt = ContextPoint;
}

internal sealed partial class BoardApp : App
{
    public readonly BoardView Board = new();

    protected override void Render()
    {
        using (Content("Board"))
        {
            Place(Board);
        }
    }
}
