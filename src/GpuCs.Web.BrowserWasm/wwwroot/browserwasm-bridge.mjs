// Thin .NET 10 browser-wasm [JSImport] adapter over the provider-agnostic GpuCsWebRuntime.
import { GpuCsWebRuntime } from "./gpucs-web.mjs";

let runtime = null;
let frameCallback = null;
let lastRasterBytes = new Uint8Array(0);
let scratchRaster = new Uint8Array(256 * 256);
let quadStage = new Uint8Array(512 * 128);
let transformStage = new Uint8Array(64 * 48);
let glassStage = new Uint8Array(16 * 80);
let liquidStage = new Uint8Array(64 * 48);
let atlasStage = new Uint8Array(512 * 512);

function copyMemoryView(view, current) {
    const len = view.byteLength;
    if (len === 0) {
        return current.subarray(0, 0);
    }

    let buf = current;
    if (buf.byteLength < len) {
        buf = new Uint8Array(Math.max(len, buf.byteLength * 2));
    }

    const slice = buf.subarray(0, len);
    view.copyTo(slice);
    return { buf, slice };
}

export async function mountCanvas(canvas, exports) {
    runtime = new GpuCsWebRuntime(canvas);
    const dpr = window.devicePixelRatio || 1;
    const rect = canvas.getBoundingClientRect();
    const ok = await runtime.init(Math.round(rect.width * dpr), Math.round(rect.height * dpr));
    if (!ok) {
        throw new Error("WebGPU is unavailable in this browser.");
    }

    frameCallback = (ts) => exports.OnFrame(ts / 1000.0);

    const mods = (e) =>
        (e.shiftKey ? 1 : 0) | (e.ctrlKey ? 2 : 0) | (e.altKey ? 4 : 0) | (e.metaKey ? 8 : 0);

    canvas.addEventListener("pointermove", (e) => {
        const r = canvas.getBoundingClientRect();
        exports.OnPointerMove(e.clientX - r.left, e.clientY - r.top);
    });
    canvas.addEventListener("pointerdown", (e) => {
        canvas.setPointerCapture(e.pointerId);
        const r = canvas.getBoundingClientRect();
        exports.OnPointerDown(e.clientX - r.left, e.clientY - r.top, e.button, e.detail || 1, mods(e));
    });
    canvas.addEventListener("pointerup", (e) => {
        const r = canvas.getBoundingClientRect();
        exports.OnPointerUp(e.clientX - r.left, e.clientY - r.top, e.button, mods(e));
    });
    canvas.addEventListener("contextmenu", (e) => e.preventDefault());
    canvas.addEventListener("wheel", (e) => {
        e.preventDefault();
        const r = canvas.getBoundingClientRect();
        exports.OnWheel(e.clientX - r.left, e.clientY - r.top, e.deltaX, e.deltaY, mods(e));
    }, { passive: false });

    const mapKey = (e) => {
        switch (e.key) {
            case "Enter": return 13;
            case "Escape": return 27;
            case "Backspace": return 8;
            case "Tab": return 9;
            case " ": return 32;
            case "Delete": return 127;
            case "ArrowRight": return 0x4000004F;
            case "ArrowLeft": return 0x40000050;
            case "ArrowDown": return 0x40000051;
            case "ArrowUp": return 0x40000052;
            case "Home": return 0x4000004A;
            case "PageUp": return 0x4000004B;
            case "End": return 0x4000004D;
            case "PageDown": return 0x4000004E;
            default:
                if (e.key.length === 1) {
                    return e.key.toLowerCase().charCodeAt(0);
                }
                return 0;
        }
    };

    window.addEventListener("keydown", (e) => {
        const key = mapKey(e);
        if (key !== 0) {
            if (e.key === "Tab" || e.key === "Backspace" || e.key.startsWith("Arrow")) {
                e.preventDefault();
            }
            exports.OnKeyDown(key, mods(e), e.repeat);
        }
        if (e.key.length === 1 && !e.ctrlKey && !e.metaKey && !e.altKey) {
            exports.OnTextInput(e.key);
        }
    });
    window.addEventListener("keyup", (e) => {
        const key = mapKey(e);
        if (key !== 0) {
            exports.OnKeyUp(key, mods(e));
        }
    });

    const ro = new ResizeObserver(() => {
        const r = canvas.getBoundingClientRect();
        exports.OnResize(r.width, r.height, window.devicePixelRatio || 1);
    });
    ro.observe(canvas);

    exports.Start(rect.width, rect.height, dpr);
}

export function nowSeconds() { return performance.now() / 1000.0; }
export function requestAnimationFrame() { if (frameCallback) { window.requestAnimationFrame(frameCallback); } }
export function isWebGpuReady() { return runtime?.device != null; }
export function getAdapterName() { return runtime?.adapterName ?? "Unavailable"; }
export function getSurfaceFormat() { return runtime?.format ?? "bgra8unorm"; }
export function resizeSurface(w, h) { runtime?.resizeSurface(w, h); }
export function uploadGrayAtlas(size, x, y, w, h, pixelsView) {
    if (!runtime || pixelsView.byteLength === 0) {
        return;
    }

    const res = copyMemoryView(pixelsView, atlasStage);
    atlasStage = res.buf;
    runtime.uploadGrayAtlas(size, x, y, w, h, res.slice);
}

export function uploadColorAtlas(size, x, y, w, h, pixelsView) {
    if (!runtime || pixelsView.byteLength === 0) {
        return;
    }

    const res = copyMemoryView(pixelsView, atlasStage);
    atlasStage = res.buf;
    runtime.uploadColorAtlas(size, x, y, w, h, res.slice);
}

export function uploadImageAtlas(size, x, y, w, h, pixelsView) {
    if (!runtime || pixelsView.byteLength === 0) {
        return;
    }

    const res = copyMemoryView(pixelsView, atlasStage);
    atlasStage = res.buf;
    runtime.uploadImageAtlas(size, x, y, w, h, res.slice);
}

export function drawFrame(
    pw, ph, scale, r, g, b, a, qCount, quadsView, transformsView,
    gCount, glassesView, lCount, liquidsView, firstGlassQuad) {
    if (!runtime) {
        return;
    }

    let quadSlice = quadStage.subarray(0, 0);
    if (quadsView.byteLength > 0) {
        const qRes = copyMemoryView(quadsView, quadStage);
        quadStage = qRes.buf;
        quadSlice = qRes.slice;
    }

    let transformSlice = transformStage.subarray(0, 0);
    if (transformsView.byteLength > 0) {
        const tRes = copyMemoryView(transformsView, transformStage);
        transformStage = tRes.buf;
        transformSlice = tRes.slice;
    }

    let glassSlice = glassStage.subarray(0, 0);
    if (glassesView.byteLength > 0) {
        const gRes = copyMemoryView(glassesView, glassStage);
        glassStage = gRes.buf;
        glassSlice = gRes.slice;
    }

    let liquidSlice = liquidStage.subarray(0, 0);
    if (liquidsView.byteLength > 0) {
        const lRes = copyMemoryView(liquidsView, liquidStage);
        liquidStage = lRes.buf;
        liquidSlice = lRes.slice;
    }

    runtime.drawFrame(
        pw, ph, scale, r, g, b, a, qCount, quadSlice, transformSlice,
        gCount, glassSlice, lCount, liquidSlice, firstGlassQuad);
}
export function measureFont(fontId, size) { return runtime.measureFont(fontId, size); }
export function measureCodepoint(fontId, size, cp) { return runtime.measureCodepoint(fontId, size, cp); }
export function rasterizeCodepoint(fontId, cp, pixelSize, subpixelX) {
    const info = runtime.rasterizeCodepoint(fontId, cp, pixelSize, subpixelX, scratchRaster);
    if (!info) {
        lastRasterBytes = new Uint8Array(0);
        return null;
    }

    lastRasterBytes = scratchRaster.slice(0, info[0] * info[1]);
    return info;
}
export function takeRasterBytes() { return lastRasterBytes; }
export function setCursor(cursor) { if (runtime) { runtime.canvas.style.cursor = cursor.toLowerCase(); } }
export function setTitle(title) { document.title = title; }
export function setClipboardText(text) { navigator.clipboard?.writeText(text).catch(() => {}); }
