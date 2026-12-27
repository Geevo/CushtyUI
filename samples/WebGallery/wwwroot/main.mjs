import { dotnet } from "./_framework/dotnet.js";
import * as bridge from "./_content/CushtyUI.Web.BrowserWasm/browserwasm-bridge.mjs";

const loading = document.getElementById("loading");
const showProgress = (loaded, total) => loading.style.setProperty("--progress", loaded / total);

try {
    const { setModuleImports, getAssemblyExports, runMain } = await dotnet
        .withModuleConfig({ onDownloadResourceProgress: showProgress })
        .create();
    setModuleImports("cushtyui-browserwasm", bridge);

    const exports = await getAssemblyExports("CushtyUI.Web.BrowserWasm");
    const hostExports = exports.CushtyUI.Web.BrowserWasm.BrowserWasmHost;

    await runMain();
    await bridge.mountCanvas(document.getElementById("cushtyui-canvas"), hostExports);

    // mountCanvas has asked for the first frame, so this runs once it's drawn.
    requestAnimationFrame(() => loading.classList.add("done"));
} catch (error) {
    loading.classList.add("failed");
    loading.querySelector("p").textContent = `The app didn't start: ${error.message ?? error}`;
    throw error;
}
