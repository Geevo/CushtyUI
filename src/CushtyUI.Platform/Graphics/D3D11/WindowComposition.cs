using System.Runtime.InteropServices;

namespace CushtyUI.Graphics.D3D11;

/// <summary>
/// Shows a swapchain in its window through DirectComposition, the system's compositor: the one way a frame's clear
/// parts let what is behind the window through, as a swapchain made for the window itself is always solid.
/// </summary>
internal sealed unsafe partial class WindowComposition : IDisposable
{
    private static readonly Guid DeviceId = new("C37EA93A-E7AA-450D-B16F-9746CB0407F3"); // IDCompositionDevice

    // Slots, as dcomp.h lays the interfaces out.
    private const int CommitSlot = 3, CreateTargetSlot = 6, CreateVisualSlot = 7; // IDCompositionDevice
    private const int SetRootSlot = 3; // IDCompositionTarget
    private const int SetContentSlot = 15; // IDCompositionVisual

    private nint _device, _target, _visual;

    public WindowComposition(nint window, nint swapChain)
    {
        try
        {
            Guid id = DeviceId;
            nint made;
            Native.Check(DCompositionCreateDevice(0, &id, &made), "DCompositionCreateDevice");
            _device = made;
            const int BehindChildren = 0;
            Native.Check(
                ((delegate* unmanaged[Stdcall]<nint, nint, int, nint*, int>)Native.Table(_device)[CreateTargetSlot])(
                    _device, window, BehindChildren, &made),
                "CreateTargetForHwnd");
            _target = made;
            Native.Check(
                ((delegate* unmanaged[Stdcall]<nint, nint*, int>)Native.Table(_device)[CreateVisualSlot])(
                    _device, &made),
                "CreateVisual");
            _visual = made;
            Native.Check(Give(_visual, SetContentSlot, swapChain), "SetContent");
            Native.Check(Give(_target, SetRootSlot, _visual), "SetRoot");
            Commit();
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    /// <summary>Lets the window go: it has one such target at a time, and a web page's layers want their own.</summary>
    public void Dispose()
    {
        if (_target != 0)
        {
            _ = Give(_target, SetRootSlot, 0);
            Commit();
        }

        Native.Release(ref _visual);
        Native.Release(ref _target);
        Native.Release(ref _device);
    }

    private void Commit() =>
        _ = ((delegate* unmanaged[Stdcall]<nint, int>)Native.Table(_device)[CommitSlot])(_device);

    private static int Give(nint to, int slot, nint given) =>
        ((delegate* unmanaged[Stdcall]<nint, nint, int>)Native.Table(to)[slot])(to, given);

    [LibraryImport("dcomp.dll")]
    private static partial int DCompositionCreateDevice(nint dxgiDevice, Guid* id, nint* device);
}
