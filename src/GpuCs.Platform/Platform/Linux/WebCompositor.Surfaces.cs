using GpuCs.Platform.Wayland;
using GpuCs.Rendering;
using static GpuCs.Platform.Linux.WaylandServer;

namespace GpuCs.Platform.Linux;

// The surfaces the engine's toolkit draws: what it attaches, the frames it asks to be told of, and which page each
// toplevel is. What a page's window commits is handed to the page; a popup's or a cursor's is let go at once for now.
internal sealed unsafe partial class WebCompositor
{
    internal enum SurfaceRole : byte
    {
        None,
        Toplevel,
        Popup,
    }

    /// <summary>A wl_surface and its xdg role, on the compositor's thread.</summary>
    internal sealed class Surface(nint resource)
    {
        public readonly nint Resource = resource;
        public nint XdgSurface, Toplevel, Popup;
        public SurfaceRole Role;
        public Surface? Parent;
        public WebSurface? Page;
        public (int X, int Y, int Width, int Height) Geometry;
        public (int X, int Y) PopupAt;
        public int Scale = 1;
        private readonly List<nint> _frameCallbacks = [];
        private readonly List<nint> _pendingCallbacks = [];
        private nint _pendingBuffer;
        private bool _attached;
        private int _pendingScale = 1;

        public void Request(WebCompositor compositor, uint opcode, WlArgument* args)
        {
            switch (opcode)
            {
                case 0:
                    wl_resource_destroy(Resource);
                    break;
                case 1:
                    _pendingBuffer = args[0].Pointer;
                    _attached = true;
                    break;
                case 3:
                    nint callback = wl_resource_create(wl_resource_get_client(Resource), Interfaces.Callback, 1,
                        args[0].Unsigned);
                    wl_resource_set_dispatcher(callback, &Dispatch, (nint)Kind.Callback, 0, &Destroyed);
                    _pendingCallbacks.Add(callback);
                    break;
                case 6:
                    Commit(compositor);
                    break;
                case 8:
                    _pendingScale = Math.Max(1, args[0].Int);
                    break;
            }
        }

        private void Commit(WebCompositor compositor)
        {
            Scale = _pendingScale;
            _frameCallbacks.AddRange(_pendingCallbacks);
            _pendingCallbacks.Clear();
            if (_attached)
            {
                _attached = false;
                compositor.Attached(this, _pendingBuffer);
            }

            if (Page == null)
            {
                SendFrameDone(Environment.TickCount); // nothing waits on what isn't a page's yet
            }
        }

        /// <summary>Tells the toolkit what it drew was shown: it may draw again.</summary>
        public void SendFrameDone(int time)
        {
            foreach (nint callback in _frameCallbacks)
            {
                Post(callback, 0, [WlArgument.Of((uint)time)]);
                wl_resource_destroy(callback);
            }

            _frameCallbacks.Clear();
        }

        public void Gone()
        {
            _frameCallbacks.Clear();
            _pendingCallbacks.Clear();
            if (Page != null)
            {
                Page.Show(null, this);
                Page.Surface = null;
                Page = null;
            }
        }
    }

    // A surface's new buffer: a page's frame, or let go.
    private void Attached(Surface surface, nint buffer)
    {
        if (buffer == 0)
        {
            surface.Page?.Show(null, surface);
            return;
        }

        if (_dmabufs.TryGetValue(buffer, out HoleFrame? frame))
        {
            if (surface.Page != null && surface.Role == SurfaceRole.Toplevel)
            {
                Crop(frame, surface);
                frame.Version++; // drawn anew
                surface.Page.Show(frame, surface);
            }
            else
            {
                Post(buffer, 0); // release: not drawn yet
            }

            return;
        }

        nint shm = wl_shm_buffer_get(buffer);
        if (shm != 0 && surface.Page != null && surface.Role == SurfaceRole.Toplevel)
        {
            HoleFrame copy = surface.Page.Copy(shm);
            Crop(copy, surface);
            surface.Page.Show(copy, surface);
        }

        Post(buffer, 0); // release: copied, or not drawn yet
    }

    // The part of the buffer that is the page: its window's geometry, at its scale.
    private static void Crop(HoleFrame frame, Surface surface)
    {
        (int x, int y, int width, int height) = surface.Geometry;
        int scale = surface.Scale;
        if (width <= 0 || height <= 0)
        {
            (x, y, width, height) = (0, 0, frame.Width / scale, frame.Height / scale);
        }

        frame.SourceX = Math.Clamp(x * scale, 0, frame.Width);
        frame.SourceY = Math.Clamp(y * scale, 0, frame.Height);
        frame.SourceWidth = Math.Clamp(width * scale, 0, frame.Width - frame.SourceX);
        frame.SourceHeight = Math.Clamp(height * scale, 0, frame.Height - frame.SourceY);
    }
}
