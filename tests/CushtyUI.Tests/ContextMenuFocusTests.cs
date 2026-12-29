using CushtyUI.Hosting;
using CushtyUI.Text.FreeType;

namespace CushtyUI.Tests;

// Where the keyboard is after a row's right-click menu, and after a dialog opened from it.
public partial class ContextMenuFocusTests
{
    private sealed partial class FilesApp : App
    {
        private readonly List<string> _files = ["Plan", "Budget", "Notes"];
        private string? _menuFor;
        private string? _askedAbout;

        protected override void Render()
        {
            using (Content("Files").Pad(16).Gap(12))
            {
                Button("New", CloseCommand);
                foreach (string file in _files)
                {
                    using (Row(id: file).OnClick(CloseCommand).OnContextMenu(OpenMenuCommand(file)).Label(file))
                    {
                        Text(file);
                    }
                }

                // Beside the rows, not in one: the focus isn't found from where the menu is.
                if (_menuFor is { } opened)
                {
                    using (ContextMenu(label: "File").OnDismiss(CloseCommand))
                    {
                        MenuItem("Remove...", AskCommand(opened));
                    }
                }

                if (_askedAbout is { } asked)
                {
                    using (Dialog().Width(300).OnDismiss(CloseCommand))
                    {
                        DialogTitle("Remove?");
                        Button("Cancel", CloseCommand);
                        Button("Remove", RemoveCommand(asked));
                    }
                }
            }
        }

        [Command]
        private void OpenMenu(string file) => _menuFor = file;

        [Command]
        private void Ask(string file)
        {
            _menuFor = null;
            _askedAbout = file;
        }

        [Command]
        private void Remove(string file)
        {
            _files.Remove(file);
            Close();
        }

        [Command]
        private void Close() => _menuFor = _askedAbout = null;
    }

    private static HeadlessHost Open(FontLibrary fonts)
    {
        var host = new HeadlessHost(new FilesApp(), new HeadlessOptions { Width = 400, Height = 400, Fonts = fonts });
        host.Settle();
        return host;
    }

    [Test]
    public async Task ADialogFromARightClickMenuGivesTheFocusBackToTheRow()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        using HeadlessHost host = Open(fonts);
        await Assert.That(host.Focused?.Name).IsNull();
        host.ContextClick("Budget");
        host.Click("Remove...", Role.MenuItem);
        host.Settle();
        await Assert.That(host.Focused?.Name).IsEqualTo("Cancel");
        host.Key(Keys.Escape);
        host.Settle();
        await Assert.That(host.Focused?.Name).IsEqualTo("Budget");
    }

    [Test]
    public async Task TheRowGoneTheFocusGoesToTheNext()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        using HeadlessHost host = Open(fonts);
        host.ContextClick("Budget");
        host.Click("Remove...", Role.MenuItem);
        host.Click("Remove", Role.Button);
        host.Settle();
        await Assert.That(host.Focused?.Name).IsEqualTo("Notes");
    }

    // A right click alone moves no focus.
    [Test]
    public async Task AMenuClosedWithNoDialogLeavesNothingFocused()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        using HeadlessHost host = Open(fonts);
        host.ContextClick("Budget");
        host.Key(Keys.Escape);
        host.Settle();
        await Assert.That(host.Focused?.Name).IsNull();
    }

    // A second right click, with the first menu still open, is what the dialog came from.
    [Test]
    public async Task ADialogGivesTheFocusToTheRowLastRightClicked()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        using HeadlessHost host = Open(fonts);
        host.ContextClick("Budget");
        host.ContextClick("Plan");
        host.Click("Remove...", Role.MenuItem);
        host.Key(Keys.Escape);
        host.Settle();
        await Assert.That(host.Focused?.Name).IsEqualTo("Plan");
    }

    // What had the focus before keeps it: a search being typed isn't lost to a right click on a result.
    [Test]
    public async Task WhatHadTheFocusBeforeHasItAfter()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        using HeadlessHost host = Open(fonts);
        host.Click("New", Role.Button);
        host.Settle();
        host.ContextClick("Budget");
        host.Click("Remove...", Role.MenuItem);
        host.Key(Keys.Escape);
        host.Settle();
        await Assert.That(host.Focused?.Name).IsEqualTo("New");
    }
}
