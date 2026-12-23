using GpuCs.Hosting;
using GpuCs.Text;
using GpuCs.UI;

namespace GpuCs.Tests;

internal sealed partial class WordyApp : App
{
    private readonly DateState _day = new(null);
    private readonly DateState _due = new(new DateOnly(2026, 11, 10)) { Optional = true };
    private readonly TimeState _hour = new(null);
    private readonly DrawerState _drawer = new();

    [Command]
    private void Change()
    {
    }

    protected override void Render()
    {
        DrawerButton(_drawer, ChangeCommand);
        DateField(_day, ChangeCommand).Label(LabelOf("Day"));
        DateField(_due, ChangeCommand).Label(LabelOf("Due"));
        TimeField(_hour, ChangeCommand).Label(LabelOf("Hour"));
    }

    private static string LabelOf(string name) => name;
}

/// <summary>What gpu-cs's controls say of themselves comes from its word files, in the app's language.</summary>
public class ControlWordsTests
{
    [Test]
    [NotInParallel]
    public async Task TheDateFieldsAndTheSidebarsButtonAreTranslated()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        using var host = new HeadlessHost(
            new WordyApp(),
            new HeadlessOptions { Width = 400, Height = 300, Fonts = fonts, Render = false, Language = "pseudo" });
        host.Settle();
        string page = host.ElementDump(0, int.MaxValue, true);
        foreach (string english in (string[])["No date", "No time", "Clear date", "\"Sidebar\"", "Show the sidebar"])
        {
            await Assert.That(page).DoesNotContain(english);
        }
    }
}
