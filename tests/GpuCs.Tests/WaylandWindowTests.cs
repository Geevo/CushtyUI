using GpuCs.Platform.Wayland;
using GpuCs.UI;

namespace GpuCs.Tests;

// gpu-cs's own windows on Wayland (GPUCS_PLATFORM=wayland). What needs a compositor was tried on KDE Plasma by hand;
// these are the parts that don't: Linux's key codes as the app's keys, and C strings read no further than their end.
public class WaylandWindowTests
{
    [Test]
    [Arguments(1u, Keys.Escape), Arguments(28u, Keys.Enter), Arguments(14u, Keys.Backspace)]
    [Arguments(15u, Keys.Tab), Arguments(111u, Keys.Delete), Arguments(103u, Keys.Up), Arguments(108u, Keys.Down)]
    [Arguments(105u, Keys.Left), Arguments(106u, Keys.Right), Arguments(102u, Keys.Home), Arguments(107u, Keys.End)]
    [Arguments(104u, Keys.PageUp), Arguments(109u, Keys.PageDown), Arguments(158u, Keys.BrowserBack)]
    public async Task KeysThatTypeNothingAreTheAppsKeys(uint evdev, int key)
    {
        await Assert.That(WaylandKeys.Fixed(evdev)).IsEqualTo(key);
    }

    [Test]
    public async Task AKeyThatTypesALetterIsTheLetterUnshifted()
    {
        await Assert.That(WaylandKeys.Fixed(30)).IsEqualTo(0); // A: read from the keymap
        await Assert.That(WaylandKeys.FromCharacter('A')).IsEqualTo('a');
        await Assert.That(WaylandKeys.FromCharacter('é')).IsEqualTo('é');
        await Assert.That(WaylandKeys.FromCharacter(0x1B)).IsEqualTo(0);
    }

    [Test]
    public async Task AnInterfaceNameIsMatchedWhole()
    {
        await Assert.That(Matches("wl_seat"u8, "wl_seat"u8)).IsTrue();
        await Assert.That(Matches("wl_seat_extra"u8, "wl_seat"u8)).IsFalse();
        await Assert.That(Matches("wl_se"u8, "wl_seat"u8)).IsFalse();
    }

    private static unsafe bool Matches(ReadOnlySpan<byte> name, ReadOnlySpan<byte> want)
    {
        byte[] terminated = [.. name, 0];
        fixed (byte* text = terminated)
        {
            return Wl.Is(text, want);
        }
    }
}
