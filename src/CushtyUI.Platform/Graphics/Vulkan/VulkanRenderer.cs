using System.Diagnostics.CodeAnalysis;
using System.Runtime.InteropServices;
using CushtyUI.Diagnostics;
using CushtyUI.Imaging;
using CushtyUI.Platform;
using CushtyUI.Rendering;
using CushtyUI.Scene;
using CushtyUI.Text;

namespace CushtyUI.Graphics.Vulkan;

/// <summary>
/// The renderer on Vulkan itself, for Linux: the same quads, shaders and passes as the others, with nothing
/// between them and the driver. Thread-affine: create, render, and dispose on the same (render) thread.
/// Steady-state frames perform zero managed allocations.
/// </summary>
internal sealed unsafe partial class VulkanRenderer : IRenderer
{
    [StructLayout(LayoutKind.Sequential)]
    private struct Globals
    {
        public float ViewportWidth, ViewportHeight, Scale;
        public uint FirstQuad;
        public float OriginX, OriginY, Pad2, Pad3;
    }

    private const int FramesInFlight = 2;

    private NativeSurface _native;
    private readonly PresentPacing _pacing;
    private readonly FramePlan _plan = new();
    private readonly FrameSlot[] _slots = [new FrameSlot(), new FrameSlot()];
    private int _slotCursor;
    private bool _recording; // the cursor's slot has commands begun
    private Gpu? _gpu;
    private AdapterUse _gpuUse; // what _gpu was asked for as
    private Programs? _programs;
    private ulong _descriptors;
    private int _format;

    private uint _quadCapacity, _transformCapacity, _glassCapacity, _liquidCapacity, _constantCapacity;
    private uint _constantsUsed;

    private Texture? _atlasTexture;
    private int _atlasVersion = -1;
    private GlyphCache? _atlasSource;
    private Texture? _colorAtlasTexture;
    private int _colorAtlasVersion = -1;
    private AtlasPage? _colorAtlasSource;
    private Texture? _imageAtlasTexture;
    private int _imageAtlasVersion = -1;
    private AtlasPage? _imageAtlasSource;

    private uint _width, _height;
    private uint _wantWidth, _wantHeight;
    private bool _needsReconfigure;
    private bool _inFrame;
    private Texture? _targetTexture; // offscreen
    private Texture? _sceneTexture;  // windowed with glass, which reads what is under it
    private HostBuffer _download;

    private string? _lossReason;

    public string AdapterName => _gpu?.Name ?? "unknown";
    public string BackendName => "vulkan";
    public string ProviderName => "CushtyUI";
    public string PresentModeName => _presentMode switch
    {
        Vk.PresentImmediate => "Immediate",
        Vk.PresentMailbox => "Mailbox",
        _ => "Fifo",
    };
    public bool PresentWaits => _presentMode == Vk.PresentFifo;
    public string SurfaceFormatName => _format == Vk.FormatBgra8 ? "B8G8R8A8Unorm" : "R8G8B8A8Unorm";
    public string? DeviceError => null;
    public bool DeviceLost => _lossReason != null;
    public string? DeviceLossReason => _lossReason;
    public bool IsSoftware => _gpu?.IsSoftware ?? false;
    public bool IsOffscreen { get; }
    public bool CanBeTransparent { get; private set; }
    public float Origin { get; set; }
    public int PixelWidth => (int)_width;
    public int PixelHeight => (int)_height;
    public bool ResizePending => _needsReconfigure;
    public uint MaxTextureSide => _gpu?.MaxImageSide ?? 0;
    public uint LargestBlockImage => _gpu is { ReadsBlocks: true } gpu ? gpu.MaxImageSide : 0;
    public bool GpuTimingSupported => false;
    public SampleWindow? GpuTimes { get; set; }
    public long AtlasUploadBytes { get; private set; }
    public int QuadBufferGrowths { get; private set; }

    /// <summary>The window shows what is behind it where nothing is drawn.</summary>
    public bool Transparent
    {
        get;
        set
        {
            if (field != value)
            {
                field = value;
                _needsReconfigure |= CanBeTransparent;
            }
        }
    }

    public int FramesUnfinished
    {
        get
        {
            int unfinished = 0;
            foreach (FrameSlot slot in _slots)
            {
                if (slot.Queued && Vk.GetFenceStatus(_gpu!.Device, slot.Finished) == Vk.NotReady)
                {
                    unfinished++;
                }
            }

            return unfinished;
        }
    }

    public VulkanRenderer(
        NativeSurface native, int pixelWidth, int pixelHeight, PresentPacing pacing = PresentPacing.Fifo)
    {
        _native = native;
        _pacing = pacing;
        CreateDeviceResources(AdapterUse.Display);
        Resize(pixelWidth, pixelHeight);
    }

    private VulkanRenderer(int pixelWidth, int pixelHeight)
    {
        IsOffscreen = true;
        CreateDeviceResources(AdapterUse.Display);
        Resize(pixelWidth, pixelHeight);
    }

    public static VulkanRenderer CreateOffscreen(int pixelWidth, int pixelHeight) => new(pixelWidth, pixelHeight);

    private static readonly Lock DeviceLock = new();
    private static readonly Stack<Gpu> FreeOffscreenDevices = new();
    private static Task<Gpu>? s_startedDevice;
    private static int s_offscreenDevicesCreated;

    internal static int OffscreenDeviceCount => Volatile.Read(ref s_offscreenDevicesCreated);

    /// <summary>
    /// Starts making the device the first renderer will use, and a window's pipelines on it, on a thread of its own,
    /// beside the app's fonts and window.
    /// </summary>
    public static Task StartDevice() => s_startedDevice ??= Task.Run(() =>
    {
        Gpu gpu = Gpu.Make(AdapterUse.Display);
        gpu.ProgramsFor(Vk.FormatBgra8);
        return gpu;
    });

    /// <summary>What Vulkan has to draw on here, from its devices' types: none is made.</summary>
    public static AdapterKind Probe() => Gpu.Probe();

    private static Gpu TakeDevice(bool offscreen, AdapterUse use)
    {
        // After a loss the device is never the lost one, and is on the adapter asked for.
        if (use != AdapterUse.Display)
        {
            return offscreen ? Gpu.Make(use) : Gpu.TakeForWindow(use);
        }

        if (offscreen && TryTakePooled(out Gpu? pooled))
        {
            return pooled;
        }

        Gpu? started = Interlocked.Exchange(ref s_startedDevice, null)?.GetAwaiter().GetResult();
        if (!offscreen)
        {
            return Gpu.TakeForWindow(use, started);
        }

        if (started != null)
        {
            return started;
        }

        Interlocked.Increment(ref s_offscreenDevicesCreated);
        return Gpu.Make(use);
    }

    private static bool TryTakePooled([NotNullWhen(true)] out Gpu? gpu)
    {
        lock (DeviceLock)
        {
            return FreeOffscreenDevices.TryPop(out gpu);
        }
    }

    /// <summary>Lets go of the devices kept for the next picture drawn off screen, which then makes its own.</summary>
    public static void ReleaseSpareDevices()
    {
        while (TryTakePooled(out Gpu? spare))
        {
            spare.Release();
        }
    }

    // ---- Glyphs and images -------------------------

    private void SyncAtlases(GlyphCache? cache, ImageCache? images)
    {
        if (cache != null)
        {
            AtlasPage gray = cache.Gray;
            bool isNew = !ReferenceEquals(cache, _atlasSource) || gray.Version != _atlasVersion;
            _atlasSource = cache;
            _atlasVersion = gray.Version;
            SyncAtlas(ref _atlasTexture, gray, isNew, Vk.FormatR8);
            if (cache.Color is { } color)
            {
                bool isNewColor = !ReferenceEquals(color, _colorAtlasSource) || color.Version != _colorAtlasVersion;
                _colorAtlasSource = color;
                _colorAtlasVersion = color.Version;
                SyncAtlas(ref _colorAtlasTexture, color, isNewColor, Vk.FormatBgra8);
            }
        }

        if (images?.Page is { } page && (page.UsedHeight > 0 || _imageAtlasSource != null))
        {
            bool isNew = !ReferenceEquals(page, _imageAtlasSource) || page.Version != _imageAtlasVersion;
            _imageAtlasSource = page;
            _imageAtlasVersion = page.Version;
            SyncAtlas(ref _imageAtlasTexture, page, isNew, Vk.FormatRgba8);
        }
    }

    private void SyncAtlas(ref Texture? texture, AtlasPage page, bool isNew, int format)
    {
        Texture? smaller = isNew && texture?.Page == page && texture.Taken == page.Taken ? texture : null;
        bool dirty = page.TryTakeDirty(out int x, out int y, out int width, out int height);
        if (smaller != null)
        {
            // The page grew: what this texture has is copied on the GPU, and only what changed is sent.
            texture = null;
            MakeTexture(ref texture, (uint)page.Size, (uint)page.Size, 1, format, target: false);
            CopyCorner(smaller, texture!);
            LayOut(texture!, Vk.LayoutRead);
            Retire(smaller);
        }
        else if (isNew)
        {
            MakeTexture(ref texture, (uint)page.Size, (uint)page.Size, 1, format, target: false);
            LayOut(texture!, Vk.LayoutRead);
            (x, y, width, height) = (0, 0, page.Size, page.UsedHeight);
        }
        else if (!dirty)
        {
            return;
        }

        (texture!.Page, texture.Taken) = (page, page.Taken);
        if (width <= 0 || height <= 0)
        {
            return;
        }

        int rowBytes = width * page.BytesPerPixel;
        int pageRowBytes = page.Size * page.BytesPerPixel;
        byte* staging = Stage((ulong)rowBytes * (ulong)height, out ulong buffer, out ulong offset);
        for (int row = 0; row < height; row++)
        {
            int start = ((y + row) * pageRowBytes) + (x * page.BytesPerPixel);
            page.Pixels.AsSpan(start, rowBytes).CopyTo(new Span<byte>(staging + ((long)row * rowBytes), rowBytes));
        }

        var copy = new BufferImageCopy
        {
            BufferOffset = offset,
            X = x,
            Y = y,
            Width = (uint)width,
            Height = (uint)height,
        };
        LayOut(texture, Vk.LayoutCopyTarget);
        Vk.CmdCopyBufferToImage(Commands, buffer, texture.Image, Vk.LayoutCopyTarget, 1, &copy);
        LayOut(texture, Vk.LayoutRead);
        AtlasUploadBytes += (long)width * height * page.BytesPerPixel;
    }

    // All of a texture, into the top left of a bigger one.
    private void CopyCorner(Texture source, Texture target)
    {
        LayOut(source, Vk.LayoutCopySource);
        LayOut(target, Vk.LayoutCopyTarget);
        var copy = new ImageCopy { Width = source.Width, Height = source.Height };
        Vk.CmdCopyImage(
            Commands, source.Image, Vk.LayoutCopySource, target.Image, Vk.LayoutCopyTarget, 1, &copy);
    }

    public void Prepare(int quadCapacity, GlyphCache? glyphs, ImageCache? images = null)
    {
        Record();
        int before = QuadBufferGrowths;
        EnsureCapacity(ref _quadCapacity, LeastQuads, quadCapacity);
        QuadBufferGrowths = before;
        SyncAtlases(glyphs, images);
    }

    // ---- A frame -----------------------------------

    // Changes when a glyph or an image may have moved in its atlas.
    private ulong AtlasVersions =>
        ((ulong)(uint)_atlasVersion << 40) ^ ((ulong)(uint)_colorAtlasVersion << 20) ^ (uint)_imageAtlasVersion;

    // True when the main target must be a texture of its own, as a blur reads it and a window's image can't be read.
    private bool PlanFrame(Scene.Scene scene, ColorF clear, float scale)
    {
        _plan.Room.Follow(_width, _height, Environment.TickCount64);
        if (scene.Glasses.Length > 0 && scene.Quads.Length > 0)
        {
            EnsureBackdropTextures();
        }

        _plan.Make(scene, clear, scale, Origin, _width, _height, AtlasVersions);
        if (_plan.LayerDepths > 0)
        {
            EnsureLayerTextures(_plan.LayerDepths);
        }

        if (_plan.Blurs == 0)
        {
            return false;
        }

        if (!IsOffscreen)
        {
            EnsureSceneTexture();
        }

        Texture source = IsOffscreen ? _targetTexture! : _sceneTexture!;
        _plan.PrepareBlurs(source.Width, source.Height, _backdropWidth, _backdropHeight);
        return !IsOffscreen;
    }

    public void EndFrame(
        Scene.Scene scene,
        ColorF clear,
        float scale,
        GlyphCache? glyphs = null,
        ImageCache? images = null,
        Action? beforePresent = null)
    {
        if (!_inFrame)
        {
            return;
        }

        _inFrame = false;
        Record();
        ReadOnlySpan<QuadPrimitive> quads = scene.Quads;
        if (_surfaces != null || scene.Surfaces is { Count: > 0 })
        {
            _surfaces ??= new(() => new Surface(this));
            if (_surfaces.Update(scene.Surfaces))
            {
                _plan.ForgetBackdrops();
            }
        }

        SyncAtlases(glyphs, images);
        _blockQuads = BlockTextures.Prepare(scene);
        bool useSceneTarget = PlanFrame(scene, clear, scale);
        Texture window = IsOffscreen ? _targetTexture! : _images[_imageIndex];
        Texture mainTarget = useSceneTarget ? _sceneTexture! : window;
        FillBuffers(scene);
        DescribeSets(mainTarget);
        if (scene.HoleCount > 0 || _holes != null)
        {
            StartHoles(scene, scale);
        }

        LastLayers = scene.Layers.Length;
        for (int index = 0; index < _plan.PassCount; index++)
        {
            ref readonly FramePlan.Pass pass = ref _plan.PassAt(index);
            DrawPass(pass, quads, mainTarget, clear, scale);
            if (pass.Backdrop >= 0 && !_plan.SegmentAt(pass.Backdrop).Reused)
            {
                EncodeBackdrop(mainTarget, pass.Backdrop);
            }
        }

        _holes?.Finish();
        if (IsOffscreen)
        {
            Submit(wait: 0, signal: 0);
            return;
        }

        if (useSceneTarget)
        {
            CopySceneToWindow(window);
        }

        LayOut(window, Vk.LayoutPresent);
        Submit(_slots[_slotCursor].ImageReady, _imagesDrawn[_imageIndex]);
        beforePresent?.Invoke();
        Present();
        _holes?.Presented();
    }

    private void DrawPass(
        in FramePlan.Pass pass, ReadOnlySpan<QuadPrimitive> quads, Texture mainTarget, ColorF clear, float scale)
    {
        if (!pass.Clear && pass.End <= pass.Start)
        {
            return;
        }

        var area = new Rect { Width = _width, Height = _height };
        Texture target = mainTarget;
        ClearColor colour = default;
        if (pass.Target == 0)
        {
            colour = new ClearColor
            {
                R = clear.R * clear.A,
                G = clear.G * clear.A,
                B = clear.B * clear.A,
                A = clear.A,
            };
        }
        else
        {
            target = _layerTextures[pass.Target]!;
            _plan.LayerScissor(quads[pass.Area], out int x, out int y, out int width, out int height);
            if (width <= 0 || height <= 0)
            {
                return;
            }

            area = new Rect { X = x, Y = y, Width = (uint)width, Height = (uint)height };
        }

        LayOut(_backdropTexture!, Vk.LayoutRead);
        LayOut(pass.Surface == 0 ? LayerSource(pass.Target) : _noLayerTexture!, Vk.LayoutRead);
        LayOut(target, Vk.LayoutTarget);
        BeginPass(pass.Clear ? _programs!.ClearPass : _programs!.LoadPass, target.Framebuffers[0], area, colour);
        if (_holes is { Count: > 0 } holes)
        {
            holes.DrawPass(pass, quads, scale);
        }
        else if (pass.End > pass.Start)
        {
            DrawQuads(pass, quads, scale);
        }

        Vk.CmdEndRenderPass(Commands);
    }

    private void DrawQuads(in FramePlan.Pass pass, ReadOnlySpan<QuadPrimitive> quads, float scale)
    {
        ulong images = pass.Surface == 0 ? _slots[_slotCursor].QuadSets[pass.Target] : _surfaces![pass.Surface].Set;
        var runs = new ImageRuns(quads, pass.Start, pass.End, _blockQuads > 0);
        while (runs.MoveNext())
        {
            ulong set = runs.Image == 0 ? images : PictureSet(BlockTextures[runs.Image], pass.Target);
            DrawQuads(set, (uint)runs.Start, (uint)(runs.End - runs.Start), scale);
        }
    }

    private void DrawQuads(ulong quadSet, uint first, uint count, float scale)
    {
        var globals = new Globals
        {
            ViewportWidth = _width,
            ViewportHeight = _height,
            Scale = scale,
            FirstQuad = first,
            OriginX = Origin,
            OriginY = Origin,
        };
        const int Sets = 4;
        const int ConstantSets = 2;
        FrameSlot slot = _slots[_slotCursor];
        uint constants = WriteConstants(&globals, (uint)sizeof(Globals));
        uint* offsets = stackalloc uint[ConstantSets] { constants, constants };
        ulong* sets = stackalloc ulong[Sets]
        {
            slot.VertexSet, slot.ConstantSet, quadSet, slot.ConstantSet,
        };
        SetViewport(_width, _height);
        Vk.CmdBindPipeline(Commands, 0, _programs!.QuadPipeline);
        Vk.CmdBindDescriptorSets(Commands, 0, _programs.QuadLayout, 0, Sets, sets, ConstantSets, offsets);
        Vk.CmdDraw(Commands, 4, count, 0, 0);
    }

    public void ForceDeviceLoss() => _lossReason = "forced";

    public void RecreateDevice(AdapterUse use = AdapterUse.GpuOnly)
    {
        ReleaseDeviceResources();
        _lossReason = null;
        CreateDeviceResources(use);
        _needsReconfigure = true;
    }

    public void ChangeSurface(NativeSurface? surface)
    {
        LetSurfaceGo();
        if (surface is not { } next)
        {
            return;
        }

        _native = next;
        _needsReconfigure = true;
        int format = _format;
        try
        {
            CreateSurface();
        }
        catch (InvalidOperationException error)
        {
            _lossReason ??= error.Message;
        }

        if (_format != format)
        {
            _lossReason ??= "the new window's surface has another format";
        }
    }

    // The swapchain goes before its surface, and so do those of the sizes before it: every frame is waited for.
    private void LetSurfaceGo()
    {
        if (_surface == 0)
        {
            return;
        }

        RetireSwapchain();
        ReleaseRetiredNow();
        Vk.DestroySurface(Gpu.Instance, _surface, 0);
        _surface = 0;
    }

    // What was retired goes now, every frame waited for, rather than as later frames come round.
    private void ReleaseRetiredNow()
    {
        if (_recording)
        {
            Submit(wait: 0, signal: 0); // what a skipped frame had uploaded, kept
        }

        _gpu!.WaitIdle();
        foreach (FrameSlot slot in _slots)
        {
            ReleaseRetired(slot);
        }
    }

    public void Dispose() => ReleaseDeviceResources();
}
