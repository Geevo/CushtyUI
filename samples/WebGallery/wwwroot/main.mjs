import { dotnet } from "./_framework/dotnet.js";
import * as bridge from "./_content/CushtyUI.Web.BrowserWasm/browserwasm-bridge.mjs";

const { setModuleImports, getAssemblyExports, runMain } = await dotnet.create();
setModuleImports("cushtyui-browserwasm", bridge);

const exports = await getAssemblyExports("CushtyUI.Web.BrowserWasm");
const hostExports = exports.CushtyUI.Web.BrowserWasm.BrowserWasmHost;

await runMain();
await bridge.mountCanvas(document.getElementById("cushtyui-canvas"), hostExports);
