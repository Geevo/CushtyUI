namespace CushtyUI.Hosting.Filming;

/// <summary>How the pointer and the camera set off and arrive.</summary>
internal static class Ease
{
    /// <summary>From 0 to 1, slow at both ends, with no jolt where it starts or stops.</summary>
    public static float InOut(float along)
    {
        along = Math.Clamp(along, 0, 1);
        return along * along * along * ((along * ((along * 6) - 15)) + 10);
    }
}
