using System.Numerics;
using CushtyUI.Diagnostics;
using CushtyUI.Hosting;
using CushtyUI.Rendering;
using CushtyUI.Scene;
using CushtyUI.Text.FreeType;

namespace CushtyUI.Tests;

// The quad shader gives a box's pixels away from its edges their colour at once (plain_area in quad.hlsl). It doesn't
// for a quad drawn through a transform, so the same boxes through one that moves nothing are the picture to match.
public class PlainAreaTests
{
    private const int Size = 1200;
    private const float Cell = 72;

    private static float Pick(Random random, params ReadOnlySpan<float> values) => values[random.Next(values.Length)];

    private static Vector4 Colour(Random random) => new(
        random.NextSingle(), random.NextSingle(), random.NextSingle(), Pick(random, 1, 1, 0.6f));

    // A few corners alike, a few each their own, some wider than the box has room for.
    private static Vector4 Radii(Random random) => random.Next(3) switch
    {
        0 => Vector4.Zero,
        1 => new Vector4(Pick(random, 4, 7.5f, 200)),
        _ => new Vector4(Pick(random, 0, 12), Pick(random, 0, 5), Pick(random, 0, 20), Pick(random, 0, 9)),
    };

    private static Vector4 Clip(Random random, Vector2 cell) => new(
        cell.X + (random.NextSingle() * 14),
        cell.Y + (random.NextSingle() * 14),
        30 + (random.NextSingle() * 40),
        30 + (random.NextSingle() * 40));

    private static QuadPrimitive Box(Random random, Vector2 cell)
    {
        var box = new QuadPrimitive
        {
            Bounds = new Vector4(
                cell.X + 8 + (random.NextSingle() * 8),
                cell.Y + 8 + (random.NextSingle() * 8),
                2 + (random.NextSingle() * 46),
                2 + (random.NextSingle() * 46)),
            CornerRadii = Radii(random),
            Background = Colour(random),
            BorderColor = Colour(random),
            Clip = random.Next(2) == 0 ? Clip(random, cell) : new Vector4(cell.X, cell.Y, Cell, Cell),
            ClipRadii = random.Next(2) == 0 ? Radii(random) : Vector4.Zero,
            Opacity = Pick(random, 1, 0.5f),
            BorderWidth = Pick(random, 0, 1, 3.5f),
        };
        if (random.Next(3) == 0)
        {
            box.Kind = QuadPrimitive.KindShadow;
            box.BorderWidth = Pick(random, 0, 1, 4);
            box.BorderColor = new Vector4(Pick(random, 0, 3), Pick(random, 0, 2, 6), Pick(random, -2, 0, 3), 0);
        }
        else if (random.Next(2) == 0)
        {
            // A width a side, solid, dashed or dotted.
            box.GlyphScale = Pick(random, 1, 2, 3);
            box.Glass = Pick(random, 0, 2);
            box.LiquidStart = Pick(random, 0, 1, 5);
            box.LiquidCount = Pick(random, 0, 1.5f);
        }

        return box;
    }

    private static RgbaImage Draw(HeadlessHost host, float scale, bool throughTransform)
    {
        var scene = new Scene.Scene();
        scene.Clear();
        int transform = throughTransform
            ? scene.AddTransform(TransformPrimitive.From(Matrix3x2.Identity, new RectF(0, 0, Size, Size)))
            : 0;
        var random = new Random(20);
        int columns = (int)(Size / scale / Cell);
        for (int i = 0; i < columns * columns; i++)
        {
            ref QuadPrimitive quad = ref scene.AddQuad();
            quad = Box(random, new Vector2(i % columns, i / columns) * Cell);
            quad.Transform = transform;
        }

        IRenderer renderer = host.Renderer!;
        renderer.BeginFrame();
        renderer.EndFrame(scene, new ColorF(1, 1, 1), scale);
        var image = new RgbaImage(renderer.PixelWidth, renderer.PixelHeight);
        renderer.ReadPixels(image.Pixels);
        return image;
    }

    [Test]
    [NotInParallel("gles")]
    [Arguments(RendererBackend.D3D11)]
    [Arguments(RendererBackend.Vulkan)]
    [Arguments(RendererBackend.Gles)]
    [Arguments(RendererBackend.Metal)]
    [Arguments(RendererBackend.SdlGpu)]
    public async Task ABoxLooksTheSameWithItsPlainAreaDrawnAtOnce(RendererBackend backend)
    {
        OwnRendererTests.SkipWithout(backend);
        using FontLibrary fonts = Headless.BundledFonts();
        using var host = new HeadlessHost(
            new SceneApp(_ => { }),
            new HeadlessOptions { Width = Size, Height = Size, Fonts = fonts, Renderer = backend });
        host.Settle();
        // Through a transform the arithmetic rounds its own way, a level or two of 255 at most.
        foreach (float scale in (float[])[1, 1.25f, 1.5f, 2])
        {
            RgbaImage plain = Draw(host, scale, throughTransform: false);
            RgbaImage worked = Draw(host, scale, throughTransform: true);

            await Assert.That(OwnRendererTests.LargestDifference(plain, worked)).IsLessThanOrEqualTo(2)
                .Because($"scale {scale}");
            await Assert.That(plain.Pixels.Distinct().Count()).IsGreaterThan(200); // the boxes were drawn
        }
    }
}
