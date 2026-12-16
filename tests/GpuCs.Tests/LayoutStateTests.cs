using System.Numerics;
using GpuCs.Hosting;
using GpuCs.Platform;
using GpuCs.Text.FreeType;
using GpuCs.UI;

namespace GpuCs.Tests;

// Children one above the other from the right, each as far in as the last was wide: a layout no row or column does.
internal sealed class Staircase : LayoutState, IValueSource
{
    private float _step = 10;

    public int Laid { get; private set; }

    public float StepDown
    {
        get => _step;
        set
        {
            _step = value;
            Changed();
        }
    }

    public double Value { get; private set; }

    public double Minimum => 0;

    public double Maximum => 1000;

    public double Step => 5;

    protected override void OnLayout()
    {
        Laid++;
        float x = Room.X;
        float y = 0;
        for (int child = 0; child < Count && child < 2; child++) // a third isn't placed
        {
            Vector2 size = SizeOf(child);
            x -= size.X;
            Place(child, x, y, size.X, size.Y);
            y += size.Y + _step;
        }

        Value = y;
    }
}

internal sealed class StaircaseApp : UiApp<ControlMsg>
{
    public readonly Staircase Stairs = new();

    protected override void Render()
    {
        Root.Pad(20);
        using (Column(id: 1, role: Role.Group, label: "Stairs").FillWidth().Height(200).Layout(Stairs))
        {
            Step("A", 50);
            Step("B", 70);
            Step("C", 90);
            Box(id: "mark", role: Role.ProgressBar)
                .Size(10, 10)
                .Pin(Align.Start, Align.End)
                .Value(Stairs)
                .NamedByParent();
        }
    }

    private void Step(string name, float width) =>
        Box(id: name, role: Role.Button, label: name).Size(width, 30).Fill(Colors.Surface).OnClick(new ControlMsg(1));

    protected override void Update(UiContext ctx, ControlMsg msg) => Stairs.StepDown += 5;
}

public class LayoutStateTests
{
    [Test]
    public async Task AnElementLaysOutItsChildrenAsItsStateSays()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new StaircaseApp();
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 400, Height = 300, Fonts = fonts });
        host.Settle();
        await Assert.That(host.Find("A").Bounds).IsEqualTo(new RectF(330, 20, 50, 30));
        await Assert.That(host.Find("B").Bounds).IsEqualTo(new RectF(260, 60, 70, 30));
        await Assert.That(host.Find("C").Bounds.Width).IsEqualTo(0f);

        // Read when asked: the layout that worked it out ran after the render that described the element.
        SemanticNode mark = host.Find("Stairs", Role.ProgressBar);
        await Assert.That(mark.Value).IsEqualTo("80");
        await Assert.That(mark.Max).IsEqualTo(1000);
        await Assert.That(mark.Bounds.Bottom).IsEqualTo(220f);

        host.Click("A"); // a render with the state changed lays them out again
        host.Settle();
        await Assert.That(host.Find("B").Bounds.Y).IsEqualTo(65f);
        await Assert.That(host.Find("Stairs", Role.ProgressBar).Value).IsEqualTo("90");
    }
}
