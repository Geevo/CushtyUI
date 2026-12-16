using System.Text.Json;
using GpuCs.Hosting;
using GpuCs.Platform.Uia;
using GpuCs.Text;
using GpuCs.UI;
using GpuCs.Web;

namespace GpuCs.Tests;

// Porting a chat app, its sidebar, conversation and messages had only Group to be: a screen reader's list of landmarks
// was empty and each message read as a panel. The landmark roles reach UI Automation as its landmark types (main and
// navigation its own, a region a custom one named "region") and ARIA role, and the web as the ARIA role.
public class LandmarkTests
{
    private static void Page(Ui<Msg> ui)
    {
        using (ui.Row().Id(1).Grow())
        {
            using (ui.Column(id: 1, role: Role.Navigation, label: "Sessions").Width(120))
            {
                ui.Text("Fix the flaky test").Id(1);
            }

            using (ui.Column(id: 2, role: Role.Main, label: "Conversation").Grow())
            {
                using (ui.Column(id: 1, role: Role.Log, label: "Messages"))
                {
                    using (ui.Column(id: 1, role: Role.Article, label: "You"))
                    {
                        ui.Text("Why does it flake?").Id(1);
                    }
                }
            }

            using (ui.Column(id: 3, role: Role.Region, label: "Context").Width(120))
            {
                ui.Text("12% used").Id(1);
            }
        }
    }

    [Test]
    public async Task LandmarksReachUiAutomation()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new SceneApp(Page);
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 600, Height = 300, Fonts = fonts });
        host.Settle();
        using var bridge = new UiaBridge((ISemanticTree)host.WindowActions, host.WindowActions, _ => -1,
            static () => { });
        bridge.Refresh(force: true);
        UiaElement sessions = bridge.Element(IdOf(bridge, "Sessions", Role.Navigation));
        UiaElement conversation = bridge.Element(IdOf(bridge, "Conversation", Role.Main));
        UiaElement context = bridge.Element(IdOf(bridge, "Context", Role.Region));
        UiaElement messages = bridge.Element(IdOf(bridge, "Messages", Role.Log));
        UiaElement message = bridge.Element(IdOf(bridge, "You", Role.Article));

        const int LandmarkType = 30157;
        const int LocalizedLandmarkType = 30158;
        const int AriaRole = 30101;
        await Assert.That(sessions.GetPropertyValue(LandmarkType).As<int>()).IsEqualTo(80003);
        await Assert.That(conversation.GetPropertyValue(LandmarkType).As<int>()).IsEqualTo(80002);
        await Assert.That(context.GetPropertyValue(LandmarkType).As<int>()).IsEqualTo(80000);
        await Assert.That(context.GetPropertyValue(LocalizedLandmarkType).As<string>()).IsEqualTo("region");
        await Assert.That(messages.GetPropertyValue(AriaRole).As<string>()).IsEqualTo("log");
        await Assert.That(message.GetPropertyValue(AriaRole).As<string>()).IsEqualTo("article");
    }

    [Test]
    public async Task LandmarksReachTheWeb()
    {
        var bridge = new FakeWebBridge { MirrorsSemantics = true };
        var app = new SceneApp(Page);
        using var host = new WebAppHost(app, bridge, 600, 300, scale: 1f, darkMode: false);
        bridge.Clock += 1.0 / 60;
        host.OnFrame(bridge.Clock);
        bridge.Clock += 1.0 / 60;
        host.OnFrame(bridge.Clock);
        string first = bridge.SemanticUpdates[0];
        var roles = new Dictionary<string, string>();
        foreach (JsonElement node in JsonDocument.Parse(first).RootElement.GetProperty("nodes").EnumerateArray())
        {
            if (node.TryGetProperty("r", out JsonElement role))
            {
                roles[node.GetProperty("n").GetString()!] = role.GetString()!;
            }
        }

        await Assert.That(roles["Sessions"]).IsEqualTo("navigation");
        await Assert.That(roles["Conversation"]).IsEqualTo("main");
        await Assert.That(roles["Context"]).IsEqualTo("region");
        await Assert.That(roles["Messages"]).IsEqualTo("log");
        await Assert.That(roles["You"]).IsEqualTo("article");
    }

    private static int IdOf(UiaBridge bridge, string name, Role role)
    {
        SemanticNode[] nodes = bridge.Current.Nodes;
        int found = Array.FindIndex(nodes, node => node.Name == name && node.Role == role);
        return nodes[found].VisualId;
    }
}
