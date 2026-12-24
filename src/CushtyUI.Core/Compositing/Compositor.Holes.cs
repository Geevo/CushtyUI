using System.Numerics;
using CushtyUI.Scene;

namespace CushtyUI.Compositing;

// Visuals the system draws in (a web page): where each is, for the renderer to put the system's drawing between what
// the scene draws under and over it. Made by the first such view, so an app that never shows one keeps none of it.
internal sealed partial class Compositor
{
    private static HoleDrawing? s_holes;
    private HashSet<int>? _holeIds; // the visuals the system draws in, made by the first
    private Dictionary<int, int>? _ghostHoles; // such a visual fading out: its ghost id, and the id it had

    /// <summary>Visuals marked <see cref="CommandKind.SetHole"/> are drawn as holes from now on.</summary>
    public static void DrawHoles() => s_holes ??= new Holes();

    private abstract class HoleDrawing
    {
        public abstract void Set(Compositor compositor, in CompositorCommand command);

        /// <summary>The hole of visual <paramref name="index"/>, if it's one, as the scene is built.</summary>
        public abstract void Emit(Compositor compositor, Scene.Scene scene, int index);

        /// <summary>The first <paramref name="count"/> visuals the last retire renamed fade out as ghosts.</summary>
        public abstract void Retired(Compositor compositor, int count);
    }

    private sealed class Holes : HoleDrawing
    {
        public override void Set(Compositor compositor, in CompositorCommand command)
        {
            HashSet<int> ids = compositor._holeIds ??= [];
            bool changed = command.Value.X != 0 ? ids.Add(command.VisualId) : ids.Remove(command.VisualId);
            if (changed || command.Value.Y != 0) // a new frame of the system's drawing in it
            {
                compositor.NeedsRedraw = true;
            }
        }

        // A hole fading out with its element (a page left) stays one, under the id the system's drawing knows it by:
        // the page fades with what's round it rather than going at once. Those swept since are let go here.
        public override void Retired(Compositor compositor, int count)
        {
            if (compositor._holeIds is not { } holes)
            {
                return;
            }

            if (compositor._ghostHoles is { Count: > 0 } ghosts)
            {
                foreach (int ghost in ghosts.Keys)
                {
                    if (!compositor._indexById.ContainsKey(ghost))
                    {
                        ghosts.Remove(ghost);
                    }
                }
            }

            for (int i = 0; i < count; i++)
            {
                if (holes.Contains(compositor._retireOld[i]))
                {
                    (compositor._ghostHoles ??= [])[compositor._retireNew[i]] = compositor._retireOld[i];
                }
            }
        }

        // Over the element's own box, under what it holds and what comes after.
        public override void Emit(Compositor compositor, Scene.Scene scene, int index)
        {
            ref Visual visual = ref compositor._visuals[index];
            int id = visual.Id;
            if (!compositor._holeIds!.Contains(id)
                && (compositor._ghostHoles is not { } ghosts || !ghosts.TryGetValue(id, out id)))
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
                Id = id,
                Transform = frame.World,
                Bounds = new Vector4(frame.Rect.X, frame.Rect.Y, width, height),
                CornerRadii = new Vector4(corner),
                Clip = ToVector(frame.Clip),
                ClipRadii = compositor._corners[frame.ClipCorners],
                Opacity = frame.Opacity,
            });
        }
    }
}
