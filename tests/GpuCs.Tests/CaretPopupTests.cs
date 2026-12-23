using GpuCs.Hosting;
using GpuCs.Text;
using GpuCs.UI;

namespace GpuCs.Tests;

// Suggestions that open at the caret of a text area, in it or beside it.
internal sealed partial class CaretPopupApp : App
{
    public readonly TextEditor Note = new() { Multiline = true };
    public bool Open;
    public bool Inside = true;
    public int Back;

    protected override void Render()
    {
        using (Content("Page").Pad(16).ItemsStart())
        {
            using (Within(TextField(Note, id: "note", label: "Note")
                .Size(300, 100)
                .OnKey(Keys.F2, ShowCommand)))
            {
                if (Open && Inside)
                {
                    Suggestions();
                }
            }

            using (Row())
            {
                Button("Elsewhere", DropCommand);
                if (Open && !Inside)
                {
                    Suggestions();
                }
            }
        }
    }

    private void Suggestions()
    {
        using (Popup(id: "words").AtCaret(Back).OnDismiss(DropCommand))
        {
            Button("hello", DropCommand);
        }
    }

    [Command]
    private void Show() => Open = true;

    [Command]
    private void Drop() => Open = false;
}

// Suggestions in a document of blocks.
internal sealed partial class CaretDocumentApp : App
{
    public readonly RichTextState Note = new();
    public bool Open;
    public int Changes;

    protected override void Render()
    {
        using (Content("Page").Pad(16).ItemsStart().OnKey(Keys.F2, ShowCommand))
        {
            RichTextEditor(Note, ChangedCommand, ChangedCommand, id: "note", label: "Note").Size(300, 200);
            if (Open)
            {
                // Shown only: with nothing to dismiss it, the focus and the keys stay with the document.
                using (Popup(id: "words").AtCaret())
                {
                    Text("hello");
                }
            }
        }
    }

    [Command]
    private void Changed() => Changes++;

    [Command]
    private void Show() => Open = true;
}

public class CaretPopupTests
{
    private static HeadlessHost Start(CaretPopupApp app, FontLibrary fonts)
    {
        var options = new HeadlessOptions
        {
            Width = 500,
            Height = 300,
            Render = false,
            Fonts = fonts,
        };
        var host = new HeadlessHost(app, options);
        app.Note.Suggesting = true;
        host.Focus("Note");
        host.Key(Keys.F2);
        host.Settle();
        return host;
    }

    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task APopupOpensUnderTheCaretsLineAndGoesWithIt(bool inside)
    {
        var app = new CaretPopupApp { Inside = inside };
        using FontLibrary fonts = Headless.BundledFonts();
        using HeadlessHost host = Start(app, fonts);
        RectF field = app.BoundsOf("note");
        RectF empty = app.BoundsOf("words");
        await Assert.That(empty.X).IsBetween(field.X, field.X + 12);
        await Assert.That(empty.Y).IsLessThan(field.Bottom);

        host.Type("hello");
        host.Settle();
        RectF typed = app.BoundsOf("words");
        await Assert.That(typed.X).IsGreaterThan(empty.X + 20);
        await Assert.That(typed.Y).IsEqualTo(empty.Y);

        // A key that only moves the caret renders nothing: the popup goes with it all the same.
        host.Key(Keys.Home);
        host.Settle();
        await Assert.That(app.BoundsOf("words").X).IsEqualTo(empty.X);

        host.Type("one\ntwo");
        host.Settle();
        await Assert.That(app.BoundsOf("words").Y).IsGreaterThan(empty.Y + 10);
    }

    [Test]
    public async Task APopupGoesWithTheCaretOfADocument()
    {
        var app = new CaretDocumentApp();
        using FontLibrary fonts = Headless.BundledFonts();
        var options = new HeadlessOptions { Width = 500, Height = 300, Render = false, Fonts = fonts };
        using var host = new HeadlessHost(app, options);
        host.Focus("Note");
        host.Key(Keys.F2);
        host.Settle();
        RectF empty = app.BoundsOf("words");
        host.Type("hello");
        host.Settle();
        await Assert.That(app.BoundsOf("words").X).IsGreaterThan(empty.X + 20);

        host.Key(Keys.Home);
        host.Settle();
        await Assert.That(app.BoundsOf("words")).IsEqualTo(empty);
    }

    [Test]
    public async Task APopupKeepsToTheStartOfItsWord()
    {
        var app = new CaretPopupApp();
        using FontLibrary fonts = Headless.BundledFonts();
        using HeadlessHost host = Start(app, fonts);
        host.Type("say ");
        host.Settle();
        float word = app.BoundsOf("words").X;
        app.Back = 3;
        host.Type("hel");
        host.Settle();
        await Assert.That(app.BoundsOf("words").X).IsEqualTo(word);
    }

    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task APopupIsByTheCaretOfATextScrolledToIt(bool inside)
    {
        var app = new CaretPopupApp { Inside = inside };
        using FontLibrary fonts = Headless.BundledFonts();
        using HeadlessHost host = Start(app, fonts);
        host.Type("1\n2\n3\n4\n5\n6\n7\n8\n9\n10\n11\n12");
        host.Settle();
        RectF field = app.BoundsOf("note");
        await Assert.That(app.BoundsOf("words").Y).IsBetween(field.Bottom - 12, field.Bottom + 6);
    }

    [Test]
    public async Task APopupStaysWhereItWasWhenTheFocusLeavesTheText()
    {
        var app = new CaretPopupApp();
        using FontLibrary fonts = Headless.BundledFonts();
        using HeadlessHost host = Start(app, fonts);
        host.Type("hello");
        host.Settle();
        RectF typed = app.BoundsOf("words");
        host.Focus("hello", Role.Button);
        host.Settle();
        await Assert.That(app.BoundsOf("words")).IsEqualTo(typed);
    }
}
