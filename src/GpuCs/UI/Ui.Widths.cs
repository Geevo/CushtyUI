using System.Numerics;

namespace GpuCs.UI;

// Container queries: a container asked whether it's narrower than a width answers from the width it was last laid
// out at. The tree describes the window again where the layout that follows crosses one (WidthQueriesStale).
public sealed partial class Ui<TMsg>
{
    /// <summary>
    /// The answers this pass's <see cref="Element{TMsg}.Below"/> calls gave, mixed together: the headless script's
    /// <c>sweep</c> resizes the window until it changes, to find where a container's layout does.
    /// </summary>
    internal long ContainerAnswers { get; private set; }

    /// <summary>How many <see cref="Element{TMsg}.Below"/> calls this pass made.</summary>
    internal int ContainerQueries { get; private set; }

    internal bool ElementBelow(int index, float width)
    {
        if (_depth <= 1 || _stack[_depth - 1] != index)
        {
            throw new InvalidOperationException(
                "Below on an element is for a container open as it's made (a Row, Column, Card or the like in a "
                + "using): ask inside its using. For the window's width, ui.Below.");
        }

        ref ElementDesc<TMsg> desc = ref Items[index];
        // Its key may have been chained since it opened: its path as the tree will know it.
        desc.Path = ElementPath.Mix(Items[_stack[_depth - 2]].Path, desc.HasKey ? desc.Key : desc.Position);
        if (desc.WidthAskCount == 0)
        {
            float laidOut = Windows?.LaidOutWidth(desc.Path) ?? float.NaN;
            desc.WidthAnswered = float.IsNaN(laidOut) ? Width : laidOut;
        }

        if (desc.WidthAskCount < 4)
        {
            desc.WidthAsks[desc.WidthAskCount++] = width;
        }

        bool below = desc.WidthAnswered < width;
        ContainerQueries++;
        ContainerAnswers = ElementPath.Mix(ContainerAnswers, (desc.Path * 31) + (below ? 1 : 0));
        return below;
    }
}
