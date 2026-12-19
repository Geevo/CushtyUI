using System.Runtime.InteropServices;
using GpuCs.Imaging;
using GpuCs.Rendering;
using GpuCs.Scene;
using GpuCs.Text;

namespace GpuCs.Graphics.D3D11;

// A window with the system's own visuals between its layers (a web page): its frames drawn into two swapchains the
// system composes, the one under the views and the one over them. All of it made by the first such view, so an app
// that never shows one keeps none of it.
public sealed unsafe partial class D3D11Renderer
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
        bool useSceneTarget = PlanFrame(scene, clear, scale);

        UploadBuffer(_quadBuffer, quads);
        UploadBuffer(_transformBuffer, transforms.Length > 1 ? transforms : default);
        UploadBuffer(_liquidBuffer, scene.LiquidShapes);
        UploadBuffer(_glassBuffer, _plan.Glasses);

        Texture? mainTexture = useSceneTarget ? _sceneTexture : _targetTexture;
        nint mainTarget = mainTexture?.Targets[0] ?? _backBuffer;
        LastLayers = scene.Layers.Length;
        int split = SplitAt(scene);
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
                if (!over)
                {
                    over = true;
                    ClearTarget(_overBuffer, default);
                }

                FramePlan.Pass above = pass;
                above.Start = under.End;
                above.Clear = false;
                DrawPass(above, quads, _overBuffer, clear, scale);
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

        bool presentOver = over || _overShown;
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
