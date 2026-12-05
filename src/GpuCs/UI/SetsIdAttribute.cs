namespace GpuCs.UI;

/// <summary>
/// Marks a call that gives the element it makes an id from its own arguments (<see cref="Ui{TMsg}.TableRow"/> by its
/// row), so the analyzer's GPUCS004 doesn't ask for an <c>Id()</c> when it is made in a loop. For a helper of your own
/// that makes one element and gives it an id, put it on the helper.
/// </summary>
[AttributeUsage(AttributeTargets.Method, Inherited = false)]
public sealed class SetsIdAttribute : Attribute;
