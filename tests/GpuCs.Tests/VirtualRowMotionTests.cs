using GpuCs.Compositing;
using GpuCs.Desktop;
using GpuCs.Motion;
using GpuCs.Platform;
using GpuCs.Text;
using GpuCs.Text.FreeType;
using GpuCs.UI;
using SceneT = GpuCs.Scene.Scene;

namespace GpuCs.Tests;

/// <summary>A virtualised list's rows close up on a spring when one goes.</summary>
public class VirtualRowMotionTests
{
    private sealed class MailApp : UiApp<SMsg>
    {
        public readonly List<int> Ids = [.. Enumerable.Range(0, 200)];
        private static readonly string[] Names = [.. Enumerable.Range(0, 200).Select(mail => $"Mail {mail}")];
        protected override void Render(Ui<SMsg> ui)
        {
            using (ui.Column().Id(1).Width(300).Height(260).Pad(8))
            {
                ui.Button("Archive", new SMsg(Act.Save)).Id(1);
                using (var list = ui.Column().Id(2)
                    .Grow().Virtualize(Ids.Count, 40)
                    .Role(Role.List).Label("Mail"))
                {
                    VirtualWindow rows = list.RowsOnScreen;
                    for (int i = rows.First; i < rows.End; i++)
                    {
                        ui.Text(Names[Ids[i]]).Id(Ids[i]).Height(40).Role(Role.ListItem).Label(Names[Ids[i]]);
                    }
                }
            }
        }
        protected override void Update(UiContext ui, SMsg message) => Ids.RemoveAt(1);
    }

    [Test]
    public async Task RowsOfAVirtualisedListCloseUpOnASpringWithoutAnimate()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new MailApp();
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 400, Height = 300, Fonts = fonts });
        host.Settle();
        float before = host.Find("Mail 3", Role.ListItem).Bounds.Y;
        host.Click("Archive", Role.Button);
        host.Advance(1 / 60.0);
        host.Compositor.TryGetBounds(host.Find("Mail 3", Role.ListItem).VisualId, host.Now, out RectF mid);
        host.Settle();
        float after = host.Find("Mail 3", Role.ListItem).Bounds.Y;
        await Assert.That(after).IsEqualTo(before - 40).Within(0.5f);
        await Assert.That(mid.Y).IsGreaterThan(after + 2).And.IsLessThan(before);
    }
}
