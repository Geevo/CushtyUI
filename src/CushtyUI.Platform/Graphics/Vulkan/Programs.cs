using CushtyUI.Rendering;

namespace CushtyUI.Graphics.Vulkan;

/// <summary>
/// The pipelines of the quad and blur shaders with what they're made from. Sets are SDL_GPU's, as the shaders are
/// compiled for it: 0 the vertex shader's buffers, 1 its constants, 2 the fragment shader's textures and buffers,
/// 3 its constants.
/// </summary>
internal sealed unsafe class Programs
{
    public const int QuadTextures = 5;
    public const int QuadBuffers = 4;
    public const int VertexBuffers = 2;

    private const uint BothStages = Vk.ShaderVertex | Vk.ShaderFragment;

    public int Format { get; }
    public ulong VertexSetLayout { get; }
    public ulong ConstantSetLayout { get; }
    public ulong QuadSetLayout { get; }
    public ulong BlurSetLayout { get; }
    public ulong QuadLayout { get; }
    public ulong BlurLayout { get; }
    public ulong QuadPipeline { get; }
    public ulong BlurPipeline { get; }
    public ulong NearestSampler { get; }
    public ulong LinearSampler { get; }

    /// <summary>The target's passes: one that starts by clearing, and one that draws over what is there.</summary>
    public ulong ClearPass { get; }
    public ulong LoadPass { get; }

    /// <summary>A blur's, which draws over the whole of its area, so nothing of it is loaded.</summary>
    public ulong BlurPass { get; }

    public Programs(nint device, int format)
    {
        Format = format;
        SetBinding* bindings = stackalloc SetBinding[QuadTextures + QuadBuffers];
        for (uint i = 0; i < VertexBuffers; i++)
        {
            bindings[i] = Binding(i, Vk.DescriptorStorage, Vk.ShaderVertex);
        }

        VertexSetLayout = MakeSetLayout(device, bindings, VertexBuffers);
        bindings[0] = Binding(0, Vk.DescriptorUniformDynamic, BothStages);
        ConstantSetLayout = MakeSetLayout(device, bindings, 1);
        for (uint i = 0; i < QuadTextures + QuadBuffers; i++)
        {
            int type = i < QuadTextures ? Vk.DescriptorImage : Vk.DescriptorStorage;
            bindings[i] = Binding(i, type, Vk.ShaderFragment);
        }

        QuadSetLayout = MakeSetLayout(device, bindings, QuadTextures + QuadBuffers);
        BlurSetLayout = MakeSetLayout(device, bindings, 1);
        QuadLayout = MakeLayout(device, QuadSetLayout);
        BlurLayout = MakeLayout(device, BlurSetLayout);
        NearestSampler = MakeSampler(device, linear: false);
        LinearSampler = MakeSampler(device, linear: true);
        ClearPass = MakePass(device, format, AttachmentDescription.Clear);
        LoadPass = MakePass(device, format, AttachmentDescription.Load);
        BlurPass = MakePass(device, Vk.FormatRgba16Float, AttachmentDescription.DontCare);
        QuadPipeline = MakePipeline(
            device, "quad", QuadLayout, LoadPass, InputAssemblyState.TriangleStrip, blend: true);
        BlurPipeline = MakePipeline(
            device, "blur", BlurLayout, BlurPass, InputAssemblyState.TriangleList, blend: false);
    }

    private static SetBinding Binding(uint index, int type, uint stages) =>
        new() { Binding = index, Type = type, Count = 1, Stages = stages };

    private static ulong MakeSetLayout(nint device, SetBinding* bindings, uint count)
    {
        var info = new SetLayoutInfo { Count = count, Bindings = bindings };
        ulong layout;
        Vk.Check(Vk.CreateSetLayout(device, &info, 0, &layout), "vkCreateDescriptorSetLayout");
        return layout;
    }

    private ulong MakeLayout(nint device, ulong fragmentSet)
    {
        const int Sets = 4;
        ulong* sets = stackalloc ulong[Sets] { VertexSetLayout, ConstantSetLayout, fragmentSet, ConstantSetLayout };
        var info = new PipelineLayoutInfo { SetCount = Sets, Sets = sets };
        ulong layout;
        Vk.Check(Vk.CreatePipelineLayout(device, &info, 0, &layout), "vkCreatePipelineLayout");
        return layout;
    }

    private static ulong MakeSampler(nint device, bool linear)
    {
        int filter = linear ? 1 : 0;
        var info = new SamplerInfo { MagFilter = filter, MinFilter = filter };
        ulong sampler;
        Vk.Check(Vk.CreateSampler(device, &info, 0, &sampler), "vkCreateSampler");
        return sampler;
    }

    // The renderer lays the image out for drawing before a pass and for what reads it after: a pass leaves it so.
    private static ulong MakePass(nint device, int format, int loadOp)
    {
        var attachment = new AttachmentDescription
        {
            Format = format,
            Samples = 1,
            LoadOp = loadOp,
            StencilLoadOp = AttachmentDescription.DontCare,
            StencilStoreOp = 1, // don't care
            InitialLayout = Vk.LayoutTarget,
            FinalLayout = Vk.LayoutTarget,
        };
        var reference = new AttachmentReference { Layout = Vk.LayoutTarget };
        var subpass = new SubpassDescription { ColorCount = 1, Colors = &reference };
        var info = new RenderPassInfo { Attachments = &attachment, Subpasses = &subpass };
        ulong pass;
        Vk.Check(Vk.CreateRenderPass(device, &info, 0, &pass), "vkCreateRenderPass");
        return pass;
    }

    private static ulong MakeShader(nint device, string name)
    {
        using Stream stream = typeof(Programs).Assembly.GetManifestResourceStream($"Shaders/{name}.spv")
            ?? throw new InvalidOperationException($"Embedded shader '{name}' not found.");
        byte[] code = new byte[stream.Length];
        stream.ReadExactly(code);
        ulong shader;
        fixed (byte* bytes = code)
        {
            var info = new ShaderInfo { Size = (nuint)code.Length, Code = bytes };
            Vk.Check(Vk.CreateShaderModule(device, &info, 0, &shader), $"Making shader {name}");
        }

        return shader;
    }

    private static ulong MakePipeline(
        nint device, string name, ulong layout, ulong pass, int topology, bool blend)
    {
        const int Stages = 2;
        const int DynamicStates = 2;
        ulong vertex = MakeShader(device, name + ".vert");
        ulong fragment = MakeShader(device, name + ".frag");
        var vertexInput = new VertexInputState();
        var assembly = new InputAssemblyState { Topology = topology };
        var viewport = new ViewportState();
        var rasterization = new RasterizationState();
        var multisample = new MultisampleState();
        var attachment = new BlendAttachment
        {
            Enable = blend ? 1u : 0,
            Source = BlendAttachment.One,
            Destination = BlendAttachment.OneMinusSourceAlpha,
            SourceAlpha = BlendAttachment.One,
            DestinationAlpha = BlendAttachment.OneMinusSourceAlpha,
        };
        var blending = new BlendState { Attachments = &attachment };
        int* states = stackalloc int[DynamicStates] { 0, 1 }; // the viewport and the scissor
        var dynamic = new DynamicState { Count = DynamicStates, States = states };
        ulong pipeline;
        int result;
        fixed (byte* vertexEntry = "vs_main"u8, fragmentEntry = "fs_main"u8)
        {
            ShaderStage* stages = stackalloc ShaderStage[Stages];
            stages[0] = new ShaderStage { Stage = Vk.ShaderVertex, Module = vertex, Entry = vertexEntry };
            stages[1] = new ShaderStage { Stage = Vk.ShaderFragment, Module = fragment, Entry = fragmentEntry };
            var info = new PipelineInfo
            {
                StageCount = Stages,
                Stages = stages,
                VertexInput = &vertexInput,
                InputAssembly = &assembly,
                Viewport = &viewport,
                Rasterization = &rasterization,
                Multisample = &multisample,
                Blend = &blending,
                Dynamic = &dynamic,
                Layout = layout,
                RenderPass = pass,
            };
            result = Vk.CreatePipelines(device, 0, 1, &info, 0, &pipeline);
        }

        Vk.DestroyShaderModule(device, vertex, 0);
        Vk.DestroyShaderModule(device, fragment, 0);
        Vk.Check(result, $"Making the {name} pipeline");
        return pipeline;
    }

    public void Release(nint device)
    {
        Vk.DestroyPipeline(device, QuadPipeline, 0);
        Vk.DestroyPipeline(device, BlurPipeline, 0);
        Vk.DestroyRenderPass(device, ClearPass, 0);
        Vk.DestroyRenderPass(device, LoadPass, 0);
        Vk.DestroyRenderPass(device, BlurPass, 0);
        Vk.DestroySampler(device, NearestSampler, 0);
        Vk.DestroySampler(device, LinearSampler, 0);
        Vk.DestroyPipelineLayout(device, QuadLayout, 0);
        Vk.DestroyPipelineLayout(device, BlurLayout, 0);
        Vk.DestroySetLayout(device, VertexSetLayout, 0);
        Vk.DestroySetLayout(device, ConstantSetLayout, 0);
        Vk.DestroySetLayout(device, QuadSetLayout, 0);
        Vk.DestroySetLayout(device, BlurSetLayout, 0);
    }
}
