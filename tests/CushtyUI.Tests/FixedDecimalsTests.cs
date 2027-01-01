using System.Globalization;
using CushtyUI.Diagnostics;
using CushtyUI.Hosting;
using CushtyUI.Text.FreeType;

namespace CushtyUI.Tests;

// A page of numbers writes them again each render, most with a decimal or two: written here instead of by .NET, they
// have to come out as its own do, to the digit, however a value between two is rounded.
public class FixedDecimalsTests
{
    private static readonly double[] Awkward =
    [
        0, -0.0, 0.5, 1.5, 2.5, -2.5, 0.125, 0.375, -0.625, 2.675, 1.005, 0.0625, 0.0005, 0.9995, 999.995, 9.995,
        -0.001, 4503599627370495.5, 9007199254740991, 9007199254740992, 1e22, 1e-300, double.Epsilon, double.NaN,
        double.PositiveInfinity, double.MaxValue,
    ];

    [Test]
    [Arguments(".", "-")]
    [Arguments(",", "-")]
    [Arguments(",", "\u2212")]
    [Arguments("\u066B", "\u200E\u2212")]
    public async Task ANumberIsWrittenAsDotNetWritesIt(string point, string minus)
    {
        // The signs of languages these tests know none of: they run with no culture's data.
        var provider = new NumberFormatInfo { NumberDecimalSeparator = point, NegativeSign = minus };
        var random = new Random(1);
        var wrong = new List<string>();
        int written = 0;
        const int Numbers = 40_000;
        for (int i = 0; i < Numbers; i++)
        {
            double value = i < Awkward.Length * 4 ? Awkward[i / 4] : Next(random, i);
            string format = $"F{i % 4}";
            char[] room = new char[64];
            if (!FixedDecimals.TryWrite(value, format, provider, room, out int length))
            {
                continue;
            }

            written++;
            string expected = value.ToString(format, provider);
            if (!room.AsSpan(0, length).SequenceEqual(expected))
            {
                wrong.Add($"{value:R} {format}: {new string(room, 0, length)}, not {expected}");
            }
        }

        await Assert.That(wrong).IsEmpty();
        await Assert.That(written).IsGreaterThan(Numbers / 2);
    }

    [Test]
    [Arguments("F4")]
    [Arguments("F")]
    [Arguments("N2")]
    [Arguments("0.00")]
    [Arguments("")]
    public async Task OtherFormatsAreLeftToDotNet(string format)
    {
        char[] room = new char[64];

        await Assert.That(FixedDecimals.TryWrite(1.5, format, null, room, out _)).IsFalse();
    }

    [Test]
    public async Task ATextWithANumberInItReadsAsItDid()
    {
        CultureInfo culture = CultureInfo.InvariantCulture;
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new SceneApp(ui => ui.Button(ui.Format(culture, $"{2.675:F2} and {-0.125f:F1}"), Msg.Inner));
        using var host = new HeadlessHost(
            app,
            new HeadlessOptions { Width = 300, Height = 100, Fonts = fonts, Render = false });
        host.Settle();

        string expected = string.Create(culture, $"{2.675:F2} and {-0.125f:F1}");
        await Assert.That(host.Find(expected).Role).IsEqualTo(Role.Button);
    }

    private static double Next(Random random, int number) => (number % 3) switch
    {
        0 => random.Next(0, 100_000) / 100.0,
        1 => random.Next(-80_000, 80_000) / 16.0,
        _ => (random.NextDouble() - 0.5) * Math.Pow(10, random.Next(-6, 17)),
    };
}
