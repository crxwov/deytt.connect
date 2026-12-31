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
    private string GetMapOriginLabel()
    {
        if (!_mapRegionEnabled)
            return Copy("Место скрыто", "Location hidden");
        if (_mapOriginLocation is { } origin)
            return string.IsNullOrWhiteSpace(origin.PlaceLabel)
                ? Copy("Регион определён", "Region detected")
                : origin.PlaceLabel;
        if (_mapLocationCancellation is not null && !_mapLocationRequestIsEgress)
            return Copy("Определяем регион…", "Looking up region…");
        if (IsVpnDisplayConnected())
            return Copy("Исходная сеть скрыта", "Origin network hidden");
        if (_mapLocationIssue is not null)
            return Copy("Регион недоступен", "Region unavailable");
        return Copy("Ожидает определения", "Waiting for lookup");
    }

    private string GetMapOriginHint()
    {
        if (!_mapRegionEnabled)
            return Copy("отключено в настройках", "disabled in settings");
        if (_mapOriginLocation is not null)
            return Copy("примерно по IP · только в памяти", "approx. by IP · memory only");
        if (IsVpnDisplayConnected())
            return Copy("не GPS · доступно после отключения VPN", "not GPS · available after disconnecting VPN");
        return _mapLocationIssue is not null
            ? Copy("проверьте соединение и включите снова", "check connection and toggle on again")
            : Copy("примерно по IP", "approx. by IP");
    }

    private string GetMapEgressHint()
    {
        if (!_mapRegionEnabled)
            return Copy("VPN-трафик проверен · регион скрыт", "VPN traffic verified · region hidden");
        if (_mapEgressLocation is { } egress && !string.IsNullOrWhiteSpace(egress.PlaceLabel))
            return $"{Copy("выход по IP", "IP egress")}: {egress.PlaceLabel}";
        if (_mapLocationCancellation is not null && _mapLocationRequestIsEgress)
            return Copy("Определяем выход по IP…", "Looking up IP egress…");
        return _mapLocationIssue is not null
            ? Copy("регион выхода недоступен", "egress region unavailable")
            : Copy("место определяется после подключения", "location resolves after connecting");
    }

    private string SelectedExitPlaceLabel(WindowsRoute? route)
    {
        if (route is null)
            return RouteTitle();

        if (route.CountryCode == "IT")
        {
            if (IsAwgProtocol(route.Protocol) &&
                !string.IsNullOrWhiteSpace(route.ProfileName))
                return route.ProfileName.Trim();

            return Copy("Италия", "Italy");
        }

        return route.CountryCode switch
        {
            "PL" => Copy("Варшава", "Warsaw"),
            "NL" => Copy("Амстердам", "Amsterdam"),
            "DE" or "RU-DE" => Copy("Франкфурт", "Frankfurt"),
            "FI" => Copy("Хельсинки", "Helsinki"),
            "RU" => Copy("Санкт-Петербург", "Saint Petersburg"),
            "US" => Copy("США", "USA"),
            "CA" => Copy("Канада", "Canada"),
            _ => RouteTitle(),
        };
    }

    private Control BuildRoutesPage()
    {
        _routeOptionRefreshActions.Clear();
        var page = NewPage(Copy("МАРШРУТЫ", "ROUTES"), Copy("Маршруты", "Routes"));

        var columns = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*"),
            RowDefinitions = new RowDefinitions("Auto"),
        };
        var routeColumn = new StackPanel
        {
            Spacing = 0,
            Margin = new Thickness(0),
        };

        var autoRoute = _routes.FirstOrDefault(route => route.Id == "auto");
        var chainRoute = _routes.FirstOrDefault(route => route.Protocol == "LTE" || route.Id == DeyttConnect.Protocol.CdnLteProfile.RouteTag || route.Id == "ru-de");
        if (autoRoute is not null || chainRoute is not null)
        {
            var quick = new StackPanel { Spacing = 0, Margin = new Thickness(0, 0, 0, 14) };
            if (autoRoute is not null)
                quick.Children.Add(QuickOption(autoRoute, "✦", Copy("Автоподбор", "Auto-select"),
                    Copy("автоматический выбор маршрута", "automatic route selection")));
            if (autoRoute is not null && chainRoute is not null)
                quick.Children.Add(new Border { Height = 1, Margin = new Thickness(68, 0, 10, 0),
                    Background = DeyttTheme.Brush(DeyttTheme.Line) });
            if (chainRoute is not null)
                quick.Children.Add(QuickOption(chainRoute, "🇷🇺🇩🇪",
                    Copy("LTE · белые списки", "LTE · allowlist"),
                    Copy("россия → германия", "russia → germany")));
            routeColumn.Children.Add(quick);
        }

        var hasAmneziaRoute = _routes.Any(route => IsAwgProtocol(route.Protocol));
        if (OperatingSystem.IsWindows() && _routes.FirstOrDefault(route => route.Id == LocalBypass.RouteId) is { } localRoute)
        {
            routeColumn.Children.Add(QuickOption(localRoute, "", "запрет", "локальный обход dpi · без смены ip"));
            routeColumn.Children.Add(DeyttTheme.PrimaryButton("подобрать стратегии", () => _ = ShowLocalStrategiesAsync()));
        }
        var hasSession = _sessionToken is not null;
        var hasActiveSubscription = _account?.Subscription?.Active == true;
        if (!hasAmneziaRoute)
        {
            var keys = _keysSnapshot;
            var message = _profileRefreshInProgress
                    ? Copy("Проверяю доступность профилей AmneziaWG…", "Checking AmneziaWG profile availability…")
                : !hasSession
                    ? Copy("Войдите через Telegram, чтобы получить профиль AmneziaWG.",
                        "Sign in with Telegram to get an AmneziaWG profile.")
                    : keys is null
                    ? Copy("Не удалось проверить доступность профиля AmneziaWG. Обновите профиль.",
                        "Could not check AmneziaWG profile availability. Refresh the profile.")
                    : keys.AmneziaActive && keys.AmneziaClients > 0
                        ? Copy($"На аккаунте есть активные ключи: {keys.AmneziaClients}. Профиль маршрута не загрузился.",
                            $"The account has {keys.AmneziaClients} active keys, but the AmneziaWG route profile did not load.")
                        : keys.AmneziaActive
                        ? Copy("Подписка отмечена активной, но сервер не сообщил активные ключи AmneziaWG.",
                            "The subscription is marked active, but the server reports no active AmneziaWG keys.")
                        : !hasActiveSubscription
                            ? Copy("Активируйте подписку, чтобы получить профиль AmneziaWG.",
                                "Activate a subscription to get an AmneziaWG profile.")
                        : !keys.HappAvailable
                            ? Copy("Подписка активна, но сервер пока не сообщил доступный профиль AmneziaWG.",
                                "The subscription is active, but the server has not reported an AmneziaWG profile yet.")
                        : Copy("Сервер пока не сообщил об активной выдаче AmneziaWG для аккаунта.",
                            "The server has not reported active AmneziaWG provisioning for this account yet.");
            var refreshAmnezia = DeyttTheme.PrimaryButton(
                Copy("Обновить профиль", "Refresh profile"),
                () => _ = RefreshSignedInAccountAsync());
            refreshAmnezia.IsEnabled = hasSession && !_profileRefreshInProgress;
            if (refreshAmnezia.Child is Button refreshButton)
                AutomationProperties.SetAutomationId(refreshButton, "AmneziaRefreshProfile");
            routeColumn.Children.Add(DeyttTheme.Card(new StackPanel
            {
                Spacing = 9,
                Children =
                {
                DeyttTheme.TextBlock(Copy("профиль amneziawg", "amneziawg profile"), 17, DeyttTheme.Text, FontWeight.SemiBold),
                    DeyttTheme.TextBlock(message, 13, DeyttTheme.Muted),
                    refreshAmnezia,
                },
            }, DeyttTheme.Surface2, DeyttTheme.Line, 18, new Thickness(16)));
        }
        AddSection(routeColumn, Copy("СТРАНЫ", "COUNTRIES"));
        if (_routes.Count > 0)
        {
            var refreshRoutes = DeyttTheme.PrimaryButton(Copy("Обновить список", "Refresh routes"),
                () => _ = RefreshSignedInAccountAsync());
            refreshRoutes.Width = 210;
            refreshRoutes.HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Right;
            refreshRoutes.IsEnabled = hasSession && !_profileRefreshInProgress;
            if (refreshRoutes.Child is Button refreshButton)
                AutomationProperties.SetAutomationId(refreshButton, "RefreshRoutes");
            routeColumn.Children.Add(refreshRoutes);
            routeColumn.Children.Add(DeyttTheme.Spacer(8));
        }

        if (_routes.Count == 0 && _sessionToken is null)
        {
            routeColumn.Children.Add(DeyttTheme.Card(new StackPanel
            {
                Spacing = 10,
                Children =
                {
                    DeyttTheme.TextBlock(Copy("Войди, чтобы увидеть маршруты", "Sign in to see your routes"),
                        18, DeyttTheme.Text, FontWeight.SemiBold),
                    DeyttTheme.TextBlock(Copy("Список стран и протоколов загрузится из подписки.",
                        "Countries and protocols will load from your subscription."), 13, DeyttTheme.Muted),
                    DeyttTheme.PrimaryButton(Copy("Подключить Telegram", "Connect Telegram"), ShowSignInDialog),
                },
            }, DeyttTheme.Surface2, DeyttTheme.Line, 20, new Thickness(18)));
        }
        else if (_routes.Count == 0)
        {
            var loadingRoutes = _profileRefreshInProgress ||
                (_keysSnapshot is null && _profileLoadIssue is null);
            var subscriptionInactive = _account?.Subscription is { Active: false } &&
                _keysSnapshot is not null;
            var routesTitle = loadingRoutes
                ? Copy("Загружаем маршруты…", "Loading routes…")
                : subscriptionInactive
                    ? Copy("Нет активной подписки", "No active subscription")
                    : _keysSnapshot is null && _profileLoadIssue is not null
                        ? Copy("Не удалось загрузить маршруты", "Could not load routes")
                        : Copy("Маршруты пока недоступны", "Routes are unavailable");
            var routesDetail = loadingRoutes
                ? Copy("Проверяем подписку и список выходов.", "Checking your subscription and exits.")
                : subscriptionInactive
                    ? Copy("Выберите тариф, затем обновите профиль.", "Choose a plan, then refresh your profile.")
                    : _keysSnapshot is null && _profileLoadIssue is not null
                        ? _profileLoadIssue
                        : Copy("Повторите загрузку профиля, чтобы получить список выходов.",
                            "Reload your profile to get the list of exits.");
            var refreshRoutes = DeyttTheme.PrimaryButton(Copy("Обновить профиль", "Refresh profile"),
                () => _ = RefreshSignedInAccountAsync());
            refreshRoutes.IsEnabled = !loadingRoutes;
            routeColumn.Children.Add(DeyttTheme.Card(new StackPanel
            {
                Spacing = 10,
                Children =
                {
                    DeyttTheme.TextBlock(routesTitle,
                        18, DeyttTheme.Text, FontWeight.SemiBold),
                    DeyttTheme.TextBlock(routesDetail, 13, DeyttTheme.Muted),
                    refreshRoutes,
                },
            }, DeyttTheme.Surface2, DeyttTheme.Line, 20, new Thickness(18)));
        }
        else
        {
            var countryList = new StackPanel { Spacing = 10 };
            var countries = _routes.Where(route => (DeyttConnect.Protocol.RouteRegion.IsCountryCode(route.CountryCode) && route.CountryCode != "EU") ||
                    route.CountryCode == "AWG_UNKNOWN")
                .GroupBy(route => route.CountryCode).ToArray();
            if (!_routeExpansionInitialized && countries.Length > 0)
            {
                var selectedCountry = countries.FirstOrDefault(group => group.Any(route => route.Id == _selectedRoute));
                var initialCountry = selectedCountry?.Key == "AUTO"
                    ? null
                    : selectedCountry?.Key ?? countries[0].Key;
                if (initialCountry is not null)
                    _expandedRouteCountries.Add(initialCountry);
                _routeExpansionInitialized = true;
            }
            foreach (var country in countries)
            {
                var countryRoutes = country.DistinctBy(route => route.Id)
                    .OrderBy(RouteProtocolSortOrder).ToArray();
                var first = countryRoutes[0];
                var quality = CountryRouteQuality(countryRoutes);
                var expanded = _expandedRouteCountries.Contains(country.Key);
                var selectedCountry = countryRoutes.Any(route => route.Id == _selectedRoute);
                var headerLabels = new StackPanel { Spacing = 3 };
                var countryName = country.Key == "IT"
                    ? Copy("Италия", "Italy")
                    : RouteCountryName(first);
                headerLabels.Children.Add(DeyttTheme.TextBlock(
                    countryName, 20,
                    selectedCountry ? DeyttTheme.Blue : DeyttTheme.Text, FontWeight.Bold));
                if (!expanded && RouteCountryProbeStatus(country.Key) is { } probeStatus)
                    headerLabels.Children.Add(DeyttTheme.TextBlock(probeStatus, 13,
                        _routeCountryProbeStates.GetValueOrDefault(country.Key) == RouteCountryProbeState.Failed
                            ? DeyttTheme.Coral : DeyttTheme.Muted));
                var header = new Grid
                {
                    ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"),
                    ColumnSpacing = 12,
                    MinHeight = 64,
                };
                var flag = RouteFlagVisual.Create(country.Key, 42, 28);
                header.Children.Add(flag);
                headerLabels.Margin = new Thickness(0, 0, 8, 0);
                headerLabels.VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center;
                Grid.SetColumn(headerLabels, 1);
                header.Children.Add(headerLabels);
                var disclosure = DeyttTheme.TextBlock(expanded ? "⌃" : "⌄", 17, DeyttTheme.Sky,
                    FontWeight.SemiBold, wrap: false);
                disclosure.VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center;
                Grid.SetColumn(disclosure, 2);
                header.Children.Add(disclosure);
                var headerButton = DeyttTheme.Action(header, () =>
                {
                    var expandedNow = _expandedRouteCountries.Add(country.Key);
                    if (expandedNow)
                    {
                        var routeTags = countryRoutes.Select(route => route.Tag)
                            .Distinct(StringComparer.Ordinal).ToArray();
                        if (!_qaFixture)
                            QueueRouteCountryProbe(country.Key, routeTags);
                    }
                    else
                    {
                        _expandedRouteCountries.Remove(country.Key);
                        CollapseRouteCountryProbe(country.Key);
                    }
                    RenderActiveTabPreservingScroll();
                });
                headerButton.HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch;
                headerButton.Padding = new Thickness(2, 3);
                AutomationProperties.SetAutomationId(headerButton, $"RouteCountry-{country.Key}");
                var countryContents = new StackPanel { Spacing = 0, Children = { headerButton } };
                if (expanded)
                {
                    countryContents.Children.Add(DeyttTheme.Hairline());
                    var options = new StackPanel { Spacing = 4, Margin = new Thickness(0, 9, 0, 2) };
                    if (!_compactLayout)
                    {
                    var metricsHeader = new Grid
                        {
                            ColumnDefinitions = new ColumnDefinitions("40,2*,1,*,1,*,Auto"),
                            ColumnSpacing = 24,
                        Margin = new Thickness(12, 0),
                            MinHeight = 24,
                        };
                        var latencyHeading = DeyttTheme.TextBlock(Copy("ОТКЛИК", "LATENCY"), 10,
                            DeyttTheme.Muted, FontWeight.SemiBold, DeyttTheme.JetBrainsMono, wrap: false);
                        var speedHeading = DeyttTheme.TextBlock(Copy("СКОРОСТЬ", "SPEED"), 10,
                            DeyttTheme.Muted, FontWeight.SemiBold, DeyttTheme.JetBrainsMono, wrap: false);
                        Grid.SetColumn(latencyHeading, 3);
                        Grid.SetColumn(speedHeading, 5);
                        metricsHeader.Children.Add(latencyHeading);
                        metricsHeader.Children.Add(speedHeading);
                        options.Children.Add(metricsHeader);
                    }
                    foreach (var route in countryRoutes)
                        options.Children.Add(RouteOption(route, quality, countryRoutes));
                    countryContents.Children.Add(options);

                    if (RouteCountryProbeStatus(country.Key) is { } expandedProbeStatus)
                    {
                        var statusColor = _routeCountryProbeStates.GetValueOrDefault(country.Key) ==
                            RouteCountryProbeState.Failed ? DeyttTheme.Coral : DeyttTheme.Muted;
                        var expandedStatus = DeyttTheme.TextBlock(expandedProbeStatus, 13, statusColor);
                        expandedStatus.Margin = new Thickness(4, 5, 4, 0);
                        countryContents.Children.Add(expandedStatus);
                    }

                    var countryRouteTags = countryRoutes.Select(route => route.Tag)
                        .Distinct(StringComparer.Ordinal).ToArray();
                    var countryProbeActive = _routeProbeInProgress && _activeRouteProbeCountry == country.Key;
                    var countryProbeQueued = _pendingRouteProbeNodes.ContainsKey(country.Key);
                    var probeState = _routeCountryProbeStates.GetValueOrDefault(country.Key);
                    var countryProbeLabel = countryProbeActive
                        ? _routeProbeCancelRequested
                            ? Copy("Останавливаем…", "Stopping…")
                            : Copy("Остановить замеры", "Stop measurements")
                        : countryProbeQueued
                            ? Copy("Убрать из очереди", "Remove from queue")
                            : probeState is RouteCountryProbeState.Cancelled or RouteCountryProbeState.Failed
                                ? Copy("Повторить замеры", "Retry measurements")
                                : Copy("Обновить замеры", "Refresh measurements");
                    var countryProbeAction = DeyttTheme.Action(DeyttTheme.TextBlock(countryProbeLabel,
                        13, DeyttTheme.Sky, FontWeight.SemiBold, wrap: false), () =>
                    {
                        if (_qaFixture)
                            return;
                        if (countryProbeActive)
                        {
                            if (!_routeProbeCancelRequested)
                                _ = CancelRouteProbeAsync();
                        }
                        else if (_pendingRouteProbeNodes.Remove(country.Key, out var queuedNode))
                        {
                            _pendingRouteProbeQueue.Remove(queuedNode);
                            _routeCountryProbeStates[country.Key] = RouteCountryProbeState.Cancelled;
                            RenderActiveTabPreservingScroll();
                        }
                        else
                        {
                            _routeCountryProbeStates.Remove(country.Key);
                            QueueRouteCountryProbe(country.Key, countryRouteTags);
                        }
                    });
                    countryProbeAction.HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Left;
                    countryProbeAction.Padding = new Thickness(4, 8, 10, 5);
                    countryProbeAction.IsEnabled = countryProbeQueued ||
                        !countryProbeActive || !_routeProbeCancelRequested;
                    AutomationProperties.SetAutomationId(countryProbeAction,
                        $"RouteCountryRefresh-{country.Key}");
                    countryContents.Children.Add(countryProbeAction);
                }
                countryList.Children.Add(DeyttTheme.Card(countryContents,
                    selectedCountry ? DeyttTheme.Surface2 : DeyttTheme.Surface,
                    selectedCountry ? DeyttTheme.SelectedLine : DeyttTheme.Line,
                    16, new Thickness(20, 12)));
            }
            routeColumn.Children.Add(countryList);
        }

        columns.Children.Add(routeColumn);
        page.Children.Add(columns);
        return page;
    }

    private static int RouteProtocolSortOrder(WindowsRoute route) => route.Protocol switch
    {
        "LTE" => 0,
        "VLESS" => 1,
        "TROJAN" => 1,
        "HYSTERIA2" => 2,
        "TUIC" => 3,
        "ANYTLS" => 4,
        "L3AP" => 5,
        "AWG15" or "AWG31" => 6,
        _ => 5,
    };

    private enum RouteQualityGrade { Unrated, Good, Medium, Poor }
    private sealed record RouteCountryQuality(string? LatencySummary,
        IReadOnlyDictionary<string, RouteQualityGrade> Grades, string? BestTag);

}
