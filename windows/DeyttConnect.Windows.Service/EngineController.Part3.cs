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
    private async Task MonitorTunnelHealthAsync(Process process, string routeTag,
        IReadOnlyList<string> tunAddresses, string tunInterfaceName,
        IReadOnlyDictionary<string, IPAddress[]> canaryAddresses, CancellationToken cancellationToken)
    {
        const int intervalSeconds = 60;
        const int canaryTimeoutSeconds = 5;
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(intervalSeconds));
        void OnNetworkChanged(object? _, EventArgs __)
        {
            try { _healthRecheck.Release(); }
            catch (SemaphoreFullException) { }
        }

        NetworkChange.NetworkAddressChanged += OnNetworkChanged;
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                var wake = await TunnelHealthMonitorWait.WaitAsync(
                    token => timer.WaitForNextTickAsync(token).AsTask(),
                    token => _healthRecheck.WaitAsync(token), cancellationToken).ConfigureAwait(false);
                if (wake is null || process.HasExited)
                    return;
                if (wake == TunnelHealthWake.NetworkChanged)
                    await Task.Delay(TimeSpan.FromSeconds(3), cancellationToken).ConfigureAwait(false);

                await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
                try
                {
                    if (!ReferenceEquals(_engine, process) || process.HasExited)
                        return;
                    SetSnapshot(new ServiceSnapshot("health_checking", "Повторно проверяем VPN-трафик…",
                        routeTag, Snapshot.ConnectedAt, HealthCheckedAt: Snapshot.HealthCheckedAt,
                        ActiveRouteTag: Snapshot.ActiveRouteTag,
                        TunnelLatencyMilliseconds: null, TunnelLatencyError: null));
                }
                finally { _gate.Release(); }

                var passed = false;
                try
                {
                    var tunnelInterface = FindTunInterface(tunAddresses, tunInterfaceName)
                        ?? throw new InvalidOperationException("The configured TUN address is unavailable.");
                    await VerifyHttpsThroughTunAsync(tunnelInterface,
                        TimeSpan.FromSeconds(canaryTimeoutSeconds), cancellationToken, canaryAddresses).ConfigureAwait(false);
                    passed = !process.HasExited;
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { return; }
                catch { }

                await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
                try
                {
                    if (!ReferenceEquals(_engine, process) || process.HasExited)
                        return;
                    var checkedAt = DateTimeOffset.UtcNow;
                    var transition = WindowsTunnelHealth.ApplyCanaryResult(passed, _consecutiveHealthFailures,
                        tunnelRouteProven: passed);
                    _consecutiveHealthFailures = transition.ConsecutiveFailures;
                    if (transition.State == "degraded" && _consecutiveHealthFailures >= 10)
                    {
                        var fatalDetail = "Маршрут перестал отвечать; соединение прервано. Попробуйте переподключиться.";
                        SetSnapshot(new ServiceSnapshot("error", fatalDetail, routeTag,
                            Snapshot.ConnectedAt, HealthCheckedAt: checkedAt,
                            ActiveRouteTag: null,
                            TunnelLatencyMilliseconds: null, TunnelLatencyError: null));
                        TryKill(process);
                        return;
                    }
                    var detail = transition.State switch
                    {
                        "connected" => "HTTPS проверен через TUN.",
                        "unknown" => "HTTPS доступен, но маршрут через TUN не подтверждён.",
                        "health_checking" => "Проверка временно не прошла; повторяем проверку VPN-трафика.",
                        _ => "Проверка VPN-трафика не прошла; соединение оставлено включённым.",
                    };
                    SetSnapshot(new ServiceSnapshot(transition.State, detail, routeTag,
                        Snapshot.ConnectedAt, HealthCheckedAt: transition.State == "unknown" ? null : checkedAt,
                        ActiveRouteTag: transition.State == "unknown" ? null : Snapshot.ActiveRouteTag,
                        TunnelLatencyMilliseconds: null, TunnelLatencyError: null));
                }
                finally { _gate.Release(); }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
        finally { NetworkChange.NetworkAddressChanged -= OnNetworkChanged; }
    }

    private async Task MonitorActiveRouteAsync(Process process, ActiveRouteTelemetry telemetry,
        CancellationToken cancellationToken)
    {
        async Task<bool> PollOnceAsync()
        {
            string? route = null;
            try
            {
                route = await telemetry.ReadActiveRouteTagAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { return false; }
            catch (OperationCanceledException) { }
            catch (Exception error) when (error is HttpRequestException or IOException or
                System.Text.Json.JsonException or InvalidDataException or ObjectDisposedException)
            {
                // Missing/invalid telemetry clears the optional route instead of retaining a stale location.
            }
            await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                if (!ReferenceEquals(_engine, process) || !ReferenceEquals(_activeRouteTelemetry, telemetry) ||
                    process.HasExited)
                    return false;
                var snapshot = Snapshot;
                if (snapshot.State is "checking" or "connected" or "health_checking" or "degraded")
                    SetSnapshot(snapshot with { ActiveRouteTag = route });
            }
            finally { _gate.Release(); }
            return string.IsNullOrWhiteSpace(route);
        }

        try
        {
            for (var burst = 0; burst < 15 && !cancellationToken.IsCancellationRequested; burst++)
            {
                if (!await PollOnceAsync().ConfigureAwait(false))
                    break;
                await Task.Delay(TimeSpan.FromMilliseconds(350), cancellationToken).ConfigureAwait(false);
            }

            using var timer = new PeriodicTimer(TimeSpan.FromSeconds(3));
            while (await timer.WaitForNextTickAsync(cancellationToken).ConfigureAwait(false))
                await PollOnceAsync().ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
    }

    private static async Task<WindowsTunnelCanaryInterface> WaitForTunInterfaceAsync(Process process,
        IReadOnlyList<string> tunAddresses, string tunInterfaceName, CancellationToken cancellationToken)
    {
        const int maximumAttempts = 200;
        for (var attempt = 0; attempt < maximumAttempts; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (process.HasExited)
                throw new InvalidOperationException("VPN engine exited before the TUN address appeared.");
            var tunnelInterface = FindTunInterface(tunAddresses, tunInterfaceName);
            if (tunnelInterface is not null)
                return tunnelInterface;
            var pollInterval = TimeSpan.FromMilliseconds(attempt < 40 ? 20 : 100);
            await Task.Delay(pollInterval, cancellationToken).ConfigureAwait(false);
        }
        throw new InvalidOperationException("The configured TUN address is not assigned to an active interface.");
    }

    private static async Task<long> VerifyHttpsThroughTunAsync(WindowsTunnelCanaryInterface tunnelInterface,
        TimeSpan timeout, CancellationToken cancellationToken,
        IReadOnlyDictionary<string, IPAddress[]>? resolvedAddresses = null)
    {
        // Canaries are independent; one unreachable host must not delay a working route.
        var probes = TunnelCanaries.Select<(string Url, HttpStatusCode? ExpectedStatus), Func<CancellationToken, Task<long?>>>(canary =>
            async token =>
            {
                using var http = CreateTunnelHttpClient(tunnelInterface, timeout, resolvedAddresses);
                return await FetchCanaryLatencyAsync(http, canary.Url, canary.ExpectedStatus, token).ConfigureAwait(false);
            }).ToArray();
        return await FirstSuccessfulCanaryAsync(probes, cancellationToken).ConfigureAwait(false);
    }

    private static async Task<long?> FetchCanaryLatencyAsync(HttpClient client, string url,
        HttpStatusCode? expectedStatus, CancellationToken token)
    {
        var started = Stopwatch.GetTimestamp();
        using var response = await client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, token)
            .ConfigureAwait(false);
        var accepted = expectedStatus is { } expected ? response.StatusCode == expected : response.IsSuccessStatusCode;
        return accepted ? (long)Math.Max(1, Stopwatch.GetElapsedTime(started).TotalMilliseconds) : null;
    }

    internal static async Task<long> FirstSuccessfulCanaryAsync(
        IReadOnlyList<Func<CancellationToken, Task<long?>>> probes, CancellationToken cancellationToken)
    {
        if (probes.Count == 0)
            throw new ArgumentException("At least one HTTPS canary is required.", nameof(probes));

        using var attemptsCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var pending = probes.Select(async probe =>
        {
            try { return (Latency: await probe(attemptsCancellation.Token).ConfigureAwait(false), Error: (Exception?)null); }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
            catch (Exception error) when (error is HttpRequestException or OperationCanceledException or IOException)
            {
                return (Latency: (long?)null, Error: error);
            }
        }).ToList();
        Exception? lastError = null;
        try
        {
            while (pending.Count != 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var completed = await Task.WhenAny(pending).ConfigureAwait(false);
                pending.Remove(completed);
                var result = await completed.ConfigureAwait(false);
                if (result.Latency is { } latency)
                    return latency;
                lastError = result.Error ?? lastError;
            }
        }
        finally
        {
            attemptsCancellation.Cancel();
            try { await Task.WhenAll(pending).ConfigureAwait(false); }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested) { }
        }

        throw new HttpRequestException("No HTTPS canary passed through TUN.", lastError);
    }

    private static string SummarizeTunnelFailure(string stage, Exception error)
    {
        if (error is InvalidOperationException && error.Message.Contains("engine exited", StringComparison.Ordinal))
            return "Ядро VPN остановилось до появления TUN-адреса.";
        if (stage == "core")
            return "Ядро VPN остановилось до проверки трафика.";
        if (stage == "TUN")
            return "VPN запустился, но TUN-адаптер не получил адрес.";

        for (var current = error; current is not null; current = current.InnerException)
        {
            if (current is SocketException socket)
                return $"HTTPS через TUN: ошибка сокета {socket.SocketErrorCode}.";
            if (current is OperationCanceledException)
                return "HTTPS через TUN: время ожидания истекло.";
            if (current is System.Security.Authentication.AuthenticationException)
                return "HTTPS через TUN: ошибка TLS.";
        }
        return "HTTPS через TUN не прошёл; проверь доступность выбранного маршрута.";
    }

    private static WindowsTunnelCanaryInterface? FindTunInterface(IReadOnlyList<string> configuredAddresses, string tunInterfaceName)
    {
        var interfaceAddresses = new List<WindowsTunnelCanaryInterface>();
        foreach (var networkInterface in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (networkInterface.OperationalStatus != OperationalStatus.Up ||
                !string.Equals(networkInterface.Name, tunInterfaceName, StringComparison.OrdinalIgnoreCase))
                continue;
            try
            {
                var properties = networkInterface.GetIPProperties();
                foreach (var unicast in properties.UnicastAddresses)
                {
                    var interfaceIndex = unicast.Address.AddressFamily switch
                    {
                        AddressFamily.InterNetwork => properties.GetIPv4Properties()?.Index ?? 0,
                        AddressFamily.InterNetworkV6 => properties.GetIPv6Properties()?.Index ?? 0,
                        _ => 0,
                    };
                    if (interfaceIndex > 0)
                        interfaceAddresses.Add(new WindowsTunnelCanaryInterface(unicast.Address, interfaceIndex) { Name = networkInterface.Name });
                }
            }
            catch (Exception error) when (error is NetworkInformationException or PlatformNotSupportedException)
            {
                // An interface can disappear or lack index data while Windows rebuilds routes.
            }
        }
        return WindowsTunnelCanaryRoute.SelectInterface(configuredAddresses, interfaceAddresses);
    }

    internal static bool IsOwnedTunInterface(string name) =>
        name.Equals(PrimaryTunInterfaceName, StringComparison.OrdinalIgnoreCase) ||
        name.Equals(RecoveryTunInterfaceName, StringComparison.OrdinalIgnoreCase) ||
        (name.StartsWith(PrimaryTunInterfaceName + "-", StringComparison.OrdinalIgnoreCase) &&
         Guid.TryParseExact(name.AsSpan(PrimaryTunInterfaceName.Length + 1), "N", out _));

    private static string? FindActiveHappTunnel()
    {
        try
        {
            return NetworkInterface.GetAllNetworkInterfaces()
                .FirstOrDefault(networkInterface =>
                    networkInterface.Name.Equals("happ-tun", StringComparison.OrdinalIgnoreCase) &&
                    networkInterface.OperationalStatus == OperationalStatus.Up &&
                    networkInterface.GetIPProperties().UnicastAddresses.Any(unicast =>
                        unicast.Address.AddressFamily == AddressFamily.InterNetwork &&
                        !IPAddress.IsLoopback(unicast.Address)))?.Name;
        }
        catch (NetworkInformationException)
        {
            return null;
        }
    }

    internal static async Task<IReadOnlyDictionary<string, IPAddress[]>> ResolveCanaryAddressesAsync(
        Func<string, CancellationToken, Task<IPAddress[]>> resolve, CancellationToken cancellationToken,
        TimeSpan? timeout = null)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(timeout ?? TimeSpan.FromSeconds(6));
        var resolved = new System.Collections.Concurrent.ConcurrentDictionary<string, IPAddress[]>(
            StringComparer.OrdinalIgnoreCase);
        var lookups = TunnelCanaries.Select(canary => new Uri(canary.Url).Host)
            .Distinct(StringComparer.OrdinalIgnoreCase).Select(async host =>
        {
            try
            {
                for (var attempt = 0; attempt < 3; attempt++)
                {
                    using var attemptDeadline = CancellationTokenSource.CreateLinkedTokenSource(deadline.Token);
                    attemptDeadline.CancelAfter(TimeSpan.FromSeconds(2));
                    try
                    {
                        var addresses = await resolve(host, attemptDeadline.Token).WaitAsync(attemptDeadline.Token)
                            .ConfigureAwait(false);
                        var usable = addresses.Where(address => address.AddressFamily is
                            AddressFamily.InterNetwork or AddressFamily.InterNetworkV6).Distinct().ToArray();
                        if (usable.Length != 0)
                        {
                            resolved[host] = usable;
                            return;
                        }
                    }
                    catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
                    catch (OperationCanceledException) when (deadline.IsCancellationRequested) { return; }
                    catch (OperationCanceledException) { }
                    catch (SocketException error) when (IsTransientDnsFailure(error.SocketErrorCode)) { }
                    catch (SocketException) { return; }
                    if (attempt < 2)
                        await Task.Delay(TimeSpan.FromMilliseconds(150), deadline.Token).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested) { }
        }).ToList();
        try
        {
            while (lookups.Count != 0 && resolved.IsEmpty && !deadline.IsCancellationRequested)
            {
                var completed = await Task.WhenAny(lookups).ConfigureAwait(false);
                lookups.Remove(completed);
                await completed.ConfigureAwait(false);
            }
        }
        catch
        {
            deadline.Cancel();
            _ = DisposeAfterCanaryLookupsAsync(lookups, deadline);
            throw;
        }
        if (lookups.Count == 0)
            deadline.Dispose();
        else
            // Keep late DNS results available to tunnel verification.
            _ = DisposeAfterCanaryLookupsAsync(lookups, deadline);
        cancellationToken.ThrowIfCancellationRequested();
        return resolved;
    }

    private static async Task DisposeAfterCanaryLookupsAsync(IEnumerable<Task> lookups,
        CancellationTokenSource deadline)
    {
        try { await Task.WhenAll(lookups).ConfigureAwait(false); }
        catch { /* A successful bootstrap address remains valid if an optional canary fails. */ }
        finally { deadline.Dispose(); }
    }

    private static HttpClient CreateTunnelHttpClient(WindowsTunnelCanaryInterface tunnelInterface,
        TimeSpan timeout, IReadOnlyDictionary<string, IPAddress[]>? resolvedAddresses = null)
    {
        var handler = new SocketsHttpHandler
        {
            UseProxy = false,
            AllowAutoRedirect = false,
            ConnectCallback = async (context, cancellationToken) =>
            {
                var destinationAddresses = await ResolveCanaryDestinationAsync(context.DnsEndPoint.Host,
                    resolvedAddresses, ResolveDnsAddressesAsync, cancellationToken).ConfigureAwait(false);
                Exception? lastError = null;
                var matchingAddresses = destinationAddresses.Where(address =>
                    address.AddressFamily == tunnelInterface.Address.AddressFamily).ToArray();
                for (var index = 0; index < matchingAddresses.Length; index++)
                {
                    var destinationAddress = matchingAddresses[index];
                    var socket = new Socket(tunnelInterface.Address.AddressFamily, SocketType.Stream, ProtocolType.Tcp);
                    using var connectCts = index < matchingAddresses.Length - 1
                        ? CancellationTokenSource.CreateLinkedTokenSource(cancellationToken)
                        : null;
                    connectCts?.CancelAfter(TimeSpan.FromMilliseconds(1500));
                    var connectToken = connectCts?.Token ?? cancellationToken;
                    try
                    {
                        socket.Bind(new IPEndPoint(tunnelInterface.Address, 0));
                        SetOutgoingInterface(socket, tunnelInterface);
                        await socket.ConnectAsync(new IPEndPoint(destinationAddress, context.DnsEndPoint.Port),
                            connectToken).ConfigureAwait(false);
                        return new NetworkStream(socket, ownsSocket: true);
                    }
                    catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                    {
                        socket.Dispose();
                        throw;
                    }
                    catch (Exception error)
                    {
                        lastError = error;
                        socket.Dispose();
                    }
                }
                throw new HttpRequestException("No HTTPS destination could be reached through TUN.", lastError);
            },
        };
        return new HttpClient(handler) { Timeout = timeout };
    }

    internal static Task<IPAddress[]> ResolveCanaryDestinationAsync(string host,
        IReadOnlyDictionary<string, IPAddress[]>? bootstrapAddresses,
        Func<string, CancellationToken, Task<IPAddress[]>> resolve, CancellationToken cancellationToken)
    {
        if (bootstrapAddresses is not null)
        {
            return Task.FromResult(bootstrapAddresses.TryGetValue(host, out var ips) && ips.Length > 0
                ? ips
                : Array.Empty<IPAddress>());
        }
        return resolve(host, cancellationToken);
    }

}
