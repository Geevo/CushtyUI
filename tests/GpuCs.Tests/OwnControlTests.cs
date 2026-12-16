using GpuCs.Hosting;
using GpuCs.Platform;
using GpuCs.Text.FreeType;
using GpuCs.UI;

namespace GpuCs.Tests;

// A notice and a folding section as an app writes its own on the primitives, from the calls that put a control
// together: what its children see of it, putting them in order as it closes, its name and what its id focuses.
internal sealed class OwnControlApp : UiApp<ControlMsg>
{
    private static readonly object NoticeTag = new();
    private static readonly object CloseTag = new();
    public int Finalized, PagesOwn;
    public bool SeenInside, SeenOutside;

    protected override void Render()
    {
        Root.Fill(Colors.Background).Pad(16).Gap(8);
        Element<ControlMsg> notice = Box(id: "notice", role: Role.Status)
            .Direction(Axis.Row)
            .FillWidth()
            .Gap(8)
            .Tag(NoticeTag)
            .OnClose(Finalize)
            .OnClose((_, _) => PagesOwn += Finalized == PagesOwn ? 1 : 100); // before the control's own each render
        SeenOutside = ReferenceEquals(CurrentUi.Parent.Tag, NoticeTag);
        using (CurrentUi.Open(notice))
        {
            SeenInside = ReferenceEquals(CurrentUi.Parent.Tag, NoticeTag);
            Press("Close").Tag(CloseTag);
            Text("Two files weren't saved.", id: 1);
            Press("Retry");
        }

        using (Column(id: "section", label: "Section").Role(Role.Group))
        {
            Press("Before");
            Press("Head").MainPart();
        }
    }

    private void Finalize(Ui<ControlMsg> ui, Element<ControlMsg> notice)
    {
        Finalized++;
        Element<ControlMsg> close = notice.FirstChild!.Value;
        Element<ControlMsg> words = close.NextSibling!.Value;
        Element<ControlMsg> last = words.NextSibling!.Value;
        words.NamesParent().GrowUnlessSized();
        close.MoveAfter(last).MoveAfter(last); // a second time changes nothing
    }

    private Element<ControlMsg> Press(string name) =>
        Box(id: name, role: Role.Button, label: name)
            .Size(80, 24)
            .Fill(Colors.Surface)
            .OnClick(new ControlMsg(1));

    protected override void Update(UiContext ctx, ControlMsg msg)
    {
        if (msg.Kind == 1)
        {
            Focus("section");
        }
    }
}

public class OwnControlTests
{
    [Test]
    public async Task AControlOrdersItsChildrenAndIsNamedAndFocusedThroughThem()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new OwnControlApp();
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 500, Height = 200, Fonts = fonts });
        host.Settle();
        await Assert.That(app.SeenInside).IsTrue();
        await Assert.That(app.SeenOutside).IsFalse();
        await Assert.That(app.PagesOwn).IsEqualTo(app.Finalized);

        RectF notice = host.Find("Two files weren't saved.", Role.Status).Bounds;
        RectF words = host.Find("Two files weren't saved.", Role.Text).Bounds;
        RectF retry = host.Find("Retry").Bounds;
        RectF close = host.Find("Close").Bounds;
        await Assert.That(words.X).IsEqualTo(notice.X);
        await Assert.That(retry.X).IsEqualTo(words.Right + 8);
        await Assert.That(close.X).IsEqualTo(retry.Right + 8);
        await Assert.That(close.Right).IsEqualTo(notice.Right);

        host.Click("Close");
        await Assert.That(host.Find("Head").Is(SemanticState.Focused)).IsTrue();
    }
}
