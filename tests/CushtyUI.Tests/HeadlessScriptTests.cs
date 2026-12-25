using System.Runtime.CompilerServices;
using CushtyUI.Compositing;
using CushtyUI.Diagnostics;
using CushtyUI.Hosting;
using CushtyUI.Platform;
using CushtyUI.Platform.Win32;
using CushtyUI.Text;
using CushtyUI.Text.FreeType;

namespace CushtyUI.Tests;

// Two of a name to drag, and two of a name to drop on.
internal sealed partial class TwoOfEachApp : App
{
    public readonly TextEditor Note = new("one") { Multiline = true };
    public string Moved = "";

    protected override void Render()
    {
        for (int i = 1; i <= 2; i++)
        {
            Button("Bolt", NothingCommand, id: i).Draggable(i);
        }

        for (int i = 1; i <= 2; i++)
        {
            Box(id: 10 + i, role: Role.ListItem, label: "Shelf").Size(100, 30).OnDrop(DropCommand(i));
        }

        TextField(Note, id: "note", label: "Note").Height(60);
    }

    [Command]
    private void Drop(int shelf) => Moved = $"{Drag.Payload} to {shelf}";

    [Command]
    private void Nothing() => Moved = "";
}

// A board as an app of its own draws it: it hears the wheel, a drag and a right click where they land, and
// takes a paste.
internal sealed partial class HeldModifierApp : App
{
    private readonly KeyState _key = new();

    public string Heard = "";
    public int MiddleClicks;

    protected override void Render() =>
        Box(id: "pad", label: "Pad", role: Role.Group)
            .Size(200, 100)
            .Focusable()
            .OnKey(_key, KeyCommand)
            .OnMiddleClick(MiddleCommand);

    [Command]
    private void Key() => Heard += $"{Keys.Name(_key.Key)}+{_key.Modifiers} ";

    [Command]
    private void Middle() => MiddleClicks++;
}

internal sealed partial class PlotApp : App
{
    public readonly TextEditor Note = new("");
    public readonly List<string> Heard = [];
    private readonly WheelState _wheel = new();
    private readonly PointerDrag _drag = new();

    protected override void Render()
    {
        using (Column(id: "page").OnKey(Keys.V, KeyModifiers.Ctrl, PasteCommand))
        {
            Box(id: "board", role: Role.Group, label: "Board").Size(300, 200)
                .OnWheel(_wheel, ZoomCommand)
                .OnDrag(_drag, PressCommand)
                .OnContextMenu(OpenMenuCommand);
            TextField(Note, id: "note", label: "Note");
        }
    }

    [Command]
    private void Zoom() => Heard.Add($"wheel {_wheel.Point.X},{_wheel.Point.Y} {_wheel.Modifiers}");

    [Command]
    private void Press()
    {
        if (_drag.Phase == DragPhase.Down)
        {
            Heard.Add($"press {_drag.Modifiers}");
        }
    }

    [Command]
    private void OpenMenu() => Heard.Add("menu");

    [Command]
    private void Paste()
    {
        Heard.AddRange(ClipboardFiles().Select(Path.GetFileName)!);
        if (ClipboardImage() is { } image)
        {
            Heard.Add($"image {Convert.ToHexString(image, 1, 3)}");
        }
    }
}

/// <summary>The headless script: each command a page's author runs (check, sweep, shot, tree, dump, alloc, film, diff)
/// and what it prints.</summary>
[NotInParallel] // alloc counts what the frames allocate
public class HeadlessScriptTests
{
    // Ctrl with the wheel, Shift with a drag, and a wheel and a right click away from an element's middle.
    [Test]
    public async Task TheWheelADragAndAMenuTakeAPointAndHeldKeys()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new PlotApp();
        using var host = new HeadlessHost(app, new HeadlessOptions { Fonts = fonts, Render = false });
        host.Settle();
        (int code, string output) = RunLines(host,
            "scroll 40 30 120 ctrl\nscroll \"Board\" 120\ndrag 20 20 90 90 shift\nmenu 50 60\n");
        await Assert.That(code).IsEqualTo(0).Because(output);
        await Assert.That(string.Join('|', app.Heard))
            .IsEqualTo("wheel 40,30 Ctrl|wheel 150,100 None|press Shift|menu");
    }

    // Files and a picture copied elsewhere reach the page's own Ctrl+V, a field's focus or not; text is the field's.
    [Test]
    public async Task APastedFileOrPictureReachesThePageFromAFocusedField()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new PlotApp();
        using var host = new HeadlessHost(app, new HeadlessOptions { Fonts = fonts, Render = false });
        host.Settle();
        string bitmap = Path.GetTempFileName();
        await File.WriteAllBytesAsync(bitmap, Win32Clipboard.BitmapFile(OnePixel())!);
        try
        {
            (int code, string output) = RunLines(host,
                "focus \"Note\"\nclipboard files a.txt b.png\nkey ctrl+v\n"
                + $"clipboard image \"{bitmap}\"\nkey ctrl+v\nclipboard text \"hello\"\nkey ctrl+v\nclipboard\n");
            await Assert.That(code).IsEqualTo(0).Because(output);
            await Assert.That(output).Contains("text \"hello\"");
        }
        finally
        {
            File.Delete(bitmap);
        }

        // The bitmap came as a PNG, whatever the clipboard held it as.
        await Assert.That(string.Join('|', app.Heard)).IsEqualTo("a.txt|b.png|image 504E47");
        await Assert.That(app.Note.Value).IsEqualTo("hello");
    }

    // Windows' clipboard bitmap is a BMP file without its first 14 bytes: the pixels start after its masks.
    [Test]
    public async Task AClipboardBitmapBecomesAFileThatDecodes()
    {
        byte[] file = Win32Clipboard.BitmapFile(OnePixel())!;
        bool decoded = CushtyUI.Imaging.ImageSource.Decoder.TryDecode(
            file, out int width, out int height, out byte[] rgba, out string? error);
        await Assert.That(decoded).IsTrue().Because(error ?? "");
        await Assert.That((width, height)).IsEqualTo((1, 1));
        await Assert.That(Convert.ToHexString(rgba)).IsEqualTo("102030FF");
        await Assert.That(Win32Clipboard.BitmapFile(new byte[12])).IsNull();
    }

    // A 32-bit bitmap with colour masks, as a screenshot leaves it: one pixel of 10 20 30.
    private static byte[] OnePixel()
    {
        const int BitFields = 3;
        int[] fields = [40, 1, 1, 1 | (32 << 16), BitFields, 4, 0, 0, 0, 0, 0xFF0000, 0xFF00, 0xFF, 0x102030];
        byte[] bitmap = new byte[fields.Length * sizeof(int)];
        Buffer.BlockCopy(fields, 0, bitmap, 0, bitmap.Length);
        return bitmap;
    }

    // A problem found at every size and in both themes is one line, saying where, not one line a size, theme and row.
    [Test]
    public async Task SweepPrintsAProblemOnceWithWhereItWasFound()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new SceneApp(ui =>
        {
            using (ui.Row().Id(1).Pad(20).Gap(8))
            {
                for (int i = 0; i < 4; i++)
                {
                    ui.Box().Id(i + 1).Size(32, 32).Fill(ui.Theme.Accent).OnClick(Msg.None); // no name
                }
            }
        })
        { Theme = Theme.System };
        using var host = new HeadlessHost(app,
            new HeadlessOptions { Width = 400, Height = 200, Fonts = fonts, Render = false });
        host.Settle();
        var output = new StringWriter();
        int code = HeadlessScript.Execute(host, new StringReader("sweep 300x200 400x200\n"), output,
            interactive: false);
        string text = output.ToString();
        Console.WriteLine(text);
        await Assert.That(code).IsEqualTo(1);
        await Assert.That(text).Contains(
            "line 1: 1 problem(s):\n[300x200 light+dark, 400x200 light+dark] "
                + "tests/CushtyUI.Tests/HeadlessScriptTests.cs:");
        await Assert.That(text).Contains("unnamed: Box ");
        await Assert.That(text).Contains("(4 alike)");
    }

    // A code mistyped found nothing, so it passed every page: "no problems".
    [Test]
    [Arguments("check bogus")]
    [Arguments("check -bogus")]
    [Arguments("sweep bogus")]
    public async Task ACodeThereIsntIsAnErrorNamingTheOnesThereAre(string line)
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new SceneApp(ui => ui.Text("Hello")) { Theme = Theme.System };
        using var host = new HeadlessHost(app,
            new HeadlessOptions { Width = 400, Height = 200, Fonts = fonts, Render = false });
        host.Settle();
        var output = new StringWriter();
        int code = HeadlessScript.Execute(host, new StringReader(line + "\n"), output, interactive: false);
        await Assert.That(code).IsNotEqualTo(0);
        await Assert.That(output.ToString()).Contains("no problem is called 'bogus'");
        await Assert.That(output.ToString()).Contains("no-id");
    }

    // Every code a check can report is in the list its help prints and its words are held to.
    [Test]
    public async Task EveryCodeInTheListIsKnown()
    {
        string[] codes = ["unnamed", "no-id", "not-a-number", "untranslated", "two-content", "same-id"];
        await Assert.That(codes.All(ElementChecks.IsCode)).IsTrue();
        await Assert.That(ElementChecks.IsCode("a")).IsFalse();
        await Assert.That(ElementChecks.IsCode("")).IsFalse();
    }

    // Type with nothing focused said ok and sent the text nowhere, so the invite went out empty and
    // the next find said "No element" for the row it was meant to add, which read as the invite failing.
    [Test]
    public async Task TypeWithNothingFocusedFailsAndNamesTheFields()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var email = new TextEditor();
        var app = new SceneApp(ui =>
        {
            using (ui.Column().Id(1).Pad(20).Gap(8))
            {
                ui.TextField(email, "name@cushtyui.test").Id(1).Width(240).Label("Email address");
                ui.Button("Send invite", Msg.None).Id(2);
            }
        })
        { Theme = Theme.Light };
        using var host = new HeadlessHost(app,
            new HeadlessOptions { Width = 400, Height = 200, Fonts = fonts, Render = false });
        host.Settle();
        var output = new StringWriter();
        int code = HeadlessScript.Execute(host, new StringReader("type \"pat@cushtyui.test\"\n"), output,
            interactive: false);
        string text = output.ToString();
        Console.WriteLine(text);
        await Assert.That(code).IsEqualTo(1);
        await Assert.That(text).Contains("Nothing has focus");
        await Assert.That(text).Contains("textfield \"Email address\"");

        output = new StringWriter();
        code = HeadlessScript.Execute(host,
            new StringReader("click \"Email address\"\ntype \"pat@cushtyui.test\"\n"), output, interactive: false);
        await Assert.That(code).IsEqualTo(0);
        await Assert.That(email.Value).IsEqualTo("pat@cushtyui.test");
    }

    // A loop's rows that fail alike but say different things, faint text "Row 0" to "Row 3", fold into one line, not
    // one line for each row's text.
    [Test]
    public async Task RowsFailingAlikeWithDifferentTextFoldIntoOneLine()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new SceneApp(ui =>
        {
            using (ui.Column().Id(1).Grow().Fill(ui.Theme.Background).Pad(20).Gap(8))
            {
                for (int i = 0; i < 4; i++)
                {
                    ui.Text($"Row {i}").Id(i + 1).TextColor(ui.Theme.MutedText.WithAlpha(0.3f));
                }
            }
        })
        { Theme = Theme.Dark };
        using var host = new HeadlessHost(app,
            new HeadlessOptions { Width = 400, Height = 300, Fonts = fonts, Render = false });
        host.Settle();
        var output = new StringWriter();
        HeadlessScript.Execute(host, new StringReader("check\n"), output, interactive: false);
        string text = output.ToString();
        Console.WriteLine(text);
        await Assert.That(text).Contains("1 problem(s)");
        await Assert.That(text).Contains("(4 alike)");
    }

    // A session kept open reads commands piped in: each is echoed as a script's is, so the log reads as one, and a
    // failed line doesn't end it, so the next command appended still runs; the run fails at its end, so what started it
    // knows. At a terminal a person saw the error.
    [Test]
    public async Task APipedSessionEchoesEachCommandAndGoesOnAfterAnError()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new SceneApp(ui => ui.Button("Save", Msg.None).Id(1));
        using var host = new HeadlessHost(app,
            new HeadlessOptions { Width = 300, Height = 100, Fonts = fonts, Render = false });
        var output = new StringWriter();
        int code = HeadlessScript.Execute(host, new StringReader("click \"Sned\"\nclick \"Save\"\n"), output,
            interactive: true, echo: true);
        string log = output.ToString();
        await Assert.That(code).IsEqualTo(1);
        await Assert.That(log).Contains("> click \"Sned\"\nerror: ".ReplaceLineEndings());
        await Assert.That(log).EndsWith("> click \"Save\"\nok\n1 command failed\n".ReplaceLineEndings());
    }

    [Test]
    [Arguments("click \"Sned\"\nclick \"Save\"\n", false, 0)]
    [Arguments("click \"Save\"\nquit\n", true, 0)]
    [Arguments("click \"Sned\"\nquit\n", true, 1)]
    public async Task AnInteractiveSessionFailsOnlyWhenPiped(string script, bool piped, int expected)
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new SceneApp(ui => ui.Button("Save", Msg.None).Id(1));
        using var host = new HeadlessHost(app,
            new HeadlessOptions { Width = 300, Height = 100, Fonts = fonts, Render = false });
        var output = new StringWriter();
        int code = HeadlessScript.Execute(host, new StringReader(script), output, interactive: true, echo: piped);
        await Assert.That(code).IsEqualTo(expected);
    }

    // Text in a fixed width fits at the usual size and is cut off for a person who has the system's text larger.
    [Test]
    public async Task SweepChecksLargerText()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new SceneApp(ui =>
        {
            using (ui.Column().Id(1).Pad(20).Fill(ui.Theme.Background))
            {
                ui.Text("Remaining").Id(2).Width(80).Wrap(false);
            }
        })
        { Theme = Theme.System };
        using var host = new HeadlessHost(app,
            new HeadlessOptions { Width = 400, Height = 200, Fonts = fonts, Render = false });
        host.Settle();
        string text = Run(host, "sweep 400x200 light\n");
        await Assert.That(text).Contains("[400x200 light text 1.5x]");
        await Assert.That(text).Contains("1 problem(s)");
        await Assert.That(host.Ui.TextScale).IsEqualTo(1f);
    }

    [Test]
    public async Task AModifierIsPressedAloneAndHeldForAClick()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new HeldModifierApp();
        using var host = new HeadlessHost(app,
            new HeadlessOptions { Width = 300, Height = 200, Fonts = fonts, Render = false });
        host.Settle();
        host.Focus("Pad");
        Run(host, "key alt\n");
        await Assert.That(app.Heard).IsEqualTo("Alt+Alt ");
        app.Heard = "";
        Run(host, "key shift hold\nkey a\nkey shift release\nkey a\n");
        await Assert.That(app.Heard).IsEqualTo("Shift+Shift A+Shift A+None ");
        await Assert.That(Run(host, "key hyper\n")).Contains("one of those four alone");
    }

    [Test]
    public async Task MiddleClickPressesTheWheelButton()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new HeldModifierApp();
        using var host = new HeadlessHost(app,
            new HeadlessOptions { Width = 300, Height = 200, Fonts = fonts, Render = false });
        host.Settle();
        Run(host, "middleclick \"Pad\"\nmiddleclick 20 20\n");
        await Assert.That(app.MiddleClicks).IsEqualTo(2);
    }

    // A page that stacks below 500 px: Below remembers the width, and sweep with no sizes checks 499 and 500 as well as
    // the smallest and its own size, where a layout written for one side of the line breaks on the other.
    [Test]
    public async Task SweepChecksEachSideOfABreakpoint()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new SceneApp(ui =>
        {
            bool narrow = ui.Below(500);
            using (ui.Row().Id(1).Gap(8))
            {
                ui.Text(ui.ByWidth(450, "S", 700, "M", "L")).Id(narrow ? 2 : 1);
            }
        })
        { Theme = Theme.System };
        using var host = new HeadlessHost(app, new HeadlessOptions
        {
            Width = 600,
            Height = 300,
            MinWidth = 400,
            MinHeight = 200,
            Fonts = fonts,
            Render = false,
        });
        host.Settle();
        await Assert.That(string.Join(",", host.Breakpoints.ToArray())).IsEqualTo("450,500,700");
        // Asked again each render, it is remembered once.
        for (int i = 0; i < 5; i++)
        {
            app.Rerender();
            host.Advance(1.0 / 60);
        }

        await Assert.That(string.Join(",", host.Breakpoints.ToArray())).IsEqualTo("450,500,700");

        var output = new StringWriter();
        HeadlessScript.Execute(host, new StringReader("sweep light\n"), output, interactive: false);
        string text = output.ToString();
        Console.WriteLine(text);
        string[] labels = ["400x200", "449x300", "450x300", "499x300", "500x300", "699x300", "700x300", "600x300"];
        foreach (string label in labels)
        {
            await Assert.That(text).Contains($"{label} light: no problems");
        }

        await Assert.That(host.Ui.Width).IsEqualTo(600);
    }

    // A layout that turns at 300 px times the text's size turns at 450 px in larger text: sweep checks each side of
    // that too, where alone this text runs past its box.
    [Test]
    public async Task SweepChecksEachSideOfABreakpointThatMovesWithTheText()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new SceneApp(ui =>
        {
            bool stacked = ui.Below(300 * ui.TextScale);
            bool tight = ui.TextScale > 1 && !stacked && ui.Width < 460;
            using (ui.Column().Id(1).Pad(20).Fill(ui.Theme.Background))
            {
                ui.Text("Remaining").Id(2).Width(tight ? 60 : 200).Wrap(false);
            }
        })
        { Theme = Theme.System };
        using var host = new HeadlessHost(app, new HeadlessOptions
        {
            Width = 600,
            Height = 300,
            MinWidth = 280,
            MinHeight = 200,
            Fonts = fonts,
            Render = false,
        });
        host.Settle();
        string text = Run(host, "sweep light\n");
        await Assert.That(text).Contains("[450x300 light text 1.5x]");
        await Assert.That(text).Contains("1 problem(s)");
        await Assert.That(host.Ui.Width).IsEqualTo(600);
        await Assert.That(host.Ui.TextScale).IsEqualTo(1f);
    }

    // An element 1,500 px down a 300 px window: shot scrolls it into view and keeps it and 10 px round it.
    [Test]
    public async Task ShotOfAnElementScrollsToItAndCutsToIt()
    {
        SkipUndrawn.RequireDrawing();
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new SceneApp(ui =>
        {
            using (ui.Column().Id(1).FillWidth().FillHeight().Scroll())
            {
                ui.Box().Id(1).Size(100, 1500);
                ui.Box().Id(2).Size(120, 40).Fill(ColorF.FromRgb(0xFF0000)).Role(Role.Button).Label("Far down");
                ui.Box().Id(3).Size(100, 400);
            }
        });
        string path = Path.Combine(Path.GetTempPath(), $"cushtyui-shot-{Environment.ProcessId}.png");
        try
        {
            using var host = new HeadlessHost(app, new HeadlessOptions { Width = 400, Height = 300, Fonts = fonts });
            host.Settle();
            await Assert.That(host.Find("Far down").Bounds.Y).IsGreaterThan(300);
            var output = new StringWriter();
            int code = HeadlessScript.Execute(host, new StringReader($"shot {path} \"Far down\" pad=10\n"), output,
                interactive: false);
            Console.WriteLine(output);
            await Assert.That(code).IsEqualTo(0);
            RectF bounds = host.Find("Far down").Bounds;
            await Assert.That(bounds.Y >= 0 && bounds.Bottom <= 300).IsTrue();
            RgbaImage shot = Png.Load(path);
            await Assert.That((shot.Width, shot.Height)).IsEqualTo((140, 60));
            // The middle is the element's red.
            int mid = (30 * shot.Width + 70) * 4;
            await Assert.That(shot.Pixels[mid] > 200 && shot.Pixels[mid + 1] < 40).IsTrue();

            // What a screen reader asks for (AT-SPI's ScrollTo) does the same.
            using var again = new HeadlessHost(app,
                new HeadlessOptions { Width = 400, Height = 300, Fonts = fonts, Render = false });
            again.Settle();
            await Assert.That(((ISemanticActions)app).ScrollIntoView(again.Find("Far down").VisualId)).IsTrue();
            again.Settle();
            await Assert.That(again.Find("Far down").Bounds.Bottom).IsLessThanOrEqualTo(300);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Test]
    public async Task TheScriptResizesAndSwitchesTheme()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        using var host = new HeadlessHost(new ElementChecksTests.PageApp(broken: false),
            new HeadlessOptions { Width = 420, Height = 400, Fonts = fonts, Render = false });
        var output = new StringWriter();
        int code = HeadlessScript.Execute(host,
            new StringReader("size 300 200\ntheme light\ncheck off-window\n"), output, interactive: false);
        Console.WriteLine(output);
        await Assert.That(host.Ui.Width).IsEqualTo(300);
        await Assert.That(host.Elements.InspectBackground).IsEqualTo(Theme.Light.Background);
        // "Far out" at x 300 now runs past the narrower window.
        await Assert.That(code).IsEqualTo(1);
        await Assert.That(output.ToString()).Contains("off-window: Text \"Far out\"");
        await Assert.That(output.ToString()).Contains("line 3:");
    }

    // A second command after a closing quote was typed into the field with the text, and said ok.
    [Test]
    [Arguments("typeinto \"Note\" \"milk\"; key enter")]
    [Arguments("typeinto \"Note\" \"milk\" key enter")]
    [Arguments("typeinto \"Note\" #1 \"milk\" key enter")]
    [Arguments("type \"milk\" and eggs")]
    [Arguments("click \"Note\"field")]
    public async Task WordsAfterAClosingQuoteAreAnError(string line)
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new TwoOfEachApp();
        using HeadlessHost host = CommandTests.Open(app, fonts);
        host.Click("Note", Role.TextField);

        await Assert.That(Run(host, line)).Contains("error:").And.Contains("whose quote has closed");
        await Assert.That(app.Note.Value).IsEqualTo("one");
        string fine = Run(host, "typeinto \"Note\" \"milk\" nosettle\ntype and \"two\" eggs");
        await Assert.That(fine).DoesNotContain("error:");
    }

    // It looked for a text field by that name, and there is none.
    [Test]
    public async Task TypeIntoFillsANumberField()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new QuietFieldApp();
        using HeadlessHost host = CommandTests.Open(app, fonts);

        string said = Run(host, "typeinto \"Items per page\" \"75\"\nkey enter");
        await Assert.That(said).DoesNotContain("error:");
        await Assert.That(app.ItemsPerPage.Value).IsEqualTo(75);
    }

    [Test]
    public async Task ScriptLinesSplitOnQuotesAndKeysParse()
    {
        await Assert.That(string.Join("|", HeadlessScript.Tokenize("""typeinto  "a \"b\" c" x\y value="1 2" "" """)))
            .IsEqualTo("""typeinto|a "b" c|x\y|value=1 2|""");
        await Assert.That(HeadlessScript.ParseKey("ctrl+shift+Tab"))
            .IsEqualTo((Keys.Tab, KeyModifiers.Ctrl | KeyModifiers.Shift));
        await Assert.That(HeadlessScript.ParseKey("a")).IsEqualTo(('a', KeyModifiers.None));
        await Assert.That(() => HeadlessScript.Tokenize("click \"open")).Throws<FormatException>();
        await Assert.That(() => HeadlessScript.ParseKey("hyper+x")).Throws<ArgumentException>();
    }

    // Porting an app: type Why does it flake? typed "Why" and said ok, ctrl+comma was an unknown key with no word
    // of what a key may be, and check's problems ended with neither ok nor error:, so a session reading the log for
    // one of them waited on a line that never came.
    [Test]
    public async Task TypeTakesTheLineAndKeysAndProblemsSayWhatTheyAre()
    {
        await Assert.That(HeadlessScript.ParseKey("ctrl+comma")).IsEqualTo((Keys.Comma, KeyModifiers.Ctrl));
        await Assert.That(HeadlessScript.ParseKey("ctrl+[")).IsEqualTo((Keys.LeftBracket, KeyModifiers.Ctrl));
        await Assert.That(HeadlessScript.ParseKey("slash")).IsEqualTo((Keys.Slash, KeyModifiers.None));
        ArgumentException unknown = Assert.Throws<ArgumentException>(() => HeadlessScript.ParseKey("ctrl+hash"));
        await Assert.That(unknown.Message).Contains("pageup");

        using FontLibrary fonts = Headless.BundledFonts();
        var prompt = new TextEditor();
        var app = new SceneApp(ui =>
        {
            using (ui.Column().Id(1).Pad(20).Gap(8))
            {
                ui.TextField(prompt, "Ask anything").Id(1).Width(240).Label("Prompt");
                ui.Box().Id(2).Size(32, 32).OnClick(Msg.None); // no name: a problem for check
            }
        })
        { Theme = Theme.Light };
        using var host = new HeadlessHost(app,
            new HeadlessOptions { Width = 400, Height = 200, Fonts = fonts, Render = false });
        host.Settle();
        var output = new StringWriter();
        int code = HeadlessScript.Execute(host,
            new StringReader("click \"Prompt\"\ntype Why does it flake?\ncheck\n"), output, interactive: false);
        string text = output.ToString();
        Console.WriteLine(text);
        await Assert.That(prompt.Value).IsEqualTo("Why does it flake?");
        await Assert.That(code).IsEqualTo(1);
        await Assert.That(text).Contains("error: line 3: 1 problem(s):");
    }

    // The headless host's click does what the live script's does: an element scrolled out of sight is brought into
    // view and clicked, rather than refused, so a script can press a button far down a page.
    [Test]
    public async Task HeadlessClicksScrollWhatTheyClickIntoView()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new LiveScriptTests.FarApp();
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 400, Height = 400, Fonts = fonts });
        host.Settle();
        await Assert.That(host.Find("Far", Role.Button).Is(SemanticState.Visible)).IsFalse();
        host.Click("Far", Role.Button);
        host.Settle();
        await Assert.That(app.Clicks).IsEqualTo(1);
    }

    // A script double-clicks with click ... double, scrolled into view as a single click is: one click, then the
    // second of a double click, as a person's would arrive. Without it a script had no way to reach OnDoubleClick.
    [Test]
    public async Task TheScriptDoubleClicks()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new TwiceApp();
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 400, Height = 400, Fonts = fonts });
        host.Settle();
        var output = new StringWriter();
        int code = HeadlessScript.Execute(host, new StringReader("""click "Tile" button double"""), output, false);
        await Assert.That(code).IsEqualTo(0);
        await Assert.That(app.Doubles).IsEqualTo(1);
        await Assert.That(app.Clicks).IsEqualTo(2); // each press clicks, as the DOM's click, click, dblclick
    }

    private sealed class TwiceApp : App<LiveScriptTests.LMsg>
    {
        public int Clicks, Doubles;
        protected override void Render()
        {
            using (Column().Id(1).Height(300).Scroll())
            {
                Box().Id(1).Height(1500).Role(Role.Decoration);
                Box().Id(2).Size(80, 40)
                    .OnClick(new LiveScriptTests.LMsg(1)).OnDoubleClick(new LiveScriptTests.LMsg(2))
                    .Role(Role.Button).Label("Tile");
            }
        }
        protected override void Update(UiContext ui, LiveScriptTests.LMsg msg)
        {
            if (msg.Id == 1)
            {
                Clicks++;
            }
            else
            {
                Doubles++;
            }
        }
    }

    // film on an element below the window scrolls to it as shot does; it threw on a negative height.
    [Test]
    public async Task FilmScrollsToAnElementBelowTheWindow()
    {
        SkipUndrawn.RequireDrawing();
        using FontLibrary fonts = Headless.BundledFonts();
        var options = new HeadlessOptions { Width = 400, Height = 300, Fonts = fonts };
        using var host = new HeadlessHost(new FarDownApp(), options);
        host.Settle();
        string path = Path.Combine(Path.GetTempPath(), $"cushtyui-film-{Environment.ProcessId}.png");
        var output = new StringWriter();
        int code = HeadlessScript.Execute(host, new StringReader($"film {path} 0.1 \"Far down\" pad=0\n"), output,
            interactive: false);
        File.Delete(path);
        await Assert.That(code).IsEqualTo(0);
        await Assert.That(output.ToString()).Contains("frames of 360x14");
    }

    private sealed class FarDownApp : App<SubMsg>
    {
        protected override void Render()
        {
            Root.Fill(Colors.Background);
            using (Column(id: 1).FillWidth().FillHeight().Pad(20).Gap(900).Scroll(ScrollMode.Vertical))
            {
                Text("Top", id: 1);
                using (Column(id: 2, label: "Far down").Busy())
                {
                    Skeleton(id: 1).Width(200);
                }
            }
        }

        protected override void Update(UiContext ui, SubMsg message)
        {
        }
    }

    [Test]
    public async Task ScrollTakesARoleExpectSelectedAndGoneAndABadNumberSaysSo()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new ListBoxTests.ListApp(500, virtualize: true) { Theme = Theme.Dark };
        using var host = new HeadlessHost(app,
            new HeadlessOptions { Width = 400, Height = 400, Fonts = fonts, Render = false });
        string Run(string script)
        {
            var output = new StringWriter();
            HeadlessScript.Execute(host, new StringReader(script), output, interactive: false);
            return output.ToString();
        }

        string ok = Run("scroll \"Orders\" listbox 400\nexpect \"Order 0\" selected\nexpect \"Order 1\" unselected\n"
            + "expect \"Order 0\" hidden\nexpect \"Order 400\" gone\n");
        // A row the list hasn't realised has no element.
        await Assert.That(ok).Contains("> expect \"Order 400\" gone\nok".ReplaceLineEndings());
        await Assert.That(ok).DoesNotContain("error");
        string bad = Run("scroll \"Orders\" listbox lots\n");
        await Assert.That(bad).Contains("error: line 1: expected a number, not \"lots\"");
    }

    // From an app port's scripts: scroll had no top or bottom (a large number stood in), hover read
    // coordinates as a name, and two elements of one name (a session in the sidebar and on Home) could only be told
    // apart by role or by clicking a point.
    [Test]
    public async Task ScrollGoesToAnEndHoverTakesAPointAndAHashPicksAMatch()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var list = new ListBoxTests.ListApp(500, virtualize: true) { Theme = Theme.Dark };
        using var host = new HeadlessHost(list,
            new HeadlessOptions { Width = 400, Height = 400, Fonts = fonts, Render = false });
        string ends = Run(host, "scroll \"Orders\" listbox bottom\nexpect \"Order 499\" visible\n"
            + "scroll \"Orders\" listbox top\nexpect \"Order 0\" visible\nhover 20 20\n");
        await Assert.That(ends).DoesNotContain("error");

        // Bottom stopped 10 million px down, about a third of the way through a million rows, and said ok.
        var million = new ListBoxTests.ListApp(1_000_000, virtualize: true) { Theme = Theme.Dark };
        using var tall = new HeadlessHost(million,
            new HeadlessOptions { Width = 400, Height = 400, Fonts = fonts, Render = false });
        string far = Run(tall, "scroll \"Orders\" listbox bottom\nexpect \"Order 999999\" visible\n"
            + "scroll \"Orders\" listbox top\nexpect \"Order 0\" visible\n");
        await Assert.That(far).DoesNotContain("error");

        var clicked = new List<Msg>();
        var app = new SceneApp(
            ui =>
            {
                using (ui.Column().Id(1).Pad(20).Gap(8))
                {
                    ui.Button("Rename", Msg.Toggle).Id(1);
                    ui.Button("Rename", Msg.Remove).Id(2);
                }
            },
            clicked.Add)
        { Theme = Theme.Light };
        using var two = new HeadlessHost(app,
            new HeadlessOptions { Width = 400, Height = 200, Fonts = fonts, Render = false });
        two.Settle();
        string ambiguous = Run(two, "click \"Rename\"\n");
        await Assert.That(ambiguous).Contains("#2 button \"Rename\"");
        string picked = Run(two, "click \"Rename\" #2\nclick \"Rename\" button #1\nclick \"Rename\" #3\n");
        await Assert.That(string.Join(",", clicked)).IsEqualTo("Remove,Toggle");
        await Assert.That(picked).Contains("#3 of 2 element(s)");
    }

    // A script couldn't wait for what a server's stream posts to the app from another thread: settle waits on
    // commands only and advance moves a clock that thread doesn't follow. wait lets real time pass, running the
    // posts, until an element is there or the time is up.
    [Test]
    public async Task WaitRunsWhatAnotherThreadPostsUntilAnElementIsThere()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        bool arrived = false;
        var app = new SceneApp(
            ui =>
            {
                using (ui.Column().Id(1).Pad(20))
                {
                    ui.Text(arrived ? "Reply arrived" : "Waiting").Id(1);
                }
            },
            message => arrived = message == Msg.Inner)
        { Theme = Theme.Light };
        using var host = new HeadlessHost(app,
            new HeadlessOptions { Width = 400, Height = 200, Fonts = fonts, Render = false });
        host.Settle();
        var stream = new Thread(() =>
        {
            Thread.Sleep(150);
            app.Post(Msg.Inner);
        });
        stream.Start();
        string text = Run(host, "wait \"Reply arrived\" 5\nwait 0.05\nwait \"Never\" 0.1\n");
        stream.Join();
        await Assert.That(text).Contains("there after");
        await Assert.That(text).Contains("error: line 3: no element \"Never\" after 0.1 s");
    }

    // An orders page dumped 4.7 KB, 26 of its 36 lines off-screen rows: dump folds a run of hidden siblings.
    [Test]
    public async Task DumpFoldsHiddenRowsAndDumpAllListsThem()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new ListBoxTests.ListApp(40, virtualize: false) { Theme = Theme.Dark };
        using var host = new HeadlessHost(app,
            new HeadlessOptions { Width = 400, Height = 400, Fonts = fonts, Render = false });
        string Run(string script)
        {
            var output = new StringWriter();
            HeadlessScript.Execute(host, new StringReader(script), output, interactive: false);
            return output.ToString();
        }

        string folded = Run("dump\n"), all = Run("dump all\n");
        await Assert.That(all).Contains("\"Order 39\"");
        await Assert.That(folded).Contains("more hidden: \"Order ");
        await Assert.That(folded).Contains(", … \"Order 39\" (dump all lists them)");
        await Assert.That(folded).DoesNotContain("\"Order 20\"");
        await Assert.That(folded).Contains("\"After\""); // what comes after the run is still there
        await Assert.That(folded.Length).IsLessThan(all.Length / 2);
    }

    // A run says which theme it draws, which an agent otherwise guessed from a screenshot: an app's own, or, for one
    // following the system with the system's preference unknown as headless starts, dark.
    [Test]
    public async Task TheRunSaysWhichThemeItDraws()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        using (HeadlessHost host = TwoCards(fonts, out _))
        {
            await Assert.That(host.ThemeDescription).IsEqualTo("dark (the app's own)");
        }

        bool drawnDark = false;
        var follows = new SceneApp(ui =>
        {
            drawnDark = ui.Theme.IsDark;
            ui.Text("Hi").Id(1);
        })
        { Theme = Theme.System };
        var options = new HeadlessOptions { Width = 200, Height = 100, Fonts = fonts, Render = false };
        using var following = new HeadlessHost(follows, options);
        following.Settle();
        await Assert.That(following.ThemeDescription).IsEqualTo("dark (follows the system)");
        await Assert.That(drawnDark).IsTrue();
    }

    // The tree of an unnamed card: tree :line gives what that line made, each time the
    // line ran, and says so when the line made nothing.
    [Test]
    public async Task TreeOfALineGivesWhatItMade()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        using HeadlessHost host = TwoCards(fonts, out int line);
        string tree = Run(host, $"tree :{line}\n");
        await Assert.That(tree).Contains("-- 1 of 2");
        await Assert.That(tree).Contains("Card 1");
        await Assert.That(Run(host, $"tree HeadlessScriptTests.cs:{line}\n")).Contains("Card 0");
        await Assert.That(Run(host, "tree :1\n")).Contains("Nothing on the page was made at :1");
    }

    // The Gallery checked at 800x600, under its 1000x640 smallest, shows problems no one would see: size
    // refuses a size under the window's smallest. And shot refuses a path that isn't a PNG.
    [Test]
    public async Task SizeAndShotRefuseWhatTheWindowCantDo()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        using HeadlessHost host = TwoCards(fonts, out _);
        await Assert.That(Run(host, "size 200 200\n")).Contains("smaller than the window can be (300x200");
        await Assert.That(Run(host, "size 400 300\n")).DoesNotContain("smaller");
        await Assert.That(Run(host, "shot page\n")).Contains("give a path ending .png");
    }

    // alloc says to run a command once before measuring it, once a run, not each time.
    [Test]
    public async Task AllocGivesItsCaveatOnce()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new SceneApp(ui =>
        {
            ui.Box().Id(1).Size(80, 32).OnClick(Msg.None).Role(Role.Button).Label("Again");
            ui.Text(DateTime.Now.Ticks.ToString()).Id(2); // a string made each render
        });
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 300, Height = 200, Fonts = fonts });
        host.Settle();
        string alloc = Run(host, "alloc click \"Again\"\nalloc click \"Again\"\n");
        await Assert.That(alloc).DoesNotContain("allocated 0 B");
        int said = alloc.Split("run it once before").Length - 1;
        await Assert.That(said).IsEqualTo(1);
    }

    [Test]
    public async Task SweepChecksEachSizeAndThemeAndGoesBack()
    {
        SkipUndrawn.RequireDrawing();
        using FontLibrary fonts = Headless.BundledFonts();
        string dir = Path.Combine(Path.GetTempPath(), $"cushtyui-sweep-{Environment.ProcessId}");
        try
        {
            using HeadlessHost host = LayoutChecksTests.Host(
                new LayoutChecksTests.PageApp(broken: false) { Theme = Theme.System }, fonts, render: true);
            var output = new StringWriter();
            int code = HeadlessScript.Execute(host, new StringReader($"sweep shots={dir}\n"), output,
                interactive: false);
            string text = output.ToString();
            Console.WriteLine(text);
            await Assert.That(code).IsEqualTo(0);
            // The smallest the window allows and its own size, light and dark.
            foreach (string label in (string[])["400x400 light", "400x400 dark", "600x500 light", "600x500 dark"])
            {
                await Assert.That(text).Contains($"{label}: no problems");
            }

            await Assert.That(File.Exists(Path.Combine(dir, "400x400-dark.png"))).IsTrue();
            await Assert.That(host.Ui.Width).IsEqualTo(600);

            // Broken at 300 px only: the label says where.
            using HeadlessHost broken = LayoutChecksTests.Host(
                new LayoutChecksTests.PageApp(broken: true) { Theme = Theme.System }, fonts);
            output = new StringWriter();
            code = HeadlessScript.Execute(broken, new StringReader("sweep 300x400 light spills\n"), output,
                interactive: false);
            Console.WriteLine(output);
            await Assert.That(code).IsEqualTo(1);
            await Assert.That(output.ToString()).Contains("[300x400 light] tests/CushtyUI.Tests/LayoutChecksTests.cs:");
            await Assert.That(output.ToString()).Contains(": spills: ");
        }
        finally
        {
            if (Directory.Exists(dir))
            {
                Directory.Delete(dir, recursive: true);
            }
        }
    }

    // An app with a theme of its own looks the same whatever the system says: sweep checks it once a size and says so,
    // where it used to label one theme light and dark both, and theme stops the script rather than change nothing.
    [Test]
    public async Task SweepAndThemeSayWhenTheAppKeepsItsOwnTheme()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new LayoutChecksTests.PageApp(broken: false) { Theme = Theme.Dark };
        using HeadlessHost host = LayoutChecksTests.Host(app, fonts);
        await Assert.That(host.FollowsSystemTheme).IsFalse();
        var output = new StringWriter();
        int code = HeadlessScript.Execute(host, new StringReader("sweep\n"), output, interactive: false);
        string text = output.ToString();
        Console.WriteLine(text);
        await Assert.That(code).IsEqualTo(0);
        await Assert.That(text).Contains("the app keeps a theme of its own");
        await Assert.That(text).Contains("600x500 own theme: no problems");
        await Assert.That(text).DoesNotContain("light");

        output = new StringWriter();
        code = HeadlessScript.Execute(host, new StringReader("theme light\n"), output, interactive: false);
        await Assert.That(code).IsEqualTo(1);
        await Assert.That(output.ToString()).Contains("Theme.Follow(light, dark)");

        app.Theme = Theme.Follow(Theme.Light, Theme.Dark);
        await Assert.That(host.FollowsSystemTheme).IsTrue();
    }

    [Test]
    public async Task DiffSaysWhereTwoPicturesDiffer()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        string onePath = Path.Combine(Path.GetTempPath(), $"cushtyui-diff-a-{Environment.ProcessId}.png");
        string twoPath = Path.Combine(Path.GetTempPath(), $"cushtyui-diff-b-{Environment.ProcessId}.png");
        string diffPath = Path.Combine(Path.GetTempPath(), $"cushtyui-diff-d-{Environment.ProcessId}.png");
        try
        {
            var one = new RgbaImage(40, 30);
            var two = new RgbaImage(40, 30);
            for (int y = 10; y < 14; y++)
            {
                for (int x = 5; x < 12; x++)
                {
                    two.Pixels[(y * 40 + x) * 4] = 200;
                }
            }

            Png.Save(one, onePath);
            Png.Save(two, twoPath);
            using HeadlessHost host = LayoutChecksTests.Host(new LayoutChecksTests.PageApp(broken: false), fonts);
            var output = new StringWriter();
            string script = $"diff {onePath} {onePath}\ndiff {onePath} {twoPath} out={diffPath}\n";
            HeadlessScript.Execute(host, new StringReader(script), output, interactive: false);
            Console.WriteLine(output);
            await Assert.That(output.ToString()).Contains("same");
            await Assert.That(output.ToString())
                .Contains("28 px differ by more than 2 (largest 200), within [5,10 7x4]");
            await Assert.That(File.Exists(diffPath)).IsTrue();
        }
        finally
        {
            File.Delete(onePath);
            File.Delete(twoPath);
            File.Delete(diffPath);
        }
    }

    [Test]
    public async Task AllocSaysWhatTheFramesAllocated()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        // So `theme dark` renders it again.
        var app = new LayoutChecksTests.PageApp(broken: false) { Theme = Theme.System };
        using HeadlessHost host = LayoutChecksTests.Host(app, fonts);
        var output = new StringWriter();
        HeadlessScript.Execute(host, new StringReader("alloc advance 0.5\n"), output, interactive: false);
        await Assert.That(output.ToString()).Contains("allocated 0 B in 0 of ");
        // A Render that formats a string each time it runs, run again by a change of theme: the report says it
        // allocated, and that the app's Render did.
        app.Allocate = true;
        output = new StringWriter();
        HeadlessScript.Execute(host, new StringReader("alloc theme dark\n"), output, interactive: false);
        string report = output.ToString();
        await Assert.That(report).DoesNotContain("allocated 0 B");
        await Assert.That(report).Contains(" B of it in the app's Render");
        await Assert.That(report).DoesNotContain("; 0 B of it in the app's Render");
    }

    [Test]
    public async Task TheScriptChecksTreesAndFindsLines()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new ElementChecksTests.PageApp(broken: true);
        using HeadlessHost host = ElementChecksTests.Host(app, fonts);
        var output = new StringWriter();
        string script = HeadlessScript.Lines(
            """find "Tall"; tree "Bold" depth=0; check -contrast unnamed; tree "Twice" depth=0; find "Twice"; stats""");
        int code = HeadlessScript.Execute(host, new StringReader(script), output, interactive: false);
        string text = output.ToString();
        Console.WriteLine(text);
        await Assert.That(code).IsEqualTo(1);
        await Assert.That(text)
            .Contains($"  at tests/CushtyUI.Tests/ElementChecksTests.cs:{app.Lines["cut-off"]} in Render");
        await Assert.That(text).Contains($"Button 'Bold' [");
        await Assert.That(text)
            .Contains($"#1 · Render · tests/CushtyUI.Tests/ElementChecksTests.cs:{app.Lines["small-target"]}");
        // Only the codes asked for: one problem, the unnamed button.
        await Assert.That(text).Contains("1 problem(s):");
        await Assert.That(text).Contains($"ElementChecksTests.cs:{app.Lines["unnamed"]}: unnamed: Button");
        // The script carries on past what check found: the tree after it is printed, one for each "Twice".
        await Assert.That(text).Contains("-- 1 of 2: text \"Twice\"");
        await Assert.That(text).Contains("-- 2 of 2: text \"Twice\"");
        // find can't pick one: it lists the two, not the whole page, and that does stop the script.
        await Assert.That(text).Contains("error: line 5: 2 elements match \"Twice\"");
        await Assert.That(text).DoesNotContain("Semantic tree:");
        await Assert.That(text).DoesNotContain("frames ");

        // Commands on one line split at ; outside quotes.
        await Assert.That(HeadlessScript.Lines("""type "a; b"; key enter""")).IsEqualTo("type \"a; b\"\n key enter");
    }

    [Test]
    public async Task AScriptDrivesTheAppAndStopsAtTheFirstFailedExpectation()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new SettingsApp();
        using var host = SemanticsTests.Host(app, fonts);
        var output = new StringWriter { NewLine = "\n" }; // the script's lines end the same on every OS
        int code = HeadlessScript.Execute(host, new StringReader("""
            # comments and blank lines are skipped

            click "Wi-Fi" checkbox
            expect "Wi-Fi" unchecked
            typeinto "Your name" "Grace \"Amazing\" Hopper"
            expect "Your name" value="Grace \"Amazing\" Hopper"
            focus "Volume" slider
            key end
            expect "Volume" value=100
            key shift+tab
            expect "Volume" slider unchecked
            expect "Dark mode" focused
            click "Save"
            expect "Dark mode" on
            find "never reached"
            """), output, interactive: false);
        string log = output.ToString();
        await Assert.That(code).IsEqualTo(1);
        await Assert.That(app.Wifi).IsFalse();
        await Assert.That(app.Name.Text.ToString()).IsEqualTo("Grace \"Amazing\" Hopper");
        await Assert.That(app.Volume.Value).IsEqualTo(100f);
        await Assert.That(app.Saves).IsEqualTo(1);
        await Assert.That(log)
            .Contains("> expect \"Dark mode\" on\nerror: line 14: expected on, found: switch \"Dark mode\" off");
        await Assert.That(log).DoesNotContain("never reached\nok");
    }

    [Test]
    public async Task AScriptDragsBetweenPointsAndHoldsWhereItEnds()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new SettingsApp();
        using var host = SemanticsTests.Host(app, fonts);
        RectF bounds = host.Find("Volume", Role.Slider).Bounds;
        float y = bounds.Y + bounds.Height / 2;
        var output = new StringWriter { NewLine = "\n" };
        int code = HeadlessScript.Execute(host, new StringReader(FormattableString.Invariant(
            $"drag {bounds.X + bounds.Width / 2} {y} {bounds.X} {y} hold\n")), output, interactive: false);
        await Assert.That(code).IsEqualTo(0);
        await Assert.That(app.Volume.Value).IsEqualTo(0f);
        await Assert.That(app.Volume.Held).IsTrue(); // still held: a knob can be looked at mid-drag
        code = HeadlessScript.Execute(host, new StringReader("release\n"), output, interactive: false);
        await Assert.That(code).IsEqualTo(0);
        await Assert.That(app.Volume.Held).IsFalse();
    }

    [Test]
    public async Task EachEndOfAScriptsDragHasItsOwnRoleAndNumber()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new TwoOfEachApp();
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 400, Height = 300, Fonts = fonts });
        host.Settle();
        await Assert.That(RunLines(host, "drag \"Bolt\" #2 \"Shelf\" #1\n").Code).IsEqualTo(0);
        await Assert.That(app.Moved).IsEqualTo("2 to 1");
        await Assert.That(RunLines(host, "drag \"Bolt\" button #1 \"Shelf\" listitem #2\n").Code).IsEqualTo(0);
        await Assert.That(app.Moved).IsEqualTo("1 to 2");
        (int code, string said) = RunLines(host, "drag \"Bolt\" #2 \"Shelf\" #1 slowly\n");
        await Assert.That(code).IsNotEqualTo(0);
        await Assert.That(said).Contains("\"slowly\" is more than it takes");
    }

    [Test]
    public async Task AScriptExpectsAValueOfTwoLinesAndEmptiesAField()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new TwoOfEachApp();
        app.Note.SetText("one\ntwo");
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 400, Height = 300, Fonts = fonts });
        host.Settle();
        (int code, string said) = RunLines(host, "expect \"Note\" value=\"one\\ntwo\"\ntypeinto \"Note\" \"\"\n");
        await Assert.That(code).IsEqualTo(0).Because(said);
        await Assert.That(app.Note.Text.ToString()).IsEqualTo("");
    }

    [Test]
    [Arguments("expect \"Note\" textinput focused")]
    [Arguments("click \"Note\" textinput")]
    [Arguments("find \"Note\" textinput")]
    public async Task AWordThatIsNoRoleIsRefused(string command)
    {
        using FontLibrary fonts = Headless.BundledFonts();
        using var host = new HeadlessHost(
            new TwoOfEachApp(), new HeadlessOptions { Width = 400, Height = 300, Fonts = fonts });
        host.Settle();
        (int code, string said) = RunLines(host, command + "\n");
        await Assert.That(code).IsNotEqualTo(0);
        await Assert.That(said).Contains("\"textinput\"").And.Contains("textfield");
    }

    [Test]
    public async Task TheScriptListsSwitchesAndClosesWindowsAndAnswersDialogs()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var (host, app) = WindowTests.Make(fonts);
        using (host)
        {
            const string Script = """
                click "Open settings"
                windows
                click "Apply"
                window "Main"
                expect "Applied 1" visible
                click "Open dialog"
                windows
                click "OK"
                click "Open file"
                dialog
                dialog a.png
                window "Settings"
                close
                windows
                """;
            var output = new StringWriter { NewLine = "\n" }; // the script's lines end the same on every OS
            int code = HeadlessScript.Execute(host, new StringReader(Script), output, interactive: false);
            string text = output.ToString();
            await Assert.That(code).IsEqualTo(0).Because(text);
            await Assert.That(text).Contains("window \"Main\" [400x300]\nwindow \"Settings\" active [300x200]");
            await Assert.That(text).Contains("window \"Main\" blocked [400x300]");
            await Assert.That(text).Contains("window \"Confirm\" active modal [240x120]");
            await Assert.That(text).Contains("open dialog \"Open image\" many location=\"/photos\" filters=");
            await Assert.That(text).EndsWith("> windows\nwindow \"Main\" active [400x300]\nok\n");
            await Assert.That(app.Confirmed).IsEqualTo(1);
            await Assert.That(app.Opened[0]).IsEqualTo(Path.GetFullPath("a.png"));
        }
    }

    internal static int LineHere([System.Runtime.CompilerServices.CallerLineNumber] int line = 0) => line;

    // Two cards, each made by the same line in a loop; the window's smallest is 300x200.
    internal static HeadlessHost TwoCards(FontLibrary fonts, out int line)
    {
        int madeAt = 0;
        var app = new SceneApp(ui =>
        {
            using (ui.Column().Id(1).Pad(20).Gap(8))
            {
                for (int i = 0; i < 2; i++)
                {
                    madeAt = LineHere() + 1; // the line below
                    using (ui.Column().Id(i + 1).Pad(8))
                    {
                        ui.Text($"Card {i}").Id(1);
                    }
                }
            }
        })
        { Theme = Theme.Dark };
        var options = new HeadlessOptions
        {
            Width = 400,
            Height = 300,
            MinWidth = 300,
            MinHeight = 200,
            Fonts = fonts,
            Render = false,
        };
        var host = new HeadlessHost(app, options);
        host.Settle();
        line = madeAt;
        return host;
    }

    private static (int Code, string Output) RunLines(HeadlessHost host, string script)
    {
        var output = new StringWriter { NewLine = "\n" };
        int code = HeadlessScript.Execute(host, new StringReader(script), output, interactive: false);
        return (code, output.ToString());
    }

    // A right click written as click "Add" button right clicked with the left and said ok.
    [Test]
    [Arguments("click \"Add\" button right", "right")]
    [Arguments("click \"Add\" button banana double", "banana")]
    [Arguments("click 20 20 right", "right")]
    [Arguments("find \"Add\" button now", "now")]
    public async Task AWordACommandDoesNotKnowIsAnError(string line, string word)
    {
        int clicks = 0;
        var app = new SceneApp(ui => ui.Button("Add", Msg.Toggle), _ => clicks++);
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 300, Height = 200, Render = false });
        await Assert.That(Run(host, line)).Contains($"doesn't know \"{word}\"");
        await Assert.That(clicks).IsEqualTo(0);
    }

    internal static string Run(HeadlessHost host, string script)
    {
        var output = new StringWriter();
        HeadlessScript.Execute(host, new StringReader(script), output, interactive: false);
        return output.ToString();
    }
}
