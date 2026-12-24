using System.Numerics;
using System.Runtime.InteropServices;
using CushtyUI.Rendering;
using CushtyUI.Scene;

namespace CushtyUI.Graphics.Vulkan;

// Pictures drawn by something else (a web page) in the holes the scene leaves for them: each drawn as an image quad
// where its hole is in the order, by the quad shader's image path, its frame bound where the image atlas goes, so
// clips, corners, fades and glass over it are the scene's own. A dma-buf frame is imported once and read in place;
// pixels in memory are uploaded as they change. Made only once a web view asks (DrawHolePictures), so an app that
// shows none carries none of it, and the window's device is made again, the first time, with what the import needs.
internal sealed unsafe partial class VulkanRenderer
{
    private const int MostHoles = 8; // pictures drawn in one frame; more are left out

    private static Func<VulkanRenderer, HoleDrawing>? s_makeHoles;
    private HoleDrawing? _holes;

    /// <summary>Has windows' renderers draw the pictures shown in holes, and devices made from now on read dma-bufs.
    /// </summary>
    public static void DrawHolePictures()
    {
        if (s_makeHoles != null)
        {
            return;
        }

        Gpu.MoreExtensions = &ImportExtensions;
        s_makeHoles = static renderer => new HoleDrawing(renderer);
    }

    private static uint ImportExtensions(nint physical, byte** names)
    {
        var enumerate = (delegate* unmanaged<nint, byte*, uint*, ExtensionProperties*, int>)
            Vk.Function(Gpu.Instance, "vkEnumerateDeviceExtensionProperties"u8);
        uint count = 0;
        enumerate(physical, null, &count, null);
        var known = new ExtensionProperties[count];
        fixed (ExtensionProperties* items = known)
        {
            enumerate(physical, null, &count, items);
        }

        foreach (string wanted in HoleDrawing.Imports)
        {
            if (Find(known, wanted) == null)
            {
                return 0;
            }
        }

        for (int i = 0; i < HoleDrawing.Imports.Length; i++)
        {
            names[i] = Find(known, HoleDrawing.Imports[i]);
        }

        return (uint)HoleDrawing.Imports.Length;
    }

    // The name as the device has it, kept for the process (the device reads it as it's made), or null.
    private static byte* Find(ExtensionProperties[] known, string wanted)
    {
        foreach (ExtensionProperties extension in known)
        {
            string name = Marshal.PtrToStringUTF8((nint)extension.Name) ?? "";
            if (name == wanted)
            {
                return (byte*)Marshal.StringToCoTaskMemUTF8(name);
            }
        }

        return null;
    }

    private const int FormatBgra8 = 44;
    private const uint DrmArgb8888 = 0x34325241, DrmXrgb8888 = 0x34325258;
    private const int TilingDrmModifier = 1000158000;
    private const uint HandleDmaBuf = 0x200;

    [StructLayout(LayoutKind.Sequential)]
    private struct DrmProperties()
    {
        public int Type = 1000353000;
        public void* Next;
        public uint HasPrimary, HasRender;
        public long PrimaryMajor, PrimaryMinor, RenderMajor, RenderMinor;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Properties2()
    {
        public int Type = 1000059001;
        public void* Next;
        public fixed byte Properties[824]; // VkPhysicalDeviceProperties
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ModifierProperties
    {
        public ulong Modifier;
        public uint Planes;
        public uint Features;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ModifierList()
    {
        public int Type = 1000158000;
        public void* Next;
        public uint Count;
        public ModifierProperties* Items;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FormatProperties2()
    {
        public int Type = 1000059002;
        public void* Next;
        public uint Linear, Optimal, Buffer;
    }

    /// <summary>
    /// The GPU windows draw with, as a dev_t, and the formats and tilings it reads a dma-buf in: what
    /// a compositor tells the engine to draw into. False before a window's device, or where it can't import.
    /// </summary>
    public static bool HoleFormats(out ulong device, out (uint Format, ulong Modifier)[] formats)
    {
        device = 0;
        formats = [];
        nint physical = Gpu.WindowsPhysical;
        if (physical == 0)
        {
            return false;
        }

        nint instance = Gpu.Instance;
        var properties2 = (delegate* unmanaged<nint, Properties2*, void>)
            Vk.Function(instance, "vkGetPhysicalDeviceProperties2"u8);
        var formatProperties2 = (delegate* unmanaged<nint, int, FormatProperties2*, void>)
            Vk.Function(instance, "vkGetPhysicalDeviceFormatProperties2"u8);
        if (properties2 == null || formatProperties2 == null)
        {
            return false;
        }

        var drm = new DrmProperties();
        var properties = new Properties2 { Next = &drm };
        properties2(physical, &properties);
        if (drm.HasRender == 0)
        {
            return false;
        }

        device = MakeDev((ulong)drm.RenderMajor, (ulong)drm.RenderMinor);
        var list = new ModifierList();
        var format = new FormatProperties2 { Next = &list };
        formatProperties2(physical, FormatBgra8, &format);
        var items = new ModifierProperties[list.Count];
        fixed (ModifierProperties* pointer = items)
        {
            list.Items = pointer;
            formatProperties2(physical, FormatBgra8, &format);
        }

        var found = new List<(uint, ulong)>();
        var planes = new Dictionary<ulong, int>();
        const uint Sampled = 0x1;
        foreach (ModifierProperties item in items)
        {
            if (item.Planes is >= 1 and <= HoleFrame.MostPlanes && (item.Features & Sampled) != 0)
            {
                found.Add((DrmArgb8888, item.Modifier));
                found.Add((DrmXrgb8888, item.Modifier));
                planes[item.Modifier] = (int)item.Planes;
            }
        }

        HoleDrawing.Planes = planes;

        formats = [.. found];
        return formats.Length > 0;
    }

    // glibc's makedev.
    private static ulong MakeDev(ulong major, ulong minor) =>
        ((major & 0xFFFFF000) << 32) | ((major & 0xFFF) << 8) | ((minor & 0xFFFFFF00) << 12) | (minor & 0xFF);

    // The holes of a frame about to be drawn: their pictures made ready, their quads written after the scene's.
    private void StartHoles(Scene.Scene scene, float scale)
    {
        if (s_makeHoles != null)
        {
            (_holes ??= s_makeHoles(this)).Start(scene, scale);
        }
    }

    private sealed class Import
    {
        public readonly Texture Texture = new() { Layouts = [Vk.LayoutUndefined] };
        public long Version = -1;
    }

    private struct HoleDraw
    {
        public int Quad;  // the scene's quad it's drawn before
        public uint Index; // its own quad, after the scene's
        public ulong Set;
        public bool Drawn;
        public IHolePicture Picture;
        public HoleFrame Frame;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SubresourceLayout
    {
        public ulong Offset, Size, RowPitch, ArrayPitch, DepthPitch;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ExplicitModifier()
    {
        public int Type = 1000158004;
        public void* Next;
        public ulong Modifier;
        public uint Planes;
        public SubresourceLayout* Layouts;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ExternalImage()
    {
        public int Type = 1000072001;
        public void* Next;
        public uint Handles = HandleDmaBuf;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ImportFd()
    {
        public int Type = 1000074000;
        public void* Next;
        public uint Handle = HandleDmaBuf;
        public int Fd;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Dedicated()
    {
        public int Type = 1000127001;
        public void* Next;
        public ulong Image;
        public ulong Buffer;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FileDescriptorProperties()
    {
        public int Type = 1000074001;
        public void* Next;
        public uint TypeBits;
    }

    private sealed class HoleDrawing : IDisposable
    {
        // The extensions that import a dma-buf as an image: all of them, or none.
        public static readonly string[] Imports =
        [
            "VK_KHR_external_memory_fd", "VK_EXT_external_memory_dma_buf", "VK_EXT_image_drm_format_modifier",
            "VK_KHR_image_format_list", "VK_EXT_queue_family_foreign",
        ];

        // The modifiers the device reads, with the planes each has (a compressed one's metadata is a plane).
        public static Dictionary<ulong, int>? Planes;

        private static bool s_renewed;

        private readonly VulkanRenderer _renderer;
        private readonly delegate* unmanaged<nint, uint, int, FileDescriptorProperties*, int> _fileDescriptorProperties;
        private readonly ulong _pool;
        private readonly ulong[][] _sets; // a frame slot's quad sets, one for each hole
        private readonly List<(IHolePicture Picture, HoleFrame Frame)>[] _reading; // by each slot's last frame
        private readonly Dictionary<HoleFrame, Import> _imports = [];
        private readonly List<HoleFrame> _gone = [];
        private readonly HoleDraw[] _draws = new HoleDraw[MostHoles];
        private readonly List<Texture> _acquired = new(MostHoles);
        private const uint ForeignFamily = ~2u; // VK_QUEUE_FAMILY_FOREIGN_EXT
        private const uint StageTop = 0x1;

        public HoleDrawing(VulkanRenderer renderer)
        {
            _renderer = renderer;
            Gpu gpu = renderer._gpu!;
            _fileDescriptorProperties = (delegate* unmanaged<nint, uint, int, FileDescriptorProperties*, int>)
                Vk.DeviceFunction(gpu.Device, "vkGetMemoryFdPropertiesKHR"u8);
            Renew = _fileDescriptorProperties == null && !s_renewed && !renderer.IsOffscreen;
            const uint Sets = FramesInFlight * MostHoles;
            DescriptorPoolSize* sizes = stackalloc DescriptorPoolSize[2];
            sizes[0] = new DescriptorPoolSize { Type = Vk.DescriptorStorage, Count = Sets * Programs.QuadBuffers };
            sizes[1] = new DescriptorPoolSize { Type = Vk.DescriptorImage, Count = Sets * Programs.QuadTextures };
            var poolInfo = new DescriptorPoolInfo { MaxSets = Sets, SizeCount = 2, Sizes = sizes };
            ulong pool;
            Vk.Check(Vk.CreateDescriptorPool(gpu.Device, &poolInfo, 0, &pool), "vkCreateDescriptorPool");
            _pool = pool;
            _sets = new ulong[FramesInFlight][];
            _reading = new List<(IHolePicture, HoleFrame)>[FramesInFlight];
            ulong layout = renderer._programs!.QuadSetLayout;
            for (int slot = 0; slot < FramesInFlight; slot++)
            {
                _reading[slot] = [];
                _sets[slot] = new ulong[MostHoles];
                for (int hole = 0; hole < MostHoles; hole++)
                {
                    var info = new DescriptorSetInfo { Pool = pool, Count = 1, Layouts = &layout };
                    ulong set;
                    Vk.Check(Vk.AllocateDescriptorSets(gpu.Device, &info, &set), "vkAllocateDescriptorSets");
                    _sets[slot][hole] = set;
                }
            }
        }

        /// <summary>The device can't import a dma-buf: it's made again with what that needs.</summary>
        public bool Renew { get; private set; }

        // The window's device is made again, with the extensions the import needs, before the frame is begun; these
        // holes go with the old one.
        public void RenewDevice()
        {
            VulkanRenderer renderer = _renderer;
            bool software = renderer._gpu!.IsSoftware;
            renderer._lossReason = "made again to read web pages' frames"; // so the device isn't shared on
            renderer.ReleaseDeviceResources();
            renderer._lossReason = null;
            renderer.CreateDeviceResources(software ? AdapterUse.Software : AdapterUse.GpuOnly);
            renderer._needsReconfigure = true;
            renderer._plan.ForgetBackdrops();
            s_renewed = true;
        }

        public int Count { get; private set; }

        public void Start(Scene.Scene scene, float scale)
        {
            VulkanRenderer renderer = _renderer;
            int slot = renderer._slotCursor;
            Done(slot); // the slot's last frame is finished: Record waited for it
            DropGone();
            Count = 0;
            if (scene.HoleCount == 0)
            {
                return;
            }

            ReadOnlySpan<HolePrimitive> holes = scene.Holes!.Of(scene);
            nint window = renderer._native.Window;
            foreach (ref readonly HolePrimitive hole in holes)
            {
                if (Count == MostHoles || HolePictures.At(window, hole.Id) is not { } picture)
                {
                    continue;
                }

                if (picture.Current is not { } frame)
                {
                    continue;
                }

                if (!Add(scene, hole, picture, frame, scale))
                {
                    continue; // nothing over a page not drawn
                }

                for (int layer = 0; Count < MostHoles && picture.Over(layer) is { } over; layer++)
                {
                    Add(scene, hole, picture, over, scale);
                }
            }
        }

        // A frame drawn in a hole, after those before it: false where it can't be read yet.
        private bool Add(Scene.Scene scene, in HolePrimitive hole, IHolePicture picture, HoleFrame frame, float scale)
        {
            Texture? texture = Ready(frame);
            if (texture == null)
            {
                picture.Read(frame);
                return false;
            }

            int slot = _renderer._slotCursor;
            _reading[slot].Add((picture, frame));
            uint index = (uint)(scene.Quads.Length + Count);
            WriteQuad(index, hole, frame, scale);
            ulong set = _sets[slot][Count];
            Describe(set, texture);
            _draws[Count++] = new HoleDraw
            {
                Quad = hole.Quad,
                Index = index,
                Set = set,
                Picture = picture,
                Frame = frame,
            };
            return true;
        }

        // The quad a hole's picture is drawn as: its box at whole pixels, the frame's part that is the page over it.
        private void WriteQuad(uint index, in HolePrimitive hole, HoleFrame frame, float scale)
        {
            Vector4 bounds = hole.Bounds;
            Vector4 corners = hole.CornerRadii;
            if (frame.PlaceWidth > 0) // drawn over the picture, where it says: a popup's square corners
            {
                bounds = new Vector4(bounds.X + frame.PlaceX, bounds.Y + frame.PlaceY, frame.PlaceWidth,
                    frame.PlaceHeight);
                corners = Vector4.Zero;
            }

            if (hole.Transform == 0)
            {
                float left = MathF.Round(bounds.X * scale) / scale;
                float top = MathF.Round(bounds.Y * scale) / scale;
                bounds = new Vector4(left, top, bounds.Z, bounds.W);
            }

            var quad = new QuadPrimitive
            {
                Bounds = bounds,
                CornerRadii = corners,
                Background = Vector4.One,
                BorderColor = new Vector4(frame.SourceX, frame.SourceY, frame.SourceWidth, frame.SourceHeight),
                Clip = hole.Clip,
                ClipRadii = hole.ClipRadii,
                Opacity = hole.Opacity,
                Kind = QuadPrimitive.KindImage,
                Transform = hole.Transform,
            };
            FrameSlot slot = _renderer._slots[_renderer._slotCursor];
            ulong at = _renderer._quadOffset + (index * (ulong)QuadPrimitive.SizeInBytes);
            *(QuadPrimitive*)(slot.Data.Data + at) = quad;
        }

        // The hole's quad set: the scene's, with the frame where the image atlas goes.
        private void Describe(ulong set, Texture frame)
        {
            VulkanRenderer renderer = _renderer;
            FrameSlot slot = renderer._slots[renderer._slotCursor];
            ulong buffer = slot.Data.Buffer;
            var quads = new DescriptorBuffer
            {
                Buffer = buffer,
                Offset = renderer._quadOffset,
                Range = renderer._quadCapacity * (ulong)QuadPrimitive.SizeInBytes,
            };
            var transforms = new DescriptorBuffer
            {
                Buffer = buffer,
                Offset = renderer._transformOffset,
                Range = renderer._transformCapacity * (ulong)TransformPrimitive.SizeInBytes,
            };
            var glasses = new DescriptorBuffer
            {
                Buffer = buffer,
                Offset = renderer._glassOffset,
                Range = renderer._glassCapacity * (ulong)GlassPrimitive.SizeInBytes,
            };
            var liquids = new DescriptorBuffer
            {
                Buffer = buffer,
                Offset = renderer._liquidOffset,
                Range = renderer._liquidCapacity * (ulong)LiquidShape.SizeInBytes,
            };
            Programs programs = renderer._programs!;
            renderer.Describe(set, 0, renderer._atlasTexture!, programs.NearestSampler);
            renderer.Describe(set, 1, renderer._colorAtlasTexture!, programs.NearestSampler);
            renderer.Describe(set, 2, frame, programs.NearestSampler);
            renderer.Describe(set, 3, renderer._backdropTexture!, programs.LinearSampler);
            renderer.Describe(set, 4, renderer.LayerSource(0), programs.NearestSampler);
            renderer.Describe(set, 5, Vk.DescriptorStorage, &quads);
            renderer.Describe(set, 6, Vk.DescriptorStorage, &transforms);
            renderer.Describe(set, 7, Vk.DescriptorStorage, &glasses);
            renderer.Describe(set, 8, Vk.DescriptorStorage, &liquids);
        }

        /// <summary>A pass's quads, with the holes' pictures drawn where their holes are among them.</summary>
        public void DrawPass(in FramePlan.Pass pass, float scale)
        {
            FramePlan.Pass part = pass;
            for (int i = 0; i < Count; i++)
            {
                ref HoleDraw draw = ref _draws[i];
                if (draw.Drawn || draw.Quad < part.Start || draw.Quad > pass.End)
                {
                    continue;
                }

                draw.Drawn = true;
                if (draw.Quad > part.Start)
                {
                    part.End = draw.Quad;
                    _renderer.DrawQuads(part, scale);
                }

                DrawPicture(draw, pass.Target, scale);
                part.Start = draw.Quad;
            }

            part.End = pass.End;
            if (part.End > part.Start)
            {
                _renderer.DrawQuads(part, scale);
            }
        }

        private void DrawPicture(in HoleDraw draw, int target, float scale)
        {
            VulkanRenderer renderer = _renderer;
            var globals = new Globals
            {
                ViewportWidth = renderer._width,
                ViewportHeight = renderer._height,
                Scale = scale,
                FirstQuad = draw.Index,
                OriginX = renderer.Origin,
                OriginY = renderer.Origin,
            };
            const int Sets = 4;
            const int ConstantSets = 2;
            FrameSlot slot = renderer._slots[renderer._slotCursor];
            uint constants = renderer.WriteConstants(&globals, (uint)sizeof(Globals));
            uint* offsets = stackalloc uint[ConstantSets] { constants, constants };
            ulong* sets = stackalloc ulong[Sets] { slot.VertexSet, slot.ConstantSet, draw.Set, slot.ConstantSet };
            _ = target;
            renderer.SetViewport(renderer._width, renderer._height);
            Vk.CmdBindPipeline(renderer.Commands, 0, renderer._programs!.QuadPipeline);
            Vk.CmdBindDescriptorSets(
                renderer.Commands, 0, renderer._programs!.QuadLayout, 0, Sets, sets, ConstantSets, offsets);
            Vk.CmdDraw(renderer.Commands, 4, 1, 0, 0);
        }

        /// <summary>The frame was presented: each picture drawn may draw its next.</summary>
        public void Presented()
        {
            for (int i = 0; i < Count; i++)
            {
                _draws[i].Picture.Shown(_draws[i].Frame);
                _draws[i].Drawn = false;
            }
        }

        // The frames a slot's last frame read: the GPU is done with them.
        private void Done(int slot)
        {
            foreach ((IHolePicture picture, HoleFrame frame) in _reading[slot])
            {
                picture.Read(frame);
            }

            _reading[slot].Clear();
        }

        // What was made of frames whose buffers went goes as the GPU is done with it.
        private void DropGone()
        {
            foreach ((HoleFrame frame, Import import) in _imports)
            {
                if (frame.Gone)
                {
                    _renderer.Retire(import.Texture);
                    _gone.Add(frame);
                }
            }

            foreach (HoleFrame frame in _gone)
            {
                _imports.Remove(frame);
            }

            _gone.Clear();
        }

        // The frame as an image to read, imported or uploaded and laid out for reading; null if it can't be.
        private Texture? Ready(HoleFrame frame)
        {
            if (!_imports.TryGetValue(frame, out Import? import))
            {
                import = new Import();
                bool made = frame.Planes > 0 ? Imported(frame, import.Texture) : Made(frame, import.Texture);
                if (!made)
                {
                    return null;
                }

                _imports[frame] = import;
            }

            if (frame.Planes > 0)
            {
                if (import.Version != frame.Version)
                {
                    import.Version = frame.Version;
                    WaitForWriter(frame.Fds[0]);
                }

                Acquire(import.Texture);
            }
            else if (import.Version != frame.Version)
            {
                import.Version = frame.Version;
                Upload(frame, import.Texture);
            }

            return import.Texture;
        }

        // A dma-buf's poll says when what writes it (the engine's GPU work) is done: it nearly always is by now.
        private static void WaitForWriter(int fd)
        {
            var poll = new PollFd { Fd = fd, Events = 1 }; // POLLIN: the writes are done
            _ = Poll(&poll, 1, 100);
        }

        // A dma-buf is the engine's between frames: each frame that reads it takes it from the foreign queue, as the
        // engine left it (the driver resolving a compressed one's metadata as it needs), and gives it back after.
        private void Acquire(Texture texture)
        {
            if (texture.Layouts[0] == Vk.LayoutRead)
            {
                return; // taken already this frame, for another hole
            }

            Pass(texture, Vk.LayoutGeneral, Vk.LayoutRead, ForeignFamily, _renderer._gpu!.Family);
            _acquired.Add(texture);
        }

        /// <summary>Gives back the dma-bufs this frame read, after its passes.</summary>
        public void Finish()
        {
            foreach (Texture texture in _acquired)
            {
                Pass(texture, Vk.LayoutRead, Vk.LayoutGeneral, _renderer._gpu!.Family, ForeignFamily);
            }

            _acquired.Clear();
        }

        private void Pass(Texture texture, int from, int to, uint fromFamily, uint toFamily)
        {
            bool taking = to == Vk.LayoutRead;
            var barrier = new ImageBarrier
            {
                SourceAccess = taking ? 0 : Vk.AccessShaderRead,
                DestinationAccess = taking ? Vk.AccessShaderRead : 0,
                OldLayout = from,
                NewLayout = to,
                SourceFamily = fromFamily,
                DestinationFamily = toFamily,
                Image = texture.Image,
            };
            uint before = taking ? StageTop : Vk.StageFragment;
            uint after = taking ? Vk.StageFragment : Vk.StageEnd;
            Vk.CmdPipelineBarrier(_renderer.Commands, before, after, 0, 0, null, 0, null, 1, &barrier);
            texture.Layouts[0] = to;
        }

        private bool Imported(HoleFrame frame, Texture texture)
        {
            if (_fileDescriptorProperties == null || Planes == null
                || !Planes.TryGetValue(frame.Modifier, out int count) || count != frame.Planes || !OneBuffer(frame))
            {
                return false; // planes in buffers of their own (disjoint) aren't read
            }

            nint device = _renderer._gpu!.Device;
            SubresourceLayout* layouts = stackalloc SubresourceLayout[HoleFrame.MostPlanes];
            for (int plane = 0; plane < count; plane++)
            {
                layouts[plane] = new SubresourceLayout
                {
                    Offset = frame.Offsets[plane],
                    RowPitch = frame.Strides[plane],
                };
            }

            var modifier = new ExplicitModifier
            {
                Modifier = frame.Modifier,
                Planes = (uint)count,
                Layouts = layouts,
            };
            var external = new ExternalImage { Next = &modifier };
            var info = new ImageInfo
            {
                Next = &external,
                Format = FormatBgra8,
                Width = (uint)frame.Width,
                Height = (uint)frame.Height,
                Tiling = TilingDrmModifier,
                Usage = Vk.ImageSampled,
                Layout = Vk.LayoutUndefined,
            };
            ulong image;
            if (Vk.CreateImage(device, &info, 0, &image) < 0)
            {
                return false;
            }

            int fd = Dup(frame.Fds[0]);
            var properties = new FileDescriptorProperties();
            MemoryRequirements needs;
            Vk.GetImageMemoryRequirements(device, image, &needs);
            if (fd < 0 || _fileDescriptorProperties(device, HandleDmaBuf, fd, &properties) < 0)
            {
                Vk.DestroyImage(device, image, 0);
                Close(fd);
                return false;
            }

            uint types = needs.TypeBits & properties.TypeBits;
            var dedicated = new Dedicated { Image = image };
            var import = new ImportFd { Next = &dedicated, Fd = fd };
            var memoryInfo = new MemoryInfo
            {
                Next = &import,
                Size = needs.Size,
                MemoryType = (uint)System.Numerics.BitOperations.TrailingZeroCount(types),
            };
            ulong memory = 0;
            int result;
            lock (_renderer._gpu.QueueLock)
            {
                result = types == 0 ? -1 : Vk.AllocateMemory(device, &memoryInfo, 0, &memory);
            }

            if (result < 0)
            {
                Vk.DestroyImage(device, image, 0);
                Close(fd); // not taken
                return false;
            }

            Vk.BindImageMemory(device, image, memory, 0);
            texture.Image = image;
            texture.Memory = memory;
            texture.Width = (uint)frame.Width;
            texture.Height = (uint)frame.Height;
            texture.Read = View(image, frame.Format == DrmXrgb8888);
            texture.Layouts[0] = Vk.LayoutGeneral; // the engine's, till a frame takes it
            return true;
        }

        // Whether each plane's descriptor is the same buffer as the first's.
        private static bool OneBuffer(HoleFrame frame)
        {
            Stat first, other;
            if (FStat(frame.Fds[0], &first) != 0)
            {
                return false;
            }

            for (int plane = 1; plane < frame.Planes; plane++)
            {
                if (FStat(frame.Fds[plane], &other) != 0 || other.Device != first.Device || other.Inode != first.Inode)
                {
                    return false;
                }
            }

            return true;
        }

        // An image of its own for pixels in memory, uploaded as they change.
        private bool Made(HoleFrame frame, Texture texture)
        {
            Texture? made = texture;
            _renderer.MakeTexture(ref made, (uint)frame.Width, (uint)frame.Height, 1, FormatBgra8, target: false);
            if (frame.Format == DrmXrgb8888)
            {
                Vk.DestroyImageView(_renderer._gpu!.Device, texture.Read, 0);
                texture.Read = View(texture.Image, opaque: true);
            }

            return true;
        }

        private void Upload(HoleFrame frame, Texture texture)
        {
            if (texture.Width != frame.Width || texture.Height != frame.Height)
            {
                return; // the size changed: a new frame object comes for it
            }

            ulong bytes = (ulong)frame.Stride * (ulong)frame.Height;
            byte* staged = _renderer.Stage(bytes, out ulong buffer, out ulong offset);
            lock (frame)
            {
                if (frame.Pixels == 0)
                {
                    return; // let go of meanwhile: it isn't drawn again
                }

                Buffer.MemoryCopy((void*)frame.Pixels, staged, bytes, bytes);
            }

            var copy = new BufferImageCopy
            {
                BufferOffset = offset,
                RowLength = (uint)(frame.Stride / 4),
                Width = (uint)frame.Width,
                Height = (uint)frame.Height,
            };
            _renderer.LayOut(texture, Vk.LayoutCopyTarget);
            Vk.CmdCopyBufferToImage(_renderer.Commands, buffer, texture.Image, Vk.LayoutCopyTarget, 1, &copy);
            _renderer.LayOut(texture, Vk.LayoutRead);
        }

        // A view that reads the frame's B, G, R, A bytes as colour, its alpha as one where it has none.
        private ulong View(ulong image, bool opaque)
        {
            const int One = 2; // VK_COMPONENT_SWIZZLE_ONE
            var info = new ImageViewInfo { Image = image, Format = FormatBgra8, A = opaque ? One : 0 };
            ulong view;
            Vk.Check(Vk.CreateImageView(_renderer._gpu!.Device, &info, 0, &view), "vkCreateImageView");
            return view;
        }

        public void Dispose()
        {
            for (int slot = 0; slot < FramesInFlight; slot++)
            {
                Done(slot);
            }

            foreach (Import import in _imports.Values)
            {
                _renderer.Retire(import.Texture);
            }

            _imports.Clear();
            Vk.DestroyDescriptorPool(_renderer._gpu!.Device, _pool, 0); // the GPU is idle
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PollFd
    {
        public int Fd;
        public short Events, Returned;
    }

    [LibraryImport("libc", EntryPoint = "poll")]
    private static partial int Poll(PollFd* fds, nuint count, int timeout);

    [LibraryImport("libc", EntryPoint = "dup")]
    private static partial int Dup(int fd);

    [LibraryImport("libc", EntryPoint = "fstat")]
    private static partial int FStat(int fd, Stat* stat);

    // The start of glibc's struct stat on 64-bit Linux, in a buffer its full size.
    [StructLayout(LayoutKind.Sequential, Size = 256)]
    private struct Stat
    {
        public ulong Device, Inode;
    }

    [LibraryImport("libc", EntryPoint = "close")]
    private static partial int Close(int fd);
}
