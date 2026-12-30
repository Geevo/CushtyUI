using CushtyUI.Rendering;
using CushtyUI.Scene;

namespace CushtyUI.Graphics.Metal;

// What the renderer makes on its device (buffers, textures, a queue), the command buffer a frame is encoded in, and
// letting go of it all.
internal sealed unsafe partial class MetalRenderer
{
    // Each frame in flight has its own buffers of the scene's data, written while the other is drawn.
    private readonly nint[] _quadBuffers = new nint[FramesInFlight];
    private uint _quadCapacity;
    private readonly nint[] _transformBuffers = new nint[FramesInFlight];
    private uint _transformCapacity;

    private nint _pass;   // the render pass descriptor, set again for each pass
    private nint _colour; // its colour attachment

    private void CreateDeviceResources()
    {
        _gpu = Gpu.Take();
        nint pool = ObjC.PoolPush();
        try
        {
            _queue = _gpu.TakeQueue();
            LargestBlockImage = ReadsBlocks(_gpu.Device) ? LargestTextureSide : 0;
            _format = IsOffscreen ? Mtl.FormatRgba8 : Mtl.FormatBgra8;
            _pass = ObjC.Retain(ObjC.Send(ObjC.PassDescriptorClass, Sel.PassDescriptor));
            _colour = ObjC.Send(ObjC.Send(_pass, Sel.ColorAttachments), Sel.ObjectAtIndex, 0);
            ObjC.Call(_colour, Sel.SetStoreAction, Mtl.StoreStore);
            CreateLayerBasics();
            CreateBackdropBasics();
            MakeTexture(ref _atlasTexture, 1, 1, 1, Mtl.FormatR8, target: false);
            MakeTexture(ref _colorAtlasTexture, 1, 1, 1, Mtl.FormatBgra8, target: false);
            MakeTexture(ref _imageAtlasTexture, 1, 1, 1, Mtl.FormatRgba8, target: false);
            EnsureTransformCapacity(16);
            EnsureQuadCapacity(256);
        }
        finally
        {
            ObjC.PoolPop(pool);
        }
    }

    // ---- Commands ----------------------------------

    // The command buffer this frame's work goes in, begun the first time it's asked for.
    private nint Commands
    {
        get
        {
            if (_commands == 0)
            {
                _commands = ObjC.Retain(ObjC.Send(_queue, Sel.CommandBuffer));
            }

            return _commands;
        }
    }

    // Sends what was encoded outside a frame (an atlas's upload) on its way.
    private void Commit()
    {
        if (_commands == 0)
        {
            return;
        }

        ObjC.Call(_commands, Sel.Commit);
        ObjC.Release(ref _commands);
    }

    private nint BeginPass(nint target, int slice, bool clear, ColorF colour)
    {
        ObjC.Call(_colour, Sel.SetTexture, target);
        ObjC.Call(_colour, Sel.SetSlice, slice);
        ObjC.Call(_colour, Sel.SetLoadAction, clear ? Mtl.LoadClear : Mtl.LoadLoad);
        if (clear)
        {
            var premultiplied = new ClearColor
            {
                R = colour.R * colour.A,
                G = colour.G * colour.A,
                B = colour.B * colour.A,
                A = colour.A,
            };
            ObjC.Call(_colour, Sel.SetClearColor, premultiplied);
        }

        return ObjC.Send(Commands, Sel.RenderEncoder, _pass);
    }

    private static void SetViewport(nint encoder, uint width, uint height) =>
        ObjC.Call(encoder, Sel.SetViewport, new Viewport { Width = width, Height = height, Far = 1 });

    private static void SetScissor(nint encoder, int x, int y, int width, int height) =>
        ObjC.Call(encoder, Sel.SetScissor, new ScissorRect { X = x, Y = y, Width = width, Height = height });

    // Waits for the frame that last used this slot, and learns from it whether the device was lost.
    private void WaitForSlot(int slot)
    {
        nint commands = _slotCommands[slot];
        if (commands == 0)
        {
            return;
        }

        ObjC.Call(commands, Sel.WaitUntilCompleted);
        if (ObjC.Send(commands, Sel.Status) == Mtl.StatusError)
        {
            const nint DeviceRemoved = 11;
            nint code = ObjC.Send(ObjC.Send(commands, Sel.Error), Sel.Code);
            _lossReason ??= $"A command buffer failed: MTLCommandBufferError {code}";
            if (code == DeviceRemoved)
            {
                _gpu!.IsLost = true;
            }
        }

        ObjC.Release(ref _slotCommands[slot]);
    }

    // ---- Buffers and textures ----------------------

    // Copies whole rows of pixels into a texture, from its left edge, through a buffer of their own the GPU reads in
    // order with the frames.
    private void Upload(nint texture, byte* rows, int rowBytes, int y, int width, int height) =>
        Upload(texture, rows, rowBytes, (nint)rowBytes * height, y, width, height);

    // The same where a row of bytes isn't a row of pixels: a compressed picture's holds four.
    private void Upload(nint texture, byte* rows, int rowBytes, nint length, int y, int width, int height)
    {
        nint staging = ObjC.Send(_gpu!.Device, Sel.NewBufferWithBytes, (nint)rows, length, Mtl.SharedWriteCombined);
        if (staging == 0)
        {
            _lossReason ??= "Metal couldn't make an upload buffer.";
            return;
        }

        nint blit = ObjC.Send(Commands, Sel.BlitEncoder);
        var size = new Size3 { Width = width, Height = height, Depth = 1 };
        ObjC.SendBufferToTexture(blit, staging, rowBytes, length, size, texture, new Origin3 { Y = y });
        ObjC.Call(blit, Sel.EndEncoding);
        ObjC.Release(ref staging);
    }

    private static void UploadBuffer<T>(nint buffer, ReadOnlySpan<T> items) where T : unmanaged
    {
        if (items.IsEmpty)
        {
            return;
        }

        fixed (T* data = items)
        {
            long bytes = (long)items.Length * sizeof(T);
            Buffer.MemoryCopy(data, (void*)ObjC.Send(buffer, Sel.Contents), bytes, bytes);
        }
    }

    private nint MakeBuffer(uint bytes)
    {
        nint buffer = ObjC.Send(_gpu!.Device, Sel.NewBuffer, (nint)bytes, Mtl.SharedWriteCombined);
        return buffer != 0 ? buffer : throw new InvalidOperationException($"Metal couldn't make a {bytes} B buffer.");
    }

    // Makes a texture in place of what it held: the frames still drawing with the old one keep it until they end.
    private void MakeTexture(ref nint texture, uint width, uint height, int layers, nint format, bool target)
    {
        ObjC.Release(ref texture);
        nint descriptor = ObjC.Send(
            ObjC.TextureDescriptorClass, Sel.TextureDescriptor, format, (nint)Math.Max(1u, width),
            (nint)Math.Max(1u, height), 0);
        if (layers > 1)
        {
            ObjC.Call(descriptor, Sel.SetTextureType, Mtl.Texture2DArray);
            ObjC.Call(descriptor, Sel.SetArrayLength, layers);
        }

        ObjC.Call(descriptor, Sel.SetUsage, Mtl.UsageShaderRead | (target ? Mtl.UsageRenderTarget : 0));
        ObjC.Call(descriptor, Sel.SetStorageMode, Mtl.StoragePrivate);
        texture = ObjC.Send(_gpu!.Device, Sel.NewTexture, descriptor);
        if (texture == 0)
        {
            throw new InvalidOperationException($"Metal couldn't make a {width}x{height} texture.");
        }
    }

    private void EnsureQuadCapacity(int count) =>
        EnsureCapacity(_quadBuffers, ref _quadCapacity, 256, count, QuadPrimitive.SizeInBytes);

    private void EnsureTransformCapacity(int count) =>
        EnsureCapacity(_transformBuffers, ref _transformCapacity, 16, count, TransformPrimitive.SizeInBytes);

    // Grows every frame's buffer together, so a growth is counted once.
    private void EnsureCapacity(nint[] buffers, ref uint capacity, uint least, int count, int stride)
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

        for (int slot = 0; slot < FramesInFlight; slot++)
        {
            ObjC.Release(ref buffers[slot]);
            buffers[slot] = MakeBuffer(capacity * (uint)stride);
        }
    }

    private void ReleaseBuffers(nint[] buffers, ref uint capacity)
    {
        for (int slot = 0; slot < FramesInFlight; slot++)
        {
            ObjC.Release(ref buffers[slot]);
        }

        capacity = 0;
    }

    private void EnsureSceneTexture()
    {
        uint width = _plan.Room.For(_sceneWidth, _width, MaxTextureSide);
        uint height = _plan.Room.For(_sceneHeight, _height, MaxTextureSide);
        if (_sceneTexture != 0 && _sceneWidth == width && _sceneHeight == height)
        {
            return;
        }

        _sceneWidth = width;
        _sceneHeight = height;
        MakeTexture(ref _sceneTexture, width, height, 1, _format, target: true);
    }

    public void ReleaseWindowSized()
    {
        if (_gpu == null)
        {
            return;
        }

        nint pool = ObjC.PoolPush();
        Commit();
        for (int slot = 0; slot < FramesInFlight; slot++)
        {
            WaitForSlot(slot);
        }

        ReleaseDrawable();
        if (!IsOffscreen)
        {
            ReleaseDrawables(_native.Window);
        }

        if (_overLayer != 0)
        {
            ReleaseDrawables(_overLayer);
        }

        LeaveLayers();
        ObjC.Release(ref _targetTexture);
        ObjC.Release(ref _sceneTexture);
        _sceneWidth = _sceneHeight = 0;
        ReleaseBackdropTextures();
        ObjC.Release(ref _backdropTexture);
        ReleaseLayerTextures();
        _needsReconfigure = true;
        ObjC.PoolPop(pool);
    }

    // A layer keeps its drawables, its device taken away or not, and drops one of another size only as that one's turn
    // comes. So each is given a pixel to show in its place; the next frame sets the layer's size again.
    private static void ReleaseDrawables(nint layer)
    {
        const int MostDrawables = 3; // a CAMetalLayer's maximumDrawableCount, unless told
        ObjC.Call(layer, Sel.SetDrawableSize, width: 1, height: 1);
        for (int turn = 0; turn < MostDrawables; turn++)
        {
            nint pool = ObjC.PoolPush();
            nint pixel = ObjC.Send(layer, Sel.NextDrawable);
            if (pixel != 0)
            {
                ObjC.Call(pixel, Sel.Present);
            }

            ObjC.PoolPop(pool);
        }
    }

    private void ReleaseDeviceResources()
    {
        if (_gpu == null)
        {
            return;
        }

        nint pool = ObjC.PoolPush();
        _inFrame = false;
        Commit();
        for (int slot = 0; slot < FramesInFlight; slot++)
        {
            WaitForSlot(slot);
        }

        ReleaseDrawable();
        LeaveLayers();
        _surfaces?.Dispose();
        ObjC.Release(ref _targetTexture);
        ObjC.Release(ref _sceneTexture);
        _sceneWidth = _sceneHeight = 0;
        ReleaseBackdrop();
        ReleaseLayers();
        ReleaseBuffers(_quadBuffers, ref _quadCapacity);
        ReleaseBuffers(_transformBuffers, ref _transformCapacity);
        ObjC.Release(ref _atlasTexture);
        _atlasVersion = -1;
        _atlasSource = null;
        ObjC.Release(ref _colorAtlasTexture);
        _colorAtlasVersion = -1;
        _colorAtlasSource = null;
        ObjC.Release(ref _imageAtlasTexture);
        BlockTextures.Release();
        _imageAtlasVersion = -1;
        _imageAtlasSource = null;
        ObjC.Release(ref _download);
        _downloadBytes = 0;
        ObjC.Release(ref _pass);
        _colour = 0;
        if (_queue != 0)
        {
            _gpu.GiveBack(_queue);
            _queue = 0;
        }

        ObjC.PoolPop(pool);
        _gpu = null;
    }
}
