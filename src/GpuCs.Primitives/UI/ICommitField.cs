namespace GpuCs.UI;

/// <summary>A field the element tree reads back when editing ends (Enter, or focus leaving it).</summary>
internal interface ICommitField
{
    /// <summary>Reads the text into the value and shows the value again; true if the value changed.</summary>
    bool Commit();
}
