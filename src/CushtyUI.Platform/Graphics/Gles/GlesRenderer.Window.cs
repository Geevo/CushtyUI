using CushtyUI.Platform;
using CushtyUI.Rendering;

namespace CushtyUI.Graphics.Gles;

// The EGL context and the window's surface, starting and presenting a frame, and reading one back.
internal sealed unsafe partial class GlesRenderer
{
    private const int MostConfigs = 64;
    private const ulong FenceWaitNanoseconds = 1_000_000_000;

    private nint _waylandWindow; // wl_egl_window, for a Wayland surface
    private uint _xcbWindow;     // the X11 window, which eglCreatePlatformWindowSurface reads through a pointer

    private void CreateContext()
    {
        NativeSurfaceKind kind = IsOffscreen ? NativeSurfaceKind.Unknown : _native.Kind;
        _display = EglDisplays.For(kind, IsOffscreen ? 0 : _native.Display);
        if (Egl.BindApi(Egl.OpenGlEsApi) == 0)
        {
            throw Egl.Failed("eglBindAPI");
        }

        _config = PickConfig(out int alphaBits);
        int* attributes = stackalloc int[] { Egl.ContextMajorVersion, 3, Egl.ContextMinorVersion, 0, Egl.None };
        _context = Egl.CreateContext(_display, _config, 0, attributes);
        if (_context == 0)
        {
            throw Egl.Failed("eglCreateContext (OpenGL ES 3.0)");
        }

        if (!IsOffscreen)
        {
            CreateSurface();
            CanBeTransparent = alphaBits > 0;
        }
        else if (_likeAWindow)
        {
            MakePbuffer(1, 1);
        }

        if (Egl.MakeCurrent(_display, _surface, _surface, _context) == 0)
        {
            throw Egl.Failed("eglMakeCurrent");
        }

        if (!IsOffscreen)
        {
            // Mailbox and immediate both mean not waiting for the display's refresh: EGL has no mailbox of its own. On
            // Wayland a swap never tears, and waiting there holds the frame until the compositor's frame callback: the
            // host already paces frames to the compositor's presentation times, so the swap doesn't wait.
            bool waits = _pacing == PresentPacing.Fifo && _native.Kind != NativeSurfaceKind.Wayland;
            _ = Egl.SwapInterval(_display, waits ? 1 : 0);
        }
    }

    // An 8-bit RGBA config OpenGL ES 3 draws with; for an X11 window, the one in the window's visual.
    private nint PickConfig(out int alphaBits)
    {
        int surfaceType = IsOffscreen ? (_likeAWindow ? Egl.PbufferBit : 0) : Egl.WindowBit;
        int alpha = _native.Kind == NativeSurfaceKind.Wayland || _likeAWindow ? 8 : 0;
        int* wanted = stackalloc int[]
        {
            Egl.RenderableType, Egl.OpenGlEs3Bit,
            Egl.SurfaceType, surfaceType,
            Egl.RedSize, 8, Egl.GreenSize, 8, Egl.BlueSize, 8, Egl.AlphaSize, alpha,
            Egl.None,
        };
        nint* configs = stackalloc nint[MostConfigs];
        int count;
        if (Egl.ChooseConfig(_display, wanted, configs, MostConfigs, &count) == 0 || count == 0)
        {
            throw new InvalidOperationException("EGL has no config OpenGL ES 3 draws with.");
        }

        // EGL lists deeper configs first (10-bit, say): the first of exactly 8 bits a channel is taken, and for an X11
        // window the one in its visual.
        uint visual = _native.Kind == NativeSurfaceKind.Xcb && !IsOffscreen
            ? XcbVisual.Of(_native.Display, (uint)_native.Window)
            : 0;
        int chosen = -1;
        for (int i = 0; i < count; i++)
        {
            if (!HasEightBitChannels(configs[i], alpha))
            {
                continue;
            }

            int id;
            bool inVisual = visual == 0
                || (Egl.GetConfigAttrib(_display, configs[i], Egl.NativeVisualId, &id) != 0 && (uint)id == visual);
            if (inVisual)
            {
                chosen = i;
                break;
            }

            if (chosen < 0)
            {
                chosen = i;
            }
        }

        if (chosen < 0)
        {
            throw new InvalidOperationException("EGL has no 8-bit config OpenGL ES 3 draws with.");
        }

        int bits;
        alphaBits = Egl.GetConfigAttrib(_display, configs[chosen], Egl.AlphaSize, &bits) != 0 ? bits : 0;
        return configs[chosen];
    }

    private bool HasEightBitChannels(nint config, int alpha)
    {
        int red, green, blue, alphaBits;
        bool read = Egl.GetConfigAttrib(_display, config, Egl.RedSize, &red) != 0
            & Egl.GetConfigAttrib(_display, config, Egl.GreenSize, &green) != 0
            & Egl.GetConfigAttrib(_display, config, Egl.BlueSize, &blue) != 0
            & Egl.GetConfigAttrib(_display, config, Egl.AlphaSize, &alphaBits) != 0;
        return read && red == 8 && green == 8 && blue == 8 && (alpha == 0 ? alphaBits is 0 or 8 : alphaBits == 8);
    }

    private void CreateSurface()
    {
        if (Egl.CreatePlatformWindowSurface == null)
        {
            throw new InvalidOperationException("EGL has no eglCreatePlatformWindowSurfaceEXT.");
        }

        if (_native.Kind == NativeSurfaceKind.Wayland)
        {
            Egl.LoadWayland();
            _waylandWindow = Egl.WaylandWindowCreate(_native.Window, 1, 1); // sized with the first frame
            if (_waylandWindow == 0)
            {
                throw new InvalidOperationException("wl_egl_window_create failed.");
            }

            _surface = Egl.CreatePlatformWindowSurface(_display, _config, (void*)_waylandWindow, null);
        }
        else
        {
            _xcbWindow = (uint)_native.Window;
            fixed (uint* xcbWindow = &_xcbWindow)
            {
                _surface = Egl.CreatePlatformWindowSurface(_display, _config, xcbWindow, null);
            }
        }

        if (_surface == 0)
        {
            throw Egl.Failed("eglCreatePlatformWindowSurface");
        }
    }

    private void MakePbuffer(int width, int height)
    {
        if (_surface != 0)
        {
            _ = Egl.MakeCurrent(_display, 0, 0, _context);
            _ = Egl.DestroySurface(_display, _surface);
        }

        int* size = stackalloc int[] { Egl.Width, width, Egl.Height, height, Egl.None };
        _surface = Egl.CreatePbufferSurface(_display, _config, size);
        if (_surface == 0)
        {
            throw Egl.Failed("eglCreatePbufferSurface");
        }

        if (Egl.MakeCurrent(_display, _surface, _surface, _context) == 0)
        {
            throw Egl.Failed("eglMakeCurrent");
        }
    }

    private void ReleaseContext()
    {
        if (_display == 0)
        {
            return;
        }

        _ = Egl.MakeCurrent(_display, 0, 0, 0);
        if (_surface != 0)
        {
            _ = Egl.DestroySurface(_display, _surface);
            _surface = 0;
        }

        if (_waylandWindow != 0)
        {
            Egl.WaylandWindowDestroy(_waylandWindow);
            _waylandWindow = 0;
        }

        if (_context != 0)
        {
            _ = Egl.DestroyContext(_display, _context);
            _context = 0;
        }
    }

    // The context is this thread's, made current again when another renderer's was.
    private bool MakeCurrent()
    {
        if (_context == 0)
        {
            return false;
        }

        if (Egl.GetCurrentContext() == _context)
        {
            return true;
        }

        if (Egl.MakeCurrent(_display, _surface, _surface, _context) != 0)
        {
            return true;
        }

        _lossReason ??= $"eglMakeCurrent failed: EGL error 0x{Egl.GetError():X4}";
        return false;
    }

    // ---- Size --------------------------------------

    public void Resize(int pixelWidth, int pixelHeight)
    {
        uint width = Math.Min((uint)Math.Max(0, pixelWidth), MaxTextureSide);
        uint height = Math.Min((uint)Math.Max(0, pixelHeight), MaxTextureSide);
        bool alreadyAtSize = width == _width && height == _height;
        if (width == _wantWidth && height == _wantHeight && (_needsReconfigure || alreadyAtSize))
        {
            return;
        }

        _wantWidth = width;
        _wantHeight = height;
        if (!_inFrame)
        {
            _width = width;
            _height = height;
        }

        _needsReconfigure = true;
    }

    private void ConfigureTarget()
    {
        _needsReconfigure = false;
        _width = _wantWidth;
        _height = _wantHeight;
        if (_width == 0 || _height == 0)
        {
            return;
        }

        if (_likeAWindow)
        {
            MakePbuffer((int)_width, (int)_height);
            return;
        }

        if (IsOffscreen)
        {
            MakeTexture(ref _targetTexture, _width, _height, Gl.Rgba8, target: true);
            return;
        }

        if (_waylandWindow != 0)
        {
            Egl.WaylandWindowResize(_waylandWindow, (int)_width, (int)_height, 0, 0);
        }
    }

    // ---- Starting and ending a frame ---------------

    public FrameStatus BeginFrame()
    {
        if (_lossReason == null && !MakeCurrent())
        {
            _lossReason ??= "no OpenGL ES context";
        }

        if (_lossReason == null && _needsReconfigure)
        {
            ConfigureTarget();
        }

        if (_lossReason != null)
        {
            return FrameStatus.DeviceLost;
        }

        if (_width == 0 || _height == 0)
        {
            return FrameStatus.Skipped;
        }

        if (IsOffscreen)
        {
            WaitForFence(_frameCursor);
        }

        _inFrame = true;
        return FrameStatus.Presented;
    }

    private bool IsFinished(int fence) =>
        Gl.ClientWaitSync(_frameFences[fence], 0, 0) is Gl.AlreadySignaled or Gl.ConditionSatisfied;

    private void WaitForFence(int fence)
    {
        if (_frameFences[fence] == 0)
        {
            return;
        }

        uint result = Gl.ClientWaitSync(_frameFences[fence], Gl.SyncFlushCommands, FenceWaitNanoseconds);
        if (result == Gl.WaitFailed)
        {
            _lossReason ??= "glClientWaitSync failed";
        }

        Gl.DeleteSync(_frameFences[fence]);
        _frameFences[fence] = 0;
    }

    private void QueueOffscreenFrame()
    {
        _frameFences[_frameCursor] = Gl.FenceSync(Gl.SyncGpuCommandsComplete, 0);
        Gl.Flush();
        _frameCursor = (_frameCursor + 1) % FramesInFlight;
    }

    // The scene's texture into the window, its rows turned over: the texture's run top down, the window's bottom up.
    private void CopySceneToWindow()
    {
        int width = (int)_width;
        int height = (int)_height;
        Gl.BindFramebuffer(Gl.ReadFramebuffer, _sceneTexture!.Framebuffers[0]);
        Gl.BindFramebuffer(Gl.DrawFramebuffer, 0);
        Gl.Scissor(0, 0, width, height);
        Gl.BlitFramebuffer(0, 0, width, height, 0, height, width, 0, Gl.ColorBufferBit, Gl.Nearest);
        Gl.BindFramebuffer(Gl.Framebuffer, 0);
    }

    private void Present()
    {
        if (Egl.SwapBuffers(_display, _surface) != 0)
        {
            return;
        }

        int error = Egl.GetError();
        _lossReason = error == Egl.ContextLost
            ? "the OpenGL ES context was lost"
            : $"eglSwapBuffers failed: EGL error 0x{error:X4}";
    }

    public void ReadPixels(Span<byte> rgba)
    {
        if (!IsOffscreen)
        {
            throw new InvalidOperationException("ReadPixels needs an offscreen renderer.");
        }

        if (!_likeAWindow && _targetTexture is null or { Name: 0 })
        {
            throw new InvalidOperationException("Nothing has been rendered.");
        }

        int rowBytes = (int)_width * 4;
        if (rgba.Length < rowBytes * (int)_height)
        {
            throw new ArgumentException("Buffer too small.", nameof(rgba));
        }

        MakeCurrent();
        Gl.BindFramebuffer(Gl.ReadFramebuffer, _likeAWindow ? 0 : _targetTexture!.Framebuffers[0]);
        Gl.PixelStorei(Gl.PackAlignment, 4);
        fixed (byte* pixels = rgba)
        {
            // The texture's rows run top down, so they come back in the order a picture's do; a window's bottom up.
            Gl.ReadPixels(0, 0, (int)_width, (int)_height, Gl.Rgba, Gl.UnsignedByte, pixels);
        }

        Gl.BindFramebuffer(Gl.ReadFramebuffer, 0);
        if (_likeAWindow)
        {
            TurnOver(rgba[..(rowBytes * (int)_height)], rowBytes);
        }
    }

    private static void TurnOver(Span<byte> rows, int rowBytes)
    {
        int count = rows.Length / rowBytes;
        for (int top = 0, bottom = count - 1; top < bottom; top++, bottom--)
        {
            Span<byte> upper = rows.Slice(top * rowBytes, rowBytes);
            Span<byte> lower = rows.Slice(bottom * rowBytes, rowBytes);
            for (int i = 0; i < rowBytes; i++)
            {
                (upper[i], lower[i]) = (lower[i], upper[i]);
            }
        }
    }
}
