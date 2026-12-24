using CushtyUI.Platform.Linux;

namespace CushtyUI.Tests;

// The engine's context menu commands on Linux, as the app's menu shows them.
public class LinuxWebMenuTests
{
    [Test]
    public async Task GtkMnemonicsAreDropped()
    {
        await Assert.That(LinuxWebView.WithoutMnemonic("Open Link in New _Window"))
            .IsEqualTo("Open Link in New Window");
        await Assert.That(LinuxWebView.WithoutMnemonic("Save__As _Copy")).IsEqualTo("Save_As Copy");
    }

    [Test]
    public async Task CommandsAreNamedAsOnTheOtherEngines()
    {
        await Assert.That(LinuxWebView.MenuWords(14)?.Name).IsEqualTo("copy");
        await Assert.That(LinuxWebView.MenuWords(4)?.Name).IsEqualTo("copyLinkLocation");
        await Assert.That(LinuxWebView.MenuWords(6)?.Name).IsEqualTo("saveImageAs");
    }

    [Test]
    public async Task OnesTheViewCantRunAreLeftOut()
    {
        await Assert.That(LinuxWebView.MenuWords(21)).IsNull(); // a spelling guess
        await Assert.That(LinuxWebView.MenuWords(31)).IsNull(); // the inspector
        await Assert.That(LinuxWebView.MenuWords(39)).IsNull(); // play
    }
}
