using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Microsoft.Win32;
using DeyttConnect.Windows.Controls;
using DeyttConnect.Windows.Services;
using DeyttConnect.Protocol;
using DeyttConnect.Windows.UI;
namespace DeyttConnect.Windows.Views;

public partial class MainWindow : Window
{
    private async Task CancelVpnConnectionAsync()
    {
        if (_quitInProgress || _exitAuthorized || _vpnCancelInProgress || _vpnSnapshot.State is not ("starting" or "checking"))
            return;

        _vpnCancelRequested = true;
        _vpnCancelInProgress = true;
        var operationVersion = ++_vpnOperationVersion;
        var pendingConnect = _vpnConnectTask;
        _vpnSnapshot = new WindowsTunnelSnapshot("stopping",
            Copy("Останавливаем подключение…", "Stopping the connection…"));
        RenderActiveTabPreservingScroll();
        try
        {
            // The service serializes connect and disconnect. Wait for a pending connect
            // before stopping so an earlier disconnect cannot be overtaken by connect.
            if (pendingConnect is not null)
            {
                try
                {
                    await pendingConnect;
                }
                catch (Exception)
                {
                    // A failed connect still needs a final disconnect.
                }
            }
            var stopped = await _tunnelClient.DisconnectAsync();
            if (operationVersion != _vpnOperationVersion || _quitInProgress || _exitAuthorized) return;
            _vpnSnapshot = stopped;
            _vpnServiceAvailable = true;
            UpdateMapLocationAfterVpnAction(wasConnected: false);
        }
        catch (Exception error) when (IsTunnelTransportError(error))
        {
            if (operationVersion != _vpnOperationVersion || _quitInProgress || _exitAuthorized) return;
            _vpnSnapshot = VpnServiceUnavailableSnapshot();
            _vpnServiceAvailable = false;
        }
        finally
        {
            if (operationVersion == _vpnOperationVersion)
            {
                _vpnCancelInProgress = false;
                _vpnActionInProgress = false;
                _vpnConnectTask = null;
                RenderActiveTabPreservingScroll();
            }
        }
    }

    private async Task MonitorVpnConnectionAsync(long operationVersion)
    {
        for (var attempt = 0; attempt < 200; attempt++)
        {
            if (operationVersion != _vpnOperationVersion || _vpnSnapshot.State is not ("starting" or "checking"))
                return;
            await RefreshVpnStatusAsync();
            if (operationVersion != _vpnOperationVersion || _vpnSnapshot.State is not ("starting" or "checking"))
                return;
            await Task.Delay(TimeSpan.FromMilliseconds(attempt < 30 ? 60 : 200));
        }
    }

    private bool HasProbeSpeedToken() =>
        _sessionToken is { Length: >= 32 and <= 256 } token &&
        token.All(character => character is >= '\x21' and <= '\x7e');

    private string? RouteCountryProbeStatus(string countryCode)
    {
        if (!_routeCountryProbeStates.TryGetValue(countryCode, out var state))
            return null;

        return state switch
        {
            RouteCountryProbeState.Queued => Copy("Диагностика в очереди…", "Route checks queued…"),
            RouteCountryProbeState.Running => HasProbeSpeedToken()
                ? Copy("HTTPS-отклик проверяется · скорость в очереди", "Checking HTTPS response · speed queued")
                : Copy("Проверяем HTTPS-отклик · скорость после входа в Telegram",
                    "Checking HTTPS response · sign in to measure speed"),
            RouteCountryProbeState.Cancelled => Copy("Замеры остановлены · можно повторить",
                "Measurements stopped · retry when ready"),
            RouteCountryProbeState.NeedsDisconnect => Copy("Отключите VPN для проверки маршрутов",
                "Disconnect the VPN to check routes"),
            RouteCountryProbeState.ServiceUnavailable => Copy("Служба VPN недоступна · проверьте настройки",
                "VPN service unavailable · check settings"),
            RouteCountryProbeState.Failed => Copy("Не удалось проверить · можно повторить замеры",
                "Check failed · retry the measurements"),
            _ => null,
        };
    }

    private void QueueRouteCountryProbe(string countryCode, string[] routeTags)
    {
        Services.UiDiagnostics.Log($"queue probe: {countryCode} tags={routeTags.Length}");
        if (routeTags.Length == 0)
            return;

        if (_activeRouteProbeCountry == countryCode)
        {
            if (!_routeProbeCancelRequested)
            {
                Services.UiDiagnostics.Log($"queue probe: {countryCode} skipped (already active)");
                return;
            }
        }
        else if (_pendingRouteProbeNodes.ContainsKey(countryCode))
        {
            Services.UiDiagnostics.Log($"queue probe: {countryCode} skipped (already queued)");
            return;
        }

        if (_keysSnapshot?.ProfileJson is not { Length: > 0 } || _routes.Count == 0)
        {
            Services.UiDiagnostics.Log($"queue probe: {countryCode} blocked (no profile/routes)");
            _routeCountryProbeStates[countryCode] = RouteCountryProbeState.Failed;
            MarkRouteProbeFailure(routeTags, RouteCountryProbeStatus(countryCode));
            RenderActiveTabPreservingScroll();
            return;
        }
        if (!_vpnServiceAvailable)
        {
            Services.UiDiagnostics.Log($"queue probe: {countryCode} blocked (service unavailable)");
            _routeCountryProbeStates[countryCode] = RouteCountryProbeState.ServiceUnavailable;
            MarkRouteProbeFailure(routeTags, RouteCountryProbeStatus(countryCode));
            PushRouteProbeHint(RouteCountryProbeState.ServiceUnavailable);
            RenderActiveTabPreservingScroll();
            return;
        }
        if (_vpnActionInProgress)
            return;
        if (!CanRunRouteDiagnostics())
        {
            Services.UiDiagnostics.Log($"queue probe: {countryCode} blocked (tunnel={_vpnSnapshot.State})");
            if (NeedsRouteProbeDisconnect())
            {
                _routeCountryProbeStates[countryCode] = RouteCountryProbeState.NeedsDisconnect;
                PushRouteProbeHint(RouteCountryProbeState.NeedsDisconnect);
                RenderActiveTabPreservingScroll();
            }
            return;
        }

        if (_activeRouteProbeCountry == RouteOverviewProbe &&
            routeTags.All(tag => _activeRouteProbeTags.Contains(tag) ||
                _routeProbeResults.GetValueOrDefault(tag)?.Stage == "complete"))
            return;

        var availableTags = _routes.Select(route => route.Tag).ToHashSet(StringComparer.Ordinal);
        var request = new RouteCountryProbeRequest(countryCode,
            routeTags.Where(availableTags.Contains).Distinct(StringComparer.Ordinal).ToArray());
        if (request.RouteTags.Length == 0)
            return;

        var node = _pendingRouteProbeQueue.AddLast(request);
        _pendingRouteProbeNodes[countryCode] = node;
        Services.UiDiagnostics.Log($"queue probe: {countryCode} queued (queue={_pendingRouteProbeQueue.Count})");
        _routeCountryProbeStates[countryCode] = RouteCountryProbeState.Queued;
        RenderActiveTabPreservingScroll();
        StartNextCountryProbe();
    }

    /// <summary>Surfaces the truthful reason why route measurements are not running.</summary>
    private void PushRouteProbeHint(RouteCountryProbeState state)
    {
        var text = state switch
        {
            RouteCountryProbeState.NeedsDisconnect => Copy(
                "подключён vpn — отключи его, чтобы замерить маршруты",
                "vpn is connected — disconnect it to measure routes"),
            RouteCountryProbeState.ServiceUnavailable => Copy(
                "служба vpn недоступна — установи её в настройках",
                "vpn service is unavailable — install it in settings"),
            _ => null,
        };
        _routeGlobe?.PushProbeHint(text);
    }

    private void ClearRouteProbeHint() => _routeGlobe?.PushProbeHint(null);

    private void CollapseRouteCountryProbe(string countryCode)
    {
        var wasQueued = false;
        if (_pendingRouteProbeNodes.Remove(countryCode, out var node))
        {
            _pendingRouteProbeQueue.Remove(node);
            wasQueued = true;
        }

        if (_activeRouteProbeCountry == countryCode && _routeProbeInProgress)
        {
            _routeCountryProbeGeneration++;
            _routeCountryProbeStates[countryCode] = RouteCountryProbeState.Cancelled;
            if (!_routeProbeCancelRequested)
                _ = CancelRouteProbeAsync();
        }
        else if (wasQueued)
        {
            _routeCountryProbeStates[countryCode] = RouteCountryProbeState.Cancelled;
        }
        else
        {
            _routeCountryProbeStates.Remove(countryCode);
        }
    }

    private void SuspendRouteCountryProbes()
    {
        _initialNetherlandsRouteProbeStarted = false;
        _routeCountryProbeGeneration++;
        _pendingRouteProbeQueue.Clear();
        _pendingRouteProbeNodes.Clear();
        _routeCountryProbeStates.Clear();
        if (_routeProbeInProgress && !_routeProbeCancelRequested)
            _ = CancelRouteProbeAsync(renderProgress: false);
    }

    private void StartRouteOverviewProbe()
    {
        if (_qaFixture || _activeTab != MainTab.Routes || _routeProbeInProgress || _vpnActionInProgress ||
            _activeRouteProbeCountry is not null || _homeProbeCancellation is not null ||
            _pendingRouteProbeQueue.Count > 0 || _keysSnapshot?.ProfileJson is not { Length: > 0 })
            return;

        if (!_vpnServiceAvailable || !CanRunRouteDiagnostics())
        {
            if (!_vpnServiceAvailable)
                PushRouteProbeHint(RouteCountryProbeState.ServiceUnavailable);
            else if (NeedsRouteProbeDisconnect())
                PushRouteProbeHint(RouteCountryProbeState.NeedsDisconnect);
            return;
        }

        var configuration = RouteMetricConfiguration();
        if (_routeOverviewAttemptedConfiguration != configuration)
        {
            _routeOverviewAttemptedTags.Clear();
            _routeOverviewAttemptedConfiguration = configuration;
        }
        var now = DateTimeOffset.UtcNow;
        var requireSpeed = HasProbeSpeedToken();
        var activeRouteTag = IsVpnDisplayConnected()
            ? _vpnSnapshot.ActiveRouteTag ?? _vpnSnapshot.RouteTag
            : null;
        var tags = FilterProbeableRouteTags(_routes)
            .Where(tag => tag != activeRouteTag && !_routeOverviewAttemptedTags.Contains(tag))
            .Where(tag =>
            {
                var fresh = _routeMetricCache.Read(new(tag, configuration), now, freshOnly: true);
                return fresh?.LatencyMilliseconds is not > 0 ||
                       requireSpeed && fresh?.BytesPerSecond is not > 0;
            }).ToArray();
        if (tags.Length == 0)
        {
            StartNextCountryProbe();
            return;
        }

        _activeRouteProbeCountry = RouteOverviewProbe;
        _ = ProbeRoutesAsync(tags, RouteOverviewProbe);
    }

    private void StartNextCountryProbe()
    {
        if (_activeTab != MainTab.Routes || _routeProbeInProgress || _vpnActionInProgress ||
            _homeProbeCancellation is not null ||
            _activeRouteProbeCountry is not null ||
            _pendingRouteProbeQueue.Count == 0)
        {
            Services.UiDiagnostics.Log($"start probe: idle (tab={_activeTab} running={_routeProbeInProgress} action={_vpnActionInProgress} active={_activeRouteProbeCountry ?? "-"} queue={_pendingRouteProbeQueue.Count})");
            return;
        }

        if (!_vpnServiceAvailable || NeedsRouteProbeDisconnect())
        {
            var blockedState = !_vpnServiceAvailable
                ? RouteCountryProbeState.ServiceUnavailable
                : RouteCountryProbeState.NeedsDisconnect;
            var blockedRequests = _pendingRouteProbeQueue.ToArray();
            foreach (var request in blockedRequests)
                _routeCountryProbeStates[request.CountryCode] = blockedState;
            PushRouteProbeHint(blockedState);
            _pendingRouteProbeQueue.Clear();
            _pendingRouteProbeNodes.Clear();
            if (blockedState != RouteCountryProbeState.NeedsDisconnect)
            {
                MarkRouteProbeFailure(blockedRequests.SelectMany(request => request.RouteTags),
                    RouteCountryProbeStatus(blockedRequests[0].CountryCode));
            }
            RenderActiveTabPreservingScroll();
            return;
        }
        if (!CanRunRouteDiagnostics())
            return;

        while (_pendingRouteProbeQueue.First is { } node)
        {
            _pendingRouteProbeQueue.RemoveFirst();
            _pendingRouteProbeNodes.Remove(node.Value.CountryCode);
            if (!_expandedRouteCountries.Contains(node.Value.CountryCode))
            {
                _routeCountryProbeStates[node.Value.CountryCode] = RouteCountryProbeState.Cancelled;
                continue;
            }

            _activeRouteProbeCountry = node.Value.CountryCode;
            _routeCountryProbeStates[node.Value.CountryCode] = RouteCountryProbeState.Running;
            Services.UiDiagnostics.Log($"start probe: {node.Value.CountryCode} tags={node.Value.RouteTags.Length}");
            _ = ProbeRoutesAsync(node.Value.RouteTags, node.Value.CountryCode);
            return;
        }
    }

    internal static string[] FilterProbeableRouteTags(IReadOnlyList<WindowsRoute> routes,
        IReadOnlyCollection<string>? requestedRouteTags = null)
    {
        var probeableTags = routes
            .Where(route => route.Id != "auto" &&
                            route.Id != DeyttConnect.Protocol.LocalBypass.RouteId &&
                            route.Tag != DeyttConnect.Protocol.CdnLteProfile.RouteTag &&
                            route.CountryCode is not ("AUTO" or "EU" or "RU-DE" or "LOCAL"))
            .Select(route => route.Tag)
            .ToHashSet(StringComparer.Ordinal);
        return requestedRouteTags is { Count: > 0 }
            ? requestedRouteTags.Where(probeableTags.Contains).Distinct(StringComparer.Ordinal).ToArray()
            : probeableTags.ToArray();
    }

    internal static string[][] SplitRouteProbeTags(IReadOnlyCollection<string> routeTags) =>
        routeTags.Chunk(WindowsPipeProtocol.MaximumProbeRouteCount).ToArray();

}
