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
    private async Task ProbeRoutesAsync(IReadOnlyCollection<string>? requestedRouteTags = null,
        string? countryCode = null)
    {
        var countryProbeGeneration = _routeCountryProbeGeneration;
        if (_routeProbeInProgress || _vpnActionInProgress || _homeProbeCancellation is not null ||
            !CanRunRouteDiagnostics())
        {
            Services.UiDiagnostics.Log($"probe async: skipped (running={_routeProbeInProgress} action={_vpnActionInProgress} tunnel={_vpnSnapshot.State})");
            if (NeedsRouteProbeDisconnect() && !_routeProbeInProgress && !_vpnActionInProgress)
                PushRouteProbeHint(RouteCountryProbeState.NeedsDisconnect);
            return;
        }
        if (_keysSnapshot?.ProfileJson is not { Length: > 0 } profile || _routes.Count == 0)
            return;
        if (!_vpnServiceAvailable)
        {
            if (countryCode is null)
                ShowTab(MainTab.Settings);
            else
            {
                _routeCountryProbeStates[countryCode] = RouteCountryProbeState.ServiceUnavailable;
                MarkRouteProbeFailure(requestedRouteTags ?? [], RouteCountryProbeStatus(countryCode));
            }
            return;
        }

        _routeProbeInProgress = true;
        _routeProbeCancelRequested = false;
        ClearRouteProbeHint();
        var configuration = RouteMetricConfiguration();
        var operation = _vpnOperationVersion;
        var sequence = _activeRouteProbeSequence = ++_routeMetricSequence;
        bool IsCurrent() => sequence == _activeRouteProbeSequence &&
            configuration == RouteMetricConfiguration() && operation == _vpnOperationVersion &&
            (countryCode is null || countryProbeGeneration == _routeCountryProbeGeneration && _activeTab == MainTab.Routes);
        void CacheCompleted(IReadOnlyList<WindowsRouteProbeResult> samples, IReadOnlyCollection<string> routeTags)
        {
            var now = DateTimeOffset.UtcNow;
            foreach (var sample in samples)
                if (sample.Stage is (null or "complete" or "error") && routeTags.Contains(sample.RouteTag, StringComparer.Ordinal))
                    _routeMetricCache.Store(new(sample.RouteTag, configuration), sample, sequence, now);
        }
        var remainingRouteTags = Array.Empty<string>();
        var continueBatch = false;
        var cancelled = false;
        string[]? activeRouteTags = null;
        var previousRouteResults = new Dictionary<string, WindowsRouteProbeResult>(StringComparer.Ordinal);
        try
        {
            RenderProbeProgressPreservingFocus();
            var activeRouteTag = IsVpnDisplayConnected()
                ? _vpnSnapshot.ActiveRouteTag ?? _vpnSnapshot.RouteTag
                : null;
            var filteredTags = FilterProbeableRouteTags(_routes, requestedRouteTags)
                .Where(tag => tag != activeRouteTag).ToArray();
            var batches = SplitRouteProbeTags(filteredTags);
            if (batches.Length == 0)
                return;
            var routeTags = batches[0];
            remainingRouteTags = batches.Skip(1).SelectMany(batch => batch).ToArray();
            activeRouteTags = routeTags;
            _activeRouteProbeTags = new HashSet<string>(routeTags, StringComparer.Ordinal);
            foreach (var routeTag in routeTags)
            {
                if (_routeProbeResults.TryGetValue(routeTag, out var previous))
                    previousRouteResults[routeTag] = previous;
            }
            ApplyProbeProgress(routeTags.Select(routeTag => new WindowsRouteProbeResult(
                routeTag, null, null, null, "latency", 1)).ToArray(), routeTags);
            var awgProfiles = (_keysSnapshot?.AwgProfiles ?? [])
                .ToDictionary(item => item.RouteId, item => item.Config, StringComparer.Ordinal);
            var speedToken = HasProbeSpeedToken() ? _sessionToken! : string.Empty;
            var probeTask = _tunnelClient.ProbeAsync(profile, routeTags, _probeMethod, speedToken,
                awgProfiles);
            while (!probeTask.IsCompleted)
            {
                await Task.Delay(TimeSpan.FromMilliseconds(400));
                if (probeTask.IsCompleted)
                    break;
                try
                {
                    var progress = await _tunnelClient.GetProbeProgressAsync();
                    if (progress.State == "probe_progress" && progress.ProbeResults is { } current &&
                        IsCurrent() && !_routeProbeCancelRequested)
                    {
                        CacheCompleted(current, routeTags);
                        ApplyProbeProgress(current, routeTags);
                    }
                }
                catch (Exception error) when (IsTunnelTransportError(error))
                {
                    // The long-running probe result remains authoritative if a progress poll is missed.
                }
            }
            var result = await probeTask;
            if (!IsCurrent() || _routeProbeCancelRequested)
            {
                cancelled = true;
                if (sequence == _activeRouteProbeSequence && configuration == RouteMetricConfiguration())
                    RestoreProbeResults(routeTags, previousRouteResults);
                return;
            }
            Services.UiDiagnostics.Log($"probe async: service returned state={result.State} detail={(result.Detail ?? "-")}");
            if (result.State != "probe_cancelled")
                _routeOverviewAttemptedTags.UnionWith(routeTags);
            if (result.State == "probe_complete" && result.ProbeResults is { } probes)
            {
                CacheCompleted(probes, routeTags);
                var updatedResults = requestedRouteTags is null
                    ? new Dictionary<string, WindowsRouteProbeResult>(StringComparer.Ordinal)
                    : new Dictionary<string, WindowsRouteProbeResult>(_routeProbeResults, StringComparer.Ordinal);
                foreach (var probe in probes)
                {
                    if (!routeTags.Contains(probe.RouteTag, StringComparer.Ordinal)) continue;
                    var stored = CachedRouteMetric(probe.RouteTag);
                    updatedResults[probe.RouteTag] = probe with
                    {
                        LatencyMilliseconds = stored?.LatencyMilliseconds ?? PositiveLatency(probe.LatencyMilliseconds),
                        BytesPerSecond = stored?.BytesPerSecond ?? PositiveLatency(probe.BytesPerSecond),
                    };
                }
                foreach (var routeTag in routeTags)
                    if (!updatedResults.ContainsKey(routeTag))
                        updatedResults[routeTag] = new WindowsRouteProbeResult(routeTag, null, null,
                            Copy("Служба не вернула результат. Повторите замер.",
                                "The service returned no result. Retry the measurement."), "error");
                _routeProbeResults = updatedResults;
                _routeGlobe?.UpdateRoutesAndProbes(_routes, _routeProbeResults, _selectedRoute);
                continueBatch = remainingRouteTags.Length > 0;
            }
            else if (result.State == "probe_cancelled")
            {
                cancelled = true;
                RestoreProbeResults(routeTags, previousRouteResults);
            }
            else
            {
                MarkRouteProbeFailure(routeTags, result.Detail);
                if (countryCode is null)
                    ShowInfoDialog(Copy("Не удалось проверить маршруты", "Could not check routes"),
                        result.Detail ?? Copy("Нет ответа от службы VPN.", "No response from the VPN service."));
                else
                    _routeCountryProbeStates[countryCode] = RouteCountryProbeState.Failed;
                continueBatch = remainingRouteTags.Length > 0;
            }
        }
        catch (Exception error) when (IsTunnelTransportError(error))
        {
            if (!IsCurrent())
                return;
            if (activeRouteTags is not null)
            {
                MarkRouteProbeFailure(activeRouteTags,
                    Copy("Служба VPN не ответила. Повторите замер.",
                        "The VPN service did not respond. Retry the measurement."));
                _routeOverviewAttemptedTags.UnionWith(activeRouteTags);
                continueBatch = remainingRouteTags.Length > 0;
            }
            if (countryCode is null)
                ShowInfoDialog(Copy("Не удалось проверить маршруты", "Could not check routes"),
                    Copy("Служба VPN не ответила. Проверьте её установку и повторите попытку.",
                        "The VPN service did not respond. Check its installation and try again."));
            else
                _routeCountryProbeStates[countryCode] = RouteCountryProbeState.Failed;
        }
        finally
        {
            if (sequence == _activeRouteProbeSequence)
            {
                var proceedToNextBatch = continueBatch && !cancelled && IsCurrent() &&
                    !_routeProbeCancelRequested && remainingRouteTags.Length > 0;
                _activeRouteProbeTags.Clear();
                _routeProbeInProgress = false;
                _routeProbeCancelRequested = false;
                if (!proceedToNextBatch && countryCode is not null && _activeRouteProbeCountry == countryCode)
                {
                    _activeRouteProbeCountry = null;
                    if (_routeCountryProbeStates.GetValueOrDefault(countryCode) == RouteCountryProbeState.Running)
                        _routeCountryProbeStates.Remove(countryCode);
                }
                RenderProbeProgressPreservingFocus();
                if (proceedToNextBatch)
                {
                    _ = ProbeRoutesAsync(remainingRouteTags, countryCode);
                }
                else
                {
                    StartNextCountryProbe();
                    if (!cancelled)
                        StartRouteDiagnostics();
                }
                RefreshTrayMenu();
            }
        }
    }

    private async Task CancelRouteProbeAsync(bool renderProgress = true)
    {
        if (!_routeProbeInProgress || _routeProbeCancelRequested)
            return;
        if (_activeRouteProbeCountry is { } countryCode)
            _routeCountryProbeStates[countryCode] = RouteCountryProbeState.Cancelled;
        if (renderProgress)
            _routeOverviewAttemptedTags.UnionWith(_activeRouteProbeTags);
        MarkProbeCancellationRequested(renderProgress);
        try
        {
            await _tunnelClient.CancelProbeAsync();
        }
        catch (Exception error) when (IsTunnelTransportError(error))
        {
        }
    }

    internal void MarkProbeCancellationRequested(bool renderProgress = true)
    {
        if (!_routeProbeInProgress || _routeProbeCancelRequested)
            return;
        _routeProbeCancelRequested = true;
        if (renderProgress)
            RenderProbeProgressPreservingFocus();
    }

    internal bool ApplyProbeProgress(IReadOnlyList<WindowsRouteProbeResult> progress,
        IReadOnlyCollection<string> requestedRouteTags)
    {
        var updated = new Dictionary<string, WindowsRouteProbeResult>(_routeProbeResults, StringComparer.Ordinal);
        var changed = false;
        foreach (var sample in progress)
        {
            var item = sample with { LatencyMilliseconds = PositiveLatency(sample.LatencyMilliseconds) };
            if (!requestedRouteTags.Contains(item.RouteTag, StringComparer.Ordinal))
            {
                Services.UiDiagnostics.Log($"apply probe: dropped {item.RouteTag} (not in requested set)");
                continue;
            }
            updated.TryGetValue(item.RouteTag, out var previous);
            item = item with { LatencyMilliseconds = item.LatencyMilliseconds ?? previous?.LatencyMilliseconds, BytesPerSecond = item.BytesPerSecond ?? previous?.BytesPerSecond };
            if (previous == item)
                continue;
            updated[item.RouteTag] = item;
            changed = true;
            _routeGlobe?.PushRouteProbeProgress(item, updated);
        }

        if (!changed)
            return false;
        _routeProbeResults = updated;
        // The WebView already received each changed row. Reopening the tab here
        // rebuilds the entire catalog and interrupts scrolling during downloads.
        if (OperatingSystem.IsLinux() && !UseNativeDesktopShell && _activeTab == MainTab.Routes &&
            _routeGlobe is not null && _pageViews.ContainsKey(MainTab.Home))
            return true;
        if (_activeTab == MainTab.Routes && _routeOptionRefreshActions.Count > 0)
        {
            foreach (var action in _routeOptionRefreshActions.Values.ToArray())
                action();
        }
        else
        {
            RenderProbeProgressPreservingFocus();
        }
        return true;
    }

    private void RestoreProbeResults(IEnumerable<string> routeTags,
        IReadOnlyDictionary<string, WindowsRouteProbeResult> previousResults)
    {
        var updated = new Dictionary<string, WindowsRouteProbeResult>(_routeProbeResults, StringComparer.Ordinal);
        foreach (var routeTag in routeTags)
        {
            if ((CachedRouteMetric(routeTag) ?? previousResults.GetValueOrDefault(routeTag)) is { } result)
                updated[routeTag] = result;
            else
                updated.Remove(routeTag);
        }
        _routeProbeResults = updated;
    }

    private void MarkRouteProbeFailure(IEnumerable<string> routeTags, string? detail)
    {
        var message = string.IsNullOrWhiteSpace(detail)
            ? Copy("Не удалось проверить маршрут. Повторите замер.",
                "Could not check the route. Retry the measurement.")
            : detail;
        var updated = new Dictionary<string, WindowsRouteProbeResult>(_routeProbeResults,
            StringComparer.Ordinal);
        foreach (var routeTag in routeTags)
        {
            var cached = CachedRouteMetric(routeTag);
            updated[routeTag] = new WindowsRouteProbeResult(routeTag, cached?.LatencyMilliseconds, cached?.BytesPerSecond, message, "error");
        }
        _routeProbeResults = updated;
        _routeGlobe?.UpdateRoutesAndProbes(_routes, _routeProbeResults, _selectedRoute);
    }

    private bool IsHostedInWebViewShell() =>
        !UseNativeDesktopShell &&
        _routeGlobe is { } map &&
        _pageViews.TryGetValue(MainTab.Home, out var homePage) &&
        ReferenceEquals(map.Parent, homePage.View) &&
        homePage.View.Children.Contains(map) &&
        PageHost.Children.Contains(homePage.View) &&
        (_activeTab == MainTab.Home ||
         (OperatingSystem.IsLinux() && _activeTab is MainTab.Routes or MainTab.Profile or MainTab.Settings));

    private void RenderProbeProgressPreservingFocus()
    {
        if (IsHostedInWebViewShell())
        {
            UpdateShellStatus();
            return;
        }
        var focused = FocusManager?.GetFocusedElement() as Control;
        var focusableButtons = PageHost.GetVisualDescendants().OfType<Button>()
            .Where(button => button.Focusable && button.IsEffectivelyVisible).ToArray();
        var focusIndex = focused is Button focusedButton
            ? Array.IndexOf(focusableButtons, focusedButton)
            : -1;
        var focusAutomationId = focused is Button
            ? AutomationProperties.GetAutomationId(focused)
            : null;
        var offset = PageScroll.Offset;
        ShowTab(_activeTab);
        PageScroll.Offset = offset;
        if (focusIndex < 0)
            return;
        var renderedTab = _activeTab;
        var renderedPage = PageHost.Children.OfType<Control>().FirstOrDefault(page => page.IsVisible);

        Dispatcher.UIThread.Post(() =>
        {
            if (_activeTab != renderedTab || renderedPage is null || !renderedPage.IsVisible ||
                !PageHost.Children.Contains(renderedPage))
                return;

            var buttons = PageHost.GetVisualDescendants().OfType<Button>()
                .Where(button => button.Focusable && button.IsEffectivelyVisible).ToArray();
            var stableTargetIndex = string.IsNullOrEmpty(focusAutomationId)
                ? -1
                : Array.FindIndex(buttons, button => AutomationProperties.GetAutomationId(button) == focusAutomationId);
            var targetIndex = stableTargetIndex >= 0 ? stableTargetIndex : focusIndex;
            if (targetIndex < 0 || buttons.Length == 0)
                return;
            targetIndex = Math.Clamp(targetIndex, 0, buttons.Length - 1);
            var focusTarget = buttons[targetIndex];
            if (!focusTarget.IsEffectivelyEnabled)
                focusTarget = buttons.Select((button, index) => (button, index))
                    .Where(item => item.button.IsEffectivelyEnabled)
                    .OrderBy(item => Math.Abs(item.index - targetIndex))
                    .Select(item => item.button)
                    .FirstOrDefault()!;
            focusTarget?.Focus();
        }, DispatcherPriority.Input);
    }

    internal async Task RefreshVpnStatusAsync(Func<Task<WindowsTunnelSnapshot>>? statusReader = null)
    {
        if (_vpnActionInProgress || _vpnCancelInProgress || _vpnStatusRefreshRunning || _quitInProgress || _exitAuthorized)
            return;

        _vpnStatusRefreshRunning = true;
        var statusOperationVersion = _vpnOperationVersion;
        try
        {
            var previousSnapshot = _vpnSnapshot;
            var previousDisplayConnected = IsVpnDisplayConnected();
            var wasAvailable = _vpnServiceAvailable;
            var currentSnapshot = await (statusReader?.Invoke() ?? _tunnelClient.GetStatusAsync());
            if (_vpnActionInProgress || _vpnCancelInProgress || _quitInProgress || _exitAuthorized || statusOperationVersion != _vpnOperationVersion)
                return;
            _vpnSnapshot = currentSnapshot;
            _vpnServiceAvailable = true;
            if (!WindowsTunnelHealth.IsTunnelActive(_vpnSnapshot.State) && !_routeProbeInProgress)
                ClearRouteProbeHint();
            RefreshHomeConnectionMeasurement();
            UpdateMapLocationForVpnState(previousSnapshot.State, _vpnSnapshot.State);
            if (previousSnapshot != _vpnSnapshot || wasAvailable != _vpnServiceAvailable ||
                previousDisplayConnected != IsVpnDisplayConnected())
            {
                if (previousSnapshot.State != _vpnSnapshot.State || previousSnapshot.Detail != _vpnSnapshot.Detail || wasAvailable != _vpnServiceAvailable)
                    Services.UiDiagnostics.Log($"vpn status: state={_vpnSnapshot.State} route={_vpnSnapshot.RouteTag} health={_vpnSnapshot.HealthCheckedAt != null} service=True detail={_vpnSnapshot.Detail}");
                RenderActiveTabPreservingScroll();
            }
            if (_activeTab == MainTab.Routes)
                StartRouteDiagnostics();
        }
        catch (Exception error) when (IsTunnelTransportError(error))
        {
            if (_vpnActionInProgress || _vpnCancelInProgress || _quitInProgress || _exitAuthorized || statusOperationVersion != _vpnOperationVersion)
                return;
            var wasAvailable = _vpnServiceAvailable;
            var previousSnapshot = _vpnSnapshot;
            _vpnServiceAvailable = false;
            _vpnSnapshot = VpnServiceUnavailableSnapshot();
            RefreshHomeConnectionMeasurement();
            if (wasAvailable || previousSnapshot != _vpnSnapshot)
            {
                Services.UiDiagnostics.Log($"vpn status: service=False error={error.GetType().Name}");
                RenderActiveTabPreservingScroll();
            }
        }
        finally
        {
            _vpnStatusRefreshRunning = false;
        }
    }

    private WindowsTunnelSnapshot VpnServiceUnavailableSnapshot() => new("error",
        Copy("служба vpn не отвечает. проверьте её в настройках приложения.",
            "the vpn service is not responding. check it in the app settings."));

}
