using GpuCs.Desktop;
using GpuCs.Text.FreeType;
using GpuCs.UI;

namespace GpuCs.Tests;

/// <summary>
/// A held <c>OnDrag</c> element that goes, is disabled or has a modal opened over it hears a cancelled release, as for
/// Escape, rather than staying pressed with a release that never comes.
/// </summary>
public class HeldDragGivenUpTests
{
    public enum Change { Remove, Disable, Dialog }

    private enum Act { Drag, Remove, Disable, Dialog, Close }

    private sealed class PadApp : UiApp<Act>
    {
        public readonly PointerDrag Pad = new();
        public readonly List<(DragPhase Phase, bool Cancelled)> Drags = [];
        public bool Shown = true;
        public bool Disabled;
        public bool DialogOpen;

        protected override void Render(Ui<Act> ui)
        {
            ui.Root.Fill(ui.Theme.Background).Padding(16);
            if (Shown)
            {
                ui.Box()
                    .Key(1)
                    .Size(120, 60)
                    .Fill(ui.Theme.Surface)
                    .Label("Pad")
                    .Role(Role.Group)
                    .Disabled(Disabled)
                    .OnDrag(Pad, Act.Drag);
            }

            if (DialogOpen)
            {
                using (ui.Dialog().Key(2).OnDismiss(Act.Close).Label("Note").Begin())
                {
                    ui.Button(Act.Close, "Close", key: 1);
                }
            }
        }

        protected override void Update(UiContext ui, Act message)
        {
            switch (message)
            {
                case Act.Drag:
                    Drags.Add((Pad.Phase, Pad.Cancelled));
                    break;
                case Act.Remove:
                    Shown = false;
                    break;
                case Act.Disable:
                    Disabled = true;
                    break;
                case Act.Dialog:
                    DialogOpen = true;
                    break;
                case Act.Close:
                    DialogOpen = false;
                    break;
            }
        }
    }

    [Test]
    [Arguments(Change.Remove)]
    [Arguments(Change.Disable)]
    [Arguments(Change.Dialog)]
    public async Task AHeldDragHearsACancelledReleaseWhenItsElementCanNoLongerTakeIt(Change change)
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new PadApp();
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 400, Height = 300, Fonts = fonts });
        host.Settle();
        RectF pad = host.Find("Pad", Role.Group).Bounds;
        float x = pad.X + 20;
        float y = pad.Y + 20;
        host.PointerDown(x, y);
        host.PointerMove(x + 10, y);
        host.Settle();
        await Assert.That(app.Pad.Held).IsTrue();

        Act act = change switch
        {
            Change.Remove => Act.Remove,
            Change.Disable => Act.Disable,
            _ => Act.Dialog,
        };
        app.Post(act);
        host.Settle();
        await Assert.That(app.Pad.Held).IsFalse();
        await Assert.That(app.Pad.Cancelled).IsTrue();
        await Assert.That(app.Drags[^1]).IsEqualTo((DragPhase.Up, true));
        int heard = app.Drags.Count;

        // The release that follows is nobody's: the pad hears nothing more.
        host.PointerMove(x + 20, y);
        host.PointerUp(x + 20, y);
        host.Settle();
        await Assert.That(app.Drags.Count).IsEqualTo(heard);
    }
}
