using System.Runtime.InteropServices;

namespace GpuCs.Graphics.D3D11;

/// <summary>
/// The D3D11 and DXGI calls the renderer makes, through each interface's own table of methods: its slot is the
/// method's place in d3d11.h's and dxgi's declarations.
/// </summary>
internal static unsafe partial class Native
{
    public const int FormatRgba16Float = 10;
    public const int FormatRgba8 = 28;
    public const int FormatR8 = 61;
    public const int FormatBgra8 = 87;
    public const uint BindShaderResource = 0x8;
    public const uint BindRenderTarget = 0x20;
    public const uint BindConstantBuffer = 0x4;
    public const int UsageDefault = 0;
    public const int UsageDynamic = 2;
    public const int UsageStaging = 3;
    public const uint CpuWrite = 0x10000;
    public const uint CpuRead = 0x20000;
    public const uint MiscStructured = 0x40;
    public const int MapRead = 1;
    public const int MapWriteDiscard = 4;
    public const int TriangleList = 4;
    public const int TriangleStrip = 5;

    private static readonly Guid Factory6Id = new("c1b6694f-ff09-44a9-b03c-77900a0a1d17");
    private static readonly Guid Adapter1Id = new("29038f61-3839-4626-91fd-086879011a05");
    public static readonly Guid Texture2DId = new("6f15aaf2-d208-4e89-9ab4-489535d34f9c");
    public static readonly Guid SwapChain2Id = new("a8be2ac4-199f-4946-b331-79599fb98de7");

    [StructLayout(LayoutKind.Sequential)]
    public struct BufferDesc
    {
        public uint ByteWidth;
        public int Usage;
        public uint Bind, Cpu, Misc, Stride;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct TextureDesc
    {
        public uint Width, Height, MipLevels, ArraySize;
        public int Format;
        public uint SampleCount, SampleQuality;
        public int Usage;
        public uint Bind, Cpu, Misc;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct TargetViewDesc
    {
        public int Format, Dimension;
        public uint MipSlice, FirstSlice, SliceCount;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct SamplerDesc
    {
        public int Filter, AddressU, AddressV, AddressW;
        public float MipBias;
        public uint MaxAnisotropy;
        public int Comparison;
        public float BorderR, BorderG, BorderB, BorderA, MinLod, MaxLod;
    }

    // Its one target's blend, then the seven that aren't used.
    [StructLayout(LayoutKind.Sequential)]
    public struct BlendDesc
    {
        public int AlphaToCoverage, Independent;
        public int Enable, Source, Destination, Op, SourceAlpha, DestinationAlpha, OpAlpha;
        public int WriteMask; // a byte and its padding
        public fixed int Unused[7 * 8];
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct RasterizerDesc
    {
        public int Fill, Cull, FrontCounterClockwise, DepthBias;
        public float DepthBiasClamp, SlopeScaledDepthBias;
        public int DepthClip, Scissor, Multisample, AntialiasedLine;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct QueryDesc
    {
        public int Query;
        public uint Misc;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct Mapped
    {
        public byte* Data;
        public uint RowPitch, DepthPitch;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct Viewport
    {
        public float X, Y, Width, Height, MinDepth, MaxDepth;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct Rect
    {
        public int Left, Top, Right, Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct Box
    {
        public uint Left, Top, Front, Right, Bottom, Back;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct SwapChainDesc
    {
        public uint Width, Height;
        public int Format, Stereo;
        public uint SampleCount, SampleQuality, Usage, BufferCount;
        public int Scaling, SwapEffect, AlphaMode;
        public uint Flags;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct AdapterDesc
    {
        public fixed char Description[128];
        public uint VendorId, DeviceId, SubSysId, Revision;
        public nuint VideoMemory, SystemMemory, SharedMemory;
        public long Luid;
        public uint Flags;
    }

    [LibraryImport("d3d11.dll")]
    private static partial int D3D11CreateDevice(
        nint adapter, int driverType, nint software, uint flags, int* levels, uint levelCount, uint sdkVersion,
        nint* device, int* level, nint* context);

    [LibraryImport("dxgi.dll")]
    private static partial int CreateDXGIFactory1(Guid* id, nint* factory);

    [LibraryImport("kernel32.dll")]
    public static partial uint WaitForSingleObject(nint handle, uint milliseconds);

    [LibraryImport("kernel32.dll")]
    public static partial int CloseHandle(nint handle);

    public static void** Table(nint instance) => *(void***)instance;

    public static void Release(ref nint instance)
    {
        if (instance != 0)
        {
            Marshal.Release(instance);
            instance = 0;
        }
    }

    public static void Check(int result, string what)
    {
        if (result < 0)
        {
            throw new InvalidOperationException($"{what} failed: 0x{result:X8}");
        }
    }

    /// <summary>A device on the adapter a high-performance preference picks, as SDL's D3D12 renderer chooses.</summary>
    public static Gpu MakeDevice()
    {
        const int FeatureLevel11_0 = 0xB000;
        const uint BgraSupport = 0x20;
        const uint SdkVersion = 7;
        const int HighPerformance = 2;
        const uint SoftwareAdapter = 2;
        nint factory = 0;
        nint adapter = 0;
        Guid factoryId = Factory6Id;
        Guid adapterId = Adapter1Id;
        Check(CreateDXGIFactory1(&factoryId, &factory), "CreateDXGIFactory1");
        try
        {
            Check(
                ((delegate* unmanaged[Stdcall]<nint, uint, int, Guid*, nint*, int>)Table(factory)[29])(
                    factory, 0, HighPerformance, &adapterId, &adapter),
                "EnumAdapterByGpuPreference");
            AdapterDesc desc;
            Check(
                ((delegate* unmanaged[Stdcall]<nint, AdapterDesc*, int>)Table(adapter)[10])(adapter, &desc),
                "GetDesc1");
            int level = FeatureLevel11_0;
            int got;
            nint device = 0;
            nint context = 0;
            uint flags = BgraSupport
                | (uint)int.Parse(Environment.GetEnvironmentVariable("GPUCS_D3D11_FLAGS") ?? "0");
            Check(
                D3D11CreateDevice(adapter, 0, 0, flags, &level, 1, SdkVersion, &device, &got, &context),
                "D3D11CreateDevice");
            return new Gpu
            {
                Factory = factory,
                Device = device,
                Context = context,
                Name = new string(desc.Description),
                IsSoftware = (desc.Flags & SoftwareAdapter) != 0,
            };
        }
        catch
        {
            Release(ref factory);
            throw;
        }
        finally
        {
            Release(ref adapter);
        }
    }
}

/// <summary>A D3D11 device, its immediate context and the factory that made its adapter.</summary>
internal sealed class Gpu
{
    public nint Factory;
    public nint Device;
    public nint Context;
    public required string Name;
    public bool IsSoftware;

    public void Release()
    {
        Native.Release(ref Context);
        Native.Release(ref Device);
        Native.Release(ref Factory);
    }
}

/// <summary>A texture with the views the renderer uses it by: read in a shader, drawn into (one a layer).</summary>
internal sealed class Texture
{
    public nint Resource;
    public nint Read;
    public nint[] Targets = [];

    public void Release()
    {
        Native.Release(ref Resource);
        Native.Release(ref Read);
        foreach (ref nint target in Targets.AsSpan())
        {
            Native.Release(ref target);
        }
    }
}

/// <summary>A structured buffer and its view.</summary>
internal struct StructuredBuffer
{
    public nint Resource;
    public nint Read;

    public void Release()
    {
        Native.Release(ref Resource);
        Native.Release(ref Read);
    }
}
