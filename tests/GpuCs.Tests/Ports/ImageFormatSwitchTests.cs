using GpuCs.Imaging;
using GpuCs.Imaging.Codecs;

namespace GpuCs.Tests.Ports;

// An app decodes PNG and SVG, and the other formats its project lists (GpuCsImageFormats), each a feature switch
// that a trimmed executable leaves the decoder out with. The tests' own build has them all; these turn one off.
[NotInParallel]
public class ImageFormatSwitchTests
{
    private const string JpegSwitch = "GpuCs.Imaging.Codecs.Jpeg";

    [Test]
    public async Task AJpegInAnAppWithoutItIsRefusedWithHowToAddIt()
    {
        byte[] photo = await File.ReadAllBytesAsync(Path.Combine(AppContext.BaseDirectory, "Images", "photo.jpg"));
        AppContext.SetSwitch(JpegSwitch, false);
        try
        {
            bool decoded = BuiltInDecoder.Instance.TryDecode(photo, out _, out _, out _, out string? error);
            await Assert.That(decoded).IsFalse();
            await Assert.That(error).Contains("<GpuCsImageFormats>png;jpeg</GpuCsImageFormats>");
            await Assert.That(ImageCodec.Decodes(ImageFormat.Jpeg)).IsFalse();
            await Assert.That(ImageCodec.Decodes(ImageFormat.Png)).IsTrue();
        }
        finally
        {
            AppContext.SetSwitch(JpegSwitch, true);
        }

        await Assert.That(BuiltInDecoder.Instance.TryDecode(photo, out _, out _, out _, out _)).IsTrue();
    }

    [Test]
    public async Task TheDecodersNameSaysWhichFormatsItReads()
    {
        await Assert.That(BuiltInDecoder.Instance.Name).IsEqualTo("gpu-cs (PNG, JPEG, WebP, GIF, BMP, QOI, TGA, SVG)");
    }
}
