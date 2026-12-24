// Thin NetWasm.Sdk adapter over the provider-agnostic CushtyWebRuntime.
import { CushtyWebRuntime, SemanticsMirror } from "./cushtyui-web.mjs";

const CURSOR_MAP = {
    Default: "default",
    Text: "text",
    ResizeHorizontal: "ew-resize",
    ResizeVertical: "ns-resize",
    Pointer: "pointer",
    Grab: "grab",
    Grabbing: "grabbing",
    Move: "move",
    Crosshair: "crosshair",
    NotAllowed: "not-allowed",
    ResizeDiagonalDown: "nwse-resize",
    ResizeDiagonalUp: "nesw-resize",
    Wait: "wait",
    Progress: "progress",
};

export function createNetWasmBridge(canvas) {
    const runtime = new CushtyWebRuntime(canvas);
    let frameCallback = null;
    let imeInput = null;
    let imeComposing = false;
    let mirror = null;
    let lastMetrics = [0, 0, 0];
    let lastRasterInfo = [0, 0, 0, 0, 0];
    let lastRasterBytes = new Uint8Array(0);
    const scratchRaster = new Uint8Array(256 * 256);

    const module = {
        nowSeconds: () => performance.now() / 1000.0,
        requestAnimationFrame: () => { if (frameCallback) { window.requestAnimationFrame(frameCallback); } },
        isWebGpuReady: () => runtime.ready,
        getAdapterName: () => runtime.adapterName ?? "Unavailable",
        getSurfaceFormat: () => runtime.format ?? "bgra8unorm",
        resizeSurface: (w, h) => runtime.resizeSurface(w, h),
        uploadGrayAtlas: (size, x, y, w, h, bytes, len) => {
            if (len > 0) { runtime.uploadGrayAtlas(size, x, y, w, h, bytes.subarray(0, len)); }
        },
        uploadColorAtlas: (size, x, y, w, h, bytes, len) => {
            if (len > 0) { runtime.uploadColorAtlas(size, x, y, w, h, bytes.subarray(0, len)); }
        },
        uploadImageAtlas: (size, x, y, w, h, bytes, len) => {
            if (len > 0) { runtime.uploadImageAtlas(size, x, y, w, h, bytes.subarray(0, len)); }
        },
        drawFrame: (
            pw, ph, scale, r, g, b, a,
            qCount, quads, qLen, transforms, tLen,
            gCount, glasses, gLen, lCount, liquids, lLen, firstGlassQuad) => {
            runtime.drawFrame(
                pw, ph, scale, r, g, b, a,
                qCount, quads.subarray(0, qLen),
                transforms.subarray(0, tLen),
                gCount, glasses.subarray(0, gLen),
                lCount, liquids.subarray(0, lLen),
                firstGlassQuad);
        },
        measureFont: (fontId, size) => { lastMetrics = runtime.measureFont(fontId, size); },
        getMetric: (index) => lastMetrics[index] ?? 0,
        measureCodepoint: (fontId, size, cp) => runtime.measureCodepoint(fontId, size, cp),
        rasterizeCodepoint: (fontId, cp, pixelSize, subpixelX) => {
            const info = runtime.rasterizeCodepoint(fontId, cp, pixelSize, subpixelX, scratchRaster);
            if (!info) {
                lastRasterBytes = new Uint8Array(0);
                return false;
            }
            lastRasterInfo = info;
            lastRasterBytes = scratchRaster.slice(0, info[0] * info[1]);
            return true;
        },
        getRasterInfo: (index) => lastRasterInfo[index] ?? 0,
        takeRasterBytes: () => lastRasterBytes,
        setCursor: (cursor) => { canvas.style.cursor = CURSOR_MAP[cursor] ?? "default"; },
        setTitle: (title) => { document.title = title; },
        preferredLanguages: () =>
            navigator.languages?.length ? navigator.languages.join(",") : (navigator.language ?? "en"),
        setLanguage: (tag, rightToLeft) => {
            document.documentElement.lang = tag;
            document.documentElement.dir = rightToLeft ? "rtl" : "ltr";
        },
        setClipboardText: (text) => { navigator.clipboard?.writeText(text).catch(() => {}); },
        setClipboardImage: (png) => {
            if (globalThis.ClipboardItem) {
                const item = new ClipboardItem({ "image/png": new Blob([png], { type: "image/png" }) });
                navigator.clipboard?.write([item]).catch(() => {});
            }
        },
        setTextInputActive: (active) => {
            if (!imeInput) { return; }
            if (active) {
                // Typing goes into the mirrored field when there is one, so a screen reader reads the field it is in.
                if (!mirror?.focusTextTarget()) {
                    imeInput.focus({ preventScroll: true });
                }
            } else {
                imeInput.blur();
                imeInput.value = "";
                imeComposing = false;
            }
        },
        setTextInputArea: (x, y, w, h, caretX) => {
            if (!imeInput) { return; }
            const r = canvas.getBoundingClientRect();
            imeInput.style.left = `${Math.round(r.left + caretX)}px`;
            imeInput.style.top = `${Math.round(r.top + y + h)}px`;
        },
        updateSemantics: (changes) => mirror?.update(changes),
        moveSemantics: (bytes, len) => { if (len > 0) { mirror?.move(bytes.subarray(0, len)); } },
    };

    async function mount(exports) {
        const dpr = window.devicePixelRatio || 1;
        const rect = canvas.getBoundingClientRect();
        const ok = await runtime.init(Math.round(rect.width * dpr), Math.round(rect.height * dpr));
        if (!ok) {
            throw new Error("Neither WebGPU nor WebGL 2 is available in this browser.");
        }

        frameCallback = (ts) => exports.onFrame(ts / 1000.0);

        const mods = (e) =>
            (e.shiftKey ? 1 : 0) | (e.ctrlKey ? 2 : 0) | (e.altKey ? 4 : 0) | (e.metaKey ? 8 : 0);

        canvas.addEventListener("pointermove", (e) => {
            const r = canvas.getBoundingClientRect();
            exports.onPointerMove(e.clientX - r.left, e.clientY - r.top);
        });
        canvas.addEventListener("pointerdown", (e) => {
            canvas.setPointerCapture(e.pointerId);
            const r = canvas.getBoundingClientRect();
            exports.onPointerDown(e.clientX - r.left, e.clientY - r.top, e.button, e.detail || 1, mods(e));
        });
        canvas.addEventListener("pointerup", (e) => {
            const r = canvas.getBoundingClientRect();
            exports.onPointerUp(e.clientX - r.left, e.clientY - r.top, e.button, mods(e));
        });
        canvas.addEventListener("pointerleave", () => exports.onPointerLeave?.());
        canvas.addEventListener("contextmenu", (e) => e.preventDefault());
        canvas.addEventListener("wheel", (e) => {
            e.preventDefault();
            const r = canvas.getBoundingClientRect();
            exports.onWheel(e.clientX - r.left, e.clientY - r.top, e.deltaX, e.deltaY, mods(e));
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
                    return e.key.length === 1 ? e.key.toLowerCase().charCodeAt(0) : 0;
            }
        };

        imeInput = document.createElement("textarea");
        imeInput.setAttribute("autocapitalize", "off");
        imeInput.setAttribute("autocomplete", "off");
        imeInput.setAttribute("autocorrect", "off");
        imeInput.setAttribute("spellcheck", "false");
        imeInput.style.cssText =
            "position:fixed;left:-9999px;top:0;width:1px;height:1px;opacity:0;pointer-events:none;border:0;padding:0;";
        document.body.appendChild(imeInput);

        imeInput.addEventListener("compositionstart", () => { imeComposing = true; });
        imeInput.addEventListener("compositionupdate", (e) => {
            const text = e.data ?? "";
            exports.onTextEditing?.(text, text.length);
        });
        imeInput.addEventListener("compositionend", (e) => {
            imeComposing = false;
            exports.onTextEditing?.("", 0);
            if (e.data) { exports.onTextInput(e.data); }
            imeInput.value = "";
        });
        imeInput.addEventListener("input", (e) => {
            if (imeComposing || e.isComposing) { return; }
            const text = imeInput.value;
            imeInput.value = "";
            if (text && e.inputType !== "insertFromPaste") { exports.onTextInput(text); }
        });

        // The semantic tree as hidden DOM elements, for the browser's accessibility tree.
        mirror = new SemanticsMirror(canvas, {
            act: (action, id, number, start, end, text) =>
                exports.onSemanticAction(action, id, number, start, end, text),
            textEditing: (text, caret) => exports.onTextEditing?.(text, caret),
            textInput: (text) => exports.onTextInput(text),
            isOwnInput: (el) => el === imeInput,
        });

        window.addEventListener("keydown", (e) => {
            if (imeComposing || e.isComposing) { return; }
            const key = mapKey(e);
            const primary = e.ctrlKey || e.metaKey;
            const lower = e.key.length === 1 ? e.key.toLowerCase() : "";
            if (primary && lower === "v") { return; }
            if (key !== 0) {
                if (e.key === "Tab" || e.key === "Backspace" || e.key.startsWith("Arrow")
                    || (primary && (lower === "k" || lower === "a" || lower === "z" || lower === "y" || lower === "f" || lower === "s"))) {
                    e.preventDefault();
                }
                exports.onKeyDown(key, mods(e), e.repeat);
            }
            const typing = document.activeElement === imeInput || mirror.isTextTarget(document.activeElement);
            if (e.key.length === 1 && !primary && !e.altKey && !typing) {
                exports.onTextInput(e.key);
            }
        });
        window.addEventListener("keyup", (e) => {
            const key = mapKey(e);
            if (key !== 0) { exports.onKeyUp(key, mods(e)); }
        });
        window.addEventListener("paste", (e) => {
            const text = e.clipboardData?.getData("text/plain") ?? "";
            if (text.length > 0) {
                e.preventDefault();
                exports.onPaste?.(text);
            }
        });
        window.addEventListener("focus", () => exports.onWindowFocus?.(true));
        window.addEventListener("blur", () => exports.onWindowFocus?.(false));

        const darkQuery = window.matchMedia?.("(prefers-color-scheme: dark)");
        const isDark = darkQuery ? darkQuery.matches : true;
        darkQuery?.addEventListener("change", (e) => exports.onSystemThemeChanged?.(e.matches));

        const ro = new ResizeObserver(() => {
            const r = canvas.getBoundingClientRect();
            exports.onResize(r.width, r.height, window.devicePixelRatio || 1);
        });
        ro.observe(canvas);

        exports.start(rect.width, rect.height, dpr, isDark);
    }

    return { module, mount };
}
