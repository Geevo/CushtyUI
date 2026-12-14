# TransformPrimitive

Written by `dotnet run --project eng/ApiDocs` from the libraries' doc comments: change a comment, not this.

In [GpuCs.Scene](GpuCs.Scene.md). Struct: A transform quads are drawn through (uploaded to the GPU as is, 48 bytes). It maps the quads' own logical coordinates to the window's: screen = (x·M11 + y·M21 + M31, x·M12 + y·M22 + M32), as `Matrix3x2` does.

- `Vector4 Linear`: M11, M12, M21, M22.
- `Vector4 ScreenClip`: Clip in window coordinates (logical x, y, w, h): the clip outside the outermost transform.
- `static int SizeInBytes = 48`
- `Vector4 Translation`: M31, M32 (translation, logical px); z: window px per local px, for anti-aliasing; w unused.
- `static TransformPrimitive From(in Matrix3x2 matrix, RectF screenClip)`
