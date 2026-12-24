using System.Buffers;
using System.IO.MemoryMappedFiles;

namespace CushtyUI.Text.FreeType;

/// <summary>
/// A font file mapped into memory and read in place, so a large collection (a CJK font of 20 MB) costs only the pages
/// read. The library, and each shaper and rasterizer reading it, holds a reference; the last to let go unmaps it.
/// </summary>
internal sealed unsafe class MappedFontFile : MemoryManager<byte>
{
    private readonly MemoryMappedFile _mapping;
    private readonly MemoryMappedViewAccessor _view;
    private readonly byte* _data;
    private int _references = 1;

    private MappedFontFile(MemoryMappedFile mapping, MemoryMappedViewAccessor view, byte* data, int length)
    {
        _mapping = mapping;
        _view = view;
        _data = data;
        Length = length;
    }

    /// <summary>The file's size in bytes.</summary>
    public int Length { get; }

    /// <summary>The file at <paramref name="path"/>, mapped; null where it can't be read or is empty.</summary>
    public static MappedFontFile? Open(string path)
    {
        FileStream? stream = null;
        MemoryMappedFile? mapping = null;
        try
        {
            stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            long length = stream.Length;
            if (length == 0 || length > int.MaxValue)
            {
                stream.Dispose();
                return null;
            }

            mapping = MemoryMappedFile.CreateFromFile(
                stream, null, 0, MemoryMappedFileAccess.Read, HandleInheritability.None, leaveOpen: false);
            MemoryMappedViewAccessor view = mapping.CreateViewAccessor(0, length, MemoryMappedFileAccess.Read);
            byte* data = null;
            view.SafeMemoryMappedViewHandle.AcquirePointer(ref data);
            return new MappedFontFile(mapping, view, data + view.PointerOffset, (int)length);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            mapping?.Dispose();
            stream?.Dispose();
            return null;
        }
    }

    /// <summary>Another reference to the file, kept mapped until it too is released.</summary>
    public MappedFontFile Reference()
    {
        Interlocked.Increment(ref _references);
        return this;
    }

    /// <summary>Lets go of a reference; the last unmaps the file.</summary>
    public void Release()
    {
        if (Interlocked.Decrement(ref _references) == 0)
        {
            _view.SafeMemoryMappedViewHandle.ReleasePointer();
            _view.Dispose();
            _mapping.Dispose();
        }
    }

    public override Span<byte> GetSpan() => new(_data, Length);

    public override MemoryHandle Pin(int elementIndex = 0) => new(_data + elementIndex);

    public override void Unpin()
    {
    }

    protected override void Dispose(bool disposing)
    {
    }
}
