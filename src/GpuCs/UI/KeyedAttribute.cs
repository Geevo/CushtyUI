namespace GpuCs.UI;

/// <summary>
/// Marks a call that keys the element it makes from its own arguments (<see cref="Ui{TMsg}.TableRow"/> by its row),
/// so the analyzer's GPUCS004 doesn't ask for a <c>Key()</c> when it is made in a loop. For a helper of your own that
/// makes and keys one element, put it on the helper.
/// </summary>
[AttributeUsage(AttributeTargets.Method, Inherited = false)]
public sealed class KeyedAttribute : Attribute;
