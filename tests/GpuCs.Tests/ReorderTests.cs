using GpuCs.Desktop;
using GpuCs.Motion;
using GpuCs.Text.FreeType;
using GpuCs.UI;

namespace GpuCs.Tests;

// Reordering by drag with Drag.Slot, DropGap and Reorder.Move: tabs of different widths, the dragged one left out
// and a gap where it would land. The slot is read from the tabs' own sizes, and the gap moving doesn't move it.
public class ReorderTests
{
    private static readonly float[] Widths = [60, 120, 80];

    private sealed class TabsApp : UiApp<SubMsg>
    {
        public readonly List<int> Order = [0, 1, 2];

        protected override void Render(Ui<SubMsg> ui)
        {
            ui.Root.Fill(new ColorF(0, 0, 0, 1)).Padding(40);
            int dragged = Drag.Active ? (int)Drag.Payload : -1;
            var drop = new SubMsg(1);
            int gap = dragged < 0 ? -1 : ui.DropSlot(drop, Order.IndexOf(dragged));
            using (ui.Row().Key(1)
                .Width(500).Height(40).Gap(4)
                .OnDrop(drop).Animate(SpringSpec.Snappy).Label("Strip").Begin())
            {
                int shown = 0;
                for (int i = 0; i <= Order.Count; i++)
                {
                    if (shown == gap)
                    {
                        ui.DropGap().Key(-1);
                        gap = -1;
                    }

                    if (i == Order.Count)
                    {
                        break;
                    }

                    int id = Order[i];
                    if (id == dragged)
                    {
                        continue;
                    }

                    shown++;
                    ui.Box().Key(10 + id).Size(Widths[id], 40).Fill(new ColorF(0.3f, 0.3f, 0.3f, 1))
                        .Draggable(id, DragAxis.Horizontal).Role(Role.Tab).Label($"Tab {id}");
                }
            }

            if (dragged >= 0)
            {
                using (ui.DragPreview().Key(99).Begin())
                {
                    ui.Box().Key(1)
                        .Size(Drag.SourceSize.X, Drag.SourceSize.Y)
                        .Fill(new ColorF(0.5f, 0.5f, 0.5f, 1)).Lifted();
                }
            }
        }

        protected override void Update(UiContext ui, SubMsg message)
        {
            if (message.Act == 1)
            {
                Reorder.Move(Order, Order.IndexOf((int)Drag.Payload), Drag.Slot);
            }
        }
    }

    [Test]
    public async Task TheSlotFollowsTheLeadingEdgeAmongTabsOfDifferentWidths()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new TabsApp();
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 640, Height = 200, Fonts = fonts });
        host.Settle();
        RectF strip = host.Find("Strip").Bounds;
        float y = strip.Y + 20, grab = 30;
        // The pointer where tab 0's leading edge is `lead` px into the strip.
        float At(float lead) => strip.X + lead + grab;

        host.PointerDown(At(0), y);
        host.PointerMove(At(50), y);
        host.Settle();
        await Assert.That(app.Drag.Slot).IsEqualTo(0);

        // Without tab 0, tab 1 (120) is at 0 and tab 2 (80) at 124: slot 1 from 62, slot 2 from 166.
        host.PointerMove(At(70), y);
        host.Settle();
        await Assert.That(app.Drag.Slot).IsEqualTo(1);
        host.Advance(0.5, 1.0 / 60); // the gap has moved and the tabs have slid: the slot holds
        host.PointerMove(At(71), y);
        host.Settle();
        await Assert.That(app.Drag.Slot).IsEqualTo(1);

        host.PointerMove(At(160), y);
        host.Settle();
        await Assert.That(app.Drag.Slot).IsEqualTo(1);
        host.PointerMove(At(170), y);
        host.Settle();
        await Assert.That(app.Drag.Slot).IsEqualTo(2);

        host.PointerUp(At(170), y);
        host.Settle();
        await Assert.That(string.Join(",", app.Order)).IsEqualTo("1,2,0");
    }

    [Test]
    public async Task MoveKeepsTheOthersInOrder()
    {
        int[] items = [0, 1, 2, 3, 4];
        Reorder.Move(items.AsSpan(), 1, 3);
        await Assert.That(string.Join(",", items)).IsEqualTo("0,2,3,1,4");
        Reorder.Move(items.AsSpan(), 4, 0);
        await Assert.That(string.Join(",", items)).IsEqualTo("4,0,2,3,1");
        Reorder.Move(items.AsSpan(), 0, 99);
        await Assert.That(string.Join(",", items)).IsEqualTo("0,2,3,1,4");
    }
}
