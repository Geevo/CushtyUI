using System.Globalization;
using GpuCs.Hosting;
using GpuCs.Platform;
using GpuCs.Text;
using GpuCs.Text.FreeType;
using GpuCs.UI;

namespace GpuCs.Tests;

// A price, how many changes its command heard, and somewhere else for the focus to go.
internal sealed partial class DecimalApp(DecimalState price) : App
{
    public int Changes;

    protected override void Render()
    {
        using (Column().Pad(16).Gap(8).ItemsStart())
        {
            DecimalField(price, ChangeCommand, label: "Price").Width(180);
            Button("Pay", ChangeCommand);
            Text($"Total {price.Value * 3:N2}");
        }
    }

    [Command]
    private void Change() => Changes++;
}

[NotInParallel] // one sets the language
public class DecimalFieldTests
{
    private static HeadlessHost Open(DecimalApp app, FontLibrary fonts)
    {
        HeadlessHost host = CommandTests.Open(app, fonts);
        host.Settle();
        return host;
    }

    private static CultureInfo German()
    {
        var culture = (CultureInfo)CultureInfo.InvariantCulture.Clone();
        culture.NumberFormat.NumberDecimalSeparator = ",";
        culture.NumberFormat.NumberGroupSeparator = ".";
        culture.NumberFormat.CurrencyPositivePattern = 3;
        return culture;
    }

    // In a double, 0.10 added ten times isn't 1.
    [Test]
    public async Task AnAmountIsExact()
    {
        var price = new DecimalState(0, step: 0.10m);
        for (int i = 0; i < 10; i++)
        {
            price.StepBy(1);
        }

        await Assert.That(price.Value).IsEqualTo(1.00m);
        price.Set(1_234_567.895m);
        await Assert.That(price.Value).IsEqualTo(1_234_567.90m);
        await Assert.That(price.Editor.Text.ToString()).IsEqualTo("1,234,567.90");
        price.Set(decimal.MaxValue);
        await Assert.That(price.Value).IsEqualTo(price.Max);
        await Assert.That(price.CanStep(1)).IsFalse();
        await Assert.That(price.CanStep(-1)).IsTrue();
    }

    [Test]
    public async Task TheValueFollowsTheTyping()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var price = new DecimalState(5, currency: "£");
        var app = new DecimalApp(price);
        using HeadlessHost host = Open(app, fonts);
        host.Key(Keys.Tab); // selects it all
        host.Type("1");
        host.Type("2");
        host.Settle();
        await Assert.That(price.Value).IsEqualTo(12m);
        await Assert.That(app.Changes).IsEqualTo(2);
        await Assert.That(price.Editor.Text.ToString()).IsEqualTo("12").Because("it's left as typed until it's done");
        _ = host.Find("Total 36.00");
        host.Type(".5");
        await Assert.That(price.Value).IsEqualTo(12.5m);
        host.Key(Keys.Tab);
        await Assert.That(price.Editor.Text.ToString()).IsEqualTo("12.50");
        await Assert.That(app.Changes).IsEqualTo(3).Because("leaving it changed nothing more");
    }

    // With its marks in, a digit put into 1,234.50 left 1,2934.50, which reads as no amount and was put back.
    [Test]
    public async Task ThousandsMarksStepAsideForAnEdit()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var price = new DecimalState(1234.50m);
        using HeadlessHost host = Open(new DecimalApp(price), fonts);
        host.Click("Price", Role.SpinButton);
        host.Key(Keys.Home);
        host.Key(Keys.Right);
        host.Key(Keys.Right);
        host.Key(Keys.Right); // 1,2|34.50
        await Assert.That(price.Editor.Text.ToString()).IsEqualTo("1,234.50");
        host.Type("9");
        await Assert.That(price.Editor.Text.ToString()).IsEqualTo("12934.50");
        await Assert.That(price.Editor.Caret).IsEqualTo(3);
        await Assert.That(price.Value).IsEqualTo(12934.50m);
        host.Key(Keys.Enter);
        await Assert.That(price.Editor.Text.ToString()).IsEqualTo("12,934.50");
        host.Key(Keys.Home);
        host.Key(Keys.Right);
        host.Key(Keys.Right);
        host.Key(Keys.Right); // 12,|934.50: the 2 goes, not the mark
        host.Key(Keys.Backspace);
        await Assert.That(price.Value).IsEqualTo(1934.50m);
    }

    [Test]
    public async Task AnAmountThatCantBeReadGoesBackToTheOneBeforeTheTyping()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var price = new DecimalState(150, max: 200);
        using HeadlessHost host = Open(new DecimalApp(price), fonts);
        host.Click("Price", Role.SpinButton);
        host.Key(Keys.End);
        for (int i = 0; i < 6; i++)
        {
            host.Key(Keys.Backspace);
        }

        await Assert.That(price.Editor.Length).IsEqualTo(0);
        host.Key(Keys.Tab);
        await Assert.That(price.Value).IsEqualTo(150m).Because("not the 1 it passed through");
        await Assert.That(price.Editor.Text.ToString()).IsEqualTo("150.00");

        host.Focus("Price", Role.SpinButton);
        host.Key(Keys.A, KeyModifiers.Ctrl);
        host.Type("9");
        host.Type("9");
        host.Type("9");
        await Assert.That(price.Value).IsEqualTo(99m).Because("999 is more than it takes");
        host.Key(Keys.Tab);
        await Assert.That(price.Value).IsEqualTo(200m);
    }

    [Test]
    public async Task ItIsWrittenAndReadInTheLanguageShownWithItsSign()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        AppLanguage.Set("en");
        var price = new DecimalState(1234.5m, currency: "€");
        AppLanguage.UsePerson(German(), "en");
        try
        {
            using HeadlessHost host = Open(new DecimalApp(price), fonts);
            await Assert.That(price.Editor.Text.ToString()).IsEqualTo("1.234,50");
            await Assert.That(((IValueSource)price).ValueText).IsEqualTo("1.234,50\u00a0€");
            host.Click("Price", Role.SpinButton);
            host.Key(Keys.A, KeyModifiers.Ctrl);
            host.TextInput.Clipboard = "2.345,50 €";
            host.Key(Keys.V, KeyModifiers.Ctrl);
            await Assert.That(price.Value).IsEqualTo(2345.5m);
        }
        finally
        {
            AppLanguage.UsePerson(CultureInfo.InvariantCulture, "iv");
            AppLanguage.Set("en");
        }

        await Assert.That(((IValueSource)price).ValueText).IsEqualTo("€2,345.50");
    }

    [Test]
    public async Task ItPassesTheChecks()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        using HeadlessHost host = Open(new DecimalApp(new DecimalState(9.99m, currency: "£")), fonts);
        await Assert.That(string.Join("\n", host.Check())).IsEqualTo("");
    }
}
