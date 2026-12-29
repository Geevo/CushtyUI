using CushtyUI.Hosting;
using CushtyUI.Platform;
using CushtyUI.Text.FreeType;

namespace CushtyUI.Tests;

/// <summary>A board dragged with the middle or right button, pressed on what lies on it.</summary>
public class DragPastControlsTests
{
    private enum Act { Pan, Slide, Click, Middle, Menu }

    private sealed class BoardApp : App<Act>
    {
        public readonly PointerDrag Pan = new(PointerButton.Middle, PointerButton.Right);
        public readonly PointerDrag Slide = new();
        public readonly List<Act> Heard = [];

        protected override void Render()
        {
            using (Column(id: 1, label: "Board").Size(400, 400).OnDrag(Pan, Act.Pan))
            {
                Button("Save", Act.Click);
                Button("Off", Act.Click).Disabled();
                Box(label: "Card", role: Role.Image).Size(80, 40).OnDrag(Slide, Act.Slide);
                Box(label: "Note", role: Role.Image).Size(80, 40).Draggable(7);
                Box(label: "Tab", role: Role.Image).Size(80, 40).OnMiddleClick(Act.Middle);
                Box(label: "File", role: Role.Image).Size(80, 40).OnContextMenu(Act.Menu);
            }
        }

        protected override void Update(UiContext ui, Act message) => Heard.Add(message);
    }

    [Test]
    [Arguments("Save", PointerButton.Middle, true)]
    [Arguments("Save", PointerButton.Right, true)]
    [Arguments("Off", PointerButton.Middle, true)]
    [Arguments("Card", PointerButton.Middle, true)]
    [Arguments("Card", PointerButton.Right, true)]
    [Arguments("Note", PointerButton.Middle, true)]
    [Arguments("Tab", PointerButton.Middle, false)]
    [Arguments("Tab", PointerButton.Right, true)]
    [Arguments("File", PointerButton.Middle, true)]
    [Arguments("File", PointerButton.Right, false)]
    [Arguments("Save", PointerButton.Left, false)]
    [Arguments("Off", PointerButton.Left, false)]
    [Arguments("Card", PointerButton.Left, false)]
    public async Task ABoardPansFromWhatHasNoUseForTheButton(string on, PointerButton button, bool pans)
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new BoardApp();
        using var host = new HeadlessHost(
            app,
            new HeadlessOptions { Width = 400, Height = 400, Fonts = fonts, Render = false });
        host.Settle();
        RectF bounds = host.Find(on).Bounds;
        var press = new PlatformEvent
        {
            Kind = PlatformEventKind.PointerDown,
            Button = button,
            X = bounds.X + 10,
            Y = bounds.Y + 10,
            Clicks = 1,
        };
        host.Post(press);
        host.Pump();
        await Assert.That(app.Pan.Held).IsEqualTo(pans);

        host.Post(press with { Kind = PlatformEventKind.PointerUp });
        host.Pump();
        await Assert.That(app.Pan.Held).IsFalse();
        bool ownUse = app.Heard.Exists(act => act != Act.Pan);
        await Assert.That(ownUse).IsEqualTo(!pans && on != "Off");
    }
}
