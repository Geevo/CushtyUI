namespace CushtyUI;

/// <summary>
/// Marks a call that opens the container it makes, so what follows goes in it until its <c>using</c> ends
/// (<see cref="Ui{TMsg}.Row"/>, a Card, a Table). Such a call returns a <see cref="Container{TMsg}"/>, the only type
/// a <c>using</c> takes; the analyzer's CUSHTY009 finds one made with no <c>using</c> to close it. For a helper of
/// your own that returns a container still open, put it on the helper.
/// </summary>
[AttributeUsage(AttributeTargets.Method, Inherited = false)]
public sealed class OpensAttribute : Attribute;
