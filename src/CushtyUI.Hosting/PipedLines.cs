using System.Text;

namespace CushtyUI.Hosting;

/// <summary>
/// Lines of UTF-8 from a pipe that another process reads on from when this one ends: never a byte past the line asked
/// for is taken, where a <see cref="StreamReader"/> takes all there is and loses it.
/// </summary>
internal sealed class PipedLines(Stream pipe) : TextReader
{
    private readonly List<byte> _line = [];

    public override string? ReadLine()
    {
        _line.Clear();
        int next = pipe.ReadByte();
        if (next < 0)
        {
            return null;
        }

        while (next >= 0 && next != '\n')
        {
            _line.Add((byte)next);
            next = pipe.ReadByte();
        }

        return Encoding.UTF8.GetString([.. _line]).TrimEnd('\r');
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            pipe.Dispose();
        }

        base.Dispose(disposing);
    }
}
