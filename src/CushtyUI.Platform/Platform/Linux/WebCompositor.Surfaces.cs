using CushtyUI.Platform.Wayland;
using CushtyUI.Rendering;
using static CushtyUI.Platform.Linux.WaylandServer;

namespace CushtyUI.Platform.Linux;

// The surfaces the engine's toolkit draws: what it attaches, the frames it asks to be told of, and which page each
// toplevel is. What a page's window commits is handed to the page, a popup's (a list or a menu it opened) is drawn
// over its page where the compositor placed it, and a cursor's is let go.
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
        public WebSurface? Over; // the page a popup is shown over
        public bool Grabbed; // a popup that took the keyboard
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

        /// <summary>The page's window it is, or a popup is in, and where it is in that page, logical px.</summary>
        public (Surface Root, int X, int Y) InPage()
        {
            Surface at = this;
            int x = 0, y = 0;
            while (at.Role == SurfaceRole.Popup && at.Parent is { } parent)
            {
                x += at.PopupAt.X;
                y += at.PopupAt.Y;
                at = parent;
            }

            return (at, x, y);
        }

        /// <summary>A popup shows nothing more over its page.</summary>
        public void Hide()
        {
            Over?.Show(null, this);
            Over = null;
        }

        public void Gone()
        {
            _frameCallbacks.Clear();
            _pendingCallbacks.Clear();
            Hide();
            if (Page != null)
            {
                Page.Show(null, this);
                Page.Surface = null;
                Page = null;
            }
        }
    }

    // A surface's new buffer: a page's frame, a popup's over its page, or let go.
    private void Attached(Surface surface, nint buffer)
    {
        if (surface.Role == SurfaceRole.Popup)
        {
            AttachedOver(surface, buffer);
            return;
        }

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
            HoleFrame copy = surface.Page.Copy(shm, surface);
            Crop(copy, surface);
            surface.Page.Show(copy, surface);
        }

        Post(buffer, 0); // release: copied, or not drawn yet
    }

    // A popup's buffer, drawn over its page where it was placed; none takes it off the page.
    private void AttachedOver(Surface popup, nint buffer)
    {
        (Surface root, int x, int y) = popup.InPage();
        if (buffer == 0 || root.Page is not { } page)
        {
            popup.Hide();
            return;
        }

        popup.Over = page;
        HoleFrame? frame = null;
        if (_dmabufs.TryGetValue(buffer, out HoleFrame? imported))
        {
            frame = imported;
            frame.Version++; // drawn anew
        }
        else if (wl_shm_buffer_get(buffer) is not 0 and nint shm)
        {
            frame = page.Copy(shm, popup);
            Post(buffer, 0); // copied: released
        }

        if (frame == null)
        {
            Post(buffer, 0);
            return;
        }

        Crop(frame, popup);
        frame.PlaceX = x;
        frame.PlaceY = y;
        frame.PlaceWidth = frame.SourceWidth / (float)popup.Scale;
        frame.PlaceHeight = frame.SourceHeight / (float)popup.Scale;
        page.Show(frame, popup);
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
