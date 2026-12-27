using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace DeyttConnect.Protocol;

public static class XrayRouteProfile
{
    private const string AutoTag = "route:AUTO:VLESS";

    public sealed record Runtime(string Profile, string Xray, IReadOnlyList<int> Ports)
    {
        public IReadOnlyDictionary<string, int> LocalPorts { get; init; } = new Dictionary<string, int>();
    }

    public static void Validate(string profile) => NativeCore.ValidateXrayRoutes(profile);

    public static IReadOnlyDictionary<string, string> DescribeTransports(JsonElement profile) =>
        NativeCore.DescribeXrayTransports(profile.GetRawText());

    public static async Task<Runtime?> PrepareAsync(string profile,
        Func<string, CancellationToken, Task<IPAddress[]>> resolve, CancellationToken cancellationToken,
        string? selectedRouteTag = null)
    {
        var uniqueHosts = NativeCore.GetXrayUniqueHosts(profile, selectedRouteTag);
        if (uniqueHosts.Count == 0)
            return null;

        var resolvedPairs = await Task.WhenAll(uniqueHosts.Select(async host =>
        {
            var resolved = await resolve(host, cancellationToken).ConfigureAwait(false);
            var address = resolved.FirstOrDefault(ip => ip.AddressFamily == AddressFamily.InterNetwork)
                ?? throw new InvalidDataException("Xray endpoint has no IPv4 address.");
            return (Host: host, Address: address.ToString());
        })).ConfigureAwait(false);
        var addresses = resolvedPairs.ToDictionary(pair => pair.Host, pair => pair.Address, StringComparer.Ordinal);

        var root = JsonNode.Parse(profile)?.AsObject();
        var routeEntries = root?["deytt"]?["xray_routes"]?["routes"] as JsonObject;
        if (routeEntries is null || routeEntries.Count == 0)
            return null;

        var routeTags = routeEntries.Select(pair => pair.Key).ToList();
        if (!string.IsNullOrWhiteSpace(selectedRouteTag) &&
            selectedRouteTag != AutoTag &&
            !selectedRouteTag.Contains("автоподбор", StringComparison.OrdinalIgnoreCase))
        {
            routeTags = routeTags.Where(tag => tag == selectedRouteTag).ToList();
            if (routeTags.Count == 0)
                return null;
        }

        var reservations = new List<TcpListener>();
        var localPorts = new Dictionary<string, int>(StringComparer.Ordinal);
        try
        {
            foreach (var tag in routeTags)
            {
                var listener = new TcpListener(IPAddress.Loopback, 0);
                listener.Start();
                reservations.Add(listener);
                localPorts[tag] = ((IPEndPoint)listener.LocalEndpoint).Port;
            }
        }
        finally
        {
            foreach (var listener in reservations)
                listener.Stop();
        }

        var prepared = NativeCore.PrepareXrayRuntime(profile, selectedRouteTag, addresses, localPorts);
        if (prepared is null)
            return null;

        return new Runtime(prepared.Profile, prepared.Xray, prepared.Ports)
        {
            LocalPorts = prepared.LocalPorts,
        };
    }
}
