import { dotnet } from "./_framework/dotnet.js";
import * as bridge from "./_content/GpuCs.Web.BrowserWasm/browserwasm-bridge.mjs";

const { setModuleImports, getAssemblyExports, runMain } = await dotnet.create();
setModuleImports("gpucs-browserwasm", bridge);

const exports = await getAssemblyExports("GpuCs.Web.BrowserWasm");
const hostExports = exports.GpuCs.Web.BrowserWasm.BrowserWasmHost;

await runMain();
await bridge.mountCanvas(document.getElementById("gpucs-canvas"), hostExports);
