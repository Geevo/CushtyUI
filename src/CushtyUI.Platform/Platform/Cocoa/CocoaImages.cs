namespace CushtyUI.Platform.Cocoa;

/// <summary>Pictures for AppKit: an NSImage of straight-alpha RGBA rows, top to bottom.</summary>
[System.Runtime.Versioning.SupportedOSPlatform("macos")]
internal static unsafe class CocoaImages
{
    /// <summary>An autoreleased NSImage of the pixels, or 0.</summary>
    public static nint FromRgba(int width, int height, ReadOnlySpan<byte> rgba)
    {
        const nint NonPremultiplied = 2; // NSBitmapFormatAlphaNonpremultiplied
        nint selector = Objc.Sel(
            "initWithBitmapDataPlanes:pixelsWide:pixelsHigh:bitsPerSample:samplesPerPixel:hasAlpha:isPlanar:"
            + "colorSpaceName:bitmapFormat:bytesPerRow:bitsPerPixel:");
        nint rep = Objc.Send(Objc.Class("NSBitmapImageRep"), Sels.Alloc);
        nint colorSpace = Objc.String("NSDeviceRGBColorSpace");
        var init = (delegate* unmanaged<nint, nint, nint, nint, nint, nint, nint, byte, byte, nint, nint, nint, nint,
            nint>)Objc.SendAddress;
        rep = init(rep, selector, 0, width, height, 8, 4, 1, 0, colorSpace, NonPremultiplied, width * 4, 32);
        if (rep == 0)
        {
            return 0;
        }

        byte* pixels = (byte*)Objc.Send(rep, Objc.Sel("bitmapData"));
        rgba[..(width * height * 4)].CopyTo(new Span<byte>(pixels, width * height * 4));
        nint image = Objc.Send(Objc.Class("NSImage"), Sels.Alloc);
        image = Objc.Send(image, Objc.Sel("initWithSize:"), new NSSize(width, height));
        Objc.Call(image, Objc.Sel("addRepresentation:"), rep);
        Objc.Call(rep, Sels.Release);
        return Objc.Send(image, Sels.Autorelease);
    }
}
