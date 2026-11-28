using GpuCs.Desktop;
using GpuCs.Diagnostics;
using GpuCs.Text.FreeType;
using GpuCs.UI;

namespace GpuCs.Tests;

/// <summary>
/// What changes on hover, press and drag-over besides the fill: a text's colour (a muted icon button that comes up),
/// a border (a card whose edge comes up), and a drop target that lights while a drag is over it, which pages worked
/// out with <c>ui.IsDragOver</c> in the render. Each is drawn by the compositor from the tree's state.
/// </summary>
public class StatePaintTests
{
    private static readonly ColorF Black = new(0, 0, 0, 1);
    private static readonly ColorF Red = new(1, 0, 0, 1);
    private static readonly ColorF Green = new(0, 1, 0, 1);

    internal sealed class StatesApp : UiApp<int>
    {
        public int Renders;

        protected override void Render(Ui<int> ui)
        {
            Renders++;
            ui.Root.Fill(Black).Padding(20).Gap(20);
            ui.Text("WWWW", key: 1, role: Role.Button, label: "Link")
                .FontSize(32).TextColor(Red).HoverTextColor(Green).OnClick(1);
            ui.Box(key: 2, role: Role.Button, label: "Card")
                .Size(120, 60).Fill(Black).Border(6, Red).HoverBorder(Green).OnClick(2);
            using (ui.Row(key: 3).Gap(20))
            {
                ui.Box(key: 1, role: Role.Button, label: "Source").Size(60, 60).Fill(Red).Draggable(7);
                ui.Box(key: 2, role: Role.Group, label: "Target")
                    .Size(120, 60).Fill(Black).DragOverFill(Green).OnDrop(3);
                ui.Box(key: 3, role: Role.Group, label: "Other")
                    .Size(120, 60).Fill(Black).DragOverFill(Green).OnDrop(4);
            }

            // An outline with a width of its own on each side: a line along the bottom on hover, down the left
            // while a drag is over it.
            ui.Box(key: 4, role: Role.Group, label: "Underline")
                .Size(120, 60)
                .Fill(Black)
                .HoverBorder((new Edges(0, 0, 0, 6), Green))
                .DragOverBorder((new Edges(6, 0, 0, 0), Green))
                .OnDrop(5);
        }

        protected override void Update(UiContext ui, int message)
        {
        }
    }

    [Test]
    public async Task ATextsColourChangesOnHover()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new StatesApp();
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 500, Height = 300, Fonts = fonts });
        host.Settle();
        RectF link = host.Find("Link").Bounds;
        await Assert.That(Count(host.Capture(), link, green: false)).IsGreaterThan(50);
        int renders = app.Renders;
        host.PointerMove(link.Center.X, link.Center.Y);
        host.Settle();
        RgbaImage hovered = host.Capture();
        await Assert.That(Count(hovered, link, green: true)).IsGreaterThan(50);
        await Assert.That(Count(hovered, link, green: false)).IsEqualTo(0);
        await Assert.That(app.Renders).IsEqualTo(renders);
    }

    [Test]
    public async Task ABordersColourChangesOnHover()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        using var host = new HeadlessHost(
            new StatesApp(),
            new HeadlessOptions { Width = 500, Height = 300, Fonts = fonts });
        host.Settle();
        RectF card = host.Find("Card").Bounds;
        int edgeX = (int)card.X + 2;
        int edgeY = (int)card.Center.Y;
        int before = host.Capture().Pixel(edgeX, edgeY)[0];
        await Assert.That(before).IsGreaterThan(200);
        host.PointerMove(card.Center.X, card.Center.Y);
        host.Settle();
        byte[] edge = host.Capture().Pixel(edgeX, edgeY).ToArray();
        await Assert.That((int)edge[1]).IsGreaterThan(200);
        await Assert.That((int)edge[0]).IsLessThan(60);
    }

    [Test]
    public async Task ADropTargetLightsWhileADragIsOverIt()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        using var host = new HeadlessHost(
            new StatesApp(),
            new HeadlessOptions { Width = 500, Height = 300, Fonts = fonts });
        host.Settle();
        RectF target = host.Find("Target").Bounds;
        RectF other = host.Find("Other").Bounds;
        host.PointerMove(target.Center.X, target.Center.Y);
        host.Settle();
        await Assert.That(LitGreen(host.Capture(), target)).IsFalse();
        host.Drag("Source", "Target", release: false);
        RgbaImage over = host.Capture();
        await Assert.That(LitGreen(over, target)).IsTrue();
        await Assert.That(LitGreen(over, other)).IsFalse();
        host.PointerUp(target.Center.X, target.Center.Y);
        host.Settle();
        await Assert.That(LitGreen(host.Capture(), target)).IsFalse();
    }

    [Test]
    public async Task AnOutlineOnHoverOrDragOverKeepsEachSidesWidth()
    {
        // HoverBorder(Outline) and DragOverBorder(Outline) took the widest side for all four.
        using FontLibrary fonts = Headless.BundledFonts();
        using var host = new HeadlessHost(
            new StatesApp(),
            new HeadlessOptions { Width = 500, Height = 400, Fonts = fonts });
        host.Settle();
        RectF box = host.Find("Underline").Bounds;
        var left = ((int)box.X + 2, (int)box.Center.Y);
        var bottom = ((int)box.Center.X, (int)box.Bottom - 2);
        host.PointerMove(box.Center.X, box.Center.Y);
        host.Settle();
        RgbaImage hovered = host.Capture();
        await Assert.That(IsGreenAt(hovered, bottom)).IsTrue();
        await Assert.That(IsGreenAt(hovered, left)).IsFalse();

        host.Drag("Source", "Underline", release: false);
        RgbaImage over = host.Capture();
        await Assert.That(IsGreenAt(over, left)).IsTrue();
        await Assert.That(IsGreenAt(over, bottom)).IsFalse();
    }

    private static bool IsGreenAt(RgbaImage shot, (int X, int Y) at)
    {
        Span<byte> pixel = shot.Pixel(at.X, at.Y);
        return pixel[1] > 200 && pixel[0] < 60;
    }

    private static bool LitGreen(RgbaImage shot, RectF box)
    {
        Span<byte> pixel = shot.Pixel((int)box.Center.X, (int)box.Center.Y);
        return pixel[1] > 200 && pixel[0] < 60;
    }

    // Pixels in the box that are plainly green, or plainly red.
    private static int Count(RgbaImage shot, RectF box, bool green)
    {
        int count = 0;
        for (int y = (int)box.Y; y < (int)box.Bottom; y++)
        {
            for (int x = (int)box.X; x < (int)box.Right; x++)
            {
                Span<byte> pixel = shot.Pixel(x, y);
                bool isGreen = pixel[1] > 150 && pixel[0] < 80;
                bool isRed = pixel[0] > 150 && pixel[1] < 80;
                if (green ? isGreen : isRed)
                {
                    count++;
                }
            }
        }

        return count;
    }
}
