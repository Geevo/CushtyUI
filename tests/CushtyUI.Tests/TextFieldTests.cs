using System.Numerics;
using CushtyUI.Compositing;
using CushtyUI.Diagnostics;
using CushtyUI.Hosting;
using CushtyUI.Imaging;
using CushtyUI.Platform;
using CushtyUI.Text;
using CushtyUI.Text.FreeType;
using SceneT = CushtyUI.Scene.Scene;

namespace CushtyUI.Tests;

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
        public bool SetClipboardText(ReadOnlySpan<char> text)
        {
            Text = text.ToString();
            return true;
        }

        public int GetClipboardText(ref char[] buffer)
        {
            if (buffer.Length < Text.Length)
            {
                buffer = new char[Text.Length];
            }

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
            Ui.TextField(Editor, Placeholder).Id(1).Width(Width);
            Ui.Box().Id(2).Size(50, 20).OnClick(Msg.Toggle);
            Tree.Update(Ui, Now += 0.01);
        }

        // What UiApp does with each kind of input.
        public void Key(int key, KeyModifiers modifiers = KeyModifiers.None)
        {
            var ev = new PlatformEvent { Kind = PlatformEventKind.KeyDown, Key = key, Modifiers = modifiers };
            if (Tree.EditorKey(in ev, Host, Now += 0.01) == EditResult.TextChanged)
            {
                Render();
            }
        }

        public void Type(string text)
        {
            foreach (char character in text)
            {
                var ev = new PlatformEvent { Kind = PlatformEventKind.TextInput };
                ev.SetText([character]);
                if (Tree.EditorText(in ev, Now += 0.01) == EditResult.TextChanged)
                {
                    Render();
                }
            }
        }

        public void Compose(string text, int cursor)
        {
            var ev = new PlatformEvent { Kind = PlatformEventKind.TextEditing, EditCursor = cursor };
            ev.SetText(text);
            if (Tree.EditorText(in ev, Now += 0.01) == EditResult.TextChanged)
            {
                Render();
            }
        }

        public void Click(int index, int clicks = 1, KeyModifiers modifiers = KeyModifiers.None)
        {
            RectF bounds = Tree.LayoutRect(Id);
            Tree.EditorPointerDown(Id, bounds.X + PadX + index * Advance + 1, bounds.Y + PadY + 3, clicks, modifiers,
                null, Now += 0.01);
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
        var harness = new Harness(new TextEditor("hello world"));
        await Assert.That(harness.Sink.Compositor.TryGetCaret(out _, out _)).IsFalse();
        harness.Click(3);
        await Assert.That(harness.Tree.FocusedEditor).IsSameReferenceAs(harness.Editor);
        await Assert.That(harness.Editor.Caret).IsEqualTo(3);
        await Assert.That(harness.Caret).IsEqualTo(new Vector3(PadX + 3 * Advance, PadY, 14));

        harness.Click(8, modifiers: KeyModifiers.Shift);
        await Assert.That(harness.Editor.SelectedText.ToString()).IsEqualTo("lo wo");
        await Assert.That(harness.Sink.Compositor.DecorationCount(harness.Id)).IsEqualTo(1);

        harness.Click(7, clicks: 2);
        await Assert.That(harness.Editor.SelectedText.ToString()).IsEqualTo("world");
        harness.Click(1, clicks: 3);
        await Assert.That(harness.Editor.SelectedText.ToString()).IsEqualTo("hello world");

        // Clicking elsewhere takes the focus away: no caret, no selection drawn.
        harness.Tree.PointerDown(harness.Tree.FindChild(ElementTree<Msg>.RootVisualId, 2), harness.Now);
        await Assert.That(harness.Tree.FocusedEditor).IsNull();
        await Assert.That(harness.Sink.Compositor.TryGetCaret(out _, out _)).IsFalse();
        await Assert.That(harness.Sink.Compositor.DecorationCount(harness.Id)).IsEqualTo(0);
    }

    [Test]
    public async Task DraggingExtendsTheSelection()
    {
        var harness = new Harness(new TextEditor("abcdefghij"));
        RectF bounds = harness.Tree.LayoutRect(harness.Id);
        float y = bounds.Y + PadY + 3;
        harness.Tree.EditorPointerDown(harness.Id, bounds.X + PadX + 2 * Advance, y, 1, KeyModifiers.None, null, 0);
        // vertical drift is fine
        await Assert.That(harness.Tree.EditorPointerMove(bounds.X + PadX + 6 * Advance, y + 40, null, 0)).IsTrue();
        await Assert.That(harness.Editor.SelectedText.ToString()).IsEqualTo("cdef");
        await Assert.That(harness.Tree.EditorPointerUp()).IsTrue();
        await Assert.That(harness.Tree.EditorPointerMove(bounds.X, y, null, 0)).IsFalse();
    }

    [Test]
    public async Task TypingReShapesOnlyTheFieldAndMovesTheCaret()
    {
        var harness = new Harness(new TextEditor("ab"));
        harness.Click(2);
        int textRuns = harness.Sink.TextRuns;
        harness.Type("cd");
        await Assert.That(harness.Editor.Text.ToString()).IsEqualTo("abcd");
        await Assert.That(harness.Shown).IsEqualTo("abcd");
        await Assert.That(harness.Caret.X).IsEqualTo(PadX + 4 * Advance);
        await Assert.That(harness.Sink.TextRuns - textRuns).IsEqualTo(2); // one glyph run per keystroke, this field's

        harness.Key(Keys.Left, KeyModifiers.Shift);
        harness.Key(Keys.Left, KeyModifiers.Shift);
        await Assert.That(harness.Editor.SelectedText.ToString()).IsEqualTo("cd");
        harness.Key(Keys.Backspace);
        await Assert.That(harness.Shown).IsEqualTo("ab");
        harness.Key('z', KeyModifiers.Ctrl);
        await Assert.That(harness.Shown).IsEqualTo("abcd");
        harness.Key('z', KeyModifiers.Ctrl | KeyModifiers.Shift);
        await Assert.That(harness.Shown).IsEqualTo("ab");
        harness.Key(Keys.Home);
        await Assert.That(harness.Caret.X).IsEqualTo(PadX);
        harness.Key(Keys.Escape);
        await Assert.That(harness.Tree.FocusedEditor).IsNull();
    }

    [Test]
    public async Task PrintableKeysAreSwallowedButAppShortcutsPassThrough()
    {
        var harness = new Harness(new TextEditor("x"));
        harness.Click(1);
        var letter = new PlatformEvent { Kind = PlatformEventKind.KeyDown, Key = 'a' };
        await Assert.That(harness.Tree.EditorKey(in letter, harness.Host, 0)).IsEqualTo(EditResult.Handled);
        var save = new PlatformEvent { Kind = PlatformEventKind.KeyDown, Key = 's', Modifiers = KeyModifiers.Ctrl };
        await Assert.That(harness.Tree.EditorKey(in save, harness.Host, 0)).IsEqualTo(EditResult.None);
        var tab = new PlatformEvent { Kind = PlatformEventKind.KeyDown, Key = Keys.Tab };
        await Assert.That(harness.Tree.EditorKey(in tab, harness.Host, 0)).IsEqualTo(EditResult.None);
        var enter = new PlatformEvent { Kind = PlatformEventKind.KeyDown, Key = Keys.Enter };
        // single-line: submit is the app's
        await Assert.That(harness.Tree.EditorKey(in enter, harness.Host, 0)).IsEqualTo(EditResult.None);
    }

    [Test]
    public async Task CutCopyPasteGoThroughTheHostClipboard()
    {
        var harness = new Harness(new TextEditor("copy me"));
        harness.Click(0);
        harness.Key(Keys.Right, KeyModifiers.Ctrl | KeyModifiers.Shift);
        harness.Key('c', KeyModifiers.Ctrl);
        string copied = WordBoundaries.PlatformStyle == WordStyle.MacOS ? "copy" : "copy ";
        await Assert.That(harness.Host.Text).IsEqualTo(copied);
        harness.Key(Keys.End);
        harness.Key('v', KeyModifiers.Ctrl);
        await Assert.That(harness.Shown).IsEqualTo("copy me" + copied);
        harness.Key('a', KeyModifiers.Ctrl);
        harness.Key('x', KeyModifiers.Ctrl);
        await Assert.That(harness.Host.Text).IsEqualTo("copy me" + copied);
        await Assert.That(harness.Shown).IsEqualTo("");
    }

    [Test]
    public async Task PastedCarriageReturnsBecomeLineFeeds()
    {
        // Windows' clipboard holds CRLF, which SDL passes on as it is; an old Mac's text holds a lone CR.
        var multiline = new Harness(new TextEditor("") { Multiline = true });
        multiline.Click(0);
        multiline.Host.Text = "one\r\ntwo\rthree";
        multiline.Key('v', KeyModifiers.Ctrl);
        await Assert.That(multiline.Editor.Text.ToString()).IsEqualTo("one\ntwo\nthree");

        var single = new Harness(new TextEditor(""));
        single.Click(0);
        single.Host.Text = "one\r\ntwo\rthree";
        single.Key('v', KeyModifiers.Ctrl);
        await Assert.That(single.Editor.Text.ToString()).IsEqualTo("one two three");
    }

    [Test]
    public async Task ALongLineScrollsToKeepTheCaretInView()
    {
        var harness = new Harness(new TextEditor(new string('m', 100))); // 700 px of text in a 184 px box
        harness.Click(0);
        harness.Key(Keys.End);
        float contentRight = harness.Width - PadX;
        await Assert.That(harness.Caret.X).IsLessThanOrEqualTo(contentRight).And.IsGreaterThan(contentRight - 2);
        harness.Key(Keys.Home);
        await Assert.That(harness.Caret.X).IsEqualTo(PadX);
        harness.Key(Keys.End);
        harness.Key(Keys.Left);
        await Assert.That(harness.Caret.X).IsEqualTo(contentRight - 1 - Advance); // inside the box: no scroll needed
    }

    [Test]
    public async Task CompositionShowsInlineUnderlinedThenCommits()
    {
        var harness = new Harness(new TextEditor("ab"));
        harness.Click(1);
        harness.Compose("にほ", 2);
        await Assert.That(harness.Shown).IsEqualTo("aにほb");
        await Assert.That(harness.Editor.Text.ToString()).IsEqualTo("ab"); // not committed
        await Assert.That(harness.Caret.X).IsEqualTo(PadX + 3 * Advance); // after the composition's cursor
        await Assert.That(harness.Sink.Compositor.DecorationCount(harness.Id)).IsEqualTo(1); // its underline
        harness.Compose("にほん", 1);
        await Assert.That(harness.Caret.X).IsEqualTo(PadX + 2 * Advance);

        // The IME commits: the composition ends and the text is typed.
        harness.Compose("", 0);
        harness.Type("日本");
        await Assert.That(harness.Shown).IsEqualTo("a日本b");
        await Assert.That(harness.Editor.Caret).IsEqualTo(3);
        await Assert.That(harness.Sink.Compositor.DecorationCount(harness.Id)).IsEqualTo(0);
        await Assert.That(harness.Tree.TryGetTextInputArea(null, out RectF area, out float caretX)).IsTrue();
        await Assert.That(caretX).IsEqualTo(PadX + 3 * Advance);
        await Assert.That(area.Height).IsEqualTo(14f);
    }

    // The IME's candidates stay where the composition starts while its cursor moves through it, so they don't jump.
    [Test]
    public async Task TheImeWindowStaysAtTheCompositionsStart()
    {
        var harness = new Harness(new TextEditor("ab"));
        harness.Click(1);
        harness.Compose("にほ", 2);
        await Assert.That(harness.Tree.TryGetTextInputArea(null, out RectF area, out float caretX)).IsTrue();
        await Assert.That(caretX).IsEqualTo(PadX + Advance);
        await Assert.That(area.Height).IsEqualTo(14f);
        harness.Compose("にほん", 3);
        harness.Tree.TryGetTextInputArea(null, out _, out caretX);
        await Assert.That(caretX).IsEqualTo(PadX + Advance);
        harness.Compose("にほん", 1);
        harness.Tree.TryGetTextInputArea(null, out _, out caretX);
        await Assert.That(caretX).IsEqualTo(PadX + Advance);
    }

    [Test]
    public async Task MultilineFieldsMoveByLineAndKeepTheColumn()
    {
        var ed = new TextEditor { Multiline = true };
        ed.SetText("first line\nab\nthird line");
        var harness = new Harness(ed);
        harness.Click(0);
        harness.Key(Keys.Right);
        harness.Key(Keys.Right);
        harness.Key(Keys.Right);
        harness.Key(Keys.Right);
        harness.Key(Keys.Right);
        harness.Key(Keys.Right); // col 6
        harness.Key(Keys.Down);
        await Assert.That(ed.Caret).IsEqualTo(13); // "ab" is short: its end
        harness.Key(Keys.Down);
        await Assert.That(ed.Caret).IsEqualTo(14 + 6); // back to column 6 (sticky)
        await Assert.That(harness.Caret.Y).IsEqualTo(PadY + 2 * 14);
        harness.Key(Keys.Home);
        await Assert.That(ed.Caret).IsEqualTo(14);
        harness.Key(Keys.Enter);
        await Assert.That(harness.Shown).IsEqualTo("first line\nab\n\nthird line");
        await Assert.That(harness.Caret.Y).IsEqualTo(PadY + 3 * 14);

        // A selection over line breaks highlights each line it covers ("ab" and the empty line).
        harness.Key(Keys.Up, KeyModifiers.Shift);
        harness.Key(Keys.Up, KeyModifiers.Shift);
        await Assert.That(harness.Editor.SelectedText.ToString()).IsEqualTo("ab\n\n");
        await Assert.That(harness.Sink.Compositor.DecorationCount(harness.Id)).IsEqualTo(2);
    }

    [Test]
    public async Task AnEmptyFieldShowsADimmedPlaceholder()
    {
        var ed = new TextEditor();
        var harness = new Harness(ed) { Placeholder = "Search" };
        harness.Render();
        await Assert.That(harness.Shown).IsEqualTo("Search");
        await Assert.That(harness.Sink.LastTextColor.Value.W)
            .IsEqualTo(Theme.Dark.Text.A * Ui<Msg>.PlaceholderAlpha).Within(0.001f);
        harness.Click(4);
        await Assert.That(ed.Caret).IsEqualTo(0);
        await Assert.That(harness.Caret.X).IsEqualTo(PadX);
        harness.Type("x");
        await Assert.That(harness.Shown).IsEqualTo("x");
        await Assert.That(harness.Sink.LastTextColor.Value.W).IsEqualTo(Theme.Dark.Text.A).Within(0.001f);
    }

    [Test]
    [NotInParallel] // allocation counters
    public async Task TypingIntoAThousandCharacterFieldAllocatesNothing()
    {
        var ed = new TextEditor { Multiline = true };
        ed.SetText(Lorem(1000));
        var harness = new Harness(ed) { Width = 380 };
        harness.Render();
        harness.Click(5);
        harness.Key(Keys.End, KeyModifiers.Ctrl);
        // Warm up: buffers grow to their high-water marks (text, undo log, shaping, layout, glyph runs).
        const string Words = "the quick brown fox jumps over the lazy dog ";
        for (int i = 0; i < 6; i++)
        {
            TypeAll(harness, Words);
        }

        for (int i = 0; i < 40; i++)
        {
            harness.Key(Keys.Backspace);
        }

        // The word breaker's buffers grow to the text's length the first time a word is selected.
        harness.Key(Keys.Left, KeyModifiers.Ctrl | KeyModifiers.Shift);
        harness.Key(Keys.Right);
        ed.SetText(Lorem(1000)); // forgets the undo history but keeps every buffer
        harness.Render();
        harness.Key(Keys.End, KeyModifiers.Ctrl);

        long allocated;
        using (NoGc.Region())
        {
            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 4; i++)
            {
                TypeAll(harness, Words);
            }

            harness.Key(Keys.Backspace);
            harness.Key(Keys.Left, KeyModifiers.Ctrl | KeyModifiers.Shift);
            harness.Key('z', KeyModifiers.Ctrl);
            allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        }

        await Assert.That(ed.Length).IsGreaterThan(1000);
        await Allocations.AssertNone(allocated);
    }

    private static readonly PlatformEvent[] Chars = new PlatformEvent[128];

    // Pre-built TextInput events: building one per keystroke in the loop is the test's own work.
    private static void TypeAll(Harness harness, string text)
    {
        foreach (char character in text)
        {
            ref PlatformEvent ev = ref Chars[character];
            if (ev.Kind != PlatformEventKind.TextInput)
            {
                ev.Kind = PlatformEventKind.TextInput;
                ev.SetText([character]);
            }

            if (harness.Tree.EditorText(in ev, harness.Now += 0.033) == EditResult.TextChanged)
            {
                harness.Render();
            }
        }
    }

    private static string Lorem(int length)
    {
        const string Source = "Lorem ipsum dolor sit amet, consectetur adipiscing elit, sed do eiusmod tempor "
            + "incididunt ut labore et dolore magna aliqua. ";
        var chars = new char[length];
        for (int i = 0; i < length; i++)
        {
            chars[i] = Source[i % Source.Length];
        }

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
        await Assert.That(host.OpenedUrls[0]).IsEqualTo("https://cushtyui.test/a?b=c");
    }

    // Composing over a selection takes its text out, which is an edit the app hears of before the word is committed.
    [Test]
    public async Task OnChangeComesWhenComposingTakesTheSelectionOut()
    {
        var editor = new TextEditor("one");
        var app = new ChangeApp(editor);
        using FontLibrary fonts = Headless.BundledFonts();
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 300, Height = 120, Fonts = fonts });
        host.Settle();
        host.Click("Name", Role.TextField);
        editor.SelectAll();
        int before = app.Changes;
        var composing = new PlatformEvent { Kind = PlatformEventKind.TextEditing, EditCursor = 1 };
        composing.SetText("か");
        host.Post(composing);
        host.Pump();
        await Assert.That(editor.Value).IsEqualTo("");
        await Assert.That(app.Changes).IsGreaterThan(before);
    }

    // ---- OnChange and opening URLs --------------------------------------------------------------------------------

    private sealed class ChangeApp(TextEditor editor) : App<Msg>
    {
        public int Changes, Clicks;
        public void Rerender() => Invalidate();
        protected override void Render()
        {
            Root.Pad(10).Gap(10);
            TextField(editor).Width(200).Label("Name").OnChange(Msg.Toggle);
            Button("Open", Msg.Inner);
        }

        protected override void Update(UiContext ui, Msg message)
        {
            if (message == Msg.Toggle)
            {
                Changes++;
            }

            if (message == Msg.Inner && ui.OpenUrl("https://cushtyui.test/a?b=c"))
            {
                Clicks++;
            }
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
        var app = new SceneApp(ui => ui.TextField(search, "Search").Id(1).OnKey(key, Msg.Inner),
            message =>
            {
                if (message == Msg.Inner)
                {
                    seen.Add(key.Key);
                }
            })
        { Theme = Theme.Dark };
        using var host = new HeadlessHost(app,
            new HeadlessOptions { Width = 300, Height = 100, Fonts = fonts, Render = false });
        host.Settle();
        host.Focus("Search");
        host.Key(Keys.Down);
        host.Key(Keys.Up);
        host.Key(Keys.Enter);
        host.Settle();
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
            ui.TextField(search, "Search").Id("search").Width(200).OnKey(keys, Msg.Toggle);
            ui.TextField(plain, "Plain").Id("plain").Width(200);
        }, message =>
        {
            if (message != Msg.Toggle || !keys.Is(Keys.Escape))
            {
                keys.Handled = false;
                return;
            }

            if (search.Text.Length > 0)
            {
                search.SetText("");
            }
            else
            {
                app!.Tree.Focus(-1, 0);
            }
        });
        using FontLibrary fonts = Headless.BundledFonts();
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 300, Height = 120, Fonts = fonts });
        host.Settle();
        app.Tree.FocusById("search", 0);
        host.Type("abc");
        host.Key(Keys.Escape);
        host.Settle();
        await Assert.That(search.Text.Length).IsEqualTo(0);
        await Assert.That(app.Tree.FocusedEditor).IsSameReferenceAs(search);
        host.Key(Keys.Escape);
        host.Settle();
        await Assert.That(app.Tree.FocusedEditor).IsNull();

        app.Tree.FocusById("plain", 0);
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

    internal sealed class ComposerApp : App<PickMsg>
    {
        public readonly TextEditor Prompt = new() { Multiline = true };
        public readonly KeyState Pressed = new();
        public readonly List<int> Seen = [];

        protected override void Render()
        {
            using (Column(id: 1).Pad(20).Gap(8))
            {
                TextField(Prompt, "Message", id: 1).Width(300).OnKey(Pressed, new PickMsg(0));
                Button("After", new PickMsg(1), id: 2);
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

    internal sealed class RingApp : App<PickMsg>
    {
        public readonly TextEditor Ringed = new();
        public readonly TextEditor Plain = new();

        protected override void Render()
        {
            using (Column(id: 1).Pad(20).Gap(20))
            {
                TextField(Ringed, "Ringed", id: 1).Width(300);
                TextField(Plain, "Message", id: 2).Width(300).FocusRing(false);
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

    // A search field grown in a toolbar with a button after it, as an app port's: typing a long text widened the
    // field past its room, pushing the button on, and a field that is a group of its own (here its opacity) passed
    // its clip through to its text, drawn left of it as it scrolled to the caret.
    private sealed class ToolbarApp(TextEditor editor) : App<Msg>
    {
        protected override void Render()
        {
            Root.Fill(new ColorF(0, 0, 0, 1));
            using (Row(id: 1).Width(400).Gap(0))
            {
                Box(id: 1).Width(60).Height(30).Fill(new ColorF(0, 0, 1, 1));
                TextField(editor, id: 2, label: "Search").Grow().Opacity(0.95f);
                Box(id: 3, role: Role.Button, label: "Add").Width(80).Height(30);
            }
        }

        protected override void Update(UiContext ui, Msg message) { }
    }

    [Test]
    public async Task ALongTextNeitherWidensAFieldNorIsDrawnPastIt()
    {
        var editor = new TextEditor();
        using FontLibrary fonts = Headless.BundledFonts();
        using var host = new HeadlessHost(
            new ToolbarApp(editor),
            new HeadlessOptions { Width = 420, Height = 60, Fonts = fonts });
        host.Settle();
        float empty = host.Find("Search", Role.TextField).Bounds.Width;
        host.Click("Search", Role.TextField);
        host.Type(new string('a', 120));
        host.Settle();
        host.PointerDown(30, 50);
        host.PointerUp(30, 50);
        host.Settle();

        await Assert.That(host.Find("Search", Role.TextField).Bounds.Width).IsEqualTo(empty);
        await Assert.That(host.Find("Add", Role.Button).Bounds.Right).IsEqualTo(400f);
        RgbaImage shot = host.Capture();
        int drawnOver = 0;
        for (int y = 2; y < 28; y++)
        {
            for (int x = 2; x < 58; x++)
            {
                if (shot.Pixel(x, y)[0] > 8)
                {
                    drawnOver++;
                }
            }
        }

        await Assert.That(drawnOver).IsEqualTo(0);
    }
}
