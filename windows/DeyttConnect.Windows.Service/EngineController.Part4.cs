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
    private static void SetOutgoingInterface(Socket socket, WindowsTunnelCanaryInterface tunnelInterface)
    {
        if (OperatingSystem.IsLinux())
        {
            const int socketLevel = 1; // SOL_SOCKET
            const int bindToDevice = 25; // SO_BINDTODEVICE
            var name = tunnelInterface.Name ?? throw new InvalidOperationException("The TUN interface name is missing.");
            var device = System.Text.Encoding.UTF8.GetBytes(name + '\0');
            if (SetLinuxSocketOption(socket.SafeHandle, socketLevel, bindToDevice, device, device.Length) != 0)
                throw new SocketException(Marshal.GetLastPInvokeError());
            return;
        }

        const int ipProtocol = 0;
        const int ipv6Protocol = 41;
        const int unicastInterfaceOption = 31;
        var addressFamily = tunnelInterface.Address.AddressFamily;
        var optionLevel = addressFamily switch
        {
            AddressFamily.InterNetwork => ipProtocol,
            AddressFamily.InterNetworkV6 => ipv6Protocol,
            _ => throw new SocketException((int)SocketError.AddressFamilyNotSupported),
        };
        var optionValue = WindowsTunnelCanaryRoute.EncodeInterfaceIndex(
            tunnelInterface.Address, tunnelInterface.InterfaceIndex);
        if (SetSocketOptionNative(socket.SafeHandle, optionLevel, unicastInterfaceOption,
                optionValue, optionValue.Length) != 0)
            throw new SocketException(GetSocketErrorNative());
    }

    [DllImport("libc", EntryPoint = "setsockopt", SetLastError = true)]
    private static extern int SetLinuxSocketOption(SafeSocketHandle socket, int level, int optionName,
        byte[] optionValue, int optionLength);

    [DllImport("Ws2_32.dll", EntryPoint = "setsockopt")]
    private static extern int SetSocketOptionNative(SafeSocketHandle socket, int level, int optionName,
        byte[] optionValue, int optionLength);

    [DllImport("Ws2_32.dll", EntryPoint = "WSAGetLastError")]
    private static extern int GetSocketErrorNative();

    private async Task MonitorEngineAsync(Process process, EngineRuntimeDiagnostic runtimeDiagnostic)
    {
        try
        {
            await process.WaitForExitAsync().ConfigureAwait(false);
            await runtimeDiagnostic.WaitForDrainAsync().ConfigureAwait(false);
        }
        catch
        {
            return;
        }

        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (!ReferenceEquals(_engine, process))
                return;
            // Startup verification owns early exits and performs the one safe,
            // targeted retry for a transient Wintun name collision.
            if (Snapshot.State is "starting" or "checking")
                return;
            var detail = FormatEngineExit(process.ExitCode, runtimeDiagnostic);
            StopCore();
            SetError(detail);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<bool> TryRetryTunStartupCollisionAsync(Process process, string routeTag,
        IReadOnlyList<string> tunAddresses, EngineRuntimeDiagnostic diagnostic,
        CancellationToken cancellationToken, IReadOnlyDictionary<string, IPAddress[]> canaryAddresses)
    {
        if (_tunStartupCollisionRetries != 0 || cancellationToken.IsCancellationRequested ||
            !(IsTunAdapterAlreadyExists(diagnostic.ExitReason) || IsTunDeviceNotFunctioning(diagnostic.ExitReason)) ||
            _profilePath is not { } profilePath ||
            !File.Exists(profilePath))
            return false;

        _tunStartupCollisionRetries++;
        StopOwnedEngineProcess();
        try
        {
            // Xray still owns the SOCKS ports used by the saved profile. Only restart the TUN engine.
            var savedProfile = await File.ReadAllTextAsync(profilePath, cancellationToken).ConfigureAwait(false);
            var (recoveredProfile, tunInterfaceName) = WithFreshTunInterface(savedProfile);
            await File.WriteAllTextAsync(profilePath, recoveredProfile, new System.Text.UTF8Encoding(false),
                cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            var enginePath = GetEnginePath();
            var retryDiagnostic = new EngineRuntimeDiagnostic();
            var retryProcess = StartOwnedEngine(enginePath, profilePath, retryDiagnostic);
            _tunInterfaceName = tunInterfaceName;
            SetSnapshot(new ServiceSnapshot("checking", "Повторная подготовка VPN-интерфейса…", routeTag));
            _ = MonitorEngineAsync(retryProcess, retryDiagnostic);
            _ = VerifyTunnelAsync(retryProcess, routeTag, tunAddresses, _tunInterfaceName,
                retryDiagnostic, cancellationToken, canaryAddresses);
            return true;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            StopCore();
            return true;
        }
        catch
        {
            StopCore();
            SetError("Не удалось повторно создать VPN-интерфейс. Проверьте состояние VPN и повторите подключение.");
            return true;
        }
    }

    internal static bool IsTunAdapterAlreadyExists(string? diagnostic) =>
        diagnostic is not null &&
        diagnostic.Contains("tun", StringComparison.OrdinalIgnoreCase) &&
        (diagnostic.Contains("already exists", StringComparison.OrdinalIgnoreCase) ||
         diagnostic.Contains("file already exists", StringComparison.OrdinalIgnoreCase));

    internal static bool IsTunDeviceNotFunctioning(string? diagnostic) =>
        diagnostic is not null &&
        diagnostic.Contains("configure tun interface", StringComparison.OrdinalIgnoreCase) &&
        diagnostic.Contains("A device attached to the system is not functioning", StringComparison.OrdinalIgnoreCase);

    internal static (string Profile, string InterfaceName) WithFreshTunInterface(string profile)
    {
        var root = JsonNode.Parse(profile)?.AsObject()
                   ?? throw new InvalidDataException("Windows tunnel profile is invalid.");
        var tun = (root["inbounds"] as JsonArray)?.OfType<JsonObject>()
            .SingleOrDefault(inbound => inbound["type"]?.GetValue<string>() == "tun")
                  ?? throw new InvalidDataException("Windows tunnel profile has no TUN.");
        // Windows can retain a terminated Wintun adapter beyond process exit; never reuse its identity.
        var interfaceName = $"{PrimaryTunInterfaceName}-{Guid.NewGuid():N}";
        tun["interface_name"] = interfaceName;
        return (root.ToJsonString(), interfaceName);
    }

    internal static async Task<ConnectionHostResolution> ResolveConnectionHostsAsync(string runtimeProfile,
        bool resolveAwgPeers, Func<string, CancellationToken, Task<IPAddress[]>> resolve,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var resolution = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var outboundTask = ResolveOutboundServerHostsAsync(runtimeProfile, resolve, resolution.Token);
        if (!resolveAwgPeers)
        {
            var outboundOnly = await outboundTask.ConfigureAwait(false);
            return new ConnectionHostResolution(outboundOnly.Profile, outboundOnly.FailedOutboundTags,
                new HashSet<string>(StringComparer.Ordinal));
        }

        var awgTask = ResolveAwgPeerHostsAsync(runtimeProfile, resolve, resolution.Token);
        try
        {
            var first = await Task.WhenAny(outboundTask, awgTask).ConfigureAwait(false);
            if (first == outboundTask)
            {
                var earlyOutbound = await outboundTask.ConfigureAwait(false);
                if (earlyOutbound.FailedOutboundTags.Count != 0)
                {
                    resolution.Cancel();
                    try { await awgTask.ConfigureAwait(false); }
                    catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested) { }
                    return new ConnectionHostResolution(earlyOutbound.Profile, earlyOutbound.FailedOutboundTags,
                        new HashSet<string>(StringComparer.Ordinal));
                }
            }
            else if (awgTask.IsFaulted || awgTask.IsCanceled)
            {
                await awgTask.ConfigureAwait(false);
            }

            await Task.WhenAll(outboundTask, awgTask).ConfigureAwait(false);
        }
        catch
        {
            resolution.Cancel();
            throw;
        }

        var outbound = await outboundTask.ConfigureAwait(false);
        var awg = await awgTask.ConfigureAwait(false);
        var root = JsonNode.Parse(outbound.Profile) as JsonObject
                   ?? throw new InvalidDataException("Windows tunnel profile is invalid.");
        var awgRoot = JsonNode.Parse(awg.Profile) as JsonObject
                      ?? throw new InvalidDataException("Windows tunnel profile is invalid.");
        if (awgRoot["endpoints"] is JsonNode resolvedEndpoints)
            root["endpoints"] = resolvedEndpoints.DeepClone();
        return new ConnectionHostResolution(root.ToJsonString(), outbound.FailedOutboundTags,
            awg.FailedEndpointTags);
    }

    internal static async Task<AwgResolution> ResolveAwgPeerHostsAsync(string runtimeProfile,
        Func<string, CancellationToken, Task<IPAddress[]>> resolve,
        CancellationToken cancellationToken, TimeSpan? timeout = null)
    {
        var root = JsonNode.Parse(runtimeProfile) as JsonObject
                   ?? throw new InvalidDataException("Windows tunnel profile is invalid.");
        var awgEndpoints = (root["endpoints"] as JsonArray)?.OfType<JsonObject>()
            .Where(endpoint => ReadJsonString(endpoint, "type") == "awg").ToArray() ?? [];
        var hosts = awgEndpoints.SelectMany(endpoint => (endpoint["peers"] as JsonArray)?.OfType<JsonObject>() ?? [])
            .Select(peer => ReadJsonString(peer, "address"))
            .Where(address => !string.IsNullOrWhiteSpace(address))
            .Select(address => address!.Trim('[', ']'))
            .Where(address => !IPAddress.TryParse(address, out _))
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
                        // A permanent lookup failure is local to this AWG endpoint.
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
                // The shared DNS deadline expired. Unresolved hosts are marked failed below.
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

        var failedTags = new HashSet<string>(StringComparer.Ordinal);
        foreach (var endpoint in awgEndpoints)
        {
            var endpointFailed = false;
            if (endpoint["peers"] is JsonArray peers)
            {
                foreach (var peer in peers.OfType<JsonObject>())
                {
                    var addressNode = peer["address"];
                    if (addressNode is not JsonValue value || !value.TryGetValue<string>(out var rawAddress) ||
                        string.IsNullOrWhiteSpace(rawAddress))
                    {
                        endpointFailed = true;
                        continue;
                    }
                    var address = rawAddress.Trim('[', ']');
                    if (IPAddress.TryParse(address, out var literal))
                    {
                        peer["address"] = literal.ToString();
                        continue;
                    }
                    if (!resolvedHosts.TryGetValue(address, out var resolved))
                    {
                        endpointFailed = true;
                        continue;
                    }
                    peer["address"] = resolved.ToString();
                }
            }
            else
            {
                endpointFailed = true;
            }

            if (endpointFailed && ReadJsonString(endpoint, "tag") is { Length: > 0 } tag)
                failedTags.Add(tag);
        }

        return new AwgResolution(root.ToJsonString(), failedTags);
    }

}
