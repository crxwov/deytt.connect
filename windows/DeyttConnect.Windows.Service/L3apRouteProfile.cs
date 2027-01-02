using System.Text.Json;
using System.Text.Json.Nodes;

namespace DeyttConnect.Windows.Service;

internal static class L3apRouteProfile
{
    public static bool IsL3apTag(string? tag) =>
        !string.IsNullOrWhiteSpace(tag) &&
        tag.StartsWith("route:", StringComparison.Ordinal) &&
        tag.EndsWith(":L3AP", StringComparison.Ordinal);

    public static IReadOnlyDictionary<string, L3apProfile> ParseAll(string profileJson)
    {
        var result = new Dictionary<string, L3apProfile>(StringComparer.Ordinal);
        if (string.IsNullOrWhiteSpace(profileJson))
            return result;
        JsonObject? root;
        try
        {
            root = JsonNode.Parse(profileJson) as JsonObject;
        }
        catch (JsonException)
        {
            return result;
        }
        if (root?["deytt"]?["l3ap_routes"] is not JsonObject routes)
            return result;

        foreach (var (tag, node) in routes)
        {
            if (!IsL3apTag(tag) || node is not JsonObject obj)
                continue;
            var serverAddr = ReadString(obj, "server_addr");
            var pskHex = ReadString(obj, "psk_hex");
            if (string.IsNullOrWhiteSpace(serverAddr) || string.IsNullOrWhiteSpace(pskHex))
                continue;
            var sni = ReadString(obj, "server_name") ?? string.Empty;
            var path = ReadString(obj, "tunnel_path") ?? "/api/v1/sync";
            var lane = ReadString(obj, "lane_mode");
            if (string.IsNullOrWhiteSpace(lane) || string.Equals(lane, "auto", StringComparison.OrdinalIgnoreCase))
                lane = "adaptive";
            var frag = obj["frag_enabled"] is not JsonValue fv || !fv.TryGetValue<bool>(out var b) || b;
            List<int>? hopPorts = null;
            if (obj["hop_ports"] is JsonArray hops)
            {
                hopPorts = [];
                foreach (var item in hops)
                {
                    if (item is JsonValue hv && hv.TryGetValue<int>(out var port) && port is > 0 and <= 65535)
                        hopPorts.Add(port);
                }
            }
            string? tuningJson = obj["tuning"] is JsonObject tuningObj ? tuningObj.ToJsonString() : null;
            var profile = new L3apProfile(serverAddr, sni, pskHex, path, lane, frag, hopPorts, tuningJson);
            try
            {
                L3apSidecarController.ValidateProfile(profile);
                result[tag] = profile;
            }
            catch (ArgumentException)
            {
                // Skip malformed route entries without breaking the rest of the subscription.
            }
        }
        return result;
    }

    public static string GetExecutablePath() =>
        Path.Combine(AppContext.BaseDirectory, OperatingSystem.IsWindows() ? "l3ap.exe" : "l3ap");

    private static string? ReadString(JsonObject obj, string name) =>
        obj[name] is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;
}
