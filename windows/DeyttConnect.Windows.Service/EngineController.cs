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

internal sealed record ServiceSnapshot(string State, string Detail,
    string? RouteTag = null, DateTimeOffset? ConnectedAt = null,
    IReadOnlyList<ServiceProbeResult>? ProbeResults = null,
    DateTimeOffset? HealthCheckedAt = null,
    string? ActiveRouteTag = null,
    long? TunnelLatencyMilliseconds = null,
    string? TunnelLatencyError = null,
    IReadOnlyList<LocalStrategyResult>? LocalResults = null);

internal sealed partial class EngineController
{
    private const int MaximumProfileBytes = 2 * 1024 * 1024;
    private const int MaximumAwgProfileBytes = 512 * 1024;
    private const int MaximumAwgProfilesTotalBytes = 4 * 1024 * 1024;
    private const string PrimarySpeedDownloadUrl = "https://speed.cloudflare.com/__down?bytes=33554432";
    private const string FallbackSpeedDownloadUrl = "https://deytt.space/api/tg/mobile/probe/download";
    private const double DownloadWarmupMilliseconds = 500d;
    private const double DownloadMinSteadyMilliseconds = 250d;
    private const long DownloadMinSteadyBytes = 64L * 1024;
    private static readonly (string Url, HttpStatusCode? ExpectedStatus)[] TunnelCanaries =
    [
        ("https://www.cloudflare.com/cdn-cgi/trace", HttpStatusCode.OK),
        ("https://www.gstatic.com/generate_204", HttpStatusCode.NoContent),
    ];
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly SemaphoreSlim _healthRecheck = new(0, 1);
    private Process? _engine;
    private EngineProcessLifetime? _engineLifetime;
    private Process? _xray;
    private EngineProcessLifetime? _xrayLifetime;
    private volatile CancellationTokenSource? _verification;
    private CancellationTokenSource? _probeCancellation;
    private TunnelHealthMonitorLifetime? _healthMonitor;
    private ActiveRouteTelemetry? _activeRouteTelemetry;
    private ProbeRouteEndpoint? _connectedProbe;
    private string? _profilePath;
    private string? _xrayProfilePath;
    private string? _routeTag;
    internal const string PrimaryTunInterfaceName = "deytt-connect";
    private const string RecoveryTunInterfaceName = "deytt-connect-recovery";
    private string _tunInterfaceName = PrimaryTunInterfaceName;
    private IReadOnlyList<string>? _tunAddresses;
    private IReadOnlyDictionary<string, IPAddress[]>? _canaryAddresses;
    private ServiceSnapshot _snapshot = new("disconnected", "VPN выключен");
    private readonly object _probeProgressLock = new();
    private readonly Dictionary<string, ServiceProbeResult> _probeProgress = new(StringComparer.Ordinal);
    private int _consecutiveHealthFailures;
    private int _tunStartupCollisionRetries;

    internal sealed record AwgResolution(string Profile, IReadOnlySet<string> FailedEndpointTags);
    internal sealed record OutboundHostResolution(string Profile, IReadOnlySet<string> FailedOutboundTags);
    internal sealed record ConnectionHostResolution(string Profile, IReadOnlySet<string> FailedOutboundTags,
        IReadOnlySet<string> FailedEndpointTags);
    internal sealed record ProbeAwgResolution(string Profile, IReadOnlyList<ProbeRouteEndpoint> Endpoints,
        IReadOnlyList<ServiceProbeResult> FailedResults);

    private readonly Func<string, CancellationToken, Task<IPAddress[]>> _resolveConnectionAddress;

    public EngineController() : this(ResolveDnsAddressesAsync) { }

    internal EngineController(Func<string, CancellationToken, Task<IPAddress[]>> resolveConnectionAddress) =>
        _resolveConnectionAddress = resolveConnectionAddress;

    public ServiceSnapshot Snapshot => Volatile.Read(ref _snapshot);

    public ServiceSnapshot GetProbeProgress()
    {
        lock (_probeProgressLock)
            return new ServiceSnapshot("probe_progress", "Проверка маршрутов выполняется.",
                ProbeResults: _probeProgress.Values.Take(32).ToArray());
    }

    public async Task<ServiceSnapshot> MeasureConnectedRouteAsync(string? speedToken, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        ServiceSnapshot connection;
        ProbeRouteEndpoint probe;
        CancellationToken connectionToken;
        ActiveRouteTelemetry? telemetry;
        try
        {
            connection = Snapshot with { TunnelLatencyMilliseconds = null, TunnelLatencyError = null };
            if (connection.State != "connected" || _engine is not { HasExited: false } ||
                _connectedProbe is not { } currentProbe || _verification is not { } verification)
                return connection;
            probe = currentProbe;
            connectionToken = verification.Token;
            telemetry = _activeRouteTelemetry;
        }
        finally { _gate.Release(); }

        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, connectionToken);
        using var http = new HttpClient(RouteProxyTransport.CreateHandler(probe)) { Timeout = Timeout.InfiniteTimeSpan };
        var routeTag = connection.ActiveRouteTag ?? probe.RouteTag;
        var verifyAutomaticRoute = telemetry is not null && routeTag != probe.RouteTag;
        var result = connection;
        try
        {
            if (verifyAutomaticRoute && await telemetry!.ReadActiveRouteTagAsync(lifetime.Token).ConfigureAwait(false) != routeTag)
                return connection;
            if (speedToken is null)
            {
                var measurement = await RouteLatencyProbe.MeasureAsync(http, lifetime.Token).ConfigureAwait(false);
                result = connection with
                {
                    TunnelLatencyMilliseconds = measurement.LatencyMilliseconds,
                    TunnelLatencyError = measurement.Failure,
                };
            }
            else
            {
                var sample = await MeasureDownloadWithClientAsync(http, speedToken, lifetime.Token, (_, _, _) => { },
                    TimeSpan.FromSeconds(4), TimeSpan.FromSeconds(4), streamCount: 2).ConfigureAwait(false);
                result = connection with { ProbeResults = [new(routeTag, null, sample.BytesPerSecond, sample.Error)] };
            }
            if (verifyAutomaticRoute && await telemetry!.ReadActiveRouteTagAsync(lifetime.Token).ConfigureAwait(false) != routeTag)
                return connection;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception error) when (error is HttpRequestException or IOException or OperationCanceledException or
            JsonException or ObjectDisposedException)
        {
            result = speedToken is null
                ? connection with { TunnelLatencyError = "Нет ответа через VPN." }
                : connection with { ProbeResults = [new(routeTag, null, null, "Сервер скорости недоступен.")] };
        }

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var current = Snapshot;
            return ReferenceEquals(_connectedProbe, probe) && _engine is { HasExited: false } &&
                current.State == "connected" && current.ConnectedAt == connection.ConnectedAt &&
                (current.ActiveRouteTag ?? probe.RouteTag) == routeTag
                ? result : current with { TunnelLatencyMilliseconds = null, TunnelLatencyError = null };
        }
        finally { _gate.Release(); }
    }

    public async Task<ServiceSnapshot> ConnectAsync(string profile, string routeTag, string? awgConfig,
        CancellationToken cancellationToken,
        IReadOnlyList<string>? customBypassDomains = null,
        IReadOnlyList<string>? customBypassProcesses = null,
        string? splitTunnelMode = null)
    {
        var generation = CancelLocalOperation();
        CancelProbe();
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        var preparing = false;
        try
        {
            if (generation != Volatile.Read(ref _localGeneration)) return Snapshot;
            StopCore();
            _tunStartupCollisionRetries = 0;
            if (System.Text.Encoding.UTF8.GetByteCount(profile) is <= 0 or > MaximumProfileBytes)
                return SetError("Профиль подписки недопустимого размера.");
            if (awgConfig is not null && System.Text.Encoding.UTF8.GetByteCount(awgConfig) > MaximumAwgProfileBytes)
                return SetError("Профиль AmneziaWG недопустимого размера.");

            var starting = new ServiceSnapshot("starting", "Подготовка VPN…", routeTag);
            var connection = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            _verification = connection;
            SetSnapshot(starting);

            // Acknowledge startup before DNS or process creation so Disconnect can interrupt preparation.
            var connectionToken = connection.Token;
            _ = Task.Run(() => PrepareConnectionAsync(profile, routeTag, awgConfig, customBypassDomains,
                customBypassProcesses, splitTunnelMode, connectionToken));
            preparing = true;
            return starting;
        }
        finally
        {
            if (!preparing)
                _gate.Release();
        }
    }

    private async Task PrepareConnectionAsync(string profile, string routeTag, string? awgConfig,
        IReadOnlyList<string>? customBypassDomains, IReadOnlyList<string>? customBypassProcesses,
        string? splitTunnelMode, CancellationToken cancellationToken)
    {
        using var preflight = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var canaryTask = ResolveCanaryAddressesAsync(_resolveConnectionAddress, preflight.Token);
        try
        {
            cancellationToken.ThrowIfCancellationRequested();

            var lteSocksPort = routeTag == CdnLteProfile.RouteTag ? AllocateLoopbackPort() : (int?)null;
            var xrayRoutes = lteSocksPort is null && awgConfig is null
                ? await XrayRouteProfile.PrepareAsync(profile, _resolveConnectionAddress, cancellationToken, routeTag)
                    .ConfigureAwait(false)
                : null;
            // A full TUN must bootstrap on the physical network; binding it to Happ creates a routing loop.
            var runtimeProfile = TunnelProfileBuilder.Build(xrayRoutes?.Profile ?? profile, routeTag, awgConfig,
                null, customBypassDomains, customBypassProcesses, splitTunnelMode,
                cdnLteSocksPort: lteSocksPort, localPorts: xrayRoutes?.LocalPorts,
                geoDirectory: Path.Combine(AppContext.BaseDirectory, "geo"));
            var connectionHosts = await ResolveConnectionHostsAsync(runtimeProfile, awgConfig is not null,
                _resolveConnectionAddress, cancellationToken).ConfigureAwait(false);
            runtimeProfile = connectionHosts.Profile;
            if (connectionHosts.FailedOutboundTags.Count != 0 &&
                (connectionHosts.FailedOutboundTags.Contains(routeTag) ||
                 !PruneFailedAutoOutbounds(runtimeProfile, routeTag, connectionHosts.FailedOutboundTags, out runtimeProfile)))
            {
                SetError("Не удалось разрешить адрес VPN-сервера до запуска TUN. Проверьте DNS сети и повторите.");
                return;
            }
            if (connectionHosts.FailedEndpointTags.Count != 0)
            {
                StopCore();
                SetError("Не удалось разрешить адрес узла AmneziaWG. Проверьте соединение и повторите.");
                return;
            }
            var tunAddresses = TunnelProfileBuilder.GetTunAddresses(runtimeProfile);
            var enginePath = GetEnginePath();
            if (!File.Exists(enginePath))
            {
                SetError("Не найдено ядро VPN. Переустановите приложение.");
                return;
            }
            var probe = CreateProbeEndpoint(routeTag, $"deytt-connected-probe-{Guid.NewGuid():N}", awgConfig);
            var measurementOutbound = awgConfig is null ? routeTag : TunnelProfileBuilder.AwgEndpointTag(routeTag);
            runtimeProfile = TunnelProfileBuilder.AddConnectedProbe(runtimeProfile, probe, measurementOutbound);
            _connectedProbe = probe;
            (runtimeProfile, _activeRouteTelemetry) = ActiveRouteTelemetry.Create(runtimeProfile, routeTag, measurementOutbound, xrayRoutes?.LocalPorts);
            _tunInterfaceName = PrimaryTunInterfaceName;
            if (OperatingSystem.IsWindows())
                (runtimeProfile, _tunInterfaceName) = WithFreshTunInterface(runtimeProfile);
            _profilePath = WritePrivateProfile(runtimeProfile);

            if (lteSocksPort.HasValue || xrayRoutes is not null)
            {
                var xrayConfig = xrayRoutes?.Xray ?? CdnLteProfile.BuildXrayConfig(profile, lteSocksPort!.Value);
                var socksPorts = xrayRoutes?.Ports ?? new[] { lteSocksPort!.Value };
                var xray = await StartProfileXrayAsync(xrayConfig, socksPorts, cancellationToken)
                    .ConfigureAwait(false);
                _ = MonitorXrayAsync(xray);
            }

            // Resolve before TUN changes routing; keep pre-TUN wait minimal with safe fallback CDN IPs.
            IReadOnlyDictionary<string, IPAddress[]> canaryAddresses;
            try
            {
                using var canaryTimeout = CancellationTokenSource.CreateLinkedTokenSource(preflight.Token);
                canaryTimeout.CancelAfter(TimeSpan.FromMilliseconds(50));
                canaryAddresses = await canaryTask.WaitAsync(canaryTimeout.Token).ConfigureAwait(false);
            }
            catch
            {
                canaryAddresses = new Dictionary<string, IPAddress[]>(StringComparer.OrdinalIgnoreCase);
            }
            var fallbackCanaryAddresses = new Dictionary<string, IPAddress[]>(StringComparer.OrdinalIgnoreCase)
            {
                ["www.cloudflare.com"] = [IPAddress.Parse("104.16.123.96"), IPAddress.Parse("104.16.124.96")],
                ["www.gstatic.com"] = [IPAddress.Parse("142.251.20.94"), IPAddress.Parse("172.217.16.227")],
            };
            if (canaryAddresses.Count < fallbackCanaryAddresses.Count)
            {
                var mergedCanary = new Dictionary<string, IPAddress[]>(canaryAddresses, StringComparer.OrdinalIgnoreCase);
                foreach (var fallback in fallbackCanaryAddresses)
                    mergedCanary.TryAdd(fallback.Key, fallback.Value);
                canaryAddresses = mergedCanary;
            }
            cancellationToken.ThrowIfCancellationRequested();

            var runtimeDiagnostic = new EngineRuntimeDiagnostic();
            var process = StartOwnedEngine(enginePath, _profilePath, runtimeDiagnostic);
            _routeTag = routeTag;
            _tunAddresses = tunAddresses;
            _canaryAddresses = canaryAddresses;
            _ = MonitorEngineAsync(process, runtimeDiagnostic);

            SetSnapshot(new ServiceSnapshot("starting", "Запускаем туннель…", routeTag));
            _ = VerifyTunnelAsync(process, routeTag, tunAddresses, _tunInterfaceName,
                runtimeDiagnostic, cancellationToken, canaryAddresses);
        }
        catch (InvalidDataException error)
        {
            StopCore();
            SetError($"Ошибка профиля подписки: {error.Message}");
        }
        catch (InvalidOperationException error)
        {
            StopCore();
            SetError(error.Message);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            StopCore();
            SetSnapshot(new ServiceSnapshot("disconnected", "VPN выключен"));
        }
        catch
        {
            StopCore();
            SetError("Не удалось запустить VPN-службу.");
        }
        finally
        {
            try
            {
                await preflight.CancelAsync().ConfigureAwait(false);
                await canaryTask.ConfigureAwait(false);
            }
            catch (Exception)
            {
                // Optional bootstrap DNS cannot keep the connection gate locked.
            }
            finally { _gate.Release(); }
        }
    }

    public async Task<ServiceSnapshot> ProbeAsync(string profile, IReadOnlyList<string> routeTags,
        IReadOnlyDictionary<string, string> awgProfiles, string method, string token,
        CancellationToken cancellationToken)
    {
        var generation = Volatile.Read(ref _localGeneration);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        var probeRequestInitialized = false;
        var gateHeld = true;
        // A probe owns its SOCKS listeners, engine, Xray and temporary profiles.
        // Its cleanup must never touch a live tunnel, even after a failed startup.
        var diagnostics = new EngineController();
        try
        {
            if (generation != Volatile.Read(ref _localGeneration))
                return ProbeError("проверка отменена сменой режима");
            var connected = OperatingSystem.IsWindows() && Snapshot.State == "connected" &&
                _engine is { HasExited: false };
            if (!connected && (Snapshot.State is "connected" or "starting" or "checking" ||
                _engine is { HasExited: false }))
                return ProbeError("Сначала отключите VPN для проверки маршрутов.");
            if (_probeCancellation is not null)
                return ProbeError("Проверка маршрутов уже выполняется.");
            if (!IsProbeRequestValid(profile, routeTags, awgProfiles, method))
                return ProbeError("Список маршрутов не прошёл проверку.");

            using var probeCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken,
                connected ? _verification?.Token ?? CancellationToken.None : CancellationToken.None);
            Interlocked.Exchange(ref _probeCancellation, probeCancellation);
            probeRequestInitialized = true;
            var probeToken = probeCancellation.Token;
            if (connected)
            {
                // Keep health checks, disconnect and foreground measurements responsive.
                _gate.Release();
                gateHeld = false;
            }

            var endpoints = CreateProbeEndpoints(routeTags, awgProfiles);
            var requestedEndpoints = endpoints;
            lock (_probeProgressLock)
            {
                _probeProgress.Clear();
                foreach (var endpoint in endpoints)
                    _probeProgress[endpoint.RouteTag] = new ServiceProbeResult(endpoint.RouteTag, null, null, null,
                        "latency", 1);
            }
            var xrayRoutes = await XrayRouteProfile.PrepareAsync(profile, ResolveDnsAddressesAsync, probeToken)
                .ConfigureAwait(false);
            var probeProfile = TunnelProfileBuilder.BuildProbeProfile(xrayRoutes?.Profile ?? profile, endpoints,
                connected ? FindXrayDialer(null).InterfaceName : FindActiveHappTunnel(), xrayRoutes?.LocalPorts);
            var resolvedProbe = await ResolveProbeAwgHostsAsync(probeProfile, endpoints,
                ResolveDnsAddressesAsync, probeToken).ConfigureAwait(false);
            endpoints = resolvedProbe.Endpoints;
            foreach (var failed in resolvedProbe.FailedResults)
                PublishProbeProgress(failed);
            if (endpoints.Count == 0)
            {
                var noRoutes = SnapshotProbeProgress();
                return new ServiceSnapshot("probe_complete", "Проверка маршрутов завершена.",
                    ProbeResults: noRoutes.ProbeResults);
            }
            probeProfile = resolvedProbe.Profile;
            var resolvedOutbounds = await ResolveOutboundServerHostsAsync(probeProfile,
                ResolveDnsAddressesAsync, probeToken).ConfigureAwait(false);
            probeProfile = resolvedOutbounds.Profile;
            diagnostics._profilePath = WritePrivateProfile(probeProfile);
            var enginePath = GetEnginePath();
            if (!File.Exists(enginePath))
                return ProbeError("Не найдено ядро VPN. Переустановите приложение.");

            if (xrayRoutes is not null)
                await diagnostics.StartProfileXrayAsync(xrayRoutes.Xray, xrayRoutes.Ports, probeToken).ConfigureAwait(false);

            var runtimeDiagnostic = new EngineRuntimeDiagnostic();
            var process = diagnostics.StartOwnedEngine(enginePath, diagnostics._profilePath, runtimeDiagnostic);
            using var measurementCancellation = CancellationTokenSource.CreateLinkedTokenSource(probeToken);
            using var monitorCancellation = new CancellationTokenSource();
            var engineMonitor = WatchProbeEngineAsync(process, measurementCancellation, monitorCancellation.Token);
            IReadOnlyList<ServiceProbeResult> results;
            try
            {
                await ProbeListenerReadiness.WaitAsync(endpoints.Select(endpoint => endpoint.Port).ToArray(),
                    () => process.HasExited, measurementCancellation.Token).ConfigureAwait(false);
                var canMeasureSpeed = CanMeasureSpeedToken(token);
                var failures = new ConcurrentDictionary<string, string>(StringComparer.Ordinal);
                var sharedClients = new ConcurrentDictionary<string, HttpClient>(StringComparer.Ordinal);
                HttpClient GetOrCreateClient(ProbeRouteEndpoint endpoint) =>
                    sharedClients.GetOrAdd(endpoint.RouteTag, _ =>
                        new HttpClient(RouteProxyTransport.CreateHandler(endpoint), disposeHandler: true)
                        {
                            Timeout = Timeout.InfiniteTimeSpan,
                        });

                async Task<long?> Measure(ProbeRouteEndpoint endpoint, string _, CancellationToken ct,
                    Action<int, long?> report)
                {
                    var http = GetOrCreateClient(endpoint);
                    var result = await RouteLatencyProbe.MeasureAsync(http, ct,
                        observation => report(observation.Attempt, observation.LatencyMilliseconds),
                        RouteLatencyProbe.ProductionTimeouts).ConfigureAwait(false);
                    if (result.Failure is { } failure)
                    {
                        failures[endpoint.RouteTag] = failure;
                    }
                    else if (result.LatencyMilliseconds is not null && canMeasureSpeed)
                    {
                        // Pre-warm DNS/TLS/keep-alive session to deytt.space in parallel with other
                        // latency probes without downloading a body so sequential speed starts immediately.
                        await WarmSpeedConnectionAsync(http, ct).ConfigureAwait(false);
                    }
                    return result.LatencyMilliseconds;
                }

                async Task<DownloadMeasurement> MeasureDownloadWithReuseAsync(ProbeRouteEndpoint endpoint,
                    string probeTokenValue, CancellationToken ct, Action<long, long, long?> reportProgress)
                {
                    var http = GetOrCreateClient(endpoint);
                    try
                    {
                        var measurement = await MeasureDownloadWithClientAsync(http, probeTokenValue, ct, reportProgress,
                            TimeSpan.FromSeconds(5.5), TimeSpan.FromSeconds(4), streamCount: 2).ConfigureAwait(false);
                        if (measurement.Retryable && sharedClients.TryRemove(endpoint.RouteTag, out var stale))
                            stale.Dispose();
                        return measurement;
                    }
                    catch
                    {
                        if (sharedClients.TryRemove(endpoint.RouteTag, out var stale))
                            stale.Dispose();
                        throw;
                    }
                }

                try
                {
                    results = await MeasureRoutesAsync(endpoints, method, token, measurementCancellation.Token,
                        PublishProbeProgress, Measure, MeasureDownloadWithReuseAsync,
                        endpoint => failures.GetValueOrDefault(endpoint.RouteTag)).ConfigureAwait(false);
                }
                finally
                {
                    foreach (var client in sharedClients.Values)
                        client.Dispose();
                }
            }
            catch (TimeoutException)
            {
                return ProbeError("Ядро VPN не открыло локальные порты диагностики вовремя.");
            }
            catch (OperationCanceledException) when (!probeToken.IsCancellationRequested && process.HasExited)
            {
                await runtimeDiagnostic.WaitForDrainAsync().ConfigureAwait(false);
                return ProbeError(FormatProbeStartupFailure(process.ExitCode, runtimeDiagnostic.ExitReason ?? ""));
            }
            catch (InvalidOperationException) when (process.HasExited)
            {
                await runtimeDiagnostic.WaitForDrainAsync().ConfigureAwait(false);
                return ProbeError(FormatProbeStartupFailure(process.ExitCode, runtimeDiagnostic.ExitReason ?? ""));
            }
            finally
            {
                monitorCancellation.Cancel();
                await engineMonitor.ConfigureAwait(false);
            }
            if (process.HasExited && !probeToken.IsCancellationRequested)
            {
                var failure = runtimeDiagnostic.LatestError is { } reason
                    ? $"Ядро VPN остановилось: {reason}"
                    : "Ядро VPN остановилось во время диагностики.";
                results = results.Select(result => result.Stage == "complete" ? result : result with
                    { Error = failure, Stage = "error", BytesPerSecond = null }).ToArray();
                foreach (var result in results)
                    PublishProbeProgress(result);
            }
            var allResults = OrderProbeResults(requestedEndpoints,
                results.Concat(resolvedProbe.FailedResults).ToArray());
            lock (_probeProgressLock)
                _probeProgress.Clear();
            if (probeToken.IsCancellationRequested)
                return new ServiceSnapshot("probe_cancelled", "Проверка маршрутов остановлена.",
                    ProbeResults: allResults);
            return new ServiceSnapshot("probe_complete", "Проверка маршрутов завершена.",
                ProbeResults: allResults);
        }
        catch (InvalidDataException error)
        {
            return ProbeError($"Профиль подписки не подходит для проверки маршрутов: {error.Message}");
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            return new ServiceSnapshot("probe_cancelled", "Проверка маршрутов остановлена.",
                ProbeResults: SnapshotProbeProgress().ProbeResults);
        }
        catch (Exception ex)
        {
            return ProbeError($"Не удалось проверить маршруты: {ex.Message}");
        }
        finally
        {
            if (diagnostics._profilePath is not null)
                diagnostics.StopCore();
            if (probeRequestInitialized)
            {
                lock (_probeProgressLock)
                    _probeProgress.Clear();
                Interlocked.Exchange(ref _probeCancellation, null);
            }
            if (gateHeld)
                _gate.Release();
        }
    }

    internal static bool IsProbeRequestValid(string profile, IReadOnlyList<string> routeTags,
        IReadOnlyDictionary<string, string> awgProfiles, string method)
    {
        if (awgProfiles.Any(item => item.Value is null || !IsValidAwgProfileId(item.Key)))
            return false;

        var awgProfilesBytes = awgProfiles.Sum(item => System.Text.Encoding.UTF8.GetByteCount(item.Value));
        return System.Text.Encoding.UTF8.GetByteCount(profile) is > 0 and <= MaximumProfileBytes &&
               routeTags.Count is >= 1 and <= WindowsPipeProtocol.MaximumProbeRouteCount &&
               routeTags.Distinct(StringComparer.Ordinal).Count() == routeTags.Count &&
               routeTags.All(IsValidProbeRouteTag) &&
               awgProfiles.Count <= WindowsPipeProtocol.MaximumAwgProfiles && (method is "HEAD" or "GET") &&
               awgProfilesBytes <= MaximumAwgProfilesTotalBytes &&
               awgProfiles.All(item => System.Text.Encoding.UTF8.GetByteCount(item.Value) <= MaximumAwgProfileBytes);
    }

    private static bool IsValidAwgProfileId(string routeId)
    {
        var prefix = routeId.StartsWith("awg15:", StringComparison.Ordinal) ? "awg15:" :
            routeId.StartsWith("awg31:", StringComparison.Ordinal) ? "awg31:" : null;
        if (routeId is "awg15" or "awg31")
            return true;
        if (prefix is null)
            return false;

        var id = routeId[prefix.Length..];
        return id.Length is >= 1 and <= 172 && id.All(character =>
            char.IsAsciiLetterOrDigit(character) || character is '-' or '_');
    }

    private static bool IsValidProbeRouteTag(string? routeTag) =>
        routeTag is { Length: > 0 and <= 256 } && routeTag.All(character =>
            char.IsAsciiLetterOrDigit(character) || character is ':' or '.' or '_' or '-');

    public ServiceSnapshot CancelProbe()
    {
        try
        {
            Volatile.Read(ref _probeCancellation)?.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }
        return new ServiceSnapshot("probe_cancelling", "Останавливаем проверку маршрутов.");
    }

    public void Stop() => StopAsync().GetAwaiter().GetResult();

    public async Task<ServiceSnapshot> StopAsync()
    {
        CancelLocalOperation();
        CancelProbe();
        try { await (_verification?.CancelAsync() ?? Task.CompletedTask).ConfigureAwait(false); }
        catch (ObjectDisposedException) { }
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            StopCore();
            SetSnapshot(new ServiceSnapshot("disconnected", "VPN выключен"));
            return Snapshot;
        }
        catch (LocalProcessStopException) { return Snapshot; }
        finally
        {
            _gate.Release();
        }
    }

    private async Task VerifyTunnelAsync(Process process, string routeTag,
        IReadOnlyList<string> tunAddresses, string tunInterfaceName, EngineRuntimeDiagnostic runtimeDiagnostic,
        CancellationToken cancellationToken, IReadOnlyDictionary<string, IPAddress[]> canaryAddresses)
    {
        var failureStage = "TUN";
        try
        {
            var tunnelInterface = await WaitForTunInterfaceAsync(process, tunAddresses, tunInterfaceName,
                cancellationToken).ConfigureAwait(false);

            await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                if (ReferenceEquals(_engine, process) && !process.HasExited)
                {
                    SetSnapshot(new ServiceSnapshot("checking", "Проверяем маршрут через VPN…", routeTag));
                    // Start active-route polling immediately so auto-select exits resolve without waiting for canary retries.
                    _healthMonitor?.Stop();
                    _healthMonitor?.Dispose();
                    _healthMonitor = new TunnelHealthMonitorLifetime();
                    if (_activeRouteTelemetry is { } initialTelemetry)
                        _ = MonitorActiveRouteAsync(process, initialTelemetry, _healthMonitor.Token);
                }
            }
            finally
            {
                _gate.Release();
            }

            var passed = false;
            Exception? lastError = null;
            long canaryLatency = 0;
            TimeSpan[] attemptTimeouts =
                [TimeSpan.FromMilliseconds(1800), TimeSpan.FromSeconds(3), TimeSpan.FromSeconds(5)];
            TimeSpan[] retryDelays = [TimeSpan.FromMilliseconds(50), TimeSpan.FromMilliseconds(100)];
            for (var attempt = 0; attempt < attemptTimeouts.Length; attempt++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                try
                {
                    if (process.HasExited)
                        throw new InvalidOperationException("VPN engine exited before traffic verification.");

                    failureStage = "HTTPS";
                    canaryLatency = await VerifyHttpsThroughTunAsync(tunnelInterface,
                        attemptTimeouts[attempt],
                        cancellationToken, canaryAddresses).ConfigureAwait(false);
                    passed = true;
                    break;
                }
                catch (Exception error) when (!(error is OperationCanceledException && cancellationToken.IsCancellationRequested) && attempt < attemptTimeouts.Length - 1)
                {
                    lastError = error;
                    await Task.Delay(retryDelays[attempt], cancellationToken).ConfigureAwait(false);
                }
            }

            if (!passed)
                throw new HttpRequestException("Tunnel verification failed.", lastError);

            await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                if (ReferenceEquals(_engine, process) && !process.HasExited)
                {
                    var checkedAt = DateTimeOffset.UtcNow;
                    var transition = WindowsTunnelHealth.ApplyCanaryResult(true, _consecutiveHealthFailures,
                        tunnelRouteProven: true);
                    _consecutiveHealthFailures = transition.ConsecutiveFailures;
                    SetSnapshot(new ServiceSnapshot(transition.State, "VPN подключён; HTTPS проверен через TUN.",
                        routeTag, checkedAt, HealthCheckedAt: checkedAt,
                        ActiveRouteTag: Snapshot.ActiveRouteTag,
                        TunnelLatencyMilliseconds: canaryLatency));
                }
                if (ReferenceEquals(_engine, process) && !process.HasExited)
                {
                    _healthMonitor ??= new TunnelHealthMonitorLifetime();
                    _ = MonitorTunnelHealthAsync(process, routeTag, tunAddresses, tunInterfaceName, canaryAddresses,
                        _healthMonitor.Token);
                }
            }
            finally
            {
                _gate.Release();
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception error)
        {
            await _gate.WaitAsync(CancellationToken.None).ConfigureAwait(false);
            try
            {
                if (ReferenceEquals(_engine, process))
                {
                    if (process.HasExited)
                    {
                        await runtimeDiagnostic.WaitForDrainAsync().ConfigureAwait(false);
                        if (await TryRetryTunStartupCollisionAsync(process, routeTag, tunAddresses,
                                runtimeDiagnostic, cancellationToken, canaryAddresses).ConfigureAwait(false))
                            return;
                        var detail = FormatEngineExit(process.ExitCode, runtimeDiagnostic);
                        StopCore();
                        SetError(detail);
                        return;
                    }
                    var detailError = SummarizeTunnelFailure(failureStage, error);
                    StopCore();
                    SetError(detailError);
                }
            }
            finally
            {
                _gate.Release();
            }
        }
    }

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

    internal static async Task<IReadOnlyList<ServiceProbeResult>> MeasureRoutesAsync(
        IReadOnlyList<ProbeRouteEndpoint> endpoints, string method, string token,
        CancellationToken cancellationToken, Action<ServiceProbeResult> publish,
        Func<ProbeRouteEndpoint, string, CancellationToken, Action<int, long?>, Task<long?>> measureLatency,
        Func<ProbeRouteEndpoint, string, CancellationToken, Action<long, long, long?>,
            Task<DownloadMeasurement>> measureDownload,
        Func<ProbeRouteEndpoint, string?>? latencyFailure = null)
    {
        var canMeasureSpeed = CanMeasureSpeedToken(token);
        var latencyResults = new System.Collections.Concurrent.ConcurrentDictionary<string, ServiceProbeResult>(
            StringComparer.Ordinal);
        using var latencyConcurrency = new SemaphoreSlim(Math.Max(1, endpoints.Count), Math.Max(1, endpoints.Count));

        async Task MeasureLatencyForEndpointAsync(ProbeRouteEndpoint endpoint)
        {
            long? latency;
            var acquired = false;
            try
            {
                await latencyConcurrency.WaitAsync(cancellationToken).ConfigureAwait(false);
                acquired = true;
                latency = await measureLatency(endpoint, method, cancellationToken,
                (attempt, value) => publish(new ServiceProbeResult(endpoint.RouteTag, value, null, null,
                    attempt == 1 ? "latency" : "retry", attempt))).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                var cancelled = new ServiceProbeResult(endpoint.RouteTag, null, null, null, "cancelled");
                latencyResults[endpoint.RouteTag] = cancelled;
                publish(cancelled);
                return;
            }
            finally
            {
                if (acquired)
                    latencyConcurrency.Release();
            }

            var error = latency is null ? latencyFailure?.Invoke(endpoint) ?? "Маршрут не ответил на HTTPS-проверку." :
                canMeasureSpeed ? null : "Скорость недоступна для этой сессии.";
            var result = new ServiceProbeResult(endpoint.RouteTag, latency, null, error,
                latency is null || error is not null ? "error" : "waiting_speed");
            latencyResults[endpoint.RouteTag] = result;
            publish(result);
        }

        // Measure all route latencies in parallel first, then measure download speed
        // sequentially from top to bottom so concurrent downloads do not split bandwidth.
        await Task.WhenAll(endpoints.Select(MeasureLatencyForEndpointAsync)).ConfigureAwait(false);

        foreach (var endpoint in endpoints)
        {
            if (cancellationToken.IsCancellationRequested)
                break;

            var result = latencyResults[endpoint.RouteTag];
            if (result.LatencyMilliseconds is null || !canMeasureSpeed)
                continue;

            long received = 0;
            long totalBytes = 0;
            long? liveSpeed = null;
            string? error = null;
            long? speed = null;
            var cancelled = false;
            for (var attempt = 1; attempt <= 2; attempt++)
            {
                received = 0;
                totalBytes = 0;
                liveSpeed = null;
                publish(result with { BytesPerSecond = liveSpeed, Error = null,
                    Stage = attempt == 1 ? "waiting_speed" : "retry", Attempt = attempt });
                try
                {
                    var download = await measureDownload(endpoint, token, cancellationToken,
                        (currentReceived, currentTotal, currentSpeed) =>
                        {
                            received = currentReceived;
                            totalBytes = currentTotal;
                            liveSpeed = currentSpeed;
                            publish(result with { BytesPerSecond = liveSpeed, Error = null, Stage = "download",
                                Attempt = attempt, BytesReceived = received, TotalBytes = totalBytes });
                        }).ConfigureAwait(false);
                    speed = download.BytesPerSecond;
                    error = download.Error;
                    if (speed is not null || !download.Retryable)
                        break;
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    cancelled = true;
                    break;
                }
                catch (OperationCanceledException)
                {
                    error = "Сервер скорости не ответил вовремя.";
                }
                catch (HttpRequestException)
                {
                    error = "HTTPS-запрос скорости не прошёл через маршрут.";
                }
                catch (IOException)
                {
                    error = "Соединение с сервером скорости прервалось.";
                }
            }

            result = result with
            {
                BytesPerSecond = cancelled || error is not null ? null : speed,
                Error = cancelled ? null : error,
                Stage = cancelled ? "cancelled" : error is null ? "complete" : "error",
                Attempt = null,
                BytesReceived = received == 0 ? null : received,
                TotalBytes = totalBytes == 0 ? null : totalBytes,
            };
            latencyResults[endpoint.RouteTag] = result;
            publish(result);
            if (cancelled)
                break;
        }

        if (cancellationToken.IsCancellationRequested)
        {
            foreach (var endpoint in endpoints)
            {
                var result = latencyResults[endpoint.RouteTag];
                if (result.Stage is "complete" or "error" or "cancelled")
                    continue;
                result = result with { Error = null, Stage = "cancelled" };
                latencyResults[endpoint.RouteTag] = result;
                publish(result);
            }
        }

        return endpoints.Select(endpoint => latencyResults[endpoint.RouteTag]).ToArray();
    }

    internal readonly record struct DownloadMeasurement(long? BytesPerSecond, string? Error, bool Retryable);

    private static async Task WarmSpeedConnectionAsync(HttpClient client, CancellationToken cancellationToken)
    {
        using var warmTimeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        warmTimeout.CancelAfter(TimeSpan.FromMilliseconds(2200));
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, "https://speed.cloudflare.com/cdn-cgi/trace");
            request.Headers.CacheControl = new CacheControlHeaderValue { NoStore = true };
            using var response = await client.SendAsync(request,
                HttpCompletionOption.ResponseHeadersRead, warmTimeout.Token).ConfigureAwait(false);
            if (response.Content is not null)
                await response.Content.CopyToAsync(Stream.Null, warmTimeout.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            // Best-effort connection warm-up; MeasureDownloadWithClientAsync establishes its own socket if needed.
        }
    }

    private static HttpRequestMessage CreateSpeedDownloadRequest(string url, string? token)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, url);
        if (!string.IsNullOrEmpty(token))
            request.Headers.TryAddWithoutValidation("X-TG-App-Token", token);
        request.Headers.AcceptEncoding.ParseAdd("identity");
        request.Headers.CacheControl = new CacheControlHeaderValue { NoStore = true };
        return request;
    }

    private static DownloadMeasurement? ValidateSpeedResponse(HttpResponseMessage response, bool isFallback)
    {
        if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
            return new DownloadMeasurement(null,
                isFallback ? "Сессия для замера скорости недействительна. Обновите вход." : "Сервер скорости временно недоступен.",
                !isFallback);
        if (response.StatusCode == HttpStatusCode.TooManyRequests)
            return new DownloadMeasurement(null, "Лимит частых замеров. Попробуйте через минуту.", true);
        if (response.StatusCode != HttpStatusCode.OK)
            return new DownloadMeasurement(null, "Сервер скорости временно недоступен.", true);
        return null;
    }

    private static long ComputeSteadySpeed(long totalReceived, double totalElapsedMs, long warmupEndedAt, long warmupBytes)
    {
        if (warmupEndedAt != 0)
        {
            var steadyElapsed = Stopwatch.GetElapsedTime(warmupEndedAt).TotalMilliseconds;
            var steadyBytes = totalReceived - warmupBytes;
            if (steadyElapsed >= DownloadMinSteadyMilliseconds && steadyBytes >= DownloadMinSteadyBytes)
                return (long)(steadyBytes * 1000d / steadyElapsed);
        }
        return (long)(totalReceived * 1000d / totalElapsedMs);
    }

    internal static async Task<DownloadMeasurement> MeasureDownloadWithClientAsync(HttpClient client, string token,
        CancellationToken cancellationToken, Action<long, long, long?> reportProgress,
        TimeSpan headerTimeout, TimeSpan sampleDuration, int streamCount = 1)
    {
        var primary = await TryMeasureEndpointAsync(client, PrimarySpeedDownloadUrl, null, false,
            cancellationToken, reportProgress, headerTimeout, sampleDuration, streamCount).ConfigureAwait(false);
        if (primary.BytesPerSecond is not null || !primary.Retryable || string.IsNullOrEmpty(token) ||
            cancellationToken.IsCancellationRequested)
            return primary;

        return await TryMeasureEndpointAsync(client, FallbackSpeedDownloadUrl, token, true,
            cancellationToken, reportProgress, headerTimeout, sampleDuration, streamCount).ConfigureAwait(false);
    }

    private static async Task<DownloadMeasurement> TryMeasureEndpointAsync(HttpClient client, string url,
        string? endpointToken, bool isFallback, CancellationToken cancellationToken,
        Action<long, long, long?> reportProgress, TimeSpan headerTimeout, TimeSpan sampleDuration, int streamCount)
    {
        // Keep the header-wait budget separate from sampleDuration so slow TTFB/TLS handshakes
        // cannot cut off or abort an actively streaming speed measurement window.
        HttpResponseMessage response;
        try
        {
            using var headerCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            headerCancellation.CancelAfter(headerTimeout);
            using var request = CreateSpeedDownloadRequest(url, endpointToken);
            response = await client.SendAsync(request,
                HttpCompletionOption.ResponseHeadersRead, headerCancellation.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception error) when (error is HttpRequestException or IOException or OperationCanceledException)
        {
            if (isFallback)
                throw;
            return new DownloadMeasurement(null, "Сервер скорости временно недоступен.", true);
        }

        using (response)
        {
            if (ValidateSpeedResponse(response, isFallback) is { } statusFailure)
                return statusFailure;

            Stream body;
            try
            {
                using var streamHeaderCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                streamHeaderCancellation.CancelAfter(headerTimeout);
                body = await response.Content.ReadAsStreamAsync(streamHeaderCancellation.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception error) when (error is HttpRequestException or IOException or OperationCanceledException)
            {
                if (isFallback)
                    throw;
                return new DownloadMeasurement(null, "Сервер скорости временно недоступен.", true);
            }

            await using (body)
            {
                if (streamCount <= 1)
                    return await ReadDownloadSampleAsync(body, response.Content.Headers.ContentLength,
                        cancellationToken, reportProgress, sampleDuration).ConfigureAwait(false);

                return await ReadMultiStreamDownloadSampleAsync(client, url, endpointToken,
                    response.Content.Headers.ContentLength, body, cancellationToken,
                    reportProgress, headerTimeout, sampleDuration, streamCount).ConfigureAwait(false);
            }
        }
    }

    private static async Task<DownloadMeasurement> ReadMultiStreamDownloadSampleAsync(
        HttpClient client, string url, string? endpointToken, long? primaryContentLength, Stream primaryBody,
        CancellationToken cancellationToken, Action<long, long, long?> reportProgress,
        TimeSpan headerTimeout, TimeSpan sampleDuration, int streamCount)
    {
        const long maximumSampleBytesPerStream = 32L * 1024 * 1024;
        const long minimumReliableBytes = 256L * 1024;
        var expectedBytes = primaryContentLength is > 0
            ? Math.Min(primaryContentLength.Value, maximumSampleBytesPerStream) * streamCount
            : maximumSampleBytesPerStream * streamCount;

        using var sampleTimeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        sampleTimeout.CancelAfter(sampleDuration);
        var sampleStarted = Stopwatch.GetTimestamp();
        long totalReceived = 0;
        long warmupEndedAt = 0;
        long warmupBytes = 0;
        long lastProgress = 0;
        int timedOutFlag = 0;

        void RecordBytes(int count)
        {
            var received = Interlocked.Add(ref totalReceived, count);
            var elapsedMs = Stopwatch.GetElapsedTime(sampleStarted).TotalMilliseconds;
            if (Volatile.Read(ref warmupEndedAt) == 0 && elapsedMs >= DownloadWarmupMilliseconds)
            {
                if (Interlocked.CompareExchange(ref warmupEndedAt, Stopwatch.GetTimestamp(), 0) == 0)
                    Volatile.Write(ref warmupBytes, received);
            }
            var prevProgress = Volatile.Read(ref lastProgress);
            if (prevProgress == 0 || Stopwatch.GetElapsedTime(prevProgress).TotalMilliseconds >= 200)
            {
                if (Interlocked.CompareExchange(ref lastProgress, Stopwatch.GetTimestamp(), prevProgress) == prevProgress)
                {
                    long? currentRate = elapsedMs >= 200
                        ? ComputeSteadySpeed(received, elapsedMs, Volatile.Read(ref warmupEndedAt), Volatile.Read(ref warmupBytes))
                        : null;
                    reportProgress(received, expectedBytes, currentRate);
                }
            }
        }

        async Task ReadStreamAsync(Stream stream)
        {
            var buffer = ArrayPool<byte>.Shared.Rent(128 * 1024);
            long streamReceived = 0;
            try
            {
                while (streamReceived < maximumSampleBytesPerStream)
                {
                    int count;
                    try
                    {
                        count = await stream.ReadAsync(buffer.AsMemory(), sampleTimeout.Token).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                    {
                        Interlocked.Exchange(ref timedOutFlag, 1);
                        break;
                    }
                    if (count <= 0)
                        break;
                    streamReceived += count;
                    RecordBytes(count);
                }
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(buffer);
            }
        }

        async Task RunSecondaryStreamAsync()
        {
            try
            {
                using var headerCts = CancellationTokenSource.CreateLinkedTokenSource(sampleTimeout.Token);
                headerCts.CancelAfter(headerTimeout);
                using var req = CreateSpeedDownloadRequest(url, endpointToken);
                using var resp = await client.SendAsync(req,
                    HttpCompletionOption.ResponseHeadersRead, headerCts.Token).ConfigureAwait(false);
                if (resp.StatusCode != HttpStatusCode.OK)
                    return;
                await using var stream = await resp.Content.ReadAsStreamAsync(headerCts.Token).ConfigureAwait(false);
                await ReadStreamAsync(stream).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception error) when (error is HttpRequestException or IOException or OperationCanceledException)
            {
                // Best-effort secondary stream; primary stream still completes the measurement.
            }
        }

        var tasks = new Task[streamCount];
        tasks[0] = ReadStreamAsync(primaryBody);
        for (var i = 1; i < streamCount; i++)
            tasks[i] = RunSecondaryStreamAsync();

        await Task.WhenAll(tasks).ConfigureAwait(false);

        var received = Volatile.Read(ref totalReceived);
        var timedOut = Volatile.Read(ref timedOutFlag) != 0;
        if (received == 0)
            return new DownloadMeasurement(null,
                timedOut ? "Сервер скорости не передал данные за пять секунд." : "Сервер скорости вернул пустой ответ.", true);

        var elapsed = Stopwatch.GetElapsedTime(sampleStarted).TotalMilliseconds;
        if (elapsed < 100 || (!timedOut && received < minimumReliableBytes))
            return new DownloadMeasurement(null, "Недостаточно данных для точного замера скорости.", true);

        var speed = ComputeSteadySpeed(received, elapsed, Volatile.Read(ref warmupEndedAt), Volatile.Read(ref warmupBytes));
        return new DownloadMeasurement(speed, null, false);
    }

    internal static async Task<DownloadMeasurement> ReadDownloadSampleAsync(Stream body, long? contentLength,
        CancellationToken cancellationToken, Action<long, long, long?> reportProgress, TimeSpan sampleDuration)
    {
        const long maximumSampleBytes = 32L * 1024 * 1024;
        const long minimumReliableBytes = 256L * 1024;
        var expectedBytes = contentLength is > 0 ? Math.Min(contentLength.Value, maximumSampleBytes) : maximumSampleBytes;
        using var sampleTimeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        sampleTimeout.CancelAfter(sampleDuration);
        var buffer = ArrayPool<byte>.Shared.Rent(128 * 1024);
        long received = 0;
        long lastProgress = 0;
        long warmupEndedAt = 0;
        long warmupBytes = 0;
        var sampleStarted = Stopwatch.GetTimestamp();
        var timedOut = false;
        try
        {
            while (received < maximumSampleBytes)
            {
                int count;
                try
                {
                    count = await body.ReadAsync(buffer.AsMemory(), sampleTimeout.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested && received > 0)
                {
                    timedOut = true;
                    break;
                }
                catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                {
                    return new DownloadMeasurement(null, "Сервер скорости не передал данные за пять секунд.", true);
                }
                if (count <= 0)
                    break;
                received += count;
                var elapsedMs = Stopwatch.GetElapsedTime(sampleStarted).TotalMilliseconds;
                if (warmupEndedAt == 0 && elapsedMs >= DownloadWarmupMilliseconds)
                {
                    warmupEndedAt = Stopwatch.GetTimestamp();
                    warmupBytes = received;
                }
                if (lastProgress == 0 || Stopwatch.GetElapsedTime(lastProgress).TotalMilliseconds >= 200)
                {
                    reportProgress(received, expectedBytes,
                        elapsedMs >= 200 ? ComputeSteadySpeed(received, elapsedMs, warmupEndedAt, warmupBytes) : null);
                    lastProgress = Stopwatch.GetTimestamp();
                }
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }

        if (received == 0)
            return new DownloadMeasurement(null, "Сервер скорости вернул пустой ответ.", true);

        if (!timedOut && contentLength is > 0 && received < expectedBytes && received < minimumReliableBytes)
            return new DownloadMeasurement(null, "Сервер скорости вернул неполный объём данных.", true);

        var elapsed = Stopwatch.GetElapsedTime(sampleStarted).TotalMilliseconds;
        if (elapsed < 100 || (!timedOut && received < minimumReliableBytes))
            return new DownloadMeasurement(null, "Недостаточно данных для точного замера скорости.", true);

        return new DownloadMeasurement(ComputeSteadySpeed(received, elapsed, warmupEndedAt, warmupBytes), null, false);
    }

    private void PublishProbeProgress(ServiceProbeResult result)
    {
        if (string.IsNullOrEmpty(result.RouteTag) || result.RouteTag.Length > 256)
            return;
        var safe = result with
        {
            Stage = result.Stage is "latency" or "retry" or "waiting_speed" or "download" or "complete" or "error" or "cancelled"
                ? result.Stage : null,
            Attempt = result.Attempt is { } attempt ? Math.Clamp(attempt, 1, 3) : null,
            BytesReceived = result.BytesReceived is { } received ? Math.Clamp(received, 0, 32L * 1024 * 1024) : null,
            TotalBytes = result.TotalBytes is { } total ? Math.Clamp(total, 0, 32L * 1024 * 1024) : null,
            Error = result.Error is null ? null : result.Error.Length <= 120 ? result.Error : result.Error[..120],
        };
        lock (_probeProgressLock)
        {
            if (!_probeProgress.ContainsKey(safe.RouteTag))
                return;
            if (_probeProgress.Count <= WindowsPipeProtocol.MaximumProbeRouteCount)
                _probeProgress[safe.RouteTag] = safe;
        }
    }

    private static ServiceSnapshot ProbeError(string detail) =>
        new("probe_error", detail, ProbeResults: []);

    private static Process StartEngine(string enginePath, string command, string profilePath,
        out Task<string> standardError, bool captureStandardError = false,
        EngineRuntimeDiagnostic? runtimeDiagnostic = null)
    {
        var start = new ProcessStartInfo
        {
            FileName = enginePath,
            WorkingDirectory = AppContext.BaseDirectory,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        start.ArgumentList.Add(command);
        start.ArgumentList.Add("-c");
        start.ArgumentList.Add(profilePath);

        var process = Process.Start(start) ?? throw new InvalidOperationException("Engine did not start.");
        if (captureStandardError)
        {
            process.OutputDataReceived += static (_, _) => { };
            process.BeginOutputReadLine();
            standardError = ReadBoundedStandardErrorAsync(process.StandardError);
        }
        else
        {
            standardError = Task.FromResult(string.Empty);
            if (runtimeDiagnostic is not null)
                runtimeDiagnostic.Attach(process.StandardOutput, process.StandardError);
            else
            {
                process.OutputDataReceived += static (_, _) => { };
                process.ErrorDataReceived += static (_, _) => { };
                process.BeginOutputReadLine();
                process.BeginErrorReadLine();
            }
        }
        return process;
    }

    private static async Task<string> ReadBoundedStandardErrorAsync(StreamReader reader)
    {
        const int maximumCharacters = 16_384;
        var output = new System.Text.StringBuilder(maximumCharacters);
        var buffer = new char[2_048];
        while (output.Length < maximumCharacters)
        {
            var count = await reader.ReadAsync(buffer.AsMemory(0,
                Math.Min(buffer.Length, maximumCharacters - output.Length))).ConfigureAwait(false);
            if (count == 0)
                break;
            output.Append(buffer, 0, count);
        }

        if (output.Length == maximumCharacters)
        {
            while (await reader.ReadAsync(buffer.AsMemory()).ConfigureAwait(false) > 0)
            {
                // Drain additional output without retaining it or blocking the engine process.
            }
        }
        return output.ToString();
    }

    private static string SummarizeEngineDiagnostic(string standardError)
    {
        var lines = standardError.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
            .Select(line => line.Trim())
            .Where(line => line.Length > 0)
            .ToArray();
        var diagnostic = lines.LastOrDefault(line =>
            System.Text.RegularExpressions.Regex.IsMatch(line,
                @"(?i)\b(fatal|error|failed|invalid|unsupported|unknown|missing|decode|parse)\b"))
            ?? lines.LastOrDefault();
        if (string.IsNullOrWhiteSpace(diagnostic))
            return "Причина ядра не получена.";

        diagnostic = System.Text.RegularExpressions.Regex.Replace(diagnostic,
            @"\x1B(?:\[[0-?]*[ -/]*[@-~]|\][^\x07]*(?:\x07|\x1B\\))", string.Empty);
        diagnostic = System.Text.RegularExpressions.Regex.Replace(diagnostic,
            @"[\x00-\x08\x0B\x0C\x0E-\x1F\x7F]", string.Empty);
        var configLocation = System.Text.RegularExpressions.Regex.Match(diagnostic,
            @"(?i)\bdecode config at .+?\.json:\s*");
        if (configLocation.Success)
        {
            diagnostic = "decode config: " + diagnostic[(configLocation.Index + configLocation.Length)..].Trim();
        }
        else
        {
            diagnostic = System.Text.RegularExpressions.Regex.Replace(diagnostic,
                @"(?i)^\s*(?:FATAL|ERROR)\[\d+\]\s*", string.Empty);
        }

        diagnostic = System.Text.RegularExpressions.Regex.Replace(diagnostic,
            @"(?i)\b(?:https?|socks5?|vless|trojan|hysteria2?|anytls)://[^\s<>]+", "[URL скрыт]");
        diagnostic = System.Text.RegularExpressions.Regex.Replace(diagnostic,
            @"(?i)(?<prefix>[""']?(?:password|passwd|username|user|token|secret|private[_-]?key|public[_-]?key|preshared[_-]?key|uuid|short[_-]?id|client[_-]?id|psk|alter[_-]?id|authorization)[""']?\s*[:=]\s*[""']?)[^,""'\s;}]+",
            "${prefix}[скрыто]");
        diagnostic = System.Text.RegularExpressions.Regex.Replace(diagnostic,
            @"(?i)(?<prefix>[""']?(?:server|host|endpoint|peer|address)[""']?\s*[:=]\s*[""']?)[^,""'\s;}]+",
            "${prefix}[адрес скрыт]");
        diagnostic = System.Text.RegularExpressions.Regex.Replace(diagnostic,
            @"\b(?:(?:25[0-5]|2[0-4]\d|1\d\d|[1-9]?\d)\.){3}(?:25[0-5]|2[0-4]\d|1\d\d|[1-9]?\d)(?::\d{1,5})?\b",
            "[IP скрыт]");
        diagnostic = System.Text.RegularExpressions.Regex.Replace(diagnostic,
            @"(?i)(?<![0-9a-f])(?:[0-9a-f]{0,4}:){2,7}[0-9a-f]{0,4}(?:%[0-9a-z_-]+)?(?![0-9a-f])",
            "[IPv6 скрыт]");
        diagnostic = System.Text.RegularExpressions.Regex.Replace(diagnostic,
            @"(?i)(?:[a-z]:\\|\\\\)[^\s:]+", "[путь скрыт]");
        diagnostic = System.Text.RegularExpressions.Regex.Replace(diagnostic,
            @"\b[0-9a-f]{32,}\b", "[идентификатор скрыт]");
        diagnostic = System.Text.RegularExpressions.Regex.Replace(diagnostic,
            @"(?i)\b[0-9a-f]{8}(?:-[0-9a-f]{4}){3}-[0-9a-f]{12}\b", "[идентификатор скрыт]");
        diagnostic = System.Text.RegularExpressions.Regex.Replace(diagnostic,
            @"(?i)\b(?:[a-z0-9](?:[a-z0-9-]*[a-z0-9])?\.)+[a-z]{2,63}\b", "[домен скрыт]");
        diagnostic = System.Text.RegularExpressions.Regex.Replace(diagnostic,
            @"\b[A-Za-z0-9_+/=-]{64,}\b", "[секрет скрыт]");
        diagnostic = System.Text.RegularExpressions.Regex.Replace(diagnostic, @"\s{2,}", " ").Trim();
        // Nested transport errors usually end with the actionable DNS/TLS/WS cause.
        // Keep enough sanitized context to distinguish those failures in the UI.
        const int maximumLength = 256;
        if (diagnostic.Length > maximumLength)
            diagnostic = diagnostic[..maximumLength] + "…";
        return diagnostic;
    }

    private static string FormatProbeStartupFailure(int exitCode, string standardError) =>
        $"Ядро VPN остановилось до начала диагностики (код {exitCode}): {SummarizeEngineDiagnostic(standardError)}";

    internal static string FormatEngineExit(int exitCode, EngineRuntimeDiagnostic diagnostic)
    {
        if (IsTunDeviceNotFunctioning(diagnostic.ExitReason))
            return "Не удалось подготовить VPN-адаптер Windows после повторной попытки. Закройте другие VPN-приложения и повторите подключение. Если ошибка сохраняется, перезагрузите Windows.";
        var detail = diagnostic.ExitReason is { } reason
            ? $"Ядро: {reason}"
            : "Причина завершения ядра не получена.";
        return $"{detail} Код завершения: 0x{unchecked((uint)exitCode):X8}.";
    }

    internal sealed class EngineRuntimeDiagnostic
    {
        private string? _latestError;
        private string? _latestLine;
        private Task _drain = Task.CompletedTask;

        public string? LatestError => Volatile.Read(ref _latestError);
        public string? ExitReason => LatestError ?? Volatile.Read(ref _latestLine);

        public void Attach(TextReader standardOutput, TextReader standardError) =>
            _drain = Task.WhenAll(DrainAsync(standardOutput), DrainAsync(standardError));

        public async Task WaitForDrainAsync()
        {
            try { await _drain.WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false); }
            catch (Exception error) when (error is TimeoutException or IOException or ObjectDisposedException) { }
        }

        private async Task DrainAsync(TextReader reader)
        {
            // ReadLineAsync can allocate an unbounded line. Keep bounded chunks,
            // drain both pipes continuously, and retain sanitized summaries only.
            var buffer = new char[1_024];
            var line = new System.Text.StringBuilder(4_096);
            int count;
            while ((count = await reader.ReadAsync(buffer.AsMemory()).ConfigureAwait(false)) > 0)
            {
                for (var index = 0; index < count; index++)
                {
                    var character = buffer[index];
                    if (character is '\r' or '\n')
                    {
                        if (line.Length != 0)
                        {
                            Record(line.ToString());
                            line.Clear();
                        }
                    }
                    else if (line.Length < 4_096)
                        line.Append(character);
                }
            }
            if (line.Length != 0)
                Record(line.ToString());
        }

        public void Record(string line)
        {
            if (string.IsNullOrWhiteSpace(line))
                return;
            Console.WriteLine($"[engine] {line}");
            var summary = SummarizeEngineDiagnostic(line);
            Volatile.Write(ref _latestLine, summary);
            if (System.Text.RegularExpressions.Regex.IsMatch(line,
                    @"(?i)\b(fatal|error|failed|invalid|unsupported|unknown|missing|decode|parse|panic)\b"))
            {
                // Engine shutdown can emit a final DNS "exchange failed: context canceled"
                // after the actionable startup failure. Keep cancellation as a fallback only.
                if (IsCancellationCleanup(line))
                    Interlocked.CompareExchange(ref _latestError, summary, null);
                else
                    Volatile.Write(ref _latestError, summary);
            }
        }

        private static bool IsCancellationCleanup(string line) =>
            System.Text.RegularExpressions.Regex.IsMatch(line,
                @"(?i)\b(?:context|operation|request)\s+(?:was\s+)?cancel(?:ed|led)\b");
    }

    private static string GetEnginePath()
    {
        var exeName = OperatingSystem.IsWindows() ? "DeyttVpnEngine.exe" : "DeyttVpnEngine";
        var localPath = Path.Combine(AppContext.BaseDirectory, exeName);
        if (File.Exists(localPath)) return localPath;

        if (OperatingSystem.IsLinux())
        {
            var systemPath = Path.Combine("/usr/lib/deytt-connect", exeName);
            if (File.Exists(systemPath)) return systemPath;
            var binPath = Path.Combine("/usr/bin", exeName);
            if (File.Exists(binPath)) return binPath;
        }

        return localPath;
    }

    private static string WritePrivateProfile(string content)
    {
        string directoryPath;
        if (OperatingSystem.IsWindows())
        {
            directoryPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
                "DEYTT", "Connect", "runtime");
            var directory = new DirectoryInfo(directoryPath);
            var security = new DirectorySecurity();
            security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
            security.AddAccessRule(new FileSystemAccessRule(
                new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null),
                FileSystemRights.FullControl, InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
                PropagationFlags.None, AccessControlType.Allow));
            security.AddAccessRule(new FileSystemAccessRule(
                new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null),
                FileSystemRights.FullControl, InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
                PropagationFlags.None, AccessControlType.Allow));

            directory.Create(security);
            if ((File.GetAttributes(directoryPath) & FileAttributes.ReparsePoint) != 0)
                throw new IOException("Runtime folder cannot be a reparse point.");
            directory.SetAccessControl(security);

            var path = Path.Combine(directoryPath, $"{Guid.NewGuid():N}.json");
            using (var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            using (var writer = new StreamWriter(stream, new System.Text.UTF8Encoding(false)))
                writer.Write(content);

            var fileSecurity = new FileSecurity();
            fileSecurity.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
            fileSecurity.AddAccessRule(new FileSystemAccessRule(
                new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null),
                FileSystemRights.FullControl, AccessControlType.Allow));
            fileSecurity.AddAccessRule(new FileSystemAccessRule(
                new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null),
                FileSystemRights.FullControl, AccessControlType.Allow));
            new FileInfo(path).SetAccessControl(fileSecurity);
            return path;
        }
        else
        {
            directoryPath = Path.Combine("/run/deytt-connect", "runtime");
            Directory.CreateDirectory(directoryPath, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            var path = Path.Combine(directoryPath, $"{Guid.NewGuid():N}.json");
            using var stream = new FileStream(path, new FileStreamOptions
            {
                Mode = FileMode.CreateNew,
                Access = FileAccess.Write,
                UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite,
            });
            using var writer = new StreamWriter(stream);
            writer.Write(content);
            return path;
        }
    }

    private Process StartOwnedEngine(string enginePath, string profilePath, EngineRuntimeDiagnostic diagnostic)
    {
        var process = StartEngine(enginePath, "run", profilePath, out _, runtimeDiagnostic: diagnostic);
        try
        {
            _engineLifetime = EngineProcessLifetime.Attach(process);
            _engine = process;
            return process;
        }
        catch
        {
            TryKill(process);
            process.Dispose();
            throw;
        }
    }

    private static async Task WatchProbeEngineAsync(Process process, CancellationTokenSource measurement,
        CancellationToken cancellationToken)
    {
        try
        {
            await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
            measurement.Cancel();
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
    }

    private void StopCore()
    {
        if (!StopLocalProcess())
        {
            SetLocalStopFailure();
            throw new LocalProcessStopException();
        }
        _healthMonitor?.Stop();
        _healthMonitor?.Dispose();
        _healthMonitor = null;
        _activeRouteTelemetry?.Dispose();
        _activeRouteTelemetry = null;
        _connectedProbe = null;
        SetSnapshot(Snapshot with
        {
            ActiveRouteTag = null,
            TunnelLatencyMilliseconds = null,
            TunnelLatencyError = null,
        });
        _verification?.Cancel();
        _verification?.Dispose();
        _verification = null;

        StopOwnedEngineProcess();
        StopOwnedXrayProcess();

        if (_profilePath is { } path)
        {
            try { File.Delete(path); }
            catch { }
            _profilePath = null;
        }
        if (_xrayProfilePath is { } xrayPath)
        {
            try { File.Delete(xrayPath); }
            catch { }
            _xrayProfilePath = null;
        }
        _routeTag = null;
        _tunAddresses = null;
        _canaryAddresses = null;
        _tunStartupCollisionRetries = 0;
    }

    private static int AllocateLoopbackPort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    internal readonly record struct XrayDialerCandidate(
        string Name,
        bool HasGateway,
        bool HasIpv4Gateway,
        IReadOnlyList<IPAddress> DnsAddresses);

    private static (string InterfaceName, string DnsEndpoint) FindXrayDialer(string? preferredInterface)
    {
        var candidates = NetworkInterface.GetAllNetworkInterfaces()
            .Where(item => item.OperationalStatus == OperationalStatus.Up &&
                           item.NetworkInterfaceType != NetworkInterfaceType.Loopback &&
                           !IsOwnedTunInterface(item.Name))
            .Select(item =>
            {
                var ip = item.GetIPProperties();
                var gateways = ip.GatewayAddresses.Select(g => g.Address).Where(a => !IsAnyAddress(a)).ToArray();
                return new XrayDialerCandidate(
                    item.Name,
                    gateways.Length > 0,
                    gateways.Any(a => a.AddressFamily == AddressFamily.InterNetwork),
                    ip.DnsAddresses.ToArray());
            })
            .ToArray();
        return SelectXrayDialer(candidates, preferredInterface, OperatingSystem.IsLinux());
    }

    internal static (string InterfaceName, string DnsEndpoint) SelectXrayDialer(
        IReadOnlyList<XrayDialerCandidate> candidates, string? preferredInterface, bool isLinux)
    {
        if (preferredInterface is not null)
        {
            var preferred = candidates.FirstOrDefault(item =>
                string.Equals(item.Name, preferredInterface, StringComparison.OrdinalIgnoreCase));
            if (preferred == default)
                throw new InvalidOperationException("Не найдена сеть для LTE Xray.");
            if (isLinux)
                return (preferred.Name, string.Empty);
            var dns = SelectXrayDnsEndpoint(preferred.DnsAddresses)
                ?? throw new InvalidOperationException("У сети LTE Xray не найден DNS-сервер.");
            return (preferred.Name, dns);
        }

        var withGateway = candidates.Where(item => item.HasGateway).ToArray();
        if (withGateway.Length == 0)
            throw new InvalidOperationException("Не найдена сеть для LTE Xray.");
        if (isLinux)
            return (withGateway[0].Name, string.Empty);

        var resolved = withGateway
            .Select(item => (Candidate: item, Dns: SelectXrayDnsEndpoint(item.DnsAddresses)))
            .Where(pair => pair.Dns is not null)
            .OrderByDescending(pair => pair.Candidate.HasIpv4Gateway)
            .ThenByDescending(pair => pair.Candidate.DnsAddresses.Any(IsUsableIpv4Dns))
            .FirstOrDefault();
        if (resolved.Dns is null)
            throw new InvalidOperationException("У сети LTE Xray не найден DNS-сервер.");
        return (resolved.Candidate.Name, resolved.Dns);
    }

    internal static string? SelectXrayDnsEndpoint(IEnumerable<IPAddress> addresses)
    {
        var usable = addresses.Where(IsUsableDns).ToArray();
        var selected = usable.FirstOrDefault(address => address.AddressFamily == AddressFamily.InterNetwork)
            ?? usable.FirstOrDefault();
        if (selected is null)
            return null;
        if (selected.AddressFamily == AddressFamily.InterNetworkV6)
        {
            var normalized = selected.ScopeId != 0 ? new IPAddress(selected.GetAddressBytes()) : selected;
            return $"[{normalized}]:53";
        }
        return $"{selected}:53";
    }

    private static bool IsUsableIpv4Dns(IPAddress address) =>
        address.AddressFamily == AddressFamily.InterNetwork && IsUsableDns(address);

    private static bool IsUsableDns(IPAddress address) =>
        !IsAnyAddress(address) &&
        !IPAddress.IsLoopback(address) &&
        !address.IsIPv6LinkLocal &&
        !address.IsIPv6SiteLocal;

    private static bool IsAnyAddress(IPAddress address) =>
        address.Equals(IPAddress.Any) || address.Equals(IPAddress.IPv6Any);

    private async Task<Process> StartProfileXrayAsync(string config, IReadOnlyList<int> ports,
        CancellationToken cancellationToken)
    {
        var dialer = FindXrayDialer(null);
        if (OperatingSystem.IsLinux())
        {
            var profile = JsonNode.Parse(config)!.AsObject();
            // The upstream addresses were resolved before TUN starts. Keep their sockets on the uplink.
            foreach (var outbound in profile["outbounds"]!.AsArray())
                outbound!["streamSettings"]!["sockopt"] = new JsonObject { ["interface"] = dialer.InterfaceName };
            config = profile.ToJsonString();
        }
        _xrayProfilePath = WritePrivateProfile(config);
        var diagnostic = new EngineRuntimeDiagnostic();
        var process = StartOwnedXray(_xrayProfilePath, dialer.InterfaceName, dialer.DnsEndpoint, diagnostic);
        await Task.WhenAll(ports.Select(port => WaitForXraySocksAsync(process, port, diagnostic, cancellationToken)))
            .ConfigureAwait(false);
        return process;
    }

    private Process StartOwnedXray(string profilePath, string interfaceName, string dnsEndpoint,
        EngineRuntimeDiagnostic diagnostic)
    {
        var xrayPath = Path.Combine(AppContext.BaseDirectory, OperatingSystem.IsWindows() ? "xray.exe" : "xray");
        if (!File.Exists(xrayPath))
            throw new FileNotFoundException("Не найден компонент CDN Xray. Переустановите Connect.", xrayPath);
        var process = StartXrayProcess(xrayPath, profilePath, interfaceName, dnsEndpoint, diagnostic);
        try
        {
            _xrayLifetime = EngineProcessLifetime.Attach(process);
            _xray = process;
            return process;
        }
        catch
        {
            TryKill(process);
            process.Dispose();
            throw;
        }
    }

    private static Process StartXrayProcess(string xrayPath, string profilePath, string interfaceName,
        string dnsEndpoint, EngineRuntimeDiagnostic diagnostic)
    {
        var start = new ProcessStartInfo
        {
            FileName = xrayPath,
            WorkingDirectory = AppContext.BaseDirectory,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        start.ArgumentList.Add("run");
        if (OperatingSystem.IsWindows())
        {
            start.ArgumentList.Add("-dns");
            start.ArgumentList.Add(dnsEndpoint);
            start.ArgumentList.Add("-interface");
            start.ArgumentList.Add(interfaceName);
        }
        start.ArgumentList.Add("-config");
        start.ArgumentList.Add(profilePath);
        var process = Process.Start(start) ?? throw new InvalidOperationException("Не удалось запустить CDN Xray.");
        diagnostic.Attach(process.StandardOutput, process.StandardError);
        return process;
    }

    private static async Task WaitForXraySocksAsync(Process process, int port, EngineRuntimeDiagnostic diagnostic,
        CancellationToken cancellationToken)
    {
        var deadline = System.Diagnostics.Stopwatch.StartNew();
        var attempt = 0;
        while (deadline.Elapsed < TimeSpan.FromSeconds(15))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (process.HasExited)
            {
                await diagnostic.WaitForDrainAsync().ConfigureAwait(false);
                var reason = diagnostic.ExitReason;
                throw new InvalidOperationException(string.IsNullOrWhiteSpace(reason)
                    ? $"CDN Xray завершился при запуске (код {process.ExitCode})."
                    : $"CDN Xray завершился при запуске: {reason}");
            }
            using var socket = new TcpClient(AddressFamily.InterNetwork);
            try
            {
                await socket.ConnectAsync(IPAddress.Loopback, port, cancellationToken).ConfigureAwait(false);
                return;
            }
            catch (SocketException)
            {
                await Task.Delay(attempt++ < 25 ? 20 : 50, cancellationToken).ConfigureAwait(false);
            }
        }
        throw new TimeoutException("CDN Xray не открыл локальный SOCKS-порт.");
    }

    private async Task MonitorXrayAsync(Process process)
    {
        try { await process.WaitForExitAsync().ConfigureAwait(false); }
        catch { return; }
        await _gate.WaitAsync(CancellationToken.None).ConfigureAwait(false);
        try
        {
            if (!ReferenceEquals(_xray, process))
                return;
            StopCore();
            SetError("LTE-маршрут отключился. Повторите подключение.");
        }
        finally
        {
            _gate.Release();
        }
    }

    private void StopOwnedXrayProcess()
    {
        var process = _xray;
        _xray = null;
        _xrayLifetime?.Dispose();
        _xrayLifetime = null;
        if (process is null)
            return;
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
                process.WaitForExit(5_000);
            }
        }
        catch
        {
            // Continue clearing service state and private profile data.
        }
        process.Dispose();
    }

    private void StopOwnedEngineProcess()
    {
        var process = _engine;
        _engine = null;
        var lifetime = _engineLifetime;
        _engineLifetime = null;
        if (OperatingSystem.IsLinux() && lifetime is not null)
        {
            try { lifetime.TerminateAndWait(TimeSpan.FromSeconds(5)); }
            catch { /* Continue with forced cleanup below. */ }
        }
        lifetime?.Dispose();
        if (process is null)
            return;
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
                process.WaitForExit(5_000);
            }
        }
        catch
        {
            // Continue clearing service state and private profile data.
        }
        process.Dispose();
    }

    private static void TryKill(Process process)
    {
        try
        {
            if (!process.HasExited)
                process.Kill(entireProcessTree: true);
        }
        catch
        {
            // The caller reports the validation timeout without leaking process output.
        }
    }

    private ServiceSnapshot SetError(string detail)
    {
        var snapshot = new ServiceSnapshot("error", detail);
        SetSnapshot(snapshot);
        return snapshot;
    }

    private void SetSnapshot(ServiceSnapshot snapshot) => Volatile.Write(ref _snapshot, snapshot);
}
