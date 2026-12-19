using GpuCs.Diagnostics;
using GpuCs.Hosting;
using GpuCs.Text.FreeType;
using GpuCs.UI;

namespace GpuCs.Tests;

/// <summary>A checkbox, a radio and a switch, each with a long label in a row beside a button.</summary>
internal sealed class LongLabelsApp(bool oneLine = false) : App<Pick>
{
    private const string Long = "Drink a glass of water before breakfast every single morning";
    private bool _done;

    protected override void Render()
    {
        Root.Pad(12).Gap(8);
        using (Row().Gap(8).ItemsCenter())
        {
            Element<Pick> box = Checkbox(Long, _done, new Pick(0)).Grow();
            if (oneLine)
            {
                box.Wrap(false).Ellipsis();
            }

            Button("Remove", new Pick(1));
        }

        using (Row().Gap(8).ItemsCenter())
        {
            Radio(Long, true, new Pick(2)).Grow();
            Button("Clear", new Pick(3));
        }

        using (Row().Gap(8).ItemsCenter())
        {
            Switch(Long, false, new Pick(4)).Grow();
            Button("Reset", new Pick(5));
        }
    }

    protected override void Update(UiContext ui, Pick message)
    {
        if (message.Index == 0)
        {
            _done = !_done;
        }
    }
}

public class ChoiceLabelTests
{
    private const string Long = "Drink a glass of water before breakfast every single morning";

    [Test]
    public async Task ALongLabelWrapsInANarrowRowAndTheWholeOfItStillTicks()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        using var host = new HeadlessHost(
            new LongLabelsApp(),
            new HeadlessOptions { Width = 320, Height = 400, Fonts = fonts });
        host.Settle();

        List<ElementProblem> problems = host.Check();
        await Assert.That(problems).IsEmpty().Because(string.Join("\n", problems));

        SemanticNode box = host.Find(Long, Role.Checkbox);
        SemanticNode remove = host.Find("Remove", Role.Button);
        await Assert.That(box.Bounds.Right).IsLessThanOrEqualTo(remove.Bounds.X);
        await Assert.That(box.Bounds.Height).IsGreaterThan(40f).Because("the label goes onto more lines");

        host.Click(Long, Role.Checkbox);
        host.Settle();
        await Assert.That(host.Find(Long, Role.Checkbox).Is(SemanticState.Checked)).IsTrue();
    }

    [Test]
    public async Task TextSettingsOnACheckboxReachItsLabel()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        using var host = new HeadlessHost(
            new LongLabelsApp(oneLine: true),
            new HeadlessOptions { Width = 320, Height = 400, Fonts = fonts });
        host.Settle();

        SemanticNode box = host.Find(Long, Role.Checkbox);
        await Assert.That(box.Bounds.Height).IsLessThan(30f).Because("Wrap(false).Ellipsis() keeps it to one line");
        List<ElementProblem> problems = host.Check();
        await Assert.That(problems).IsEmpty().Because(string.Join("\n", problems));
    }
}
