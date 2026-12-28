using System.Runtime.Versioning;
using CushtyUI.Compositing;
using CushtyUI.Diagnostics;
using CushtyUI.Graphics.Gles;
using CushtyUI.Graphics.Vulkan;
using CushtyUI.Hosting;
using CushtyUI.Imaging;
using CushtyUI.Motion;
using CushtyUI.Platform;
using CushtyUI.Platform.Win32;
using CushtyUI.Rendering;
using Metal = CushtyUI.Graphics.Metal;

namespace CushtyUI.Tests;

public class GpuSurfaceTests
{
    // One surface can be recreated many times. Keep the observations outside its device resources.
    private sealed class Calls
    {
        public int Opened, Drawn, Disposed;
        public int Width, Height;
        public double Time;
        public object? State;

        public IGpuSurface Open()
        {
            Opened++;
            return new Drawing(this);
        }
    }

    private sealed class Drawing(Calls calls) : IGpuSurface
    {
        private nint _device;
        private ulong _framebuffer, _pass;

        public unsafe void Dispose()
        {
            if (_device != 0)
            {
                Vk.DestroyFramebuffer(_device, _framebuffer, 0);
                Vk.DestroyRenderPass(_device, _pass, 0);
            }

            calls.Disposed++;
        }

        public unsafe void Draw(in GpuSurfaceFrame frame)
        {
            calls.Width = frame.PixelWidth;
            calls.Height = frame.PixelHeight;
            calls.Time = frame.Time;
            calls.State = frame.State;
            calls.Drawn++;
            float red = frame.State is false ? 0 : 1;
            float* colour = stackalloc float[4] { red, 0, 0, 1 };
            if (frame.Api == GpuSurfaceApi.D3D11)
            {
                (_, nint context, _, nint view) = frame.D3D11;
                var clear = (delegate* unmanaged[Stdcall]<nint, nint, float*, void>)(*(void***)context)[50];
                clear(context, view, colour);
            }
            else if (frame.Api == GpuSurfaceApi.Vulkan)
            {
                DrawVulkan(frame, red);
            }
            else if (frame.Api == GpuSurfaceApi.Gles)
            {
                Gl.BindFramebuffer(Gl.Framebuffer, frame.Gles.Framebuffer);
                Gl.ClearColor(red, 0, 0, 1);
                Gl.Clear(Gl.ColorBufferBit);
                Gl.ColorMask(0, 0, 0, 0); // the UI must still draw
            }
            else
            {
                (_, nint commands, nint texture) = frame.Metal;
                nint pass = Metal.ObjC.Send(Metal.ObjC.PassDescriptorClass, Metal.Sel.PassDescriptor);
                nint colours = Metal.ObjC.Send(pass, Metal.Sel.ColorAttachments);
                nint attachment = Metal.ObjC.Send(colours, Metal.Sel.ObjectAtIndex, 0);
                Metal.ObjC.Call(attachment, Metal.Sel.SetTexture, texture);
                Metal.ObjC.Call(attachment, Metal.Sel.SetStoreAction, Metal.Mtl.StoreStore);
                Metal.ObjC.Call(attachment, Metal.Sel.SetLoadAction, Metal.Mtl.LoadClear);
                Metal.ObjC.Call(attachment, Metal.Sel.SetClearColor, new Metal.ClearColor { R = red, A = 1 });
                Metal.ObjC.Call(Metal.ObjC.Send(commands, Metal.Sel.RenderEncoder, pass), Metal.Sel.EndEncoding);
            }
        }

        private unsafe void DrawVulkan(in GpuSurfaceFrame frame, float red)
        {
            (_, nint device, _, nint commands, _, ulong view, int format) = frame.Vulkan;
            var area = new Rect { Width = (uint)frame.PixelWidth, Height = (uint)frame.PixelHeight };
            if (_pass == 0)
            {
                _device = device;
                var attachment = new AttachmentDescription
                {
                    Format = format,
                    Samples = 1,
                    LoadOp = AttachmentDescription.Clear,
                    StencilLoadOp = AttachmentDescription.DontCare,
                    StencilStoreOp = 1,
                    InitialLayout = Vk.LayoutTarget,
                    FinalLayout = Vk.LayoutTarget,
                };
                var reference = new AttachmentReference { Layout = Vk.LayoutTarget };
                var subpass = new SubpassDescription { ColorCount = 1, Colors = &reference };
                var info = new RenderPassInfo { Attachments = &attachment, Subpasses = &subpass };
                ulong pass;
                Vk.Check(Vk.CreateRenderPass(device, &info, 0, &pass), "vkCreateRenderPass");
                _pass = pass;
                var target = new FramebufferInfo
                {
                    RenderPass = pass,
                    Attachments = &view,
                    Width = area.Width,
                    Height = area.Height,
                };
                ulong framebuffer;
                Vk.Check(Vk.CreateFramebuffer(device, &target, 0, &framebuffer), "vkCreateFramebuffer");
                _framebuffer = framebuffer;
            }

            var colour = new ClearColor { R = red, A = 1 };
            var begin = new RenderPassBeginInfo
            {
                RenderPass = _pass,
                Framebuffer = _framebuffer,
                Area = area,
                Clears = &colour,
            };
            Vk.CmdBeginRenderPass(commands, &begin, 0);
            Vk.CmdEndRenderPass(commands);
        }
    }

    [Test]
    [NotInParallel("windows")]
    [SupportedOSPlatform("windows")]
    public async Task AWindowDrawsASurfaceCommittedBeforeItsRendererStarts()
    {
        OwnRendererTests.SkipWithout(RendererBackend.D3D11);
        var bounds = new WindowBounds(null, null, 400, 240);
        using var window = new Win32Window("surface test", bounds, true, WindowFrame.System, false);
        using var queue = new CommandQueue();
        var snapshot = new PresentationSnapshot();
        var clock = new SystemAnimationClock();
        var ui = new UiContext(queue, snapshot, clock);
        var options = new DesktopOptions { Renderer = RendererBackend.D3D11 };
        using var presented = new ManualResetEventSlim();
        var loop = new RenderLoop(queue, snapshot, clock, window.GetNativeSurface(), options, null)
        {
            AfterPresent = presented.Set,
        };

        // Make the app win the race with device creation. There is no second render to send the surface again.
        var calls = new Calls();
        object state = new();
        var app = new SceneApp(page => page.GpuSurface(calls.Open, state, label: "Model").Size(80, 64));
        (int width, int height) = window.PixelSize;
        WindowEvents.Resize(ui, width, height, window.Scale, 0);
        app.OnStart(ui);
        ui.Commit();

        var timeout = TimeSpan.FromSeconds(10);
        loop.Begin(width, height);
        bool drew = presented.Wait(timeout);
        bool stopped = loop.Stop(timeout);
        await Assert.That(loop.Error).IsNull();
        await Assert.That(stopped && drew).IsTrue();
        await Assert.That(calls.Drawn).IsEqualTo(1);
        await Assert.That(calls.State == state).IsTrue();
    }

    [Test]
    [NotInParallel("gles")]
    [Arguments(RendererBackend.D3D11)]
    [Arguments(RendererBackend.Vulkan)]
    [Arguments(RendererBackend.Metal)]
    [Arguments(RendererBackend.Gles)]
    public async Task AStaticSurfaceIsClippedAndCached(RendererBackend backend)
    {
        OwnRendererTests.SkipWithout(backend);
        var calls = new Calls();
        object state = new();
        var swatch = ImageSource.FromPixels(1, 1, [0, 255, 0, 255]);
        var app = new SceneApp(ui =>
        {
            ui.Box().Absolute(0, 0).Size(80, 64).Fill(ColorF.Black);
            ui.GpuSurface(calls.Open, state, label: "Model").Absolute(8, 8).Size(64, 48).Radius(12);
            ui.Image(swatch, label: "Swatch").Absolute(32, 16).Size(8, 8);
        });
        using HeadlessHost host = Open(app, backend);
        host.Settle();
        RgbaImage image = host.Capture();
        await Assert.That((int)image.Pixel(8, 8)[0]).IsEqualTo(0);
        await Assert.That((int)image.Pixel(24, 24)[0]).IsEqualTo(255);
        await Assert.That((int)image.Pixel(24, 24)[1]).IsEqualTo(0);
        await Assert.That((int)image.Pixel(36, 20)[1]).IsEqualTo(255);
        await Assert.That((int)image.Pixel(36, 20)[0]).IsEqualTo(0);
        await Assert.That(calls.State == state).IsTrue();
        int before = calls.Drawn;
        host.Compositor.Invalidate();
        host.Settle();
        await Assert.That(calls.Drawn).IsEqualTo(before);
        state = false;
        app.Rerender();
        host.Settle();
        image = host.Capture();
        await Assert.That(calls.Drawn).IsEqualTo(before + 1);
        await Assert.That((int)image.Pixel(24, 24)[0]).IsEqualTo(0);
        state = true;
        app.Rerender();
        host.SetScale(2);
        host.Settle();
        await Assert.That(calls.Width).IsEqualTo(128);
        await Assert.That(calls.Height).IsEqualTo(96);
        int opened = calls.Opened;
        host.Renderer!.ForceDeviceLoss();
        host.Renderer.RecreateDevice(AdapterUse.Software);
        image = host.Capture();
        await Assert.That(calls.Opened).IsGreaterThan(opened);
        await Assert.That(calls.Disposed).IsEqualTo(opened);
        await Assert.That((int)image.Pixel(48, 48)[0]).IsEqualTo(255);
    }

    [Test]
    [NotInParallel("gles")]
    [Arguments(RendererBackend.D3D11)]
    [Arguments(RendererBackend.Vulkan)]
    [Arguments(RendererBackend.Metal)]
    [Arguments(RendererBackend.Gles)]
    public async Task AdjacentSurfacesHaveIndependentStateAndLifetimes(RendererBackend backend)
    {
        OwnRendererTests.SkipWithout(backend);
        var left = new Calls();
        var right = new Calls();
        bool visible = true;
        var app = new SceneApp(ui =>
        {
            if (visible)
            {
                ui.GpuSurface(left.Open, true, animate: true, label: "Left").Absolute(0, 0).Size(40, 64);
            }

            ui.GpuSurface(right.Open, false, label: "Right").Absolute(40, 0).Size(40, 64);
        });
        using (HeadlessHost host = Open(app, backend))
        {
            host.Advance(0.1);
            RgbaImage image = host.Capture();
            await Assert.That((int)image.Pixel(12, 16)[0]).IsEqualTo(255);
            await Assert.That((int)image.Pixel(64, 16)[0]).IsEqualTo(0);
            await Assert.That(left.Drawn).IsGreaterThan(1);
            await Assert.That(left.Time).IsGreaterThan(0);
            await Assert.That(right.Drawn).IsEqualTo(1);
            visible = false;
            app.Rerender();
            host.Advance(0.2);
            int count = left.Drawn;
            host.Advance(0.2);
            await Assert.That(left.Drawn).IsEqualTo(count);
            await Assert.That(right.Opened).IsEqualTo(1);
        }

        await Assert.That(left.Disposed).IsEqualTo(left.Opened);
        await Assert.That(right.Disposed).IsEqualTo(right.Opened);
    }

    [Test]
    [Arguments(RendererBackend.D3D11)]
    [Arguments(RendererBackend.Vulkan)]
    public async Task ChangedPixelsRefreshGlassEvenWhenTheQuadIsUnchanged(RendererBackend backend)
    {
        OwnRendererTests.SkipWithout(backend);
        var calls = new Calls();
        object snapshot = true;
        var app = new SceneApp(ui =>
        {
            ui.GpuSurface(calls.Open, snapshot, label: "Model").Absolute(0, 0).Size(80, 64);
            ui.Box().Absolute(12, 8).Size(56, 48).Glass();
        });
        using HeadlessHost host = Open(app, backend);
        host.Settle();
        host.Capture();
        await Assert.That(host.LastBackdropBlurs).IsEqualTo(0);
        snapshot = false;
        app.Rerender();
        host.Settle();
        await Assert.That(host.LastBackdropBlurs).IsEqualTo(1);
    }

    [Test]
    [NotInParallel("gles")]
    [Arguments(RendererBackend.D3D11)]
    [Arguments(RendererBackend.Vulkan)]
    [Arguments(RendererBackend.Metal)]
    [Arguments(RendererBackend.Gles)]
    public async Task ASurfaceAndCompressedPicturesEachReadTheirOwnTexture(RendererBackend backend)
    {
        OwnRendererTests.SkipWithout(backend);
        const int Side = 16;
        byte[] file = DdsTests.FileWithBlocks(4, 4, 8, DdsTests.Bc1);
        file[149] = 0x07; // the first colour's high byte: most of green
        using ImageSource green = DdsTests.Ready(ImageSource.FromEncoded(file));
        using var blue = ImageSource.FromPixels(1, 1, [0, 0, 255, 255]);
        var calls = new Calls();
        int[] channels = [1, 0, 1, 2, 0, 2]; // what each place shows: green, the surface's red, or blue
        var app = new SceneApp(ui =>
        {
            for (int place = 0; place < channels.Length; place++)
            {
                Element<Msg> shown = channels[place] switch
                {
                    0 => ui.GpuSurface(calls.Open, true, id: place, label: "Surface"),
                    1 => ui.Image(green, id: place, label: "Compressed"),
                    _ => ui.Image(blue, id: place, label: "Blue"),
                };
                shown.Absolute(place * Side, 0).Size(Side, Side);
            }
        });
        var options = new HeadlessOptions { Width = channels.Length * Side, Height = Side, Renderer = backend };
        using var host = new HeadlessHost(app, options);
        DdsTests.SkipWithoutBlocks(host);
        host.Settle();
        RgbaImage image = host.Capture();
        for (int place = 0; place < channels.Length; place++)
        {
            byte[] pixel = image.Pixel((place * Side) + (Side / 2), Side / 2).ToArray();
            await Assert.That((int)pixel[channels[place]]).IsGreaterThan(200);
            await Assert.That((int)pixel[(channels[place] + 1) % 3]).IsLessThan(40);
            await Assert.That((int)pixel[(channels[place] + 2) % 3]).IsLessThan(40);
        }
    }

    [Test]
    public async Task NoRendererLeavesLayoutAndSemanticsWithoutAFrameLoop()
    {
        var calls = new Calls();
        var app = new SceneApp(ui => ui.GpuSurface(calls.Open, animate: true, label: "Model").Size(80, 64));
        using var host = new HeadlessHost(app, new HeadlessOptions { Render = false });
        host.Advance(0.1);
        await Assert.That(host.Find("Model", Role.Image).Bounds.Width).IsEqualTo(80);
        await Assert.That(host.Compositor.IsLooping).IsFalse();
        await Assert.That(calls.Opened).IsEqualTo(0);
    }

    private static HeadlessHost Open(SceneApp app, RendererBackend renderer) =>
        new(app, new HeadlessOptions { Width = 80, Height = 64, Renderer = renderer });
}
