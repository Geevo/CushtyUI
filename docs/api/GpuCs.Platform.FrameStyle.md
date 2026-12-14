# FrameStyle

Written by `dotnet run --project eng/ApiDocs` from the libraries' doc comments: change a comment, not this.

In [GpuCs.Platform](GpuCs.Platform.md). Sealed class: How a window that draws its own frame (`WindowFrame.Custom`) looks and is taken round its edge, copied from the desktop's own windows so it sits among them as one of theirs: its shadow, active and inactive, its corners, its outline and how far outside its edge a press resizes it. `FrameStyle.Current` is the desktop's.

- `FrameStyle()`
- `FrameShadow[] Active { get; init; }`: The shadow's layers while the window is active and while it isn't, as many of each.
- `static FrameStyle Adwaita { get; }`: libadwaita 1.9's client-side frame, as GTK 4 draws it on any compositor (libadwaita's base.css, window.csd): box-shadow 0 0 14px 5px rgb(0 0 0/15%), 0 0 5px 2px rgb(0 0 0/10%), 0 0 0 1px rgb(0 0 0/5%) active, and 0 0 14px 5px transparent, 0 0 10px 5px rgb(0 0 0/8%), 0 0 0 1px rgb(0 0 0/5%) in :backdrop, over a 200 ms ease-out; a 15 px radius (--window-radius); outline 1px solid rgb(255 255 255/7%) at offset -1px. GTK 4 takes a CSS blur as twice the standard deviation (gtkcssshadowvalue.c) and makes the surface as wide as the widest shadow's clip, ceil(floor(7 x 1.88 x 1.5 + 0.5) + 5) = 25 (get_shadow_width). The edge is taken from 12 px outside (RESIZE_HANDLE_SIZE), a corner from max(24, radius) along each edge (RESIZE_HANDLE_CORNER_SIZE), and the curve cut from a rounded corner is that corner's (gtkwindow.c get_edge_for_coordinates).
- `float BottomCorner { get; init; }`
- `float ButtonBoxWidth { get; }`: The caption button's width, logical px.
- `float ButtonGap { get; init; }`: Between two caption buttons, logical px.
- `float ButtonSidePad { get; init; }`: From the window's side to the outermost caption button, and from the bar's top to the buttons, logical px.
- `float ButtonSize { get; init; }`: A caption button's box, logical px, square unless `FrameStyle.ButtonWidth` says otherwise: what takes the click.
- `float ButtonTopPad { get; init; }`
- `float ButtonWidth { get; init; }`: A caption button's width where it isn't `FrameStyle.ButtonSize` (Windows' are wider than they are high); 0 for square.
- `WindowPart[] ButtonsEnd { get; init; }`
- `WindowPart[] ButtonsStart { get; init; }`: The caption buttons at the start of the title bar and at its end, in order, as the desktop lays them out.
- `bool CloseAlwaysRed { get; init; }`: Breeze's OutlineCloseButton: the close button sits on its red circle even when the pointer isn't on it.
- `ColorF CloseColor { get; init; }`: Breeze: the close button's red (the colour scheme's inactive header ForegroundNegative, as KWin's decoration palette takes it), lightened 150% under the pointer and darkened 200% while pressed as QColor does.
- `float CornerAlong { get; init; }`: How far along an edge from a corner a press resizes from the corner, measured from the window's corner; `FrameStyle.CornerFromTop` down the sides from the top (Breeze reaches further there, past its title bar's top padding).
- `float CornerFromTop { get; init; }`
- `bool CssEaseOut { get; init; }`: Breeze's curve (OutCubic gaining focus, InCubic losing it, on one progress) or CSS's ease-out.
- `static FrameStyle Current { get; }`: The desktop's style: Windows' on Windows, Breeze from the user's KDE settings under Plasma, Adwaita elsewhere, or as GPUCS_FRAME_STYLE (breeze, adwaita, windows) says.
- `double FadeSeconds { get; init; }`: Seconds the shadow takes to change when the window gains or loses focus.
- `bool FarCornersExclusive { get; init; }`: GTK 4: a corner nearer the bottom or right edge starts strictly more than `FrameStyle.CornerAlong` from it (gtkwindow.c get_edge_for_coordinates, `y > bottom - size`), one pixel later than Breeze's.
- `static string? GtkButtonLayout { get; set; }`: The desktop's button layout in GTK's form (`org.gnome.desktop.wm.preferences button-layout`, e.g. `appmenu:minimize,maximize,close`), which the host reads from the settings portal before the first window opens, as GTK does in a sandbox. Used by the Adwaita style; null to read GTK's settings.ini or take GNOME's default.
- `FrameShadow[] Inactive { get; init; }`
- `ColorF InnerOutline { get; init; }`: Adwaita: a 1 px line just inside the window's edge, drawn over what the app draws (transparent for none).
- `int Margin { get; init; }`: Logical px of surface round the window on each side, what the shadow reaches (at least `FrameStyle.ResizeOutside`).
- `string Name { get; init; }`: "breeze", "adwaita" or "windows".
- `float OutlineContrast { get; init; }`: Breeze: a line just outside the window, the window's background mixed this far towards its text (kdeglobals' frameContrast), one device pixel or one logical pixel, whichever is wider. 0 for none.
- `bool ResizeInCorners { get; init; }`: Adwaita: a press inside the window's box but outside its rounded corner resizes from that corner.
- `float ResizeOutside { get; init; }`: How far outside the window's edge a press resizes it, logical px. Inside it, none does.
- `ColorF ShadowColor { get; init; }`
- `float ShadowCornerExtra { get; init; }`: Added to the window's top radius for the shadow's: Breeze casts it with half a pixel more.
- `bool ShadowCornerGrows { get; init; }`: CSS's box-shadow: a shadow's radius grows with its spread. Breeze's doesn't.
- `bool SnapCorner { get; init; }`: Breeze rounds its radius to whole device pixels (KDecoration3::snapToPixelGrid).
- `float TitleBarHeight { get; init; }`: Height of the title bar, logical px: Breeze's from the title font and button size, libadwaita's header bar's 47.
- `float TopCorner { get; init; }`: Radius of the window's top and bottom corners, logical px, while it floats (square when maximised or tiled).
- `static FrameStyle Windows { get; }`: Windows 11's frame, drawn by DWM: the window has no margin of ours (DWM draws the shadow, the corners and the 1 px border outside the client area, which covers the whole window), no outline or corners of our own, and the title bar is 30 px with the caption buttons flush with the window's top and right edge, 46 x 30, minimise, maximise and close in that order (WindowsFrame has the native side).
- `static FrameStyle Breeze(IReadOnlyList<string> configDirs)`: KWin's Breeze decoration (breeze 6.8, breezedecoration.cpp), from breezerc's [Common] and kdeglobals' [KDE] in `configDirs`, most important first: ShadowSize picks two shadows from s_shadowParams, each a radius taken as twice the standard deviation (breezeboxshadowrenderer.cpp), cast by the window inset by 3 px (Shadow_Overlap) and moved by the size's offset and the shadow's own, with the window's radius plus 0.5; ShadowStrength / 255 scales their alpha, ShadowColor colours them, and an inactive window's is half as strong, changing over 100 ms x AnimationDurationFactor. The radius is 2.5 x smallSpacing (2 on Wayland), its bottom corners square without RoundedCorners. OutlineEnabled draws the outline. The edge is taken from 10 px outside (largeSpacing), a corner from 20 px along an edge (2 x largeSpacing) and from 24 down a side from the top (the title bar's 4 px top padding plus 20), as measured on KWin 6.8 with no window borders, Breeze's default. The surface reaches as far as Breeze's shadow texture does past the window on its widest side.
- `float CornerAt(float radius, float scale)`: The corner radius as drawn at `scale`.
- `FrameEdge EdgeAt(float x, float y, float width, float height)`: Which edge a press at (`x`, `y`) resizes the floating window from, in logical px from its top-left corner, the window `width` x `height`: from outside it as far as `FrameStyle.ResizeOutside`, a corner as far along an edge as `FrameStyle.CornerAlong` (down a side from the top, `FrameStyle.CornerFromTop`), and with `FrameStyle.ResizeInCorners` the curve cut from a rounded corner too.
- `(float Progress, float Value) Fade(float fromProgress, float fromValue, bool toActive, double elapsed)`: How active the frame looks `elapsed` seconds into a change towards `toActive` that began at progress `fromProgress` showing `fromValue` (each 0 to 1). Returns the progress and the value shown.
- `static float OutlineWidth(float scale)`: Breeze's outline width at `scale`: one device pixel or one logical pixel snapped to the grid.
- `static ColorF QtLighter(ColorF color, float factor)`: QColor::lighter (factor 150) and darker (200): the HSV value scaled, saturation giving way past white.
- `int ShadowsAt(float active, Span<FrameShadow> into)`: The shadow's layers at `active` (0 inactive to 1 active) into `into`, each part a step between the two lists as a CSS transition of box-shadow moves.
