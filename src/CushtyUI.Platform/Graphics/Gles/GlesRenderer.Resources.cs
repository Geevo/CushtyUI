using System.Runtime.InteropServices;
using CushtyUI.Platform;
using CushtyUI.Rendering;
using CushtyUI.Scene;

namespace CushtyUI.Graphics.Gles;

// What the renderer makes in its context (programs, samplers, textures), and letting go of it.
internal sealed unsafe partial class GlesRenderer
{
    private struct QuadUniforms
    {
        public int Viewport, Scale, FirstQuad, Origin, Window;
    }

    private struct BlurUniforms
    {
        public int InverseSource, Direction, Sigma, Radius, MaxUv;
    }

    private nint _display, _config, _context, _surface;
    private uint _quadProgram, _blurProgram;
    private QuadUniforms _quadUniforms;
    private BlurUniforms _blurUniforms;
    private uint _nearestSampler, _linearSampler;
    private uint _vertexArray;
    private ShaderData _quadData, _transformData, _glassData, _liquidData;
    private bool _halfFloatTargets;
    private bool _dataBuffers;

    private void CreateDeviceResources()
    {
        // The calls first: letting go of a context needs them, and a system can have libEGL and no libGLESv2.
        Gl.Load();
        CreateContext();
        string renderer = Gl.Text(Gl.Renderer);
        AdapterName = renderer.Length > 0 ? renderer : "OpenGL ES";
        IsSoftware = DrawsInSoftware(renderer);
        MaxTextureSide = (uint)Math.Max(2048, Gl.Integer(Gl.MaxTextureSize));
        string extensions = Gl.Text(Gl.Extensions);
        _halfFloatTargets = extensions.Contains("GL_EXT_color_buffer_float", StringComparison.Ordinal)
            || extensions.Contains("GL_EXT_color_buffer_half_float", StringComparison.Ordinal);
        bool readsBlocks = extensions.Contains("GL_EXT_texture_compression_s3tc", StringComparison.Ordinal)
            && extensions.Contains("GL_EXT_texture_compression_bptc", StringComparison.Ordinal);
        LargestBlockImage = readsBlocks ? MaxTextureSide : 0;

        _dataBuffers = HasDataBuffers();
        _quadProgram = MakeProgram("quad", _dataBuffers);
        _quadUniforms = new QuadUniforms
        {
            Viewport = Uniform(_quadProgram, "globals.viewport"u8),
            Scale = Uniform(_quadProgram, "globals.scale"u8),
            FirstQuad = Uniform(_quadProgram, "globals.first_quad"u8),
            Origin = Uniform(_quadProgram, "globals.origin"u8),
            Window = Uniform(_quadProgram, "gles_window"u8),
        };
        Gl.UseProgram(_quadProgram);
        Gl.Uniform1i(Uniform(_quadProgram, "atlas"u8), AtlasUnit);
        Gl.Uniform1i(Uniform(_quadProgram, "color_atlas"u8), ColorAtlasUnit);
        Gl.Uniform1i(Uniform(_quadProgram, "image_atlas"u8), ImageAtlasUnit);
        Gl.Uniform1i(Uniform(_quadProgram, "backdrop"u8), BackdropUnit);
        Gl.Uniform1i(Uniform(_quadProgram, "layer_tex"u8), LayerUnit);
        if (!_dataBuffers)
        {
            Gl.Uniform1i(Uniform(_quadProgram, "quads"u8), QuadUnit);
            Gl.Uniform1i(Uniform(_quadProgram, "transforms"u8), TransformUnit);
            Gl.Uniform1i(Uniform(_quadProgram, "glasses"u8), GlassUnit);
            Gl.Uniform1i(Uniform(_quadProgram, "liquids"u8), LiquidUnit);
        }

        _blurProgram = MakeProgram("blur", dataBuffers: false);
        _blurUniforms = new BlurUniforms
        {
            InverseSource = Uniform(_blurProgram, "pass_data.inv_src"u8),
            Direction = Uniform(_blurProgram, "pass_data.dir"u8),
            Sigma = Uniform(_blurProgram, "pass_data.sigma"u8),
            Radius = Uniform(_blurProgram, "pass_data.radius"u8),
            MaxUv = Uniform(_blurProgram, "pass_data.max_uv"u8),
        };
        Gl.UseProgram(_blurProgram);
        Gl.Uniform1i(Uniform(_blurProgram, "src"u8), 0);

        _nearestSampler = MakeSampler(Gl.Nearest);
        _linearSampler = MakeSampler(Gl.Linear);
        uint vertexArray;
        Gl.GenVertexArrays(1, &vertexArray);
        _vertexArray = vertexArray;
        Gl.BindVertexArray(vertexArray);
        Gl.BlendFunc(Gl.One, Gl.OneMinusSourceAlpha);
        Gl.Enable(Gl.ScissorTest);
        Gl.Disable(Gl.Dither);

        MakeAtlas(ref _atlasTexture, 1, AtlasFormat.Gray);
        MakeAtlas(ref _colorAtlasTexture, 1, AtlasFormat.Bgra);
        MakeAtlas(ref _imageAtlasTexture, 1, AtlasFormat.Rgba);
        MakeTexture(ref _noLayerTexture, 1, 1, Gl.Rgba8, target: false);
        CreateBackdropArray(1, 1);
        EnsureData(ref _transformData, 16, 16, TransformPrimitive.SizeInBytes);
        EnsureData(ref _quadData, 256, 256, QuadPrimitive.SizeInBytes);
        EnsureData(ref _glassData, 4, 4, GlassPrimitive.SizeInBytes);
        EnsureData(ref _liquidData, 8, 8, LiquidShape.SizeInBytes);
    }

    // The quads' data in shader storage buffers, as the other renderers have it, where OpenGL ES 3.1 lets both stages
    // read four. From a texture each pixel fetched its quad's texels into registers of its own, where a buffer's read
    // is one for all a quad's pixels: Intel's compiler ran out of registers for 16 pixels at a time and drew 8, and
    // typing on a UHD 620 took 14.4 ms of GPU a frame against 10.3, its frames reaching KWin's screen a refresh later.
    private static bool HasDataBuffers()
    {
        if (Environment.GetEnvironmentVariable("CUSHTY_TEST_GLES_DATA") == "textures")
        {
            return false;
        }

        int version = (Gl.Integer(Gl.MajorVersion) * 10) + Gl.Integer(Gl.MinorVersion);
        return version >= 31
            && Gl.Integer(Gl.MaxVertexShaderStorageBlocks) >= DataBindings
            && Gl.Integer(Gl.MaxFragmentShaderStorageBlocks) >= DataBindings;
    }

    // Mesa's drivers on the CPU, by the names GL_RENDERER gives them.
    internal static bool DrawsInSoftware(string renderer) => renderer.Contains("llvmpipe", StringComparison.Ordinal)
        || renderer.Contains("softpipe", StringComparison.Ordinal);

    /// <summary>
    /// What OpenGL ES 3 has to draw on here, from GL_RENDERER in a context made with no surface and let go at once:
    /// no renderer is made.
    /// </summary>
    public static AdapterKind Probe()
    {
        if (Environment.GetEnvironmentVariable("CUSHTY_TEST_GLES_FAILS") == "device")
        {
            return AdapterKind.None;
        }

        try
        {
            Gl.Load();
            nint display = EglDisplays.For(NativeSurfaceKind.Unknown, 0);
            int* wanted = stackalloc int[] { Egl.RenderableType, Egl.OpenGlEs3Bit, Egl.SurfaceType, 0, Egl.None };
            nint config;
            int count;
            if (Egl.BindApi(Egl.OpenGlEsApi) == 0 || Egl.ChooseConfig(display, wanted, &config, 1, &count) == 0
                || count == 0)
            {
                return AdapterKind.None;
            }

            int* attributes = stackalloc int[] { Egl.ContextMajorVersion, 3, Egl.ContextMinorVersion, 0, Egl.None };
            nint context = Egl.CreateContext(display, config, 0, attributes);
            if (context == 0)
            {
                return AdapterKind.None;
            }

            string renderer = "";
            if (Egl.MakeCurrent(display, 0, 0, context) != 0)
            {
                renderer = Gl.Text(Gl.Renderer);
                _ = Egl.MakeCurrent(display, 0, 0, 0);
            }

            _ = Egl.DestroyContext(display, context);
            if (renderer.Length == 0)
            {
                return AdapterKind.None;
            }

            return DrawsInSoftware(renderer) ? AdapterKind.Software : AdapterKind.Hardware;
        }
        catch (Exception error) when (error is InvalidOperationException or DllNotFoundException
            or EntryPointNotFoundException)
        {
            return AdapterKind.None;
        }
    }

    private static int Uniform(uint program, ReadOnlySpan<byte> name)
    {
        byte* text = stackalloc byte[name.Length + 1];
        name.CopyTo(new Span<byte>(text, name.Length));
        text[name.Length] = 0;
        return Gl.GetUniformLocation(program, text);
    }

    private static uint MakeSampler(uint filter)
    {
        uint sampler;
        Gl.GenSamplers(1, &sampler);
        Gl.SamplerParameteri(sampler, Gl.MinFilter, (int)filter);
        Gl.SamplerParameteri(sampler, Gl.MagFilter, (int)filter);
        Gl.SamplerParameteri(sampler, Gl.WrapS, (int)Gl.ClampToEdge);
        Gl.SamplerParameteri(sampler, Gl.WrapT, (int)Gl.ClampToEdge);
        Gl.SamplerParameteri(sampler, Gl.WrapR, (int)Gl.ClampToEdge);
        return sampler;
    }

    /// <summary>The GLSL ES source of one stage of a program, as eng/gles-shaders.cs made it.</summary>
    internal static byte[] ShaderSource(string name)
    {
        using Stream stream = typeof(GlesRenderer).Assembly.GetManifestResourceStream($"Shaders/{name}.glsl")
            ?? throw new InvalidOperationException($"Embedded shader '{name}.glsl' not found.");
        byte[] text = new byte[stream.Length + 1]; // ends in a 0, as GL reads it
        stream.ReadExactly(text.AsSpan(0, (int)stream.Length));
        return text;
    }

    private static uint MakeProgram(string name, bool dataBuffers)
    {
        uint vertex = CompileShader(Gl.VertexShader, name + ".vert", dataBuffers);
        uint fragment = CompileShader(Gl.FragmentShader, name + ".frag", dataBuffers);
        uint program = Gl.CreateProgram();
        Gl.AttachShader(program, vertex);
        Gl.AttachShader(program, fragment);
        Gl.LinkProgram(program);
        Gl.DeleteShader(vertex);
        Gl.DeleteShader(fragment);
        int linked;
        Gl.GetProgramiv(program, Gl.LinkStatus, &linked);
        if (linked == 0)
        {
            string log = Log(program, Gl.GetProgramiv, Gl.GetProgramInfoLog);
            Gl.DeleteProgram(program);
            throw new InvalidOperationException($"Linking the {name} program failed: {log}");
        }

        return program;
    }

    private static uint CompileShader(uint stage, string name, bool dataBuffers)
    {
        byte[] source = dataBuffers ? WithDataBuffers(ShaderSource(name)) : ShaderSource(name);
        uint shader = Gl.CreateShader(stage);
        fixed (byte* text = source)
        {
            byte* texts = text;
            Gl.ShaderSource(shader, 1, &texts, null);
        }

        Gl.CompileShader(shader);
        int compiled;
        Gl.GetShaderiv(shader, Gl.CompileStatus, &compiled);
        if (compiled == 0)
        {
            string log = Log(shader, Gl.GetShaderiv, Gl.GetShaderInfoLog);
            Gl.DeleteShader(shader);
            throw new InvalidOperationException($"Compiling {name} failed: {log}");
        }

        return shader;
    }

    // The source for OpenGL ES 3.1, its structured buffers storage buffers: its #version line, then the define.
    internal static byte[] WithDataBuffers(byte[] source)
    {
        ReadOnlySpan<byte> version = "#version 300 es\n"u8;
        ReadOnlySpan<byte> replacement = "#version 310 es\n#define CUSHTY_DATA_BUFFERS 1\n"u8;
        if (!source.AsSpan().StartsWith(version))
        {
            throw new InvalidOperationException("A shader doesn't begin with #version 300 es.");
        }

        byte[] made = new byte[source.Length - version.Length + replacement.Length];
        replacement.CopyTo(made);
        source.AsSpan(version.Length).CopyTo(made.AsSpan(replacement.Length));
        return made;
    }

    private static string Log(
        uint item,
        delegate* unmanaged<uint, uint, int*, void> getInteger,
        delegate* unmanaged<uint, int, int*, byte*, void> getLog)
    {
        int length;
        getInteger(item, Gl.InfoLogLength, &length);
        byte[] log = new byte[Math.Max(1, length)];
        fixed (byte* text = log)
        {
            int written;
            getLog(item, log.Length, &written, text);
            return System.Text.Encoding.UTF8.GetString(log, 0, Math.Max(0, written)).Trim();
        }
    }

    // ---- Textures ----------------------------------

    private static void MakeAtlas(ref GlesTexture? texture, int size, AtlasFormat format)
    {
        uint internalFormat = format == AtlasFormat.Gray ? Gl.R8 : Gl.Rgba8;
        MakeTexture(ref texture, (uint)size, (uint)size, internalFormat, target: false);
        if (format == AtlasFormat.Bgra)
        {
            // Its texels are BGRA, which OpenGL ES has no format for: read with red and blue swapped.
            Gl.TexParameteri(Gl.Texture2D, Gl.SwizzleR, (int)Gl.Blue);
            Gl.TexParameteri(Gl.Texture2D, Gl.SwizzleB, (int)Gl.Red);
        }
    }

    // Makes a texture in place of what it held, keeping the object, so a window being resized allocates nothing. It's
    // left bound to TEXTURE_2D.
    private static void MakeTexture(ref GlesTexture? texture, uint width, uint height, uint format, bool target)
    {
        texture ??= new GlesTexture();
        texture.Release();
        texture.Width = Math.Max(1u, width);
        texture.Height = Math.Max(1u, height);
        uint name;
        Gl.GenTextures(1, &name);
        texture.Name = name;
        Gl.ActiveTexture(Gl.Texture0);
        Gl.BindTexture(Gl.Texture2D, name);
        Gl.TexStorage2D(Gl.Texture2D, 1, format, (int)texture.Width, (int)texture.Height);
        if (target)
        {
            if (texture.Framebuffers.Length != 1)
            {
                texture.Framebuffers = new uint[1];
            }

            texture.Framebuffers[0] = MakeFramebuffer(name, layer: -1);
        }
    }

    private static void MakeTextureArray(ref GlesTexture? texture, uint width, uint height, int layers, uint format)
    {
        texture ??= new GlesTexture();
        texture.Release();
        texture.Width = Math.Max(1u, width);
        texture.Height = Math.Max(1u, height);
        uint name;
        Gl.GenTextures(1, &name);
        texture.Name = name;
        Gl.ActiveTexture(Gl.Texture0);
        Gl.BindTexture(Gl.Texture2DArray, name);
        Gl.TexStorage3D(Gl.Texture2DArray, 1, format, (int)texture.Width, (int)texture.Height, layers);
        if (texture.Framebuffers.Length != layers)
        {
            texture.Framebuffers = new uint[layers];
        }

        for (int layer = 0; layer < layers; layer++)
        {
            texture.Framebuffers[layer] = MakeFramebuffer(name, layer);
        }
    }

    private static uint MakeFramebuffer(uint texture, int layer)
    {
        uint framebuffer;
        Gl.GenFramebuffers(1, &framebuffer);
        Gl.BindFramebuffer(Gl.Framebuffer, framebuffer);
        if (layer < 0)
        {
            Gl.FramebufferTexture2D(Gl.Framebuffer, Gl.ColorAttachment0, Gl.Texture2D, texture, 0);
        }
        else
        {
            Gl.FramebufferTextureLayer(Gl.Framebuffer, Gl.ColorAttachment0, texture, 0, layer);
        }

        uint status = Gl.CheckFramebufferStatus(Gl.Framebuffer);
        Gl.BindFramebuffer(Gl.Framebuffer, 0);
        if (status != Gl.FramebufferComplete)
        {
            throw new InvalidOperationException($"A texture to draw into is incomplete: 0x{status:X4}");
        }

        return framebuffer;
    }

    // ---- What the shaders read as buffers elsewhere ---

    private void EnsureData(ref ShaderData data, int count, uint least, int bytesPerItem)
    {
        if ((uint)count <= data.Capacity)
        {
            return;
        }

        if (data.Capacity > 0)
        {
            QuadBufferGrowths++;
        }

        uint capacity = Math.Max(least, data.Capacity);
        while (capacity < (uint)count)
        {
            capacity *= 2;
        }

        int texelsPerItem = bytesPerItem / 16;
        if (_dataBuffers)
        {
            data.Release();
            uint buffer;
            Gl.GenBuffers(1, &buffer);
            Gl.BindBuffer(Gl.ShaderStorageBuffer, buffer);
            Gl.BufferData(Gl.ShaderStorageBuffer, (nint)(capacity * bytesPerItem), null, Gl.DynamicDraw);
            data.Name = buffer;
            data.Capacity = capacity;
            data.TexelsPerItem = texelsPerItem;
            data.IsBuffer = true;
            return;
        }

        long texels = capacity * texelsPerItem;
        int rows = (int)((texels + DataWidth - 1) / DataWidth);
        if (rows > MaxTextureSide)
        {
            throw new InvalidOperationException($"{count} items are more than OpenGL ES can hold here.");
        }

        data.Release();
        uint name;
        Gl.GenTextures(1, &name);
        Gl.ActiveTexture(Gl.Texture0);
        Gl.BindTexture(Gl.Texture2D, name);
        Gl.TexStorage2D(Gl.Texture2D, 1, Gl.Rgba32Float, DataWidth, rows);
        data.Name = name;
        data.Capacity = capacity;
        data.TexelsPerItem = texelsPerItem;
        data.IsBuffer = false; // it was one if the device this replaces had them
    }

    // Whole rows in one upload and what is left of the last in another.
    private static void UploadData<T>(in ShaderData data, ReadOnlySpan<T> items) where T : unmanaged
    {
        if (items.IsEmpty)
        {
            return;
        }

        if (data.IsBuffer)
        {
            Gl.BindBuffer(Gl.ShaderStorageBuffer, data.Name);
            fixed (T* first = items)
            {
                Gl.BufferSubData(Gl.ShaderStorageBuffer, 0, (nint)((long)items.Length * sizeof(T)), first);
            }

            return;
        }

        int texels = items.Length * data.TexelsPerItem;
        int rows = texels / DataWidth;
        int rest = texels - (rows * DataWidth);
        Gl.ActiveTexture(Gl.Texture0);
        Gl.BindTexture(Gl.Texture2D, data.Name);
        fixed (T* first = items)
        {
            byte* bytes = (byte*)first;
            if (rows > 0)
            {
                Gl.TexSubImage2D(Gl.Texture2D, 0, 0, 0, DataWidth, rows, Gl.Rgba, Gl.Float, bytes);
            }

            if (rest > 0)
            {
                byte* last = bytes + ((long)rows * DataWidth * 16);
                Gl.TexSubImage2D(Gl.Texture2D, 0, 0, rows, rest, 1, Gl.Rgba, Gl.Float, last);
            }
        }
    }

    private void EnsureSceneTexture()
    {
        uint width = _plan.Room.For(_sceneWidth, _width, MaxTextureSide);
        uint height = _plan.Room.For(_sceneHeight, _height, MaxTextureSide);
        if (_sceneTexture is { Name: not 0 } && _sceneWidth == width && _sceneHeight == height)
        {
            return;
        }

        _sceneWidth = width;
        _sceneHeight = height;
        MakeTexture(ref _sceneTexture, width, height, Gl.Rgba8, target: true);
    }

    private void ReleaseDeviceResources()
    {
        if (_context == 0)
        {
            return;
        }

        _inFrame = false;
        bool current = MakeCurrent();
        _surfaces?.Dispose();
        if (current)
        {
            _targetTexture?.Release();
            _sceneTexture?.Release();
            ReleaseBackdrop();
            ReleaseLayers();
            _quadData.Release();
            _transformData.Release();
            _glassData.Release();
            _liquidData.Release();
            _atlasTexture?.Release();
            _colorAtlasTexture?.Release();
            _imageAtlasTexture?.Release();
            _blockTextures?.Release();
            for (int i = 0; i < FramesInFlight; i++)
            {
                if (_frameFences[i] != 0)
                {
                    Gl.DeleteSync(_frameFences[i]);
                }
            }

            uint samplers = _nearestSampler;
            Gl.DeleteSamplers(1, &samplers);
            samplers = _linearSampler;
            Gl.DeleteSamplers(1, &samplers);
            uint vertexArray = _vertexArray;
            Gl.DeleteVertexArrays(1, &vertexArray);
            Gl.DeleteProgram(_quadProgram);
            Gl.DeleteProgram(_blurProgram);
        }

        Array.Clear(_frameFences);
        _sceneWidth = _sceneHeight = 0;
        _atlasVersion = _colorAtlasVersion = _imageAtlasVersion = -1;
        _atlasSource = null;
        _colorAtlasSource = null;
        _imageAtlasSource = null;
        _blockTextures = null; // a lost context took its textures with it
        _quadProgram = _blurProgram = _vertexArray = _nearestSampler = _linearSampler = 0;
        ReleaseContext();
    }
}
