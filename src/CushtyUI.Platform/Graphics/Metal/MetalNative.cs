using System.Runtime.InteropServices;
using System.Text;

namespace CushtyUI.Graphics.Metal;

/// <summary>
/// Metal through the Objective-C runtime: each call a message sent with objc_msgSend, cast to the method's own
/// signature, as the runtime asks. Libraries are the system's own (libobjc, Foundation, Metal), opened as the first
/// renderer starts. Selectors are looked up once, so a frame sends its messages without allocating.
/// </summary>
internal static unsafe class ObjC
{
    private static nint s_send;
    private static delegate* unmanaged<byte*, nint> s_selector;
    private static delegate* unmanaged<byte*, nint> s_class;
    private static delegate* unmanaged<nint> s_poolPush;
    private static delegate* unmanaged<nint, void> s_poolPop;
    private static delegate* unmanaged<nint> s_createDevice;
    private static delegate* unmanaged<nint> s_copyAllDevices;
    private static readonly Lock LoadLock = new();
    private static bool s_loaded;

    // The classes made by name, looked up once.
    public static nint StringClass, TextureDescriptorClass, PassDescriptorClass, PipelineDescriptorClass;
    public static nint SamplerDescriptorClass;

    /// <summary>Opens the runtime and Metal, once; an error if this system has neither.</summary>
    public static void Load()
    {
        lock (LoadLock)
        {
            if (s_loaded)
            {
                return;
            }

            nint objc = NativeLibrary.Load("/usr/lib/libobjc.A.dylib");
            _ = NativeLibrary.Load("/System/Library/Frameworks/Foundation.framework/Foundation");
            nint metal = NativeLibrary.Load("/System/Library/Frameworks/Metal.framework/Metal");
            s_send = NativeLibrary.GetExport(objc, "objc_msgSend");
            s_selector = (delegate* unmanaged<byte*, nint>)NativeLibrary.GetExport(objc, "sel_registerName");
            s_class = (delegate* unmanaged<byte*, nint>)NativeLibrary.GetExport(objc, "objc_getClass");
            s_poolPush = (delegate* unmanaged<nint>)NativeLibrary.GetExport(objc, "objc_autoreleasePoolPush");
            s_poolPop = (delegate* unmanaged<nint, void>)NativeLibrary.GetExport(objc, "objc_autoreleasePoolPop");
            s_createDevice = (delegate* unmanaged<nint>)NativeLibrary.GetExport(metal, "MTLCreateSystemDefaultDevice");
            s_copyAllDevices = (delegate* unmanaged<nint>)NativeLibrary.GetExport(metal, "MTLCopyAllDevices");
            Sel.Load();
            StringClass = Class("NSString");
            TextureDescriptorClass = Class("MTLTextureDescriptor");
            PassDescriptorClass = Class("MTLRenderPassDescriptor");
            PipelineDescriptorClass = Class("MTLRenderPipelineDescriptor");
            SamplerDescriptorClass = Class("MTLSamplerDescriptor");
            s_loaded = true;
        }
    }

    public static nint Selector(string name)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(name + "\0");
        fixed (byte* text = bytes)
        {
            return s_selector(text);
        }
    }

    public static nint Class(string name)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(name + "\0");
        fixed (byte* text = bytes)
        {
            nint found = s_class(text);
            return found != 0 ? found : throw new InvalidOperationException($"No Objective-C class {name}.");
        }
    }

    public static nint PoolPush() => s_poolPush();

    public static void PoolPop(nint pool) => s_poolPop(pool);

    /// <summary>The system's default device, retained, or 0 where it has none.</summary>
    public static nint CreateSystemDefaultDevice() => s_createDevice();

    /// <summary>Every device, as a retained NSArray.</summary>
    public static nint CopyAllDevices() => s_copyAllDevices();

    // ---- Messages, by signature: Send for those that answer, Call for those that don't

    public static nint Send(nint target, nint selector) =>
        ((delegate* unmanaged<nint, nint, nint>)s_send)(target, selector);

    public static nint Send(nint target, nint selector, nint first) =>
        ((delegate* unmanaged<nint, nint, nint, nint>)s_send)(target, selector, first);

    public static nint Send(nint target, nint selector, nint first, nint second) =>
        ((delegate* unmanaged<nint, nint, nint, nint, nint>)s_send)(target, selector, first, second);

    public static nint Send(nint target, nint selector, nint first, nint second, nint third) =>
        ((delegate* unmanaged<nint, nint, nint, nint, nint, nint>)s_send)(target, selector, first, second, third);

    public static nint Send(nint target, nint selector, nint first, nint second, nint third, nint fourth) =>
        ((delegate* unmanaged<nint, nint, nint, nint, nint, nint, nint>)s_send)(
            target, selector, first, second, third, fourth);

    public static void Call(nint target, nint selector) =>
        ((delegate* unmanaged<nint, nint, void>)s_send)(target, selector);

    public static void Call(nint target, nint selector, nint first) =>
        ((delegate* unmanaged<nint, nint, nint, void>)s_send)(target, selector, first);

    public static void Call(nint target, nint selector, nint first, nint second) =>
        ((delegate* unmanaged<nint, nint, nint, nint, void>)s_send)(target, selector, first, second);

    public static void Call(nint target, nint selector, nint first, nint second, nint third) =>
        ((delegate* unmanaged<nint, nint, nint, nint, nint, void>)s_send)(target, selector, first, second, third);

    public static void Call(nint target, nint selector, nint first, nint second, nint third, nint fourth) =>
        ((delegate* unmanaged<nint, nint, nint, nint, nint, nint, void>)s_send)(
            target, selector, first, second, third, fourth);

    public static void Call(nint target, nint selector, Viewport viewport) =>
        ((delegate* unmanaged<nint, nint, Viewport, void>)s_send)(target, selector, viewport);

    public static void Call(nint target, nint selector, ScissorRect scissor) =>
        ((delegate* unmanaged<nint, nint, ScissorRect, void>)s_send)(target, selector, scissor);

    public static void Call(nint target, nint selector, ClearColor colour) =>
        ((delegate* unmanaged<nint, nint, ClearColor, void>)s_send)(target, selector, colour);

    public static void Call(nint target, nint selector, double width, double height) =>
        ((delegate* unmanaged<nint, nint, double, double, void>)s_send)(target, selector, width, height);

    /// <summary>copyFromBuffer:sourceOffset:sourceBytesPerRow:sourceBytesPerImage:sourceSize:toTexture:...</summary>
    public static void SendBufferToTexture(
        nint encoder, nint buffer, nint rowBytes, nint imageBytes, Size3 size, nint texture, Origin3 origin) =>
        ((delegate* unmanaged<nint, nint, nint, nint, nint, nint, Size3, nint, nint, nint, Origin3, void>)s_send)(
            encoder, Sel.CopyBufferToTexture, buffer, 0, rowBytes, imageBytes, size, texture, 0, 0, origin);

    /// <summary>copyFromTexture:sourceSlice:sourceLevel:sourceOrigin:sourceSize:toBuffer:...</summary>
    public static void SendTextureToBuffer(
        nint encoder, nint texture, Origin3 origin, Size3 size, nint buffer, nint rowBytes, nint imageBytes) =>
        ((delegate* unmanaged<nint, nint, nint, nint, nint, Origin3, Size3, nint, nint, nint, nint, void>)s_send)(
            encoder, Sel.CopyTextureToBuffer, texture, 0, 0, origin, size, buffer, 0, rowBytes, imageBytes);

    /// <summary>copyFromTexture:sourceSlice:sourceLevel:sourceOrigin:sourceSize:toTexture:...</summary>
    public static void SendTextureToTexture(nint encoder, nint source, Size3 size, nint target) =>
        ((delegate* unmanaged<nint, nint, nint, nint, nint, Origin3, Size3, nint, nint, nint, Origin3, void>)s_send)(
            encoder, Sel.CopyTextureToTexture, source, 0, 0, default, size, target, 0, 0, default);

    // ---- Objects -----------------------------------

    public static void Release(ref nint target)
    {
        if (target != 0)
        {
            Call(target, Sel.Release);
            target = 0;
        }
    }

    public static nint Retain(nint target) => target == 0 ? 0 : Send(target, Sel.Retain);

    /// <summary>A new NSString of UTF-8 bytes, retained.</summary>
    public static nint String(ReadOnlySpan<byte> utf8)
    {
        const nint Utf8Encoding = 4;
        nint made = Send(StringClass, Sel.Alloc);
        fixed (byte* bytes = utf8)
        {
            return Send(made, Sel.InitWithBytes, (nint)bytes, utf8.Length, Utf8Encoding);
        }
    }

    /// <summary>What an NSString says, or what an NSError's description says.</summary>
    public static string Text(nint stringOrError)
    {
        if (stringOrError == 0)
        {
            return "";
        }

        nint text = Send(stringOrError, Sel.RespondsTo, Sel.LocalizedDescription) != 0
            ? Send(stringOrError, Sel.LocalizedDescription)
            : stringOrError;
        return Marshal.PtrToStringUTF8(Send(text, Sel.Utf8String)) ?? "";
    }
}

/// <summary>The selectors the renderer sends, looked up as Metal is opened.</summary>
internal static class Sel
{
    public static nint Alloc, Init, Release, Retain, InitWithBytes, Utf8String, LocalizedDescription, RespondsTo;
    public static nint ReadsBlocks;
    public static nint Name, NewCommandQueue, NewLibrary, NewFunction, NewPipeline, NewBuffer, NewBufferWithBytes;
    public static nint NewTexture, NewSampler, Contents, Count, ObjectAtIndex, IsLowPower, IsRemovable;
    public static nint CommandBuffer, RenderEncoder, BlitEncoder, Commit, WaitUntilCompleted, Status, Error, Code;
    public static nint PresentDrawable, Present, EndEncoding, SetPipeline, SetVertexBytes, SetVertexBuffer;
    public static nint SetFragmentBytes;
    public static nint SetFragmentBuffer, SetFragmentTexture, SetFragmentSampler, SetViewport, SetScissor, Draw;
    public static nint CopyBufferToTexture, CopyTextureToBuffer, CopyTextureToTexture;
    public static nint TextureDescriptor, SetTextureType, SetArrayLength, SetUsage, SetStorageMode;
    public static nint PassDescriptor, ColorAttachments, SetTexture, SetLoadAction, SetStoreAction, SetClearColor;
    public static nint SetSlice, SetVertexFunction, SetFragmentFunction, SetPixelFormat, SetBlending;
    public static nint SetSourceRgb, SetDestinationRgb, SetSourceAlpha, SetDestinationAlpha, SetMinFilter;
    public static nint SetMagFilter, SetDevice, SetFramebufferOnly, SetDrawableSize, NextDrawable, DrawableTexture;
    public static nint SetMaximumDrawableCount, SetDisplaySync, SetOpaque, SetLabel;

    public static void Load()
    {
        Alloc = ObjC.Selector("alloc");
        Init = ObjC.Selector("init");
        Release = ObjC.Selector("release");
        Retain = ObjC.Selector("retain");
        InitWithBytes = ObjC.Selector("initWithBytes:length:encoding:");
        Utf8String = ObjC.Selector("UTF8String");
        LocalizedDescription = ObjC.Selector("localizedDescription");
        RespondsTo = ObjC.Selector("respondsToSelector:");
        ReadsBlocks = ObjC.Selector("supportsBCTextureCompression");
        Name = ObjC.Selector("name");
        NewCommandQueue = ObjC.Selector("newCommandQueue");
        NewLibrary = ObjC.Selector("newLibraryWithSource:options:error:");
        NewFunction = ObjC.Selector("newFunctionWithName:");
        NewPipeline = ObjC.Selector("newRenderPipelineStateWithDescriptor:error:");
        NewBuffer = ObjC.Selector("newBufferWithLength:options:");
        NewBufferWithBytes = ObjC.Selector("newBufferWithBytes:length:options:");
        NewTexture = ObjC.Selector("newTextureWithDescriptor:");
        NewSampler = ObjC.Selector("newSamplerStateWithDescriptor:");
        Contents = ObjC.Selector("contents");
        Count = ObjC.Selector("count");
        ObjectAtIndex = ObjC.Selector("objectAtIndexedSubscript:");
        IsLowPower = ObjC.Selector("isLowPower");
        IsRemovable = ObjC.Selector("isRemovable");
        CommandBuffer = ObjC.Selector("commandBuffer");
        RenderEncoder = ObjC.Selector("renderCommandEncoderWithDescriptor:");
        BlitEncoder = ObjC.Selector("blitCommandEncoder");
        Commit = ObjC.Selector("commit");
        WaitUntilCompleted = ObjC.Selector("waitUntilCompleted");
        Status = ObjC.Selector("status");
        Error = ObjC.Selector("error");
        Code = ObjC.Selector("code");
        PresentDrawable = ObjC.Selector("presentDrawable:");
        Present = ObjC.Selector("present");
        EndEncoding = ObjC.Selector("endEncoding");
        SetPipeline = ObjC.Selector("setRenderPipelineState:");
        SetVertexBytes = ObjC.Selector("setVertexBytes:length:atIndex:");
        SetVertexBuffer = ObjC.Selector("setVertexBuffer:offset:atIndex:");
        SetFragmentBytes = ObjC.Selector("setFragmentBytes:length:atIndex:");
        SetFragmentBuffer = ObjC.Selector("setFragmentBuffer:offset:atIndex:");
        SetFragmentTexture = ObjC.Selector("setFragmentTexture:atIndex:");
        SetFragmentSampler = ObjC.Selector("setFragmentSamplerState:atIndex:");
        SetViewport = ObjC.Selector("setViewport:");
        SetScissor = ObjC.Selector("setScissorRect:");
        Draw = ObjC.Selector("drawPrimitives:vertexStart:vertexCount:instanceCount:");
        CopyBufferToTexture = ObjC.Selector(
            "copyFromBuffer:sourceOffset:sourceBytesPerRow:sourceBytesPerImage:sourceSize:"
            + "toTexture:destinationSlice:destinationLevel:destinationOrigin:");
        CopyTextureToBuffer = ObjC.Selector(
            "copyFromTexture:sourceSlice:sourceLevel:sourceOrigin:sourceSize:"
            + "toBuffer:destinationOffset:destinationBytesPerRow:destinationBytesPerImage:");
        CopyTextureToTexture = ObjC.Selector(
            "copyFromTexture:sourceSlice:sourceLevel:sourceOrigin:sourceSize:"
            + "toTexture:destinationSlice:destinationLevel:destinationOrigin:");
        TextureDescriptor = ObjC.Selector("texture2DDescriptorWithPixelFormat:width:height:mipmapped:");
        SetTextureType = ObjC.Selector("setTextureType:");
        SetArrayLength = ObjC.Selector("setArrayLength:");
        SetUsage = ObjC.Selector("setUsage:");
        SetStorageMode = ObjC.Selector("setStorageMode:");
        PassDescriptor = ObjC.Selector("renderPassDescriptor");
        ColorAttachments = ObjC.Selector("colorAttachments");
        SetTexture = ObjC.Selector("setTexture:");
        SetLoadAction = ObjC.Selector("setLoadAction:");
        SetStoreAction = ObjC.Selector("setStoreAction:");
        SetClearColor = ObjC.Selector("setClearColor:");
        SetSlice = ObjC.Selector("setSlice:");
        SetVertexFunction = ObjC.Selector("setVertexFunction:");
        SetFragmentFunction = ObjC.Selector("setFragmentFunction:");
        SetPixelFormat = ObjC.Selector("setPixelFormat:");
        SetBlending = ObjC.Selector("setBlendingEnabled:");
        SetSourceRgb = ObjC.Selector("setSourceRGBBlendFactor:");
        SetDestinationRgb = ObjC.Selector("setDestinationRGBBlendFactor:");
        SetSourceAlpha = ObjC.Selector("setSourceAlphaBlendFactor:");
        SetDestinationAlpha = ObjC.Selector("setDestinationAlphaBlendFactor:");
        SetMinFilter = ObjC.Selector("setMinFilter:");
        SetMagFilter = ObjC.Selector("setMagFilter:");
        SetDevice = ObjC.Selector("setDevice:");
        SetFramebufferOnly = ObjC.Selector("setFramebufferOnly:");
        SetDrawableSize = ObjC.Selector("setDrawableSize:");
        NextDrawable = ObjC.Selector("nextDrawable");
        DrawableTexture = ObjC.Selector("texture");
        SetMaximumDrawableCount = ObjC.Selector("setMaximumDrawableCount:");
        SetDisplaySync = ObjC.Selector("setDisplaySyncEnabled:");
        SetOpaque = ObjC.Selector("setOpaque:");
        SetLabel = ObjC.Selector("setLabel:");
    }
}

/// <summary>Metal's numbers the renderer uses, by MTL*'s names without their prefix.</summary>
internal static class Mtl
{
    public const nint FormatR8 = 10;
    public const nint FormatRgba8 = 70;
    public const nint FormatBgra8 = 80;
    public const nint FormatRgba16Float = 115;
    public const nint FormatBc1 = 130;
    public const nint FormatBc3 = 134;
    public const nint FormatBc7 = 152;

    public const nint Texture2D = 2;
    public const nint Texture2DArray = 3;
    public const nint UsageShaderRead = 1;
    public const nint UsageRenderTarget = 4;
    public const nint StoragePrivate = 2;

    // MTLResourceOptions: shared storage, written by the CPU and only read by the GPU.
    public const nint SharedWriteCombined = 1;
    public const nint Shared = 0;

    public const nint LoadLoad = 1;
    public const nint LoadClear = 2;
    public const nint StoreStore = 1;

    public const nint Triangles = 3;
    public const nint TriangleStrip = 4;

    public const nint BlendZero = 0;
    public const nint BlendOne = 1;
    public const nint BlendOneMinusSourceAlpha = 5;

    public const nint FilterNearest = 0;
    public const nint FilterLinear = 1;

    public const nint StatusCompleted = 4;
    public const nint StatusError = 5;
}

[StructLayout(LayoutKind.Sequential)]
internal struct Viewport
{
    public double X, Y, Width, Height, Near, Far;
}

[StructLayout(LayoutKind.Sequential)]
internal struct ScissorRect
{
    public nint X, Y, Width, Height;
}

[StructLayout(LayoutKind.Sequential)]
internal struct ClearColor
{
    public double R, G, B, A;
}

[StructLayout(LayoutKind.Sequential)]
internal struct Size3
{
    public nint Width, Height, Depth;
}

[StructLayout(LayoutKind.Sequential)]
internal struct Origin3
{
    public nint X, Y, Z;
}
