using System.Runtime.InteropServices;
using WebGpuSharp;
using WebGpuSharp.FFI;

namespace GpuCs.Graphics.WebGpu;

/// <summary>What a renderer's device may run on.</summary>
public enum AdapterUse : byte
{
    /// <summary>The GPU that drives the display, or a CPU adapter when there is nothing else.</summary>
    Display,
    /// <summary>A GPU only: a CPU adapter is refused, as after a resume while the GPU isn't awake yet.</summary>
    GpuOnly,
    /// <summary>
    /// A CPU adapter, chosen on purpose after repeated device losses: Dawn's fallback adapter, lavapipe on
    /// Linux and WARP on Windows (our Dawn patch 0005), or the GPU when there is no CPU one.
    /// </summary>
    Software,
}

/// <summary>The requests an adapter is asked for by, in the order a renderer tries them.</summary>
internal enum AdapterRequest : byte
{
    /// <summary>No power preference: the system's own order, whose first is the GPU that drives the display.</summary>
    Display,
    HighPerformance,
    LowPower,
    /// <summary>Dawn's fallback adapter, a CPU one.</summary>
    Software,
}

/// <summary>An adapter a request gave: what it is, and whether the window's surface can show its frames.</summary>
internal readonly record struct AdapterOffer(
    AdapterType Type, uint Vendor, uint Device, BackendType Backend, bool SurfaceAccepts);

public sealed unsafe partial class WebGpuRenderer
{
    private static readonly AdapterRequest[] DisplayOrder =
        [AdapterRequest.Display, AdapterRequest.HighPerformance, AdapterRequest.LowPower];

    private static readonly AdapterRequest[] SoftwareOrder =
        [AdapterRequest.Software, AdapterRequest.Display, AdapterRequest.HighPerformance, AdapterRequest.LowPower];

    /// <summary>True while the device runs on a CPU adapter.</summary>
    public bool IsSoftware { get; private set; }

    /// <summary>
    /// Which request's adapter to take. The system's own order comes first, whose first adapter is the GPU that
    /// drives the display: DXGI's adapter 0 on Windows, Mesa's device-select layer's default on Linux, where
    /// <c>HighPerformance</c> would wake a laptop's second GPU for a UI and copy every frame across. An adapter
    /// whose surface can't show its frames is passed over for the next. A CPU one is taken only as
    /// <paramref name="use"/> allows: when there is no GPU for <see cref="AdapterUse.Display"/>, never for
    /// <see cref="AdapterUse.GpuOnly"/>, and first for <see cref="AdapterUse.Software"/>. Null when none will do.
    /// </summary>
    internal static AdapterRequest? Choose(AdapterUse use, Func<AdapterRequest, AdapterOffer?> offer)
    {
        AdapterRequest[] order = use == AdapterUse.Software ? SoftwareOrder : DisplayOrder;
        var seen = new List<(AdapterType, uint, uint, BackendType)>(order.Length);
        AdapterRequest? spare = null;
        foreach (AdapterRequest request in order)
        {
            if (offer(request) is not { } adapter)
            {
                continue;
            }

            var identity = (adapter.Type, adapter.Vendor, adapter.Device, adapter.Backend);
            if (seen.Contains(identity) || !adapter.SurfaceAccepts)
            {
                seen.Add(identity);
                continue;
            }

            seen.Add(identity);
            bool cpu = adapter.Type == AdapterType.CPU;
            if (cpu == (use == AdapterUse.Software))
            {
                return request;
            }

            if (use != AdapterUse.GpuOnly)
            {
                spare ??= request;
            }
        }

        return spare;
    }

    // Asks for each request's adapter in turn, keeps the one Choose takes and releases the rest.
    private AdapterHandle ChooseAdapter(AdapterUse use)
    {
        var handles = new AdapterHandle[SoftwareOrder.Length];
        AdapterRequest? chosen = Choose(use, request =>
        {
            AdapterHandle adapter = TryRequestAdapter(_instanceHandle, _surface, request);
            if ((nuint)adapter == 0)
            {
                return null;
            }

            handles[(int)request] = adapter;
            return Offer(adapter);
        });

        for (int i = 0; i < handles.Length; i++)
        {
            if ((nuint)handles[i] != 0 && (int?)chosen != i)
            {
                WebGPU_FFI.AdapterRelease(handles[i]);
            }
        }

        if (chosen is not { } taken)
        {
            string why = use == AdapterUse.GpuOnly
                ? "no GPU adapter can be had yet, only a CPU one"
                : "no adapter can draw to this surface; without a GPU, Linux needs Mesa's lavapipe "
                    + "(mesa-vulkan-drivers, vulkan-swrast)";
            throw new InvalidOperationException(why);
        }

        return handles[(int)taken];
    }

    private AdapterOffer Offer(AdapterHandle adapter)
    {
        AdapterInfoFFI info = default;
        WebGPU_FFI.AdapterGetInfo(adapter, &info);
        var offer = new AdapterOffer(info.AdapterType, info.VendorID, info.DeviceID, info.BackendType, true);
        WebGPU_FFI.AdapterInfoFreeMembers(info);
        if (IsOffscreen)
        {
            return offer;
        }

        SurfaceCapabilitiesFFI capabilities = default;
        Status status = WebGPU_FFI.SurfaceGetCapabilities(_surface, adapter, &capabilities);
        bool accepts = status == Status.Success && capabilities.FormatCount > 0;
        if (status == Status.Success)
        {
            WebGPU_FFI.SurfaceCapabilitiesFreeMembers(capabilities);
        }

        return offer with { SurfaceAccepts = accepts };
    }

    private struct PendingAdapter
    {
        public int Done;
        public RequestAdapterStatus Status;
        public AdapterHandle Adapter;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(System.Runtime.CompilerServices.CallConvCdecl)])]
    private static void OnAdapterRequested(
        RequestAdapterStatus status, AdapterHandle adapter, StringViewFFI message, void* request, void* unused)
    {
        var pending = (PendingAdapter*)request;
        pending->Status = status;
        pending->Adapter = adapter;
        pending->Done = 1;
    }

    // The adapter one request gives, or none: a request no adapter answers is not an error here.
    private static AdapterHandle TryRequestAdapter(InstanceHandle instance, SurfaceHandle surface, AdapterRequest kind)
    {
        PowerPreference power = kind switch
        {
            AdapterRequest.HighPerformance => PowerPreference.HighPerformance,
            AdapterRequest.LowPower => PowerPreference.LowPower,
            _ => PowerPreference.Undefined,
        };
        var options = new RequestAdapterOptionsFFI
        {
            CompatibleSurface = surface,
            PowerPreference = power,
            ForceFallbackAdapter = kind == AdapterRequest.Software,
        };

        // Native memory, as for the device: kept if the request is given up on, as it may still finish.
        var request = (PendingAdapter*)NativeMemory.AllocZeroed((nuint)sizeof(PendingAdapter));
        var info = new RequestAdapterCallbackInfoFFI
        {
            Mode = CallbackMode.AllowProcessEvents,
            Callback = &OnAdapterRequested,
            Userdata1 = request,
        };
        WebGPU_FFI.InstanceRequestAdapter(instance, &options, info);
        for (int i = 0; i < 10_000 && Volatile.Read(ref request->Done) == 0; i++)
        {
            WebGPU_FFI.InstanceProcessEvents(instance);
            if (Volatile.Read(ref request->Done) == 0)
            {
                Thread.Sleep(1);
            }
        }

        if (Volatile.Read(ref request->Done) == 0)
        {
            Console.Error.WriteLine($"[gpu-cs] adapter request ({kind}) did not finish in 10 s");
            return default;
        }

        PendingAdapter done = *request;
        NativeMemory.Free(request);
        bool found = done.Status == RequestAdapterStatus.Success && (nuint)done.Adapter != 0;
        return found ? done.Adapter : default;
    }
}
