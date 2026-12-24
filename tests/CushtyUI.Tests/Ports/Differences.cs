using System.Text;

namespace CushtyUI.Tests.Ports;

/// <summary>
/// Where a port and its oracle disagree over many inputs: every input is counted, the first few differences are
/// kept as text, and <see cref="AssertNone"/> fails with them. An input is described only when it differs, so a
/// comparison over a million inputs builds no strings while they agree.
/// </summary>
internal sealed class Differences(string comparing, int shown = 10)
{
    private readonly List<string> _first = [];

    /// <summary>How many inputs were compared.</summary>
    public int Compared { get; private set; }

    /// <summary>How many of them differed.</summary>
    public int Count { get; private set; }

    /// <summary>Compares one value from each side.</summary>
    public void Compare<TInput, TValue>(TInput input, TValue port, TValue oracle)
        where TValue : IEquatable<TValue>
    {
        Compared++;
        if (port.Equals(oracle))
        {
            return;
        }

        Add($"{input}: the port gave {port}, the oracle {oracle}");
    }

    /// <summary>Compares a run of values from each side (pixels, glyphs, break classes): lengths, then the first
    /// place they differ.</summary>
    public void Compare<TInput, TValue>(TInput input, ReadOnlySpan<TValue> port, ReadOnlySpan<TValue> oracle)
        where TValue : IEquatable<TValue>
    {
        Compared++;
        if (port.Length != oracle.Length)
        {
            Add($"{input}: the port gave {port.Length} values, the oracle {oracle.Length}");
            return;
        }

        int at = port.CommonPrefixLength(oracle);
        if (at < port.Length)
        {
            Add($"{input}: at {at} of {port.Length} the port gave {port[at]}, the oracle {oracle[at]}");
        }
    }

    /// <summary>Counts an input a caller compared itself and found the same.</summary>
    public void Same()
    {
        Compared++;
    }

    /// <summary>What <see cref="AssertNone"/> fails with: the counts and the first differences, "" for none.</summary>
    public string Report()
    {
        if (Count == 0)
        {
            return "";
        }

        var report = new StringBuilder();
        report.Append($"{comparing}: {Count} of {Compared} differ");
        foreach (string difference in _first)
        {
            report.Append('\n').Append("  ").Append(difference);
        }

        if (Count > _first.Count)
        {
            report.Append($"\n  and {Count - _first.Count} more");
        }

        return report.ToString();
    }

    /// <summary>Fails the test when anything differed, or when nothing was compared at all.</summary>
    public void AssertNone()
    {
        if (Compared == 0)
        {
            Assert.Fail($"{comparing}: nothing was compared");
        }

        if (Count > 0)
        {
            Assert.Fail(Report());
        }
    }

    private void Add(string difference)
    {
        Count++;
        if (_first.Count < shown)
        {
            _first.Add(difference);
        }
    }
}

/// <summary>A code point as a comparison's input, written as Unicode writes it: U+0041.</summary>
internal readonly record struct CodePoint(uint Value)
{
    public override string ToString()
    {
        return $"U+{Value:X4}";
    }
}

/// <summary>Cuts an input two sides disagree on down to the shortest that they still disagree on.</summary>
internal static class Shrink
{
    /// <summary>
    /// Takes one element out at a time for as long as <paramref name="disagree"/> still holds, so what is left
    /// has nothing in it the disagreement can do without.
    /// </summary>
    public static T[] Smallest<T>(ReadOnlySpan<T> input, Func<T[], bool> disagree)
    {
        T[] smallest = input.ToArray();
        bool shortened = true;
        while (shortened)
        {
            shortened = false;
            for (int index = 0; index < smallest.Length && smallest.Length > 1; index++)
            {
                T[] without = [.. smallest.AsSpan(0, index), .. smallest.AsSpan(index + 1)];
                if (disagree(without))
                {
                    smallest = without;
                    shortened = true;
                    break;
                }
            }
        }

        return smallest;
    }
}
