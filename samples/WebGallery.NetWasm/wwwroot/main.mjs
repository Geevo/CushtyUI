import { open } from "./browser/WebGallery.NetWasm.mjs";
import { createNetWasmBridge } from "./netwasm-bridge.mjs";

const status = document.getElementById("status");
const canvas = document.getElementById("app");

try {
    const bridge = createNetWasmBridge(canvas);
    const mod = await open({
        modules: { cushtyui: bridge.module },
        stdout: (line) => console.log("[NetWasm]", line),
        stderr: (line) => console.error("[NetWasm]", line),
    });

    mod.initGallery();
    await bridge.mount(mod);
    status.remove();
} catch (err) {
    status.textContent = `Error: ${err?.message ?? err}`;
    console.error(err);
}
