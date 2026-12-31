using CushtyUI.Rendering;
using CushtyUI.Scene;

namespace CushtyUI.Graphics.Vulkan;

// Recording a frame's commands, what they read, and waiting for the GPU to finish with them.
internal sealed unsafe partial class VulkanRenderer
{
    // Vulkan lets no driver ask for offsets on a wider step than this.
    private const uint OffsetStep = 256;
    private const uint ConstantBytes = 32;
    private const uint LeastQuads = 256, LeastTransforms = 16, LeastGlasses = 4, LeastLiquids = 8, LeastConstants = 8;
    private const ulong LeastStaging = 64 * 1024, KeptStaging = 256 * 1024;

    private ulong _quadOffset, _transformOffset, _glassOffset, _liquidOffset;

    private nint Commands => _slots[_slotCursor].Commands;

    // Begins the cursor's commands, if they aren't, once the GPU is done with what it had there before.
    private void Record()
    {
        if (_recording)
        {
            return;
        }

        FrameSlot slot = _slots[_slotCursor];
        WaitFor(slot);
        ReleaseRetired(slot);
        slot.StagingUsed = 0;
        if (slot.Staging.Size > KeptStaging)
        {
            Retire(ref slot.Staging); // a new atlas's, not needed again
        }

        var info = new CommandBeginInfo();
        Vk.Check(Vk.BeginCommandBuffer(slot.Commands, &info), "vkBeginCommandBuffer");
        _recording = true;
    }

    private void WaitFor(FrameSlot slot)
    {
        if (!slot.Queued)
        {
            return;
        }

        ulong fence = slot.Finished;
        int result = Vk.WaitForFences(_gpu!.Device, 1, &fence, 1, ulong.MaxValue);
        slot.Queued = false;
        if (result < 0)
        {
            _lossReason ??= $"vkWaitForFences failed: VkResult {result}";
        }
    }

    // Hands the cursor's commands to the GPU and moves to the next slot.
    private void Submit(ulong wait, ulong signal)
    {
        FrameSlot slot = _slots[_slotCursor];
        nint commands = slot.Commands;
        uint stages = Vk.StageTarget | Vk.StageCopy;
        ulong fence = slot.Finished;
        var info = new SubmitInfo
        {
            WaitCount = wait != 0 ? 1u : 0,
            Waits = &wait,
            WaitStages = &stages,
            CommandCount = 1,
            Commands = &commands,
            SignalCount = signal != 0 ? 1u : 0,
            Signals = &signal,
        };
        _recording = false;
        int result = Vk.EndCommandBuffer(commands);
        if (result >= 0)
        {
            result = Vk.ResetFences(_gpu!.Device, 1, &fence);
        }

        if (result >= 0)
        {
            lock (_gpu!.QueueLock)
            {
                result = Vk.QueueSubmit(_gpu.Queue, 1, &info, fence);
            }
        }

        if (result < 0)
        {
            _lossReason ??= $"vkQueueSubmit failed: VkResult {result}";
            return;
        }

        slot.Queued = true;
        _slotCursor = (_slotCursor + 1) % FramesInFlight;
    }

    // ---- Letting go --------------------------------

    // Goes once the frame being recorded is done on the GPU, which is after those queued before it.
    private void Retire(RetiredKind kind, ulong handle)
    {
        if (handle != 0)
        {
            _slots[_slotCursor].Retired.Add(new Retired(kind, handle));
        }
    }

    private void Retire(ref HostBuffer buffer)
    {
        Retire(RetiredKind.Buffer, buffer.Buffer);
        Retire(RetiredKind.Memory, buffer.Memory);
        buffer = default;
    }

    private void Retire(Texture? texture)
    {
        if (texture == null)
        {
            return;
        }

        foreach (ref ulong framebuffer in texture.Framebuffers.AsSpan())
        {
            Retire(RetiredKind.Framebuffer, framebuffer);
            framebuffer = 0;
        }

        foreach (ref ulong view in texture.Views.AsSpan())
        {
            Retire(RetiredKind.View, view);
            view = 0;
        }

        Retire(RetiredKind.View, texture.Read);
        if (texture.Memory != 0)
        {
            Retire(RetiredKind.Image, texture.Image);
            Retire(RetiredKind.Memory, texture.Memory);
        }

        texture.Read = texture.Image = texture.Memory = 0;
        texture.Width = texture.Height = 0;
        texture.Page = null;
    }

    // ---- Images' layouts ---------------------------

    private void LayOut(Texture texture, int layout)
    {
        for (int layer = 0; layer < texture.Layouts.Length; layer++)
        {
            LayOut(texture, layer, layout);
        }
    }

    // Waits for what wrote or read a layer, and lays it out for what comes next. Drawing after drawing waits too.
    private void LayOut(Texture texture, int layer, int layout)
    {
        int old = texture.Layouts[layer];
        if (old == layout && layout != Vk.LayoutTarget)
        {
            return;
        }

        (uint sourceStages, uint sourceAccess) = UseOf(old);
        (uint stages, uint access) = UseOf(layout);
        var barrier = new ImageBarrier
        {
            SourceAccess = sourceAccess,
            DestinationAccess = access,
            OldLayout = old,
            NewLayout = layout,
            Image = texture.Image,
        };
        barrier.Range.FirstLayer = (uint)layer;
        Vk.CmdPipelineBarrier(Commands, sourceStages, stages, 0, 0, null, 0, null, 1, &barrier);
        texture.Layouts[layer] = layout;
    }

    private static (uint Stages, uint Access) UseOf(int layout) => layout switch
    {
        Vk.LayoutTarget => (Vk.StageTarget, Vk.AccessTargetRead | Vk.AccessTargetWrite),
        Vk.LayoutRead => (Vk.StageFragment, Vk.AccessShaderRead),
        Vk.LayoutCopySource => (Vk.StageCopy, Vk.AccessCopyRead),
        Vk.LayoutCopyTarget => (Vk.StageCopy, Vk.AccessCopyWrite),
        Vk.LayoutPresent => (Vk.StageEnd, 0),
        _ => (Vk.StageTarget | Vk.StageCopy, 0), // new, or a window's, whose wait is in these stages
    };

    // ---- Passes ------------------------------------

    private void BeginPass(ulong pass, ulong framebuffer, Rect area, ClearColor clear)
    {
        var info = new RenderPassBeginInfo
        {
            RenderPass = pass,
            Framebuffer = framebuffer,
            Area = area,
            Clears = &clear,
        };
        Vk.CmdBeginRenderPass(Commands, &info, 0);
        Vk.CmdSetScissor(Commands, 0, 1, &area);
    }

    // Upside down, as Vulkan's clip space is D3D's with its Y turned over, and the shaders are written for D3D's.
    private void SetViewport(float width, float height)
    {
        var viewport = new Viewport { Y = height, Width = width, Height = -height, MaxDepth = 1 };
        Vk.CmdSetViewport(Commands, 0, 1, &viewport);
    }

    // ---- What a frame reads ------------------------

    private void EnsureCapacity(ref uint capacity, uint least, int count)
    {
        if ((uint)count <= capacity)
        {
            return;
        }

        if (capacity > 0)
        {
            QuadBufferGrowths++;
        }

        capacity = Math.Max(least, capacity);
        while (capacity < (uint)count)
        {
            capacity *= 2;
        }
    }

    private static ulong Place(ref ulong end, uint count, int stride)
    {
        ulong start = end;
        end = (end + (count * (ulong)stride) + OffsetStep - 1) / OffsetStep * OffsetStep;
        return start;
    }

    // The frame's buffers are one, in parts: its constants, quads, transforms, glass and liquid shapes.
    private void FillBuffers(Scene.Scene scene)
    {
        // A compressed picture is a draw of its own, and cuts the one it's in the middle of in two.
        int draws = _plan.PassCount + (_plan.SegmentCount * FramePlan.PassesPerSegment) + (2 * _blockQuads);
        if (scene.HoleCount > 0)
        {
            draws += 2 * MostHoles; // so does a hole's
        }

        EnsureCapacity(ref _quadCapacity, LeastQuads, scene.Quads.Length + scene.HoleCount);
        EnsureCapacity(ref _transformCapacity, LeastTransforms, Math.Max(1, scene.Transforms.Length));
        EnsureCapacity(ref _glassCapacity, LeastGlasses, Math.Max(1, _plan.Glasses.Length));
        EnsureCapacity(ref _liquidCapacity, LeastLiquids, Math.Max(1, scene.LiquidShapes.Length));
        EnsureCapacity(ref _constantCapacity, LeastConstants, draws);
        ulong size = 0;
        _ = Place(ref size, _constantCapacity, (int)OffsetStep);
        _quadOffset = Place(ref size, _quadCapacity, QuadPrimitive.SizeInBytes);
        _transformOffset = Place(ref size, _transformCapacity, TransformPrimitive.SizeInBytes);
        _glassOffset = Place(ref size, _glassCapacity, GlassPrimitive.SizeInBytes);
        _liquidOffset = Place(ref size, _liquidCapacity, LiquidShape.SizeInBytes);
        FrameSlot slot = _slots[_slotCursor];
        if (slot.Data.Size != size)
        {
            Retire(ref slot.Data);
            slot.Data = _gpu!.MakeHostBuffer(size, Vk.BufferUniform | Vk.BufferStorage, Vk.MemoryDeviceLocal);
        }

        _constantsUsed = 0;
        slot.PictureSetsUsed = 0;
        Fill(slot, _quadOffset, scene.Quads);
        Fill(slot, _transformOffset, scene.Transforms.Length > 1 ? scene.Transforms : default);
        Fill(slot, _glassOffset, _plan.Glasses);
        Fill(slot, _liquidOffset, scene.LiquidShapes);
    }

    private static void Fill<T>(FrameSlot slot, ulong offset, ReadOnlySpan<T> items) where T : unmanaged =>
        items.CopyTo(new Span<T>(slot.Data.Data + offset, items.Length));

    // One draw's constants, and where they are.
    private uint WriteConstants(void* data, uint bytes)
    {
        uint offset = _constantsUsed++ * OffsetStep;
        Buffer.MemoryCopy(data, _slots[_slotCursor].Data.Data + offset, ConstantBytes, bytes);
        return offset;
    }

    // Room the CPU writes and the GPU copies from, good until the frame is drawn.
    private byte* Stage(ulong bytes, out ulong buffer, out ulong offset)
    {
        const ulong Step = 16;
        FrameSlot slot = _slots[_slotCursor];
        if (slot.StagingUsed + bytes > slot.Staging.Size)
        {
            ulong size = Math.Max(LeastStaging, slot.Staging.Size);
            while (size < bytes)
            {
                size *= 2;
            }

            Retire(ref slot.Staging);
            slot.Staging = _gpu!.MakeHostBuffer(size, Vk.BufferCopySource, best: 0);
            slot.StagingUsed = 0;
        }

        offset = slot.StagingUsed;
        buffer = slot.Staging.Buffer;
        slot.StagingUsed = (offset + bytes + Step - 1) / Step * Step;
        return slot.Staging.Data + offset;
    }

    // ---- Descriptor sets ---------------------------

    // A frame's sets are written afresh, as the GPU is done with them and any texture may be a new one.
    private void DescribeSets(Texture mainTarget)
    {
        FrameSlot slot = _slots[_slotCursor];
        ulong buffer = slot.Data.Buffer;
        var constants = new DescriptorBuffer { Buffer = buffer, Range = ConstantBytes };
        var quads = new DescriptorBuffer
        {
            Buffer = buffer,
            Offset = _quadOffset,
            Range = _quadCapacity * (ulong)QuadPrimitive.SizeInBytes,
        };
        var transforms = new DescriptorBuffer
        {
            Buffer = buffer,
            Offset = _transformOffset,
            Range = _transformCapacity * (ulong)TransformPrimitive.SizeInBytes,
        };
        Describe(slot.ConstantSet, 0, Vk.DescriptorUniformDynamic, &constants);
        Describe(slot.VertexSet, 0, Vk.DescriptorStorage, &quads);
        Describe(slot.VertexSet, 1, Vk.DescriptorStorage, &transforms);
        for (int depth = 0; depth <= _plan.LayerDepths; depth++)
        {
            DescribeQuads(slot.QuadSets[depth], _imageAtlasTexture!, LayerSource(depth));
        }

        for (int surface = 1; surface <= (_surfaces?.Count ?? 0); surface++)
        {
            DescribeQuads(_surfaces![surface].Set, _surfaces[surface].Colour, _noLayerTexture!);
        }

        if (_plan.Blurs > 0)
        {
            Describe(slot.BlurSets[0], 0, mainTarget, _programs!.LinearSampler);
            Describe(slot.BlurSets[1], 0, _halfTexture!, _programs.LinearSampler);
            Describe(slot.BlurSets[2], 0, _blurredXTexture!, _programs.LinearSampler);
        }
    }

    // What a pass's quads read: the glyphs, one texture of images, the blurred backdrop and the layer over them.
    private void DescribeQuads(ulong set, Texture images, Texture layer)
    {
        ulong buffer = _slots[_slotCursor].Data.Buffer;
        var quads = new DescriptorBuffer
        {
            Buffer = buffer,
            Offset = _quadOffset,
            Range = _quadCapacity * (ulong)QuadPrimitive.SizeInBytes,
        };
        var transforms = new DescriptorBuffer
        {
            Buffer = buffer,
            Offset = _transformOffset,
            Range = _transformCapacity * (ulong)TransformPrimitive.SizeInBytes,
        };
        var glasses = new DescriptorBuffer
        {
            Buffer = buffer,
            Offset = _glassOffset,
            Range = _glassCapacity * (ulong)GlassPrimitive.SizeInBytes,
        };
        var liquids = new DescriptorBuffer
        {
            Buffer = buffer,
            Offset = _liquidOffset,
            Range = _liquidCapacity * (ulong)LiquidShape.SizeInBytes,
        };
        Describe(set, 0, _atlasTexture!, _programs!.NearestSampler);
        Describe(set, 1, _colorAtlasTexture!, _programs.NearestSampler);
        Describe(set, 2, images, _programs.NearestSampler);
        Describe(set, 3, _backdropTexture!, _programs.LinearSampler);
        Describe(set, 4, layer, _programs.NearestSampler);
        Describe(set, 5, Vk.DescriptorStorage, &quads);
        Describe(set, 6, Vk.DescriptorStorage, &transforms);
        Describe(set, 7, Vk.DescriptorStorage, &glasses);
        Describe(set, 8, Vk.DescriptorStorage, &liquids);
    }

    private void Describe(ulong set, uint binding, int type, DescriptorBuffer* buffer)
    {
        var write = new WriteDescriptor { Set = set, Binding = binding, DescriptorType = type, Buffer = buffer };
        Vk.UpdateDescriptorSets(_gpu!.Device, 1, &write, 0, 0);
    }

    private void Describe(ulong set, uint binding, Texture texture, ulong sampler)
    {
        var image = new DescriptorImage { Sampler = sampler, View = texture.Read, Layout = Vk.LayoutRead };
        var write = new WriteDescriptor
        {
            Set = set,
            Binding = binding,
            DescriptorType = Vk.DescriptorImage,
            Image = &image,
        };
        Vk.UpdateDescriptorSets(_gpu!.Device, 1, &write, 0, 0);
    }

    // ---- Reading a frame back ----------------------

    public void ReadPixels(Span<byte> rgba)
    {
        if (!IsOffscreen)
        {
            throw new InvalidOperationException("ReadPixels needs an offscreen renderer.");
        }

        if (_targetTexture is null or { Image: 0 })
        {
            throw new InvalidOperationException("Nothing has been rendered.");
        }

        int bytes = (int)_targetTexture.Width * (int)_targetTexture.Height * 4;
        if (rgba.Length < bytes)
        {
            throw new ArgumentException("Buffer too small.", nameof(rgba));
        }

        Record();
        if (_download.Size != (ulong)bytes)
        {
            Retire(ref _download);
            _download = _gpu!.MakeHostBuffer((ulong)bytes, Vk.BufferCopyTarget, Vk.MemoryHostCached);
        }

        LayOut(_targetTexture, Vk.LayoutCopySource);
        var copy = new BufferImageCopy { Width = _targetTexture.Width, Height = _targetTexture.Height };
        Vk.CmdCopyImageToBuffer(
            Commands, _targetTexture.Image, Vk.LayoutCopySource, _download.Buffer, 1, &copy);
        var barrier = new BufferBarrier
        {
            SourceAccess = Vk.AccessCopyWrite,
            DestinationAccess = Vk.AccessHostRead,
            Buffer = _download.Buffer,
            Size = (ulong)bytes,
        };
        Vk.CmdPipelineBarrier(Commands, Vk.StageCopy, Vk.StageHost, 0, 0, null, 1, &barrier, 0, null);
        FrameSlot slot = _slots[_slotCursor];
        Submit(wait: 0, signal: 0);
        WaitFor(slot);
        if (_lossReason != null)
        {
            throw new InvalidOperationException($"The frame couldn't be read back: {_lossReason}");
        }

        new ReadOnlySpan<byte>(_download.Data, bytes).CopyTo(rgba);
    }
}
