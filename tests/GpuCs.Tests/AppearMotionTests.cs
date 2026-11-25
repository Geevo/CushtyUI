using GpuCs.Compositing;
using GpuCs.Desktop;
using GpuCs.Motion;
using GpuCs.Platform;
using GpuCs.Text;
using GpuCs.Text.FreeType;
using GpuCs.UI;
using SceneT = GpuCs.Scene.Scene;

namespace GpuCs.Tests;

/// <summary>What comes in fades in and what goes fades out.</summary>
public class AppearMotionTests
{
    private sealed class ToggleApp : UiApp<SMsg>
    {
        public bool Shown;
        protected override void Render(Ui<SMsg> ui)
        {
            using (ui.Column().Key(1).Width(300).Padding(16).Gap(8).Begin())
            {
                ui.Button(new SMsg(Act.Save), "Toggle").Key(1);
                if (Shown)
                {
                    using (ui.Column().Key(2).Padding(8).Fill(ui.Theme.Accent).Role(Role.Group).Label("Extra").Begin())
                    {
                        ui.Text("More options").Key(1);
                    }
                }

                ui.Text("Below").Key(3);
            }
        }
        protected override void Update(UiContext ui, SMsg message) => Shown = !Shown;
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
