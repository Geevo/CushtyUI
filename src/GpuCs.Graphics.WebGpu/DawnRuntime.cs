using System.Runtime.InteropServices;

namespace GpuCs.Graphics.WebGpu;

/// <summary>
/// WebGPUSharp's prebuilt Linux Dawn (<c>webgpu_dawn.so</c>) is linked against LLVM libc++
/// (<c>libc++.so.1</c>, <c>libc++abi.so.1</c>, <c>libunwind.so.1</c>) and has no RUNPATH. If those are
/// shipped next to the executable we load them first, so the dynamic loader satisfies Dawn's
/// NEEDED entries by soname without LD_LIBRARY_PATH or system packages. Otherwise the system
/// copies are used (Fedora: <c>libcxx libcxxabi llvm-libunwind</c>; Debian/Ubuntu: <c>libc++1 libc++abi1
/// libunwind-*</c>).
/// </summary>
internal static class DawnRuntime
{
    private static bool s_done;

    public static void EnsureLoaded()
    {
        if (s_done)
        {
            return;
        }

        s_done = true;
        if (!OperatingSystem.IsLinux())
        {
            return;
        }

        // Dependency order: libunwind <- libc++abi <- libc++.
        foreach (string name in (ReadOnlySpan<string>)["libunwind.so.1", "libc++abi.so.1", "libc++.so.1"])
        {
            string local = Path.Combine(AppContext.BaseDirectory, name);
            if (File.Exists(local))
            {
                NativeLibrary.TryLoad(local, out _);
            }
        }
    }
}
