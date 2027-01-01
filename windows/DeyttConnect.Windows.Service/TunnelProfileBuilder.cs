using DeyttConnect.Protocol;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Security.Cryptography;
using System.Text;
using DeyttConnect.Shared;

namespace DeyttConnect.Windows.Service;

internal static partial class TunnelProfileBuilder
{
    private static readonly HashSet<string> DomainOnlyKeys =
        ["domain", "domain_suffix", "domain_keyword", "domain_regex"];

    private static void ValidateAutomaticRoute(JsonArray outbounds, string autoTag, IReadOnlyDictionary<string, int>? localPorts)
    {
        var byTag = outbounds.OfType<JsonObject>().ToDictionary(
            outbound => ReadString(outbound, "tag")!, StringComparer.Ordinal);
        var automatic = byTag[autoTag];
        if (ReadString(automatic, "type") is not ("urltest" or "selector") || automatic["outbounds"] is not JsonArray members)
            throw new InvalidDataException("Automatic route must select subscription servers.");

        var candidates = members.OfType<JsonValue>()
            .Select(member => member.TryGetValue<string>(out var tag) ? tag : null)
            .OfType<string>()
            .Where(tag => byTag.TryGetValue(tag, out var outbound) &&
                          string.IsNullOrEmpty(ReadString(outbound, "detour")) &&
                          ((RouteRegion.TryParseTag(tag, out _, out _) &&
                            ReadString(outbound, "type") is "vless" or "trojan" or "hysteria2" or "tuic" or "anytls") ||
                           (localPorts is not null && localPorts.TryGetValue(tag, out var port) &&
                            !tag.StartsWith("route:RU:", StringComparison.Ordinal) &&
                            ReadString(outbound, "type") == "socks" && ReadString(outbound, "server") == "127.0.0.1" &&
                            outbound["server_port"] is JsonValue value && value.TryGetValue<int>(out var actual) && actual == port)))
            .Distinct(StringComparer.Ordinal).ToArray();
        if (candidates.Length == 0)
            throw new InvalidDataException("The subscription has no servers for automatic selection.");

        automatic["outbounds"] = new JsonArray(candidates.Select(tag => (JsonNode?)JsonValue.Create(tag)).ToArray());
        if (ReadString(automatic, "default") is { } defaultTag && !candidates.Contains(defaultTag, StringComparer.Ordinal))
            automatic.Remove("default");
    }

    public static IReadOnlyList<string> GetTunAddresses(string runtimeProfile)
    {
        var root = JsonNode.Parse(runtimeProfile) as JsonObject
                   ?? throw new InvalidDataException("Windows tunnel profile is invalid.");
        var inbounds = root["inbounds"] as JsonArray;
        var tun = inbounds?.OfType<JsonObject>()
            .FirstOrDefault(inbound => ReadString(inbound, "type") == "tun");
        if (tun is null || tun["address"] is not JsonArray addresses)
            throw new InvalidDataException("Windows tunnel profile has no TUN address.");

        var result = new List<string>(addresses.Count);
        foreach (var node in addresses)
        {
            if (node is not JsonValue value || !value.TryGetValue<string>(out var address) ||
                string.IsNullOrWhiteSpace(address))
                throw new InvalidDataException("Windows tunnel profile has an invalid TUN address.");
            result.Add(address);
        }
        if (result.Count == 0)
            throw new InvalidDataException("Windows tunnel profile has no TUN address.");
        return result;
    }

    private static readonly HashSet<string> AllowedOutboundTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        "vless", "trojan", "hysteria2", "tuic", "anytls", "direct", "block", "urltest", "selector", "socks",
    };

    private static readonly HashSet<string> ForbiddenPathKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        "executable_path", "data_directory", "state_directory",
        "certificate_path", "key_path", "private_key_path", "path",
    };

    private static readonly HashSet<string> HttpTransportTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        "ws", "http", "httpupgrade",
    };

    private static bool IsSafeHttpTransportPath(JsonNode? value)
    {
        if (value is not JsonValue jsonValue || !jsonValue.TryGetValue<string>(out var path))
            return false;
        return path.Length is > 0 and <= 256 &&
               path[0] == '/' &&
               !path.Contains('\\') &&
               !path.Contains("..", StringComparison.Ordinal) &&
               !path.Any(char.IsControl);
    }

    private static void StripForbiddenPathKeys(JsonNode? node, bool allowHttpTransportPath = false)
    {
        if (node is JsonObject obj)
        {
            var keepTransportPath = allowHttpTransportPath &&
                                    HttpTransportTypes.Contains(ReadString(obj, "type") ?? string.Empty) &&
                                    IsSafeHttpTransportPath(obj["path"]);
            foreach (var key in ForbiddenPathKeys)
            {
                if (keepTransportPath && string.Equals(key, "path", StringComparison.OrdinalIgnoreCase))
                    continue;
                obj.Remove(key);
            }
            foreach (var kv in obj)
            {
                var isOutboundTransport = allowHttpTransportPath == false &&
                                          string.Equals(kv.Key, "transport", StringComparison.OrdinalIgnoreCase);
                StripForbiddenPathKeys(kv.Value, isOutboundTransport);
            }
        }
        else if (node is JsonArray arr)
        {
            foreach (var item in arr)
                StripForbiddenPathKeys(item);
        }
    }

    private static HashSet<int> AllowedLocalSocksPorts(int? cdnLteSocksPort, IReadOnlyDictionary<string, int>? localPorts)
    {
        var allowed = new HashSet<int>();
        if (cdnLteSocksPort is int port)
            allowed.Add(port);
        if (localPorts is not null)
        {
            foreach (var value in localPorts.Values)
                allowed.Add(value);
        }
        return allowed;
    }

    public static string Build(string profileJson, string selectedTag, string? awgConfig = null,
        string? upstreamInterface = null,
        IReadOnlyList<string>? customBypassDomains = null,
        IReadOnlyList<string>? customBypassProcesses = null,
        string? splitTunnelMode = null, bool pruneUnusedDependencies = true,
        int? cdnLteSocksPort = null, IReadOnlyDictionary<string, int>? localPorts = null,
        string? geoDirectory = null, bool deferSocksValidationForProbe = false,
        int? l3apSocksPort = null, string? l3apUsername = null, string? l3apPassword = null,
        string? l3apServerIp = null)
    {
        if (selectedTag == CdnLteProfile.RouteTag)
        {
            if (cdnLteSocksPort is not int port || !CdnLteProfile.HasValidMetadata(profileJson))
                throw new InvalidDataException("CDN LTE route metadata or local Xray port is unavailable.");
            profileJson = CdnLteProfile.UseSocksPort(profileJson, port);
        }

        JsonObject root;
        try
        {
            root = JsonNode.Parse(profileJson) as JsonObject
                   ?? throw new InvalidDataException("Subscription must be an object.");
        }
        catch (JsonException error)
        {
            throw new InvalidDataException("Subscription JSON is invalid.", error);
        }

        // Runtime diagnostics belong to the service's bounded pipe readers.
        // Subscription logging can suppress startup errors or write arbitrary
        // paths as SYSTEM; always emit errors to the engine's console instead.
        root["log"] = new JsonObject
        {
            ["disabled"] = false,
            ["level"] = "error",
        };

        // Privileged service security boundaries: user profiles must never control
        // engine cache file paths, certificates, experimental features, or local services.
        root.Remove("experimental");
        root.Remove("certificate");
        root.Remove("services");

        var inboundArray = root["inbounds"] as JsonArray
                           ?? throw new InvalidDataException("Subscription has no inbounds.");
        var tunInbound = inboundArray.OfType<JsonObject>()
            .FirstOrDefault(inbound => ReadString(inbound, "type") == "tun");
        if (tunInbound is null || tunInbound["address"] is not JsonArray)
            throw new InvalidDataException("Subscription has an unsupported Windows inbound.");
        // The subscription may also contain proxy inbounds. Windows only needs its TUN;
        // dropping the others avoids exposing subscription listeners from the privileged service.
        var tun = (JsonObject)tunInbound.DeepClone();
        // The shared profile includes an Android-only field that this engine rejects.
        tun.Remove("dns_mode");
        // A subscription's generic name can collide with other sing-box clients.
        tun["interface_name"] = EngineController.PrimaryTunInterfaceName;
        if (tun["address"] is JsonArray addresses &&
            !addresses.Any(node => node is JsonValue val && val.TryGetValue<string>(out var text) && text.Contains(':')))
        {
            addresses.Add("fdfe:dcba:9876::1/126");
        }
        tun["auto_route"] = true;
        tun["strict_route"] = OperatingSystem.IsWindows();
        if (OperatingSystem.IsLinux())
        {
            tun["route_exclude_address"] = new JsonArray(
                "10.0.0.0/8", "172.16.0.0/12", "192.168.0.0/16", "169.254.0.0/16",
                "fc00::/7", "fe80::/10");
        }
        tun["mtu"] = 1400;
        tun["stack"] = "mixed";
        root["inbounds"] = new JsonArray(tun);

        var outboundArray = root["outbounds"] as JsonArray
                            ?? throw new InvalidDataException("Subscription has no outbounds.");
        var allowedSocksPorts = AllowedLocalSocksPorts(cdnLteSocksPort, localPorts);
        if (l3apSocksPort is int l3Port)
            allowedSocksPorts.Add(l3Port);
        var tags = new HashSet<string>(StringComparer.Ordinal);
        foreach (var node in outboundArray)
        {
            if (node is not JsonObject outbound || ReadString(outbound, "tag") is not { Length: > 0 } tag ||
                !tags.Add(tag))
                throw new InvalidDataException("Subscription has invalid outbound tags.");

            var outboundType = ReadString(outbound, "type");
            if (string.IsNullOrEmpty(outboundType) || !AllowedOutboundTypes.Contains(outboundType))
                throw new InvalidDataException($"Unsupported outbound type: {outboundType ?? "<empty>"}.");
            StripForbiddenPathKeys(outbound);

            SanitizeHysteriaOutbound(outbound);
            if (ReadString(outbound, "type") == "tuic")
            {
                // shortcut: the pinned Windows core rejects shared QUIC packet-size fields; pass them through after an engine upgrade.
                outbound.Remove("initial_packet_size");
                outbound.Remove("disable_path_mtu_discovery");
            }
        }

        // Never trust user-supplied endpoints (e.g. tailscale/wireguard with file paths).
        // Only the service-parsed AWG endpoint added below is allowed.
        var usedTags = new HashSet<string>(tags, StringComparer.Ordinal);
        root.Remove("endpoints");
        JsonArray? endpointArray = null;

        var autoTag = tags.FirstOrDefault(tag => tag.Contains("автоподбор", StringComparison.OrdinalIgnoreCase));
        const string chainTag = "route:RU-DE:CHAIN";
        if (autoTag is null)
            throw new InvalidDataException("Subscription has no supported automatic route.");

        string engineTag;
        if (awgConfig is not null)
        {
            if (!IsAwgRoute(selectedTag))
                throw new InvalidDataException("An AmneziaWG profile was supplied for a non-AmneziaWG route.");
            engineTag = AwgEndpointTag(selectedTag);
            if (!usedTags.Add(engineTag))
                throw new InvalidDataException("The AmneziaWG endpoint tag conflicts with the subscription.");
            endpointArray = new JsonArray(WindowsAwgProfileParser.Parse(awgConfig, engineTag));
            root["endpoints"] = endpointArray;
            if (root["route"] is JsonObject awgRoute && awgRoute["rules"] is JsonArray awgRules)
            {
                var retainedRules = new JsonArray();
                foreach (var rule in awgRules.OfType<JsonObject>())
                {
                    if (ReadString(rule, "outbound") == "direct" ||
                        ReadString(rule, "action") is "sniff" or "hijack-dns")
                        retainedRules.Add(rule.DeepClone());
                }
                awgRoute["rules"] = retainedRules;
            }
        }
        else if (L3apRouteProfile.IsL3apTag(selectedTag))
        {
            if (l3apSocksPort is not int port || string.IsNullOrEmpty(l3apUsername) || string.IsNullOrEmpty(l3apPassword))
                throw new InvalidDataException("The selected l3ap/2 loopback proxy is unavailable.");
            if (tags.Contains(selectedTag))
                throw new InvalidDataException("The l3ap/2 route tag conflicts with the subscription.");
            outboundArray.Add(new JsonObject
            {
                ["type"] = "socks",
                ["tag"] = selectedTag,
                ["server"] = "127.0.0.1",
                ["server_port"] = port,
                ["username"] = l3apUsername,
                ["password"] = l3apPassword,
            });
            tags.Add(selectedTag);
            engineTag = selectedTag;
        }
        else
        {
            if (IsAwgRoute(selectedTag))
                throw new InvalidDataException("The selected AmneziaWG profile is unavailable.");
            if (selectedTag != autoTag && selectedTag != chainTag && selectedTag != CdnLteProfile.RouteTag &&
                !RouteRegion.TryParseTag(selectedTag, out _, out _))
                throw new InvalidDataException("Selected route is not supported.");
            if (!tags.Contains(selectedTag))
                throw new InvalidDataException("Selected route is unavailable in the subscription.");
            if (selectedTag == autoTag)
                ValidateAutomaticRoute(outboundArray, autoTag, localPorts);
            engineTag = selectedTag;
        }

        var isVpnOnly = string.Equals(splitTunnelMode, "vpn_only", StringComparison.OrdinalIgnoreCase);

        if (!tags.Contains("direct"))
        {
            outboundArray.Add(new JsonObject { ["type"] = "direct", ["tag"] = "direct" });
            tags.Add("direct");
        }

        var route = root["route"] as JsonObject
                    ?? throw new InvalidDataException("Subscription has no route policy.");
        // Always discard user-supplied rule_set entries and file paths before trusted rules are added.
        route.Remove("rule_set");
        StripForbiddenPathKeys(route);
        route["final"] = isVpnOnly ? "direct" : engineTag;
        route["auto_detect_interface"] = upstreamInterface is null;
        if (upstreamInterface is null)
            route.Remove("default_interface");
        else
            route["default_interface"] = upstreamInterface;
        route["find_process"] = true;
        if (root["dns"] is JsonObject dns)
        {
            StripForbiddenPathKeys(dns);
            if (dns["servers"] is JsonArray servers)
            {
                foreach (var server in servers.OfType<JsonObject>())
                {
                    if (server.ContainsKey("detour") && ReadString(server, "tag") != "local-dns")
                        server["detour"] = engineTag;
                }
            }
        }

        var usesLocalXray = cdnLteSocksPort.HasValue || (localPorts is { Count: > 0 });
        ApplyDomainBypass(root, route, customBypassDomains, customBypassProcesses, isVpnOnly, engineTag, geoDirectory, usesLocalXray, l3apSocksPort.HasValue, l3apServerIp);
        if (awgConfig is not null)
        {
            var rules = route["rules"] as JsonArray ?? new JsonArray();
            if (route["rules"] is null)
                route["rules"] = rules;
            rules.Add(CreateAwgResolveRule((JsonObject)endpointArray![0]!));
        }
        // The core starts unused endpoints too; their bootstrap failures must not abort the selected route.
        if (pruneUnusedDependencies)
            PruneRouteDependencies(root, [engineTag]);
        if (!deferSocksValidationForProbe)
            ValidateLocalSocksOutbounds(root["outbounds"] as JsonArray
                ?? throw new InvalidDataException("Subscription has no outbounds."), allowedSocksPorts);
        root.Remove("deytt");
        return root.ToJsonString(new JsonSerializerOptions { WriteIndented = false });
    }

    private static void ValidateLocalSocksOutbounds(JsonArray outbounds, HashSet<int> allowedPorts)
    {
        foreach (var outbound in outbounds.OfType<JsonObject>())
        {
            if (!string.Equals(ReadString(outbound, "type"), "socks", StringComparison.OrdinalIgnoreCase))
                continue;

            var server = ReadString(outbound, "server");
            var port = outbound["server_port"] is JsonValue value && value.TryGetValue<int>(out var parsedPort)
                ? parsedPort
                : -1;
            if (!string.Equals(server, "127.0.0.1", StringComparison.Ordinal) || !allowedPorts.Contains(port))
                throw new InvalidDataException("Subscription SOCKS outbound must target an approved local port.");
        }
    }

    public static string BuildProbeProfile(string profileJson, IReadOnlyList<ProbeRouteEndpoint> endpoints,
        string? upstreamInterface = null, IReadOnlyDictionary<string, int>? localPorts = null)
    {
        if (endpoints.Count is < 1 or > 32 ||
            endpoints.Select(endpoint => endpoint.RouteTag).Distinct(StringComparer.Ordinal).Count() != endpoints.Count ||
            endpoints.Select(endpoint => endpoint.Port).Distinct().Count() != endpoints.Count)
            throw new InvalidDataException("The diagnostic route list is invalid.");

        foreach (var endpoint in endpoints)
        {
            if (endpoint.Port is < 1 or > 65535 || string.IsNullOrWhiteSpace(endpoint.Username) ||
                string.IsNullOrWhiteSpace(endpoint.Password))
                throw new InvalidDataException("A diagnostic proxy endpoint is invalid.");
            _ = Build(profileJson, endpoint.RouteTag, endpoint.AwgConfig, upstreamInterface, localPorts: localPorts);
        }

        var root = JsonNode.Parse(Build(profileJson, endpoints[0].RouteTag,
            endpoints[0].AwgConfig, upstreamInterface, pruneUnusedDependencies: false, localPorts: localPorts,
            deferSocksValidationForProbe: true)) as JsonObject
                   ?? throw new InvalidDataException("Subscription JSON is invalid.");
        var endpointArray = root["endpoints"] as JsonArray ?? new JsonArray();
        var endpointTags = new HashSet<string>(StringComparer.Ordinal);
        foreach (var node in endpointArray.OfType<JsonObject>())
            if (ReadString(node, "tag") is { Length: > 0 } tag)
                endpointTags.Add(tag);
        foreach (var probeEndpoint in endpoints.Where(endpoint => endpoint.AwgConfig is not null))
        {
            var awgTag = AwgEndpointTag(probeEndpoint.RouteTag);
            if (endpointTags.Add(awgTag))
                endpointArray.Add(WindowsAwgProfileParser.Parse(probeEndpoint.AwgConfig, awgTag));
        }
        if (endpointArray.Count > 0)
            root["endpoints"] = endpointArray;
        var inbounds = new JsonArray();
        var inboundRules = new JsonArray();
        foreach (var endpoint in endpoints)
        {
            inbounds.Add(CreateProbeInbound(endpoint));
            if (endpoint.AwgConfig is not null)
            {
                var awg = endpointArray.OfType<JsonObject>().Single(node =>
                    ReadString(node, "tag") == AwgEndpointTag(endpoint.RouteTag));
                var resolveRule = CreateAwgResolveRule(awg);
                resolveRule["inbound"] = new JsonArray(endpoint.InboundTag);
                inboundRules.Add(resolveRule);
            }
            inboundRules.Add(new JsonObject
            {
                ["inbound"] = new JsonArray(endpoint.InboundTag),
                ["action"] = "route",
                ["outbound"] = AwgConfigTag(endpoint.RouteTag, endpoint.AwgConfig),
            });
        }
        root["inbounds"] = inbounds;

        var route = root["route"] as JsonObject
                    ?? throw new InvalidDataException("Subscription has no route policy.");
        route["rules"] = inboundRules.DeepClone();
        route["final"] = AwgConfigTag(endpoints[0].RouteTag, endpoints[0].AwgConfig);

        // Diagnostic inbounds select their own outbound. Loading subscription geo
        // sets here would require a download detour that pruning can remove.
        route.Remove("rule_set");
        if (root["dns"]?["rules"] is JsonArray dnsRules)
        {
            for (var i = dnsRules.Count - 1; i >= 0; i--)
                if (dnsRules[i] is JsonObject rule && UsesRuleSet(rule))
                    dnsRules.RemoveAt(i);
        }

        static bool UsesRuleSet(JsonObject rule) => rule.ContainsKey("rule_set") ||
            rule["rules"] is JsonArray nested && nested.OfType<JsonObject>().Any(UsesRuleSet);

        if (root["dns"] is JsonObject dns && dns["servers"] is JsonArray servers)
        {
            foreach (var server in servers.OfType<JsonObject>())
                server.Remove("detour");
        }

        PruneProbeDependencies(root, endpoints);
        var probeAllowedPorts = new HashSet<int>();
        if (localPorts is not null)
        {
            foreach (var port in localPorts.Values)
                if (port is >= 1 and <= 65535)
                    probeAllowedPorts.Add(port);
        }
        ValidateLocalSocksOutbounds(root["outbounds"] as JsonArray
            ?? throw new InvalidDataException("Subscription has no outbounds."), probeAllowedPorts);

        root.Remove("deytt");
        return root.ToJsonString(new JsonSerializerOptions { WriteIndented = false });
    }

    internal static string AddConnectedProbe(string profile, ProbeRouteEndpoint probe, string outbound)
    {
        var root = JsonNode.Parse(profile)!.AsObject();
        root["inbounds"]!.AsArray().Add(CreateProbeInbound(probe));
        var rules = root["route"]!["rules"]!.AsArray();
        rules.Insert(0, new JsonObject
        {
            ["inbound"] = new JsonArray(probe.InboundTag),
            ["action"] = "route",
            ["outbound"] = outbound,
        });
        if (probe.AwgConfig is not null)
        {
            var awg = root["endpoints"]!.AsArray().OfType<JsonObject>()
                .Single(endpoint => ReadString(endpoint, "tag") == outbound);
            var resolve = CreateAwgResolveRule(awg);
            resolve["inbound"] = new JsonArray(probe.InboundTag);
            rules.Insert(0, resolve);
        }
        return root.ToJsonString();
    }

    private static JsonObject CreateProbeInbound(ProbeRouteEndpoint endpoint) => new()
    {
        ["type"] = "mixed",
        ["tag"] = endpoint.InboundTag,
        ["listen"] = "127.0.0.1",
        ["listen_port"] = endpoint.Port,
        ["users"] = new JsonArray(new JsonObject
        {
            ["username"] = endpoint.Username,
            ["password"] = endpoint.Password,
        }),
    };

    private static JsonObject CreateAwgResolveRule(JsonObject endpoint)
    {
        // The embedded AWG netstack has no DNS servers. Resolve before routing a
        // domain destination into it; the DNS transport itself uses numeric addresses.
        var addresses = endpoint["address"] as JsonArray;
        var ipv4 = false;
        var ipv6 = false;
        foreach (var node in addresses ?? new JsonArray())
        {
            if (node is not JsonValue value || !value.TryGetValue<string>(out var cidr) ||
                !System.Net.IPAddress.TryParse(cidr.Split('/')[0], out var address))
                continue;
            ipv4 |= address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork;
            ipv6 |= address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6;
        }
        return new JsonObject
        {
            ["action"] = "resolve",
            ["strategy"] = ipv4 && ipv6 ? "prefer_ipv4" : ipv6 ? "ipv6_only" : "ipv4_only",
        };
    }

    internal static void PruneProbeDependencies(JsonObject root, IReadOnlyList<ProbeRouteEndpoint> probes)
        => PruneRouteDependencies(root, probes.Select(probe => AwgConfigTag(probe.RouteTag, probe.AwgConfig)));

}
