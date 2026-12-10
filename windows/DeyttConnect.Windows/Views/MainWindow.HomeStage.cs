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
    private ContentControl? _linuxHomeActions;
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
        var tag = _vpnSnapshot.ActiveRouteTag ?? (_selectedRoute == "auto" ? null : _vpnSnapshot.RouteTag);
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
        if (!OperatingSystem.IsLinux())
            return map;

        _linuxHomeActions = new ContentControl
        {
            HorizontalContentAlignment = Avalonia.Layout.HorizontalAlignment.Stretch,
            HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center,
            MaxWidth = 680,
            Margin = new Thickness(24),
        };
        RefreshLinuxHomeActions(map);
        Grid.SetRow(map, 1);
        return new Grid
        {
            RowDefinitions = new RowDefinitions("Auto,*"),
            Children = { _linuxHomeActions, map },
        };
    }

    private void RefreshLinuxHomeActions(RouteGlobeWebView map)
    {
        if (_linuxHomeActions is null)
            return;
        _linuxHomeActions.IsVisible = UseNativeDesktopShell;
        if (UseNativeDesktopShell)
            _linuxHomeActions.Content = BuildConnectionCard();
        map.MinHeight = UseNativeDesktopShell ? 380 : 0;
    }

    private void RefreshHomePageInPlace()
    {
        if (_routeGlobe is not { } map)
            return;

        ConfigureHomeMap(map);
        _homeMapPanel = map;
        if (_linuxHomeActions?.Parent is Grid linuxHome)
        {
            if (!linuxHome.Children.Contains(map))
            {
                if (map.Parent is Panel oldHost)
                    oldHost.Children.Remove(map);
                linuxHome.Children.Add(map);
            }
            RefreshLinuxHomeActions(map);
            return;
        }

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
        .SelectMany(route => route.CountryCode.ToUpperInvariant() switch
        {
            "NL" => new[] { "nl" },
            "DE" => new[] { "de" },
            "FI" => new[] { "fi" },
            "RU" => new[] { "ru" },
            "IT" => new[] { "it" },
            "RU-DE" or "EU" => new[] { "de" },
            _ => Array.Empty<string>(),
        })
        .Distinct(StringComparer.Ordinal)
        .ToArray();

    private Control BuildMapPanel()
    {
        var layout = new Grid();
        if (_homeMapInitializationAllowed && _activeShellContentDialog is null)
        {
            var map = _routeGlobe ??= CreateRouteGlobe();
            var availableLocations = _routes
                .SelectMany(route => route.CountryCode.ToUpperInvariant() switch
                {
                    "NL" => new[] { "nl" },
                    "DE" => new[] { "de" },
                    "FI" => new[] { "fi" },
                    "RU" => new[] { "ru" },
                    "IT" => new[] { "it" },
                    "RU-DE" or "EU" => new[] { "de" },
                    _ => Array.Empty<string>(),
                })
                .Distinct(StringComparer.Ordinal)
                .ToArray();
            map.SelectedRoute = RouteGlobeWebView.RouteKeyFor(_selectedRoute, _routes);
            map.Language = _language;
            map.AvailableLocations = availableLocations;
            map.OriginConsentGranted = _mapRegionEnabled && _mapRegionConsentGranted;
            map.OriginLocation = _mapOriginLocation;
            map.CustomMapPoint = _customMapPoint;
            map.TrafficActive = IsVpnDisplayConnected();
            map.ReducedMotion = _reduceMotion;
            // A normal IP lookup follows the machine's upstream VPN (for example Happ).
            // It cannot prove which exit the DEYTT tunnel selected.
            map.EgressCountryCode = null;
            map.ActiveAutoRouteKey = IsVpnDisplayConnected()
                ? ConfirmedHomeRouteKey()
                : null;

            if (map.Parent is Panel oldHost)
                oldHost.Children.Remove(map);
            layout.Children.Add(map);
        }
        else
        {
            layout.Children.Add(BuildMapLoadingView());
        }

        return layout;
    }

    private Control BuildMapLoadingView()
    {
        // Clean transparent panel during startup: typewriter splash (./c) covers the window
        // until the globe map is fully ready, preventing any radar/text flicker.
        return new Panel
        {
            Background = Brushes.Transparent,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
        };
    }

    private Control BuildHomeRouteDetails()
    {
        var selected = _routes.FirstOrDefault(route => route.Id == _selectedRoute);
        var displayedRoute = IsVpnDisplayConnected()
            ? _routes.FirstOrDefault(route => route.Tag == (_vpnSnapshot.ActiveRouteTag ?? _vpnSnapshot.RouteTag)) ?? selected
            : selected;
        var details = new StackPanel { Spacing = _compactLayout ? 18 : 24 };
        var routeName = displayedRoute?.CountryCode switch
        {
            "EU" when displayedRoute?.Protocol == "LTE" => "lte • белые списки",
            "RU-DE" => Copy("lte · белые списки", "lte · allowlist"),
            "LOCAL" => Copy("запрет", "zapret"),
            "AUTO" or null => Copy("автоподбор", "auto-select"),
            _ => RouteCountryName(displayedRoute!),
        };
        var destination = GetHomeDestinationParts(displayedRoute);
        var location = new StackPanel { Spacing = 4 };
        location.Children.Add(DeyttTheme.TextBlock(routeName, 18, DeyttTheme.Muted,
            FontWeight.SemiBold));
        location.Children.Add(DeyttTheme.TextBlock(destination.Name, 32, DeyttTheme.Text,
            FontWeight.Bold));
        location.Children.Add(DeyttTheme.TextBlock(ProtocolDescriptor(displayedRoute), 18,
            DeyttTheme.Text, FontWeight.SemiBold));
        details.Children.Add(location);
        details.Children.Add(BuildHomeRouteDiagnostic(displayedRoute?.Tag));
        return details;
    }

    private Control BuildHomeTrafficPath(WindowsRoute? route)
    {
        var origin = GetHomeOriginParts();
        var destination = route?.CountryCode == "AUTO"
            ? ("AUTO", Copy("Выход", "Exit"), Copy("выберется автоматически", "selected automatically"))
            : GetHomeDestinationParts(route);
        var points = route?.CountryCode == "RU-DE"
            ? new[]
            {
                (Copy("СЕТЬ", "NETWORK"), origin.Code, origin.Name, origin.Hint),
                (Copy("УЗЕЛ", "HOP"), "RU", Copy("Россия", "Russia"), Copy("узел маршрута", "route node")),
                (Copy("ВЫХОД", "EXIT"), destination.Item1, destination.Item2, destination.Item3),
            }
            : new[]
            {
                (Copy("СЕТЬ", "NETWORK"), origin.Code, origin.Name, origin.Hint),
                (Copy("ВЫХОД", "EXIT"), destination.Item1, destination.Item2, destination.Item3),
            };
        var columns = new List<string>();
        for (var index = 0; index < points.Length; index++)
        {
            columns.Add("*");
            if (index < points.Length - 1)
                columns.Add("Auto");
        }
        var path = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions(string.Join(",", columns)),
            ColumnSpacing = 8,
            VerticalAlignment = VerticalAlignment.Center,
        };
        for (var index = 0; index < points.Length; index++)
        {
            var point = points[index];
            var node = RoutePathNode(point.Item1, point.Item2, point.Item3, point.Item4);
            Grid.SetColumn(node, index * 2);
            path.Children.Add(node);
            if (index >= points.Length - 1)
                continue;
            var arrow = DeyttTheme.TextBlock("→", 19, DeyttTheme.Sky, FontWeight.Medium, wrap: false);
            arrow.HorizontalAlignment = HorizontalAlignment.Center;
            arrow.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(arrow, index * 2 + 1);
            path.Children.Add(arrow);
        }

        var card = DeyttTheme.Card(path, DeyttTheme.Surface, DeyttTheme.Line,
            16, new Thickness(13, 11));
        AutomationProperties.SetAutomationId(card, "HomeTrafficPath");
        return card;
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

    private (string Code, string Name, string Hint) GetHomeOriginParts()
    {
        if (!_mapRegionEnabled || !_mapRegionConsentGranted)
            return ("—", Copy("Регион скрыт", "Region hidden"), Copy("по настройкам приватности", "privacy setting"));
        if (_mapOriginLocation is { } origin)
        {
            var city = !string.IsNullOrWhiteSpace(origin.City)
                ? origin.City
                : !string.IsNullOrWhiteSpace(origin.Region)
                    ? origin.Region
                    : Copy("Ваша сеть", "Your network");
            return (string.IsNullOrWhiteSpace(origin.CountryCode) ? "IP" : origin.CountryCode,
                city, Copy("примерно по IP · не GPS", "approx. by IP · not GPS"));
        }
        if (_mapLocationCancellation is not null && !_mapLocationRequestIsEgress)
            return ("IP", Copy("Определяем…", "Looking up…"), Copy("данные не сохраняются", "not stored"));
        if (_mapLocationIssue is not null)
            return ("—", Copy("Регион недоступен", "Region unavailable"), Copy("проверьте соединение", "check connection"));
        return ("IP", Copy("Текущая сеть", "Current network"), Copy("примерное определение", "approximate lookup"));
    }

    private (string Code, string Name, string Hint) GetHomeDestinationParts(WindowsRoute? route)
    {
        var code = route?.CountryCode switch
        {
            "RU-DE" => "DE",
            "NL" => "NL",
            "DE" => "DE",
            "FI" => "FI",
            "IT" => "IT",
            "RU" => "RU",
            _ => "AUTO",
        };
        var name = SelectedExitPlaceLabel(route);
        var hint = route is null || route.CountryCode == "AUTO"
            ? Copy("узел выберется автоматически", "node selected automatically")
            : Copy("выбранный выход", "selected exit");
        return (code, name, hint);
    }

    private static string ProtocolPath(WindowsRoute? route) => route?.Protocol.ToUpperInvariant() switch
    {
        "VLESS" => "./vless+ws",
        "TROJAN" => "./trojan+ws",
        "HYSTERIA2" => "./hysteria2",
        "TUIC" => "./tuic",
        "ANYTLS" => "./anytls",
        "AWG15" => "./amnezia1.5",
        "AWG31" => "./amnezia3.1",
        "LTE" => "./lte",
        "CHAIN" => "./lte ru+de",
        _ => "./auto",
    };

    private static Control RoutePathNode(string eyebrow, string code, string name, string hint)
    {
        var endpoint = new StackPanel { Spacing = 7 };
        endpoint.Children.Add(DeyttTheme.TextBlock(eyebrow, 8, DeyttTheme.Muted,
            FontWeight.SemiBold, DeyttTheme.JetBrainsMono, wrap: false));
        var hasLocationMarker = code is "NL" or "RU" or "DE" or "FI" or "IT";
        var location = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions(hasLocationMarker ? "Auto,*" : "*"),
            ColumnSpacing = 6,
        };
        if (hasLocationMarker)
            location.Children.Add(RouteFlagVisual.Create(code, 23, 15));
        var locationText = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        var locationName = DeyttTheme.TextBlock(name, 13, DeyttTheme.Text,
            FontWeight.SemiBold, DeyttTheme.InterTight, wrap: false);
        locationName.TextTrimming = TextTrimming.CharacterEllipsis;
        locationText.Children.Add(locationName);
        var detail = DeyttTheme.TextBlock(hint, 9, DeyttTheme.Muted, wrap: false);
        detail.TextTrimming = TextTrimming.CharacterEllipsis;
        locationText.Children.Add(detail);
        Grid.SetColumn(locationText, hasLocationMarker ? 1 : 0);
        location.Children.Add(locationText);
        endpoint.Children.Add(location);
        return endpoint;
    }

    private RouteGlobeWebView CreateRouteGlobe()
    {
        var map = new RouteGlobeWebView(_disableNativeMapInitialization)
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
            Language = _language,
            ReducedMotion = _reduceMotion,
        };
        if (OperatingSystem.IsLinux())
        {
            map.AtlasAvailabilityChanged += () => Dispatcher.UIThread.Post(() =>
            {
                if (ReferenceEquals(_routeGlobe, map) && IsVisible)
                    ShowTab(_activeTab, reuseCachedPage: true);
            });
        }
        map.NodeTapped += node => _ = ShowMapRoutePickerAsync(node);
        map.HomeActionRequested += HandleHomeActionRequested;
        map.ImmersiveModeRequested += SetMapImmersive;
        map.TabChanged += OnMapTabChanged;
        map.RouteSelected += OnMapRouteSelected;
        map.SubscriptionRefreshRequested += () => _ = RefreshSignedInAccountAsync();
        map.LocalStrategiesRequested += () => _ = ShowLocalStrategiesAsync();
        map.LocalStrategiesStartRequested += () => _ = StartWebLocalMeasurementAsync();
        map.LocalStrategiesCancelRequested += () => _ = CancelWebLocalMeasurementAsync();
        map.LocalStrategiesSelectRequested += SelectLocalStrategyFromModal;
        map.LocalStrategiesApplyRequested += id => _ = ApplyLocalStrategyFromModalAsync(id);
        map.LocalStrategiesCloseRequested += OnLocalStrategiesModalClosed;
        map.CountryProbeRequested += HandleCountryProbeRequested;
        map.CheckUpdatesRequested += () => _ = ShowUpdateDialogAsync();
        map.SettingToggled += (key, enabled) => HandleSettingToggledFromWeb(key, enabled);
        map.ExitRequested += () => _ = ExitForVerifiedUpdateAsync(null);
        map.HappDeviceManagementRequested += id =>
        {
            var device = _keysSnapshot?.HappDevices.FirstOrDefault(item => item.Id == id);
            if (device is not null)
                ShowHappDeviceDetails(device);
        };
        map.CustomMapPointChanged += point =>
        {
            _customMapPoint = point;
            map.CustomMapPoint = point;
            SavePreferences();
        };
        map.ThemeChanged += theme =>
        {
            if (_themePreference == theme) return;
            _themePreference = theme;
            ApplyVisualPreferences();
            SavePreferences();
            RenderActiveTabPreservingScroll();
        };
        map.SubscriptionKeyCopyRequested += () => _ = CopySubscriptionKeyToClipboardAsync();
        map.SignInRequested += () => ShowSignInDialog();
        map.RenewRequested += () => OpenExternal("https://t.me/deyttbot");
        map.SupportRequested += () => _ = ShowSupportWindowAsync();
        map.ImportRequested += () => _ = ShowSetupWindowAsync();
        map.LanguagePickerRequested += () => _ = ShowLanguagePickerAsync();
        map.LanguageChanged += lang =>
        {
            _language = lang;
            SavePreferences();
            UpdateTopNavigation();
            UpdateWindowControlState();
            UpdateHomeGlobePresentation();
        };
        map.SplitTunnelRequested += () => ShowSplitTunnelingInfo();
        map.SplitTunnelModeChanged += mode =>
        {
            try
            {
                var splitStore = WindowsSplitTunnelStore.Load();
                splitStore = splitStore with { Mode = mode };
                if (!_qaFixture)
                    WindowsSplitTunnelStore.Save(splitStore);
                UpdateHomeGlobePresentation();
                if (!_qaFixture && IsVpnTunnelActive(_vpnSnapshot.State))
                    _ = ApplySplitTunnelRulesAsync();
            }
            catch { }
        };
        map.SplitTunnelConfigSaved += json =>
        {
            try
            {
                if (!WindowsSplitTunnelStore.TryParseConfigJson(json, out var parsed) || parsed is null)
                    return;
                if (!_qaFixture)
                    WindowsSplitTunnelStore.Save(parsed);
                UpdateHomeGlobePresentation();
            }
            catch { }
        };
        map.SplitTunnelRunningAppsRequested += () =>
        {
            _ = Task.Run(() =>
            {
                var apps = GetRunningApplications()
                    .Select(a => (object)new
                    {
                        processName = a.ProcessName,
                        displayName = a.DisplayName,
                        hasWindow = a.HasWindow
                    })
                    .ToList();
                Dispatcher.UIThread.Post(() => _routeGlobe?.PushSplitTunnelRunningApps(apps));
            });
        };
        map.SplitTunnelBrowseExeRequested += () => _ = BrowseSplitTunnelExeFromWebAsync();
        map.SplitTunnelApplyRequested += () =>
        {
            if (!_qaFixture && IsVpnTunnelActive(_vpnSnapshot.State))
                _ = ApplySplitTunnelRulesAsync();
        };
        map.ProbeMethodRequested += () => _ = ShowProbeMethodPickerAsync();
        map.ProbeMethodChanged += method =>
        {
            _probeMethod = method;
            SavePreferences();
            UpdateHomeGlobePresentation();
        };
        map.ServiceCheckRequested += () => _ = InstallVpnServiceAsync();
        map.BotRequested += () => OpenExternal("https://t.me/deyttbot");
        map.UpdateProfileAvatar(_telegramAvatarDataUrl);
        return map;
    }

    private void HandleSettingToggledFromWeb(string key, bool enabled)
    {
        switch (key.ToLowerInvariant())
        {
            case "reduce_motion":
            case "motion":
                _reduceMotion = enabled;
                DeyttTheme.ReduceMotion = enabled;
                SavePreferences();
                UpdateHomeGlobePresentation();
                break;
            case "region":
                _ = UpdateMapRegionEnabledAsync(enabled);
                break;
            case "bypass":
                try
                {
                    var splitStore = WindowsSplitTunnelStore.Load();
                    splitStore = splitStore with { Mode = enabled ? WindowsSplitTunnelConfig.ModeBypass : WindowsSplitTunnelConfig.ModeVpnOnly };
                    WindowsSplitTunnelStore.Save(splitStore);
                }
                catch { }
                SavePreferences();
                break;
            default:
                SavePreferences();
                break;
        }
    }

    private void OnMapTabChanged(string tabName)
    {
        var targetTab = tabName switch
        {
            "routes" => MainTab.Routes,
            "profile" => MainTab.Profile,
            "settings" => MainTab.Settings,
            _ => MainTab.Home
        };
        if (_activeTab != targetTab)
        {
            ShowTab(targetTab);
        }
        UpdateHomeGlobePresentation();
    }

    internal static WindowsRoute? ResolveMapRoute(IReadOnlyList<WindowsRoute> routes, string routeKey)
    {
        var route = routes.FirstOrDefault(r => string.Equals(r.Id, routeKey, StringComparison.OrdinalIgnoreCase))
                 ?? routes.FirstOrDefault(r => string.Equals(r.Tag, routeKey, StringComparison.OrdinalIgnoreCase))
                 ?? routes.FirstOrDefault(r => string.Equals(r.CountryCode, routeKey, StringComparison.OrdinalIgnoreCase));
        if (route is null && string.Equals(routeKey, "ru-de", StringComparison.OrdinalIgnoreCase))
            route = routes.FirstOrDefault(r => r.Protocol == "LTE" || r.Id == DeyttConnect.Protocol.CdnLteProfile.RouteTag);
        if (route is null && routeKey.Contains('-'))
        {
            var parts = routeKey.Split('-');
            var cc = parts[0].ToUpperInvariant();
            var proto = parts[1].ToUpperInvariant();
            if (proto == "HY2") proto = "HYSTERIA2";
            if (proto == "AWG") proto = "AWG31";
            route = routes.FirstOrDefault(r => string.Equals(r.CountryCode, cc, StringComparison.OrdinalIgnoreCase) &&
                                               (r.Protocol.Contains(proto, StringComparison.OrdinalIgnoreCase) ||
                                                r.ProtocolName.Contains(proto, StringComparison.OrdinalIgnoreCase)));
        }
        return route;
    }

    private void OnMapRouteSelected(string routeKey)
    {
        var route = ResolveMapRoute(_routes, routeKey);
        if (route is not null)
        {
            SelectRoute(route.Id);
            if (_routeGlobe is not null)
            {
                _routeGlobe.SelectedRoute = RouteGlobeWebView.RouteKeyFor(route.Id, _routes);
                _routeGlobe.UpdateRoutesAndProbes(_routes, _routeProbeResults, _selectedRoute);
            }
            UpdateHomeGlobePresentation();
        }
    }

    private void UpdateHomeColumns()
    {
        if (_routeGlobe is null)
            return;

        if (!_disableNativeMapInitialization)
        {
            _routeGlobe.Width = double.NaN;
            _routeGlobe.Height = double.NaN;
            return;
        }

        var availableWidth = PageHost.Width > 0 ? PageHost.Width : PageScroll.Bounds.Width;
        var availableHeight = PageScroll.Bounds.Height - PageHost.Margin.Top - PageHost.Margin.Bottom;
        if (_mapImmersive)
            _routeGlobe.Height = Math.Max(1, availableHeight);
        else if (availableWidth >= 1180)
            _routeGlobe.Height = Math.Clamp(availableHeight, 520, 1000);
        else
            _routeGlobe.Height = Math.Clamp(Math.Max(availableHeight, availableWidth * .84), 720, 1100);
    }

    private HomePresentationSnapshot BuildHomePresentation()
    {
        var connected = IsVpnDisplayConnected();
        var tunnelActive = IsVpnTunnelActive(_vpnSnapshot.State);
        var healthUnknown = tunnelActive && !connected;
        var restoring = !_sessionRestoreComplete && !_qaFixture;
        var connecting = _vpnSnapshot.State is "starting" or "checking";
        var stopping = _vpnSnapshot.State == "stopping" || _vpnCancelInProgress;
        var routeProbeActive = _routeProbeInProgress;
        var canCancel = connecting && !_vpnCancelRequested && !routeProbeActive;
        var failed = _vpnSnapshot.State == "error";
        var displayedRoute = connected
            ? _routes.FirstOrDefault(route => route.Tag == (_vpnSnapshot.ActiveRouteTag ?? _vpnSnapshot.RouteTag))
            : null;
        displayedRoute ??= _routes.FirstOrDefault(route => route.Id == _selectedRoute);
        var destination = GetHomeDestinationParts(displayedRoute);
        var automatic = _selectedRoute == "auto";
        var country = automatic
            ? Copy("автоподбор", "auto-select")
            : displayedRoute?.CountryCode switch
            {
                "EU" when displayedRoute?.Protocol == "LTE" => Copy("lte · белые списки", "lte · allowlist"),
                "RU-DE" => Copy("lte · белые списки", "lte · allowlist"),
                "LOCAL" => Copy("запрет", "zapret"),
                "AUTO" or null => Copy("автоподбор", "auto-select"),
                _ => RouteCountryName(displayedRoute!).ToLowerInvariant(),
            };
        var protocol = displayedRoute?.CountryCode is null or "AUTO" ? ""
            : displayedRoute?.Protocol == "LOCAL" ? "./zapret"
            : ProtocolDescriptor(displayedRoute).ToLowerInvariant();
        var city = displayedRoute?.CountryCode is null or "AUTO"
            ? connected ? Copy("уточняем выбранный выход…", "confirming the selected exit…")
                : connecting || routeProbeActive ? Copy("выбираем выход…", "selecting an exit…")
                : Copy("auto-select", "auto-select")
            : displayedRoute?.Protocol == "LOCAL"
                ? Copy("локальный обход dpi · без смены ip", "local dpi bypass · keeps ip")
                : displayedRoute is not null && IsAwgProtocol(displayedRoute.Protocol) && !string.IsNullOrWhiteSpace(displayedRoute.ProfileName)
                ? destination.Name
                : automatic ? Copy($"{destination.Name} · {RouteCountryName(displayedRoute!)}", $"{destination.Name} · {RouteCountryName(displayedRoute!)}").ToLowerInvariant()
                : destination.Name.ToLowerInvariant();
        var status = restoring
            ? Copy("подключаемся…", "preparing connection…")
            : connected
                ? Copy("подключено", "connected")
                : stopping
                    ? Copy("отключаемся…", "disconnecting…")
                    : healthUnknown
                        ? Copy("проверяем соединение…", "checking connection…")
                        : connecting || _vpnActionInProgress || routeProbeActive
                            ? routeProbeActive
                                ? Copy("проверяем маршруты…", "checking routes…")
                                : Copy("подключаемся…", "connecting…")
                            : failed
                                ? _vpnServiceAvailable
                                    ? Copy("не удалось подключиться", "could not connect")
                                    : Copy("служба vpn недоступна", "vpn service unavailable")
                                : Copy("не подключено", "not connected");
        var message = restoring
            ? Copy("восстанавливаем сохранённую сессию", "restoring the saved session")
            : failed
                ? _vpnServiceAvailable
                    ? string.IsNullOrWhiteSpace(_vpnSnapshot.Detail)
                        ? Copy("проверьте маршрут и повторите подключение", "check the route and retry")
                        : LocalizeHomeDiagnostic(_vpnSnapshot.Detail)
                    : Copy("проверьте службу vpn в настройках", "check the vpn service in settings")
                : _vpnSnapshot is { State: "degraded", RouteTag: LocalBypass.RouteId }
                    ? LocalizeHomeDiagnostic(_vpnSnapshot.Detail)
                : healthUnknown
                    ? Copy("туннель включён, выполняется проверка трафика", "the tunnel is on while traffic is being checked")
                    : !connected && _sessionToken is null
                        ? Copy("войдите через telegram, чтобы загрузить подписку", "sign in through telegram to load your subscription")
                        : !connected && (_keysSnapshot?.HappAvailable != true || string.IsNullOrWhiteSpace(_keysSnapshot.ProfileJson))
                            ? Copy("откройте профиль и обновите подписку", "open your profile and refresh the subscription")
                            : null;
        var action = tunnelActive ? "home-disconnect" : canCancel ? "home-cancel" : "home-connect";
        var actionLabel = restoring
            ? CopyExact("подготовка…", "preparing…")
            : stopping
                ? CopyExact("отключение…", "disconnecting…")
                : canCancel
                    ? CopyExact("отменить подключение", "cancel connection")
                : tunnelActive
                    ? connected
                        ? CopyExact("подключено", "connected")
                        : CopyExact("проверяем…", "checking…")
                        : connecting || _vpnActionInProgress
                            ? CopyExact("подключаемся…", "connecting…")
                            : routeProbeActive
                                ? CopyExact("подождите…", "please wait…")
                                : _sessionToken is null
                                    ? CopyExact("войти через telegram", "sign in through telegram")
                                    : _keysSnapshot?.HappAvailable != true || string.IsNullOrWhiteSpace(_keysSnapshot.ProfileJson)
                                        ? CopyExact("открыть профиль", "open profile")
                                        : !_vpnServiceAvailable
                                            ? CopyExact("проверить службу", "check service")
                                            : failed ? CopyExact("ошибка подключения", "connection error") : CopyExact("подключиться", "connect");
        if (!tunnelActive && !canCancel)
        {
            if (_sessionToken is null)
                action = "home-connect";
            else if (_keysSnapshot?.HappAvailable != true || string.IsNullOrWhiteSpace(_keysSnapshot.ProfileJson))
                action = "home-profile";
            else if (!_vpnServiceAvailable)
                action = "home-settings";
            else
                action = "home-connect";
        }
        var actionEnabled = !restoring && (!stopping && (!connecting && !_vpnActionInProgress && !routeProbeActive || canCancel) || healthUnknown || tunnelActive);
        if (failed && action is "home-connect") actionEnabled = true;

        var liveMetrics = connected && !_qaFixture && displayedRoute?.Id != LocalBypass.RouteId;
        var awaitingRoute = liveMetrics && automatic && _vpnSnapshot.ActiveRouteTag is null;
        var probe = liveMetrics ? null : CachedRouteMetric(displayedRoute?.Tag);
        var liveMeasurement = _homeProbeContext is { } context && context == CurrentHomeProbeContext() &&
            context.Key.RouteTag == displayedRoute?.Tag;
        var latencyInFlight = liveMeasurement && _homeLatencyInFlight;
        var speedInFlight = liveMeasurement && _homeSpeedInFlight;
        var latencyError = liveMeasurement ? _homeLatencyError : null;
        var speedError = liveMeasurement ? _homeSpeedError : null;
        var probeQuality = displayedRoute is null ? RouteQualityGrade.Unrated : CountryRouteQuality(
            _routes.Where(route => string.Equals(route.CountryCode, displayedRoute.CountryCode,
                StringComparison.OrdinalIgnoreCase)).ToArray()).Grades.GetValueOrDefault(displayedRoute.Tag);
        var latencyValue = liveMeasurement ? _homeLatency : PositiveLatency(probe?.LatencyMilliseconds);
        var latencyText = latencyValue is { } latency ? latency.ToString(UiCulture)
            : latencyInFlight || awaitingRoute || probe?.Stage is "latency" or "retry" ? "…" : null;
        var speedBytes = liveMeasurement ? _homeSpeed : probe?.BytesPerSecond;
        var speedText = speedBytes is > 0
            ? (speedBytes.Value * 8d / 1_000_000d).ToString("0.#", UiCulture)
            : speedInFlight || awaitingRoute || probe?.Stage is "waiting_speed" or "download" ? "…" : null;
        var tone = probeQuality switch
        {
            RouteQualityGrade.Good => "good",
            RouteQualityGrade.Poor => "warn",
            _ => "normal",
        };
        var measured = probe is not null && (PositiveLatency(probe.LatencyMilliseconds) is not null || probe.BytesPerSecond is > 0);
        var statusTone = connected ? "good" : failed ? "error" : startingTone(connecting, routeProbeActive, healthUnknown);
        var countryCode = destination.Code is "NL" or "DE" or "RU" or "FI" or "IT" ? destination.Code : "";
          var actionTone = connected ? "connected" : failed ? "error" :
              connecting || stopping || _vpnActionInProgress || routeProbeActive ? "connecting" : "idle";
          var isZapretRoute = displayedRoute?.Protocol == "LOCAL" || _selectedRoute == DeyttConnect.Protocol.LocalBypass.RouteId;
        var measurementNote = isZapretRoute
            ? Copy($"стратегия: {_localStrategy}", $"strategy: {_localStrategy}")
            : latencyError ?? speedError ?? (measured ? Copy("последний замер маршрута", "last route measurement") : null);
        if (!isZapretRoute && displayedRoute?.Tag is { } metricRouteTag &&
            _routeMetricCache.HasStaleValue(new(metricRouteTag, RouteMetricConfiguration()), DateTimeOffset.UtcNow))
            measurementNote = Copy("значение устарело", "value is stale");
        var measurementEnabled = isZapretRoute
            ? !_vpnActionInProgress && _localMeasurement is null
            : connected && CurrentHomeProbeContext() is { } current &&
                current.Key.Configuration == _homeConnectionConfiguration &&
                _homeProbeCancellation is null && !_routeProbeInProgress && !_vpnActionInProgress;
        var measurementActionLabel = isZapretRoute
            ? Copy("подобрать стратегию", "pick strategy")
            : Copy("обновить замер", "refresh measurement");
        return new HomePresentationSnapshot(status, statusTone, message, country, city, protocol,
              countryCode, actionLabel, action, actionEnabled, actionTone,
            latencyText, latencyError is null ? tone : "warn", speedText, speedError is null ? tone : "warn",
            measurementNote,
            measurementEnabled,
            measurementActionLabel,
            connected ? (_vpnSnapshot.ConnectedAt ?? _vpnSnapshot.HealthCheckedAt)?.ToUnixTimeMilliseconds() : null,
            latencyError, speedError);

        static string startingTone(bool isConnecting, bool isProbing, bool isUnknown) =>
            isConnecting || isProbing || isUnknown ? "warn" : "normal";
    }

    private string BuildHomeRouteAccessibilityDescription()
    {
        var presentation = BuildHomePresentation();
        return string.Join(" · ", new[]
        {
            presentation.Status,
            presentation.Country,
            presentation.City,
            presentation.Protocol,
        }.Where(value => !string.IsNullOrWhiteSpace(value)));
    }

    private void HandleCountryProbeRequested(string countryCode)
    {
        countryCode = countryCode.ToUpperInvariant();
        Services.UiDiagnostics.Log($"country probe requested: {countryCode} routes={_routes.Count} tab={_activeTab} service={_vpnServiceAvailable} tunnel={_vpnSnapshot.State}");
        _expandedRouteCountries.Add(countryCode);
        _activeTab = MainTab.Routes;

        var tags = _routes.Where(route => string.Equals(route.CountryCode, countryCode, StringComparison.OrdinalIgnoreCase))
            .Select(route => route.Tag).ToArray();
        if (tags.Length == 0)
        {
            tags = _routes.Where(route => route.Id.StartsWith($"route:{countryCode}:", StringComparison.OrdinalIgnoreCase))
                .Select(route => route.Tag).ToArray();
        }
        QueueRouteCountryProbe(countryCode, tags);
    }

    private void EnsureInitialNetherlandsRouteProbe()
    {
        if (_qaFixture || _initialNetherlandsRouteProbeStarted ||
            !_vpnServiceAvailable || _vpnActionInProgress || WindowsTunnelHealth.IsTunnelActive(_vpnSnapshot.State) ||
            _keysSnapshot?.ProfileJson is not { Length: > 0 })
            return;

        var countryCode = InitialProbeCountry(_routes);
        if (countryCode is null) return;
        var routeTags = _routes.Where(route => route.CountryCode == countryCode)
            .Select(route => route.Tag).Distinct(StringComparer.Ordinal).ToArray();
        if (routeTags.Length == 0)
            return;

        _initialNetherlandsRouteProbeStarted = true;
        if (_activeTab == MainTab.Routes)
            _expandedRouteCountries.Add(countryCode);
        QueueRouteCountryProbe(countryCode, routeTags);
    }

    private void UpdateHomeGlobePresentation()
    {
        if (_homeProbeContext is not null && _homeProbeContext != CurrentHomeProbeContext()) ResetHomeProbe();
        var map = _routeGlobe;
        if (map is null)
            return;
        map.SelectedRoute = RouteGlobeWebView.RouteKeyFor(_selectedRoute, _routes);
        map.Language = _language;
        map.AvailableLocations = GetAvailableMapLocations();
        map.OriginConsentGranted = _mapRegionEnabled && _mapRegionConsentGranted;
        map.OriginLocation = _mapOriginLocation;
        map.CustomMapPoint = _customMapPoint;
        map.TrafficActive = IsVpnDisplayConnected();
        map.ReducedMotion = _reduceMotion;
        map.DarkTheme = DeyttTheme.IsDark;
        map.LegacyTheme = _themePreference == "legacy";
        map.EgressCountryCode = null;
        map.ActiveAutoRouteKey = IsVpnDisplayConnected()
            ? ConfirmedHomeRouteKey()
            : null;
        map.HomePresentation = BuildHomePresentation();
        map.UpdateRoutesAndProbes(_routes, _routeProbeResults, _selectedRoute);

        var signedIn = _sessionToken is not null;
        var sub = _account?.Subscription;
        var mainQuotaState = !signedIn
            ? "absent"
            : _account is null
                ? _profileLoadIssue is null ? "loading" : "error"
                : sub?.Active == true ? "ready" : "absent";
        var mainQuota = new
        {
            state = mainQuotaState,
            usedBytes = mainQuotaState == "ready" ? sub?.TrafficUsedBytes : null,
            totalBytes = mainQuotaState == "ready" ? sub?.TrafficTotalBytes : null,
            limitBytes = mainQuotaState == "ready" ? sub?.TrafficLimitBytes : null,
            unlimitedTraffic = mainQuotaState == "ready" && sub?.UnlimitedTraffic == true,
            expiresAt = mainQuotaState == "ready" ? ToUtcIso(sub?.ExpiresAt) : null,
            unlimitedTime = mainQuotaState == "ready" && sub?.UnlimitedTime == true,
        };
        var awgQuota = new
        {
            state = signedIn ? _awgTrafficState : "absent",
            usedBytes = signedIn && _awgTrafficState == "ready" ? _awgTraffic?.UsedBytes : null,
            limitBytes = signedIn && _awgTrafficState == "ready" ? _awgTraffic?.QuotaBytes : null,
            unlimitedTraffic = signedIn && _awgTrafficState == "ready" && _awgTraffic?.QuotaBytes == 0,
            expiresAt = signedIn && _awgTrafficState == "ready" ? ToUtcIso(_awgTraffic?.ExpiresAt) : null,
            unlimitedTime = signedIn && _awgTrafficState == "ready" && _awgTraffic?.ExpiresAt is null,
        };
        var proxyQuota = new
        {
            state = signedIn ? _proxyTrafficState : "absent",
            usedBytes = signedIn && _proxyTrafficState == "ready" ? _proxyTraffic?.UsedBytes : null,
            limitBytes = signedIn && _proxyTrafficState == "ready" ? _proxyTraffic?.QuotaBytes : null,
            unlimitedTraffic = signedIn && _proxyTrafficState == "ready" && _proxyTraffic?.QuotaBytes == 0,
            expiresAt = signedIn && _proxyTrafficState == "ready" ? ToUtcIso(_proxyTraffic?.ExpiresAt) : null,
            unlimitedTime = signedIn && _proxyTrafficState == "ready" && _proxyTraffic?.ExpiresAt is null,
        };
        string? expiresFormatted = null;
        int? daysRemaining = null;
        if (!string.IsNullOrEmpty(sub?.ExpiresAt) && DateTimeOffset.TryParse(ToUtcIso(sub.ExpiresAt), out var parsedExpiry))
        {
            expiresFormatted = parsedExpiry.ToLocalTime().ToString("d MMMM yyyy", UiCulture);
            daysRemaining = Math.Max(0, (int)Math.Ceiling((parsedExpiry - DateTimeOffset.UtcNow).TotalDays));
        }

        var devices = (_keysSnapshot?.HappDevices ?? []).Select(d => new
        {
            id = d.Id,
            isMobile = d.Os?.Contains("android", StringComparison.OrdinalIgnoreCase) == true ||
                       d.Os?.Contains("ios", StringComparison.OrdinalIgnoreCase) == true,
            name = string.IsNullOrWhiteSpace(d.Model) ? Copy("Устройство Happ", "Happ device") : d.Model,
            detail = string.Join(" · ", new[]
            {
                string.Join(" ", new[] { d.Os, d.OsVersion }.Where(value => !string.IsNullOrWhiteSpace(value))),
                d.LastSeen is not null
                    ? $"{Copy("последнее подключение", "last connected")}: {FormatDeviceDate(d.LastSeen)}"
                    : null,
            }.Where(value => !string.IsNullOrWhiteSpace(value))),
            isActive = !d.Blocked,
            isBlocked = d.Blocked
        }).Cast<object>().ToList();

        var subKey = _keysSnapshot?.AwgProfiles.FirstOrDefault()?.Config
                     ?? (!string.IsNullOrEmpty(_sessionToken) ? $"https://getmy.deytt.space/sub/token/{_sessionToken}" : null);

        map.UpdateProfileData(
            signedIn,
            _account?.Username,
            _account?.FirstName ?? _account?.Username,
            null,
            sub?.Active == true,
            sub?.TariffName ?? (sub?.Active == true ? Copy("подписка активна", "subscription active") : Copy("без подписки", "no subscription")),
            expiresFormatted,
            daysRemaining,
            sub?.DeviceLimit is > 0 ? sub.DeviceLimit : null,
            subKey,
            devices,
            mainQuota,
            awgQuota,
            proxyQuota
        );

        if (!string.IsNullOrEmpty(_telegramAvatarDataUrl))
        {
            map.UpdateProfileAvatar(_telegramAvatarDataUrl);
        }

        var splitStore = WindowsSplitTunnelStore.Load();
        var customCount = (splitStore.CustomDomains?.Count ?? 0) + (splitStore.CustomProcesses?.Count ?? 0);
        var activePreset = splitStore.Presets?.FirstOrDefault(p => string.Equals(p.Id, splitStore.ActivePresetId, StringComparison.OrdinalIgnoreCase));
        var presetPrefix = activePreset is not null && (splitStore.Presets?.Count ?? 0) > 1 ? $"{activePreset.Name.ToLowerInvariant()} · " : string.Empty;
        var modeLabel = splitStore.IsVpnOnly
            ? Copy("vpn только для списка", "vpn only for list")
            : Copy("сайты из подписки", "subscription bypass");
        var splitSummary = customCount > 0
            ? Copy($"{presetPrefix}{modeLabel} + {customCount} своих правил", $"{presetPrefix}{modeLabel} + {customCount} custom rules")
            : Copy($"{presetPrefix}{modeLabel} · все протоколы", $"{presetPrefix}{modeLabel} · all protocols");

        var splitPayload = new
        {
            activePresetId = splitStore.ActivePresetId ?? "default",
            mode = splitStore.Mode ?? WindowsSplitTunnelConfig.ModeBypass,
            customDomains = splitStore.CustomDomains ?? [],
            customProcesses = splitStore.CustomProcesses ?? [],
            baseRules = ReadBypassSites() ?? [],
            presets = (splitStore.Presets ?? []).Select(p => new
            {
                id = p.Id,
                name = p.Name,
                mode = p.Mode,
                customDomains = p.CustomDomains ?? [],
                customProcesses = p.CustomProcesses ?? []
            }).ToList()
        };

        map.UpdateSettingsData(
            _language,
            _account?.Username,
            splitSummary,
            _probeMethod,
            _vpnServiceAvailable,
            _mapRegionEnabled,
            _reduceMotion,
            WindowsUpdateClient.GetInstalledVersion()?.ToString(3) ?? "—",
            splitPayload
        );
    }

    private async Task BrowseSplitTunnelExeFromWebAsync()
    {
        try
        {
            var topLevel = TopLevel.GetTopLevel(this);
            if (topLevel is null)
                return;

            var files = await topLevel.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = Copy("Выберите приложение для правила", "Select application for rule"),
                AllowMultiple = false,
                FileTypeFilter = OperatingSystem.IsWindows()
                    ? [new FilePickerFileType("Executable (*.exe)") { Patterns = ["*.exe"] }]
                    : null
            });
            if (files.Count == 0)
                return;

            var normalized = WindowsSplitTunnelStore.NormalizeProcess(files[0].Name);
            if (string.IsNullOrWhiteSpace(normalized))
                return;

            var store = WindowsSplitTunnelStore.Load();
            var list = (store.CustomProcesses ?? []).ToList();
            if (!list.Contains(normalized, StringComparer.OrdinalIgnoreCase))
            {
                list.Add(normalized);
                if (!_qaFixture)
                    WindowsSplitTunnelStore.Save(store with { CustomProcesses = list });
                UpdateHomeGlobePresentation();
            }

            _routeGlobe?.NotifySplitTunnelExePicked(normalized);
        }
        catch
        {
            // Ignored if file dialog canceled or unavailable.
        }
    }

    private static string? ToUtcIso(string? value) =>
        DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var parsed)
            ? parsed.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture)
            : null;

    private void ClearAwgTraffic(string state = "absent")
    {
        _awgTraffic = null;
        _awgTrafficState = state;
        _proxyTraffic = null;
        _proxyTrafficState = state;
    }

    private async Task CopySubscriptionKeyToClipboardAsync()
    {
        var key = _keysSnapshot?.AwgProfiles.FirstOrDefault()?.Config
                  ?? (!string.IsNullOrEmpty(_sessionToken)
                      ? $"https://getmy.deytt.space/sub/token/{_sessionToken}"
                      : null);
        if (string.IsNullOrWhiteSpace(key))
        {
            ShowInfoDialog(Copy("Ссылка недоступна", "Subscription link unavailable"),
                Copy("Войдите в аккаунт и обновите профиль.", "Sign in and refresh your profile."));
            return;
        }

        var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
        if (clipboard is null)
        {
            ShowInfoDialog(Copy("Не удалось скопировать", "Could not copy"),
                Copy("Буфер обмена недоступен в этом окне.", "The clipboard is unavailable in this window."));
            return;
        }

        try
        {
            await clipboard.SetTextAsync(key);
            ShowInfoDialog(Copy("Ссылка скопирована", "Link copied"),
                Copy("Теперь её можно вставить на другом устройстве.", "You can now paste it on another device."));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or
                                      InvalidOperationException or NotSupportedException or OperationCanceledException)
        {
            ShowInfoDialog(Copy("Не удалось скопировать", "Could not copy"),
                Copy("Скопируйте ссылку вручную из поля ключа подписки.",
                    "Copy the subscription link manually from the key field."));
        }
    }

    private string? ConfirmedHomeRouteKey()
    {
        var activeTag = _vpnSnapshot.ActiveRouteTag;
        if (string.IsNullOrWhiteSpace(activeTag) && _selectedRoute != "auto")
            activeTag = _vpnSnapshot.RouteTag;
        if (string.IsNullOrWhiteSpace(activeTag)) return null;
        var route = _routes.FirstOrDefault(candidate => candidate.Tag == activeTag && candidate.CountryCode != "AUTO");
        return route is null ? null : RouteGlobeWebView.RouteKeyFor(route.Id, _routes);
    }

    private void InstrumentProbeChain(string message) =>
        Services.UiDiagnostics.Log(message);

    private void HandleHomeActionRequested(string action)
    {
        switch (action)
        {
            case "home-connect":
                HandleHomePrimaryAction();
                break;
            case "home-disconnect":
                HandleHomePrimaryAction(disconnectOnly: true);
                break;
            case "home-cancel":
                _ = CancelVpnConnectionAsync();
                break;
            case "home-routes":
                ShowTab(MainTab.Routes);
                break;
            case "home-profile":
                ShowTab(MainTab.Profile);
                break;
            case "home-settings":
                ShowTab(MainTab.Settings);
                if (!_vpnServiceAvailable && !_qaFixture && !_disableNativeMapInitialization &&
                    OperatingSystem.IsWindows() &&
                    File.Exists(System.IO.Path.Combine(AppContext.BaseDirectory, "Install-VpnService.ps1")))
                    _ = InstallVpnServiceAsync();
                break;
            case "home-measure":
                if (_selectedRoute == DeyttConnect.Protocol.LocalBypass.RouteId)
                    _ = ShowLocalStrategiesAsync();
                else if (IsVpnDisplayConnected())
                    RefreshHomeConnectionMeasurement(true);
                break;
        }
    }

    private void HandleHomePrimaryAction(bool disconnectOnly = false)
    {
        if (_quitInProgress || _exitAuthorized) return;
        var restoring = !_sessionRestoreComplete && !_qaFixture;
        var tunnelActive = IsVpnTunnelActive(_vpnSnapshot.State);
        var connected = IsVpnDisplayConnected();
        var healthUnknown = tunnelActive && !connected;
        var connecting = _vpnSnapshot.State is "starting" or "checking";
        var canCancel = connecting && !_vpnCancelRequested && !_routeProbeInProgress;
        if (_qaFixture || restoring)
            return;
        if (canCancel)
        {
            _ = CancelVpnConnectionAsync();
            return;
        }
        if (_routeProbeInProgress)
        {
            _ = CancelRouteProbeAsync(renderProgress: false);
            SuspendRouteCountryProbes();
            _routeProbeInProgress = false;
        }
        if (_vpnActionInProgress || _vpnCancelInProgress)
            return;
        if (disconnectOnly || tunnelActive)
        {
            _ = ToggleVpnAsync(disconnectOnly: true);
            return;
        }
        if (_sessionToken is null)
            ShowSignInDialog();
        else if (_keysSnapshot?.HappAvailable != true || string.IsNullOrWhiteSpace(_keysSnapshot.ProfileJson))
            ShowTab(MainTab.Profile);
        else if (!_vpnServiceAvailable)
            ShowTab(MainTab.Settings);
        else
            _ = ToggleVpnAsync();
    }

    internal static string LocalizeDiagnosticText(string detail, bool english) => !english
        ? detail
        : detail
            .Replace("Причина завершения ядра не получена.", "The VPN engine exited without a reported reason.", StringComparison.Ordinal)
            .Replace("Код завершения:", "Exit code:", StringComparison.Ordinal)
            .Replace("Ядро:", "Engine:", StringComparison.Ordinal)
            .Replace("запрет · без смены ip", "zapret · keeps ip", StringComparison.Ordinal)
            .Replace("запуск запрета", "starting zapret", StringComparison.Ordinal)
            .Replace("замер стратегий", "measuring zapret strategies", StringComparison.Ordinal)
            .Replace("останавливаем замер", "stopping measurement", StringComparison.Ordinal)
            .Replace("замер завершён · отключено", "measurement finished · disconnected", StringComparison.Ordinal)
            .Replace("замер отменён · отключено", "measurement cancelled · disconnected", StringComparison.Ordinal)
            .Replace("обнаружен сторонний zapret. остановите его и повторите подключение", "external zapret is running. stop it and try again", StringComparison.Ordinal)
            .Replace("движок запрета остановился. подключение выключено", "zapret engine stopped. connection closed", StringComparison.Ordinal)
            .Replace("не удалось запустить winws2", "could not start winws2", StringComparison.Ordinal)
            .Replace("не удалось подтвердить остановку winws2 и его процессов", "could not confirm winws2 and its child processes stopped", StringComparison.Ordinal)
            .Replace("winws2 завершился:", "winws2 exited with code:", StringComparison.Ordinal)
            .Replace("winws2 завершился (", "winws2 exited (", StringComparison.Ordinal)
            .Replace("проверьте WinDivert и права службы", "check WinDivert driver and service permissions", StringComparison.Ordinal)
            .Replace("не найдены стратегии запрета", "zapret strategy bundle is missing", StringComparison.Ordinal)
            .Replace("запрет доступен на windows и android", "zapret is available on windows and android", StringComparison.Ordinal)
            .Replace("нужна действующая подписка", "active subscription required", StringComparison.Ordinal)
            .Replace("VPN выключен", "VPN disconnected", StringComparison.Ordinal)
            .Replace("Подготовка VPN…", "Preparing VPN…", StringComparison.Ordinal)
            .Replace("Запускаем туннель…", "Starting tunnel…", StringComparison.Ordinal)
            .Replace("Проверяем маршрут через VPN…", "Checking VPN route…", StringComparison.Ordinal)
            .Replace("VPN подключён; HTTPS проверен через TUN.", "VPN connected; HTTPS verified through TUN.", StringComparison.Ordinal)
            .Replace("Не удалось разрешить адрес VPN-сервера до запуска TUN. Проверьте DNS сети и повторите.", "Could not resolve the VPN server address before starting TUN. Check network DNS and try again.", StringComparison.Ordinal)
            .Replace("Не удалось разрешить адрес узла AmneziaWG. Проверьте соединение и повторите.", "Could not resolve the AmneziaWG endpoint. Check connection and try again.", StringComparison.Ordinal)
            .Replace("Не найдено ядро VPN. Переустановите приложение.", "VPN engine binary is missing. Reinstall the app.", StringComparison.Ordinal)
            .Replace("Не удалось запустить VPN-службу.", "Could not start the VPN service.", StringComparison.Ordinal);

    private string LocalizeHomeDiagnostic(string detail) => LocalizeDiagnosticText(detail, _language == "en");

    private Control BuildHomeRouteDiagnostic(string? routeTag)
    {
        var result = IsVpnDisplayConnected() && !_qaFixture ? null : CachedRouteMetric(routeTag);
        var live = _homeProbeContext is { } context && context == CurrentHomeProbeContext() && context.Key.RouteTag == routeTag;
        var latencyPending = live && _homeLatencyInFlight ||
            routeTag is not null && _activeRouteProbeTags.Contains(routeTag) && result?.Stage is "latency" or "retry";
        var speedPending = live && _homeSpeedInFlight ||
            routeTag is not null && _activeRouteProbeTags.Contains(routeTag) && result?.Stage is "waiting_speed" or "download";
        var latencyValue = live ? _homeLatency : PositiveLatency(result?.LatencyMilliseconds);
        var latency = latencyValue is { } ping
            ? $"{ping} {Copy("мс", "ms")}"
            : latencyPending ? "—" : (live ? _homeLatencyError : null) ?? Copy("не измерено", "not measured");
        var throughput = live ? _homeSpeed : result?.BytesPerSecond;
        var speed = throughput is > 0
            ? (throughput.Value * 8d / 1_000_000d).ToString("0.#", UiCulture) + " " + LocalizedSpeedUnit(_language)
            : speedPending ? "—" : (live ? _homeSpeedError : null) ?? Copy("не измерено", "not measured");
        var measurements = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,*"),
            ColumnSpacing = 16,
        };
        var latencyMeasurement = HomeMeasurement(Copy("ОТКЛИК", "RESPONSE"), latency,
            latencyPending);
        var latencyHelpText = Copy(
            "Время до первого ответа по HTTPS через выбранный маршрут. Это не ICMP-пинг.",
            "Time to the first HTTPS response through the selected route. This is not an ICMP ping.");
        var latencyMeasurementLabel = latencyMeasurement.Children.OfType<TextBlock>().First();
        ToolTip.SetTip(latencyMeasurementLabel, latencyHelpText);
        AutomationProperties.SetHelpText(latencyMeasurementLabel, latencyHelpText);
        measurements.Children.Add(latencyMeasurement);
        var speedMeasurement = HomeMeasurement(Copy("СКОРОСТЬ", "SPEED"), speed,
            speedPending);
        Grid.SetColumn(speedMeasurement, 1);
        measurements.Children.Add(speedMeasurement);

        var details = new StackPanel { Spacing = 8 };
        AutomationProperties.SetAutomationId(measurements, "HomeRouteMeasurements");
        details.Children.Add(measurements);
        if (result is not null && result.Stage is not ("latency" or "retry" or "waiting_speed" or "download"))
            details.Children.Add(DeyttTheme.TextBlock(
                Copy("Последний замер маршрута", "Last route measurement"),
                10, DeyttTheme.Muted));
        return details;
    }

    private StackPanel HomeMeasurement(string label, string value, bool active)
    {
        var cell = new StackPanel { Spacing = 4 };
        cell.Children.Add(DeyttTheme.TextBlock(label, 9, DeyttTheme.Muted,
            FontWeight.SemiBold, DeyttTheme.JetBrainsMono, wrap: false));
        if (active && value.StartsWith('—'))
        {
            var dots = DeyttTheme.TextBlock(_reduceMotion ? "···" : "·", 14,
                DeyttTheme.Sky, FontWeight.SemiBold, DeyttTheme.JetBrainsMono, wrap: false);
            dots.HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Left;
            cell.Children.Add(dots);
            if (!_reduceMotion)
            {
                var step = 0;
                var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(340) };
                timer.Tick += (_, _) => dots.Text = new string('·', 1 + (++step % 3));
                dots.AttachedToVisualTree += (_, _) => timer.Start();
                dots.DetachedFromVisualTree += (_, _) => timer.Stop();
            }
        }
        else
            cell.Children.Add(DeyttTheme.TextBlock(value, 14, DeyttTheme.Text,
                FontWeight.SemiBold, DeyttTheme.JetBrainsMono, wrap: false));
        return cell;
    }
}
