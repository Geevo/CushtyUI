using CushtyUI.Compositing;

namespace CushtyUI.Scene;

// An ordinary image quad whose pixels come from the renderer. Kept beside the quads in paint order.
internal readonly record struct SurfaceDraw(
    SurfaceContent Content, int Quad, int Width, int Height, float Scale, double Time);
