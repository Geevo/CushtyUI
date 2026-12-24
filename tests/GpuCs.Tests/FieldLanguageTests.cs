using System.Globalization;
using GpuCs.Hosting;
using GpuCs.Platform;
using GpuCs.Text;
using GpuCs.Text.FreeType;
using GpuCs.UI;

namespace GpuCs.Tests;

// Fields write and read numbers and dates as the language does, and in Arabic start at the right. The language is the
// process's, so each test runs alone and puts English back.
[NotInParallel]
public class FieldLanguageTests
{
    private static CultureInfo German()
    {
        var german = (CultureInfo)CultureInfo.InvariantCulture.Clone();
        german.NumberFormat.NumberDecimalSeparator = ",";
        german.NumberFormat.NumberGroupSeparator = ".";
        german.DateTimeFormat.LongDatePattern = "dddd, d. MMMM yyyy";
        return german;
    }

    [Test]
    [Arguments("2,5", 2.5)]
    [Arguments("2.5", 2.5)] // can't be thousands
    [Arguments("2.345", 2345)]
    [Arguments("0.345", 0.345)]
    [Arguments("2,345", 2.345)]
    [Arguments("2.345,50", 2345.5)]
    [Arguments("1.234.567", 1234567)]
    [Arguments("-1 234,5", -1234.5)]
    [Arguments("\u22122,5", -2.5)]
    [Arguments("1,2,3", null)]
    [Arguments("12.34,5", null)]
    [Arguments("", null)]
    public async Task GermanNumbers(string typed, double? value) => await Reads(typed, German(), value);

    [Test]
    [Arguments("2.5", 2.5)]
    [Arguments("2,5", 2.5)]
    [Arguments("2,345", 2345)]
    [Arguments("2,345.50", 2345.5)]
    [Arguments("2.345", 2.345)]
    [Arguments("1'234.5", 1234.5)]
    [Arguments("2\u066B5", 2.5)]
    [Arguments("1.2.3", null)]
    [Arguments("five", null)]
    public async Task EnglishNumbers(string typed, double? value) =>
        await Reads(typed, CultureInfo.InvariantCulture, value);

    private static async Task Reads(string typed, CultureInfo culture, double? value)
    {
        bool read = NumberText.TryRead(typed, culture, out double number);
        await Assert.That(read ? number : (double?)null).IsEqualTo(value);
    }

    [Test]
    public async Task ANumberFieldIsWrittenAndReadInTheLanguageShown()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        AppLanguage.Set("en");
        var price = new NumberState(1234.5, 0, 1e6, decimals: 2);
        await Assert.That(price.Editor.Text.ToString()).IsEqualTo("1234.50");
        AppLanguage.UsePerson(German(), "en");
        try
        {
            using HeadlessHost host = CommandTests.Open(new FieldApp(price), fonts);
            host.Settle();
            await Assert.That(price.Editor.Text.ToString()).IsEqualTo("1234,50");

            host.Click("Price", Role.SpinButton);
            host.Key('a', KeyModifiers.Ctrl);
            host.Type("2.345,50");
            host.Key(Keys.Enter);
            await Assert.That(price.Value).IsEqualTo(2345.5);
            await Assert.That(price.Editor.Text.ToString()).IsEqualTo("2345,50");
        }
        finally
        {
            AppLanguage.UsePerson(CultureInfo.InvariantCulture, "iv");
            AppLanguage.Set("en");
        }
    }

    [Test]
    public async Task ADateIsWrittenInTheLanguagesOrder()
    {
        var day = new DateOnly(2026, 3, 8);
        await Assert.That(new DateState(day, culture: CultureInfo.InvariantCulture).Format).IsEqualTo("d MMM yyyy");
        await Assert.That(new DateState(day, culture: German()).Format).IsEqualTo("d. MMM yyyy");
        await Assert.That(DatePatterns.Of(German()).Named).IsEqualTo("dddd, d. MMMM yyyy");

        CultureInfo culture = German();
        culture.DateTimeFormat.LongDatePattern = "yyyy. MMMM d., dddd"; // Hungarian
        await Assert.That(DatePatterns.Of(culture).Short).IsEqualTo("yyyy. MMM d.");

        // A month written as a number, and a day's name with a word of its own.
        culture.DateTimeFormat.LongDatePattern = "yyyy年M月d日dddd";
        await Assert.That(DatePatterns.Of((CultureInfo)culture.Clone()).Short).IsEqualTo("yyyy年M月d日");
        await Assert.That(DatePatterns.Of((CultureInfo)culture.Clone()).Named).IsEqualTo("yyyy年M月d日dddd");
        culture.DateTimeFormat.LongDatePattern = "yyyy년 M월 d일 dddd";
        await Assert.That(DatePatterns.Of((CultureInfo)culture.Clone()).Short).IsEqualTo("yyyy년 M월 d일");
        culture.DateTimeFormat.LongDatePattern = "ddddที่ d MMMM g yyyy";
        await Assert.That(DatePatterns.Of((CultureInfo)culture.Clone()).Short).IsEqualTo("d MMM g yyyy");
        culture.DateTimeFormat.LongDatePattern = "dddd 'den' d. MMMM yyyy";
        await Assert.That(DatePatterns.Of((CultureInfo)culture.Clone()).Short).IsEqualTo("d. MMM yyyy");

        CultureInfo dayless = German();
        dayless.DateTimeFormat.LongDatePattern = "d MMMM yyyy";
        await Assert.That(DatePatterns.Of(dayless).Named).IsEqualTo("dddd, d MMMM yyyy");
    }

    [Test]
    [Arguments("")]
    [Arguments("\u0627\u0628\n")] // a new line after an Arabic one
    public async Task ABlankLineStartsWhereItsFirstLetterWill(string text)
    {
        using FontLibrary fonts = Headless.BundledFonts();
        using FontShaper shaper = fonts.CreateShaper();
        var layout = new TextLayout();
        TextStyle style = new() { Size = 14, Direction = TextDirection.RightToLeft };
        layout.Layout(shaper, text, in style, 200);
        await Assert.That(layout.AlignOffset(layout.LineCount - 1, 200)).IsEqualTo(200);
    }

    [Test]
    public async Task ATablesTitlesStayOverColumnsThatGaveWay()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        AppLanguage.Set("ar");
        try
        {
            using HeadlessHost host = CommandTests.Open(new SqueezedTableApp(), fonts);
            host.Settle();
            SemanticNode title = host.Find("Issued", Role.ColumnHeader);
            SemanticNode cell = host.Find("1 May", Role.TableCell);
            await Assert.That(title.Bounds.X).IsBetween(cell.Bounds.X - 1, cell.Bounds.X + 1);
        }
        finally
        {
            AppLanguage.Set("en");
        }
    }

    [Test]
    public async Task AChordBoundOnAFieldIsThePages()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new ChordApp();
        using HeadlessHost host = CommandTests.Open(app, fonts);
        host.Settle();
        host.Click("Note", Role.TextField);
        host.Type("two words");
        host.Key(Keys.Enter, KeyModifiers.Ctrl);
        host.Key(Keys.Delete, KeyModifiers.Ctrl);
        await Assert.That(string.Join(",", app.Ran)).IsEqualTo("send,delete");
        await Assert.That(app.Note.Text.ToString()).IsEqualTo("two words");

        host.Key(Keys.Backspace, KeyModifiers.Ctrl); // not bound: the field's own
        await Assert.That(app.Note.Text.ToString()).IsEqualTo("two ");
    }

    // Ctrl+Enter added a line to a field of several, so a page's own shortcut on it never ran.
    [Test]
    public async Task CtrlEnterInAFieldOfSeveralLinesIsAShortcuts()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new SendShortcutApp();
        using HeadlessHost host = CommandTests.Open(app, fonts);
        host.Settle();
        host.Click("Note", Role.TextField);
        host.Type("one");
        host.Key(Keys.Enter, KeyModifiers.Ctrl);
        host.Click("Code", Role.TextField);
        host.Type("two");
        host.Key(Keys.Enter, KeyModifiers.Ctrl);
        await Assert.That(app.Sent).IsEqualTo(2);
        await Assert.That(app.Note.Text.ToString()).IsEqualTo("one");
        await Assert.That(app.Code.Text.ToString()).IsEqualTo("two");

        host.Key(Keys.Enter);
        await Assert.That(app.Code.Text.ToString()).IsEqualTo("two\n");
    }
}

internal sealed partial class FieldApp(NumberState price) : App
{
    protected override void Render() => NumberField(price, label: "Price");
}

internal sealed partial class SqueezedTableApp : App
{
    private readonly TableState _table = new(
        new TableColumn("Name", 200, Share: 1), new TableColumn("Issued", 200), new TableColumn("Due", 200));

    protected override void Render()
    {
        using (Container<Command> list = Table(_table, 3, TableCommand, id: "table", label: "Orders"))
        {
            foreach (int row in list.RowsOnScreen)
            {
                using (TableRow(_table, row, id: row))
                {
                    Text("Oak");
                    Text(row == 0 ? "1 May" : "2 May");
                    Text("2 June");
                }
            }
        }
    }

    [Command]
    private void Table()
    {
    }
}

internal sealed partial class ChordApp : App
{
    public readonly TextEditor Note = new() { Multiline = true };
    public readonly List<string> Ran = [];

    protected override void Render() =>
        TextField(Note, label: "Note").Height(100)
            .OnKey(Keys.Enter, KeyModifiers.Ctrl, SendCommand)
            .OnKey(Keys.Delete, KeyModifiers.Ctrl, DeleteCommand);

    [Command]
    private void Send() => Ran.Add("send");

    [Command]
    private void Delete() => Ran.Add("delete");
}

internal sealed partial class SendShortcutApp : App
{
    public readonly TextEditor Note = new() { Multiline = true };
    public readonly CodeEditorState Code = new();
    public int Sent;

    protected override void Render()
    {
        Shortcut(Keys.Enter, KeyModifiers.Ctrl, SendCommand);
        TextField(Note, label: "Note").Height(100);
        CodeEditor(Code, label: "Code").Height(100);
    }

    [Command]
    private void Send() => Sent++;
}
