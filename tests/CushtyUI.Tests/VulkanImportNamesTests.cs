using System.Runtime.InteropServices;
using CushtyUI.Graphics.Vulkan;
using CushtyUI.Rendering;
using VulkanGpu = CushtyUI.Graphics.Vulkan.Gpu;

namespace CushtyUI.Tests;

// What a Vulkan device is asked for so that it reads a web page's pictures in place.
public class VulkanImportNamesTests
{
    private const int MostNames = 8;

    [Test]
    public async Task EachDeviceIsAskedWithTheSameNamesAndNoCopiesOfThem()
    {
        OwnRendererTests.SkipWithout(RendererBackend.Vulkan);
        (nint[] first, string?[] texts) = Names();
        if (first.Length == 0)
        {
            Skip.Test("this device reads no dma-bufs");
        }

        (nint[] second, _) = Names();

        await Assert.That(first.SequenceEqual(second)).IsTrue();
        await Assert.That(texts.All(text => text!.StartsWith("VK_", StringComparison.Ordinal))).IsTrue();
        await Assert.That(texts.Distinct().Count()).IsEqualTo(texts.Length);
    }

    private static unsafe (nint[] Names, string?[] Texts) Names()
    {
        byte** names = stackalloc byte*[MostNames];
        VulkanGpu gpu = VulkanGpu.Make(AdapterUse.Display);
        try
        {
            int count = (int)VulkanRenderer.ImportExtensions(gpu.Physical, names);
            nint[] made = [.. new ReadOnlySpan<nint>(names, count)];
            return (made, [.. made.Select(name => Marshal.PtrToStringUTF8(name))]);
        }
        finally
        {
            gpu.Release();
        }
    }
}
