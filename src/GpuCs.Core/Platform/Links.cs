namespace GpuCs.Platform;

/// <summary>
/// Which addresses an app may hand to the desktop to open. A link's address comes from content: pasted HTML, a
/// Markdown document, a mail. The desktop opens whatever it is given with the program registered for it, so a
/// <c>file:</c> address or a Windows share runs the program it names, and a custom scheme starts its handler
/// (<c>ms-msdt:</c>, <c>search-ms:</c>). Only web pages and mail addresses are opened.
/// </summary>
public static class Links
{
    /// <summary>
    /// True for an absolute http or https address with a host, or a mailto address. False for anything else: other
    /// schemes, file paths, shares, relative addresses, and text with control characters or surrounding spaces.
    /// </summary>
    public static bool CanOpen(string? address)
    {
        // Untrimmed, as the desktop would be given it: " file:..." is not a web page with a space before it.
        if (string.IsNullOrWhiteSpace(address) || char.IsWhiteSpace(address[0]) || char.IsWhiteSpace(address[^1]))
        {
            return false;
        }

        foreach (char character in address)
        {
            if (char.IsControl(character))
            {
                return false;
            }
        }

        if (!Uri.TryCreate(address, UriKind.Absolute, out Uri? uri))
        {
            return false;
        }

        return uri.Scheme switch
        {
            "http" or "https" => uri.Host.Length > 0 && !uri.IsUnc,
            "mailto" => true,
            _ => false,
        };
    }
}
