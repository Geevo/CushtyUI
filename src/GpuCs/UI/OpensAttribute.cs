namespace GpuCs.UI;

/// <summary>
/// Marks a call that opens the element it makes, so what follows goes in it until its <c>using</c> ends
/// (<see cref="Ui{TMsg}.Row"/>, a Card, a Table). The analyzer's GPUCS008 finds a <c>using</c> round a call that
/// doesn't open, such as a Box, whose children would go in its parent, and GPUCS009 one that opens with no
/// <c>using</c> to close it. For a helper of your own that returns an element still open, put it on the helper.
/// </summary>
[AttributeUsage(AttributeTargets.Method, Inherited = false)]
public sealed class OpensAttribute : Attribute;
