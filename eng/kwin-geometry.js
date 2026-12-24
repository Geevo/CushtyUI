// Loaded into a nested KWin by eng/wayland-resize.sh: prints the CushtyUI window's frame and buffer geometry each time
// either changes, with a clock in ms, to KWin's log, so a frame the compositor places wrongly can be seen.
function watch(w) {
    if (!w || !w.normalWindow) return; // the nested KWin has the app's windows alone
    function log(what) {
        var f = w.frameGeometry, b = w.bufferGeometry;
        print("cushtyui-geometry " + Date.now() + " " + what + " frame " + f.x + "," + f.y + " " + f.width + "x" + f.height +
            " buffer " + b.x + "," + b.y + " " + b.width + "x" + b.height);
    }
    w.frameGeometryChanged.connect(function () { log("frame"); });
    w.bufferGeometryChanged.connect(function () { log("buffer"); });
    log("start");
}
var all = workspace.windowList ? workspace.windowList() : workspace.stackingOrder;
for (var i = 0; i < all.length; i++) watch(all[i]);
workspace.windowAdded.connect(watch);
