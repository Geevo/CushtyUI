using System.Runtime.InteropServices;
using CushtyUI.Platform.Wayland;
using CushtyUI.Rendering;
using static CushtyUI.Platform.Linux.WaylandServer;

namespace CushtyUI.Platform.Linux;

// linux-dmabuf: the engine's toolkit draws with the GPU into buffers it hands over as dma-bufs, which the renderer
// reads in place. Version 4 says which GPU (the renderer's) and which formats and tilings it reads, in a table the
// toolkit maps; the toolkit's EGL picks from them, and a buffer is a dma-buf's planes made into a wl_buffer.
internal sealed unsafe partial class WebCompositor
{
    private readonly Dictionary<nint, HoleFrame> _dmabufs = [];
    private readonly Dictionary<HoleFrame, nint> _bufferOf = [];
    private readonly Dictionary<nint, HoleFrame> _params = [];
    private int _formatTable = -1;
    private uint _formatTableSize;

    /// <summary>
    /// The GPU the renderer draws with (a dev_t), and the formats and tilings it reads, as (DRM fourcc, modifier):
    /// set before the compositor starts.
    /// </summary>
    public static ulong Device;

    /// <summary>The formats and tilings the renderer can read, set before the compositor starts.</summary>
    public static (uint Format, ulong Modifier)[] Formats = [];

    private void OnDmabuf(Kind kind, nint resource, uint opcode, WlArgument* args)
    {
        switch (kind)
        {
            case Kind.Dmabuf when opcode == 0:
                wl_resource_destroy(resource);
                break;
            case Kind.Dmabuf when opcode == 1:
                nint made = MakeLike(resource, Interfaces.DmabufParams, args[0].Unsigned, Kind.Params);
                _params[made] = new HoleFrame();
                break;
            case Kind.Dmabuf:
                nint feedback = MakeLike(resource, Interfaces.DmabufFeedback, args[0].Unsigned, Kind.Feedback);
                SendFeedback(feedback);
                break;
            case Kind.Params when opcode == 0:
            case Kind.Feedback when opcode == 0:
            case Kind.Buffer when opcode == 0:
                wl_resource_destroy(resource);
                break;
            case Kind.Params when opcode == 1:
                Add(_params[resource], args);
                break;
            case Kind.Params:
                Create(resource, opcode, args);
                break;
        }
    }

    private static void Add(HoleFrame frame, WlArgument* args)
    {
        uint plane = args[1].Unsigned;
        if (plane >= HoleFrame.MostPlanes)
        {
            Libc.close(args[0].Int);
            return;
        }

        frame.Fds[plane] = args[0].Int;
        frame.Offsets[plane] = args[2].Unsigned;
        frame.Strides[plane] = args[3].Unsigned;
        frame.Modifier = ((ulong)args[4].Unsigned << 32) | args[5].Unsigned;
        frame.Planes = Math.Max(frame.Planes, (int)plane + 1);
    }

    // create (2) answers with created or failed; create_immed (3) names the buffer itself.
    private void Create(nint paramsResource, uint opcode, WlArgument* args)
    {
        HoleFrame frame = _params[paramsResource];
        _params[paramsResource] = new HoleFrame(); // the params can't be used again; the frame is the buffer's
        int first = opcode == 3 ? 1 : 0;
        frame.Width = args[first].Int;
        frame.Height = args[first + 1].Int;
        frame.Format = args[first + 2].Unsigned;
        uint id = opcode == 3 ? args[0].Unsigned : 0;
        nint client = wl_resource_get_client(paramsResource);
        nint buffer = wl_resource_create(client, Interfaces.Buffer, 1, id);
        wl_resource_set_dispatcher(buffer, &Dispatch, (nint)Kind.Buffer, 0, &Destroyed);
        _dmabufs[buffer] = frame;
        _bufferOf[frame] = buffer;
        if (opcode == 2)
        {
            Post(paramsResource, 0, [WlArgument.Of(buffer)]);
        }
    }

    private void GoneDmabuf(nint resource)
    {
        if (_params.Remove(resource, out HoleFrame? unused))
        {
            Close(unused);
        }

        if (_dmabufs.Remove(resource, out HoleFrame? frame))
        {
            _bufferOf.Remove(frame);
            frame.Gone = true;
            Close(frame);
        }
    }

    private static void Close(HoleFrame frame)
    {
        for (int plane = 0; plane < frame.Fds.Length; plane++)
        {
            if (frame.Fds[plane] >= 0)
            {
                Libc.close(frame.Fds[plane]);
                frame.Fds[plane] = -1;
            }
        }
    }

    /// <summary>Gives the buffer of <paramref name="frame"/> back to the toolkit, on the compositor's thread.</summary>
    private void ReleaseNow(HoleFrame frame)
    {
        if (_bufferOf.TryGetValue(frame, out nint buffer))
        {
            Post(buffer, 0);
        }
    }

    // Version 3 and older: each format and modifier as an event.
    private static void SendFormats(nint dmabuf)
    {
        foreach ((uint format, ulong modifier) in Formats)
        {
            Post(dmabuf, 1,
                [WlArgument.Of(format), WlArgument.Of((uint)(modifier >> 32)), WlArgument.Of((uint)modifier)]);
        }
    }

    // Version 4: the table of formats and modifiers, the GPU, and one tranche of all of them for it.
    private void SendFeedback(nint feedback)
    {
        if (_formatTable < 0)
        {
            MakeFormatTable();
        }

        Post(feedback, 1, [WlArgument.Of(_formatTable), WlArgument.Of(_formatTableSize)]);
        ulong device = Device;
        var deviceArray = new WlArray { Size = sizeof(ulong), Alloc = sizeof(ulong), Data = &device };
        Post(feedback, 2, [WlArgument.Of((nint)(&deviceArray))]);
        Post(feedback, 4, [WlArgument.Of((nint)(&deviceArray))]);
        int count = Formats.Length;
        ushort* indices = stackalloc ushort[Math.Max(1, count)];
        for (int i = 0; i < count; i++)
        {
            indices[i] = (ushort)i;
        }

        var indexArray = new WlArray { Size = (nuint)(count * sizeof(ushort)), Alloc = 0, Data = indices };
        Post(feedback, 5, [WlArgument.Of((nint)(&indexArray))]);
        Post(feedback, 6, [WlArgument.Of(0u)]);
        Post(feedback, 3);
        Post(feedback, 0);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FormatEntry
    {
        public uint Format;
        public uint Pad;
        public ulong Modifier;
    }

    private void MakeFormatTable()
    {
        _formatTableSize = (uint)(Formats.Length * sizeof(FormatEntry));
        _formatTable = Libc.memfd_create("CushtyUI formats", 1); // MFD_CLOEXEC
        Libc.ftruncate(_formatTable, _formatTableSize);
        nint mapped = Libc.mmap(0, _formatTableSize, 3, 1, _formatTable, 0); // read and write, shared
        var entries = new Span<FormatEntry>((void*)mapped, Formats.Length);
        for (int i = 0; i < Formats.Length; i++)
        {
            entries[i] = new FormatEntry { Format = Formats[i].Format, Modifier = Formats[i].Modifier };
        }

        Libc.munmap(mapped, _formatTableSize);
    }
}
