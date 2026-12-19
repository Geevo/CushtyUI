using System.Numerics;
using GpuCs.Scene;

namespace GpuCs.Compositing;

// Visuals the system draws in (a web page): where each is, for the renderer to put the system's drawing between what
// the scene draws under and over it. Made by the first such view, so an app that never shows one keeps none of it.
public sealed partial class Compositor
{
    private static HoleDrawing? s_holes;
    private HashSet<int>? _holeIds; // the visuals the system draws in, made by the first

    /// <summary>Visuals marked <see cref="CommandKind.SetHole"/> are drawn as holes from now on.</summary>
    public static void DrawHoles() => s_holes ??= new Holes();

    private abstract class HoleDrawing
    {
        public abstract void Set(Compositor compositor, in CompositorCommand command);

        /// <summary>The hole of visual <paramref name="index"/>, if it's one, as the scene is built.</summary>
        public abstract void Emit(Compositor compositor, Scene.Scene scene, int index);
    }

    private sealed class Holes : HoleDrawing
    {
        public override void Set(Compositor compositor, in CompositorCommand command)
        {
            HashSet<int> ids = compositor._holeIds ??= [];
            bool changed = command.Value.X != 0 ? ids.Add(command.VisualId) : ids.Remove(command.VisualId);
            if (changed)
            {
                compositor.NeedsRedraw = true;
            }
        }

        // Over the element's own box, under what it holds and what comes after.
        public override void Emit(Compositor compositor, Scene.Scene scene, int index)
        {
            ref Visual visual = ref compositor._visuals[index];
            if (!compositor._holeIds!.Contains(visual.Id))
            {
                return;
            }

            ref Frame frame = ref compositor._frame[index];
            float width = MathF.Max(0, frame.Rect.Width);
            float height = MathF.Max(0, frame.Rect.Height);
            double radius = compositor._tracks[visual.TrackSlot][Radius].Value(compositor._sceneTime);
            float corner = Math.Clamp((float)radius, 0, MathF.Min(width, height) / 2);
            SceneHoles holes = scene.Holes ??= new SceneHoles();
            holes.Add(scene, new HolePrimitive
            {
                Id = visual.Id,
                Transform = frame.World,
                Bounds = new Vector4(frame.Rect.X, frame.Rect.Y, width, height),
                CornerRadii = new Vector4(corner),
                Clip = ToVector(frame.Clip),
                ClipRadii = frame.ClipRadii,
                Opacity = frame.Opacity,
            });
        }
    }
}
