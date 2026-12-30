using CushtyUI.Rendering;
using CushtyUI.Scene;

namespace CushtyUI.Graphics.Metal;

// A window with the system's own views between its layers (a web page): what the frame draws after the first view
// goes into a second CAMetalLayer over the views, so a dialog's scrim, a popup's shadow or glass show over the page as
// over anything else. Set up by the first such view, so an app that never shows one keeps one layer and none of this.
internal sealed unsafe partial class MetalRenderer
{
    // Its own class, with no static constructor to run first, so the frame asks for it at the cost of a load.
    private static class LayerHook
    {
        public static LayerDrawing? Drawing;
    }
    private WindowLayers? _windowLayers; // the window's layers, while it's drawn into them
    private nint _overLayer, _overDrawable, _overTexture;
    private uint _overWidth, _overHeight;
    private bool _overShown; // something was drawn over the views last frame

    /// <summary>
    /// From now on a renderer whose window has layers (<see cref="WindowLayers.Of"/>) draws into them, the first frame
    /// it has something drawn in by the system.
    /// </summary>
    internal static void DrawIntoLayers() => LayerHook.Drawing ??= new Layered();

    private abstract class LayerDrawing
    {
        /// <summary>The first quad drawn over the views this frame, or <see cref="int.MaxValue"/> for none.</summary>
        public abstract int Split(MetalRenderer renderer, Scene.Scene scene);

        /// <summary>
        /// The layer over the views, its next drawable taken and cleared to nothing: what to draw into.
        /// </summary>
        public abstract nint Over(MetalRenderer renderer);

        /// <summary>The layer over the views presented with the frame, cleared if it showed something before.</summary>
        public abstract void Present(MetalRenderer renderer);
    }

    private sealed class Layered : LayerDrawing
    {
        public override int Split(MetalRenderer renderer, Scene.Scene scene)
        {
            if (renderer.IsOffscreen || !InLayers(renderer, scene) || scene.HoleCount == 0)
            {
                return int.MaxValue;
            }

            return SplitAt(scene);
        }

        // Whether the frame goes into the window's layers: from the first frame with a view in them till the window
        // has none.
        private static bool InLayers(MetalRenderer renderer, Scene.Scene scene)
        {
            if (renderer._windowLayers is { IsOpen: false })
            {
                renderer.LeaveLayers(); // its last view went, and the layer over the views with it
            }

            if (renderer._windowLayers == null)
            {
                WindowLayers? layers = scene.HoleCount > 0 ? WindowLayers.Of(renderer._native.Window) : null;
                if (layers == null || !layers.Attach(
                    0, renderer._gpu!.Device, renderer._width, renderer._height, (int)renderer._format, 0,
                    out _, out nint over))
                {
                    return false;
                }

                renderer._windowLayers = layers;
                renderer._overLayer = over;
                renderer._overWidth = renderer._overHeight = 0;
                renderer._overShown = true; // cleared at the first frame
            }

            if (renderer._overWidth != renderer._width || renderer._overHeight != renderer._height)
            {
                Configure(renderer);
            }

            return true;
        }

        // The layer over the views draws as the window's own does, at its size.
        private static void Configure(MetalRenderer renderer)
        {
            nint layer = renderer._overLayer;
            ObjC.Call(layer, Sel.SetDevice, renderer._gpu!.Device);
            ObjC.Call(layer, Sel.SetPixelFormat, renderer._format);
            ObjC.Call(layer, Sel.SetOpaque, 0);
            ObjC.Call(layer, Sel.SetDisplaySync, renderer._pacing == PresentPacing.Immediate ? 0 : 1);
            ObjC.Call(layer, Sel.SetDrawableSize, width: renderer._width, height: renderer._height);
            renderer._overWidth = renderer._width;
            renderer._overHeight = renderer._height;
        }

        public override nint Over(MetalRenderer renderer)
        {
            if (renderer._overTexture != 0)
            {
                return renderer._overTexture;
            }

            nint pool = ObjC.PoolPush();
            renderer._overDrawable = ObjC.Retain(ObjC.Send(renderer._overLayer, Sel.NextDrawable));
            nint texture = renderer._overDrawable != 0 ? ObjC.Send(renderer._overDrawable, Sel.DrawableTexture) : 0;
            ObjC.PoolPop(pool);
            if (texture != 0)
            {
                nint encoder = renderer.BeginPass(texture, 0, clear: true, default);
                ObjC.Call(encoder, Sel.EndEncoding);
            }

            renderer._overTexture = texture;
            return texture;
        }

        public override void Present(MetalRenderer renderer)
        {
            bool drawn = renderer._overTexture != 0;
            if (!drawn && renderer._overShown && renderer._overLayer != 0)
            {
                Over(renderer); // nothing over the views now: the layer is cleared once
            }

            renderer._overShown = drawn;
            if (renderer._overDrawable != 0)
            {
                ObjC.Call(renderer.Commands, Sel.PresentDrawable, renderer._overDrawable);
                ObjC.Release(ref renderer._overDrawable);
            }

            renderer._overTexture = 0;
        }
    }

    // Lets go of the layer over the views; the next frame with a view attaches again.
    private void LeaveLayers()
    {
        _windowLayers?.Detach();
        _windowLayers = null;
        ObjC.Release(ref _overDrawable);
        _overLayer = _overTexture = 0;
        _overShown = false;
    }

    // The passes of a frame split at the first view: what comes after it drawn into the layer over the views.
    private void DrawPasses(
        Scene.Scene scene, ReadOnlySpan<QuadPrimitive> quads, nint mainTarget, int split, ColorF clear, float scale)
    {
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
                nint over = LayerHook.Drawing!.Over(this);
                FramePlan.Pass above = pass;
                above.Start = under.End;
                above.Clear = false;
                if (over != 0)
                {
                    DrawOver(above, quads, scene.Holes!.Of(scene), split, over, clear, scale);
                }
            }

            if (pass.Backdrop >= 0 && !_plan.SegmentAt(pass.Backdrop).Reused)
            {
                EncodeBackdrop(mainTarget, pass.Backdrop); // glass over the page blurs what's under the page
            }
        }
    }

    // What's over the views: one layer is over all of them, so a view after the first is drawn under it, and what the
    // layer has from before that view is cleared out of it where the view is (the page covers that) before what comes
    // after is drawn over it.
    private void DrawOver(
        FramePlan.Pass above, ReadOnlySpan<QuadPrimitive> quads, ReadOnlySpan<HolePrimitive> holes, int split,
        nint over, ColorF clear, float scale)
    {
        foreach (HolePrimitive hole in holes)
        {
            if (hole.Quad <= split || hole.Quad <= above.Start || hole.Quad > above.End)
            {
                continue;
            }

            FramePlan.Pass before = above;
            before.End = hole.Quad;
            DrawPass(before, quads, over, clear, scale);
            Erase(hole, over, scale);
            above.Start = hole.Quad;
        }

        DrawPass(above, quads, over, clear, scale);
    }

    // A view's shape cleared out of the layer over the views.
    private void Erase(in HolePrimitive hole, nint over, float scale)
    {
        var shape = new QuadPrimitive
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
        nint encoder = BeginPass(over, 0, clear: false, default);
        SetViewport(encoder, _width, _height);
        SetScissor(encoder, 0, 0, (int)_width, (int)_height);
        var one = new FramePlan.Pass { Start = 0, End = 1, Area = -1, Backdrop = -1 };
        DrawQuads(encoder, one, default, scale, &shape);
        ObjC.Call(encoder, Sel.EndEncoding);
    }

    // The first quad drawn over the first view: after the whole of a group it's in, which is drawn as one.
    private static int SplitAt(Scene.Scene scene)
    {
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
