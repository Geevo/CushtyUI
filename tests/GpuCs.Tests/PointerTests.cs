using GpuCs.UI;

namespace GpuCs.Tests;

/// <summary>What the pointer is over and what it pressed, with no tree round it.</summary>
public class PointerTests
{
    private const int Root = 0;
    private const int Menu = 1;
    private const int Item = 2;
    private const int Beside = 3;

    // A root with a menu that has an item, and an element beside the menu.
    private static (Pointer Pointer, Nodes Nodes, int[] Ids) Of()
    {
        var nodes = new Nodes();
        int root = nodes.Add(-1, 1);
        int menu = nodes.Add(root, 2);
        int item = nodes.Add(menu, 3);
        int beside = nodes.Add(root, 4);
        return (new Pointer(nodes), nodes, [root, menu, item, beside]);
    }

    [Test]
    public async Task TheHoverIsPassedOnlyFromOneElementToAnother()
    {
        (Pointer pointer, _, int[] ids) = Of();

        bool came = pointer.MoveTo(ids[Item], ids[Item], still: false, out int left);

        await Assert.That(came).IsTrue();
        await Assert.That(left).IsEqualTo(-1);
        await Assert.That(pointer.HoverPassed).IsFalse();
        await Assert.That(pointer.IsIn(ids[Menu])).IsTrue();

        bool again = pointer.MoveTo(ids[Menu], ids[Item], still: false, out _);

        await Assert.That(again).IsFalse();
        await Assert.That(pointer.Hit).IsEqualTo(ids[Menu]);

        pointer.MoveTo(ids[Beside], ids[Beside], still: false, out left);

        await Assert.That(left).IsEqualTo(ids[Item]);
        await Assert.That(pointer.HoverPassed).IsTrue();

        pointer.MoveTo(-1, -1, still: false, out _);

        await Assert.That(pointer.HoverPassed).IsFalse();
        await Assert.That(pointer.IsIn(ids[Root])).IsFalse();
    }

    [Test]
    public async Task AHoverAKeyClearedComesBackWhenThePointerMoves()
    {
        (Pointer pointer, _, int[] ids) = Of();
        pointer.MoveTo(ids[Item], ids[Item], still: false, out _);

        await Assert.That(pointer.Still(ids[Beside])).IsEqualTo(-1);
        await Assert.That(pointer.Still(ids[Menu])).IsEqualTo(ids[Item]);
        await Assert.That(pointer.Hovered).IsEqualTo(-1);

        bool scrolled = pointer.MoveTo(ids[Item], ids[Item], still: true, out _);

        await Assert.That(scrolled).IsFalse();

        bool moved = pointer.MoveTo(ids[Item], ids[Item], still: false, out _);

        await Assert.That(moved).IsTrue();
        await Assert.That(pointer.Hovered).IsEqualTo(ids[Item]);
    }

    [Test]
    public async Task AHoverAKeyClearedComesBackWhereSomethingElseIsUnderThePointer()
    {
        (Pointer pointer, _, int[] ids) = Of();
        pointer.MoveTo(ids[Item], ids[Item], still: false, out _);
        pointer.Still(ids[Menu]);

        pointer.MoveTo(ids[Beside], ids[Beside], still: true, out _);

        await Assert.That(pointer.Hovered).IsEqualTo(ids[Beside]);

        pointer.MoveTo(ids[Item], ids[Item], still: true, out _);

        await Assert.That(pointer.Hovered).IsEqualTo(ids[Item]);
    }

    [Test]
    public async Task APressIsTakenOnlyUntilItsRelease()
    {
        (Pointer pointer, _, int[] ids) = Of();

        pointer.Press(ids[Item], ids[Menu]);

        await Assert.That(pointer.Pressed).IsEqualTo(ids[Menu]);
        await Assert.That(pointer.LastPress).IsEqualTo(ids[Item]);
        await Assert.That(pointer.IsPressTaken).IsFalse();

        pointer.Hold(ids[Menu], taken: true);

        await Assert.That(pointer.IsPressTaken).IsTrue();
        await Assert.That(pointer.Release()).IsEqualTo(ids[Menu]);
        await Assert.That(pointer.IsPressTaken).IsFalse();
        await Assert.That(pointer.Release()).IsEqualTo(-1);
        await Assert.That(pointer.LastPress).IsEqualTo(ids[Item]);
    }

    [Test]
    public async Task AnElementThatGoesIsForgottenAndItsParentIsWhereThePressWas()
    {
        (Pointer pointer, _, int[] ids) = Of();
        int item = ids[Item];
        pointer.MoveTo(item, item, still: false, out _);
        pointer.Reveal(item, out _);
        pointer.TooltipOwner = item;
        pointer.Press(item, item);

        pointer.Forget(item);

        int[] kept = [pointer.Hovered, pointer.Hit, pointer.RevealGroup, pointer.TooltipOwner, pointer.Pressed];
        await Assert.That(kept.All(node => node == -1)).IsTrue();
        await Assert.That(pointer.LastPress).IsEqualTo(ids[Menu]);

        pointer.Reveal(ids[Beside], out int left);

        await Assert.That(left).IsEqualTo(-1);
        await Assert.That(pointer.RevealPassed).IsFalse();
    }
}
