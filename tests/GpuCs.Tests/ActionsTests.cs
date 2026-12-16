using GpuCs.Hosting;
using GpuCs.Platform;
using GpuCs.Text;
using GpuCs.UI;

namespace GpuCs.Tests;

// A page whose elements do something on a click, a key, a right click and a drop, for the actions command.
internal sealed partial class ActionsApp : ComponentApp
{
    private readonly TextEditor _note = new();

    public ActionsApp() => _note.SetText(new string('a', 500));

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
            // what an element does, each line's file kept and its line left out (it moves as the test changes)
            return string.Join(
                " | ",
                lines.Where(line => line.Length > 0 && !line.StartsWith('>') && line != "ok"
                    && !line.Contains('[', StringComparison.Ordinal))
                    .Select(line => line.Split(".cs:")[0] + (line.Contains(".cs:") ? ".cs" : "")));
        }

        // each with the file that set it up: a page in partial classes has them in several
        const string In = "  tests/GpuCs.Tests/ActionsTests.cs";
        await Assert.That(Actions("\"Save\" button"))
            .IsEqualTo($"click, Space or Enter → ActionsApp.Save{In} | Ctrl+S anywhere → ActionsApp.Save{In}"
                + $" | Escape inside → ActionsApp.Close{In}");
        await Assert.That(Actions("\"Invoice\" listitem"))
            .IsEqualTo($"click, Space or Enter → ActionsApp.Save{In} | Delete → ActionsApp.Remove{In}"
                + $" | Enter → ActionsApp.Save{In} | right-click, Menu or Shift+F10 → ActionsApp.Menu{In}"
                + $" | Escape inside → ActionsApp.Close{In}");
        await Assert.That(Actions("\"Paid\" checkbox")).StartsWith($"click or Space → ActionsApp.Check{In}");
        await Assert.That(Actions("\"Note\" textfield"))
            .StartsWith($"selecting and copying its text (read-only){In}");
        await Assert.That(Actions("\"Sent\" button")).IsEqualTo($"nothing: it's disabled{In}");
        await Assert.That(Actions("\"Just words\"")).IsEqualTo($"Escape inside → ActionsApp.Close{In}");
    }

    // A README in a field made an element's line 18,722 characters long, before four lines of actions: a
    // value past 200 characters is cut, with its length, unless the command ends in full.
    [Test]
    public async Task ALongValueIsCutUnlessFull()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        using var host = new HeadlessHost(
            new ActionsApp(),
            new HeadlessOptions { Width = 400, Height = 360, Fonts = fonts, Render = false });
        host.Settle();

        string Run(string command)
        {
            var output = new StringWriter();
            HeadlessScript.Execute(host, new StringReader(command + "\n"), output, interactive: false);
            return output.ToString();
        }

        string cut = new string('a', 200) + "…\" (500 chars)";
        foreach (string command in (string[])["find \"Note\"", "actions \"Note\"", "dump"])
        {
            string output = Run(command);
            await Assert.That(output).Contains($"value=\"{cut}");
            await Assert.That(output).DoesNotContain(new string('a', 201));
        }

        string whole = $"value=\"{new string('a', 500)}\"";
        await Assert.That(Run("find \"Note\" full")).Contains(whole);
        await Assert.That(Run("actions \"Note\" textfield full")).Contains(whole);
        await Assert.That(Run("dump full")).Contains(whole);
    }
}
