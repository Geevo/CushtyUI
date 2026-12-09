namespace GpuCs.UI;

/// <summary>
/// A <see cref="UiView{TMsg}"/> with bare-call shorthands forwarded to <see cref="UiView{TMsg}.CurrentUi"/> for
/// <c>GpuCs.Components</c> widgets.
/// </summary>
public abstract partial class ComponentView<TMsg> : UiView<TMsg> where TMsg : struct
{
}

/// <summary>
/// A <see cref="UiView"/> using <see cref="Command"/> with bare-call shorthands for <c>GpuCs.Components</c> widgets.
/// </summary>
public abstract partial class ComponentView : UiView
{
}
