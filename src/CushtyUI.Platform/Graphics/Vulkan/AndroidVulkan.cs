namespace CushtyUI.Graphics.Vulkan;

/// <summary>
/// Vulkan's surface on an Android window (VK_KHR_android_surface). Apart from <see cref="Vk"/> and looked at on Linux
/// only, which Android's NativeAOT runs as, so it's no part of a Windows build.
/// </summary>
internal static unsafe class AndroidVulkan
{
    /// <summary>VK_STRUCTURE_TYPE_ANDROID_SURFACE_CREATE_INFO_KHR.</summary>
    public const int SurfaceInfoType = 1000008000;

    public static delegate* unmanaged<nint, void*, nint, ulong*, int> CreateSurface;

    /// <summary>The instance extension's name, null-terminated and never moved.</summary>
    public static byte* SurfaceExtension => (byte*)System.Runtime.CompilerServices.Unsafe.AsPointer(
        ref System.Runtime.InteropServices.MemoryMarshal.GetReference("VK_KHR_android_surface\0"u8));
}
