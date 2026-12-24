using System.Runtime.InteropServices;
using System.Text;

namespace CushtyUI.Platform.Android;

/// <summary>
/// Console output in Android's log (logcat), a line an entry: an app's standard output and error go nowhere there.
/// </summary>
internal sealed unsafe partial class LogWriter(string tag) : TextWriter
{
    private const int Info = 4;
    private readonly Lock _gate = new();
    private readonly StringBuilder _line = new();
    private readonly byte[] _tag = Encoding.UTF8.GetBytes(tag + "\0");

    public override Encoding Encoding => Encoding.UTF8;

    public override void Write(char value)
    {
        lock (_gate)
        {
            if (value == '\n')
            {
                Flush();
            }
            else if (value != '\r')
            {
                _line.Append(value);
            }
        }
    }

    public override void Flush()
    {
        lock (_gate)
        {
            if (_line.Length == 0)
            {
                return;
            }

            byte[] text = Encoding.UTF8.GetBytes(_line.Append('\0').ToString());
            _line.Clear();
            fixed (byte* tagBytes = _tag, textBytes = text)
            {
                _ = Write(Info, tagBytes, textBytes);
            }
        }
    }

    [LibraryImport("liblog.so", EntryPoint = "__android_log_write")]
    private static partial int Write(int priority, byte* tag, byte* text);
}
