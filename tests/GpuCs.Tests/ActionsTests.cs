using GpuCs.Desktop;
using GpuCs.Platform;
using GpuCs.Text;
using GpuCs.UI;

namespace GpuCs.Tests;

// A page whose elements do something on a click, a key, a right click and a drop, for the actions command.
internal sealed partial class ActionsApp : ComponentApp
{
    private readonly TextEditor _note = new();

    [Command]
    private void Save()
    {
    }

    [Command]
    private void Close()
    {
    }

    [Command]
    private void Remove()
    {
    }

    [Command]
    private void Menu()
    {
    }

    [Command]
    private void Check()
    {
    }

    protected override void Render()
    {
        using (Column(role: Role.Dialog, label: "Edit").Pad(16).Gap(8).OnKey(Keys.Escape, CloseCommand))
        {
            Button("Save", SaveCommand).Shortcut(Keys.S, KeyModifiers.Ctrl);
            using (Row(role: Role.ListItem, label: "Invoice").Pad(8)
                .OnClick(SaveCommand)
                .OnKey(Keys.Delete, RemoveCommand)
                .OnKey(Keys.Enter, SaveCommand)
                .OnContextMenu(MenuCommand))
            {
                Text("Invoice");
            }

            Checkbox("Paid", false, CheckCommand);
            TextField(_note, "Note", label: "Note").Width(200).ReadOnly();
            Button("Sent", SaveCommand).Disabled();
            Text("Just words");
        }
    }
}

public class ActionsTests
{
    // An agent can't see what a page does when used, only try it or read the code: `actions` says, for an element,
    // each click, key, menu and drop, the command it runs and the line that set it up, the keys of what it's in after.
    [Test]
    public async Task ActionsSaysWhatAnElementDoesAndWhere()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        using var host = new HeadlessHost(
            new ActionsApp(),
            new HeadlessOptions { Width = 400, Height = 360, Fonts = fonts, Render = false });
        host.Settle();

        string Actions(string target)
        {
            var output = new StringWriter();
            HeadlessScript.Execute(host, new StringReader($"actions {target}\n"), output, interactive: false);
            string[] lines = output.ToString().Split('\n', StringSplitOptions.TrimEntries);
            // what an element does, each line's place in the file left out (a line number moves as the test changes)
            return string.Join(
                " | ",
                lines.Where(line => line.Length > 0 && !line.StartsWith('>') && line != "ok"
                    && !line.StartsWith("button", StringComparison.Ordinal)
                    && !line.Contains('[', StringComparison.Ordinal))
                    .Select(line => line.Split("  :")[0]));
        }

        await Assert.That(Actions("\"Save\" button"))
            .IsEqualTo("click, Space or Enter → ActionsApp.Save | Ctrl+S anywhere → ActionsApp.Save"
                + " | Escape inside → ActionsApp.Close");
        await Assert.That(Actions("\"Invoice\" listitem"))
            .IsEqualTo("click, Space or Enter → ActionsApp.Save | Delete → ActionsApp.Remove"
                + " | Enter → ActionsApp.Save | right-click, Menu or Shift+F10 → ActionsApp.Menu"
                + " | Escape inside → ActionsApp.Close");
        await Assert.That(Actions("\"Paid\" checkbox")).StartsWith("click or Space → ActionsApp.Check");
        await Assert.That(Actions("\"Note\" textfield"))
            .StartsWith("selecting and copying its text (read-only)");
        await Assert.That(Actions("\"Sent\" button")).IsEqualTo("nothing: it's disabled");
        await Assert.That(Actions("\"Just words\"")).IsEqualTo("Escape inside → ActionsApp.Close");
    }
}
