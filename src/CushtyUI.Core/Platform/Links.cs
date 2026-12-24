namespace CushtyUI.Platform;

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

        int colon = address.IndexOf(':');
        if (colon <= 0)
        {
            return false;
        }

        // Read by hand rather than through Uri, which brings international domain names and their tables into every
        // executable (about 100 KB) for a scheme and a host.
        ReadOnlySpan<char> scheme = address.AsSpan(0, colon);
        if (scheme.Equals("mailto", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        bool web = scheme.Equals("http", StringComparison.OrdinalIgnoreCase)
            || scheme.Equals("https", StringComparison.OrdinalIgnoreCase);
        return web && HasHost(address.AsSpan(colon + 1));
    }

    // After a web address's scheme: two slashes, then the authority up to the path, query or fragment: user info up
    // to an @, the host, and a port after a colon. A backslash anywhere is refused, as a share's path has them.
    private static bool HasHost(ReadOnlySpan<char> rest)
    {
        if (!rest.StartsWith("//") || rest.Contains('\\'))
        {
            return false;
        }

        ReadOnlySpan<char> authority = rest[2..];
        int end = authority.IndexOfAny("/?#");
        if (end >= 0)
        {
            authority = authority[..end];
        }

        ReadOnlySpan<char> host = authority[(authority.LastIndexOf('@') + 1)..];
        if (host.StartsWith('['))
        {
            // An IPv6 address, in brackets.
            int close = host.IndexOf(']');
            return close > 1 && IsPort(host[(close + 1)..]) && IsIPv6(host[1..close]);
        }

        int portColon = host.IndexOf(':');
        if (portColon >= 0)
        {
            if (!IsPort(host[portColon..]))
            {
                return false;
            }

            host = host[..portColon];
        }

        if (host.IsEmpty)
        {
            return false;
        }

        foreach (char character in host)
        {
            bool allowed = char.IsAsciiLetterOrDigit(character) || character is '-' or '.' or '_' or '~'
                || character > '\u007f';
            if (!allowed)
            {
                return false;
            }
        }

        return true;
    }

    // Nothing, or a colon and up to five digits, the number at most 65535.
    private static bool IsPort(ReadOnlySpan<char> port)
    {
        const int Highest = 65535;
        if (port.IsEmpty)
        {
            return true;
        }

        if (port[0] != ':')
        {
            return false;
        }

        ReadOnlySpan<char> digits = port[1..];
        return digits.IsEmpty
            || (digits.Length <= 5 && int.TryParse(digits, System.Globalization.NumberStyles.None,
                System.Globalization.CultureInfo.InvariantCulture, out int number) && number <= Highest);
    }

    // Hex digits and colons, an IPv4 address's dots at the end, and a zone after a % (fe80::1%25eth0).
    private static bool IsIPv6(ReadOnlySpan<char> address)
    {
        foreach (char character in address)
        {
            if (!char.IsAsciiLetterOrDigit(character) && character is not ':' and not '.' and not '%')
            {
                return false;
            }
        }

        return address.Contains(':');
    }
}
