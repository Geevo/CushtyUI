using GpuCs.Desktop;
using GpuCs.Platform;
using GpuCs.Text;
using GpuCs.Text.FreeType;
using GpuCs.UI;

namespace GpuCs.Tests;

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

public class OwnFieldTests
{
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
