using System.Runtime.CompilerServices;
using GpuCs.Desktop;
using GpuCs.Diagnostics;
using GpuCs.Text;
using GpuCs.Text.FreeType;
using GpuCs.UI;

namespace GpuCs.Tests;

/// <summary>Formatted text, with a culture or into a span, allocates nothing.</summary>
public class TextFormatTests
{
    // A label made with ui.Format reads as the string would, and describing it again allocates nothing, where $"..."
    // alone makes a string each render.
    [Test]
    public async Task FormatGivesACallTakingASpanTextWithNothingAllocated()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        int files = 3;
        var app = new SceneApp(ui => ui.Button(Msg.Inner, ui.Format($"Save {files} files")).Key(1));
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

    // Text with a culture of the app's own formats each hole for it, a date's day and month names and a number's
    // separators, with nothing allocated, where {date.ToString(format, culture)} in a hole makes a string each render.
    [Test]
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
            ui.Text(french, $"{date:dddd d MMMM}, {1234.5:N1}").Key(1);
            ui.Button(Msg.Inner, ui.Format(french, $"Le {date:d MMMM}")).Key(2);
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
