using DeyttConnect.Protocol;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Security.Cryptography;
using System.Text;
using DeyttConnect.Shared;
namespace DeyttConnect.Windows.Service;

internal static partial class TunnelProfileBuilder
{
    private static void PruneRouteDependencies(JsonObject root, IEnumerable<string> selectedTags)
    {
        var outbounds = root["outbounds"] as JsonArray
                        ?? throw new InvalidDataException("Subscription has no outbounds.");
        var outboundByTag = outbounds.OfType<JsonObject>()
            .ToDictionary(node => ReadString(node, "tag")!, StringComparer.Ordinal);
        var endpoints = root["endpoints"] as JsonArray ?? new JsonArray();
        var endpointByTag = endpoints.OfType<JsonObject>()
            .ToDictionary(node => ReadString(node, "tag")!, StringComparer.Ordinal);
        var requiredOutboundTags = new HashSet<string>(StringComparer.Ordinal);
        var requiredEndpointTags = new HashSet<string>(StringComparer.Ordinal);
        var pendingTags = new Queue<string>();

        foreach (var tag in selectedTags)
            pendingTags.Enqueue(tag);
        EnqueueTag(root["route"]?["final"]);
        EnqueueRuleTargets(root["route"]?["rules"]);
        if (root["dns"]?["servers"] is JsonArray dnsServers)
            foreach (var server in dnsServers.OfType<JsonObject>())
                EnqueueTag(server["detour"]);

        while (pendingTags.TryDequeue(out var tag))
        {
            if (outboundByTag.TryGetValue(tag, out var outbound))
            {
                if (!requiredOutboundTags.Add(tag))
                    continue;
                EnqueueTag(outbound["detour"]);
                EnqueueTag(outbound["default"]);
                EnqueueTags(outbound["outbounds"]);
            }
            else if (endpointByTag.TryGetValue(tag, out var endpoint))
            {
                if (!requiredEndpointTags.Add(tag))
                    continue;
                EnqueueTag(endpoint["detour"]);
            }
            else
            {
                throw new InvalidDataException("A selected route dependency is unavailable.");
            }
        }

        root["outbounds"] = new JsonArray(outbounds.OfType<JsonObject>()
            .Where(node => requiredOutboundTags.Contains(ReadString(node, "tag")!))
            .Select(node => (JsonNode?)node.DeepClone()).ToArray());
        if (requiredEndpointTags.Count == 0)
            root.Remove("endpoints");
        else
            root["endpoints"] = new JsonArray(endpoints.OfType<JsonObject>()
                .Where(node => requiredEndpointTags.Contains(ReadString(node, "tag")!))
                .Select(node => (JsonNode?)node.DeepClone()).ToArray());

        PruneDnsDependencies(root, requiredOutboundTags, requiredEndpointTags, outboundByTag, endpointByTag);

        void EnqueueRuleTargets(JsonNode? value)
        {
            if (value is not JsonArray rules)
                return;
            foreach (var rule in rules.OfType<JsonObject>())
            {
                EnqueueTag(rule["outbound"]);
                EnqueueRuleTargets(rule["rules"]);
            }
        }

        void EnqueueTags(JsonNode? value)
        {
            if (value is not JsonArray members)
                return;
            foreach (var member in members)
                EnqueueTag(member);
        }

        void EnqueueTag(JsonNode? value)
        {
            if (value is JsonValue jsonValue && jsonValue.TryGetValue<string>(out var dependency) &&
                !string.IsNullOrWhiteSpace(dependency))
                pendingTags.Enqueue(dependency);
        }
    }

    private static void PruneDnsDependencies(JsonObject root, HashSet<string> outboundTags,
        HashSet<string> endpointTags, IReadOnlyDictionary<string, JsonObject> outboundByTag,
        IReadOnlyDictionary<string, JsonObject> endpointByTag)
    {
        if (root["dns"] is not JsonObject dns || dns["servers"] is not JsonArray servers)
            return;

        var requiredDnsTags = new HashSet<string>(StringComparer.Ordinal);
        AddDnsTag(dns["final"]);
        if (dns["rules"] is JsonArray rules)
        {
            foreach (var rule in rules.OfType<JsonObject>())
                AddDnsTag(rule["server"]);
        }
        if (root["route"] is JsonObject route)
            AddDnsTag(route["default_domain_resolver"]);
        foreach (var tag in outboundTags)
            AddDnsTag(outboundByTag[tag]["domain_resolver"]);
        foreach (var tag in endpointTags)
            AddDnsTag(endpointByTag[tag]["domain_resolver"]);

        if (requiredDnsTags.Count == 0)
            return;
        var serversByTag = servers.OfType<JsonObject>()
            .Where(server => ReadString(server, "tag") is { Length: > 0 })
            .GroupBy(server => ReadString(server, "tag")!, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.First(), StringComparer.Ordinal);
        if (requiredDnsTags.Any(tag => !serversByTag.ContainsKey(tag)))
            return;

        var pendingDnsTags = new Queue<string>(requiredDnsTags);
        while (pendingDnsTags.TryDequeue(out var tag))
        {
            if (!serversByTag.TryGetValue(tag, out var server))
                return;
            if (ReadDnsTag(server["domain_resolver"]) is { } resolverTag && requiredDnsTags.Add(resolverTag))
                pendingDnsTags.Enqueue(resolverTag);
        }

        dns["servers"] = new JsonArray(servers.OfType<JsonObject>()
            .Where(server => ReadString(server, "tag") is not { Length: > 0 } tag ||
                             requiredDnsTags.Contains(tag))
            .Select(server => (JsonNode?)server.DeepClone()).ToArray());

        void AddDnsTag(JsonNode? value)
        {
            if (ReadDnsTag(value) is { } tag)
                requiredDnsTags.Add(tag);
        }

        static string? ReadDnsTag(JsonNode? value)
        {
            if (value is JsonObject options)
                value = options["server"];
            return value is JsonValue jsonValue && jsonValue.TryGetValue<string>(out var tag) &&
                   !string.IsNullOrWhiteSpace(tag) ? tag : null;
        }
    }

    private static string AwgConfigTag(string routeTag, string? awgConfig) =>
        awgConfig is null ? routeTag : AwgEndpointTag(routeTag);

    private static bool IsAwgRoute(string routeTag)
    {
        if (routeTag is "awg15" or "awg31")
            return true;
        var prefixLength = routeTag.StartsWith("awg15:", StringComparison.Ordinal) ? 6 :
            routeTag.StartsWith("awg31:", StringComparison.Ordinal) ? 6 : 0;
        if (prefixLength == 0 || routeTag.Length > 178 || routeTag.Length == prefixLength)
            return false;
        return routeTag.AsSpan(prefixLength).IndexOfAnyExcept(
            "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789_-".AsSpan()) < 0;
    }

    internal static string AwgEndpointTag(string routeTag)
    {
        if (!IsAwgRoute(routeTag))
            throw new InvalidDataException("The AmneziaWG route identifier is invalid.");
        var digest = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(routeTag))).ToLowerInvariant();
        return "deytt-awg-" + digest[..16];
    }

    private static void ApplyDomainBypass(JsonObject root, JsonObject route,
        IReadOnlyList<string>? customBypassDomains,
        IReadOnlyList<string>? customBypassProcesses,
        bool isVpnOnly,
        string engineTag,
        string? geoDirectory = null,
        bool usesLocalXray = false,
        bool usesLocalL3ap = false,
        string? l3apServerIp = null)
    {
        var routeRules = route["rules"] as JsonArray
                         ?? throw new InvalidDataException("Subscription route rules are invalid.");
        var suffixes = new HashSet<string>(["ru", "xn--p1ai"], StringComparer.OrdinalIgnoreCase);
        var exact = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var rule in routeRules.OfType<JsonObject>())
        {
            if (!IsDomainOnlyDirectRule(rule))
                continue;

            AddDomains(rule["domain_suffix"] as JsonArray, suffixes, removeLeadingDot: true);
            AddDomains(rule["domain"] as JsonArray, exact, removeLeadingDot: false);
        }

        var customSuffixes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var customExact = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (customBypassDomains is not null)
        {
            foreach (var domain in customBypassDomains)
            {
                var trimmed = domain.Trim().ToLowerInvariant();
                if (string.IsNullOrWhiteSpace(trimmed)) continue;
                if (trimmed.StartsWith("*."))
                {
                    customSuffixes.Add(trimmed[2..]);
                }
                else if (trimmed.StartsWith('.'))
                {
                    customSuffixes.Add(trimmed[1..]);
                }
                else
                {
                    customExact.Add(trimmed);
                    customSuffixes.Add(trimmed);
                }
            }
        }

        var processRules = new List<JsonObject>();
        if (customBypassProcesses is not null)
        {
            var validProcesses = customBypassProcesses
                .Select(p => p.Trim())
                .Where(p => !string.IsNullOrWhiteSpace(p))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            if (validProcesses.Count > 0)
            {
                var procArr = new JsonArray();
                var added = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var p in validProcesses)
                {
                    var baseName = p.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? p[..^4] : p;
                    var withExe = baseName + ".exe";

                    if (added.Add(p)) procArr.Add(p);
                    if (added.Add(baseName)) procArr.Add(baseName);
                    if (added.Add(withExe)) procArr.Add(withExe);

                    var pLower = p.ToLowerInvariant();
                    if (added.Add(pLower)) procArr.Add(pLower);
                    var baseLower = baseName.ToLowerInvariant();
                    if (added.Add(baseLower)) procArr.Add(baseLower);
                    var exeLower = withExe.ToLowerInvariant();
                    if (added.Add(exeLower)) procArr.Add(exeLower);
                }
                processRules.Add(new JsonObject
                {
                    ["process_name"] = procArr,
                    ["outbound"] = isVpnOnly ? engineTag : "direct",
                });
            }
        }

        var ipv6Reject = new JsonObject
        {
            ["ip_version"] = 6,
            ["action"] = "reject",
        };

        var clientProcess = GetClientProcessName(OperatingSystem.IsWindows());
        var xrayProcess = GetXrayProcessName(OperatingSystem.IsWindows());
        var customRuleNodes = new JsonArray();
        if (!string.IsNullOrWhiteSpace(l3apServerIp) && System.Net.IPAddress.TryParse(l3apServerIp, out var parsedL3apIp))
        {
            var prefix = parsedL3apIp.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6 ? 128 : 32;
            customRuleNodes.Add(new JsonObject
            {
                ["ip_cidr"] = new JsonArray($"{parsedL3apIp}/{prefix}"),
                ["outbound"] = "direct",
            });
        }
        if (usesLocalXray)
            customRuleNodes.Add(new JsonObject { ["process_name"] = new JsonArray(xrayProcess), ["outbound"] = "direct" });
        customRuleNodes.Add(new JsonObject { ["process_name"] = new JsonArray(clientProcess), ["outbound"] = engineTag });
        customRuleNodes.Add(new JsonObject
        {
            ["process_name"] = new JsonArray(OperatingSystem.IsWindows() ? "l3ap.exe" : "l3ap"),
            ["outbound"] = "direct",
        });
        customRuleNodes.Add(new JsonObject { ["domain_suffix"] = new JsonArray("deytt.space"), ["outbound"] = engineTag });
        // The embedded map runs in a shared WebView2 executable.
        customRuleNodes.Add(new JsonObject { ["domain"] = new JsonArray("photon.komoot.io"), ["outbound"] = engineTag });
        foreach (var pr in processRules)
            customRuleNodes.Add(pr);

        if (isVpnOnly)
        {
            if (customSuffixes.Count > 0)
                customRuleNodes.Add(new JsonObject { ["domain_suffix"] = ToJsonArray(customSuffixes), ["outbound"] = engineTag });
            if (customExact.Count > 0)
                customRuleNodes.Add(new JsonObject { ["domain"] = ToJsonArray(customExact), ["outbound"] = engineTag });
        }
        else
        {
            foreach (var s in customSuffixes) suffixes.Add(s);
            foreach (var e in customExact) exact.Add(e);
            customRuleNodes.Add(new JsonObject { ["domain_suffix"] = ToJsonArray(suffixes), ["outbound"] = "direct" });
            if (exact.Count > 0)
                customRuleNodes.Add(new JsonObject { ["domain"] = ToJsonArray(exact), ["outbound"] = "direct" });
        }

        string? geositeRulePath = null;
        string? geoipRulePath = null;
        if (!isVpnOnly && !string.IsNullOrWhiteSpace(geoDirectory))
        {
            var candidateGeosite = Path.Combine(geoDirectory, "geosite-ru.srs");
            var candidateGeoip = Path.Combine(geoDirectory, "geoip-ru.srs");
            if (File.Exists(candidateGeosite) && File.Exists(candidateGeoip))
            {
                geositeRulePath = candidateGeosite;
                geoipRulePath = candidateGeoip;
                EnsureLocalGeoRuleSets(route, geositeRulePath, geoipRulePath);
                customRuleNodes.Add(new JsonObject
                {
                    ["rule_set"] = new JsonArray("geosite-ru", "geoip-ru"),
                    ["outbound"] = "direct",
                });
            }
        }

        var merged = new JsonArray();
        var inserted = false;
        var hasIpv6Rule = routeRules.OfType<JsonObject>().Any(r => r["ip_version"]?.GetValue<int>() == 6);
        foreach (var rule in routeRules)
        {
            if (!inserted && rule is JsonObject obj &&
                ReadString(obj, "action") is not ("sniff" or "hijack-dns") &&
                !IsBootstrapDirectRule(obj))
            {
                if (!hasIpv6Rule)
                    merged.Add(ipv6Reject.DeepClone());
                foreach (var node in customRuleNodes)
                    merged.Add(node?.DeepClone());
                inserted = true;
            }
            merged.Add(rule?.DeepClone());
        }
        if (!inserted)
        {
            if (!hasIpv6Rule)
                merged.Add(ipv6Reject.DeepClone());
            foreach (var node in customRuleNodes)
                merged.Add(node?.DeepClone());
        }
        route["rules"] = merged;

        var dns = root["dns"] as JsonObject
                  ?? throw new InvalidDataException("Subscription has no DNS policy.");
        dns["strategy"] = "ipv4_only";
        dns["reverse_mapping"] = true;

        if (isVpnOnly)
        {
            var dnsServers = dns["servers"] as JsonArray;
            var remoteDnsTag = dnsServers?.OfType<JsonObject>()
                .FirstOrDefault(s => ReadString(s, "tag") != "local-dns")?["tag"]?.GetValue<string>()
                ?? "remote-dns";

            var dnsRules = new JsonArray();
            if (customSuffixes.Count > 0)
            {
                dnsRules.Add(new JsonObject
                {
                    ["domain_suffix"] = ToJsonArray(customSuffixes),
                    ["action"] = "route",
                    ["server"] = remoteDnsTag,
                });
            }
            if (customExact.Count > 0)
            {
                dnsRules.Add(new JsonObject
                {
                    ["domain"] = ToJsonArray(customExact),
                    ["action"] = "route",
                    ["server"] = remoteDnsTag,
                });
            }
            dns["rules"] = dnsRules;
            dns["final"] = "local-dns";
        }
        else
        {
            var dnsRules = new JsonArray
            {
                new JsonObject
                {
                    ["domain_suffix"] = ToJsonArray(suffixes),
                    ["action"] = "route",
                    ["server"] = "local-dns",
                },
            };
            if (exact.Count > 0)
            {
                dnsRules.Add(new JsonObject
                {
                    ["domain"] = ToJsonArray(exact),
                    ["action"] = "route",
                    ["server"] = "local-dns",
                });
            }
            if (geositeRulePath is not null)
            {
                dnsRules.Add(new JsonObject
                {
                    ["rule_set"] = new JsonArray("geosite-ru"),
                    ["action"] = "route",
                    ["server"] = "local-dns",
                });
            }

            if (dns["rules"] is JsonArray originalDnsRules)
            {
                foreach (var node in originalDnsRules)
                {
                    if (node is not JsonObject rule || !IsLegacyLocalDomainRule(rule))
                        dnsRules.Add(node?.DeepClone());
                }
            }
            dns["rules"] = dnsRules;
        }

        // Windows DNS Client can own the lookup instead of the requesting process.
        // Keep the engine's bootstrap resolver separate from client lookups.
        if (dns["servers"] is JsonArray resolvers &&
            resolvers.OfType<JsonObject>().FirstOrDefault(s => ReadString(s, "tag") == "remote-dns") is { } remote)
        {
            remote["detour"] = engineTag;
            var rules = dns["rules"]!.AsArray();
            rules.Insert(0, new JsonObject
            {
                ["process_name"] = new JsonArray(clientProcess),
                ["action"] = "route", ["server"] = "remote-dns",
            });
            rules.Insert(1, new JsonObject
            {
                ["domain_suffix"] = new JsonArray("deytt.space", "github.com", "githubusercontent.com",
                    "api.ipify.org", "ipinfo.io", "photon.komoot.io"),
                ["action"] = "route", ["server"] = "remote-dns",
            });
            if (resolvers.OfType<JsonObject>().Any(s => ReadString(s, "tag") == "local-dns"))
            {
                if (usesLocalXray)
                {
                    rules.Insert(0, new JsonObject
                    {
                        ["process_name"] = new JsonArray(xrayProcess),
                        ["action"] = "route",
                        ["server"] = "local-dns",
                    });
                }
                if (usesLocalL3ap)
                {
                    rules.Insert(0, new JsonObject
                    {
                        ["process_name"] = new JsonArray(OperatingSystem.IsWindows() ? "l3ap.exe" : "l3ap"),
                        ["action"] = "route",
                        ["server"] = "local-dns",
                    });
                }
            }
        }
    }

    private static bool IsBootstrapDirectRule(JsonObject rule) =>
        ReadString(rule, "outbound") == "direct" &&
        ((rule["ip_is_private"] is JsonValue isPrivate && isPrivate.TryGetValue<bool>(out var flag) && flag) ||
         rule.ContainsKey("ip_cidr"));

    internal static string GetClientProcessName(bool isWindows) =>
        isWindows ? "DeyttConnect.Windows.exe" : "DeyttConnect.Windows";

    internal static string GetXrayProcessName(bool isWindows) =>
        isWindows ? "xray.exe" : "xray";

}
