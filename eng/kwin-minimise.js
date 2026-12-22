// Loaded into a nested KWin by eng/wayland-resize.sh: minimises the app's window, or shows it again if it's minimised.
var all = workspace.windowList ? workspace.windowList() : workspace.stackingOrder;
for (var i = 0; i < all.length; i++) {
    if (all[i].normalWindow) all[i].minimized = !all[i].minimized;
}
