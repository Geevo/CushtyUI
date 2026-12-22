using System.Runtime.CompilerServices;
using GpuCs.Diagnostics;
using GpuCs.Hosting;
using GpuCs.Text;
using GpuCs.Text.FreeType;
using GpuCs.UI;

namespace GpuCs.Tests;

/// <summary>Formatted text, with a culture or into a span, allocates nothing.</summary>
public class TextFormatTests
{
    // A label made with ui.Format reads as the string would, and describing it again allocates nothing, where $"..."
    // alone makes a string each render.
    [Test, NotInParallel] // allocation counters
    public async Task FormatGivesACallTakingASpanTextWithNothingAllocated()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        int files = 3;
        var app = new SceneApp(ui => ui.Button(ui.Format($"Save {files} files"), Msg.Inner).Id(1));
        using var host = new HeadlessHost(
            app,
            new HeadlessOptions { Width = 300, Height = 100, Fonts = fonts, Render = false });
        host.Settle();
        await Assert.That(host.Find("Save 3 files").Role).IsEqualTo(Role.Button);
        files = 12;
        for (int i = 0; i < 5; i++)
        {
            app.Rerender();
            host.Advance(1.0 / 60);
        }

        await Assert.That(host.Find("Save 12 files").Role).IsEqualTo(Role.Button);
        long before = host.AllocatedBytes;
        for (int i = 0; i < 20; i++)
        {
            app.Rerender();
            host.Advance(1.0 / 60);
        }

        await Assert.That(host.AllocatedBytes - before).IsEqualTo(0);
    }

    // A control taking one text takes $"..." as Text does, on a page and on a Ui, formatted into the render's text
    // with nothing allocated: MenuItem($"Add {word}") needed Format($"...") round it. So does a name, on an element
    // and on a container: .Label($"More options for {provider}") took only a string or a span.
    private sealed class FilesPage : App<Msg>
    {
        public int Files = 3;

        public void Rerender() => Invalidate();

        protected override void Render()
        {
            Button($"Save {Files} files", Msg.Inner);
            using (Menu())
            {
                MenuItem($"Remove {Files} files", Msg.Inner);
            }

            CurrentUi.Checkbox($"Keep {Files} copies", true, Msg.Inner);
            Button("…", Msg.Inner).Label($"More options for {Files} files");
            using (ListBox().Label($"{Files} files"))
            {
                using (ListItem(true, Msg.Inner))
                {
                    Text("Readme");
                }
            }
        }

        protected override void Update(UiContext ui, Msg message)
        {
        }
    }

    [Test, NotInParallel] // allocation counters
    public async Task AControlTakesFormattedTextWithNothingAllocated()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new FilesPage();
        using var host = new HeadlessHost(
            app,
            new HeadlessOptions { Width = 400, Height = 300, Fonts = fonts, Render = false });
        host.Settle();
        await Assert.That(host.Find("Save 3 files").Role).IsEqualTo(Role.Button);
        await Assert.That(host.Find("Remove 3 files").Role).IsEqualTo(Role.MenuItem);
        await Assert.That(host.Find("Keep 3 copies").Role).IsEqualTo(Role.Checkbox);
        await Assert.That(host.Find("More options for 3 files").Role).IsEqualTo(Role.Button);
        await Assert.That(host.Find("3 files").Role).IsEqualTo(Role.ListBox);
        app.Files = 12;
        for (int i = 0; i < 5; i++)
        {
            app.Rerender();
            host.Advance(1.0 / 60);
        }

        await Assert.That(host.Find("Remove 12 files").Role).IsEqualTo(Role.MenuItem);
        await Assert.That(host.Find("More options for 12 files").Role).IsEqualTo(Role.Button);
        long before = host.AllocatedBytes;
        for (int i = 0; i < 20; i++)
        {
            app.Rerender();
            host.Advance(1.0 / 60);
        }

        await Assert.That(host.AllocatedBytes - before).IsEqualTo(0);
    }

    // A hole can format a text of its own, in a text, a name or another Format: it was written twice.
    [Test]
    public async Task AFormatInAHoleIsWrittenOnce()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        int count = 12;
        string longWord = new('w', 5000); // the arena grows while the hole's text is in it
        var app = new SceneApp(ui =>
        {
            ui.Text($"{ui.Format($"{count}")} x").Id(1);
            ui.Text($"a {ui.Format($"{count}")} b {(count > 1 ? ui.Format($"{count + 1}") : "none")} c").Id(2);
            ui.Button($"Open {ui.Format($"{ui.Format($"{count}")} files")}", Msg.Inner).Id(3)
                .Label($"Open all {ui.Format($"{count}")} of them");
            ui.Button($"Go {ui.Format($"{count}")}", Msg.Inner, label: $"Go to {ui.Format($"{count}")} now").Id(4);
            ui.Text($"{ui.Format($"{count}")}{longWord}").Id(5);
        });
        using var host = new HeadlessHost(
            app,
            new HeadlessOptions { Width = 400, Height = 300, Fonts = fonts, Render = false });
        host.Settle();

        string[] names = [.. host.Semantics().Select(node => node.Name)];
        await Assert.That(names).Contains("12 x");
        await Assert.That(names).Contains("a 12 b 13 c");
        await Assert.That(names).Contains("Open all 12 of them");
        await Assert.That(names).Contains("Go to 12 now");
        await Assert.That(names).Contains("12" + longWord);
    }

    // A helper can return what Format makes, to draw it and name a row with it: the span lies in the render's text,
    // but C# took it as tied to the $"..." being formatted (CS8347), so the port formatted it where it was drawn.
    private sealed class ActivityPage : App<Msg>
    {
        public int Shells = 1;

        public void Rerender() => Invalidate();

        protected override void Render()
        {
            ReadOnlySpan<char> activity = Activity();
            using (Row().Label(activity))
            {
                Text(activity);
            }
        }

        protected override void Update(UiContext ui, Msg message)
        {
        }

        private ReadOnlySpan<char> Activity() =>
            Shells == 1 ? Format($"{Shells} shell") : Format($"{Shells} shells");
    }

    [Test, NotInParallel] // allocation counters
    public async Task AHelperReturnsWhatFormatMakes()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new ActivityPage();
        using var host = new HeadlessHost(
            app,
            new HeadlessOptions { Width = 300, Height = 100, Fonts = fonts, Render = false });
        host.Settle();
        await Assert.That(host.Semantics().Count(node => node.Name == "1 shell")).IsGreaterThanOrEqualTo(1);
        app.Shells = 3;
        for (int i = 0; i < 5; i++)
        {
            app.Rerender();
            host.Advance(1.0 / 60);
        }

        await Assert.That(host.Semantics().Count(node => node.Name == "3 shells")).IsGreaterThanOrEqualTo(1);
        long before = host.AllocatedBytes;
        for (int i = 0; i < 20; i++)
        {
            app.Rerender();
            host.Advance(1.0 / 60);
        }

        await Assert.That(host.AllocatedBytes - before).IsEqualTo(0);
    }

    // An enum in a hole is written as its name, as ToString would, with nothing allocated: it was boxed to be
    // formatted, 24 B a hole a render.
    [Test, NotInParallel] // allocation counters
    public async Task AnEnumInAHoleIsItsNameWithNothingAllocated()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        DayOfWeek day = DayOfWeek.Tuesday;
        var size = (FileAccess)9; // not a name: written as its number, as ToString does
        var app = new SceneApp(ui => ui.Text($"Open {day}, {size}").Id(1));
        using var host = new HeadlessHost(
            app,
            new HeadlessOptions { Width = 300, Height = 100, Fonts = fonts, Render = false });
        host.Settle();
        await Assert.That(host.Semantics().Any(node => node.Name == "Open Tuesday, 9")).IsTrue();
        day = DayOfWeek.Saturday;
        size = FileAccess.ReadWrite;
        for (int i = 0; i < 5; i++)
        {
            app.Rerender();
            host.Advance(1.0 / 60);
        }

        await Assert.That(host.Semantics().Any(node => node.Name == "Open Saturday, ReadWrite")).IsTrue();
        long before = host.AllocatedBytes;
        for (int i = 0; i < 20; i++)
        {
            app.Rerender();
            host.Advance(1.0 / 60);
        }

        await Assert.That(host.AllocatedBytes - before).IsEqualTo(0);
    }

    // Text with a culture of the app's own formats each hole for it, a date's day and month names and a number's
    // separators, with nothing allocated, where {date.ToString(format, culture)} in a hole makes a string each render.
    [Test, NotInParallel] // allocation counters
    public async Task TextFormatsForACultureWithNothingAllocated()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        // The tests run with invariant globalization, so the culture is one of the test's own.
        var french = (System.Globalization.CultureInfo)System.Globalization.CultureInfo.InvariantCulture.Clone();
        french.DateTimeFormat.DayNames = ["dimanche", "lundi", "mardi", "mercredi", "jeudi", "vendredi", "samedi"];
        french.DateTimeFormat.MonthNames =
        [
            "janvier", "février", "mars", "avril", "mai", "juin",
            "juillet", "août", "septembre", "octobre", "novembre", "décembre", "",
        ];
        french.DateTimeFormat.MonthGenitiveNames = french.DateTimeFormat.MonthNames;
        french.NumberFormat.NumberGroupSeparator = " ";
        french.NumberFormat.NumberDecimalSeparator = ",";
        var date = new DateOnly(2026, 11, 17);
        var app = new SceneApp(ui =>
        {
            ui.Text(french, $"{date:dddd d MMMM}, {1234.5:N1}").Id(1);
            ui.Button(ui.Format(french, $"Le {date:d MMMM}"), Msg.Inner).Id(2);
        });
        using var host = new HeadlessHost(
            app,
            new HeadlessOptions { Width = 400, Height = 100, Fonts = fonts, Render = false });
        host.Settle();
        await Assert.That(host.Semantics().Any(node => node.Name == "mardi 17 novembre, 1 234,5")).IsTrue();
        await Assert.That(host.Find("Le 17 novembre").Role).IsEqualTo(Role.Button);
        for (int i = 0; i < 5; i++)
        {
            app.Rerender();
            host.Advance(1.0 / 60);
        }

        long before = host.AllocatedBytes;
        for (int i = 0; i < 20; i++)
        {
            app.Rerender();
            host.Advance(1.0 / 60);
        }

        await Assert.That(host.AllocatedBytes - before).IsEqualTo(0);
    }
}
