namespace DeyttConnect.Protocol;

public static class CdnLteProfile
{
    public const string RouteTag = "route:DE:LTE";
    private const string Host = "front.deytt.space";

    public static string Attach(string profile, string? encodedMetadata) =>
        NativeCore.AttachCdnLte(profile, encodedMetadata);

    public static bool HasValidMetadata(string profile) =>
        NativeCore.HasValidCdnLteMetadata(profile);

    public static string BuildXrayConfig(string profile, int socksPort)
    {
        if (socksPort is < 1 or > 65535)
            throw new InvalidDataException("CDN LTE SOCKS port is invalid.");
        string? resolvedIp = null;
        try
        {
            var addresses = System.Net.Dns.GetHostAddresses(Host);
            if (addresses.Length > 0)
                resolvedIp = addresses[0].ToString();
        }
        catch { }
        return NativeCore.BuildCdnLteXrayConfig(profile, socksPort, resolvedIp);
    }

    public static string UseSocksPort(string profile, int socksPort)
    {
        if (socksPort is < 1 or > 65535)
            throw new InvalidDataException("CDN LTE SOCKS port is invalid.");
        var resolvedIps = new List<string>();
        try
        {
            foreach (var addr in System.Net.Dns.GetHostAddresses(Host))
                resolvedIps.Add(addr.ToString());
        }
        catch { }
        return NativeCore.UseCdnLteSocksPort(profile, socksPort, resolvedIps);
    }
}
