using System.Globalization;
using GpuCs.Desktop;
using GpuCs.Text.FreeType;

namespace GpuCs.Tests;

// The syntax trial's measure: each Gallery page rendered again and again, the app's own Render timed. Run with
// GPUCS_SYNTAX_BENCH set to the file to write; otherwise it does nothing.
public class SyntaxTrialBench
{
    private const int WarmUp = 300;
    private const int Measured = 2000;

    [Test]
    public async Task RenderEachGalleryPage()
    {
        string? output = Environment.GetEnvironmentVariable("GPUCS_SYNTAX_BENCH");
        if (output == null)
        {
            return;
        }

        using FontLibrary fonts = Headless.BundledFonts();
        var lines = new List<string>();
        double total = 0;
        foreach (Page page in Enum.GetValues<Page>())
        {
            var app = new GalleryApp(page, 1) { LoadDictionaries = false };
            using HeadlessHost host = GalleryTests.Open(app, fonts);
            host.Settle();
            for (int i = 0; i < WarmUp; i++)
            {
                app.Invalidate();
                host.Pump();
            }

            double seconds = app.RenderStats.AppRenderSeconds;
            int renders = app.RenderStats.RenderCount;
            for (int i = 0; i < Measured; i++)
            {
                app.Invalidate();
                host.Pump();
            }

            seconds = app.RenderStats.AppRenderSeconds - seconds;
            renders = app.RenderStats.RenderCount - renders;
            double microseconds = seconds * 1e6 / renders;
            total += microseconds;
            lines.Add(string.Create(CultureInfo.InvariantCulture, $"{page,-16} {microseconds,8:F1} us  {renders}"));
        }

        lines.Add(string.Create(CultureInfo.InvariantCulture, $"{"total",-16} {total,8:F1} us"));
        await File.WriteAllLinesAsync(output, lines);
    }
}
