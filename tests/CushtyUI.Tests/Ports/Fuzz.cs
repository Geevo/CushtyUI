using System.Buffers.Binary;
using System.Diagnostics;

namespace CushtyUI.Tests.Ports;

/// <summary>What a fuzz run found: how many inputs it tried, and the first one that broke the target, if any.</summary>
internal sealed record FuzzResult(int Inputs, string? Problem, byte[]? Input, string? SavedTo)
{
    public bool Passed => Problem is null;

    public void AssertPassed()
    {
        if (!Passed)
        {
            Assert.Fail($"{Problem}\n  after {Inputs} inputs; the input is in {SavedTo}");
        }
    }
}

/// <summary>
/// A small mutation fuzzer for the ports that read bytes from outside: images, fonts, D-Bus messages. A target
/// is given each seed and then mutations of them until the time is up. It may refuse an input with
/// <see cref="InvalidDataException"/>; any other exception, an input that takes too long or one that allocates too
/// much is a failure, and the input is saved to replay. The mutations follow from <c>seed</c> alone, so a run of
/// the same number of inputs is the same run. <c>CUSHTY_FUZZ_SECONDS</c> and <c>CUSHTY_FUZZ_SEED</c> in the
/// environment replace a test's budget and seed, for a long run.
/// </summary>
internal static class Fuzz
{
    public delegate void Target(ReadOnlySpan<byte> input);

    /// <summary>What one input may take before it counts as a hang or a bomb.</summary>
    public readonly record struct Limits(TimeSpan Time, long AllocatedBytes)
    {
        public static Limits Default => new(TimeSpan.FromSeconds(2), 256L << 20);
    }

    public static string FailureDir => Path.Combine(AppContext.BaseDirectory, "fuzz-failures");

    public static FuzzResult Run(
        string name, Target target, IReadOnlyList<byte[]> seeds, TimeSpan budget,
        int seed = 1, Limits? limits = null)
    {
        if (seeds.Count == 0)
        {
            throw new ArgumentException("A fuzz run needs at least one seed input.", nameof(seeds));
        }

        // A long run before a release stretches the budget and picks other mutations without editing a test.
        bool stretched = int.TryParse(Environment.GetEnvironmentVariable("CUSHTY_FUZZ_SECONDS"), out int seconds);
        if (stretched)
        {
            budget = TimeSpan.FromSeconds(seconds);
        }

        if (int.TryParse(Environment.GetEnvironmentVariable("CUSHTY_FUZZ_SEED"), out int chosenSeed))
        {
            seed = chosenSeed;
        }

        FuzzResult result = RunFor(name, target, seeds, budget, seed, limits ?? Limits.Default);
        if (stretched)
        {
            // A long run's count is kept beside the exe, where the test's own output doesn't reach.
            string line = $"{name} seed {seed}: {result.Inputs} inputs, {result.Problem ?? "passed"}\n";
            File.AppendAllText(Path.Combine(AppContext.BaseDirectory, "fuzz-runs.log"), line);
        }

        return result;
    }

    private static FuzzResult RunFor(
        string name, Target target, IReadOnlyList<byte[]> seeds, TimeSpan budget, int seed, Limits allowed)
    {
        var random = new Random(seed);
        var clock = Stopwatch.StartNew();
        int inputs = 0;

        foreach (byte[] input in seeds)
        {
            inputs++;
            if (Try(target, input, allowed) is { } problem)
            {
                return Failed(name, inputs, problem, input);
            }
        }

        while (clock.Elapsed < budget)
        {
            byte[] input = Mutate(seeds, random);
            inputs++;
            if (Try(target, input, allowed) is { } problem)
            {
                return Failed(name, inputs, problem, input);
            }
        }

        return new FuzzResult(inputs, null, null, null);
    }

    private static string? Try(Target target, byte[] input, Limits allowed)
    {
        long allocatedBefore = GC.GetAllocatedBytesForCurrentThread();
        long started = Stopwatch.GetTimestamp();
        try
        {
            target(input);
        }
        catch (InvalidDataException)
        {
            // The target's way of refusing an input.
        }
        catch (Exception exception)
        {
            return $"{exception.GetType().Name}: {exception.Message}";
        }

        TimeSpan took = Stopwatch.GetElapsedTime(started);
        if (took > allowed.Time)
        {
            return $"an input of {input.Length} bytes took {took.TotalSeconds:0.00} s";
        }

        long allocated = GC.GetAllocatedBytesForCurrentThread() - allocatedBefore;
        if (allocated > allowed.AllocatedBytes)
        {
            return $"an input of {input.Length} bytes allocated {allocated:N0} B";
        }

        return null;
    }

    private static FuzzResult Failed(string name, int inputs, string problem, byte[] input)
    {
        Directory.CreateDirectory(FailureDir);
        string start = Convert.ToHexString(input.AsSpan(0, Math.Min(8, input.Length)));
        string path = Path.Combine(FailureDir, $"{name}-{start}-{input.Length}.bin");
        File.WriteAllBytes(path, input);
        return new FuzzResult(inputs, problem, input, path);
    }

    // The values a length, count or offset most often goes wrong at.
    private static ReadOnlySpan<uint> Edges =>
        [0, 1, 0x7F, 0x80, 0xFF, 0x7FFF, 0x8000, 0xFFFF, 0x7FFFFFFF, 0x80000000, 0xFFFFFFFF];

    private const int OneByteEdges = 5;
    private const int TwoByteEdges = 8;

    private static byte[] Mutate(IReadOnlyList<byte[]> seeds, Random random)
    {
        byte[] input = (byte[])seeds[random.Next(seeds.Count)].Clone();
        int changes = 1 + random.Next(4);
        for (int change = 0; change < changes; change++)
        {
            input = MutateOnce(input, seeds, random);
        }

        return input;
    }

    private static byte[] MutateOnce(byte[] input, IReadOnlyList<byte[]> seeds, Random random)
    {
        if (input.Length == 0)
        {
            return [(byte)random.Next(256)];
        }

        int at = random.Next(input.Length);
        switch (random.Next(8))
        {
            case 0: // flip a bit
                input[at] ^= (byte)(1 << random.Next(8));
                return input;

            case 1: // any byte
                input[at] = (byte)random.Next(256);
                return input;

            case 2: // an edge value in one byte
                input[at] = (byte)Edges[random.Next(OneByteEdges)];
                return input;

            case 3: // an edge value in two bytes, either order
                if (at + 2 <= input.Length)
                {
                    ushort edge = (ushort)Edges[random.Next(TwoByteEdges)];
                    Span<byte> field = input.AsSpan(at, 2);
                    if (random.Next(2) == 0)
                    {
                        BinaryPrimitives.WriteUInt16BigEndian(field, edge);
                    }
                    else
                    {
                        BinaryPrimitives.WriteUInt16LittleEndian(field, edge);
                    }
                }

                return input;

            case 4: // an edge value in four bytes, either order
                if (at + 4 <= input.Length)
                {
                    uint edge = Edges[random.Next(Edges.Length)];
                    Span<byte> field = input.AsSpan(at, 4);
                    if (random.Next(2) == 0)
                    {
                        BinaryPrimitives.WriteUInt32BigEndian(field, edge);
                    }
                    else
                    {
                        BinaryPrimitives.WriteUInt32LittleEndian(field, edge);
                    }
                }

                return input;

            case 5: // cut the end off
                return input[..at];

            case 6: // take a piece out
                {
                    int length = Math.Min(1 + random.Next(16), input.Length - at);
                    return [.. input.AsSpan(0, at), .. input.AsSpan(at + length)];
                }

            default: // put a piece of a seed in
                {
                    byte[] other = seeds[random.Next(seeds.Count)];
                    if (other.Length == 0)
                    {
                        return input;
                    }

                    int from = random.Next(other.Length);
                    int length = Math.Min(1 + random.Next(32), other.Length - from);
                    return [.. input.AsSpan(0, at), .. other.AsSpan(from, length), .. input.AsSpan(at)];
                }
        }
    }
}
