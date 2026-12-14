# GpuCs.Platform

Written by `dotnet run --project eng/ApiDocs` from the libraries' doc comments: change a comment, not this.

- [DragOutActions](GpuCs.Platform.DragOutActions.md), enum: What a drag out of the window may do with what it carries: the target picks one.
- [DragOutData](GpuCs.Platform.DragOutData.md), record: What a drag out of the window to another app carries: files, as a file manager's drag does, and text.
- [DragOutResult](GpuCs.Platform.DragOutResult.md), enum: How a drag out of the window ended.
- [FileDialog](GpuCs.Platform.FileDialog.md), record: What a native file dialog asks for.
- [FileDialogKind](GpuCs.Platform.FileDialogKind.md), enum
- [FileDialogResult](GpuCs.Platform.FileDialogResult.md), record: What the user picked in a file dialog.
- [FileFilter](GpuCs.Platform.FileFilter.md), readonly struct: A filter in an open or save dialog: a name and file extensions separated by ';' ("png;jpg"), or "*".
- [FrameEdge](GpuCs.Platform.FrameEdge.md), enum: Which edge of a window a press resizes it from.
- [FrameShadow](GpuCs.Platform.FrameShadow.md), readonly struct: One layer of a window's shadow, as CSS's box-shadow has it: an offset, a blur (as a standard deviation), a spread and the alpha of `FrameStyle.ShadowColor`.
- [FrameStyle](GpuCs.Platform.FrameStyle.md), sealed class: How a window that draws its own frame (`WindowFrame.Custom`) looks and is taken round its edge, copied from the desktop's own windows so it sits among them as one of theirs: its shadow, active and inactive, its corners, its outline and how far outside its edge a press resizes it.
- [IFileDialogHost](GpuCs.Platform.IFileDialogHost.md), interface: Native file dialogs.
- [ITextInputHost](GpuCs.Platform.ITextInputHost.md), interface: Text input services of the window (main thread): IME on/off, where the IME's candidate window goes, and the clipboard.
- [IWindowControls](GpuCs.Platform.IWindowControls.md), interface: What a window can be asked to do by the controls an app draws in place of the system's frame (main thread).
- [KeyChord](GpuCs.Platform.KeyChord.md), readonly struct: A key with modifiers, for `Shortcut(...)`: "Ctrl+S" is `new KeyChord(Keys.S, KeyModifiers.Ctrl)`.
- [KeyModifiers](GpuCs.Platform.KeyModifiers.md), enum
- [Keys](GpuCs.Platform.Keys.md), static class: Well-known key codes (match ASCII / SDL keycodes for printable keys).
- [Links](GpuCs.Platform.Links.md), static class: Which addresses an app may hand to the desktop to open.
- [NativeSurface](GpuCs.Platform.NativeSurface.md), readonly struct: Raw OS handles a graphics backend needs to create a presentation surface.
- [NativeSurfaceKind](GpuCs.Platform.NativeSurfaceKind.md), enum
- [PlatformEvent](GpuCs.Platform.PlatformEvent.md), struct: Platform-neutral input/window event.
- [PlatformEvent.EventText](GpuCs.Platform.PlatformEvent.EventText.md), struct
- [PlatformEventKind](GpuCs.Platform.PlatformEventKind.md), enum
- [PointerButton](GpuCs.Platform.PointerButton.md), enum: Which mouse button.
- [PointerCursor](GpuCs.Platform.PointerCursor.md), enum: Shapes of the mouse pointer.
- [WindowBounds](GpuCs.Platform.WindowBounds.md), readonly struct: Where a window is and how big, in the units a window is opened with: its size in logical px, without a frame the system draws, and its top-left in screen coordinates, null where the platform doesn't say where windows are (Wayland).
- [WindowCapabilities](GpuCs.Platform.WindowCapabilities.md), enum: What the system lets a window do (a Wayland compositor's `xdg_toplevel.wm_capabilities`).
- [WindowFrame](GpuCs.Platform.WindowFrame.md), enum: Who draws a window's title bar and frame.
