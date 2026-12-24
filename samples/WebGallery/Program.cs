using System.Runtime.Versioning;
using CushtyUI.Web.BrowserWasm;

[assembly: SupportedOSPlatform("browser")]

BrowserWasmHost.Register(new GalleryApp());
