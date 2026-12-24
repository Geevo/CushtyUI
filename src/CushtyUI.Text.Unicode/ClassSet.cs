namespace CushtyUI.Text.Unicode;

/// <summary>
/// A set of character classes held as the bits of a <see cref="ulong"/>, one bit a class. Every class enum here has
/// fewer than 64 values, and the shift takes its count modulo 64, so a "no character" of 0xFF reads bit 63, which no
/// set holds. A test of one is small enough for the compiler to inline in a per-character loop on its own, where a
/// chain of comparisons (<c>is A or B or C</c>) is not, and stays a call under NativeAOT.
/// </summary>
internal static class ClassSet
{
    internal static bool Has(ulong set, int value)
    {
        return ((set >> value) & 1) != 0;
    }
}
