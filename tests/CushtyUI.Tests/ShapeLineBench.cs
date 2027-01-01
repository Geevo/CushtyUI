using System.Diagnostics;
using CushtyUI.Text;
using CushtyUI.Text.FreeType;

namespace CushtyUI.Tests;

// Set CUSHTY_SHAPE_LINES to a CSV path to measure repeated labels, repeated rows and changing lines.
public class ShapeLineBench
{
    [Test, NotInParallel]
    public void ShapeLines()
    {
        string? output = Environment.GetEnvironmentVariable("CUSHTY_SHAPE_LINES");
        if (output == null)
        {
            return;
        }

        using FontLibrary fonts = Headless.BundledFonts();
        using var report = new StreamWriter(output);
        report.WriteLine("length,distinct,round,ns_per_line,hits,placed");
        foreach ((int length, int distinct) in new[] { (12, 128), (96, 32), (96, 1024), (160, 1024), (80, 512) })
        {
            using FontShaper shaper = fonts.CreateShaper();
            var glyphs = new ShapedGlyph[256];
            // Plain digits exercise letter reuse. The joined letters in Office still need the full shaper.
            string suffix = length == 80 ? "" : " Office status and progress";
            string[] rows = [.. Enumerable.Range(0, distinct)
                .Select(index => $"{index:D4}{suffix}".PadRight(length, '.')[..length])];
            for (int round = -2; round < 9; round++)
            {
                const int Iterations = 8192;
                int hits = shaper.Cache.Hits + shaper.Lines.Hits;
                int placed = shaper.Placed;
                long start = Stopwatch.GetTimestamp();
                for (int index = 0; index < Iterations; index++)
                {
                    shaper.Shape(rows[index % distinct], FontId.Regular, 16, ref glyphs);
                }

                double elapsed = Stopwatch.GetElapsedTime(start).TotalNanoseconds / Iterations;
                if (round >= 0)
                {
                    int reused = shaper.Cache.Hits + shaper.Lines.Hits - hits;
                    int assembled = shaper.Placed - placed;
                    report.WriteLine(FormattableString.Invariant(
                        $"{length},{distinct},{round},{elapsed:F2},{reused},{assembled}"));
                }
            }
        }
    }
}
