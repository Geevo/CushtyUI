namespace CushtyUI;

/// <summary>The native API available for this draw of a GPU surface.</summary>
public enum GpuSurfaceApi
{
    /// <summary>Direct3D 11 on Windows.</summary>
    D3D11,
    /// <summary>Direct3D 12 on the Windows renderer's adapter, sharing its result with Direct3D 11.</summary>
    D3D12,
    /// <summary>Vulkan on the renderer's graphics queue.</summary>
    Vulkan,
    /// <summary>Metal on the window's device.</summary>
    Metal,
    /// <summary>OpenGL ES 3 through EGL on Linux.</summary>
    Gles,
}

/// <summary>
/// Draws one visible GPU surface. CushtyUI creates, calls and disposes a separate instance on each renderer's
/// thread. It can replace the instance on resize, culling, capture or device loss. Keep device resources here,
/// and pass immutable app state through the element. Do not call the UI from these methods.
/// </summary>
public interface IGpuSurface : IDisposable
{
    /// <summary>
    /// On a D3D11 window, try a D3D12 target on the same adapter. Check the actual API in each frame.
    /// When sharing is unavailable the target remains D3D11. Other renderers keep their own API.
    /// </summary>
    bool PreferD3D12 => false;

    /// <summary>
    /// Draw a complete picture into the cleared target. Use premultiplied, sRGB-encoded colour, row zero at
    /// the top. Finish any passes you start. CushtyUI submits and presents. Do not release its handles or close
    /// the command buffer or list. A capture may replay a frame on another device.
    /// </summary>
    void Draw(in GpuSurfaceFrame frame);
}

/// <summary>
/// A borrowed single-sample colour target and recording context valid only during <see cref="IGpuSurface.Draw"/>.
/// The device stays valid for releasing the instance's resources in <see cref="IDisposable.Dispose"/>.
/// Access only the property named by <see cref="Api"/>. Other accessors throw <see cref="InvalidOperationException"/>.
/// </summary>
public readonly ref struct GpuSurfaceFrame
{
    internal GpuSurfaceFrame(
        GpuSurfaceApi api, in Scene.SurfaceDraw draw, int slot, nint device, nint commands,
        ulong texture, ulong target, nint physical = 0, uint family = 0)
    {
        Api = api;
        State = draw.Content.State;
        Time = draw.Time;
        Scale = draw.Scale;
        PixelWidth = draw.Width;
        PixelHeight = draw.Height;
        FrameSlot = slot;
        _device = device;
        _commands = commands;
        _texture = texture;
        _target = target;
        _physical = physical;
        _family = family;
    }

    private readonly nint _device, _commands, _physical;
    private readonly ulong _texture, _target;
    private readonly uint _family;

    /// <summary>Which native handles this callback may use.</summary>
    public GpuSurfaceApi Api { get; }
    /// <summary>The immutable state passed to the element in the committed render.</summary>
    public object? State { get; }
    /// <summary>Time in seconds on the app's clock, including during a recording.</summary>
    public double Time { get; }
    /// <summary>The window's device pixels per logical pixel. Use the actual pixel extent for the viewport.</summary>
    public float Scale { get; }
    /// <summary>Width of the complete texture, even when the element is partly clipped.</summary>
    public int PixelWidth { get; }
    /// <summary>Height of the complete texture in pixels.</summary>
    public int PixelHeight { get; }
    /// <summary>
    /// On D3D12, Metal and Vulkan, a slot (0 or 1) whose earlier GPU work has finished. Keep one set of
    /// mutable upload resources per slot. On the immediate APIs this is always zero.
    /// </summary>
    public int FrameSlot { get; }

    /// <summary>The D3D11 device, immediate context, RGBA8 texture and render-target view.</summary>
    public (nint Device, nint Context, nint Texture, nint RenderTarget) D3D11 => Api == GpuSurfaceApi.D3D11
        ? (_device, _commands, (nint)_texture, (nint)_target) : throw WrongApi();

    /// <summary>
    /// The D3D12 device, open direct graphics list, RGBA8 resource and CPU RTV descriptor address.
    /// Leave the resource in D3D12_RESOURCE_STATE_RENDER_TARGET.
    /// </summary>
    public (nint Device, nint CommandList, nint Resource, nuint RenderTarget) D3D12 => Api == GpuSurfaceApi.D3D12
        ? (_device, _commands, (nint)_texture, (nuint)_target) : throw WrongApi();

    /// <summary>
    /// The Vulkan device and recording primary buffer, outside a render pass. Use the supplied colour image
    /// and view with the indicated VkFormat. Enter and leave in COLOR_ATTACHMENT_OPTIMAL.
    /// </summary>
    public (nint PhysicalDevice, nint Device, uint QueueFamily, nint Commands, ulong Image, ulong View, int Format)
        Vulkan => Api == GpuSurfaceApi.Vulkan
            ? (_physical, _device, _family, _commands, _texture, _target, Format) : throw WrongApi();

    internal int Format { get; init; }

    /// <summary>
    /// The MTLDevice, MTLCommandBuffer and RGBA8Unorm MTLTexture. End your encoders before returning.
    /// </summary>
    public (nint Device, nint CommandBuffer, nint Texture) Metal => Api == GpuSurfaceApi.Metal
        ? (_device, _commands, (nint)_texture) : throw WrongApi();

    /// <summary>
    /// The current EGL context, RGBA8 texture and draw framebuffer. Texture row zero is the top of the UI.
    /// Leave the context current and undo any changes to shared objects or framebuffer attachments.
    /// </summary>
    public (nint Context, uint Texture, uint Framebuffer) Gles => Api == GpuSurfaceApi.Gles
        ? (_device, (uint)_texture, (uint)_target) : throw WrongApi();

    private InvalidOperationException WrongApi() => new($"This surface is drawing with {Api}.");
}
