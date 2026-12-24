using System.Globalization;
using CushtyUI.Hosting;

namespace CushtyUI.Tests;

// Linux's region settings, put together from the variables a desktop sets. The cultures are made here: the tests run
// with invariant globalisation, which has none.
public class SystemRegionTests
{
    // A culture by name, as ICU's would be.
    private sealed class NamedCulture(string name) : CultureInfo("")
    {
        public override string Name => name;

        public override string TwoLetterISOLanguageName => name.Split('-')[0];
    }

    private static readonly DateTime Afternoon = new(2026, 3, 8, 15, 4, 0);

    private static CultureInfo? Culture(string tag)
    {
        var culture = new NamedCulture(tag);
        NumberFormatInfo number = culture.NumberFormat;
        DateTimeFormatInfo date = culture.DateTimeFormat;
        (number.CurrencySymbol, date.ShortDatePattern, date.ShortTimePattern) = tag switch
        {
            "en-GB" => ("£", "dd/MM/yyyy", "HH:mm"),
            "de-DE" => ("€", "dd.MM.yyyy", "HH:mm"),
            _ => ("$", "M/d/yyyy", "h:mm tt"),
        };
        number.CurrencyPositivePattern = 0;
        if (tag == "de-DE")
        {
            number.NumberDecimalSeparator = ",";
            number.NumberGroupSeparator = ".";
            number.CurrencyDecimalSeparator = ",";
            number.CurrencyGroupSeparator = ".";
            number.CurrencyPositivePattern = 3;
            date.DateSeparator = ".";
            date.FirstDayOfWeek = DayOfWeek.Monday;
            date.MonthNames = [.. date.MonthNames.Select(month => month == "March" ? "März" : month)];
        }

        return tag == "xx-XX" ? null : culture;
    }

    // What's written with the variables set ("LC_TIME=en_GB.UTF-8 ..."), or null where they change nothing.
    private static string? Written(string variables)
    {
        var set = variables.Split(' ').Select(pair => pair.Split('=')).ToDictionary(pair => pair[0], pair => pair[1]);
        CultureInfo? region = SystemRegion.Read(Culture("en-US")!, name => set.GetValueOrDefault(name), Culture);
        return region == null ? null : string.Create(region, $"{1234.5m:N2} {1234.5m:C2} {Afternoon:d} {Afternoon:t}");
    }

    [Test]
    [Arguments("LANG=en_US.UTF-8 LC_TIME=en_GB.UTF-8", "1,234.50 $1,234.50 08/03/2026 15:04")]
    [Arguments("LANG=en_US.UTF-8 LC_MONETARY=en_GB.UTF-8", "1,234.50 £1,234.50 3/8/2026 3:04 PM")]
    [Arguments("LANG=en_US.UTF-8 LC_NUMERIC=de_DE.UTF-8", "1.234,50 $1,234.50 3/8/2026 3:04 PM")]
    [Arguments("LANG=en_US.UTF-8 LC_TIME=de_DE LC_MONETARY=de_DE@euro", "1,234.50 1.234,50 € 08.03.2026 15:04")]
    [Arguments("LANG=en_GB.UTF-8 LC_MESSAGES=en_US.UTF-8", "1,234.50 £1,234.50 08/03/2026 15:04")]
    [Arguments("LANG=en_GB.UTF-8 LC_TIME=en_US.UTF-8", "1,234.50 £1,234.50 3/8/2026 3:04 PM")]
    public async Task EachFormatFollowsItsVariable(string variables, string written)
    {
        await Assert.That(Written(variables)).IsEqualTo(written);
    }

    [Test]
    [Arguments("LANG=en_US.UTF-8")]
    [Arguments("LANG=en_US.UTF-8 LC_TIME=en_US.UTF-8")]
    [Arguments("LANG=en_US.UTF-8 LC_TIME=C LC_NUMERIC=POSIX LC_MONETARY=")]
    [Arguments("LANG=en_US.UTF-8 LC_TIME=xx_XX.UTF-8")]
    [Arguments("LANG=en_US.UTF-8 LC_TIME=en_GB.UTF-8 LC_ALL=en_US.UTF-8")]
    public async Task NothingChangesWhereNoneIsSetApart(string variables)
    {
        await Assert.That(Written(variables)).IsNull();
    }

    // Another language's dates keep the words' own months: "8 March", not "8 März" in an English page.
    [Test]
    public async Task AnotherLanguagesDatesKeepTheWordsMonths()
    {
        CultureInfo region = SystemRegion.Read(
            Culture("en-US")!, name => name == "LC_TIME" ? "de_DE.UTF-8" : null, Culture)!;
        await Assert.That(Afternoon.ToString("d MMMM", region)).IsEqualTo("8 March");
        await Assert.That(region.DateTimeFormat.FirstDayOfWeek).IsEqualTo(DayOfWeek.Monday);
    }

    [Test]
    public async Task ABuildWithoutCulturesIsLeftAlone()
    {
        CultureInfo? region = SystemRegion.Read(CultureInfo.InvariantCulture, _ => "en_GB.UTF-8", Culture);
        await Assert.That(region).IsNull();
    }
}
