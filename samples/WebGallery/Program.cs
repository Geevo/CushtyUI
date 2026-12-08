using System.Runtime.Versioning;
using GpuCs.Web.BrowserWasm;

[assembly: SupportedOSPlatform("browser")]

BrowserWasmHost.Register(new GalleryApp());
