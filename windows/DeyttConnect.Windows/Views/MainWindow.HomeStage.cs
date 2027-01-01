using Avalonia;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using DeyttConnect.Windows.Controls;
using DeyttConnect.Protocol;
using DeyttConnect.Windows.Services;
using DeyttConnect.Windows.UI;

namespace DeyttConnect.Windows.Views;

public partial class MainWindow
{
    private Control? _homeMapPanel;
    private CancellationTokenSource? _homeProbeCancellation;
    private readonly WindowsRouteMetricCache _routeMetricCache = new();
    private HomeProbeContext? _homeProbeContext;
    private (string? RouteTag, DateTimeOffset? ConnectedAt, long Operation)? _homeConnection;
    private string? _homeConnectionConfiguration;
    private bool _homeLatencyInFlight;
    private bool _homeSpeedInFlight;
    private DateTimeOffset _homeLatencyAttempt;
    private DateTimeOffset _homeSpeedAttempt;
    private string? _homeLatencyError;
    private string? _homeSpeedError;
    private long? _homeLatency;
    private long? _homeSpeed;
    private long _routeMetricSequence;
    private TelegramKeysSnapshot? _metricSubscription;
    private string? _metricSession;
    private string? _metricConfiguration;

    private readonly record struct HomeProbeContext(WindowsRouteMetricKey Key, string? ConnectionTag,
        DateTimeOffset? ConnectedAt, long Operation);

    private bool _initialNetherlandsRouteProbeStarted;

    internal static long? PositiveLatency(long? latency) => latency is > 0 ? latency : null;

    internal static string? InitialProbeCountry(IReadOnlyList<WindowsRoute> routes) =>
        routes.Any(route => route.CountryCode == "DE") ? "DE" :
        routes.Any(route => route.CountryCode == "NL") ? "NL" :
        routes.FirstOrDefault(route => route.CountryCode != "AUTO")?.CountryCode;
    private TelegramAwgTraffic? _awgTraffic;
    private string _awgTrafficState = "absent";
    private TelegramAwgTraffic? _proxyTraffic;
    private string _proxyTrafficState = "absent";

    private string RouteMetricConfiguration()
    {
        if (_metricConfiguration is not null && ReferenceEquals(_metricSubscription, _keysSnapshot) && _metricSession == _sessionToken)
            return _metricConfiguration;
        _metricSubscription = _keysSnapshot;
        _metricSession = _sessionToken;
        var awg = (_metricSubscription?.AwgProfiles ?? []).OrderBy(profile => profile.RouteId, StringComparer.Ordinal)
            .Select(profile => profile.RouteId + "\0" + profile.Config);
        _metricConfiguration = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
            string.Join("\0", [_metricSession ?? "", _metricSubscription?.ProfileJson ?? "", .. awg]))));
        return _metricConfiguration;
    }

    private HomeProbeContext? CurrentHomeProbeContext()
    {
        if (!IsVpnTunnelActive(_vpnSnapshot.State) || _vpnSnapshot.ConnectedAt is null ||
            _vpnSnapshot.RouteTag == LocalBypass.RouteId)
            return null;
        var tag = _vpnSnapshot.ActiveRouteTag ?? _vpnSnapshot.RouteTag;
        var connection = (_vpnSnapshot.RouteTag, _vpnSnapshot.ConnectedAt, _vpnOperationVersion);
        return tag is null || !_routes.Any(route => route.Tag == tag)
            ? null
            : new HomeProbeContext(new(tag, _homeConnection == connection ? _homeConnectionConfiguration! : RouteMetricConfiguration()), _vpnSnapshot.RouteTag,
                _vpnSnapshot.ConnectedAt, _vpnOperationVersion);
    }

    private WindowsRouteProbeResult? CachedRouteMetric(string? routeTag) => routeTag is null
        ? null
        : _routeMetricCache.Read(new(routeTag, RouteMetricConfiguration()), DateTimeOffset.UtcNow)
            ?? (_qaFixture ? _routeProbeResults.GetValueOrDefault(routeTag) : null);

    private void ResetHomeProbe()
    {
        var pending = _homeProbeCancellation;
        _homeProbeCancellation = null;
        pending?.Cancel();
        _homeProbeContext = null;
        _homeLatencyInFlight = false;
        _homeSpeedInFlight = false;
        _homeLatencyAttempt = default;
        _homeSpeedAttempt = default;
        _homeLatencyError = null;
        _homeSpeedError = null;
        _homeLatency = null;
        _homeSpeed = null;
    }

    private void RefreshHomeConnectionMeasurement(bool forceRefresh = false)
    {
        if (_qaFixture || _quitInProgress || _exitAuthorized) return;
        var current = CurrentHomeProbeContext();
        if (_homeProbeContext != current) ResetHomeProbe();
        if (!IsVpnDisplayConnected())
        {
            if (!IsVpnTunnelActive(_vpnSnapshot.State)) _homeConnection = null;
            return;
        }

        if (current is not { } context || _keysSnapshot?.ProfileJson is not { Length: > 0 })
            return;
        var connection = (_vpnSnapshot.RouteTag, _vpnSnapshot.ConnectedAt, _vpnOperationVersion);
        if (_homeConnection != connection)
        {
            _homeConnection = connection;
            _homeConnectionConfiguration = context.Key.Configuration;
        }
        if (_homeProbeCancellation is not null || _routeProbeInProgress)
            return;
        _homeProbeContext = context;
        var now = DateTimeOffset.UtcNow;
        var measureLatency = WindowsRouteMetricCache.ShouldProbe(_homeLatency is > 0,
            _homeLatencyInFlight, forceRefresh, now - _homeLatencyAttempt >= TimeSpan.FromMinutes(1));
        var measureSpeed = HasProbeSpeedToken() && WindowsRouteMetricCache.ShouldProbe(_homeSpeed is > 0,
            _homeSpeedInFlight, forceRefresh, now - _homeSpeedAttempt >= TimeSpan.FromMinutes(1));
        if (measureLatency || measureSpeed)
            _ = MeasureHomeConnectionAsync(context, measureLatency, measureSpeed, now);
    }

    private async Task MeasureHomeConnectionAsync(HomeProbeContext context, bool measureLatency, bool measureSpeed,
        DateTimeOffset now)
    {
        using var cancellation = new CancellationTokenSource();
        _homeProbeCancellation = cancellation;
        var sequence = ++_routeMetricSequence;
        if (measureLatency)
        {
            _homeLatencyAttempt = now;
            _homeLatencyInFlight = true;
            _homeLatencyError = null;
            _homeLatency = null;
        }
        if (measureSpeed)
        {
            _homeSpeedAttempt = now;
            _homeSpeedInFlight = true;
            _homeSpeedError = null;
            _homeSpeed = null;
        }
        UpdateHomeGlobePresentation();

        bool OwnsProbe() => ReferenceEquals(_homeProbeCancellation, cancellation) &&
            !cancellation.IsCancellationRequested && CurrentHomeProbeContext() == context;
        var routeTag = context.Key.RouteTag;
        var token = _sessionToken;
        bool MatchesConnection(WindowsTunnelSnapshot response) =>
            response.State == "connected" && response.RouteTag == context.ConnectionTag &&
            response.ConnectedAt == context.ConnectedAt && (response.ActiveRouteTag ?? response.RouteTag) == routeTag;

        async Task MeasureResponseAsync()
        {
            var failure = Copy("нет ответа", "no response");
            long? latency = null;
            try
            {
                var response = await _tunnelClient.MeasureTunnelLatencyAsync(cancellation.Token);
                if (MatchesConnection(response))
                    latency = PositiveLatency(response.TunnelLatencyMilliseconds);
            }
            catch (Exception error) when (IsTunnelTransportError(error)) { }

            if (!OwnsProbe()) return;
            _homeLatencyInFlight = false;
            _homeLatency = latency;
            _homeLatencyError = latency is null ? failure : null;
            if (latency is not null)
                StoreRouteMetric(context.Key, new(routeTag, latency, null, null), sequence);
            UpdateHomeGlobePresentation();
        }

        async Task MeasureSpeedAsync()
        {
            var failure = Copy("недоступна", "unavailable");
            long? speed = null;
            try
            {
                var response = await _tunnelClient.MeasureTunnelSpeedAsync(token!, cancellation.Token);
                if (MatchesConnection(response))
                    speed = PositiveLatency(response.ProbeResults?.SingleOrDefault(sample => sample.RouteTag == routeTag)?.BytesPerSecond);
            }
            catch (Exception error) when (IsTunnelTransportError(error)) { }

            if (!OwnsProbe()) return;
            _homeSpeedInFlight = false;
            _homeSpeed = speed;
            _homeSpeedError = speed is null ? failure : null;
            if (speed is not null)
                StoreRouteMetric(context.Key, new(routeTag, null, speed, null), sequence);
            UpdateHomeGlobePresentation();
        }

        try
        {
            // Download traffic would measure queueing caused by our own speed test.
            if (measureLatency) await MeasureResponseAsync();
            if (measureSpeed && OwnsProbe()) await MeasureSpeedAsync();
        }
        finally
        {
            if (ReferenceEquals(_homeProbeCancellation, cancellation))
            {
                _homeProbeCancellation = null;
                _homeLatencyInFlight = _homeSpeedInFlight = false;
                UpdateHomeGlobePresentation();
            }
            if (_activeTab == MainTab.Routes)
                StartRouteDiagnostics();
        }
    }

    private void StoreRouteMetric(WindowsRouteMetricKey key, WindowsRouteProbeResult sample, long sequence)
    {
        var now = DateTimeOffset.UtcNow;
        _routeMetricCache.Store(key, sample, sequence, now);
        if (key.Configuration != RouteMetricConfiguration() || _routeMetricCache.Read(key, now) is not { } stored)
            return;
        _routeProbeResults = new Dictionary<string, WindowsRouteProbeResult>(_routeProbeResults, StringComparer.Ordinal)
        {
            [key.RouteTag] = stored
        };
        if (_routeOptionRefreshActions.TryGetValue(key.RouteTag, out var refreshRouteRow))
            refreshRouteRow();
    }

    private Control BuildHomePage()
    {
        if (!_homeMapInitializationAllowed)
            return BuildMapLoadingView();

        var map = _routeGlobe ??= CreateRouteGlobe();
        ConfigureHomeMap(map);
        if (map.Parent is Panel oldHost)
            oldHost.Children.Remove(map);
        _homeMapPanel = map;
        UpdateHomeColumns();
        return map;
    }

    private void RefreshHomePageInPlace()
    {
        if (_routeGlobe is not { } map)
            return;

        ConfigureHomeMap(map);
        _homeMapPanel = map;
        if (_pageViews.TryGetValue(MainTab.Home, out var homePage) &&
            !homePage.View.Children.Contains(map))
        {
            if (map.Parent is Panel oldHost)
                oldHost.Children.Remove(map);

            foreach (var child in homePage.View.Children.OfType<Control>().ToArray())
            {
                if (!ReferenceEquals(child, map))
                    homePage.View.Children.Remove(child);
            }

            homePage.View.Children.Add(map);
        }

        UpdateHomeColumns();
    }

    private void ConfigureHomeMap(RouteGlobeWebView map)
    {
        map.SelectedRoute = RouteGlobeWebView.RouteKeyFor(_selectedRoute, _routes);
        map.SetRouteHops(RouteGlobeWebView.ParseRouteHops(_keysSnapshot?.ProfileJson, _selectedRoute));
        AutomationProperties.SetName(map,
            Copy("Интерактивный глобус маршрута deytt.", "Interactive deytt route globe"));
        AutomationProperties.SetHelpText(map, BuildHomeRouteAccessibilityDescription());
        map.Language = _language;
        map.AvailableLocations = GetAvailableMapLocations();
        map.OriginConsentGranted = _mapRegionEnabled && _mapRegionConsentGranted;
        map.OriginLocation = _mapOriginLocation;
        map.CustomMapPoint = _customMapPoint;
        map.TrafficActive = IsVpnDisplayConnected();
        map.ReducedMotion = _reduceMotion;
        map.MaterialTheme = DeyttTheme.IsMaterial;
        map.DarkTheme = DeyttTheme.IsDark;
        map.LegacyTheme = _themePreference == "legacy";
        // A normal IP lookup follows the machine's upstream VPN; it cannot prove
        // which exit the DEYTT tunnel selected.
        map.EgressCountryCode = null;
        map.ActiveAutoRouteKey = IsVpnDisplayConnected()
            ? ConfirmedHomeRouteKey()
            : null;
        var presentation = BuildHomePresentation();
        map.HomePresentation = presentation;
        AutomationProperties.SetHelpText(map, string.Join(" · ", new[]
        {
            presentation.Status,
            presentation.Country,
            presentation.City,
            presentation.Protocol,
        }.Where(value => !string.IsNullOrWhiteSpace(value))));
    }

    private CustomMapPoint? _customMapPoint;

    private string[] GetAvailableMapLocations() => _routes
        .Select(route => route.CountryCode is "RU-DE" or "EU" ? "DE" : route.CountryCode)
        .Where(DeyttConnect.Protocol.RouteRegion.IsCountryCode)
        .Select(code => code.ToLowerInvariant())
        .Distinct(StringComparer.Ordinal)
        .ToArray();

    private Control BuildMapLoadingView()
    {
        if (OperatingSystem.IsLinux() && !_qaFixture)
        {
            var status = DeyttTheme.TextBlock(Copy("загружаем ./connect…", "loading ./connect…"),
                16, DeyttTheme.Muted, FontWeight.SemiBold);
            status.HorizontalAlignment = HorizontalAlignment.Center;
            status.VerticalAlignment = VerticalAlignment.Center;
            return status;
        }
        return new Panel
        {
            Background = DeyttTheme.Brush(DeyttTheme.Background),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
        };
    }

    private string ProtocolDescriptor(WindowsRoute? route)
    {
        if (route is null || route.CountryCode == "AUTO")
            return Copy("Автоматически", "Automatic");
        return route.Protocol switch
        {
            "VLESS" => WindowsRouteCatalog.VlessTransportLabel(route.Detail) switch
            {
                "vless" => "./vless",
                var transport => $"./vless+{transport}",
            },
            "TROJAN" => "./trojan",
            "HYSTERIA2" => "./hysteria",
            "TUIC" => "./tuic",
            "AWG15" => "./amnezia1.5",
        "AWG31" => "./amnezia3.1",
            _ when !string.IsNullOrWhiteSpace(route.Protocol) => "./" + route.Protocol.ToLowerInvariant(),
            _ => route.ProtocolName ?? Copy("Автоматически", "Automatic"),
        };
    }

    private (string Code, string Name, string Hint) GetHomeDestinationParts(WindowsRoute? route)
    {
        var code = route?.CountryCode switch
        {
            "RU-DE" => "DE",
            { } country when DeyttConnect.Protocol.RouteRegion.IsCountryCode(country) => country,
            _ => "AUTO",
        };
        var name = SelectedExitPlaceLabel(route);
        var hint = route is null || route.CountryCode == "AUTO"
            ? Copy("узел выберется автоматически", "node selected automatically")
            : Copy("выбранный выход", "selected exit");
        return (code, name, hint);
    }

}
