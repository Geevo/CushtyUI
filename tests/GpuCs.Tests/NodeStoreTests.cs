using GpuCs.UI;

namespace GpuCs.Tests;

/// <summary>What few elements have: kept only for them.</summary>
public class NodeStoreTests
{
    [Test]
    public async Task OnlyAnElementThatHasOneTakesAPlace()
    {
        var store = new NodeStore<int>();
        store.Resize(4096);
        store.Set(7, 70);
        store.Set(4000, 40);
        store.Of(4000)++;
        await Assert.That((store[7], store[4000], store[8])).IsEqualTo((70, 41, 0));
        await Assert.That((store.Count, store.Capacity)).IsEqualTo((2, 16));

        store.Drop(7);
        store.Drop(7);
        await Assert.That((store[7], store.Count)).IsEqualTo((0, 1));
        store.Set(9, 90);
        await Assert.That((store[7], store[9], store[4000])).IsEqualTo((0, 90, 41));
    }

    [Test]
    public async Task ShrunkItLetsGoOfThePlacesPastTheEndAndKeepsTheRest()
    {
        var store = new NodeStore<int>();
        store.Resize(4096);
        for (int node = 0; node < 4096; node++)
        {
            store.Set(node, node);
        }

        for (int node = 3; node < 256; node++)
        {
            store.Drop(node);
        }

        store.Resize(256);
        await Assert.That((store.Count, store.Capacity)).IsEqualTo((3, 16));
        await Assert.That((store[1], store[2], store[3])).IsEqualTo((1, 2, 0));
        store.Set(200, 5);
        await Assert.That((store[2], store[200])).IsEqualTo((2, 5));
    }
}
