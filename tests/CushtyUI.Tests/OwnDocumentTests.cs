using CushtyUI.Compositing;
using CushtyUI.Hosting;
using CushtyUI.Platform;
using CushtyUI.Text;
using CushtyUI.Text.FreeType;

namespace CushtyUI.Tests;

// A script's editor of the app's own, with no component: a line a block, Ctrl+Z puts back the text before the last
// edit, a word after '@' goes to another script, and a name can be lit up wherever it is.
internal sealed class ScriptState : DocumentState
{
    private string _text = "";
    private string _before = "";
    private readonly List<int> _ends = [0];
    private readonly List<int> _lit = [];
    private string _name = "";
    private int _litVersion;

    public string? Went;
    public int Current = -1; // the match that is the current one

    public override ReadOnlySpan<char> Text => _text;
    public override int BlockCount => _ends.Count;
    public override int BlockStart(int block) => block == 0 ? 0 : _ends[block - 1] + 1;
    public override int BlockEnd(int block) => _ends[block];

    public override void Insert(ReadOnlySpan<char> text) =>
        Put(_text[..SelectionStart] + text.ToString() + _text[SelectionEnd..], SelectionStart + text.Length);

    public override void DeleteBackward(bool word = false)
    {
        int from = HasSelection ? SelectionStart : Math.Max(0, Caret - 1);
        Put(_text[..from] + _text[SelectionEnd..], from);
    }

    public override void DeleteForward(bool word = false)
    {
        int to = HasSelection ? SelectionEnd : Math.Min(Length, Caret + 1);
        Put(_text[..SelectionStart] + _text[to..], SelectionStart);
    }

    public void Light(string name)
    {
        _name = name;
        FindLit();
        Changed();
    }

    private void Put(string text, int caret)
    {
        _before = _text;
        _text = text;
        _ends.Clear();
        for (int i = 0; i < text.Length; i++)
        {
            if (text[i] == BlockSeparator)
            {
                _ends.Add(i);
            }
        }

        _ends.Add(text.Length);
        Caret = Anchor = caret;
        FindLit();
        TextChanged();
    }

    private void FindLit()
    {
        _lit.Clear();
        int at = _name.Length == 0 ? -1 : _text.IndexOf(_name, StringComparison.Ordinal);
        while (at >= 0)
        {
            _lit.Add(at);
            at = _text.IndexOf(_name, at + _name.Length, StringComparison.Ordinal);
        }

        _litVersion++;
    }

    protected override bool OnKey(int key, KeyModifiers modifiers)
    {
        if (key != 'z' || modifiers != KeyModifiers.Ctrl)
        {
            return false;
        }

        Put(_before, Math.Min(Caret, _before.Length));
        return true;
    }

    protected override bool OnFollow(int index)
    {
        Went = LinkAt(index);
        return Went != null;
    }

    public override string? LinkAt(int index)
    {
        (int start, int end) = LinkRange(index);
        return end > start ? _text[(start + 1)..end] : null;
    }

    public override (int Start, int End) LinkRange(int index)
    {
        int at = index < Length ? _text.LastIndexOf('@', index) : -1;
        int end = at < 0 ? -1 : at + 1 + _text.AsSpan(at + 1).IndexOfAny(" \n");
        end = end == at ? Length : end;
        return at >= 0 && index < end ? (at, end) : (index, index);
    }

    public override RichMark MarksAt(int index) => LinkAt(index) != null ? RichMark.Link : RichMark.None;

    // What a comment says is prose; the rest is code.
    protected override bool SkipsSpelling(int start, int end) => _text[BlockStart(BlockOf(start))] != '#';

    protected override int HighlightCount => _lit.Count;
    protected override (int Start, int End) HighlightAt(int highlight) =>
        (_lit[highlight], _lit[highlight] + _name.Length);

    protected override int StrongHighlight => Current;
    protected override int HighlightsVersion => _litVersion;
}

internal sealed class ScriptApp : UiApp<ControlMsg>
{
    public readonly ScriptState Script = new();
    public int Changes;
    public int Links;

    protected override void Render()
    {
        Root.Pad(20);
        using (Column(id: "script", role: Role.TextField, label: "Script").Width(300).Height(90).ScrollY()
            .Edits(Script, new ControlMsg(1)).OnLink(new ControlMsg(2)).Spellcheck())
        {
            for (int line = 0; line < Script.BlockCount; line++)
            {
                using (Paragraph(id: line).ShowsBlock(line))
                {
                    Span(Script.Text[Script.BlockStart(line)..Script.BlockEnd(line)]);
                }
            }
        }
    }

    protected override void Update(UiContext ctx, ControlMsg msg)
    {
        Changes += msg.Kind == 1 ? 1 : 0;
        Links += msg.Kind == 2 ? 1 : 0;
    }
}

public class OwnDocumentTests
{
    private static HeadlessHost Open(ScriptApp app, FontLibrary fonts)
    {
        var host = new HeadlessHost(app, new HeadlessOptions { Width = 400, Height = 200, Fonts = fonts });
        host.Settle();
        host.Focus("Script", Role.TextField);
        return host;
    }

    private static void Type(HeadlessHost host, params string[] lines)
    {
        for (int line = 0; line < lines.Length; line++)
        {
            if (line > 0)
            {
                host.Key(Keys.Enter);
            }

            host.Type(lines[line]);
        }

        host.Settle();
    }

    [Test]
    public async Task ADocumentOfTheAppsOwnIsTypedInAndMovedThroughFromOneParagraphToTheNext()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new ScriptApp();
        using HeadlessHost host = Open(app, fonts);
        Type(host, "print one", "print two");
        await Assert.That(app.Script.Text.ToString()).IsEqualTo("print one\nprint two");
        await Assert.That(app.Changes).IsGreaterThan(0);
        await Assert.That(host.Find("Script", Role.TextField).Value).IsEqualTo("print one\nprint two");

        host.Key(Keys.Up);
        await Assert.That(app.Script.BlockOf(app.Script.Caret)).IsEqualTo(0);
        host.Key(Keys.Home);
        await Assert.That(app.Script.Caret).IsEqualTo(0);
        host.Key(Keys.Down, KeyModifiers.Shift);
        await Assert.That(app.Script.SelectedText()).IsEqualTo("print one\n");

        // Its own key, and one every text has.
        host.Key(Keys.Backspace);
        host.Settle();
        await Assert.That(app.Script.Text.ToString()).IsEqualTo("print two");
        host.Key('z', KeyModifiers.Ctrl);
        host.Settle();
        await Assert.That(app.Script.BlockCount).IsEqualTo(2);
        host.Key('a', KeyModifiers.Ctrl);
        await Assert.That(app.Script.SelectedText().Length).IsEqualTo(app.Script.Length);
    }

    [Test]
    public async Task ItsLinksAreLinksToAScreenReaderAndCtrlClickFollowsThem()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new ScriptApp();
        using HeadlessHost host = Open(app, fonts);
        Type(host, "print one", "@setup");
        SemanticNode link = host.Find("@setup", Role.Link);
        await Assert.That(link.Uri).IsEqualTo("setup");

        float x = link.Bounds.X + 8;
        float y = link.Bounds.Y + (link.Bounds.Height / 2);
        host.Click(x, y);
        await Assert.That(app.Links).IsEqualTo(0);
        host.Click(x, y, KeyModifiers.Ctrl);
        host.Settle();
        await Assert.That(app.Links).IsEqualTo(1);
        await Assert.That(app.Script.Went).IsEqualTo("setup");
    }

    [Test]
    public async Task ItsHighlightsShowWhereTheyAreAndOnlyItsProseIsSpelled()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new ScriptApp { Spelling = new HouseStyle() };
        using HeadlessHost host = Open(app, fonts);
        Type(host, "# synergy here", "synergy one", "print one", "");
        await Assert.That(host.Compositor.CountRects(CommandKind.SpellRect)).IsEqualTo(1);
        await Assert.That(app.Script.SpellingAt(4)?.Word).IsEqualTo("synergy");

        app.Script.Light("one");
        app.Invalidate();
        host.Settle();
        await Assert.That(host.Compositor.CountRects(CommandKind.MatchRect)).IsEqualTo(2);
        app.Script.Light("");
        app.Invalidate();
        host.Settle();
        await Assert.That(host.Compositor.CountRects(CommandKind.MatchRect)).IsEqualTo(0);
    }
}
