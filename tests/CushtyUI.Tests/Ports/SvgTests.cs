using System.Text;
using CushtyUI.Imaging;

namespace CushtyUI.Tests.Ports;

/// <summary>
/// The C# SVG drawing (CushtyUI.Imaging.SvgDecoder) against SDL_image's nanosvg, where nanosvg draws a thing at all,
/// and against what the file says where it doesn't. The two rasterize differently, so a picture is compared by
/// how far its pixels are from the other's: nearly all the same, an edge pixel a little apart.
/// </summary>
public class SvgTests
{
    private const string Open =
        "<svg xmlns=\"http://www.w3.org/2000/svg\" xmlns:xlink=\"http://www.w3.org/1999/xlink\" ";

    // What both draw: shapes, paths, transforms, strokes, a linear gradient, opacity, units and the view box.
    private static readonly (string Name, string Svg)[] SharedCases = Cases();

    // nanosvg reads a gradient at each pixel's corner (nanosvgrast.h, fx = ((float)x - tx) / scale) and the C#
    // at its middle, as a browser does: half a pixel of a gradient 100 pixels long is 1.3 levels of 255.
    private const string GradientCase = "linear gradients";
    private const double MostMeanDifference = 1.0;
    private const double MostMeanDifferenceOfAGradient = 2.0;

    private static (string Name, string Svg)[] Cases() =>
    [
        ("shapes", Open + "viewBox=\"0 0 200 120\">"
            + "<rect x=\"10\" y=\"10\" width=\"60\" height=\"40\" fill=\"#e33\"/>"
            + "<rect x=\"80\" y=\"10\" width=\"60\" height=\"40\" rx=\"12\" fill=\"#3a3\" stroke=\"#030\""
            + " stroke-width=\"3\"/>"
            + "<circle cx=\"170\" cy=\"30\" r=\"20\" fill=\"blue\"/>"
            + "<ellipse cx=\"40\" cy=\"85\" rx=\"30\" ry=\"18\" fill=\"#fa0\" stroke=\"black\"/>"
            + "<line x1=\"80\" y1=\"70\" x2=\"140\" y2=\"105\" stroke=\"#606\" stroke-width=\"5\"/>"
            + "<polyline points=\"150,70 160,100 170,72 180,100 190,70\" fill=\"none\" stroke=\"#088\""
            + " stroke-width=\"2\"/>"
            + "<polygon points=\"100,60 115,75 100,90 85,75\" fill=\"#fd0\"/></svg>"),
        ("paths", Open + "width=\"160\" height=\"160\">"
            + "<path d=\"M20 20 C 60 0 100 60 140 20 S 150 90 100 100 Q 60 110 40 80 T 20 20 Z\" fill=\"#48c\"/>"
            + "<path d=\"M30 120 A 30 20 15 1 0 90 130 L 130 150 H 150 V 110 Z\" fill=\"#c84\""
            + " stroke=\"#421\" stroke-width=\"2\"/>"
            + "<path fill-rule=\"evenodd\" d=\"M90 30 h50 v50 h-50 z M105 45 h20 v20 h-20 z\" fill=\"#282\"/></svg>"),
        ("transforms", Open + "viewBox=\"0 0 200 200\"><g transform=\"translate(100 100)\">"
            + "<rect x=\"-40\" y=\"-10\" width=\"80\" height=\"20\" fill=\"#d22\"/>"
            + "<rect x=\"-40\" y=\"-10\" width=\"80\" height=\"20\" fill=\"#2d2\" transform=\"rotate(45)\"/>"
            + "<g transform=\"rotate(90) scale(0.5 1.5)\">"
            + "<rect x=\"-40\" y=\"-10\" width=\"80\" height=\"20\" fill=\"#22d\"/></g>"
            + "<rect x=\"20\" y=\"30\" width=\"30\" height=\"30\" fill=\"#aa0\""
            + " transform=\"skewX(20) translate(5,5)\"/>"
            + "<rect width=\"20\" height=\"20\" fill=\"#0aa\" transform=\"matrix(1 0.5 -0.5 1 -80 -80)\"/></g></svg>"),
        ("strokes", Open + "viewBox=\"0 0 220 140\" fill=\"none\" stroke=\"#333\" stroke-width=\"10\">"
            + "<path d=\"M20 30 L60 70 L100 30\" stroke-linejoin=\"miter\"/>"
            + "<path d=\"M120 30 L160 70 L200 30\" stroke-linejoin=\"round\" stroke-linecap=\"round\"/>"
            + "<path d=\"M20 100 L60 125 L100 100\" stroke-linejoin=\"bevel\" stroke-linecap=\"square\"/>"
            + "<path d=\"M120 110 L200 110\" stroke-width=\"1\"/>"
            + "<path d=\"M120 125 L200 125\" stroke-width=\"0.5\"/></svg>"),
        ("linear gradients", Open + "viewBox=\"0 0 240 60\"><defs>"
            + "<linearGradient id=\"across\"><stop offset=\"0\" stop-color=\"#f00\"/>"
            + "<stop offset=\"1\" stop-color=\"#00f\"/></linearGradient>"
            + "<linearGradient id=\"user\""
            + " gradientUnits=\"userSpaceOnUse\" x1=\"130\" y1=\"10\" x2=\"230\" y2=\"50\" xlink:href=\"#across\"/>"
            + "</defs><rect x=\"10\" y=\"10\" width=\"100\" height=\"40\" fill=\"url(#across)\"/>"
            + "<rect x=\"130\" y=\"10\" width=\"100\" height=\"40\" fill=\"url(#user)\"/></svg>"),
        ("opacity", Open + "viewBox=\"0 0 160 100\"><rect width=\"160\" height=\"100\" fill=\"#eee\"/>"
            + "<circle cx=\"50\" cy=\"50\" r=\"35\" fill=\"red\" fill-opacity=\"0.5\"/>"
            + "<circle cx=\"80\" cy=\"50\" r=\"35\" fill=\"blue\" opacity=\"0.4\"/>"
            + "<g opacity=\"0.5\">"
            + "<circle cx=\"110\" cy=\"50\" r=\"35\" fill=\"#0f0\" stroke=\"black\" stroke-width=\"6\""
            + " stroke-opacity=\"0.5\"/></g></svg>"),
        ("units", Open + "width=\"2in\" height=\"1in\" viewBox=\"0 0 100 50\">"
            + "<rect width=\"100%\" height=\"100%\" fill=\"#ddd\"/>"
            + "<rect x=\"10%\" y=\"20%\" width=\"30%\" height=\"60%\" fill=\"#a33\"/>"
            + "<circle cx=\"75\" cy=\"25\" r=\"12pt\" fill=\"#33a\"/></svg>"),
        ("aspect", Open + "width=\"200\" height=\"80\" viewBox=\"0 0 50 50\" preserveAspectRatio=\"xMinYMid meet\">"
            + "<rect width=\"50\" height=\"50\" fill=\"#484\"/>"
            + "<circle cx=\"25\" cy=\"25\" r=\"20\" fill=\"white\"/></svg>"),
        ("class rules", Open + "viewBox=\"0 0 120 60\"><style>.warm{fill:#f63;stroke:#800;stroke-width:2}</style>"
            + "<rect class=\"warm\" x=\"5\" y=\"5\" width=\"50\" height=\"50\"/>"
            + "<rect x=\"65\" y=\"5\" width=\"50\" height=\"50\""
            + " style=\"fill:#26c;stroke:#024;stroke-width:4\"/></svg>"),
    ];

    private static byte[] Draw(string svg, out int width, out int height)
    {
        bool drawn = SvgDecoder.TryDecode(
            Encoding.UTF8.GetBytes(svg), ImageHeader.MaxPixels,
            out width, out height, out byte[] rgba, out string? error);
        if (!drawn)
        {
            Assert.Fail($"the SVG was not drawn: {error}");
        }

        return rgba;
    }

    // A pixel as what shows of it: its colour under its alpha, and the alpha.
    private static (int Red, int Green, int Blue, int Alpha) Shown(byte[] rgba, int width, int x, int y)
    {
        int at = ((y * width) + x) * 4;
        int alpha = rgba[at + 3];
        return (rgba[at] * alpha / 255, rgba[at + 1] * alpha / 255, rgba[at + 2] * alpha / 255, alpha);
    }

    /// <summary>
    /// Where nanosvg draws a thing, the C# draws it to the same size and all but the same pixels: on average
    /// under one level of 255 apart, and under one pixel in two hundred more than 48 levels apart, which is the
    /// two rasterizers' different edges.
    /// </summary>
    [Test]
    public async Task WhatNanosvgDrawsIsDrawnTheSame()
    {
        Oracle.Require();
        SdlImage? oracle = SdlImage.TryCreate();
        if (oracle == null)
        {
            Skip.Test("no SDL_image to compare with");
            return;
        }

        const double MostFarPixels = 0.005;
        const int Far = 48;
        var differences = new Differences("SVG, the port against nanosvg", shown: 20);
        foreach ((string name, string svg) in SharedCases)
        {
            byte[] data = Encoding.UTF8.GetBytes(svg);
            bool oracleRead = oracle.TryDecodeWithSdl(
                data, out int width, out int height, out byte[] expected, out string? oracleError);
            differences.Compare($"{name} drawn by nanosvg ({oracleError})", oracleRead, true);
            byte[] actual = Draw(svg, out int portWidth, out int portHeight);
            differences.Compare($"{name} size", (portWidth, portHeight), (width, height));
            if (!oracleRead || portWidth != width || portHeight != height)
            {
                continue;
            }

            long total = 0;
            int far = 0;
            for (int y = 0; y < height; y++)
            {
                for (int x = 0; x < width; x++)
                {
                    (int red, int green, int blue, int alpha) = Shown(actual, width, x, y);
                    (int theirRed, int theirGreen, int theirBlue, int theirAlpha) = Shown(expected, width, x, y);
                    int worst = Math.Max(
                        Math.Max(Math.Abs(red - theirRed), Math.Abs(green - theirGreen)),
                        Math.Max(Math.Abs(blue - theirBlue), Math.Abs(alpha - theirAlpha)));
                    total += worst;
                    far += worst > Far ? 1 : 0;
                }
            }

            int pixels = width * height;
            double mostMean = name == GradientCase ? MostMeanDifferenceOfAGradient : MostMeanDifference;
            double mean = total / (double)pixels;
            differences.Compare($"{name} mean difference {mean:0.00}", mean <= mostMean, true);
            differences.Compare($"{name} far pixels {far} of {pixels}", far <= MostFarPixels * pixels, true);
        }

        differences.AssertNone();
        await Assert.That(differences.Compared).IsEqualTo(SharedCases.Length * 4);
    }

    /// <summary>
    /// What nanosvg does not draw, or draws wrong, by the colour of a pixel the file fixes: every colour name,
    /// an element's and an id's style rule, currentColor, and <c>use</c>.
    /// </summary>
    [Test]
    public async Task NamesRulesAndUseAreDrawnAsTheFileSays()
    {
        byte[] rgba = Draw(
            Open + "viewBox=\"0 0 180 60\"><style>rect.cool{fill:rgb(40,90,200)} #named{fill:rgb(20%,60%,40%)}"
            + " circle{fill:rebeccapurple}</style><defs>"
            + "<rect id=\"mark\" width=\"20\" height=\"20\" fill=\"tomato\"/></defs>"
            + "<rect class=\"other cool\" x=\"0\" y=\"0\" width=\"40\" height=\"40\"/>"
            + "<rect id=\"named\" x=\"50\" y=\"0\" width=\"40\" height=\"40\""
            + " style=\"stroke:currentColor;stroke-width:8\" color=\"gold\"/>"
            + "<circle cx=\"120\" cy=\"20\" r=\"15\"/><use xlink:href=\"#mark\" x=\"150\" y=\"10\"/>"
            + "<use href=\"#mark\" x=\"150\" y=\"35\" opacity=\"0.5\"/></svg>",
            out int width, out _);

        await Assert.That(Shown(rgba, width, 20, 20)).IsEqualTo((40, 90, 200, 255));
        await Assert.That(Shown(rgba, width, 70, 20)).IsEqualTo((51, 153, 102, 255));

        // The stroke, in the element's own colour: gold is #ffd700.
        await Assert.That(Shown(rgba, width, 50, 20)).IsEqualTo((255, 215, 0, 255));
        await Assert.That(Shown(rgba, width, 120, 20)).IsEqualTo((0x66, 0x33, 0x99, 255));

        // tomato is #ff6347, whole and at half opacity.
        await Assert.That(Shown(rgba, width, 160, 20)).IsEqualTo((255, 0x63, 0x47, 255));
        (int red, int green, int blue, int alpha) = Shown(rgba, width, 160, 45);
        await Assert.That(alpha).IsBetween(126, 129);
        await Assert.That(red).IsBetween(126, 129);
        await Assert.That(green + blue).IsBetween(80, 88);
        await Assert.That(Shown(rgba, width, 145, 5).Alpha).IsEqualTo(0);
    }

    /// <summary>
    /// <c>currentColor</c> is the element's colour whichever sets it, a style rule after the attribute that uses it
    /// too, and one inherited is that of the element it paints.
    /// </summary>
    [Test]
    [Arguments("<rect class=\"text\" fill=\"currentColor\" width=\"40\" height=\"40\"/>")]
    [Arguments("<rect fill=\"currentColor\" class=\"text\" width=\"40\" height=\"40\"/>")]
    [Arguments("<rect fill=\"currentColor\" style=\"color:#fcfcfc\" width=\"40\" height=\"40\"/>")]
    [Arguments("<g fill=\"currentColor\"><rect class=\"text\" width=\"40\" height=\"40\"/></g>")]
    [Arguments("<rect class=\"text\" fill=\"url(#none) currentColor\" width=\"40\" height=\"40\"/>")]
    [Arguments("<path class=\"text\" stroke=\"currentColor\" stroke-width=\"40\" d=\"M0 20h40\"/>")]
    [Arguments("<rect class=\"text\" fill=\"currentcolor\" width=\"40\" height=\"40\"/>")]
    public async Task CurrentColorIsTheElementsOwn(string element)
    {
        byte[] rgba = Draw(
            Open + $"viewBox=\"0 0 40 40\"><style>.text{{color:#fcfcfc}}</style>{element}</svg>", out int width, out _);
        await Assert.That(Shown(rgba, width, 20, 20)).IsEqualTo((0xfc, 0xfc, 0xfc, 255));
    }

    /// <summary>
    /// A gradient's stop takes its colour as any element does, from the style sheet's rules too, and its
    /// <c>currentColor</c> is what's set on it or round it in the file.
    /// </summary>
    [Test]
    [Arguments("<linearGradient id=\"g\"><stop class=\"text\" stop-color=\"currentColor\"/></linearGradient>")]
    [Arguments("<linearGradient id=\"g\"><stop stop-color=\"currentColor\" style=\"color:#fcfcfc\"/></linearGradient>")]
    [Arguments("<linearGradient id=\"g\" class=\"text\"><stop stop-color=\"currentColor\"/></linearGradient>")]
    [Arguments("<g class=\"text\"><linearGradient id=\"g\"><stop stop-color=\"currentcolor\"/></linearGradient></g>")]
    [Arguments("<linearGradient id=\"g\"><stop class=\"stop\" stop-color=\"red\"/></linearGradient>")]
    public async Task AStopsColourIsSetAsAnyElementsIs(string gradient)
    {
        const string Rules = ".text{color:#fcfcfc} .stop{stop-color:#fcfcfc}";
        byte[] rgba = Draw(
            Open + $"viewBox=\"0 0 40 40\"><style>{Rules}</style>{gradient}"
            + "<rect fill=\"url(#g)\" width=\"40\" height=\"40\"/></svg>",
            out int width, out _);
        await Assert.That(Shown(rgba, width, 20, 20)).IsEqualTo((0xfc, 0xfc, 0xfc, 255));
    }

    [Test]
    public async Task GradientsRunFromTheirFirstStopToTheirLast()
    {
        byte[] rgba = Draw(
            Open + "viewBox=\"0 0 200 100\"><defs>"
            + "<linearGradient id=\"down\" x1=\"0\" y1=\"0\" x2=\"0\" y2=\"1\">"
            + "<stop offset=\"0%\" stop-color=\"#ff0\"/>"
            + "<stop offset=\"50%\" stop-color=\"#080\" stop-opacity=\"0.5\"/>"
            + "<stop offset=\"100%\" stop-color=\"#000\"/></linearGradient>"
            + "<radialGradient id=\"round\"><stop offset=\"0\" stop-color=\"#fff\"/>"
            + "<stop offset=\"1\" stop-color=\"#808\"/></radialGradient>"
            + "<linearGradient id=\"striped\" x2=\"0.25\" spreadMethod=\"repeat\">"
            + "<stop offset=\"0\" stop-color=\"#f00\"/>"
            + "<stop offset=\"1\" stop-color=\"#00f\"/></linearGradient></defs>"
            + "<rect width=\"100\" height=\"100\" fill=\"url(#down)\"/>"
            + "<circle cx=\"150\" cy=\"30\" r=\"30\" fill=\"url(#round)\"/>"
            + "<rect x=\"100\" y=\"70\" width=\"100\" height=\"30\" fill=\"url(#striped)\"/></svg>",
            out int width, out _);

        // Down the rectangle: yellow, half-clear green, black.
        (int red, int green, int blue, _) = Shown(rgba, width, 50, 0);
        await Assert.That(red).IsGreaterThan(248);
        await Assert.That(green).IsGreaterThan(248);
        await Assert.That(blue).IsEqualTo(0);
        await Assert.That(Shown(rgba, width, 50, 50).Alpha).IsBetween(125, 131);
        (red, green, blue, int alpha) = Shown(rgba, width, 50, 99);
        await Assert.That(red + green + blue).IsLessThan(8);
        await Assert.That(alpha).IsGreaterThan(250);

        // From the circle's centre out: white to purple.
        (red, green, blue, _) = Shown(rgba, width, 150, 30);
        await Assert.That(red + green + blue).IsGreaterThan(740);
        (red, green, blue, _) = Shown(rgba, width, 150, 1);
        await Assert.That(green).IsLessThan(20);
        await Assert.That(red).IsBetween(128, 150);
        await Assert.That(blue).IsBetween(128, 150);

        // Four times across: red where each stripe starts, blue where it ends.
        await Assert.That(Shown(rgba, width, 101, 85).Red).IsGreaterThan(230);
        await Assert.That(Shown(rgba, width, 123, 85).Blue).IsGreaterThan(200);
        await Assert.That(Shown(rgba, width, 126, 85).Red).IsGreaterThan(230);
    }

    [Test]
    public async Task DashesStartWhereTheOffsetPutsThem()
    {
        // 12 on, 6 off from x = 10: on at 10 to 22, 28 to 40 and so on, and at 190 the line ends.
        byte[] rgba = Draw(
            Open + "viewBox=\"0 0 200 40\" fill=\"none\" stroke=\"#225\" stroke-width=\"4\">"
            + "<path d=\"M10 10 H190\" stroke-dasharray=\"12 6\"/>"
            + "<path d=\"M10 30 H190\" stroke-dasharray=\"12 6\" stroke-dashoffset=\"12\"/></svg>",
            out int width, out _);

        await Assert.That(Shown(rgba, width, 15, 10).Alpha).IsEqualTo(255);
        await Assert.That(Shown(rgba, width, 25, 10).Alpha).IsEqualTo(0);
        await Assert.That(Shown(rgba, width, 33, 10).Alpha).IsEqualTo(255);
        await Assert.That(Shown(rgba, width, 187, 10).Alpha).IsEqualTo(0);

        // An offset of a dash's length starts the line in the gap.
        await Assert.That(Shown(rgba, width, 12, 30).Alpha).IsEqualTo(0);
        await Assert.That(Shown(rgba, width, 20, 30).Alpha).IsEqualTo(255);
    }

    /// <summary>
    /// A shape far larger than the picture costs only what shows of it, and drawing a file leaves no path behind
    /// in the list the app's own icons are kept in.
    /// </summary>
    [Test]
    [NotInParallel] // counts the paths made, by every test there is
    public async Task AHugeShapeIsCutToThePictureAndNoPathIsKept()
    {
        VectorPath before = new PathBuilder().MoveTo(0, 0).LineTo(1, 0).LineTo(1, 1).Close().Build();
        long started = System.Diagnostics.Stopwatch.GetTimestamp();
        byte[] rgba = Draw(
            Open + "width=\"64\" height=\"64\">"
                + "<rect x=\"-1000000\" y=\"-1000000\" width=\"2000000\" height=\"2000000\" fill=\"#123456\"/>"
            + "<circle cx=\"32\" cy=\"32\" r=\"500000\" fill=\"none\" stroke=\"#fff\" stroke-width=\"999900\"/>"
            + "<path d=\"M-5000 32 L5000 32\" stroke=\"#f00\" stroke-width=\"2\"/></svg>",
            out int width, out int height);
        TimeSpan took = System.Diagnostics.Stopwatch.GetElapsedTime(started);
        VectorPath after = new PathBuilder().MoveTo(0, 0).LineTo(1, 0).LineTo(1, 1).Close().Build();

        await Assert.That((width, height)).IsEqualTo((64, 64));
        // The ring's hole is 50 across the picture's middle: the rectangle's colour to each corner.
        await Assert.That(Shown(rgba, width, 0, 0)).IsEqualTo((0x12, 0x34, 0x56, 255));
        await Assert.That(Shown(rgba, width, 63, 63)).IsEqualTo((0x12, 0x34, 0x56, 255));
        await Assert.That(Shown(rgba, width, 5, 32).Red).IsGreaterThan(200);
        await Assert.That(took).IsLessThan(TimeSpan.FromSeconds(2));
        await Assert.That(after.Id).IsEqualTo(before.Id + 1);
    }

    // A sign or a second point starts the next number, as SVG's grammar has it: minified files leave the space out.
    [Test]
    [Arguments("translate(-10-20)", "translate(-10 -20)")]
    [Arguments("matrix(1.5 0 0 1-15-20)", "matrix(1.5 0 0 1 -15 -20)")]
    [Arguments("translate(-1e+1-2e1)", "translate(-10 -20)")]
    [Arguments("translate(-10-20)scale(.5.75)", "translate(-10 -20) scale(0.5 0.75)")]
    public async Task NumbersNeedNoSpaceBetweenThem(string packed, string spaced)
    {
        byte[] expected = Draw(
            Open + "viewBox=\"-5 -5 40 40\"><g transform=\"" + spaced + "\">"
            + "<polygon points=\"20,30 40,30 40,45 20,45\" fill=\"#00f\"/>"
            + "<polygon points=\"-5,-5 40,30 20,45\" fill=\"#f00\"/></g></svg>",
            out _, out _);
        byte[] drawn = Draw(
            Open + "viewBox=\"-5-5 40 40\"><g transform=\"" + packed + "\">"
            + "<polygon points=\"20,30 40,30 40,45 20,45\" fill=\"#00f\"/>"
            + "<polygon points=\"-5-5+40+30 20,45\" fill=\"#f00\"/></g></svg>",
            out _, out _);

        await Assert.That(expected.Any(channel => channel != 0)).IsTrue();
        await Assert.That(drawn.AsSpan().SequenceEqual(expected)).IsTrue();
    }

    /// <summary>
    /// A use that leads back to what is being drawn draws nothing, as SVG has it: the square in the circle of
    /// uses is drawn once, at its quarter opacity, not once for every way round to the depth allowed, which the
    /// fuzzer found taking 2 s.
    /// </summary>
    [Test]
    public async Task AUseThatLeadsBackToItselfDrawsNothing()
    {
        byte[] rgba = Draw(
            Open + "width=\"40\" height=\"40\"><g id=\"first\"><use href=\"#first\"/><use href=\"#second\"/>"
            + "<g id=\"second\"><use href=\"#first\"/></g>"
            + "<rect width=\"10\" height=\"10\" fill=\"#00f\" opacity=\"0.25\"/></g></svg>",
            out int width, out _);

        await Assert.That(Shown(rgba, width, 5, 5).Alpha).IsBetween(62, 66);
        await Assert.That(Shown(rgba, width, 25, 25).Alpha).IsEqualTo(0);
    }

    [Test]
    public async Task DamagedSvgIsDrawnOrRefusedWithoutAnErrorOrALongWait()
    {
        List<byte[]> seeds = [];
        foreach ((_, string svg) in SharedCases)
        {
            seeds.Add(Encoding.UTF8.GetBytes(svg));
        }

        seeds.Add(Encoding.UTF8.GetBytes(
            Open + "viewBox=\"0 0 9 9\"><g id=\"a\"><use href=\"#a\"/><use href=\"#b\"/></g><g id=\"b\">"
                + "<use href=\"#a\"/></g>"
            + "<path d=\"M0 0 L9 9\" stroke=\"red\" stroke-dasharray=\"0.001\"/></svg>"));

        // A megapixel is the most a mutated header may ask for.
        const long MostPixels = 1 << 20;
        FuzzResult result = Fuzz.Run(
            "svg",
            input =>
            {
                bool drawn = SvgDecoder.TryDecode(
                    input, MostPixels, out int width, out int height, out byte[] rgba, out _);
                if (drawn && rgba.Length != width * height * 4)
                {
                    throw new InvalidOperationException("the pixels are not the size stated");
                }
            },
            seeds,
            TimeSpan.FromSeconds(5));

        result.AssertPassed();
        await Assert.That(result.Inputs).IsGreaterThan(500);
    }
}
