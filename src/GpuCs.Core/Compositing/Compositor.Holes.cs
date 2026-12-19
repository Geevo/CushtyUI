using System.Numerics;
using GpuCs.Scene;

namespace GpuCs.Compositing;

// Visuals the system draws in (a web page): where each is, for the renderer to put the system's drawing between what
// the scene draws under and over it. Made by the first such view, so an app that never shows one keeps none of it.
public sealed partial class Compositor
{
    private static HoleDrawing? s_holes;

    /// <summary>Visuals marked <see cref="CommandKind.SetHole"/> are drawn as holes from now on.</summary>
    public static void DrawHoles() => s_holes ??= new Holes();

    private abstract class HoleDrawing
    {
        public abstract void Set(Compositor compositor, in CompositorCommand command);

        public abstract void Emit(
            Compositor compositor, Scene.Scene scene, ref Visual visual, ref Frame frame, float width, float height,
            double time);
    }

    private sealed class Holes : HoleDrawing
    {
        public override void Set(Compositor compositor, in CompositorCommand command)
        {
            bool hole = command.Value.X != 0;
            if (compositor._indexById.TryGetValue(command.VisualId, out int index)
                && compositor._visuals[index].Hole != hole)
            {
                compositor._visuals[index].Hole = hole;
                compositor.NeedsRedraw = true;
            }
        }

        // Over the element's own box, under what it holds and what comes after.
        public override void Emit(
            Compositor compositor, Scene.Scene scene, ref Visual visual, ref Frame frame, float width, float height,
            double time)
        {
            double radius = compositor._tracks[visual.TrackSlot][Radius].Value(time);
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
