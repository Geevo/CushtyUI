namespace GpuCs.UI;

/// <summary>
/// A <see cref="UiApp{TMsg}"/> with bare-call shorthands forwarded to <see cref="UiApp{TMsg}.CurrentUi"/> for
/// <c>GpuCs.Components</c> widgets.
/// </summary>
public abstract partial class ComponentApp<TMsg> : UiApp<TMsg> where TMsg : struct
{
}

/// <summary>
/// A <see cref="UiApp"/> using <see cref="Command"/> with bare-call shorthands for <c>GpuCs.Components</c> widgets.
/// </summary>
public abstract partial class ComponentApp : UiApp
{
}
