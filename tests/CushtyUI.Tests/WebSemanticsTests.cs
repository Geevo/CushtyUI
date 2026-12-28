using System.Buffers.Binary;
using System.Text.Json;
using CushtyUI.Web;

namespace CushtyUI.Tests;

// The web host's screen-reader bridge: the semantic tree mirrored into the page as DOM elements (WebSemantics), read
// here as the page would read the messages, and driven through the actions the page's DOM sends back.
public class WebSemanticsTests
{
    private static JsonElement Node(JsonElement update, int id)
    {
        foreach (JsonElement node in update.GetProperty("nodes").EnumerateArray())
        {
            if (node.GetProperty("i").GetInt32() == id)
            {
                return node;
            }
        }

        throw new InvalidOperationException($"no node {id} in {update}");
    }

    private static int IdOf(JsonElement update, string name, string role)
    {
        foreach (JsonElement node in update.GetProperty("nodes").EnumerateArray())
        {
            bool hasRole = node.TryGetProperty("r", out JsonElement nodeRole);
            bool roleMatches = hasRole ? nodeRole.GetString() == role : role == "";
            if (node.GetProperty("n").GetString() == name && roleMatches)
            {
                return node.GetProperty("i").GetInt32();
            }
        }

        throw new InvalidOperationException($"no {role} \"{name}\" in {update}");
    }

    private static JsonElement Last(FakeWebBridge bridge) =>
        JsonDocument.Parse(bridge.SemanticUpdates[^1]).RootElement;

    private static void Frame(WebAppHost host, FakeWebBridge bridge)
    {
        bridge.Clock += 1.0 / 60;
        host.OnFrame(bridge.Clock);
    }

    // The first frame sends every element with its role, name, value and state; after that each change sends only
    // what changed, and actions from the DOM (a click, a focus, typing, a value set) reach the app as the desktop
    // bridges' do. A frame where nothing changed sends nothing and, measured under NativeAOT, allocates nothing.
    [Test, NotInParallel] // allocation counters
    public async Task TheTreeIsMirroredAndOnlyChangesAreSent()
    {
        var bridge = new FakeWebBridge { MirrorsSemantics = true };
        var app = new SettingsApp();
        using var host = new WebAppHost(app, bridge, 320, 400, scale: 1f, darkMode: true);
        Frame(host, bridge);
        Frame(host, bridge);

        await Assert.That(host.Semantics).IsNotNull();
        JsonElement first = JsonDocument.Parse(bridge.SemanticUpdates[0]).RootElement;
        int wifi = IdOf(first, "Wi-Fi", "checkbox");
        int dark = IdOf(first, "Dark mode", "switch");
        int volume = IdOf(first, "Volume", "slider");
        int name = IdOf(first, "Your name", "");
        await Assert.That(Node(first, wifi).GetProperty("s").GetUInt32() & (uint)SemanticState.Checked)
            .IsEqualTo((uint)SemanticState.Checked);
        await Assert.That(Node(first, dark).GetProperty("s").GetUInt32() & (uint)SemanticState.Checked).IsEqualTo(0u);
        await Assert.That(Node(first, volume).GetProperty("t").GetString()).IsEqualTo("range");
        await Assert.That(Node(first, volume).GetProperty("nu").GetDouble()).IsEqualTo(35);
        await Assert.That(Node(first, volume).GetProperty("hi").GetDouble()).IsEqualTo(100);
        await Assert.That(Node(first, name).GetProperty("t").GetString()).IsEqualTo("input");
        await Assert.That(Node(first, wifi).GetProperty("w").GetDouble()).IsGreaterThan(0);
        await Assert.That(first.TryGetProperty("order", out JsonElement order)).IsTrue();
        await Assert.That(order.GetArrayLength()).IsEqualTo(2 * host.Semantics!.Count);

        // A click from the DOM toggles the checkbox; the page hears that one element again, and not the order.
        int sent = bridge.SemanticUpdates.Count;
        host.OnSemanticAction((int)SemanticAction.Activate, wifi, 0, 0, 0, "");
        Frame(host, bridge);
        await Assert.That(app.Wifi).IsFalse();
        await Assert.That(bridge.SemanticUpdates.Count).IsEqualTo(sent + 1);
        JsonElement toggled = Last(bridge);
        await Assert.That(Node(toggled, wifi).GetProperty("s").GetUInt32() & (uint)SemanticState.Checked)
            .IsEqualTo(0u);
        await Assert.That(toggled.GetProperty("nodes").GetArrayLength()).IsLessThanOrEqualTo(2);
        await Assert.That(toggled.TryGetProperty("order", out _)).IsFalse();
        await Assert.That(toggled.TryGetProperty("removed", out _)).IsFalse();

        // Focus moved from the DOM is the app's, and the page is told where it is.
        host.OnSemanticAction((int)SemanticAction.Focus, name, 0, 0, 0, "");
        Frame(host, bridge);
        await Assert.That(Last(bridge).GetProperty("focus").GetInt32()).IsEqualTo(name);

        // Typed into the DOM field: the characters that changed, as one edit, come back as its value and caret.
        host.OnSemanticAction((int)SemanticAction.ReplaceText, name, 0, 0, 0, "Ada");
        Frame(host, bridge);
        await Assert.That(app.Name.Text.ToString()).IsEqualTo("Ada");
        JsonElement typed = Node(Last(bridge), name);
        await Assert.That(typed.GetProperty("v").GetString()).IsEqualTo("Ada");
        await Assert.That(typed.GetProperty("c").GetInt32()).IsEqualTo(3);

        // A slider's value set from the DOM.
        host.OnSemanticAction((int)SemanticAction.SetValue, volume, 60, 0, 0, "");
        Frame(host, bridge);
        await Assert.That(app.Volume.Value).IsEqualTo(60f);
        await Assert.That(Node(Last(bridge), volume).GetProperty("nu").GetDouble()).IsEqualTo(60);

        // Nothing changed: nothing is sent, and publishing allocates nothing.
        Frame(host, bridge);
        Frame(host, bridge);
        sent = bridge.SemanticUpdates.Count;
        int moves = bridge.SemanticMoves.Count;
        int updates = host.Semantics.Updates;
        long worst = 0;
        for (int round = 0; round < 20; round++)
        {
            long before = GC.GetAllocatedBytesForCurrentThread();
            host.Semantics.Publish();
            worst = Math.Max(worst, GC.GetAllocatedBytesForCurrentThread() - before);
        }

        await Assert.That(bridge.SemanticUpdates.Count).IsEqualTo(sent);
        await Assert.That(bridge.SemanticMoves.Count).IsEqualTo(moves);
        await Assert.That(host.Semantics.Updates).IsEqualTo(updates);
        await Allocations.AssertNone(worst);
    }

    [Test]
    public async Task AMenusChoiceIsARadioItemOfTheMenu() =>
        await Assert.That(WebSemantics.AriaRole(Role.RadioMenuItem)).IsEqualTo("menuitemradio");

    // Scrolling moves elements without the tree describing itself differently: their new bounds are sent on their own,
    // the rows scrolled out of the list's clip too, so the page's elements stay over what is drawn.
    [Test]
    public async Task ScrolledElementsAreMovedWithoutDescribingTheTreeAgain()
    {
        var bridge = new FakeWebBridge { MirrorsSemantics = true };
        var app = new SceneApp(ui =>
        {
            using (ui.Column().Id(1).Width(200).Height(120).Scroll())
            {
                for (int row = 0; row < 12; row++)
                {
                    ui.Button("Row", Msg.Toggle).Id(row).Height(30);
                }
            }
        });
        using var host = new WebAppHost(app, bridge, 320, 400, scale: 1f, darkMode: true);
        Frame(host, bridge);
        Frame(host, bridge);
        JsonElement first = JsonDocument.Parse(bridge.SemanticUpdates[0]).RootElement;
        int firstRow = -1;
        double firstY = 0;
        foreach (JsonElement node in first.GetProperty("nodes").EnumerateArray())
        {
            if (node.TryGetProperty("r", out JsonElement role) && role.GetString() == "button")
            {
                firstRow = node.GetProperty("i").GetInt32();
                firstY = node.GetProperty("y").GetDouble();
                break;
            }
        }

        int updates = host.Semantics!.Updates;
        host.OnWheel(50, 50, 0, 90, default);
        for (int frame = 0; frame < 90; frame++)
        {
            Frame(host, bridge);
        }

        float movedTo = float.NaN;
        foreach (byte[] batch in bridge.SemanticMoves)
        {
            for (int at = 0; at + 20 <= batch.Length; at += 20)
            {
                if (BinaryPrimitives.ReadInt32LittleEndian(batch.AsSpan(at)) == firstRow)
                {
                    movedTo = BinaryPrimitives.ReadSingleLittleEndian(batch.AsSpan(at + 8));
                }
            }
        }

        // The first row went up by the scroll, out of the list's clip, and the tree wasn't described for it.
        await Assert.That(bridge.SemanticMoves.Count).IsGreaterThan(0);
        await Assert.That((double)movedTo).IsLessThan(firstY - 30);
        await Assert.That(host.Semantics.Updates).IsLessThanOrEqualTo(updates + 1);
    }
}
