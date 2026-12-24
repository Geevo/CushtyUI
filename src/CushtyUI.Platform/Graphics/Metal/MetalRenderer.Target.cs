using CushtyUI.Rendering;

namespace CushtyUI.Graphics.Metal;

// What a frame is drawn into: a texture off screen, or a drawable of the window's CAMetalLayer; starting and ending a
// frame; and reading one back.
internal sealed unsafe partial class MetalRenderer
{
    private nint _drawable;        // the layer's, retained from the frame's start to its present
    private nint _drawableTexture; // the drawable's own

    public void Resize(int pixelWidth, int pixelHeight)
    {
        uint width = Math.Min((uint)Math.Max(0, pixelWidth), MaxTextureSide);
        uint height = Math.Min((uint)Math.Max(0, pixelHeight), MaxTextureSide);
        bool alreadyAtSize = width == _width && height == _height;
        if (width == _wantWidth && height == _wantHeight && (_needsReconfigure || alreadyAtSize))
        {
            return;
        }

        _wantWidth = width;
        _wantHeight = height;
        if (!_inFrame)
        {
            _width = width;
            _height = height;
        }

        _needsReconfigure = true;
    }

    private void ConfigureTarget()
    {
        _needsReconfigure = false;
        _width = _wantWidth;
        _height = _wantHeight;
        if (_width == 0 || _height == 0)
        {
            return;
        }

        nint pool = ObjC.PoolPush();
        if (IsOffscreen)
        {
            MakeTexture(ref _targetTexture, _width, _height, 1, _format, target: true);
        }
        else
        {
            // The layer is SDL's, made for its window; the renderer sets what it draws with. A frame with glass is
            // copied into the drawable, so it can't be a target only.
            nint layer = _native.Window;
            ObjC.Call(layer, Sel.SetDevice, _gpu!.Device);
            ObjC.Call(layer, Sel.SetPixelFormat, _format);
            ObjC.Call(layer, Sel.SetFramebufferOnly, 0);
            ObjC.Call(layer, Sel.SetDisplaySync, _pacing == PresentPacing.Immediate ? 0 : 1);
            ObjC.Call(layer, Sel.SetDrawableSize, width: _width, height: _height);
        }

        ObjC.PoolPop(pool);
    }

    public FrameStatus BeginFrame()
    {
        if (_lossReason == null && _needsReconfigure)
        {
            ConfigureTarget();
        }

        if (_lossReason != null)
        {
            return FrameStatus.DeviceLost;
        }

        if (_width == 0 || _height == 0)
        {
            return FrameStatus.Skipped;
        }

        WaitForSlot(_slot);
        if (_lossReason != null)
        {
            return FrameStatus.DeviceLost;
        }

        if (!IsOffscreen && !TakeDrawable())
        {
            return FrameStatus.Skipped;
        }

        _inFrame = true;
        return FrameStatus.Presented;
    }

    // The layer's next drawable, waited for (a second at most) as a swapchain's image is.
    private bool TakeDrawable()
    {
        ReleaseDrawable();
        nint pool = ObjC.PoolPush();
        _drawable = ObjC.Retain(ObjC.Send(_native.Window, Sel.NextDrawable));
        _drawableTexture = _drawable != 0 ? ObjC.Send(_drawable, Sel.DrawableTexture) : 0;
        ObjC.PoolPop(pool);
        return _drawable != 0;
    }

    private void ReleaseDrawable()
    {
        ObjC.Release(ref _drawable);
        _drawableTexture = 0;
    }

    private void CopySceneToWindow()
    {
        nint blit = ObjC.Send(Commands, Sel.BlitEncoder);
        var size = new Size3 { Width = (nint)_width, Height = (nint)_height, Depth = 1 };
        ObjC.SendTextureToTexture(blit, _sceneTexture, size, _drawableTexture);
        ObjC.Call(blit, Sel.EndEncoding);
    }

    private void Present()
    {
        ObjC.Call(Commands, Sel.PresentDrawable, _drawable);
        ReleaseDrawable(); // the command buffer keeps it until it's shown
    }

    public void ReadPixels(Span<byte> rgba)
    {
        if (!IsOffscreen)
        {
            throw new InvalidOperationException("ReadPixels needs an offscreen renderer.");
        }

        if (_targetTexture == 0)
        {
            throw new InvalidOperationException("Nothing has been rendered.");
        }

        int rowBytes = (int)_width * 4;
        int bytes = rowBytes * (int)_height;
        if (rgba.Length < bytes)
        {
            throw new ArgumentException("Buffer too small.", nameof(rgba));
        }

        nint pool = ObjC.PoolPush();
        try
        {
            if (_download == 0 || _downloadBytes < bytes)
            {
                ObjC.Release(ref _download);
                _download = ObjC.Send(_gpu!.Device, Sel.NewBuffer, bytes, Mtl.Shared);
                _downloadBytes = bytes;
            }

            nint commands = ObjC.Send(_queue, Sel.CommandBuffer);
            nint blit = ObjC.Send(commands, Sel.BlitEncoder);
            var size = new Size3 { Width = (nint)_width, Height = (nint)_height, Depth = 1 };
            ObjC.SendTextureToBuffer(blit, _targetTexture, default, size, _download, rowBytes, bytes);
            ObjC.Call(blit, Sel.EndEncoding);
            ObjC.Call(commands, Sel.Commit);
            ObjC.Call(commands, Sel.WaitUntilCompleted);
            new ReadOnlySpan<byte>((void*)ObjC.Send(_download, Sel.Contents), bytes).CopyTo(rgba);
        }
        finally
        {
            ObjC.PoolPop(pool);
        }
    }
}
