using GpuCs.Desktop;
using GpuCs.UI;

namespace GpuCs.Tests;

/// <summary>
/// A headless host given a seed runs the rest of awaiting commands in an order the seed picks, so a page that shows
/// whichever search answered last is caught showing a stale one, and a page that keeps only the newest isn't.
/// </summary>
public class ShuffledContinuationTests
{
    private readonly record struct Search(string Query);

    private sealed class SearchApp(bool keepsNewest) : UiApp<Search>
    {
        public string Shown = "";
        private int _asked;

        protected override void Render(Ui<Search> ui)
        {
            ui.Root.Padding(16);
            ui.Text(Shown, key: 1);
        }

        protected override async void Update(UiContext ui, Search message)
        {
            int asked = ++_asked;
            string answer = await Lookup(message.Query);
            if (keepsNewest && asked != _asked)
            {
                return;
            }

            Shown = answer;
        }

        private static async Task<string> Lookup(string query)
        {
            await Task.Yield();
            return query;
        }
    }

    private static string Run(bool keepsNewest, int? seed)
    {
        var app = new SearchApp(keepsNewest);
        using var host = new HeadlessHost(app, new HeadlessOptions
        {
            Width = 300,
            Height = 100,
            Render = false,
            ShuffleSeed = seed,
        });
        host.Settle();
        app.Post(new Search("a"));
        app.Post(new Search("ab"));
        host.Settle();
        return app.Shown;
    }

    [Test]
    public async Task SomeSeedLandsTheOlderSearchLast()
    {
        // In order (unless the whole run is shuffled), the newer search lands last.
        if (Environment.GetEnvironmentVariable("GPUCS_HEADLESS_SHUFFLE") is null or "")
        {
            await Assert.That(Run(keepsNewest: false, seed: null)).IsEqualTo("ab");
        }

        int stale = 0;
        for (int seed = 1; seed <= 16; seed++)
        {
            if (Run(keepsNewest: false, seed) == "a")
            {
                stale++;
            }
        }

        await Assert.That(stale).IsGreaterThan(0);
        await Assert.That(stale).IsLessThan(16);
    }

    [Test]
    public async Task APageKeepingTheNewestShowsItUnderEverySeed()
    {
        for (int seed = 1; seed <= 16; seed++)
        {
            await Assert.That(Run(keepsNewest: true, seed)).IsEqualTo("ab");
        }
    }
}
