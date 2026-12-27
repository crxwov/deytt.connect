using System.Buffers;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Net.NetworkInformation;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using System.Security.AccessControl;
using System.Security.Principal;
using DeyttConnect.Protocol;
namespace DeyttConnect.Windows.Service;

internal sealed partial class EngineController
{
    internal static async Task<OutboundHostResolution> ResolveOutboundServerHostsAsync(string runtimeProfile,
        Func<string, CancellationToken, Task<IPAddress[]>> resolve,
        CancellationToken cancellationToken, TimeSpan? timeout = null)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var root = JsonNode.Parse(runtimeProfile) as JsonObject
                   ?? throw new InvalidDataException("Windows tunnel profile is invalid.");
        var outbounds = root["outbounds"] as JsonArray
                        ?? throw new InvalidDataException("Windows tunnel profile has no outbounds.");
        var servers = outbounds.OfType<JsonObject>()
            .Select(outbound => (Outbound: outbound, Tag: ReadJsonString(outbound, "tag"),
                Server: ReadJsonString(outbound, "server")))
            .Where(item => !string.IsNullOrWhiteSpace(item.Server) &&
                           !IsIpLiteral(item.Server!))
            .ToArray();
        var hosts = servers.Select(item => item.Server!)
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(timeout ?? TimeSpan.FromSeconds(6));
        using var concurrency = new SemaphoreSlim(8, 8);
        var resolvedHosts = new System.Collections.Concurrent.ConcurrentDictionary<string, IPAddress>(
            StringComparer.OrdinalIgnoreCase);
        TimeSpan[] dnsRetryDelays = [TimeSpan.FromMilliseconds(150), TimeSpan.FromMilliseconds(350)];

        async Task ResolveOneAsync(string host)
        {
            var acquired = false;
            try
            {
                await concurrency.WaitAsync(deadline.Token).ConfigureAwait(false);
                acquired = true;
                for (var attempt = 0; attempt < 3; attempt++)
                {
                    using var attemptTimeout = CancellationTokenSource.CreateLinkedTokenSource(deadline.Token);
                    attemptTimeout.CancelAfter(TimeSpan.FromSeconds(2));
                    try
                    {
                        var addresses = await resolve(host, attemptTimeout.Token).WaitAsync(attemptTimeout.Token)
                            .ConfigureAwait(false);
                        var selected = addresses.Where(address => address.AddressFamily is
                                AddressFamily.InterNetwork or AddressFamily.InterNetworkV6)
                            .OrderBy(address => address.AddressFamily == AddressFamily.InterNetwork ? 0 : 1)
                            .FirstOrDefault();
                        if (selected is not null)
                        {
                            resolvedHosts[host] = selected;
                            return;
                        }
                    }
                    catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                    {
                        throw;
                    }
                    catch (OperationCanceledException) when (deadline.IsCancellationRequested)
                    {
                        return;
                    }
                    catch (OperationCanceledException)
                    {
                        // Give a cold-start DNS service another bounded chance.
                    }
                    catch (SocketException error) when (IsTransientDnsFailure(error.SocketErrorCode))
                    {
                        // DNS can briefly fail while Windows starts or changes networks.
                    }
                    catch
                    {
                        // A permanent lookup failure is local to this outbound.
                        return;
                    }

                    if (attempt < dnsRetryDelays.Length)
                        await Task.Delay(dnsRetryDelays[attempt], deadline.Token).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (OperationCanceledException)
            {
                // The shared DNS deadline expired. Unresolved servers are marked failed below.
            }
            finally
            {
                if (acquired)
                    concurrency.Release();
            }
        }

        try
        {
            await Task.WhenAll(hosts.Select(ResolveOneAsync)).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }

        static bool IsIpLiteral(string server)
        {
            var candidate = server.Length > 2 && server[0] == '[' && server[^1] == ']'
                ? server[1..^1]
                : server;
            return IPAddress.TryParse(candidate, out _);
        }

        var failedTags = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in servers)
        {
            var server = item.Server!;
            if (!resolvedHosts.TryGetValue(server, out var resolved))
            {
                if (item.Tag is { Length: > 0 } failedTag)
                    failedTags.Add(failedTag);
                continue;
            }

            var originalHost = server;
            if (item.Outbound["tls"] is JsonObject tls &&
                tls["enabled"] is JsonValue enabledValue &&
                enabledValue.TryGetValue<bool>(out var tlsEnabled) && tlsEnabled &&
                (tls["server_name"] is null ||
                 tls["server_name"] is JsonValue serverNameValue &&
                 serverNameValue.TryGetValue<string>(out var serverName) &&
                 string.IsNullOrWhiteSpace(serverName)))
            {
                tls["server_name"] = originalHost;
            }

            if (item.Outbound["transport"] is JsonObject transport)
            {
                var transportType = ReadJsonString(transport, "type");
                var hostIsMissing = transport["host"] is null ||
                                    transport["host"] is JsonValue hostValue &&
                                    hostValue.TryGetValue<string>(out var transportHost) &&
                                    string.IsNullOrWhiteSpace(transportHost);
                var hostListIsEmpty = transport["host"] is JsonArray hostArray && hostArray.Count == 0;
                if (string.Equals(transportType, "ws", StringComparison.OrdinalIgnoreCase))
                {
                    JsonObject? headers = transport["headers"] as JsonObject;
                    if (headers is null && transport["headers"] is null)
                    {
                        headers = new JsonObject();
                        transport["headers"] = headers;
                    }

                    if (headers is not null &&
                        !headers.Any(header => header.Key.Equals("Host", StringComparison.OrdinalIgnoreCase)))
                        headers["Host"] = originalHost;
                }
                else if (string.Equals(transportType, "httpupgrade", StringComparison.OrdinalIgnoreCase) &&
                         (hostIsMissing || hostListIsEmpty))
                {
                    transport["host"] = originalHost;
                }
                else if (string.Equals(transportType, "http", StringComparison.OrdinalIgnoreCase) &&
                         (hostIsMissing || hostListIsEmpty))
                {
                    transport["host"] = new JsonArray(originalHost);
                }
            }

            item.Outbound["server"] = resolved.ToString();
        }

        return new OutboundHostResolution(root.ToJsonString(), failedTags);
    }

    internal static bool PruneFailedAutoOutbounds(string runtimeProfile, string routeTag,
        IReadOnlySet<string> failedOutboundTags, out string prunedProfile)
    {
        prunedProfile = runtimeProfile;
        if (failedOutboundTags.Count == 0 || failedOutboundTags.Contains(routeTag))
            return false;

        var root = JsonNode.Parse(runtimeProfile) as JsonObject;
        if (root?["outbounds"] is not JsonArray outbounds)
            return false;

        var selector = outbounds.OfType<JsonObject>()
            .FirstOrDefault(o => string.Equals(ReadJsonString(o, "tag"), routeTag, StringComparison.Ordinal));
        if (selector is null || ReadJsonString(selector, "type") is not ("urltest" or "selector") ||
            selector["outbounds"] is not JsonArray children)
            return false;

        var survivingChildren = children
            .OfType<JsonValue>()
            .Select(v => v.TryGetValue<string>(out var t) ? t : null)
            .Where(t => !string.IsNullOrEmpty(t) && !failedOutboundTags.Contains(t!))
            .ToArray();
        if (survivingChildren.Length == 0)
            return false;

        selector["outbounds"] = new JsonArray(survivingChildren.Select(t => (JsonNode?)JsonValue.Create(t)).ToArray());
        if (ReadJsonString(selector, "default") is { } defaultTag && failedOutboundTags.Contains(defaultTag))
            selector["default"] = survivingChildren[0];

        root["outbounds"] = new JsonArray(outbounds.OfType<JsonObject>()
            .Where(o => ReadJsonString(o, "tag") is not { } tag || !failedOutboundTags.Contains(tag))
            .Select(o => (JsonNode?)o.DeepClone())
            .ToArray());

        prunedProfile = root.ToJsonString();
        return true;
    }

    private static bool IsTransientDnsFailure(SocketError error) =>
        error is SocketError.TryAgain or SocketError.TimedOut or SocketError.NetworkDown or
            SocketError.NetworkUnreachable;

    internal static async Task<ProbeAwgResolution> ResolveProbeAwgHostsAsync(string runtimeProfile,
        IReadOnlyList<ProbeRouteEndpoint> endpoints,
        Func<string, CancellationToken, Task<IPAddress[]>> resolve, CancellationToken cancellationToken,
        TimeSpan? timeout = null)
    {
        var resolved = await ResolveAwgPeerHostsAsync(runtimeProfile, resolve, cancellationToken, timeout)
            .ConfigureAwait(false);
        if (resolved.FailedEndpointTags.Count == 0)
            return new ProbeAwgResolution(resolved.Profile, endpoints, []);

        var failed = endpoints.Where(endpoint => endpoint.AwgConfig is not null &&
            resolved.FailedEndpointTags.Contains(TunnelProfileBuilder.AwgEndpointTag(endpoint.RouteTag)))
            .ToArray();
        var viable = endpoints.Except(failed).ToArray();
        var root = JsonNode.Parse(resolved.Profile) as JsonObject
                   ?? throw new InvalidDataException("Windows diagnostic profile is invalid.");
        if (root["endpoints"] is JsonArray endpointNodes)
        {
            var failedTags = resolved.FailedEndpointTags;
            root["endpoints"] = new JsonArray(endpointNodes.OfType<JsonObject>()
                .Where(node => ReadJsonString(node, "tag") is not { } tag || !failedTags.Contains(tag))
                .Select(node => (JsonNode?)node.DeepClone()).ToArray());
        }
        var failedInboundTags = new HashSet<string>(failed.Select(endpoint => endpoint.InboundTag),
            StringComparer.Ordinal);
        if (root["inbounds"] is JsonArray inboundNodes)
            root["inbounds"] = new JsonArray(inboundNodes.OfType<JsonObject>()
                .Where(node => ReadJsonString(node, "tag") is not { } tag || !failedInboundTags.Contains(tag))
                .Select(node => (JsonNode?)node.DeepClone()).ToArray());
        if (root["route"] is JsonObject route)
        {
            if (route["rules"] is JsonArray rules)
                route["rules"] = new JsonArray(rules.OfType<JsonObject>()
                    .Where(rule => rule["inbound"] is not JsonArray inboundArray ||
                        !inboundArray.OfType<JsonValue>().Any(value => value.TryGetValue<string>(out var tag) &&
                            failedInboundTags.Contains(tag)))
                    .Select(rule => (JsonNode?)rule.DeepClone()).ToArray());
            if (viable.Length > 0)
                route["final"] = viable[0].AwgConfig is null ? viable[0].RouteTag :
                    TunnelProfileBuilder.AwgEndpointTag(viable[0].RouteTag);
            else
                route.Remove("final");
        }
        if (viable.Length > 0)
            TunnelProfileBuilder.PruneProbeDependencies(root, viable);

        var failedResults = failed.Select(endpoint => new ServiceProbeResult(endpoint.RouteTag, null, null,
            "Не удалось разрешить адрес узла AmneziaWG.", "error")).ToArray();
        return new ProbeAwgResolution(root.ToJsonString(), viable, failedResults);
    }

    private static Task<IPAddress[]> ResolveDnsAddressesAsync(string host, CancellationToken cancellationToken) =>
        Dns.GetHostAddressesAsync(host, cancellationToken);

    private static string? ReadJsonString(JsonObject value, string property) =>
        value[property] is JsonValue jsonValue && jsonValue.TryGetValue<string>(out var text) ? text : null;

    private static string? ReadJsonString(JsonElement value, string property) =>
        value.TryGetProperty(property, out var jsonValue) && jsonValue.ValueKind == JsonValueKind.String
            ? jsonValue.GetString()
            : null;

    private static IReadOnlyList<ServiceProbeResult> OrderProbeResults(
        IReadOnlyList<ProbeRouteEndpoint> requested, IReadOnlyList<ServiceProbeResult> results)
    {
        var byTag = results.GroupBy(result => result.RouteTag, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.Last(), StringComparer.Ordinal);
        return requested.Where(endpoint => byTag.ContainsKey(endpoint.RouteTag))
            .Select(endpoint => byTag[endpoint.RouteTag]).ToArray();
    }

    private ServiceSnapshot SnapshotProbeProgress()
    {
        lock (_probeProgressLock)
            return new ServiceSnapshot("probe_cancelled", "Проверка маршрутов остановлена.",
                ProbeResults: _probeProgress.Values.Take(32).ToArray());
    }

    private static IReadOnlyList<ProbeRouteEndpoint> CreateProbeEndpoints(IReadOnlyList<string> routeTags,
        IReadOnlyDictionary<string, string> awgProfiles)
    {
        if (routeTags.Distinct(StringComparer.Ordinal).Count() != routeTags.Count)
            throw new InvalidDataException("The diagnostic route list has duplicate entries.");

        var endpoints = new List<ProbeRouteEndpoint>(routeTags.Count);
        for (var index = 0; index < routeTags.Count; index++)
            endpoints.Add(CreateProbeEndpoint(routeTags[index], $"deytt-probe-{index}",
                awgProfiles.GetValueOrDefault(routeTags[index])));
        return endpoints;
    }

    private static ProbeRouteEndpoint CreateProbeEndpoint(string routeTag, string inboundTag, string? awgConfig)
    {
        var entropy = Guid.NewGuid().ToString("N");
        return new(routeTag, inboundTag, AllocateLoopbackPort(), $"d{entropy[..14]}", entropy, awgConfig);
    }

    internal static bool CanMeasureSpeedToken(string? token) =>
        token is { Length: >= 32 and <= 256 } &&
        token.All(character => character is >= '\x21' and <= '\x7e');

}
