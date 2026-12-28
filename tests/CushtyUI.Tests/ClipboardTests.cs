using CushtyUI.Platform.Win32;
using CushtyUI.Text;

namespace CushtyUI.Tests;

internal sealed partial class CopyTextApp : App
{
    public readonly TextEditor Name = new("a word");
    private string _status = "";

    [Command]
    private void Copy() => _status = SetClipboard("words") ? "Copied" : "Couldn't copy";

    protected override void Render()
    {
        Button("Copy", CopyCommand);
        TextField(Name, "", id: "name", label: "Name");
        Text(_status);
    }
}

/// <summary>Copying says whether the system took it, and a cut it didn't take keeps the text.</summary>
public class ClipboardTests
{
    [Test]
    [Arguments(false, "Copied", "words")]
    [Arguments(true, "Couldn't copy", "before")]
    public async Task AnAppHearsWhetherItsTextWasCopied(bool refused, string status, string clipboard)
    {
        using FontLibrary fonts = Headless.BundledFonts();
        using HeadlessHost host = CommandTests.Open(new CopyTextApp(), fonts);
        host.Settle();
        host.TextInput.Clipboard = "before";
        host.TextInput.ClipboardRefuses = refused;
        host.Click("Copy", Role.Button);
        await Assert.That(host.Find(status, Role.Text)).IsNotNull();
        await Assert.That(host.TextInput.Clipboard).IsEqualTo(clipboard);
    }

    // The text went from the field and was nowhere to paste from.
    [Test]
    public async Task ACutTheClipboardRefusesKeepsTheText()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new CopyTextApp();
        using HeadlessHost host = CommandTests.Open(app, fonts);
        host.Settle();
        host.Focus("Name", Role.TextField);
        host.Key(Keys.A, KeyModifiers.Ctrl);
        host.TextInput.ClipboardRefuses = true;
        host.Key(Keys.X, KeyModifiers.Ctrl);
        await Assert.That(app.Name.Text.ToString()).IsEqualTo("a word");

        host.TextInput.ClipboardRefuses = false;
        host.Key(Keys.X, KeyModifiers.Ctrl);
        await Assert.That(app.Name.Text.ToString()).IsEqualTo("");
        await Assert.That(host.TextInput.Clipboard).IsEqualTo("a word");
    }

    // Another app may hold Windows' clipboard open, as a clipboard manager does a moment after each copy. A window on a
    // thread of its own stands for that app. What the person running the tests has copied must stay there, so nothing
    // is copied unless the clipboard is seen to be held first.
    [Test]
    public async Task WindowsClipboardHeldByAnotherTakesNothingAndSaysSo()
    {
        if (!OperatingSystem.IsWindows())
        {
            Skip.Test("Windows' clipboard");
        }

        using var held = new ManualResetEventSlim();
        using var done = new ManualResetEventSlim();
        var holder = new Thread(() => HoldClipboard(held, done));
        holder.Start();
        held.Wait();
        bool isHeld = Win32.OpenClipboard(0) == 0;
        if (!isHeld)
        {
            Win32.CloseClipboard();
        }

        bool taken = isHeld && Win32Clipboard.Set(0, "words", []);
        done.Set();
        holder.Join();
        await Assert.That(isHeld).IsTrue();
        await Assert.That(taken).IsFalse();
    }

    // Opens the clipboard for a window that is never shown, until done. With no window Windows takes it for the same
    // opener as the next with none, and lets that one in.
    private static unsafe void HoldClipboard(ManualResetEventSlim held, ManualResetEventSlim done)
    {
        const nint MessageOnly = -3;
        nint window;
        fixed (char* kind = "STATIC")
        {
            window = Win32.CreateWindowExW(0, (nint)kind, null, 0, 0, 0, 0, 0, MessageOnly, 0, 0, 0);
        }

        bool holds = Win32.OpenClipboard(window) != 0;
        held.Set();
        done.Wait();
        if (holds)
        {
            Win32.CloseClipboard();
        }

        Win32.DestroyWindow(window);
    }
}
