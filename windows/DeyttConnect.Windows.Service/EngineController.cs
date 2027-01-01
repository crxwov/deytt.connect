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
    private L3apSidecarController? _l3apSidecar;
    private readonly List<L3apSidecarController> _probeL3apSidecars = [];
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
            L3apProfile? l3apProfile = null;
            int? l3apSocksPort = null;
            string? l3apUser = null;
            string? l3apPass = null;
            string? l3apServerIp = null;
            if (L3apRouteProfile.IsL3apTag(routeTag))
            {
                var l3apRoutes = L3apRouteProfile.ParseAll(profile);
                if (!l3apRoutes.TryGetValue(routeTag, out l3apProfile))
                    throw new InvalidDataException("Профиль l3ap/2 отсутствует в подписке.");
                if (TrySplitHostPort(l3apProfile.ServerAddr, out var l3apHost, out var l3apPort))
                {
                    var sni = string.IsNullOrWhiteSpace(l3apProfile.ServerName) ? l3apHost : l3apProfile.ServerName;
                    IPAddress? resolvedIp = null;
                    if (IPAddress.TryParse(l3apHost, out var literalIp))
                    {
                        resolvedIp = literalIp;
                    }
                    else
                    {
                        var addrs = await _resolveConnectionAddress(l3apHost, cancellationToken).ConfigureAwait(false);
                        resolvedIp = addrs.FirstOrDefault(a => a.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork)
                                     ?? addrs.FirstOrDefault();
                    }
                    if (resolvedIp is not null)
                    {
                        l3apServerIp = resolvedIp.ToString();
                        var formattedHost = resolvedIp.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6
                            ? $"[{l3apServerIp}]"
                            : l3apServerIp;
                        l3apProfile = l3apProfile with
                        {
                            ServerAddr = $"{formattedHost}:{l3apPort}",
                            ServerName = sni,
                        };
                    }
                }
                var sidecarPath = L3apRouteProfile.GetExecutablePath();
                var sidecar = new L3apSidecarController();
                sidecar.UnexpectedExit += exitCode => HandleL3apSidecarExited(sidecar, exitCode);
                _l3apSidecar = sidecar;
                await sidecar.StartAsync(sidecarPath, l3apProfile, cancellationToken).ConfigureAwait(false);
                l3apSocksPort = sidecar.Port;
                l3apUser = sidecar.Username;
                l3apPass = sidecar.Password;
            }
            var xrayRoutes = lteSocksPort is null && awgConfig is null && l3apProfile is null
                ? await XrayRouteProfile.PrepareAsync(profile, _resolveConnectionAddress, cancellationToken, routeTag)
                    .ConfigureAwait(false)
                : null;
            // A full TUN must bootstrap on the physical network; binding it to Happ creates a routing loop.
            var runtimeProfile = TunnelProfileBuilder.Build(xrayRoutes?.Profile ?? profile, routeTag, awgConfig,
                null, customBypassDomains, customBypassProcesses, splitTunnelMode,
                cdnLteSocksPort: lteSocksPort, localPorts: xrayRoutes?.LocalPorts,
                geoDirectory: Path.Combine(AppContext.BaseDirectory, "geo"),
                l3apSocksPort: l3apSocksPort, l3apUsername: l3apUser, l3apPassword: l3apPass,
                l3apServerIp: l3apServerIp);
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

    private void HandleL3apSidecarExited(L3apSidecarController sidecar, int exitCode)
    {
        if (!ReferenceEquals(Volatile.Read(ref _l3apSidecar), sidecar))
            return;
        Console.WriteLine($"[l3ap] sidecar exited unexpectedly code={exitCode}");
        try { _healthRecheck.Release(); }
        catch (SemaphoreFullException) { }
    }

    private static bool TrySplitHostPort(string addr, out string host, out string port)
    {
        host = "";
        port = "";
        if (string.IsNullOrWhiteSpace(addr))
            return false;
        if (addr.StartsWith('['))
        {
            var end = addr.IndexOf("]:", StringComparison.Ordinal);
            if (end <= 1 || end + 2 >= addr.Length)
                return false;
            host = addr[1..end];
            port = addr[(end + 2)..];
            return true;
        }
        var colon = addr.LastIndexOf(':');
        if (colon <= 0 || colon != addr.IndexOf(':') || colon + 1 >= addr.Length)
            return false;
        host = addr[..colon];
        port = addr[(colon + 1)..];
        return true;
    }

}
