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
    private void EnsureInitialNetherlandsRouteProbe()
    {
        // Route measurements start only when the user opens a country accordion.
    }

    private void UpdateHomeGlobePresentation()
    {
        if (_homeProbeContext is not null && _homeProbeContext != CurrentHomeProbeContext()) ResetHomeProbe();
        var map = _routeGlobe;
        if (map is null)
            return;
        map.SelectedRoute = RouteGlobeWebView.RouteKeyFor(_selectedRoute, _routes);
        map.SetRouteHops(RouteGlobeWebView.ParseRouteHops(_keysSnapshot?.ProfileJson, _selectedRoute));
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
            sub?.TariffName ?? (sub?.Active == true
                ? Copy("подписка активна", "subscription active")
                : sub?.IsExpired == true
                    ? Copy("подписка истекла", "subscription expired")
                    : Copy("без подписки", "no subscription")),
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

    internal static string LocalizeDiagnosticText(string detail, bool english)
    {
        if (detail.EndsWith("Subscription SOCKS outbound must target an approved local port.", StringComparison.OrdinalIgnoreCase))
            return english
                ? "This route uses an unapproved local SOCKS port. Refresh the subscription or select another route."
                : "Маршрут использует недопустимый порт SOCKS. Обновите подписку или выберите другой маршрут.";
        if (!english) return detail;
        return detail
            .Replace("Ошибка профиля подписки:", "Subscription profile error:", StringComparison.Ordinal)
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
    }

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

}
