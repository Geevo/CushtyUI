using CushtyUI.Platform.Sdl3;

namespace CushtyUI.Tests;

/// <summary>
/// The click that brings a window forward also presses what it lands on, as a Windows or Linux desktop's own apps
/// do: SDL drops a press that comes within 10 ms of the window gaining focus on Wayland, X11 and Windows unless
/// told otherwise, so a button in a window behind another took two clicks.
/// </summary>
public class FocusClickTests
{
    [Test]
    public async Task TheClickThatFocusesAWindowGoesThroughOffMacOS()
    {
        string? value = null;
        foreach ((string name, string hint) in Sdl3Window.Hints)
        {
            if (name == "SDL_MOUSE_FOCUS_CLICKTHROUGH")
            {
                value = hint;
            }
        }

        await Assert.That(value).IsEqualTo(OperatingSystem.IsMacOS() ? "0" : "1");
    }
}
