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
    private void SelectRoute(string routeId)
    {
        if (_vpnActionInProgress || _quitInProgress || _exitAuthorized)
            return;
        var route = _routes.FirstOrDefault(value => value.Id == routeId);
        if (route is null)
        {
            if (_sessionToken is null)
            {
                ShowSignInDialog();
                return;
            }
            ShowInfoDialog(Copy("Маршрут не загружен", "Route not loaded"),
                Copy("Обнови подписку, чтобы выбрать этот выход.", "Refresh the subscription to select this exit."));
            return;
        }

        if (_selectedRoute == routeId)
        {
            if (_activeTab == MainTab.Routes)
                ShowTab(MainTab.Home);
            return;
        }

        if (WindowsTunnelHealth.IsTunnelActive(_vpnSnapshot.State))
        {
            _ = ConfirmAndSelectRouteAsync(route);
            return;
        }

        ApplyRouteSelection(route);
    }

    private async Task ConfirmAndSelectRouteAsync(WindowsRoute route)
    {
        if (_quitInProgress || _exitAuthorized) return;
        var switchLocalMode = route.Id == LocalBypass.RouteId || _selectedRoute == LocalBypass.RouteId;
        var confirmed = await ConfirmDialogAsync(
            Copy("Изменить точку выхода?", "Change exit node?"),
            switchLocalMode ? "текущий режим полностью остановится, затем запустится выбранный" : Copy("Текущее соединение завершится. После выбора подключитесь снова, чтобы применить новый маршрут.",
                "The current connection will end. Connect again after choosing to apply the new route."),
            Copy("Остановить и сменить", "Stop and change"),
            Copy("Оставить подключение", "Keep connection"));
        if (!confirmed || _vpnActionInProgress || _quitInProgress || _exitAuthorized)
            return;

        var operationVersion = ++_vpnOperationVersion;
        _vpnActionInProgress = true;
        RenderActiveTabPreservingScroll();
        try
        {
            var disconnected = await _tunnelClient.DisconnectAsync();
            if (operationVersion != _vpnOperationVersion || _quitInProgress || _exitAuthorized) return;
            if (disconnected.State != "disconnected")
            {
                _vpnSnapshot = disconnected;
                ShowInfoDialog(Copy("Не удалось остановить VPN", "Could not stop the VPN"),
                    disconnected.Detail ?? Copy("Повторите попытку после проверки службы VPN.",
                        "Check the VPN service and try again."));
                return;
            }

            _vpnSnapshot = disconnected;
            ApplyRouteSelection(route);
        }
        catch (Exception error) when (IsTunnelTransportError(error))
        {
            if (operationVersion != _vpnOperationVersion || _quitInProgress || _exitAuthorized) return;
            ShowInfoDialog(Copy("Не удалось остановить VPN", "Could not stop the VPN"),
                Copy("Служба VPN не ответила. Проверьте её состояние и повторите попытку.",
                    "The VPN service did not respond. Check its status and try again."));
        }
        finally
        {
            if (operationVersion == _vpnOperationVersion)
            {
                _vpnActionInProgress = false;
                UpdateMapLocationAfterVpnAction(wasConnected: true);
                RenderActiveTabPreservingScroll();
            }
        }
        if (switchLocalMode && _selectedRoute == route.Id && _vpnSnapshot.State == "disconnected" &&
            operationVersion == _vpnOperationVersion && !_quitInProgress && !_exitAuthorized)
            await ToggleVpnAsync();
    }

    private void ApplyRouteSelection(WindowsRoute route)
    {
        ResetHomeProbe();
        _selectedRoute = route.Id;
        SavePreferences();
        if (_activeTab == MainTab.Routes)
            ShowTab(MainTab.Home);
        else
            RenderActiveTabPreservingScroll();
        if (!IsVisible || WindowState == Avalonia.Controls.WindowState.Minimized)
            ShowFromTray();
    }

    private async Task ShowLanguagePickerAsync()
    {
        var choices = new StackPanel { Spacing = 10 };
        choices.Children.Add(DeyttTheme.TextBlock(Copy("Выберите язык интерфейса.", "Choose your interface language."), 14, DeyttTheme.Muted));
        var buttons = new List<(string Language, Button Button)>();
        foreach (var (language, title) in new[] { ("ru", "Русский"), ("en", "English") })
        {
            var selected = _language == language;
            var labels = new StackPanel { Spacing = 4 };
            labels.Children.Add(DeyttTheme.RawTextBlock(title, 16, DeyttTheme.Text, FontWeight.SemiBold));
            labels.Children.Add(DeyttTheme.RawTextBlock(language == "ru" ? "Russian" : "Английский", 13, DeyttTheme.Muted));
            var choice = DeyttTheme.DialogChoice(labels, selected, () => { });
            AutomationProperties.SetName(choice, title);
            choices.Children.Add(choice);
            buttons.Add((language, choice));
        }
        var selectedLanguage = await ShowContentInShellAsync(
            Copy("Язык приложения", "App language"), choices, 390,
            modal =>
            {
                modal.InitialFocusTarget = buttons.First(pair => pair.Language == _language).Button;
                foreach (var (language, button) in buttons)
                    button.Click += (_, _) => modal.Close(language);
            });
        if (selectedLanguage is not string nextLanguage || nextLanguage == _language)
            return;

        _language = nextLanguage;
        SavePreferences();
        ShowTab(MainTab.Settings);
    }

    private async Task ShowProbeMethodPickerAsync()
    {
        var options = new StackPanel { Spacing = 10 };
        var optionButtons = new List<(string Method, Button Button)>();
        foreach (var option in new[]
        {
            (Method: "HEAD", Title: Copy("HEAD · только заголовки", "HEAD · headers only"),
                Detail: Copy("Быстрая проверка доступности с минимальным трафиком.",
                    "A quick availability check with minimal traffic.")),
            (Method: "GET", Title: Copy("GET · заголовки и содержимое", "GET · headers and body"),
                Detail: Copy("Загружает короткий ответ сервера. Подходит, если узел не отвечает на HEAD.",
                    "Downloads the short server response. Use it if a node does not answer HEAD.")),
        })
        {
            var selected = _probeMethod == option.Method;
            var labels = new StackPanel { Spacing = 4 };
            labels.Children.Add(DeyttTheme.TextBlock(
                option.Title, 15, DeyttTheme.Text, FontWeight.SemiBold));
            labels.Children.Add(DeyttTheme.TextBlock(option.Detail, 14, DeyttTheme.Muted));
            var choice = DeyttTheme.DialogChoice(labels, selected, () => { });
            AutomationProperties.SetName(choice, option.Title);
            options.Children.Add(choice);
            optionButtons.Add((option.Method, choice));
        }
        var close = DeyttTheme.Action(DeyttTheme.TextBlock(Copy("Отмена", "Cancel"), 14,
            DeyttTheme.Muted, FontWeight.SemiBold), () => { });
        DeyttTheme.StyleDialogButton(close);
        var content = new StackPanel
        {
            Spacing = 18,
            Children =
            {
                DeyttTheme.TextBlock(Copy("Проверка идёт через выбранный VPN-маршрут.",
                    "Checks run through the selected VPN route."), 14, DeyttTheme.Muted),
                options,
            },
        };
        var selectedMethod = await ShowContentInShellAsync(
            Copy("Проверка маршрута", "Route check"), content, 600,
            modal =>
            {
                modal.InitialFocusTarget = optionButtons.First(pair => pair.Method == _probeMethod).Button;
                foreach (var (method, button) in optionButtons)
                    button.Click += (_, _) => modal.Close(method);
                close.Click += (_, _) => modal.Close();
            }, close);
        if (selectedMethod is not string method)
            return;

        _probeMethod = method;
        SavePreferences();
        ShowTab(MainTab.Settings);
    }

    private async Task ToggleVpnAsync(bool disconnectOnly = false)
    {
        var wasConnected = IsVpnTunnelActive(_vpnSnapshot.State);
        var shouldDisconnect = disconnectOnly || wasConnected;
        await CancelLocalMeasurementAsync();
        if (_vpnActionInProgress || _vpnCancelInProgress || _quitInProgress || _exitAuthorized)
            return;

        if (_routeProbeInProgress)
        {
            _ = CancelRouteProbeAsync(renderProgress: false);
            SuspendRouteCountryProbes();
            _routeProbeInProgress = false;
        }

        var operationVersion = ++_vpnOperationVersion;
        _vpnCancelRequested = false;
        _vpnActionInProgress = true;
        RenderActiveTabPreservingScroll();
        try
        {
            if (shouldDisconnect)
            {
                ResetHomeProbe();
                _vpnSnapshot = new WindowsTunnelSnapshot("stopping", Copy("Отключаем VPN…", "Disconnecting VPN…"));
                RenderActiveTabPreservingScroll();
                var stopped = await _tunnelClient.DisconnectAsync();
                if (operationVersion != _vpnOperationVersion || _quitInProgress || _exitAuthorized) return;
                _vpnSnapshot = stopped;
                _vpnServiceAvailable = true;
                RenderActiveTabPreservingScroll();
                return;
            }

            if (_keysSnapshot?.ProfileJson is not { Length: > 0 } profile ||
                _routes.FirstOrDefault(route => route.Id == _selectedRoute) is not { } route)
            {
                _vpnSnapshot = new WindowsTunnelSnapshot("error",
                    Copy("Сначала загрузите подписку и выберите маршрут.",
                        "Load a subscription and choose a route first."));
                RenderActiveTabPreservingScroll();
                return;
            }

            _vpnSnapshot = new WindowsTunnelSnapshot("starting",
                Copy("Подготавливаем профиль VPN…", "Preparing VPN profile…"), route.Tag);
            RenderActiveTabPreservingScroll();
            var awgConfig = GetAwgConfig(route);
            if (IsAwgProtocol(route.Protocol) && awgConfig is null)
            {
                _vpnSnapshot = new WindowsTunnelSnapshot("error",
                    Copy("Профиль AmneziaWG не загружен. Обновите подписку.",
                        "The AmneziaWG profile is unavailable. Refresh the subscription."), route.Tag);
                RenderActiveTabPreservingScroll();
                return;
            }
            var splitConfig = WindowsSplitTunnelStore.Load();
            var hasActiveSubscription = _account?.Subscription?.Active == true ||
                (_account is null && _keysSnapshot?.HappAvailable == true);
            if (route.Id == LocalBypass.RouteId && !hasActiveSubscription)
            {
                Services.UiDiagnostics.Log("toggle blocked: active subscription missing for local:zapret");
                _vpnSnapshot = new WindowsTunnelSnapshot("error",
                    Copy("нужна действующая подписка", "active subscription required"));
                return;
            }
            Services.UiDiagnostics.Log($"toggle start: route={route.Id} tag={route.Tag} strategy={_localStrategy}");
            _vpnConnectTask = route.Id == LocalBypass.RouteId
                ? _tunnelClient.LocalBypassAsync(WindowsPipeCommand.StartLocalBypass, _localStrategy)
                : _tunnelClient.ConnectAsync(profile, route.Tag, awgConfig,
                    splitConfig.CustomDomains, splitConfig.CustomProcesses, splitConfig.Mode);
            var result = await _vpnConnectTask;
            Services.UiDiagnostics.Log($"toggle response: state={result.State} route={result.RouteTag} health={result.HealthCheckedAt != null} detail={result.Detail}");
            if (operationVersion == _vpnOperationVersion && !_vpnCancelRequested)
            {
                _vpnSnapshot = result;
                _vpnServiceAvailable = true;
                RefreshHomeConnectionMeasurement();
                RenderActiveTabPreservingScroll();
            }
        }
        catch (Exception error) when (IsTunnelTransportError(error))
        {
            Services.UiDiagnostics.Log($"toggle transport error: {error.GetType().Name}: {error.Message}");
            if (operationVersion == _vpnOperationVersion && !_vpnCancelRequested)
            {
                _vpnSnapshot = VpnServiceUnavailableSnapshot();
                _vpnServiceAvailable = false;
                RenderActiveTabPreservingScroll();
            }
        }
        finally
        {
            if (operationVersion == _vpnOperationVersion)
            {
                _vpnActionInProgress = false;
                _vpnConnectTask = null;
            }
            if (operationVersion == _vpnOperationVersion && !_vpnCancelRequested)
                UpdateMapLocationAfterVpnAction(wasConnected);
            RenderActiveTabPreservingScroll();
            if (_activeTab == MainTab.Routes)
                StartRouteDiagnostics();
        }

        if (operationVersion == _vpnOperationVersion && _vpnSnapshot.State is ("starting" or "checking"))
            _ = MonitorVpnConnectionAsync(operationVersion);
        else if (operationVersion == _vpnOperationVersion && IsVpnDisplayConnected() &&
                 _selectedRoute == "auto" && string.IsNullOrWhiteSpace(_vpnSnapshot.ActiveRouteTag))
            _ = PollAutoSelectActiveRouteAsync(operationVersion);
    }

    private async Task PollAutoSelectActiveRouteAsync(long operationVersion)
    {
        for (var attempt = 0; attempt < 15; attempt++)
        {
            await Task.Delay(TimeSpan.FromMilliseconds(400));
            if (operationVersion != _vpnOperationVersion || _vpnCancelRequested ||
                _quitInProgress || _exitAuthorized || !IsVpnDisplayConnected() ||
                !string.IsNullOrWhiteSpace(_vpnSnapshot.ActiveRouteTag))
                return;
            await RefreshVpnStatusAsync();
        }
    }

    internal async Task ApplySplitTunnelRulesAsync()
    {
        if (_selectedRoute == LocalBypass.RouteId) return;
        if (!IsVpnTunnelActive(_vpnSnapshot.State) ||
            _vpnActionInProgress || _vpnCancelInProgress || _routeProbeInProgress || _quitInProgress || _exitAuthorized)
        {
            RenderActiveTabPreservingScroll();
            return;
        }

        if (_keysSnapshot?.ProfileJson is not { Length: > 0 } profile ||
            _routes.FirstOrDefault(route => route.Id == _selectedRoute) is not { } route)
        {
            RenderActiveTabPreservingScroll();
            return;
        }

        var operationVersion = ++_vpnOperationVersion;
        _vpnCancelRequested = false;
        _vpnActionInProgress = true;
        _vpnSnapshot = new WindowsTunnelSnapshot("starting",
            Copy("Обновляем правила раздельного туннелирования…", "Updating split tunneling rules…"), route.Tag);
        RenderActiveTabPreservingScroll();

        try
        {
            var awgConfig = GetAwgConfig(route);
            if (IsAwgProtocol(route.Protocol) && awgConfig is null)
                return;

            var splitConfig = WindowsSplitTunnelStore.Load();
            _vpnConnectTask = _tunnelClient.ConnectAsync(profile, route.Tag, awgConfig,
                splitConfig.CustomDomains, splitConfig.CustomProcesses, splitConfig.Mode);
            var result = await _vpnConnectTask;
            if (operationVersion == _vpnOperationVersion && !_vpnCancelRequested)
            {
                _vpnSnapshot = result;
                _vpnServiceAvailable = true;
                RefreshHomeConnectionMeasurement();
                RenderActiveTabPreservingScroll();
            }
        }
        catch (Exception error) when (IsTunnelTransportError(error))
        {
            if (operationVersion == _vpnOperationVersion && !_vpnCancelRequested)
            {
                _vpnSnapshot = VpnServiceUnavailableSnapshot();
                _vpnServiceAvailable = false;
                RenderActiveTabPreservingScroll();
            }
        }
        finally
        {
            if (operationVersion == _vpnOperationVersion)
            {
                _vpnActionInProgress = false;
                _vpnConnectTask = null;
            }
            RenderActiveTabPreservingScroll();
        }

        if (operationVersion == _vpnOperationVersion && _vpnSnapshot.State is ("starting" or "checking"))
            _ = MonitorVpnConnectionAsync(operationVersion);
        else if (operationVersion == _vpnOperationVersion && IsVpnDisplayConnected() &&
                 _selectedRoute == "auto" && string.IsNullOrWhiteSpace(_vpnSnapshot.ActiveRouteTag))
            _ = PollAutoSelectActiveRouteAsync(operationVersion);
    }

}
