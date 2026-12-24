using CushtyUI.Compositing;
using CushtyUI.Hosting;
using CushtyUI.Platform;
using CushtyUI.Text;
using CushtyUI.Text.FreeType;

namespace CushtyUI.Tests;

// A letter the app picks with the arrows, a button held down or by typing it: a field of the app's own.
internal sealed class LetterState : ControlState, IValueSource
{
    public readonly TextEditor Editor = new(4);

    public LetterState() => Editor.SetText("A");

    public int Reads { get; private set; }

    public double Value => Editor.Text.IsEmpty ? 0 : Editor.Text[0] - 'A';

    public double Minimum => 0;

    public double Maximum => 25;

    public double Step => 1;

    private void Move(double to)
    {
        Editor.SetText(((char)('A' + Math.Clamp(to, Minimum, Maximum))).ToString());
        Send();
    }

    protected override bool OnKey(int key, KeyModifiers modifiers)
    {
        if (key != Keys.Up)
        {
            return false;
        }

        Move(Value + 1);
        return true;
    }

    protected override void OnFocus() => Reads += Focused ? 0 : 1;

    protected override bool OnPress(int part)
    {
        FocusMainPart();
        Move(Value + part);
        Due = Now + 0.5;
        return true;
    }

    protected override void OnTimer()
    {
        Move(Value + Held!.Value);
        Due = Now + 0.1;
    }

    protected override void OnRelease() => Due = double.PositiveInfinity;

    protected override bool OnSetValue(double value)
    {
        Move(value);
        return true;
    }
}

internal sealed class LetterApp : UiApp<ControlMsg>
{
    public readonly LetterState Letter = new();
    public readonly TextEditor Filter = new(16);
    public int Sent;
    public int Edits;
    public string? Wrong;

    protected override void Render()
    {
        Root.Pad(20).Gap(10);
        using (Row(id: "letter").Width(200).Height(40).Control(Letter, new ControlMsg(1)).Label("Letter").Error(Wrong))
        {
            TextField(Letter.Editor, id: 1).Grow().MainPart().Value(Letter);
            Box(id: 2, role: Role.Button, label: "Next").Size(40, 40).ClickPart(2);
        }

        TextField(Filter, id: "filter", label: "Filter").EscapeClears().OnChange(new ControlMsg(2));
        Button("Away", new ControlMsg(3));
    }

    private void Button(string name, ControlMsg click) =>
        Box(id: name, role: Role.Button, label: name).Size(60, 30).OnClick(click);

    protected override void Update(UiContext ctx, ControlMsg msg)
    {
        Sent += msg.Kind == 1 ? 1 : 0;
        Edits += msg.Kind == 2 ? 1 : 0;
    }
}

// A shirt's size, picked from a popup the control opens, moves through and closes itself.
internal sealed class ShirtState : ControlState, IValueSource
{
    public static readonly string[] Sizes = ["Small", "Medium", "Large"];
    public const int Opener = -1;

    public bool IsOpen { get; private set; }

    public int Picked { get; private set; }

    double IValueSource.Value => double.NaN;

    double IValueSource.Minimum => 0;

    double IValueSource.Maximum => 0;

    double IValueSource.Step => 0;

    string IValueSource.ValueText => Sizes[Picked];

    protected override void OnClick(int part)
    {
        if (part == Opener)
        {
            IsOpen = true;
            Redraw();
            return;
        }

        if (FocusedPart == part)
        {
            FocusMainPart();
        }

        IsOpen = false;
        Picked = part;
        Send();
    }

    protected override void OnOpened() => FocusPart(Picked);

    protected override void OnDismiss()
    {
        IsOpen = false;
        Redraw();
    }

    protected override bool OnKey(int key, KeyModifiers modifiers)
    {
        if (!IsOpen || key != Keys.Down || FocusedPart is not { } at)
        {
            return false;
        }

        FocusPart(Math.Min(at + 1, Sizes.Length - 1));
        return true;
    }
}

internal sealed class ShirtApp : UiApp<ControlMsg>
{
    public readonly ShirtState Shirt = new();
    public int Sent;

    protected override void Render()
    {
        Root.Pad(20).Gap(10);
        Element<ControlMsg> field = Box(id: "shirt", role: Role.ComboBox, label: "Shirt")
            .Size(120, 30)
            .Control(Shirt, new ControlMsg(1))
            .OnClick()
            .ClickPart(ShirtState.Opener)
            .Value(Shirt)
            .Expanded(Shirt.IsOpen);
        using (Within(field))
        {
            if (Shirt.IsOpen)
            {
                using (Popup(id: 1, role: Role.ListBox, label: "Sizes").ControlPopup())
                {
                    for (int size = 0; size < ShirtState.Sizes.Length; size++)
                    {
                        Text(ShirtState.Sizes[size], id: size, role: Role.Option).Pad(6).OnClick().ClickPart(size);
                    }
                }
            }
        }
    }

    protected override void Update(UiContext ctx, ControlMsg msg) => Sent++;
}

// A field that finds one of many numbered rooms: its list follows the keys, and the text keeps the focus.
internal sealed class RoomState : ControlState
{
    public const int Rooms = 200;

    public readonly TextEditor Editor = new();

    public bool IsOpen { get; private set; }

    public int At { get; private set; }

    public int Edits { get; private set; }

    // A slash is never a part of a room: it opens the list instead.
    protected override bool OnTyping(ReadOnlySpan<char> text)
    {
        if (text is not "/")
        {
            return false;
        }

        IsOpen = true;
        Redraw();
        return true;
    }

    protected override void OnEdited() => Edits++;

    protected override void OnPressOutside()
    {
        IsOpen = false;
        Redraw();
    }

    protected override bool OnExpand(int? part, bool expand)
    {
        IsOpen = expand;
        Redraw();
        return true;
    }

    protected override bool OnKey(int key, KeyModifiers modifiers)
    {
        switch (key)
        {
            case Keys.End:
                At = Rooms - 1;
                RevealRow(At);
                Redraw();
                return true;
            case Keys.Home:
                At = 0;
                ScrollToTop();
                Redraw();
                return true;
            default:
                return false;
        }
    }

    protected override bool OnPress(int part)
    {
        At = part;
        Send(new ControlMsg(100 + part));
        return true;
    }
}

internal sealed class RoomApp : UiApp<ControlMsg>
{
    public readonly RoomState Room = new();
    public readonly List<ControlMsg> Sent = [];

    protected override void Render()
    {
        Root.Pad(20).Gap(10);
        Element<ControlMsg> box = Box(id: "room", role: Role.ComboBox, label: "Room")
            .Size(200, 30)
            .Control(Room, new ControlMsg(1))
            .Expanded(Room.IsOpen);
        using (Within(box))
        {
            TextField(Room.Editor).MainPart();
            if (Room.IsOpen)
            {
                using (Popup(id: 1, role: Role.ListBox, label: "Rooms"))
                {
                    Container<ControlMsg> list = Column(id: 1).Size(180, 100).Virtualize(RoomState.Rooms, 20);
                    using (list)
                    {
                        foreach (int row in list.RowsOnScreen)
                        {
                            Text($"Room {row}", id: row, role: Role.Option).Height(20).OnClick().ClickPart(row);
                        }
                    }
                }
            }
        }
    }

    protected override void Update(UiContext ctx, ControlMsg msg) => Sent.Add(msg);
}

// Up and Down turn it, where the page hasn't bound them.
internal sealed class DialState : ControlState
{
    public int Turned { get; private set; }

    protected override bool OnUnusedKey(int key, KeyModifiers modifiers)
    {
        if (key is not (Keys.Up or Keys.Down))
        {
            return false;
        }

        Turned += key == Keys.Up ? 1 : -1;
        return true;
    }
}

internal sealed class DialApp : UiApp<ControlMsg>
{
    public readonly DialState Dial = new();
    public int Downs;

    protected override void Render()
    {
        using (Column(id: 1).Pad(20).OnKey(Keys.Down, new ControlMsg(1)))
        {
            Box(id: "dial", role: Role.Button, label: "Dial")
                .Size(60, 60)
                .Control(Dial, default)
                .OnClick()
                .FocusOnPress(false);
        }
    }

    protected override void Update(UiContext ctx, ControlMsg msg) => Downs++;
}

// A checker of the app's own, with no dictionary: the words a house style leaves out.
internal sealed class HouseStyle : ISpellChecker
{
    public string Banned = "synergy";
    private Action? _changed;

    public event Action? Changed
    {
        add => _changed += value;
        remove => _changed -= value;
    }

    public bool IsHeard => _changed != null;
    public int Version { get; private set; }
    public ReadOnlySpan<char> WordChars => "-";
    public bool Check(ReadOnlySpan<char> word) => !word.SequenceEqual(Banned);
    public string[] Suggest(ReadOnlySpan<char> word, int max = 5) => ["teamwork"];

    public void Ban(string word)
    {
        Banned = word;
        Version++;
        _changed?.Invoke();
    }
}

internal sealed class MemoApp : UiApp<ControlMsg>
{
    public readonly TextEditor Memo = new(64);

    protected override void Render()
    {
        Root.Pad(20);
        TextField(Memo, id: "memo", label: "Memo").Width(300).Spellcheck();
    }

    protected override void Update(UiContext ctx, ControlMsg msg)
    {
    }
}

public class OwnFieldTests
{
    [Test]
    public async Task AControlHasTheKeysThePageLeaves()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new DialApp();
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 400, Height = 300, Fonts = fonts });
        host.Settle();
        host.Click("Dial", Role.Button);
        await Assert.That(host.Find("Dial", Role.Button).Is(SemanticState.Focused)).IsFalse();

        host.Focus("Dial", Role.Button);
        host.Key(Keys.Up);
        host.Key(Keys.Down); // the page's
        host.Settle();
        await Assert.That(app.Dial.Turned).IsEqualTo(1);
        await Assert.That(app.Downs).IsEqualTo(1);
    }

    [Test]
    public async Task AControlFindsInAListOfItsOwnAsItIsTypedIn()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new RoomApp();
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 400, Height = 300, Fonts = fonts });
        host.Settle();

        // The slash is the control's, the letter the text's.
        host.Focus("Room", Role.TextField);
        host.Type("/");
        host.Settle();
        await Assert.That(app.Room.IsOpen).IsTrue();
        await Assert.That(app.Room.Edits).IsEqualTo(0);
        host.Type("7");
        host.Settle();
        await Assert.That(app.Room.Edits).IsEqualTo(1);
        await Assert.That(app.Room.Editor.Text.ToString()).IsEqualTo("7");

        // The keys scroll the list, whose rows are made as they show.
        host.Key(Keys.End);
        host.Settle();
        await Assert.That(host.Find("Room 199", Role.Option).Name).IsEqualTo("Room 199");
        host.Key(Keys.Home);
        host.Settle();

        // A press on one sends a message of its own, once, and the text keeps the focus.
        host.Click("Room 2", Role.Option);
        host.Settle();
        await Assert.That(app.Sent.Count).IsEqualTo(1);
        await Assert.That(app.Sent[0]).IsEqualTo(new ControlMsg(102));
        await Assert.That(host.Find("Room", Role.TextField).Is(SemanticState.Focused)).IsTrue();

        host.Click(390, 290);
        host.Settle();
        await Assert.That(app.Room.IsOpen).IsFalse();
    }

    [Test]
    public async Task AControlOpensMovesThroughAndClosesAPopupOfItsOwn()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new ShirtApp();
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 400, Height = 300, Fonts = fonts });
        host.Settle();
        await Assert.That(host.Find("Shirt", Role.ComboBox).Value).IsEqualTo("Small");

        // Opened: the focus goes to the size picked, and the keys are the control's.
        host.Focus("Shirt", Role.ComboBox);
        host.Key(Keys.Enter);
        host.Settle();
        await Assert.That(host.Find("Small", Role.Option).Is(SemanticState.Focused)).IsTrue();
        host.Key(Keys.Down);
        await Assert.That(host.Find("Medium", Role.Option).Is(SemanticState.Focused)).IsTrue();

        // Escape closes it with the focus back on the control; opening and closing it sent nothing.
        host.Key(Keys.Escape);
        host.Settle();
        await Assert.That(app.Shirt.IsOpen).IsFalse();
        await Assert.That(host.Find("Shirt", Role.ComboBox).Is(SemanticState.Focused)).IsTrue();
        await Assert.That(app.Sent).IsEqualTo(0);

        // A press outside closes it too, and a click on a size picks it.
        host.Click("Shirt", Role.ComboBox);
        host.Settle();
        host.Click(390, 290);
        host.Settle();
        await Assert.That(app.Shirt.IsOpen).IsFalse();
        host.Click("Shirt", Role.ComboBox);
        host.Settle();
        host.Click("Large", Role.Option);
        host.Settle();
        await Assert.That(app.Shirt.IsOpen).IsFalse();
        await Assert.That(app.Sent).IsEqualTo(1);
        await Assert.That(host.Find("Shirt", Role.ComboBox).Value).IsEqualTo("Large");
    }

    private static HeadlessHost Open(LetterApp app, FontLibrary fonts)
    {
        var host = new HeadlessHost(app, new HeadlessOptions { Width = 400, Height = 300, Fonts = fonts });
        host.Settle();
        return host;
    }

    [Test]
    public async Task AFieldOfTheAppsOwnTakesKeysBeforeItsTextAndReadsItWhenLeft()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new LetterApp();
        using HeadlessHost host = Open(app, fonts);

        // The box names its text, which has the value's range.
        SemanticNode text = host.Find("Letter", Role.TextField);
        await Assert.That(text.Value).IsEqualTo("A");
        await Assert.That(text.Max).IsEqualTo(25);

        host.Click("Letter", Role.TextField);
        host.Key(Keys.Up);
        host.Settle();
        await Assert.That(host.Find("Letter", Role.TextField).Value).IsEqualTo("B");
        await Assert.That(app.Sent).IsEqualTo(1);
        await Assert.That(app.Letter.Reads).IsEqualTo(0);
        app.Wrong = "Not a letter";
        host.Click("Away");
        host.Settle();
        await Assert.That(app.Letter.Reads).IsEqualTo(1);
        await Assert.That(host.Find("Letter", Role.TextField).Is(SemanticState.Invalid)).IsTrue();
    }

    [Test]
    public async Task APartHeldDownRepeatsWithTheFocusInTheText()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new LetterApp();
        using HeadlessHost host = Open(app, fonts);
        RectF next = host.Find("Next").Bounds;
        host.PointerDown(next.X + 5, next.Y + 5);
        await Assert.That(app.Sent).IsEqualTo(1);
        await Assert.That(host.Find("Letter", Role.TextField).Is(SemanticState.Focused)).IsTrue();
        host.Advance(0.65);
        int held = app.Sent;
        await Assert.That(held).IsGreaterThan(1);
        host.PointerUp(next.X + 5, next.Y + 5);
        host.Advance(1);
        await Assert.That(app.Sent).IsEqualTo(held);
    }

    [Test]
    public async Task ACheckerOfTheAppsOwnMarksItsWordsAndSaysWhenTheyChange()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var style = new HouseStyle();
        var app = new MemoApp { Spelling = style };
        app.Memo.Insert("our synergy and leverage");
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 400, Height = 100, Fonts = fonts });
        host.Settle();
        await Assert.That(app.Memo.SpellingAt(5)?.Word).IsEqualTo("synergy");
        await Assert.That(host.Compositor.CountRects(CommandKind.SpellRect)).IsEqualTo(1);

        // The window hears a checker of any kind, and stops when it's given another.
        await Assert.That(style.IsHeard).IsTrue();
        style.Ban("leverage");
        host.Settle();
        await Assert.That(app.Memo.SpellingAt(5)).IsNull();
        await Assert.That(app.Memo.SpellingAt(17)?.Word).IsEqualTo("leverage");
        app.Spelling = null;
        await Assert.That(style.IsHeard).IsFalse();
        host.Settle();
        await Assert.That(host.Compositor.CountRects(CommandKind.SpellRect)).IsEqualTo(0);
    }

    [Test]
    public async Task EscapeEmptiesAFieldThatAsksForItThenLeavesIt()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new LetterApp();
        using HeadlessHost host = Open(app, fonts);
        host.Click("Filter");
        host.Type("ab");
        int typed = app.Edits;
        host.Key(Keys.Escape);
        await Assert.That(app.Filter.Text.Length).IsEqualTo(0);
        await Assert.That(app.Edits).IsEqualTo(typed + 1);
        await Assert.That(host.Find("Filter").Is(SemanticState.Focused)).IsTrue();
        host.Key(Keys.Escape);
        await Assert.That(host.Find("Filter").Is(SemanticState.Focused)).IsFalse();
    }
}
