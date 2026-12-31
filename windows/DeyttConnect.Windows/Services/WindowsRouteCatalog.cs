using DeyttConnect.Protocol;
using System.Text.Json;
using DeyttConnect.Shared;
using System.Text.RegularExpressions;

namespace DeyttConnect.Windows.Services;

public sealed record WindowsRoute(
    string Id,
    string Tag,
    string CountryCode,
    string CountryName,
    string Flag,
    string Protocol,
    string ProtocolName,
    string? ProfileId = null,
    string? ProfileName = null,
    string? Detail = null,
    bool? IsCascade = null);

public static class WindowsRouteCatalog
{
    private static readonly (string Code, string Name)[] Protocols =
    [
        ("VLESS", "VLESS"),
        ("TROJAN", "Trojan"),
        ("HYSTERIA2", "Hysteria 2"),
        ("TUIC", "TUIC"),
        ("ANYTLS", "anytls"),
        ("L3AP", "l3ap"),
    ];

    private static readonly Regex RegionPrefix = new("^([A-Z]{2})(?:$|[-_\\s])",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static string CountryName(string code) => code switch
    {
        "PL" => "Польша",
        "NL" => "Нидерланды",
        "RU" => "Россия",
        "DE" => "Германия",
        "FI" => "Финляндия",
        "IT" => "италия",
        "US" => "США",
        "CA" => "Канада",
        _ => RouteRegion.Name(code),
    };

    public static string FormatCountryName(WindowsRoute route, bool english = false) => english
        ? route.CountryCode.ToUpperInvariant() switch
        {
            "PL" => "poland",
            "NL" => "netherlands",
            "RU" => "russia",
            "DE" => "germany",
            "FI" => "finland",
            "IT" => "italy",
            "US" => "USA",
            "CA" => "canada",
            "EU" or "RU-DE" => "europe",
            "LOCAL" => "zapret",
            "AUTO" => "auto-select",
            _ => RouteRegion.IsCountryCode(route.CountryCode)
                ? RouteRegion.Name(route.CountryCode, english: true).ToLowerInvariant()
                : route.CountryName.ToLowerInvariant(),
        }
        : route.CountryName.ToLowerInvariant();

    private static bool IsCascadeRoute(WindowsRoute route)
    {
        if (route.Protocol is "LOCAL" or "AUTO" or "LTE")
            return false;
        if (route.Tag.StartsWith("route:DE:TRIAL_", StringComparison.Ordinal))
            return false;
        if (route.IsCascade.HasValue)
            return route.IsCascade.Value;
        if (string.Equals(route.CountryCode, "RU", StringComparison.OrdinalIgnoreCase))
            return false;
        return route.Protocol is "VLESS" or "TROJAN";
    }

    public static string FormatRouteTitle(WindowsRoute route, bool english = false)
    {
        if (route.Protocol == "LOCAL") return english ? "zapret" : "запрет";
        if (route.Protocol == "AUTO")
            return english ? "✦ auto-select" : "✦ автоподбор";
        if (route.Protocol == "LTE")
            return english ? "🇪🇺 lte • allowlist" : "🇪🇺 lte • белые списки";
        var isDirect = !IsCascadeRoute(route);
        var mark = isDirect ? "[⚡]" : "[🛰️]";
        var mode = isDirect ? "(speed)" : "(stable)";
        if (route.Protocol is "AWG15" or "AWG31")
        {
            return $"{mark}  {route.CountryCode.ToLowerInvariant()} • {route.ProtocolName} {mode}";
        }
        var isTrial = route.Tag.StartsWith("route:DE:TRIAL_", StringComparison.Ordinal);
        var cc = isTrial ? route.ProfileName ?? "de-2 · trial"
            : route.CountryCode == "US" ? "usa" : route.CountryCode.ToLowerInvariant();
        var proto = route.Protocol switch
        {
            "VLESS" => VlessTransportLabel(route.Detail),
            "TROJAN" => "trojan",
            "HYSTERIA2" => "hysteria",
            "TUIC" => "tuic",
            "L3AP" => "l3ap",
            _ => route.ProtocolName.ToLowerInvariant(),
        };
        return $"{mark}  {cc} • {proto} {mode}";
    }

    public static string VlessTransportLabel(string? detail) => detail switch
    {
        "reality" or "xhttp" or "ws" or "httpupgrade" or "tcp" or "tls" => detail,
        "websocket + tls" => "ws",
        _ => "vless",
    };

    public static string FormatRouteDetail(WindowsRoute route, bool english = false)
    {
        if (route.Protocol == "LOCAL")
            return english ? "local dpi bypass · keeps ip" : "локальный обход dpi · без смены ip";
        if (route.Tag.StartsWith("route:DE:TRIAL_", StringComparison.Ordinal))
            return english ? "direct · trial" : "прямой · триальный";
        return route.Protocol switch
        {
            "AUTO" => english ? "Select an available exit automatically" : "Выбрать доступный выход автоматически",
            "LTE" => english ? "Whitelist LTE" : "Белые списки LTE",
            "VLESS" or "TROJAN" or "HYSTERIA2" or "TUIC" or "ANYTLS" or "L3AP" or "AWG31" or "AWG15" => IsCascadeRoute(route)
                ? (english ? "cascade route" : "каскадный маршрут")
                : (english ? "direct route" : "прямой маршрут"),
            _ => route.ProtocolName,
        };
    }

    public static IReadOnlyList<WindowsRoute> Parse(
        JsonElement profile,
        IReadOnlyList<WindowsAwgProfile>? awgProfiles = null,
        bool? includeLocalBypass = null)
    {
        if (profile.ValueKind != JsonValueKind.Object)
            throw new InvalidDataException("The subscription root is not an object.");
        if (!profile.TryGetProperty("inbounds", out var inbounds) ||
            inbounds.ValueKind != JsonValueKind.Array)
            throw new InvalidDataException("The subscription has no inbound list.");
        var tun = inbounds.EnumerateArray().FirstOrDefault(item =>
            item.ValueKind == JsonValueKind.Object && ReadString(item, "type") == "tun");
        if (tun.ValueKind != JsonValueKind.Object)
        {
            if (inbounds.GetArrayLength() == 0)
                throw new InvalidDataException("The subscription has an empty inbound list.");
            if (inbounds.EnumerateArray().Any(item =>
                    ReadString(item, "type") is "mixed" or "socks" or "http"))
                throw new InvalidDataException("The subscription has only proxy inbounds.");
            throw new InvalidDataException("The subscription has no TUN inbound.");
        }
        if (!tun.TryGetProperty("address", out var address))
            throw new InvalidDataException("The subscription TUN inbound has no address.");
        if (address.ValueKind != JsonValueKind.Array)
            throw new InvalidDataException("The subscription TUN address is not an array.");

        if (!profile.TryGetProperty("outbounds", out var outbounds) || outbounds.ValueKind != JsonValueKind.Array)
            throw new InvalidDataException("The subscription has no outbounds.");

        var outboundItems = outbounds.EnumerateArray().ToArray();
        var outboundTags = CollectTags(outboundItems);
        var allTags = new HashSet<string>(outboundTags, StringComparer.Ordinal);
        JsonElement[] endpointItems = profile.TryGetProperty("endpoints", out var endpoints) &&
                                      endpoints.ValueKind == JsonValueKind.Array
            ? endpoints.EnumerateArray().ToArray()
            : Array.Empty<JsonElement>();
        AddTags(endpointItems, allTags);

        if (allTags.Count == 0)
            throw new InvalidDataException("The subscription has an empty outbound list.");
        var hasNetworkOutbound = outboundItems.Any(HasNetworkTransport);
        var hasNetworkEndpoint = endpointItems.Any(HasNetworkTransport);
        if (!hasNetworkOutbound && !hasNetworkEndpoint)
            throw new InvalidDataException("The subscription has no network outbounds or endpoints.");

        var autoTag = outboundItems.Select(item => ReadString(item, "tag"))
            .FirstOrDefault(tag => tag?.Contains("автоподбор", StringComparison.OrdinalIgnoreCase) == true);
        if (autoTag is null)
            throw new InvalidDataException("The subscription is missing the automatic route.");

        var outboundByTag = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        foreach (var item in outboundItems)
            if (ReadString(item, "tag") is { Length: > 0 } itemTag)
                outboundByTag[itemTag] = item;

        var routes = new List<WindowsRoute>
        {
            new("auto", autoTag, "AUTO", "Автоподбор", "✦", "AUTO", "Автоподбор"),
        };
        if (includeLocalBypass ?? OperatingSystem.IsWindows())
            routes.Add(new(LocalBypass.RouteId, LocalBypass.RouteId, "LOCAL", "запрет", "", "LOCAL", "запрет", Detail: "локальный обход dpi · без смены ip"));
        if (outboundTags.Contains(CdnLteProfile.RouteTag) &&
            CdnLteProfile.HasValidMetadata(profile.GetRawText()))
            routes.Add(new WindowsRoute(CdnLteProfile.RouteTag, CdnLteProfile.RouteTag,
                "EU", "Европа", "🇪🇺", "LTE", "lte • белые списки"));

        var (hasRouteHops, cascadeTags) = ParseCascadeTags(profile);
        var xrayTransports = XrayRouteProfile.DescribeTransports(profile);
        foreach (var (tag, outbound) in outboundByTag)
        {
            if (!RouteRegion.TryParseTag(tag, out var country, out var protocolCode))
                continue;
            var protocol = Protocols.Single(item => item.Code == protocolCode);
            bool? isCascade = hasRouteHops ? cascadeTags.Contains(tag) : null;
            routes.Add(new WindowsRoute(tag, tag, country, CountryName(country), RouteRegion.Flag(country),
                protocol.Code, protocol.Name,
                Detail: xrayTransports.TryGetValue(tag, out var xrayTransport)
                    ? xrayTransport : DescribeTransport(outbound),
                IsCascade: isCascade));
        }

        foreach (var protocol in Protocols.Where(value => value.Code is "TROJAN" or "HYSTERIA2"))
        {
            var tag = $"route:DE:TRIAL_{protocol.Code}";
            if (outboundTags.Contains(tag))
                routes.Add(new WindowsRoute(tag, tag, "DE", "Германия", "🇩🇪",
                    protocol.Code, protocol.Name, ProfileName: "de-2 · trial"));
        }

        if (profile.TryGetProperty("deytt", out var deyttMeta) && deyttMeta.ValueKind == JsonValueKind.Object &&
            deyttMeta.TryGetProperty("l3ap_routes", out var l3apMap) && l3apMap.ValueKind == JsonValueKind.Object)
        {
            foreach (var prop in l3apMap.EnumerateObject())
            {
                if (!RouteRegion.TryParseTag(prop.Name, out var l3Country, out var l3Proto) || l3Proto != "L3AP")
                    continue;
                if (prop.Value.ValueKind != JsonValueKind.Object ||
                    string.IsNullOrWhiteSpace(ReadString(prop.Value, "server_addr")) ||
                    string.IsNullOrWhiteSpace(ReadString(prop.Value, "psk_hex")))
                    continue;
                routes.Add(new WindowsRoute(
                    prop.Name, prop.Name, l3Country, CountryName(l3Country), RouteRegion.Flag(l3Country),
                    "L3AP", "l3ap", Detail: "l3ap", IsCascade: false));
            }
        }

        foreach (var awgProfile in (awgProfiles ?? []).Take(32))
        {
            if (awgProfile.Generation is not ("15" or "31") ||
                awgProfile.RouteId != $"awg{awgProfile.Generation}" &&
                !Regex.IsMatch(awgProfile.RouteId,
                    $"^awg{awgProfile.Generation}:[A-Za-z0-9_-]{{1,172}}$", RegexOptions.CultureInvariant))
                continue;
            try
            {
                _ = WindowsAwgProfileParser.Parse(awgProfile.Config, "deytt-validation");
            }
            catch (InvalidDataException)
            {
                continue;
            }

            var region = RegionPrefix.Match(awgProfile.ShortLabel.Trim());
            var countryCode = region.Success ? region.Groups[1].Value.ToUpperInvariant() : "AWG_UNKNOWN";
            var awgCascade = IsAwgCascadeConfig(awgProfile.Config, countryCode);
            routes.Add(new WindowsRoute(
                awgProfile.RouteId,
                awgProfile.RouteId,
                countryCode,
                region.Success ? CountryName(countryCode) : "Регион не указан",
                RouteRegion.Flag(countryCode),
                "AWG" + awgProfile.Generation,
                awgProfile.Generation == "15" ? "amneziawg 1.5" : "amneziawg 3.1",
                awgProfile.RouteId,
                awgProfile.Label,
                IsCascade: awgCascade));
        }

        if (!profile.TryGetProperty("route", out var route) ||
            ReadString(route, "final") is not { Length: > 0 } finalTag || !allTags.Contains(finalTag) ||
            !route.TryGetProperty("rules", out var rules) || rules.ValueKind != JsonValueKind.Array ||
            !rules.EnumerateArray().Any(rule =>
                rule.ValueKind == JsonValueKind.Object &&
                ReadString(rule, "protocol") == "dns" &&
                ReadString(rule, "action") == "hijack-dns"))
            throw new InvalidDataException("The subscription has an unsupported route or DNS policy.");

        return routes;
    }

    private static (bool HasRouteHops, HashSet<string> CascadeTags) ParseCascadeTags(JsonElement profile)
    {
        var tags = new HashSet<string>(StringComparer.Ordinal);
        if (!profile.TryGetProperty("deytt", out var deytt) || deytt.ValueKind != JsonValueKind.Object ||
            !deytt.TryGetProperty("route_hops", out var hopsMap) || hopsMap.ValueKind != JsonValueKind.Object)
            return (false, tags);
        foreach (var prop in hopsMap.EnumerateObject())
        {
            if (prop.Value.ValueKind == JsonValueKind.Array && prop.Value.GetArrayLength() > 0)
                tags.Add(prop.Name);
        }
        return (true, tags);
    }

    private static bool IsAwgCascadeConfig(string config, string countryCode)
    {
        if (string.Equals(countryCode, "RU", StringComparison.OrdinalIgnoreCase))
            return false;
        foreach (var line in config.Split('\n'))
        {
            var trimmed = line.Trim();
            if (!trimmed.StartsWith("Endpoint", StringComparison.OrdinalIgnoreCase))
                continue;
            var eq = trimmed.IndexOf('=');
            if (eq < 0) continue;
            var endpoint = trimmed[(eq + 1)..].Trim();
            var colon = endpoint.LastIndexOf(':');
            var host = (colon > 0 ? endpoint[..colon] : endpoint).Trim().ToLowerInvariant();
            return host is "ru.deytt.space" or "tr-ru.deytt.space";
        }
        return false;
    }

    private static string? ReadString(JsonElement element, string propertyName) =>
        element.ValueKind == JsonValueKind.Object &&
        element.TryGetProperty(propertyName, out var value) &&
        value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    /// <summary>
    /// Human-readable transport/security summary taken from the subscription outbound
    /// itself (e.g. "reality" for VLESS Reality), never a hardcoded protocol label.
    /// </summary>
    private static string? DescribeTransport(JsonElement outbound)
    {
        if (ReadString(outbound, "type") is not ("vless" or "trojan"))
            return null;
        var hasTls = outbound.TryGetProperty("tls", out var tls) && tls.ValueKind == JsonValueKind.Object;
        if (hasTls &&
            tls.TryGetProperty("reality", out var reality) &&
            reality.ValueKind == JsonValueKind.Object &&
            (!reality.TryGetProperty("enabled", out var enabled) || enabled.ValueKind != JsonValueKind.False))
            return "reality";
        if (outbound.TryGetProperty("transport", out var transport) &&
            ReadString(transport, "type") is { Length: > 0 } transportType)
            return transportType == "ws" ? "websocket + tls" : transportType;
        return hasTls ? "tls" : null;
    }

    private static HashSet<string> CollectTags(IEnumerable<JsonElement> items)
    {
        var tags = new HashSet<string>(StringComparer.Ordinal);
        AddTags(items, tags);
        return tags;
    }

    private static void AddTags(IEnumerable<JsonElement> items, HashSet<string> tags)
    {
        foreach (var item in items)
        {
            if (item.ValueKind != JsonValueKind.Object ||
                ReadString(item, "tag") is not { Length: > 0 } tag || !tags.Add(tag))
                throw new InvalidDataException("The subscription has invalid or duplicate profile tags.");
        }
    }

    private static bool HasNetworkTransport(JsonElement item)
    {
        var type = ReadString(item, "type");
        if (string.IsNullOrWhiteSpace(type))
            return false;

        return type.ToLowerInvariant() is not ("urltest" or "selector" or "direct" or "block" or "dns");
    }
}
