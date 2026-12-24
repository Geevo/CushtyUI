using CushtyUI.Graphics.SdlGpu;

namespace CushtyUI.Tests;

// SDL's D3D12 backend made a device to see what it supports, released it and made another: the driver started twice,
// 450 ms of a 520 ms start to the first frame on an RTX 5080. D3D12 keeps one device an adapter, so a device held on
// the adapter SDL picks, made at launch beside the fonts and the window, makes both of SDL's at once: the first frame
// now comes at about 330 ms. What that rests on is checked here; the time is measured with --live (launch steps).
public class D3D12DeviceHoldTests
{
    [Test]
    public async Task ADeviceMadeWhileOneIsHeldIsTheOneHeld()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        nint held = D3D12DeviceHold.Make();
        nint again = D3D12DeviceHold.Make();
        try
        {
            await Assert.That(held).IsNotEqualTo(0);
            await Assert.That(again).IsEqualTo(held);
        }
        finally
        {
            D3D12DeviceHold.Release(again);
            D3D12DeviceHold.Release(held);
        }
    }
}
