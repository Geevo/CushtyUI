using CushtyUI.Diagnostics;
using CushtyUI.Imaging;
using CushtyUI.Platform;
using CushtyUI.Rendering;
using CushtyUI.Scene;
using CushtyUI.Text;

namespace CushtyUI.Graphics.Gles;

/// <summary>
/// The renderer on OpenGL ES 3.0, for Linux where Vulkan can't start (a virtual machine, an older GPU, a remote
/// session): the same quads, passes and shaders as the others, their GLSL ES made by eng/gles-shaders.cs. What they
/// read from storage buffers elsewhere is in float textures here. Thread-affine: create, render, and dispose on the
/// same (render) thread. Steady-state frames perform zero managed allocations.
/// </summary>
internal sealed unsafe partial class GlesRenderer : IRenderer
{
    /// <summary>Texels a row of a buffer's texture: the shaders' data_texel divides by it.</summary>
    internal const int DataWidth = 1024;

    private const int FramesInFlight = 2;

    // The texture units the quad shader reads, in the order of its samplers.
    private const int AtlasUnit = 0, ColorAtlasUnit = 1, ImageAtlasUnit = 2, BackdropUnit = 3, LayerUnit = 4;
    private const int QuadUnit = 5, TransformUnit = 6, GlassUnit = 7, LiquidUnit = 8;

    // The storage buffers' bindings, as eng/gles-shaders.cs gives them: quads, transforms, glasses, liquids.
    private const int DataBindings = 4;

    private readonly NativeSurface _native;
    private readonly PresentPacing _pacing;
    private readonly FramePlan _plan = new();

    private GlesTexture? _atlasTexture;
    private int _atlasVersion = -1;
    private GlyphCache? _atlasSource;
    private GlesTexture? _colorAtlasTexture;
    private int _colorAtlasVersion = -1;
    private AtlasPage? _colorAtlasSource;
    private GlesTexture? _imageAtlasTexture;
    private int _imageAtlasVersion = -1;
    private AtlasPage? _imageAtlasSource;

    private uint _width, _height;
    private uint _wantWidth, _wantHeight;
    private bool _needsReconfigure;
    private bool _inFrame;
    private GlesTexture? _targetTexture; // offscreen
    private GlesTexture? _sceneTexture;  // windowed with glass, which reads what is under it

    // Off screen, drawing into a pbuffer as into a window (CUSHTY_TEST_GLES_TARGET=window): its rows bottom up, read
    // back turned over, so that the tests see what a window shows.
    private readonly bool _likeAWindow;
    private uint _sceneWidth, _sceneHeight;

    // Offscreen frames the GPU hasn't finished, so a fast loop can't queue without end.
    private readonly nint[] _frameFences = new nint[FramesInFlight];
    private int _frameCursor;

    private string? _lossReason;

    public string AdapterName { get; private set; } = "unknown";
    public string BackendName => "opengles";
    public string ProviderName => "CushtyUI";
    public string PresentModeName => _pacing.ToString();
    public bool PresentWaits => _pacing == PresentPacing.Fifo && _native.Kind != NativeSurfaceKind.Wayland;
    public string SurfaceFormatName => "R8G8B8A8Unorm";
    public string? DeviceError => null;
    public bool DeviceLost => _lossReason != null;
    public string? DeviceLossReason => _lossReason;
    public bool IsSoftware { get; private set; }
    public bool IsOffscreen { get; }
    public bool CanBeTransparent { get; private set; }
    public bool Transparent { get; set; }
    public float Origin { get; set; }
    public int PixelWidth => (int)_width;
    public int PixelHeight => (int)_height;
    public bool ResizePending => _needsReconfigure;
    public uint MaxTextureSide { get; private set; } = 4096;
    public uint LargestBlockImage { get; private set; }
    public bool GpuTimingSupported => false;
    public SampleWindow? GpuTimes { get; set; }
    public long AtlasUploadBytes { get; private set; }
    public int QuadBufferGrowths { get; private set; }

    public int FramesUnfinished
    {
        get
        {
            int unfinished = 0;
            for (int i = 0; i < FramesInFlight; i++)
            {
                if (_frameFences[i] != 0 && !IsFinished(i))
                {
                    unfinished++;
                }
            }

            return unfinished;
        }
    }

    public GlesRenderer(
        NativeSurface native, int pixelWidth, int pixelHeight, PresentPacing pacing = PresentPacing.Fifo)
    {
        if (native.Kind is not (NativeSurfaceKind.Wayland or NativeSurfaceKind.Xcb))
        {
            throw new InvalidOperationException(
                $"OpenGL ES draws to CushtyUI's Wayland and X11 windows, not {native.Kind}.");
        }

        _native = native;
        _pacing = pacing;
        Start(pixelWidth, pixelHeight);
    }

    private GlesRenderer(int pixelWidth, int pixelHeight)
    {
        IsOffscreen = true;
        _likeAWindow = Environment.GetEnvironmentVariable("CUSHTY_TEST_GLES_TARGET") == "window";
        Start(pixelWidth, pixelHeight);
    }

    public static GlesRenderer CreateOffscreen(int pixelWidth, int pixelHeight) => new(pixelWidth, pixelHeight);

    // The window's surface is made here rather than with the first frame, so that a window OpenGL ES can't draw to is
    // known at once; a failure lets go of all that was made.
    private void Start(int pixelWidth, int pixelHeight)
    {
        try
        {
            if (Environment.GetEnvironmentVariable("CUSHTY_TEST_GLES_FAILS") == "device")
            {
                throw new InvalidOperationException("CUSHTY_TEST_GLES_FAILS=device");
            }

            CreateDeviceResources();
            Resize(pixelWidth, pixelHeight);
            ConfigureTarget();
        }
        catch
        {
            ReleaseDeviceResources();
            throw;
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
            SyncAtlas(ref _atlasTexture, gray, isNew, AtlasFormat.Gray);
            if (cache.Color is { } color)
            {
                bool isNewColor = !ReferenceEquals(color, _colorAtlasSource) || color.Version != _colorAtlasVersion;
                _colorAtlasSource = color;
                _colorAtlasVersion = color.Version;
                SyncAtlas(ref _colorAtlasTexture, color, isNewColor, AtlasFormat.Bgra);
            }
        }

        if (images?.Page is { } page && (page.UsedHeight > 0 || _imageAtlasSource != null))
        {
            bool isNew = !ReferenceEquals(page, _imageAtlasSource) || page.Version != _imageAtlasVersion;
            _imageAtlasSource = page;
            _imageAtlasVersion = page.Version;
            SyncAtlas(ref _imageAtlasTexture, page, isNew, AtlasFormat.Rgba);
        }
    }

    private void SyncAtlas(ref GlesTexture? texture, AtlasPage page, bool isNew, AtlasFormat format)
    {
        bool dirty = page.TryTakeDirty(out int x, out int y, out int width, out int height);
        if (isNew)
        {
            MakeAtlas(ref texture, page.Size, format);
            (x, y, width, height) = (0, 0, page.Size, page.UsedHeight);
        }
        else if (!dirty)
        {
            return;
        }

        if (width <= 0 || height <= 0)
        {
            return;
        }

        uint pixelFormat = format == AtlasFormat.Gray ? Gl.Red : Gl.Rgba;
        Gl.BindTexture(Gl.Texture2D, texture!.Name);
        Gl.PixelStorei(Gl.UnpackAlignment, 1);
        Gl.PixelStorei(Gl.UnpackRowLength, page.Size);
        fixed (byte* pixels = page.Pixels)
        {
            byte* first = pixels + (((y * page.Size) + x) * page.BytesPerPixel);
            Gl.TexSubImage2D(Gl.Texture2D, 0, x, y, width, height, pixelFormat, Gl.UnsignedByte, first);
        }

        Gl.PixelStorei(Gl.UnpackRowLength, 0);
        Gl.PixelStorei(Gl.UnpackAlignment, 4);
        AtlasUploadBytes += (long)width * height * page.BytesPerPixel;
    }

    public void Prepare(int quadCapacity, GlyphCache? glyphs, ImageCache? images = null)
    {
        if (!MakeCurrent())
        {
            return;
        }

        int before = QuadBufferGrowths;
        EnsureData(ref _quadData, quadCapacity, 256, QuadPrimitive.SizeInBytes);
        QuadBufferGrowths = before;
        SyncAtlases(glyphs, images);
    }

    // ---- A frame -----------------------------------

    // Changes when a glyph or an image may have moved in its atlas.
    private ulong AtlasVersions =>
        ((ulong)(uint)_atlasVersion << 40) ^ ((ulong)(uint)_colorAtlasVersion << 20) ^ (uint)_imageAtlasVersion;

    // True when the main target must be a texture of its own, as a blur reads it and the window's can't be read.
    private bool PlanFrame(Scene.Scene scene, ColorF clear, float scale)
    {
        _plan.Room.Follow(_width, _height, Environment.TickCount64);
        if (scene.Glasses.Length > 0 && scene.Quads.Length > 0)
        {
            EnsureData(ref _glassData, scene.Glasses.Length, 4, GlassPrimitive.SizeInBytes);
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

        if (IsOffscreen && !_likeAWindow)
        {
            _plan.PrepareBlurs(_width, _height, _backdropWidth, _backdropHeight);
            return false;
        }

        EnsureSceneTexture();
        _plan.PrepareBlurs(_sceneWidth, _sceneHeight, _backdropWidth, _backdropHeight);
        return true;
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
        ReadOnlySpan<QuadPrimitive> quads = scene.Quads;
        ReadOnlySpan<TransformPrimitive> transforms = scene.Transforms;
        EnsureData(ref _quadData, quads.Length, 256, QuadPrimitive.SizeInBytes);
        EnsureData(ref _transformData, transforms.Length, 16, TransformPrimitive.SizeInBytes);
        EnsureData(ref _liquidData, scene.LiquidShapes.Length, 8, LiquidShape.SizeInBytes);
        if (_surfaces != null || scene.Surfaces is { Count: > 0 })
        {
            _surfaces ??= new(() => new Surface(this));
            if (_surfaces.Update(scene.Surfaces))
            {
                _plan.ForgetBackdrops();
            }
        }

        SyncAtlases(glyphs, images);
        _hasBlockImages = BlockTextures.Prepare(scene) > 0;
        bool useSceneTarget = PlanFrame(scene, clear, scale);

        UploadData(_quadData, quads);
        UploadData(_transformData, transforms.Length > 1 ? transforms : default);
        UploadData(_liquidData, scene.LiquidShapes);
        UploadData(_glassData, _plan.Glasses);

        GlesTexture? mainTexture = useSceneTarget ? _sceneTexture : _targetTexture;
        uint mainTarget = mainTexture?.Framebuffers[0] ?? 0;
        LastLayers = scene.Layers.Length;
        for (int index = 0; index < _plan.PassCount; index++)
        {
            ref readonly FramePlan.Pass pass = ref _plan.PassAt(index);
            DrawPass(pass, quads, mainTarget, clear, scale);
            if (pass.Backdrop >= 0 && !_plan.SegmentAt(pass.Backdrop).Reused)
            {
                EncodeBackdrop(mainTexture!, pass.Backdrop);
            }
        }

        if (useSceneTarget)
        {
            CopySceneToWindow();
        }

        if (IsOffscreen)
        {
            QueueOffscreenFrame();
            return;
        }

        beforePresent?.Invoke();
        Present();
    }

    private void DrawPass(
        in FramePlan.Pass pass, ReadOnlySpan<QuadPrimitive> quads, uint mainTarget, ColorF clear, float scale)
    {
        if (!pass.Clear && pass.End <= pass.Start)
        {
            return;
        }

        uint target = pass.Target == 0 ? mainTarget : _layerTextures[pass.Target]!.Framebuffers[0];
        Gl.BindFramebuffer(Gl.Framebuffer, target);
        Gl.Viewport(0, 0, (int)_width, (int)_height);
        if (pass.Target == 0)
        {
            SetScissor(target, 0, 0, (int)_width, (int)_height);
            if (pass.Clear)
            {
                Gl.ClearColor(clear.R * clear.A, clear.G * clear.A, clear.B * clear.A, clear.A);
                Gl.Clear(Gl.ColorBufferBit);
            }
        }
        else
        {
            _plan.LayerScissor(quads[pass.Area], out int x, out int y, out int width, out int height);
            SetScissor(target, x, y, width, height);
            if (pass.Clear && width > 0 && height > 0)
            {
                Gl.ClearColor(0, 0, 0, 0);
                Gl.Clear(Gl.ColorBufferBit);
            }
        }

        if (pass.End > pass.Start)
        {
            DrawQuads(pass, quads, target, scale);
        }
    }

    // A scissor in the scene's pixels, top down: the window's rows are GL's, bottom up, a texture's top down.
    private void SetScissor(uint target, int x, int y, int width, int height)
    {
        int row = target == 0 ? (int)_height - y - height : y;
        Gl.Scissor(x, row, Math.Max(0, width), Math.Max(0, height));
    }

    private void DrawQuads(in FramePlan.Pass pass, ReadOnlySpan<QuadPrimitive> quads, uint target, float scale)
    {
        Gl.UseProgram(_quadProgram);
        Gl.Enable(Gl.Blend);
        Gl.Uniform2f(_quadUniforms.Viewport, _width, _height);
        Gl.Uniform1f(_quadUniforms.Scale, scale);
        Gl.Uniform2f(_quadUniforms.Origin, Origin, Origin);
        Gl.Uniform2f(_quadUniforms.Window, target == 0 ? 1 : 0, _height);
        BindTexture(AtlasUnit, _atlasTexture!.Name, _nearestSampler);
        BindTexture(ColorAtlasUnit, _colorAtlasTexture!.Name, _nearestSampler);
        BindTexture(BackdropUnit, _backdropTexture!.Name, _linearSampler, Gl.Texture2DArray);
        BindTexture(LayerUnit, LayerSource(pass.Target).Name, _nearestSampler);
        BindData(QuadUnit, 0, _quadData);
        BindData(TransformUnit, 1, _transformData);
        BindData(GlassUnit, 2, _glassData);
        BindData(LiquidUnit, 3, _liquidData);
        uint images = pass.Surface == 0 ? _imageAtlasTexture!.Name : _surfaces![pass.Surface].Texture;
        var runs = new ImageRuns(quads, pass.Start, pass.End, _hasBlockImages);
        while (runs.MoveNext())
        {
            uint read = runs.Image == 0 ? images : BlockTextures[runs.Image].Name;
            BindTexture(ImageAtlasUnit, read, _nearestSampler);
            Gl.Uniform1ui(_quadUniforms.FirstQuad, (uint)runs.Start);
            Gl.DrawArraysInstanced(Gl.TriangleStrip, 0, 4, runs.End - runs.Start);
        }
    }

    private void BindData(int unit, uint binding, in ShaderData data)
    {
        if (data.IsBuffer)
        {
            Gl.BindBufferBase(Gl.ShaderStorageBuffer, binding, data.Name);
        }
        else
        {
            BindTexture(unit, data.Name, _nearestSampler);
        }
    }

    private static void BindTexture(int unit, uint texture, uint sampler, uint kind = Gl.Texture2D)
    {
        Gl.ActiveTexture(Gl.Texture0 + (uint)unit);
        Gl.BindTexture(kind, texture);
        Gl.BindSampler((uint)unit, sampler);
    }

    public void ForceDeviceLoss() => _lossReason = "forced";

    public void RecreateDevice(AdapterUse use = AdapterUse.GpuOnly)
    {
        ReleaseDeviceResources();
        _lossReason = null;
        CreateDeviceResources();
        _needsReconfigure = true;
    }

    public void Dispose() => ReleaseDeviceResources();

    private enum AtlasFormat : byte
    {
        Gray,
        Bgra,
        Rgba,
    }
}
