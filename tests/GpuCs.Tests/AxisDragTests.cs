using System.Numerics;
using GpuCs.Desktop;
using GpuCs.Text.FreeType;
using GpuCs.UI;

namespace GpuCs.Tests;

// Tabs on a strip, made Draggable along one axis: the drag stays on the strip's line and inside it wherever the
// pointer goes, so the preview slides and the drop lands on the strip. A preview scaled up keeps its edges.
public class AxisDragTests
{
    private sealed class StripApp : UiApp<SubMsg>
    {
        public int Drops;
        public new DragState Drag => base.Drag;

        protected override void Render(Ui<SubMsg> ui)
        {
            ui.Root.Fill(new ColorF(0, 0, 0, 1)).Padding(40).Gap(8);
            using (ui.Row().Key(1).Width(400).Height(40).Fill(new ColorF(0.1f, 0.1f, 0.1f, 1)).OnDrop(new SubMsg(1)).Label("Strip").Begin())
                for (int i = 0; i < 3; i++)
                    ui.Box().Key(10 + i).Size(100, 40).Fill(new ColorF(0.2f, 0.2f, 0.2f, 1)).Draggable(i, DragAxis.Horizontal)
                        .Role(Role.Tab).Label($"Tab {i}");
            if (ui.Drag.Active)
                using (ui.DragPreview().Key(99).Begin())
                    ui.Box().Key(1).Size(ui.Drag.SourceSize.X, ui.Drag.SourceSize.Y).Fill(new ColorF(1, 1, 1, 1)).Scale(1.2f);
        }

        protected override void Update(UiContext ui, SubMsg m)
        {
            if (m.Act == 1) Drops++;
        }
    }

    [Test]
    public async Task AnAxisDragStaysOnItsLineAndInsideItsParent()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new StripApp();
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 640, Height = 400, Fonts = fonts });
        host.Settle();
        RectF strip = host.Find("Strip").Bounds, tab = host.Find("Tab 1", Role.Tab).Bounds;
        float x = tab.X + 30, y = tab.Y + 20;

        host.PointerDown(x, y);
        host.PointerMove(x + 20, y + 100); // down and to the right: only the right counts
        host.Settle();
        await Assert.That(app.Drag.Active).IsTrue();
        await Assert.That(app.Drag.Axis).IsEqualTo(DragAxis.Horizontal);
        await Assert.That(app.Drag.Point).IsEqualTo(new Vector2(x + 20, y));
        await Assert.That(app.Drag.OverTarget).IsTrue();

        // Far past the strip's right end: the tab stops with its right edge on the strip's.
        host.PointerMove(x + 1000, y - 80);
        host.Settle();
        await Assert.That(app.Drag.Point).IsEqualTo(new Vector2(strip.Right - 70, y));

        // The preview, scaled up 1.2, is whole: its left side shows 10 px left of where it's placed.
        float left = strip.Right - 100;
        Span<byte> p = host.Capture().Pixel((int)(left - 5), (int)y);
        await Assert.That(p[0]).IsGreaterThan((byte)200);

        // Released well below the strip: it still drops on the strip.
        host.PointerUp(x + 1000, y + 150);
        host.Settle();
        await Assert.That(app.Drops).IsEqualTo(1);
        await Assert.That(app.Drag.Active).IsFalse();
    }
}
