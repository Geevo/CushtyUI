using System.Runtime.InteropServices;

namespace CushtyUI.Graphics.SdlGpu;

/// <summary>
/// A D3D12 device on the adapter SDL will choose, held while SDL makes its own. D3D12 keeps one device an adapter: made
/// while another lives it is that one, at once, and made after the last was released it costs the driver's whole
/// start again. SDL's D3D12 backend makes a device to see what it supports, releases it, and makes the one it keeps,
/// so it paid that twice: 450 ms of a 520 ms start on an RTX 5080, measured, the second 175 ms of it.
/// </summary>
internal static unsafe partial class D3D12DeviceHold
{
    private const int FeatureLevel11_0 = 0xB000;
    private const int HighPerformance = 2; // DXGI_GPU_PREFERENCE_HIGH_PERFORMANCE, as SDL asks unless told low power
    private const int EnumAdapterByGpuPreferenceSlot = 29; // IDXGIFactory6's own method, after those it inherits

    private static readonly Guid Factory6 = new("c1b6694f-ff09-44a9-b03c-77900a0a1d17");
    private static readonly Guid Adapter1 = new("29038f61-3839-4626-91fd-086879011a05");
    private static readonly Guid Device = new("189819f1-1db6-4b57-be54-1821339b85f7");

    /// <summary>
    /// Makes a device on the adapter a high-performance preference picks, as SDL's does; 0 where there's no D3D12, or
    /// no factory that can say which adapter that is.
    /// </summary>
    public static nint Make()
    {
        if (!OperatingSystem.IsWindows())
        {
            return 0;
        }

        nint factory = 0;
        nint adapter = 0;
        try
        {
            Guid factoryId = Factory6;
            if (CreateDXGIFactory1(&factoryId, &factory) < 0)
            {
                return 0;
            }

            Guid adapterId = Adapter1;
            var enumAdapter = (delegate* unmanaged[Stdcall]<nint, uint, int, Guid*, nint*, int>)
                (*(nint**)factory)[EnumAdapterByGpuPreferenceSlot];
            if (enumAdapter(factory, 0, HighPerformance, &adapterId, &adapter) < 0)
            {
                return 0;
            }

            Guid deviceId = Device;
            nint device = 0;
            return D3D12CreateDevice(adapter, FeatureLevel11_0, &deviceId, &device) < 0 ? 0 : device;
        }
        catch (Exception error) when (error is DllNotFoundException or EntryPointNotFoundException)
        {
            return 0;
        }
        finally
        {
            if (adapter != 0)
            {
                Marshal.Release(adapter);
            }

            if (factory != 0)
            {
                Marshal.Release(factory);
            }
        }
    }

    /// <summary>Lets go of a device <see cref="Make"/> made; SDL's own reference keeps it alive.</summary>
    public static void Release(nint device)
    {
        if (device != 0)
        {
            Marshal.Release(device);
        }
    }

    [LibraryImport("dxgi.dll")]
    private static partial int CreateDXGIFactory1(Guid* id, nint* factory);

    [LibraryImport("d3d12.dll")]
    private static partial int D3D12CreateDevice(nint adapter, int minimumFeatureLevel, Guid* id, nint* device);
}
