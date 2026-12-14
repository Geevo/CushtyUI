# GpuCs.Compositing

Written by `dotnet run --project eng/ApiDocs` from the libraries' doc comments: change a comment, not this.

- [ChromeColor](GpuCs.Compositing.ChromeColor.md), enum: Colours the compositor draws itself, set from the window's theme.
- [CommandKind](GpuCs.Compositing.CommandKind.md), enum
- [CommandQueue](GpuCs.Compositing.CommandQueue.md), sealed class: Bounded single-producer / single-consumer ring of `CompositorCommand`s plus a wake-up signal for the consumer.
- [Compositor](GpuCs.Compositing.Compositor.md), sealed class: Presentation-side state: the presented value of every visual property and the springs moving them.
- [CompositorCommand](GpuCs.Compositing.CompositorCommand.md), struct: One compact, blittable message from the application side to the presentation side.
- [ICompositorSink](GpuCs.Compositing.ICompositorSink.md), interface: Destination for compositor commands (the app→render queue, or a compositor directly in tests).
- [LoopKind](GpuCs.Compositing.LoopKind.md), enum
- [PresentationSnapshot](GpuCs.Compositing.PresentationSnapshot.md), sealed class: Double-buffered copy of what was last presented (ids, bounds, opacity), written by the render thread and read by the application thread for hit testing.
- [PresentationSnapshot.Entry](GpuCs.Compositing.PresentationSnapshot.Entry.md), readonly struct: A presented visual.
- [PresentationSnapshot.ScrollEntry](GpuCs.Compositing.PresentationSnapshot.ScrollEntry.md), readonly struct: Presented scroll offset of a scroll container (logical px).
- [PresentationSnapshot.TransformEntry](GpuCs.Compositing.PresentationSnapshot.TransformEntry.md), readonly struct: A presented transform: window to the visuals' own space and back, and the window clip outside it.
- [ScrollFollowMode](GpuCs.Compositing.ScrollFollowMode.md), enum: Looping motions the compositor runs by itself (a spinner turning, an indeterminate progress bar sliding, typing dots bouncing in turn).
- [ScrollToMode](GpuCs.Compositing.ScrollToMode.md), enum
- [Scrollbars](GpuCs.Compositing.Scrollbars.md), static class: Overlay scrollbar geometry, shared by the compositor (which draws the thumb every frame from the presented scroll offset) and the element tree (which hit-tests and drags it on the app thread).
- [VisualProperty](GpuCs.Compositing.VisualProperty.md), enum: Animatable property groups of a visual.
