using System.Text;
using GpuCs.Diagnostics;

namespace GpuCs.Tests;

// The render thread's traces (GPUCS_TRACE_ALLOC, GPUCS_LAT_TRACE, GPUCS_TRACE_RESIZE, the live stats line) were
// written to the standard output from the thread that draws, so a terminal or a pipe slow to read held the frame up
// for as long as it took, and one that stopped reading stopped the window. They go through TraceWriter, whose own
// thread writes them out.
public class TraceWriterTests
{
    [Test]
    public async Task WritingALineDoesntWaitForTheOutput()
    {
        using var output = new StuckStream();
        var writer = new TraceWriter(output, 64 * 1024);
        var expected = new StringBuilder();
        Task writing = Task.Run(() =>
        {
            for (int i = 0; i < 200; i++)
            {
                string line = $"[alloc] frame {i}: 48 B";
                writer.WriteLine(line);
                expected.Append(line).Append('\n');
            }
        });

        // The output reads nothing until it's let go: written in place, the first line would wait on it.
        bool returned = writing.Wait(TimeSpan.FromSeconds(5));
        output.Release();
        await Assert.That(returned).IsTrue();
        await Assert.That(writer.Flush(TimeSpan.FromSeconds(5))).IsTrue();
        await Assert.That(output.Text).IsEqualTo(expected.ToString());
        await Assert.That(writer.DroppedLines).IsEqualTo(0);
    }

    [Test]
    public async Task WhatDoesntFitWhileTheOutputIsStuckIsDroppedAndCounted()
    {
        using var output = new StuckStream();
        var writer = new TraceWriter(output, 1024);
        for (int i = 0; i < 100; i++)
        {
            writer.WriteLine($"line {i:D3} of the trace"); // 21 bytes with its break: 48 fit in the ring
        }

        output.Release();
        await Assert.That(writer.Flush(TimeSpan.FromSeconds(5))).IsTrue();
        string[] lines = output.Text.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        // The lines that fit, in order, then what was dropped: one notice, or two when the writing thread started
        // only after lines were being dropped and took the first of them with the first range it wrote.
        int kept = 0;
        while (kept < lines.Length && lines[kept] == $"line {kept:D3} of the trace")
        {
            kept++;
        }

        int noticed = 0;
        foreach (string notice in lines[kept..])
        {
            string count = notice.Replace("[gpu-cs] ", "").Replace(" trace lines dropped", "");
            await Assert.That(int.TryParse(count, out int dropped)).IsTrue().Because(notice);
            noticed += dropped;
        }

        await Assert.That(writer.DroppedLines).IsGreaterThan(0);
        await Assert.That(kept + writer.DroppedLines).IsEqualTo(100);
        await Assert.That(noticed).IsEqualTo(writer.DroppedLines);
        await Assert.That(lines.Length - kept).IsBetween(1, 2);

        // Once it catches up, lines go out again.
        writer.WriteLine("after");
        await Assert.That(writer.Flush(TimeSpan.FromSeconds(5))).IsTrue();
        await Assert.That(output.Text).EndsWith("dropped\nafter\n");
    }

    // An output its owner disposed, as a test's stream is at its end with lines waiting, is let go as a closed pipe
    // is: the writing thread's ObjectDisposedException was unhandled and ended the process.
    [Test]
    public async Task AnOutputDisposedUnderTheWriterEndsNeitherItNorTheProcess()
    {
        var output = new MemoryStream();
        var writer = new TraceWriter(output, 64 * 1024);
        output.Dispose();
        writer.WriteLine("lost");
        await Assert.That(writer.Flush(TimeSpan.FromSeconds(5))).IsTrue();
        writer.WriteLine("also lost");
        await Assert.That(writer.Flush(TimeSpan.FromSeconds(5))).IsTrue();
    }

    [Test, NotInParallel] // allocation counters
    public async Task CopyingTheStatsLineInAllocatesNothing()
    {
        using var output = new MemoryStream();
        var writer = new TraceWriter(output, 64 * 1024);
        var line = new StringBuilder("[frames]  120 in  1.00s ( 120.0 fps) | cpu 0.41 ms | -> idle\n");
        for (int i = 0; i < 10; i++)
        {
            writer.Write(line);
        }

        await Assert.That(writer.Flush(TimeSpan.FromSeconds(5))).IsTrue();
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 100; i++)
        {
            writer.Write(line);
        }

        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        await Assert.That(allocated).IsEqualTo(0);
    }

    // The render loop and the resize trace write their lines through the writer, not to the console.
    [Test]
    public async Task TheRenderLoopsTracesGoThroughTheWriter()
    {
        string? root = AppContext.BaseDirectory;
        while (root != null && !File.Exists(Path.Combine(root, "GpuCs.slnx")))
        {
            root = Path.GetDirectoryName(root);
        }

        if (root == null)
        {
            Skip.Test("not run from the repository");
        }

        string[] files = ["src/GpuCs.Hosting/RenderLoop.cs", "src/GpuCs.Core/Diagnostics/ResizeTrace.cs"];
        foreach (string file in files)
        {
            string source = File.ReadAllText(Path.Combine(root, file));
            await Assert.That(source).DoesNotContain("Console.WriteLine(").Because(file);
            await Assert.That(source).DoesNotContain("OpenStandardOutput").Because(file);
        }
    }

    // A stream that takes nothing until it's let go, as a terminal or pipe whose reader has stopped.
    private sealed class StuckStream : Stream
    {
        private readonly ManualResetEventSlim _released = new(false);
        private readonly MemoryStream _taken = new();

        public string Text
        {
            get
            {
                lock (_taken)
                {
                    return Encoding.UTF8.GetString(_taken.ToArray());
                }
            }
        }

        public override bool CanRead => false;

        public override bool CanSeek => false;

        public override bool CanWrite => true;

        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public void Release() => _released.Set();

        public override void Write(byte[] buffer, int offset, int count)
        {
            _released.Wait();
            lock (_taken)
            {
                _taken.Write(buffer, offset, count);
            }
        }

        public override void Flush()
        {
        }

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            _released.Set();
            _released.Dispose();
            base.Dispose(disposing);
        }
    }
}
