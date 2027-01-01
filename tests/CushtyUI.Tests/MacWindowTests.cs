namespace CushtyUI.Tests;

/// <summary>What only a real window of AppKit's shows: what's let go of, and what ends the wait for an event.</summary>
[NotInParallel]
public sealed class MacWindowTests
{
    private static async Task<string> Run(string name)
    {
        if (!OperatingSystem.IsMacOS())
        {
            Skip.Test("the Mac's own");
        }

        return await OnMainThread.Run(name);
    }

    [Test]
    public async Task AClosedPageAndTheLayerOverItAreLetGoOf() =>
        await Assert.That(await Run("PagesApp")).IsEqualTo("gone, gone, gone; gone, gone, gone");

    [Test]
    public async Task AClosedWindowsLayerIsLetGoOf() =>
        await Assert.That(await Run("SecondWindowApp")).IsEqualTo("gone");

    [Test]
    public async Task AWindowOfAFixedSizeIsNotMaximized() =>
        await Assert.That(await Run("FixedWindowApp")).IsEqualTo("Normal, 360 by 240");

    [Test]
    public async Task AnAppAtRestIsAskedToQuitAtOnce() =>
        await Assert.That(await Run("TerminatedApp")).IsEqualTo("at once");

    [Test]
    public async Task LoggingOutWaitsForAnAppThatKeepsItsWindowOpenAndEndsOneThatDoesNot() =>
        await Assert.That(await Run("SessionEndApp")).IsEqualTo("LogOff, called off, LogOff");

    [Test]
    public async Task QuitEndsAnAppThatHidesItsWindowWhenItIsClosed() =>
        await Assert.That(await Run("BackgroundApp")).IsEqualTo("App hides, Quit ends");

    [Test]
    public async Task AnAppIsWokenAfterAFileDialogAsBefore() =>
        await Assert.That(await Run("FileDialogApp")).IsEqualTo("woken at once 3 times");

    [Test]
    public async Task AMinimizedWindowDrawsNothing() =>
        await Assert.That(await Run("MinimizedApp")).IsEqualTo("drawn, still, drawn");

    [Test]
    public async Task ALinkIsHandedToTheAppThatRuns() =>
        await Assert.That(await Run("LinkApp")).IsEqualTo("whole");

    [Test]
    public async Task AHiddenWindowGivesItsMemoryBackAndTheDocksIconShowsIt() =>
        await Assert.That(await Run("HiddenApp")).IsEqualTo("drawn, still, given back, unseen, drawn, seen");

    [Test]
    public async Task TheMenuBarSaysTheAppsOwnWordsAndHasOneEditMenu() =>
        await Assert.That(await Run("MenuWordsApp")).IsEqualTo("App, Düzen, Pencere, App Uygulamasından Çık");

    [Test]
    public async Task AWindowGivesEveryDrawableBackEachTimeItIsHidden() =>
        await Assert.That(await Run("HiddenAgainApp")).IsEqualTo("given back, given back, given back");

    [Test]
    public async Task AFullScreenWindowIsHiddenOutOfItsSpaceAndShownInOne() =>
        await Assert.That(await Run("HiddenFullScreenApp"))
            .IsEqualTo("FullScreen, still, unseen, drawn, FullScreen");

    [Test]
    public async Task AnOwnedWindowThatOpensHiddenIsNotSeenUntilItIsShown() =>
        await Assert.That(await Run("OwnedWindowApp")).IsEqualTo("off screen, over, off screen, over");

    [Test]
    public async Task ALockedScreenDrawsNothing() =>
        await Assert.That(await Run("LockedApp")).IsEqualTo("drawn, still, drawn");

    [Test]
    public async Task AHiddenWindowsTrayIconIsInTheMenuBarWithItsMenu() =>
        await Assert.That(await Run("TrayIconApp")).IsEqualTo(
            "Clips, template 18x18; clicked; shown; Clips off, Sound, Size (Small), -, Quit; Clips, sound on; gone");
}
