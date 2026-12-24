using CushtyUI.Platform.Sdl3;

namespace CushtyUI.Tests;

/// <summary>A wheel notch scrolls the lines Windows' mouse settings say, not a fixed 48 px.</summary>
public class WheelStepTests
{
    [Test]
    [Arguments(3u, 48f)]
    [Arguments(1u, 16f)]
    [Arguments(10u, 160f)]
    [Arguments(0u, 0f)]
    public async Task ANotchScrollsTheLinesTheSettingSays(uint lines, float pixels)
    {
        await Assert.That(WheelStep.NotchPixels(lines, page: 800)).IsEqualTo(pixels);
    }

    [Test]
    public async Task AScreenAtATimeScrollsAllButALine()
    {
        await Assert.That(WheelStep.NotchPixels(WheelStep.PageScroll, page: 800)).IsEqualTo(784f);
        await Assert.That(WheelStep.NotchPixels(WheelStep.PageScroll, page: 10)).IsEqualTo(16f);
    }

    [Test]
    public async Task OffWindowsANotchIsThreeLines()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        await Assert.That(WindowsSettings.WheelLines()).IsEqualTo(WheelStep.DefaultLines);
        await Assert.That(WindowsSettings.WheelChars()).IsEqualTo(WheelStep.DefaultLines);
    }
}
