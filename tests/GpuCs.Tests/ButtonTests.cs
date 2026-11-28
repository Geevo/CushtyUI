using GpuCs.Desktop;
using GpuCs.Diagnostics;
using GpuCs.Platform;
using GpuCs.Text.FreeType;
using GpuCs.UI;

namespace GpuCs.Tests;

/// <summary>A standard, a primary and a destructive button in a row.</summary>
internal sealed class ButtonApp : UiApp<Pick>
{
    public int Last = -1, Clicks;

    protected override void Render(Ui<Pick> ui)
    {
        ui.Root.Padding(12).Gap(8).Fill(ui.Theme.Background);
        using (ui.Row().Key(1).Gap(8).Begin())
        {
            ui.Button(new Pick(0), "Cancel").Key(1);
            ui.Button(new Pick(1), "Save", ButtonKind.Primary).Key(2);
            ui.Button(new Pick(2), "Delete", ButtonKind.Destructive).Key(3);
        }
    }

    protected override void Update(UiContext ui, Pick message)
    {
        Last = message.Index;
        Clicks++;
    }
}

public class ButtonTests
{
    // A plain and an icon button, each 150 px, with a caption too long for them, ellipsised, right to left and
    // turning green under the pointer.
    internal sealed class CaptionApp : UiApp<Pick>
    {
        public const string Caption = "A caption far too long for its button to hold";
        public const string IconCaption = "Another caption far too long for its button";
        public static readonly ColorF Green = new(0, 1, 0, 1);

        protected override void Render(Ui<Pick> ui)
        {
            ui.Root.Padding(12).Gap(8).Fill(ui.Theme.Background);
            ui.Button(new Pick(0), Caption, key: 1)
                .Width(150)
                .Ellipsis()
                .TextDirection(TextDirection.RightToLeft)
                .HoverTextColor(Green);
            ui.Button(new Pick(1), Icons.Plus, IconCaption, key: 2)
                .Width(150)
                .Ellipsis()
                .TextDirection(TextDirection.RightToLeft)
                .HoverTextColor(Green);
        }

        protected override void Update(UiContext ui, Pick message)
        {
        }
    }

    [Test]
    public async Task AnIconButtonsLabelTakesItsEllipsisDirectionAndHoverColour()
    {
        // These went on the icon button's row, which has no text: its caption ran 920 px past the button, left to
        // right, and kept its colour under the pointer.
        var ui = new Ui<Pick>();
        ui.Reset(400, 300);
        Element<Pick> iconed = ui.Button(new Pick(1), Icons.Plus, "Save")
            .Ellipsis()
            .TextDirection(TextDirection.RightToLeft)
            .HoverTextColor(CaptionApp.Green);
        ElementDesc<Pick> words = ui.Items[ui.Items[iconed.Index].LastChild];
        await Assert.That(words.Text.Ellipsis).IsTrue();
        await Assert.That(words.Text.Direction).IsEqualTo(TextDirection.RightToLeft);

        using FontLibrary fonts = Headless.BundledFonts();
        var app = new CaptionApp();
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 400, Height = 200, Fonts = fonts });
        host.Settle();
        foreach (string name in (string[])[CaptionApp.Caption, CaptionApp.IconCaption])
        {
            (int inside, int past) = GreenUnder(host, name);
            await Assert.That(inside).IsGreaterThan(20);
            await Assert.That(past).IsEqualTo(0);
        }
    }

    // Hovers the button and counts the green pixels on its line, in it and past its right edge.
    private static (int Inside, int Past) GreenUnder(HeadlessHost host, string button)
    {
        RectF bounds = host.Find(button, Role.Button).Bounds;
        host.PointerMove(bounds.X + 20, bounds.Center.Y);
        host.Settle();
        RgbaImage shot = host.Capture();
        int inside = 0;
        int past = 0;
        for (int y = (int)bounds.Y; y < (int)bounds.Bottom; y++)
        {
            for (int x = 0; x < shot.Width; x++)
            {
                ReadOnlySpan<byte> pixel = shot.Pixel(x, y);
                bool green = pixel[1] > 200 && pixel[0] < 80 && pixel[2] < 80;
                if (green && x < bounds.Right)
                {
                    inside++;
                }
                else if (green)
                {
                    past++;
                }
            }
        }

        return (inside, past);
    }

    [Test]
    public async Task AnIconButtonsLabelTakesTheTextSettingsAPlainOnesDoes()
    {
        // The settings went on the icon button's row, which has no text, after its label was made: the label stayed
        // at the theme's size and colour.
        var colour = new ColorF(0.9f, 0.2f, 0.1f, 1);
        var ui = new Ui<Pick>();
        ui.Reset(400, 300);
        Element<Pick> plain = ui.Button(new Pick(0), "Save").FontSize(35).TextColor(colour).Bold();
        Element<Pick> iconed = ui.Button(new Pick(1), Icons.Plus, "Save").FontSize(35).TextColor(colour).Bold();
        ElementDesc<Pick> words = ui.Items[ui.Items[iconed.Index].LastChild];
        ElementDesc<Pick> mark = ui.Items[ui.Items[iconed.Index].FirstChild];
        ElementDesc<Pick> alone = ui.Items[plain.Index];
        await Assert.That(words.Text.Size).IsEqualTo(alone.Text.Size);
        await Assert.That(words.Text.Font).IsEqualTo(alone.Text.Font);
        await Assert.That(words.Paint.TextColor).IsEqualTo(colour);
        await Assert.That(mark.Paint.TextColor).IsEqualTo(colour);
    }

    private static HeadlessHost Open(DesktopApp app, FontLibrary fonts) =>
        new(app, new HeadlessOptions { Width = 320, Height = 80, Fonts = fonts });

    [Test]
    public async Task ButtonsReadAsButtonsAndClickingSendsTheirMessage()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new ButtonApp();
        using HeadlessHost host = Open(app, fonts);
        host.Settle();
        foreach (string name in new[] { "Cancel", "Save", "Delete" })
        {
            await Assert.That(host.Find(name, Role.Button).Name).IsEqualTo(name);
        }

        SemanticNode save = host.Find("Save", Role.Button);
        host.Click(save.Bounds.X + save.Bounds.Width / 2, save.Bounds.Y + save.Bounds.Height / 2);
        host.Settle();
        await Assert.That(app.Last).IsEqualTo(1);
        await Assert.That(app.Clicks).IsEqualTo(1);
    }

    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task EachKindHasItsColourAndHoverShadesIt(bool dark)
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new ButtonApp { Theme = dark ? Theme.Dark : Theme.Light };
        using HeadlessHost host = Open(app, fonts);
        host.Settle();
        Theme theme = app.Theme;
        SemanticNode save = host.Find("Save", Role.Button), delete = host.Find("Delete", Role.Button);

        // A point in the padding, clear of the label.
        RgbaImage before = host.Capture();
        // The accent, darkened where its text would be under 4.5:1.
        await AssertNear(before, (int)save.Bounds.X + 4, (int)save.Bounds.Y + 3, theme.AccentFill);
        // The error colour, darkened where white on it would be under 4.5:1.
        await AssertNear(before, (int)delete.Bounds.X + 4, (int)delete.Bounds.Y + 3, theme.ErrorFill);

        host.PointerMove(save.Bounds.X + 4, save.Bounds.Y + 3);
        host.Settle();
        RgbaImage hovered = host.Capture();
        (int delta, byte alpha) = Shade(before, hovered, (int)save.Bounds.X + 4, (int)save.Bounds.Y + 3);
        await Assert.That(delta).IsGreaterThanOrEqualTo(6);   // shaded, not swapped for a translucent overlay
        await Assert.That(alpha).IsEqualTo((byte)255);
    }

    [Test]
    public async Task ReducedMotionAndTransparencySetOnTheAppReachTheWindow()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new ButtonApp { ReducedMotion = true, ReducedTransparency = true };
        using HeadlessHost host = Open(app, fonts);
        host.Settle();
        await Assert.That(host.Ui.ReducedMotion).IsTrue();
        await Assert.That(host.Ui.ReducedTransparency).IsTrue();
        app.ReducedTransparency = false;
        await Assert.That(host.Ui.ReducedTransparency).IsFalse();
        await Assert.That(app.ReducedMotion).IsTrue();
    }

    private static (int Delta, byte Alpha) Shade(RgbaImage before, RgbaImage after, int x, int y)
    {
        Span<byte> beforePixel = before.Pixel(x, y), afterPixel = after.Pixel(x, y);
        int delta = Math.Abs(beforePixel[0] - afterPixel[0]) + Math.Abs(beforePixel[1] - afterPixel[1])
            + Math.Abs(beforePixel[2] - afterPixel[2]);
        return (delta, afterPixel[3]);
    }

    private static async Task AssertNear(RgbaImage image, int x, int y, ColorF expected) =>
        await Assert.That(Distance(image, x, y, expected)).IsLessThanOrEqualTo(9);

    private static int Distance(RgbaImage image, int x, int y, ColorF expected)
    {
        Span<byte> pixel = image.Pixel(x, y);
        return Math.Abs(pixel[0] - (int)MathF.Round(expected.R * 255))
            + Math.Abs(pixel[1] - (int)MathF.Round(expected.G * 255))
            + Math.Abs(pixel[2] - (int)MathF.Round(expected.B * 255));
    }

    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task TheDefaultThemesButtonsPassTheirOwnCheck(bool dark)
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new SceneApp(ui =>
        {
            using (ui.Row().Key(1).Padding(20).Gap(8).Begin())
            {
                ui.Button(Msg.None, "Change plan", ButtonKind.Primary).Key(1);
                ui.Button(Msg.None, "Cancel plan", ButtonKind.Destructive).Key(2);
                ui.Button(Msg.None, "Manage billing", ButtonKind.Link).Key(3).Padding(6, 4, 6, 4);
            }
        })
        { Theme = dark ? Theme.Dark : Theme.Light };
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 400, Height = 100, Fonts = fonts });
        host.Settle();
        await Assert.That(string.Join("\n", host.Check())).IsEqualTo("");
        await Assert.That(host.Find("Manage billing", Role.Button).Bounds.Height).IsGreaterThanOrEqualTo(24);
    }
}
