using System.Runtime.InteropServices.JavaScript;
using GpuCs.Web.NetWasm;

public static class GalleryNetWasmEntry
{
    [JSExport("initGallery")]
    public static void InitGallery() => NetWasmHost.Register(new GalleryApp());
}
