using System.Runtime.CompilerServices;
using GpuCs.Hosting;
using GpuCs.Imaging;
using GpuCs.UI;

namespace GpuCs.Tests;

[NotInParallel(nameof(VectorPathLifetimeTests))]
public class VectorPathLifetimeTests
{
    // A diagram's worth of path: a box and a line in two colours, made anew as an edited diagram is.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static VectorPath Diagram(int edit) =>
        VectorPath.Layered(
            new RectF(0, 0, 100, 60),
            new IconLayer(VectorPath.Parse($"M10 10h{40 + edit}v30H10z", new RectF(0, 0, 100, 60)), ColorF.White),
            new IconLayer(
                VectorPath.Parse("M50 25h40", new RectF(0, 0, 100, 60)).WithStroke(2), new ColorF(1, 0, 0, 1)));

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int MadeAndLetGo(int edit) => Diagram(edit).Id;

    // The id of each of a diagram's layers, the diagram let go of.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int[] LayersMadeAndLetGo(int edit)
    {
        VectorPath diagram = Diagram(edit);
        return [.. diagram.Layers.ToArray().Select(layer => layer.Path.Id)];
    }

    // A holder of one diagram, made where no temporary of the test's own can keep it.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static VectorPath?[] Held(out int id)
    {
        VectorPath path = Diagram(1);
        id = path.Id;
        return [path];
    }

    private static void Collect()
    {
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
    }

    // A path the app lets go of is collected, its id finding nothing: a diagram edited live, made anew each edit,
    // doesn't keep every version it was.
    [Test]
    public async Task APathLetGoOfIsCollected()
    {
        int[] ids = [.. Enumerable.Range(0, 50).Select(MadeAndLetGo)];
        int[] layers = [.. Enumerable.Range(100, 50).SelectMany(LayersMadeAndLetGo)];
        Collect();
        await Assert.That(ids.Count(id => VectorPath.Find(id) != null)).IsEqualTo(0);
        // its parsed layers too (all but the line, the same in every diagram, which another diagram's test may hold)
        await Assert.That(layers.Where((_, at) => at % 2 == 0).Count(id => VectorPath.Find(id) != null)).IsEqualTo(0);
    }

    // Parse remembers what it made while anything holds it: the same data gives the same path, so it can be called
    // in a render.
    [Test]
    public async Task ParseGivesTheSamePathWhileItIsHeld()
    {
        VectorPath first = VectorPath.Parse("M3 3h18v18H3z");
        Collect();
        await Assert.That(ReferenceEquals(VectorPath.Parse("M3 3h18v18H3z"), first)).IsTrue();
    }

    // An element showing a path holds it, the app keeping no reference of its own, until it no longer shows it.
    [Test]
    public async Task AnElementHoldsThePathItShows()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        VectorPath?[] holder = Held(out int id);
        bool shown = true;
        var app = new SceneApp(ui =>
        {
            if (shown && holder[0] is { } path)
            {
                ui.Icon(path, label: "Diagram").Size(100, 60);
            }
            else if (shown)
            {
                ui.Box().Size(100, 60);
            }
        });
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 200, Height = 100, Fonts = fonts });
        host.Settle();
        holder[0] = null;
        Collect();
        await Assert.That(VectorPath.Find(id) != null).IsTrue();

        shown = false;
        app.Rerender();
        host.Settle();
        app.Rerender();
        host.Settle();
        Collect();
        await Assert.That(VectorPath.Find(id) != null).IsFalse();
    }
}
