/// <summary>What the TV is connected by.</summary>
public enum NetworkLink
{
    None,
    Wifi,
    Lan,

    /// <summary>Something else, such as a VPN that doesn't say what it runs over.</summary>
    Other,
}

/// <summary>What the TV is connected by, whether that reaches the internet, and whether through a VPN.</summary>
public readonly record struct NetworkStatus(NetworkLink Link, bool HasInternet, bool HasVpn = false);
