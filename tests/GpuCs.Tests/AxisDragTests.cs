using System.Numerics;
using GpuCs.Desktop;
using GpuCs.Text.FreeType;
using GpuCs.UI;

namespace GpuCs.Tests;

// Tabs on a strip, made Draggable along one axis: the drag stays on the strip's line and inside it wherever the
// pointer goes, so the preview slides and the drop lands on the strip. A preview scaled up keeps its edges.
public class AxisDragTests
{
    private sealed class StripApp : ComponentApp<SubMsg>
    {
        public int Drops;

        protected override void Render()
        {
            Root.Fill(new ColorF(0, 0, 0, 1)).Pad(40).Gap(8);
            using (Row()
                .Id(1)
                .Width(400)
                .Height(40)
                .Fill(new ColorF(0.1f, 0.1f, 0.1f, 1))
                .OnDrop(new SubMsg(1))
                .Label("Strip"))
            {
                for (int i = 0; i < 3; i++)
                {
                    Box()
                        .Id(10 + i)
                        .Size(100, 40)
                        .Fill(new ColorF(0.2f, 0.2f, 0.2f, 1))
                        .Draggable(i, DragAxis.Horizontal)
                        .Role(Role.Tab)
                        .Label($"Tab {i}");
                }
            }

            if (Drag.Active)
            {
                using (DragPreview().Id(99))
                {
                    Box()
                        .Id(1)
                        .Size(Drag.SourceSize.X, Drag.SourceSize.Y)
                        .Fill(new ColorF(1, 1, 1, 1))
                        .Scale(1.2f);
                }
            }
        }

        protected override void Update(UiContext ui, SubMsg message)
        {
            if (message.Act == 1)
            {
                Drops++;
            }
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
        Span<byte> pixel = host.Capture().Pixel((int)(left - 5), (int)y);
        await Assert.That(pixel[0]).IsGreaterThan((byte)200);

        // Released well below the strip: it still drops on the strip.
        host.PointerUp(x + 1000, y + 150);
        host.Settle();
        await Assert.That(app.Drops).IsEqualTo(1);
        await Assert.That(app.Drag.Active).IsFalse();
    }

    // A list of twelve rows in a page that scrolls, the dragged row left out of the list while it's held, as the
    // Gallery's Reorder card does.
    private sealed class ListInPageApp : ComponentApp<SubMsg>
    {
        protected override void Render()
        {
            using (Column(id: 1).FillWidth().FillHeight().Pad(80).Scroll(ScrollMode.Vertical))
            {
                using (Column(id: 1, label: "List").Width(300).Height(200).Scroll(ScrollMode.Vertical))
                using (Column(id: 1).FillWidth().OnDrop(new SubMsg(1)))
                {
                    for (int row = 0; row < 12; row++)
                    {
                        if (Drag.Active && Drag.Payload == row)
                        {
                            continue;
                        }

                        Box(id: 10 + row, label: RowNames[row]).Height(40).FillWidth()
                            .Draggable(row, DragAxis.Vertical);
                    }
                }

                Box(id: 2).Width(300).Height(1000);
            }
        }

        protected override void Update(UiContext ui, SubMsg message)
        {
        }
    }

    private static readonly string[] RowNames = [.. Enumerable.Range(0, 12).Select(row => "Row " + row)];

    [Test]
    public async Task ADragHeldAtAListsEdgeScrollsOnlyTheListAndCanScrollItBack()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new ListInPageApp();
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 600, Height = 500, Fonts = fonts });
        host.Settle();
        RectF list = host.Find("List").Bounds;
        RectF first = host.Find("Row 0").Bounds;
        float x = first.X + 20;

        // Held at the list's bottom edge until it can go no further: the list is at its end, the page where it was.
        host.PointerDown(x, first.Y + 20);
        host.PointerMove(x, first.Y + 30);
        host.PointerMove(x, list.Bottom - 2);
        host.Advance(2);
        await Assert.That(host.Find("List").Bounds.Y).IsEqualTo(list.Y);
        await Assert.That(host.Find("Row 11").Bounds.Bottom).IsEqualTo(list.Bottom).Within(1f);

        // The page scrolled 60 px under the drag (a wheel beside the list): held at the list's top edge where it is
        // now, the list scrolls back to its first row.
        host.Wheel(list.Right + 100, list.Y + 50, 0, 60);
        host.Advance(1);
        RectF moved = host.Find("List").Bounds;
        await Assert.That(moved.Y).IsLessThan(list.Y - 30);
        host.PointerMove(x, moved.Y + 2);
        host.Advance(3);
        await Assert.That(host.Find("Row 1").Bounds.Y).IsEqualTo(moved.Y).Within(1f);
        host.PointerUp(x, moved.Y + 2);
    }

    [Test]
    public async Task ADragTakenPastAListsBottomOrTopScrollsTheListOnFasterTheFurtherOut()
    {
        // How far the rows move in a tenth of a second, the pointer held that far below the list's bottom edge
        // (negative: inside it); the page around the list never moves.
        static async Task<float> ScrolledDown(float past)
        {
            using FontLibrary fonts = Headless.BundledFonts();
            using var host = new HeadlessHost(new ListInPageApp(), new HeadlessOptions
            {
                Width = 600,
                Height = 500,
                Fonts = fonts,
            });
            host.Settle();
            RectF list = host.Find("List").Bounds;
            RectF first = host.Find("Row 0").Bounds;
            float x = first.X + 20;
            host.PointerDown(x, first.Y + 20);
            host.PointerMove(x, first.Y + 30);
            float before = host.Find("Row 5").Bounds.Y;
            host.PointerMove(x, list.Bottom + past);
            host.Advance(0.1);
            await Assert.That(host.Find("List").Bounds.Y).IsEqualTo(list.Y);
            float scrolled = before - host.Find("Row 5").Bounds.Y;
            host.PointerUp(x, list.Bottom + past);
            return scrolled;
        }

        // The edge itself belonged to the page: past it the list stopped, though it scrolled from inside.
        float inside = await ScrolledDown(-2);
        float near = await ScrolledDown(20);
        float far = await ScrolledDown(60);
        await Assert.That(inside).IsGreaterThan(40f);
        await Assert.That(near).IsGreaterThan(inside * 1.3f);
        await Assert.That(far).IsGreaterThan(near * 1.3f);

        // Above the top edge, scrolled to the end first, it scrolls back up as it does inside.
        using FontLibrary fonts = Headless.BundledFonts();
        using var host = new HeadlessHost(new ListInPageApp(), new HeadlessOptions
        {
            Width = 600,
            Height = 500,
            Fonts = fonts,
        });
        host.Settle();
        RectF list = host.Find("List").Bounds;
        RectF row = host.Find("Row 0").Bounds;
        float x = row.X + 20;
        host.PointerDown(x, row.Y + 20);
        host.PointerMove(x, row.Y + 30);
        host.PointerMove(x, list.Bottom + 60);
        host.Advance(2);
        float atEnd = host.Find("Row 5").Bounds.Y;
        host.PointerMove(x, list.Y - 60);
        host.Advance(0.1);
        await Assert.That(host.Find("Row 5").Bounds.Y - atEnd).IsGreaterThan(far * 0.8f);
        await Assert.That(host.Find("List").Bounds.Y).IsEqualTo(list.Y);
        host.PointerUp(x, list.Y - 60);
    }
}
