# Scene

Written by `dotnet run --project eng/ApiDocs` from the libraries' doc comments: change a comment, not this.

In [GpuCs.Scene](GpuCs.Scene.md). Sealed class: The flat, ordered list of primitives produced for one frame. Storage is reused across frames, so after warm-up building a scene does not allocate.

- `Scene()`
- `int Capacity { get; }`: Current storage, in quads. It only grows, by doubling, when a frame needs more than ever before.
- `Vector4 CurrentClipRadii { get; set; }`: Stamped on every quad `AddQuad` returns: the rounding of its clip's corners.
- `int CurrentTransform { get; set; }`: Stamped on every quad `AddQuad` returns (an index into `Scene.Transforms`).
- `ReadOnlySpan<GlassPrimitive> Glasses { get; }`: Looks of glass quads, by `QuadPrimitive.Glass`.
- `int Growths { get; private set; }`: Times the storage grew (each one allocates once; see `Scene.Capacity`).
- `ReadOnlySpan<LayerSpan> Layers { get; }`: Groups drawn into a texture of their own and then at their opacity, in the order they ended.
- `ReadOnlySpan<LiquidShape> LiquidShapes { get; }`: Shapes of liquid quads, from `QuadPrimitive.LiquidStart`.
- `static int MaxLayerDepth = 4`: Layers nested deeper than this are drawn as before, each part at the group's opacity.
- `static int MaxLayers = 64`: Most layers in one frame; further groups are drawn as before.
- `int QuadCount { get; private set; }`
- `ReadOnlySpan<QuadPrimitive> Quads { get; }`
- `ReadOnlySpan<TransformPrimitive> Transforms { get; }`: Transforms quads refer to by index; index 0 is the identity (no transform).
- `int AddGlass(in GlassPrimitive glass)`: Adds a glass look and returns its index.
- `int AddLiquid(in LiquidShape shape)`: Adds a liquid shape and returns its index.
- `ref QuadPrimitive AddQuad()`
- `int AddTransform(in TransformPrimitive transform)`: Adds a transform and returns its index.
- `int BeginLayer()`: Starts a group that `EndLayer` fades as one, as CSS's opacity does: what is added until then is drawn at its own opacity relative to the group's. Returns the token to end it with.
- `void Clear()`
- `bool EndLayer(int start, float opacity)`: Ends the group `BeginLayer` started and fades it to `opacity`. Where its parts overlap, they are drawn into a layer of their own and the layer is drawn once at `opacity` (a `QuadPrimitive.KindLayer` quad), so nothing in it shows through what it covers. Where they don't, or the group holds glass (which reads what is drawn under it), or layers run too deep or too many, each part is drawn at `opacity` times its own, which is the same picture where nothing overlaps. Returns whether it made a layer.
- `RectF ScreenBox(in QuadPrimitive quad, float pad)`: Where a quad draws, in window coordinates (logical px): its bounds and what its kind draws past them, and `pad` round that, cut to its clip.
