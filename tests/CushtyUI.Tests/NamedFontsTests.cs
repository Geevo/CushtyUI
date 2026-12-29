using System.Text;
using CushtyUI.Diagnostics;
using CushtyUI.Hosting;
using CushtyUI.Text;
using CushtyUI.Text.Fonts;
using CushtyUI.Text.FreeType;

namespace CushtyUI.Tests;

/// <summary>Fonts asked for on an element, by a family's name or a file (<c>.Font("Georgia")</c>).</summary>
[NotInParallel("fonts")] // a font change has every text laid out again
public class NamedFontsTests
{
    private static readonly string FontDir = Path.Combine(AppContext.BaseDirectory, "Fonts");

    private static string Font(string name) => Path.Combine(FontDir, name + ".ttf");

    private static HeadlessHost Open(App app, FontLibrary fonts, bool render = true)
    {
        var host = new HeadlessHost(
            app, new HeadlessOptions { Width = 420, Height = 460, Fonts = fonts, Render = render });
        host.Settle();
        return host;
    }

    // An app wanted other fonts than its own while it runs (#16). Text asking for a family has to look as it does in an
    // app of that family: bold, italic and both from the family's own files, and an ellipsis in its letters.
    [Test]
    public async Task TextInAFilesFontLooksAsInAnAppOfThatFont()
    {
        using var folder = new Family();
        using FontLibrary own = Headless.BundledFonts();
        using FontLibrary family = folder.Library();
        using HeadlessHost asking = Open(new NamesApp { Font = folder.Regular }, own);
        using HeadlessHost expected = Open(new NamesApp(), family);
        using HeadlessHost plain = Open(new NamesApp(), own);
        RgbaImage image = asking.Capture();
        await Assert.That(image.Pixels.AsSpan().SequenceEqual(expected.Capture().Pixels)).IsTrue();
        await Assert.That(image.Pixels.AsSpan().SequenceEqual(plain.Capture().Pixels)).IsFalse();
    }

    // A container's font goes to the text in it, as .Font(FontId) does.
    [Test]
    public async Task AContainersFontIsItsTextsFont()
    {
        using var folder = new Family();
        using FontLibrary fonts = Headless.BundledFonts();
        using HeadlessHost each = Open(new NamesApp { Font = folder.Regular }, fonts);
        using HeadlessHost around = Open(new NamesApp { Around = folder.Regular }, fonts);
        await Assert.That(around.Capture().Pixels.AsSpan().SequenceEqual(each.Capture().Pixels)).IsTrue();
    }

    [Test]
    [Arguments("No Such Family Here")]
    [Arguments("Fonts/NotThere.ttf")]
    [Arguments("")]
    public async Task AFontThatIsMissingLeavesTheTextAsItIs(string font)
    {
        using FontLibrary fonts = Headless.BundledFonts();
        using HeadlessHost asking = Open(new NamesApp { Font = font }, fonts);
        using HeadlessHost plain = Open(new NamesApp(), fonts);
        await Assert.That(asking.Capture().Pixels.AsSpan().SequenceEqual(plain.Capture().Pixels)).IsTrue();
    }

    // An app's "Fonts/Lora.ttf" is in the app's folder, which isn't the one a shortcut or a terminal started it from.
    // By itself, as the folder is the whole process's.
    [Test, NotInParallel]
    public async Task AFileShippedWithTheAppIsFoundFromAnyFolder()
    {
        const string Shipped = "Fonts/NotoSansMono-Regular.ttf";
        string started = Environment.CurrentDirectory;
        FontId? named;
        int[] themes;
        using FontLibrary fonts = Headless.BundledFonts();
        try
        {
            Environment.CurrentDirectory = Path.GetTempPath();
            named = fonts.Named.Find(Shipped);
            themes = fonts.FacesOf(new UiFontFiles { Regular = Shipped });
        }
        finally
        {
            Environment.CurrentDirectory = started;
        }

        await Assert.That(named).IsNotNull();
        await Assert.That(FileOf(fonts, named!.Value)).IsEqualTo("notosansmono-regular.ttf");
        string regular = Path.GetFileName(fonts[themes[FontId.Regular.Value]].Path);
        await Assert.That(regular).IsEqualTo("NotoSansMono-Regular.ttf");
    }

    // A menu is inside the button that opens it, whose font is its own words'.
    [Test]
    public async Task AContainersFontIsItsMenusAndDialogsToo()
    {
        using var folder = new Family();
        using FontLibrary own = Headless.BundledFonts();
        using FontLibrary family = folder.Library();
        var app = new WholeApp { Next = folder.Regular };
        using HeadlessHost asking = Open(app, own);
        using HeadlessHost expected = Open(new WholeApp(), family);
        asking.Key(Keys.F2);
        asking.Settle();
        await Assert.That(Differs(asking, expected)).IsFalse();
        foreach (HeadlessHost host in new[] { asking, expected })
        {
            host.Click("More", Role.Button);
            host.Settle();
        }

        await Assert.That(Differs(asking, expected)).IsFalse();
        foreach (HeadlessHost host in new[] { asking, expected })
        {
            host.Click("Ask", Role.MenuItem);
            host.Settle();
        }

        await Assert.That(Differs(asking, expected)).IsFalse();
    }

    // A font setting lists the system's families by name. The theme's text has to look as the text that asks for the
    // family itself, in every style, and the app may start in it as well.
    [Test]
    public async Task AThemeAndTheAppsStartCanNameAFamily()
    {
        string family = OperatingSystem.IsLinux() ? "" : "Georgia";
        if (family.Length == 0)
        {
            Skip.Test("a family that is always there");
        }

        var named = new UiFontFiles { Regular = family, Monospace = "Courier New" };
        using FontLibrary fonts = Headless.BundledFonts();
        int[] faces = fonts.FacesOf(named);
        FontId text = fonts.Named.Find(family)!.Value;
        FontId code = fonts.Named.Find("Courier New")!.Value;
        for (int style = 0; style < 4; style++)
        {
            await Assert.That(faces[style]).IsEqualTo(fonts.Named.FaceOf(new FontId(text.Value + style)));
            await Assert.That(faces[4 + style]).IsEqualTo(fonts.Named.FaceOf(new FontId(code.Value + style)));
        }

        using HeadlessHost asking = Open(new NamesApp { Font = family }, fonts);
        using HeadlessHost themed = Open(new NamesApp { Starts = named }, fonts);
        await Assert.That(Differs(asking, themed)).IsFalse();

        using FontLibrary started = FontLibrary.CreateDefault(named)!;
        using HeadlessHost starting = Open(new NamesApp(), started);
        using HeadlessHost asked = Open(new NamesApp { Font = family }, started);
        await Assert.That(Differs(starting, asked)).IsFalse();
        await Assert.That(started.FacesOf(new UiFontFiles()).AsSpan().SequenceEqual(started.OwnFaces)).IsTrue();
    }

    private static bool Differs(HeadlessHost one, HeadlessHost other) =>
        !one.Capture().Pixels.AsSpan().SequenceEqual(other.Capture().Pixels);

    // The app's font may be the theme's: a text's own stays its own whatever the theme's is.
    [Test]
    public async Task ATextsFontStaysWhenTheThemesChanges()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new NamesApp { Font = Font("NotoSans-SemiBold"), Theirs = Font("NotoSansMono-Regular") };
        using HeadlessHost host = Open(app, fonts, render: false);
        float own = WidthOf(host, "Plain words");
        float around = WidthOf(host, "The app's font");
        host.Key(Keys.F2);
        host.Settle();
        await Assert.That(WidthOf(host, "Plain words")).IsEqualTo(own);
        await Assert.That(WidthOf(host, "The app's font")).IsNotEqualTo(around);
    }

    [Test]
    public async Task AFileThatIsNoFontIsNotFound()
    {
        using var folder = new Family();
        string noFont = Path.Combine(folder.Root, "Words.ttf");
        await File.WriteAllTextAsync(noFont, "Only words.");
        using FontLibrary fonts = Headless.BundledFonts();
        await Assert.That(fonts.Named.Find(noFont)).IsNull();
    }

    // Styles a family has no file for are made from those it has: leaning letters, not the app's own bold or italic.
    [Test]
    public async Task AFamilyOfOneFileLeansForItalicAndKeepsItsLettersForBold()
    {
        using var folder = new Family(onlyRegular: true);
        using FontLibrary fonts = Headless.BundledFonts();
        FontId regular = fonts.Named.Find(folder.Regular)!.Value;
        FontLibrary.FontData bold = fonts[fonts.Named.FaceOf(regular.WithBold())];
        FontLibrary.FontData italic = fonts[fonts.Named.FaceOf(regular.WithItalic())];
        await Assert.That(bold.Path).IsEqualTo(folder.Regular);
        await Assert.That(bold.Oblique).IsFalse();
        await Assert.That(italic.Path).IsEqualTo(folder.Regular);
        await Assert.That(italic.Oblique).IsTrue();
    }

    // Asked for each render: the first time opens it, the rest find it.
    [Test]
    public async Task AFamilyAskedForAgainIsTheSameAndOpensNothing()
    {
        using var folder = new Family();
        using FontLibrary fonts = Headless.BundledFonts();
        FontId? first = fonts.Named.Find(folder.Regular);
        int open = fonts.Count;
        FontId? again = fonts.Named.Find(folder.Regular);
        await Assert.That(first).IsNotNull();
        await Assert.That(again).IsEqualTo(first);
        await Assert.That(fonts.Count).IsEqualTo(open);
    }

    // Arial comes with Windows, each style in a file of its own.
    [Test]
    public async Task AFamilyInstalledOnWindowsIsFoundByItsName()
    {
        if (!OperatingSystem.IsWindows())
        {
            Skip.Test("Windows' fonts");
        }

        using FontLibrary fonts = Headless.BundledFonts();
        FontId? found = fonts.Named.Find("Arial");
        await Assert.That(found).IsNotNull();
        await Assert.That(FileOf(fonts, found!.Value)).IsEqualTo("arial.ttf");
        await Assert.That(FileOf(fonts, found.Value.WithBold())).IsEqualTo("arialbd.ttf");
        await Assert.That(FileOf(fonts, found.Value.WithItalic())).IsEqualTo("ariali.ttf");
        await Assert.That(FileOf(fonts, found.Value.WithBold().WithItalic())).IsEqualTo("arialbi.ttf");
        await Assert.That(fonts.Named.Find("arial")).IsNotNull();
        await Assert.That(fonts.Named.Find("Arial Of Nowhere")).IsNull();
        await Assert.That(fonts.Named.Find(new string('a', 40))).IsNull();
    }

    // fontconfig answers any name with the nearest font it has: only the family itself will do.
    [Test]
    public async Task AFamilyInstalledOnLinuxIsFoundByItsName()
    {
        if (!OperatingSystem.IsLinux() || !NativeResolver.Has("fontconfig"))
        {
            Skip.Test("fontconfig's fonts");
        }

        using var folder = new Family();
        string cache = Path.Combine(folder.Root, "cache");
        string config = Path.Combine(folder.Root, "fonts.conf");
        await File.WriteAllTextAsync(
            config, $"<fontconfig><dir>{FontDir}</dir><cachedir>{cache}</cachedir></fontconfig>");
        using FontLibrary fonts = Headless.BundledFonts();
        fonts.UseFontConfig(config);
        FontId? found = fonts.Named.Find("Noto Sans");
        await Assert.That(found).IsNotNull();
        await Assert.That(FileOf(fonts, found!.Value)).IsEqualTo("notosans-regular.ttf");
        await Assert.That(FileOf(fonts, found.Value.WithBold())).IsEqualTo("notosans-semibold.ttf");
        await Assert.That(FileOf(fonts, found.Value.WithItalic())).IsEqualTo("notosans-italic.ttf");
        await Assert.That(FileOf(fonts, found.Value.WithBold().WithItalic())).IsEqualTo("notosans-semibolditalic.ttf");
        await Assert.That(fonts.Named.Find("noto sans mono")).IsNotNull();
        await Assert.That(fonts.Named.Find("Georgia")).IsNull();
    }

    // The style is in the id, for the UI's fonts and a named family's alike, whichever of the two was asked for first.
    [Test]
    public async Task AFamilysStylesAreToldFromItsId()
    {
        var family = new FontId(FontId.FirstNamed + 4);
        FontId both = family.WithItalic().WithBold();
        await Assert.That(both).IsEqualTo(family.WithBold().WithItalic());
        await Assert.That(both.IsBold && both.IsItalic).IsTrue();
        await Assert.That(family.IsBold || family.IsItalic).IsFalse();
        await Assert.That(family.WithStyleOf(FontId.MonospaceBold)).IsEqualTo(family.WithBold());
        await Assert.That(FontId.Monospace.WithBold().WithItalic()).IsEqualTo(FontId.MonospaceBoldItalic);

        // One registered by itself has no styles of its own.
        var single = new FontId(9);
        await Assert.That(single.WithItalic()).IsEqualTo(single);
        await Assert.That(single.WithBold()).IsEqualTo(FontId.Bold);
        await Assert.That(single.IsBold || single.IsItalic).IsFalse();

        var html = new StringBuilder();
        TextHtml.Append(html, "words", family.WithBold(), TextDecoration.None);
        await Assert.That(html.ToString()).IsEqualTo("<b>words</b>");
    }

    [Test, NotInParallel]
    public async Task TextInANamedFontAllocatesNothingWhenSteady()
    {
        using var folder = new Family();
        using FontLibrary fonts = Headless.BundledFonts();
        using FontShaper shaper = fonts.CreateShaper();
        ITextShaper finder = shaper;
        var glyphs = new ShapedGlyph[64];
        string file = folder.Regular; // it makes a string each time it's read
        long allocated = 0;
        using (NoGc.Region())
        {
            for (int i = 0; i < 20; i++)
            {
                long before = GC.GetAllocatedBytesForCurrentThread();
                FontId font = finder.FindFont(file)!.Value.WithBold();
                shaper.Shape("Plain words", font, 14, ref glyphs);
                shaper.GetMetrics(font, 14);
                allocated = GC.GetAllocatedBytesForCurrentThread() - before;
            }
        }

        await Allocations.AssertNone(allocated);
    }

    private static float WidthOf(HeadlessHost host, string text) => host.Find(text, Role.Text).Bounds.Width;

    private static string FileOf(FontLibrary fonts, FontId font) =>
        Path.GetFileName(fonts[fonts.Named.FaceOf(font)].Path).ToLowerInvariant();

    // A folder with a family in it named as families are, its four faces unlike each other and the app's own.
    private sealed class Family : IDisposable
    {
        public readonly string Root = Directory.CreateTempSubdirectory("cushtyui-family-").FullName;

        public Family(bool onlyRegular = false)
        {
            File.Copy(Font("NotoSansMono-Regular"), Face("Regular"));
            if (!onlyRegular)
            {
                File.Copy(Font("NotoSans-Italic"), Face("Bold"));
                File.Copy(Font("NotoSans-SemiBold"), Face("Italic"));
                File.Copy(Font("NotoSans-Regular"), Face("BoldItalic"));
            }
        }

        public string Regular => Face("Regular");

        private string Face(string style) => Path.Combine(Root, $"Family-{style}.ttf");

        // The family as an app's own fonts.
        public FontLibrary Library()
        {
            var fonts = new FontLibrary();
            fonts.Add(Face("Regular"));
            fonts.Add(Face("Bold"));
            fonts.Add(Face("Italic"));
            fonts.Add(Face("BoldItalic"));
            fonts.DiscoverFallbacks = false;
            fonts.Hinting = GlyphHinting.Light;
            return fonts;
        }

        public void Dispose() => Directory.Delete(Root, recursive: true);
    }
}

internal sealed partial class WholeApp : App
{
    private readonly TextEditor _name = new("A field");
    private readonly TextEditor _empty = new();
    private string? _font;
    private bool _asks;

    public string? Next;

    protected override void Render()
    {
        using (Content("Whole").Font(_font).Pad(16).Gap(8).ItemsStart().OnKey(Keys.F2, ChangeCommand))
        {
            Text("Heading").Heading();
            Text("Plain words");
            TextField(_name, label: "Name").Width(200);
            TextField(_empty, label: "Empty", placeholder: "A placeholder").Width(200);
            Checkbox("A checkbox", true, ChangeCommand);
            using (Within(Button("More", ChangeCommand)))
            {
                using (Menu())
                {
                    MenuItem("Ask", AskCommand);
                }
            }

            if (_asks)
            {
                using (Dialog().OnDismiss(AskCommand))
                {
                    DialogTitle("A dialog");
                    Text("Its words").Bold();
                }
            }
        }
    }

    [Command]
    private void Change() => _font = Next;

    [Command]
    private void Ask() => _asks = !_asks;
}

internal sealed partial class NamesApp : App
{
    public string? Font;
    public string? Around;
    public string? Theirs;
    public UiFontFiles? Starts;

    protected override void Render()
    {
        if (Starts is { } fonts)
        {
            Theme = Theme with { Fonts = fonts };
            Starts = null;
        }

        using (Content("Names").Pad(16).Gap(8).ItemsStart().OnKey(Keys.F2, ChangeCommand))
        {
            using (Column().Gap(8).ItemsStart().Font(Around))
            {
                Text("Plain words").Font(Font);
                Text("Bold words").Font(Font).Bold();
                Text("Bold before").Bold().Font(Font);
                Text("Italic words").Font(Font).Italic();
                Text("Both words").Font(Font).Bold().Italic();
                Text("A line cut off with an ellipsis at its end").Font(Font).Width(150).Ellipsis();
            }

            if (Theirs != null)
            {
                Text("The app's font");
            }
        }
    }

    [Command]
    private void Change() => Theme = Theme.Dark with { Fonts = new UiFontFiles { Regular = Theirs } };
}
