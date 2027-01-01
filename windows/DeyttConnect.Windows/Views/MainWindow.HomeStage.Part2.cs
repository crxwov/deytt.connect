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
    private RouteGlobeWebView CreateRouteGlobe()
    {
        var map = new RouteGlobeWebView(_disableNativeMapInitialization)
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
            Language = _language,
            ShowOnboarding = !_qaFixture && (!_mapRegionConsentAsked || Environment.GetCommandLineArgs().Contains("--onboarding")),
            ReducedMotion = _reduceMotion,
        };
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
        map.InterfaceStyleChanged += ChangeInterfaceStyle;
        map.ThemeChanged += theme =>
        {
            if (_themePreference == theme) return;
            if (theme == "legacy") DeyttTheme.IsMaterial = false;
            _themePreference = theme;
            ApplyVisualPreferences();
            SavePreferences();
            RenderActiveTabPreservingScroll();
        };
        map.SubscriptionKeyCopyRequested += () => _ = CopySubscriptionKeyToClipboardAsync();
        map.SignInRequested += HandleProfileAccountEntryRequested;
        map.RenewRequested += () => _ = ShowPlanPickerAsync();
        map.RenewQuoteRequested += (kind, months, devices) => _ = FetchAndPushRenewQuoteAsync(map, kind, months, devices);
        map.RenewCheckoutRequested += (kind, months, devices) => _ = StartDirectPlategaCheckoutAsync(map, kind, months, devices);
        map.OnboardingRequested += () =>
        {
            map.ShowOnboarding = false;
            if (!_mapRegionConsentAsked)
            {
                _mapRegionConsentAsked = true;
                SavePreferences();
            }
        };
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
                _routeGlobe.SetRouteHops(RouteGlobeWebView.ParseRouteHops(_keysSnapshot?.ProfileJson, route.Id));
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
            ? connected ? Copy("выход не определён", "exit unknown")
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
            : latencyInFlight || probe?.Stage is "latency" or "retry" ? "…" : null;
        var speedBytes = liveMeasurement ? _homeSpeed : probe?.BytesPerSecond;
        var speedText = speedBytes is > 0
            ? (speedBytes.Value * 8d / 1_000_000d).ToString("0.#", UiCulture)
            : speedInFlight || probe?.Stage is "waiting_speed" or "download" ? "…" : null;
        var tone = probeQuality switch
        {
            RouteQualityGrade.Good => "good",
            RouteQualityGrade.Poor => "warn",
            _ => "normal",
        };
        var measured = probe is not null && (PositiveLatency(probe.LatencyMilliseconds) is not null || probe.BytesPerSecond is > 0);
        var statusTone = connected ? "good" : failed ? "error" : startingTone(connecting, routeProbeActive, healthUnknown);
        var countryCode = DeyttConnect.Protocol.RouteRegion.IsCountryCode(destination.Code) ? destination.Code : "";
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
        if ((OperatingSystem.IsWindows() || OperatingSystem.IsLinux()) && IsVpnDisplayConnected())
            RefreshHomeConnectionMeasurement();

        var tags = _routes.Where(route => string.Equals(route.CountryCode, countryCode, StringComparison.OrdinalIgnoreCase))
            .Select(route => route.Tag).ToArray();
        if (tags.Length == 0)
        {
            tags = _routes.Where(route => route.Id.StartsWith($"route:{countryCode}:", StringComparison.OrdinalIgnoreCase))
                .Select(route => route.Tag).ToArray();
        }
        QueueRouteCountryProbe(countryCode, tags);
    }

}
