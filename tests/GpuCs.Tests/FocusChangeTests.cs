using GpuCs.Desktop;
using GpuCs.Platform;
using GpuCs.Text.FreeType;
using GpuCs.UI;

namespace GpuCs.Tests;

// OnFocusChange: a path field that closes back to its crumbs when the focus leaves it, by a click on the list or a
// Tab away, hears the focus come in and go out, and nothing as it moves between the field's own parts.
public class FocusChangeTests
{
    private sealed class PathApp : UiApp<SubMsg>
    {
        private readonly TextEditor _path = new("/docs/notes");
        private readonly TextEditor _filter = new();
        public bool Editing = true;
        public int Heard;
        public bool HeldLast;

        protected override void Render(Ui<SubMsg> ui)
        {
            ui.Root.AlignItems(Align.Start);
            if (Editing)
            {
                using (ui.Row(key: "path", gap: 8, onFocusChange: new SubMsg(1)))
                {
                    ui.TextField(_path).Key(1).Width(200).Label("Path");
                    ui.TextField(_filter).Key(2).Width(120).Label("Filter");
                }
            }
            else
            {
                ui.Text("docs / notes").Key("crumbs");
            }

            ui.Button(new SubMsg(2), "List").Key("list");
        }

        protected override void Update(UiContext ui, SubMsg message)
        {
            if (message.Act == 1)
            {
                Heard++;
                HeldLast = FocusIsIn("path");
                if (!HeldLast)
                {
                    Editing = false;
                }
            }
        }
    }

    [Test]
    public async Task TheFocusComingInAndGoingOutIsHeardOnceEach()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new PathApp();
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 600, Height = 200, Fonts = fonts });
        host.Settle();
        host.Click("Path", Role.TextField);
        host.Settle();
        await Assert.That(app.Heard).IsEqualTo(1);
        await Assert.That(app.HeldLast).IsTrue();

        // Tab to the filter, still inside: nothing.
        host.Key(Keys.Tab);
        host.Settle();
        await Assert.That(app.Heard).IsEqualTo(1);
        await Assert.That(app.FocusIsIn(2)).IsTrue();

        // A click on the list leaves it: heard, and the field closes back to its crumbs.
        host.Click("List", Role.Button);
        host.Settle();
        await Assert.That(app.Heard).IsEqualTo(2);
        await Assert.That(app.HeldLast).IsFalse();
        await Assert.That(app.Editing).IsFalse();
    }

    [Test]
    public async Task ATabAwayIsHeardToo()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new PathApp();
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 600, Height = 200, Fonts = fonts });
        host.Settle();
        app.Focus(2);
        host.Settle();
        await Assert.That(app.Heard).IsEqualTo(1);
        host.Key(Keys.Tab);
        host.Settle();
        await Assert.That(app.Heard).IsEqualTo(2);
        await Assert.That(app.Editing).IsFalse();
    }
}
