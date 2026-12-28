# Drawing into a GPU surface

Use `GpuSurface` for a 3D viewport, a custom shader or a picture drawn by an existing graphics engine.
Give it a size. CushtyUI draws its texture in the element's place, with the usual clipping, rounded corners,
opacity, transforms and input. Later elements can draw over it. The window owns presentation.

```csharp
// In Render(). _camera is an immutable snapshot. Replace it when a command moves the camera.
GpuSurface(static () => new ModelView(), _camera, animate: true, label: "Model preview")
    .FillWidth().Height(320).Radius(12);
```

`ModelView` implements `IGpuSurface`. Its factory, `Draw` and `Dispose` run on the renderer's thread. Keep the
factory stable and give each instance its own GPU resources. Avoid reading the page or calling the UI on this
thread. A command can change the camera, selection or model by passing a new snapshot on the next render.

Leave `animate` at its default of `false` for a still picture. After the first draw, the compositor can keep sampling
the texture until the state reference or the target changes. Mutating the same object won't trigger a redraw.
With `animate: true` the compositor requests frames while the surface is visible. Use `frame.Time` in seconds for
motion, including in headless recordings. This does not call the page's `Render()` each frame.

## Drawing a frame

The callback gets a cleared, single-sample colour attachment. Set your viewport to `PixelWidth` by `PixelHeight`.
The dimensions follow the element and the display scale, limited proportionally to 4096 pixels per side or a
smaller device limit. Partial clipping leaves the full target available. Write premultiplied, sRGB-encoded
colour with texture row zero at the top of the element. Transparent pixels show the element's fill.
Create any depth buffer, multisample target, shaders, pipelines and geometry in the app. Resolve or draw the
final colour into the supplied target before returning.

Inspect `frame.Api` and use the matching property. The properties are named tuples of native handles and throw
for the wrong API. Use your graphics binding's non-owning wrappers or pass the handles to native code.
Never release CushtyUI's objects. Record on the supplied context or command buffer and finish any pass or
encoder you open. Leave submission, presentation and synchronization to the renderer.

| API | Handles and state during the callback |
| --- | --- |
| `D3D11` | Device, immediate context, RGBA8 texture and bound render-target view. The viewport and scissor cover the texture. Set your pipeline state. The renderer clears context state afterwards. |
| `D3D12` | Device, open direct command list, RGBA8 resource and CPU descriptor address for its RTV. Bind the RTV, viewport and scissor. Enter and leave in `D3D12_RESOURCE_STATE_RENDER_TARGET`. Do not close or reset the list. |
| `Vulkan` | Physical device, device, graphics queue family, recording primary command buffer, image, view and numeric `VkFormat`. Begin your own compatible render pass. Enter and leave in `VK_IMAGE_LAYOUT_COLOR_ATTACHMENT_OPTIMAL`. |
| `Metal` | Device, command buffer and RGBA8Unorm texture. Use a colour attachment with a store action of `store`. End encoding before returning. |
| `Gles` | Current EGL context, RGBA8 texture and bound framebuffer on Linux's OpenGL ES 3 path. GL's lower framebuffer row appears at the top of the UI. Use your own VAO and restore any changed attachments, object state and context bindings. |

The control borrows its handles for the duration of `Draw`. Keep only the device information needed to release
app-owned resources in `Dispose`. On D3D12, Metal and Vulkan use `FrameSlot` (0 or 1) to select a set of mutable
upload resources whose previous commands have completed. On the immediate APIs the slot is always zero.
Native work runs in the app's process. Invalid handles or commands can crash it.

The renderer can replace the instance when its target changes size, goes out of view, or loses its device.
A capture such as `PictureOf` can draw the same scene again with a separate instance and device. Make the
picture reproducible from the snapshot and clock. Hosts without a supported native renderer, including the
browser and layout-only tests, keep the element, its fill and semantics without invoking the factory.

## Opting into D3D12

On a Windows D3D11 window, `PreferD3D12` tries D3D12 on the same adapter when the surface first appears.
A shared texture and fence let the D3D11 compositor sample the result on the GPU. Windows and surfaces
that don't ask for D3D12 keep their usual rendering path. No change to `RendererBackend` or startup is needed.
If D3D12, the shared resource or the fence is unavailable the callback receives D3D11. A Vulkan, Metal or
OpenGL ES renderer keeps its own API.

Here is a Windows adapter for an app that already has native drawing routines. The functions under
`ModelRenderer` belong to the app. For a backend the app doesn't handle, returning leaves the fill visible.

```csharp
sealed class ModelView : IGpuSurface
{
    private readonly ModelRenderer _model = new();

    public bool PreferD3D12 => true;

    public void Draw(in GpuSurfaceFrame frame)
    {
        if (frame.Api == GpuSurfaceApi.D3D12)
        {
            var (device, list, _, rtv) = frame.D3D12;
            _model.Record12(device, list, rtv, frame.PixelWidth, frame.PixelHeight,
                frame.FrameSlot, frame.State, frame.Time);
        }
        else if (frame.Api == GpuSurfaceApi.D3D11)
        {
            var (device, context, _, rtv) = frame.D3D11;
            _model.Draw11(device, context, rtv, frame.PixelWidth, frame.PixelHeight,
                frame.State, frame.Time);
        }
    }

    public void Dispose() => _model.Dispose();
}
```

For example, a D3D12 routine can use a full-screen triangle with a vertex shader driven by `SV_VertexID`
and a custom pixel shader. With the app's root signature and pipeline already created, the draw can be as
small as this.

```cpp
// list is the supplied ID3D12GraphicsCommandList*. rtv is the CPU descriptor address.
D3D12_CPU_DESCRIPTOR_HANDLE target{rtv};
D3D12_VIEWPORT viewport{0, 0, float(width), float(height), 0, 1};
D3D12_RECT area{0, 0, width, height};
list->RSSetViewports(1, &viewport);
list->RSSetScissorRects(1, &area);
list->OMSetRenderTargets(1, &target, FALSE, nullptr);
list->SetPipelineState(pipeline);
list->SetGraphicsRootSignature(root);
list->IASetPrimitiveTopology(D3D_PRIMITIVE_TOPOLOGY_TRIANGLELIST);
list->DrawInstanced(3, 1, 0, 0);
```

[GpuSurfaceTests](../tests/CushtyUI.Tests/GpuSurfaceTests.cs) exercises native drawing on every supported
backend, including a Vulkan render pass, a Metal encoder and direct calls through the two Direct3D interfaces.
