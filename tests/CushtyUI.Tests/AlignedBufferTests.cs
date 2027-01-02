using System.Runtime.CompilerServices;
using CushtyUI.Collections;
using CushtyUI.Scene;

namespace CushtyUI.Tests;

public class AlignedBufferTests
{
    [Test]
    public async Task ItStartsOnACacheLineWhateverItsSize()
    {
        // Each size leaves the next buffer another place to start: an array's own is now and then right by chance.
        for (int length = 1; length <= 64; length++)
        {
            var buffer = new AlignedBuffer<double>(length);
            await Assert.That(StartOf(buffer.AsSpan(0, length)) % AlignedBuffer<double>.Alignment).IsEqualTo(0);
        }
    }

    [Test]
    public async Task ItKeepsItsItemsAsItGrows()
    {
        var buffer = new AlignedBuffer<int>(3);
        for (int i = 0; i < 1000; i++)
        {
            if (i == buffer.Length)
            {
                buffer.Resize(buffer.Length * 2);
            }

            buffer[i] = i;
        }

        bool kept = buffer.AsSpan(0, 1000).SequenceEqual([.. Enumerable.Range(0, 1000)]);
        await Assert.That(kept).IsTrue();
        await Assert.That(StartOf(buffer.AsSpan(0, 1000)) % AlignedBuffer<int>.Alignment).IsEqualTo(0);
    }

    [Test]
    public async Task APlaceOutsideItIsRefused()
    {
        var buffer = new AlignedBuffer<int>(4);
        await Assert.That(() => buffer[4] = 1).Throws<IndexOutOfRangeException>();
        await Assert.That(() => buffer[-1] = 1).Throws<IndexOutOfRangeException>();
        await Assert.That(() => buffer.AsSpan(2, 3).Length).Throws<ArgumentOutOfRangeException>();
    }

    [Test]
    public async Task AScenesQuadsStartOnACacheLineAtEverySize()
    {
        var scene = new Scene.Scene();
        for (int quads = 1; quads <= 5000; quads++)
        {
            scene.AddQuad();
            if (quads == scene.Capacity)
            {
                await Assert.That(StartOf(scene.Quads) % AlignedBuffer<QuadPrimitive>.Alignment).IsEqualTo(0);
            }
        }
    }

    private static unsafe long StartOf<T>(ReadOnlySpan<T> items) where T : unmanaged =>
        (long)Unsafe.AsPointer(ref Unsafe.AsRef(in items[0]));
}
