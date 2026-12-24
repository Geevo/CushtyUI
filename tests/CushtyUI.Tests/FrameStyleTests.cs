using System.Numerics;
using CushtyUI.Compositing;
using CushtyUI.Platform;
using CushtyUI.Scene;
using SceneT = CushtyUI.Scene.Scene;

namespace CushtyUI.Tests;

// A window drawing its own frame looks and is taken as the desktop's own windows: KWin's Breeze decoration under
// Plasma, libadwaita's frame elsewhere. Each number is from their source and was compared with a real window of each
// in a nested KWin.
public class FrameStyleTests
{
    private static readonly ColorF Bg = new(239 / 255f, 240 / 255f, 241 / 255f),
        Text = new(35 / 255f, 38 / 255f, 41 / 255f);

    // An 800 x 600 window in a surface with a margin of the style's, a red box in its corner.
    private static Compositor Framed(FrameStyle style, out SceneT scene)
    {
        var compositor = new Compositor { FrameStyle = style };
        scene = new SceneT();
        int margin = style.Margin;
        compositor.Apply(CompositorCommand.Viewport(800 + 2 * margin, 600 + 2 * margin, 1, 0, inset: margin));
        compositor.Apply(CompositorCommand.Background(Bg, 0));
        compositor.Apply(CompositorCommand.Chrome(ChromeColor.WindowText, Text, 0));
        compositor.Apply(CompositorCommand.Create(1, 0));
        compositor.Apply(CompositorCommand.Set(1, VisualProperty.Bounds, new Vector4(0, 0, 100, 100), 0));
        compositor.Apply(CompositorCommand.Set(1, VisualProperty.Fill, new Vector4(1, 0, 0, 1), 0));
        compositor.Tick(0);
        compositor.BuildScene(scene, 0);
        return compositor;
    }

    // The frame's quads with each shadow's and outline's strips joined back into one, their clips into the
    // surface they share: a shadow is cut into four strips round the window so the GPU never fills what the window
    // covers. Throws if a strip covers the window's middle.
    private static QuadPrimitive[] Pieces(SceneT scene, Vector2 middle)
    {
        var pieces = new List<QuadPrimitive>();
        foreach (QuadPrimitive quad in scene.Quads)
        {
            if (pieces.Count > 0 && SamePiece(pieces[^1], quad))
            {
                QuadPrimitive joined = pieces[^1];
                float left = MathF.Min(joined.Clip.X, quad.Clip.X);
                float top = MathF.Min(joined.Clip.Y, quad.Clip.Y);
                float right = MathF.Max(joined.Clip.X + joined.Clip.Z, quad.Clip.X + quad.Clip.Z);
                float bottom = MathF.Max(joined.Clip.Y + joined.Clip.W, quad.Clip.Y + quad.Clip.W);
                joined.Clip = new Vector4(left, top, right - left, bottom - top);
                pieces[^1] = joined;
            }
            else
            {
                pieces.Add(quad);
            }

            bool covers = middle.X >= quad.Clip.X && middle.X < quad.Clip.X + quad.Clip.Z
                && middle.Y >= quad.Clip.Y && middle.Y < quad.Clip.Y + quad.Clip.W;
            if (quad.Kind == QuadPrimitive.KindShadow && covers)
            {
                throw new InvalidOperationException("a shadow strip covers the window's middle");
            }
        }

        return [.. pieces];
    }

    // Strips of one shadow or outline: the same quad in all but its clip.
    private static bool SamePiece(QuadPrimitive piece, QuadPrimitive quad) =>
        piece.Kind == quad.Kind && piece.Bounds == quad.Bounds && piece.Background == quad.Background
        && piece.CornerRadii == quad.CornerRadii && piece.BorderWidth == quad.BorderWidth
        && piece.BorderColor == quad.BorderColor && piece.Clip != quad.Clip;

    private static readonly Vector2 Middle = new(400, 300);

    private static string TempConfig(string breezerc, string kdeglobals)
    {
        string dir = Path.Combine(Path.GetTempPath(), "cushtyui-frame-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "breezerc"), breezerc);
        File.WriteAllText(Path.Combine(dir, "kdeglobals"), kdeglobals);
        return dir;
    }

    [Test]
    public async Task BreezeDrawsKWinsShadowOutlineAndCornersRoundTheWindow()
    {
        FrameStyle breeze = FrameStyle.Breeze([]); // no breezerc: Breeze's defaults
        // The surface reaches as far as Breeze's Large shadow texture past the window, 77 px below it, and the outline.
        await Assert.That(breeze.Margin).IsEqualTo(78);
        Compositor compositor = Framed(breeze, out SceneT scene);
        await Assert.That(compositor.ClearColor.A).IsEqualTo(0f);
        QuadPrimitive[] quads = Pieces(scene, Middle);
        await Assert.That(quads.Length).IsEqualTo(5); // two shadows, the outline, the background, the box
        // Large: radius 48 at 0.8 and 24 at 0.2 (standard deviations of half), offset 12 and 12 - 6 down, cast by the
        // window inset by 3 with 5.5 px corners, cut out under the window.
        await Assert.That(quads[0].Kind).IsEqualTo(QuadPrimitive.KindShadow);
        await Assert.That((quads[0].BorderWidth, quads[0].Background.W, quads[0].Bounds))
            .IsEqualTo((24f, 0.8f, new Vector4(3, 15, 794, 594)));
        await Assert.That((quads[1].BorderWidth, quads[1].Background.W, quads[1].Bounds))
            .IsEqualTo((12f, 0.2f, new Vector4(3, 9, 794, 594)));
        await Assert.That(quads[0].CornerRadii).IsEqualTo(new Vector4(5.5f));
        await Assert.That(quads[0].Clip).IsEqualTo(new Vector4(-78, -78, 956, 756));
        // The outline: 1 px outside, the background mixed 0.2 towards the text, (198, 200, 201) on Breeze Light as KWin
        // drew it.
        await Assert.That(quads[2].Bounds).IsEqualTo(new Vector4(-1, -1, 802, 602));
        await Assert.That(quads[2].CornerRadii).IsEqualTo(new Vector4(6));
        await Assert.That(MathF.Round(quads[2].Background.X * 255)).IsEqualTo(198f);
        await Assert.That(MathF.Round(quads[2].Background.Y * 255)).IsEqualTo(200f);
        // The window's background and what the app draws, both rounded to Breeze's 5 px.
        await Assert.That((quads[3].Bounds, quads[3].CornerRadii))
            .IsEqualTo((new Vector4(0, 0, 800, 600), new Vector4(5)));
        await Assert.That(quads[4].Clip).IsEqualTo(new Vector4(0, 0, 800, 600));
        await Assert.That(quads[4].ClipRadii).IsEqualTo(new Vector4(5));

        // At 1.25 the radius is whole device pixels (6 / 1.25) and the outline one device pixel.
        compositor.Apply(CompositorCommand.Viewport((int)(800 * 1.25f) + 2 * 98, (int)(600 * 1.25f) + 2 * 98, 1.25f, 0,
            inset: 98));
        compositor.Tick(0);
        compositor.BuildScene(scene, 0);
        quads = Pieces(scene, Middle);
        await Assert.That(quads[3].CornerRadii.X).IsEqualTo(4.8f);
        await Assert.That(quads[2].Bounds.X).IsEqualTo(-0.8f);

        // Without a margin (maximized, tiled, X11, Windows) none of it: the clear is the background, corners square.
        compositor.Apply(CompositorCommand.Viewport(800, 600, 1, 0));
        compositor.Tick(0);
        compositor.BuildScene(scene, 0);
        await Assert.That(compositor.ClearColor.A).IsEqualTo(1f);
        await Assert.That(scene.QuadCount).IsEqualTo(1);
        await Assert.That(scene.Quads[0].ClipRadii).IsEqualTo(Vector4.Zero);
    }

    [Test]
    public async Task BreezesShadowHalvesWhenTheWindowLosesFocusOverItsAnimation()
    {
        Compositor compositor = Framed(FrameStyle.Breeze([]), out SceneT scene);
        compositor.Apply(CompositorCommand.WindowActive(false, 0));
        await Assert.That(compositor.Tick(0.05)).IsTrue();
        // Halfway, run backwards with InCubic as Breeze does: 0.5 + 0.5 x 0.5^3 of the strength.
        compositor.BuildScene(scene, 0.05);
        await Assert.That(Pieces(scene, Middle)[0].Background.W).IsEqualTo(0.8f * 0.5625f).Within(1e-5f);
        compositor.Tick(0.1);
        compositor.BuildScene(scene, 0.1);
        await Assert.That(Pieces(scene, Middle)[0].Background.W).IsEqualTo(0.4f).Within(1e-6f);
        await Assert.That(Pieces(scene, Middle)[1].Background.W).IsEqualTo(0.1f).Within(1e-6f);
        await Assert.That(compositor.Tick(0.11)).IsFalse(); // settled: no more frames
        // Back: OutCubic, a quarter of the way in 1 - 0.75^3 of it.
        compositor.Apply(CompositorCommand.WindowActive(true, 0.2));
        compositor.Tick(0.225);
        compositor.BuildScene(scene, 0.225);
        float back = 0.8f * (0.5f + 0.5f * (1 - 0.421875f));
        await Assert.That(Pieces(scene, Middle)[0].Background.W).IsEqualTo(back).Within(1e-5f);
    }

    [Test]
    public async Task BreezeFollowsTheUsersBreezercAndKdeglobals()
    {
        string dir = TempConfig(
            "[Common]\nShadowSize=ShadowSmall\nShadowStrength=128\nShadowColor=10,20,30\n"
            + "RoundedCorners=false\nOutlineEnabled=true\n",
            "[General]\nframeContrast=0.9\n[KDE]\nAnimationDurationFactor=0.5\nframeContrast=0.4\n");
        try
        {
            FrameStyle style = FrameStyle.Breeze([dir]);
            // Small: radius 16 at 1 and 8 at 0.4, offset 4 and 4 - 2, each at 128/255 strength.
            await Assert.That(style.Active[0]).IsEqualTo(new FrameShadow(0, 4, 8, -3, 128 / 255f));
            await Assert.That(style.Active[1].Y).IsEqualTo(2f);
            await Assert.That(style.Active[1].Alpha).IsEqualTo(0.4f * 128 / 255f).Within(1e-6f);
            await Assert.That(style.ShadowColor).IsEqualTo(new ColorF(10 / 255f, 20 / 255f, 30 / 255f, 1));
            // the title bar's corners stay round
            await Assert.That((style.TopCorner, style.BottomCorner)).IsEqualTo((5f, 0f));
            await Assert.That(style.OutlineContrast).IsEqualTo(0.4f); // [KDE]'s, not [General]'s
            await Assert.That(style.FadeSeconds).IsEqualTo(0.05);
            // Small's texture reaches 20 px past the window's sides and 24 below, and the outline
            await Assert.That(style.Margin).IsEqualTo(25);

            File.WriteAllText(Path.Combine(dir, "breezerc"), "[Common]\nShadowSize=ShadowNone\nOutlineEnabled=false\n");
            FrameStyle none = FrameStyle.Breeze([dir]);
            await Assert.That(none.Active.Length).IsEqualTo(0);
            await Assert.That(none.Margin).IsEqualTo(11); // still room to take the edge from outside, and the outline
            Compositor compositor = Framed(none, out SceneT scene);
            await Assert.That(scene.QuadCount).IsEqualTo(2); // the background and the box: no shadow, no outline
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Test]
    public async Task AdwaitaDrawsLibadwaitasShadowAndItsOutlineOverTheContent()
    {
        Compositor compositor = Framed(FrameStyle.Adwaita, out SceneT scene);
        QuadPrimitive[] quads = Pieces(scene, Middle);
        await Assert.That(quads.Length).IsEqualTo(6); // three shadows, the background, the box, the outline over it
        // 0 0 14px 5px at 15%, 0 0 5px 2px at 10%, 0 0 0 1px at 5%: a CSS blur twice the deviation, spread grown
        // corners, the last a solid ring.
        await Assert.That((quads[0].BorderWidth, quads[0].Background.W, quads[0].Bounds, quads[0].CornerRadii))
            .IsEqualTo((7f, 0.15f, new Vector4(-5, -5, 810, 610), new Vector4(20)));
        await Assert.That((quads[1].BorderWidth, quads[1].Background.W, quads[1].Bounds))
            .IsEqualTo((2.5f, 0.1f, new Vector4(-2, -2, 804, 604)));
        await Assert.That((quads[2].BorderWidth, quads[2].Background.W, quads[2].Bounds))
            .IsEqualTo((0f, 0.05f, new Vector4(-1, -1, 802, 602)));
        await Assert.That((quads[3].Bounds, quads[3].CornerRadii))
            .IsEqualTo((new Vector4(0, 0, 800, 600), new Vector4(15)));
        await Assert.That(quads[4].ClipRadii).IsEqualTo(new Vector4(15));
        // outline: 1px solid rgb(255 255 255 / 7%), offset -1px: inside the edge, over what the app drew.
        await Assert.That((quads[5].BorderWidth, quads[5].BorderColor, quads[5].Background.W))
            .IsEqualTo((1f, new Vector4(1, 1, 1, 0.07f), 0f));

        // :backdrop over 200 ms ease-out: the wide shadow goes and the middle one widens to 0 0 10px 5px at 8%.
        compositor.Apply(CompositorCommand.WindowActive(false, 0));
        compositor.Tick(0.2);
        compositor.BuildScene(scene, 0.2);
        quads = Pieces(scene, Middle);
        await Assert.That(quads.Length).IsEqualTo(5); // the wide shadow is transparent and skipped
        await Assert.That((quads[0].BorderWidth, quads[0].Background.W, quads[0].Bounds.X)).IsEqualTo((5f, 0.08f, -5f));
        await Assert.That(compositor.Tick(0.21)).IsFalse();
    }

    [Test]
    public async Task EdgesAreTakenFromOutsideTheWindowAsFarAsTheDesktopsFramesReach()
    {
        // Measured on a Breeze window in KWin 6.8: 10 px out resizes and 11 doesn't, nothing inside; a corner from
        // 19 px along the top (21 is the edge) and 23 down a side from the top (24 is the edge).
        FrameStyle breeze = FrameStyle.Breeze([]);
        await Assert.That(breeze.EdgeAt(-10, 300, 600, 400)).IsEqualTo(FrameEdge.Left);
        await Assert.That(breeze.EdgeAt(-10.5f, 300, 600, 400)).IsEqualTo(FrameEdge.None);
        await Assert.That(breeze.EdgeAt(2, 300, 600, 400)).IsEqualTo(FrameEdge.None);
        // in the corner's curve: the window's
        await Assert.That(breeze.EdgeAt(0.5f, 0.5f, 600, 400)).IsEqualTo(FrameEdge.None);
        await Assert.That(breeze.EdgeAt(19, -3, 600, 400)).IsEqualTo(FrameEdge.TopLeft);
        await Assert.That(breeze.EdgeAt(21, -3, 600, 400)).IsEqualTo(FrameEdge.Top);
        await Assert.That(breeze.EdgeAt(-3, 23, 600, 400)).IsEqualTo(FrameEdge.TopLeft);
        await Assert.That(breeze.EdgeAt(-3, 24, 600, 400)).IsEqualTo(FrameEdge.Left);
        await Assert.That(breeze.EdgeAt(603, 381, 600, 400)).IsEqualTo(FrameEdge.BottomRight);
        await Assert.That(breeze.EdgeAt(603, 379, 600, 400)).IsEqualTo(FrameEdge.Right);
        await Assert.That(breeze.EdgeAt(603, 380, 600, 400)).IsEqualTo(FrameEdge.BottomRight); // 20 up counts
        await Assert.That(breeze.EdgeAt(580, 402, 600, 400)).IsEqualTo(FrameEdge.BottomRight);

        // GTK 4: 12 px out, a corner from 24 along each edge, and the curve cut from a 15 px corner is the corner's.
        FrameStyle adw = FrameStyle.Adwaita;
        await Assert.That(adw.EdgeAt(-12, 300, 600, 400)).IsEqualTo(FrameEdge.Left);
        await Assert.That(adw.EdgeAt(-12.5f, 300, 600, 400)).IsEqualTo(FrameEdge.None);
        await Assert.That(adw.EdgeAt(23, -3, 600, 400)).IsEqualTo(FrameEdge.TopLeft);
        await Assert.That(adw.EdgeAt(25, -3, 600, 400)).IsEqualTo(FrameEdge.Top);
        await Assert.That(adw.EdgeAt(2, 2, 600, 400)).IsEqualTo(FrameEdge.TopLeft);
        await Assert.That(adw.EdgeAt(598, 398, 600, 400)).IsEqualTo(FrameEdge.BottomRight);
        await Assert.That(adw.EdgeAt(8, 8, 600, 400)).IsEqualTo(FrameEdge.None); // inside the curve
        // Measured on an Adw.Window: from the bottom and right a corner starts strictly past 24 (y > bottom - 24).
        await Assert.That(adw.EdgeAt(602, 376, 600, 400)).IsEqualTo(FrameEdge.Right);
        await Assert.That(adw.EdgeAt(602, 377, 600, 400)).IsEqualTo(FrameEdge.BottomRight);
        await Assert.That(adw.EdgeAt(576, 402, 600, 400)).IsEqualTo(FrameEdge.Bottom);
        await Assert.That(adw.EdgeAt(-3, 23, 600, 400)).IsEqualTo(FrameEdge.TopLeft);
        await Assert.That(adw.EdgeAt(-3, 24, 600, 400)).IsEqualTo(FrameEdge.Left);
    }

    [Test]
    public async Task TheDesktopPicksTheStyle()
    {
        await Assert.That(FrameStyle.Detect(null, "KDE").Name).IsEqualTo("breeze");
        await Assert.That(FrameStyle.Detect(null, "ubuntu:GNOME").Name).IsEqualTo("adwaita");
        await Assert.That(FrameStyle.Detect(null, null).Name).IsEqualTo("adwaita");
        await Assert.That(FrameStyle.Detect("adwaita", "KDE").Name).IsEqualTo("adwaita");
        await Assert.That(FrameStyle.Detect("breeze", "GNOME").Name).IsEqualTo("breeze");
    }

    [Test]
    public async Task ButtonLayoutsAreReadAsKWinAndGtkWriteThem()
    {
        var (start, end) = FrameStyle.ParseGtkLayout("icon:minimize,maximize,close");
        await Assert.That(start.Length).IsEqualTo(0);
        await Assert.That(string.Join(",", end)).IsEqualTo("Minimize,Maximize,Close");
        (start, end) = FrameStyle.ParseGtkLayout("close,minimize:appmenu");
        await Assert.That(string.Join(",", start)).IsEqualTo("Close,Minimize");
        await Assert.That(end.Length).IsEqualTo(0);
        // KWin's defaults: menu, all desktops; help, min, max, close
        (start, end) = FrameStyle.ParseKWinButtons("MS", "HIAX");
        await Assert.That(string.Join(",", start)).IsEqualTo("Menu");
        await Assert.That(string.Join(",", end)).IsEqualTo("Minimize,Maximize,Close");
    }

    // On a CPU adapter each layer of the window's shadow is a band of pixels shaded round the whole window each
    // frame: the strongest layer is drawn alone.
    [Test]
    public async Task OnACpuAdapterTheWindowCastsItsStrongestShadowAlone()
    {
        Compositor compositor = Framed(FrameStyle.Breeze([]), out SceneT scene);
        compositor.Software = true;
        compositor.Tick(0);
        compositor.BuildScene(scene, 0);
        QuadPrimitive[] quads = Pieces(scene, Middle);
        QuadPrimitive[] shadows = [.. quads.Where(quad => quad.Kind == QuadPrimitive.KindShadow)];
        await Assert.That(shadows.Length).IsEqualTo(1);
        await Assert.That((shadows[0].BorderWidth, shadows[0].Background.W)).IsEqualTo((24f, 0.8f));
    }

    // Started outside the session's environment (over ssh, from a service), an app has no XDG_CURRENT_DESKTOP: the
    // window manager its user runs says which desktop it is on, another user's not.
    [Test]
    public async Task WithNoDesktopNamedTheUsersWindowManagerSaysWhich()
    {
        string proc = Path.Combine(Path.GetTempPath(), "cushtyui-proc-" + Guid.NewGuid().ToString("N"));
        try
        {
            FakeProcess(proc, "1", "systemd", 0);
            FakeProcess(proc, "200", "gnome-shell", 120); // another user's session
            FakeProcess(proc, "300", "kwin_wayland", 1000);
            await Assert.That(FrameStyle.RunningDesktop(proc, "1000")).IsEqualTo("KDE");
            await Assert.That(FrameStyle.RunningDesktop(proc, "120")).IsEqualTo("GNOME");
            await Assert.That(FrameStyle.RunningDesktop(proc, "7")).IsNull();
            string? desktop = FrameStyle.RunningDesktop(proc, "1000");
            await Assert.That(FrameStyle.Detect(null, desktop).Name).IsEqualTo("breeze");
        }
        finally
        {
            Directory.Delete(proc, recursive: true);
        }
    }

    private static void FakeProcess(string proc, string id, string command, int user)
    {
        string dir = Path.Combine(proc, id);
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "comm"), command + "\n");
        string status = $"Name:\t{command}\nUid:\t{user}\t{user}\t{user}\t{user}\n";
        File.WriteAllText(Path.Combine(dir, "status"), status);
    }
}

