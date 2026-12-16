using GpuCs.Hosting;
using GpuCs.Platform;
using GpuCs.Text;
using GpuCs.UI;

namespace GpuCs.Tests;

// A picker shows its value, "Large", and a screen reader should hear what it picks, "Model: Large". The text button's
// own text was named label, so label: given for the name bound to it and the call fell to the icon overload, the error
// naming VectorPath (found porting an app). The text is text now, and label: names the button as on every element.
public class ButtonLabelTests
{
    [Test]
    public async Task ATextButtonIsNamedByItsLabelAndShowsItsText()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new PickerApp();
        using HeadlessHost host = CommandTests.Open(app, fonts);
        host.Settle();

        SemanticNode model = host.Find("Model: Large", Role.Button);
        SemanticNode effort = host.Find("Effort: High", Role.Button);
        await Assert.That(model.Bounds.Width).IsGreaterThan(0);
        await Assert.That(effort.Bounds.Width).IsGreaterThan(0);
    }
}

internal sealed partial class PickerApp : ComponentApp
{
    [Command]
    private void Pick()
    {
    }

    protected override void Render()
    {
        using (Row().Gap(8).Pad(8))
        {
            Button("Large", PickCommand, ButtonKind.Ghost, label: "Model: Large");
            Button(GpuCs.UI.Icons.ChevronDown, "High", PickCommand, label: "Effort: High");
        }
    }
}
