using CushtyUI.Rendering;

namespace CushtyUI.Platform.Pacing;

/// <summary>
/// <c>CUSHTY_PACING</c>, read here for the renderer and the frame pacers both. Read apart, <c>FIFO</c> in capitals gave
/// the renderer its mode and left the pacing on, which presents in another.
/// </summary>
internal static class PacingSetting
{
    /// <summary>The mode the variable names, or null where it isn't set or names none.</summary>
    public static readonly PresentPacing? Named = Parse(Environment.GetEnvironmentVariable("CUSHTY_PACING"));

    /// <summary>Whether frames start as soon as they can: only <c>fifo</c> asks for that by name.</summary>
    public static bool PacingDisabled => Named == PresentPacing.Fifo;

    internal static PresentPacing? Parse(string? value) =>
        Enum.TryParse(value, ignoreCase: true, out PresentPacing pacing) ? pacing : null;
}
