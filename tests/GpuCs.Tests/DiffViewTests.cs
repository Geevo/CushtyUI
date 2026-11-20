using GpuCs.Desktop;
using GpuCs.Diagnostics;
using GpuCs.Text;
using GpuCs.Text.FreeType;
using GpuCs.UI;

namespace GpuCs.Tests;

/// <summary>
/// What porting a chat app's diff panel (screen 4) found missing: the bar at a deleted line's left edge,
/// which Pierre's diff view draws as 1 px stripes of two colours (a repeating gradient with hard stops), and the focus
/// ring that showed on the header's Details button when a click on Diff took the Diff button away.
/// </summary>
public class DiffViewTests
{
    [Test]
    public async Task StripesAlternateTheirTwoColoursABandAtATime()
    {
        var red = new ColorF(1, 0, 0);
        var black = new ColorF(0, 0, 0);
        var app = new SceneApp(ui =>
        {
            ui.Root.Padding(10).Fill(ColorF.White);
            ui.Box().Size(8, 20).Stripes(red, black, 1);
            ui.Box().Size(8, 20).Stripes(red, black, 2);
        });
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 60, Height = 80 });
        host.Settle();
        RgbaImage shot = host.Capture();

        // One px bands: red, black, red... from the top; two px bands: red, red, black, black.
        string ones = Bands(shot, 14, 10, 8);
        string twos = Bands(shot, 14, 30, 8);
        await Assert.That(ones).IsEqualTo("rbrbrbrb");
        await Assert.That(twos).IsEqualTo("rrbbrrbb");
    }

    public readonly record struct PanelMsg(bool Open);

    internal sealed class PanelApp : UiApp<PanelMsg>
    {
        public bool Open;

        protected override void Render(Ui<PanelMsg> ui)
        {
            using (ui.Row(key: 1, padding: 20, gap: 20))
            {
                ui.Button(new PanelMsg(false), "Details").Key(1);
                if (!Open)
                    ui.Button(new PanelMsg(true), "Diff").Key(2);
            }
        }

        protected override void Update(UiContext ui, PanelMsg message) => Open = message.Open;
    }

    [Test]
    public async Task AButtonThatGoesWhenClickedLeavesItsNeighbourFocusedWithoutARing()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new PanelApp();
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 300, Height = 100, Fonts = fonts });
        host.Settle();

        // Focused from the keyboard, the button has its ring.
        host.Focus("Details", Role.Button);
        host.Settle();
        await Assert.That(Ringed(host, "Details")).IsTrue();

        host.Click("Diff", Role.Button);
        host.Settle();
        await Assert.That(app.Open).IsTrue();
        await Assert.That(host.Find("Details", Role.Button).Is(SemanticState.Focused)).IsTrue();
        await Assert.That(Ringed(host, "Details")).IsFalse();
    }

    // Any of the focus ring's blue in a band 3 px either side of the button's left edge.
    private static bool Ringed(HeadlessHost host, string name)
    {
        RectF button = host.Find(name, Role.Button).Bounds;
        RgbaImage shot = host.Capture();
        int middle = (int)(button.Y + button.Height / 2);
        for (int x = (int)button.X - 3; x <= (int)button.X + 3; x++)
        {
            Span<byte> pixel = shot.Pixel(x, middle);
            if (pixel[2] > pixel[0] + 80)
                return true;
        }
        return false;
    }

    [Test]
    public async Task OperatorsAndTypeScriptsPrimitiveTypesAreTheirOwnKinds()
    {
        const string code = "let total: number = a >= b ? a + b : 0;";
        var runs = new List<(CodeToken Kind, string Text)>();
        for (int at = 0; at < code.Length;)
        {
            (CodeToken kind, int length) = CodeTokenizer.Next(code, at, "ts");
            runs.Add((kind, code.Substring(at, length)));
            at += length;
        }
        await Assert.That(runs).Contains((CodeToken.Type, "number"));
        await Assert.That(runs).Contains((CodeToken.Operator, ">="));
        await Assert.That(runs).Contains((CodeToken.Operator, "+"));
        await Assert.That(runs).Contains((CodeToken.Operator, "="));
        await Assert.That(runs).Contains((CodeToken.Punctuation, ";"));
    }

    internal sealed class LinesApp : UiApp<PanelMsg>
    {
        protected override void Render(Ui<PanelMsg> ui)
        {
            using (ui.Column(key: 1, fillWidth: true))
            {
                for (int i = 0; i < 3; i++)
                {
                    // A wrapped added line, two lines tall, its number and text at its top.
                    using (ui.Row(key: i, fillWidth: true, fill: new ColorF(0.75f, 0.92f, 0.8f)))
                    {
                        ui.Text($"{i + 1}", key: 1, width: 40, padding: (12, 0));
                        ui.Text("const total = clamp(12, 0, 999) + offset;", key: 2, width: 120, wrap: true);
                    }
                }
            }
        }

        protected override void Update(UiContext ui, PanelMsg message)
        {
        }
    }

    [Test]
    public async Task ADiffsFilledLinesArentCardsThatNeedPadding()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        using var host = new HeadlessHost(
            new LinesApp { Theme = Theme.Light },
            new HeadlessOptions { Width = 300, Height = 300, Fonts = fonts, Render = false });
        host.Settle();
        await Assert.That(host.Check().Count(problem => problem.Code == "no-padding")).IsEqualTo(0);
    }

    private static string Bands(RgbaImage shot, int x, int top, int count)
    {
        var bands = new char[count];
        for (int i = 0; i < count; i++)
        {
            Span<byte> pixel = shot.Pixel(x, top + i);
            bands[i] = pixel[0] switch
            {
                > 200 when pixel[1] < 60 => 'r',
                < 60 when pixel[1] < 60 => 'b',
                _ => '?',
            };
        }
        return new string(bands);
    }
}
