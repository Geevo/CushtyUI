namespace GpuCs.UI;

/// <summary>How much of a window moves on its own (see <see cref="ElementTree{TMsg}.Motion"/>).</summary>
public enum MotionMode : byte
{
    /// <summary>Every change to bounds or paint springs, and a theme change fades. The default.</summary>
    Full,
    /// <summary>Only elements with <c>Animate</c> move; a theme change switches in one frame.</summary>
    Off,
}
