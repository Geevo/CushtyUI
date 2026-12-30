using CushtyUI.Rendering;

namespace CushtyUI.Graphics.Vulkan;

// What the renderer makes on its device (frame slots, textures), and letting go of it.
internal sealed unsafe partial class VulkanRenderer
{
    private void CreateDeviceResources(AdapterUse use)
    {
        _gpu = TakeDevice(IsOffscreen, use);
        _gpuUse = use;
        _format = Vk.FormatRgba8;
        if (!IsOffscreen)
        {
            CreateSurface();
        }

        _programs = _gpu.ProgramsFor(_format);
        CreateSlots();
        Record();
        MakeTexture(ref _noLayerTexture, 1, 1, 1, _format, target: false);
        CreateBackdropArray(1, 1);
        MakeEmptyAtlas(ref _atlasTexture, Vk.FormatR8);
        MakeEmptyAtlas(ref _colorAtlasTexture, Vk.FormatBgra8);
        MakeEmptyAtlas(ref _imageAtlasTexture, Vk.FormatRgba8);
    }

    // Until there is an atlas, its place in the sets needs something in it.
    private void MakeEmptyAtlas(ref Texture? atlas, int format)
    {
        MakeTexture(ref atlas, 1, 1, 1, format, target: false);
        LayOut(atlas!, Vk.LayoutRead);
    }

    private void CreateSlots()
    {
        const uint QuadSets = FramePlan.MaxLayerDepths + 1;
        const uint OtherSets = 2; // the vertex buffers' and the constants'
        const int Kinds = 3;
        nint device = _gpu!.Device;
        DescriptorPoolSize* sizes = stackalloc DescriptorPoolSize[Kinds];
        sizes[0] = new DescriptorPoolSize { Type = Vk.DescriptorUniformDynamic, Count = FramesInFlight };
        sizes[1] = new DescriptorPoolSize
        {
            Type = Vk.DescriptorStorage,
            Count = FramesInFlight * (Programs.VertexBuffers + (QuadSets * Programs.QuadBuffers)),
        };
        sizes[2] = new DescriptorPoolSize
        {
            Type = Vk.DescriptorImage,
            Count = FramesInFlight * ((QuadSets * Programs.QuadTextures) + FramePlan.PassesPerSegment),
        };
        var poolInfo = new DescriptorPoolInfo
        {
            MaxSets = FramesInFlight * (OtherSets + QuadSets + FramePlan.PassesPerSegment),
            SizeCount = Kinds,
            Sizes = sizes,
        };
        ulong descriptors;
        Vk.Check(Vk.CreateDescriptorPool(device, &poolInfo, 0, &descriptors), "vkCreateDescriptorPool");
        _descriptors = descriptors;
        foreach (FrameSlot slot in _slots)
        {
            FillSlot(slot);
        }
    }

    private void FillSlot(FrameSlot slot)
    {
        nint device = _gpu!.Device;
        var poolInfo = new CommandPoolInfo { Family = _gpu.Family };
        ulong pool;
        Vk.Check(Vk.CreateCommandPool(device, &poolInfo, 0, &pool), "vkCreateCommandPool");
        slot.Pool = pool;
        var commandInfo = new CommandBufferInfo { Pool = pool };
        nint commands;
        Vk.Check(Vk.AllocateCommandBuffers(device, &commandInfo, &commands), "vkAllocateCommandBuffers");
        slot.Commands = commands;
        slot.Finished = _gpu.MakeFence();
        slot.ImageReady = _gpu.MakeSemaphore();
        slot.VertexSet = MakeSet(_descriptors, _programs!.VertexSetLayout);
        slot.ConstantSet = MakeSet(_descriptors, _programs.ConstantSetLayout);
        foreach (ref ulong set in slot.QuadSets.AsSpan())
        {
            set = MakeSet(_descriptors, _programs.QuadSetLayout);
        }

        foreach (ref ulong set in slot.BlurSets.AsSpan())
        {
            set = MakeSet(_descriptors, _programs.BlurSetLayout);
        }
    }

    private ulong MakeSet(ulong pool, ulong layout)
    {
        var info = new DescriptorSetInfo { Pool = pool, Count = 1, Layouts = &layout };
        ulong set;
        Vk.Check(Vk.AllocateDescriptorSets(_gpu!.Device, &info, &set), "vkAllocateDescriptorSets");
        return set;
    }

    // Makes a texture in place of what it held, keeping the object, so a window being resized allocates nothing.
    private void MakeTexture(ref Texture? texture, uint width, uint height, int layers, int format, bool target)
    {
        texture ??= new Texture();
        Retire(texture);
        nint device = _gpu!.Device;
        var info = new ImageInfo
        {
            Format = format,
            Width = Math.Max(1u, width),
            Height = Math.Max(1u, height),
            Layers = (uint)layers,
            Usage = Vk.ImageSampled | (target ? Vk.ImageTarget | Vk.ImageCopySource : Vk.ImageCopyTarget),
        };
        ulong image;
        Vk.Check(Vk.CreateImage(device, &info, 0, &image), "vkCreateImage");
        MemoryRequirements needs;
        Vk.GetImageMemoryRequirements(device, image, &needs);
        texture.Image = image;
        texture.Memory = _gpu.Allocate(needs, Vk.MemoryDeviceLocal, least: 0);
        texture.Width = info.Width;
        texture.Height = info.Height;
        Vk.Check(Vk.BindImageMemory(device, image, texture.Memory, 0), "vkBindImageMemory");
        if (texture.Layouts.Length != layers)
        {
            texture.Layouts = new int[layers];
        }

        Array.Clear(texture.Layouts);
        texture.Read = MakeView(image, format, 0, layers);
        if (!target)
        {
            return;
        }

        if (texture.Views.Length != layers)
        {
            texture.Views = new ulong[layers];
            texture.Framebuffers = new ulong[layers];
        }

        for (int layer = 0; layer < layers; layer++)
        {
            MakeTargetView(texture, layer, format);
        }
    }

    private ulong MakeView(ulong image, int format, int firstLayer, int layers)
    {
        var info = new ImageViewInfo
        {
            Image = image,
            Dimension = layers > 1 ? ImageViewInfo.Array : ImageViewInfo.Plain,
            Format = format,
        };
        info.Range.FirstLayer = (uint)firstLayer;
        info.Range.LayerCount = (uint)layers;
        ulong view;
        Vk.Check(Vk.CreateImageView(_gpu!.Device, &info, 0, &view), "vkCreateImageView");
        return view;
    }

    private void MakeTargetView(Texture texture, int layer, int format)
    {
        ulong view = MakeView(texture.Image, format, layer, 1);
        texture.Views[layer] = view;
        var info = new FramebufferInfo
        {
            RenderPass = format == Vk.FormatRgba16Float ? _programs!.BlurPass : _programs!.LoadPass,
            Attachments = &view,
            Width = texture.Width,
            Height = texture.Height,
        };
        ulong framebuffer;
        Vk.Check(Vk.CreateFramebuffer(_gpu!.Device, &info, 0, &framebuffer), "vkCreateFramebuffer");
        texture.Framebuffers[layer] = framebuffer;
    }

    private void EnsureSceneTexture()
    {
        uint width = _plan.Room.For(_sceneTexture?.Width ?? 0, _width, MaxTextureSide);
        uint height = _plan.Room.For(_sceneTexture?.Height ?? 0, _height, MaxTextureSide);
        if (_sceneTexture == null || _sceneTexture.Width != width || _sceneTexture.Height != height)
        {
            MakeTexture(ref _sceneTexture, width, height, 1, _format, target: true);
        }
    }

    public void ReleaseWindowSized()
    {
        if (_gpu == null)
        {
            return;
        }

        RetireSwapchain();
        Retire(_targetTexture);
        Retire(_sceneTexture);
        ReleaseBackdropTextures();
        Retire(_backdropTexture);
        ReleaseLayerTextures();
        ReleaseRetiredNow();
        _needsReconfigure = true;
    }

    private void ReleaseDeviceResources()
    {
        if (_gpu == null)
        {
            return;
        }

        nint device = _gpu.Device;
        _gpu.WaitIdle();
        _surfaces?.Dispose();
        _holes?.Dispose(); // the pictures in holes, imported on this device: made again on the next, as drawn
        _holes = null;
        _inFrame = false;
        _recording = false;
        _imageTaken = false;
        RetireSwapchain();
        Retire(_targetTexture);
        Retire(_sceneTexture);
        ReleaseBackdropTextures();
        Retire(_backdropTexture);
        ReleaseLayerTextures();
        Retire(_noLayerTexture);
        Retire(_atlasTexture);
        Retire(_colorAtlasTexture);
        Retire(_imageAtlasTexture);
        BlockTextures.Release();
        Retire(ref _download);
        _atlasVersion = _colorAtlasVersion = _imageAtlasVersion = -1;
        _atlasSource = null;
        _colorAtlasSource = _imageAtlasSource = null;
        foreach (FrameSlot slot in _slots)
        {
            Retire(ref slot.Data);
            Retire(ref slot.Staging);
        }

        foreach (FrameSlot slot in _slots)
        {
            EmptySlot(slot);
        }

        _slotCursor = 0;
        Vk.DestroyDescriptorPool(device, _descriptors, 0);
        _descriptors = 0;
        ReleasePictureSets();
        if (_surface != 0)
        {
            Vk.DestroySurface(Gpu.Instance, _surface, 0);
            _surface = 0;
        }

        // One asked for on the CPU isn't kept, so that the next renderer draws on the GPU. Where the CPU is all there
        // is (a build machine) it is kept, or each renderer would make a device and compile its shaders again.
        if (!IsOffscreen)
        {
            _gpu.GiveBack(lost: _lossReason != null);
        }
        else if (_lossReason == null && _gpuUse != AdapterUse.Software)
        {
            lock (DeviceLock)
            {
                FreeOffscreenDevices.Push(_gpu);
            }
        }
        else
        {
            _gpu.Release();
        }

        _gpu = null;
        _programs = null;
    }

    private void EmptySlot(FrameSlot slot)
    {
        nint device = _gpu!.Device;
        ReleaseRetired(slot);
        Vk.DestroyCommandPool(device, slot.Pool, 0);
        Vk.DestroyFence(device, slot.Finished, 0);
        Vk.DestroySemaphore(device, slot.ImageReady, 0);
        slot.Pool = slot.Finished = slot.ImageReady = 0;
        slot.Commands = 0;
        slot.Queued = false;
        slot.StagingUsed = 0;
    }
}
