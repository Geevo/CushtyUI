using GpuCs.Hosting;
using GpuCs.Text.FreeType;
using GpuCs.UI;

namespace GpuCs.Tests;

// A part of a page that describes itself went on until the thread's stack was full, which ended the app with no word of
// where. It's an error that names the line now, well before the stack of a 1 MB thread is full.
public class NestingTests
{
    private const int SmallStack = 1024 * 1024;

    private sealed class NestedPage(int levels) : ComponentApp
    {
        protected override void Render() => Nest(levels);

        private void Nest(int left)
        {
            if (left == 0)
            {
                Text("deep");
                return;
            }

            using (Column())
            {
                Nest(left - 1);
            }
        }
    }

    [Test]
    public async Task APageInsideItselfIsAnErrorThatNamesTheLine()
    {
        Exception? error = Open(int.MaxValue);
        await Assert.That(error).IsTypeOf<InvalidOperationException>();
        await Assert.That(error!.Message).Contains("NestingTests.cs:").And.Contains("describing itself");
    }

    [Test]
    public async Task ThePageMayBeAsDeepAsTheLimitOnASmallStack()
    {
        await Assert.That(Open(Ui<Command>.MaxNesting - 1)).IsNull();
        await Assert.That(Open(Ui<Command>.MaxNesting + 1)).IsNotNull();
    }

    // Opens a page that deep, checks and reads it, on a thread with as little stack as a Windows one has.
    private static Exception? Open(int levels)
    {
        Exception? error = null;
        var thread = new Thread(
            () =>
            {
                try
                {
                    using FontLibrary fonts = Headless.BundledFonts();
                    var options = new HeadlessOptions { Width = 400, Height = 300, Fonts = fonts };
                    using var host = new HeadlessHost(new NestedPage(levels), options);
                    host.Settle();
                    host.Check();
                    host.Semantics();
                }
                catch (Exception thrown)
                {
                    error = thrown;
                }
            },
            SmallStack);
        thread.Start();
        thread.Join();
        return error;
    }
}
