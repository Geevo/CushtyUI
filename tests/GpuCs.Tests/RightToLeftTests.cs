using GpuCs.Hosting;
using GpuCs.Platform;
using GpuCs.Text.FreeType;
using GpuCs.UI;

namespace GpuCs.Tests;

// A language written right to left lays the window out turned round: a row's first child at its right, a start
// padding on the right, Left and Right keys stepping the other way. The language is the process's, so each test runs
// alone and puts English back.
[NotInParallel]
public class RightToLeftTests
{
    [Test]
    public async Task ARowRunsFromTheRight()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        AppLanguage.Set("pseudo-rtl");
        using HeadlessHost host = CommandTests.Open(new MirroredApp(), fonts);
        host.Settle();
        SemanticNode first = host.Find("First", Role.Button);
        SemanticNode second = host.Find("Second", Role.Button);
        SemanticNode kept = host.Find("Kept first", Role.Button);
        SemanticNode keptSecond = host.Find("Kept second", Role.Button);
        SemanticNode padded = host.Find("Padded", Role.Button);
        AppLanguage.Set("en");

        await Assert.That(first.Bounds.X).IsGreaterThan(second.Bounds.X);
        await Assert.That(first.Bounds.Right).IsEqualTo(400 - MirroredApp.Pad); // the root's padding at its end
        await Assert.That(kept.Bounds.X).IsLessThan(keptSecond.Bounds.X); // Mirror(false): left to right
        await Assert.That(padded.Bounds.Right).IsEqualTo(400 - MirroredApp.Pad - MirroredApp.Start);
    }

    [Test]
    public async Task InEnglishTheSameRowRunsFromTheLeft()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        AppLanguage.Set("en");
        using HeadlessHost host = CommandTests.Open(new MirroredApp(), fonts);
        host.Settle();

        await Assert.That(host.Find("First", Role.Button).Bounds.X).IsEqualTo(MirroredApp.Pad);
        await Assert.That(host.Find("Padded", Role.Button).Bounds.X).IsEqualTo(MirroredApp.Pad + MirroredApp.Start);
    }

    [Test]
    public async Task LeftMovesASliderUpRightToLeft()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        AppLanguage.Set("pseudo-rtl");
        var app = new QuietFieldApp();
        using HeadlessHost host = CommandTests.Open(app, fonts);
        host.Settle();
        host.Focus("Volume", Role.Slider);
        host.Key(Keys.Left);
        host.Settle();
        float afterLeft = app.Volume.Value;
        host.Key(Keys.Right);
        host.Key(Keys.Right);
        host.Settle();
        float afterRight = app.Volume.Value;
        AppLanguage.Set("en");

        await Assert.That(afterLeft).IsEqualTo(41);
        await Assert.That(afterRight).IsEqualTo(39);
    }

    [Test, NotInParallel] // allocation counters, in a no-GC region
    public async Task ATurnedRoundPageAllocatesNothing()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        AppLanguage.Set("ar");
        var app = new TranslatedApp { CountsUp = true };
        using HeadlessHost host = CommandTests.Open(app, fonts);
        host.Settle();
        SemanticNode discard = host.Find(Strings.Discard + ", " + Strings.NewMessages(3).ToString(), Role.Button);
        float x = discard.Bounds.X + (discard.Bounds.Width / 2);
        float y = discard.Bounds.Y + (discard.Bounds.Height / 2);
        for (int i = 0; i < 10; i++)
        {
            host.Click(x, y);
            host.Settle();
        }

        long bytes;
        using (NoGc.Region())
        {
            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 10; i++)
            {
                host.Click(x, y);
                host.Settle();
            }

            bytes = GC.GetAllocatedBytesForCurrentThread() - before;
        }

        AppLanguage.Set("en");
        await Allocations.AssertNone(bytes);
    }
}

// Two rows of buttons, one turned round with the language and one kept left to right, and a button after a padding
// at its start.
internal sealed partial class MirroredApp : App
{
    public const float Pad = 16;
    public const float Start = 40;

    protected override void Render()
    {
        Root.Pad(Pad).Gap(8).ItemsStart();
        using (Row().Gap(8))
        {
            Button("First", NoneCommand);
            Button("Second", NoneCommand);
        }

        using (Row().Gap(8).Mirror(false))
        {
            Button("Kept first", NoneCommand);
            Button("Kept second", NoneCommand);
        }

        using (Row().PadStart(Start))
        {
            Button("Padded", NoneCommand);
        }
    }

    [Command]
    private void None()
    {
    }
}
