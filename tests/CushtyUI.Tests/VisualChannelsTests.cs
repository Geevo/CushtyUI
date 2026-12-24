using CushtyUI.Compositing;
using CushtyUI.Motion;

namespace CushtyUI.Tests;

/// <summary>The animated values of the window's visuals: a number while still, a spring while moving.</summary>
public class VisualChannelsTests
{
    private const int Fade = 9;
    private static readonly SpringSpec Spring = new(0.2);

    private static VisualChannels Store() => new([.. Enumerable.Repeat(0.001, VisualChannels.Count)]);

    [Test]
    public async Task OnlyAVisualThatMovesHasSprings()
    {
        VisualChannels store = Store();
        int still = store.Take(), moving = store.Take();
        store[still][Fade].Snap(1);
        store[still][Fade].AnimateTo(1, Spring, 0); // already there
        store[moving][Fade].AnimateTo(1, Spring, 0);
        await Assert.That(store.Moving).IsEqualTo(1);
        await Assert.That(store[still][Fade].Value(0)).IsEqualTo(1);
        await Assert.That(store[moving][Fade].IsActive).IsTrue();

        int active = store.Update(moving, 0.05, out uint moved);
        await Assert.That((active, moved)).IsEqualTo((1, 1u << Fade));

        store.Update(moving, 10, out _);
        await Assert.That(store.Moving).IsEqualTo(0);
        await Assert.That(store[moving][Fade].Value(10)).IsEqualTo(1);
    }

    // As a spring by itself: turned round on its way, and the rest of its visual left alone.
    [Test]
    public async Task ItMovesAsASpringDoes()
    {
        VisualChannels store = Store();
        int slot = store.Take();
        store[slot][0].Snap(5);
        var alone = new SpringTrack(0);
        alone.AnimateTo(1, Spring, 0);
        store[slot][Fade].AnimateTo(1, Spring, 0);
        alone.AnimateTo(-1, Spring, 0.07);
        store[slot][Fade].AnimateTo(-1, Spring, 0.07);
        store[slot][Fade].Shift(3);
        alone.Shift(3);
        await Assert.That(store[slot][Fade].Value(0.11)).IsEqualTo(alone.Value(0.11));
        await Assert.That(store[slot][0].Value(0.11)).IsEqualTo(5);
    }

    [Test]
    public async Task ASlotGivenBackTakesItsSpringsWithItAndStartsAtNothing()
    {
        VisualChannels store = Store();
        int slot = store.Take();
        store[slot][Fade].AnimateTo(1, Spring, 0);
        store.Free(slot);
        await Assert.That(store.Moving).IsEqualTo(0);
        await Assert.That(store.Take()).IsEqualTo(slot);
        await Assert.That(store[slot][Fade].Value(0.1)).IsEqualTo(0);
    }

    [Test]
    public async Task TrimmedItKeepsWhatIsStillAndWhatMoves()
    {
        VisualChannels store = Store();
        int[] slots = [.. Enumerable.Range(0, 1000).Select(_ => store.Take())];
        foreach (int slot in slots)
        {
            store[slot][0].Snap(slot);
            store[slot][Fade].AnimateTo(1, Spring, 0);
        }

        double halfway = store[slots[900]][Fade].Value(0.05);
        int[] kept = [slots[3], slots[900]];
        foreach (int slot in slots.Except(kept))
        {
            store.Free(slot);
        }

        store.TrimSprings();
        await Assert.That(store.HoldsTooMany(kept.Length)).IsTrue();
        store.Trim(kept.Length, index => kept[index]);
        await Assert.That((store.Capacity, store.SpringCapacity, store.Moving)).IsEqualTo((64, 16, 2));
        await Assert.That(store[1][0].Value(0)).IsEqualTo(900);
        await Assert.That(store[1][Fade].Value(0.05)).IsEqualTo(halfway);
    }
}
