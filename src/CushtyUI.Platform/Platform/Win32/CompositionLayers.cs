using System.Numerics;
using System.Runtime.InteropServices;
using CushtyUI.Graphics;
using CushtyUI.Scene;

namespace CushtyUI.Platform.Win32;

/// <summary>
/// A window's layers in DirectComposition, the system's compositor: a visual with the renderer's swapchain under the
/// views, a visual for each view (a web page) and one with the swapchain over them, in that order. Each view's visual
/// is three: the screen's clip outside any transform, the transform with its clip and opacity, and the page itself in
/// its pixels, its corners rounded, given to the engine to draw into. Made on the app thread by the first view; the
/// renderer's thread attaches the swapchains and places the views each frame. The device's calls may come from both.
/// </summary>
[System.Runtime.Versioning.SupportedOSPlatform("windows")]
internal sealed unsafe partial class CompositionLayers : WindowLayers
{
    private static readonly Guid DeviceId = new("C37EA93A-E7AA-450D-B16F-9746CB0407F3"); // IDCompositionDevice

    // Slots, as dcomp.h lays the interfaces out (an overload's two forms in the opposite order to the header's).
    private const int CommitSlot = 3, CreateTargetSlot = 6, CreateVisualSlot = 7; // IDCompositionDevice
    private const int CreateEffectGroupSlot = 23, CreateRectangleClipSlot = 24;
    private const int SetRootSlot = 3; // IDCompositionTarget
    private const int SetTransformSlot = 8, SetEffectSlot = 10, SetClipObjectSlot = 13, SetClipRectSlot = 14;
    private const int SetContentSlot = 15, AddVisualSlot = 16, RemoveVisualSlot = 17; // IDCompositionVisual
    private const int SetOpacitySlot = 4; // IDCompositionEffectGroup
    // IDCompositionRectangleClip's float setters
    private const int SetLeftSlot = 4, SetTopSlot = 6, SetRightSlot = 8, SetBottomSlot = 10;
    private const int FirstRadiusSlot = 12; // top left x; then y, top right x, y, bottom left x, y, bottom right x, y

    private static readonly Dictionary<nint, CompositionLayers> OfWindow = [];

    private readonly Lock _lock = new();
    private readonly nint _device;
    private readonly nint _root, _under, _over;
    private readonly List<Slot> _slots = [];
    private nint _target;

    // A view's visuals, and what they were last given so an unchanged frame commits nothing.
    private sealed class Slot
    {
        public required object Owner;
        public nint Screen, World, Page, Effect, WorldClip, PageClip;
        public int Visual;
        public bool Hidden = true;
        public Vector4 ScreenClip, Clip, ClipRadii, PageRect, CornerRadii;
        public Matrix3x2 WorldMatrix, PageMatrix;
        public float Opacity = -1;
    }

    private CompositionLayers(nint window, nint device) : base(window)
    {
        _device = device;
        _root = MakeVisual();
        _under = MakeVisual();
        _over = MakeVisual();
        AddVisual(_root, _under, above: false, 0); // with no reference, false is on top of the others
        AddVisual(_root, _over, above: false, 0);
        Open();
    }

    /// <summary>The window's layers, made the first time; null where the system has no DirectComposition.</summary>
    public static CompositionLayers? For(Win32Window window)
    {
        nint handle = window.NativeHandle;
        if (OfWindow.TryGetValue(handle, out CompositionLayers? layers))
        {
            return layers;
        }

        nint device;
        Guid id = DeviceId;
        if (DCompositionCreateDevice(0, &id, &device) < 0 || device == 0)
        {
            return null;
        }

        Graphics.D3D11.D3D11Renderer.DrawIntoLayers();
        layers = new CompositionLayers(handle, device);
        OfWindow[handle] = layers;
        return layers;
    }

    /// <summary>A view's visual for its engine to draw into, the page in its pixels; on the app thread.</summary>
    public nint AddView(object owner)
    {
        var slot = new Slot { Owner = owner };
        slot.Screen = MakeVisual();
        slot.World = MakeVisual();
        slot.Page = MakeVisual();
        slot.Effect = Make(CreateEffectGroupSlot);
        slot.WorldClip = Make(CreateRectangleClipSlot);
        slot.PageClip = Make(CreateRectangleClipSlot);
        lock (_lock)
        {
            AddVisual(slot.Screen, slot.World, above: true, 0);
            AddVisual(slot.World, slot.Page, above: true, 0);
            _ = CallPointer(slot.World, SetEffectSlot, slot.Effect);
            _ = CallPointer(slot.World, SetClipObjectSlot, slot.WorldClip);
            _ = CallPointer(slot.Page, SetClipObjectSlot, slot.PageClip);
            slot.Hidden = false;
            Hide(slot); // till a frame places it
            AddVisual(_root, slot.Screen, above: false, _over); // under what's drawn over the views
            _slots.Add(slot);
            Commit();
        }

        return slot.Page;
    }

    /// <summary>Which visual of the scene the view is drawn in place of; on the app thread.</summary>
    public void Place(object owner, int visual)
    {
        lock (_lock)
        {
            foreach (Slot slot in _slots)
            {
                if (ReferenceEquals(slot.Owner, owner))
                {
                    slot.Visual = visual;
                }
            }
        }
    }

    /// <summary>What the engine added to a view's visual is shown: the device's changes go to the screen.</summary>
    public void CommitNow()
    {
        lock (_lock)
        {
            Commit();
        }
    }

    /// <summary>Whether the last frame drew the view.</summary>
    public bool Drawn(object owner)
    {
        lock (_lock)
        {
            foreach (Slot slot in _slots)
            {
                if (ReferenceEquals(slot.Owner, owner))
                {
                    return !slot.Hidden;
                }
            }
        }

        return false;
    }

    /// <summary>The view is gone; with the last, the window is drawn by its renderer alone again.</summary>
    public void RemoveView(object owner)
    {
        lock (_lock)
        {
            for (int i = _slots.Count - 1; i >= 0; i--)
            {
                Slot slot = _slots[i];
                if (!ReferenceEquals(slot.Owner, owner))
                {
                    continue;
                }

                _ = CallPointer(_root, RemoveVisualSlot, slot.Screen);
                foreach (nint made in (ReadOnlySpan<nint>)[slot.Page, slot.World, slot.Screen, slot.Effect,
                    slot.WorldClip, slot.PageClip])
                {
                    Release(made);
                }

                _slots.RemoveAt(i);
            }

            Commit();
            if (_slots.Count == 0)
            {
                Close();
                OfWindow.Remove(Window);
            }
        }
    }

    public override bool Attach(
        nint factory, nint device, uint width, uint height, int format, uint flags, out nint under, out nint over)
    {
        under = over = 0;
        const int Opaque = 3, Premultiplied = 1; // DXGI_ALPHA_MODE_IGNORE, _PREMULTIPLIED
        int underAlpha = SeeThrough ? Premultiplied : Opaque;
        if (!MakeSwapChain(factory, device, width, height, format, flags, underAlpha, out under)
            || !MakeSwapChain(factory, device, width, height, format, 0, Premultiplied, out over))
        {
            Release(under);
            under = 0;
            return false;
        }

        lock (_lock)
        {
            nint target;
            if (((delegate* unmanaged[Stdcall]<nint, nint, int, nint*, int>)Table(_device)[CreateTargetSlot])(
                _device, Window, 0, &target) < 0)
            {
                Release(under);
                Release(over);
                under = over = 0;
                return false;
            }

            _target = target;
            _ = CallPointer(_under, SetContentSlot, under);
            _ = CallPointer(_over, SetContentSlot, over);

            _ = CallPointer(_target, SetRootSlot, _root);
            Commit();
        }

        return true;
    }

    private static bool MakeSwapChain(
        nint factory, nint device, uint width, uint height, int format, uint flags, int alpha, out nint made)
    {
        const uint RenderTargetOutput = 0x20;
        const int Stretch = 0, FlipDiscard = 4;
        var desc = new SwapChainDesc
        {
            Width = width,
            Height = height,
            Format = format,
            SampleCount = 1,
            Usage = RenderTargetOutput,
            BufferCount = 2,
            Scaling = Stretch,
            SwapEffect = FlipDiscard,
            AlphaMode = alpha,
            Flags = flags,
        };
        nint chain;
        const int CreateForCompositionSlot = 24; // IDXGIFactory2
        int result = ((delegate* unmanaged[Stdcall]<nint, nint, SwapChainDesc*, nint, nint*, int>)
            Table(factory)[CreateForCompositionSlot])(factory, device, &desc, 0, &chain);
        made = result < 0 ? 0 : chain;
        return result >= 0;
    }

    public override void Detach()
    {
        lock (_lock)
        {
            _ = CallPointer(_under, SetContentSlot, 0);
            _ = CallPointer(_over, SetContentSlot, 0);
            if (_target != 0)
            {
                _ = CallPointer(_target, SetRootSlot, 0);
            }

            Commit();
            Release(_target);
            _target = 0;
        }
    }

    public override void Show(
        ReadOnlySpan<HolePrimitive> holes, ReadOnlySpan<TransformPrimitive> transforms, float scale, float origin)
    {
        lock (_lock)
        {
            bool changed = false;
            foreach (Slot slot in _slots)
            {
                int at = -1;
                for (int i = 0; i < holes.Length; i++)
                {
                    if (holes[i].Id == slot.Visual && slot.Visual != 0)
                    {
                        at = i;
                        break;
                    }
                }

                if (at < 0)
                {
                    changed |= Hide(slot);
                    continue;
                }

                TransformPrimitive transform = holes[at].Transform > 0 && holes[at].Transform < transforms.Length
                    ? transforms[holes[at].Transform]
                    : default;
                changed |= Place(slot, holes[at], transform, holes[at].Transform > 0, scale, origin);

            }

            if (changed)
            {
                Commit();
            }
        }
    }

    // Each visual given where the frame drew the view: true if anything changed.
    private static bool Place(
        Slot slot, in HolePrimitive hole, in TransformPrimitive transform, bool transformed, float scale, float origin)
    {
        bool changed = slot.Hidden;
        slot.Hidden = false;

        // Outside any transform: the window, or the transform's own clip on the screen, in the window's pixels.
        Vector4 screen = transformed
            ? ToPixels(transform.ScreenClip, scale, origin)
            : new Vector4(-1e6f, -1e6f, 1e6f, 1e6f);
        if (screen != slot.ScreenClip)
        {
            slot.ScreenClip = screen;
            var rect = new Edges { Left = screen.X, Top = screen.Y, Right = screen.Z, Bottom = screen.W };
            _ = ((delegate* unmanaged[Stdcall]<nint, Edges*, int>)Table(slot.Screen)[SetClipRectSlot])(
                slot.Screen, &rect);
            changed = true;
        }

        // The transform's space, in logical px, to the window's pixels: its clip and opacity are in that space.
        Matrix3x2 world = transformed
            ? new Matrix3x2(
                transform.Linear.X, transform.Linear.Y, transform.Linear.Z, transform.Linear.W,
                transform.Translation.X, transform.Translation.Y)
            : Matrix3x2.Identity;
        world *= Matrix3x2.CreateScale(scale) * Matrix3x2.CreateTranslation(origin, origin);
        if (world != slot.WorldMatrix)
        {
            slot.WorldMatrix = world;
            SetTransform(slot.World, world);
            changed = true;
        }

        if (hole.Clip != slot.Clip || hole.ClipRadii != slot.ClipRadii)
        {
            slot.Clip = hole.Clip;
            slot.ClipRadii = hole.ClipRadii;
            SetClip(slot.WorldClip, hole.Clip, hole.ClipRadii);
            changed = true;
        }

        if (hole.Opacity != slot.Opacity)
        {
            slot.Opacity = hole.Opacity;
            _ = ((delegate* unmanaged[Stdcall]<nint, float, int>)Table(slot.Effect)[SetOpacitySlot])(
                slot.Effect, Math.Clamp(hole.Opacity, 0, 1));
            changed = true;
        }

        // The page in its pixels to the transform's space; where nothing turns or scales it, on whole pixels.
        float x = hole.Bounds.X, y = hole.Bounds.Y;
        if (!transformed || (transform.Linear == new Vector4(1, 0, 0, 1)))
        {
            Vector2 onScreen = Vector2.Transform(new Vector2(x, y), world);
            x += (MathF.Round(onScreen.X) - onScreen.X) / scale;
            y += (MathF.Round(onScreen.Y) - onScreen.Y) / scale;
        }

        Matrix3x2 page = Matrix3x2.CreateScale(1 / scale) * Matrix3x2.CreateTranslation(x, y);
        if (page != slot.PageMatrix)
        {
            slot.PageMatrix = page;
            SetTransform(slot.Page, page);
            changed = true;
        }

        var pageRect = new Vector4(0, 0, MathF.Round(hole.Bounds.Z * scale), MathF.Round(hole.Bounds.W * scale));
        Vector4 corners = hole.CornerRadii * scale;
        if (pageRect != slot.PageRect || corners != slot.CornerRadii)
        {
            slot.PageRect = pageRect;
            slot.CornerRadii = corners;
            SetClip(slot.PageClip, pageRect, corners);
            changed = true;
        }

        return changed;
    }

    // Shown nowhere: its element isn't drawn this frame.
    private static bool Hide(Slot slot)
    {
        if (slot.Hidden && slot.ScreenClip == default)
        {
            return false;
        }

        slot.Hidden = true;
        slot.ScreenClip = default;
        var nothing = default(Edges);
        _ = ((delegate* unmanaged[Stdcall]<nint, Edges*, int>)Table(slot.Screen)[SetClipRectSlot])(
            slot.Screen, &nothing);
        return true;
    }

    private static Vector4 ToPixels(Vector4 rect, float scale, float origin) => new(
        (rect.X * scale) + origin,
        (rect.Y * scale) + origin,
        ((rect.X + rect.Z) * scale) + origin,
        ((rect.Y + rect.W) * scale) + origin);

    // A rectangle clip at x, y, width, height, its corners rounded by radii (top left, top right, bottom right,
    // bottom left).
    private static void SetClip(nint clip, Vector4 rect, Vector4 radii)
    {
        var set = (delegate* unmanaged[Stdcall]<nint, float, int>*)Table(clip);
        _ = set[SetLeftSlot](clip, rect.X);
        _ = set[SetTopSlot](clip, rect.Y);
        _ = set[SetRightSlot](clip, rect.X + rect.Z);
        _ = set[SetBottomSlot](clip, rect.Y + rect.W);
        ReadOnlySpan<float> corners = [radii.X, radii.Y, radii.W, radii.Z]; // the header's order: tl, tr, bl, br
        for (int corner = 0; corner < 4; corner++)
        {
            _ = set[FirstRadiusSlot + (corner * 4)](clip, corners[corner]);
            _ = set[FirstRadiusSlot + (corner * 4) + 2](clip, corners[corner]);
        }
    }

    private static void SetTransform(nint visual, Matrix3x2 matrix) =>
        _ = ((delegate* unmanaged[Stdcall]<nint, Matrix3x2*, int>)Table(visual)[SetTransformSlot])(visual, &matrix);

    private void Commit() => _ = ((delegate* unmanaged[Stdcall]<nint, int>)Table(_device)[CommitSlot])(_device);

    private nint MakeVisual() => Make(CreateVisualSlot);

    private nint Make(int slot)
    {
        nint made;
        int result = ((delegate* unmanaged[Stdcall]<nint, nint*, int>)Table(_device)[slot])(_device, &made);
        if (result < 0)
        {
            throw new InvalidOperationException($"DirectComposition couldn't make a visual (0x{result:X8}).");
        }

        return made;
    }

    private static void AddVisual(nint parent, nint child, bool above, nint reference) =>
        _ = ((delegate* unmanaged[Stdcall]<nint, nint, int, nint, int>)Table(parent)[AddVisualSlot])(
            parent, child, above ? 1 : 0, reference);

    private static int CallPointer(nint instance, int slot, nint value) =>
        ((delegate* unmanaged[Stdcall]<nint, nint, int>)Table(instance)[slot])(instance, value);

    private static void** Table(nint instance) => *(void***)instance;

    private static void Release(nint instance)
    {
        if (instance != 0)
        {
            _ = ((delegate* unmanaged[Stdcall]<nint, uint>)Table(instance)[2])(instance);
        }
    }

    // D2D_RECT_F.
    [StructLayout(LayoutKind.Sequential)]
    private struct Edges
    {
        public float Left, Top, Right, Bottom;
    }

    // DXGI_SWAP_CHAIN_DESC1.
    [StructLayout(LayoutKind.Sequential)]
    private struct SwapChainDesc
    {
        public uint Width, Height;
        public int Format;
        public int Stereo;
        public uint SampleCount, SampleQuality;
        public uint Usage;
        public uint BufferCount;
        public int Scaling, SwapEffect, AlphaMode;
        public uint Flags;
    }

    [LibraryImport("dcomp.dll")]
    private static partial int DCompositionCreateDevice(nint dxgiDevice, Guid* id, nint* device);
}
