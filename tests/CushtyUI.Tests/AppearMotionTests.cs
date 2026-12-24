using CushtyUI.Compositing;
using CushtyUI.Diagnostics;
using CushtyUI.Hosting;
using CushtyUI.Motion;
using CushtyUI.Platform;
using CushtyUI.Text;
using CushtyUI.Text.FreeType;
using SceneT = CushtyUI.Scene.Scene;

namespace CushtyUI.Tests;

/// <summary>What comes in fades in and what goes fades out.</summary>
public class AppearMotionTests
{
    private sealed class ToggleApp : App<SMsg>
    {
        public bool Shown;
        protected override void Render()
        {
            using (Column().Id(1).Width(300).Pad(16).Gap(8))
            {
                Button("Toggle", new SMsg(Act.Save)).Id(1);
                if (Shown)
                {
                    using (Column().Id(2).Pad(8).Fill(Colors.Accent).Role(Role.Group).Label("Extra"))
                    {
                        Text("More options").Id(1);
                    }
                }

                Text("Below").Id(3);
            }
        }
        protected override void Update(UiContext ui, SMsg message) => Shown = !Shown;
    }

    // Placed by hand on a board that doesn't move, a card with its own Animate went at once.
    [Test]
    public async Task WhatAnimatesInAParentThatSnapsFadesOutToo()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        bool shown = true;
        var red = new ColorF(1, 0, 0, 1);
        var app = new SceneApp(ui =>
        {
            using (ui.Row(id: "board").FillWidth().Height(200).Snap())
            {
                if (shown)
                {
                    ui.Box(id: "card").Absolute(20, 20).Size(100, 100).Fill(red).Animate(SpringSpec.Snappy);
                }
            }
        });
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 300, Height = 200, Fonts = fonts });
        host.Settle();
        int full = RedAt(host);
        shown = false;
        app.Rerender();
        host.Advance(0.05);
        int leaving = RedAt(host);
        host.Settle();
        await Assert.That(leaving).IsGreaterThan(RedAt(host) + 10);
        await Assert.That(leaving).IsLessThan(full);

        static int RedAt(HeadlessHost host) => host.Capture().Pixel(70, 70)[0];
    }

    // A chat at its end, a thought opened above the reply: the reply sprang on to make room while the
    // thought was there whole at once, so it was drawn under the reply's text until the room was made, and when shut
    // it faded where it was as the reply slid up over it.
    private sealed class ChatApp : App<Msg>
    {
        public static readonly ColorF Thought = new(0.9f, 0.1f, 0.1f, 1);
        public static readonly ColorF Reply = new(0.1f, 0.1f, 0.9f, 1);
        public bool Open;
        public bool Stick;

        public void Rerender() => Invalidate();

        protected override void Render()
        {
            using (Column(id: "chat").Height(300).ScrollY().StickToEnd(Stick).Gap(8))
            {
                Box().Height(200).Fill(Colors.Well);
                using (Column(id: "part").Gap(8))
                {
                    // The thought is last in its part: what moves for it is the reply, after the part.
                    Text("Thought").Height(20);
                    if (Open)
                    {
                        Box(id: "thinking").Height(120).Fill(Thought);
                    }
                }

                Box(id: "reply").Height(200).Fill(Reply);
            }
        }

        protected override void Update(UiContext ui, Msg message)
        {
        }
    }

    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task WhatAppearsGrowsIntoTheRoomMadeForItAndIsNeverUnderWhatFollows(bool stick)
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new ChatApp { Stick = stick };
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 300, Height = 320, Fonts = fonts });
        host.Settle();
        app.ScrollTo("chat", float.MaxValue);
        host.Settle();
        int thoughtFrames = 0;
        foreach (bool open in new[] { true, false })
        {
            app.Open = open;
            app.Rerender();
            for (int frame = 0; frame < 12; frame++)
            {
                host.Advance(1.0 / 60);
                (int thoughtEnd, int replyTop, bool mixed) = Column(host.Capture());
                await Assert.That(mixed).IsFalse().Because($"the thought shows over the reply, frame {frame}");
                await Assert.That(thoughtEnd).IsLessThanOrEqualTo(replyTop)
                    .Because($"the thought runs on under the reply, frame {frame}");
                thoughtFrames += thoughtEnd > 0 ? 1 : 0;
            }

            host.Settle();
        }

        // It was seen coming and going, not cut out.
        await Assert.That(thoughtFrames).IsGreaterThan(8);
    }

    // Down the middle: the last row with any of the thought's red in it, the reply's first row, and whether any row
    // has the two mixed (one drawn faded over the other).
    private static (int ThoughtEnd, int ReplyTop, bool Mixed) Column(RgbaImage image)
    {
        int thoughtEnd = 0;
        int replyTop = image.Height;
        bool mixed = false;
        for (int y = 0; y < image.Height; y++)
        {
            Span<byte> pixel = image.Pixel(150, y);
            bool reply = pixel[2] > 150;
            bool thought = pixel[0] > 40 && pixel[1] < 60;
            if (reply)
            {
                replyTop = Math.Min(replyTop, y);
                mixed |= thought;
            }
            else if (thought)
            {
                thoughtEnd = y + 1;
            }
        }

        return (thoughtEnd, replyTop, mixed);
    }

    private static float Opacity(HeadlessHost host, string name, Role role)
    {
        host.Compositor.TryGetOnScreen(host.Find(name, role).VisualId, host.Now, out _, out float opacity);
        return opacity;
    }

    [Test]
    public async Task WhatComesInFadesInAndWhatGoesFadesOut()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        foreach (bool off in new[] { false, true })
        {
            var app = new ToggleApp();
            if (off)
            {
                app.Motion = MotionMode.Off;
            }

            using var host = new HeadlessHost(app, new HeadlessOptions { Width = 400, Height = 300, Fonts = fonts });
            host.Settle();
            host.Click("Toggle", Role.Button);
            host.Advance(1 / 60.0);
            float group = Opacity(host, "Extra", Role.Group), text = Opacity(host, "More options", Role.Text);
            if (off)
            {
                await Assert.That(group).IsEqualTo(1f);
                await Assert.That(text).IsEqualTo(1f);
            }
            else
            {
                // It and what it holds come in together, part way there one frame in.
                await Assert.That(group).IsGreaterThan(0f).And.IsLessThan(0.9f);
                await Assert.That(text).IsEqualTo(group).Within(0.001f);
            }

            host.Settle();
            await Assert.That(Opacity(host, "More options", Role.Text)).IsEqualTo(1f);

            host.Click("Toggle", Role.Button);
            host.Advance(1 / 60.0);
            await Assert.That(host.Compositor.RetiringVisualCount).IsEqualTo(off ? 0 : 2); // the group and its text
            host.Settle();
            await Assert.That(host.Compositor.RetiringVisualCount).IsEqualTo(0);
        }
    }
}
