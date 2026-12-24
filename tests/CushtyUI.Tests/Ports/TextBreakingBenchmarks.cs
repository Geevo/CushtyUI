using System.Diagnostics;
using CushtyUI.Text.Unicode;

namespace CushtyUI.Tests.Ports;

/// <summary>
/// Measures bidi, line and word breaking in C# against SheenBidi and libunibreak, as the shaper calls each: a
/// paragraph at a time, the native bidi making and freeing its algorithm and paragraph objects each time.
/// </summary>
public class TextBreakingBenchmarks
{
    private const string Latin =
        "The quick brown fox jumps over the lazy dog, then runs back across the field to where it started. ";
    private const string Hebrew = "שלום עולם, זה טקסט לדוגמה עם (סוגריים) ומספרים 12.5% ";
    private const string Japanese = "日本語のテキストを折り返す。東京タワーは高い。";

    [Test]
    public async Task MeasureBreakingAgainstTheNativeLibraries()
    {
        Oracle.Require();
        (string Name, string Text)[] cases =
        [
            ("Latin 1 KB", Repeat(Latin, 1000)),
            ("Hebrew and Latin 1 KB", Repeat(Hebrew + Latin, 1000)),
            ("Japanese 500 chars", Repeat(Japanese, 500)),
            ("Latin 20 KB", Repeat(Latin, 20_000)),
        ];

        Console.WriteLine($"{"Case",-24} {"What",-6} {"C# us",9} {"native us",10} {"Ratio",7}");
        var bidi = new BidiResolver();
        var lines = new LineBreaker();
        var words = new WordBreaker();
        int measured = 0;
        foreach ((string name, string text) in cases)
        {
            uint[] codePoints = [.. text.EnumerateRunes().Select(rune => (uint)rune.Value)];
            sbyte[] levels = new sbyte[codePoints.Length];
            byte[] breaks = new byte[text.Length];
            Report(name, "bidi",
                MedianMicroseconds(() => ResolveAll(bidi, codePoints, levels)),
                MedianMicroseconds(() => ResolveAllNative(codePoints, levels)));
            Report(name, "lines",
                MedianMicroseconds(() => lines.FindBreaks(text, breaks)),
                MedianMicroseconds(() => Oracle.UniBreak.LineBreaks(text, breaks)));
            Report(name, "words",
                MedianMicroseconds(() => words.FindBreaks(text, breaks)),
                MedianMicroseconds(() => Oracle.UniBreak.WordBreaks(text, breaks)));
            measured++;
        }

        await Assert.That(measured).IsEqualTo(cases.Length);
    }

    private static string Repeat(string text, int length)
    {
        var builder = new System.Text.StringBuilder(length + text.Length);
        while (builder.Length < length)
        {
            builder.Append(text);
        }

        return builder.ToString(0, length);
    }

    private static void ResolveAll(BidiResolver resolver, uint[] codePoints, sbyte[] levels)
    {
        int at = 0;
        while (at < codePoints.Length)
        {
            at += resolver.ResolveParagraph(
                codePoints.AsSpan(at), BidiDirection.FirstStrong, levels.AsSpan(at), out _);
        }
    }

    private static void ResolveAllNative(uint[] codePoints, sbyte[] levels)
    {
        int at = 0;
        while (at < codePoints.Length)
        {
            int length = Oracle.SheenBidi.ResolveParagraph(
                codePoints, at, Oracle.SheenBidi.LevelDefaultLeftToRight, levels.AsSpan(at), out _);
            if (length <= 0)
            {
                break;
            }

            at += length;
        }
    }

    private static void Report(string name, string what, double port, double native)
    {
        Console.WriteLine($"{name,-24} {what,-6} {port,9:F2} {native,10:F2} {port / native,6:F2}x");
    }

    private static double MedianMicroseconds(Action action)
    {
        for (int warm = 0; warm < 3; warm++)
        {
            action();
        }

        // Enough calls a sample to take about 10 ms.
        int calls = 1;
        while (true)
        {
            long start = Stopwatch.GetTimestamp();
            for (int call = 0; call < calls; call++)
            {
                action();
            }

            if (Stopwatch.GetElapsedTime(start).TotalMilliseconds >= 10 || calls >= 1 << 16)
            {
                break;
            }

            calls *= 2;
        }

        const int Samples = 9;
        double[] times = new double[Samples];
        for (int sample = 0; sample < Samples; sample++)
        {
            long start = Stopwatch.GetTimestamp();
            for (int call = 0; call < calls; call++)
            {
                action();
            }

            times[sample] = Stopwatch.GetElapsedTime(start).TotalMicroseconds / calls;
        }

        Array.Sort(times);
        return times[Samples / 2];
    }
}
