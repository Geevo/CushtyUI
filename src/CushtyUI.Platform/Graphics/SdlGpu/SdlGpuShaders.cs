using System.Reflection;
using System.Text;

namespace CushtyUI.Graphics.SdlGpu;

internal static unsafe class SdlGpuShaders
{
    public static SdlGpuShaderFormat PickFormat(SdlGpuShaderFormat supported)
    {
        if ((supported & SdlGpuShaderFormat.Dxil) != 0)
        {
            return SdlGpuShaderFormat.Dxil;
        }

        if ((supported & SdlGpuShaderFormat.SpirV) != 0)
        {
            return SdlGpuShaderFormat.SpirV;
        }

        if ((supported & SdlGpuShaderFormat.Msl) != 0)
        {
            return SdlGpuShaderFormat.Msl;
        }

        throw new InvalidOperationException($"No supported precompiled shader format (device supports {supported}).");
    }

    public static nint CreateShader(
        nint device,
        SdlGpuShaderFormat format,
        string name,
        SdlGpuShaderStage stage,
        uint numSamplers,
        uint numStorageBuffers,
        uint numUniformBuffers)
    {
        string stageName = stage == SdlGpuShaderStage.Vertex ? "vert" : "frag";
        string ext = format switch
        {
            SdlGpuShaderFormat.Dxil => "dxil",
            SdlGpuShaderFormat.SpirV => "spv",
            SdlGpuShaderFormat.Msl => "msl",
            _ => throw new ArgumentOutOfRangeException(nameof(format), format, null),
        };
        string resourceName = $"Shaders/{name}.{stageName}.{ext}";
        byte[] bytes = ReadEmbedded(resourceName);
        string entry = stage == SdlGpuShaderStage.Vertex ? "vs_main" : "fs_main";
        byte[] entryUtf8 = Encoding.UTF8.GetBytes(entry + "\0");
        fixed (byte* codePtr = bytes)
        fixed (byte* entryPtr = entryUtf8)
        {
            var info = new SdlGpuShaderCreateInfo
            {
                CodeSize = (nuint)bytes.Length,
                Code = codePtr,
                Entrypoint = entryPtr,
                Format = format,
                Stage = stage,
                NumSamplers = numSamplers,
                NumStorageTextures = 0,
                NumStorageBuffers = numStorageBuffers,
                NumUniformBuffers = numUniformBuffers,
            };
            nint shader = SdlGpu.SDL_CreateGPUShader(device, &info);
            if (shader == 0)
            {
                throw new InvalidOperationException(
                    $"SDL_CreateGPUShader({resourceName}) failed: {SdlGpu.GetError()}");
            }

            return shader;
        }
    }

    private static byte[] ReadEmbedded(string logicalName)
    {
        Assembly assembly = typeof(SdlGpuShaders).Assembly;
        using Stream? stream = assembly.GetManifestResourceStream(logicalName)
            ?? throw new InvalidOperationException($"Embedded shader '{logicalName}' not found.");
        byte[] buffer = new byte[stream.Length];
        stream.ReadExactly(buffer);
        return buffer;
    }
}
