using System.Numerics;
using GpuCs.Compositing;
using GpuCs.Desktop;
using GpuCs.Diagnostics;
using GpuCs.Imaging;
using GpuCs.Platform;
using GpuCs.Text.FreeType;
using GpuCs.Text;
using GpuCs.UI;
using SceneT = GpuCs.Scene.Scene;

namespace GpuCs.Tests;

/// <summary>Text fields in the element tree: caret, selection, composition, keys, pointer, allocations.</summary>
public class TextFieldTests
{
    // FakeShaper at the default 14 px: every character is 7 px wide; line height 14. Field padding 8 × 6.
    private const float Advance = 7, PadX = 8, PadY = 6;

    private sealed class Clipboard : ITextInputHost
    {
        public string Text = "";
        public void StartTextInput() { }
        public void StopTextInput() { }
        public void SetTextInputArea(RectF area, float caretX) { }
        public void SetClipboardText(ReadOnlySpan<char> text) => Text = text.ToString();
        public int GetClipboardText(ref char[] buffer)
        {
            if (buffer.Length < Text.Length) buffer = new char[Text.Length];
            Text.CopyTo(buffer);
            return Text.Length;
        }
    }

    private sealed class Harness
    {
        public readonly RecordingSink Sink = new();
        public readonly ElementTree<Msg> Tree;
        public readonly Ui<Msg> Ui = new();
        public readonly TextEditor Editor;
        public readonly Clipboard Host = new();
        public string? Placeholder;
        public float Width = 200;
        public double Now;

        public Harness(TextEditor editor)
        {
            Editor = editor;
            Sink.Compositor.Apply(CompositorCommand.Viewport(400, 300, 1, 0));
            Tree = new ElementTree<Msg>(Sink) { Shaper = new FakeShaper() };
            Tree.Attach(Ui);
            Render();
        }

        public int Id => Tree.FindChild(ElementTree<Msg>.RootVisualId, 1);

        public void Render()
        {
            Ui.Reset(400, 300);
            Ui.Root.AlignItems(Align.Start);
            Ui.TextField(Editor, Placeholder).Key(1).Width(Width);
            Ui.Box().Key(2).Size(50, 20).OnClick(Msg.Toggle);
            Tree.Update(Ui, Now += 0.01);
        }

        // What UiApp does with each kind of input.
        public void Key(int key, KeyModifiers modifiers = KeyModifiers.None)
        {
            var ev = new PlatformEvent { Kind = PlatformEventKind.KeyDown, Key = key, Modifiers = modifiers };
            if (Tree.EditorKey(in ev, Host, Now += 0.01) == EditResult.TextChanged) Render();
        }

        public void Type(string text)
        {
            foreach (char c in text)
            {
                var ev = new PlatformEvent { Kind = PlatformEventKind.TextInput };
                ev.SetText([c]);
                if (Tree.EditorText(in ev, Now += 0.01) == EditResult.TextChanged) Render();
            }
        }

        public void Compose(string text, int cursor)
        {
            var ev = new PlatformEvent { Kind = PlatformEventKind.TextEditing, EditCursor = cursor };
            ev.SetText(text);
            if (Tree.EditorText(in ev, Now += 0.01) == EditResult.TextChanged) Render();
        }

        public void Click(int index, int clicks = 1, KeyModifiers modifiers = KeyModifiers.None)
        {
            RectF r = Tree.LayoutRect(Id);
            Tree.EditorPointerDown(Id, r.X + PadX + index * Advance + 1, r.Y + PadY + 3, clicks, modifiers, null, Now += 0.01);
            Tree.EditorPointerUp();
        }

        public Vector3 Caret
        {
            get
            {
                Sink.Compositor.TryGetCaret(out int id, out Vector3 caret);
                return id == Id ? caret : new Vector3(float.NaN);
            }
        }

        public string Shown => Tree.GetTextLayout(Id)!.Text.ToString();
    }

    [Test]
    public async Task ClickingFocusesAndPlacesTheCaret()
    {
        var h = new Harness(new TextEditor("hello world"));
        await Assert.That(h.Sink.Compositor.TryGetCaret(out _, out _)).IsFalse();
        h.Click(3);
        await Assert.That(h.Tree.FocusedEditor).IsSameReferenceAs(h.Editor);
        await Assert.That(h.Editor.Caret).IsEqualTo(3);
        await Assert.That(h.Caret).IsEqualTo(new Vector3(PadX + 3 * Advance, PadY, 14));

        h.Click(8, modifiers: KeyModifiers.Shift);
        await Assert.That(h.Editor.SelectedText.ToString()).IsEqualTo("lo wo");
        await Assert.That(h.Sink.Compositor.DecorationCount(h.Id)).IsEqualTo(1);

        h.Click(7, clicks: 2);
        await Assert.That(h.Editor.SelectedText.ToString()).IsEqualTo("world");
        h.Click(1, clicks: 3);
        await Assert.That(h.Editor.SelectedText.ToString()).IsEqualTo("hello world");

        // Clicking elsewhere takes the focus away: no caret, no selection drawn.
        h.Tree.PointerDown(h.Tree.FindChild(ElementTree<Msg>.RootVisualId, 2), h.Now);
        await Assert.That(h.Tree.FocusedEditor).IsNull();
        await Assert.That(h.Sink.Compositor.TryGetCaret(out _, out _)).IsFalse();
        await Assert.That(h.Sink.Compositor.DecorationCount(h.Id)).IsEqualTo(0);
    }

    [Test]
    public async Task DraggingExtendsTheSelection()
    {
        var h = new Harness(new TextEditor("abcdefghij"));
        RectF r = h.Tree.LayoutRect(h.Id);
        float y = r.Y + PadY + 3;
        h.Tree.EditorPointerDown(h.Id, r.X + PadX + 2 * Advance, y, 1, KeyModifiers.None, null, 0);
        await Assert.That(h.Tree.EditorPointerMove(r.X + PadX + 6 * Advance, y + 40, null, 0)).IsTrue(); // vertical drift is fine
        await Assert.That(h.Editor.SelectedText.ToString()).IsEqualTo("cdef");
        await Assert.That(h.Tree.EditorPointerUp()).IsTrue();
        await Assert.That(h.Tree.EditorPointerMove(r.X, y, null, 0)).IsFalse();
    }

    [Test]
    public async Task TypingReShapesOnlyTheFieldAndMovesTheCaret()
    {
        var h = new Harness(new TextEditor("ab"));
        h.Click(2);
        int textRuns = h.Sink.TextRuns;
        h.Type("cd");
        await Assert.That(h.Editor.Text.ToString()).IsEqualTo("abcd");
        await Assert.That(h.Shown).IsEqualTo("abcd");
        await Assert.That(h.Caret.X).IsEqualTo(PadX + 4 * Advance);
        await Assert.That(h.Sink.TextRuns - textRuns).IsEqualTo(2); // one glyph run per keystroke, this field's

        h.Key(Keys.Left, KeyModifiers.Shift);
        h.Key(Keys.Left, KeyModifiers.Shift);
        await Assert.That(h.Editor.SelectedText.ToString()).IsEqualTo("cd");
        h.Key(Keys.Backspace);
        await Assert.That(h.Shown).IsEqualTo("ab");
        h.Key('z', KeyModifiers.Ctrl);
        await Assert.That(h.Shown).IsEqualTo("abcd");
        h.Key('z', KeyModifiers.Ctrl | KeyModifiers.Shift);
        await Assert.That(h.Shown).IsEqualTo("ab");
        h.Key(Keys.Home);
        await Assert.That(h.Caret.X).IsEqualTo(PadX);
        h.Key(Keys.Escape);
        await Assert.That(h.Tree.FocusedEditor).IsNull();
    }

    [Test]
    public async Task PrintableKeysAreSwallowedButAppShortcutsPassThrough()
    {
        var h = new Harness(new TextEditor("x"));
        h.Click(1);
        var a = new PlatformEvent { Kind = PlatformEventKind.KeyDown, Key = 'a' };
        await Assert.That(h.Tree.EditorKey(in a, h.Host, 0)).IsEqualTo(EditResult.Handled);
        var save = new PlatformEvent { Kind = PlatformEventKind.KeyDown, Key = 's', Modifiers = KeyModifiers.Ctrl };
        await Assert.That(h.Tree.EditorKey(in save, h.Host, 0)).IsEqualTo(EditResult.None);
        var tab = new PlatformEvent { Kind = PlatformEventKind.KeyDown, Key = Keys.Tab };
        await Assert.That(h.Tree.EditorKey(in tab, h.Host, 0)).IsEqualTo(EditResult.None);
        var enter = new PlatformEvent { Kind = PlatformEventKind.KeyDown, Key = Keys.Enter };
        await Assert.That(h.Tree.EditorKey(in enter, h.Host, 0)).IsEqualTo(EditResult.None); // single-line: submit is the app's
    }

    [Test]
    public async Task CutCopyPasteGoThroughTheHostClipboard()
    {
        var h = new Harness(new TextEditor("copy me"));
        h.Click(0);
        h.Key(Keys.Right, KeyModifiers.Ctrl | KeyModifiers.Shift);
        h.Key('c', KeyModifiers.Ctrl);
        await Assert.That(h.Host.Text).IsEqualTo("copy");
        h.Key(Keys.End);
        h.Key('v', KeyModifiers.Ctrl);
        await Assert.That(h.Shown).IsEqualTo("copy mecopy");
        h.Key('a', KeyModifiers.Ctrl);
        h.Key('x', KeyModifiers.Ctrl);
        await Assert.That(h.Host.Text).IsEqualTo("copy mecopy");
        await Assert.That(h.Shown).IsEqualTo("");
    }

    [Test]
    public async Task ALongLineScrollsToKeepTheCaretInView()
    {
        var h = new Harness(new TextEditor(new string('m', 100))); // 700 px of text in a 184 px box
        h.Click(0);
        h.Key(Keys.End);
        float contentRight = h.Width - PadX;
        await Assert.That(h.Caret.X).IsLessThanOrEqualTo(contentRight).And.IsGreaterThan(contentRight - 2);
        h.Key(Keys.Home);
        await Assert.That(h.Caret.X).IsEqualTo(PadX);
        h.Key(Keys.End);
        h.Key(Keys.Left);
        await Assert.That(h.Caret.X).IsEqualTo(contentRight - 1 - Advance); // inside the box: no scroll needed
    }

    [Test]
    public async Task CompositionShowsInlineUnderlinedThenCommits()
    {
        var h = new Harness(new TextEditor("ab"));
        h.Click(1);
        h.Compose("にほ", 2);
        await Assert.That(h.Shown).IsEqualTo("aにほb");
        await Assert.That(h.Editor.Text.ToString()).IsEqualTo("ab"); // not committed
        await Assert.That(h.Caret.X).IsEqualTo(PadX + 3 * Advance); // after the composition's cursor
        await Assert.That(h.Sink.Compositor.DecorationCount(h.Id)).IsEqualTo(1); // its underline
        h.Compose("にほん", 1);
        await Assert.That(h.Caret.X).IsEqualTo(PadX + 2 * Advance);

        // The IME commits: the composition ends and the text is typed.
        h.Compose("", 0);
        h.Type("日本");
        await Assert.That(h.Shown).IsEqualTo("a日本b");
        await Assert.That(h.Editor.Caret).IsEqualTo(3);
        await Assert.That(h.Sink.Compositor.DecorationCount(h.Id)).IsEqualTo(0);
        await Assert.That(h.Tree.TryGetTextInputArea(null, out RectF area, out float caretX)).IsTrue();
        await Assert.That(caretX).IsEqualTo(PadX + 3 * Advance);
        await Assert.That(area.Height).IsEqualTo(14f);
    }

    [Test]
    public async Task MultilineFieldsMoveByLineAndKeepTheColumn()
    {
        var ed = new TextEditor { Multiline = true };
        ed.SetText("first line\nab\nthird line");
        var h = new Harness(ed);
        h.Click(0);
        h.Key(Keys.Right); h.Key(Keys.Right); h.Key(Keys.Right); h.Key(Keys.Right); h.Key(Keys.Right); h.Key(Keys.Right); // col 6
        h.Key(Keys.Down);
        await Assert.That(ed.Caret).IsEqualTo(13); // "ab" is short: its end
        h.Key(Keys.Down);
        await Assert.That(ed.Caret).IsEqualTo(14 + 6); // back to column 6 (sticky)
        await Assert.That(h.Caret.Y).IsEqualTo(PadY + 2 * 14);
        h.Key(Keys.Home);
        await Assert.That(ed.Caret).IsEqualTo(14);
        h.Key(Keys.Enter);
        await Assert.That(h.Shown).IsEqualTo("first line\nab\n\nthird line");
        await Assert.That(h.Caret.Y).IsEqualTo(PadY + 3 * 14);

        // A selection over line breaks highlights each line it covers ("ab" and the empty line).
        h.Key(Keys.Up, KeyModifiers.Shift);
        h.Key(Keys.Up, KeyModifiers.Shift);
        await Assert.That(h.Editor.SelectedText.ToString()).IsEqualTo("ab\n\n");
        await Assert.That(h.Sink.Compositor.DecorationCount(h.Id)).IsEqualTo(2);
    }

    [Test]
    public async Task AnEmptyFieldShowsADimmedPlaceholder()
    {
        var ed = new TextEditor();
        var h = new Harness(ed) { Placeholder = "Search" };
        h.Render();
        await Assert.That(h.Shown).IsEqualTo("Search");
        await Assert.That(h.Sink.LastTextColor.Value.W).IsEqualTo(Theme.Dark.Text.A * ElementTree<Msg>.PlaceholderAlpha).Within(0.001f);
        h.Click(4);
        await Assert.That(ed.Caret).IsEqualTo(0);
        await Assert.That(h.Caret.X).IsEqualTo(PadX);
        h.Type("x");
        await Assert.That(h.Shown).IsEqualTo("x");
        await Assert.That(h.Sink.LastTextColor.Value.W).IsEqualTo(Theme.Dark.Text.A).Within(0.001f);
    }

    [Test]
    [NotInParallel] // allocation counters
    public async Task TypingIntoAThousandCharacterFieldAllocatesNothing()
    {
        var ed = new TextEditor { Multiline = true };
        ed.SetText(Lorem(1000));
        var h = new Harness(ed) { Width = 380 };
        h.Render();
        h.Click(5);
        h.Key(Keys.End, KeyModifiers.Ctrl);
        // Warm up: buffers grow to their high-water marks (text, undo log, shaping, layout, glyph runs).
        const string Words = "the quick brown fox jumps over the lazy dog ";
        for (int i = 0; i < 6; i++) TypeAll(h, Words);
        for (int i = 0; i < 40; i++) h.Key(Keys.Backspace);
        ed.SetText(Lorem(1000)); // forgets the undo history but keeps every buffer
        h.Render();
        h.Key(Keys.End, KeyModifiers.Ctrl);

        long allocated;
        using (NoGc.Region())
        {
            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 4; i++) TypeAll(h, Words);
            h.Key(Keys.Backspace);
            h.Key(Keys.Left, KeyModifiers.Ctrl | KeyModifiers.Shift);
            h.Key('z', KeyModifiers.Ctrl);
            allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        }
        await Assert.That(ed.Length).IsGreaterThan(1000);
        await Allocations.AssertNone(allocated);
    }

    private static readonly PlatformEvent[] s_chars = new PlatformEvent[128];

    // Pre-built TextInput events: building one per keystroke in the loop is the test's own work.
    private static void TypeAll(Harness h, string text)
    {
        foreach (char c in text)
        {
            ref PlatformEvent ev = ref s_chars[c];
            if (ev.Kind != PlatformEventKind.TextInput)
            {
                ev.Kind = PlatformEventKind.TextInput;
                ev.SetText([c]);
            }
            if (h.Tree.EditorText(in ev, h.Now += 0.033) == EditResult.TextChanged) h.Render();
        }
    }

    private static string Lorem(int length)
    {
        const string Source = "Lorem ipsum dolor sit amet, consectetur adipiscing elit, sed do eiusmod tempor incididunt ut labore et dolore magna aliqua. ";
        var chars = new char[length];
        for (int i = 0; i < length; i++) chars[i] = Source[i % Source.Length];
        return new string(chars);
    }

    [Test]
    public async Task OnChangeComesWithTheUsersEditsNotTheAppsAndUrlsOpenThroughTheHost()
    {
        var editor = new TextEditor();
        var app = new ChangeApp(editor);
        using FontLibrary fonts = Headless.BundledFonts();
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 300, Height = 120, Fonts = fonts });
        host.Settle();
        host.Click("Name", Role.TextField);
        host.Type("ab");
        host.Key(Keys.Backspace);
        host.Settle();
        int typed = app.Changes;
        await Assert.That(editor.Value).IsEqualTo("a");
        await Assert.That(typed).IsGreaterThanOrEqualTo(2);
        host.Key(Keys.Left); // the caret moving is not a change
        editor.SetText("set by the app");
        app.Rerender();
        host.Settle();
        await Assert.That(app.Changes).IsEqualTo(typed);

        host.Click("Open", Role.Button);
        host.Settle();
        await Assert.That(app.Clicks).IsEqualTo(1);
        await Assert.That(host.OpenedUrls.Count).IsEqualTo(1);
        await Assert.That(host.OpenedUrls[0]).IsEqualTo("https://example.com/a?b=c");
    }

    // ---- OnChange and opening URLs ------------------------------------------------------------------------------------

    private sealed class ChangeApp(TextEditor editor) : UiApp<Msg>
    {
        public int Changes, Clicks;
        public void Rerender() => Invalidate();
        protected override void Render(Ui<Msg> ui)
        {
            ui.Root.Padding(10).Gap(10);
            ui.TextField(editor).Width(200).Label("Name").OnChange(Msg.Toggle);
            ui.Button(Msg.Inner, "Open");
        }

        protected override void Update(UiContext ui, Msg message)
        {
            if (message == Msg.Toggle) Changes++;
            if (message == Msg.Inner && ui.OpenUrl("https://example.com/a?b=c")) Clicks++;
        }
    }

    // A search field over its results: Down moves through them while the caret stays in the field.
    [Test]
    public async Task AOneLineFieldWithOnKeySeesUpDownAndEnter()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var key = new KeyState();
        var search = new TextEditor();
        var seen = new List<int>();
        var app = new SceneApp(ui => ui.TextField(search, "Search").Key(1).OnKey(key, Msg.Inner),
            m => { if (m == Msg.Inner) seen.Add(key.Key); }) { Theme = Theme.Dark };
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 300, Height = 100, Fonts = fonts, Render = false });
        host.Settle();
        host.Focus("Search");
        host.Key(Keys.Down); host.Key(Keys.Up); host.Key(Keys.Enter); host.Settle();
        await Assert.That(string.Join(",", seen)).IsEqualTo($"{Keys.Down},{Keys.Up},{Keys.Enter}");
        await Assert.That(host.Focused!.Name).IsEqualTo("Search");
    }

    [Test]
    public async Task AFieldWithItsOwnKeysClearsOnEscapeAndThenCanLeave()
    {
        // A search field: Escape clears it first, and on an empty field the app leaves it. A field without OnKey
        // still leaves on the first Escape.
        var search = new TextEditor();
        var plain = new TextEditor();
        var keys = new KeyState();
        SceneApp? app = null;
        app = new SceneApp(ui =>
        {
            ui.TextField(search, "Search").Key("search").Width(200).OnKey(keys, Msg.Toggle);
            ui.TextField(plain, "Plain").Key("plain").Width(200);
        }, m =>
        {
            if (m != Msg.Toggle || !keys.Is(Keys.Escape)) { keys.Handled = false; return; }
            if (search.Text.Length > 0) search.SetText("");
            else app!.Tree.Focus(-1, 0);
        });
        using FontLibrary fonts = Headless.BundledFonts();
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 300, Height = 120, Fonts = fonts });
        host.Settle();
        app.Tree.FocusKeyed("search", 0);
        host.Type("abc");
        host.Key(Keys.Escape);
        host.Settle();
        await Assert.That(search.Text.Length).IsEqualTo(0);
        await Assert.That(app.Tree.FocusedEditor).IsSameReferenceAs(search);
        host.Key(Keys.Escape);
        host.Settle();
        await Assert.That(app.Tree.FocusedEditor).IsNull();

        app.Tree.FocusKeyed("plain", 0);
        host.Type("xyz");
        host.Key(Keys.Escape);
        host.Settle();
        await Assert.That(plain.Text.ToString()).IsEqualTo("xyz");
        await Assert.That(app.Tree.FocusedEditor).IsNull();
    }

    [Test]
    public async Task AFieldOfferingSuggestionsGivesItsArrowsEnterAndTabToTheApp()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new ComposerApp();
        using var host = new HeadlessHost(
            app,
            new HeadlessOptions { Width = 400, Height = 200, Fonts = fonts, Render = false });
        host.Settle();
        host.Focus("Message", Role.TextField);
        host.Type("one\ntwo\n/");
        int caret = app.Prompt.Caret;

        // Not suggesting: Up moves the caret a line, Tab leaves the field.
        host.Key(Keys.Up);
        await Assert.That(app.Prompt.Caret).IsNotEqualTo(caret);
        app.Prompt.MoveTo(caret);

        app.Prompt.Suggesting = true;
        app.Seen.Clear();
        host.Key(Keys.Up);
        host.Key(Keys.Down);
        host.Key(Keys.Tab);
        host.Key(Keys.Enter);
        await Assert.That(app.Prompt.Caret).IsEqualTo(caret);
        await Assert.That(app.Prompt.Text.ToString()).IsEqualTo("one\ntwo\n/");
        await Assert.That(string.Join(",", app.Seen)).IsEqualTo($"{Keys.Up},{Keys.Down},{Keys.Tab},{Keys.Enter}");
        await Assert.That(Focused(host)).IsTrue();

        // The list closed: Tab leaves the field again.
        app.Prompt.Suggesting = false;
        host.Key(Keys.Tab);
        await Assert.That(Focused(host)).IsFalse();
    }

    internal sealed class ComposerApp : UiApp<PickMsg>
    {
        public readonly TextEditor Prompt = new() { Multiline = true };
        public readonly KeyState Pressed = new();
        public readonly List<int> Seen = [];

        protected override void Render(Ui<PickMsg> ui)
        {
            using (ui.Column(key: 1, padding: 20, gap: 8))
            {
                ui.TextField(Prompt, "Message", key: 1, width: 300).OnKey(Pressed, new PickMsg(0));
                ui.Button(new PickMsg(1), "After", key: 2);
            }
        }

        protected override void Update(UiContext ui, PickMsg message) => Seen.Add(Pressed.Key);
    }

    [Test]
    public async Task AFieldWithoutAFocusRingKeepsItsOwnBorderWhenFocused()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new RingApp();
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 400, Height = 200, Fonts = fonts });
        host.Settle();

        host.Focus("Ringed", Role.TextField);
        host.Settle();
        await Assert.That(Blue(host, "Ringed")).IsTrue();

        host.Focus("Message", Role.TextField);
        host.Settle();
        await Assert.That(Focused(host)).IsTrue();
        await Assert.That(Blue(host, "Message")).IsFalse();
    }

    internal sealed class RingApp : UiApp<PickMsg>
    {
        public readonly TextEditor Ringed = new();
        public readonly TextEditor Plain = new();

        protected override void Render(Ui<PickMsg> ui)
        {
            using (ui.Column(key: 1, padding: 20, gap: 20))
            {
                ui.TextField(Ringed, "Ringed", key: 1, width: 300);
                ui.TextField(Plain, "Message", key: 2, width: 300, focusRing: false);
            }
        }

        protected override void Update(UiContext ui, PickMsg message)
        {
        }
    }

    // The middle of the field's left edge is the focus ring's blue.
    private static bool Blue(HeadlessHost host, string name)
    {
        RectF field = host.Find(name, Role.TextField).Bounds;
        Span<byte> pixel = host.Capture().Pixel((int)field.X, (int)(field.Y + field.Height / 2));
        return pixel[2] > pixel[0] + 80;
    }

    internal static bool Focused(HeadlessHost host) => host.Find("Message", Role.TextField).Is(SemanticState.Focused);
}
