using DeyttConnect.Protocol;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Security.Cryptography;
using System.Text;
using DeyttConnect.Shared;
namespace DeyttConnect.Windows.Service;

internal static partial class TunnelProfileBuilder
{
    private static void EnsureLocalGeoRuleSets(JsonObject route, string geositePath, string geoipPath)
    {
        // Always discard user-supplied rule_set entries so untrusted profiles cannot read arbitrary files.
        var ruleSets = new JsonArray();
        route["rule_set"] = ruleSets;

        foreach (var (tag, path) in new[] { ("geosite-ru", geositePath), ("geoip-ru", geoipPath) })
        {
            var localEntry = new JsonObject
            {
                ["tag"] = tag,
                ["type"] = "local",
                ["format"] = "binary",
                ["path"] = path,
            };
            var replaced = false;
            for (var i = 0; i < ruleSets.Count; i++)
            {
                if (ruleSets[i] is JsonObject existing &&
                    string.Equals(ReadString(existing, "tag"), tag, StringComparison.Ordinal))
                {
                    if (!replaced)
                    {
                        ruleSets[i] = localEntry;
                        replaced = true;
                    }
                    else
                    {
                        ruleSets.RemoveAt(i--);
                    }
                }
            }
            if (!replaced)
                ruleSets.Add(localEntry);
        }
    }

    private static bool IsDomainOnlyDirectRule(JsonObject rule) =>
        ReadString(rule, "outbound") == "direct" &&
        !rule.Select(item => item.Key).Any(key =>
            !DomainOnlyKeys.Contains(key) && key is not ("outbound" or "action"));

    private static bool IsLegacyLocalDomainRule(JsonObject rule) =>
        ReadString(rule, "server") == "local-dns" &&
        rule.Select(item => item.Key).All(key =>
            DomainOnlyKeys.Contains(key) || key is "action" or "server");

    private static void AddDomains(JsonArray? source, HashSet<string> target, bool removeLeadingDot)
    {
        if (source is null)
            return;
        foreach (var node in source)
        {
            if (node is not JsonValue value || !value.TryGetValue<string>(out var text) ||
                string.IsNullOrWhiteSpace(text))
                throw new InvalidDataException("Subscription contains an invalid domain bypass rule.");
            target.Add(removeLeadingDot ? text.TrimStart('.') : text);
        }
    }

    private static JsonArray ToJsonArray(IEnumerable<string> values)
    {
        var array = new JsonArray();
        foreach (var value in values.Order(StringComparer.OrdinalIgnoreCase))
            array.Add(value);
        return array;
    }

    private static void SanitizeHysteriaOutbound(JsonObject outbound)
    {
        if (outbound["server_ports"] is not JsonArray serverPorts)
            return;

        var hasServerPort = outbound["server_port"]?.GetValue<int>() is > 0;
        if (hasServerPort)
        {
            outbound.Remove("server_ports");
            outbound.Remove("hop_interval");
            outbound.Remove("hop_interval_max");
            return;
        }

        var validRanges = new JsonArray();
        foreach (var item in serverPorts)
        {
            var str = item?.GetValue<string>()?.Trim();
            if (string.IsNullOrEmpty(str)) continue;
            // DE reserves UDP 28420-28455 for cascade traffic.
            if (str is "20000-50000" or "20000:50000" &&
                outbound["tag"]?.ToString() == "route:DE:HYSTERIA2" &&
                outbound["type"]?.ToString() == "hysteria2")
            {
                validRanges.Add("20000:28419");
                validRanges.Add("28456:50000");
            }
            else if (str.All(char.IsDigit))
                validRanges.Add($"{str}:{str}");
            else if (str.Contains(':') || str.Contains('-'))
                validRanges.Add(str.Replace('-', ':'));
        }

        if (validRanges.Count > 0)
        {
            outbound["server_ports"] = validRanges;
        }
        else
        {
            outbound.Remove("server_ports");
            outbound.Remove("hop_interval");
            outbound.Remove("hop_interval_max");
        }
    }

    private static string? ReadString(JsonObject source, string name) =>
        source[name] is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;
}
