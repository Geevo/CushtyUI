namespace GpuCs.UI;

// A render asks the tree for the rows near the view, and Sections knows them.
internal sealed partial class ElementTree<TMsg>
{
    private readonly Sections _sections;

    VirtualWindow IVirtualWindows.SectionRows(
        long path, ReadOnlySpan<long> keys, float gap, float viewportGuess, out float above, out float below) =>
        _sections.Rows(path, keys, gap, viewportGuess, out above, out below);
}
