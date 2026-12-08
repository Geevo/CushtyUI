using GpuCs.UI;

namespace GpuCs.Desktop;

/// <summary>
/// Base class for a view (widget, dialog, or page) in a <see cref="UiApp"/> whose messages are <see cref="Command"/>s.
/// </summary>
public abstract partial class UiView : UiView<Command>
{
}
