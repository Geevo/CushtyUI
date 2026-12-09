namespace GpuCs.UI;

/// <summary>
/// Marks a setter that, given false or null, leaves the element as if it hadn't been called:
/// <c>.Center(centred)</c>, <c>.Fill(tint)</c> with a <c>ColorF?</c>. GPUCS010 suggests one of these in place of an
/// <c>if</c> round the setter. A setter whose false says something of its own (<c>Wrap(false)</c> on a paragraph,
/// <c>Shrink(false)</c>, <c>FocusRing(false)</c>) isn't marked.
/// </summary>
[AttributeUsage(AttributeTargets.Method, Inherited = false)]
public sealed class SetsNothingForNoneAttribute : Attribute;
