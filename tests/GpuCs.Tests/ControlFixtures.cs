using System.Numerics;
using GpuCs.Compositing;
using GpuCs.Desktop;
using GpuCs.Motion;
using GpuCs.Platform;
using GpuCs.Scene;
using GpuCs.UI;
using SceneT = GpuCs.Scene.Scene;

namespace GpuCs.Tests;

/// <summary>
/// Pages and a host driven by hand, shared by the popup, slider, toggle, tooltip, hover and menu tests.
/// </summary>
internal static class ControlFixtures
{
    internal static int Child(ElementTree<Msg> tree, params int[] keys)
    {
        int id = ElementTree<Msg>.RootVisualId;
        foreach (int key in keys)
        {
            id = tree.FindChild(id, key);
        }

        return id;
    }

    // Root padding 10. A 100 px scroll container holds a 50 px spacer, the anchor (120 x 30) with an
    // open popup (an 80 px item inside 4 px padding), then 300 px of content.
    internal static void DescribeMenu(Ui<Msg> ui, bool open = true)
    {
        ui.Reset(400, 300);
        ui.Root.Padding(10);
        using (ui.Column().Key(1).Height(100).Scroll().Begin())
        {
            ui.Box().Key(9).Height(50);
            using (ui.Box().Key(2).Width(120).Height(30).Begin())
            {
                if (open)
                {
                    using (ui.Popup().Key(3).OnDismiss(Msg.Remove).Begin())
                    {
                        ui.Box().Key(4).Height(80).OnClick(Msg.Inner);
                    }
                }
            }

            ui.Box().Key(5).Height(300).OnClick(Msg.Toggle);
        }
    }

    // A real UiApp, driven the way DesktopHost drives it.
    internal sealed class ControlsApp : UiApp<Msg>
    {
        public readonly SliderState Volume = new(0, 100, 0, step: 1);
        public readonly int[] Received = new int[4];
        public bool Open;
        public ElementTree<Msg> AppTree => Tree;

        protected override void Render(Ui<Msg> ui)
        {
            ui.Root.Padding(10).Gap(10).AlignItems(Align.Start);
            ui.Slider(Volume, Msg.None).Key(1).Width(216);
            using (ui.Box().Key(2).Width(120).Height(30).OnClick(Msg.Inner).Tooltip("Opens the menu").Begin())
            {
                if (Open)
                {
                    using (ui.Popup().Key(3).OnDismiss(Msg.Remove).Begin())
                    {
                        ui.Box().Key(4).Height(80);
                    }
                }
            }

            ui.Box().Key(5).Width(300).Height(40).OnClick(Msg.Toggle);
        }

        protected override void Update(UiContext ui, Msg message)
        {
            Received[(int)message]++;
            if (message == Msg.Inner)
            {
                Open = true;
            }

            if (message == Msg.Remove)
            {
                Open = false;
            }
        }
    }

    internal sealed class Host
    {
        public readonly CommandQueue Queue = new();
        public readonly PresentationSnapshot Snapshot = new();
        public readonly ManualAnimationClock Clock = new();
        public readonly Compositor Compositor = new();
        public readonly SceneT Scene = new();
        public readonly UiContext Ui;
        public Host()
        {
            Ui = new UiContext(Queue, Snapshot, Clock) { Shaper = new FakeShaper(), Width = 400, Height = 300 };
            Compositor.Apply(CompositorCommand.Viewport(400, 300, 1, 0));
        }

        public void Frame()
        {
            Queue.Commit();
            while (Queue.TryDequeue(out CompositorCommand command))
            {
                Compositor.Apply(command);
            }

            Compositor.Tick(Clock.Now);
            Compositor.BuildScene(Scene, Clock.Now);
            Compositor.WriteSnapshot(Snapshot, Clock.Now);
            Clock.Advance(1 / 240.0);
        }

        public void Send(UiApp<Msg> app, PlatformEventKind kind, float x, float y, int key = 0)
        {
            app.OnEvent(Ui, new PlatformEvent
            {
                Kind = kind,
                Button = PointerButton.Left,
                X = x,
                Y = y,
                Clicks = 1,
                Key = key,
            });
            app.OnEventsHandled(Ui);
        }
    }

    internal static (Host, ControlsApp) Start()
    {
        var host = new Host();
        var app = new ControlsApp();
        app.OnStart(host.Ui);
        host.Frame();
        return (host, app);
    }

    internal sealed class KeyMenuApp : UiApp<Msg>
    {
        public bool Open;
        public int Picked;
        public ElementTree<Msg> AppTree => Tree;
        protected override void Render(Ui<Msg> ui)
        {
            ui.Root.Padding(20).Gap(8).AlignItems(Align.Start);
            using (ui.Row().Key(2).Width(200).Height(30).OnClick(Msg.Toggle).Begin())
            {
                ui.Text("Font").Grow();
                if (Open)
                {
                    using (ui.Popup().Key(3).OnDismiss(Msg.Remove).Begin())
                    {
                        for (int i = 0; i < 5; i++)
                        {
                            ui.Text("Item").Key(i).Padding(8, 6).OnClick(Msg.Inner);
                        }
                    }
                }
            }

            ui.Text("Reset").Key(5).Padding(14, 7).OnClick(Msg.None);
        }
        protected override void Update(UiContext ui, Msg message)
        {
            switch (message)
            {
                case Msg.Toggle:
                    Open = !Open;
                    break;
                case Msg.Remove:
                    Open = false;
                    break;
                case Msg.Inner:
                    Picked++;
                    Open = false;
                    break;
            }
        }
    }
}
