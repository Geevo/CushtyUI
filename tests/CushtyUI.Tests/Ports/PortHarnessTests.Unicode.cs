using System.Globalization;

namespace CushtyUI.Tests.Ports;

public partial class PortHarnessTests
{
    /// <summary>
    /// CushtyUI.Text.Unicode's own tables, written from the same Unicode version as HarfBuzz's: the script and the
    /// general category of every code point are HarfBuzz's, with nothing set aside.
    /// </summary>
    [Test]
    public async Task EveryCodePointsScriptAndCategoryAreHarfBuzzs()
    {
        Oracle.Require();

        var scripts = new Differences("Script, the generated table against HarfBuzz");
        var categories = new Differences("General_Category, the generated table against HarfBuzz");
        int distinctScripts = 0;
        var seen = new HashSet<uint>();
        for (uint codePoint = 0; codePoint <= LastCodePoint; codePoint++)
        {
            uint script = CushtyUI.Text.Unicode.UnicodeCharacter.Script(codePoint);
            if (seen.Add(script))
            {
                distinctScripts++;
            }

            scripts.Compare(new CodePoint(codePoint), script, Oracle.HarfBuzz.Script(codePoint));
            UnicodeCategory category = CushtyUI.Text.Unicode.UnicodeCharacter.Category(codePoint);
            UnicodeCategory harfBuzz = HarfBuzzCategories[Oracle.HarfBuzz.GeneralCategory(codePoint)];
            categories.Compare(new CodePoint(codePoint), (int)category, (int)harfBuzz);
        }

        scripts.AssertNone();
        categories.AssertNone();
        await Assert.That(distinctScripts).IsGreaterThan(150);
        await Assert.That(CushtyUI.Text.Unicode.UnicodeCharacter.Script('a')).IsEqualTo(0x4C61746Eu); // Latn
        await Assert.That(CushtyUI.Text.Unicode.UnicodeCharacter.Version).IsEqualTo("17.0.0");
    }
}
