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
            var connected = (OperatingSystem.IsWindows() || OperatingSystem.IsLinux()) &&
                Snapshot.State == "connected" &&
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

            var requestedEndpoints = CreateProbeEndpoints(routeTags, awgProfiles);
            var l3apTagSet = routeTags.Where(L3apRouteProfile.IsL3apTag).ToHashSet(StringComparer.Ordinal);
            var singboxRouteTags = routeTags.Where(tag => !l3apTagSet.Contains(tag)).ToArray();
            var l3apRequestedTags = routeTags.Where(l3apTagSet.Contains).ToArray();
            IReadOnlyList<ProbeRouteEndpoint> endpoints = requestedEndpoints
                .Where(endpoint => !l3apTagSet.Contains(endpoint.RouteTag)).ToArray();
            var l3apEndpoints = new List<ProbeRouteEndpoint>();
            var l3apFailed = new List<ServiceProbeResult>();
            lock (_probeProgressLock)
            {
                _probeProgress.Clear();
                foreach (var endpoint in requestedEndpoints)
                    _probeProgress[endpoint.RouteTag] = new ServiceProbeResult(endpoint.RouteTag, null, null, null,
                        "latency", 1);
            }
            if (l3apRequestedTags.Length > 0)
            {
                var l3apProfiles = L3apRouteProfile.ParseAll(profile);
                var sidecarPath = L3apRouteProfile.GetExecutablePath();
                foreach (var l3Tag in l3apRequestedTags)
                {
                    if (!l3apProfiles.TryGetValue(l3Tag, out var l3Profile))
                    {
                        var failed = new ServiceProbeResult(l3Tag, null, null, "Профиль l3ap/2 отсутствует.", "error");
                        l3apFailed.Add(failed);
                        PublishProbeProgress(failed);
                        continue;
                    }
                    try
                    {
                        var sidecar = new L3apSidecarController();
                        diagnostics._probeL3apSidecars.Add(sidecar);
                        await sidecar.StartAsync(sidecarPath, l3Profile, probeToken).ConfigureAwait(false);
                        l3apEndpoints.Add(new ProbeRouteEndpoint(l3Tag, $"l3ap-{Guid.NewGuid():N}", sidecar.Port, sidecar.Username, sidecar.Password, null));
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        var failed = new ServiceProbeResult(l3Tag, null, null, $"Не удалось запустить l3ap/2: {ex.Message}", "error");
                        l3apFailed.Add(failed);
                        PublishProbeProgress(failed);
                    }
                }
            }
            var xrayRoutes = singboxRouteTags.Length > 0
                ? await XrayRouteProfile.PrepareAsync(profile, ResolveDnsAddressesAsync, probeToken)
                    .ConfigureAwait(false)
                : null;
            var probeProfile = singboxRouteTags.Length > 0
                ? TunnelProfileBuilder.BuildProbeProfile(xrayRoutes?.Profile ?? profile, endpoints,
                    connected ? FindXrayDialer(null).InterfaceName : FindActiveHappTunnel(), xrayRoutes?.LocalPorts)
                : null;
            var resolvedProbe = probeProfile is not null
                ? await ResolveProbeAwgHostsAsync(probeProfile, endpoints,
                    ResolveDnsAddressesAsync, probeToken).ConfigureAwait(false)
                : new ProbeAwgResolution("", Array.Empty<ProbeRouteEndpoint>(), Array.Empty<ServiceProbeResult>());
            endpoints = resolvedProbe.Endpoints;
            foreach (var failed in resolvedProbe.FailedResults)
                PublishProbeProgress(failed);
            var combinedEndpoints = endpoints.Concat(l3apEndpoints).ToArray();
            var combinedFailed = resolvedProbe.FailedResults.Concat(l3apFailed).ToArray();
            if (combinedEndpoints.Length == 0)
            {
                var noRoutes = SnapshotProbeProgress();
                return new ServiceSnapshot("probe_complete", "Проверка маршрутов завершена.",
                    ProbeResults: noRoutes.ProbeResults);
            }
            Process? process = null;
            var runtimeDiagnostic = new EngineRuntimeDiagnostic();
            if (endpoints.Count > 0 && probeProfile is not null)
            {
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

                process = diagnostics.StartOwnedEngine(enginePath, diagnostics._profilePath, runtimeDiagnostic);
            }
            using var measurementCancellation = CancellationTokenSource.CreateLinkedTokenSource(probeToken);
            using var monitorCancellation = new CancellationTokenSource();
            var engineMonitor = process is not null
                ? WatchProbeEngineAsync(process, measurementCancellation, monitorCancellation.Token)
                : Task.CompletedTask;
            IReadOnlyList<ServiceProbeResult> results;
            try
            {
                if (process is not null)
                {
                    await ProbeListenerReadiness.WaitAsync(endpoints.Select(endpoint => endpoint.Port).ToArray(),
                        () => process.HasExited, measurementCancellation.Token).ConfigureAwait(false);
                }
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
                    results = await MeasureRoutesAsync(combinedEndpoints, method, token, measurementCancellation.Token,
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
            catch (OperationCanceledException) when (!probeToken.IsCancellationRequested && process is { HasExited: true })
            {
                await runtimeDiagnostic.WaitForDrainAsync().ConfigureAwait(false);
                return ProbeError(FormatProbeStartupFailure(process.ExitCode, runtimeDiagnostic.ExitReason ?? ""));
            }
            catch (InvalidOperationException) when (process is { HasExited: true })
            {
                await runtimeDiagnostic.WaitForDrainAsync().ConfigureAwait(false);
                return ProbeError(FormatProbeStartupFailure(process.ExitCode, runtimeDiagnostic.ExitReason ?? ""));
            }
            finally
            {
                monitorCancellation.Cancel();
                await engineMonitor.ConfigureAwait(false);
            }
            if (process is { HasExited: true } && !probeToken.IsCancellationRequested)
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
                results.Concat(combinedFailed).ToArray());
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
            if (diagnostics._profilePath is not null || diagnostics._probeL3apSidecars.Count > 0)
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

}
