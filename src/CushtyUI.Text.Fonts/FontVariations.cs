namespace CushtyUI.Text.Fonts;

/// <summary>
/// What a variable face varies along and the points in it the font names, as FreeType's FT_Get_MM_Var gives them.
/// </summary>
public sealed class FontVariations
{
    internal FontVariations(FontVariationAxis[] axes, FontNamedInstance[] namedInstances)
    {
        Axes = axes;
        NamedInstances = namedInstances;
    }

    /// <summary>The axes, in fvar's order, which is the order coordinates are given in.</summary>
    public IReadOnlyList<FontVariationAxis> Axes { get; }

    /// <summary>The named instances, the default one last where fvar leaves it out.</summary>
    public IReadOnlyList<FontNamedInstance> NamedInstances { get; }
}

/// <summary>
/// One axis a variable font varies along, from its fvar table, as FreeType's FT_Var_Axis gives it: values in design
/// units as 16.16 fixed point. An axis whose default lies outside its range has the default for its range, as in
/// FreeType, so it doesn't vary.
/// </summary>
/// <param name="Tag">The axis's four letters as a big-endian number: 'wght' is 0x77676874.</param>
/// <param name="Minimum">The least value, 16.16.</param>
/// <param name="Default">The value the font's own outlines are drawn at, 16.16.</param>
/// <param name="Maximum">The greatest value, 16.16.</param>
/// <param name="NameId">The name table's id for the axis's name.</param>
/// <param name="Flags">fvar's flags for the axis: bit 0 set for one to hide from users.</param>
public readonly record struct FontVariationAxis(
    uint Tag, long Minimum, long Default, long Maximum, ushort NameId, ushort Flags);

/// <summary>
/// A named instance of a variable font, as FreeType's FT_Var_Named_Style gives it: a point in the design space with
/// names for it. FreeType lists the default instance too, made up where fvar leaves it out.
/// </summary>
public sealed class FontNamedInstance
{
    internal FontNamedInstance(ushort styleNameId, ushort postScriptNameId, long[] coordinates)
    {
        StyleNameId = styleNameId;
        PostScriptNameId = postScriptNameId;
        Coordinates = coordinates;
    }

    /// <summary>The name table's id for the instance's style name.</summary>
    public ushort StyleNameId { get; }

    /// <summary>The name table's id for its PostScript name, 0xFFFF where fvar gives none.</summary>
    public ushort PostScriptNameId { get; }

    /// <summary>Its design coordinates, one for each axis, 16.16.</summary>
    public IReadOnlyList<long> Coordinates { get; }
}
