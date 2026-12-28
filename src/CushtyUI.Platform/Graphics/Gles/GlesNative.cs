using System.Runtime.InteropServices;

namespace CushtyUI.Graphics.Gles;

/// <summary>
/// The OpenGL ES 3.0 calls the renderer makes, found in the system's libGLESv2 (the driver's own, through its
/// dispatch library), each a function pointer filled once by <see cref="Load"/>.
/// </summary>
internal static unsafe class Gl
{
    public const uint Texture2D = 0x0DE1, Texture2DArray = 0x8C1A, Texture0 = 0x84C0;
    public const uint R8 = 0x8229, Red = 0x1903, Rgba = 0x1908, Rgba8 = 0x8058, Rgba16Float = 0x881A;
    public const uint Bc1 = 0x83F1, Bc3 = 0x83F3, Bc7 = 0x8E8C;
    public const uint Rgba32Float = 0x8814, Float = 0x1406, UnsignedByte = 0x1401, Blue = 0x1905;
    public const uint Framebuffer = 0x8D40, ReadFramebuffer = 0x8CA8, DrawFramebuffer = 0x8CA9;
    public const uint ColorAttachment0 = 0x8CE0, FramebufferComplete = 0x8CD5;
    public const uint ScissorTest = 0x0C11, Blend = 0x0BE2, DepthTest = 0x0B71, CullFace = 0x0B44, Dither = 0x0BD0;
    public const uint StencilTest = 0x0B90, RasterizerDiscard = 0x8C89;
    public const uint SampleAlphaToCoverage = 0x809E, SampleCoverage = 0x80A0;
    public const uint One = 1, OneMinusSourceAlpha = 0x0303, FuncAdd = 0x8006, ColorBufferBit = 0x4000;
    public const uint Triangles = 4, TriangleStrip = 5;
    public const uint VertexShader = 0x8B31, FragmentShader = 0x8B30;
    public const uint CompileStatus = 0x8B81, LinkStatus = 0x8B82, InfoLogLength = 0x8B84;
    public const uint MinFilter = 0x2801, MagFilter = 0x2800, WrapS = 0x2802, WrapT = 0x2803, WrapR = 0x8072;
    public const uint Nearest = 0x2600, Linear = 0x2601, ClampToEdge = 0x812F;
    public const uint SwizzleR = 0x8E42, SwizzleB = 0x8E44;
    public const uint PixelPackBuffer = 0x88EB, PixelUnpackBuffer = 0x88EC;
    public const uint UnpackAlignment = 0x0CF5, UnpackRowLength = 0x0CF2, UnpackSkipRows = 0x0CF3;
    public const uint UnpackSkipPixels = 0x0CF4, PackAlignment = 0x0D05, PackRowLength = 0x0D02;
    public const uint PackSkipRows = 0x0D03, PackSkipPixels = 0x0D04;
    public const uint MaxTextureSize = 0x0D33, MaxArrayTextureLayers = 0x88FF;
    public const uint Renderer = 0x1F01, Version = 0x1F02, Extensions = 0x1F03;
    public const uint SyncGpuCommandsComplete = 0x9117, SyncFlushCommands = 1;
    public const uint AlreadySignaled = 0x911A, ConditionSatisfied = 0x911C, WaitFailed = 0x911D;
    public const uint Back = 0x0405;
    public const uint MajorVersion = 0x821B, MinorVersion = 0x821C;
    public const uint ShaderStorageBuffer = 0x90D2, DynamicDraw = 0x88E8;
    public const uint MaxVertexShaderStorageBlocks = 0x90D6, MaxFragmentShaderStorageBlocks = 0x90DA;

    public static delegate* unmanaged<uint, byte*> GetString;
    public static delegate* unmanaged<uint, int*, void> GetIntegerv;
    public static delegate* unmanaged<uint> GetError;
    public static delegate* unmanaged<int, int, int, int, void> Viewport;
    public static delegate* unmanaged<int, int, int, int, void> Scissor;
    public static delegate* unmanaged<uint, void> Enable;
    public static delegate* unmanaged<uint, void> Disable;
    public static delegate* unmanaged<uint, uint, void> BlendFunc;
    public static delegate* unmanaged<uint, void> BlendEquation;
    public static delegate* unmanaged<byte, byte, byte, byte, void> ColorMask;
    public static delegate* unmanaged<float, float, float, float, void> ClearColor;
    public static delegate* unmanaged<uint, void> Clear;
    public static delegate* unmanaged<uint, uint> CreateShader;
    public static delegate* unmanaged<uint, int, byte**, int*, void> ShaderSource;
    public static delegate* unmanaged<uint, void> CompileShader;
    public static delegate* unmanaged<uint, uint, int*, void> GetShaderiv;
    public static delegate* unmanaged<uint, int, int*, byte*, void> GetShaderInfoLog;
    public static delegate* unmanaged<uint, void> DeleteShader;
    public static delegate* unmanaged<uint> CreateProgram;
    public static delegate* unmanaged<uint, uint, void> AttachShader;
    public static delegate* unmanaged<uint, void> LinkProgram;
    public static delegate* unmanaged<uint, uint, int*, void> GetProgramiv;
    public static delegate* unmanaged<uint, int, int*, byte*, void> GetProgramInfoLog;
    public static delegate* unmanaged<uint, void> DeleteProgram;
    public static delegate* unmanaged<uint, void> UseProgram;
    public static delegate* unmanaged<uint, byte*, int> GetUniformLocation;
    public static delegate* unmanaged<int, int, void> Uniform1i;
    public static delegate* unmanaged<int, float, void> Uniform1f;
    public static delegate* unmanaged<int, float, float, void> Uniform2f;
    public static delegate* unmanaged<int, uint, void> Uniform1ui;
    public static delegate* unmanaged<int, uint*, void> GenTextures;
    public static delegate* unmanaged<int, uint*, void> DeleteTextures;
    public static delegate* unmanaged<uint, uint, void> BindTexture;
    public static delegate* unmanaged<uint, void> ActiveTexture;
    public static delegate* unmanaged<uint, int, uint, int, int, void> TexStorage2D;
    public static delegate* unmanaged<uint, int, uint, int, int, int, void> TexStorage3D;
    public static delegate* unmanaged<uint, int, int, int, int, int, uint, uint, void*, void> TexSubImage2D;

    public static delegate* unmanaged<uint, int, int, int, int, int, uint, int, void*, void>
        CompressedTexSubImage2D;

    public static delegate* unmanaged<uint, uint, int, void> TexParameteri;
    public static delegate* unmanaged<uint, int, void> PixelStorei;
    public static delegate* unmanaged<int, uint*, void> GenSamplers;
    public static delegate* unmanaged<int, uint*, void> DeleteSamplers;
    public static delegate* unmanaged<uint, uint, void> BindSampler;
    public static delegate* unmanaged<uint, uint, int, void> SamplerParameteri;
    public static delegate* unmanaged<int, uint*, void> GenFramebuffers;
    public static delegate* unmanaged<int, uint*, void> DeleteFramebuffers;
    public static delegate* unmanaged<uint, uint, void> BindFramebuffer;
    public static delegate* unmanaged<uint, uint, uint, uint, int, void> FramebufferTexture2D;
    public static delegate* unmanaged<uint, uint, uint, int, int, void> FramebufferTextureLayer;
    public static delegate* unmanaged<uint, uint> CheckFramebufferStatus;
    public static delegate* unmanaged<int, int, int, int, int, int, int, int, uint, uint, void> BlitFramebuffer;
    public static delegate* unmanaged<int, uint*, void> GenVertexArrays;
    public static delegate* unmanaged<int, uint*, void> DeleteVertexArrays;
    public static delegate* unmanaged<uint, void> BindVertexArray;
    public static delegate* unmanaged<uint, int, int, void> DrawArrays;
    public static delegate* unmanaged<uint, int, int, int, void> DrawArraysInstanced;
    public static delegate* unmanaged<int, int, int, int, uint, uint, void*, void> ReadPixels;
    public static delegate* unmanaged<uint, uint, nint> FenceSync;
    public static delegate* unmanaged<nint, uint, ulong, uint> ClientWaitSync;
    public static delegate* unmanaged<nint, void> DeleteSync;
    public static delegate* unmanaged<void> Flush;
    public static delegate* unmanaged<int, uint*, void> GenBuffers;
    public static delegate* unmanaged<int, uint*, void> DeleteBuffers;
    public static delegate* unmanaged<uint, uint, void> BindBuffer;
    public static delegate* unmanaged<uint, uint, uint, void> BindBufferBase;
    public static delegate* unmanaged<uint, nint, void*, uint, void> BufferData;
    public static delegate* unmanaged<uint, nint, nint, void*, void> BufferSubData;

    private static bool s_loaded;

    /// <summary>Finds every call, once: by its export from libGLESv2, else through EGL.</summary>
    public static void Load()
    {
        if (s_loaded)
        {
            return;
        }

        Egl.Load();
        if (Environment.GetEnvironmentVariable("CUSHTY_TEST_GLES_FAILS") == "library")
        {
            throw Egl.NoLibrary("libGLESv2.so.2");
        }

        nint library = Egl.OpenLibrary("libGLESv2.so.2", "libGLESv2.so");
        GetString = (delegate* unmanaged<uint, byte*>)Find(library, "glGetString");
        GetIntegerv = (delegate* unmanaged<uint, int*, void>)Find(library, "glGetIntegerv");
        GetError = (delegate* unmanaged<uint>)Find(library, "glGetError");
        Viewport = (delegate* unmanaged<int, int, int, int, void>)Find(library, "glViewport");
        Scissor = (delegate* unmanaged<int, int, int, int, void>)Find(library, "glScissor");
        Enable = (delegate* unmanaged<uint, void>)Find(library, "glEnable");
        Disable = (delegate* unmanaged<uint, void>)Find(library, "glDisable");
        BlendFunc = (delegate* unmanaged<uint, uint, void>)Find(library, "glBlendFunc");
        BlendEquation = (delegate* unmanaged<uint, void>)Find(library, "glBlendEquation");
        ColorMask = (delegate* unmanaged<byte, byte, byte, byte, void>)Find(library, "glColorMask");
        ClearColor = (delegate* unmanaged<float, float, float, float, void>)Find(library, "glClearColor");
        Clear = (delegate* unmanaged<uint, void>)Find(library, "glClear");
        CreateShader = (delegate* unmanaged<uint, uint>)Find(library, "glCreateShader");
        ShaderSource = (delegate* unmanaged<uint, int, byte**, int*, void>)Find(library, "glShaderSource");
        CompileShader = (delegate* unmanaged<uint, void>)Find(library, "glCompileShader");
        GetShaderiv = (delegate* unmanaged<uint, uint, int*, void>)Find(library, "glGetShaderiv");
        GetShaderInfoLog = (delegate* unmanaged<uint, int, int*, byte*, void>)Find(library, "glGetShaderInfoLog");
        DeleteShader = (delegate* unmanaged<uint, void>)Find(library, "glDeleteShader");
        CreateProgram = (delegate* unmanaged<uint>)Find(library, "glCreateProgram");
        AttachShader = (delegate* unmanaged<uint, uint, void>)Find(library, "glAttachShader");
        LinkProgram = (delegate* unmanaged<uint, void>)Find(library, "glLinkProgram");
        GetProgramiv = (delegate* unmanaged<uint, uint, int*, void>)Find(library, "glGetProgramiv");
        GetProgramInfoLog = (delegate* unmanaged<uint, int, int*, byte*, void>)Find(library, "glGetProgramInfoLog");
        DeleteProgram = (delegate* unmanaged<uint, void>)Find(library, "glDeleteProgram");
        UseProgram = (delegate* unmanaged<uint, void>)Find(library, "glUseProgram");
        GetUniformLocation = (delegate* unmanaged<uint, byte*, int>)Find(library, "glGetUniformLocation");
        Uniform1i = (delegate* unmanaged<int, int, void>)Find(library, "glUniform1i");
        Uniform1f = (delegate* unmanaged<int, float, void>)Find(library, "glUniform1f");
        Uniform2f = (delegate* unmanaged<int, float, float, void>)Find(library, "glUniform2f");
        Uniform1ui = (delegate* unmanaged<int, uint, void>)Find(library, "glUniform1ui");
        GenTextures = (delegate* unmanaged<int, uint*, void>)Find(library, "glGenTextures");
        DeleteTextures = (delegate* unmanaged<int, uint*, void>)Find(library, "glDeleteTextures");
        BindTexture = (delegate* unmanaged<uint, uint, void>)Find(library, "glBindTexture");
        ActiveTexture = (delegate* unmanaged<uint, void>)Find(library, "glActiveTexture");
        TexStorage2D = (delegate* unmanaged<uint, int, uint, int, int, void>)Find(library, "glTexStorage2D");
        TexStorage3D = (delegate* unmanaged<uint, int, uint, int, int, int, void>)Find(library, "glTexStorage3D");
        TexSubImage2D = (delegate* unmanaged<uint, int, int, int, int, int, uint, uint, void*, void>)
            Find(library, "glTexSubImage2D");
        CompressedTexSubImage2D = (delegate* unmanaged<uint, int, int, int, int, int, uint, int, void*, void>)
            Find(library, "glCompressedTexSubImage2D");
        TexParameteri = (delegate* unmanaged<uint, uint, int, void>)Find(library, "glTexParameteri");
        PixelStorei = (delegate* unmanaged<uint, int, void>)Find(library, "glPixelStorei");
        GenSamplers = (delegate* unmanaged<int, uint*, void>)Find(library, "glGenSamplers");
        DeleteSamplers = (delegate* unmanaged<int, uint*, void>)Find(library, "glDeleteSamplers");
        BindSampler = (delegate* unmanaged<uint, uint, void>)Find(library, "glBindSampler");
        SamplerParameteri = (delegate* unmanaged<uint, uint, int, void>)Find(library, "glSamplerParameteri");
        GenFramebuffers = (delegate* unmanaged<int, uint*, void>)Find(library, "glGenFramebuffers");
        DeleteFramebuffers = (delegate* unmanaged<int, uint*, void>)Find(library, "glDeleteFramebuffers");
        BindFramebuffer = (delegate* unmanaged<uint, uint, void>)Find(library, "glBindFramebuffer");
        FramebufferTexture2D = (delegate* unmanaged<uint, uint, uint, uint, int, void>)
            Find(library, "glFramebufferTexture2D");
        FramebufferTextureLayer = (delegate* unmanaged<uint, uint, uint, int, int, void>)
            Find(library, "glFramebufferTextureLayer");
        CheckFramebufferStatus = (delegate* unmanaged<uint, uint>)Find(library, "glCheckFramebufferStatus");
        BlitFramebuffer = (delegate* unmanaged<int, int, int, int, int, int, int, int, uint, uint, void>)
            Find(library, "glBlitFramebuffer");
        GenVertexArrays = (delegate* unmanaged<int, uint*, void>)Find(library, "glGenVertexArrays");
        DeleteVertexArrays = (delegate* unmanaged<int, uint*, void>)Find(library, "glDeleteVertexArrays");
        BindVertexArray = (delegate* unmanaged<uint, void>)Find(library, "glBindVertexArray");
        DrawArrays = (delegate* unmanaged<uint, int, int, void>)Find(library, "glDrawArrays");
        DrawArraysInstanced = (delegate* unmanaged<uint, int, int, int, void>)Find(library, "glDrawArraysInstanced");
        ReadPixels = (delegate* unmanaged<int, int, int, int, uint, uint, void*, void>)Find(library, "glReadPixels");
        FenceSync = (delegate* unmanaged<uint, uint, nint>)Find(library, "glFenceSync");
        ClientWaitSync = (delegate* unmanaged<nint, uint, ulong, uint>)Find(library, "glClientWaitSync");
        DeleteSync = (delegate* unmanaged<nint, void>)Find(library, "glDeleteSync");
        Flush = (delegate* unmanaged<void>)Find(library, "glFlush");
        GenBuffers = (delegate* unmanaged<int, uint*, void>)Find(library, "glGenBuffers");
        DeleteBuffers = (delegate* unmanaged<int, uint*, void>)Find(library, "glDeleteBuffers");
        BindBuffer = (delegate* unmanaged<uint, uint, void>)Find(library, "glBindBuffer");
        BindBufferBase = (delegate* unmanaged<uint, uint, uint, void>)Find(library, "glBindBufferBase");
        BufferData = (delegate* unmanaged<uint, nint, void*, uint, void>)Find(library, "glBufferData");
        BufferSubData = (delegate* unmanaged<uint, nint, nint, void*, void>)Find(library, "glBufferSubData");
        s_loaded = true;
    }

    private static nint Find(nint library, string name)
    {
        if (NativeLibrary.TryGetExport(library, name, out nint function))
        {
            return function;
        }

        function = Egl.ProcAddress(name);
        return function != 0 ? function : throw new InvalidOperationException($"OpenGL ES has no {name}.");
    }

    public static string Text(uint name)
    {
        byte* text = GetString(name);
        return text == null ? "" : Marshal.PtrToStringUTF8((nint)text) ?? "";
    }

    public static int Integer(uint name)
    {
        int value = 0;
        GetIntegerv(name, &value);
        return value;
    }
}

/// <summary>
/// The EGL calls that make a context and a window's surface, from the system's libEGL; and the two from
/// libwayland-egl that size a Wayland surface's buffers for it.
/// </summary>
internal static unsafe class Egl
{
    public const int None = 0x3038, Success = 0x3000, ContextLost = 0x300E;
    public const int RedSize = 0x3024, GreenSize = 0x3023, BlueSize = 0x3022, AlphaSize = 0x3021;
    public const int RenderableType = 0x3040, OpenGlEs3Bit = 0x40, SurfaceType = 0x3033, WindowBit = 4;
    public const int NativeVisualId = 0x302E, PbufferBit = 1, Width = 0x3057, Height = 0x3056;
    public const uint OpenGlEsApi = 0x30A0;
    public const int ContextMajorVersion = 0x3098, ContextMinorVersion = 0x30FB;
    public const int PlatformWayland = 0x31D8, PlatformXcb = 0x31DC, PlatformXcbScreen = 0x31DE;
    public const int PlatformSurfaceless = 0x31DD;
    public const int Extensions = 0x3055, Vendor = 0x3053;

    public static delegate* unmanaged<int, nint, int*, nint> GetPlatformDisplay;
    public static delegate* unmanaged<nint, nint> GetDisplay;
    public static delegate* unmanaged<nint, int*, int*, uint> Initialize;
    public static delegate* unmanaged<nint, uint> Terminate;
    public static delegate* unmanaged<uint, uint> BindApi;
    public static delegate* unmanaged<nint, int*, nint*, int, int*, uint> ChooseConfig;
    public static delegate* unmanaged<nint, nint, int, int*, uint> GetConfigAttrib;
    public static delegate* unmanaged<nint, nint, nint, int*, nint> CreateContext;
    public static delegate* unmanaged<nint, nint, uint> DestroyContext;
    public static delegate* unmanaged<nint, nint, void*, int*, nint> CreatePlatformWindowSurface;
    public static delegate* unmanaged<nint, nint, uint> DestroySurface;
    public static delegate* unmanaged<nint, nint, int*, nint> CreatePbufferSurface;
    public static delegate* unmanaged<nint, nint, nint, nint, uint> MakeCurrent;
    public static delegate* unmanaged<nint> GetCurrentContext;
    public static delegate* unmanaged<nint, nint, uint> SwapBuffers;
    public static delegate* unmanaged<nint, int, uint> SwapInterval;
    public static delegate* unmanaged<int> GetError;
    public static delegate* unmanaged<nint, int, byte*> QueryString;

    public static delegate* unmanaged<nint, int, int, nint> WaylandWindowCreate;
    public static delegate* unmanaged<nint, int, int, int, int, void> WaylandWindowResize;
    public static delegate* unmanaged<nint, void> WaylandWindowDestroy;

    private static delegate* unmanaged<byte*, nint> s_getProcAddress;
    private static nint s_library;
    private static nint s_waylandEgl;

    /// <summary>
    /// Loads libEGL and finds its calls, once; throws where there is none, so another renderer is tried.
    /// </summary>
    public static void Load()
    {
        if (s_library != 0)
        {
            return;
        }

        if (!OperatingSystem.IsLinux())
        {
            throw new InvalidOperationException("OpenGL ES draws on Linux only.");
        }

        nint library = OpenLibrary("libEGL.so.1", "libEGL.so");
        s_getProcAddress = (delegate* unmanaged<byte*, nint>)Export(library, "eglGetProcAddress");
        GetDisplay = (delegate* unmanaged<nint, nint>)Export(library, "eglGetDisplay");
        Initialize = (delegate* unmanaged<nint, int*, int*, uint>)Export(library, "eglInitialize");
        Terminate = (delegate* unmanaged<nint, uint>)Export(library, "eglTerminate");
        BindApi = (delegate* unmanaged<uint, uint>)Export(library, "eglBindAPI");
        ChooseConfig = (delegate* unmanaged<nint, int*, nint*, int, int*, uint>)Export(library, "eglChooseConfig");
        GetConfigAttrib = (delegate* unmanaged<nint, nint, int, int*, uint>)Export(library, "eglGetConfigAttrib");
        CreateContext = (delegate* unmanaged<nint, nint, nint, int*, nint>)Export(library, "eglCreateContext");
        DestroyContext = (delegate* unmanaged<nint, nint, uint>)Export(library, "eglDestroyContext");
        DestroySurface = (delegate* unmanaged<nint, nint, uint>)Export(library, "eglDestroySurface");
        CreatePbufferSurface = (delegate* unmanaged<nint, nint, int*, nint>)Export(library, "eglCreatePbufferSurface");
        MakeCurrent = (delegate* unmanaged<nint, nint, nint, nint, uint>)Export(library, "eglMakeCurrent");
        GetCurrentContext = (delegate* unmanaged<nint>)Export(library, "eglGetCurrentContext");
        SwapBuffers = (delegate* unmanaged<nint, nint, uint>)Export(library, "eglSwapBuffers");
        SwapInterval = (delegate* unmanaged<nint, int, uint>)Export(library, "eglSwapInterval");
        GetError = (delegate* unmanaged<int>)Export(library, "eglGetError");
        QueryString = (delegate* unmanaged<nint, int, byte*>)Export(library, "eglQueryString");
        GetPlatformDisplay = (delegate* unmanaged<int, nint, int*, nint>)ProcAddress("eglGetPlatformDisplayEXT");
        CreatePlatformWindowSurface = (delegate* unmanaged<nint, nint, void*, int*, nint>)
            ProcAddress("eglCreatePlatformWindowSurfaceEXT");
        s_library = library;
    }

    /// <summary>libwayland-egl, which a Wayland window's EGL surface is made on.</summary>
    public static void LoadWayland()
    {
        if (s_waylandEgl != 0)
        {
            return;
        }

        nint library = OpenLibrary("libwayland-egl.so.1", "libwayland-egl.so");
        WaylandWindowCreate = (delegate* unmanaged<nint, int, int, nint>)Export(library, "wl_egl_window_create");
        WaylandWindowResize = (delegate* unmanaged<nint, int, int, int, int, void>)
            Export(library, "wl_egl_window_resize");
        WaylandWindowDestroy = (delegate* unmanaged<nint, void>)Export(library, "wl_egl_window_destroy");
        s_waylandEgl = library;
    }

    public static nint OpenLibrary(string name, string fallback)
    {
        if (NativeLibrary.TryLoad(name, out nint library) || NativeLibrary.TryLoad(fallback, out library))
        {
            return library;
        }

        throw NoLibrary(name);
    }

    public static InvalidOperationException NoLibrary(string name) =>
        new($"No OpenGL ES driver ({name}) on this system.");

    private static nint Export(nint library, string name) =>
        NativeLibrary.TryGetExport(library, name, out nint function)
            ? function
            : throw new InvalidOperationException($"{name} is missing from EGL.");

    public static nint ProcAddress(string name)
    {
        byte* text = stackalloc byte[128];
        int length = System.Text.Encoding.ASCII.GetBytes(name, new Span<byte>(text, 127));
        text[length] = 0;
        return s_getProcAddress(text);
    }

    public static string Text(nint display, int name)
    {
        byte* text = QueryString(display, name);
        return text == null ? "" : Marshal.PtrToStringUTF8((nint)text) ?? "";
    }

    public static InvalidOperationException Failed(string call) =>
        new($"{call} failed: EGL error 0x{GetError():X4}");
}

/// <summary>The window attributes request of libxcb, for the visual an X11 window was made in.</summary>
internal static unsafe partial class XcbVisual
{
    [LibraryImport("libxcb.so.1")]
    private static partial uint xcb_get_window_attributes(nint connection, uint window);

    [LibraryImport("libxcb.so.1")]
    private static partial byte* xcb_get_window_attributes_reply(nint connection, uint cookie, nint* error);

    [LibraryImport("libc")]
    private static partial void free(void* pointer);

    /// <summary>The visual of the window (its id), or 0 where the server didn't say.</summary>
    public static uint Of(nint connection, uint window)
    {
        const int VisualField = 8;
        uint cookie = xcb_get_window_attributes(connection, window);
        byte* reply = xcb_get_window_attributes_reply(connection, cookie, null);
        if (reply == null)
        {
            return 0;
        }

        uint visual = *(uint*)(reply + VisualField);
        free(reply);
        return visual;
    }
}
