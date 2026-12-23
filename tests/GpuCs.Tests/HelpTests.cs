using System.Xml.Linq;

namespace GpuCs.Tests;

/// <summary>
/// The help an editor shows beside a call. A page's calls are generated and take theirs from the method that does the
/// work, through one <c>inheritdoc</c> or two: one that leads nowhere shows nothing, and no build says so.
/// </summary>
public class HelpTests
{
    private static readonly string[] Pages = ["App", "App`1", "View", "View`1", "UiApp`1", "UiView`1", "Ui`1"];

    [Test]
    public async Task EveryCallOfAPageHasHelp()
    {
        var members = new Dictionary<string, XElement>();
        foreach (string library in (string[])["Core", "Primitives", "Components", "Hosting"])
        {
            string file = Path.Combine(AppContext.BaseDirectory, $"GpuCs.{library}.xml");
            if (!File.Exists(file))
            {
                Skip.Test($"no {file} beside the tests: a published build leaves them out");
            }

            foreach (XElement member in XDocument.Load(file).Descendants("member"))
            {
                members[member.Attribute("name")!.Value] = member;
            }
        }

        List<string> calls = [.. members.Keys.Where(IsPageCall)];
        await Assert.That(calls.Count).IsGreaterThan(500);
        await Assert.That(calls.Where(call => !HasSummary(call, members))).IsEmpty();
    }

    private static bool IsPageCall(string member) =>
        Pages.Any(page => member.StartsWith($"M:GpuCs.UI.{page}.", StringComparison.Ordinal));

    private static bool HasSummary(string name, Dictionary<string, XElement> members)
    {
        const int MOST_STEPS = 5;
        for (int step = 0; step < MOST_STEPS && members.TryGetValue(name, out XElement? member); step++)
        {
            if (member.Element("summary") != null)
            {
                return true;
            }

            name = member.Element("inheritdoc")?.Attribute("cref")?.Value ?? "";
        }

        return false;
    }
}
