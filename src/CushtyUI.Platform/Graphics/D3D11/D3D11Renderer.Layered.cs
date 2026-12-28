using System.Runtime.InteropServices;
using CushtyUI.Imaging;
using CushtyUI.Rendering;
using CushtyUI.Scene;
using CushtyUI.Text;

namespace CushtyUI.Graphics.D3D11;

// A window with the system's own visuals between its layers (a web page): its frames drawn into two swapchains the
// system composes, the one under the views and the one over them. All of it made by the first such view, so an app
// that never shows one keeps none of it.
internal sealed unsafe partial class D3D11Renderer
{
    // Its own class, with no static constructor to run first, so the frame asks for it at the cost of a load.
    private static class LayerHook
    {
        public static LayerDrawing? Drawing;
    }
    private WindowLayers? _windowLayers; // the window's layers, while it's drawn into them
    private nint _overChain, _overBuffer;
    private uint _overWidth, _overHeight;
    private bool _overShown; // something was drawn over the views last frame
    private OverLayer? _overDrawn; // what the layer over the views shows, to leave it be while that's unchanged
    private StructuredBuffer _eraseBuffer; // the views after the first, cleared out of the layer over them
    private uint _eraseCapacity;
    private nint _eraseBlend;

    /// <summary>
    /// From now on a renderer whose window has layers (<see cref="WindowLayers.Of"/>) draws into them, the first frame
    /// it has something drawn in by the system.
    /// </summary>
    internal static void DrawIntoLayers() => LayerHook.Drawing ??= new Layered();

    private abstract class LayerDrawing
    {
        /// <summary>Draws and presents the frame into the window's layers: false to draw it as ever.</summary>
        public abstract bool EndFrame(
            D3D11Renderer renderer, Scene.Scene scene, in ColorF clear, float scale, GlyphCache? glyphs,
            ImageCache? images, Action? beforePresent);

        /// <summary>The device is going: the layers with it.</summary>
        public abstract void Released(D3D11Renderer renderer);
    }

    private sealed class Layered : LayerDrawing
    {
        public override bool EndFrame(
            D3D11Renderer renderer, Scene.Scene scene, in ColorF clear, float scale, GlyphCache? glyphs,
            ImageCache? images, Action? beforePresent)
        {
            if (!renderer._inFrame || renderer.IsOffscreen || !InLayers(renderer, scene))
            {
                return false;
            }

            renderer._inFrame = false;
            renderer.DrawLayered(scene, clear, scale, glyphs, images, beforePresent);
            return true;
        }

        // Whether the frame goes into the window's layers: it does from the first frame with a view in them till the
        // window has none.
        private static bool InLayers(D3D11Renderer renderer, Scene.Scene scene)
        {
            if (renderer._windowLayers is { IsOpen: false })
            {
                Leave(renderer);
            }

            if (renderer._windowLayers == null)
            {
                bool holes = scene.HoleCount > 0;
                WindowLayers? layers = holes ? WindowLayers.Of(renderer._native.Window) : null;
                if (layers == null || !Enter(renderer, layers))
                {
                    return false;
                }
            }

            if (renderer._overWidth != renderer._width || renderer._overHeight != renderer._height)
            {
                ResizeOver(renderer); // the window's buffers were resized: the layer over the views too
            }

            return true;
        }

        // The window's own swapchain goes, and the two the system composes come in its place.
        private static bool Enter(D3D11Renderer renderer, WindowLayers layers)
        {
            if (renderer._width == 0 || renderer._height == 0)
            {
                return false;
            }

            renderer.ClearState();
            renderer.ReleaseSwapChain();
            renderer.Flush(); // the window takes the layers once its swapchain is gone
            Gpu gpu = renderer._gpu!;
            layers.SeeThrough = renderer._native.SeeThrough;
            if (!layers.Attach(
                gpu.Factory, gpu.Device, renderer._width, renderer._height, renderer._format, WaitableSwapChain,
                out nint under, out nint over))
            {
                renderer.ConfigureTarget(); // the window's own swapchain again
                return false;
            }

            renderer._windowLayers = layers;
            renderer._tears = false;
            renderer._swapChainFlags = WaitableSwapChain;
            TakeUnder(renderer, under);
            renderer._backBuffer = TargetOf(renderer, renderer._swapChain);
            renderer._overChain = over;
            renderer._overBuffer = TargetOf(renderer, over);
            renderer._overWidth = renderer._width;
            renderer._overHeight = renderer._height;
            renderer._overShown = true; // cleared at the first frame
            QueueOver(gpu.Device);
            return true;
        }

        // The layer under the views is the swapchain presented to, its frames paced by its waitable object, as the
        // window's own is.
        private static void TakeUnder(D3D11Renderer renderer, nint made)
        {
            Guid id = Native.SwapChain2Id;
            Native.Check(Marshal.QueryInterface(made, in id, out renderer._swapChain), "IDXGISwapChain2");
            Native.Release(ref made);
            nint chain = renderer._swapChain;
            Native.Check(
                ((delegate* unmanaged[Stdcall]<nint, uint, int>)Native.Table(chain)[31])(chain, FramesInFlight),
                "SetMaximumFrameLatency");
            renderer._frameReady = ((delegate* unmanaged[Stdcall]<nint, nint>)Native.Table(chain)[33])(chain);
            renderer._frameTaken = false;
        }

        // The layer over the views isn't waitable: its presents count against the device's frames queued, 3 by
        // default, and with one present a frame for each layer its own waited a refresh at most frames it changed in
        // (Web page Nudge: 47 of them in 3 s). The layer under the views keeps the pace, as before.
        private static void QueueOver(nint device)
        {
            const uint Queued = 8;
            Guid id = new(0x77db970f, 0x6276, 0x48ba, 0xba, 0x28, 0x07, 0x01, 0x43, 0xb4, 0x39, 0x2c); // IDXGIDevice1
            if (Marshal.QueryInterface(device, in id, out nint dxgi) < 0)
            {
                return;
            }

            const int SetMaximumFrameLatency = 12;
            _ = ((delegate* unmanaged[Stdcall]<nint, uint, int>)Native.Table(dxgi)[SetMaximumFrameLatency])(
                dxgi, Queued);
            Native.Release(ref dxgi);
        }

        // A view to draw into a swapchain's buffer.
        private static nint TargetOf(D3D11Renderer renderer, nint swapChain)
        {
            nint texture;
            Guid id = Native.Texture2DId;
            Native.Check(
                ((delegate* unmanaged[Stdcall]<nint, uint, Guid*, nint*, int>)Native.Table(swapChain)[9])(
                    swapChain, 0, &id, &texture),
                "GetBuffer");
            nint target = renderer.CreateTargetView(texture, null);
            Native.Release(ref texture);
            return target;
        }

        private static void ResizeOver(D3D11Renderer renderer)
        {
            renderer.ClearState();
            Native.Release(ref renderer._overBuffer);
            renderer.Flush();
            nint chain = renderer._overChain;
            int result = ((delegate* unmanaged[Stdcall]<nint, uint, uint, uint, int, uint, int>)
                Native.Table(chain)[13])(chain, 0, renderer._width, renderer._height, 0, 0);
            if (result < 0)
            {
                renderer._lossReason = $"ResizeBuffers failed: 0x{result:X8}";
                return;
            }

            renderer._overBuffer = TargetOf(renderer, chain);
            renderer._overWidth = renderer._width;
            renderer._overHeight = renderer._height;
            renderer._overDrawn?.Forget();
        }

        // The views went: the window has its own swapchain again.
        private static void Leave(D3D11Renderer renderer)
        {
            renderer.ClearState();
            DropLayers(renderer);
            renderer.Flush();
            renderer.ConfigureTarget(); // the window's own swapchain again
        }

        private static void DropLayers(D3D11Renderer renderer)
        {
            Native.Release(ref renderer._overBuffer);
            Native.Release(ref renderer._overChain);
            Native.Release(ref renderer._eraseBlend);
            renderer._eraseBuffer.Release();
            renderer._eraseCapacity = 0;
            renderer._overDrawn?.Forget(); // a new layer over the views starts empty
            renderer.ReleaseSwapChain();
            renderer._windowLayers?.Detach();
            renderer._windowLayers = null;
        }

        public override void Released(D3D11Renderer renderer)
        {
            if (renderer._windowLayers != null)
            {
                DropLayers(renderer);
            }
        }
    }

    // As EndFrame draws a frame, but what comes after the first view drawn in by the system goes into the layer over
    // it, cleared to nothing first: popups, pinned bars, a dialog's scrim and their shadows show over the page.
    private void DrawLayered(
        Scene.Scene scene, ColorF clear, float scale, GlyphCache? glyphs, ImageCache? images, Action? beforePresent)
    {
        ReadOnlySpan<QuadPrimitive> quads = scene.Quads;
        ReadOnlySpan<TransformPrimitive> transforms = scene.Transforms;
        EnsureQuadCapacity(quads.Length);
        EnsureTransformCapacity(transforms.Length);
        EnsureLiquidCapacity(scene.LiquidShapes.Length);
        SyncAtlases(glyphs, images);
        _hasBlockImages = BlockTextures.Prepare(scene) > 0;
        bool useSceneTarget = PlanFrame(scene, clear, scale);

        UploadBuffer(_quadBuffer, quads);
        UploadBuffer(_transformBuffer, transforms.Length > 1 ? transforms : default);
        UploadBuffer(_liquidBuffer, scene.LiquidShapes);
        UploadBuffer(_glassBuffer, _plan.Glasses);

        Texture? mainTexture = useSceneTarget ? _sceneTexture : _targetTexture;
        nint mainTarget = mainTexture?.Targets[0] ?? _backBuffer;
        LastLayers = scene.Layers.Length;
        int split = SplitAt(scene);
        _overDrawn ??= new OverLayer();
        ReadOnlySpan<QuadPrimitive> overQuads = split < quads.Length ? quads[split..] : default;
        ReadOnlySpan<HolePrimitive> holes = scene.Holes!.Of(scene);
        int erases = UploadErases(holes, split);
        bool keep = erases == 0 && _overDrawn.Same(overQuads, transforms, scale, Versions());
        bool over = false;
        for (int index = 0; index < _plan.PassCount; index++)
        {
            ref readonly FramePlan.Pass pass = ref _plan.PassAt(index);
            if (pass.Target != 0 || pass.End <= split)
            {
                DrawPass(pass, quads, mainTarget, clear, scale);
            }
            else
            {
                FramePlan.Pass under = pass;
                under.End = Math.Max(pass.Start, split);
                DrawPass(under, quads, mainTarget, clear, scale);
                if (keep)
                {
                    over = true; // shown as it was
                    continue;
                }

                if (!over)
                {
                    over = true;
                    ClearTarget(_overBuffer, default);
                }

                FramePlan.Pass above = pass;
                above.Start = under.End;
                above.Clear = false;
                DrawOver(above, quads, holes, split, clear, scale);
            }

            if (pass.Backdrop >= 0 && !_plan.SegmentAt(pass.Backdrop).Reused)
            {
                EncodeBackdrop(mainTexture!, pass.Backdrop); // glass over the page blurs what's under the page
            }
        }

        if (useSceneTarget)
        {
            CopySceneToWindow();
        }

        bool presentOver = !keep && (over || _overShown);
        if (!over && _overShown)
        {
            ClearTarget(_overBuffer, default);
        }

        _overShown = over;
        _windowLayers!.Show(scene.Holes!.Of(scene), transforms, scale, Origin);
        beforePresent?.Invoke();
        Present();
        if (presentOver)
        {
            uint interval = _pacing == PresentPacing.Fifo ? 1u : 0u;
            _ = ((delegate* unmanaged[Stdcall]<nint, uint, uint, int>)Native.Table(_overChain)[8])(
                _overChain, interval, 0);
        }
    }

    private (int Gray, int Color, int Image) Versions() => (_atlasVersion, _colorAtlasVersion, _imageAtlasVersion);

    // One layer is over all the views: a view after the first is drawn under it, so what the layer has from before that
    // view is cleared out of it where the view is (the page covers that) before what comes after is drawn over it.
    // Each such view's shape, ready to clear with; how many.
    private int UploadErases(ReadOnlySpan<HolePrimitive> holes, int split)
    {
        int count = 0;
        foreach (HolePrimitive hole in holes)
        {
            count += hole.Quad > split ? 1 : 0;
        }

        if (count == 0)
        {
            return 0;
        }

        if (_eraseCapacity < count)
        {
            _eraseBuffer.Release();
            _eraseCapacity = (uint)Math.Max(4, count);
            _eraseBuffer = CreateStructuredBuffer(_eraseCapacity, QuadPrimitive.SizeInBytes);
        }

        if (_eraseBlend == 0)
        {
            const int Zero = 1, OneMinusSourceAlpha = 6, Add = 1;
            var blend = new Native.BlendDesc
            {
                Enable = 1,
                Source = Zero,
                Destination = OneMinusSourceAlpha,
                Op = Add,
                SourceAlpha = Zero,
                DestinationAlpha = OneMinusSourceAlpha,
                AlphaOp = Add,
                WriteMask = 0xF,
            };
            nint device = _gpu!.Device;
            nint made;
            Native.Check(
                ((delegate* unmanaged[Stdcall]<nint, Native.BlendDesc*, nint*, int>)Native.Table(device)[20])(
                    device, &blend, &made),
                "CreateBlendState");
            _eraseBlend = made;
        }

        Span<QuadPrimitive> shapes = stackalloc QuadPrimitive[count];
        int at = 0;
        foreach (HolePrimitive hole in holes)
        {
            if (hole.Quad > split)
            {
                shapes[at++] = new QuadPrimitive
                {
                    Bounds = hole.Bounds,
                    CornerRadii = hole.CornerRadii,
                    Clip = hole.Clip,
                    ClipRadii = hole.ClipRadii,
                    Transform = hole.Transform,
                    Background = new System.Numerics.Vector4(0, 0, 0, 1),
                    Opacity = 1,
                    Kind = QuadPrimitive.KindRect,
                };
            }
        }

        UploadBuffer<QuadPrimitive>(_eraseBuffer, shapes);
        return count;
    }

    // What's over the views, the views after the first cleared out of it as they come.
    private void DrawOver(
        FramePlan.Pass above, ReadOnlySpan<QuadPrimitive> quads, ReadOnlySpan<HolePrimitive> holes, int split,
        ColorF clear, float scale)
    {
        int erase = 0;
        foreach (HolePrimitive hole in holes)
        {
            if (hole.Quad <= split)
            {
                continue;
            }

            int shape = erase++;
            if (hole.Quad <= above.Start || hole.Quad > above.End)
            {
                continue;
            }

            FramePlan.Pass before = above;
            before.End = hole.Quad;
            DrawPass(before, quads, _overBuffer, clear, scale);
            Erase(shape, scale);
            above.Start = hole.Quad;
        }

        DrawPass(above, quads, _overBuffer, clear, scale);
    }

    // Shape `index` of the views cleared out of the layer drawn into: its colour and alpha times one less its coverage.
    // Its quad is drawn as any other (none drawn first: only bound), with the blend that clears.
    private void Erase(int index, float scale)
    {
        FramePlan.Pass bind = new() { Target = 0, Start = index, End = index, Area = -1, Backdrop = -1 };
        StructuredBuffer quads = _quadBuffer;
        _quadBuffer = _eraseBuffer;
        DrawQuads(bind, scale);
        _quadBuffer = quads;
        nint context = Context;
        ((delegate* unmanaged[Stdcall]<nint, nint, float*, uint, void>)Native.Table(context)[35])(
            context, _eraseBlend, null, 0xFFFFFFFF);
        Draw(4, 1);
        SetProgram(_quadVertex, _quadPixel, blend: true, Native.TriangleStrip);
    }

    // What was drawn over the views: a frame whose quads after the split, transforms, scale and atlases are the same
    // leaves the layer as it is, neither drawn nor presented again. A page moving under still bars and buttons
    // costs one present a frame rather than two, the second of which waits for the system's composition.
    internal sealed class OverLayer
    {
        private QuadPrimitive[] _quads = [];
        private TransformPrimitive[] _transforms = [];
        private int _quadCount = -1, _transformCount;
        private float _scale;
        private (int, int, int) _versions;

        public void Forget() => _quadCount = -1;

        /// <summary>
        /// Whether the quads drawn over the views, in their transforms, at this scale and with these atlases, are
        /// what the layer shows: false keeps them as what it will show once drawn.
        /// </summary>
        public bool Same(
            ReadOnlySpan<QuadPrimitive> quads, ReadOnlySpan<TransformPrimitive> transforms, float scale,
            (int, int, int) versions)
        {
            bool same = quads.Length > 0 && quads.Length == _quadCount && scale == _scale
                && versions == _versions
                && MemoryMarshal.AsBytes(quads).SequenceEqual(MemoryMarshal.AsBytes(_quads.AsSpan(0, _quadCount)))
                && SameTransforms(quads, transforms);
            if (same)
            {
                return true;
            }

            Keep(ref _quads, quads);
            Keep(ref _transforms, transforms);
            _quadCount = quads.Length;
            _transformCount = transforms.Length;
            _scale = scale;
            _versions = versions;
            return false;
        }

        // The transforms the quads over the views are drawn in, as they were: the page's own may move under them.
        private bool SameTransforms(ReadOnlySpan<QuadPrimitive> quads, ReadOnlySpan<TransformPrimitive> transforms)
        {
            foreach (ref readonly QuadPrimitive quad in quads)
            {
                int at = (int)quad.Transform;
                if (quad.LiquidCount > 0 || quad.Glass > 0)
                {
                    return false; // shapes of their own, or glass blurring what changes under it
                }

                if (at > 0 && (at >= transforms.Length || at >= _transformCount
                    || !MemoryMarshal.AsBytes(transforms.Slice(at, 1))
                        .SequenceEqual(MemoryMarshal.AsBytes(_transforms.AsSpan(at, 1)))))
                {
                    return false;
                }
            }

            return true;
        }

        private static void Keep<T>(ref T[] kept, ReadOnlySpan<T> now)
        {
            if (kept.Length < now.Length)
            {
                kept = new T[Math.Max(now.Length, kept.Length * 2)];
            }

            now.CopyTo(kept);
        }
    }

    // The first quad drawn over the first view: after the whole of a group it's in, which is drawn as one.
    private static int SplitAt(Scene.Scene scene)
    {
        if (scene.HoleCount == 0)
        {
            return int.MaxValue;
        }

        int split = scene.Holes!.Of(scene)[0].Quad;
        bool moved = true;
        while (moved)
        {
            moved = false;
            foreach (LayerSpan layer in scene.Layers)
            {
                if (layer.Start < split && split <= layer.End)
                {
                    split = layer.End + 1;
                    moved = true;
                }
            }
        }

        return split;
    }
}
